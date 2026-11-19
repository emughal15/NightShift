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
        };

        // Dark palette - easy on the eyes at night
        static readonly Palette DarkPalette = new Palette
        {
            Ink = Color.FromArgb(235, 237, 240),           // soft off-white text
            Muted = Color.FromArgb(148, 152, 161),         // readable muted text
            Rail = Color.FromArgb(30, 32, 36),             // slightly lighter than surface
            Line = Color.FromArgb(60, 64, 72),             // subtle borders
            Selected = Color.FromArgb(45, 50, 60),         // selected nav/item
            Surface = Color.FromArgb(18, 19, 22),          // near-black, not pure black
            PrimaryFill = Color.FromArgb(58, 134, 255),    // accent blue
            PrimaryHover = Color.FromArgb(90, 155, 255),
            PrimaryText = Color.White,
            StatusRunning = Color.FromArgb(100, 180, 255), // lighter blue
            StatusPaused = Color.FromArgb(255, 180, 80),   // softer orange
            StatusDone = Color.FromArgb(100, 220, 140),    // softer green
            StatusFailed = Color.FromArgb(255, 100, 100),  // softer red
            ListViewHeaderBack = Color.FromArgb(30, 32, 36),
            ListViewHeaderFore = Color.FromArgb(235, 237, 240),
            TextBoxBack = Color.FromArgb(25, 27, 31),
            TextBoxFore = Color.FromArgb(235, 237, 240),
            ComboBoxBack = Color.FromArgb(25, 27, 31),
            ComboBoxFore = Color.FromArgb(235, 237, 240),
            ScrollBarBack = Color.FromArgb(18, 19, 22),
            ScrollBarThumb = Color.FromArgb(60, 64, 72),
            StatusStripBack = Color.FromArgb(18, 19, 22),
            StatusStripFore = Color.FromArgb(148, 152, 161),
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
            DesktopStyle.ThemeChanged += () => Invalidate();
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
            using var outline = DesktopStyle.Rounded(new RectangleF(1, 1, Width - 3, Height - 3), 7 * scale);
            Color background = Style switch
            {
                ButtonStyle.Primary when Enabled => hovered ? p.PrimaryHover : p.PrimaryFill,
                ButtonStyle.Primary => p.Line,                          // disabled primary
                ButtonStyle.Navigation when Selected || hovered => p.Selected,
                ButtonStyle.Navigation => Parent?.BackColor ?? p.Surface,
                _ when hovered && Enabled => p.Rail,                    // secondary hover
                _ => p.Surface                                          // secondary normal
            };
            using var fill = new SolidBrush(background);
            graphics.FillPath(fill, outline);
            if (Style == ButtonStyle.Secondary || (Style == ButtonStyle.Primary && !Enabled))
            {
                using var pen = new Pen(p.Line);
                graphics.DrawPath(pen, outline);
            }

            Color textColor = !Enabled ? p.Muted : Style == ButtonStyle.Primary ? p.PrimaryText : p.Ink;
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
            if (disposing) DesktopStyle.ThemeChanged -= () => Invalidate();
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
            using (var path = DesktopStyle.Rounded(fill, Math.Min(h, fill.Width) / 2))
            using (var brush = new SolidBrush(p.StatusDone))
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
            using var brush = new SolidBrush(Checked ? p.PrimaryFill : p.Line);
            e.Graphics.FillPath(brush, track);
            float knob = 14 * scale;
            e.Graphics.FillEllipse(new SolidBrush(p.Surface), Checked ? x + width - knob - 3 * scale : x + 3 * scale,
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
