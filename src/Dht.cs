using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace TorrentLite
{
    public class DhtNode
    {
        public byte[] Id;
        public IPEndPoint EP;
        public long LastSeen;
        public int Fails;
    }

    /// <summary>
    /// Mainline DHT (BEP 5): finds peers without a tracker, answers other nodes and announces our torrents.
    /// One instance per address family (IPv4 and IPv6, BEP 32), each with its own routing table. Node ids are
    /// derived from the external address and the ids of other nodes are checked the same way (BEP 42).
    /// Runs on the same port number as the TCP listener.
    /// </summary>
    public class Dht
    {
        class Pending
        {
            public IPEndPoint Ep;
            public long Sent;
            public Action<Dictionary<string, object>, IPEndPoint> OnReply;
            public Action OnTimeout;
        }

        const int MaxNodes = 1500;

        readonly Engine eng;
        readonly bool v6;
        readonly AddressFamily fam;
        readonly string nodesKey;
        Socket sock;
        readonly byte[] myId = new byte[20];
        readonly Dictionary<string, int> ipVotes = new Dictionary<string, int>();
        readonly HashSet<string> voters = new HashSet<string>();
        IPAddress extIp;
        static uint[] crcTable;
        volatile bool strictIds = true;     // BEP 42 checks; relaxed when the network gives us too few nodes
        long startedAt;
        readonly Dictionary<string, DhtNode> table = new Dictionary<string, DhtNode>();
        readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>();
        readonly Dictionary<string, List<byte[]>> store = new Dictionary<string, List<byte[]>>();
        readonly object lk = new object();
        readonly Random rnd = new Random();
        volatile bool stop;
        ushort nextTid;
        byte[] secretNow = new byte[8];
        byte[] secretOld = new byte[8];
        long lastSecret;
        long lastSave;
        long lastExpand;
        string stateFile;

        static readonly string[] RouterHosts = { "router.bittorrent.com", "router.utorrent.com", "dht.transmissionbt.com", "dht.libtorrent.org", "router.silotis.us", "dht.aelitis.com" };
        static readonly int[] RouterPorts = { 6881, 6881, 6881, 25401, 6881, 6881 };

        public Dht(Engine e, bool ipv6)
        {
            eng = e;
            v6 = ipv6;
            fam = ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            nodesKey = ipv6 ? "nodes6" : "nodes";
        }

        public int NodeCount
        {
            get
            {
                lock (lk)
                {
                    int c = 0;
                    foreach (DhtNode n in table.Values)
                        if (n.Fails < 2 && n.LastSeen > 0) c++;
                    return c;
                }
            }
        }

        int Rand(int n) { lock (rnd) { return rnd.Next(n); } }
        void RandBytes(byte[] b) { lock (rnd) { rnd.NextBytes(b); } }

        // ------------------------------------------------------------ lifecycle

        public void Start(Socket shared)
        {
            startedAt = Clock.Ms;
            stateFile = Path.Combine(eng.DataDir, v6 ? "dht6.dat" : "dht.dat");
            RandBytes(myId);
            RandBytes(secretNow);
            RandBytes(secretOld);
            LoadState();
            if (shared == null) return;
            sock = shared;      // the socket is owned by Engine, which also feeds our packets to HandlePacket

            Thread m = new Thread(MaintLoop, 256 * 1024);
            m.IsBackground = true;
            m.Name = "dht-maint";
            m.Start();
        }

        public void Stop()
        {
            stop = true;
            try { SaveState(); } catch (Exception) { }
            try { if (sock != null) sock.Close(); } catch (Exception) { }
        }

        void LoadState()
        {
            try
            {
                if (!File.Exists(stateFile)) return;
                using (FileStream fs = new FileStream(stateFile, FileMode.Open, FileAccess.Read))
                using (BinaryReader br = new BinaryReader(fs))
                {
                    byte[] id = br.ReadBytes(20);
                    if (id.Length != 20) return;
                    Buffer.BlockCopy(id, 0, myId, 0, 20);
                    int count = br.ReadInt32();
                    for (int i = 0; i < count && i < 500; i++)
                    {
                        byte[] nid = br.ReadBytes(20);
                        int alen = v6 ? 16 : 4;
                        byte[] ip = br.ReadBytes(alen);
                        int port = br.ReadUInt16();
                        if (nid.Length != 20 || ip.Length != alen) break;
                        AddNode(nid, new IPEndPoint(new IPAddress(ip), port), false);
                    }
                }
            }
            catch (Exception) { }
        }

        void SaveState()
        {
            if (stateFile == null) return;
            List<DhtNode> good = new List<DhtNode>();
            lock (lk)
            {
                foreach (DhtNode n in table.Values)
                    if (n.LastSeen > 0 && n.Fails == 0 && n.Id != null) good.Add(n);
            }
            good.Sort(delegate(DhtNode a, DhtNode b) { return b.LastSeen.CompareTo(a.LastSeen); });
            if (good.Count > 300) good.RemoveRange(300, good.Count - 300);
            try
            {
                using (FileStream fs = new FileStream(stateFile, FileMode.Create, FileAccess.Write))
                using (BinaryWriter bw = new BinaryWriter(fs))
                {
                    bw.Write(myId);
                    bw.Write(good.Count);
                    foreach (DhtNode n in good)
                    {
                        bw.Write(n.Id);
                        bw.Write(n.EP.Address.GetAddressBytes());
                        bw.Write((ushort)n.EP.Port);
                    }
                }
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------ routing table

        void AddNode(byte[] id, IPEndPoint ep, bool verified)
        {
            if (ep == null || ep.Port <= 0 || ep.AddressFamily != fam) return;
            if (Util.IsPrivateOrBad(ep.Address) || IPAddress.IsLoopback(ep.Address)) return;
            if (v6 && (ep.Address.IsIPv6LinkLocal || ep.Address.IsIPv6SiteLocal)) return;
            if (strictIds && !ValidNodeId(id, ep.Address)) return;       // BEP 42: the id has to match the address
            string key = ep.ToString();
            lock (lk)
            {
                DhtNode n;
                if (table.TryGetValue(key, out n))
                {
                    n.Id = id;
                    if (verified) { n.LastSeen = Clock.Ms; n.Fails = 0; }
                    return;
                }
                if (table.Count >= MaxNodes)
                {
                    if (!verified) return;
                    EvictOne();
                }
                n = new DhtNode();
                n.Id = id;
                n.EP = ep;
                n.LastSeen = verified ? Clock.Ms : 0;
                table[key] = n;
            }
        }

        void EvictOne()
        {
            string worst = null;
            int wf = -1;
            long wl = long.MaxValue;
            foreach (KeyValuePair<string, DhtNode> kv in table)
            {
                DhtNode n = kv.Value;
                if (n.Fails > wf || (n.Fails == wf && n.LastSeen < wl))
                {
                    worst = kv.Key;
                    wf = n.Fails;
                    wl = n.LastSeen;
                }
            }
            if (worst != null) table.Remove(worst);
        }

        void MarkFail(IPEndPoint ep)
        {
            if (ep == null) return;
            lock (lk)
            {
                DhtNode n;
                if (table.TryGetValue(ep.ToString(), out n)) n.Fails++;
            }
        }

        void PurgeDead()
        {
            lock (lk)
            {
                List<string> dead = null;
                foreach (KeyValuePair<string, DhtNode> kv in table)
                {
                    if (kv.Value.Fails >= 3)
                    {
                        if (dead == null) dead = new List<string>();
                        dead.Add(kv.Key);
                    }
                }
                if (dead != null)
                    foreach (string k in dead) table.Remove(k);
            }
        }

        static int CompareDist(byte[] a, byte[] b, byte[] target)
        {
            for (int i = 0; i < 20; i++)
            {
                int da = a[i] ^ target[i];
                int db = b[i] ^ target[i];
                if (da != db) return da < db ? -1 : 1;
            }
            return 0;
        }

        List<DhtNode> Closest(byte[] target, int n)
        {
            List<DhtNode> list = new List<DhtNode>();
            lock (lk)
            {
                foreach (DhtNode x in table.Values)
                    if (x.Fails < 2 && x.Id != null && x.LastSeen > 0) list.Add(x);
            }
            list.Sort(delegate(DhtNode a, DhtNode b) { return CompareDist(a.Id, b.Id, target); });
            if (list.Count > n) list.RemoveRange(n, list.Count - n);
            return list;
        }

        List<DhtNode> RandomNodes(int n)
        {
            List<DhtNode> all = new List<DhtNode>();
            lock (lk)
            {
                foreach (DhtNode x in table.Values)
                    if (x.Fails < 2) all.Add(x);
            }
            int take = Math.Min(n, all.Count);
            for (int i = 0; i < take; i++)
            {
                int j = i + Rand(all.Count - i);
                DhtNode tmp = all[i];
                all[i] = all[j];
                all[j] = tmp;
            }
            if (all.Count > take) all.RemoveRange(take, all.Count - take);
            return all;
        }

        static byte[] Compact(List<DhtNode> nodes)
        {
            MemoryStream ms = new MemoryStream();
            foreach (DhtNode n in nodes)
            {
                ms.Write(n.Id, 0, 20);
                byte[] ip = n.EP.Address.GetAddressBytes();
                ms.Write(ip, 0, ip.Length);
                ms.WriteByte((byte)(n.EP.Port >> 8));
                ms.WriteByte((byte)n.EP.Port);
            }
            return ms.ToArray();
        }

        List<DhtNode> ParseNodes(byte[] data)
        {
            List<DhtNode> list = new List<DhtNode>();
            if (data == null) return list;
            int alen = v6 ? 16 : 4;
            int stride = 20 + alen + 2;
            for (int i = 0; i + stride <= data.Length; i += stride)
            {
                DhtNode n = new DhtNode();
                n.Id = new byte[20];
                Buffer.BlockCopy(data, i, n.Id, 0, 20);
                byte[] ab = new byte[alen];
                Buffer.BlockCopy(data, i + 20, ab, 0, alen);
                n.EP = new IPEndPoint(new IPAddress(ab), Util.BE16(data, i + 20 + alen));
                list.Add(n);
            }
            return list;
        }

        // ------------------------------------------------------------ BEP 42: node ids tied to the IP address

        static uint Crc32c(byte[] d, int n)
        {
            if (crcTable == null)
            {
                uint[] t = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0x82F63B78u : c >> 1;
                    t[i] = c;
                }
                crcTable = t;
            }
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < n; i++) crc = crcTable[(crc ^ d[i]) & 0xFF] ^ (crc >> 8);
            return crc ^ 0xFFFFFFFFu;
        }

        static uint IdCrc(IPAddress ip, byte r)
        {
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                byte[] m4 = new byte[] { 0x03, 0x0F, 0x3F, 0xFF };
                byte[] v = new byte[4];
                for (int i = 0; i < 4; i++) v[i] = (byte)(b[i] & m4[i]);
                v[0] |= (byte)(r << 5);
                return Crc32c(v, 4);
            }
            byte[] m6 = new byte[] { 0x01, 0x03, 0x07, 0x0F, 0x1F, 0x3F, 0x7F, 0xFF };
            byte[] w = new byte[8];
            for (int i = 0; i < 8; i++) w[i] = (byte)(b[i] & m6[i]);
            w[0] |= (byte)(r << 5);
            return Crc32c(w, 8);
        }

        /// <summary>True when the id was derived from this address (local addresses are exempt).</summary>
        static bool ValidNodeId(byte[] id, IPAddress ip)
        {
            if (id == null || id.Length != 20 || ip == null) return false;
            if (Util.IsLanAddress(ip)) return true;
            uint crc = IdCrc(ip, (byte)(id[19] & 7));
            if (id[0] != (byte)(crc >> 24)) return false;
            if (id[1] != (byte)(crc >> 16)) return false;
            return (id[2] & 0xF8) == (int)((crc >> 8) & 0xF8);
        }

        void MakeCompliantId(IPAddress ip)
        {
            byte r = (byte)Rand(8);
            uint crc = IdCrc(ip, r);
            byte[] id = new byte[20];
            RandBytes(id);
            id[0] = (byte)(crc >> 24);
            id[1] = (byte)(crc >> 16);
            id[2] = (byte)(((crc >> 8) & 0xF8) | (uint)(id[2] & 0x07));
            id[19] = r;
            Buffer.BlockCopy(id, 0, myId, 0, 20);
        }

        static byte[] CompactEp(IPEndPoint ep)
        {
            byte[] ab = ep.Address.GetAddressBytes();
            byte[] r = new byte[ab.Length + 2];
            Buffer.BlockCopy(ab, 0, r, 0, ab.Length);
            r[ab.Length] = (byte)(ep.Port >> 8);
            r[ab.Length + 1] = (byte)ep.Port;
            return r;
        }

        /// <summary>
        /// Other nodes tell us which address they see us at (the "ip" key of a reply). Once several different
        /// nodes agree, our own node id is made to match that address (BEP 42).
        /// </summary>
        void VoteExternalIp(byte[] compact, IPEndPoint from)
        {
            if (compact == null || from == null) return;
            int alen = v6 ? 16 : 4;
            if (compact.Length != alen + 2) return;
            byte[] ab = new byte[alen];
            Buffer.BlockCopy(compact, 0, ab, 0, alen);
            IPAddress ip = new IPAddress(ab);
            if (Util.IsLanAddress(ip) || Util.IsPrivateOrBad(ip)) return;
            string key = ip.ToString();
            bool apply = false;
            lock (lk)
            {
                if (!voters.Add(from.Address.ToString())) return;
                int c;
                ipVotes.TryGetValue(key, out c);
                c++;
                ipVotes[key] = c;
                if (c >= 4 && (extIp == null || !extIp.Equals(ip)))
                {
                    extIp = ip;
                    apply = true;
                    ipVotes.Clear();
                    voters.Clear();
                }
                else if (voters.Count > 64)
                {
                    ipVotes.Clear();
                    voters.Clear();
                }
            }
            if (apply && !ValidNodeId(myId, ip)) MakeCompliantId(ip);
        }

        // ------------------------------------------------------------ network I/O

        void Send(IPEndPoint ep, byte[] data)
        {
            try { if (sock != null) sock.SendTo(data, ep); }
            catch (Exception) { }
        }

        void Query(IPEndPoint ep, string q, Dictionary<string, object> a,
            Action<Dictionary<string, object>, IPEndPoint> onReply, Action onTimeout)
        {
            if (sock == null || stop) return;
            a["id"] = myId;
            byte[] tid;
            lock (lk)
            {
                nextTid++;
                tid = new byte[] { (byte)(nextTid >> 8), (byte)nextTid };
                Pending p = new Pending();
                p.Ep = ep;
                p.Sent = Clock.Ms;
                p.OnReply = onReply;
                p.OnTimeout = onTimeout;
                pending[Util.Latin1(tid)] = p;
            }
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["t"] = tid;
            d["y"] = "q";
            d["q"] = q;
            d["a"] = a;
            Send(ep, B.Encode(d));
        }

        void Reply(IPEndPoint ep, byte[] tid, Dictionary<string, object> r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["t"] = tid;
            d["y"] = "r";
            d["r"] = r;
            d["ip"] = CompactEp(ep);
            Send(ep, B.Encode(d));
        }

        void Error(IPEndPoint ep, byte[] tid, long code, string msg)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["t"] = tid;
            d["y"] = "e";
            List<object> e = new List<object>();
            e.Add(code);
            e.Add(msg);
            d["e"] = e;
            Send(ep, B.Encode(d));
        }

        public void HandlePacket(byte[] buf, int n, IPEndPoint ep0)
        {
            Dictionary<string, object> d = B.Dict(new BDecoder(buf, 0, n).Read());
            if (d == null) return;
            string y = B.Str(B.Get(d, "y"));
            if (y == "r") HandleReply(d, ep0);
            else if (y == "q") HandleQuery(d, ep0);
            else if (y == "e")
            {
                byte[] t = B.Bytes(B.Get(d, "t"));
                if (t != null) lock (lk) { pending.Remove(Util.Latin1(t)); }
            }
        }

        void HandleReply(Dictionary<string, object> d, IPEndPoint ep0)
        {
            byte[] t = B.Bytes(B.Get(d, "t"));
            if (t == null) return;
            Pending p;
            lock (lk)
            {
                string key = Util.Latin1(t);
                if (!pending.TryGetValue(key, out p)) return;
                pending.Remove(key);
            }
            Dictionary<string, object> r = B.Dict(B.Get(d, "r"));
            if (r == null) return;
            byte[] id = B.Bytes(B.Get(r, "id"));
            if (id != null && id.Length == 20) AddNode(id, ep0, true);
            VoteExternalIp(B.Bytes(B.Get(d, "ip")), ep0);
            foreach (DhtNode n in ParseNodes(B.Bytes(B.Get(r, nodesKey))))
                AddNode(n.Id, n.EP, false);
            if (p.OnReply != null) p.OnReply(r, ep0);
        }

        // ------------------------------------------------------------ answering other nodes

        byte[] MakeToken(IPAddress ip, byte[] secret)
        {
            byte[] ib = ip.GetAddressBytes();
            byte[] buf = new byte[secret.Length + ib.Length];
            Buffer.BlockCopy(secret, 0, buf, 0, secret.Length);
            Buffer.BlockCopy(ib, 0, buf, secret.Length, ib.Length);
            byte[] h = Util.Sha1(buf, 0, buf.Length);
            byte[] tok = new byte[8];
            Buffer.BlockCopy(h, 0, tok, 0, 8);
            return tok;
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        void HandleQuery(Dictionary<string, object> d, IPEndPoint ep0)
        {
            byte[] t = B.Bytes(B.Get(d, "t"));
            string q = B.Str(B.Get(d, "q"));
            Dictionary<string, object> a = B.Dict(B.Get(d, "a"));
            if (t == null || q == null || a == null) return;
            byte[] id = B.Bytes(B.Get(a, "id"));
            if (id == null || id.Length != 20) return;
            AddNode(id, ep0, true);

            Dictionary<string, object> r = new Dictionary<string, object>();
            r["id"] = myId;
            if (q == "ping")
            {
                // nothing to add
            }
            else if (q == "find_node")
            {
                byte[] target = B.Bytes(B.Get(a, "target"));
                if (target == null || target.Length != 20) return;
                r[nodesKey] = Compact(Closest(target, 8));
            }
            else if (q == "get_peers")
            {
                byte[] ih = B.Bytes(B.Get(a, "info_hash"));
                if (ih == null || ih.Length != 20) return;
                r["token"] = MakeToken(ep0.Address, secretNow);
                List<byte[]> vals = null;
                lock (lk)
                {
                    List<byte[]> src;
                    if (store.TryGetValue(Util.Hex(ih), out src)) vals = new List<byte[]>(src);
                }
                if (vals != null && vals.Count > 0)
                {
                    List<object> vl = new List<object>();
                    foreach (byte[] v in vals) vl.Add(v);
                    r["values"] = vl;
                }
                else
                {
                    r[nodesKey] = Compact(Closest(ih, 8));
                }
            }
            else if (q == "announce_peer")
            {
                byte[] ih = B.Bytes(B.Get(a, "info_hash"));
                byte[] tok = B.Bytes(B.Get(a, "token"));
                if (ih == null || ih.Length != 20) return;
                if (!SameBytes(tok, MakeToken(ep0.Address, secretNow)) && !SameBytes(tok, MakeToken(ep0.Address, secretOld)))
                {
                    Error(ep0, t, 203, "Bad token");
                    return;
                }
                long implied = B.Int(B.Get(a, "implied_port"), 0);
                int port = implied != 0 ? ep0.Port : (int)B.Int(B.Get(a, "port"), 0);
                if (port > 0 && port < 65536 && ep0.AddressFamily == fam)
                {
                    byte[] ib = ep0.Address.GetAddressBytes();
                    byte[] compact = new byte[ib.Length + 2];
                    Buffer.BlockCopy(ib, 0, compact, 0, ib.Length);
                    compact[ib.Length] = (byte)(port >> 8);
                    compact[ib.Length + 1] = (byte)port;
                    lock (lk)
                    {
                        string key = Util.Hex(ih);
                        List<byte[]> list;
                        if (!store.TryGetValue(key, out list))
                        {
                            if (store.Count > 1000) store.Clear();
                            list = new List<byte[]>();
                            store[key] = list;
                        }
                        bool exists = false;
                        foreach (byte[] x in list)
                            if (SameBytes(x, compact)) { exists = true; break; }
                        if (!exists)
                        {
                            if (list.Count >= 100) list.RemoveAt(0);
                            list.Add(compact);
                        }
                    }
                }
            }
            else
            {
                Error(ep0, t, 204, "Method Unknown");
                return;
            }
            Reply(ep0, t, r);
        }

        // ------------------------------------------------------------ maintenance

        void MaintLoop()
        {
            Thread.Sleep(500);
            Bootstrap();
            lastExpand = Clock.Ms;
            while (!stop)
            {
                Thread.Sleep(1000);
                try { Tick(); }
                catch (Exception) { }
            }
        }

        void Tick()
        {
            long now = Clock.Ms;

            List<Pending> expired = null;
            lock (lk)
            {
                List<string> dead = null;
                foreach (KeyValuePair<string, Pending> kv in pending)
                {
                    if (now - kv.Value.Sent > 3000)
                    {
                        if (dead == null) dead = new List<string>();
                        dead.Add(kv.Key);
                    }
                }
                if (dead != null)
                {
                    expired = new List<Pending>();
                    foreach (string k in dead)
                    {
                        expired.Add(pending[k]);
                        pending.Remove(k);
                    }
                }
            }
            if (expired != null)
            {
                foreach (Pending p in expired)
                {
                    MarkFail(p.Ep);
                    if (p.OnTimeout != null) p.OnTimeout();
                }
            }

            if (now - lastSecret > 300000)
            {
                lastSecret = now;
                secretOld = secretNow;
                byte[] fresh = new byte[8];
                RandBytes(fresh);
                secretNow = fresh;
            }

            int count = NodeCount;
            if (strictIds && now - startedAt > 90000 && count < 20) strictIds = false;
            long interval = count < 300 ? 4000 : 90000;
            if (now - lastExpand > interval)
            {
                lastExpand = now;
                if (count == 0) Bootstrap();
                Expand();
            }
            if (now - lastSave > 600000)
            {
                lastSave = now;
                SaveState();
            }
            PurgeDead();
        }

        void Expand()
        {
            byte[] target = new byte[20];
            RandBytes(target);
            foreach (DhtNode n in RandomNodes(8))
            {
                Dictionary<string, object> a = new Dictionary<string, object>();
                a["target"] = target;
                Query(n.EP, "find_node", a, null, null);
            }
        }

        void Bootstrap()
        {
            for (int i = 0; i < RouterHosts.Length; i++)
            {
                string host = RouterHosts[i];
                int port = RouterPorts[i];
                ThreadPool.QueueUserWorkItem(delegate(object o)
                {
                    try
                    {
                        foreach (IPAddress ip in Dns.GetHostAddresses(host))
                        {
                            if (ip.AddressFamily != fam) continue;
                            Dictionary<string, object> a = new Dictionary<string, object>();
                            a["target"] = myId;
                            Query(new IPEndPoint(ip, port), "find_node", a, null, null);
                        }
                    }
                    catch (Exception) { }
                });
            }
        }

        // ------------------------------------------------------------ peer lookup for a torrent

        public void StartLookup(Torrent t)
        {
            if (sock == null || stop) return;
            ThreadPool.QueueUserWorkItem(delegate(object o)
            {
                try { Lookup(t); }
                catch (Exception) { }
            });
        }

        void Lookup(Torrent t)
        {
            byte[] target = t.InfoHash;
            List<DhtNode> shortlist = Closest(target, 24);
            if (shortlist.Count == 0) return;

            HashSet<string> queried = new HashSet<string>();
            Dictionary<string, byte[]> tokens = new Dictionary<string, byte[]>();
            List<IPEndPoint> found = new List<IPEndPoint>();
            object ll = new object();
            long deadline = Clock.Ms + 25000;
            int total = 0;

            for (int round = 0; round < 10 && Clock.Ms < deadline && !stop && !t.StopRequested && total < 90; round++)
            {
                List<DhtNode> pick = new List<DhtNode>();
                lock (ll)
                {
                    foreach (DhtNode cand in shortlist)
                    {
                        if (queried.Contains(cand.EP.ToString())) continue;
                        pick.Add(cand);
                        if (pick.Count >= 8) break;
                    }
                }
                if (pick.Count == 0) break;

                int outstanding = pick.Count;
                ManualResetEvent done = new ManualResetEvent(false);
                foreach (DhtNode node in pick)
                {
                    string key = node.EP.ToString();
                    lock (ll) { queried.Add(key); }
                    total++;
                    Dictionary<string, object> args = new Dictionary<string, object>();
                    args["info_hash"] = target;
                    Query(node.EP, "get_peers", args,
                        delegate(Dictionary<string, object> r, IPEndPoint rep)
                        {
                            lock (ll)
                            {
                                byte[] tok = B.Bytes(B.Get(r, "token"));
                                if (tok != null) tokens[key] = tok;
                                List<object> vals = B.AsList(B.Get(r, "values"));
                                if (vals != null)
                                {
                                    foreach (object val in vals)
                                    {
                                        byte[] v = val as byte[];
                                        if (v == null) continue;
                                        if (v.Length == 6)
                                        {
                                            int pt = Util.BE16(v, 4);
                                            if (pt > 0)
                                                found.Add(new IPEndPoint(new IPAddress(new byte[] { v[0], v[1], v[2], v[3] }), pt));
                                        }
                                        else if (v.Length == 18)
                                        {
                                            byte[] a16 = new byte[16];
                                            Buffer.BlockCopy(v, 0, a16, 0, 16);
                                            int pt6 = Util.BE16(v, 16);
                                            if (pt6 > 0) found.Add(new IPEndPoint(new IPAddress(a16), pt6));
                                        }
                                    }
                                }
                                foreach (DhtNode nn in ParseNodes(B.Bytes(B.Get(r, nodesKey))))
                                {
                                    string nk = nn.EP.ToString();
                                    bool known = false;
                                    foreach (DhtNode ex in shortlist)
                                        if (ex.EP.ToString() == nk) { known = true; break; }
                                    if (!known && nn.EP.Port > 0 && !IPAddress.IsLoopback(nn.EP.Address)
                                        && (!strictIds || ValidNodeId(nn.Id, nn.EP.Address))) shortlist.Add(nn);
                                }
                            }
                            if (Interlocked.Decrement(ref outstanding) == 0) done.Set();
                        },
                        delegate()
                        {
                            if (Interlocked.Decrement(ref outstanding) == 0) done.Set();
                        });
                }
                done.WaitOne(3500, false);

                List<IPEndPoint> batch;
                lock (ll)
                {
                    shortlist.Sort(delegate(DhtNode a, DhtNode b) { return CompareDist(a.Id, b.Id, target); });
                    if (shortlist.Count > 32) shortlist.RemoveRange(32, shortlist.Count - 32);
                    batch = new List<IPEndPoint>(found);
                    found.Clear();
                }
                if (batch.Count > 0)
                {
                    t.AddPeers(batch);
                    t.AddDhtPeers(batch.Count);
                }
            }

            // let the nodes closest to the torrent know that we have it
            TorrentMeta m = t.Meta;
            if (!stop && !t.StopRequested && (m == null || !m.Private))
            {
                int sent = 0;
                List<DhtNode> closest;
                lock (ll) { closest = new List<DhtNode>(shortlist); }
                foreach (DhtNode node in closest)
                {
                    byte[] tok;
                    lock (ll)
                    {
                        if (!tokens.TryGetValue(node.EP.ToString(), out tok)) continue;
                    }
                    Dictionary<string, object> args = new Dictionary<string, object>();
                    args["info_hash"] = target;
                    args["port"] = (long)eng.ListenPort;
                    args["token"] = tok;
                    args["implied_port"] = 0L;
                    Query(node.EP, "announce_peer", args, null, null);
                    if (++sent >= 8) break;
                }
            }
        }
    }
}
