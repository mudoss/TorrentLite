using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TorrentLite
{
    // ====================================================================== buttons

    public class FlatButton : Control, IButtonControl
    {
        bool hot, down, isDefault;
        DialogResult dr = DialogResult.None;
        public bool Primary;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Size = new Size(Theme.S(96), Theme.S(30));
            Font = Theme.Font;
        }

        public DialogResult DialogResult
        {
            get { return dr; }
            set { dr = value; }
        }

        public void NotifyDefault(bool value)
        {
            isDefault = value;
            Invalidate();
        }

        public void PerformClick()
        {
            if (Enabled) OnClick(EventArgs.Empty);
        }

        protected override void OnClick(EventArgs e)
        {
            Form f = FindForm();
            if (f != null && dr != DialogResult.None) f.DialogResult = dr;
            base.OnClick(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; down = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = true; Focus(); Invalidate(); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            down = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) PerformClick();
            base.OnKeyUp(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            Rectangle r = ClientRectangle;
            Color bg, fg, border;
            bool primary = Primary || isDefault;
            if (!Enabled)
            {
                bg = Theme.ButtonBack; fg = Theme.TextDim; border = Theme.Border;
            }
            else if (primary)
            {
                bg = down ? Gfx.Blend(Theme.Accent, Color.Black, 0.8) : (hot ? Theme.AccentHover : Theme.Accent);
                fg = Theme.AccentText; border = bg;
            }
            else
            {
                bg = down ? Theme.ButtonPress : (hot ? Theme.ButtonHover : Theme.ButtonBack);
                fg = Theme.Text;
                border = (hot && !Theme.Win11) || Focused ? Theme.Accent : Theme.Border;
            }
            Gfx.Fill(g, bg, r, Theme.R);
            if (border != bg) Gfx.Border(g, border, r, Theme.R);
            Gfx.Text(g, Loc.T(Text), Font, r, fg, TextFormatFlags.HorizontalCenter);
        }
    }

    public class CheckField : Control
    {
        bool hot;
        bool chk;
        public event EventHandler CheckedChanged;

        public CheckField()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Height = Theme.S(24);
            Font = Theme.Font;
        }

        public bool Checked
        {
            get { return chk; }
            set
            {
                if (chk == value) return;
                chk = value;
                Invalidate();
                EventHandler h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Focus(); Checked = !Checked; base.OnClick(e); }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) Checked = !Checked;
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            int bs = Theme.S(18);
            Rectangle box = new Rectangle(0, (Height - bs) / 2, bs, bs);
            int rad = Theme.Win11 ? Theme.S(4) : 0;
            if (chk)
            {
                Gfx.Fill(g, Theme.Accent, box, rad);
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Theme.AccentText, Math.Max(1.5f, Theme.Scale * 1.6f)))
                {
                    g.DrawLines(p, new Point[] {
                        new Point(box.X + bs * 22 / 100, box.Y + bs * 52 / 100),
                        new Point(box.X + bs * 42 / 100, box.Y + bs * 72 / 100),
                        new Point(box.X + bs * 78 / 100, box.Y + bs * 30 / 100) });
                }
                g.SmoothingMode = old;
            }
            else
            {
                Gfx.Fill(g, Theme.Content, box, rad);
                Gfx.Border(g, (hot || Focused) ? Theme.Accent : Theme.TextDim, box, rad);
            }
            Rectangle tr = new Rectangle(bs + Theme.S(8), 0, Width - bs - Theme.S(8), Height);
            Gfx.Text(g, Loc.T(Text), Font, tr, Theme.Text, TextFormatFlags.Left);
        }
    }

    public class Segmented : Control
    {
        public string[] Options = new string[0];
        int sel;
        int hotIdx = -1;
        public event EventHandler SelectedChanged;

        public Segmented()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(30);
            Font = Theme.Font;
        }

        public int Selected
        {
            get { return sel; }
            set
            {
                if (sel == value) return;
                sel = value;
                Invalidate();
                EventHandler h = SelectedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        int IndexAt(int x)
        {
            if (Options.Length == 0) return -1;
            int i = x * Options.Length / Math.Max(1, Width);
            if (i < 0 || i >= Options.Length) return -1;
            return i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.X);
            if (i != hotIdx) { hotIdx = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hotIdx = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int i = IndexAt(e.X);
            if (i >= 0 && e.Button == MouseButtons.Left) Selected = i;
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            Rectangle all = ClientRectangle;
            Gfx.Fill(g, Theme.ButtonBack, all, Theme.R);
            Gfx.Border(g, Theme.Border, all, Theme.R);
            int n = Options.Length;
            for (int i = 0; i < n; i++)
            {
                int x1 = i * Width / n;
                int x2 = (i + 1) * Width / n;
                Rectangle seg = new Rectangle(x1, 0, x2 - x1, Height);
                Color fg = Theme.Text;
                if (i == sel)
                {
                    Gfx.Fill(g, Theme.Accent, Rectangle.Inflate(seg, -Theme.S(2), -Theme.S(2)), Theme.Win11 ? Theme.S(4) : 0);
                    fg = Theme.AccentText;
                }
                else if (i == hotIdx)
                {
                    Gfx.Fill(g, Theme.ButtonHover, Rectangle.Inflate(seg, -Theme.S(2), -Theme.S(2)), Theme.Win11 ? Theme.S(4) : 0);
                }
                Gfx.Text(g, Loc.T(Options[i]), Font, seg, fg, TextFormatFlags.HorizontalCenter);
            }
        }
    }

    public class TextField : Control
    {
        public readonly TextBox Box;
        bool multi;

        public TextField()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Box = new TextBox();
            Box.BorderStyle = BorderStyle.None;
            Box.Font = Theme.Font;
            Controls.Add(Box);
            Box.Enter += delegate(object s, EventArgs a) { Invalidate(); };
            Box.Leave += delegate(object s, EventArgs a) { Invalidate(); };
            Height = Theme.S(30);
            ApplyTheme();
        }

        public bool Multiline
        {
            get { return multi; }
            set
            {
                multi = value;
                Box.Multiline = value;
                if (value) Box.ScrollBars = ScrollBars.Vertical;
                LayoutBox();
            }
        }

        public override string Text
        {
            get { return Box == null ? "" : Box.Text; }
            set { if (Box != null) Box.Text = value; }
        }

        public void ApplyTheme()
        {
            Box.BackColor = Theme.Content;
            Box.ForeColor = Theme.Text;
            Box.Font = Theme.Font;
            Invalidate();
        }

        void LayoutBox()
        {
            int pad = Theme.S(8);
            if (multi)
            {
                Box.SetBounds(pad, Theme.S(6), Math.Max(10, Width - pad * 2), Math.Max(10, Height - Theme.S(12)));
            }
            else
            {
                int bh = Box.PreferredHeight;
                Box.SetBounds(pad, Math.Max(0, (Height - bh) / 2), Math.Max(10, Width - pad * 2), bh);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBox();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Box.Focus();
            base.OnGotFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            Rectangle r = ClientRectangle;
            Gfx.Fill(g, Theme.Content, r, Theme.R);
            bool focus = Box.Focused;
            Gfx.Border(g, focus ? Theme.Accent : Theme.Border, r, Theme.R);
            if (focus)
            {
                Gfx.Line(g, Theme.Accent, r.X + Theme.R / 2 + 1, r.Bottom - 2, r.Right - Theme.R / 2 - 2, r.Bottom - 2);
            }
        }
    }

    // ====================================================================== toolbar

    public class ToolItem
    {
        public string Glyph;
        public string Text;
        public bool Enabled = true;
        public bool Separator;
        public bool AccentGlyph;
        public bool Checked;
        public Func<Color> GlyphColorFn;
        public Action Click;
        public Rectangle Bounds;
    }

    public class ToolbarBar : Control
    {
        public readonly List<ToolItem> Items = new List<ToolItem>();
        int hotIdx = -1;
        int downIdx = -1;

        public ToolbarBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Font = Theme.Font;
            Height = Theme.S(50);
        }

        public ToolItem Add(string glyph, string text, bool accent, Action click)
        {
            ToolItem it = new ToolItem();
            it.Glyph = glyph;
            it.Text = text;
            it.AccentGlyph = accent;
            it.Click = click;
            Items.Add(it);
            return it;
        }

        public void AddSeparator()
        {
            ToolItem it = new ToolItem();
            it.Separator = true;
            Items.Add(it);
        }

        void DoLayout()
        {
            int x = Theme.S(10);
            int y = Theme.S(7);
            int h = Height - Theme.S(14);
            for (int i = 0; i < Items.Count; i++)
            {
                ToolItem it = Items[i];
                if (it.Separator)
                {
                    it.Bounds = new Rectangle(x + Theme.S(4), y + Theme.S(4), 1, h - Theme.S(8));
                    x += Theme.S(10);
                    continue;
                }
                int tw = Gfx.Measure(Loc.T(it.Text), Font).Width;
                int w = Theme.S(12) + Theme.S(20) + Theme.S(6) + tw + Theme.S(12);
                it.Bounds = new Rectangle(x, y, w, h);
                x += w + Theme.S(2);
            }
        }

        int IndexAt(Point p)
        {
            for (int i = 0; i < Items.Count; i++)
                if (!Items[i].Separator && Items[i].Bounds.Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            DoLayout();
            int i = IndexAt(e.Location);
            if (i != hotIdx) { hotIdx = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hotIdx = -1; downIdx = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            DoLayout();
            if (e.Button == MouseButtons.Left)
            {
                int i = IndexAt(e.Location);
                downIdx = (i >= 0 && Items[i].Enabled) ? i : -1;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            DoLayout();
            int i = IndexAt(e.Location);
            int d = downIdx;
            downIdx = -1;
            Invalidate();
            base.OnMouseUp(e);
            if (d >= 0 && d == i && Items[i].Enabled && Items[i].Click != null) Items[i].Click();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Window);
            Gfx.Line(g, Theme.Border, 0, Height - 1, Width, Height - 1);
            DoLayout();
            for (int i = 0; i < Items.Count; i++)
            {
                ToolItem it = Items[i];
                if (it.Separator)
                {
                    Gfx.Line(g, Theme.Border, it.Bounds.X, it.Bounds.Y, it.Bounds.X, it.Bounds.Bottom);
                    continue;
                }
                if (it.Checked)
                    Gfx.Fill(g, Theme.Select, it.Bounds, Theme.R);
                if (it.Enabled && (i == downIdx || i == hotIdx))
                    Gfx.Fill(g, i == downIdx ? Theme.Pressed : Theme.Hover, it.Bounds, Theme.R);
                Color gc;
                if (!it.Enabled) gc = Theme.TextDim;
                else if (it.GlyphColorFn != null) gc = it.GlyphColorFn();
                else gc = (it.AccentGlyph || it.Checked) ? Theme.Accent : Theme.Text;
                Color tc = it.Enabled ? Theme.Text : Theme.TextDim;
                Rectangle gr = new Rectangle(it.Bounds.X + Theme.S(12), it.Bounds.Y, Theme.S(20), it.Bounds.Height);
                if (it.Glyph == "magnet")
                {
                    Rectangle mr = new Rectangle(gr.X, gr.Y + (gr.Height - Theme.S(16)) / 2, gr.Width, Theme.S(16));
                    Gfx.DrawMagnet(g, mr, gc);          // same colour as the other toolbar icons
                }
                else
                {
                    Gfx.Text(g, it.Glyph, Theme.Icon, gr, gc, TextFormatFlags.HorizontalCenter);
                }
                Rectangle tr = new Rectangle(gr.Right + Theme.S(6), it.Bounds.Y, it.Bounds.Right - gr.Right - Theme.S(6), it.Bounds.Height);
                Gfx.Text(g, Loc.T(it.Text), Font, tr, tc, TextFormatFlags.Left);
            }
        }
    }

    // ====================================================================== side filter panel

    public class SideItem
    {
        public string Text;
        public string Glyph;
        public int Count;
    }

    public class SidePanel : Control
    {
        public readonly List<SideItem> Items = new List<SideItem>();
        int sel;
        int hotIdx = -1;
        public event EventHandler SelectedChanged;

        public SidePanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Font = Theme.Font;
        }

        public int SelectedIndex
        {
            get { return sel; }
            set
            {
                if (value < 0 || value >= Items.Count || value == sel) return;
                sel = value;
                Invalidate();
                EventHandler h = SelectedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        int RowH { get { return Theme.S(36); } }
        int Top0 { get { return Theme.S(40); } }

        int IndexAt(int y)
        {
            int i = (y - Top0) / RowH;
            if (y < Top0 || i < 0 || i >= Items.Count) return -1;
            return i;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.Y);
            if (i != hotIdx) { hotIdx = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hotIdx = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int i = IndexAt(e.Y);
            if (i >= 0 && e.Button == MouseButtons.Left) SelectedIndex = i;
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Window);
            Gfx.Line(g, Theme.Border, Width - 1, 0, Width - 1, Height);
            Gfx.Text(g, Loc.T("Status"), Theme.FontBold, new Rectangle(Theme.S(16), Theme.S(8), Width - Theme.S(32), Theme.S(28)), Theme.TextDim, TextFormatFlags.Left);
            for (int i = 0; i < Items.Count; i++)
            {
                SideItem it = Items[i];
                Rectangle r = new Rectangle(Theme.S(8), Top0 + i * RowH, Width - Theme.S(17), RowH - Theme.S(2));
                bool selected = i == sel;
                if (selected)
                {
                    Gfx.Fill(g, Theme.Win11 ? Theme.Hover : Theme.Select, r, Theme.R);
                    if (Theme.Win11)
                        Gfx.Fill(g, Theme.Accent, new Rectangle(r.X, r.Y + r.Height / 4, Theme.S(3), r.Height / 2), Theme.S(2));
                    else
                        Gfx.Fill(g, Theme.Accent, new Rectangle(r.X, r.Y, Theme.S(3), r.Height), 0);
                }
                else if (i == hotIdx)
                {
                    Gfx.Fill(g, Theme.Hover, r, Theme.R);
                }
                Rectangle gr = new Rectangle(r.X + Theme.S(12), r.Y, Theme.S(20), r.Height);
                Gfx.Text(g, it.Glyph, Theme.IconSmall, gr, selected ? Theme.Accent : Theme.TextDim, TextFormatFlags.HorizontalCenter);
                string cnt = it.Count.ToString();
                int cw = Gfx.Measure(cnt, Font).Width + Theme.S(4);
                Rectangle cr = new Rectangle(r.Right - cw - Theme.S(10), r.Y, cw, r.Height);
                Gfx.Text(g, cnt, Font, cr, Theme.TextDim, TextFormatFlags.Right);
                Rectangle tr = new Rectangle(gr.Right + Theme.S(8), r.Y, cr.X - gr.Right - Theme.S(10), r.Height);
                Gfx.Text(g, Loc.T(it.Text), Font, tr, Theme.Text, TextFormatFlags.Left);
            }
        }
    }

    // ====================================================================== tab strip

    public class TabStrip : Control
    {
        public readonly List<string> Tabs = new List<string>();
        public readonly List<string> Glyphs = new List<string>();
        int sel;
        int hotIdx = -1;
        public event EventHandler SelectedChanged;
        readonly List<Rectangle> rects = new List<Rectangle>();

        public TabStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Font = Theme.Font;
            Height = Theme.S(36);
        }

        public int SelectedIndex
        {
            get { return sel; }
            set
            {
                if (value < 0 || value >= Tabs.Count || value == sel) return;
                sel = value;
                Invalidate();
                EventHandler h = SelectedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        void DoLayout()
        {
            rects.Clear();
            int x = Theme.S(8);
            for (int i = 0; i < Tabs.Count; i++)
            {
                int gw = (i < Glyphs.Count && !string.IsNullOrEmpty(Glyphs[i])) ? Theme.S(24) : 0;
                int w = Gfx.Measure(Loc.T(Tabs[i]), Theme.FontBold).Width + Theme.S(28) + gw;
                rects.Add(new Rectangle(x, Theme.S(4), w, Height - Theme.S(4)));
                x += w;
            }
        }

        int IndexAt(Point p)
        {
            DoLayout();
            for (int i = 0; i < rects.Count; i++)
                if (rects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.Location);
            if (i != hotIdx) { hotIdx = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hotIdx = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int i = IndexAt(e.Location);
            if (i >= 0 && e.Button == MouseButtons.Left) SelectedIndex = i;
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Window);
            Gfx.Line(g, Theme.Border, 0, Height - 1, Width, Height - 1);
            DoLayout();
            for (int i = 0; i < rects.Count; i++)
            {
                Rectangle r = rects[i];
                bool s = i == sel;
                if (!s && i == hotIdx)
                    Gfx.Fill(g, Theme.Hover, new Rectangle(r.X, r.Y + Theme.S(2), r.Width, r.Height - Theme.S(6)), Theme.R);
                string glyph = i < Glyphs.Count ? Glyphs[i] : null;
                int gw = string.IsNullOrEmpty(glyph) ? 0 : Theme.S(24);
                string label = Loc.T(Tabs[i]);
                Font tf = s ? Theme.FontBold : Theme.Font;
                int tw = Gfx.Measure(label, tf).Width;
                int start = r.X + (r.Width - (gw + tw)) / 2;
                if (gw > 0)
                    Gfx.Text(g, glyph, Theme.IconSmall, new Rectangle(start, r.Y, Theme.S(20), r.Height - Theme.S(2)),
                        s ? Theme.Accent : Theme.TextDim, TextFormatFlags.HorizontalCenter);
                Gfx.Text(g, label, tf, new Rectangle(start + gw, r.Y, tw + Theme.S(6), r.Height - Theme.S(2)),
                    s ? Theme.Text : Theme.TextDim, TextFormatFlags.Left);
                if (s)
                {
                    int th = Theme.S(Theme.Win11 ? 3 : 2);
                    int inset = Theme.Win11 ? Theme.S(10) : 0;
                    Gfx.Fill(g, Theme.Accent, new Rectangle(r.X + inset, Height - th - 1, r.Width - inset * 2, th), Theme.Win11 ? Theme.S(1) : 0);
                }
            }
        }
    }

    // ====================================================================== status bar

    public class StatusBar2 : Control
    {
        public string[] Sections = new string[0];

        public StatusBar2()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Font = Theme.Font;
            Height = Theme.S(28);
        }

        public void Set(params string[] s)
        {
            bool same = s.Length == Sections.Length;
            for (int i = 0; same && i < s.Length; i++)
                if (s[i] != Sections[i]) same = false;
            if (same) return;
            Sections = s;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Window);
            Gfx.Line(g, Theme.Border, 0, 0, Width, 0);
            int x = Theme.S(12);
            for (int i = 0; i < Sections.Length; i++)
            {
                string t = Sections[i];
                int w = Gfx.Measure(t, Font).Width + Theme.S(4);
                Gfx.Text(g, t, Font, new Rectangle(x, 0, w, Height), Theme.Text, TextFormatFlags.Left);
                x += w + Theme.S(12);
                if (i < Sections.Length - 1)
                {
                    Gfx.Line(g, Theme.Border, x - Theme.S(6), Theme.S(6), x - Theme.S(6), Height - Theme.S(6));
                }
            }
        }
    }

    // ====================================================================== themed list view

    public class ThemedList : ListView
    {
        ListViewItem hot;
        int sortCol = -1;
        bool sortAsc = true;
        bool fitting;
        ImageList rowImg;
        public int ProgressColumn = -1;
        public Func<ListViewItem, Color> ProgressColor;
        public Func<ListViewItem, Bitmap> IconProvider;
        public bool ShowChecks;
        public Func<ListViewItem, bool> IsChecked;
        public event Action<ListViewItem> CheckClicked;
        bool hasFiller;
        /// <summary>Optional small icon (Segoe MDL2 glyph) drawn in front of the text of a cell.</summary>
        public Func<ListViewItem, int, string> CellGlyph;
        public Func<ListViewItem, int, Color> CellGlyphColor;

        public bool HasFiller { get { return hasFiller; } }

        // ---- show / hide columns (right click on the header)

        bool[] hid;
        int[] shownW;           // width a hidden column gets back when it is shown again

        /// <summary>Raised when the user right clicks the column header; the point is in client coordinates.</summary>
        public event Action<ThemedList, Point> HeaderRightClick;

        void EnsureHid()
        {
            int n = Columns.Count;
            if (hid != null && hid.Length == n) return;
            bool[] h = new bool[n];
            int[] w = new int[n];
            if (hid != null)
            {
                int c = Math.Min(hid.Length, n);
                Array.Copy(hid, h, c);
                Array.Copy(shownW, w, c);
            }
            hid = h;
            shownW = w;
        }

        public bool IsHidden(int i)
        {
            EnsureHid();
            return i >= 0 && i < hid.Length && hid[i];
        }

        /// <summary>Width a hidden column gets back (or the current width of a visible one).</summary>
        public int RestoreWidth(int i)
        {
            EnsureHid();
            if (i < 0 || i >= Columns.Count) return 0;
            return hid[i] ? shownW[i] : Columns[i].Width;
        }

        public int VisibleColumns
        {
            get
            {
                EnsureHid();
                int n = 0;
                for (int i = 0; i < RealColumns; i++)
                    if (!hid[i]) n++;
                return n;
            }
        }

        /// <summary>Hides or shows a real column. The first column and the last visible column cannot be hidden.</summary>
        public void SetHidden(int i, bool hide)
        {
            EnsureHid();
            if (i <= 0 || i >= RealColumns || hid[i] == hide) return;
            if (hide)
            {
                if (VisibleColumns <= 1) return;
                shownW[i] = Columns[i].Width;
                Columns[i].Width = 0;
                hid[i] = true;
            }
            else
            {
                hid[i] = false;
                Columns[i].Width = shownW[i] > 0 ? shownW[i] : Theme.S(100);
            }
            FitLast();
            Invalidate();
        }

        /// <summary>Restores a saved layout: the column is hidden and remembers the width it gets back.</summary>
        public void SetHiddenWithWidth(int i, int width)
        {
            EnsureHid();
            if (i <= 0 || i >= RealColumns) return;
            shownW[i] = width;
            Columns[i].Width = 0;
            hid[i] = true;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NMHDR
        {
            public IntPtr hwndFrom;
            public IntPtr idFrom;
            public int code;
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x4E && HeaderRightClick != null)         // WM_NOTIFY
            {
                try
                {
                    NMHDR nm = (NMHDR)Marshal.PtrToStructure(m.LParam, typeof(NMHDR));
                    if (nm.code == -5)                              // NM_RCLICK
                    {
                        IntPtr header = SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);     // LVM_GETHEADER
                        if (header != IntPtr.Zero && nm.hwndFrom == header)
                        {
                            HeaderRightClick(this, PointToClient(Cursor.Position));
                            return;
                        }
                    }
                }
                catch (Exception) { }
            }
            base.WndProc(ref m);
        }

        /// <summary>Number of real columns (without the invisible filler column).</summary>
        public int RealColumns { get { return Columns.Count - (hasFiller ? 1 : 0); } }

        /// <summary>
        /// Adds an empty last column that soaks up the free width, so every real column (including the last one)
        /// can be resized freely like in Explorer.
        /// </summary>
        public void AddFiller()
        {
            if (hasFiller) return;
            ColumnHeader c = new ColumnHeader();
            c.Text = "";
            c.Width = 0;
            Columns.Add(c);
            hasFiller = true;
        }

        /// <summary>Row cells + the empty cell of the filler column.</summary>
        public string[] Pad(string[] cells)
        {
            if (!hasFiller) return cells;
            string[] r = new string[cells.Length + 1];
            Array.Copy(cells, r, cells.Length);
            r[cells.Length] = "";
            return r;
        }

        public ThemedList()
        {
            View = View.Details;
            FullRowSelect = true;
            OwnerDraw = true;
            HideSelection = false;
            MultiSelect = true;
            BorderStyle = BorderStyle.None;
            DoubleBuffered = true;
            Font = Theme.Font;
            SetRowHeight();
            DrawColumnHeader += HandleDrawHeader;
            DrawItem += HandleDrawItem;
            DrawSubItem += HandleDrawSubItem;
            ColumnWidthChanged += delegate(object s, ColumnWidthChangedEventArgs a) { FitLast(); };
            AllowColumnReorder = true;
            ColumnReordered += delegate(object s, ColumnReorderedEventArgs a)
            {
                // the first column (name) and the invisible filler at the end stay where they are
                int real = RealColumns;
                if (a.OldDisplayIndex <= 0 || a.NewDisplayIndex <= 0 || a.OldDisplayIndex >= real || a.NewDisplayIndex >= real)
                    a.Cancel = true;
            };
            ColumnWidthChanging += delegate(object s, ColumnWidthChangingEventArgs a)
            {
                if (IsHidden(a.ColumnIndex) && a.NewWidth != 0)
                {
                    a.Cancel = true;        // a hidden column cannot be dragged open
                    a.NewWidth = 0;
                }
            };
        }

        void SetRowHeight()
        {
            ImageList old = rowImg;
            rowImg = new ImageList();
            rowImg.ImageSize = new Size(1, Theme.S(Theme.Win11 ? 36 : 30));
            SmallImageList = rowImg;
            if (old != null) old.Dispose();
        }

        public void ApplyTheme()
        {
            BackColor = Theme.Content;
            ForeColor = Theme.Text;
            Font = Theme.Font;
            SetRowHeight();
            Theme.StyleControl(this);
            Invalidate(true);
        }

        public void SetSort(int col, bool asc)
        {
            sortCol = col;
            sortAsc = asc;
            Invalidate(true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.SendMessage(Handle, 0x1036, (IntPtr)0x10000, (IntPtr)0x10000);
            ApplyTheme();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitLast();
        }

        public void FitLast()
        {
            if (fitting || Columns.Count == 0 || !IsHandleCreated) return;
            fitting = true;
            try
            {
                int sum = 0;
                for (int i = 0; i < Columns.Count - 1; i++) sum += Columns[i].Width;
                int w = ClientSize.Width - sum;
                if (hasFiller)
                {
                    if (w < 0) w = 0;       // the filler only takes what is left over
                }
                else
                {
                    int min = Theme.S(60);
                    if (w < min) w = min;
                }
                int last = Columns.Count - 1;
                if (Columns[last].Width != w) Columns[last].Width = w;
            }
            finally { fitting = false; }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (ShowChecks && e.Button == MouseButtons.Left)
            {
                ListViewItem it = GetItemAt(Math.Min(e.X, Math.Max(0, ClientSize.Width - 1)), e.Y);
                if (it != null)
                {
                    int x0 = it.GetBounds(ItemBoundsPortion.Entire).X;
                    int pad = Theme.S(8);
                    int bs = Theme.S(18);
                    if (e.X >= x0 + pad - Theme.S(4) && e.X <= x0 + pad + bs + Theme.S(4))
                    {
                        Action<ListViewItem> h = CheckClicked;
                        if (h != null) h(it);
                        return;
                    }
                }
            }
            base.OnMouseDown(e);
        }

        void InvalidateRow(ListViewItem it)
        {
            if (it == null || it.Index < 0) return;
            Rectangle b = it.GetBounds(ItemBoundsPortion.Entire);
            Invalidate(new Rectangle(0, b.Y, ClientSize.Width, b.Height));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ListViewItem it = GetItemAt(Math.Min(e.X, Math.Max(0, ClientSize.Width - 1)), e.Y);
            if (it != hot)
            {
                ListViewItem old = hot;
                hot = it;
                InvalidateRow(old);
                InvalidateRow(hot);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != null)
            {
                ListViewItem old = hot;
                hot = null;
                InvalidateRow(old);
            }
        }

        void HandleDrawHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = e.Bounds;
            Gfx.Fill(g, Theme.Header, r, 0);
            Gfx.Line(g, Theme.Border, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
            if (hasFiller && e.ColumnIndex == Columns.Count - 1)
            {
                e.DrawDefault = false;      // the filler header is just an empty strip
                return;
            }
            if (r.Width <= 2)
            {
                e.DrawDefault = false;      // hidden column
                return;
            }
            Gfx.Line(g, Theme.Border, r.Right - 1, r.Y + Theme.S(6), r.Right - 1, r.Bottom - Theme.S(6));
            bool sorted = e.ColumnIndex == sortCol;
            bool right = e.Header.TextAlign == HorizontalAlignment.Right;
            int pad = Theme.S(8);
            int arrow = sorted ? Theme.S(16) : 0;
            string glyph = e.Header.Tag as string;
            int gw = string.IsNullOrEmpty(glyph) ? 0 : Theme.S(22);
            int shift = right ? 0 : gw;
            Rectangle tr = new Rectangle(r.X + pad + shift, r.Y, Math.Max(1, r.Width - pad * 2 - arrow - shift), r.Height);
            Color hc = sorted ? Theme.Text : Theme.TextDim;
            string label = Loc.T(e.Header.Text);
            Gfx.Text(g, label, Theme.Font, tr, hc, right ? TextFormatFlags.Right : TextFormatFlags.Left);
            if (gw > 0)
            {
                int gx = r.X + pad;
                if (right)
                {
                    int tw = Math.Min(Gfx.Measure(label, Theme.Font).Width, tr.Width);
                    gx = Math.Max(r.X + 2, tr.Right - tw - gw);
                }
                Gfx.Text(g, glyph, Theme.IconSmall, new Rectangle(gx, r.Y, Theme.S(18), r.Height), hc, TextFormatFlags.HorizontalCenter);
            }
            if (sorted)
            {
                int cx = r.Right - Theme.S(12);
                int cy = r.Y + r.Height / 2;
                int a = Theme.S(3);
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Theme.TextDim, Math.Max(1f, Theme.Scale)))
                {
                    if (sortAsc)
                        g.DrawLines(p, new Point[] { new Point(cx - a, cy + a / 2), new Point(cx, cy - a / 2), new Point(cx + a, cy + a / 2) });
                    else
                        g.DrawLines(p, new Point[] { new Point(cx - a, cy - a / 2), new Point(cx, cy + a / 2), new Point(cx + a, cy - a / 2) });
                }
                g.SmoothingMode = old;
            }
            e.DrawDefault = false;
        }

        void HandleDrawItem(object sender, DrawListViewItemEventArgs e)
        {
            // every cell paints its own background in HandleDrawSubItem, so nothing is erased on partial repaints
            e.DrawDefault = false;
        }

        void HandleDrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics;
            e.DrawDefault = false;
            Rectangle r = e.Bounds;
            if (e.ColumnIndex > 0 && r.Width <= 2) return;      // hidden column
            if (e.ColumnIndex == 0 && Columns.Count > 0)
                r = new Rectangle(r.X, r.Y, Math.Min(r.Width, Columns[0].Width), r.Height);

            Rectangle row = new Rectangle(0, r.Y, ClientSize.Width, r.Height);
            bool sel = e.Item.Selected;
            bool isHot = e.Item == hot;
            Rectangle rr = Theme.Win11 ? new Rectangle(row.X + Theme.S(4), row.Y + Theme.S(1), row.Width - Theme.S(8), row.Height - Theme.S(2)) : row;
            int rad = Theme.Win11 ? Theme.S(4) : 0;

            using (Region oldClip = g.Clip)
            {
                g.SetClip(r, CombineMode.Intersect);
                Gfx.Fill(g, Theme.Content, row, 0);
                if (sel)
                {
                    Color c = Focused ? Theme.Select : Gfx.Blend(Theme.Select, Theme.Content, 0.7);
                    Gfx.Fill(g, c, rr, rad);
                    if (Theme.Win11)
                        Gfx.Fill(g, Theme.Accent, new Rectangle(rr.X, rr.Y + rr.Height / 4, Theme.S(3), rr.Height / 2), Theme.S(2));
                }
                else if (isHot)
                {
                    Gfx.Fill(g, Gfx.Blend(Theme.Hover, Theme.Content, 0.6), rr, rad);
                }
                g.Clip = oldClip;
            }

            int pad = Theme.S(8);
            if (e.ColumnIndex == ProgressColumn && e.SubItem.Tag is float)
            {
                DrawProgress(g, r, (float)e.SubItem.Tag, e.SubItem.Text, e.Item);
                return;
            }
            bool right = e.ColumnIndex < Columns.Count && Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right;
            int tx = r.X + pad;
            if (e.ColumnIndex == 0 && IconProvider != null)
            {
                Bitmap ic = IconProvider(e.Item);
                if (ic != null)
                {
                    g.DrawImage(ic, r.X + pad, r.Y + (r.Height - ic.Height) / 2, ic.Width, ic.Height);
                    tx = r.X + pad + ic.Width + Theme.S(8);
                }
            }
            if (e.ColumnIndex == 0 && ShowChecks)
            {
                int bs = Theme.S(18);
                Rectangle cb = new Rectangle(r.X + pad, r.Y + (r.Height - bs) / 2, bs, bs);
                Gfx.DrawCheck(g, cb, IsChecked != null && IsChecked(e.Item), false);
                tx = cb.Right + Theme.S(10);
            }
            if (CellGlyph != null)
            {
                string gl = CellGlyph(e.Item, e.ColumnIndex);
                if (!string.IsNullOrEmpty(gl))
                {
                    Color gcol = CellGlyphColor != null ? CellGlyphColor(e.Item, e.ColumnIndex) : Theme.TextDim;
                    Gfx.Text(g, gl, Theme.IconSmall, new Rectangle(tx, r.Y, Theme.S(20), r.Height), gcol, TextFormatFlags.HorizontalCenter);
                    tx += Theme.S(26);
                }
            }
            Rectangle tr = new Rectangle(tx, r.Y, Math.Max(1, r.Right - pad - tx), r.Height);
            Color fg = e.SubItem.ForeColor;
            if (fg.IsEmpty || fg == SystemColors.WindowText) fg = Theme.Text;
            Gfx.Text(g, e.SubItem.Text, Font, tr, fg, right ? TextFormatFlags.Right : TextFormatFlags.Left);
        }

        void DrawProgress(Graphics g, Rectangle r, float v, string text, ListViewItem item)
        {
            if (v < 0) v = 0;
            if (v > 1) v = 1;
            int bh = Theme.S(Theme.Win11 ? 24 : 20);
            int pad = Theme.S(8);
            Rectangle br = new Rectangle(r.X + pad, r.Y + (r.Height - bh) / 2, Math.Max(4, r.Width - pad * 2), bh);
            int rad = Theme.Win11 ? Theme.S(4) : 0;
            Color fill = ProgressColor != null ? ProgressColor(item) : Theme.Accent;
            Gfx.Fill(g, Theme.Track, br, rad);
            int w = (int)Math.Round(br.Width * v);
            Rectangle fr = new Rectangle(br.X, br.Y, w, br.Height);
            if (w > 0) Gfx.Fill(g, fill, fr, rad);
            TextFormatFlags fl = TextFormatFlags.HorizontalCenter | TextFormatFlags.PreserveGraphicsClipping;
            Gfx.Text(g, text, Theme.Font, br, Theme.Text, fl);
            if (w > 0)
            {
                Region old = g.Clip;
                g.SetClip(fr);
                Gfx.Text(g, text, Theme.Font, br, Gfx.Lum(fill) > 0.62 ? Color.Black : Color.White, fl);
                g.Clip = old;
            }
        }
    }

    // ====================================================================== info panel (General tab)

    public class InfoPanel : Control
    {
        public Torrent T;

        public InfoPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Font = Theme.Font;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Content);
            Torrent t = T;
            if (t == null)
            {
                Gfx.Text(g, Loc.T("Nothing selected"), Font, ClientRectangle, Theme.TextDim, TextFormatFlags.HorizontalCenter);
                return;
            }
            int pad = Theme.S(14);
            Rectangle bar = new Rectangle(pad, Theme.S(12), Math.Max(10, Width - pad * 2), Theme.S(Theme.Win11 ? 14 : 12));
            DrawPieceMap(g, bar, t);

            List<string[]> rows = new List<string[]>();
            TorrentMeta m = t.Meta;
            rows.Add(new string[] { "Save Path", t.SavePath });
            rows.Add(new string[] { "Total Size", m == null ? "-" : Util.FormatSize(m.TotalLength) });
            rows.Add(new string[] { "Downloaded", Util.FormatSize(t.DownloadedBytes) });
            rows.Add(new string[] { "Uploaded", Util.FormatSize(t.UploadedBytes) });
            rows.Add(new string[] { "Share Ratio", t.Ratio.ToString("0.00") });
            rows.Add(new string[] { "Pieces", m == null ? "-" : m.PieceCount + " \u00D7 " + Util.FormatSize(m.PieceLength) + "  (" + t.HaveCount + ")" });
            rows.Add(new string[] { "Connections", t.PeerCount + " (" + t.SeedCount + " " + Loc.T("Seeds") + ")" });
            Dht dht = t.Eng.Dht;
            Dht dht6 = t.Eng.Dht6;
            int dhtNodes = (dht == null ? 0 : dht.NodeCount) + (dht6 == null ? 0 : dht6.NodeCount);
            string dhtText = (dht == null && dht6 == null) ? "-" : Loc.Tr(dhtNodes + " nodes \u00B7 " + t.DhtPeers + " peers found",
                dhtNodes + " d\u00FC\u011F\u00FCm \u00B7 " + t.DhtPeers + " e\u015F bulundu");
            rows.Add(new string[] { "DHT", dhtText });
            rows.Add(new string[] { "Wasted", m == null ? "-" : Util.FormatSize(t.HashFails * m.PieceLength) });
            rows.Add(new string[] { "Added On", Util.FormatDate(t.AddedOn) });
            rows.Add(new string[] { "Completed On", Util.FormatDate(t.CompletedOn) });
            rows.Add(new string[] { "Info Hash", t.Hex });
            if (t.State == TState.Error) rows.Add(new string[] { "Error", t.ErrorText });

            int cols = Width >= Theme.S(860) ? 2 : 1;
            int per = (rows.Count + cols - 1) / cols;
            int rowH = Theme.S(24);
            int top = bar.Bottom + Theme.S(14);
            int colW = (Width - pad * 2) / cols;
            int labelW = Theme.S(130);
            for (int i = 0; i < rows.Count; i++)
            {
                int c = i / per;
                int rIdx = i % per;
                int x = pad + c * colW;
                int y = top + rIdx * rowH;
                Gfx.Text(g, Loc.T(rows[i][0]), Font, new Rectangle(x, y, labelW, rowH), Theme.TextDim, TextFormatFlags.Left);
                Gfx.Text(g, rows[i][1], Font, new Rectangle(x + labelW, y, colW - labelW - Theme.S(10), rowH), Theme.Text, TextFormatFlags.Left);
            }
        }

        void DrawPieceMap(Graphics g, Rectangle bar, Torrent t)
        {
            int rad = Theme.Win11 ? Theme.S(4) : 0;
            Gfx.Fill(g, Theme.Track, bar, rad);
            bool[] have = t.Have;
            TorrentMeta m = t.Meta;
            if (have == null || m == null || have.Length != m.PieceCount || m.PieceCount == 0) return;
            int n = have.Length;
            int w = bar.Width;
            for (int x = 0; x < w; x++)
            {
                int a = (int)((long)x * n / w);
                int b = (int)((long)(x + 1) * n / w);
                if (b <= a) b = a + 1;
                if (b > n) b = n;
                int cnt = 0;
                for (int i = a; i < b; i++) if (have[i]) cnt++;
                if (cnt == 0) continue;
                double f = (double)cnt / (b - a);
                Color c = Gfx.Blend(Theme.Accent, Theme.Track, 0.35 + 0.65 * f);
                using (Pen p = new Pen(c))
                    g.DrawLine(p, bar.X + x, bar.Y, bar.X + x, bar.Bottom - 1);
            }
        }
    }

    // ====================================================================== menus

    /// <summary>Rounded corners for the right click menus when the Windows 11 look is selected.</summary>
    /// <summary>Context menu that is exactly as wide as its longest text (plus the item padding).</summary>
    public class ThemedMenu : ContextMenuStrip
    {
        public override Size GetPreferredSize(Size proposedSize)
        {
            Size b = base.GetPreferredSize(proposedSize);
            int w = 0;
            foreach (ToolStripItem it in Items)
            {
                ToolStripMenuItem mi = it as ToolStripMenuItem;
                if (mi == null || !mi.Available) continue;
                Size ts = TextRenderer.MeasureText(mi.Text, mi.Font, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                int iw = ts.Width + mi.Padding.Horizontal + Theme.S(4);
                if (iw > w) w = iw;
            }
            if (w == 0) return b;
            w += Padding.Horizontal + Theme.S(2);               // + the 1px border on both sides
            return new Size(w, b.Height);
        }
    }

    public static class MenuRounding
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void Hook(ToolStripDropDown m)
        {
            m.HandleCreated += delegate(object s, EventArgs e) { Apply(m); };
            m.SizeChanged += delegate(object s, EventArgs e) { if (m.IsHandleCreated && !dwmOk) SetRegion(m); };
            if (m.IsHandleCreated) Apply(m);
        }

        static bool dwmOk = true;

        static void Apply(ToolStripDropDown m)
        {
            if (!Theme.Win11) return;
            try
            {
                int round = 2;                                   // DWMWCP_ROUND
                int hr = DwmSetWindowAttribute(m.Handle, 33, ref round, 4);       // DWMWA_WINDOW_CORNER_PREFERENCE
                if (hr == 0)
                {
                    dwmOk = true;
                    int none = unchecked((int)0xFFFFFFFE);                           // no system outline: the menu paints its own
                    DwmSetWindowAttribute(m.Handle, 34, ref none, 4);                // DWMWA_BORDER_COLOR
                }
                else
                {
                    dwmOk = false;                               // older Windows: round the window with a region
                    SetRegion(m);
                }
            }
            catch (Exception)
            {
                dwmOk = false;
                try { SetRegion(m); } catch (Exception) { }
            }
        }

        static void SetRegion(ToolStripDropDown m)
        {
            if (!Theme.Win11 || m.Width < 10 || m.Height < 10) return;
            int d = Theme.S(8) * 2;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddArc(0, 0, d, d, 180, 90);
                gp.AddArc(m.Width - d, 0, d, d, 270, 90);
                gp.AddArc(m.Width - d, m.Height - d, d, d, 0, 90);
                gp.AddArc(0, m.Height - d, d, d, 90, 90);
                gp.CloseFigure();
                Region old = m.Region;
                m.Region = new Region(gp);
                if (old != null) old.Dispose();
            }
        }
    }

    public class ThemedColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Content; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Content; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Content; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Content; } }
        public override Color MenuBorder { get { return Theme.Border; } }
        public override Color MenuItemBorder { get { return Theme.Hover; } }
        public override Color MenuItemSelected { get { return Theme.Hover; } }
        public override Color SeparatorDark { get { return Theme.Border; } }
        public override Color SeparatorLight { get { return Theme.Border; } }
    }

    public class ThemedRenderer : ToolStripProfessionalRenderer
    {
        public ThemedRenderer() : base(new ThemedColors())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Theme.Content);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            // Windows 11: the window corners are rounded, so the outline is rounded too (otherwise the corners vanish)
            int rad = (Theme.Win11 && e.ToolStrip is ToolStripDropDown) ? Theme.S(8) : 0;
            Gfx.Border(e.Graphics, Theme.Border, new Rectangle(0, 0, e.ToolStrip.Width, e.ToolStrip.Height), rad);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            e.Graphics.Clear(Theme.Content);
            if (e.Item.Selected && e.Item.Enabled)
            {
                if (Theme.Win11)
                {
                    // Windows 11: rounded hover with a gap on both sides (measured from the menu, not from the item)
                    int gap = Theme.S(4);
                    int left = gap - e.Item.Bounds.X;
                    int right = e.ToolStrip.Width - gap - e.Item.Bounds.X;
                    Rectangle r = new Rectangle(left, 0, Math.Max(1, right - left), e.Item.Height);
                    Gfx.Fill(e.Graphics, Theme.Hover, r, Theme.S(6));
                }
                else
                {
                    // Windows 10: square hover that fills the whole row, edge to edge
                    Rectangle r = new Rectangle(-e.Item.Bounds.X, 0, e.ToolStrip.Width, e.Item.Height);
                    Gfx.Fill(e.Graphics, Theme.Hover, r, 0);
                }
            }
            ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
            if (mi != null && mi.Checked)
            {
                // the tick sits at the end of the text, on the right side of the row
                int rightEdge = e.ToolStrip.Width - e.Item.Bounds.X - Theme.S(10);
                int cw = Theme.S(20);
                Rectangle cr = new Rectangle(rightEdge - cw, 0, cw, e.Item.Height);
                Gfx.Text(e.Graphics, "\uE73E", Theme.IconSmall, cr, mi.Enabled ? Theme.Text : Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            // the separator runs from the left edge of the menu to the right edge
            Gfx.Line(e.Graphics, Theme.Border, -e.Item.Bounds.X, y, e.ToolStrip.Width - e.Item.Bounds.X, y);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.TextDim;
            if (e.Item is ToolStripMenuItem)
            {
                // centre the text in the whole item, so it sits in the middle of the hover rectangle
                Rectangle r = e.TextRectangle;
                e.TextRectangle = new Rectangle(r.X, 0, r.Width, e.Item.Height);
                e.TextFormat = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                    | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            }
            base.OnRenderItemText(e);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // no separate strip for the check column: it looks like the rest of the menu
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            ToolStripMenuItem mi = e.Item as ToolStripMenuItem;
            if (mi == null || !mi.Checked) return;
            Rectangle r = new Rectangle(e.ImageRectangle.X, 0, e.ImageRectangle.Width, mi.Height);
            Gfx.Text(e.Graphics, "\uE73E", Theme.IconSmall, r, mi.Enabled ? Theme.Text : Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
