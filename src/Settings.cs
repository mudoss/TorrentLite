using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TorrentLite
{
    public static class Settings
    {
        static string path;
        static readonly object lk = new object();

        public static string DownloadDir = "";
        public static int Port = 6881;
        public static int MaxPeers = 100;
        public static int MaxPeersGlobal = 400;
        static int ver;
        public static int DownLimitKB = 0;
        public static int UpLimitKB = 0;
        public static string ThemeStyle = "auto";   // auto | win10 | win11
        public static string ThemeMode = "auto";    // auto | light | dark
        public static string Language = "auto";     // auto | en | tr
        public static int WinX = -1, WinY = -1, WinW = 1100, WinH = 680;
        public static bool WinMax = false;
        public static int SplitDist = 0;
        public static int FilterIndex = 0;
        public static bool StartOnAdd = true;
        public static bool AskOnAdd = false;
        public static bool ShowFlags = true;
        public static bool DhtEnabled = true;
        public static bool PexEnabled = true;
        public static bool LpdEnabled = true;
        public static bool Ipv6Enabled = true;
        public static bool ConstantSeed = false;    // keep seeding connections alive and look for downloaders more often
        public static bool TrayHinted = false;      // the tray balloon was shown once after install
        public static int Encryption = 1;           // 0 off, 1 preferred (falls back to plain), 2 required

        // column layout of the lists ("w1,w2,..." in unscaled units) and their sort ("column:1|0", -1 = none)
        public static string ColsMain = "", ColsFiles = "", ColsPeers = "", ColsTrk = "";
        public static string SortMain = "", SortFiles = "", SortPeers = "", SortTrk = "";
        public static string OrdMain = "", OrdFiles = "", OrdPeers = "", OrdTrk = "";    // display position of every column

        public static void Init(string dir)
        {
            path = Path.Combine(dir, "settings.ini");
            DownloadDir = Drives.DefaultDownloadDir();
            try
            {
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    int eq = ln.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = ln.Substring(0, eq).Trim();
                    string v = ln.Substring(eq + 1).Trim();
                    Apply(k, v);
                }
                // never default to the Windows drive when a data drive exists
                if (Drives.IsSystemDrive(DownloadDir) && Drives.DataDrive() != null)
                    DownloadDir = Drives.DefaultDownloadDir();
                string dd0 = Drives.DataDrive();
                if (ver < 3 && dd0 != null && string.Equals(DownloadDir.TrimEnd('\\'), Path.Combine(dd0, "Downloads").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    DownloadDir = Drives.DefaultDownloadDir();   // the old default D:\Downloads becomes D:\
                if (ver < 2)
                {
                    // older builds saved low connection limits; raise them once
                    MaxPeers = 100;
                    MaxPeersGlobal = 400;
                }
            }
            catch (Exception) { }
        }

        static int I(string v, int def)
        {
            int r;
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) return r;
            return def;
        }

        static void Apply(string k, string v)
        {
            switch (k)
            {
                case "DownloadDir": if (v.Length > 0) DownloadDir = v; break;
                case "Port": Port = Math.Max(1024, Math.Min(65535, I(v, 6881))); break;
                case "MaxPeers": MaxPeers = Math.Max(5, Math.Min(500, I(v, 50))); break;
                case "MaxPeersGlobal": MaxPeersGlobal = Math.Max(10, Math.Min(2000, I(v, 200))); break;
                case "DownLimitKB": DownLimitKB = Math.Max(0, I(v, 0)); break;
                case "UpLimitKB": UpLimitKB = Math.Max(0, I(v, 0)); break;
                case "ThemeStyle": ThemeStyle = (v == "win10" || v == "win11") ? v : "auto"; break;
                case "ThemeMode": ThemeMode = (v == "light" || v == "dark") ? v : "auto"; break;
                case "Language": Language = (v == "en" || v == "tr") ? v : "auto"; break;
                case "WinX": WinX = I(v, -1); break;
                case "WinY": WinY = I(v, -1); break;
                case "WinW": WinW = Math.Max(640, I(v, 1100)); break;
                case "WinH": WinH = Math.Max(420, I(v, 680)); break;
                case "WinMax": WinMax = v == "1"; break;
                case "SplitDist": SplitDist = Math.Max(0, I(v, 0)); break;
                case "FilterIndex": FilterIndex = Math.Max(0, I(v, 0)); break;
                case "StartOnAdd": StartOnAdd = v != "0"; break;
                case "Ver": ver = I(v, 0); break;
                case "AskOnAdd": AskOnAdd = v == "1"; break;
                case "DhtEnabled": DhtEnabled = v != "0"; break;
                case "PexEnabled": PexEnabled = v != "0"; break;
                case "LpdEnabled": LpdEnabled = v != "0"; break;
                case "Ipv6Enabled": Ipv6Enabled = v != "0"; break;
                case "ShowFlags": ShowFlags = v != "0"; break;
                case "ConstantSeed": ConstantSeed = v == "1"; break;
                case "TrayHinted": TrayHinted = v == "1"; break;
                case "Encryption": Encryption = Math.Max(0, Math.Min(2, I(v, 1))); break;
                case "ColsMain": ColsMain = v; break;
                case "ColsFiles": ColsFiles = v; break;
                case "ColsPeers": ColsPeers = v; break;
                case "ColsTrk": ColsTrk = v; break;
                case "SortMain": SortMain = v; break;
                case "SortFiles": SortFiles = v; break;
                case "SortPeers": SortPeers = v; break;
                case "SortTrk": SortTrk = v; break;
                case "OrdMain": OrdMain = v; break;
                case "OrdFiles": OrdFiles = v; break;
                case "OrdPeers": OrdPeers = v; break;
                case "OrdTrk": OrdTrk = v; break;
            }
        }

        /// <summary>Clears the tray balloon flag so the next run shows it again (used by install and uninstall).</summary>
        public static void ResetTrayHint(string dir)
        {
            lock (lk)
            {
                try
                {
                    string p = Path.Combine(dir, "settings.ini");
                    if (!File.Exists(p)) return;
                    string[] lines = File.ReadAllLines(p, Encoding.UTF8);
                    bool found = false;
                    System.Collections.Generic.List<string> outLines = new System.Collections.Generic.List<string>();
                    for (int i = 0; i < lines.Length; i++)
                    {
                        int eq = lines[i].IndexOf('=');
                        if (eq > 0 && lines[i].Substring(0, eq).Trim() == "TrayHinted")
                        {
                            outLines.Add("TrayHinted=0");
                            found = true;
                        }
                        else outLines.Add(lines[i]);
                    }
                    if (!found) outLines.Add("TrayHinted=0");
                    string tmp = p + ".tmp";
                    File.WriteAllLines(tmp, outLines.ToArray(), Encoding.UTF8);
                    if (File.Exists(p))
                    {
                        try { File.Replace(tmp, p, null); }
                        catch (Exception)
                        {
                            File.Copy(tmp, p, true);
                            try { File.Delete(tmp); } catch (Exception) { }
                        }
                    }
                    else File.Move(tmp, p);
                }
                catch (Exception) { }
            }
        }

        public static void Save()
        {
            lock (lk)
            {
                try
                {
                    if (path == null) return;
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("DownloadDir=" + DownloadDir);
                    sb.AppendLine("Port=" + Port);
                    sb.AppendLine("MaxPeers=" + MaxPeers);
                    sb.AppendLine("MaxPeersGlobal=" + MaxPeersGlobal);
                    sb.AppendLine("DownLimitKB=" + DownLimitKB);
                    sb.AppendLine("UpLimitKB=" + UpLimitKB);
                    sb.AppendLine("ThemeStyle=" + ThemeStyle);
                    sb.AppendLine("ThemeMode=" + ThemeMode);
                    sb.AppendLine("Language=" + Language);
                    sb.AppendLine("WinX=" + WinX);
                    sb.AppendLine("WinY=" + WinY);
                    sb.AppendLine("WinW=" + WinW);
                    sb.AppendLine("WinH=" + WinH);
                    sb.AppendLine("WinMax=" + (WinMax ? "1" : "0"));
                    sb.AppendLine("SplitDist=" + SplitDist);
                    sb.AppendLine("FilterIndex=" + FilterIndex);
                    sb.AppendLine("StartOnAdd=" + (StartOnAdd ? "1" : "0"));
                    sb.AppendLine("Ver=3");
                    sb.AppendLine("AskOnAdd=" + (AskOnAdd ? "1" : "0"));
                    sb.AppendLine("DhtEnabled=" + (DhtEnabled ? "1" : "0"));
                    sb.AppendLine("PexEnabled=" + (PexEnabled ? "1" : "0"));
                    sb.AppendLine("LpdEnabled=" + (LpdEnabled ? "1" : "0"));
                    sb.AppendLine("Ipv6Enabled=" + (Ipv6Enabled ? "1" : "0"));
                    sb.AppendLine("ShowFlags=" + (ShowFlags ? "1" : "0"));
                    sb.AppendLine("ConstantSeed=" + (ConstantSeed ? "1" : "0"));
                    sb.AppendLine("TrayHinted=" + (TrayHinted ? "1" : "0"));
                    sb.AppendLine("Encryption=" + Encryption);
                    sb.AppendLine("ColsMain=" + ColsMain);
                    sb.AppendLine("ColsFiles=" + ColsFiles);
                    sb.AppendLine("ColsPeers=" + ColsPeers);
                    sb.AppendLine("ColsTrk=" + ColsTrk);
                    sb.AppendLine("SortMain=" + SortMain);
                    sb.AppendLine("SortFiles=" + SortFiles);
                    sb.AppendLine("SortPeers=" + SortPeers);
                    sb.AppendLine("SortTrk=" + SortTrk);
                    sb.AppendLine("OrdMain=" + OrdMain);
                    sb.AppendLine("OrdFiles=" + OrdFiles);
                    sb.AppendLine("OrdPeers=" + OrdPeers);
                    sb.AppendLine("OrdTrk=" + OrdTrk);
                    // write to a temporary file first: a crash in the middle never leaves a half written settings.ini
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                    if (File.Exists(path))
                    {
                        try { File.Replace(tmp, path, null); }
                        catch (Exception)
                        {
                            File.Copy(tmp, path, true);
                            try { File.Delete(tmp); } catch (Exception) { }
                        }
                    }
                    else
                    {
                        File.Move(tmp, path);
                    }
                }
                catch (Exception) { }
            }
        }
    }

    public class RateLimiter
    {
        long rate;          // bytes per second, 0 = unlimited
        double tokens;
        long last;
        readonly object lk = new object();

        public void SetRate(long bytesPerSec)
        {
            lock (lk)
            {
                rate = bytesPerSec;
                tokens = 0;
                last = Clock.Ms;
            }
        }

        public void Take(int n)
        {
            long wait = 0;
            lock (lk)
            {
                if (rate <= 0) return;
                long now = Clock.Ms;
                tokens = Math.Min((double)rate, tokens + (now - last) * rate / 1000.0);
                last = now;
                tokens -= n;
                if (tokens < 0) wait = (long)(-tokens * 1000.0 / rate) + 1;
            }
            if (wait > 0) System.Threading.Thread.Sleep((int)Math.Min(wait, 1000));
        }
    }
}
