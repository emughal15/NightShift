// UpNextPage.cs - NightShift Pro: clips waiting to post, held clips, and what went out this week.
// It never posts. Post first, Try again and Remove only edit local files.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NightShift
{
    sealed class UpNextPage : UserControl
    {
        readonly Func<int, int> S;
        readonly Panel viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        readonly FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        readonly FlowLayoutPanel body = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        readonly Label offer = new Label { Dock = DockStyle.Fill, Visible = false };
        readonly Font headingFont = new Font("Segoe UI Semibold", 12f);
        readonly Font titleFont = new Font("Segoe UI Semibold", 10f);
        readonly List<FlowLayoutPanel> wraps = new();
        CancellationTokenSource frames = new();
        string folder = "";
        string ffmpeg = "";

        public UpNextPage(Func<int, int> scale)
        {
            S = scale;
            AccessibleName = "Up next";
            Padding = new Padding(S(30), 0, S(30), S(12));
            toolbar.Padding = new Padding(0, 0, 0, S(10));
            var refresh = new DesktopButton { Text = "Refresh", Style = ButtonStyle.Secondary, Size = new Size(S(82), S(32)) };
            refresh.Click += (s, e) => Reload(folder);
            toolbar.Controls.Add(refresh);
            var note = new Label
            {
                Text = "Nothing on this page posts. The posters still run on their own.",
                AutoSize = true, Tag = "muted", Margin = new Padding(S(8), S(8), 0, 0)
            };
            toolbar.Controls.Add(note);
            offer.Text = Edition.ReelsPitch;
            offer.Font = new Font("Segoe UI", 11f);
            offer.Padding = new Padding(S(4), S(8), S(4), S(8));
            viewport.Controls.Add(body);
            Controls.Add(viewport);
            Controls.Add(toolbar);
            Controls.Add(offer);
            viewport.ClientSizeChanged += (s, e) => ResizeBody();
            DesktopStyle.FollowThemeNatively(viewport);
            DesktopStyle.ThemeChanged += ApplyTheme;
            ApplyTheme();
        }

        /// MainForm.ShowUpNext is the only caller. The free edition shows the Pro offer instead of the queue.
        public void Activate(IWin32Window owner, string configFolder, string ffmpegPath)
        {
            folder = configFolder ?? "";
            ffmpeg = ffmpegPath ?? "";
            if (!Edition.IsPro)
            {
                toolbar.Visible = false;
                viewport.Visible = false;
                offer.Visible = true;
                Edition.ShowProOffer(owner, "Up next", Edition.ReelsPitch);
                return;
            }
            offer.Visible = false;
            toolbar.Visible = true;
            viewport.Visible = true;
            Reload(folder);
        }

        public void Reload(string configFolder)
        {
            if (!Edition.IsPro) return;
            folder = configFolder ?? "";
            frames.Cancel();
            frames.Dispose();
            frames = new CancellationTokenSource();
            ClearBody();
            PostQueue queue;
            try { queue = PostSchedule.Load(folder, DateTimeOffset.Now); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                body.Controls.Add(Line("The posting folders could not be read. " + ex.Message, "muted"));
                return;
            }
            foreach (var platform in queue.Platforms)
            {
                body.Controls.Add(Heading(platform.Name));
                if (!string.IsNullOrEmpty(platform.Problem))
                    body.Controls.Add(Line(platform.Problem, "muted"));
                if (platform.Waiting.Count == 0 && platform.Held.Count == 0)
                    body.Controls.Add(Line("Nothing waiting.", "muted"));
                if (platform.Waiting.Count > 0)
                    body.Controls.Add(Cards(platform.Waiting, held: false));
                if (platform.Held.Count > 0)
                {
                    body.Controls.Add(Line("Held", "live"));
                    body.Controls.Add(Cards(platform.Held, held: true));
                }
            }
            body.Controls.Add(Heading("Posted in the last 7 days"));
            if (queue.Recent.Count == 0)
                body.Controls.Add(Line("Nothing posted in the last 7 days.", "muted"));
            foreach (var posted in queue.Recent)
                body.Controls.Add(Line(posted.Title + "  ·  " + posted.Platform + "  ·  " + posted.When, "muted"));
            ResizeBody();
            ApplyTheme();
        }

        FlowLayoutPanel Cards(List<QueuedClip> clips, bool held)
        {
            var wrap = new FlowLayoutPanel
            {
                AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, S(8)), Tag = "wrap"
            };
            wraps.Add(wrap);
            var token = frames.Token;
            foreach (var clip in clips) wrap.Controls.Add(Card(clip, held, token));
            return wrap;
        }

        Control Card(QueuedClip clip, bool held, CancellationToken token)
        {
            var card = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = new Padding(0, 0, S(12), S(12)), Padding = new Padding(S(12)), Tag = "card"
            };
            card.Paint += (s, e) => DesktopStyle.PaintCard(e.Graphics, new RectangleF(0.5f, 0.5f, card.Width - 2, card.Height - 2), S(14));
            int width = S(210);
            var thumbnail = new PictureBox
            {
                Size = new Size(width, width * 16 / 9), SizeMode = PictureBoxSizeMode.Zoom, Visible = false,
                Margin = new Padding(0, 0, 0, S(7)), AccessibleName = "Thumbnail for " + clip.Title
            };
            card.Controls.Add(thumbnail);
            ShowThumbnail(thumbnail, clip, token);
            var title = new Label
            {
                Text = clip.Title, Font = titleFont, AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
                Size = new Size(width, titleFont.Height * 2 + S(2)), Margin = new Padding(0, 0, 0, S(3))
            };
            card.Controls.Add(title);
            string score = clip.Scored ? "Score " + clip.Score.ToString("0.##") : "Unscored";
            card.Controls.Add(Line((held ? "Held" : clip.When) + "  ·  " + score, "muted"));
            var reason = new Label
            {
                Text = held ? clip.Reason ?? "" : "", AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
                Size = new Size(width, Font.Height * 2 + S(2)), Margin = new Padding(0, 0, 0, S(3)), Tag = held ? "live" : "muted"
            };
            card.Controls.Add(reason);
            if (held && !string.IsNullOrEmpty(clip.HandCheck))
            {
                var note = new Label
                {
                    Text = clip.HandCheck, AutoSize = true, MaximumSize = new Size(width, 0), UseMnemonic = false,
                    Margin = new Padding(0, 0, 0, S(3)), Tag = "live"
                };
                card.Controls.Add(note);
            }
            var tips = new ToolTip();
            tips.SetToolTip(title, clip.Title);
            if (!string.IsNullOrWhiteSpace(clip.Reason)) tips.SetToolTip(reason, clip.Reason);
            card.Disposed += (s, e) => tips.Dispose();

            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, S(4), 0, 0), MaximumSize = new Size(width, 0) };
            if (!held) Button(actions, "Post first", 88, () => PostSchedule.PostFirst(clip.StageFolder, clip.FileName));
            else if (clip.CanTryAgain) Button(actions, "Try again", 88, () => PostSchedule.TryAgain(clip.StageFolder, clip.FileName));
            Button(actions, "Remove", 72, () => PostSchedule.ReturnToUpload(folder, clip.StageFolder, clip.FileName));
            Button(actions, "Open folder", 104, () => OpenFolder(clip.VideoPath));
            card.Controls.Add(actions);
            return card;
        }

        void Button(FlowLayoutPanel row, string text, int width, Action action)
        {
            var button = new DesktopButton
            {
                Text = text, AccessibleName = text, Style = ButtonStyle.Secondary,
                Size = new Size(S(width), S(32)), Margin = new Padding(0, 0, S(5), S(4))
            };
            button.Click += (s, e) =>
            {
                try { action(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    DesktopMessage.Show(FindForm(), ex.Message, "NightShift");
                }
                Reload(folder);
            };
            row.Controls.Add(button);
        }

        static void OpenFolder(string path)
        {
            if (!File.Exists(path)) throw new IOException("That clip is no longer in the folder.");
            using var process = Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        void ShowThumbnail(PictureBox box, QueuedClip clip, CancellationToken token)
        {
            if (!string.IsNullOrEmpty(clip.ThumbnailPath))
            {
                var ready = ReadImage(clip.ThumbnailPath);
                if (ready != null)
                {
                    box.Image = ready;
                    box.Visible = true;
                    box.Disposed += (s, e) => ready.Dispose();
                    return;
                }
            }
            if (string.IsNullOrEmpty(ffmpeg) || string.IsNullOrEmpty(clip.VideoPath)) return;
            string cache = Path.Combine(clip.StageFolder, "thumbs", Path.GetFileNameWithoutExtension(clip.FileName) + ".jpg");
            Task.Run(() => GrabFrame(ffmpeg, clip.VideoPath, cache, token), token).ContinueWith(task =>
            {
                Image image = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                if (token.IsCancellationRequested || box.IsDisposed || !IsHandleCreated)
                {
                    image?.Dispose();
                    return;
                }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        if (box.IsDisposed || token.IsCancellationRequested || image == null)
                        {
                            image?.Dispose();
                            box.Visible = false;
                            return;
                        }
                        box.Image = image;
                        box.Visible = true;
                        box.Disposed += (s, e) => image.Dispose();
                    }));
                }
                catch (InvalidOperationException) { image?.Dispose(); }
            }, TaskScheduler.Default);
        }

        static readonly SemaphoreSlim grabs = new SemaphoreSlim(2);

        static Image GrabFrame(string ffmpeg, string video, string cache, CancellationToken token)
        {
            string temp = null;
            bool slot = false;
            try
            {
                token.ThrowIfCancellationRequested();
                // A saved still that is newer than the clip is reused: no FFmpeg run on every visit.
                if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) >= File.GetLastWriteTimeUtc(video))
                {
                    var saved = ReadImage(cache);
                    if (saved != null) return saved;
                }
                grabs.Wait(token);                                       // at most two FFmpeg runs at a time
                slot = true;
                Directory.CreateDirectory(Path.GetDirectoryName(cache));
                temp = Path.Combine(Path.GetDirectoryName(cache), Guid.NewGuid().ToString("N") + ".jpg");
                var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", "1",
                    "-i", video, "-frames:v", "1", "-vf", "scale=360:-2", "-threads", "1", temp })
                    start.ArgumentList.Add(arg);
                using var process = Process.Start(start);
                if (process == null) return null;
                if (!process.WaitForExit(15000))
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    return null;
                }
                if (token.IsCancellationRequested || process.ExitCode != 0 || !File.Exists(temp)) return null;
                File.Move(temp, cache, true);
                temp = null;
                return ReadImage(cache);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Win32Exception || ex is OperationCanceledException)
            {
                return null;
            }
            finally
            {
                if (slot) grabs.Release();
                if (temp != null) try { File.Delete(temp); } catch (IOException) { }
            }
        }

        static Image ReadImage(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var image = Image.FromStream(stream);
                return new Bitmap(image);
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is OutOfMemoryException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        Label Heading(string text) => new Label
        {
            Text = text, Font = headingFont, AutoSize = true, UseMnemonic = false,
            Margin = new Padding(0, S(8), 0, S(6))
        };

        Label Line(string text, string tone) => new Label
        {
            Text = text, AutoSize = true, UseMnemonic = false, Tag = tone, Margin = new Padding(0, 0, 0, S(4))
        };

        void ClearBody()
        {
            wraps.Clear();
            while (body.Controls.Count > 0) body.Controls[0].Dispose();
        }

        void ResizeBody()
        {
            int width = Math.Max(1, viewport.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            body.MaximumSize = new Size(width, 0);
            body.Width = width;
            foreach (var wrap in wraps)
            {
                wrap.MaximumSize = new Size(width, 0);
                wrap.Width = width;
            }
        }

        void ApplyTheme()
        {
            var p = DesktopStyle.Current;
            void Recolor(Control control, Color background)
            {
                bool card = Equals(control.Tag, "card");
                control.BackColor = control is PictureBox ? p.Line : background;
                if (card)
                {
                    control.ForeColor = p.Ink;
                    foreach (Control child in control.Controls) Recolor(child, p.Card);
                    control.Invalidate();
                    return;
                }
                control.ForeColor = control.Tag switch
                {
                    "muted" => p.Muted,
                    "live" => p.StatusFailed,
                    _ => p.Ink
                };
                foreach (Control child in control.Controls) Recolor(child, control.BackColor);
            }
            Recolor(this, p.Surface);
            offer.ForeColor = p.Ink;
            offer.BackColor = p.Surface;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DesktopStyle.ThemeChanged -= ApplyTheme;
                frames.Cancel();
                ClearBody();
                headingFont.Dispose();
                titleFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
