using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NightShift
{
    public static class ClipDialogs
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

        public sealed record RecutChoice(double ShiftStart, double ShiftEnd, string Layout, string Facecam, string Hook,
            bool Swap = false, double SyncNudge = 0);

        /// A two-POV sync nudge is 0.1 seconds, kept inside ±2.
        public static double SnapNudge(decimal value) => Math.Clamp(Math.Round((double)value, 1), -2, 2);

        /// Trim and re-layout one clip. Returns null when canceled.
        /// layoutPreview: optional still from the run (facecam-preview.jpg) shown when the file is already there.
        /// renderPreview: given a facecam box and the start/end shifts, writes a new still and returns its path.
        public static RecutChoice Recut(IWin32Window owner, Func<int, int> scale, string title, string layout,
            string layoutPreview = null, Func<string, double, double, bool, double, CancellationToken, Task<string>> renderPreview = null,
            string hookText = "", bool twoPov = false)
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
            var swapSides = new CheckBox { Text = "Swap top and bottom", AutoSize = true, AccessibleName = "Swap top and bottom", Visible = twoPov };
            var nudge = new DesktopNumber
            {
                Minimum = -2, Maximum = 2, DecimalPlaces = 1, Increment = 0.1m, Width = scale(90),
                AccessibleName = "Sync nudge (seconds)", TextAlign = HorizontalAlignment.Right, Visible = twoPov
            };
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
            if (twoPov)
            {
                Row("Stack", swapSides);
                Row("Sync nudge", nudge);
            }
            content.Controls.Add(grid);
            foreach (Control field in new Control[] { start, end, facecam, hook, nudge }) DesktopStyle.FollowThemeNatively(field);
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
                    string path = await renderPreview(box, (double)start.Value, (double)end.Value,
                        swapSides.Checked, SnapNudge(nudge.Value), token);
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
            swapSides.CheckedChanged += (s, e) => Schedule();
            nudge.ValueChanged += (s, e) => Schedule();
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
                choice = new RecutChoice((double)start.Value, (double)end.Value, chosen, box, hook.Text.Trim(),
                    swapSides.Checked, SnapNudge(nudge.Value));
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

        /// One caption line. From and To are its first word's start and last word's end in the words file.
        public sealed record CaptionLine(double Start, string Text, string Original, double From = 0, double To = 0);

        public static string CaptionFixPath(string folder, int number) =>
            Path.Combine(folder, "captions-fix-" + number.ToString("00", CultureInfo.InvariantCulture) + ".json");

        /// The words this clip's captions come from: the corrected copy once captions were edited, else Whisper's.
        static (List<WordTime> Words, double Start, double End)? CaptionWords(string folder, int number)
        {
            string moment = Path.Combine(folder, "moments", number.ToString("00", CultureInfo.InvariantCulture) + ".json");
            double start, end;
            List<WordTime> words;
            if (File.Exists(moment))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(moment));
                words = ReadWords(doc.RootElement);
                start = doc.RootElement.GetProperty("start").GetDouble();
                end = doc.RootElement.GetProperty("end").GetDouble();
            }
            else
            {
                string transcript = Path.Combine(folder, "transcript.json");
                if (!File.Exists(transcript)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(transcript));
                words = ReadWords(doc.RootElement);
                (start, end) = ClipWindow(folder, number);
            }
            string fix = CaptionFixPath(folder, number);
            if (File.Exists(fix))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fix));
                words = ReadWords(doc.RootElement);
            }
            return (words, start, end);
        }

        /// The clip's caption lines, in the same groups Clipper burns in. Null when the words file is missing.
        public static List<CaptionLine> LoadCaptionLines(string folder, int number)
        {
            var source = CaptionWords(folder, number);
            if (source == null) return null;
            var (words, start, end) = source.Value;
            var lines = new List<CaptionLine>();
            foreach (var group in CaptionGroups(words.Where(word => word.End > start && word.Start < end).ToList()))
            {
                string text = string.Join(" ", group.Select(word => word.Text));
                lines.Add(new CaptionLine(group[0].Start - start, text, text, group[0].Start, group[^1].End));
            }
            return lines;
        }

        /// Writes captions-fix-NN.json: the clip's whole word list with the edited lines swapped in. Every later
        /// re-cut uses it, so a fix stays when a trim moves the start. The same word count keeps each word's time,
        /// a different count spreads the line's time evenly, and an empty line removes its words.
        /// False when nothing changed. Whisper's own words file is never touched.
        public static bool SaveCaptionFix(string folder, int number, IReadOnlyList<CaptionLine> lines, IReadOnlyList<string> edited)
        {
            var source = CaptionWords(folder, number);
            if (source == null || lines == null || edited == null) return false;
            var words = source.Value.Words;
            bool changed = false;
            for (int i = 0; i < Math.Min(lines.Count, edited.Count); i++)
            {
                var line = lines[i];
                string text = (edited[i] ?? "").Trim();
                if (text == (line.Original ?? "").Trim()) continue;
                var old = words.Where(word => word.Start >= line.From - 0.0005 && word.End <= line.To + 0.0005).ToList();
                if (old.Count == 0) continue;
                string[] tokens = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                var fresh = new List<WordTime>();
                if (tokens.Length == old.Count)
                    for (int t = 0; t < tokens.Length; t++) fresh.Add(old[t] with { Text = tokens[t] });
                else if (tokens.Length > 0)
                {
                    double from = old[0].Start, to = Math.Max(old[^1].End, from + 0.2), step = (to - from) / tokens.Length;
                    for (int t = 0; t < tokens.Length; t++)
                        fresh.Add(new WordTime(Math.Round(from + t * step, 3), Math.Round(from + (t + 1) * step, 3), tokens[t]));
                }
                int at = words.IndexOf(old[0]);
                foreach (var word in old) words.Remove(word);
                words.InsertRange(at, fresh);
                changed = true;
            }
            if (!changed) return false;
            var json = JsonSerializer.Serialize(new
            {
                words = words.Select(word => new { start = word.Start, end = word.End, text = word.Text })
            });
            File.WriteAllText(CaptionFixPath(folder, number), json);
            return true;
        }

        /// The --reedit command that re-renders this clip with the saved caption fixes.
        public static List<string> CaptionEditArguments(string ffmpeg, string folder, int number, string layout, string fixFile)
        {
            var args = new List<string>
            {
                "--ffmpeg", ffmpeg, "--reedit", folder, "--number", number.ToString(CultureInfo.InvariantCulture),
                "--shift-start", "0", "--shift-end", "0", "--layout", string.IsNullOrEmpty(layout) ? "fit" : layout,
                "--caption-fix", fixFile
            };
            if (layout == "split")
            {
                string box = SavedFacecam(folder);
                if (box != null) args.AddRange(new[] { "--facecam", box });
            }
            return args;
        }

        /// The layouts a caption edit re-renders: split and then fit when the clip has both, else the one shown (or the
        /// clip's own layout when the card doesn't say).
        public static List<string> CaptionEditLayouts(LibraryClip clip, ClipVariant shown, string fallback)
        {
            var both = clip.Variants.Select(variant => variant.Layout).Where(layout => layout is "split" or "fit")
                .Distinct().OrderBy(layout => layout == "split" ? 0 : 1).ToList();
            if (both.Count > 1) return both;
            string layout = shown?.Layout is "split" or "fit" or "crop" or "horizontal" ? shown.Layout : fallback;
            return new List<string> { string.IsNullOrEmpty(layout) ? "fit" : layout };
        }

        /// Shown on a clip that still has a translated copy after its captions were edited.
        public static string TranslationStaleNote(string folder, int number)
        {
            if (!File.Exists(CaptionFixPath(folder, number))) return null;
            string clips = Path.Combine(folder, "clips");
            if (!Directory.Exists(clips)) return null;
            string prefix = number.ToString("00", CultureInfo.InvariantCulture) + " - ";
            foreach (string language in Directory.GetDirectories(clips))
            {
                try
                {
                    if (Directory.GetFiles(language, prefix + "*.mp4").Length > 0)
                        return "captions changed: re-make the copy?";
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return null;
        }

        /// Edit one clip's caption lines. Returns the edited texts, or null when canceled.
        public static string[] EditCaptions(IWin32Window owner, Func<int, int> scale, string title, IReadOnlyList<CaptionLine> lines)
        {
            using var dialog = Create("Edit captions");
            var content = Content(dialog, scale);
            content.Controls.Add(new Label
            {
                Text = title, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(scale(440), 0),
                Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold), Margin = new Padding(0, 0, 0, scale(8))
            });
            if (lines == null || lines.Count == 0)
            {
                content.Controls.Add(new Label
                {
                    Text = "This clip has no caption lines to edit.", AutoSize = true, MaximumSize = new Size(scale(440), 0),
                    Margin = new Padding(0, 0, 0, scale(12))
                });
                var close = Buttons(content, scale);
                dialog.AcceptButton = Button(close, scale, "Close", 82, DialogResult.Cancel, true);
                dialog.CancelButton = dialog.AcceptButton;
                dialog.ShowDialog(owner);
                return null;
            }
            content.Controls.Add(new Label
            {
                Text = "Fix the words. Times stay as they were.", AutoSize = true, MaximumSize = new Size(scale(440), 0),
                Tag = "muted", Margin = new Padding(0, 0, 0, scale(8))
            });
            var boxes = new TextBox[lines.Count];
            var scroll = new Panel
            {
                AutoScroll = true, Width = scale(460), Height = scale(Math.Min(320, 8 + lines.Count * 36)),
                Margin = new Padding(0, 0, 0, scale(8))
            };
            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Width = scale(430), Margin = Padding.Empty };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, scale(72)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < lines.Count; i++)
            {
                grid.Controls.Add(new Label
                {
                    Text = CaptionClock(lines[i].Start), AutoSize = true, Tag = "muted", Anchor = AnchorStyles.Left,
                    Margin = new Padding(0, scale(8), scale(8), scale(4)), AccessibleName = "Caption time " + (i + 1)
                }, 0, i);
                boxes[i] = new TextBox
                {
                    Text = lines[i].Text ?? "", Width = scale(340), Anchor = AnchorStyles.Left | AnchorStyles.Right,
                    AccessibleName = "Caption line " + (i + 1), Margin = new Padding(0, scale(4), 0, scale(4))
                };
                grid.Controls.Add(boxes[i], 1, i);
                DesktopStyle.FollowThemeNatively(boxes[i]);
            }
            scroll.Controls.Add(grid);
            content.Controls.Add(scroll);
            var actions = Buttons(content, scale);
            var save = Button(actions, scale, "Save", 82, primary: true);
            dialog.CancelButton = Button(actions, scale, "Cancel", 82, DialogResult.Cancel);
            string[] result = null;
            save.Click += (s, e) =>
            {
                result = boxes.Select(box => box.Text ?? "").ToArray();
                dialog.DialogResult = DialogResult.OK;
            };
            dialog.AcceptButton = save;
            return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
        }

        public sealed record CoverFrame(double At, string ImagePath);
        public sealed record CoverChoice(double At, string Hook);

        public static string CoverPath(string folder, int number) => ClipLibrary.CoverPath(folder, number);

        /// The frames clipper.py --cover-candidates wrote (candidates.json), the cover text, and the frame in use now.
        public static (List<CoverFrame> Frames, string Hook, double At) LoadCoverFrames(string folder)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "candidates.json")));
            var root = doc.RootElement;
            var frames = new List<CoverFrame>();
            if (root.TryGetProperty("frames", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray())
                {
                    string file = item.TryGetProperty("file", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "" : "";
                    if (file.Length == 0 || file != Path.GetFileName(file) || !item.TryGetProperty("at", out var at) ||
                        at.ValueKind != JsonValueKind.Number) continue;      // only files in that folder
                    string path = Path.Combine(folder, file);
                    if (File.Exists(path)) frames.Add(new CoverFrame(at.GetDouble(), path));
                }
            string hook = root.TryGetProperty("hook", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : "";
            double now = root.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetDouble()
                : frames.Count > 0 ? frames[0].At : 0;
            return (frames, hook, now);
        }

        public static List<string> CoverArguments(string ffmpeg, string folder, int number, double at, string hook) => new()
        {
            "--ffmpeg", ffmpeg, "--cover", folder, "--number", number.ToString(CultureInfo.InvariantCulture),
            "--at", at.ToString("0.###", CultureInfo.InvariantCulture), "--hook-text=" + (hook ?? "")
        };

        /// The cover text as clipper.py draws it: one line, at most six words.
        public static string CoverText(string hook) =>
            string.Join(" ", (hook ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Take(6));

        /// Pick the cover frame and its text. The preview draws the text the way the cover will have it.
        public static CoverChoice PickCover(IWin32Window owner, Func<int, int> scale, string title, IReadOnlyList<CoverFrame> frames,
            string hook, double at)
        {
            using var dialog = Create("Cover");
            var content = Content(dialog, scale);
            content.Controls.Add(new Label
            {
                Text = title, AutoSize = true, UseMnemonic = false, MaximumSize = new Size(scale(560), 0),
                Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold), Margin = new Padding(0, 0, 0, scale(8))
            });
            content.Controls.Add(new Label
            {
                Text = "Pick a frame. The text goes big across the top; leave it empty for none.", AutoSize = true,
                MaximumSize = new Size(scale(560), 0), Tag = "muted", Margin = new Padding(0, 0, 0, scale(8))
            });
            var images = new List<Image>();
            foreach (var frame in frames)
            {
                try
                {
                    using var file = Image.FromFile(frame.ImagePath);
                    images.Add(new Bitmap(file));                              // let go of the file straight away
                }
                catch (Exception ex) when (ex is OutOfMemoryException || ex is IOException || ex is ArgumentException) { images.Add(null); }
            }
            dialog.Disposed += (s, e) => { foreach (var image in images) image?.Dispose(); };
            int selected = 0;
            for (int i = 1; i < frames.Count; i++)
                if (Math.Abs(frames[i].At - at) < Math.Abs(frames[selected].At - at)) selected = i;

            var hookBox = new TextBox { Text = CoverText(hook), Width = scale(320), MaxLength = 80, AccessibleName = "Cover text" };
            DesktopStyle.FollowThemeNatively(hookBox);
            var preview = new PictureBox { Size = new Size(scale(216), scale(384)), Margin = new Padding(0, 0, scale(16), 0), AccessibleName = "Cover preview" };
            preview.Paint += (s, e) => DrawCover(e.Graphics, preview.ClientRectangle, selected < images.Count ? images[selected] : null, hookBox.Text);
            hookBox.TextChanged += (s, e) => preview.Invalidate();

            var strip = new FlowLayoutPanel { AutoSize = true, Width = scale(330), MaximumSize = new Size(scale(330), 0), Margin = Padding.Empty };
            var thumbs = new List<PictureBox>();
            for (int i = 0; i < frames.Count; i++)
            {
                int index = i;
                var thumb = new PictureBox
                {
                    Size = new Size(scale(72), scale(128)), Margin = new Padding(0, 0, scale(8), scale(8)), Cursor = Cursors.Hand,
                    AccessibleName = "Frame at " + CaptionClock(frames[i].At), TabStop = true
                };
                thumb.Paint += (s, e) =>
                {
                    DrawCover(e.Graphics, thumb.ClientRectangle, images[index], "");
                    if (index == selected)
                        using (var pen = new Pen(DesktopStyle.Current.PrimaryFill, scale(3)))
                            e.Graphics.DrawRectangle(pen, scale(1), scale(1), thumb.Width - scale(3), thumb.Height - scale(3));
                };
                thumb.Click += (s, e) =>
                {
                    selected = index;
                    foreach (var other in thumbs) other.Invalidate();
                    preview.Invalidate();
                };
                thumbs.Add(thumb);
                strip.Controls.Add(thumb);
            }
            var side = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            side.Controls.Add(strip);
            side.Controls.Add(new Label { Text = "Cover text", AutoSize = true, Margin = new Padding(0, scale(6), 0, scale(4)) });
            side.Controls.Add(hookBox);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, scale(12)) };
            row.Controls.Add(preview);
            row.Controls.Add(side);
            content.Controls.Add(row);

            var actions = Buttons(content, scale);
            var save = Button(actions, scale, "Save cover", 104, primary: true);
            dialog.CancelButton = Button(actions, scale, "Cancel", 82, DialogResult.Cancel);
            CoverChoice result = null;
            save.Click += (s, e) =>
            {
                if (selected >= frames.Count) return;
                result = new CoverChoice(frames[selected].At, CoverText(hookBox.Text));
                dialog.DialogResult = DialogResult.OK;
            };
            dialog.AcceptButton = save;
            return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
        }

        /// A frame letterboxed into `bounds`, with the cover text in Arial Black, white on a black outline, like the cover.
        static void DrawCover(Graphics g, Rectangle bounds, Image frame, string hook)
        {
            g.Clear(Color.Black);
            if (frame == null) return;
            float fit = Math.Min(bounds.Width / (float)frame.Width, bounds.Height / (float)frame.Height);
            var picture = new RectangleF(bounds.X + (bounds.Width - frame.Width * fit) / 2, bounds.Y + (bounds.Height - frame.Height * fit) / 2,
                frame.Width * fit, frame.Height * fit);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(frame, picture);
            string text = CoverText(hook);
            if (text.Length == 0) return;
            float unit = picture.Height / 1920f;                               // the cover is drawn on a 1080x1920 frame
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            using var family = CoverFamily();
            using var format = new StringFormat { Alignment = StringAlignment.Center };
            path.AddString(text, family, (int)FontStyle.Regular, 112 * unit * 0.71f,   // ASS sizes a font by its line height
                new RectangleF(picture.X + 60 * unit, picture.Y + 1920 * 0.07f * unit, picture.Width - 120 * unit, picture.Height), format);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var outline = new Pen(Color.Black, Math.Max(1f, 18 * unit)) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                g.DrawPath(outline, path);
            g.FillPath(Brushes.White, path);
        }

        static FontFamily CoverFamily()
        {
            try { return new FontFamily("Arial Black"); }
            catch (ArgumentException) { return new FontFamily(System.Drawing.Text.GenericFontFamilies.SansSerif); }   // not installed
        }

        static string CaptionClock(double seconds)
        {
            if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
            int tenths = (int)Math.Round(seconds * 10, MidpointRounding.AwayFromZero);
            int minutes = tenths / 600;
            tenths %= 600;
            return minutes.ToString(CultureInfo.InvariantCulture) + ":" + (tenths / 10).ToString("00", CultureInfo.InvariantCulture) + "." + (tenths % 10);
        }

        sealed record WordTime(double Start, double End, string Text);

        static List<WordTime> ReadWords(JsonElement root)
        {
            var words = new List<WordTime>();
            if (!root.TryGetProperty("words", out var list) || list.ValueKind != JsonValueKind.Array) return words;
            foreach (var word in list.EnumerateArray())
            {
                if (!word.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) continue;
                if (!word.TryGetProperty("start", out var start) || !word.TryGetProperty("end", out var end)) continue;
                string value = text.GetString() ?? "";
                if (value.Length == 0) continue;
                words.Add(new WordTime(start.GetDouble(), end.GetDouble(), value));
            }
            return words;
        }

        static (double Start, double End) ClipWindow(string folder, int number)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "clips.json")));
            var clip = doc.RootElement[number - 1];
            return (clip.GetProperty("start").GetDouble(), clip.GetProperty("end").GetDouble());
        }

        /// The same line breaks write_ass uses: four words, a 0.55s gap, or a line longer than about 30 characters.
        static List<List<WordTime>> CaptionGroups(List<WordTime> words)
        {
            var groups = new List<List<WordTime>>();
            var group = new List<WordTime>();
            foreach (var word in words)
            {
                int width = 0;
                foreach (var item in group) width += item.Text.Length + 1;
                if (group.Count > 0 && (group.Count >= 4 || word.Start - group[^1].End > 0.55 ||
                    (group.Count >= 2 && width + word.Text.Length > 30)))
                {
                    groups.Add(group);
                    group = new List<WordTime>();
                }
                group.Add(word);
            }
            if (group.Count > 0) groups.Add(group);
            return groups;
        }

        static string SavedFacecam(string folder)
        {
            string path = Path.Combine(folder, "facecam.json");
            if (!File.Exists(path)) return null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("box", out var box) || box.ValueKind != JsonValueKind.Array) return null;
                return string.Join(",", box.EnumerateArray().Select(item => item.GetDouble().ToString(CultureInfo.InvariantCulture)));
            }
            catch (Exception ex) when (ex is IOException || ex is JsonException || ex is FormatException) { return null; }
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
                    control.ForeColor = Equals(control.Tag, "error") ? p.StatusFailed
                        : Equals(control.Tag, "muted") ? p.Muted : p.Ink;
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
