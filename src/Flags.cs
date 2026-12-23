using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TorrentLite
{
    /// <summary>
    /// Looks up the country of a peer IP in the background (ip-api.com batch endpoint) and caches the result on disk.
    /// </summary>
    public static class GeoIp
    {
        static readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        static readonly Queue<string> queue = new Queue<string>();
        static readonly HashSet<string> queued = new HashSet<string>();
        static readonly object lk = new object();
        static string file;
        static Thread th;

        public static void Init(string dataDir)
        {
            file = Path.Combine(dataDir, "geoip.cache");
            try
            {
                if (!File.Exists(file)) return;
                foreach (string l in File.ReadAllLines(file))
                {
                    int c = l.IndexOf(',');
                    if (c > 0) cache[l.Substring(0, c)] = l.Substring(c + 1).Trim();
                }
            }
            catch (Exception) { }
        }

        static bool IsLocal(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return true;
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10 || b[0] == 0 || b[0] == 127) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
                return false;
            }
            if (b.Length == 16)
            {
                if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;
                if ((b[0] & 0xFE) == 0xFC) return true;
            }
            return false;
        }

        /// <summary>Starts the lookup early (when a peer is discovered) so the flag is ready by the time it is shown.</summary>
        public static void Prefetch(IPAddress ip)
        {
            Get(ip);
        }

        /// <summary>Two-letter country code, "--" when unknown/local, or null while the lookup is still pending.</summary>
        public static string Get(IPAddress ip)
        {
            if (ip == null || !Settings.ShowFlags) return null;
            string key = ip.ToString();
            lock (lk)
            {
                string cc;
                if (cache.TryGetValue(key, out cc)) return cc;
                if (IsLocal(ip))
                {
                    cache[key] = "--";
                    return "--";
                }
                if (queued.Add(key))
                {
                    if (queue.Count < 3000) queue.Enqueue(key);
                    if (th == null)
                    {
                        th = new Thread(Worker);
                        th.IsBackground = true;
                        th.Name = "geoip";
                        th.Start();
                    }
                    Monitor.Pulse(lk);
                }
                return null;
            }
        }

        static readonly Queue<long> sentTimes = new Queue<long>();

        /// <summary>The free service allows 15 batch requests per minute; use at most 12, but allow bursts.</summary>
        static void WaitRate()
        {
            while (true)
            {
                long now = Clock.Ms;
                while (sentTimes.Count > 0 && now - sentTimes.Peek() > 60000) sentTimes.Dequeue();
                if (sentTimes.Count < 12) return;
                long wait = sentTimes.Peek() + 60000 - now;
                Thread.Sleep((int)Math.Max(200, Math.Min(wait + 50, 5000)));
            }
        }

        static void Worker()
        {
            while (true)
            {
                lock (lk)
                {
                    while (queue.Count == 0) Monitor.Wait(lk);
                }
                Thread.Sleep(250);   // let a burst of newly found peers gather into one request
                List<string> batch = new List<string>();
                lock (lk)
                {
                    while (queue.Count > 0 && batch.Count < 100) batch.Add(queue.Dequeue());
                }
                if (batch.Count == 0) continue;
                WaitRate();
                bool ok = false;
                try { ok = Lookup(batch); }
                catch (Exception) { ok = false; }
                sentTimes.Enqueue(Clock.Ms);
                if (!ok)
                {
                    lock (lk) { foreach (string b in batch) queued.Remove(b); }
                    Thread.Sleep(60000);
                }
            }
        }

        static bool Lookup(List<string> batch)
        {
            StringBuilder body = new StringBuilder("[");
            for (int i = 0; i < batch.Count; i++)
            {
                if (i > 0) body.Append(',');
                body.Append('"').Append(batch[i]).Append('"');
            }
            body.Append(']');
            byte[] data = Encoding.UTF8.GetBytes(body.ToString());

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create("http://ip-api.com/batch?fields=query,countryCode");
            req.Method = "POST";
            req.ContentType = "application/json";
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.Proxy = null;
            req.KeepAlive = false;
            req.ContentLength = data.Length;
            using (Stream rs = req.GetRequestStream()) rs.Write(data, 0, data.Length);

            string resp;
            using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
            using (Stream st = r.GetResponseStream())
            using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
            {
                resp = sr.ReadToEnd();
            }

            Dictionary<string, string> got = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(resp, @"\{[^{}]*\}"))
            {
                Match q = Regex.Match(m.Value, "\"query\"\\s*:\\s*\"([^\"]+)\"");
                if (!q.Success) continue;
                Match c = Regex.Match(m.Value, "\"countryCode\"\\s*:\\s*\"([A-Za-z]{2})\"");
                got[q.Groups[1].Value] = c.Success ? c.Groups[1].Value.ToUpperInvariant() : "--";
            }
            if (got.Count == 0) return false;

            StringBuilder add = new StringBuilder();
            lock (lk)
            {
                foreach (string ip in batch)
                {
                    string cc;
                    if (!got.TryGetValue(ip, out cc)) cc = "--";
                    cache[ip] = cc;
                    queued.Remove(ip);
                    add.Append(ip).Append(',').Append(cc).Append(Environment.NewLine);
                }
            }
            try { if (file != null) File.AppendAllText(file, add.ToString()); }
            catch (Exception) { }
            return true;
        }
    }

    /// <summary>Draws small country flags. Windows has no flag emoji, so the common ones are painted from simple shapes.</summary>
    public static class FlagFactory
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();
        static readonly Dictionary<string, string> simple = new Dictionary<string, string>();

        static void A(string cc, string spec) { simple[cc] = spec; }

        static FlagFactory()
        {
            A("DE", "H:000000,DD0000,FFCE00");
            A("FR", "V:0055A4,FFFFFF,EF4135");
            A("IT", "V:009246,FFFFFF,CE2B37");
            A("ES", "H:AA151B*1,F1BF00*2,AA151B*1");
            A("RU", "H:FFFFFF,0039A6,D52B1E");
            A("NL", "H:AE1C28,FFFFFF,21468B");
            A("BE", "V:000000,FAE042,ED2939");
            A("PL", "H:FFFFFF,DC143C");
            A("UA", "H:0057B7,FFD700");
            A("RO", "V:002B7F,FCD116,CE1126");
            A("HU", "H:CD2A3E,FFFFFF,436F4D");
            A("AT", "H:ED2939,FFFFFF,ED2939");
            A("BG", "H:FFFFFF,00966E,D62612");
            A("RS", "H:C6363C,0C4076,FFFFFF");
            A("HR", "H:FF0000,FFFFFF,171796");
            A("SI", "H:FFFFFF,005DA4,ED1C24");
            A("SK", "H:FFFFFF,0B4EA2,EE1C25");
            A("LT", "H:FDB913,006A44,C1272D");
            A("LV", "H:9E3039*2,FFFFFF*1,9E3039*2");
            A("EE", "H:0072CE,000000,FFFFFF");
            A("IE", "V:169B62,FFFFFF,FF883E");
            A("LU", "H:ED2939,FFFFFF,00A1DE");
            A("MX", "V:006847,FFFFFF,CE1126");
            A("AR", "H:74ACDF,FFFFFF,74ACDF");
            A("CO", "H:FCD116*2,003893*1,CE1126*1");
            A("PE", "V:D91023,FFFFFF,D91023");
            A("VE", "H:FFCC00,00247D,CF142B");
            A("IN", "H:FF9933,FFFFFF,138808");
            A("ID", "H:FF0000,FFFFFF");
            A("TH", "H:A51931*1,F4F5F8*1,2D2A4A*2,F4F5F8*1,A51931*1");
            A("SG", "H:EF3340,FFFFFF");
            A("EG", "H:CE1126,FFFFFF,000000");
            A("IQ", "H:CE1126,FFFFFF,000000");
            A("SY", "H:CE1126,FFFFFF,000000");
            A("YE", "H:CE1126,FFFFFF,000000");
            A("IR", "H:239F40,FFFFFF,DA0000");
            A("AM", "H:D90012,0033A0,F2A800");
            A("AZ", "H:00B5E2,EF3340,509E2F");
            A("MD", "V:0046AE,FFD200,CC092F");
            A("NG", "V:008751,FFFFFF,008751");
            A("BY", "H:C8313E*2,4AA657*1");
            A("KZ", "H:00AFCA");
            A("BD", "H:006A4E");
            A("SA", "H:006C35");
            A("MA", "H:C1272D");
            A("DZ", "V:006233,FFFFFF");
            A("TN", "H:E70013");
            A("AL", "H:E41E20");
            A("MK", "H:D20000");
            A("BA", "H:002F6C");
            A("GH", "H:CE1126,FCD116,006B3F");
            A("ET", "H:078930,FCDD09,DA121A");
            A("KE", "H:000000,BB0000,006600");
            A("PK", "H:01411C");
            A("UZ", "H:1EB53A*1,FFFFFF*1,0099B5*1");
            A("JO", "H:000000,FFFFFF,007A3D");
            A("LB", "H:ED1C24*1,FFFFFF*2,ED1C24*1");
            A("CU", "H:002A8F*1,FFFFFF*1,002A8F*1,FFFFFF*1,002A8F*1");
            A("BO", "H:D52B1E,F9E300,007934");
            A("EC", "H:FFDD00*2,034EA2*1,ED1C24*1");
            A("PY", "H:D52B1E,FFFFFF,0038A8");
            A("UY", "H:FFFFFF,0038A8,FFFFFF,0038A8,FFFFFF");
            A("CR", "H:002B7F*1,FFFFFF*1,CE1126*2,FFFFFF*1,002B7F*1");
            A("DO", "H:002D62,CE1126");
            A("LK", "H:FFBE29");
            A("MM", "H:FECB00,34B233,EA2839");
            A("KH", "H:032EA1*1,E00025*2,032EA1*1");
            A("LA", "H:CE1126*1,002868*2,CE1126*1");
            A("MN", "V:C4272F,015197,C4272F");
        }

        public static Bitmap Get(string cc)
        {
            string key = cc ?? "??";
            lock (cache)
            {
                Bitmap b;
                if (!cache.TryGetValue(key, out b))
                {
                    b = Make(cc);
                    cache[key] = b;
                }
                return b;
            }
        }

        static Bitmap Make(string cc)
        {
            int w = Theme.S(22);
            int h = Theme.S(15);
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                RectangleF r = new RectangleF(0, 0, w, h);
                g.Clear(Color.Transparent);
                if (cc == null)
                {
                    Box(g, r, Rgb(Theme.Track), 0, 0, 1, 1);
                }
                else if (cc == "--" || !Draw(g, cc, r))
                {
                    Box(g, r, 0x6E6E6E, 0, 0, 1, 1);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (Pen p = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, Theme.Scale)))
                        g.DrawEllipse(p, w * 0.30f, h * 0.18f, w * 0.40f, h * 0.64f);
                }
                g.SmoothingMode = SmoothingMode.None;
                using (Pen p = new Pen(Color.FromArgb(70, 0, 0, 0)))
                    g.DrawRectangle(p, 0, 0, w - 1, h - 1);
            }
            return bmp;
        }

        // ------------------------------------------------------------------ drawing helpers (unit coordinates)

        static int Rgb(Color c) { return (c.R << 16) | (c.G << 8) | c.B; }
        static Color Col(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }
        static float PX(RectangleF r, float u) { return r.X + u * r.Width; }
        static float PY(RectangleF r, float v) { return r.Y + v * r.Height; }

        static void Box(Graphics g, RectangleF r, int rgb, float x, float y, float w, float h)
        {
            g.SmoothingMode = SmoothingMode.None;
            using (SolidBrush b = new SolidBrush(Col(rgb)))
                g.FillRectangle(b, PX(r, x), PY(r, y), w * r.Width, h * r.Height);
        }

        static void Disc(Graphics g, RectangleF r, int rgb, float cx, float cy, float rad)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float rr = rad * r.Height;
            using (SolidBrush b = new SolidBrush(Col(rgb)))
                g.FillEllipse(b, PX(r, cx) - rr, PY(r, cy) - rr, rr * 2, rr * 2);
        }

        static void Ring(Graphics g, RectangleF r, int rgb, float cx, float cy, float rad, float width)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float rr = rad * r.Height;
            using (Pen p = new Pen(Col(rgb), Math.Max(1f, width * r.Height)))
                g.DrawEllipse(p, PX(r, cx) - rr, PY(r, cy) - rr, rr * 2, rr * 2);
        }

        static void Star(Graphics g, RectangleF r, int rgb, float cx, float cy, float rad)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] p = new PointF[10];
            float R = rad * r.Height;
            for (int i = 0; i < 10; i++)
            {
                double a = (-90 + i * 36) * Math.PI / 180.0;
                float rr = (i % 2 == 0) ? R : R * 0.40f;
                p[i] = new PointF(PX(r, cx) + (float)Math.Cos(a) * rr, PY(r, cy) + (float)Math.Sin(a) * rr);
            }
            using (SolidBrush b = new SolidBrush(Col(rgb))) g.FillPolygon(b, p);
        }

        static void Poly(Graphics g, RectangleF r, int rgb, params float[] pts)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] p = new PointF[pts.Length / 2];
            for (int i = 0; i < p.Length; i++) p[i] = new PointF(PX(r, pts[i * 2]), PY(r, pts[i * 2 + 1]));
            using (SolidBrush b = new SolidBrush(Col(rgb))) g.FillPolygon(b, p);
        }

        static void Stripes(Graphics g, RectangleF r, string spec)
        {
            bool horizontal = spec[0] == 'H';
            string[] parts = spec.Substring(2).Split(',');
            int[] cols = new int[parts.Length];
            float[] wts = new float[parts.Length];
            float total = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                string[] kv = parts[i].Split('*');
                cols[i] = Convert.ToInt32(kv[0], 16);
                wts[i] = kv.Length > 1 ? float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture) : 1f;
                total += wts[i];
            }
            float pos = 0;
            for (int i = 0; i < cols.Length; i++)
            {
                float len = wts[i] / total;
                float end = (i == cols.Length - 1) ? 1f : pos + len;
                if (horizontal) Box(g, r, cols[i], 0, pos, 1, end - pos + 0.01f);
                else Box(g, r, cols[i], pos, 0, end - pos + 0.01f, 1);
                pos += len;
            }
        }

        static void Nordic(Graphics g, RectangleF r, int bg, int cross, int inner)
        {
            Box(g, r, bg, 0, 0, 1, 1);
            if (inner >= 0)
            {
                Box(g, r, cross, 0.27f, 0, 0.20f, 1);
                Box(g, r, cross, 0, 0.35f, 1, 0.30f);
                Box(g, r, inner, 0.32f, 0, 0.10f, 1);
                Box(g, r, inner, 0, 0.43f, 1, 0.14f);
            }
            else
            {
                Box(g, r, cross, 0.29f, 0, 0.14f, 1);
                Box(g, r, cross, 0, 0.40f, 1, 0.20f);
            }
        }

        static void Crescent(Graphics g, RectangleF r, int rgb, int bg, float cx, float cy, float rad)
        {
            Disc(g, r, rgb, cx, cy, rad);
            Disc(g, r, bg, cx + rad * 0.40f * r.Height / r.Width, cy, rad * 0.82f);
        }

        static bool Draw(Graphics g, string cc, RectangleF r)
        {
            string spec;
            if (simple.TryGetValue(cc, out spec))
            {
                Stripes(g, r, spec);
                switch (cc)
                {
                    case "AR": Disc(g, r, 0xF6B40E, 0.5f, 0.5f, 0.13f); break;
                    case "MX": Disc(g, r, 0x8C6B3A, 0.5f, 0.5f, 0.14f); break;
                    case "IN": Ring(g, r, 0x000080, 0.5f, 0.5f, 0.15f, 0.07f); break;
                    case "SG": Crescent(g, r, 0xFFFFFF, 0xEF3340, 0.22f, 0.27f, 0.20f); break;
                    case "KZ": Disc(g, r, 0xFEC50C, 0.5f, 0.5f, 0.2f); break;
                    case "BD": Disc(g, r, 0xF42A41, 0.45f, 0.5f, 0.28f); break;
                    case "SA": Box(g, r, 0xFFFFFF, 0.2f, 0.42f, 0.6f, 0.08f); break;
                    case "MA": Star(g, r, 0x006233, 0.5f, 0.52f, 0.26f); break;
                    case "DZ": Crescent(g, r, 0xD21034, 0xFFFFFF, 0.5f, 0.5f, 0.25f); Star(g, r, 0xD21034, 0.55f, 0.5f, 0.1f); break;
                    case "TN": Disc(g, r, 0xFFFFFF, 0.5f, 0.5f, 0.3f); Crescent(g, r, 0xE70013, 0xFFFFFF, 0.5f, 0.5f, 0.2f); break;
                    case "AL": Disc(g, r, 0x000000, 0.5f, 0.5f, 0.2f); break;
                    case "MK": Disc(g, r, 0xF8E92E, 0.5f, 0.5f, 0.2f); break;
                    case "BA": Poly(g, r, 0xF2C80F, 0.30f, 0f, 0.82f, 0f, 0.82f, 1f); break;
                    case "GH": Star(g, r, 0x000000, 0.5f, 0.52f, 0.2f); break;
                    case "PK": Box(g, r, 0xFFFFFF, 0, 0, 0.25f, 1); Disc(g, r, 0xFFFFFF, 0.62f, 0.5f, 0.2f); break;
                    case "BY": Box(g, r, 0xFFFFFF, 0, 0, 0.1f, 1); break;
                    case "CU": Poly(g, r, 0xCF142B, 0f, 0f, 0.45f, 0.5f, 0f, 1f); break;
                    case "CR": break;
                    case "ET": Disc(g, r, 0x0F47AF, 0.5f, 0.5f, 0.2f); break;
                    case "KE": Disc(g, r, 0xBB0000, 0.5f, 0.5f, 0.2f); break;
                    case "LK": Box(g, r, 0x8D2029, 0.28f, 0.05f, 0.67f, 0.9f); break;
                    case "MN": Disc(g, r, 0xF9CF02, 0.17f, 0.35f, 0.12f); break;
                }
                return true;
            }

            switch (cc)
            {
                case "TR":
                    Box(g, r, 0xE30A17, 0, 0, 1, 1);
                    Disc(g, r, 0xFFFFFF, 0.36f, 0.5f, 0.27f);
                    Disc(g, r, 0xE30A17, 0.43f, 0.5f, 0.22f);
                    Star(g, r, 0xFFFFFF, 0.55f, 0.5f, 0.13f);
                    return true;
                case "US":
                    for (int i = 0; i < 13; i++)
                        Box(g, r, (i % 2 == 0) ? 0xB22234 : 0xFFFFFF, 0, i / 13f, 1, 1f / 13f + 0.01f);
                    Box(g, r, 0x3C3B6E, 0, 0, 0.42f, 7f / 13f);
                    for (int row = 0; row < 3; row++)
                        for (int col = 0; col < 4; col++)
                            Disc(g, r, 0xFFFFFF, 0.06f + col * 0.095f, 0.10f + row * 0.15f, 0.035f);
                    return true;
                case "GB":
                    Box(g, r, 0x012169, 0, 0, 1, 1);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    GraphicsState st = g.Save();
                    g.SetClip(r);
                    using (Pen w1 = new Pen(Color.White, r.Height * 0.22f))
                    {
                        g.DrawLine(w1, r.Left, r.Top, r.Right, r.Bottom);
                        g.DrawLine(w1, r.Left, r.Bottom, r.Right, r.Top);
                    }
                    using (Pen r1 = new Pen(Col(0xC8102E), r.Height * 0.08f))
                    {
                        g.DrawLine(r1, r.Left, r.Top, r.Right, r.Bottom);
                        g.DrawLine(r1, r.Left, r.Bottom, r.Right, r.Top);
                    }
                    g.Restore(st);
                    Box(g, r, 0xFFFFFF, 0.5f - 0.115f, 0, 0.23f, 1);
                    Box(g, r, 0xFFFFFF, 0, 1f / 3f, 1, 1f / 3f);
                    Box(g, r, 0xC8102E, 0.5f - 0.07f, 0, 0.14f, 1);
                    Box(g, r, 0xC8102E, 0, 0.4f, 1, 0.2f);
                    return true;
                case "CA":
                    Stripes(g, r, "V:D52B1E*1,FFFFFF*2,D52B1E*1");
                    Poly(g, r, 0xD52B1E, 0.5f, 0.18f, 0.60f, 0.45f, 0.70f, 0.40f, 0.62f, 0.62f, 0.52f, 0.58f, 0.52f, 0.85f, 0.48f, 0.85f, 0.48f, 0.58f, 0.38f, 0.62f, 0.30f, 0.40f, 0.40f, 0.45f);
                    return true;
                case "SE": Nordic(g, r, 0x006AA7, 0xFECC00, -1); return true;
                case "DK": Nordic(g, r, 0xC8102E, 0xFFFFFF, -1); return true;
                case "FI": Nordic(g, r, 0xFFFFFF, 0x003580, -1); return true;
                case "NO": Nordic(g, r, 0xEF2B2D, 0xFFFFFF, 0x002868); return true;
                case "IS": Nordic(g, r, 0x02529C, 0xFFFFFF, 0xDC1E35); return true;
                case "CH":
                    Box(g, r, 0xDA291C, 0, 0, 1, 1);
                    Box(g, r, 0xFFFFFF, 0.42f, 0.2f, 0.16f, 0.6f);
                    Box(g, r, 0xFFFFFF, 0.32f, 0.38f, 0.36f, 0.24f);
                    return true;
                case "CZ":
                    Stripes(g, r, "H:FFFFFF,D7141A");
                    Poly(g, r, 0x11457E, 0f, 0f, 0.5f, 0.5f, 0f, 1f);
                    return true;
                case "PT":
                    Stripes(g, r, "V:006600*2,FF0000*3");
                    Disc(g, r, 0xFFCC00, 0.4f, 0.5f, 0.2f);
                    return true;
                case "GR":
                    for (int i = 0; i < 9; i++)
                        Box(g, r, (i % 2 == 0) ? 0x0D5EAF : 0xFFFFFF, 0, i / 9f, 1, 1f / 9f + 0.01f);
                    Box(g, r, 0x0D5EAF, 0, 0, 0.37f, 5f / 9f);
                    Box(g, r, 0xFFFFFF, 0.15f, 0, 0.07f, 5f / 9f);
                    Box(g, r, 0xFFFFFF, 0, 0.22f, 0.37f, 0.11f);
                    return true;
                case "BR":
                    Box(g, r, 0x009C3B, 0, 0, 1, 1);
                    Poly(g, r, 0xFFDF00, 0.5f, 0.1f, 0.92f, 0.5f, 0.5f, 0.9f, 0.08f, 0.5f);
                    Disc(g, r, 0x002776, 0.5f, 0.5f, 0.24f);
                    return true;
                case "CL":
                    Stripes(g, r, "H:FFFFFF,D52B1E");
                    Box(g, r, 0x0039A6, 0, 0, 0.34f, 0.5f);
                    Star(g, r, 0xFFFFFF, 0.17f, 0.25f, 0.17f);
                    return true;
                case "CN":
                    Box(g, r, 0xDE2910, 0, 0, 1, 1);
                    Star(g, r, 0xFFDE00, 0.18f, 0.30f, 0.26f);
                    Star(g, r, 0xFFDE00, 0.36f, 0.12f, 0.07f);
                    Star(g, r, 0xFFDE00, 0.42f, 0.24f, 0.07f);
                    Star(g, r, 0xFFDE00, 0.42f, 0.40f, 0.07f);
                    Star(g, r, 0xFFDE00, 0.36f, 0.52f, 0.07f);
                    return true;
                case "JP":
                    Box(g, r, 0xFFFFFF, 0, 0, 1, 1);
                    Disc(g, r, 0xBC002D, 0.5f, 0.5f, 0.3f);
                    return true;
                case "KR":
                    Box(g, r, 0xFFFFFF, 0, 0, 1, 1);
                    Disc(g, r, 0xCD2E3A, 0.5f, 0.5f, 0.27f);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (SolidBrush bb = new SolidBrush(Col(0x0047A0)))
                    {
                        float rr = 0.27f * r.Height;
                        g.FillPie(bb, PX(r, 0.5f) - rr, PY(r, 0.5f) - rr, rr * 2, rr * 2, 0, 180);
                    }
                    Box(g, r, 0x000000, 0.08f, 0.12f, 0.12f, 0.08f);
                    Box(g, r, 0x000000, 0.80f, 0.80f, 0.12f, 0.08f);
                    return true;
                case "VN":
                    Box(g, r, 0xDA251D, 0, 0, 1, 1);
                    Star(g, r, 0xFFFF00, 0.5f, 0.52f, 0.30f);
                    return true;
                case "PH":
                    Stripes(g, r, "H:0038A8,CE1126");
                    Poly(g, r, 0xFFFFFF, 0f, 0f, 0.5f, 0.5f, 0f, 1f);
                    Disc(g, r, 0xFCD116, 0.14f, 0.5f, 0.1f);
                    return true;
                case "MY":
                    for (int i = 0; i < 14; i++)
                        Box(g, r, (i % 2 == 0) ? 0xCC0001 : 0xFFFFFF, 0, i / 14f, 1, 1f / 14f + 0.01f);
                    Box(g, r, 0x010066, 0, 0, 0.5f, 8f / 14f);
                    Crescent(g, r, 0xFFCC00, 0x010066, 0.2f, 0.28f, 0.2f);
                    return true;
                case "AU":
                    Box(g, r, 0x012169, 0, 0, 1, 1);
                    Box(g, r, 0xFFFFFF, 0.2f, 0, 0.08f, 0.5f);
                    Box(g, r, 0xFFFFFF, 0, 0.21f, 0.48f, 0.08f);
                    Box(g, r, 0xC8102E, 0.22f, 0, 0.04f, 0.5f);
                    Box(g, r, 0xC8102E, 0, 0.23f, 0.48f, 0.04f);
                    Star(g, r, 0xFFFFFF, 0.24f, 0.78f, 0.14f);
                    Star(g, r, 0xFFFFFF, 0.72f, 0.2f, 0.07f);
                    Star(g, r, 0xFFFFFF, 0.82f, 0.45f, 0.07f);
                    Star(g, r, 0xFFFFFF, 0.72f, 0.75f, 0.07f);
                    Star(g, r, 0xFFFFFF, 0.62f, 0.45f, 0.07f);
                    return true;
                case "NZ":
                    Box(g, r, 0x00247D, 0, 0, 1, 1);
                    Box(g, r, 0xFFFFFF, 0.2f, 0, 0.08f, 0.5f);
                    Box(g, r, 0xFFFFFF, 0, 0.21f, 0.48f, 0.08f);
                    Box(g, r, 0xCC142B, 0.22f, 0, 0.04f, 0.5f);
                    Box(g, r, 0xCC142B, 0, 0.23f, 0.48f, 0.04f);
                    Star(g, r, 0xCC142B, 0.72f, 0.2f, 0.09f);
                    Star(g, r, 0xCC142B, 0.82f, 0.5f, 0.09f);
                    Star(g, r, 0xCC142B, 0.65f, 0.78f, 0.09f);
                    return true;
                case "ZA":
                    Stripes(g, r, "H:DE3831,002395");
                    Box(g, r, 0xFFFFFF, 0, 0.30f, 1, 0.40f);
                    Box(g, r, 0x007A4D, 0, 0.35f, 1, 0.30f);
                    Poly(g, r, 0x000000, 0f, 0.1f, 0.4f, 0.5f, 0f, 0.9f);
                    return true;
                case "IL":
                    Box(g, r, 0xFFFFFF, 0, 0, 1, 1);
                    Box(g, r, 0x0038B8, 0, 0.08f, 1, 0.14f);
                    Box(g, r, 0x0038B8, 0, 0.78f, 1, 0.14f);
                    Ring(g, r, 0x0038B8, 0.5f, 0.5f, 0.17f, 0.06f);
                    return true;
                case "AE":
                    Stripes(g, r, "H:00732F,FFFFFF,000000");
                    Box(g, r, 0xFF0000, 0, 0, 0.25f, 1);
                    return true;
                case "TW":
                    Box(g, r, 0xFE0000, 0, 0, 1, 1);
                    Box(g, r, 0x000095, 0, 0, 0.5f, 0.5f);
                    Disc(g, r, 0xFFFFFF, 0.25f, 0.25f, 0.17f);
                    return true;
                case "HK":
                    Box(g, r, 0xDE2910, 0, 0, 1, 1);
                    Disc(g, r, 0xFFFFFF, 0.5f, 0.5f, 0.28f);
                    return true;
                case "PA":
                    Box(g, r, 0xFFFFFF, 0, 0, 1, 1);
                    Box(g, r, 0xDA121A, 0.5f, 0, 0.5f, 0.5f);
                    Box(g, r, 0x072357, 0, 0.5f, 0.5f, 0.5f);
                    Star(g, r, 0x072357, 0.25f, 0.25f, 0.14f);
                    Star(g, r, 0xDA121A, 0.75f, 0.75f, 0.14f);
                    return true;
                case "GE":
                    Box(g, r, 0xFFFFFF, 0, 0, 1, 1);
                    Box(g, r, 0xD01C1F, 0.45f, 0, 0.1f, 1);
                    Box(g, r, 0xD01C1F, 0, 0.45f, 1, 0.1f);
                    return true;
                case "RU2":
                    return false;
            }
            return false;
        }
    }
}
