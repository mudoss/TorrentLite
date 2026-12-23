using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TorrentLite
{
    public class FileEntry
    {
        public string Path;
        public long Length;
        public long Offset;
        public int Index;
    }

    public class MagnetLink
    {
        public byte[] Hash;
        public string Name;
        public List<string> Trackers = new List<string>();

        public static MagnetLink Parse(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            if (!s.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return null;
            MagnetLink m = new MagnetLink();
            string q = s.Substring(8);
            string[] parts = q.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).ToLowerInvariant();
                string val;
                try { val = Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' ')); }
                catch (Exception) { continue; }
                if (key == "xt" || key.StartsWith("xt."))
                {
                    if (val.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
                    {
                        string h = val.Substring(9);
                        byte[] hash = null;
                        if (h.Length == 40) hash = Util.FromHex(h);
                        else if (h.Length == 32) hash = Util.FromBase32(h);
                        if (hash != null && hash.Length == 20 && m.Hash == null) m.Hash = hash;
                    }
                }
                else if (key == "dn")
                {
                    m.Name = val;
                }
                else if (key == "tr" || key.StartsWith("tr."))
                {
                    if (val.Length > 0 && !m.Trackers.Contains(val)) m.Trackers.Add(val);
                }
            }
            if (m.Hash == null) return null;
            return m;
        }
    }

    public class TorrentMeta
    {
        public string Name;
        public byte[] InfoHash;
        public byte[] InfoRaw;
        public byte[] Pieces;
        public int PieceLength;
        public long TotalLength;
        public int PieceCount;
        public bool Multi;
        public string Comment;
        public bool Private;
        public List<FileEntry> Files = new List<FileEntry>();
        public List<string> Trackers = new List<string>();

        public int PieceSize(int i)
        {
            if (i == PieceCount - 1)
                return (int)(TotalLength - (long)i * PieceLength);
            return PieceLength;
        }

        public bool CheckHash(int i, byte[] data, int len)
        {
            byte[] h = Util.Sha1(data, 0, len);
            int o = i * 20;
            for (int k = 0; k < 20; k++)
                if (h[k] != Pieces[o + k]) return false;
            return true;
        }

        public static TorrentMeta Parse(byte[] file)
        {
            BDecoder dec = new BDecoder(file);
            Dictionary<string, object> root = B.Dict(dec.Read());
            if (root == null) throw new FormatException("Not a torrent file");
            Dictionary<string, object> info = B.Dict(B.Get(root, "info"));
            if (info == null || dec.InfoStart < 0) throw new FormatException("Missing info dictionary");
            byte[] raw = new byte[dec.InfoEnd - dec.InfoStart];
            Buffer.BlockCopy(file, dec.InfoStart, raw, 0, raw.Length);

            List<string> trackers = new List<string>();
            string announce = B.Str(B.Get(root, "announce"));
            AddTracker(trackers, announce);
            List<object> al = B.AsList(B.Get(root, "announce-list"));
            if (al != null)
            {
                foreach (object tier in al)
                {
                    List<object> tl = B.AsList(tier);
                    if (tl == null) continue;
                    foreach (object t in tl) AddTracker(trackers, B.Str(t));
                }
            }
            TorrentMeta m = Build(info, raw, trackers);
            m.Comment = B.Str(B.Get(root, "comment"));
            return m;
        }

        public static TorrentMeta FromInfo(byte[] infoRaw, List<string> trackers)
        {
            BDecoder dec = new BDecoder(infoRaw);
            Dictionary<string, object> info = B.Dict(dec.Read());
            if (info == null) throw new FormatException("Bad metadata");
            return Build(info, infoRaw, trackers ?? new List<string>());
        }

        static void AddTracker(List<string> list, string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            url = url.Trim();
            string l = url.ToLowerInvariant();
            if (!(l.StartsWith("http://") || l.StartsWith("https://") || l.StartsWith("udp://"))) return;
            if (!list.Contains(url)) list.Add(url);
        }

        static TorrentMeta Build(Dictionary<string, object> info, byte[] raw, List<string> trackers)
        {
            TorrentMeta m = new TorrentMeta();
            m.InfoRaw = raw;
            m.InfoHash = Util.Sha1(raw, 0, raw.Length);
            m.Trackers = trackers;
            string name = B.Str(B.Get(info, "name"));
            if (string.IsNullOrEmpty(name)) name = Util.Hex(m.InfoHash);
            m.Name = name;
            m.Private = B.Int(B.Get(info, "private"), 0) == 1;
            long pl = B.Int(B.Get(info, "piece length"), 0);
            byte[] pieces = B.Bytes(B.Get(info, "pieces"));
            if (pl <= 0 || pl > (1L << 26) || pieces == null || pieces.Length == 0 || pieces.Length % 20 != 0)
                throw new FormatException("Invalid piece data");
            m.PieceLength = (int)pl;
            m.Pieces = pieces;
            m.PieceCount = pieces.Length / 20;

            string safeRoot = Util.SafeName(name);
            long total = 0;
            List<object> files = B.AsList(B.Get(info, "files"));
            if (files != null)
            {
                m.Multi = true;
                foreach (object fo in files)
                {
                    Dictionary<string, object> fd = B.Dict(fo);
                    if (fd == null) throw new FormatException("Invalid file entry");
                    long len = B.Int(B.Get(fd, "length"), -1);
                    List<object> comps = B.AsList(B.Get(fd, "path"));
                    if (len < 0 || comps == null || comps.Count == 0) throw new FormatException("Invalid file entry");
                    string rel = safeRoot;
                    foreach (object c in comps)
                    {
                        string cs = B.Str(c);
                        rel = System.IO.Path.Combine(rel, Util.SafeName(cs));
                    }
                    FileEntry fe = new FileEntry();
                    fe.Path = rel;
                    fe.Length = len;
                    fe.Offset = total;
                    fe.Index = m.Files.Count;
                    total += len;
                    m.Files.Add(fe);
                }
            }
            else
            {
                long len = B.Int(B.Get(info, "length"), -1);
                if (len < 0) throw new FormatException("Missing length");
                FileEntry fe = new FileEntry();
                fe.Path = safeRoot;
                fe.Length = len;
                fe.Offset = 0;
                total = len;
                m.Files.Add(fe);
            }
            if (m.Files.Count == 0 || total <= 0) throw new FormatException("Empty torrent");
            m.TotalLength = total;
            long expect = (total + pl - 1) / pl;
            if (expect != m.PieceCount) throw new FormatException("Piece count mismatch");
            return m;
        }
    }
}
