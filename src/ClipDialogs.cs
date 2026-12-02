using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NightShift
{
    static class ClipDialogs
    {
        public static bool Confirm(IWin32Window owner, Func<int, int> scale, string message) =>
            Prompt(owner, scale, "Move to Recycle Bin", message, true) == DialogResult.OK;

        public static void Error(IWin32Window owner, Func<int, int> scale, string message) =>
            Prompt(owner, scale, "NightShift", message, false);

        static DialogResult Prompt(IWin32Window owner, Func<int, int> scale, string title, string message, bool confirm)
        {
            using var dialog = Create(title);
            var content = Content(dialog, scale);
            content.Controls.Add(new Label { Text = message, MaximumSize = new Size(scale(450), 0), MinimumSize = new Size(scale(300), 0),
                AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, scale(16)) });
            var buttons = Buttons(content, scale);
            var primary = Button(buttons, scale, confirm ? "Move to Recycle Bin" : "OK", confirm ? 160 : 80, DialogResult.OK, true);
            var cancel = confirm ? Button(buttons, scale, "Cancel", 82, DialogResult.Cancel) : primary;
            dialog.AcceptButton = cancel;
            dialog.CancelButton = cancel;
            dialog.Shown += (s, e) => cancel.Focus();
            return dialog.ShowDialog(owner);
        }

        public sealed record RecutChoice(double ShiftStart, double ShiftEnd, string Layout, string Facecam, string Hook);

        /// Trim and re-layout one clip. Returns null when canceled.
        /// layoutPreview: optional still from the run (facecam-preview.jpg) shown when the file is already there.
        /// renderPreview: given a facecam box and the start/end shifts, writes a new still and returns its path.
        public static RecutChoice Recut(IWin32Window owner, Func<int, int> scale, string title, string layout,
            string layoutPreview = null, Func<string, double, double, CancellationToken, Task<string>> renderPreview = null,
            string hookText = "")
        {
            using var dialog = Create("Re-cut clip");
            var content = Content(dialog, scale);
            content.Controls.Add(new Label { Text = title, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(scale(420), 0),
                Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold), Margin = new Padding(0, 0, 0, scale(10)) });
            content.Controls.Add(new Label { Text = "Move the start or end in seconds. Negative is earlier, positive is later.",
                AutoSize = true, MaximumSize = new Size(scale(420), 0), Margin = new Padding(0, 0, 0, scale(8)) });

            Bitmap LoadStill(string path)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
                // Decode a detached bitmap so facecam-preview.jpg stays unlocked for Clipper.
                using var stream = new MemoryStream(File.ReadAllBytes(path));
                using var loaded = Image.FromStream(stream);
                return new Bitmap(loaded);
            }

            Bitmap savedImage = null;
            Bitmap liveImage = null;
            PictureBox preview = null;
            if ((!string.IsNullOrWhiteSpace(layoutPreview) && File.Exists(layoutPreview)) || renderPreview != null)
            {
                try { savedImage = LoadStill(layoutPreview); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    savedImage?.Dispose();
                    savedImage = null;
                }
                preview = new PictureBox
                {
                    Image = savedImage, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(scale(120), scale(213)),
                    Margin = new Padding(0, 0, 0, scale(10)), AccessibleName = "Layout preview",
                    Visible = savedImage != null
                };
                preview.Disposed += (s, e) => { savedImage?.Dispose(); liveImage?.Dispose(); };
                content.Controls.Add(preview);
                content.Controls.Add(new Label
                {
                    Text = "Split preview (facecam-preview.jpg). Editing the facecam box updates this still.",
                    AutoSize = true, MaximumSize = new Size(scale(420), 0), Margin = new Padding(0, 0, 0, scale(8))
                });
            }

            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, scale(10)) };
            NumericUpDown Seconds(string name) => new DesktopNumber
            {
                Minimum = -120, Maximum = 120, DecimalPlaces = 1, Increment = 0.5m, Width = scale(90), AccessibleName = name,
                TextAlign = HorizontalAlignment.Right
            };
            var start = Seconds("Move start (seconds)");
            var end = Seconds("Move end (seconds)");
            var layouts = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = scale(150), AccessibleName = "Layout" };
            layouts.Items.AddRange(new object[] { "fit", "split", "horizontal", "crop" });
            layouts.SelectedItem = layouts.Items.Contains(layout) ? layout : "fit";
            var facecam = new TextBox { Width = scale(150), Text = "auto", AccessibleName = "Facecam box", PlaceholderText = "auto or 17,70,14,30" };
            var hook = new TextBox { Width = scale(220), Text = hookText ?? "", AccessibleName = "Hook text", PlaceholderText = "Empty removes the banner" };
            void Row(string label, Control field)
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, scale(6), scale(10), scale(6)) });
                grid.Controls.Add(field);
            }
            Row("Move start", start);
            Row("Move end", end);
            Row("Layout", layouts);
            Row("Facecam box", facecam);
            Row("Hook text", hook);
            content.Controls.Add(grid);
            foreach (Control field in new Control[] { start, end, facecam, hook }) DesktopStyle.FollowThemeNatively(field);
            var problem = new Label { AutoSize = true, Tag = "error", MaximumSize = new Size(scale(420), 0), Visible = false };
            content.Controls.Add(problem);
            void Facecam() => facecam.Enabled = (string)layouts.SelectedItem == "split";
            void ShowSaved()
            {
                if (preview == null) return;
                if (preview.Image != savedImage) preview.Image = savedImage;
                liveImage?.Dispose();
                liveImage = null;
                preview.Visible = savedImage != null;
            }
            var debounce = new System.Windows.Forms.Timer { Interval = 400 };
            CancellationTokenSource previewCts = null;
            int generation = 0;
            dialog.FormClosed += (s, e) =>
            {
                debounce.Stop();
                previewCts?.Cancel();
            };
            dialog.Disposed += (s, e) => debounce.Dispose();
            debounce.Tick += async (s, e) =>
            {
                debounce.Stop();
                if (preview == null || renderPreview == null || dialog.IsDisposed) return;
                int mine = ++generation;
                previewCts?.Cancel();
                previewCts = new CancellationTokenSource();
                var token = previewCts.Token;
                if ((string)layouts.SelectedItem != "split")
                {
                    ShowSaved();
                    return;
                }
                string box;
                try { box = ClipperTemplate.CheckFacecam(facecam.Text); }
                catch (ArgumentException) { return; }   // keep the last still while the box is half typed
                if (box == "auto")
                {
                    ShowSaved();
                    return;
                }
                try
                {
                    string path = await renderPreview(box, (double)start.Value, (double)end.Value, token);
                    if (mine != generation || token.IsCancellationRequested || dialog.IsDisposed) return;
                    Bitmap next = LoadStill(path);
                    if (next == null) return;
                    var previous = liveImage;
                    liveImage = next;
                    preview.Image = liveImage;
                    preview.Visible = true;
                    previous?.Dispose();
                    problem.Visible = false;
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)                             // async void: anything escaping here would crash NightShift
                {
                    if (mine != generation || dialog.IsDisposed) return;
                    problem.Text = ex.Message;
                    problem.Visible = true;
                }
            };
            void Schedule()
            {
                if (renderPreview == null) return;
                debounce.Stop();
                debounce.Start();
            }
            facecam.TextChanged += (s, e) => Schedule();
            start.ValueChanged += (s, e) => Schedule();               // the still is taken at the new start
            layouts.SelectedIndexChanged += (s, e) => { Facecam(); Schedule(); };
            Facecam();

            var buttons = Buttons(content, scale);
            var ok = Button(buttons, scale, "Re-cut", 90, DialogResult.None, true);
            var cancel = Button(buttons, scale, "Cancel", 82, DialogResult.Cancel);
            dialog.AcceptButton = ok;
            dialog.CancelButton = cancel;
            RecutChoice choice = null;
            ok.Click += (s, e) =>
            {
                string chosen = (string)layouts.SelectedItem;
                string box = "";
                try
                {
                    if (chosen == "split") box = ClipperTemplate.CheckFacecam(facecam.Text);
                }
                catch (ArgumentException ex)
                {
                    problem.Text = ex.Message;
                    problem.Visible = true;
                    return;
                }
                choice = new RecutChoice((double)start.Value, (double)end.Value, chosen, box, hook.Text.Trim());
                dialog.DialogResult = DialogResult.OK;
            };
            return dialog.ShowDialog(owner) == DialogResult.OK ? choice : null;
        }

        public static (string name, string[] clips)? Combine(IWin32Window owner, Func<int, int> scale, IEnumerable<string> clips)
        {
            using var dialog = Create("Combine clips");
            var content = Content(dialog, scale);
            content.Controls.Add(new Label { Text = "Clip order", AutoSize = true });
            var list = new ListBox
            {
                Size = new Size(scale(420), scale(144)), IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = scale(25), AccessibleName = "Clip order"
            };
            list.Items.AddRange(clips.Select(path => (object)new Pick(path)).ToArray());
            list.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                var p = DesktopStyle.Current;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using var background = new SolidBrush(selected ? p.Selected : p.TextBoxBack);
                e.Graphics.FillRectangle(background, e.Bounds);
                var bounds = Rectangle.Inflate(e.Bounds, -scale(5), 0);
                TextRenderer.DrawText(e.Graphics, list.Items[e.Index].ToString(), list.Font, bounds, p.Ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                e.DrawFocusRectangle();
            };
            content.Controls.Add(list);
            DesktopStyle.FollowThemeNatively(list);

            void Move(int delta)
            {
                int from = list.SelectedIndex, to = from + delta;
                if (from < 0 || to < 0 || to >= list.Items.Count) return;
                var item = list.Items[from];
                list.Items.RemoveAt(from);
                list.Items.Insert(to, item);
                list.SelectedIndex = to;
            }

            var ordering = Buttons(content, scale);
            var up = Button(ordering, scale, "Up", 75);
            var down = Button(ordering, scale, "Down", 75);
            up.Click += (s, e) => Move(-1);
            down.Click += (s, e) => Move(1);
            list.SelectedIndexChanged += (s, e) =>
            {
                up.Enabled = list.SelectedIndex > 0;
                down.Enabled = list.SelectedIndex >= 0 && list.SelectedIndex < list.Items.Count - 1;
            };
            list.SelectedIndex = 0;

            content.Controls.Add(new Label { Text = "Output name", AutoSize = true });
            var name = new TextBox
            {
                Width = scale(420), Text = "Combined " + DateTime.Now.ToString("yyyy-MM-dd HHmm"), AccessibleName = "Output name"
            };
            content.Controls.Add(name);
            DesktopStyle.FollowThemeNatively(name);
            var error = new Label { AutoSize = true, Visible = false, MaximumSize = new Size(scale(420), 0), Tag = "error" };
            content.Controls.Add(error);
            var actions = Buttons(content, scale);
            var combine = Button(actions, scale, "Combine", 100, primary: true);
            dialog.AcceptButton = combine;
            dialog.CancelButton = Button(actions, scale, "Cancel", 82, DialogResult.Cancel);

            string fileName = null;
            combine.Click += (s, e) =>
            {
                string input = name.Text.Trim();
                if (input.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) input = input[..^4];
                if (input.Length == 0 || input.Length > 180 || input.EndsWith('.') || input.EndsWith(' ') ||
                    input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || input.StartsWith(".partial-", StringComparison.OrdinalIgnoreCase) ||
                    Regex.IsMatch(input, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase))
                {
                    error.Text = "Enter a valid Windows file name.";
                    error.Visible = true;
                    name.Focus();
                    return;
                }
                fileName = input + ".mp4";
                dialog.DialogResult = DialogResult.OK;
            };
            return dialog.ShowDialog(owner) == DialogResult.OK
                ? (fileName, list.Items.Cast<Pick>().Select(pick => pick.Path).ToArray()) : null;
        }

        sealed record Pick(string Path)
        {
            public override string ToString() => System.IO.Path.GetFileNameWithoutExtension(Path);
        }

        static Form Create(string title)
        {
            var dialog = new Form
            {
                Text = title, Font = SystemFonts.MessageBoxFont, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            void Theme()
            {
                var p = DesktopStyle.Current;
                void Recolor(Control control)
                {
                    control.BackColor = control is TextBox or ListBox ? p.TextBoxBack : p.Surface;
                    control.ForeColor = Equals(control.Tag, "error") ? p.StatusFailed : p.Ink;
                    foreach (Control child in control.Controls) Recolor(child);
                    control.Invalidate();
                }
                Recolor(dialog);
            }
            DesktopStyle.Dress(dialog);                                   // themed title bar
            dialog.Load += (s, e) => Theme();
            DesktopStyle.ThemeChanged += Theme;
            dialog.Disposed += (s, e) => DesktopStyle.ThemeChanged -= Theme;
            return dialog;
        }

        static FlowLayoutPanel Content(Form dialog, Func<int, int> scale)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(scale(20)) };
            dialog.Controls.Add(panel);
            return panel;
        }

        static FlowLayoutPanel Buttons(FlowLayoutPanel content, Func<int, int> scale)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, scale(5), 0, scale(5)) };
            content.Controls.Add(row);
            return row;
        }

        static DesktopButton Button(FlowLayoutPanel row, Func<int, int> scale, string label, int width,
            DialogResult result = DialogResult.None, bool primary = false)
        {
            var button = new DesktopButton
            {
                Text = label, Size = new Size(scale(width), scale(32)), DialogResult = result,
                Style = primary ? ButtonStyle.Primary : ButtonStyle.Secondary
            };
            row.Controls.Add(button);
            return button;
        }
    }
}
