using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace TorrentLite
{
    public class AnnounceResult
    {
        public List<IPEndPoint> Peers = new List<IPEndPoint>();
        public int Interval = 1800;
        public string Error;
        public int Seeders = -1;
        public int Leechers = -1;
    }

    public static class TrackerClient
    {
        static readonly Random rnd = new Random();

        public static AnnounceResult Announce(string url, byte[] infoHash, byte[] peerId, int port, long uploaded, long downloaded, long left, string ev)
        {
            AnnounceResult res = new AnnounceResult();
            try
            {
                string l = url.ToLowerInvariant();
                if (l.StartsWith("udp://")) AnnounceUdp(res, url, infoHash, peerId, port, uploaded, downloaded, left, ev);
                else AnnounceHttp(res, url, infoHash, peerId, port, uploaded, downloaded, left, ev);
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
            }
            return res;
        }

        static void AnnounceHttp(AnnounceResult res, string url, byte[] infoHash, byte[] peerId, int port, long up, long down, long left, string ev)
        {
            string sep = url.IndexOf('?') >= 0 ? "&" : "?";
            StringBuilder q = new StringBuilder();
            q.Append(url).Append(sep);
            q.Append("info_hash=").Append(Util.UrlEncode(infoHash));
            q.Append("&peer_id=").Append(Util.UrlEncode(peerId));
            q.Append("&port=").Append(port);
            q.Append("&uploaded=").Append(up);
            q.Append("&downloaded=").Append(down);
            q.Append("&left=").Append(left);
            q.Append("&compact=1&numwant=200");
            if (!string.IsNullOrEmpty(ev)) q.Append("&event=").Append(ev);

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(q.ToString());
            req.UserAgent = "TorrentLite/1.0";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.KeepAlive = false;
            req.Proxy = null;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            byte[] body;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (Stream st = resp.GetResponseStream())
            {
                MemoryStream ms = new MemoryStream();
                byte[] buf = new byte[8192];
                int r;
                while ((r = st.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, r);
                    if (ms.Length > 2 * 1024 * 1024) throw new IOException("response too large");
                }
                body = ms.ToArray();
            }
            Dictionary<string, object> d = B.Dict(new BDecoder(body).Read());
            if (d == null) throw new FormatException("bad tracker response");
            string fail = B.Str(B.Get(d, "failure reason"));
            if (fail != null) { res.Error = fail; return; }
            long iv = B.Int(B.Get(d, "interval"), 1800);
            long miv = B.Int(B.Get(d, "min interval"), 0);
            if (miv > iv) iv = miv;
            res.Interval = (int)Math.Max(60, Math.Min(iv, 7200));
            res.Seeders = (int)B.Int(B.Get(d, "complete"), -1);
            res.Leechers = (int)B.Int(B.Get(d, "incomplete"), -1);

            object peers = B.Get(d, "peers");
            byte[] pb = peers as byte[];
            if (pb != null)
            {
                for (int i = 0; i + 6 <= pb.Length; i += 6)
                {
                    IPAddress ip = new IPAddress(new byte[] { pb[i], pb[i + 1], pb[i + 2], pb[i + 3] });
                    int pt = Util.BE16(pb, i + 4);
                    if (pt > 0) res.Peers.Add(new IPEndPoint(ip, pt));
                }
            }
            else
            {
                List<object> pl = B.AsList(peers);
                if (pl != null)
                {
                    foreach (object o in pl)
                    {
                        Dictionary<string, object> pd = B.Dict(o);
                        if (pd == null) continue;
                        string ips = B.Str(B.Get(pd, "ip"));
                        long pt = B.Int(B.Get(pd, "port"), 0);
                        IPAddress ip;
                        if (ips != null && pt > 0 && pt < 65536 && IPAddress.TryParse(ips, out ip))
                            res.Peers.Add(new IPEndPoint(ip, (int)pt));
                    }
                }
            }
            byte[] p6 = B.Bytes(B.Get(d, "peers6"));
            if (p6 != null)
            {
                for (int i = 0; i + 18 <= p6.Length; i += 18)
                {
                    byte[] a = new byte[16];
                    Buffer.BlockCopy(p6, i, a, 0, 16);
                    int pt = Util.BE16(p6, i + 16);
                    if (pt > 0) res.Peers.Add(new IPEndPoint(new IPAddress(a), pt));
                }
            }
        }

        static void AnnounceUdp(AnnounceResult res, string url, byte[] infoHash, byte[] peerId, int port, long up, long down, long left, string ev)
        {
            Uri u = new Uri(url);
            if (u.Port <= 0) throw new IOException("missing tracker port");
            // prefer IPv4, fall back to IPv6 when the tracker host only has an IPv6 address
            IPAddress target = null;
            IPAddress[] addrs = Dns.GetHostAddresses(u.Host);
            foreach (IPAddress ad in addrs)
                if (ad.AddressFamily == AddressFamily.InterNetwork) { target = ad; break; }
            if (target == null && Settings.Ipv6Enabled)
            {
                foreach (IPAddress ad in addrs)
                    if (ad.AddressFamily == AddressFamily.InterNetworkV6) { target = ad; break; }
            }
            if (target == null) throw new IOException("tracker address not found");
            bool v6 = target.AddressFamily == AddressFamily.InterNetworkV6;
            using (UdpClient c = new UdpClient(target.AddressFamily))
            {
                c.Client.ReceiveTimeout = 8000;
                c.Client.SendTimeout = 8000;
                c.Connect(target, u.Port);
                IPEndPoint ep = new IPEndPoint(v6 ? IPAddress.IPv6Any : IPAddress.Any, 0);

                long connId = 0;
                bool ok = false;
                for (int attempt = 0; attempt < 2 && !ok; attempt++)
                {
                    int tid = rnd.Next();
                    byte[] req = new byte[16];
                    Util.PutBE64(req, 0, 0x41727101980L);
                    Util.PutBE32(req, 8, 0);
                    Util.PutBE32(req, 12, tid);
                    c.Send(req, 16);
                    try
                    {
                        byte[] r = c.Receive(ref ep);
                        if (r.Length >= 16 && Util.BE32(r, 0) == 0 && Util.BE32(r, 4) == tid)
                        {
                            connId = Util.BE64(r, 8);
                            ok = true;
                        }
                    }
                    catch (SocketException) { }
                }
                if (!ok) throw new IOException("tracker did not respond");

                int evCode = 0;
                if (ev == "completed") evCode = 1;
                else if (ev == "started") evCode = 2;
                else if (ev == "stopped") evCode = 3;

                int tid2 = rnd.Next();
                byte[] a = new byte[98];
                Util.PutBE64(a, 0, connId);
                Util.PutBE32(a, 8, 1);
                Util.PutBE32(a, 12, tid2);
                Buffer.BlockCopy(infoHash, 0, a, 16, 20);
                Buffer.BlockCopy(peerId, 0, a, 36, 20);
                Util.PutBE64(a, 56, down);
                Util.PutBE64(a, 64, left);
                Util.PutBE64(a, 72, up);
                Util.PutBE32(a, 80, evCode);
                Util.PutBE32(a, 84, 0);
                Util.PutBE32(a, 88, rnd.Next());
                Util.PutBE32(a, 92, -1);
                a[96] = (byte)(port >> 8);
                a[97] = (byte)port;

                byte[] resp = null;
                for (int attempt = 0; attempt < 2 && resp == null; attempt++)
                {
                    c.Send(a, a.Length);
                    try
                    {
                        byte[] r = c.Receive(ref ep);
                        if (r.Length >= 8 && Util.BE32(r, 4) == tid2) resp = r;
                    }
                    catch (SocketException) { }
                }
                if (resp == null) throw new IOException("tracker did not respond");
                int action = Util.BE32(resp, 0);
                if (action == 3)
                {
                    res.Error = Encoding.UTF8.GetString(resp, 8, resp.Length - 8);
                    return;
                }
                if (action != 1 || resp.Length < 20) throw new IOException("bad tracker response");
                res.Interval = Math.Max(60, Math.Min(Util.BE32(resp, 8), 7200));
                res.Leechers = Util.BE32(resp, 12);
                res.Seeders = Util.BE32(resp, 16);
                int stride = v6 ? 18 : 6;
                for (int i = 20; i + stride <= resp.Length; i += stride)
                {
                    byte[] ab = new byte[stride - 2];
                    Buffer.BlockCopy(resp, i, ab, 0, ab.Length);
                    int pt = Util.BE16(resp, i + ab.Length);
                    if (pt > 0) res.Peers.Add(new IPEndPoint(new IPAddress(ab), pt));
                }
            }
        }
    }
}
