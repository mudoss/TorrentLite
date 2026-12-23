using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TorrentLite
{
    public static class Theme
    {
        public static bool Dark;
        public static bool Win11;
        public static int WinBuild;
        public static float Scale = 1f;

        public static Color Accent, AccentText, AccentHover;
        public static Color Window, Content, Header, Border, Text, TextDim;
        public static Color Hover, Pressed, Select, Track;
        public static Color ButtonBack, ButtonHover, ButtonPress;
        public static Color Green, Red, Gray, Blue;

        public static Font Font, FontBold, FontSmall, Icon, IconSmall;

        public static int S(int v)
        {
            return (int)Math.Round(v * Scale);
        }

        /// <summary>Corner radius in pixels (0 for the Windows 10 look).</summary>
        public static int R
        {
            get { return Win11 ? S(6) : 0; }
        }

        public static void Init()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                Scale = g.DpiX / 96f;
            }
            WinBuild = ReadBuild();
            Reload();
            MakeFonts();
        }

        static void MakeFonts()
        {
            string fam = "Segoe UI";
            if (Win11 && HasFont("Segoe UI Variable Text")) fam = "Segoe UI Variable Text";
            Font = new Font(fam, 9f, FontStyle.Regular, GraphicsUnit.Point);
            FontBold = new Font(fam, 9f, FontStyle.Bold, GraphicsUnit.Point);
            FontSmall = new Font(fam, 8f, FontStyle.Regular, GraphicsUnit.Point);
            string icon = HasFont("Segoe Fluent Icons") && Win11 ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            Icon = new Font(icon, 12f, FontStyle.Regular, GraphicsUnit.Point);
            IconSmall = new Font(icon, 9f, FontStyle.Regular, GraphicsUnit.Point);
        }

        static bool HasFont(string name)
        {
            try
            {
                foreach (FontFamily f in FontFamily.Families)
                    if (f.Name == name) return true;
            }
            catch (Exception) { }
            return false;
        }

        static int ReadBuild()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("CurrentBuildNumber");
                        int b;
                        if (v != null && int.TryParse(v.ToString(), out b)) return b;
                    }
                }
            }
            catch (Exception) { }
            return 0;
        }

        static bool SystemDark()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int) return (int)v == 0;
                    }
                }
            }
            catch (Exception) { }
            return false;
        }

        static Color SystemAccent()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AccentColor");
                        if (v is int)
                        {
                            uint u = unchecked((uint)(int)v);
                            return Color.FromArgb((int)(u & 0xFF), (int)((u >> 8) & 0xFF), (int)((u >> 16) & 0xFF));
                        }
                        v = k.GetValue("ColorizationColor");
                        if (v is int)
                        {
                            uint u = unchecked((uint)(int)v);
                            return Color.FromArgb((int)((u >> 16) & 0xFF), (int)((u >> 8) & 0xFF), (int)(u & 0xFF));
                        }
                    }
                }
            }
            catch (Exception) { }
            return Color.FromArgb(0, 120, 215);
        }

        public static void Reload()
        {
            Win11 = Settings.ThemeStyle == "win11" || (Settings.ThemeStyle == "auto" && WinBuild >= 22000);
            Dark = Settings.ThemeMode == "dark" || (Settings.ThemeMode == "auto" && SystemDark());

            Accent = SystemAccent();
            if (Dark && Gfx.Lum(Accent) < 0.22) Accent = Gfx.Blend(Accent, Color.White, 0.35);
            if (!Dark && Gfx.Lum(Accent) > 0.8) Accent = Gfx.Blend(Accent, Color.Black, 0.25);
            AccentText = Gfx.Lum(Accent) > 0.62 ? Color.Black : Color.White;
            AccentHover = Dark ? Gfx.Blend(Accent, Color.White, 0.15) : Gfx.Blend(Accent, Color.Black, 0.12);

            if (!Win11 && !Dark)
            {
                Window = Color.FromArgb(240, 240, 240); Content = Color.White; Header = Color.FromArgb(247, 247, 247);
                Border = Color.FromArgb(218, 218, 218); Text = Color.FromArgb(26, 26, 26); TextDim = Color.FromArgb(102, 102, 102);
                Hover = Color.FromArgb(224, 224, 224); Pressed = Color.FromArgb(204, 204, 204); Track = Color.FromArgb(230, 230, 230);
                ButtonBack = Color.FromArgb(225, 225, 225); ButtonHover = Color.FromArgb(229, 241, 251); ButtonPress = Color.FromArgb(204, 228, 247);
            }
            else if (!Win11 && Dark)
            {
                Window = Color.FromArgb(43, 43, 43); Content = Color.FromArgb(31, 31, 31); Header = Color.FromArgb(37, 37, 37);
                Border = Color.FromArgb(64, 64, 64); Text = Color.FromArgb(240, 240, 240); TextDim = Color.FromArgb(160, 160, 160);
                Hover = Color.FromArgb(62, 62, 62); Pressed = Color.FromArgb(80, 80, 80); Track = Color.FromArgb(58, 58, 58);
                ButtonBack = Color.FromArgb(51, 51, 51); ButtonHover = Color.FromArgb(69, 69, 69); ButtonPress = Color.FromArgb(85, 85, 85);
            }
            else if (Win11 && !Dark)
            {
                Window = Color.FromArgb(243, 243, 243); Content = Color.FromArgb(251, 251, 251); Header = Color.FromArgb(249, 249, 249);
                Border = Color.FromArgb(229, 229, 229); Text = Color.FromArgb(27, 27, 27); TextDim = Color.FromArgb(96, 96, 96);
                Hover = Color.FromArgb(234, 234, 234); Pressed = Color.FromArgb(224, 224, 224); Track = Color.FromArgb(228, 228, 228);
                ButtonBack = Color.FromArgb(253, 253, 253); ButtonHover = Color.FromArgb(249, 249, 249); ButtonPress = Color.FromArgb(245, 245, 245);
            }
            else
            {
                Window = Color.FromArgb(32, 32, 32); Content = Color.FromArgb(39, 39, 39); Header = Color.FromArgb(43, 43, 43);
                Border = Color.FromArgb(58, 58, 58); Text = Color.FromArgb(245, 245, 245); TextDim = Color.FromArgb(157, 157, 157);
                Hover = Color.FromArgb(50, 50, 50); Pressed = Color.FromArgb(60, 60, 60); Track = Color.FromArgb(64, 64, 64);
                ButtonBack = Color.FromArgb(55, 55, 55); ButtonHover = Color.FromArgb(62, 62, 62); ButtonPress = Color.FromArgb(50, 50, 50);
            }
            Select = Gfx.Blend(Accent, Content, Dark ? 0.35 : 0.18);
            Green = Dark ? Color.FromArgb(76, 194, 120) : Color.FromArgb(34, 160, 90);
            Blue = Dark ? Color.FromArgb(77, 163, 255) : Color.FromArgb(0, 120, 215);
            Red = Dark ? Color.FromArgb(255, 99, 97) : Color.FromArgb(209, 52, 56);
            Gray = Dark ? Color.FromArgb(130, 130, 130) : Color.FromArgb(150, 150, 150);

        }

        static int Ref(Color c)
        {
            return c.R | (c.G << 8) | (c.B << 16);
        }

        public static void StyleWindow(Form f)
        {
            if (!f.IsHandleCreated) return;
            IntPtr h = f.Handle;
            Native.SetAttr(h, 20, Dark ? 1 : 0);
            Native.SetAttr(h, 19, Dark ? 1 : 0);
            if (WinBuild >= 22000)
            {
                Native.SetAttr(h, 33, Win11 ? 2 : 1);
                if (Win11)
                {
                    Native.SetAttr(h, 35, Ref(Window));
                    Native.SetAttr(h, 36, Ref(Text));
                }
                else
                {
                    Native.SetAttr(h, 35, unchecked((int)0xFFFFFFFF));
                    Native.SetAttr(h, 36, unchecked((int)0xFFFFFFFF));
                }
            }
        }

        public static void StyleControl(Control c)
        {
            if (!c.IsHandleCreated) return;
            try { Native.SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch (Exception) { }
        }
    }

    public static class Gfx
    {
        public static double Lum(Color c)
        {
            return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        }

        public static Color Blend(Color a, Color b, double t)
        {
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            return Color.FromArgb(
                (int)Math.Round(a.R * t + b.R * (1 - t)),
                (int)Math.Round(a.G * t + b.G * (1 - t)),
                (int)Math.Round(a.B * t + b.B * (1 - t)));
        }

        public static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (radius <= 0 || r.Width < 2 || r.Height < 2)
            {
                p.AddRectangle(r);
                return p;
            }
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, Color c, Rectangle r, int radius)
        {
            using (SolidBrush b = new SolidBrush(c))
            {
                if (radius <= 0)
                {
                    g.FillRectangle(b, r);
                    return;
                }
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = RoundRect(r, radius)) g.FillPath(b, p);
                g.SmoothingMode = old;
            }
        }

        public static void Border(Graphics g, Color c, Rectangle r, int radius)
        {
            Rectangle q = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
            using (Pen pen = new Pen(c))
            {
                if (radius <= 0)
                {
                    g.DrawRectangle(pen, q);
                    return;
                }
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath p = RoundRect(q, radius)) g.DrawPath(pen, p);
                g.SmoothingMode = old;
            }
        }

        /// <summary>
        /// A horseshoe magnet as a thin outline in one colour, like the Segoe icons next to it
        /// (drawn as a vector, the icon font has no magnet).
        /// </summary>
        public static void DrawMagnet(Graphics g, Rectangle r, Color c)
        {
            float s = Math.Min(r.Width, r.Height);
            float cx = r.X + r.Width / 2f;
            float y0 = r.Y + (r.Height - s) / 2f;
            float pw = Math.Max(1.0f, Theme.Scale * 1.0f);  // hairline stroke, same weight as the font icons
            float ro = s * 0.33f;                           // outer radius of the bend
            float t = s * 0.22f;                            // thickness of the magnet
            float ri = ro - t;                              // inner radius
            float yTop = y0 + pw + s * 0.04f;
            float yc = y0 + s * 0.58f;                      // where the arms turn into the bend
            float cap = yTop + s * 0.22f;                   // line that separates the pole tips
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddLine(cx - ro, yTop, cx - ro, yc);
                p.AddArc(cx - ro, yc - ro, ro * 2, ro * 2, 180, -180);
                p.AddLine(cx + ro, yc, cx + ro, yTop);
                p.AddLine(cx + ro, yTop, cx + ri, yTop);
                p.AddLine(cx + ri, yTop, cx + ri, yc);
                p.AddArc(cx - ri, yc - ri, ri * 2, ri * 2, 0, 180);
                p.AddLine(cx - ri, yc, cx - ri, yTop);
                p.CloseFigure();
                using (Pen pen = new Pen(c, pw))
                {
                    pen.LineJoin = LineJoin.Round;
                    g.DrawPath(pen, p);
                    g.DrawLine(pen, cx - ro, cap, cx - ri, cap);
                    g.DrawLine(pen, cx + ri, cap, cx + ro, cap);
                }
            }
            g.SmoothingMode = old;
        }

        /// <summary>Check box in the current theme (flat for Windows 10, rounded for Windows 11).</summary>
        public static void DrawCheck(Graphics g, Rectangle box, bool on, bool hot)
        {
            int rad = Theme.Win11 ? Theme.S(4) : 0;
            if (on)
            {
                Fill(g, Theme.Accent, box, rad);
                SmoothingMode old = g.SmoothingMode;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Theme.AccentText, Math.Max(1.5f, Theme.Scale * 1.6f)))
                {
                    int bs = box.Width;
                    g.DrawLines(p, new Point[] {
                        new Point(box.X + bs * 22 / 100, box.Y + bs * 52 / 100),
                        new Point(box.X + bs * 42 / 100, box.Y + bs * 72 / 100),
                        new Point(box.X + bs * 78 / 100, box.Y + bs * 30 / 100) });
                }
                g.SmoothingMode = old;
            }
            else
            {
                Fill(g, Theme.Content, box, rad);
                Border(g, hot ? Theme.Accent : Theme.TextDim, box, rad);
            }
        }

        public static void Line(Graphics g, Color c, int x1, int y1, int x2, int y2)
        {
            using (Pen pen = new Pen(c)) g.DrawLine(pen, x1, y1, x2, y2);
        }

        public static void Text(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags extra)
        {
            if (string.IsNullOrEmpty(s)) return;
            TextFormatFlags fl = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | extra;
            TextRenderer.DrawText(g, s, f, r, c, fl);
        }

        public static Size Measure(string s, Font f)
        {
            return TextRenderer.MeasureText(s, f, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }
}
