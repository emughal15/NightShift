using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NightShift
{
    static class DesktopStyle
    {
        public static readonly Color Ink = Color.FromArgb(27, 29, 32);
        public static readonly Color Muted = Color.FromArgb(102, 107, 116);
        public static readonly Color Rail = Color.FromArgb(248, 248, 249);
        public static readonly Color Line = Color.FromArgb(225, 226, 229);
        public static readonly Color Selected = Color.FromArgb(235, 236, 238);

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
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var graphics = e.Graphics;
            graphics.Clear(Parent?.BackColor ?? Color.White);
            if (Width < 3 || Height < 3) return;
            float scale = DeviceDpi / 96f;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var outline = DesktopStyle.Rounded(new RectangleF(1, 1, Width - 3, Height - 3), 7 * scale);
            Color background = Style switch
            {
                ButtonStyle.Primary when Enabled => hovered ? Color.FromArgb(52, 55, 61) : DesktopStyle.Ink,
                ButtonStyle.Primary => DesktopStyle.Rail,
                ButtonStyle.Navigation when Selected || hovered => DesktopStyle.Selected,
                ButtonStyle.Navigation => Parent?.BackColor ?? Color.White,
                _ when hovered && Enabled => DesktopStyle.Rail,
                _ => Color.White
            };
            using var fill = new SolidBrush(background);
            graphics.FillPath(fill, outline);
            if (Style == ButtonStyle.Secondary || (Style == ButtonStyle.Primary && !Enabled))
            {
                using var pen = new Pen(DesktopStyle.Line);
                graphics.DrawPath(pen, outline);
            }

            Color textColor = !Enabled ? DesktopStyle.Muted : Style == ButtonStyle.Primary ? Color.White : DesktopStyle.Ink;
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
    }

    sealed class DesktopSwitch : CheckBox
    {
        public DesktopSwitch()
        {
            AutoSize = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Color.White);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = DeviceDpi / 96f;
            float height = 20 * scale;
            float width = 36 * scale;
            float x = (Width - width) / 2;
            float y = (Height - height) / 2;
            using var track = DesktopStyle.Rounded(new RectangleF(x, y, width, height), height / 2);
            using var brush = new SolidBrush(Checked ? DesktopStyle.Ink : DesktopStyle.Line);
            e.Graphics.FillPath(brush, track);
            float knob = 14 * scale;
            e.Graphics.FillEllipse(Brushes.White, Checked ? x + width - knob - 3 * scale : x + 3 * scale,
                y + 3 * scale, knob, knob);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }
    }
}
