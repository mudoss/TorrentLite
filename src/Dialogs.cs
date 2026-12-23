using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace TorrentLite
{
    public class ThemedDialog : Form
    {
        public ThemedDialog(string title)
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = Loc.T(title);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            Font = Theme.Font;
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.StyleWindow(this);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected Label AddLabel(string text, int x, int y, int w, int h, bool dim, bool bold)
        {
            Label l = new Label();
            l.AutoSize = false;
            l.Text = Loc.T(text);
            l.Bounds = new Rectangle(x, y, w, h);
            l.BackColor = Theme.Window;
            l.ForeColor = dim ? Theme.TextDim : Theme.Text;
            l.Font = bold ? Theme.FontBold : Theme.Font;
            l.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(l);
            return l;
        }

        protected FlatButton AddButton(string text, int x, int y, int w, DialogResult dr, bool primary)
        {
            FlatButton b = new FlatButton();
            b.Text = text;
            b.Bounds = new Rectangle(x, y, w, Theme.S(30));
            b.DialogResult = dr;
            b.Primary = primary;
            Controls.Add(b);
            return b;
        }

        protected TextField AddField(int x, int y, int w, string text)
        {
            TextField f = new TextField();
            f.Bounds = new Rectangle(x, y, w, Theme.S(30));
            f.Text = text;
            Controls.Add(f);
            return f;
        }

        protected static bool PickFolder(IWin32Window owner, TextField field)
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = Loc.T("Select a folder");
                try { if (Directory.Exists(field.Text)) d.SelectedPath = field.Text; } catch (Exception) { }
                if (d.ShowDialog(owner) == DialogResult.OK)
                {
                    field.Text = d.SelectedPath;
                    return true;
                }
            }
            return false;
        }
    }

    // -------------------------------------------------------------------------------------

    public class MsgDialog : ThemedDialog
    {
        MsgDialog(string title, string text) : base(title)
        {
            int w = Theme.S(420);
            int pad = Theme.S(22);
            Size sz = TextRenderer.MeasureText(text, Theme.Font, new Size(w - pad * 2, 2000), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            int th = Math.Max(Theme.S(24), sz.Height + Theme.S(6));
            ClientSize = new Size(w, pad + th + Theme.S(60));
            Label l = AddLabel(text, pad, pad, w - pad * 2, th, false, false);
            l.TextAlign = ContentAlignment.TopLeft;
            FlatButton ok = AddButton("OK", w - pad - Theme.S(96), pad + th + Theme.S(16), Theme.S(96), DialogResult.OK, true);
            AcceptButton = ok;
        }

        public static void Show(IWin32Window owner, string title, string text)
        {
            using (MsgDialog d = new MsgDialog(title, text))
            {
                d.ShowDialog(owner);
            }
        }
    }

    // -------------------------------------------------------------------------------------

    public class MagnetDialog : ThemedDialog
    {
        readonly TextField box;

        public MagnetDialog() : base("Add Magnet Link")
        {
            int w = Theme.S(540);
            int pad = Theme.S(20);
            ClientSize = new Size(w, Theme.S(250));
            AddLabel("Paste one or more magnet links (one per line):", pad, pad, w - pad * 2, Theme.S(24), false, false);
            box = new TextField();
            box.Multiline = true;
            box.Bounds = new Rectangle(pad, pad + Theme.S(32), w - pad * 2, Theme.S(120));
            Controls.Add(box);
            try
            {
                if (Clipboard.ContainsText())
                {
                    string c = Clipboard.GetText();
                    if (c != null && c.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
                        box.Text = c.Trim();
                }
            }
            catch (Exception) { }
            int by = Theme.S(250) - Theme.S(30) - pad;
            AddButton("OK", w - pad - Theme.S(96) * 2 - Theme.S(10), by, Theme.S(96), DialogResult.OK, true);
            AddButton("Cancel", w - pad - Theme.S(96), by, Theme.S(96), DialogResult.Cancel, false);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            box.Box.Focus();
            box.Box.SelectionStart = box.Box.TextLength;
        }

        public List<string> Links
        {
            get
            {
                List<string> r = new List<string>();
                string[] parts = box.Text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string t = parts[i].Trim();
                    if (t.Length > 0) r.Add(t);
                }
                return r;
            }
        }
    }

    // -------------------------------------------------------------------------------------

    public class AddTorrentDialog : ThemedDialog
    {
        readonly TextField path;
        readonly CheckField start;

        public AddTorrentDialog(string name, long size, int files, bool magnet, string defaultPath) : base("Add Torrent")
        {
            int w = Theme.S(560);
            int pad = Theme.S(22);
            int lw = Theme.S(100);
            int y = pad;
            ClientSize = new Size(w, Theme.S(260));

            AddLabel("Name", pad, y, lw, Theme.S(26), true, false);
            AddLabel(name, pad + lw, y, w - pad * 2 - lw, Theme.S(26), false, true);
            y += Theme.S(32);
            AddLabel("Size", pad, y, lw, Theme.S(26), true, false);
            string info;
            if (magnet) info = Loc.T("Metadata will be downloaded from peers");
            else info = Util.FormatSize(size) + "  \u00B7  " + files + " " + Loc.T("File(s)");
            AddLabel(info, pad + lw, y, w - pad * 2 - lw, Theme.S(26), false, false);
            y += Theme.S(40);

            AddLabel("Save to:", pad, y, w - pad * 2, Theme.S(22), true, false);
            y += Theme.S(26);
            int bw = Theme.S(100);
            path = AddField(pad, y, w - pad * 2 - bw - Theme.S(8), defaultPath);
            FlatButton browse = AddButton("Browse...", w - pad - bw, y, bw, DialogResult.None, false);
            browse.Click += delegate(object s, EventArgs a) { PickFolder(this, path); };
            y += Theme.S(44);

            start = new CheckField();
            start.Text = "Start torrent";
            start.Checked = Settings.StartOnAdd;
            start.Bounds = new Rectangle(pad, y, w - pad * 2, Theme.S(26));
            Controls.Add(start);

            int by = Theme.S(260) - Theme.S(30) - pad;
            FlatButton ok = AddButton("Add", w - pad - Theme.S(96) * 2 - Theme.S(10), by, Theme.S(96), DialogResult.OK, true);
            AddButton("Cancel", w - pad - Theme.S(96), by, Theme.S(96), DialogResult.Cancel, false);
            AcceptButton = ok;
        }

        public string SavePath { get { return path.Text.Trim(); } }
        public bool StartPaused { get { return !start.Checked; } }
    }

    // -------------------------------------------------------------------------------------

    public class ConfirmRemoveDialog : ThemedDialog
    {
        readonly CheckField del;

        public ConfirmRemoveDialog() : base("Remove torrent?")
        {
            int w = Theme.S(440);
            int pad = Theme.S(22);
            ClientSize = new Size(w, Theme.S(170));
            AddLabel("Remove the selected torrent(s) from the list?", pad, pad, w - pad * 2, Theme.S(28), false, false);
            del = new CheckField();
            del.Text = "Also delete downloaded files";
            del.Bounds = new Rectangle(pad, pad + Theme.S(40), w - pad * 2, Theme.S(26));
            Controls.Add(del);
            int by = Theme.S(170) - Theme.S(30) - pad;
            FlatButton ok = AddButton("Remove", w - pad - Theme.S(110) * 2 - Theme.S(10), by, Theme.S(110), DialogResult.OK, true);
            AddButton("Cancel", w - pad - Theme.S(110), by, Theme.S(110), DialogResult.Cancel, false);
            AcceptButton = ok;
        }

        public bool DeleteFiles { get { return del.Checked; } }
    }


    // -------------------------------------------------------------------------------------

    public class ShutdownDialog : ThemedDialog
    {
        readonly Label msg;
        readonly System.Windows.Forms.Timer tm;
        int left;

        string Msg()
        {
            return Loc.F("The computer will shut down in {0} seconds.", left);
        }

        public ShutdownDialog(int seconds) : base("Shutting down")
        {
            left = seconds;
            int w = Theme.S(460);
            int pad = Theme.S(22);
            ClientSize = new Size(w, Theme.S(170));
            TopMost = true;
            AddLabel("All downloads are finished.", pad, pad, w - pad * 2, Theme.S(26), false, true);
            msg = AddLabel(Msg(), pad, pad + Theme.S(34), w - pad * 2, Theme.S(26), false, false);
            int by = Theme.S(170) - Theme.S(30) - pad;
            AddButton("Shut down now", w - pad - Theme.S(140) * 2 - Theme.S(10), by, Theme.S(140), DialogResult.OK, true);
            AddButton("Cancel", w - pad - Theme.S(140), by, Theme.S(140), DialogResult.Cancel, false);
            tm = new System.Windows.Forms.Timer();
            tm.Interval = 1000;
            tm.Tick += delegate(object s, EventArgs a)
            {
                left--;
                if (left <= 0)
                {
                    tm.Stop();
                    DialogResult = DialogResult.OK;
                }
                else
                {
                    msg.Text = Msg();
                }
            };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            tm.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            tm.Stop();
            tm.Dispose();
            base.OnFormClosed(e);
        }
    }

    // -------------------------------------------------------------------------------------

    public class SettingsDialog : ThemedDialog
    {
        readonly TextField folder, port, maxPeers, maxGlobal, downLimit, upLimit;
        readonly Segmented style, mode, lang, enc;
        readonly CheckField askCheck, dhtCheck, pexCheck, lpdCheck, v6Check, flagsCheck, seedCheck;
        readonly int oldPort;
        const int FullHeight = 902;

        static TextField NumField(ThemedDialog d, TextField f)
        {
            f.Box.KeyPress += delegate(object s, KeyPressEventArgs e)
            {
                if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar)) e.Handled = true;
            };
            return f;
        }

        public SettingsDialog() : base("Options")
        {
            int w = Theme.S(600);
            int pad = Theme.S(24);
            int lw = Theme.S(250);
            int fw = Theme.S(110);
            int y = Theme.S(16);
            oldPort = Settings.Port;
            ClientSize = new Size(w, Theme.S(FullHeight));

            AddLabel("Downloads", pad, y, w - pad * 2, Theme.S(26), false, true);
            y += Theme.S(32);
            AddLabel("Default save folder:", pad, y, w - pad * 2, Theme.S(22), true, false);
            y += Theme.S(26);
            int bw = Theme.S(100);
            folder = AddField(pad, y, w - pad * 2 - bw - Theme.S(8), Settings.DownloadDir);
            FlatButton browse = AddButton("Browse...", w - pad - bw, y, bw, DialogResult.None, false);
            browse.Click += delegate(object s, EventArgs a) { PickFolder(this, folder); };
            askCheck = new CheckField();
            askCheck.Text = "Ask where to save when adding a torrent";
            askCheck.Checked = Settings.AskOnAdd;
            askCheck.Bounds = new Rectangle(pad, y + Theme.S(40), w - pad * 2, Theme.S(26));
            Controls.Add(askCheck);
            dhtCheck = new CheckField();
            dhtCheck.Text = "Enable DHT (decentralized network) to find more peers";
            dhtCheck.Checked = Settings.DhtEnabled;
            dhtCheck.Bounds = new Rectangle(pad, y + Theme.S(72), w - pad * 2, Theme.S(26));
            Controls.Add(dhtCheck);
            pexCheck = new CheckField();
            pexCheck.Text = "Enable Peer Exchange (PeX) to find more peers";
            pexCheck.Checked = Settings.PexEnabled;
            pexCheck.Bounds = new Rectangle(pad, y + Theme.S(104), w - pad * 2, Theme.S(26));
            Controls.Add(pexCheck);
            lpdCheck = new CheckField();
            lpdCheck.Text = "Enable Local Peer Discovery to find more peers";
            lpdCheck.Checked = Settings.LpdEnabled;
            lpdCheck.Bounds = new Rectangle(pad, y + Theme.S(136), w - pad * 2, Theme.S(26));
            Controls.Add(lpdCheck);
            v6Check = new CheckField();
            v6Check.Text = "Enable IPv6 support";
            v6Check.Checked = Settings.Ipv6Enabled;
            v6Check.Bounds = new Rectangle(pad, y + Theme.S(168), w - pad * 2, Theme.S(26));
            Controls.Add(v6Check);
            flagsCheck = new CheckField();
            flagsCheck.Text = "Show country flags next to peer addresses";
            flagsCheck.Checked = Settings.ShowFlags;
            flagsCheck.Bounds = new Rectangle(pad, y + Theme.S(200), w - pad * 2, Theme.S(26));
            Controls.Add(flagsCheck);
            seedCheck = new CheckField();
            seedCheck.Text = "Constant seeding (keep seed connections alive)";
            seedCheck.Checked = Settings.ConstantSeed;
            seedCheck.Bounds = new Rectangle(pad, y + Theme.S(232), w - pad * 2, Theme.S(26));
            Controls.Add(seedCheck);
            y += Theme.S(48) + Theme.S(230);

            AddLabel("Connection", pad, y, w - pad * 2, Theme.S(26), false, true);
            y += Theme.S(34);
            AddLabel("Listening port:", pad, y, lw, Theme.S(30), true, false);
            port = NumField(this, AddField(pad + lw, y, fw, Settings.Port.ToString()));
            y += Theme.S(36);
            AddLabel("Max connections per torrent:", pad, y, lw, Theme.S(30), true, false);
            maxPeers = NumField(this, AddField(pad + lw, y, fw, Settings.MaxPeers.ToString()));
            y += Theme.S(36);
            AddLabel("Max global connections:", pad, y, lw, Theme.S(30), true, false);
            maxGlobal = NumField(this, AddField(pad + lw, y, fw, Settings.MaxPeersGlobal.ToString()));
            y += Theme.S(36);
            AddLabel("Speed limits in KiB/s (0 = unlimited)", pad, y, w - pad * 2, Theme.S(24), true, false);
            y += Theme.S(30);
            AddLabel("Download limit:", pad, y, lw, Theme.S(30), true, false);
            downLimit = NumField(this, AddField(pad + lw, y, fw, Settings.DownLimitKB.ToString()));
            y += Theme.S(36);
            AddLabel("Upload limit:", pad, y, lw, Theme.S(30), true, false);
            upLimit = NumField(this, AddField(pad + lw, y, fw, Settings.UpLimitKB.ToString()));
            y += Theme.S(40);
            AddLabel("Encryption:", pad, y, Theme.S(190), Theme.S(30), true, false);
            enc = new Segmented();
            enc.Options = new string[] { "Off", "Preferred", "Required" };
            enc.Bounds = new Rectangle(pad + Theme.S(190), y, Theme.S(300), Theme.S(30));
            enc.Selected = Math.Max(0, Math.Min(2, Settings.Encryption));
            Controls.Add(enc);
            y += Theme.S(48);

            AddLabel("Appearance", pad, y, w - pad * 2, Theme.S(26), false, true);
            y += Theme.S(34);
            int sw = Theme.S(300);
            AddLabel("Style:", pad, y, lw - Theme.S(60), Theme.S(30), true, false);
            style = new Segmented();
            style.Options = new string[] { "Automatic", "Windows 10", "Windows 11" };
            style.Bounds = new Rectangle(pad + lw - Theme.S(60), y, sw, Theme.S(30));
            style.Selected = Settings.ThemeStyle == "win10" ? 1 : (Settings.ThemeStyle == "win11" ? 2 : 0);
            Controls.Add(style);
            y += Theme.S(40);
            AddLabel("Mode:", pad, y, lw - Theme.S(60), Theme.S(30), true, false);
            mode = new Segmented();
            mode.Options = new string[] { "Automatic", "Light", "Dark" };
            mode.Bounds = new Rectangle(pad + lw - Theme.S(60), y, sw, Theme.S(30));
            mode.Selected = Settings.ThemeMode == "light" ? 1 : (Settings.ThemeMode == "dark" ? 2 : 0);
            Controls.Add(mode);
            y += Theme.S(40);
            AddLabel("Language:", pad, y, lw - Theme.S(60), Theme.S(30), true, false);
            lang = new Segmented();
            lang.Options = new string[] { "Automatic", "English", "T\u00FCrk\u00E7e" };
            lang.Bounds = new Rectangle(pad + lw - Theme.S(60), y, sw, Theme.S(30));
            lang.Selected = Settings.Language == "en" ? 1 : (Settings.Language == "tr" ? 2 : 0);
            Controls.Add(lang);
            y += Theme.S(44);

            AddLabel("Port, DHT and IPv6 changes apply after restart.", pad, y, w - pad * 2, Theme.S(22), true, false);

            int by = Theme.S(FullHeight) - Theme.S(30) - Theme.S(18);
            FlatButton ok = AddButton("OK", w - pad - Theme.S(96) * 2 - Theme.S(10), by, Theme.S(96), DialogResult.OK, true);
            AddButton("Cancel", w - pad - Theme.S(96), by, Theme.S(96), DialogResult.Cancel, false);
            AcceptButton = ok;

            // on small or high-DPI screens the options page scrolls instead of running off the screen
            int want = Theme.S(FullHeight);
            int max = Screen.PrimaryScreen.WorkingArea.Height - Theme.S(90);
            if (want > max)
            {
                ClientSize = new Size(w, max);
                AutoScroll = true;
                AutoScrollMinSize = new Size(w - Theme.S(20), want);
            }
        }

        static int Num(TextField f, int def, int min, int max)
        {
            int v;
            if (!int.TryParse(f.Text.Trim(), out v)) v = def;
            return Math.Max(min, Math.Min(max, v));
        }

        public void Commit()
        {
            string dir = folder.Text.Trim();
            if (dir.Length > 0) Settings.DownloadDir = dir;
            Settings.AskOnAdd = askCheck.Checked;
            Settings.DhtEnabled = dhtCheck.Checked;
            Settings.PexEnabled = pexCheck.Checked;
            Settings.LpdEnabled = lpdCheck.Checked;
            Settings.Ipv6Enabled = v6Check.Checked;
            Settings.ShowFlags = flagsCheck.Checked;
            Settings.ConstantSeed = seedCheck.Checked;
            Settings.Encryption = enc.Selected;
            Settings.Port = Num(port, 6881, 1024, 65535);
            Settings.MaxPeers = Num(maxPeers, 50, 5, 500);
            Settings.MaxPeersGlobal = Num(maxGlobal, 200, 10, 2000);
            Settings.DownLimitKB = Num(downLimit, 0, 0, 10000000);
            Settings.UpLimitKB = Num(upLimit, 0, 0, 10000000);
            Settings.ThemeStyle = style.Selected == 1 ? "win10" : (style.Selected == 2 ? "win11" : "auto");
            Settings.ThemeMode = mode.Selected == 1 ? "light" : (mode.Selected == 2 ? "dark" : "auto");
            Settings.Language = lang.Selected == 1 ? "en" : (lang.Selected == 2 ? "tr" : "auto");
            Settings.Save();
        }
    }
}
