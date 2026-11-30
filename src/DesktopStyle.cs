using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NightShift
{
    /// Which theme to use.
    public enum ThemeMode { System, Light, Dark }

    static class DesktopStyle
    {
        // Light palette (the current defaults)
        static readonly Palette LightPalette = new Palette
        {
            Ink = Color.FromArgb(27, 29, 32),
            Muted = Color.FromArgb(102, 107, 116),
            Rail = Color.FromArgb(248, 248, 249),
            Line = Color.FromArgb(225, 226, 229),
            Selected = Color.FromArgb(235, 236, 238),
            Surface = Color.White,
            PrimaryFill = Color.FromArgb(27, 29, 32),
            PrimaryHover = Color.FromArgb(52, 55, 61),
            PrimaryText = Color.White,
            StatusRunning = Color.RoyalBlue,
            StatusPaused = Color.DarkOrange,
            StatusDone = Color.SeaGreen,
            StatusFailed = Color.Firebrick,
            ListViewHeaderBack = Color.White,
            ListViewHeaderFore = Color.FromArgb(27, 29, 32),
            TextBoxBack = Color.FromArgb(248, 248, 249),
            TextBoxFore = Color.FromArgb(27, 29, 32),
            ComboBoxBack = Color.White,
            ComboBoxFore = Color.FromArgb(27, 29, 32),
            ScrollBarBack = Color.White,
            ScrollBarThumb = Color.FromArgb(225, 226, 229),
            StatusStripBack = Color.White,
            StatusStripFore = Color.FromArgb(102, 107, 116),
            Card = Color.White,
            CardLine = Color.FromArgb(225, 226, 229),
            Accent = Color.FromArgb(37, 99, 235),
            AccentLight = Color.FromArgb(96, 145, 245),
            AccentText = Color.White,
            AccentTint = Color.FromArgb(232, 239, 253),
        };

        // Dark palette - midnight blue: near-black navy, raised cards, a blue that glows
        static readonly Palette DarkPalette = new Palette
        {
            Ink = Color.FromArgb(238, 242, 251),           // soft blue-white text
            Muted = Color.FromArgb(141, 151, 173),         // readable muted text
            Rail = Color.FromArgb(9, 12, 21),              // sidebar, a step darker than cards
            Line = Color.FromArgb(34, 42, 62),             // subtle borders
            Selected = Color.FromArgb(22, 34, 62),         // selected nav/item
            Surface = Color.FromArgb(6, 8, 15),            // midnight, not pure black
            PrimaryFill = Color.FromArgb(91, 155, 255),    // accent blue
            PrimaryHover = Color.FromArgb(130, 178, 255),
            PrimaryText = Color.FromArgb(6, 16, 31),       // dark text on the bright blue
            StatusRunning = Color.FromArgb(169, 200, 255), // light blue
            StatusPaused = Color.FromArgb(255, 190, 100),  // soft amber
            StatusDone = Color.FromArgb(98, 211, 154),     // soft green
            StatusFailed = Color.FromArgb(239, 107, 107),  // soft red
            ListViewHeaderBack = Color.FromArgb(14, 18, 30),
            ListViewHeaderFore = Color.FromArgb(238, 242, 251),
            TextBoxBack = Color.FromArgb(9, 12, 21),
            TextBoxFore = Color.FromArgb(205, 214, 235),
            ComboBoxBack = Color.FromArgb(14, 18, 30),
            ComboBoxFore = Color.FromArgb(238, 242, 251),
            ScrollBarBack = Color.FromArgb(6, 8, 15),
            ScrollBarThumb = Color.FromArgb(34, 42, 62),
            StatusStripBack = Color.FromArgb(6, 8, 15),
            StatusStripFore = Color.FromArgb(141, 151, 173),
            Card = Color.FromArgb(14, 18, 30),
            CardLine = Color.FromArgb(30, 38, 58),
            Accent = Color.FromArgb(91, 155, 255),
            AccentLight = Color.FromArgb(169, 200, 255),
            AccentText = Color.FromArgb(6, 16, 31),
            AccentTint = Color.FromArgb(20, 34, 66),
        };

        static Palette current = LightPalette;
        public static ThemeMode CurrentMode = ThemeMode.Light;

        // Current palette (switches between LightPalette and DarkPalette)
        public static Palette Current => current;

        // Palette struct - all themeable colours in one place
        public struct Palette
        {
            public Color Ink;               // main text
            public Color Muted;             // secondary text
            public Color Rail;              // sidebar, log background
            public Color Line;              // borders, dividers
            public Color Selected;          // selected nav, list items
            public Color Surface;           // main window background (replaces Color.White)
            public Color PrimaryFill;       // primary button fill
            public Color PrimaryHover;      // primary button hover
            public Color PrimaryText;       // primary button text
            public Color StatusRunning;     // running job colour
            public Color StatusPaused;      // paused job colour
            public Color StatusDone;        // done job colour
            public Color StatusFailed;      // failed job colour
            public Color ListViewHeaderBack; // ListView column headers
            public Color ListViewHeaderFore; // ListView column header text
            public Color TextBoxBack;       // TextBox/RichTextBox background
            public Color TextBoxFore;       // TextBox/RichTextBox text
            public Color ComboBoxBack;      // ComboBox background
            public Color ComboBoxFore;      // ComboBox text
            public Color ScrollBarBack;     // ScrollBar background
            public Color ScrollBarThumb;    // ScrollBar thumb
            public Color StatusStripBack;   // StatusStrip background
            public Color StatusStripFore;   // StatusStrip text
            public Color Card;              // raised card background
            public Color CardLine;          // card outline
            public Color Accent;            // the theme's blue (gradients start here)
            public Color AccentLight;       // the light end of the blue gradient
            public Color AccentText;        // text on an accent gradient
            public Color AccentTint;        // a faint blue wash (selected nav, pills)
        }

        // Switch theme and notify listeners
        public static event Action ThemeChanged;
        public static void SetTheme(ThemeMode mode)
        {
            if (mode == ThemeMode.System) mode = IsSystemLight() ? ThemeMode.Light : ThemeMode.Dark;  // follow Windows (e.g. the Settings preview)
            CurrentMode = mode;
            current = mode == ThemeMode.Dark ? DarkPalette : LightPalette;
            ThemeChanged?.Invoke();
        }

        /// Windows' app theme (HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme).
        public static bool IsSystemLight()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key?.GetValue("AppsUseLightTheme") is int value) return value == 1;
                }
            }
            catch { }
            return true;                                                  // can't tell: light
        }

        /// Keeps a native control's scrollbars (and similar parts) dark or light with the theme, now and after its handle is made.
        public static void FollowThemeNatively(Control c, string darkTheme = "DarkMode_Explorer", string lightTheme = "Explorer")
        {
            void Apply() { if (c.IsHandleCreated && !c.IsDisposed) SetWindowTheme(c.Handle, CurrentMode == ThemeMode.Dark ? darkTheme : lightTheme, null); }
            Action onTheme = () => { if (c.IsHandleCreated) c.BeginInvoke(new Action(Apply)); };
            c.HandleCreated += (s, e) => Apply();
            ThemeChanged += onTheme;
            c.Disposed += (s, e) => ThemeChanged -= onTheme;
            Apply();
        }

        [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        public static GraphicsPath Rounded(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float diameter = 2 * radius;
            path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// A rounded card: soft shadow, card fill, hairline outline, and an optional blue glow for the card that matters most.
        public static void PaintCard(Graphics g, RectangleF r, float radius, bool glow = false)
        {
            var p = Current;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool dark = CurrentMode == ThemeMode.Dark;
            if (glow && dark)                                             // a few widening, fading outlines read as a glow
                for (int i = 6; i >= 1; i--)
                {
                    using var halo = Rounded(RectangleF.Inflate(r, i * 1.5f, i * 1.5f), radius + i * 1.5f);
                    using var pen = new Pen(Color.FromArgb(9 - i, p.Accent), 3f);
                    g.DrawPath(pen, halo);
                }
            using (var path = Rounded(r, radius))
            {
                using (var fill = new LinearGradientBrush(r, Lighten(p.Card, dark ? 6 : 0), p.Card, LinearGradientMode.Vertical))
                    g.FillPath(fill, path);
                using var outline = new Pen(glow ? Color.FromArgb(dark ? 90 : 140, p.Accent) : p.CardLine);
                g.DrawPath(outline, path);
            }
        }

        /// The accent gradient used by primary buttons and progress fills.
        public static LinearGradientBrush AccentBrush(RectangleF r, bool vertical = true)
        {
            var p = Current;
            if (r.Width < 1) r.Width = 1;
            if (r.Height < 1) r.Height = 1;
            return new LinearGradientBrush(r, vertical ? p.AccentLight : p.Accent, vertical ? p.Accent : p.AccentLight,
                vertical ? LinearGradientMode.Vertical : LinearGradientMode.Horizontal);
        }

        public static Color Lighten(Color c, int amount) =>
            Color.FromArgb(c.A, Math.Min(255, c.R + amount), Math.Min(255, c.G + amount), Math.Min(255, c.B + amount));

        /// Draws the NightShift crescent moon in the accent gradient.
        public static void PaintMoon(Graphics g, RectangleF r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var moon = new GraphicsPath();
            moon.AddEllipse(r);
            using var bite = new GraphicsPath();
            bite.AddEllipse(r.X + r.Width * .36f, r.Y - r.Height * .22f, r.Width * .82f, r.Height * .82f);
            using var region = new Region(moon);
            region.Exclude(bite);
            using var brush = AccentBrush(r);
            g.FillRegion(brush, region);
        }
    }

    /// A panel drawn as a rounded card. Its children should use Palette.Card as their background.
    class CardPanel : Panel
    {
        [DefaultValue(false)]
        public bool Glow { get; set; }

        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DesktopStyle.ThemeChanged += Repaint;
        }

        void Repaint() { if (IsHandleCreated) BeginInvoke(new Action(Invalidate)); }

        protected override void OnPaintBackground(PaintEventArgs e) => e.Graphics.Clear(Parent?.BackColor ?? DesktopStyle.Current.Surface);

        protected override void OnPaint(PaintEventArgs e)
        {
            float scale = DeviceDpi / 96f;
            float inset = Glow ? 10 * scale : 1;
            DesktopStyle.PaintCard(e.Graphics, new RectangleF(inset, inset, Width - 2 * inset - 1, Height - 2 * inset - 1), 14 * scale, Glow);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DesktopStyle.ThemeChanged -= Repaint;
            base.Dispose(disposing);
        }
    }

    enum ButtonStyle { Secondary, Primary, Navigation }

    sealed class DesktopButton : Button
    {
        bool hovered;
        bool selected;

        [DefaultValue(ButtonStyle.Secondary)]
        public ButtonStyle Style { get; set; }
        [DefaultValue("")]
        public string Glyph { get; set; } = "";
        [DefaultValue(false)]
        public bool Selected
        {
            get => selected;
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        public DesktopButton()
        {
            FlatStyle = FlatStyle.Flat;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // Subscribe to theme changes to repaint
            DesktopStyle.ThemeChanged += Invalidate;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = DesktopStyle.Current;
            var graphics = e.Graphics;
            graphics.Clear(Parent?.BackColor ?? p.Surface);
            if (Width < 3 || Height < 3) return;
            float scale = DeviceDpi / 96f;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var shape = new RectangleF(1, 1, Width - 3, Height - 3);
            using var outline = DesktopStyle.Rounded(shape, 9 * scale);
            Color parentBack = Parent?.BackColor ?? p.Surface;
            Color background = Style switch
            {
                ButtonStyle.Primary when Enabled => hovered ? p.PrimaryHover : p.PrimaryFill,
                ButtonStyle.Primary => p.Line,                          // disabled primary
                ButtonStyle.Navigation when Selected => p.AccentTint,
                ButtonStyle.Navigation when hovered => p.Selected,
                ButtonStyle.Navigation => parentBack,
                _ when hovered && Enabled => p.Selected,                // secondary hover
                _ => DesktopStyle.Lighten(parentBack, DesktopStyle.CurrentMode == ThemeMode.Dark ? 5 : 0)  // secondary normal
            };
            if (Style == ButtonStyle.Primary && Enabled)                  // the blue gradient, lighter on hover
            {
                using var gradient = DesktopStyle.AccentBrush(shape);
                if (hovered) gradient.Blend = new Blend { Factors = new[] { 0f, .55f }, Positions = new[] { 0f, 1f } };
                graphics.FillPath(gradient, outline);
            }
            else
            {
                using var fill = new SolidBrush(background);
                graphics.FillPath(fill, outline);
            }
            if (Style == ButtonStyle.Secondary || (Style == ButtonStyle.Primary && !Enabled))
            {
                using var pen = new Pen(hovered && Enabled ? Color.FromArgb(120, p.Accent) : p.CardLine);
                graphics.DrawPath(pen, outline);
            }
            else if (Style == ButtonStyle.Navigation && Selected)
            {
                using var pen = new Pen(Color.FromArgb(90, p.Accent));
                graphics.DrawPath(pen, outline);
            }

            Color textColor = !Enabled ? p.Muted : Style == ButtonStyle.Primary ? p.AccentText
                : Style == ButtonStyle.Navigation && Selected ? p.AccentLight
                : Style == ButtonStyle.Navigation ? p.Muted : p.Ink;
            var bounds = ClientRectangle;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            if (Style == ButtonStyle.Navigation)
            {
                bounds.X += (int)(14 * scale);
                if (Glyph.Length > 0)
                {
                    using var glyphFont = new Font("Segoe MDL2 Assets", 12f);
                    TextRenderer.DrawText(graphics, Glyph, glyphFont, bounds, textColor, flags);
                    bounds.X += (int)(29 * scale);
                }
                bounds.Width = Width - bounds.X;
            }
            else flags |= TextFormatFlags.HorizontalCenter;

            TextRenderer.DrawText(graphics, Text, Font, bounds, textColor, flags);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -5, -5), textColor, background);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DesktopStyle.ThemeChanged -= Invalidate;
            base.Dispose(disposing);
        }
    }

    /// A ListView that, in dark mode, clears the column lines Windows draws in the empty space below the rows.
    sealed class ThemedListView : ListView
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F || DesktopStyle.CurrentMode != ThemeMode.Dark || View != View.Details) return;  // WM_PAINT
            int top = Math.Max(Items.Count > 0 ? GetItemRect(Items.Count - 1).Bottom : 0, HeaderBottom());  // below the last row
            if (top >= ClientSize.Height) return;                                                         // rows fill the view
            using (var g = CreateGraphics())
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, 0, top, ClientSize.Width, ClientSize.Height - top);
        }

        int HeaderBottom()                                     // the column headers live inside the client area
        {
            if (!IsHandleCreated || Columns.Count == 0) return 0;
            IntPtr header = SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);  // LVM_GETHEADER
            return header != IntPtr.Zero && GetWindowRect(header, out var r) ? r.Bottom - r.Top : 0;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        struct RECT { public int Left, Top, Right, Bottom; }
    }

    /// A flat progress bar that follows the theme (the Windows one stays light in dark mode).
    sealed class DesktopProgress : Control
    {
        int value, maximum = 100, marqueePos;
        ProgressBarStyle style = ProgressBarStyle.Continuous;
        readonly Timer marquee = new Timer { Interval = 30 };
        readonly Action repaint;

        public DesktopProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            marquee.Tick += (s, e) => { marqueePos = (marqueePos + Math.Max(2, Width / 120)) % Math.Max(1, Width + Width / 4); Invalidate(); };
            repaint = () => { if (IsHandleCreated) BeginInvoke(new Action(Invalidate)); };
            DesktopStyle.ThemeChanged += repaint;
        }

        [DefaultValue(100)]
        public int Maximum { get => maximum; set { maximum = Math.Max(1, value); Invalidate(); } }
        [DefaultValue(0)]
        public int Value { get => value; set { int v = Math.Max(0, Math.Min(maximum, value)); if (v != this.value) { this.value = v; Invalidate(); } } }
        [DefaultValue(ProgressBarStyle.Continuous)]
        public ProgressBarStyle Style
        {
            get => style;
            set { style = value; marqueePos = 0; marquee.Enabled = value == ProgressBarStyle.Marquee; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = DesktopStyle.Current;
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? p.Surface);
            if (Width < 4 || Height < 2) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Math.Min(Height - 1, 6 * DeviceDpi / 96f);
            var track = new RectangleF(0, (Height - h) / 2, Width - 1, h);
            using (var path = DesktopStyle.Rounded(track, h / 2))
            using (var brush = new SolidBrush(p.Line))
                g.FillPath(brush, path);
            RectangleF fill;
            if (style == ProgressBarStyle.Marquee)
            {
                float w = Width / 4f;
                fill = RectangleF.Intersect(track, new RectangleF(marqueePos - w, track.Y, w, h));
            }
            else fill = new RectangleF(track.X, track.Y, track.Width * value / maximum, h);
            if (fill.Width < 1) return;
            if (DesktopStyle.CurrentMode == ThemeMode.Dark)                // a soft glow under the fill
                for (int i = 3; i >= 1; i--)
                {
                    var halo = RectangleF.Inflate(fill, i * 1.5f, i * 1.2f);
                    using var hp = DesktopStyle.Rounded(halo, halo.Height / 2);
                    using var hb = new SolidBrush(Color.FromArgb(18, DesktopStyle.Current.Accent));
                    g.FillPath(hb, hp);
                }
            using (var path = DesktopStyle.Rounded(fill, Math.Min(h, fill.Width) / 2))
            using (var brush = DesktopStyle.AccentBrush(new RectangleF(track.X, track.Y, track.Width, h), vertical: false))
                g.FillPath(brush, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { DesktopStyle.ThemeChanged -= repaint; marquee.Dispose(); }
            base.Dispose(disposing);
        }
    }

    sealed class DesktopSwitch : CheckBox
    {
        public DesktopSwitch()
        {
            AutoSize = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DesktopStyle.ThemeChanged += () => Invalidate();
        }

        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = DesktopStyle.Current;
            e.Graphics.Clear(Parent?.BackColor ?? p.Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = DeviceDpi / 96f;
            float height = 20 * scale;
            float width = 36 * scale;
            float x = (Width - width) / 2;
            float y = (Height - height) / 2;
            using var track = DesktopStyle.Rounded(new RectangleF(x, y, width, height), height / 2);
            if (Checked)
            {
                using var on = DesktopStyle.AccentBrush(new RectangleF(x, y, width, height), vertical: false);
                e.Graphics.FillPath(on, track);
            }
            else
            {
                using var off = new SolidBrush(p.Line);
                e.Graphics.FillPath(off, track);
            }
            float knob = 14 * scale;
            using var knobBrush = new SolidBrush(Checked ? Color.White : p.Muted);
            e.Graphics.FillEllipse(knobBrush, Checked ? x + width - knob - 3 * scale : x + 3 * scale,
                y + 3 * scale, knob, knob);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DesktopStyle.ThemeChanged -= () => Invalidate();
            base.Dispose(disposing);
        }
    }
}
