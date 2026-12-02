// DesktopMessage.cs - NightShift's own message box. Windows' MessageBox and TaskDialog are always white,
// so every question and notice the app shows goes through here and follows the theme.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace NightShift
{
    public static class DesktopMessage
    {
        public static DialogResult Show(string text, string caption) =>
            Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None);

        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) =>
            Show(null, text, caption, buttons, icon);

        public static DialogResult Show(IWin32Window owner, string text, string caption) =>
            Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None);

        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons) =>
            Show(owner, text, caption, buttons, MessageBoxIcon.None);

        /// Same buttons and answers as MessageBox.Show. Closing the window counts as Cancel (or No, or OK when that's all there is).
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
            MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            var (labels, results) = Buttons(buttons);
            int focus = defaultButton switch
            {
                MessageBoxDefaultButton.Button2 => 1,
                MessageBoxDefaultButton.Button3 => 2,
                _ => 0
            };
            int closed = Array.IndexOf(results, DialogResult.Cancel);
            if (closed < 0) closed = Array.IndexOf(results, DialogResult.No);
            if (closed < 0) closed = results.Length - 1;
            int pick = Ask(owner, caption, null, text, icon, labels, Math.Min(focus, labels.Length - 1), closed);
            return results[pick < 0 ? closed : pick];
        }

        /// A question with your own buttons. Returns the index of the button pressed, or -1 when closed.
        public static int Choose(IWin32Window owner, string caption, string heading, string text, params string[] buttons) =>
            Ask(owner, caption, heading, text, MessageBoxIcon.None, buttons, 0, -1);

        public static (string[] labels, DialogResult[] results) Buttons(MessageBoxButtons buttons) => buttons switch
        {
            MessageBoxButtons.OKCancel => (new[] { "OK", "Cancel" }, new[] { DialogResult.OK, DialogResult.Cancel }),
            MessageBoxButtons.YesNo => (new[] { "Yes", "No" }, new[] { DialogResult.Yes, DialogResult.No }),
            MessageBoxButtons.YesNoCancel => (new[] { "Yes", "No", "Cancel" }, new[] { DialogResult.Yes, DialogResult.No, DialogResult.Cancel }),
            MessageBoxButtons.RetryCancel => (new[] { "Try again", "Cancel" }, new[] { DialogResult.Retry, DialogResult.Cancel }),
            MessageBoxButtons.AbortRetryIgnore => (new[] { "Stop", "Try again", "Ignore" }, new[] { DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore }),
            _ => (new[] { "OK" }, new[] { DialogResult.OK })
        };

        static int Ask(IWin32Window owner, string caption, string heading, string text, MessageBoxIcon icon,
            string[] buttons, int focus, int closed)
        {
            var p = DesktopStyle.Current;
            using var f = new Form
            {
                Text = string.IsNullOrEmpty(caption) ? "NightShift" : caption, Font = new Font("Segoe UI", 10f),
                BackColor = p.Surface, ForeColor = p.Ink, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = owner == null,
                StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, KeyPreview = true
            };
            DesktopStyle.Dress(f);
            float k; using (var g = f.CreateGraphics()) k = g.DpiX / 96f;
            int S(int px) => (int)(px * k);

            var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(S(22), S(20), S(22), S(16)), BackColor = p.Surface };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            f.Controls.Add(layout);

            var (glyph, tint) = Glyph(icon, p);
            if (glyph != null)
                layout.Controls.Add(new Label
                {
                    Text = glyph, Font = new Font("Segoe MDL2 Assets", 20f), ForeColor = tint, AutoSize = true,
                    Margin = new Padding(0, S(2), S(14), 0), AccessibleRole = AccessibleRole.Graphic
                }, 0, 0);
            var words = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = p.Surface, Margin = Padding.Empty };
            if (!string.IsNullOrEmpty(heading))
                words.Controls.Add(new Label
                {
                    Text = heading, AutoSize = true, UseMnemonic = false, Font = new Font("Segoe UI Semibold", 12f), ForeColor = p.Ink,
                    MaximumSize = new Size(S(440), 0), Margin = new Padding(0, 0, 0, S(8))
                });
            words.Controls.Add(new Label
            {
                Text = text ?? "", AutoSize = true, UseMnemonic = false, ForeColor = heading == null ? p.Ink : p.Muted,
                MaximumSize = new Size(S(440), 0), MinimumSize = new Size(S(260), 0), Margin = Padding.Empty
            });
            layout.Controls.Add(words, glyph != null ? 1 : 0, 0);
            if (glyph == null) layout.SetColumnSpan(words, 2);

            int chosen = -1;
            var row = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Dock = DockStyle.Fill,
                BackColor = p.Surface, Margin = new Padding(0, S(22), 0, 0)
            };
            var made = new DesktopButton[buttons.Length];
            for (int i = buttons.Length - 1; i >= 0; i--)                  // right to left: the first button ends up leftmost
            {
                int index = i;
                int width = Math.Max(S(84), TextRenderer.MeasureText(buttons[i], f.Font).Width + S(34));
                var button = new DesktopButton
                {
                    Text = buttons[i], Style = i == 0 ? ButtonStyle.Primary : ButtonStyle.Secondary,
                    Size = new Size(width, S(34)), Margin = new Padding(S(8), 0, 0, 0)
                };
                button.Click += (s, e) => { chosen = index; f.Close(); };
                made[i] = button;
                row.Controls.Add(button);
            }
            layout.Controls.Add(row, 0, 1);
            layout.SetColumnSpan(row, 2);
            f.AcceptButton = made[focus];
            if (closed >= 0) f.CancelButton = made[closed];
            f.Shown += (s, e) => made[focus].Focus();
            f.KeyDown += (s, e) =>                                        // Ctrl+C copies the message, like Windows' message box
            {
                if (e.Control && e.KeyCode == Keys.C)
                {
                    try { Clipboard.SetText(f.Text + "\r\n\r\n" + (heading == null ? "" : heading + "\r\n\r\n") + text); } catch (Exception) { }
                    e.Handled = true;
                }
            };
            Sound(icon);
            f.ShowDialog(owner);
            return chosen;
        }

        static (string glyph, Color tint) Glyph(MessageBoxIcon icon, DesktopStyle.Palette p) => icon switch
        {
            MessageBoxIcon.Error => ("", p.StatusFailed),           // also Hand and Stop
            MessageBoxIcon.Warning => ("", p.StatusPaused),         // also Exclamation
            MessageBoxIcon.Question => ("", p.Accent),
            MessageBoxIcon.Information => ("", p.Accent),           // also Asterisk
            _ => (null, p.Ink)
        };

        static void Sound(MessageBoxIcon icon)
        {
            try
            {
                switch (icon)
                {
                    case MessageBoxIcon.Error: System.Media.SystemSounds.Hand.Play(); break;
                    case MessageBoxIcon.Warning: System.Media.SystemSounds.Exclamation.Play(); break;
                    case MessageBoxIcon.Question: System.Media.SystemSounds.Question.Play(); break;
                    case MessageBoxIcon.Information: System.Media.SystemSounds.Asterisk.Play(); break;
                }
            }
            catch (Exception) { }                                         // no sound device: stay quiet
        }
    }
}
