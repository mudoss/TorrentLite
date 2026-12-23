using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TorrentLite
{
    static class Program
    {
        static string dataDir;

        public static void Log(string text)
        {
            try
            {
                if (dataDir == null) return;
                File.AppendAllText(Path.Combine(dataDir, "error.log"), DateTime.Now.ToString("s") + " " + text + Environment.NewLine);
            }
            catch (Exception) { }
        }

        static bool Writable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "x");
                File.Delete(probe);
                return true;
            }
            catch (Exception) { return false; }
        }

        static void CopyKnown(string src, string dst)
        {
            foreach (string name in new string[] { "session.dat", "settings.ini", "dht.dat", "geoip.cache" })
            {
                string f = Path.Combine(src, name);
                string t = Path.Combine(dst, name);
                if (File.Exists(f) && !File.Exists(t)) File.Copy(f, t);
            }
            string ft = Path.Combine(src, "torrents");
            if (Directory.Exists(ft))
            {
                string tt = Path.Combine(dst, "torrents");
                Directory.CreateDirectory(tt);
                foreach (string f in Directory.GetFiles(ft, "*.torrent"))
                {
                    string t = Path.Combine(tt, Path.GetFileName(f));
                    if (!File.Exists(t)) File.Copy(f, t);
                }
            }
        }

        /// <summary>Moves data left by older builds (next to the exe or on D:) into the AppData folder and removes the old folder.</summary>
        static void MigrateAndRemove(string oldDir, string newDir)
        {
            try
            {
                if (!Directory.Exists(oldDir)) return;
                string a = Path.GetFullPath(oldDir).TrimEnd('\\');
                string b = Path.GetFullPath(newDir).TrimEnd('\\');
                if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return;
                CopyKnown(oldDir, newDir);
                Directory.Delete(oldDir, true);
            }
            catch (Exception) { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        /// <summary>Returns true when the process runs with MSIX package identity (Microsoft Store build).</summary>
        static bool IsPackaged()
        {
            try
            {
                int length = 0;
                // ERROR_INSUFFICIENT_BUFFER (122) means the process has a package identity.
                return GetCurrentPackageFullName(ref length, null) == 122;
            }
            catch (Exception) { return false; }
        }

        static string FindDataDir()
        {
            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorrentLite");
            string portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TorrentLite.data");
            string chosen = null;
            if (Writable(appData)) chosen = appData;
            else if (Writable(portable)) chosen = portable;
            if (chosen == null)
            {
                chosen = Path.Combine(Path.GetTempPath(), "TorrentLite");
                Directory.CreateDirectory(chosen);
            }
            if (chosen == appData && !IsPackaged())
            {
                MigrateAndRemove(portable, appData);
                string dd = Drives.DataDrive();
                if (dd != null) MigrateAndRemove(Path.Combine(dd, "TorrentLite.Data"), appData);
            }
            return chosen;
        }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 768 | 192);
            }
            catch (Exception) { }
            ServicePointManager.DefaultConnectionLimit = 64;

            dataDir = FindDataDir();
            Settings.Init(dataDir);

            bool created;
            using (Mutex mtx = new Mutex(true, "TorrentLite_SingleInstance_8A41", out created))
            {
                if (!created)
                {
                    // hand the command line over to the running instance (it picks the file up within a second)
                    try
                    {
                        StringBuilder sb = new StringBuilder();
                        foreach (string a in args) sb.Append(a).Append('\n');
                        if (sb.Length == 0) sb.Append('\n');
                        File.AppendAllText(Path.Combine(dataDir, "incoming.txt"), sb.ToString(), Encoding.UTF8);
                    }
                    catch (Exception) { }
                    return;
                }

                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log("UI: " + e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log("Fatal: " + e.ExceptionObject); };

                foreach (string x in args)
                    if (string.Equals(x, "/exit", StringComparison.OrdinalIgnoreCase)) return;

                Theme.Init();
                GeoIp.Init(dataDir);
                Engine eng = new Engine(dataDir);
                eng.LoadSession();
                eng.StartListening();
                eng.StartUdp();
                eng.StartDht();
                if (Settings.LpdEnabled) eng.StartLpd();
                MainForm form = new MainForm(eng, args);
                eng.StartAll();
                Application.Run(form);
                GC.KeepAlive(mtx);
            }
        }
    }
}
