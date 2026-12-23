using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TorrentLite
{
    /// <summary>Installer / uninstaller logic. Everything is per-user (no administrator rights needed).</summary>
    public static class InstallerCore
    {
        const string ProgId = "TorrentLite.Torrent";
        const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TorrentLite";
        const string FirewallRuleName = "TorrentLite";

        /// <summary>
        /// Runs a few commands in ONE elevated cmd.exe (a single UAC prompt): the firewall rule and the Windows
        /// long path switch. Returns false when the user refused the prompt or a command failed.
        /// </summary>
        static bool RunElevated(string script)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "TorrentLite-setup-" + Guid.NewGuid().ToString("N") + ".cmd");
            try
            {
                Encoding enc;
                try { enc = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }   // cmd.exe reads batch files in the OEM code page
                catch (Exception) { enc = Encoding.Default; }
                File.WriteAllText(tmp, "@echo off\r\n" + script + "\r\nexit /b 0\r\n", enc);
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + tmp + "\"");
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit(60000);
                    return p.HasExited && p.ExitCode == 0;
                }
            }
            catch (Exception) { return false; }       // UAC prompt cancelled (Win32Exception 1223) or no permission
            finally
            {
                try { File.Delete(tmp); } catch (Exception) { }
            }
        }

        /// <summary>Adds the inbound Windows Firewall rule (TCP + UDP, IPv4 + IPv6) and/or turns on long path support.</summary>
        public static bool SystemSetup(string exe, bool firewall, bool longPaths)
        {
            if (!firewall && !longPaths) return true;
            StringBuilder sb = new StringBuilder();
            if (firewall)
            {
                sb.AppendLine("netsh advfirewall firewall delete rule name=\"" + FirewallRuleName + "\" >nul 2>&1");
                sb.AppendLine("netsh advfirewall firewall add rule name=\"" + FirewallRuleName + "\" dir=in action=allow program=\"" + exe + "\" enable=yes profile=any protocol=any >nul");
                sb.AppendLine("if errorlevel 1 exit /b 1");
            }
            if (longPaths)
            {
                sb.AppendLine("reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\FileSystem\" /v LongPathsEnabled /t REG_DWORD /d 1 /f >nul");
                sb.AppendLine("if errorlevel 1 exit /b 1");
            }
            bool ok = RunElevated(sb.ToString());
            if (ok)
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstKey))
                    {
                        if (firewall) k.SetValue("FirewallRule", 1, RegistryValueKind.DWord);
                    }
                }
                catch (Exception) { }
            }
            return ok;
        }

        /// <summary>The .NET Framework only honours long paths when the app opts in through its config file.</summary>
        public const string ConfigText =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<configuration>\r\n" +
            "  <startup>\r\n" +
            "    <supportedRuntime version=\"v4.0\" sku=\".NETFramework,Version=v4.6.2\"/>\r\n" +
            "  </startup>\r\n" +
            "  <runtime>\r\n" +
            "    <AppContextSwitchOverrides value=\"Switch.System.IO.UseLegacyPathHandling=false;Switch.System.IO.BlockLongPaths=false\"/>\r\n" +
            "  </runtime>\r\n" +
            "</configuration>\r\n";

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static string DefaultDir
        {
            get
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(pf)) return Path.Combine(pf, "TorrentLite");
                return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), "TorrentLite");
            }
        }

        static string StartMenuLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TorrentLite.lnk"); }
        }

        static string DesktopLink
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TorrentLite.lnk"); }
        }

        public static void StopRunning(string exe)
        {
            string full = Path.GetFullPath(exe);
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName("TorrentLite"))
            {
                try
                {
                    if (p.Id == me) continue;
                    string fn = null;
                    try { fn = p.MainModule.FileName; } catch (Exception) { }
                    if (fn == null) continue;
                    if (!string.Equals(Path.GetFullPath(fn), full, StringComparison.OrdinalIgnoreCase)) continue;
                    p.CloseMainWindow();
                    if (!p.WaitForExit(3000))
                    {
                        // newer builds hide to the tray on close: ask them to exit through the command channel
                        try
                        {
                            ProcessStartInfo psi = new ProcessStartInfo(fn, "/exit");
                            psi.UseShellExecute = false;
                            psi.CreateNoWindow = true;
                            Process.Start(psi);
                        }
                        catch (Exception) { }
                        if (!p.WaitForExit(15000)) p.Kill();
                    }
                    p.WaitForExit(3000);
                }
                catch (Exception) { }
            }
        }

        static void CreateShortcut(string lnk, string target, string workDir, string desc)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            object sh = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        static string ReadOldLocation()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstKey))
                {
                    if (k != null) return k.GetValue("InstallLocation") as string;
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>An older install in another folder is moved: settings and torrent list are copied, old files removed.</summary>
        static void MoveOldInstall(string newDir)
        {
            string old = ReadOldLocation();
            if (string.IsNullOrEmpty(old)) return;
            try
            {
                string oldFull = Path.GetFullPath(old).TrimEnd('\\');
                if (string.Equals(oldFull, newDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
                string oldExe = Path.Combine(oldFull, "TorrentLite.exe");
                if (!File.Exists(oldExe)) return;
                StopRunning(oldExe);

                string from = Path.Combine(oldFull, "TorrentLite.data");
                if (Directory.Exists(from))
                {
                    string to = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorrentLite");
                    Directory.CreateDirectory(to);
                    foreach (string name in new string[] { "session.dat", "settings.ini", "dht.dat", "geoip.cache" })
                    {
                        string src = Path.Combine(from, name);
                        string dst = Path.Combine(to, name);
                        if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst);
                    }
                    string ft = Path.Combine(from, "torrents");
                    if (Directory.Exists(ft))
                    {
                        string tt = Path.Combine(to, "torrents");
                        Directory.CreateDirectory(tt);
                        foreach (string f in Directory.GetFiles(ft, "*.torrent"))
                        {
                            string dst = Path.Combine(tt, Path.GetFileName(f));
                            if (!File.Exists(dst)) File.Copy(f, dst);
                        }
                    }
                    Directory.Delete(from, true);
                }
                File.Delete(oldExe);
                try { File.Delete(Path.Combine(oldFull, "Uninstall.exe")); } catch (Exception) { }
                try { Directory.Delete(oldFull); } catch (Exception) { }   // only when empty
            }
            catch (Exception) { }
        }

        static void SetCommand(string classKey, string exe)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + classKey + @"\shell\open\command"))
            {
                k.SetValue("", "\"" + exe + "\" \"%1\"");
            }
        }

        static void SetIcon(string classKey, string exe)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + classKey + @"\DefaultIcon"))
            {
                k.SetValue("", "\"" + exe + "\",0");
            }
        }

        /// <summary>Returns true when every requested administrator step (firewall rule, long paths) succeeded.</summary>
        public static bool Install(string dir, bool desktop, bool assocTorrent, bool assocMagnet, bool firewall, bool longPaths)
        {
            dir = Path.GetFullPath(dir);
            string exe = Path.Combine(dir, "TorrentLite.exe");
            StopRunning(exe);
            Directory.CreateDirectory(dir);

            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("TorrentLite.payload"))
            {
                if (s == null) throw new IOException(Loc.T("Setup package is damaged."));
                using (FileStream f = new FileStream(exe, FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[65536];
                    int r;
                    while ((r = s.Read(buf, 0, buf.Length)) > 0) f.Write(buf, 0, r);
                }
            }

            // TorrentLite.exe.config switches the long path handling of the .NET Framework on
            try { File.WriteAllText(exe + ".config", ConfigText, new UTF8Encoding(false)); } catch (Exception) { }

            MoveOldInstall(dir);

            // a fresh install must show the tray balloon again once
            Settings.TrayHinted = false;
            Settings.ResetTrayHint(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorrentLite"));

            string un = Path.Combine(dir, "Uninstall.exe");
            string self = Path.GetFullPath(Application.ExecutablePath);
            if (!string.Equals(self, Path.GetFullPath(un), StringComparison.OrdinalIgnoreCase))
                File.Copy(self, un, true);

            CreateShortcut(StartMenuLink, exe, dir, "TorrentLite");
            if (desktop) CreateShortcut(DesktopLink, exe, dir, "TorrentLite");

            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                k.SetValue("", "BitTorrent");
            }
            SetIcon(ProgId, exe);
            SetCommand(ProgId, exe);

            if (assocTorrent)
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.torrent"))
                {
                    k.SetValue("", ProgId);
                    k.SetValue("Content Type", "application/x-bittorrent");
                    using (RegistryKey o = k.CreateSubKey("OpenWithProgids"))
                    {
                        o.SetValue(ProgId, "");
                    }
                }
            }
            if (assocMagnet)
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\magnet"))
                {
                    k.SetValue("", "URL:Magnet Protocol");
                    k.SetValue("URL Protocol", "");
                }
                SetIcon("magnet", exe);
                SetCommand("magnet", exe);
            }

            long size = new FileInfo(exe).Length + new FileInfo(un).Length;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstKey))
            {
                k.SetValue("DisplayName", "TorrentLite");
                k.SetValue("DisplayVersion", "1.0");
                k.SetValue("Publisher", "TorrentLite");
                k.SetValue("InstallLocation", dir);
                k.SetValue("DisplayIcon", exe);
                k.SetValue("UninstallString", "\"" + un + "\" /uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
            }
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch (Exception) { }

            return SystemSetup(exe, firewall, longPaths);
        }

        public static void Uninstall(bool deleteData)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath));
            string exe = Path.Combine(dir, "TorrentLite.exe");
            StopRunning(exe);

            // uninstalling resets the tray balloon flag, so the next install shows it again
            Settings.TrayHinted = false;
            Settings.ResetTrayHint(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorrentLite"));
            if (File.Exists(exe)) File.Delete(exe);
            try { File.Delete(exe + ".config"); } catch (Exception) { }

            // remove the firewall rule that Setup added (needs administrator permission again)
            try
            {
                bool hadRule = false;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstKey))
                {
                    if (k != null && k.GetValue("FirewallRule") != null) hadRule = true;
                }
                if (hadRule)
                    RunElevated("netsh advfirewall firewall delete rule name=\"" + FirewallRuleName + "\" >nul 2>&1");
            }
            catch (Exception) { }

            try { File.Delete(StartMenuLink); } catch (Exception) { }
            try { File.Delete(DesktopLink); } catch (Exception) { }

            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.torrent", true))
                {
                    if (k != null)
                    {
                        if ((k.GetValue("") as string) == ProgId) k.DeleteValue("", false);
                        using (RegistryKey o = k.OpenSubKey("OpenWithProgids", true))
                        {
                            if (o != null) o.DeleteValue(ProgId, false);
                        }
                    }
                }
                string cmd = null;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\magnet\shell\open\command"))
                {
                    if (k != null) cmd = k.GetValue("") as string;
                }
                if (cmd != null && cmd.IndexOf(exe, StringComparison.OrdinalIgnoreCase) >= 0)
                    Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\magnet", false);
                Registry.CurrentUser.DeleteSubKeyTree(UninstKey, false);
            }
            catch (Exception) { }
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch (Exception) { }

            if (deleteData)
            {
                try
                {
                    string ad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorrentLite");
                    if (Directory.Exists(ad)) Directory.Delete(ad, true);
                }
                catch (Exception) { }
                try
                {
                    string dd = Drives.DataDrive();
                    if (dd != null)
                    {
                        string legacy = Path.Combine(dd, "TorrentLite.Data");
                        if (Directory.Exists(legacy)) Directory.Delete(legacy, true);
                    }
                }
                catch (Exception) { }
            }

            string args;
            if (deleteData)
                args = "/c ping 127.0.0.1 -n 3 >nul & rd /s /q \"" + dir + "\"";
            else
                args = "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + Path.Combine(dir, "Uninstall.exe") + "\" & rd \"" + dir + "\"";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch (Exception) { }
        }
    }

    // ---------------------------------------------------------------------------------

    public class SetupForm : ThemedDialog
    {
        readonly TextField path;
        readonly CheckField cbDesktop, cbTorrent, cbMagnet, cbRun, cbFirewall, cbLongPath;
        readonly Label status;
        readonly FlatButton btnMain, btnCancel;
        bool done;
        string installedExe;

        public SetupForm() : base("TorrentLite Setup")
        {
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            int w = Theme.S(600);
            int pad = Theme.S(30);
            int y = Theme.S(26);
            ClientSize = new Size(w, Theme.S(560));

            Label title = AddLabel("TorrentLite", pad, y, w - pad * 2, Theme.S(40), false, true);
            title.Font = new Font(Theme.Font.FontFamily, 18f, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Theme.Accent;
            y += Theme.S(42);
            AddLabel("A lightweight BitTorrent client", pad, y, w - pad * 2, Theme.S(24), true, false);
            y += Theme.S(52);

            AddLabel("Install location:", pad, y, w - pad * 2, Theme.S(22), true, false);
            y += Theme.S(26);
            int bw = Theme.S(104);
            path = AddField(pad, y, w - pad * 2 - bw - Theme.S(8), InstallerCore.DefaultDir);
            FlatButton browse = AddButton("Browse...", w - pad - bw, y, bw, DialogResult.None, false);
            browse.Click += delegate(object s, EventArgs a) { PickFolder(this, path); };
            y += Theme.S(54);

            cbDesktop = AddCheck("Create a desktop shortcut", pad, y, w - pad * 2); y += Theme.S(32);
            cbTorrent = AddCheck("Open .torrent files with TorrentLite", pad, y, w - pad * 2); y += Theme.S(32);
            cbMagnet = AddCheck("Open magnet links with TorrentLite", pad, y, w - pad * 2); y += Theme.S(32);
            cbFirewall = AddCheck("Add a Windows Firewall rule (recommended)", pad, y, w - pad * 2); y += Theme.S(32);
            cbLongPath = AddCheck("Enable long path support (over 260 characters)", pad, y, w - pad * 2); y += Theme.S(28);
            AddLabel("Administrator permission will be requested once for these two options.", pad + Theme.S(26), y, w - pad * 2 - Theme.S(26), Theme.S(22), true, false);
            y += Theme.S(30);
            cbRun = AddCheck("Launch TorrentLite when finished", pad, y, w - pad * 2); y += Theme.S(40);

            status = AddLabel("", pad, y, w - pad * 2, Theme.S(40), true, false);
            status.TextAlign = ContentAlignment.TopLeft;

            int by = Theme.S(560) - Theme.S(30) - Theme.S(24);
            btnMain = AddButton("Install", w - pad - Theme.S(110) * 2 - Theme.S(10), by, Theme.S(110), DialogResult.None, true);
            btnCancel = AddButton("Cancel", w - pad - Theme.S(110), by, Theme.S(110), DialogResult.Cancel, false);
            btnMain.Click += delegate(object s, EventArgs a) { OnMain(); };
            AcceptButton = btnMain;
        }

        CheckField AddCheck(string text, int x, int y, int w)
        {
            CheckField c = new CheckField();
            c.Text = text;
            c.Checked = true;
            c.Bounds = new Rectangle(x, y, w, Theme.S(26));
            Controls.Add(c);
            return c;
        }

        void OnMain()
        {
            if (done)
            {
                if (cbRun.Checked && installedExe != null)
                {
                    try { Process.Start(installedExe); } catch (Exception) { }
                }
                Close();
                return;
            }
            string dir = path.Text.Trim();
            if (dir.Length == 0) return;
            btnMain.Enabled = false;
            btnCancel.Enabled = false;
            status.ForeColor = Theme.TextDim;
            status.Text = Loc.T("Installing...");
            status.Refresh();
            try
            {
                bool wantSystem = cbFirewall.Checked || cbLongPath.Checked;
                if (wantSystem)
                {
                    status.Text = Loc.T("Installing...");
                    status.Refresh();
                }
                bool sysOk = InstallerCore.Install(dir, cbDesktop.Checked, cbTorrent.Checked, cbMagnet.Checked, cbFirewall.Checked, cbLongPath.Checked);
                installedExe = Path.Combine(Path.GetFullPath(dir), "TorrentLite.exe");
                done = true;
                if (wantSystem && !sysOk)
                {
                    status.ForeColor = Theme.Red;
                    status.Text = Loc.T("Installed. Firewall / long path steps were skipped (no administrator permission).");
                }
                else
                {
                    status.ForeColor = Theme.Green;
                    status.Text = Loc.T(wantSystem ? "Installation complete. Firewall rule and long path support are active." : "Installation complete.");
                }
                btnMain.Text = "Finish";
                btnMain.Enabled = true;
                btnCancel.Visible = false;
            }
            catch (Exception ex)
            {
                status.ForeColor = Theme.Red;
                status.Text = ex.Message;
                btnMain.Enabled = true;
                btnCancel.Enabled = true;
            }
        }
    }

    // ---------------------------------------------------------------------------------

    public class UninstallForm : ThemedDialog
    {
        readonly CheckField cbData;
        readonly Label status;
        readonly FlatButton btnMain, btnCancel;

        public UninstallForm() : base("Uninstall TorrentLite")
        {
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            int w = Theme.S(520);
            int pad = Theme.S(28);
            ClientSize = new Size(w, Theme.S(240));
            AddLabel("Remove TorrentLite from this computer?", pad, Theme.S(26), w - pad * 2, Theme.S(30), false, true);
            cbData = new CheckField();
            cbData.Text = "Also delete settings and torrent list";
            cbData.Bounds = new Rectangle(pad, Theme.S(76), w - pad * 2, Theme.S(26));
            Controls.Add(cbData);
            status = AddLabel("", pad, Theme.S(116), w - pad * 2, Theme.S(40), true, false);
            status.TextAlign = ContentAlignment.TopLeft;
            int by = Theme.S(240) - Theme.S(30) - Theme.S(24);
            btnMain = AddButton("Uninstall", w - pad - Theme.S(110) * 2 - Theme.S(10), by, Theme.S(110), DialogResult.None, true);
            btnCancel = AddButton("Cancel", w - pad - Theme.S(110), by, Theme.S(110), DialogResult.Cancel, false);
            btnMain.Click += delegate(object s, EventArgs a) { DoUninstall(); };
        }

        void DoUninstall()
        {
            btnMain.Enabled = false;
            btnCancel.Enabled = false;
            try
            {
                InstallerCore.Uninstall(cbData.Checked);
            }
            catch (Exception ex)
            {
                status.ForeColor = Theme.Red;
                status.Text = ex.Message;
                btnMain.Enabled = true;
                btnCancel.Enabled = true;
                return;
            }
            MsgDialog.Show(this, "Uninstall", "TorrentLite was removed.");
            Close();
        }
    }

    // ---------------------------------------------------------------------------------

    public static class SetupProgram
    {
        [STAThread]
        public static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Settings.Init(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TorrentLite"));
            Settings.ThemeMode = "dark";   // the installer and uninstaller always use the dark theme
            Theme.Init();
            bool uninstall = false;
            foreach (string a in args)
                if (string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
            if (uninstall)
            {
                using (UninstallForm f = new UninstallForm()) f.ShowDialog();
            }
            else
            {
                using (SetupForm f = new SetupForm()) f.ShowDialog();
            }
        }
    }
}
