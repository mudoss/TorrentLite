using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TorrentLite
{
    public enum TState { Paused, Checking, Metadata, Downloading, Seeding, Error }

    public struct BlockReq
    {
        public int Piece;
        public int Begin;
        public int Length;
    }

    class PieceProg
    {
        public int Index;
        public int Length;
        public int Blocks;
        public int Received;
        public byte[] Data;
        public byte[] State;      // 0 = missing, 1 = requested, 2 = received
        public long[] ReqTick;

        public int BlockLen(int b)
        {
            int start = b * Torrent.BlockSize;
            int rem = Length - start;
            return rem < Torrent.BlockSize ? rem : Torrent.BlockSize;
        }
    }

    public class TrackerState
    {
        public string Url;
        public int StatusCode;          // 0 not contacted, 1 working, 2 updating, 3 error
        public string Message = "";
        public int Seeders = -1;
        public int Leechers = -1;
        public int PeersLast;
        public long NextAnnounce;
        public volatile bool Busy;
        public bool Started;
        public bool PendingCompleted;
        public int Fails;
        public DateTime LastAnnounce = DateTime.MinValue;
    }

    public class Torrent
    {
        public const int BlockSize = 16384;
        public const int MaxUploadSlots = 30;
        const long MaxWriteQueue = 160L * 1024 * 1024;

        public readonly Engine Eng;
        public readonly byte[] InfoHash;
        public readonly string Hex;
        public string Name = "";
        public TorrentMeta Meta;
        public string SavePath;
        public volatile TState State = TState.Paused;
        public string ErrorText = "";
        public bool UserPaused = true;
        public DateTime AddedOn = DateTime.Now;
        public DateTime CompletedOn = DateTime.MinValue;
        public long BaseDownloaded;
        public long BaseUploaded;
        public double DownRate;
        public double UpRate;
        public volatile bool Ready;
        public bool[] Have;
        public long HashFails;
        public volatile int CheckDone;
        public int Priority = 1;               // between torrents: 0 low, 1 normal, 2 high
        public byte[] FilePrio;                // per file: 0 do not download, 1 low, 2 normal, 3 high
        public byte[] SavedFilePrio;           // read from the session before the metadata is known
        byte[] piecePrio;
        int wantedLeft;
        long wantedBytes;
        long wantedHaveBytes;
        volatile bool yielding;

        long dlSession;
        long ulSession;
        int haveCount;
        int[] avail;
        int unchoked;
        bool forceCheck;
        Storage store;

        readonly object lk = new object();
        readonly object trkLock = new object();
        readonly object stateLock = new object();
        long lastConstant;
        readonly Dictionary<int, PieceProg> prog = new Dictionary<int, PieceProg>();
        readonly List<PeerConnection> peers = new List<PeerConnection>();
        readonly Queue<IPEndPoint> candidates = new Queue<IPEndPoint>();
        readonly Dictionary<string, long> seen = new Dictionary<string, long>();
        readonly List<TrackerState> trackers = new List<TrackerState>();
        readonly List<string> magnetTrackers = new List<string>();
        readonly Random rnd = new Random();

        byte[] metaBuf;
        bool[] metaHave;
        long[] metaReq;

        // pieces being downloaded or waiting for the disk thread
        bool[] busy;
        int busyCount;
        int maxInProgress = 64;
        readonly Queue<PieceProg> wq = new Queue<PieceProg>();
        long wqBytes;
        bool wstop;
        Thread writer;
        readonly Stack<byte[]> pool = new Stack<byte[]>();

        Thread loop;
        volatile bool stop;
        readonly ManualResetEvent wake = new ManualResetEvent(false);
        long lastRateT;
        long lastDl;
        long lastUl;
        long lastSave;
        long nextDht;
        long dhtPeers;

        public Torrent(Engine eng, byte[] hash, string savePath)
        {
            Eng = eng;
            InfoHash = hash;
            Hex = Util.Hex(hash);
            SavePath = savePath;
            Name = Hex;
        }

        // ------------------------------------------------------------ info

        public long DownloadedBytes { get { return BaseDownloaded + Interlocked.Read(ref dlSession); } }
        public long UploadedBytes { get { return BaseUploaded + Interlocked.Read(ref ulSession); } }
        public long SessionDownloaded { get { return Interlocked.Read(ref dlSession); } }
        public long SessionUploaded { get { return Interlocked.Read(ref ulSession); } }
        public void AddDownloaded(int n) { Interlocked.Add(ref dlSession, n); }
        public void AddUploaded(int n) { Interlocked.Add(ref ulSession, n); }

        public long TotalSize { get { TorrentMeta m = Meta; return m == null ? 0 : m.TotalLength; } }

        public int HaveCount { get { return haveCount; } }

        /// <summary>Size of the files that are selected for download.</summary>
        public long SelectedSize
        {
            get { return (Have == null || piecePrio == null) ? TotalSize : wantedBytes; }
        }

        /// <summary>Bytes still missing from the selected files (what the trackers should be told).</summary>
        public long LeftBytes
        {
            get
            {
                if (Have == null || piecePrio == null) return Meta == null ? 1 : Meta.TotalLength;
                return Math.Max(0L, wantedBytes - wantedHaveBytes);
            }
        }

        public bool Yielding { get { return yielding; } }

        public bool WantsPiece(int i)
        {
            byte[] pp = piecePrio;
            return pp != null && i >= 0 && i < pp.Length && pp[i] > 0;
        }

        public bool Complete
        {
            get
            {
                TorrentMeta m = Meta;
                return m != null && Have != null && piecePrio != null && wantedLeft <= 0;
            }
        }

        public long CompletedBytes
        {
            get
            {
                TorrentMeta m = Meta;
                bool[] h = Have;
                if (m == null || h == null || h.Length != m.PieceCount) return 0;
                long b = (long)haveCount * m.PieceLength;
                if (h[m.PieceCount - 1]) b -= (m.PieceLength - m.PieceSize(m.PieceCount - 1));
                return b < 0 ? 0 : b;
            }
        }

        public double Progress
        {
            get
            {
                TorrentMeta m = Meta;
                if (m == null) return 0;
                if (State == TState.Checking && m.PieceCount > 0)
                    return Math.Min(1.0, (double)CheckDone / m.PieceCount);
                if (Have == null || piecePrio == null) return 0;
                long wb = wantedBytes;
                if (wb <= 0) return 1.0;
                return Math.Min(1.0, (double)wantedHaveBytes / wb);
            }
        }

        public double Ratio
        {
            get
            {
                long den = DownloadedBytes;
                if (den <= 0 && Complete) den = TotalSize;
                if (den <= 0) return 0;
                return (double)UploadedBytes / den;
            }
        }

        public long EtaSeconds
        {
            get
            {
                if (Meta == null || Complete || DownRate < 1) return -1;
                return (long)((wantedBytes - wantedHaveBytes) / DownRate);
            }
        }

        public int PeerCount { get { lock (lk) { return peers.Count; } } }

        public int SeedCount
        {
            get
            {
                TorrentMeta m = Meta;
                if (m == null) return 0;
                int c = 0;
                lock (lk)
                {
                    foreach (PeerConnection p in peers)
                        if (p.PeerHaveCount >= m.PieceCount) c++;
                }
                return c;
            }
        }

        public PeerConnection[] PeersSnapshot()
        {
            lock (lk) { return peers.ToArray(); }
        }

        public TrackerState[] TrackerSnapshot()
        {
            lock (trkLock) { return trackers.ToArray(); }
        }

        public List<string> MagnetTrackers { get { return magnetTrackers; } }

        /// <summary>Largest seeder count reported by any tracker, or -1.</summary>
        public int SwarmSeeds
        {
            get
            {
                int best = -1;
                foreach (TrackerState t in TrackerSnapshot())
                    if (t.Seeders > best) best = t.Seeders;
                return best;
            }
        }

        public int SwarmLeechers
        {
            get
            {
                int best = -1;
                foreach (TrackerState t in TrackerSnapshot())
                    if (t.Leechers > best) best = t.Leechers;
                return best;
            }
        }

        public string ContentPath
        {
            get
            {
                TorrentMeta m = Meta;
                if (m == null) return SavePath;
                string first = m.Files[0].Path;
                if (m.Multi)
                {
                    int idx = first.IndexOf(Path.DirectorySeparatorChar);
                    string top = idx > 0 ? first.Substring(0, idx) : first;
                    return Path.Combine(SavePath, top);
                }
                return Path.Combine(SavePath, first);
            }
        }

        public string MagnetUri()
        {
            StringBuilder sb = new StringBuilder("magnet:?xt=urn:btih:" + Hex);
            sb.Append("&dn=").Append(Uri.EscapeDataString(Name));
            foreach (TrackerState t in TrackerSnapshot())
                sb.Append("&tr=").Append(Uri.EscapeDataString(t.Url));
            return sb.ToString();
        }

        public long[] FileProgress()
        {
            TorrentMeta m = Meta;
            bool[] h = Have;
            if (m == null || h == null || h.Length != m.PieceCount) return null;
            long[] r = new long[m.Files.Count];
            for (int i = 0; i < m.Files.Count; i++)
            {
                FileEntry f = m.Files[i];
                if (f.Length == 0) continue;
                long start = f.Offset;
                long endp = f.Offset + f.Length;
                int a = (int)(start / m.PieceLength);
                int b = (int)((endp - 1) / m.PieceLength);
                long sum = 0;
                for (int pi = a; pi <= b && pi < h.Length; pi++)
                {
                    if (!h[pi]) continue;
                    long ps = (long)pi * m.PieceLength;
                    long pe = ps + m.PieceSize(pi);
                    long s = Math.Max(ps, start);
                    long e = Math.Min(pe, endp);
                    if (e > s) sum += e - s;
                }
                r[i] = sum;
            }
            return r;
        }

        // ------------------------------------------------------------ setup

        public void SetMeta(TorrentMeta m)
        {
            byte[] fp = new byte[m.Files.Count];
            for (int i = 0; i < fp.Length; i++) fp[i] = 2;
            if (SavedFilePrio != null && SavedFilePrio.Length == fp.Length)
                Buffer.BlockCopy(SavedFilePrio, 0, fp, 0, fp.Length);
            FilePrio = fp;
            Meta = m;
            Name = m.Name;
            AddTrackers(m.Trackers);
        }

        public void AddTrackers(IEnumerable<string> urls)
        {
            lock (trkLock)
            {
                foreach (string u in urls)
                {
                    if (string.IsNullOrEmpty(u)) continue;
                    bool exists = false;
                    foreach (TrackerState t in trackers)
                        if (t.Url == u) { exists = true; break; }
                    if (exists || trackers.Count >= 12) continue;
                    TrackerState ts = new TrackerState();
                    ts.Url = u;
                    trackers.Add(ts);
                }
            }
        }

        // ------------------------------------------------------------ lifecycle

        public bool Running
        {
            get { Thread t = loop; return t != null && t.IsAlive && !stop; }
        }

        public void Resume()
        {
            Thread old;
            lock (stateLock)
            {
                UserPaused = false;
                if (loop != null && loop.IsAlive && !stop) return;
                old = loop;
            }
            if (old != null && old.IsAlive) old.Join(5000);
            lock (stateLock)
            {
                if (loop != null && loop.IsAlive) return;
                stop = false;
                wake.Reset();
                ErrorText = "";
                // Fresh start after a pause: forget the "already tried" peers and ask trackers/DHT right away,
                // otherwise the peers handed out by the tracker are filtered out and the torrent sits idle.
                lock (lk) { seen.Clear(); candidates.Clear(); }
                foreach (TrackerState ts0 in TrackerSnapshot())
                {
                    ts0.Started = false;
                    ts0.Fails = 0;
                    ts0.NextAnnounce = 0;
                }
                nextDht = 0;
                State = Meta == null ? TState.Metadata : TState.Checking;
                loop = new Thread(Run, 512 * 1024);
                loop.IsBackground = true;
                loop.Name = "torrent-" + Hex.Substring(0, 6);
                loop.Start();
            }
        }

        public void Pause()
        {
            lock (stateLock)
            {
                UserPaused = true;
                stop = true;
                wake.Set();
                if (State != TState.Error) State = TState.Paused;
            }
        }

        public void StopAndWait(int ms)
        {
            Pause();
            Thread t = loop;
            if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(ms);
        }

        /// <summary>Stops the torrent without changing the user's paused/running intent (used at shutdown).</summary>
        public void Halt(int ms)
        {
            lock (stateLock)
            {
                stop = true;
                wake.Set();
            }
            Thread t = loop;
            if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(ms);
        }

        public void ForceRecheck()
        {
            StopAndWait(5000);
            forceCheck = true;
            try { File.Delete(Eng.ResumePath(this)); } catch (Exception) { }
            Resume();
        }

        public bool StopRequested { get { return stop; } }

        public void Wake() { wake.Set(); }

        public void Fail(string msg)
        {
            ErrorText = msg;
            State = TState.Error;
            stop = true;
            wake.Set();
        }

        void Run()
        {
            try
            {
                lastRateT = Clock.Ms;
                lastDl = Interlocked.Read(ref dlSession);
                lastUl = Interlocked.Read(ref ulSession);
                lastSave = Clock.Ms;
                while (!stop)
                {
                    if (!Ready && Meta != null)
                    {
                        if (!Prepare()) break;
                    }
                    Tick();
                    wake.WaitOne(1000, false);
                    wake.Reset();
                }
            }
            catch (Exception ex)
            {
                ErrorText = ex.Message;
                State = TState.Error;
            }
            finally
            {
                try { Cleanup(); } catch (Exception) { }
                if (State != TState.Error) State = TState.Paused;
                DownRate = 0;
                UpRate = 0;
            }
        }

        bool Prepare()
        {
            State = TState.Checking;
            CheckDone = 0;
            TorrentMeta m = Meta;
            int n = m.PieceCount;
            Storage st = new Storage(m, SavePath);
            store = st;
            bool[] h = new bool[n];
            int count = 0;
            bool loaded = false;
            if (!forceCheck) loaded = LoadResume(st, h, out count);
            forceCheck = false;
            if (!loaded)
            {
                count = 0;
                h = new bool[n];
                if (st.AnyExists())
                {
                    byte[] buf = new byte[m.PieceLength];
                    for (int i = 0; i < n; i++)
                    {
                        if (stop) return false;
                        int sz = m.PieceSize(i);
                        bool ok = false;
                        try
                        {
                            ok = st.Read((long)i * m.PieceLength, buf, 0, sz) && m.CheckHash(i, buf, sz);
                        }
                        catch (IOException) { ok = false; }
                        if (ok) { h[i] = true; count++; }
                        CheckDone = i + 1;
                    }
                }
            }
            if (stop) return false;
            lock (lk)
            {
                Have = h;
                haveCount = count;
                avail = new int[n];
                busy = new bool[n];
                busyCount = 0;
                Recompute();
                maxInProgress = Math.Max(24, Math.Min(1024, (int)(384L * 1024 * 1024 / m.PieceLength)));
                prog.Clear();
                unchoked = 0;
            }
            StartWriter();
            if (wantedLeft <= 0 && CompletedOn == DateTime.MinValue) CompletedOn = DateTime.Now;
            Ready = true;
            State = Complete ? TState.Seeding : TState.Downloading;
            Eng.SaveSession();
            return true;
        }

        void Tick()
        {
            long now = Clock.Ms;
            UpdateRates(now);
            yielding = Eng.HigherActive(this);
            if (Ready) State = Complete ? TState.Seeding : TState.Downloading;
            else if (Meta == null) State = TState.Metadata;
            if (Ready || Meta == null)
            {
                ConnectPeers();
                MaybeDht(now);
            }
            // constant seeding: nobody is connected, so ask trackers and DHT again every two minutes
            if (Settings.ConstantSeed && Complete && Ready && PeerCount < 3 && now - lastConstant > 120000)
            {
                lastConstant = now;
                ForceReannounce();
            }
            AnnounceTrackers(now);
            if (Ready && now - lastSave > 60000)
            {
                lastSave = now;
                SaveResume();
                Eng.SaveSession();
            }
        }

        public long DhtPeers { get { return Interlocked.Read(ref dhtPeers); } }

        public void AddDhtPeers(int n) { Interlocked.Add(ref dhtPeers, n); }

        void MaybeDht(long now)
        {
            Dht d = Eng.Dht;
            Dht d6 = Eng.Dht6;
            if ((d == null && d6 == null) || !Settings.DhtEnabled || now < nextDht) return;
            TorrentMeta m = Meta;
            if (m != null && m.Private) return;
            bool ready4 = d != null && d.NodeCount >= 8;       // routing table is still being built otherwise
            bool ready6 = d6 != null && d6.NodeCount >= 8;
            if (!ready4 && !ready6) return;
            nextDht = now + ((PeerCount < 15 && !Complete) ? 90000 : ((Settings.ConstantSeed && Complete) ? 180000 : 600000));
            if (ready4) d.StartLookup(this);
            if (ready6) d6.StartLookup(this);
        }

        void UpdateRates(long now)
        {
            double dt = (now - lastRateT) / 1000.0;
            if (dt < 0.5) return;
            long d = Interlocked.Read(ref dlSession);
            long u = Interlocked.Read(ref ulSession);
            double id = (d - lastDl) / dt;
            double iu = (u - lastUl) / dt;
            DownRate = DownRate * 0.65 + id * 0.35;
            UpRate = UpRate * 0.4 + iu * 0.6;
            if (DownRate < 1) DownRate = 0;
            if (UpRate < 1) UpRate = 0;
            lastDl = d;
            lastUl = u;
            lastRateT = now;
            PeerConnection[] ps = PeersSnapshot();
            foreach (PeerConnection p in ps) p.UpdateRates(dt);
        }

        void Cleanup()
        {
            PeerConnection[] ps = PeersSnapshot();
            foreach (PeerConnection p in ps) p.Disconnect();
            long t0 = Clock.Ms;
            while (Clock.Ms - t0 < 2000)
            {
                lock (lk) { if (peers.Count == 0) break; }
                Thread.Sleep(20);
            }
            StopWriter();
            SendStopped();
            if (Ready && store != null) SaveResume(true);
            if (store != null) store.CloseAll();
            lock (lk)
            {
                prog.Clear();
                candidates.Clear();
                seen.Clear();
                unchoked = 0;
                busyCount = 0;
                if (busy != null) Array.Clear(busy, 0, busy.Length);
            }
            Ready = false;
            Eng.SaveSession();
        }

        // ------------------------------------------------------------ resume data

        bool LoadResume(Storage st, bool[] h, out int count)
        {
            count = 0;
            try
            {
                string p = Eng.ResumePath(this);
                if (!File.Exists(p)) return false;
                int n = h.Length;
                using (FileStream fsr = new FileStream(p, FileMode.Open, FileAccess.Read))
                using (BinaryReader br = new BinaryReader(fsr))
                {
                    if (br.ReadInt32() != 0x31524C54) return false;
                    if (br.ReadInt32() != n) return false;
                    int bl = br.ReadInt32();
                    if (bl != (n + 7) / 8) return false;
                    byte[] bits = br.ReadBytes(bl);
                    if (bits.Length != bl) return false;
                    int fc = br.ReadInt32();
                    if (fc != Meta.Files.Count) return false;
                    for (int i = 0; i < fc; i++)
                    {
                        long len = br.ReadInt64();
                        long mt = br.ReadInt64();
                        long cl, cm;
                        st.Stat(i, out cl, out cm);
                        if (cl != len || cm != mt) return false;
                    }
                    int c = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if ((bits[i >> 3] & (0x80 >> (i & 7))) != 0) { h[i] = true; c++; }
                    }
                    count = c;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void SaveResume()
        {
            SaveResume(false);
        }

        /// <summary>
        /// Writes the resume file. While running (final == false) the files stay open and are only flushed, so a
        /// large download does not stall once a minute; the final save closes them like before.
        /// </summary>
        public void SaveResume(bool final)
        {
            Storage st = store;
            TorrentMeta m = Meta;
            bool[] h;
            lock (lk)
            {
                if (!Ready || st == null || m == null || Have == null) return;
                h = (bool[])Have.Clone();
            }
            try
            {
                if (final) st.CloseAll(); else st.FlushAll();
                string p = Eng.ResumePath(this);
                string tmp = p + ".tmp";
                using (FileStream fsw = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                using (BinaryWriter bw = new BinaryWriter(fsw))
                {
                    bw.Write(0x31524C54);
                    bw.Write(h.Length);
                    byte[] bits = new byte[(h.Length + 7) / 8];
                    for (int i = 0; i < h.Length; i++)
                        if (h[i]) bits[i >> 3] |= (byte)(0x80 >> (i & 7));
                    bw.Write(bits.Length);
                    bw.Write(bits);
                    bw.Write(m.Files.Count);
                    for (int i = 0; i < m.Files.Count; i++)
                    {
                        long len, mt;
                        st.Stat(i, out len, out mt);
                        bw.Write(len);
                        bw.Write(mt);
                    }
                }
                if (File.Exists(p)) File.Delete(p);
                File.Move(tmp, p);
            }
            catch (Exception) { }
        }

        public void DeleteData(bool deleteFiles)
        {
            try
            {
                if (deleteFiles && Meta != null)
                {
                    Storage st = store;
                    if (st == null) st = new Storage(Meta, SavePath);
                    st.DeleteFiles();
                }
            }
            catch (Exception) { }
            try { File.Delete(Eng.ResumePath(this)); } catch (Exception) { }
            try { File.Delete(Eng.TorrentFilePath(this)); } catch (Exception) { }
            try { File.Delete(Eng.LegacyTorrentFilePath(this)); } catch (Exception) { }
            try { Directory.Delete(Path.Combine(SavePath, ".TorrentLite")); } catch (Exception) { }   // only succeeds when empty
        }

        // ------------------------------------------------------------ peers

        public bool AddPeer(PeerConnection p)
        {
            if (p.Remote != null) GeoIp.Prefetch(p.Remote.Address);
            lock (lk)
            {
                if (peers.Count >= Settings.MaxPeers + 5) return false;
                if (Eng.PeerCount >= Settings.MaxPeersGlobal) return false;
                // Several peers may share one IP (same router, CGNAT, VPN): only the same ip:port is refused,
                // and a handful of connections per address at most.
                int sameIp = 0;
                foreach (PeerConnection q in peers)
                {
                    if (q.Remote != null && p.Remote != null && q.Remote.Address.Equals(p.Remote.Address))
                    {
                        if (q.Remote.Port == p.Remote.Port) return false;
                        sameIp++;
                        if (sameIp >= 4) return false;
                    }
                }
                peers.Add(p);
                Interlocked.Increment(ref Eng.PeerCount);
                return true;
            }
        }

        /// <summary>
        /// Records the remote peer id for a connection. False when another connection to the same peer already
        /// owns that id (the same client reached through an incoming and an outgoing connection).
        /// </summary>
        public bool ClaimPeerId(PeerConnection me, byte[] id)
        {
            lock (lk)
            {
                foreach (PeerConnection q in peers)
                {
                    if (q == me) continue;
                    byte[] o = q.PeerId;
                    if (o == null || o.Length != id.Length) continue;
                    bool same = true;
                    for (int i = 0; i < id.Length; i++)
                        if (o[i] != id[i]) { same = false; break; }
                    if (same) return false;
                }
                me.PeerId = id;
                return true;
            }
        }

        public void RemovePeer(PeerConnection p)
        {
            lock (lk)
            {
                if (peers.Remove(p)) Interlocked.Decrement(ref Eng.PeerCount);
            }
        }

        public void AddPeers(List<IPEndPoint> eps)
        {
            lock (lk)
            {
                long now = Clock.Ms;
                if (seen.Count > 5000) seen.Clear();
                foreach (IPEndPoint ep0 in eps)
                {
                    IPEndPoint ep = ep0;
                    if (ep.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        IPAddress plain = Util.Unmap(ep.Address);
                        if (plain.AddressFamily == AddressFamily.InterNetwork)
                        {
                            ep = new IPEndPoint(plain, ep0.Port);       // ::ffff:a.b.c.d is really an IPv4 peer
                        }
                        else
                        {
                            if (!Settings.Ipv6Enabled || !Socket.OSSupportsIPv6) continue;
                            byte[] b6 = ep.Address.GetAddressBytes();
                            if (b6[0] == 0xFE && (b6[1] & 0xC0) == 0x80 && ep.Address.ScopeId == 0) continue;   // link-local needs a scope
                        }
                    }
                    if (ep.Port <= 0 || Util.IsPrivateOrBad(ep.Address)) continue;
                    if (IPAddress.IsLoopback(ep.Address) && ep.Port == Eng.ListenPort) continue;
                    string key = ep.ToString();
                    long t;
                    long cool = (Settings.ConstantSeed && Complete) ? 90000 : 300000;   // seeding: retry unreachable peers sooner
                    if (seen.TryGetValue(key, out t) && now - t < cool) continue;
                    seen[key] = now;
                    GeoIp.Prefetch(ep.Address);
                    if (candidates.Count < 1000) candidates.Enqueue(ep);
                }
            }
        }

        void ConnectPeers()
        {
            int started = 0;
            while (started < 30 && !stop)
            {
                IPEndPoint ep;
                lock (lk)
                {
                    if (peers.Count >= Settings.MaxPeers || candidates.Count == 0) break;
                    if (Eng.PeerCount >= Settings.MaxPeersGlobal) break;
                    ep = candidates.Dequeue();
                }
                PeerConnection pc = new PeerConnection(this, ep);
                if (!AddPeer(pc)) continue;
                pc.Start();
                started++;
            }
        }

        public bool TryUnchoke()
        {
            lock (lk)
            {
                if (unchoked >= MaxUploadSlots) return false;
                unchoked++;
                return true;
            }
        }

        public void ReleaseUnchoke()
        {
            lock (lk) { if (unchoked > 0) unchoked--; }
        }

        public void AddAvail(int idx)
        {
            lock (lk)
            {
                if (avail != null && idx >= 0 && idx < avail.Length) avail[idx]++;
            }
        }

        public void RemoveAvail(bool[] had)
        {
            lock (lk)
            {
                if (avail == null || had == null) return;
                int n = Math.Min(avail.Length, had.Length);
                for (int i = 0; i < n; i++)
                    if (had[i] && avail[i] > 0) avail[i]--;
            }
        }

        public byte[] GetBitfield()
        {
            lock (lk)
            {
                if (Have == null) return null;
                byte[] bits = new byte[(Have.Length + 7) / 8];
                for (int i = 0; i < Have.Length; i++)
                    if (Have[i]) bits[i >> 3] |= (byte)(0x80 >> (i & 7));
                return haveCount > 0 ? bits : null;
            }
        }

        // ------------------------------------------------------------ piece scheduling

        public List<BlockReq> GetRequests(PeerConnection p, int max)
        {
            List<BlockReq> res = new List<BlockReq>();
            if (!Ready || p.PeerHave == null) return res;
            lock (lk)
            {
                if (Have == null || p.PeerHave.Length != Have.Length) return res;
                long now = Clock.Ms;
                int n = Meta.PieceCount;
                bool endgame = (wantedLeft - busyCount) <= 0;
                // pieces already in progress are served by priority: a "High" file gets the blocks first
                byte[] pri = piecePrio;
                List<PieceProg> order = new List<PieceProg>(prog.Values);
                if (pri != null && order.Count > 1)
                {
                    order.Sort(delegate(PieceProg x, PieceProg y)
                    {
                        int c = pri[y.Index].CompareTo(pri[x.Index]);
                        return c != 0 ? c : x.Index.CompareTo(y.Index);
                    });
                }
                // 1) in-progress pieces that are at least as important as the next piece we would start
                int cand = PickPiece(p);
                int candPrio = (cand >= 0 && pri != null) ? pri[cand] : -1;
                int ai = 0;
                for (; ai < order.Count; ai++)
                {
                    PieceProg pp = order[ai];
                    if (pri != null && pri[pp.Index] < candPrio) break;
                    if (res.Count >= max) break;
                    if (!p.PeerHave[pp.Index]) continue;
                    TakeBlocks(pp, p, res, max, now, endgame);
                }
                // 2) start new pieces (highest priority first)
                while (res.Count < max)
                {
                    int idx = PickPiece(p);
                    if (idx < 0) break;
                    if (prog.Count >= maxInProgress)
                    {
                        // the in-progress limit is full of lower priority pieces: a higher priority piece may still start
                        int minPrio = 255;
                        foreach (PieceProg q in order)
                            if (pri != null && pri[q.Index] < minPrio) minPrio = pri[q.Index];
                        if (pri == null || pri[idx] <= minPrio || prog.Count >= maxInProgress + 32) break;
                    }
                    PieceProg np = NewProg(idx);
                    prog[idx] = np;
                    busy[idx] = true;
                    busyCount++;
                    TakeBlocks(np, p, res, max, now, false);
                }
                // 3) whatever is left goes to the lower priority pieces that are already in progress
                for (int bi = ai; bi < order.Count && res.Count < max; bi++)
                {
                    PieceProg pq = order[bi];
                    if (!p.PeerHave[pq.Index]) continue;
                    TakeBlocks(pq, p, res, max, now, endgame);
                }
            }
            return res;
        }

        void TakeBlocks(PieceProg pp, PeerConnection p, List<BlockReq> res, int max, long now, bool endgame)
        {
            for (int b = 0; b < pp.Blocks && res.Count < max; b++)
            {
                byte st = pp.State[b];
                if (st == 2) continue;
                bool take = false;
                if (st == 0) take = true;
                else if (!p.HasOutstanding(pp.Index, b))
                {
                    if (endgame || now - pp.ReqTick[b] > 6000) take = true;
                }
                if (!take) continue;
                pp.State[b] = 1;
                pp.ReqTick[b] = now;
                BlockReq r;
                r.Piece = pp.Index;
                r.Begin = b * BlockSize;
                r.Length = pp.BlockLen(b);
                res.Add(r);
                p.AddOutstanding(pp.Index, b);
            }
        }

        int PickPiece(PeerConnection p)
        {
            int n = Have.Length;
            byte[] pp = piecePrio;
            int best = -1;
            int bestPrio = -1;
            int bestAvail = int.MaxValue;
            int cnt = 0;
            for (int i = 0; i < n; i++)
            {
                if (Have[i] || busy[i] || !p.PeerHave[i]) continue;
                int pr = pp[i];
                if (pr == 0) continue;
                int a = avail[i];
                // "High" files are fetched strictly in order (lowest piece first) so they finish one piece after another;
                // everything else keeps the rarest-first rule
                if (pr > bestPrio || (pr < 3 && pr == bestPrio && a < bestAvail))
                {
                    bestPrio = pr;
                    bestAvail = a;
                    best = i;
                    cnt = 1;
                }
                else if (pr < 3 && pr == bestPrio && a == bestAvail)
                {
                    cnt++;
                    if (rnd.Next(cnt) == 0) best = i;
                }
            }
            return best;
        }

        PieceProg NewProg(int idx)
        {
            PieceProg pp = new PieceProg();
            pp.Index = idx;
            pp.Length = Meta.PieceSize(idx);
            pp.Blocks = (pp.Length + BlockSize - 1) / BlockSize;
            byte[] data = null;
            if (pp.Length == Meta.PieceLength)
            {
                lock (pool) { if (pool.Count > 0) data = pool.Pop(); }
            }
            pp.Data = data ?? new byte[pp.Length];
            pp.State = new byte[pp.Blocks];
            pp.ReqTick = new long[pp.Blocks];
            return pp;
        }

        public void Release(List<long> keys)
        {
            if (keys == null || keys.Count == 0) return;
            lock (lk)
            {
                foreach (long k in keys)
                {
                    int piece = (int)(k / 4096);
                    int b = (int)(k % 4096);
                    PieceProg pp;
                    if (prog.TryGetValue(piece, out pp) && b < pp.Blocks && pp.State[b] == 1)
                        pp.State[b] = 0;
                }
            }
        }

        public void OnBlock(int piece, int begin, byte[] data, int off, int len)
        {
            PieceProg done = null;
            lock (lk)
            {
                PieceProg pp;
                if (!prog.TryGetValue(piece, out pp)) return;
                if (begin < 0 || begin % BlockSize != 0) return;
                int b = begin / BlockSize;
                if (b >= pp.Blocks || len != pp.BlockLen(b)) return;
                if (pp.State[b] == 2) return;
                Buffer.BlockCopy(data, off, pp.Data, begin, len);
                pp.State[b] = 2;
                pp.Received++;
                if (pp.Received >= pp.Blocks)
                {
                    prog.Remove(piece);
                    done = pp;
                }
            }
            AddDownloaded(len);
            if (done != null) QueueWrite(done);
        }

        // ------------------------------------------------------------ disk thread (hash + write)

        void StartWriter()
        {
            lock (wq)
            {
                wstop = false;
                wqBytes = 0;
                wq.Clear();
            }
            Thread t = new Thread(WriterLoop, 512 * 1024);
            t.IsBackground = true;
            t.Name = "writer-" + Hex.Substring(0, 6);
            writer = t;
            t.Start();
        }

        void StopWriter()
        {
            lock (wq)
            {
                wstop = true;
                Monitor.PulseAll(wq);
            }
            Thread t = writer;
            if (t != null && t.IsAlive && t != Thread.CurrentThread) t.Join(20000);
        }

        void QueueWrite(PieceProg pp)
        {
            lock (wq)
            {
                while (wqBytes > MaxWriteQueue && !wstop) Monitor.Wait(wq, 200);
                wq.Enqueue(pp);
                wqBytes += pp.Length;
                Monitor.PulseAll(wq);
            }
        }

        void WriterLoop()
        {
            while (true)
            {
                PieceProg pp;
                lock (wq)
                {
                    while (wq.Count == 0)
                    {
                        if (wstop) return;
                        Monitor.Wait(wq, 500);
                    }
                    pp = wq.Dequeue();
                    wqBytes -= pp.Length;
                    Monitor.PulseAll(wq);
                }
                try
                {
                    ProcessPiece(pp);
                }
                catch (Exception ex)
                {
                    Fail("Disk error: " + ex.Message);
                }
            }
        }

        void Recycle(byte[] d)
        {
            TorrentMeta m = Meta;
            if (m == null || d == null || d.Length != m.PieceLength) return;
            lock (pool)
            {
                if (pool.Count * (long)m.PieceLength < 128L * 1024 * 1024) pool.Push(d);
            }
        }

        void ProcessPiece(PieceProg pp)
        {
            TorrentMeta m = Meta;
            bool ok = m.CheckHash(pp.Index, pp.Data, pp.Length);
            string err = null;
            if (ok)
            {
                try
                {
                    store.Write((long)pp.Index * m.PieceLength, pp.Data, 0, pp.Length);
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.Message;
                }
            }
            PeerConnection[] ps = null;
            bool done = false;
            lock (lk)
            {
                if (busy != null && pp.Index < busy.Length && busy[pp.Index])
                {
                    busy[pp.Index] = false;
                    busyCount--;
                }
                if (ok)
                {
                    if (!Have[pp.Index])
                    {
                        Have[pp.Index] = true;
                        haveCount++;
                        if (piecePrio != null && piecePrio[pp.Index] > 0)
                        {
                            wantedLeft--;
                            wantedHaveBytes += pp.Length;
                            done = wantedLeft <= 0;
                        }
                    }
                    ps = peers.ToArray();
                }
            }
            Recycle(pp.Data);
            if (err != null) { Fail("Disk error: " + err); return; }
            if (!ok) { Interlocked.Increment(ref HashFails); return; }
            foreach (PeerConnection p in ps) p.QueueHave(pp.Index);
            if (done) OnComplete();
        }

        /// <summary>Rebuilds piece priorities and the "wanted" counters from the file priorities. Call with lk held.</summary>
        void Recompute()
        {
            TorrentMeta m = Meta;
            bool[] h = Have;
            if (m == null || h == null || FilePrio == null) return;
            int n = m.PieceCount;
            byte[] pp = new byte[n];
            for (int i = 0; i < m.Files.Count; i++)
            {
                byte pr = i < FilePrio.Length ? FilePrio[i] : (byte)2;
                FileEntry f = m.Files[i];
                if (pr == 0 || f.Length == 0) continue;
                int first = (int)(f.Offset / m.PieceLength);
                int last = (int)((f.Offset + f.Length - 1) / m.PieceLength);
                for (int pi = first; pi <= last && pi < n; pi++)
                    if (pp[pi] < pr) pp[pi] = pr;
            }
            int left = 0;
            long wb = 0, wh = 0;
            for (int i = 0; i < n; i++)
            {
                if (pp[i] == 0) continue;
                int sz = m.PieceSize(i);
                wb += sz;
                if (h[i]) wh += sz; else left++;
            }
            piecePrio = pp;
            wantedLeft = left;
            wantedBytes = wb;
            wantedHaveBytes = wh;
        }

        public void SetFilePrio(IList<int> indices, byte prio)
        {
            bool wasDone, nowDone;
            lock (lk)
            {
                if (Meta == null || FilePrio == null) return;
                wasDone = piecePrio != null && wantedLeft <= 0;
                foreach (int i in indices)
                    if (i >= 0 && i < FilePrio.Length) FilePrio[i] = prio;
                Recompute();
                nowDone = piecePrio != null && wantedLeft <= 0;
            }
            Eng.SaveSession();
            if (!wasDone && nowDone && Ready) OnComplete();
            wake.Set();
        }

        void OnComplete()
        {
            CompletedOn = DateTime.Now;
            lock (trkLock)
            {
                foreach (TrackerState t in trackers)
                    if (t.Started) t.PendingCompleted = true;
            }
            SaveResume();
            Eng.SaveSession();
            Eng.RaiseCompleted(this);
            wake.Set();
        }

        public bool ReadBlock(int piece, int begin, byte[] buf, int pos, int len)
        {
            Storage st = store;
            if (st == null || Meta == null) return false;
            try
            {
                return st.Read((long)piece * Meta.PieceLength + begin, buf, pos, len);
            }
            catch (IOException) { return false; }
        }

        // ------------------------------------------------------------ metadata (magnet)

        public bool SetMetaSize(int size)
        {
            lock (lk)
            {
                if (Meta != null) return false;
                if (size <= 0 || size > 16 * 1024 * 1024) return false;
                if (metaBuf == null || metaBuf.Length != size)
                {
                    metaBuf = new byte[size];
                    int pieces = (size + 16383) / 16384;
                    metaHave = new bool[pieces];
                    metaReq = new long[pieces];
                }
                return true;
            }
        }

        public int NextMetaPiece()
        {
            lock (lk)
            {
                if (Meta != null || metaBuf == null) return -1;
                long now = Clock.Ms;
                for (int i = 0; i < metaHave.Length; i++)
                {
                    if (!metaHave[i] && (metaReq[i] == 0 || now - metaReq[i] > 5000))
                    {
                        metaReq[i] = now;
                        return i;
                    }
                }
                return -1;
            }
        }

        public void OnMetaPiece(int idx, byte[] d, int off, int len)
        {
            byte[] info = null;
            lock (lk)
            {
                if (Meta != null || metaBuf == null) return;
                if (idx < 0 || idx >= metaHave.Length) return;
                int expect = idx == metaHave.Length - 1 ? metaBuf.Length - idx * 16384 : 16384;
                if (len != expect || metaHave[idx]) return;
                Buffer.BlockCopy(d, off, metaBuf, idx * 16384, len);
                metaHave[idx] = true;
                bool all = true;
                for (int i = 0; i < metaHave.Length; i++)
                    if (!metaHave[i]) { all = false; break; }
                if (all) info = metaBuf;
            }
            if (info == null) return;
            byte[] h = Util.Sha1(info, 0, info.Length);
            bool same = h.Length == InfoHash.Length;
            for (int i = 0; same && i < h.Length; i++)
                if (h[i] != InfoHash[i]) same = false;
            if (!same) { ResetMeta(); return; }
            try
            {
                TorrentMeta m = TorrentMeta.FromInfo(info, new List<string>(magnetTrackers));
                lock (lk)
                {
                    if (Meta != null) return;
                    SetMeta(m);
                }
                Eng.SaveTorrentFile(this);
                Eng.SaveSession();
                wake.Set();
            }
            catch (Exception)
            {
                ResetMeta();
            }
        }

        void ResetMeta()
        {
            lock (lk)
            {
                metaBuf = null;
                metaHave = null;
                metaReq = null;
            }
        }

        // ------------------------------------------------------------ trackers

        void AnnounceTrackers(long now)
        {
            TrackerState[] ts = TrackerSnapshot();
            foreach (TrackerState t in ts)
            {
                if (t.Busy || now < t.NextAnnounce) continue;
                t.Busy = true;
                if (t.StatusCode != 1) t.StatusCode = 2;
                string ev = !t.Started ? "started" : (t.PendingCompleted ? "completed" : "");
                TrackerState tt = t;
                string e2 = ev;
                ThreadPool.QueueUserWorkItem(delegate(object o) { DoAnnounce(tt, e2); });
            }
        }

        void DoAnnounce(TrackerState t, string ev)
        {
            try
            {
                TorrentMeta m = Meta;
                long left = m == null ? 1 : LeftBytes;
                AnnounceResult r = TrackerClient.Announce(t.Url, InfoHash, Eng.PeerId, Eng.ListenPort,
                    SessionUploaded, SessionDownloaded, left, ev);
                t.LastAnnounce = DateTime.Now;
                if (r.Error != null)
                {
                    t.StatusCode = 3;
                    t.Message = r.Error;
                    t.Fails++;
                    long back = 30000L << Math.Min(t.Fails, 5);
                    if (PeerCount == 0 && !Complete) back = Math.Min(back, 45000L);   // no peers yet: keep retrying quickly
                    t.NextAnnounce = Clock.Ms + Math.Min(back, 900000L);
                }
                else
                {
                    t.StatusCode = 1;
                    t.Message = "";
                    t.Started = true;
                    if (ev == "completed") t.PendingCompleted = false;
                    t.Fails = 0;
                    t.Seeders = r.Seeders;
                    t.Leechers = r.Leechers;
                    t.PeersLast = r.Peers.Count;
                    int iv = Math.Min(r.Interval, 1800);
                    if (PeerCount == 0 && !Complete) iv = Math.Min(iv, 60);
                    else if (PeerCount < 5 && !Complete) iv = Math.Min(iv, 60);
                    if (Complete) iv = Math.Min(iv, Settings.ConstantSeed ? 180 : 300);   // while seeding, look for new downloaders more often
                    t.NextAnnounce = Clock.Ms + iv * 1000L;
                    if (!stop) AddPeers(r.Peers);
                    wake.Set();
                }
            }
            catch (Exception ex)
            {
                t.StatusCode = 3;
                t.Message = ex.Message;
                t.Fails++;
                t.NextAnnounce = Clock.Ms + 60000;
            }
            finally
            {
                t.Busy = false;
            }
        }

        /// <summary>Contacts every tracker (and the DHT) right now, like qBittorrent's "Force reannounce".</summary>
        public void ForceReannounce()
        {
            foreach (TrackerState t in TrackerSnapshot())
            {
                t.Fails = 0;
                t.NextAnnounce = 0;
            }
            nextDht = 0;
            wake.Set();
        }

        void SendStopped()
        {
            TrackerState[] ts = TrackerSnapshot();
            foreach (TrackerState t in ts)
            {
                if (!t.Started) continue;
                t.Started = false;
                t.NextAnnounce = 0;
                TrackerState tt = t;
                Interlocked.Increment(ref Eng.PendingStops);
                ThreadPool.QueueUserWorkItem(delegate(object o)
                {
                    try
                    {
                        TorrentMeta m = Meta;
                        long left = m == null ? 1 : LeftBytes;
                        TrackerClient.Announce(tt.Url, InfoHash, Eng.PeerId, Eng.ListenPort,
                            SessionUploaded, SessionDownloaded, left, "stopped");
                    }
                    catch (Exception) { }
                    finally { Interlocked.Decrement(ref Eng.PendingStops); }
                });
            }
        }
    }
}
