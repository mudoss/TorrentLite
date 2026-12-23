using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TorrentLite
{
    /// <summary>Bencode decoder. Values: long, byte[], List&lt;object&gt;, Dictionary&lt;string,object&gt;.</summary>
    public class BDecoder
    {
        readonly byte[] d;
        readonly int end;
        int p;
        int depth;

        public int InfoStart = -1;
        public int InfoEnd = -1;

        public int Pos { get { return p; } }

        public BDecoder(byte[] data, int start, int endPos)
        {
            d = data;
            p = start;
            end = endPos;
        }

        public BDecoder(byte[] data) : this(data, 0, data.Length)
        {
        }

        public object Read()
        {
            if (p >= end) throw new FormatException("unexpected end");
            byte c = d[p];
            if (c == (byte)'i')
            {
                p++;
                int q = p;
                while (q < end && d[q] != (byte)'e') q++;
                if (q >= end || q == p) throw new FormatException("bad integer");
                string s = Encoding.ASCII.GetString(d, p, q - p);
                long v;
                if (!long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v))
                    throw new FormatException("bad integer");
                p = q + 1;
                return v;
            }
            if (c == (byte)'l')
            {
                if (++depth > 48) throw new FormatException("too deep");
                p++;
                List<object> list = new List<object>();
                while (true)
                {
                    if (p >= end) throw new FormatException("unexpected end");
                    if (d[p] == (byte)'e') break;
                    list.Add(Read());
                }
                p++;
                depth--;
                return list;
            }
            if (c == (byte)'d')
            {
                if (++depth > 48) throw new FormatException("too deep");
                p++;
                Dictionary<string, object> map = new Dictionary<string, object>();
                while (true)
                {
                    if (p >= end) throw new FormatException("unexpected end");
                    if (d[p] == (byte)'e') break;
                    string key = Util.Latin1(ReadBytes());
                    int vs = p;
                    object val = Read();
                    if (depth == 1 && key == "info")
                    {
                        InfoStart = vs;
                        InfoEnd = p;
                    }
                    map[key] = val;
                }
                p++;
                depth--;
                return map;
            }
            if (c >= (byte)'0' && c <= (byte)'9') return ReadBytes();
            throw new FormatException("bad token");
        }

        byte[] ReadBytes()
        {
            long n = 0;
            int q = p;
            while (q < end && d[q] >= (byte)'0' && d[q] <= (byte)'9')
            {
                n = n * 10 + (d[q] - (byte)'0');
                if (n > int.MaxValue) throw new FormatException("bad length");
                q++;
            }
            if (q == p || q >= end || d[q] != (byte)':') throw new FormatException("bad string");
            q++;
            if (n > end - q) throw new FormatException("string too long");
            byte[] r = new byte[n];
            Buffer.BlockCopy(d, q, r, 0, (int)n);
            p = q + (int)n;
            return r;
        }
    }

    public static class B
    {
        public static Dictionary<string, object> Dict(object o) { return o as Dictionary<string, object>; }
        public static List<object> AsList(object o) { return o as List<object>; }
        public static byte[] Bytes(object o) { return o as byte[]; }

        public static object Get(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v)) return v;
            return null;
        }

        public static long Int(object o, long def)
        {
            if (o is long) return (long)o;
            return def;
        }

        public static string Str(object o)
        {
            byte[] b = o as byte[];
            if (b == null) return null;
            return Encoding.UTF8.GetString(b);
        }

        public static byte[] Encode(object o)
        {
            MemoryStream ms = new MemoryStream();
            Enc(ms, o);
            return ms.ToArray();
        }

        static void WriteAscii(Stream s, string t)
        {
            byte[] b = Encoding.ASCII.GetBytes(t);
            s.Write(b, 0, b.Length);
        }

        static void WriteBytes(Stream s, byte[] b)
        {
            WriteAscii(s, b.Length.ToString(CultureInfo.InvariantCulture) + ":");
            s.Write(b, 0, b.Length);
        }

        static void Enc(Stream s, object o)
        {
            if (o is long)
            {
                WriteAscii(s, "i" + ((long)o).ToString(CultureInfo.InvariantCulture) + "e");
            }
            else if (o is int)
            {
                WriteAscii(s, "i" + ((int)o).ToString(CultureInfo.InvariantCulture) + "e");
            }
            else if (o is byte[])
            {
                WriteBytes(s, (byte[])o);
            }
            else if (o is string)
            {
                WriteBytes(s, Encoding.UTF8.GetBytes((string)o));
            }
            else if (o is List<object>)
            {
                WriteAscii(s, "l");
                foreach (object x in (List<object>)o) Enc(s, x);
                WriteAscii(s, "e");
            }
            else if (o is Dictionary<string, object>)
            {
                Dictionary<string, object> m = (Dictionary<string, object>)o;
                List<string> keys = new List<string>(m.Keys);
                keys.Sort(string.CompareOrdinal);
                WriteAscii(s, "d");
                foreach (string k in keys)
                {
                    WriteBytes(s, Encoding.GetEncoding(28591).GetBytes(k));
                    Enc(s, m[k]);
                }
                WriteAscii(s, "e");
            }
            else
            {
                throw new ArgumentException("cannot encode " + (o == null ? "null" : o.GetType().Name));
            }
        }
    }
}
