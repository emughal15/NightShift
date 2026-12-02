// TonightPage.cs - the "Tonight" dashboard: what's rendering, GPU load, clips this week, what's next.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NightShift
{
    /// One row in the "Up next" card.
    sealed record TonightRow(int Number, string Name, string Status, string Detail);

    /// Everything the dashboard shows, gathered by MainForm once a second.
    sealed class TonightSnapshot
    {
        public string State = "Idle";              // "Queue running", "Paused", ...
        public bool Running;                       // a job is running right now
        public string JobName = "";                // the running job, or the next one
        public string JobDetail = "";              // "prompt 17 of 20 · started 6:19 PM"
        public string Finish = "";                 // "~8:09 PM"
        public int JobNumber, JobCount;            // "Job 31 of 36"
        public int Elapsed;                        // seconds
        public double Progress = -1;               // 0-1, or -1 when unknown
        public GpuSample Gpu;
        public List<TonightRow> Rows = new();
    }

    sealed class TonightPage : UserControl
    {
        readonly Func<int, int> S;
        TonightSnapshot snap = new();
        readonly List<(DateTime at, float percent)> gpuHistory = new();
        int[] clipsPerDay = new int[7];            // oldest first, today last
        int clipsThisWeek, clipsToday, runsThisWeek, staged;
        double? bestScore, averageScore;
        List<(Image image, double? score)> latest = new();
        bool clipsLoaded, loadingClips;
        DateTime lastClipLoad = DateTime.MinValue;
        Rectangle queueLink, clipsLink, clipsArea;

        // Update banner
        UpdateCheckResult updateResult;
        bool showUpdateBanner = true;              // "Later" hides it for this version
        Rectangle updateBannerRect;
        Rectangle updateNowBtn, updateLaterBtn;
        Rectangle trialPill;

        public event Action OpenQueue, OpenClips, OpenProSettings;
        public event Action<UpdateAsset> UpdateNowRequested;

        readonly Font small = new Font("Segoe UI Semibold", 8.25f);
        readonly Font body = new Font("Segoe UI", 10f);
        readonly Font bodyBold = new Font("Segoe UI Semibold", 10f);
        readonly Font big = new Font("Segoe UI Semibold", 20f);
        readonly Font huge = new Font("Segoe UI Semibold", 26f);

        public TonightPage(Func<int, int> scale)
        {
            S = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DesktopStyle.ThemeChanged += Repaint;
            MouseMove += (s, e) => Cursor = queueLink.Contains(e.Location) || clipsLink.Contains(e.Location) || clipsArea.Contains(e.Location) || updateNowBtn.Contains(e.Location) || updateLaterBtn.Contains(e.Location) || trialPill.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
            MouseClick += (s, e) =>
            {
                if (trialPill.Contains(e.Location)) OpenProSettings?.Invoke();
                else if (queueLink.Contains(e.Location)) OpenQueue?.Invoke();
                else if (clipsLink.Contains(e.Location) || clipsArea.Contains(e.Location)) OpenClips?.Invoke();
                else if (updateNowBtn.Contains(e.Location)) UpdateNowRequested?.Invoke(updateResult?.Manifest?.ForCurrentEdition());
                else if (updateLaterBtn.Contains(e.Location)) { showUpdateBanner = false; Invalidate(); };
            };
            AccessibleName = "Tonight dashboard";
        }

        /// Called when an update check finds a new version.
        public void ShowUpdateBanner(UpdateCheckResult result)
        {
            updateResult = result;
            showUpdateBanner = result.UpdateAvailable && result.Manifest != null;
            Invalidate();
        }

        /// Hides the update banner (called when user clicks "Later").
        public void HideUpdateBanner()
        {
            showUpdateBanner = false;
            Invalidate();
        }

        void Repaint() { if (IsHandleCreated) BeginInvoke(new Action(Invalidate)); }

        /// New numbers from MainForm (once a second). Also records the GPU load for the chart.
        public void ShowSnapshot(TonightSnapshot s)
        {
            snap = s;
            if (s.Gpu?.Percent is double percent)
            {
                var now = DateTime.Now;
                if (gpuHistory.Count == 0 || (now - gpuHistory[^1].at).TotalSeconds >= 4) gpuHistory.Add((now, (float)percent));
                gpuHistory.RemoveAll(h => (now - h.at).TotalMinutes > 60);   // the chart shows the last hour
            }
            if (Visible) Invalidate();
            AccessibleDescription = s.State + ". " + s.JobName + " " + s.Finish;
        }

        /// Counts this week's clips and loads the newest thumbnails (from Clipper's cache only), at most once a minute.
        public async void LoadClips(string clipsFolder, string uploadFolder, bool force = false)
        {
            if (loadingClips || (!force && (DateTime.Now - lastClipLoad).TotalSeconds < 60)) return;
            loadingClips = true;
            lastClipLoad = DateTime.Now;
            try
            {
                var result = await Task.Run(() => ReadClips(clipsFolder, uploadFolder));
                foreach (var old in latest) old.image?.Dispose();
                (clipsPerDay, clipsThisWeek, clipsToday, runsThisWeek, staged, bestScore, averageScore, latest) = result;
                clipsLoaded = true;
                Invalidate();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            finally { loadingClips = false; }
        }

        static (int[], int, int, int, int, double?, double?, List<(Image, double?)>) ReadClips(string clipsFolder, string uploadFolder)
        {
            var today = DateTime.Today;
            var perDay = new int[7];
            var runs = ClipLibrary.Load(clipsFolder);
            var week = runs.Where(r => r.Date.Date > today.AddDays(-7)).ToList();
            foreach (var run in week) perDay[6 - (int)(today - run.Date.Date).TotalDays] += run.Clips.Count;
            var scores = week.SelectMany(r => r.Clips).Where(c => c.Score.HasValue).Select(c => c.Score.Value).ToList();
            int staged = 0;
            try { if (Directory.Exists(uploadFolder)) staged = Directory.GetFiles(uploadFolder, "*.mp4").Length; } catch (IOException) { }
            var latest = new List<(Image, double?)>();
            foreach (var run in runs)
            {
                foreach (var clip in run.Clips.OrderByDescending(c => c.Score ?? 0))
                {
                    string thumb = ClipLibrary.ThumbnailPath(run.Folder, clip.Number, clip.Variants[0]);
                    if (!File.Exists(thumb)) continue;                       // never runs ffmpeg here: the Clips page makes thumbnails
                    try { using var img = Image.FromFile(thumb); latest.Add((new Bitmap(img), clip.Score)); }
                    catch (Exception ex) when (ex is ArgumentException || ex is OutOfMemoryException || ex is IOException) { }
                    if (latest.Count == 3) break;
                }
                if (latest.Count == 3) break;
            }
            return (perDay, perDay.Sum(), perDay[6], week.Count, staged,
                scores.Count > 0 ? scores.Max() : null, scores.Count > 0 ? scores.Average() : null, latest);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = DesktopStyle.Current;
            var g = e.Graphics;
            g.Clear(p.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Draw update banner at the top if there's an update available
            int bannerHeight = 0;
            if (showUpdateBanner && updateResult?.Manifest != null)
            {
                bannerHeight = PaintUpdateBanner(g, p);
            }

            int pad = S(30), gap = S(18);
            var area = new Rectangle(pad - S(10), bannerHeight + S(10), Width - 2 * pad + S(20), Height - bannerHeight - S(24));   // glow needs a little room
            int leftW = (int)((area.Width - gap) * 0.6);
            int topH = (int)((area.Height - gap) * 0.56);
            var a = new Rectangle(area.X, area.Y, leftW, topH);
            var b = new Rectangle(a.Right + gap, area.Y, area.Width - leftW - gap, topH);
            var c = new Rectangle(area.X, a.Bottom + gap, leftW, area.Height - topH - gap);
            var d = new Rectangle(b.X, c.Y, b.Width, c.Height);

            PaintNow(g, a, p);
            PaintClipsWeek(g, Rectangle.Inflate(b, -S(10), -S(10)), p);
            PaintTrialPill(g, p, Rectangle.Inflate(b, -S(10), -S(10)));   // after the card, so the card can't cover it
            PaintUpNext(g, Rectangle.Inflate(c, -S(10), -S(10)), p);
            PaintLatest(g, Rectangle.Inflate(d, -S(10), -S(10)), p);
        }

        void PaintTrialPill(Graphics g, DesktopStyle.Palette p, Rectangle card)   // top right of the "Clips made this week" card, where the Idle chip sits on its left neighbour
        {
            trialPill = Rectangle.Empty;
#if PRO && !PRO_OWNER
            string text = TrialNotice.Live();
            if (string.IsNullOrEmpty(text)) return;
            var size = TextRenderer.MeasureText(text, small);
            var inner = Rectangle.Inflate(card, -S(20), -S(16));
            int w = size.Width + S(22), h = S(24);
            trialPill = new Rectangle(inner.Right - w, inner.Y - S(3), w, h);
            using (var path = DesktopStyle.Rounded(trialPill, h / 2f))
            {
                using var fill = new SolidBrush(p.AccentTint);
                g.FillPath(fill, path);
                using var pen = new Pen(p.Accent);
                g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, text, small, trialPill, p.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
#endif
        }

        int PaintUpdateBanner(Graphics g, DesktopStyle.Palette p)
        {
            int h = S(56);
            updateBannerRect = new Rectangle(0, 0, Width, h);

            // Background with accent color
            using (var path = DesktopStyle.Rounded(updateBannerRect, 0))
            using (var brush = new SolidBrush(Color.FromArgb(230, p.Accent)))
                g.FillPath(brush, path);

            // Thin bottom border
            using (var pen = new Pen(Color.FromArgb(180, p.AccentLight)))
                g.DrawLine(pen, 0, h, Width, h);

            // Icon and text
            int iconSize = S(24);
            int iconX = S(20);
            int iconY = (h - iconSize) / 2;
            var iconRect = new Rectangle(iconX, iconY, iconSize, iconSize);
            using (var path = DesktopStyle.Rounded(iconRect, S(6)))
            using (var brush = new SolidBrush(Color.FromArgb(180, 255, 255, 255)))
                g.FillPath(brush, path);
            // Draw download arrow
            using (var pen = new Pen(Color.FromArgb(30, 30, 40), S(3)) { LineJoin = LineJoin.Round })
            {
                var pts = new[]
                {
                    new PointF(iconRect.X + iconSize * 0.5f, iconRect.Y + iconSize * 0.25f),
                    new PointF(iconRect.X + iconSize * 0.5f, iconRect.Y + iconSize * 0.65f),
                    new PointF(iconRect.X + iconSize * 0.25f, iconRect.Y + iconSize * 0.45f),
                    new PointF(iconRect.X + iconSize * 0.5f, iconRect.Y + iconSize * 0.65f),
                    new PointF(iconRect.X + iconSize * 0.75f, iconRect.Y + iconSize * 0.45f)
                };
                g.DrawLines(pen, pts);
            }

            // Text
            var text = "NightShift " + updateResult.Manifest.Version + " is ready";
            var notes = updateResult.Manifest.Notes;
            if (!string.IsNullOrWhiteSpace(notes) && notes.Length > 100) notes = notes.Substring(0, 97) + "...";
            int textX = iconX + iconSize + S(14);
            int textY = iconY - S(2);
            Draw(g, text, bodyBold, Color.FromArgb(30, 30, 40), new Rectangle(textX, textY, Width - textX - S(160), S(28)));
            if (!string.IsNullOrWhiteSpace(notes))
                Draw(g, "  ·  " + notes, body, Color.FromArgb(60, 60, 80), new Rectangle(textX, textY + S(24), Width - textX - S(160), S(20)));

            // Buttons
            int btnW = S(90), btnH = S(30), btnGap = S(8);
            int btnY = (h - btnH) / 2;
            int btnX = Width - S(20) - btnW;
            updateLaterBtn = new Rectangle(btnX, btnY, btnW, btnH);
            btnX -= btnW + btnGap;
            updateNowBtn = new Rectangle(btnX, btnY, btnW, btnH);

            // "Update now" button (primary)
            using (var path = DesktopStyle.Rounded(updateNowBtn, S(8)))
            using (var brush = new SolidBrush(Color.FromArgb(255, 30, 30, 40)))
                g.FillPath(brush, path);
            Draw(g, "Update now", bodyBold, Color.White, updateNowBtn, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            // "Later" button (outline)
            using (var path = DesktopStyle.Rounded(updateLaterBtn, S(8)))
            using (var pen = new Pen(Color.FromArgb(180, 255, 255, 255), S(2)))
                g.DrawPath(pen, path);
            Draw(g, "Later", bodyBold, Color.White, updateLaterBtn, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            return h;
        }

        void Draw(Graphics g, string text, Font font, Color color, Rectangle r, TextFormatFlags extra = 0) =>
            TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | extra);

        Rectangle CardHeader(Graphics g, Rectangle card, string title, DesktopStyle.Palette p, string right = null, bool link = false)
        {
            var inner = Rectangle.Inflate(card, -S(20), -S(16));
            Draw(g, Spaced(title), small, p.Muted, new Rectangle(inner.X, inner.Y, inner.Width, S(20)));
            Rectangle rightBox = Rectangle.Empty;
            if (right != null)
            {
                var size = TextRenderer.MeasureText(right, link ? bodyBold : small);
                rightBox = new Rectangle(inner.Right - size.Width - (link ? 0 : S(14)), inner.Y - S(3), size.Width + (link ? 0 : S(14)), S(24));
                if (!link)
                {
                    using var path = DesktopStyle.Rounded(rightBox, S(12));
                    using var pen = new Pen(p.CardLine);
                    g.DrawPath(pen, path);
                }
                Draw(g, right, link ? bodyBold : small, link ? p.PrimaryFill : p.Muted, rightBox, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            if (link) return rightBox;
            return Rectangle.Empty;
        }

        static string Spaced(string s) => string.Join(" ", s.ToUpperInvariant().ToCharArray());   // a little letter-spacing

        void PaintNow(Graphics g, Rectangle outer, DesktopStyle.Palette p)
        {
            var card = Rectangle.Inflate(outer, -S(10), -S(10));
            DesktopStyle.PaintCard(g, card, S(16), glow: snap.Running);
            string chip = snap.JobCount > 0 && snap.JobNumber > 0 ? "Job " + snap.JobNumber + " of " + snap.JobCount : snap.State;
            CardHeader(g, card, snap.Running ? "Now rendering" : snap.State, p, chip);
            var inner = Rectangle.Inflate(card, -S(20), -S(16));
            int y = inner.Y + S(30);

            int finishW = string.IsNullOrEmpty(snap.Finish) ? 0 : TextRenderer.MeasureText(snap.Finish, big).Width + S(4);
            Draw(g, snap.JobName == "" ? "Nothing to run" : snap.JobName, big, p.Ink, new Rectangle(inner.X - S(4), y, inner.Width - finishW - S(12), S(40)));
            if (finishW > 0)
            {
                Draw(g, snap.Finish, big, p.Ink, new Rectangle(inner.Right - finishW, y, finishW, S(40)), TextFormatFlags.Right);
                Draw(g, "estimated finish", body, p.Muted, new Rectangle(inner.Right - S(160), y + S(40), S(160), S(20)), TextFormatFlags.Right);
            }
            Draw(g, snap.JobDetail, body, p.Muted, new Rectangle(inner.X, y + S(40), inner.Width - S(170), S(20)));

            int statsH = S(22), barH = S(14);
            var chart = new Rectangle(inner.X, y + S(72), inner.Width, inner.Bottom - (y + S(72)) - statsH - barH - S(14));
            PaintGpuChart(g, chart, p);

            var gpu = snap.Gpu;
            string load = gpu?.Percent is double pc ? pc.ToString("0") + "%" : "n/a";
            string mem = gpu != null && gpu.TotalBytes > 0 ? (gpu.UsedBytes / 1e9).ToString("0.0") + " / " + (gpu.TotalBytes / 1e9).ToString("0.0") + " GB" : "n/a";
            string temp = gpu?.TempC is double t ? t.ToString("0") + " °C" : "n/a";
            int x = inner.X, sy = chart.Bottom + S(8);
            foreach (var (label, value) in new[] { ("GPU load", load), ("Memory", mem), ("Temperature", temp), ("Elapsed", snap.Elapsed > 0 ? Clock(snap.Elapsed) : "-") })
            {
                int lw = TextRenderer.MeasureText(label, body).Width, vw = TextRenderer.MeasureText(value, bodyBold).Width;
                if (x + lw + vw > inner.Right) break;
                Draw(g, label, body, p.Muted, new Rectangle(x, sy, lw, statsH));
                Draw(g, value, bodyBold, p.Ink, new Rectangle(x + lw - S(4), sy, vw, statsH));
                x += lw + vw + S(22);
            }

            var track = new RectangleF(inner.X, inner.Bottom - S(6), inner.Width, S(6));
            using (var tp = DesktopStyle.Rounded(track, track.Height / 2))
            using (var tb = new SolidBrush(p.Line)) g.FillPath(tb, tp);
            if (snap.Progress > 0)
            {
                var fill = new RectangleF(track.X, track.Y, (float)(track.Width * Math.Min(1, snap.Progress)), track.Height);
                for (int i = 3; i >= 1; i--)
                {
                    var halo = RectangleF.Inflate(fill, i * 1.5f, i * 1.2f);
                    using var hp = DesktopStyle.Rounded(halo, halo.Height / 2);
                    using var hb = new SolidBrush(Color.FromArgb(18, p.Accent));
                    g.FillPath(hb, hp);
                }
                using var fp = DesktopStyle.Rounded(fill, Math.Min(fill.Height, fill.Width) / 2);
                using var fb = DesktopStyle.AccentBrush(track, vertical: false);
                g.FillPath(fb, fp);
            }
        }

        void PaintGpuChart(Graphics g, Rectangle r, DesktopStyle.Palette p)
        {
            if (r.Height < S(40)) return;
            var plot = new Rectangle(r.X, r.Y + S(4), r.Width, r.Height - S(24));
            using (var grid = new Pen(Color.FromArgb(DesktopStyle.CurrentMode == ThemeMode.Dark ? 70 : 255, p.CardLine)))
                for (int i = 0; i <= 2; i++) g.DrawLine(grid, plot.X, plot.Y + plot.Height * i / 2, plot.Right, plot.Y + plot.Height * i / 2);
            if (gpuHistory.Count < 2)
            {
                Draw(g, "GPU load appears here while NightShift is open.", body, p.Muted, plot, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            var start = gpuHistory[0].at;
            double span = Math.Max(60, (gpuHistory[^1].at - start).TotalSeconds);
            var pts = gpuHistory.Select(h => new PointF(plot.X + (float)((h.at - start).TotalSeconds / span) * plot.Width,
                plot.Bottom - h.percent / 100f * plot.Height)).ToArray();
            using (var area = new GraphicsPath())
            {
                area.AddLines(pts);
                area.AddLine(pts[^1], new PointF(pts[^1].X, plot.Bottom));
                area.AddLine(new PointF(pts[^1].X, plot.Bottom), new PointF(pts[0].X, plot.Bottom));
                area.CloseFigure();
                using var fill = new LinearGradientBrush(new RectangleF(plot.X, plot.Y - 1, plot.Width, plot.Height + 2),
                    Color.FromArgb(110, p.Accent), Color.FromArgb(0, p.Accent), LinearGradientMode.Vertical);
                g.FillPath(fill, area);
            }
            using (var line = new Pen(p.AccentLight, S(2)) { LineJoin = LineJoin.Round })
                g.DrawLines(line, pts);
            using (var dot = new SolidBrush(p.AccentLight))
                g.FillEllipse(dot, pts[^1].X - S(4), pts[^1].Y - S(4), S(8), S(8));
            var labels = new[] { (0.0, start.ToString("h:mm")), (0.5, start.AddSeconds(span / 2).ToString("h:mm")), (1.0, "now") };
            foreach (var (at, label) in labels)
            {
                int w = S(60), lx = plot.X + (int)(plot.Width * at) - (at == 0 ? 0 : at == 1 ? w : w / 2);
                Draw(g, label, small, p.Muted, new Rectangle(lx, plot.Bottom + S(4), w, S(18)),
                    at == 0 ? 0 : at == 1 ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter);
            }
            Draw(g, "GPU load, last " + Math.Max(1, (int)Math.Round(span / 60)) + " min", small, p.Muted, new Rectangle(plot.Right - S(220), plot.Y - S(2), S(220), S(18)), TextFormatFlags.Right);
        }

        void PaintClipsWeek(Graphics g, Rectangle card, DesktopStyle.Palette p)
        {
            DesktopStyle.PaintCard(g, card, S(16));
            CardHeader(g, card, "Clips made this week", p);
            var inner = Rectangle.Inflate(card, -S(20), -S(16));
            int y = inner.Y + S(28);
            string count = clipsLoaded ? clipsThisWeek.ToString() : "...";
            int cw = TextRenderer.MeasureText(count, huge).Width;
            Draw(g, count, huge, p.Ink, new Rectangle(inner.X - S(6), y, cw, S(50)));
            if (clipsToday > 0) Draw(g, "+" + clipsToday + " today", bodyBold, p.StatusDone, new Rectangle(inner.X + cw - S(6), y + S(20), S(120), S(24)));
            Draw(g, runsThisWeek + (runsThisWeek == 1 ? " clip run" : " clip runs") + (staged > 0 ? " · " + staged + " staged to post" : ""), body, p.Muted,
                new Rectangle(inner.X, y + S(50), inner.Width, S(20)));

            int rowsH = S(72);
            var chart = new Rectangle(inner.X, y + S(80), inner.Width, inner.Bottom - (y + S(80)) - rowsH - S(6));
            if (chart.Height > S(40))
            {
                int max = Math.Max(1, clipsPerDay.Max());
                float slot = chart.Width / 7f, barW = Math.Min(S(34), slot * 0.62f);
                for (int i = 0; i < 7; i++)
                {
                    float h = Math.Max(S(10), (chart.Height - S(22)) * clipsPerDay[i] / (float)max);
                    var bar = new RectangleF(chart.X + slot * i + (slot - barW) / 2, chart.Bottom - S(22) - h, barW, h);
                    using var path = DesktopStyle.Rounded(bar, Math.Min(S(7), barW / 2));
                    bool strong = clipsPerDay[i] > 0 && (clipsPerDay[i] == max || i == 6);
                    if (strong) { using var fb = DesktopStyle.AccentBrush(bar); g.FillPath(fb, path); }
                    else { using var fb = new SolidBrush(p.Line); g.FillPath(fb, path); }
                    string day = DateTime.Today.AddDays(i - 6).ToString("ddd").Substring(0, 1);
                    Draw(g, day, small, p.Muted, Rectangle.Round(new RectangleF(chart.X + slot * i, chart.Bottom - S(18), slot, S(18))), TextFormatFlags.HorizontalCenter);
                }
            }
            int ry = inner.Bottom - rowsH;
            Row(g, new Rectangle(inner.X, ry, inner.Width, S(36)), "Best score", bestScore?.ToString("0.00") ?? "-", p.AccentLight, p, divider: true);
            Row(g, new Rectangle(inner.X, ry + S(36), inner.Width, S(36)), "Average score", averageScore?.ToString("0.00") ?? "-", p.Ink, p);
        }

        void Row(Graphics g, Rectangle r, string label, string value, Color valueColor, DesktopStyle.Palette p, bool divider = false)
        {
            Draw(g, label, body, p.Ink, r, TextFormatFlags.VerticalCenter);
            Draw(g, value, bodyBold, valueColor, r, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            if (divider) using (var pen = new Pen(Color.FromArgb(DesktopStyle.CurrentMode == ThemeMode.Dark ? 90 : 255, p.CardLine)))
                    g.DrawLine(pen, r.X, r.Bottom, r.Right, r.Bottom);
        }

        void PaintUpNext(Graphics g, Rectangle card, DesktopStyle.Palette p)
        {
            DesktopStyle.PaintCard(g, card, S(16));
            queueLink = CardHeader(g, card, "Up next", p, "View queue", link: true);
            var inner = Rectangle.Inflate(card, -S(20), -S(16));
            int y = inner.Y + S(30), rowH = S(40);
            if (snap.Rows.Count == 0)
                Draw(g, "Your queue is empty. Add a job to get started.", body, p.Muted, new Rectangle(inner.X, y, inner.Width, rowH), TextFormatFlags.VerticalCenter);
            for (int i = 0; i < snap.Rows.Count && y + rowH <= inner.Bottom + S(4); i++, y += rowH)
            {
                var row = snap.Rows[i];
                Color color = row.Status == JobStatus.Running ? p.StatusRunning : row.Status == JobStatus.Done ? p.StatusDone
                    : row.Status == JobStatus.Failed ? p.StatusFailed : row.Status == JobStatus.Paused ? p.StatusPaused : p.Muted;
                var size = TextRenderer.MeasureText(row.Detail, small);
                var pill = new Rectangle(inner.Right - size.Width - S(18), y + (rowH - S(24)) / 2, size.Width + S(18), S(24));
                using (var path = DesktopStyle.Rounded(pill, S(12)))
                using (var fill = new SolidBrush(Color.FromArgb(DesktopStyle.CurrentMode == ThemeMode.Dark ? 34 : 28, color)))
                    g.FillPath(fill, path);
                Draw(g, row.Detail, small, color, pill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                Draw(g, row.Number + "  ·  " + row.Name, body, row.Status == JobStatus.Running ? p.AccentLight : p.Ink,
                    new Rectangle(inner.X, y, pill.X - inner.X - S(12), rowH), TextFormatFlags.VerticalCenter);
                if (i < snap.Rows.Count - 1)
                    using (var pen = new Pen(Color.FromArgb(DesktopStyle.CurrentMode == ThemeMode.Dark ? 90 : 255, p.CardLine)))
                        g.DrawLine(pen, inner.X, y + rowH, inner.Right, y + rowH);
            }
        }

        void PaintLatest(Graphics g, Rectangle card, DesktopStyle.Palette p)
        {
            DesktopStyle.PaintCard(g, card, S(16));
            clipsLink = CardHeader(g, card, "Best recent clips", p, "View clips", link: true);
            var inner = Rectangle.Inflate(card, -S(20), -S(16));
            var box = new Rectangle(inner.X, inner.Y + S(32), inner.Width, inner.Bottom - inner.Y - S(32));
            clipsArea = box;
            if (latest.Count == 0)
            {
                Draw(g, clipsLoaded ? "No clips yet. Start a Live watch from Clips." : "Loading clips...", body, p.Muted, box,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            int gapX = S(10);
            float w = (box.Width - gapX * 2) / 3f;
            float h = Math.Min(box.Height, w * 16 / 9f);
            for (int i = 0; i < latest.Count; i++)
            {
                var r = new RectangleF(box.X + i * (w + gapX), box.Y, w, h);
                using var path = DesktopStyle.Rounded(r, S(12));
                var state = g.Save();
                g.SetClip(path);
                var img = latest[i].image;
                float scale = Math.Max(r.Width / img.Width, r.Height / img.Height);          // fill, cropping the edges
                float iw = img.Width * scale, ih = img.Height * scale;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, r.X + (r.Width - iw) / 2, r.Y + (r.Height - ih) / 2, iw, ih);
                g.Restore(state);
                using (var pen = new Pen(p.CardLine)) g.DrawPath(pen, path);
                if (latest[i].score is double score)
                {
                    string label = score.ToString("0.00");
                    var size = TextRenderer.MeasureText(label, small);
                    var badge = new Rectangle((int)(r.Right - size.Width - S(22)), (int)r.Y + S(8), size.Width + S(14), S(22));
                    using var bp = DesktopStyle.Rounded(badge, S(11));
                    using var bb = new SolidBrush(Color.FromArgb(190, 6, 8, 15));
                    g.FillPath(bb, bp);
                    using var bpen = new Pen(Color.FromArgb(120, p.Accent));
                    g.DrawPath(bpen, bp);
                    Draw(g, label, small, Color.FromArgb(169, 200, 255), badge, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }
        }

        static string Clock(int seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DesktopStyle.ThemeChanged -= Repaint;
                foreach (var item in latest) item.image?.Dispose();
                foreach (var f in new[] { small, body, bodyBold, big, huge }) f.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
