using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TorrentLite
{
    /// <summary>
    /// Local Peer Discovery (BEP 14): announces our torrents to the local network by multicast and listens for
    /// the announcements of other BitTorrent clients on the same network. Works on IPv4 and, when available, IPv6.
    /// </summary>
    public class Lpd
    {
        const int LpdPort = 6771;
        static readonly IPAddress Group4 = IPAddress.Parse("239.192.152.143");
        static readonly IPAddress Group6 = IPAddress.Parse("ff15::efc0:988f");

        readonly Engine eng;
        readonly string cookie;
        readonly List<Socket> socks = new List<Socket>();
        readonly object lk = new object();
        volatile bool stop;
        Thread announcer;

        public Lpd(Engine e)
        {
            eng = e;
            Random r = new Random();
            cookie = "tl" + r.Next(100000, 999999).ToString() + r.Next(100000, 999999).ToString();
        }

        public void Start()
        {
            Socket s4 = Open4();
            if (s4 != null) AddSocket(s4, false);
            if (Settings.Ipv6Enabled && Socket.OSSupportsIPv6)
            {
                Socket s6 = Open6();
                if (s6 != null) AddSocket(s6, true);
            }
            if (socks.Count == 0) return;
            announcer = new Thread(AnnounceLoop, 256 * 1024);
            announcer.IsBackground = true;
            announcer.Name = "lpd-announce";
            announcer.Start();
        }

        public void Stop()
        {
            stop = true;
            lock (lk)
            {
                foreach (Socket s in socks)
                {
                    try { s.Close(); } catch (Exception) { }
                }
                socks.Clear();
            }
        }

        void AddSocket(Socket s, bool v6)
        {
            lock (lk) { socks.Add(s); }
            Thread t = new Thread(delegate() { ReceiveLoop(s, v6); }, 128 * 1024);
            t.IsBackground = true;
            t.Name = v6 ? "lpd-recv6" : "lpd-recv4";
            t.Start();
        }

        // ------------------------------------------------------------ sockets

        static Socket Open4()
        {
            Socket s = null;
            try
            {
                s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                s.Bind(new IPEndPoint(IPAddress.Any, LpdPort));
                try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1); } catch (Exception) { }
                bool joined = false;
                foreach (IPAddress local in LocalAddresses(AddressFamily.InterNetwork))
                {
                    try
                    {
                        s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group4, local));
                        joined = true;
                    }
                    catch (Exception) { }
                }
                if (!joined)
                {
                    try { s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group4)); }
                    catch (Exception) { }
                }
                s.ReceiveTimeout = 2000;
                return s;
            }
            catch (Exception)
            {
                try { if (s != null) s.Close(); } catch (Exception) { }
                return null;
            }
        }

        static Socket Open6()
        {
            Socket s = null;
            try
            {
                s = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                try { s.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)27, true); } catch (Exception) { }
                s.Bind(new IPEndPoint(IPAddress.IPv6Any, LpdPort));
                try { s.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastTimeToLive, 1); } catch (Exception) { }
                bool joined = false;
                foreach (int idx in Ipv6Interfaces())
                {
                    try
                    {
                        s.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.AddMembership, new IPv6MulticastOption(Group6, idx));
                        joined = true;
                    }
                    catch (Exception) { }
                }
                if (!joined)
                {
                    s.Close();
                    return null;
                }
                s.ReceiveTimeout = 2000;
                return s;
            }
            catch (Exception)
            {
                try { if (s != null) s.Close(); } catch (Exception) { }
                return null;
            }
        }

        static List<IPAddress> LocalAddresses(AddressFamily fam)
        {
            List<IPAddress> r = new List<IPAddress>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (!ni.SupportsMulticast) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == fam) r.Add(ua.Address);
                }
            }
            catch (Exception) { }
            return r;
        }

        static List<int> Ipv6Interfaces()
        {
            List<int> r = new List<int>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (!ni.SupportsMulticast) continue;
                    IPv6InterfaceProperties p6 = ni.GetIPProperties().GetIPv6Properties();
                    if (p6 != null) r.Add(p6.Index);
                }
            }
            catch (Exception) { }
            return r;
        }

        // ------------------------------------------------------------ receive

        void ReceiveLoop(Socket s, bool v6)
        {
            byte[] buf = new byte[2048];
            while (!stop && !eng.ShuttingDown)
            {
                try
                {
                    EndPoint ep = new IPEndPoint(v6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    int n = s.ReceiveFrom(buf, ref ep);
                    if (n <= 0) continue;
                    Handle(Encoding.ASCII.GetString(buf, 0, n), (IPEndPoint)ep);
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException)
                {
                    if (stop) break;
                    Thread.Sleep(50);       // receive timeout or a transient error
                }
                catch (Exception) { }
            }
        }

        void Handle(string text, IPEndPoint from)
        {
            if (!text.StartsWith("BT-SEARCH", StringComparison.Ordinal)) return;
            int port = 0;
            string ck = null;
            List<string> hashes = new List<string>();
            string[] lines = text.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in lines)
            {
                string l = raw.Trim();
                int colon = l.IndexOf(':');
                if (colon <= 0) continue;
                string k = l.Substring(0, colon).Trim();
                string v = l.Substring(colon + 1).Trim();
                if (string.Equals(k, "Port", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out port);
                else if (string.Equals(k, "cookie", StringComparison.OrdinalIgnoreCase)) ck = v;
                else if (string.Equals(k, "Infohash", StringComparison.OrdinalIgnoreCase)) hashes.Add(v);
            }
            if (ck != null && ck == cookie) return;              // our own announcement
            if (port <= 0 || port > 65535 || hashes.Count == 0) return;
            IPAddress addr = Util.Unmap(from.Address);
            foreach (string h in hashes)
            {
                byte[] hash = Util.FromHex(h);
                if (hash == null || hash.Length != 20) continue;
                Torrent t = eng.Find(hash);
                if (t == null || !t.Running) continue;
                TorrentMeta m = t.Meta;
                if (m != null && m.Private) continue;
                List<IPEndPoint> one = new List<IPEndPoint>();
                one.Add(new IPEndPoint(addr, port));
                t.AddPeers(one);
            }
        }

        // ------------------------------------------------------------ announce

        void AnnounceLoop()
        {
            // first announcement shortly after start, then every 5 minutes
            long next = Clock.Ms + 4000;
            while (!stop && !eng.ShuttingDown)
            {
                Thread.Sleep(500);
                if (Clock.Ms < next) continue;
                next = Clock.Ms + 5 * 60 * 1000;
                try { AnnounceAll(); }
                catch (Exception) { }
            }
        }

        void AnnounceAll()
        {
            List<string> hexes = new List<string>();
            foreach (Torrent t in eng.Snapshot())
            {
                if (!t.Running) continue;
                TorrentMeta m = t.Meta;
                if (m != null && m.Private) continue;
                hexes.Add(t.Hex);
            }
            for (int i = 0; i < hexes.Count; i += 8)
            {
                int cnt = Math.Min(8, hexes.Count - i);
                SendBatch(hexes.GetRange(i, cnt));
            }
        }

        string Build(string host, List<string> hexes)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("BT-SEARCH * HTTP/1.1\r\n");
            sb.Append("Host: ").Append(host).Append("\r\n");
            sb.Append("Port: ").Append(eng.ListenPort).Append("\r\n");
            foreach (string h in hexes) sb.Append("Infohash: ").Append(h).Append("\r\n");
            sb.Append("cookie: ").Append(cookie).Append("\r\n");
            sb.Append("\r\n\r\n");
            return sb.ToString();
        }

        void SendBatch(List<string> hexes)
        {
            Socket[] all;
            lock (lk) { all = socks.ToArray(); }
            foreach (Socket s in all)
            {
                try
                {
                    if (s.AddressFamily == AddressFamily.InterNetwork)
                    {
                        byte[] data = Encoding.ASCII.GetBytes(Build("239.192.152.143:6771", hexes));
                        IPEndPoint dest = new IPEndPoint(Group4, LpdPort);
                        List<IPAddress> locals = LocalAddresses(AddressFamily.InterNetwork);
                        if (locals.Count == 0) s.SendTo(data, dest);
                        foreach (IPAddress local in locals)
                        {
                            try
                            {
                                s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                                s.SendTo(data, dest);
                            }
                            catch (Exception) { }
                        }
                    }
                    else
                    {
                        byte[] data = Encoding.ASCII.GetBytes(Build("[ff15::efc0:988f]:6771", hexes));
                        IPEndPoint dest = new IPEndPoint(Group6, LpdPort);
                        foreach (int idx in Ipv6Interfaces())
                        {
                            try
                            {
                                s.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, idx);
                                s.SendTo(data, dest);
                            }
                            catch (Exception) { }
                        }
                    }
                }
                catch (Exception) { }
            }
        }
    }
}
