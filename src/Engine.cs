using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TorrentLite
{
    public class Engine
    {
        public readonly string DataDir;
        public readonly string TorrentDir;
        public readonly byte[] PeerId = new byte[20];
        public int ListenPort;
        public int PeerCount;
        public int PendingStops;
        public volatile bool ShuttingDown;
        public readonly RateLimiter DownLimit = new RateLimiter();
        public readonly RateLimiter UpLimit = new RateLimiter();
        public event Action<Torrent> Completed;
        public Dht Dht;
        public Dht Dht6;            // DHT over IPv6 (BEP 32), own routing table on the IPv6 UDP socket
        public Utp Utp;
        public Utp Utp6;            // uTP over IPv6 (own UDP socket)
        public Lpd Lpd;             // local peer discovery (BEP 14)
        Socket udp;
        Socket udp6;

        readonly List<Torrent> torrents = new List<Torrent>();
        readonly object lk = new object();
        readonly object saveLock = new object();
        TcpListener listener;
        TcpListener listener6;

        public Engine(string dataDir)
        {
            DataDir = dataDir;
            TorrentDir = Path.Combine(dataDir, "torrents");
            Directory.CreateDirectory(DataDir);
            Random r = new Random();
            string alnum = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            byte[] prefix = Encoding.ASCII.GetBytes("-TL0100-");
            Buffer.BlockCopy(prefix, 0, PeerId, 0, 8);
            for (int i = 8; i < 20; i++) PeerId[i] = (byte)alnum[r.Next(alnum.Length)];
            ApplyLimits();
        }

        public void ApplyLimits()
        {
            DownLimit.SetRate(Settings.DownLimitKB * 1024L);
            UpLimit.SetRate(Settings.UpLimitKB * 1024L);
        }

        // ------------------------------------------------------------ listener

        public void StartListening()
        {
            int port = Settings.Port;
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Any, port + i);
                    l.Start(50);
                    listener = l;
                    ListenPort = port + i;
                    break;
                }
                catch (Exception) { }
            }
            if (listener == null)
            {
                ListenPort = port;
                return;
            }
            StartAccept(listener, "accept");

            // IPv6: its own listener on the same port number (v6-only, so it never clashes with the IPv4 one)
            if (Settings.Ipv6Enabled && Socket.OSSupportsIPv6)
            {
                try
                {
                    TcpListener l6 = new TcpListener(IPAddress.IPv6Any, ListenPort);
                    try { l6.Server.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)27, true); } catch (Exception) { }
                    l6.Start(50);
                    listener6 = l6;
                    StartAccept(l6, "accept6");
                }
                catch (Exception) { listener6 = null; }
            }
            Upnp.Start(ListenPort);
            NatPmp.Start(ListenPort);
        }

        void StartAccept(TcpListener l, string name)
        {
            Thread t = new Thread(delegate() { AcceptLoop(l); }, 256 * 1024);
            t.IsBackground = true;
            t.Name = name;
            t.Start();
        }

        /// <summary>The uTP manager that matches the address family of the remote endpoint.</summary>
        public Utp UtpFor(IPEndPoint ep)
        {
            if (ep != null && ep.AddressFamily == AddressFamily.InterNetworkV6) return Utp6;
            return Utp;
        }

        /// <summary>Applies the network options that can change while the program runs (local peer discovery).</summary>
        public void ApplyNetworkSettings()
        {
            if (Settings.LpdEnabled) StartLpd();
            else StopLpd();
        }

        public void StartLpd()
        {
            if (Lpd != null || ShuttingDown) return;
            try
            {
                Lpd l = new Lpd(this);
                l.Start();
                Lpd = l;
            }
            catch (Exception) { Lpd = null; }
        }

        public void StopLpd()
        {
            Lpd l = Lpd;
            Lpd = null;
            if (l != null)
            {
                try { l.Stop(); } catch (Exception) { }
            }
        }

        /// <summary>One UDP socket on the listen port, shared by the DHT and uTP.</summary>
        public void StartUdp()
        {
            Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                s.Bind(new IPEndPoint(IPAddress.Any, ListenPort));
            }
            catch (Exception)
            {
                try { s.Bind(new IPEndPoint(IPAddress.Any, 0)); }
                catch (Exception) { s.Close(); return; }
            }
            try { s.ReceiveBufferSize = 1024 * 1024; } catch (Exception) { }
            try { s.SendBufferSize = 512 * 1024; } catch (Exception) { }
            try { s.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { }   // ignore ICMP "port unreachable" resets
            udp = s;

            Utp u = new Utp(s, this);
            u.Accepted = OnUtpAccepted;
            Utp = u;
            u.Start();
            StartUdpThread(s, false, "udp-recv");
            StartUdp6();
        }

        void StartUdpThread(Socket sk, bool v6, string name)
        {
            Thread t = new Thread(delegate() { UdpLoop(sk, v6); }, 256 * 1024);
            t.IsBackground = true;
            t.Name = name;
            t.Start();
        }

        /// <summary>uTP over IPv6 uses its own UDP socket on the same port (the DHT stays on IPv4).</summary>
        void StartUdp6()
        {
            if (!Settings.Ipv6Enabled || !Socket.OSSupportsIPv6) return;
            Socket s6 = null;
            try
            {
                s6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                try { s6.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)27, true); } catch (Exception) { }
                s6.Bind(new IPEndPoint(IPAddress.IPv6Any, ListenPort));
                try { s6.ReceiveBufferSize = 1024 * 1024; } catch (Exception) { }
                try { s6.SendBufferSize = 512 * 1024; } catch (Exception) { }
                try { s6.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch (Exception) { }
                udp6 = s6;
                Utp u6 = new Utp(s6, this);
                u6.Accepted = OnUtpAccepted;
                Utp6 = u6;
                u6.Start();
                StartUdpThread(s6, true, "udp6-recv");
            }
            catch (Exception)
            {
                try { if (s6 != null) s6.Close(); } catch (Exception) { }
                udp6 = null;
                Utp6 = null;
            }
        }

        void OnUtpAccepted(UtpSocket s)
        {
            PeerConnection pc = new PeerConnection(this, s);
            pc.Start();
        }

        void UdpLoop(Socket sk, bool v6)
        {
            byte[] buf = new byte[65536];
            while (!ShuttingDown)
            {
                try
                {
                    EndPoint ep = new IPEndPoint(v6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    int n = sk.ReceiveFrom(buf, ref ep);
                    if (n <= 0) continue;
                    IPEndPoint ipe = (IPEndPoint)ep;
                    if (buf[0] == (byte)'d')
                    {
                        Dht d = v6 ? Dht6 : Dht;
                        if (d != null) d.HandlePacket(buf, n, ipe);
                    }
                    else
                    {
                        Utp u = v6 ? Utp6 : Utp;
                        if (u != null) u.OnPacket(buf, n, ipe);
                    }
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException)
                {
                    if (ShuttingDown) break;
                    Thread.Sleep(20);
                }
                catch (Exception) { }
            }
        }

        public void StartDht()
        {
            if (!Settings.DhtEnabled) return;
            if (udp != null)
            {
                try
                {
                    Dht d = new Dht(this, false);
                    d.Start(udp);
                    Dht = d;
                }
                catch (Exception) { }
            }
            if (udp6 != null && Settings.Ipv6Enabled)
            {
                try
                {
                    Dht d6 = new Dht(this, true);
                    d6.Start(udp6);
                    Dht6 = d6;
                }
                catch (Exception) { }
            }
        }

        void AcceptLoop(TcpListener lst)
        {
            while (!ShuttingDown)
            {
                try
                {
                    Socket s = lst.AcceptSocket();
                    if (PeerCount >= Settings.MaxPeersGlobal + 20)
                    {
                        s.Close();
                        continue;
                    }
                    PeerConnection pc = new PeerConnection(this, s);
                    pc.Start();
                }
                catch (Exception)
                {
                    if (ShuttingDown) break;
                    Thread.Sleep(100);
                }
            }
        }

        // ------------------------------------------------------------ torrents

        public Torrent[] Snapshot()
        {
            lock (lk) { return torrents.ToArray(); }
        }

        /// <summary>True when another torrent with a higher priority is actively downloading.</summary>
        public bool HigherActive(Torrent t)
        {
            foreach (Torrent o in Snapshot())
            {
                if (o != t && o.Priority > t.Priority && o.State == TState.Downloading && !o.Complete && o.DownRate > 0)
                    return true;
            }
            return false;
        }

        public Torrent Find(byte[] hash)
        {
            lock (lk)
            {
                foreach (Torrent t in torrents)
                {
                    bool same = true;
                    for (int i = 0; i < 20; i++)
                        if (t.InfoHash[i] != hash[i]) { same = false; break; }
                    if (same) return t;
                }
            }
            return null;
        }

        /// <summary>Hidden folder inside the torrent's download folder that holds its resume data and .torrent copy.</summary>
        string MetaDir(Torrent t)
        {
            string d = Path.Combine(t.SavePath, ".TorrentLite");
            try
            {
                if (!Directory.Exists(d))
                {
                    DirectoryInfo di = Directory.CreateDirectory(d);
                    di.Attributes |= FileAttributes.Hidden;
                }
                return d;
            }
            catch (Exception)
            {
                return DataDir;
            }
        }

        public string ResumePath(Torrent t)
        {
            return Path.Combine(MetaDir(t), t.Hex + ".resume");
        }

        public string TorrentFilePath(Torrent t)
        {
            return Path.Combine(MetaDir(t), t.Hex + ".torrent");
        }

        public string LegacyTorrentFilePath(Torrent t)
        {
            return Path.Combine(TorrentDir, t.Hex + ".torrent");
        }

        public void RaiseCompleted(Torrent t)
        {
            Action<Torrent> h = Completed;
            if (h != null) h(t);
        }

        public Torrent AddFile(byte[] data, string savePath, bool paused)
        {
            TorrentMeta meta = TorrentMeta.Parse(data);
            Torrent t;
            lock (lk)
            {
                Torrent existing = Find(meta.InfoHash);
                if (existing != null)
                {
                    existing.AddTrackers(meta.Trackers);
                    throw new InvalidOperationException("duplicate");
                }
                t = new Torrent(this, meta.InfoHash, savePath);
                t.SetMeta(meta);
                t.UserPaused = paused;
                torrents.Add(t);
            }
            SaveTorrentFile(t);
            SaveSession();
            if (!paused) t.Resume();
            return t;
        }

        public Torrent AddMagnet(MagnetLink ml, string savePath, bool paused)
        {
            Torrent t;
            lock (lk)
            {
                Torrent existing = Find(ml.Hash);
                if (existing != null)
                {
                    existing.AddTrackers(ml.Trackers);
                    throw new InvalidOperationException("duplicate");
                }
                t = new Torrent(this, ml.Hash, savePath);
                if (!string.IsNullOrEmpty(ml.Name)) t.Name = ml.Name;
                t.MagnetTrackers.AddRange(ml.Trackers);
                t.AddTrackers(ml.Trackers);
                t.UserPaused = paused;
                torrents.Add(t);
            }
            SaveSession();
            if (!paused) t.Resume();
            return t;
        }

        public void Remove(Torrent t, bool deleteFiles)
        {
            lock (lk) { torrents.Remove(t); }
            t.StopAndWait(6000);
            t.DeleteData(deleteFiles);
            SaveSession();
        }

        public void SaveTorrentFile(Torrent t)
        {
            try
            {
                TorrentMeta m = t.Meta;
                if (m == null || m.InfoRaw == null) return;
                MemoryStream ms = new MemoryStream();
                byte[] d = Encoding.ASCII.GetBytes("d");
                ms.Write(d, 0, 1);
                TrackerState[] ts = t.TrackerSnapshot();
                if (ts.Length > 0)
                {
                    List<object> tier = new List<object>();
                    foreach (TrackerState x in ts) tier.Add(x.Url);
                    List<object> tiers = new List<object>();
                    tiers.Add(tier);
                    byte[] key = Encoding.ASCII.GetBytes("13:announce-list");
                    ms.Write(key, 0, key.Length);
                    byte[] val = B.Encode(tiers);
                    ms.Write(val, 0, val.Length);
                }
                byte[] ik = Encoding.ASCII.GetBytes("4:info");
                ms.Write(ik, 0, ik.Length);
                ms.Write(m.InfoRaw, 0, m.InfoRaw.Length);
                byte[] e = Encoding.ASCII.GetBytes("e");
                ms.Write(e, 0, 1);
                File.WriteAllBytes(TorrentFilePath(t), ms.ToArray());
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------ session persistence

        string SessionPath { get { return Path.Combine(DataDir, "session.dat"); } }

        public void SaveSession()
        {
            lock (saveLock)
            {
                try
                {
                    List<object> list = new List<object>();
                    foreach (Torrent t in Snapshot())
                    {
                        Dictionary<string, object> d = new Dictionary<string, object>();
                        d["hash"] = t.Hex;
                        d["save"] = t.SavePath ?? "";
                        d["name"] = t.Name ?? "";
                        d["paused"] = t.UserPaused ? 1L : 0L;
                        d["added"] = t.AddedOn.Ticks;
                        d["completed"] = t.CompletedOn.Ticks;
                        d["down"] = t.DownloadedBytes;
                        d["up"] = t.UploadedBytes;
                        d["prio"] = (long)t.Priority;
                        if (t.FilePrio != null) d["fprio"] = t.FilePrio;
                        List<object> trs = new List<object>();
                        foreach (TrackerState x in t.TrackerSnapshot()) trs.Add(x.Url);
                        d["trackers"] = trs;
                        list.Add(d);
                    }
                    Dictionary<string, object> root = new Dictionary<string, object>();
                    root["v"] = 1L;
                    root["torrents"] = list;
                    byte[] data = B.Encode(root);
                    string tmp = SessionPath + ".tmp";
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(SessionPath)) File.Delete(SessionPath);
                    File.Move(tmp, SessionPath);
                }
                catch (Exception) { }
            }
        }

        public void LoadSession()
        {
            try
            {
                if (!File.Exists(SessionPath)) return;
                byte[] data = File.ReadAllBytes(SessionPath);
                Dictionary<string, object> root = B.Dict(new BDecoder(data).Read());
                List<object> list = B.AsList(B.Get(root, "torrents"));
                if (list == null) return;
                foreach (object o in list)
                {
                    try
                    {
                        Dictionary<string, object> d = B.Dict(o);
                        if (d == null) continue;
                        byte[] hash = Util.FromHex(B.Str(B.Get(d, "hash")));
                        if (hash == null || hash.Length != 20) continue;
                        string save = B.Str(B.Get(d, "save"));
                        if (string.IsNullOrEmpty(save)) save = Settings.DownloadDir;
                        Torrent t = new Torrent(this, hash, save);
                        string name = B.Str(B.Get(d, "name"));
                        if (!string.IsNullOrEmpty(name)) t.Name = name;
                        t.UserPaused = B.Int(B.Get(d, "paused"), 0) != 0;
                        long added = B.Int(B.Get(d, "added"), 0);
                        if (added > 0) t.AddedOn = new DateTime(added);
                        long comp = B.Int(B.Get(d, "completed"), 0);
                        if (comp > 0) t.CompletedOn = new DateTime(comp);
                        t.BaseDownloaded = B.Int(B.Get(d, "down"), 0);
                        t.BaseUploaded = B.Int(B.Get(d, "up"), 0);
                        long prio = B.Int(B.Get(d, "prio"), 1);
                        t.Priority = (int)Math.Max(0, Math.Min(2, prio));
                        t.SavedFilePrio = B.Bytes(B.Get(d, "fprio"));
                        List<string> trackers = new List<string>();
                        List<object> trs = B.AsList(B.Get(d, "trackers"));
                        if (trs != null)
                            foreach (object x in trs)
                            {
                                string u = B.Str(x);
                                if (!string.IsNullOrEmpty(u)) trackers.Add(u);
                            }
                        string tf = TorrentFilePath(t);
                        if (!File.Exists(tf))
                        {
                            string lf = LegacyTorrentFilePath(t);
                            if (File.Exists(lf)) tf = lf;
                        }
                        if (File.Exists(tf))
                        {
                            try
                            {
                                t.SetMeta(TorrentMeta.Parse(File.ReadAllBytes(tf)));
                            }
                            catch (Exception) { }
                        }
                        t.MagnetTrackers.AddRange(trackers);
                        t.AddTrackers(trackers);
                        lock (lk) { torrents.Add(t); }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        public void StartAll()
        {
            foreach (Torrent t in Snapshot())
                if (!t.UserPaused) t.Resume();
        }

        public void Shutdown()
        {
            ShuttingDown = true;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            try { if (listener6 != null) listener6.Stop(); } catch (Exception) { }
            Upnp.Stop();
            NatPmp.Stop();
            StopLpd();
            try { if (Dht != null) Dht.Stop(); } catch (Exception) { }
            try { if (Dht6 != null) Dht6.Stop(); } catch (Exception) { }
            try { if (Utp != null) Utp.Stop(); } catch (Exception) { }
            try { if (Utp6 != null) Utp6.Stop(); } catch (Exception) { }
            try { if (udp != null) udp.Close(); } catch (Exception) { }
            try { if (udp6 != null) udp6.Close(); } catch (Exception) { }
            Torrent[] all = Snapshot();
            foreach (Torrent t in all) t.Halt(5000);
            SaveSession();
            long t0 = Clock.Ms;
            while (PendingStops > 0 && Clock.Ms - t0 < 1500) Thread.Sleep(50);
        }
    }
}
