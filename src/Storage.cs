using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TorrentLite
{
    /// <summary>Maps the torrent's linear byte space onto the files on disk.</summary>
    public class Storage
    {
        readonly TorrentMeta m;
        readonly string root;
        readonly FileStream[] fs;
        readonly object lk = new object();
        int openCount;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle hDevice, uint code, IntPtr inBuf, uint inSize,
            IntPtr outBuf, uint outSize, out uint returned, IntPtr overlapped);

        /// <summary>
        /// Marks the file sparse and sets its final size. Without this NTFS zero-fills everything between the
        /// old end of file and a random piece write, which stalls the whole download for seconds.
        /// </summary>
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileTime(SafeFileHandle h, out long creation, out long access, out long write);

        static void PreallocateSparse(FileStream s, long length)
        {
            try
            {
                uint br;
                DeviceIoControl(s.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out br, IntPtr.Zero);
            }
            catch (Exception) { }
            try
            {
                if (s.Length < length) s.SetLength(length);
            }
            catch (Exception) { }
        }

        public Storage(TorrentMeta meta, string saveDir)
        {
            m = meta;
            root = saveDir;
            fs = new FileStream[m.Files.Count];
        }

        public string FullPath(int i)
        {
            return System.IO.Path.Combine(root, m.Files[i].Path);
        }

        public bool AnyExists()
        {
            for (int i = 0; i < m.Files.Count; i++)
            {
                try { if (File.Exists(FullPath(i))) return true; }
                catch (Exception) { }
            }
            return false;
        }

        int FindFile(long off)
        {
            int lo = 0, hi = m.Files.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (m.Files[mid].Offset <= off) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        FileStream Open(int i, bool create)
        {
            FileStream s = fs[i];
            if (s != null) return s;
            string p = FullPath(i);
            if (!create && !File.Exists(p)) return null;
            if (openCount >= 64) CloseAllLocked();
            if (create)
            {
                string dir = System.IO.Path.GetDirectoryName(p);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            s = new FileStream(p, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1);
            if (create && s.Length < m.Files[i].Length) PreallocateSparse(s, m.Files[i].Length);
            fs[i] = s;
            openCount++;
            return s;
        }

        public void Write(long off, byte[] buf, int pos, int len)
        {
            lock (lk)
            {
                int i = FindFile(off);
                while (len > 0)
                {
                    if (i >= m.Files.Count) throw new IOException("write beyond end");
                    FileEntry f = m.Files[i];
                    long fo = off - f.Offset;
                    long can = f.Length - fo;
                    if (can <= 0) { i++; continue; }
                    int n = (int)Math.Min((long)len, can);
                    FileStream s = Open(i, true);
                    s.Position = fo;
                    s.Write(buf, pos, n);
                    off += n; pos += n; len -= n;
                    i++;
                }
            }
        }

        public bool Read(long off, byte[] buf, int pos, int len)
        {
            lock (lk)
            {
                int i = FindFile(off);
                while (len > 0)
                {
                    if (i >= m.Files.Count) return false;
                    FileEntry f = m.Files[i];
                    long fo = off - f.Offset;
                    long can = f.Length - fo;
                    if (can <= 0) { i++; continue; }
                    int n = (int)Math.Min((long)len, can);
                    FileStream s = Open(i, false);
                    if (s == null) return false;
                    if (s.Length < fo + n) return false;
                    s.Position = fo;
                    int got = 0;
                    while (got < n)
                    {
                        int r = s.Read(buf, pos + got, n - got);
                        if (r <= 0) return false;
                        got += r;
                    }
                    off += n; pos += n; len -= n;
                    i++;
                }
                return true;
            }
        }

        void CloseAllLocked()
        {
            for (int i = 0; i < fs.Length; i++)
            {
                if (fs[i] != null)
                {
                    try { fs[i].Dispose(); } catch (Exception) { }
                    fs[i] = null;
                }
            }
            openCount = 0;
        }

        public void CloseAll()
        {
            lock (lk) { CloseAllLocked(); }
        }

        /// <summary>Hands buffered data of every open file to the OS without closing the files (no disk sync).</summary>
        public void FlushAll()
        {
            lock (lk)
            {
                for (int i = 0; i < fs.Length; i++)
                {
                    if (fs[i] == null) continue;
                    try { fs[i].Flush(false); } catch (Exception) { }   // no forced disk sync: it would stall the writer for seconds
                }
            }
        }

        /// <summary>Returns the length of file i on disk, or -1 if missing; mtime in UTC ticks.</summary>
        public void Stat(int i, out long length, out long mtime)
        {
            length = -1; mtime = 0;
            try
            {
                // an open file: ask the handle, the directory entry is only updated when the file is closed
                lock (lk)
                {
                    FileStream open = fs[i];
                    if (open != null)
                    {
                        long ct, at, wt;
                        if (GetFileTime(open.SafeFileHandle, out ct, out at, out wt))
                        {
                            length = open.Length;
                            mtime = DateTime.FromFileTimeUtc(wt).Ticks;
                            return;
                        }
                    }
                }
            }
            catch (Exception) { }
            try
            {
                FileInfo fi = new FileInfo(FullPath(i));
                if (fi.Exists)
                {
                    length = fi.Length;
                    mtime = fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch (Exception) { }
        }

        public void DeleteFiles()
        {
            CloseAll();
            for (int i = 0; i < m.Files.Count; i++)
            {
                try { File.Delete(FullPath(i)); } catch (Exception) { }
            }
            if (m.Multi && m.Files.Count > 0)
            {
                string first = m.Files[0].Path;
                int idx = first.IndexOf(System.IO.Path.DirectorySeparatorChar);
                string top = idx > 0 ? first.Substring(0, idx) : first;
                Prune(System.IO.Path.Combine(root, top));
            }
        }

        static void Prune(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string sub in Directory.GetDirectories(dir)) Prune(sub);
                if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
            }
            catch (Exception) { }
        }
    }
}
