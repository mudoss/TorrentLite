using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace TorrentLite
{
    public static class Clock
    {
        public static long Ms
        {
            get { return Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency; }
        }

        /// <summary>Microseconds on the same monotonic clock (used by uTP).</summary>
        public static long Us
        {
            get { return (long)(Stopwatch.GetTimestamp() * (1000000.0 / Stopwatch.Frequency)); }
        }
    }

    /// <summary>Everything TorrentLite stores should live on a data drive (D:), never on the Windows drive.</summary>
    public static class Drives
    {
        public static bool IsSystemDrive(string path)
        {
            try
            {
                string sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
                string r = Path.GetPathRoot(Path.GetFullPath(path));
                return string.Equals(sys, r, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>D: when it exists, otherwise the first fixed drive that is not the Windows drive; null if none.</summary>
        public static string DataDrive()
        {
            try
            {
                DriveInfo[] all = DriveInfo.GetDrives();
                foreach (DriveInfo d in all)
                {
                    if (d.Name.StartsWith("D", StringComparison.OrdinalIgnoreCase) && d.DriveType == DriveType.Fixed && d.IsReady && !IsSystemDrive(d.Name))
                        return d.Name;
                }
                foreach (DriveInfo d in all)
                {
                    if (d.DriveType == DriveType.Fixed && d.IsReady && !IsSystemDrive(d.Name))
                        return d.Name;
                }
            }
            catch (Exception) { }
            return null;
        }

        public static string DefaultDownloadDir()
        {
            string dd = DataDrive();
            if (dd != null) return dd;
            string up = Environment.GetEnvironmentVariable("USERPROFILE");
            if (string.IsNullOrEmpty(up)) up = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(up, "Downloads");
        }
    }

    public static class Util
    {
        [ThreadStatic]
        static SHA1 _sha;

        public static byte[] Sha1(byte[] data, int off, int len)
        {
            if (_sha == null) _sha = SHA1.Create();
            return _sha.ComputeHash(data, off, len);
        }

        public static int BE32(byte[] b, int o)
        {
            return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
        }

        public static int BE16(byte[] b, int o)
        {
            return (b[o] << 8) | b[o + 1];
        }

        public static long BE64(byte[] b, int o)
        {
            long hi = (uint)BE32(b, o);
            long lo = (uint)BE32(b, o + 4);
            return (hi << 32) | lo;
        }

        public static void PutBE32(byte[] b, int o, int v)
        {
            b[o] = (byte)(v >> 24);
            b[o + 1] = (byte)(v >> 16);
            b[o + 2] = (byte)(v >> 8);
            b[o + 3] = (byte)v;
        }

        public static void PutBE64(byte[] b, int o, long v)
        {
            PutBE32(b, o, (int)(v >> 32));
            PutBE32(b, o + 4, (int)(v & 0xFFFFFFFFL));
        }

        public static string Hex(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 2);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }

        public static byte[] FromHex(string s)
        {
            if (s == null || (s.Length % 2) != 0) return null;
            byte[] r = new byte[s.Length / 2];
            for (int i = 0; i < r.Length; i++)
            {
                int hi = HexVal(s[i * 2]);
                int lo = HexVal(s[i * 2 + 1]);
                if (hi < 0 || lo < 0) return null;
                r[i] = (byte)((hi << 4) | lo);
            }
            return r;
        }

        static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        public static byte[] FromBase32(string s)
        {
            if (s == null) return null;
            s = s.ToUpperInvariant();
            const string alpha = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
            List<byte> res = new List<byte>();
            int buffer = 0, bits = 0;
            for (int i = 0; i < s.Length; i++)
            {
                int v = alpha.IndexOf(s[i]);
                if (v < 0) return null;
                buffer = (buffer << 5) | v;
                bits += 5;
                if (bits >= 8)
                {
                    res.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                    bits -= 8;
                }
            }
            return res.ToArray();
        }

        public static string UrlEncode(byte[] b)
        {
            StringBuilder sb = new StringBuilder(b.Length * 3);
            for (int i = 0; i < b.Length; i++)
            {
                byte c = b[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-' || c == '.' || c == '_' || c == '~')
                    sb.Append((char)c);
                else
                    sb.Append('%').Append(c.ToString("X2"));
            }
            return sb.ToString();
        }

        public static string SafeName(string s)
        {
            if (s == null) s = "";
            char[] bad = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 32 || Array.IndexOf(bad, c) >= 0) sb.Append('_');
                else sb.Append(c);
            }
            string r = sb.ToString().Trim();
            while (r.EndsWith(".") || r.EndsWith(" ")) r = r.Substring(0, r.Length - 1) + "_";
            if (r.Length == 0 || r == "." || r == "..") r = "_";
            return r;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 0) bytes = 0;
            // abbreviations follow the UI language: KB/MB (Turkish) or KiB/MiB (English)
            string[] u = Loc.IsTr ? new string[] { "B", "KB", "MB", "GB", "TB", "PB" } : new string[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            if (i == 0) return ((long)v).ToString(CultureInfo.CurrentCulture) + " B";
            string f = v < 10 ? "0.00" : (v < 100 ? "0.0" : "0");
            return v.ToString(f, CultureInfo.CurrentCulture) + " " + u[i];
        }

        public static string FormatSpeed(double bps)
        {
            string per = Loc.IsTr ? "/sn" : "/s";
            if (bps < 1) return "0 B" + per;
            return FormatSize((long)bps) + per;
        }

        public static string FormatEta(long sec)
        {
            if (sec < 0 || sec > 8640000) return "\u221E";
            long d = sec / 86400; sec %= 86400;
            long h = sec / 3600; sec %= 3600;
            long m = sec / 60; long s = sec % 60;
            // day / hour / minute / second abbreviations follow the UI language
            bool tr = Loc.IsTr;
            string ud = tr ? "g" : "d";
            string uh = tr ? "sa" : "h";
            string um = tr ? "dk" : "m";
            string us = tr ? "sn" : "s";
            if (d > 0) return d + ud + " " + h + uh;
            if (h > 0) return h + uh + " " + m + um;
            if (m > 0) return m + um + " " + s + us;
            return s + us;
        }

        public static string FormatDate(DateTime dt)
        {
            if (dt == DateTime.MinValue) return "";
            return dt.ToString("g", CultureInfo.CurrentCulture);
        }

        public static string ClientName(byte[] id)
        {
            if (id == null || id.Length < 8) return "";
            if (id[0] == (byte)'-' && id[7] == (byte)'-')
            {
                string code = ((char)id[1]).ToString() + ((char)id[2]).ToString();
                string name;
                switch (code)
                {
                    case "qB": name = "qBittorrent"; break;
                    case "TR": name = "Transmission"; break;
                    case "UT": name = "\u00B5Torrent"; break;
                    case "UM": name = "\u00B5Torrent Mac"; break;
                    case "lt": case "LT": name = "libtorrent"; break;
                    case "DE": name = "Deluge"; break;
                    case "AZ": name = "Azureus"; break;
                    case "BT": name = "BitTorrent"; break;
                    case "TL": name = "TorrentLite"; break;
                    case "WW": case "WD": name = "WebTorrent"; break;
                    case "KT": name = "KTorrent"; break;
                    case "BI": name = "BiglyBT"; break;
                    case "FD": name = "Free Download Manager"; break;
                    case "LW": name = "LimeWire"; break;
                    default: name = code; break;
                }
                StringBuilder v = new StringBuilder();
                for (int i = 3; i < 7; i++)
                {
                    if (v.Length > 0) v.Append('.');
                    v.Append((char)id[i]);
                }
                return name + " " + v.ToString();
            }
            return "";
        }

        public static string Latin1(byte[] b)
        {
            return Encoding.GetEncoding(28591).GetString(b);
        }

        public static bool IsPrivateOrBad(IPAddress ip)
        {
            if (ip == null) return true;
            if (IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip)) return true;
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4 && b[0] >= 224) return true;      // multicast / broadcast / reserved
            if (b.Length == 16 && b[0] == 0xFF) return true;    // IPv6 multicast
            return false;
        }

        /// <summary>Turns an IPv4-mapped IPv6 address (::ffff:a.b.c.d) back into a plain IPv4 address.</summary>
        public static IPAddress Unmap(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetworkV6) return ip;
            byte[] b = ip.GetAddressBytes();
            for (int i = 0; i < 10; i++) if (b[i] != 0) return ip;
            if (b[10] != 0xFF || b[11] != 0xFF) return ip;
            return new IPAddress(new byte[] { b[12], b[13], b[14], b[15] });
        }

        /// <summary>True for loopback, private (LAN) and link-local addresses: never shared with other peers.</summary>
        public static bool IsLanAddress(IPAddress ip)
        {
            if (ip == null) return true;
            if (IPAddress.IsLoopback(ip)) return true;
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                if (b[0] == 10 || b[0] == 0 || b[0] == 127) return true;
                if (b[0] == 192 && b[1] == 168) return true;
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                if (b[0] == 169 && b[1] == 254) return true;
                return false;
            }
            if (b.Length == 16)
            {
                if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;
                if ((b[0] & 0xFE) == 0xFC) return true;
            }
            return false;
        }

        /// <summary>Sort key for an endpoint: numeric order of the address bytes, then the port.</summary>
        public static string AddrKey(IPEndPoint ep)
        {
            if (ep == null) return "";
            byte[] b = ep.Address.GetAddressBytes();
            StringBuilder sb = new StringBuilder();
            sb.Append(b.Length == 4 ? "4" : "6");
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            sb.Append(ep.Port.ToString("D5"));
            return sb.ToString();
        }
    }
}
