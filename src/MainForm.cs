using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms;

namespace TorrentLite
{
    public class MainForm : Form
    {
        readonly Engine eng;
        readonly string[] startArgs;

        ToolbarBar toolbar;
        SplitContainer split;
        ThemedList list;
        TabStrip tabs;
        InfoPanel info;
        ThemedList filesList;
        Torrent filesTorrent;
        ThemedList peersList;
        ThemedList trkList;
        StatusBar2 status;
        System.Windows.Forms.Timer timer;
        ContextMenuStrip ctx;
        ToolItem tiResume, tiPause, tiRemove, tiShutdown;
        bool shutdownArmed;
        bool sawActive;
        bool shutdownDialogOpen;
        bool incomingBusy;
        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        bool exiting;

        int sortCol = -1;
        bool sortAsc = true;
        bool suppressSel;

        /// <summary>Sort state of one of the lower lists (files / peers / trackers).</summary>
        class SortState
        {
            public int Col = -1;
            public bool Asc = true;
            public int[] DescFirst = new int[0];     // numeric columns: the first click sorts high to low
        }
        readonly SortState filesSort = new SortState();
        readonly SortState peersSort = new SortState();
        readonly SortState trkSort = new SortState();
        bool lastDark, lastWin11;
        Color lastAccent;

        public MainForm(Engine e, string[] args)
        {
            eng = e;
            startArgs = args;
            AutoScaleMode = AutoScaleMode.None;
            Text = "TorrentLite";
            Font = Theme.Font;
            KeyPreview = true;
            AllowDrop = true;
            DoubleBuffered = true;
            MinimumSize = new Size(Theme.S(780), Theme.S(480));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            BuildUi();
            RestoreWindow();
            lastDark = Theme.Dark;
            lastWin11 = Theme.Win11;
            lastAccent = Theme.Accent;
            ApplyThemeAll();
            CreateTray();
        }

        // ------------------------------------------------------------ system tray

        void CreateTray()
        {
            tray = new NotifyIcon();
            tray.Icon = Icon != null ? Icon : SystemIcons.Application;
            tray.Text = "TorrentLite";
            tray.MouseClick += delegate(object s, MouseEventArgs a)
            {
                if (a.Button == MouseButtons.Left) RestoreFromTray();
            };
            trayMenu = new ThemedMenu();
            MenuRounding.Hook(trayMenu);
            trayMenu.Opening += delegate(object s, CancelEventArgs a) { BuildTrayMenu(); };
            BuildTrayMenu();   // must not be empty before the first right click, otherwise Windows swallows it
            tray.ContextMenuStrip = trayMenu;
            tray.Visible = true;
        }

        void BuildTrayMenu()
        {
            trayMenu.Items.Clear();
            trayMenu.Renderer = new ThemedRenderer();
            trayMenu.ShowImageMargin = false;
            trayMenu.BackColor = Theme.Content;
            trayMenu.ForeColor = Theme.Text;
            trayMenu.Font = Theme.Font;
            trayMenu.Padding = new Padding(0, Theme.Win11 ? Theme.S(4) : 0, 0, Theme.Win11 ? Theme.S(4) : 0);
            trayMenu.Items.Add(Mi("Open", RestoreFromTray, true));
            trayMenu.Items.Add(Mi("Exit", ExitApp, true));
        }

        void RestoreFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true;
            TopMost = false;
            Activate();
        }

        void HideToTray()
        {
            SaveWindow();
            bool showHint = !Settings.TrayHinted && tray != null;
            if (showHint) Settings.TrayHinted = true;   // saved once: the balloon is shown only once after install
            Settings.Save();
            Hide();
            if (showHint)
            {
                try { tray.ShowBalloonTip(2500, "TorrentLite", Loc.T("TorrentLite keeps running in the system tray."), ToolTipIcon.Info); }
                catch (Exception) { }
            }
        }

        void ExitApp()
        {
            exiting = true;
            Close();
        }

        // ------------------------------------------------------------ construction

        static void AddCol(ThemedList lv, string key, int width, bool right)
        {
            AddCol(lv, key, width, right, null);
        }

        // ---- remembered column widths and sort order of the lists

        static void ApplyCols(ThemedList lv, string spec)
        {
            if (string.IsNullOrEmpty(spec)) return;
            string[] parts = spec.Split(',');
            if (parts.Length < 2 || parts.Length > lv.RealColumns) return;      // fewer entries: a layout saved before a column was added
            int[] w = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out w[i])) return;
                int a = Math.Abs(w[i]);
                if (a < 20 || a > 3000) return;
            }
            for (int i = 0; i < w.Length; i++)
            {
                if (w[i] < 0 && i > 0) lv.SetHiddenWithWidth(i, Theme.S(-w[i]));       // negative = hidden, remembers its width
                else lv.Columns[i].Width = Theme.S(Math.Abs(w[i]));
            }
        }

        static string ColsToString(ThemedList lv)
        {
            int n = lv.RealColumns;
            string[] w = new string[n];
            for (int i = 0; i < n; i++)
            {
                int u = (int)Math.Round(lv.RestoreWidth(i) / Theme.Scale);
                u = Math.Max(20, u);
                w[i] = (lv.IsHidden(i) ? "-" : "") + u.ToString(CultureInfo.InvariantCulture);
            }
            return string.Join(",", w);
        }

        static string OrderToString(ThemedList lv)
        {
            int n = lv.RealColumns;
            string[] o = new string[n];
            for (int i = 0; i < n; i++) o[i] = lv.Columns[i].DisplayIndex.ToString(CultureInfo.InvariantCulture);
            return string.Join(",", o);
        }

        static void ApplyOrder(ThemedList lv, string spec)
        {
            if (string.IsNullOrEmpty(spec)) return;
            string[] parts = spec.Split(',');
            int n = lv.RealColumns;
            if (parts.Length != n) return;          // saved by a build with another set of columns
            int[] d = new int[n];
            bool[] used = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out d[i])) return;
                if (d[i] < 0 || d[i] >= n || used[d[i]]) return;
                used[d[i]] = true;
            }
            if (d[0] != 0) return;
            try
            {
                for (int pos = 1; pos < n; pos++)
                    for (int i = 1; i < n; i++)
                        if (d[i] == pos) { lv.Columns[i].DisplayIndex = pos; break; }
            }
            catch (Exception) { }
        }

        static string SortToString(int col, bool asc)
        {
            if (col < 0) return "";
            return col.ToString(CultureInfo.InvariantCulture) + ":" + (asc ? "1" : "0");
        }

        static void ParseSort(string spec, int cols, out int col, out bool asc)
        {
            col = -1;
            asc = true;
            if (string.IsNullOrEmpty(spec)) return;
            string[] p = spec.Split(':');
            int c;
            if (p.Length != 2 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out c)) return;
            if (c < 0 || c >= cols) return;
            col = c;
            asc = p[1] != "0";
        }

        void RestoreListPrefs(ThemedList lv, string cols, string sort, string order, SortState ss)
        {
            ApplyCols(lv, cols);
            ApplyOrder(lv, order);
            int c;
            bool a;
            ParseSort(sort, lv.RealColumns, out c, out a);
            if (ss != null)
            {
                ss.Col = c;
                ss.Asc = a;
            }
            else
            {
                sortCol = c;
                sortAsc = a;
            }
            if (c >= 0) lv.SetSort(c, a);
        }

        static void AddCol(ThemedList lv, string key, int width, bool right, string glyph)
        {
            ColumnHeader c = new ColumnHeader();
            c.Text = key;
            c.Tag = glyph;
            c.Width = Theme.S(width);
            c.TextAlign = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            lv.Columns.Add(c);
        }

        static Color WhiteGlyph() { return Theme.Dark ? Color.White : Theme.Text; }
        static Color GreenGlyph() { return Theme.Green; }
        static Color RedGlyph() { return Theme.Red; }
        static Color OrangeGlyph() { return Theme.Dark ? Color.FromArgb(255, 167, 38) : Color.FromArgb(230, 120, 0); }

        void BuildUi()
        {
            toolbar = new ToolbarBar();
            toolbar.Add("\uE710", "Add Torrent", false, AddTorrentClick).GlyphColorFn = WhiteGlyph;
            toolbar.Add("magnet", "Add Magnet", false, AddMagnetClick).GlyphColorFn = WhiteGlyph;
            toolbar.AddSeparator();
            tiResume = toolbar.Add("\uE768", "Resume", false, ResumeSel);
            tiResume.GlyphColorFn = GreenGlyph;
            tiPause = toolbar.Add("\uE769", "Stop", false, PauseSel);
            tiPause.GlyphColorFn = OrangeGlyph;
            tiRemove = toolbar.Add("\uE74D", "Remove", false, RemoveSel);
            tiRemove.GlyphColorFn = RedGlyph;
            toolbar.AddSeparator();
            tiShutdown = toolbar.Add("\uE7E8", "Shutdown when done", false, ToggleShutdown);
            toolbar.Add("\uE713", "Options", false, OptionsClick);

            list = new ThemedList();
            list.ProgressColumn = 2;
            AddCol(list, "Name", 330, false, "\uE8A5");
            AddCol(list, "Size", 100, true, "\uE7C3");
            AddCol(list, "Progress", 140, false, "\uE9D9");
            AddCol(list, "Status", 140, false, "\uE946");
            AddCol(list, "Seeds", 105, true, "\uE898");
            AddCol(list, "Peers", 85, true, "\uE716");
            AddCol(list, "Down Speed", 140, true, "\uE896");
            AddCol(list, "ETA", 110, true, "\uE916");
            AddCol(list, "Up Speed", 140, true, "\uE74A");
            list.AddFiller();
            list.SetHiddenWithWidth(8, Theme.S(140));        // upload speed is off until the user shows it
            RestoreListPrefs(list, Settings.ColsMain, Settings.SortMain, Settings.OrdMain, null);
            list.HeaderRightClick += ShowColumnMenu;
            list.ProgressColor = delegate(ListViewItem it) { return ProgressColorFor(it.Tag as Torrent); };
            list.SelectedIndexChanged += delegate(object s, EventArgs a)
            {
                if (suppressSel) return;
                UpdateToolbarState();
                UpdateDetails();
            };
            list.ColumnClick += delegate(object s, ColumnClickEventArgs a)
            {
                if (a.Column >= list.RealColumns) return;
                if (a.Column == sortCol) sortAsc = !sortAsc;
                else { sortCol = a.Column; sortAsc = Array.IndexOf(new int[] { 1, 2, 4, 5, 6, 8 }, a.Column) < 0; }
                list.SetSort(sortCol, sortAsc);
                RefreshAll();
            };
            list.MouseUp += delegate(object s, MouseEventArgs a)
            {
                if (a.Button == MouseButtons.Right) ShowContext(a.Location);
            };
            list.DoubleClick += delegate(object s, EventArgs a) { OpenFolderSel(); };

            split = new SplitContainer();
            split.Orientation = Orientation.Horizontal;
            split.SplitterWidth = Theme.S(5);
            split.Panel1.Controls.Add(list);
            list.Dock = DockStyle.Fill;

            info = new InfoPanel();
            info.Dock = DockStyle.Fill;
            filesList = new ThemedList();
            filesList.ProgressColumn = 2;
            filesList.ShowChecks = true;
            AddCol(filesList, "Name", 480, false, "\uE8A5");
            AddCol(filesList, "Size", 110, true, "\uE7C3");
            AddCol(filesList, "Progress", 150, false, "\uE9D9");
            AddCol(filesList, "Priority", 120, false, "\uE8CB");
            filesList.AddFiller();
            filesSort.DescFirst = new int[] { 1, 2, 3 };
            RestoreListPrefs(filesList, Settings.ColsFiles, Settings.SortFiles, Settings.OrdFiles, filesSort);
            filesList.HeaderRightClick += ShowColumnMenu;
            filesList.ColumnClick += delegate(object s, ColumnClickEventArgs a) { ClickSort(filesList, filesSort, a.Column); };
            filesList.Dock = DockStyle.Fill;
            filesList.IsChecked = delegate(ListViewItem it)
            {
                FileEntry fe = it.Tag as FileEntry;
                Torrent ft = filesTorrent;
                return fe != null && ft != null && ft.FilePrio != null && fe.Index < ft.FilePrio.Length && ft.FilePrio[fe.Index] > 0;
            };
            filesList.CheckClicked += delegate(ListViewItem it) { ToggleFile(it); };
            filesList.DoubleClick += delegate(object s, EventArgs a)
            {
                // a double click on the check box only toggles the file, it does not open it
                if (filesList.PointToClient(Cursor.Position).X < Theme.S(40)) return;
                OpenFileEntry(FirstSelectedFile());
            };
            filesList.MouseUp += delegate(object s, MouseEventArgs a)
            {
                if (a.Button == MouseButtons.Right) ShowFilesContext(a.Location);
            };
            peersList = new ThemedList();
            peersList.ProgressColumn = 3;
            AddCol(peersList, "Address", 210, false, "\uE774");
            AddCol(peersList, "Client", 200, false, "\uE77B");
            AddCol(peersList, "Connection", 140, false, "\uE839");
            AddCol(peersList, "Progress", 140, false, "\uE9D9");
            AddCol(peersList, "Down Speed", 130, true, "\uE896");
            AddCol(peersList, "Up Speed", 130, true, "\uE898");
            peersList.AddFiller();
            peersSort.DescFirst = new int[] { 3, 4, 5 };
            RestoreListPrefs(peersList, Settings.ColsPeers, Settings.SortPeers, Settings.OrdPeers, peersSort);
            peersList.HeaderRightClick += ShowColumnMenu;
            peersList.ColumnClick += delegate(object s, ColumnClickEventArgs a) { ClickSort(peersList, peersSort, a.Column); };
            // small icon in front of the protocol text: wired plug = TCP, wireless = uTP
            peersList.CellGlyph = delegate(ListViewItem it, int col)
            {
                if (col != 2) return null;
                PeerConnection pc = it.Tag as PeerConnection;
                if (pc == null || !pc.Connected) return null;
                return pc.IsUtp ? "\uE701" : "\uE839";
            };
            peersList.CellGlyphColor = delegate(ListViewItem it, int col)
            {
                PeerConnection pc = it.Tag as PeerConnection;
                if (pc != null && pc.IsUtp) return Theme.Green;
                return Theme.Accent;
            };
            peersList.Dock = DockStyle.Fill;
            peersList.IconProvider = delegate(ListViewItem it)
            {
                PeerConnection pc = it.Tag as PeerConnection;
                if (pc == null || pc.Remote == null || !Settings.ShowFlags) return null;
                return FlagFactory.Get(GeoIp.Get(pc.Remote.Address));
            };
            trkList = new ThemedList();
            AddCol(trkList, "URL", 430, false, "\uE71B");
            AddCol(trkList, "Status", 200, false, "\uE946");
            AddCol(trkList, "Seeds", 100, true, "\uE898");
            AddCol(trkList, "Leechers", 110, true, "\uE896");
            AddCol(trkList, "Peers", 90, true, "\uE716");
            AddCol(trkList, "Last Announce", 180, false, "\uE787");
            trkList.AddFiller();
            trkSort.DescFirst = new int[] { 2, 3, 4, 5 };
            RestoreListPrefs(trkList, Settings.ColsTrk, Settings.SortTrk, Settings.OrdTrk, trkSort);
            trkList.HeaderRightClick += ShowColumnMenu;
            trkList.ColumnClick += delegate(object s, ColumnClickEventArgs a) { ClickSort(trkList, trkSort, a.Column); };
            trkList.Dock = DockStyle.Fill;

            tabs = new TabStrip();
            tabs.Tabs.Add("General");
            tabs.Tabs.Add("Files");
            tabs.Tabs.Add("Peers|tab");
            tabs.Tabs.Add("Trackers");
            tabs.Glyphs.Add("\uE946");
            tabs.Glyphs.Add("\uE8B7");
            tabs.Glyphs.Add("\uE716");
            tabs.Glyphs.Add("\uE774");
            tabs.Dock = DockStyle.Top;
            tabs.SelectedChanged += delegate(object s, EventArgs a) { ShowTab(); UpdateDetails(); };

            split.Panel2.Controls.Add(info);
            split.Panel2.Controls.Add(filesList);
            split.Panel2.Controls.Add(peersList);
            split.Panel2.Controls.Add(trkList);
            split.Panel2.Controls.Add(tabs);
            ShowTab();

            status = new StatusBar2();

            Controls.Add(split);
            Controls.Add(toolbar);
            Controls.Add(status);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate(object s, EventArgs a) { RefreshAll(); CheckIncoming(); };
        }

        void ShowTab()
        {
            int i = tabs.SelectedIndex;
            info.Visible = i == 0;
            filesList.Visible = i == 1;
            peersList.Visible = i == 2;
            trkList.Visible = i == 3;
        }

        void DoLayout()
        {
            if (toolbar == null || split == null || status == null) return;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            toolbar.SetBounds(0, 0, w, toolbar.Height);
            status.SetBounds(0, h - status.Height, w, status.Height);
            int top = toolbar.Height;
            int mh = Math.Max(10, h - top - status.Height);
            split.SetBounds(0, top, w, mh);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            DoLayout();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.StyleWindow(this);
        }

        // ------------------------------------------------------------ window state / theme

        void RestoreWindow()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w, h;
            if (Settings.WinX == -1)
            {
                w = Math.Min(Theme.S(1100), wa.Width);
                h = Math.Min(Theme.S(680), wa.Height);
            }
            else
            {
                w = Math.Min(Settings.WinW, wa.Width);
                h = Math.Min(Settings.WinH, wa.Height);
            }
            Rectangle r = new Rectangle(0, 0, w, h);
            bool placed = false;
            if (Settings.WinX != -1)
            {
                Rectangle want = new Rectangle(Settings.WinX, Settings.WinY, w, h);
                foreach (Screen sc in Screen.AllScreens)
                {
                    Rectangle inter = Rectangle.Intersect(sc.WorkingArea, want);
                    if (inter.Width > 100 && inter.Height > 100) { r = want; placed = true; break; }
                }
            }
            if (!placed)
            {
                r.X = wa.X + (wa.Width - w) / 2;
                r.Y = wa.Y + (wa.Height - h) / 2;
            }
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            if (Settings.WinMax) WindowState = FormWindowState.Maximized;
        }

        void SaveWindow()
        {
            Settings.WinMax = WindowState == FormWindowState.Maximized;
            Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            Settings.WinX = b.X;
            Settings.WinY = b.Y;
            Settings.WinW = b.Width;
            Settings.WinH = b.Height;
            if (split != null && split.Height > 0)
                Settings.SplitDist = Math.Max(10, Math.Min(90, split.SplitterDistance * 100 / split.Height));
            if (list != null)
            {
                Settings.ColsMain = ColsToString(list);
                Settings.SortMain = SortToString(sortCol, sortAsc);
                Settings.OrdMain = OrderToString(list);
            }
            if (filesList != null)
            {
                Settings.ColsFiles = ColsToString(filesList);
                Settings.SortFiles = SortToString(filesSort.Col, filesSort.Asc);
                Settings.OrdFiles = OrderToString(filesList);
            }
            if (peersList != null)
            {
                Settings.ColsPeers = ColsToString(peersList);
                Settings.SortPeers = SortToString(peersSort.Col, peersSort.Asc);
                Settings.OrdPeers = OrderToString(peersList);
            }
            if (trkList != null)
            {
                Settings.ColsTrk = ColsToString(trkList);
                Settings.SortTrk = SortToString(trkSort.Col, trkSort.Asc);
                Settings.OrdTrk = OrderToString(trkList);
            }
        }

        void ApplyThemeAll()
        {
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            split.BackColor = Theme.Window;
            split.Panel1.BackColor = Theme.Content;
            split.Panel2.BackColor = Theme.Content;
            split.SplitterWidth = Theme.S(5);
            list.ApplyTheme();
            filesList.ApplyTheme();
            peersList.ApplyTheme();
            trkList.ApplyTheme();
            Theme.StyleWindow(this);
            DoLayout();
            Invalidate(true);
        }

        void SetSplitter()
        {
            try
            {
                int pct = Settings.SplitDist > 0 ? Settings.SplitDist : 62;
                int d = split.Height * pct / 100;
                int min = Theme.S(120);
                int max = split.Height - Theme.S(170) - split.SplitterWidth;
                if (max < min) max = min;
                split.Panel1MinSize = Theme.S(100);
                split.Panel2MinSize = Theme.S(120);
                split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(max, d));
                split.FixedPanel = FixedPanel.Panel2;
            }
            catch (Exception) { }
        }

        void OnUserPrefChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (!IsHandleCreated || IsDisposed) return;
            BeginInvoke(new Action(SystemThemeChanged));
        }

        void SystemThemeChanged()
        {
            Theme.Reload();
            if (lastDark != Theme.Dark || lastWin11 != Theme.Win11 || lastAccent != Theme.Accent)
            {
                lastDark = Theme.Dark;
                lastWin11 = Theme.Win11;
                lastAccent = Theme.Accent;
                ApplyThemeAll();
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            DoLayout();
            SetSplitter();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPrefChanged;
            RefreshAll();
            timer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            DoLayout();
            if (startArgs != null && startArgs.Length > 0) HandleArgs(startArgs);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            timer.Stop();
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
                tray = null;
            }
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPrefChanged;
            SaveWindow();
            Settings.Save();
            Visible = false;
            eng.Shutdown();
        }

        // ------------------------------------------------------------ helpers

        List<Torrent> Selected()
        {
            List<Torrent> r = new List<Torrent>();
            foreach (ListViewItem it in list.SelectedItems)
            {
                Torrent t = it.Tag as Torrent;
                if (t != null) r.Add(t);
            }
            return r;
        }

        static string PrioMark(Torrent t)
        {
            return t.Priority >= 2 ? " \u25B2" : (t.Priority <= 0 ? " \u25BC" : "");
        }

        static string StatusText(Torrent t)
        {
            switch (t.State)
            {
                case TState.Paused: return Loc.T(t.Complete ? "Completed" : "Stopped");
                case TState.Checking:
                    return Loc.T("Checking") + " " + ((int)(t.Progress * 100)).ToString() + "%";
                case TState.Metadata: return Loc.T("Fetching metadata");
                case TState.Downloading: return Loc.T(t.DownRate > 0 ? "Downloading" : "Stalled");
                case TState.Seeding: return Loc.T("Seeding");
                case TState.Error: return Loc.T("Error") + ": " + t.ErrorText;
            }
            return "";
        }

        static Color ProgressColorFor(Torrent t)
        {
            if (t == null) return Theme.Accent;
            if (t.State == TState.Error) return Theme.Red;
            if (t.State == TState.Paused) return Theme.Gray;
            if (t.Complete) return Theme.Blue;
            return Theme.Accent;
        }

        static Color StatusColorFor(Torrent t)
        {
            switch (t.State)
            {
                case TState.Error: return Theme.Red;
                case TState.Seeding: return Theme.Green;
                case TState.Paused: return Theme.Red;
            }
            return Theme.Text;
        }

        static string Pct(double p)
        {
            if (p >= 1) return "100%";
            return (Math.Floor(p * 1000) / 10).ToString("0.0", CultureInfo.CurrentCulture) + "%";
        }

        int CompareTorrents(Torrent a, Torrent b)
        {
            int c = 0;
            switch (sortCol)
            {
                case 0: c = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); break;
                case 1: c = a.TotalSize.CompareTo(b.TotalSize); break;
                case 2: c = a.Progress.CompareTo(b.Progress); break;
                case 3: c = ((int)a.State).CompareTo((int)b.State); break;
                case 4: c = a.SeedCount.CompareTo(b.SeedCount); break;
                case 5: c = (a.PeerCount - a.SeedCount).CompareTo(b.PeerCount - b.SeedCount); break;
                case 6: c = a.DownRate.CompareTo(b.DownRate); break;
                case 7: c = a.EtaSeconds.CompareTo(b.EtaSeconds); break;
                case 8: c = a.UpRate.CompareTo(b.UpRate); break;
            }
            if (!sortAsc) c = -c;
            if (c == 0) c = a.AddedOn.CompareTo(b.AddedOn);
            return c;
        }

        // ------------------------------------------------------------ periodic refresh

        void RefreshAll()
        {
            Torrent[] all = eng.Snapshot();
            double down = 0;
            foreach (Torrent t in all) down += t.DownRate;
            if (tray != null) tray.Text = "TorrentLite  \u2193 " + Util.FormatSpeed(down);

            UpdateList(all);
            UpdateToolbarState();
            UpdateDetails();
            List<string> sections = new List<string>();
            sections.Add(Loc.T("Torrents") + ": " + all.Length);
            sections.Add("\u2193 " + Util.FormatSpeed(down));
            sections.Add(Loc.T("Connections") + ": " + eng.PeerCount);
            if (shutdownArmed) sections.Add("\u23FB " + Loc.T("Shutdown when done"));
            status.Set(sections.ToArray());
            list.FitLast();
            CheckShutdown(all);
        }

        void UpdateList(Torrent[] all)
        {
            List<Torrent> vis = new List<Torrent>(all);
            if (sortCol >= 0) vis.Sort(CompareTorrents);
            else vis.Sort(delegate(Torrent a, Torrent b) { return a.AddedOn.CompareTo(b.AddedOn); });

            bool same = list.Items.Count == vis.Count;
            for (int i = 0; same && i < vis.Count; i++)
                if (!object.ReferenceEquals(list.Items[i].Tag, vis[i])) same = false;

            if (!same)
            {
                List<Torrent> selected = Selected();
                suppressSel = true;
                list.BeginUpdate();
                list.Items.Clear();
                foreach (Torrent t in vis)
                {
                    ListViewItem it = new ListViewItem(t.Name);
                    it.UseItemStyleForSubItems = false;
                    it.Tag = t;
                    for (int k = 1; k < list.Columns.Count; k++) it.SubItems.Add("");
                    list.Items.Add(it);
                    if (selected.Contains(t)) it.Selected = true;
                }
                list.EndUpdate();
                suppressSel = false;
            }

            foreach (ListViewItem it in list.Items)
            {
                Torrent t = (Torrent)it.Tag;
                SetText(it, 0, t.Name);
                SetText(it, 1, t.Meta == null ? "-" : Util.FormatSize(t.SelectedSize));
                double pr = t.Progress;
                it.SubItems[2].Tag = (float)pr;
                SetText(it, 2, Pct(pr));
                SetText(it, 3, StatusText(t) + PrioMark(t));
                it.SubItems[3].ForeColor = StatusColorFor(t);
                int seeds = t.SeedCount;
                int swarmSeeds = t.SwarmSeeds;
                int swarmLeech = t.SwarmLeechers;
                SetText(it, 4, seeds + (swarmSeeds >= 0 ? " (" + swarmSeeds + ")" : ""));
                SetText(it, 5, (t.PeerCount - seeds) + (swarmLeech >= 0 ? " (" + swarmLeech + ")" : ""));
                bool running = t.State == TState.Downloading || t.State == TState.Seeding || t.State == TState.Metadata;
                SetText(it, 6, running ? Util.FormatSpeed(t.DownRate) : "");
                string eta = (t.Complete || t.State != TState.Downloading) ? "" : Util.FormatEta(t.EtaSeconds);
                SetText(it, 7, eta);
                SetText(it, 8, running ? Util.FormatSpeed(t.UpRate) : "");
            }
            list.Invalidate();
        }

        static void SetText(ListViewItem it, int col, string s)
        {
            if (it.SubItems[col].Text != s) it.SubItems[col].Text = s;
        }

        void UpdateToolbarState()
        {
            List<Torrent> sel = Selected();
            bool canResume = false, canPause = false;
            foreach (Torrent t in sel)
            {
                if (t.State == TState.Paused || t.State == TState.Error) canResume = true;
                else canPause = true;
            }
            bool any = sel.Count > 0;
            if (tiResume.Enabled != canResume || tiPause.Enabled != canPause || tiRemove.Enabled != any)
            {
                tiResume.Enabled = canResume;
                tiPause.Enabled = canPause;
                tiRemove.Enabled = any;
                toolbar.Invalidate();
            }
        }

        // ------------------------------------------------------------ details

        void UpdateDetails()
        {
            List<Torrent> sel = Selected();
            Torrent t = sel.Count > 0 ? sel[0] : null;
            info.T = t;
            switch (tabs.SelectedIndex)
            {
                case 0: info.Invalidate(); break;
                case 1: UpdateFiles(t); break;
                case 2: UpdatePeers(t); break;
                case 3: UpdateTrackers(t); break;
            }
            filesList.FitLast();
            peersList.FitLast();
            trkList.FitLast();
        }

        // ------------------------------------------------------------ sorting of the lower lists

        void ClickSort(ThemedList lv, SortState ss, int col)
        {
            if (col < 0 || col >= lv.RealColumns) return;
            if (ss.Col == col) ss.Asc = !ss.Asc;
            else
            {
                ss.Col = col;
                ss.Asc = Array.IndexOf(ss.DescFirst, col) < 0;
            }
            lv.SetSort(ss.Col, ss.Asc);
            UpdateDetails();
        }

        static int CompareKey(object a, object b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            string sa = a as string;
            if (sa != null)
            {
                string sb = b as string;
                if (sb == null) sb = b.ToString();
                return string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase);
            }
            IComparable ca = a as IComparable;
            if (ca != null && a.GetType() == b.GetType()) return ca.CompareTo(b);
            return 0;
        }

        static void SyncList(ThemedList lv, SortState ss, object[] items, string[][] rows, float[] prog, object[][] keys)
        {
            if (ss != null && keys != null && ss.Col >= 0 && ss.Col < lv.RealColumns && items.Length > 1)
            {
                int n = items.Length;
                int[] idx = new int[n];
                for (int i = 0; i < n; i++) idx[i] = i;
                int col = ss.Col;
                bool asc = ss.Asc;
                object[][] k2 = keys;
                Array.Sort(idx, delegate(int x, int y)
                {
                    int c = CompareKey(k2[x][col], k2[y][col]);
                    if (!asc) c = -c;
                    if (c == 0) c = x.CompareTo(y);
                    return c;
                });
                object[] ni = new object[n];
                string[][] nr = new string[n][];
                float[] np = prog == null ? null : new float[n];
                for (int i = 0; i < n; i++)
                {
                    ni[i] = items[idx[i]];
                    nr[i] = rows[idx[i]];
                    if (np != null) np[i] = prog[idx[i]];
                }
                items = ni;
                rows = nr;
                prog = np;
            }

            bool same = lv.Items.Count == items.Length;
            for (int i = 0; same && i < items.Length; i++)
                if (!object.ReferenceEquals(lv.Items[i].Tag, items[i])) same = false;
            if (!same)
            {
                // the order changed (sorting) or rows came and went: rebuild, but keep selection and scroll position
                HashSet<object> sel = null;
                object topTag = null;
                if (lv.SelectedItems.Count > 0)
                {
                    sel = new HashSet<object>();
                    foreach (ListViewItem si in lv.SelectedItems)
                        if (si.Tag != null) sel.Add(si.Tag);
                }
                try
                {
                    ListViewItem ti = lv.TopItem;
                    if (ti != null) topTag = ti.Tag;
                }
                catch (Exception) { }
                lv.BeginUpdate();
                lv.Items.Clear();
                ListViewItem topNew = null;
                for (int i = 0; i < items.Length; i++)
                {
                    ListViewItem it = new ListViewItem(lv.Pad(rows[i]));
                    it.Tag = items[i];
                    lv.Items.Add(it);
                    if (sel != null && sel.Contains(items[i])) it.Selected = true;
                    if (topTag != null && object.ReferenceEquals(topTag, items[i])) topNew = it;
                }
                if (topNew != null)
                {
                    try { lv.TopItem = topNew; } catch (Exception) { }
                }
                lv.EndUpdate();
            }
            for (int i = 0; i < items.Length; i++)
            {
                ListViewItem it = lv.Items[i];
                string[] c = rows[i];
                for (int k = 0; k < c.Length; k++)
                    if (it.SubItems[k].Text != c[k]) it.SubItems[k].Text = c[k];
                if (prog != null && lv.ProgressColumn >= 0) it.SubItems[lv.ProgressColumn].Tag = prog[i];
            }
            lv.Invalidate();
        }

        static string PrioName(byte p)
        {
            switch (p)
            {
                case 0: return Loc.T("Do not download");
                case 1: return Loc.T("Low");
                case 3: return Loc.T("High");
            }
            return Loc.T("Normal");
        }

        void ToggleFile(ListViewItem it)
        {
            FileEntry fe = it.Tag as FileEntry;
            Torrent t = filesTorrent;
            if (fe == null || t == null || t.FilePrio == null || fe.Index >= t.FilePrio.Length) return;
            byte cur = t.FilePrio[fe.Index];
            t.SetFilePrio(new int[] { fe.Index }, cur > 0 ? (byte)0 : (byte)2);
            RefreshAll();
        }

        void ApplyFilePrio(List<int> idx, byte prio)
        {
            Torrent t = filesTorrent;
            if (t == null) return;
            t.SetFilePrio(idx, prio);
            RefreshAll();
        }

        void ShowFilesContext(Point where)
        {
            Torrent t = filesTorrent;
            if (t == null || t.Meta == null || t.FilePrio == null) return;
            List<int> sel = new List<int>();
            foreach (ListViewItem it in filesList.SelectedItems)
            {
                FileEntry fe = it.Tag as FileEntry;
                if (fe != null) sel.Add(fe.Index);
            }
            if (sel.Count == 0) return;
            List<int> all = new List<int>();
            for (int i = 0; i < t.Meta.Files.Count; i++) all.Add(i);
            byte cur = t.FilePrio[sel[0]];

            if (ctx != null) ctx.Dispose();
            ContextMenuStrip m = NewMenu(true);
            FileEntry firstFe = FirstSelectedFile();
            m.Items.Add(MiText(Loc.T("Open"), delegate() { OpenFileEntry(firstFe); }, true));
            m.Items.Add(MiText(Loc.T("Open File Location"), delegate() { OpenFileEntryLocation(firstFe); }, true));
            m.Items.Add(Sep());
            m.Items.Add(MiText(Loc.T("File priority"), null, false));
            m.Items.Add(MiCheck(Loc.T("High"), delegate() { ApplyFilePrio(sel, 3); }, true, cur == 3));
            m.Items.Add(MiCheck(Loc.T("Normal"), delegate() { ApplyFilePrio(sel, 2); }, true, cur == 2));
            m.Items.Add(MiCheck(Loc.T("Low"), delegate() { ApplyFilePrio(sel, 1); }, true, cur == 1));
            m.Items.Add(MiCheck(Loc.T("Do not download"), delegate() { ApplyFilePrio(sel, 0); }, true, cur == 0));
            m.Items.Add(Sep());
            m.Items.Add(MiText(Loc.T("Select all files"), delegate() { ApplyFilePrio(all, 2); }, true));
            m.Items.Add(MiText(Loc.T("Deselect all files"), delegate() { ApplyFilePrio(all, 0); }, true));
            ctx = m;
            m.Show(filesList, where);
        }

        void UpdateFiles(Torrent t)
        {
            filesTorrent = (t != null && t.Meta != null) ? t : null;
            if (t == null || t.Meta == null)
            {
                if (filesList.Items.Count > 0) filesList.Items.Clear();
                return;
            }
            FileEntry[] fe = t.Meta.Files.ToArray();
            long[] fp = t.FileProgress();
            object[] items = new object[fe.Length];
            string[][] rows = new string[fe.Length][];
            float[] prog = new float[fe.Length];
            object[][] keys = new object[fe.Length][];
            for (int i = 0; i < fe.Length; i++)
            {
                items[i] = fe[i];
                double p = 1.0;
                if (fe[i].Length > 0) p = fp == null ? 0 : (double)fp[i] / fe[i].Length;
                if (p > 1) p = 1;
                prog[i] = (float)p;
                byte pr = (t.FilePrio != null && i < t.FilePrio.Length) ? t.FilePrio[i] : (byte)2;
                rows[i] = new string[] { fe[i].Path, Util.FormatSize(fe[i].Length), Pct(p), PrioName(pr) };
                keys[i] = new object[] { fe[i].Path, (long)fe[i].Length, p, (int)pr };
            }
            SyncList(filesList, filesSort, items, rows, prog, keys);
        }

        static string ConnText(PeerConnection p)
        {
            if (!p.Connected) return Loc.T("Connecting...");
            string s = p.IsUtp ? "\u00B5TP" : "TCP";
            if (p.Remote != null && p.Remote.AddressFamily == AddressFamily.InterNetworkV6) s += " \u00B7 IPv6";
            return s;
        }

        void UpdatePeers(Torrent t)
        {
            if (t == null)
            {
                if (peersList.Items.Count > 0) peersList.Items.Clear();
                return;
            }
            PeerConnection[] ps = t.PeersSnapshot();
            object[] items = new object[ps.Length];
            string[][] rows = new string[ps.Length][];
            float[] prog = new float[ps.Length];
            object[][] keys = new object[ps.Length][];
            for (int i = 0; i < ps.Length; i++)
            {
                PeerConnection p = ps[i];
                items[i] = p;
                double pg = p.Progress;
                double dr = p.DownRate;
                double ur = p.UpRate;
                prog[i] = (float)pg;
                rows[i] = new string[] {
                    p.Remote == null ? "" : p.Remote.ToString(),
                    p.Client,
                    ConnText(p),
                    Pct(pg),
                    dr > 0 ? Util.FormatSpeed(dr) : "",
                    ur > 0 ? Util.FormatSpeed(ur) : "" };
                string ck = !p.Connected ? "0" : (p.IsUtp ? "2" : "1");
                keys[i] = new object[] { Util.AddrKey(p.Remote), p.Client ?? "", ck, pg, dr, ur };
            }
            SyncList(peersList, peersSort, items, rows, prog, keys);
        }

        static string TrackerStatus(TrackerState s)
        {
            switch (s.StatusCode)
            {
                case 1: return Loc.T("Working");
                case 2: return Loc.T("Updating...");
                case 3: return Loc.T("Error") + ": " + s.Message;
            }
            return Loc.T("Not contacted");
        }

        void UpdateTrackers(Torrent t)
        {
            if (t == null)
            {
                if (trkList.Items.Count > 0) trkList.Items.Clear();
                return;
            }
            TrackerState[] ts = t.TrackerSnapshot();
            object[] items = new object[ts.Length];
            string[][] rows = new string[ts.Length][];
            object[][] keys = new object[ts.Length][];
            for (int i = 0; i < ts.Length; i++)
            {
                TrackerState s = ts[i];
                items[i] = s;
                keys[i] = new object[] { s.Url, (long)s.StatusCode, (long)s.Seeders, (long)s.Leechers, (long)s.PeersLast, s.LastAnnounce };
                rows[i] = new string[] {
                    s.Url,
                    TrackerStatus(s),
                    s.Seeders >= 0 ? s.Seeders.ToString() : "-",
                    s.Leechers >= 0 ? s.Leechers.ToString() : "-",
                    s.PeersLast.ToString(),
                    Util.FormatDate(s.LastAnnounce) };
            }
            SyncList(trkList, trkSort, items, rows, null, keys);
        }

        // ------------------------------------------------------------ actions

        void ResumeSel()
        {
            foreach (Torrent t in Selected())
            {
                Torrent tt = t;
                if (tt.State == TState.Paused || tt.State == TState.Error)
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate(object o) { tt.Resume(); eng.SaveSession(); });
            }
        }

        void PauseSel()
        {
            foreach (Torrent t in Selected())
            {
                if (t.State != TState.Paused && t.State != TState.Error) t.Pause();
            }
            eng.SaveSession();
        }

        void RemoveSel()
        {
            List<Torrent> sel = Selected();
            if (sel.Count == 0) return;
            bool del;
            using (ConfirmRemoveDialog d = new ConfirmRemoveDialog())
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                del = d.DeleteFiles;
            }
            foreach (Torrent t in sel)
            {
                Torrent tt = t;
                bool dd = del;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate(object o) { eng.Remove(tt, dd); });
            }
            System.Threading.Thread.Sleep(50);
            RefreshAll();
        }

        FileEntry FirstSelectedFile()
        {
            foreach (ListViewItem it in filesList.SelectedItems)
            {
                FileEntry fe = it.Tag as FileEntry;
                if (fe != null) return fe;
            }
            return null;
        }

        /// <summary>Opens a downloaded file with the program Windows has associated with it.</summary>
        void OpenPath(string p)
        {
            try
            {
                if (File.Exists(p) || Directory.Exists(p)) Process.Start(p);
                else MsgDialog.Show(this, "Error", "The file does not exist yet.");
            }
            catch (Exception) { }
        }

        void OpenFileEntry(FileEntry fe)
        {
            Torrent t = filesTorrent;
            if (fe == null || t == null) return;
            OpenPath(Path.Combine(t.SavePath, fe.Path));
        }

        void OpenFileEntryLocation(FileEntry fe)
        {
            Torrent t = filesTorrent;
            if (fe == null || t == null) return;
            try
            {
                string p = Path.Combine(t.SavePath, fe.Path);
                if (File.Exists(p))
                    Process.Start("explorer.exe", "/select,\"" + p + "\"");
                else if (Directory.Exists(Path.GetDirectoryName(p)))
                    Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(p) + "\"");
                else
                    MsgDialog.Show(this, "Error", "The file does not exist yet.");
            }
            catch (Exception) { }
        }

        void OpenContentSel()
        {
            List<Torrent> sel = Selected();
            if (sel.Count == 0) return;
            OpenPath(sel[0].ContentPath);
        }

        void OpenFolderSel()
        {
            List<Torrent> sel = Selected();
            if (sel.Count == 0) return;
            Torrent t = sel[0];
            try
            {
                string p = t.ContentPath;
                if (File.Exists(p))
                    Process.Start("explorer.exe", "/select,\"" + p + "\"");
                else if (Directory.Exists(p))
                    Process.Start("explorer.exe", "\"" + p + "\"");
                else if (Directory.Exists(t.SavePath))
                    Process.Start("explorer.exe", "\"" + t.SavePath + "\"");
            }
            catch (Exception) { }
        }

        void CopyMagnetSel()
        {
            List<Torrent> sel = Selected();
            if (sel.Count == 0) return;
            List<string> links = new List<string>();
            foreach (Torrent t in sel) links.Add(t.MagnetUri());
            try { Clipboard.SetText(string.Join(Environment.NewLine, links.ToArray())); } catch (Exception) { }
        }

        void RecheckSel()
        {
            foreach (Torrent t in Selected())
            {
                Torrent tt = t;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate(object o) { tt.ForceRecheck(); });
            }
        }

        void ReannounceSel()
        {
            foreach (Torrent t in Selected()) t.ForceReannounce();
        }

        void SelectAllRows()
        {
            foreach (ListViewItem it in list.Items) it.Selected = true;
        }

        void CheckIncoming()
        {
            if (incomingBusy) return;
            string p = Path.Combine(eng.DataDir, "incoming.txt");
            string[] lines;
            try
            {
                if (!File.Exists(p)) return;
                lines = File.ReadAllLines(p);
                File.Delete(p);
            }
            catch (Exception) { return; }
            foreach (string l0 in lines)
            {
                if (l0.Trim() == "/exit")
                {
                    ExitApp();
                    return;
                }
            }
            incomingBusy = true;
            try
            {
                RestoreFromTray();
                List<string> args = new List<string>();
                foreach (string l in lines)
                {
                    string t = l.Trim();
                    if (t.Length > 0) args.Add(t);
                }
                if (args.Count > 0) HandleArgs(args.ToArray());
            }
            finally { incomingBusy = false; }
        }

        void ToggleShutdown()
        {
            shutdownArmed = !shutdownArmed;
            sawActive = false;
            tiShutdown.Checked = shutdownArmed;
            toolbar.Invalidate();
            RefreshAll();
        }

        void CheckShutdown(Torrent[] all)
        {
            if (!shutdownArmed || shutdownDialogOpen) return;
            bool active = false;
            foreach (Torrent t in all)
            {
                if (t.State == TState.Downloading || t.State == TState.Metadata || t.State == TState.Checking)
                {
                    active = true;
                    break;
                }
            }
            if (active) { sawActive = true; return; }
            if (!sawActive) return;

            shutdownDialogOpen = true;
            DialogResult r;
            using (ShutdownDialog d = new ShutdownDialog(30))
            {
                r = d.ShowDialog(this);
            }
            shutdownDialogOpen = false;
            shutdownArmed = false;
            sawActive = false;
            tiShutdown.Checked = false;
            toolbar.Invalidate();
            if (r == DialogResult.OK) PowerOff();
        }

        void PowerOff()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", "/s /t 15");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch (Exception) { }
            exiting = true;
            Close();
        }

        void OptionsClick()
        {
            using (SettingsDialog d = new SettingsDialog())
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                d.Commit();
            }
            eng.ApplyLimits();
            eng.ApplyNetworkSettings();
            Theme.Reload();
            lastDark = Theme.Dark;
            lastWin11 = Theme.Win11;
            lastAccent = Theme.Accent;
            ApplyThemeAll();
            RefreshAll();
        }

        void AddTorrentClick()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Multiselect = true;
                d.Filter = Loc.T("Torrent files") + " (*.torrent)|*.torrent|" + Loc.T("All files") + " (*.*)|*.*";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                AddTorrentFiles(d.FileNames);
            }
        }

        void AddMagnetClick()
        {
            using (MagnetDialog d = new MagnetDialog())
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                AddMagnets(d.Links);
            }
        }

        void PasteMagnet()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                string c = Clipboard.GetText();
                if (c == null) return;
                List<string> links = new List<string>();
                foreach (string part in c.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    if (part.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) links.Add(part.Trim());
                if (links.Count > 0) AddMagnets(links);
            }
            catch (Exception) { }
        }

        void HandleArgs(string[] args)
        {
            List<string> files = new List<string>();
            List<string> magnets = new List<string>();
            foreach (string a in args)
            {
                if (a.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) magnets.Add(a);
                else if (File.Exists(a)) files.Add(a);
            }
            if (files.Count > 0) AddTorrentFiles(files.ToArray());
            if (magnets.Count > 0) AddMagnets(magnets);
        }

        string EnsureDir(string p)
        {
            if (string.IsNullOrEmpty(p)) p = Settings.DownloadDir;
            try { Directory.CreateDirectory(p); } catch (Exception) { }
            return p;
        }

        void AddFileSafe(byte[] data, string savePath, bool paused)
        {
            try
            {
                eng.AddFile(data, EnsureDir(savePath), paused);
            }
            catch (InvalidOperationException)
            {
                MsgDialog.Show(this, "Torrent", "This torrent is already in the list.");
            }
            catch (Exception)
            {
                MsgDialog.Show(this, "Error", "Invalid torrent file.");
            }
        }

        void AddTorrentFiles(string[] files)
        {
            if (files.Length == 1 && Settings.AskOnAdd)
            {
                byte[] data;
                TorrentMeta meta;
                try
                {
                    data = File.ReadAllBytes(files[0]);
                    meta = TorrentMeta.Parse(data);
                }
                catch (Exception)
                {
                    MsgDialog.Show(this, "Error", "Invalid torrent file.");
                    return;
                }
                string save;
                bool paused;
                using (AddTorrentDialog dlg = new AddTorrentDialog(meta.Name, meta.TotalLength, meta.Files.Count, false, Settings.DownloadDir))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    save = dlg.SavePath;
                    paused = dlg.StartPaused;
                    Settings.StartOnAdd = !paused;
                    if (save.Length > 0) Settings.DownloadDir = save;
                    Settings.Save();
                }
                AddFileSafe(data, save, paused);
            }
            else
            {
                foreach (string f in files)
                {
                    byte[] data;
                    try { data = File.ReadAllBytes(f); }
                    catch (Exception) { continue; }
                    AddFileSafe(data, Settings.DownloadDir, false);
                }
            }
            RefreshAll();
        }

        void AddMagnetSafe(MagnetLink ml, string save, bool paused)
        {
            try
            {
                eng.AddMagnet(ml, EnsureDir(save), paused);
            }
            catch (InvalidOperationException)
            {
                MsgDialog.Show(this, "Torrent", "This torrent is already in the list.");
            }
            catch (Exception)
            {
                MsgDialog.Show(this, "Error", "Invalid magnet link.");
            }
        }

        void AddMagnets(List<string> links)
        {
            List<MagnetLink> ok = new List<MagnetLink>();
            foreach (string l in links)
            {
                MagnetLink ml = MagnetLink.Parse(l);
                if (ml == null) MsgDialog.Show(this, "Error", "Invalid magnet link.");
                else ok.Add(ml);
            }
            if (ok.Count == 1 && Settings.AskOnAdd)
            {
                MagnetLink ml = ok[0];
                string nm = string.IsNullOrEmpty(ml.Name) ? Util.Hex(ml.Hash) : ml.Name;
                string save;
                bool paused;
                using (AddTorrentDialog dlg = new AddTorrentDialog(nm, 0, 0, true, Settings.DownloadDir))
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    save = dlg.SavePath;
                    paused = dlg.StartPaused;
                    Settings.StartOnAdd = !paused;
                    if (save.Length > 0) Settings.DownloadDir = save;
                    Settings.Save();
                }
                AddMagnetSafe(ml, save, paused);
            }
            else
            {
                foreach (MagnetLink ml in ok) AddMagnetSafe(ml, Settings.DownloadDir, false);
            }
            RefreshAll();
        }

        // ------------------------------------------------------------ context menu

        ToolStripMenuItem Mi(string text, Action act, bool enabled)
        {
            return MiText(Loc.T(text), act, enabled);
        }

        /// <summary>Menu item whose text is already final (not looked up in the translation table).</summary>
        /// <summary>Right click on a column header: tick the columns that should be visible.</summary>
        void ShowColumnMenu(ThemedList lv, Point where)
        {
            if (ctx != null) ctx.Dispose();
            ContextMenuStrip m = NewMenu(true);
            for (int pos = 0; pos < lv.RealColumns; pos++)
            {
                int i = 0;
                for (int k = 0; k < lv.RealColumns; k++)
                    if (lv.Columns[k].DisplayIndex == pos) { i = k; break; }
                int ci = i;
                ThemedList target = lv;
                bool shown = !lv.IsHidden(i);
                bool canToggle = i > 0 && (!shown || lv.VisibleColumns > 1);
                string name = Loc.T(lv.Columns[i].Text);
                m.Items.Add(MiCheck(name, delegate() { target.SetHidden(ci, shown); }, canToggle, shown));
            }
            ctx = m;
            m.Show(lv, where);
        }

        /// <summary>A themed menu with room around the items; checks gets the column for the tick marks.</summary>
        ContextMenuStrip NewMenu(bool checks)
        {
            ContextMenuStrip m = new ThemedMenu();
            m.Renderer = new ThemedRenderer();
            m.ShowImageMargin = false;
            m.ShowCheckMargin = false;                       // ticks are drawn by the renderer at the end of the text
            m.BackColor = Theme.Content;
            m.ForeColor = Theme.Text;
            m.Font = Theme.Font;
            m.Padding = new Padding(0, Theme.Win11 ? Theme.S(4) : 0, 0, Theme.Win11 ? Theme.S(4) : 0);
            MenuRounding.Hook(m);
            return m;
        }

        static ToolStripSeparator Sep()
        {
            ToolStripSeparator sp = new ToolStripSeparator();
            sp.Margin = new Padding(0, Theme.S(4), 0, Theme.S(4));
            return sp;
        }

        ToolStripMenuItem MiCheck(string text, Action act, bool enabled, bool isChecked)
        {
            ToolStripMenuItem mi = MiText(text, act, enabled);
            mi.Checked = isChecked;
            int vp = Theme.S(Theme.Win11 ? 8 : 6);
            mi.Padding = new Padding(Theme.S(8), vp, Theme.S(34), vp);   // room on the right for the tick
            return mi;
        }

        ToolStripMenuItem MiText(string text, Action act, bool enabled)
        {
            ToolStripMenuItem mi = new ToolStripMenuItem(text);
            mi.Enabled = enabled;
            mi.ForeColor = enabled ? Theme.Text : Theme.TextDim;
            mi.BackColor = Theme.Content;
            int vp = Theme.S(Theme.Win11 ? 8 : 6);
            mi.Padding = new Padding(Theme.S(8), vp, Theme.S(14), vp);
            mi.Margin = Theme.Win11 ? new Padding(0, Theme.S(1), 0, Theme.S(1)) : new Padding(0);
            if (act != null) mi.Click += delegate(object s, EventArgs a) { act(); };
            return mi;
        }

        void SetTorrentPrio(int prio)
        {
            foreach (Torrent t in Selected()) t.Priority = prio;
            eng.SaveSession();
            RefreshAll();
        }

        void ShowContext(Point where)
        {
            List<Torrent> sel = Selected();
            if (sel.Count == 0) return;
            bool canResume = false, canPause = false;
            foreach (Torrent t in sel)
            {
                if (t.State == TState.Paused || t.State == TState.Error) canResume = true;
                else canPause = true;
            }
            if (ctx != null) ctx.Dispose();
            ContextMenuStrip m = NewMenu(true);
            m.Items.Add(Mi("Resume", ResumeSel, canResume));
            m.Items.Add(Mi("Stop", PauseSel, canPause));
            m.Items.Add(Sep());
            int curPrio = sel[0].Priority;
            m.Items.Add(MiText(Loc.T("Torrent priority"), null, false));
            m.Items.Add(MiCheck(Loc.T("High"), delegate() { SetTorrentPrio(2); }, true, curPrio == 2));
            m.Items.Add(MiCheck(Loc.T("Normal"), delegate() { SetTorrentPrio(1); }, true, curPrio == 1));
            m.Items.Add(MiCheck(Loc.T("Low"), delegate() { SetTorrentPrio(0); }, true, curPrio == 0));
            m.Items.Add(Sep());
            m.Items.Add(Mi("Open", OpenContentSel, true));
            m.Items.Add(Mi("Open File Location", OpenFolderSel, true));
            m.Items.Add(Mi("Copy Magnet Link", CopyMagnetSel, true));
            m.Items.Add(Mi("Force Recheck", RecheckSel, true));
            m.Items.Add(Mi("Force Reannounce", ReannounceSel, true));
            m.Items.Add(Sep());
            m.Items.Add(Mi("Remove", RemoveSel, true));
            m.Items.Add(Sep());
            m.Items.Add(Mi("Select All", SelectAllRows, true));
            ctx = m;
            m.Show(list, where);
        }

        // ------------------------------------------------------------ drag & drop / keys

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text))
                e.Effect = DragDropEffects.Copy;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    List<string> tf = new List<string>();
                    foreach (string f in files)
                        if (f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) tf.Add(f);
                    if (tf.Count > 0) BeginInvoke(new Action<string[]>(AddTorrentFiles), new object[] { tf.ToArray() });
                }
                else if (e.Data.GetDataPresent(DataFormats.Text))
                {
                    string text = (string)e.Data.GetData(DataFormats.Text);
                    List<string> links = new List<string>();
                    foreach (string part in text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        if (part.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) links.Add(part.Trim());
                    if (links.Count > 0) BeginInvoke(new Action<List<string>>(AddMagnets), new object[] { links });
                }
            }
            catch (Exception) { }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Delete && list.Focused)
            {
                RemoveSel();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.O)
            {
                AddTorrentClick();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.V)
            {
                PasteMagnet();
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.A && list.Focused)
            {
                SelectAllRows();
                e.Handled = true;
            }
        }
    }
}
