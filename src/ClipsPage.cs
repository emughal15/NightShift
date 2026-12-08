using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

namespace NightShift
{
    sealed class ClipsPage : UserControl
    {
        readonly Func<int, int> S;
        readonly Panel viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        readonly FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        readonly FlowLayoutPanel runsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        readonly Font headingFont = new Font("Segoe UI Semibold", 12f);
        readonly Font titleFont = new Font("Segoe UI Semibold", 10f);
        readonly Action refreshRuns;
        readonly Func<string> clipperPython;
        readonly Func<IEnumerable<string>> captionArgs;          // the caption look from Settings, for re-cuts
        readonly List<string> picked = new();
        readonly Dictionary<string, string> selectedVariants = new(StringComparer.OrdinalIgnoreCase);
        readonly List<CheckBox> picks = new();
        readonly List<DesktopButton> deleteButtons = new();
        // Every pickable card in screen order, for Shift+click and Shift+arrow ranges.
        readonly List<(CheckBox check, ClipRun run, LibraryClip clip, Control card)> cells = new();
        readonly HashSet<int> shiftRange = new();               // cards the current Shift range checked
        int anchor = -1;                                        // where a Shift range starts
        readonly DesktopButton combineButton, deletePicked, clearButton, cancelCombine;
        readonly Label combineStatus;
        CancellationTokenSource refresh;
        CancellationTokenSource combining;
        Task thumbnailWork = Task.CompletedTask;
        readonly Dictionary<string, LiveChatPanel> liveChats = new(StringComparer.OrdinalIgnoreCase);
        bool loadingRuns;
        bool deleting;
        string clipsFolder, runningFolder, ffmpegPath;
        // Search, filters and sort. The filter is the one saved in nightshift.json (UseFilter), changed in place.
        static readonly string[] DateLabels = { "All dates", "Today", "Last 7 days", "Last 30 days" };   // ClipFilter.Dates, in words
        ClipFilter filter = new ClipFilter();
        (IReadOnlyList<ClipRun> Runs, IReadOnlyList<string> Combined)? loaded;   // the last read of the disk, for re-filtering
        readonly FlowLayoutPanel filterBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        readonly TextBox search = new TextBox { AccessibleName = "Search clips", PlaceholderText = "Search title, streamer or hook", BorderStyle = BorderStyle.FixedSingle };
        readonly DesktopCombo streamerBox = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Streamer" };
        readonly DesktopCombo dateBox = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Date" };
        readonly DesktopCombo sortBox = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Sort" };
        readonly DesktopNumber minScoreBox = new DesktopNumber
        {
            AccessibleName = "Minimum score", Minimum = 0, Maximum = 5, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)ClipFilter.DefaultMinScore
        };
        readonly System.Windows.Forms.Timer searchDelay = new System.Windows.Forms.Timer { Interval = 250 };
        Label shownLabel;
        LinkLabel clearFilter;
        bool fillingFilter;                                     // the boxes are being set from the filter: not a change
        (string Folder, int Number)? reveal;                    // a clip to scroll to once shown (an alert was clicked)

        /// The search, filters or sort changed (the main window saves them).
        public event Action FilterChanged;

        public ClipsPage(Func<int, int> scale, Action newJob, Action liveWatch, Action refreshRuns, Action openFolder,
            Func<string> clipperPython, Func<IEnumerable<string>> captionArgs = null, Action topClips = null)
        {
            S = scale;
            this.refreshRuns = refreshRuns;
            this.clipperPython = clipperPython;
            this.captionArgs = captionArgs ?? (() => Array.Empty<string>());
            Padding = new Padding(S(30), 0, S(30), S(12));
            toolbar.Padding = new Padding(0, 0, 0, S(10));
            AddButton(toolbar, "New clip job", 121, newJob, ButtonStyle.Primary);
            AddButton(toolbar, "Live watch", 100, liveWatch);
            if (topClips != null) AddButton(toolbar, "Top clips", 90, topClips);
            AddButton(toolbar, "Refresh", 82, refreshRuns);
            AddButton(toolbar, "Open clips folder", 138, openFolder);
            combineButton = AddButton(toolbar, "Combine (0)", 112, StartCombine);
            deletePicked = AddButton(toolbar, "Delete (0)", 96, DeletePicked);
            clearButton = AddButton(toolbar, "Clear", 62, ClearPicks);
            combineStatus = TextLabel("", "muted");
            combineStatus.Margin = new Padding(S(5), S(8), S(5), 0);
            toolbar.Controls.Add(combineStatus);
            cancelCombine = AddButton(toolbar, "Cancel", 78, () => combining?.Cancel());
            foreach (var button in toolbar.Controls.OfType<DesktopButton>())
                button.Margin = new Padding(0, 0, S(5), S(4));
            UpdateActions();
            BuildFilterBar();
            viewport.Controls.Add(runsPanel);
            Controls.Add(viewport);
            Controls.Add(filterBar);                                // under the toolbar (the last added docks on top)
            Controls.Add(toolbar);
            viewport.ClientSizeChanged += (s, e) => ResizeRuns();
            VisibleChanged += (s, e) => UpdateChatTimer();
            DesktopStyle.FollowThemeNatively(viewport);
            DesktopStyle.ThemeChanged += ApplyTheme;
            ApplyTheme();
        }

        public async void RefreshRuns(string folder, string ffmpeg, string runningFolder)
        {
            clipsFolder = folder;
            ffmpegPath = ffmpeg;
            this.runningFolder = runningFolder;
            if (deleting) return;
            refresh?.Cancel();
            loadingRuns = true;
            foreach (var chat in liveChats.Values) chat.Stop();
            using var request = new CancellationTokenSource();
            refresh = request;
            var token = request.Token;
            try
            {
                var (runs, combined) = await Task.Run(() => (ClipLibrary.Load(folder, runningFolder), ClipLibrary.LoadCombined(folder)), token);
                token.ThrowIfCancellationRequested();
                loaded = (runs, combined);
                await ShowLoaded(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (refresh == request) refresh = null;
            }
        }

        /// Shows the runs last read from disk through the filter, then fills in the thumbnails.
        async Task ShowLoaded(CancellationToken token)
        {
            var (runs, combined) = loaded.Value;
            var pictures = ShowRuns(runs, combined);
            loadingRuns = false;
            UpdateChatTimer();
            string ffmpeg = ffmpegPath;
            foreach (var (show, run, clip, variant) in pictures)
            {
                var work = Task.Run(() => LoadThumbnail(ffmpeg, run, clip, variant, token), token);
                thumbnailWork = work;
                var image = await work;
                if (token.IsCancellationRequested) image?.Dispose();
                else show(variant, image);
                token.ThrowIfCancellationRequested();
            }
        }

        /// The filter changed: show the same runs again without reading the disk. A load in progress uses the new filter itself.
        async void Redraw()
        {
            if (loaded == null || deleting || loadingRuns) return;
            refresh?.Cancel();
            using var request = new CancellationTokenSource();
            refresh = request;
            try { await ShowLoaded(request.Token); }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally
            {
                if (refresh == request) refresh = null;
            }
        }

        /// Uses the saved filter (the same object, so changes land in the settings).
        public void UseFilter(ClipFilter saved)
        {
            filter = saved ?? new ClipFilter();
            filter.Clamp();
            FillFilter();
            Redraw();
        }

        /// Scrolls to a clip on the next refresh (the caller refreshes). A filter that hides it is widened just enough.
        public void Reveal(string folder, int number) => reveal = (folder, number);

        void BuildFilterBar()
        {
            filterBar.Padding = new Padding(0, 0, 0, S(10));
            search.Width = S(240);
            streamerBox.Width = S(150);
            dateBox.Width = S(120);
            sortBox.Width = S(134);
            minScoreBox.Width = S(58);
            dateBox.Items.AddRange(DateLabels);
            sortBox.Items.AddRange(ClipFilter.Sorts);
            streamerBox.Items.Add("All streamers");
            search.TextChanged += (s, e) =>
            {
                if (fillingFilter) return;
                searchDelay.Stop();                                     // wait for a pause in typing
                searchDelay.Start();
            };
            searchDelay.Tick += (s, e) =>
            {
                searchDelay.Stop();
                Changed(f => f.Search = search.Text);
            };
            search.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Escape || search.TextLength == 0) return;
                e.SuppressKeyPress = true;
                search.Clear();
            };
            streamerBox.SelectedIndexChanged += (s, e) =>
            {
                if (!fillingFilter) Changed(f => f.Streamer = streamerBox.SelectedIndex <= 0 ? "" : streamerBox.SelectedItem as string ?? "");
            };
            dateBox.SelectedIndexChanged += (s, e) =>
            {
                if (!fillingFilter) Changed(f => f.Date = ClipFilter.Dates[Math.Max(0, dateBox.SelectedIndex)]);
            };
            sortBox.SelectedIndexChanged += (s, e) =>
            {
                if (!fillingFilter) Changed(f => f.Sort = ClipFilter.Sorts[Math.Max(0, sortBox.SelectedIndex)]);
            };
            minScoreBox.ValueChanged += (s, e) =>
            {
                if (!fillingFilter) Changed(f => f.MinScore = (double)minScoreBox.Value);
            };
            Control Spaced(Control control, int right = 8)
            {
                control.Margin = new Padding(0, 0, S(right), S(4));
                return control;
            }
            Label Caption(string text)
            {
                var label = TextLabel(text, "muted");
                label.Margin = new Padding(0, S(5), S(5), S(4));
                return label;
            }
            shownLabel = Caption("");
            shownLabel.Margin = new Padding(S(4), S(5), S(6), S(4));
            clearFilter = new LinkLabel { Text = "Clear", AutoSize = true, AccessibleName = "Clear search and filters", Margin = new Padding(0, S(5), 0, S(4)) };
            clearFilter.LinkClicked += (s, e) =>
            {
                var reset = new ClipFilter();
                filter.Search = reset.Search;
                filter.Streamer = reset.Streamer;
                filter.Date = reset.Date;
                filter.MinScore = reset.MinScore;
                filter.Sort = reset.Sort;
                FillFilter();
                Changed(null);
            };
            filterBar.Controls.Add(Spaced(search));
            filterBar.Controls.Add(Spaced(streamerBox));
            filterBar.Controls.Add(Spaced(dateBox));
            filterBar.Controls.Add(Caption("Min score"));
            filterBar.Controls.Add(Spaced(minScoreBox, 12));
            filterBar.Controls.Add(Caption("Sort"));
            filterBar.Controls.Add(Spaced(sortBox));
            filterBar.Controls.Add(shownLabel);
            filterBar.Controls.Add(clearFilter);
            FillFilter();
        }

        void Changed(Action<ClipFilter> edit)
        {
            edit?.Invoke(filter);
            filter.Clamp();
            if (clearFilter != null) clearFilter.Visible = !filter.IsDefault;
            FilterChanged?.Invoke();
            Redraw();
        }

        /// Sets the boxes from the filter without counting it as a change.
        void FillFilter()
        {
            fillingFilter = true;
            try
            {
                searchDelay.Stop();
                if (search.Text != filter.Search) search.Text = filter.Search;
                dateBox.SelectedIndex = Math.Max(0, Array.IndexOf(ClipFilter.Dates, filter.Date));
                sortBox.SelectedIndex = Math.Max(0, Array.IndexOf(ClipFilter.Sorts, filter.Sort));
                minScoreBox.Value = Math.Clamp((decimal)filter.MinScore, minScoreBox.Minimum, minScoreBox.Maximum);
                FillStreamers(null);
                if (clearFilter != null) clearFilter.Visible = !filter.IsDefault;
            }
            finally { fillingFilter = false; }
        }

        /// The streamer list: everyone with a clip, plus the one chosen (so a saved choice stays shown).
        void FillStreamers(IReadOnlyList<string> streamers)
        {
            bool was = fillingFilter;
            fillingFilter = true;
            try
            {
                var names = (streamers ?? streamerBox.Items.Cast<object>().Skip(1).Select(item => item.ToString()).ToList()).ToList();
                if (filter.Streamer.Length > 0 && !names.Contains(filter.Streamer, StringComparer.OrdinalIgnoreCase)) names.Add(filter.Streamer);
                var items = new List<object> { "All streamers" };
                items.AddRange(names);
                if (!items.Select(item => item.ToString()).SequenceEqual(streamerBox.Items.Cast<object>().Select(item => item.ToString())))
                {
                    streamerBox.BeginUpdate();
                    streamerBox.Items.Clear();
                    streamerBox.Items.AddRange(items.ToArray());
                    streamerBox.EndUpdate();
                }
                int index = filter.Streamer.Length == 0 ? 0
                    : names.FindIndex(name => string.Equals(name, filter.Streamer, StringComparison.OrdinalIgnoreCase)) + 1;
                if (streamerBox.SelectedIndex != index) streamerBox.SelectedIndex = Math.Max(0, index);
            }
            finally { fillingFilter = was; }
        }

        static bool SameFolder(string a, string b)
        {
            try
            {
                return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return false; }
        }

        List<(Action<ClipVariant, Image> show, ClipRun run, LibraryClip clip, ClipVariant variant)> ShowRuns(
            IReadOnlyList<ClipRun> runs, IReadOnlyList<string> combined)
        {
            var pictures = new List<(Action<ClipVariant, Image>, ClipRun, LibraryClip, ClipVariant)>();
            var result = filter.Apply(runs, DateTime.Now);
            if (reveal is var (revealFolder, revealNumber) &&
                !result.Runs.Any(item => SameFolder(item.Run.Folder, revealFolder) && item.Clips.Any(clip => clip.Number == revealNumber)))
            {
                var wanted = runs.Where(run => SameFolder(run.Folder, revealFolder)).SelectMany(run => run.Clips)
                    .FirstOrDefault(clip => clip.Number == revealNumber);
                if (wanted != null)                                     // the alerted clip is hidden: widen the filter just enough
                {
                    filter.Search = "";
                    filter.Streamer = "";
                    filter.Date = "All";
                    if (wanted.Score.HasValue && wanted.Score.Value < filter.MinScore) filter.MinScore = Math.Floor(wanted.Score.Value * 2) / 2;
                    FillFilter();
                    FilterChanged?.Invoke();
                    result = filter.Apply(runs, DateTime.Now);
                }
            }
            FillStreamers(result.Streamers);
            shownLabel.Text = "Showing " + result.Shown + " of " + result.Total + (result.Total == 1 ? " clip" : " clips");
            clearFilter.Visible = !filter.IsDefault;
            Control revealCard = null;
            var scroll = viewport.AutoScrollPosition;
            runsPanel.SuspendLayout();
            // Keep the active panel's read position and scroll state across clip refreshes.
            foreach (var chat in liveChats.Values) chat.Parent?.Controls.Remove(chat);
            var attachedChats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Only clips on screen can stay ticked: Delete and Combine never reach a clip the filter hides.
            var available = ClipFilter.Pickable(result);
            picked.RemoveAll(path => !available.Contains(path));
            var paired = runs.SelectMany(run => run.Clips).Where(clip => clip.Variants.Count > 1)
                .Select(clip => clip.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string key in selectedVariants.Keys.Where(key => !paired.Contains(key)).ToArray())
                selectedVariants.Remove(key);
            picks.Clear();
            cells.Clear();
            shiftRange.Clear();
            anchor = -1;
            deleteButtons.Clear();
            while (runsPanel.Controls.Count > 0) runsPanel.Controls[0].Dispose();
            if (combined.Count > 0 && filter.Wide) ShowCombined(combined);
            if (runs.Count == 0 && combined.Count == 0)
                runsPanel.Controls.Add(TextLabel("No clips yet. Click New clip job, paste a video link, and start the queue.", "muted"));
            else if (result.Runs.Count == 0)
                runsPanel.Controls.Add(TextLabel("No clips match. Click Clear to see all " + result.Total + ".", "muted"));
            foreach (var item in result.Runs)
            {
                var run = item.Run;
                var section = new FlowLayoutPanel
                {
                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                    WrapContents = false, Margin = new Padding(0, 0, 0, S(22))
                };
                section.Controls.Add(TextLabel(run.Title, font: headingFont));
                if (Uri.TryCreate(run.Source, UriKind.Absolute, out var url) && (url.Scheme == "https" || url.Scheme == "http"))
                {
                    var link = new LinkLabel
                    {
                        Text = run.Source, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, S(3))
                    };
                    link.LinkClicked += (s, e) => RunAction(() => Open(url.AbsoluteUri));
                    section.Controls.Add(link);
                }
                string status = run.Status == ClipRunStatus.NotStarted ? "Not started" : run.Status.ToString();
                int count = run.Clips.Count, shown = item.Clips.Count;
                string date = run.Date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
                string clips = (shown == count ? "" : shown + " of ") + count + (count == 1 ? " clip" : " clips");
                var info = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
                info.Controls.Add(TextLabel(date + "  ·  " + clips + "  ·  " + status, run.Status));
                if (run.Live && run.Status == ClipRunStatus.Running)
                {
                    var live = TextLabel("LIVE", "live", titleFont);
                    live.Margin = new Padding(S(8), 0, 0, S(3));
                    info.Controls.Add(live);
                }
                AddDeleteButton(info, "Delete run", 90, run, () => DeleteRequested(run, null, run.Folder));
                section.Controls.Add(info);
                if (shown > 0)
                {
                    var grid = new FlowLayoutPanel
                    {
                        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, S(6), 0, 0)
                    };
                    grid.SuspendLayout();
                    foreach (var clip in item.Clips)
                    {
                        var card = BuildCard(run, clip, out var show);
                        grid.Controls.Add(card);
                        if (reveal is var (folderToShow, numberToShow) && clip.Number == numberToShow && SameFolder(run.Folder, folderToShow))
                            revealCard = card;
                        foreach (var variant in clip.Variants) pictures.Add((show, run, clip, variant));
                    }
                    grid.ResumeLayout(false);
                    section.Controls.Add(grid);
                }
#if PRO
                if (run.Live && run.Status == ClipRunStatus.Running)   // NightShift Pro: chat beside a live run
                {
                    if (!liveChats.TryGetValue(run.Folder, out var chat))
                    {
                        chat = new LiveChatPanel(run.Folder, S);
                        liveChats.Add(run.Folder, chat);
                    }
                    section.Controls.Add(chat);
                    attachedChats.Add(run.Folder);
                }
#endif
                runsPanel.Controls.Add(section);
            }
            foreach (string key in liveChats.Keys.Where(key => !attachedChats.Contains(key)).ToArray())
            {
                liveChats[key].Dispose();
                liveChats.Remove(key);
            }
            ResizeRuns();
            UpdateActions();
            ApplyTheme();
            runsPanel.ResumeLayout();
            viewport.AutoScrollPosition = new Point(-scroll.X, -scroll.Y);
            reveal = null;                                              // shown now, or gone: either way don't jump later
            if (revealCard != null)
            {
                var card = revealCard;
                BeginInvoke(new Action(() =>
                {
                    if (card.IsDisposed) return;
                    viewport.ScrollControlIntoView(card);
                    cells.FirstOrDefault(cell => cell.card == card).check?.Focus();   // the card glows while focused
                }));
            }
            return pictures;
        }

        void UpdateChatTimer()
        {
            foreach (var chat in liveChats.Values)
            {
                if (Visible && !loadingRuns) chat.Start();
                else chat.Stop();
            }
        }

        void ShowCombined(IReadOnlyList<string> paths)
        {
            var section = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 0, 0, S(22))
            };
            section.Controls.Add(TextLabel("Combined", font: headingFont));
            foreach (string path in paths)
            {
                var row = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, S(5)) };
                var label = TextLabel(Path.GetFileNameWithoutExtension(path), font: titleFont);
                label.AutoSize = false;
                label.Size = new Size(S(245), S(32));
                label.TextAlign = ContentAlignment.MiddleLeft;
                label.AutoEllipsis = true;
                row.Controls.Add(label);
                AddButton(row, "Play", 54, () => Open(path), ButtonStyle.Primary);
                AddButton(row, "Folder", 62, () => ShowInFolder(path));
                AddDeleteButton(row, "Delete", 64, null, () => DeleteRequested(null, null, path));
                section.Controls.Add(row);
            }
            runsPanel.Controls.Add(section);
        }

        void AddDeleteButton(FlowLayoutPanel row, string title, int width, ClipRun run, Action click)
        {
            var button = AddButton(row, title, width, click, last: true);
            if (run?.CanDelete == false)
            {
                button.Enabled = false;
                var tip = new ToolTip();
                tip.SetToolTip(button, "Stop the job first");
                tip.SetToolTip(row, "Stop the job first"); // the disabled button cannot receive hover
                row.Disposed += (s, e) => tip.Dispose();
            }
            else deleteButtons.Add(button);
        }

        bool CanDelete(ClipRun run) => run == null ||
            (run.CanDelete && !ClipLibrary.RunningFolders(runningFolder).Contains(Path.GetFullPath(run.Folder)));

        async void DeleteRequested(ClipRun run, LibraryClip clip, string path)
        {
            if (deleting || combining != null || !CanDelete(run)) return;
            string title = clip?.Title ?? Path.GetFileNameWithoutExtension(path);
            string message = run != null && clip == null
                ? $"Move this run and its {run.Clips.Count} clips to the Recycle Bin?"
                : $"Move '{title}' to the Recycle Bin?";
            if (!ClipDialogs.Confirm(this, S, message) || !CanDelete(run)) return;

            deleting = true;
            UpdateActions();
            try
            {
                refresh?.Cancel();
                try { await thumbnailWork; } catch (OperationCanceledException) { }
                if (IsDisposed) return;
                if (!CanDelete(run)) throw new IOException("Stop the job first");
                if (!Environment.UserInteractive || new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed)
                    throw new IOException("Moving clips to the Recycle Bin requires a local fixed drive in an interactive Windows session.");
                if (run == null) RecycleFile(path);
                else if (clip == null)
                    FileSystem.DeleteDirectory(path, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                else await RecycleClip(run, clip);
            }
            catch (OperationCanceledException) { } // Windows canceled the Recycle Bin operation
            catch (Exception ex) when (IsActionError(ex))
            {
                if (!IsDisposed) ClipDialogs.Error(this, S, ex.Message);
            }
            finally
            {
                deleting = false;
                if (!IsDisposed)
                {
                    UpdateActions();
                    refreshRuns();
                }
            }
        }

        async Task RecycleClip(ClipRun run, LibraryClip clip)
        {
            try { RecycleClipFiles(run, clip); }
            finally
            {
                await RunClipper(new[] { "--rebuild-review", run.Folder }, CancellationToken.None);
            }
        }

        static void RecycleClipFiles(ClipRun run, LibraryClip clip)
        {
            if (!clip.Variants.Any(variant => File.Exists(variant.FilePath))) throw new IOException("This clip is no longer on disk.");
            ClipLibrary.SetDeleted(run.Folder, clip.Number, true);
            try { ClipLibrary.RecycleClipFiles(run.Folder, clip, RecycleFile); }
            catch
            {
                if (clip.Variants.Any(variant => File.Exists(variant.FilePath))) ClipLibrary.SetDeleted(run.Folder, clip.Number, false);
                throw;
            }
        }

        // Delete every ticked clip at once: one question, then each run's review page is rebuilt once.
        async void DeletePicked()
        {
            if (deleting || combining != null) return;
            var chosen = cells.Where(cell => cell.check.Checked).Select(cell => (cell.run, cell.clip)).ToList();
            if (chosen.Count == 0) return;
            if (chosen.Count == 1)
            {
                DeleteRequested(chosen[0].run, chosen[0].clip, chosen[0].clip.FilePath);
                return;
            }
            if (chosen.Any(item => !CanDelete(item.run))) { ClipDialogs.Error(this, S, "Stop the job first"); return; }
            if (!ClipDialogs.Confirm(this, S, $"Move these {chosen.Count} clips to the Recycle Bin?")) return;

            deleting = true;
            UpdateActions();
            var failed = new List<string>();
            try
            {
                refresh?.Cancel();
                try { await thumbnailWork; } catch (OperationCanceledException) { }
                if (IsDisposed) return;
                if (chosen.Any(item => !CanDelete(item.run))) throw new IOException("Stop the job first");
                if (!Environment.UserInteractive || new DriveInfo(Path.GetPathRoot(chosen[0].clip.FilePath)).DriveType != DriveType.Fixed)
                    throw new IOException("Moving clips to the Recycle Bin requires a local fixed drive in an interactive Windows session.");
                bool stopped = false;
                foreach (var group in chosen.GroupBy(item => item.run))
                {
                    try
                    {
                        foreach (var (run, clip) in group)
                        {
                            if (stopped) break;
                            try { RecycleClipFiles(run, clip); }
                            catch (OperationCanceledException) { stopped = true; }   // Windows canceled: leave the rest
                            catch (Exception ex) when (IsActionError(ex)) { failed.Add(clip.Title + ": " + ex.Message); }
                        }
                    }
                    finally
                    {
                        try { await RunClipper(new[] { "--rebuild-review", group.Key.Folder }, CancellationToken.None); }
                        catch (Exception ex) when (IsActionError(ex)) { failed.Add(ex.Message); }
                    }
                    if (stopped) break;
                }
                if (failed.Count > 0 && !IsDisposed)
                    ClipDialogs.Error(this, S, (failed.Count == 1 ? "1 clip" : failed.Count + " clips") + " could not be deleted.\n" +
                        string.Join("\n", failed.Take(6)));
            }
            catch (Exception ex) when (IsActionError(ex))
            {
                if (!IsDisposed) ClipDialogs.Error(this, S, ex.Message);
            }
            finally
            {
                deleting = false;
                if (!IsDisposed)
                {
                    UpdateActions();
                    refreshRuns();
                }
            }
        }

        // Click ticks one card; Shift+click ticks every card from the last one clicked.
        void PickClicked(int index)
        {
            if (deleting || combining != null || index >= cells.Count) return;
            if ((ModifierKeys & Keys.Shift) != 0 && anchor >= 0 && anchor < cells.Count) SelectRange(index);
            else
            {
                cells[index].check.Checked = !cells[index].check.Checked;
                anchor = index;
                shiftRange.Clear();
            }
            cells[index].check.Focus();
        }

        void SelectRange(int to)
        {
            int low = Math.Min(anchor, to), high = Math.Max(anchor, to);
            foreach (int i in shiftRange.Where(i => i < low || i > high).ToArray())
            {
                cells[i].check.Checked = false;                         // the range shrank: untick what it had ticked
                shiftRange.Remove(i);
            }
            for (int i = low; i <= high; i++)
                if (!cells[i].check.Checked)
                {
                    cells[i].check.Checked = true;
                    shiftRange.Add(i);
                }
        }

        // Arrows move between cards, Shift+arrows tick a range, Delete deletes what is ticked.
        void PickKey(int index, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Delete)
            {
                e.Handled = true;
                DeletePicked();
                return;
            }
            if (deleting || combining != null) return;
            int next = Neighbor(index, e.KeyCode);
            if (next < 0) return;
            e.Handled = true;
            if (e.Shift)
            {
                if (anchor < 0 || anchor >= cells.Count) anchor = index;
                SelectRange(next);
            }
            else
            {
                anchor = next;
                shiftRange.Clear();
            }
            cells[next].check.Focus();
            viewport.ScrollControlIntoView(cells[next].card);
        }

        int Neighbor(int index, Keys key)
        {
            switch (key)
            {
                case Keys.Right: return index + 1 < cells.Count ? index + 1 : -1;
                case Keys.Left: return index > 0 ? index - 1 : -1;
                case Keys.Down:
                case Keys.Up:
                    // The card in the next row (cards wrap), nearest to this one's column; the end if there is no row.
                    bool down = key == Keys.Down;
                    var here = cells[index].card.RectangleToScreen(cells[index].card.ClientRectangle);
                    int best = -1, bestRow = 0, bestGap = int.MaxValue;
                    for (int i = 0; i < cells.Count; i++)
                    {
                        var there = cells[i].card.RectangleToScreen(cells[i].card.ClientRectangle);
                        bool beyond = down ? there.Top > here.Top + here.Height / 2 : there.Top < here.Top - here.Height / 2;
                        if (!beyond) continue;
                        int row = Math.Abs(there.Top - here.Top), gap = Math.Abs(there.Left - here.Left);
                        if (best < 0 || row < bestRow - S(4) || (Math.Abs(row - bestRow) <= S(4) && gap < bestGap))
                        {
                            best = i;
                            bestRow = row;
                            bestGap = gap;
                        }
                    }
                    if (best >= 0) return best;
                    return down ? (index + 1 < cells.Count ? cells.Count - 1 : -1) : (index > 0 ? 0 : -1);
                default: return -1;
            }
        }

        // Keep Windows confirmations enabled if the Shell cannot recycle the item.
        static void RecycleFile(string path) =>
            FileSystem.DeleteFile(path, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);

        static void ShowInFolder(string path)
        {
            using var process = Process.Start("explorer.exe", "/select,\"" + path + "\"");
        }

        void ClearPicks()
        {
            picked.Clear();
            foreach (var check in picks) check.Checked = false;
            UpdateActions();
        }

        void UpdateActions()
        {
            bool idle = !deleting && combining == null;
            combineButton.Text = $"Combine ({picked.Count})";
            combineButton.Enabled = idle && picked.Count >= 2;
            deletePicked.Text = $"Delete ({picked.Count})";
            deletePicked.Enabled = idle && picked.Count > 0;
            clearButton.Enabled = idle && picked.Count > 0;
            cancelCombine.Visible = combining != null;
            foreach (var check in picks) check.Enabled = idle;
            foreach (var button in deleteButtons) button.Enabled = idle;
        }

        async void StartCombine()
        {
            if (deleting || combining != null || picked.Count < 2) return;
            var choice = ClipDialogs.Combine(this, S, picked.ToArray());
            if (choice == null) return;
            var (name, paths) = choice.Value;
            string folder = ClipLibrary.CombinedFolder(clipsFolder);
            string output = Path.Combine(folder, name);
            string temp = Path.Combine(folder, ".partial-" + Guid.NewGuid().ToString("N") + ".mp4");
            using var request = new CancellationTokenSource();
            combining = request;
            combineStatus.Text = "Preparing clips...";
            UpdateActions();
            try
            {
                if (paths.Any(path => !picked.Contains(path, StringComparer.OrdinalIgnoreCase)))
                    throw new IOException("A selected clip is no longer available. Pick the clips again.");
                if (File.Exists(output)) throw new IOException("A combined video already has that name.");
                var args = new[] { "--ffmpeg", ffmpegPath, "--combine-temp", temp, "--combine", output }.Concat(paths);
                await RunClipper(args, request.Token, line =>
                {
                    if (!IsDisposed && line.StartsWith("Combine ", StringComparison.Ordinal)) combineStatus.Text = line;
                });
                if (!IsDisposed)
                {
                    combineStatus.Text = "Combined video ready";
                    ClearPicks();
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) combineStatus.Text = File.Exists(output) ? "Combined video ready" : "Combine canceled";
            }
            catch (Exception ex) when (IsActionError(ex))
            {
                if (!IsDisposed)
                {
                    combineStatus.Text = "";
                    ClipDialogs.Error(this, S, ex.Message);
                }
            }
            finally
            {
                try { File.Delete(temp); } // Python may have been killed before its cleanup block ran
                catch (Exception ex) when (IsActionError(ex))
                {
                    if (!IsDisposed) ClipDialogs.Error(this, S, "Could not remove the temporary video. " + ex.Message);
                }
                combining = null;
                if (!IsDisposed)
                {
                    UpdateActions();
                    refreshRuns();
                }
            }
        }

        async void RecutRequested(ClipRun run, LibraryClip clip, ClipVariant shown)
        {
            if (deleting || combining != null || !CanDelete(run)) return;
            string layout = shown.Layout is "split" or "fit" ? shown.Layout : ClipLibrary.LayoutOf(run.Folder, clip.Number);
            string preview = Path.Combine(run.Folder, "facecam-preview.jpg");
            bool hadPreview = File.Exists(preview);
            string backup = Path.Combine(Path.GetTempPath(), "nightshift-recut-backup-" + Guid.NewGuid().ToString("N") + ".jpg");
            string live = Path.Combine(Path.GetTempPath(), "nightshift-recut-" + Guid.NewGuid().ToString("N") + ".jpg");
            ClipDialogs.RecutChoice choice = null;
            try
            {
                if (hadPreview) File.Copy(preview, backup, true);
                choice = ClipDialogs.Recut(this, S, clip.Title, layout, hadPreview ? preview : null,
                    async (box, shiftStart, shiftEnd, swap, syncNudge, token) =>
                    {
                        var args = new List<string>
                        {
                            "--ffmpeg", ffmpegPath, "--preview-reedit", run.Folder,
                            "--number", clip.Number.ToString(CultureInfo.InvariantCulture),
                            "--layout", "split", "--facecam", box, "--preview-layout", live,
                            "--shift-start", shiftStart.ToString(CultureInfo.InvariantCulture),
                            "--shift-end", shiftEnd.ToString(CultureInfo.InvariantCulture)
                        };
                        if (swap) args.Add("--swap");
                        if (Math.Abs(syncNudge) >= 0.001)
                            args.AddRange(new[] { "--sync-nudge", syncNudge.ToString("0.0", CultureInfo.InvariantCulture) });
                        await RunClipper(args, token);
                        token.ThrowIfCancellationRequested();
                        File.Copy(live, preview, true);                 // same file write_layout_preview uses for the run
                        return preview;
                    }, HookText(clip), clip.TwoPov);
            }
            catch (Exception ex) when (IsActionError(ex))
            {
                choice = null;
                if (!IsDisposed) ClipDialogs.Error(this, S, ex.Message);
            }
            finally
            {
                bool keep = choice != null && choice.Layout == "split" && choice.Facecam.Length > 0 &&
                    !string.Equals(choice.Facecam, "auto", StringComparison.OrdinalIgnoreCase);
                if (!keep)
                {
                    try
                    {
                        if (hadPreview && File.Exists(backup)) File.Copy(backup, preview, true);
                        else if (!hadPreview && File.Exists(preview)) File.Delete(preview);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                }
                try { File.Delete(live); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                try { File.Delete(backup); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            if (choice == null || !CanDelete(run)) return;
            using var request = new CancellationTokenSource();
            combining = request;                                        // one long action at a time; Cancel stops it
            combineStatus.Text = "Re-cutting " + clip.Title + "...";
            UpdateActions();
            try
            {
                refresh?.Cancel();
                try { await thumbnailWork; } catch (OperationCanceledException) { }
                var args = new List<string>
                {
                    "--ffmpeg", ffmpegPath, "--reedit", run.Folder, "--number", clip.Number.ToString(CultureInfo.InvariantCulture),
                    "--shift-start", choice.ShiftStart.ToString(CultureInfo.InvariantCulture),
                    "--shift-end", choice.ShiftEnd.ToString(CultureInfo.InvariantCulture), "--layout", choice.Layout
                };
                if (choice.Facecam.Length > 0) args.AddRange(new[] { "--facecam", choice.Facecam });
                if (choice.Swap) args.Add("--swap");
                if (Math.Abs(choice.SyncNudge) >= 0.001)
                    args.AddRange(new[] { "--sync-nudge", choice.SyncNudge.ToString("0.0", CultureInfo.InvariantCulture) });
                args.Add("--hook-text=" + (choice.Hook ?? ""));
                args.AddRange(captionArgs());
                await RunClipper(args, request.Token);
                selectedVariants.Remove(clip.FilePath);
                if (!IsDisposed) combineStatus.Text = "Re-cut ready";
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) combineStatus.Text = "Re-cut canceled";
            }
            catch (Exception ex) when (IsActionError(ex))
            {
                if (!IsDisposed)
                {
                    combineStatus.Text = "";
                    ClipDialogs.Error(this, S, ex.Message);
                }
            }
            finally
            {
                combining = null;
                if (!IsDisposed)
                {
                    UpdateActions();
                    refreshRuns();
                }
            }
        }

        static string HookText(LibraryClip clip) => clip.Hook ?? "";

        async void CaptionsRequested(ClipRun run, LibraryClip clip, ClipVariant shown)
        {
            if (deleting || combining != null || !CanDelete(run)) return;
            List<ClipDialogs.CaptionLine> lines;
            try { lines = ClipDialogs.LoadCaptionLines(run.Folder, clip.Number); }
            catch (Exception ex) when (IsActionError(ex) || ex is System.Text.Json.JsonException || ex is KeyNotFoundException)
            {
                ClipDialogs.Error(this, S, ex.Message);
                return;
            }
            if (lines == null)
            {
                ClipDialogs.Error(this, S, "This clip's caption words weren't kept, so they can't be edited.");
                return;
            }
            string[] edited = ClipDialogs.EditCaptions(this, S, clip.Title, lines);
            if (edited == null || !CanDelete(run)) return;
            string fix = ClipDialogs.CaptionFixPath(run.Folder, clip.Number);
            bool changed;
            try { changed = ClipDialogs.SaveCaptionFix(run.Folder, clip.Number, lines, edited); }
            catch (Exception ex) when (IsActionError(ex))
            {
                ClipDialogs.Error(this, S, ex.Message);
                return;
            }
            if (!changed) return;
            // A clip with a split and a fit version gets the fixed captions in both.
            var layouts = ClipDialogs.CaptionEditLayouts(clip, shown, ClipLibrary.LayoutOf(run.Folder, clip.Number));
            using var request = new CancellationTokenSource();
            combining = request;
            combineStatus.Text = "Updating captions for " + clip.Title + "...";
            UpdateActions();
            try
            {
                refresh?.Cancel();
                try { await thumbnailWork; } catch (OperationCanceledException) { }
                foreach (string layout in layouts)
                {
                    var args = ClipDialogs.CaptionEditArguments(ffmpegPath, run.Folder, clip.Number, layout, fix);
                    args.AddRange(captionArgs());
                    await RunClipper(args, request.Token);
                }
                if (!IsDisposed) combineStatus.Text = "Captions updated";
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) combineStatus.Text = "Caption edit canceled";
            }
            catch (Exception ex) when (IsActionError(ex))
            {
                if (!IsDisposed)
                {
                    combineStatus.Text = "";
                    string line = ex.Message.StartsWith("RESULT: FAIL", StringComparison.Ordinal) ? ex.Message : "RESULT: FAIL " + ex.Message;
                    ClipDialogs.Error(this, S, line);
                }
            }
            finally
            {
                combining = null;
                if (!IsDisposed)
                {
                    UpdateActions();
                    refreshRuns();
                }
            }
        }

        // Six candidate frames from the finished clip, then the picker; saving re-draws cover-NN.jpg (and a translated copy's).
        async void CoverRequested(ClipRun run, LibraryClip clip)
        {
            if (deleting || combining != null || !CanDelete(run)) return;
            string temp = Path.Combine(Path.GetTempPath(), "nightshift-cover-" + Guid.NewGuid().ToString("N"));
            string number = clip.Number.ToString(CultureInfo.InvariantCulture);
            using var request = new CancellationTokenSource();
            combining = request;
            combineStatus.Text = "Finding cover frames for " + clip.Title + "...";
            UpdateActions();
            try
            {
                Directory.CreateDirectory(temp);
                await RunClipper(new[] { "--ffmpeg", ffmpegPath, "--cover-candidates", run.Folder, "--number", number, "--out", temp },
                    request.Token);
                if (IsDisposed) return;
                var (frames, hook, at) = ClipDialogs.LoadCoverFrames(temp);
                if (frames.Count == 0) throw new IOException("No frames could be read from this clip.");
                combineStatus.Text = "";
                var choice = ClipDialogs.PickCover(this, S, clip.Title, frames, hook, at);
                if (choice == null || IsDisposed || !CanDelete(run)) return;
                combineStatus.Text = "Making the cover...";
                await RunClipper(ClipDialogs.CoverArguments(ffmpegPath, run.Folder, clip.Number, choice.At, choice.Hook), request.Token);
                if (!IsDisposed) combineStatus.Text = "Cover ready";
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) combineStatus.Text = "Cover canceled";
            }
            catch (Exception ex) when (IsActionError(ex) || ex is System.Text.Json.JsonException)
            {
                if (!IsDisposed)
                {
                    combineStatus.Text = "";
                    ClipDialogs.Error(this, S, ex.Message);
                }
            }
            finally
            {
                try { Directory.Delete(temp, true); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                combining = null;
                if (!IsDisposed) UpdateActions();
            }
        }

        async Task RunClipper(IEnumerable<string> args, CancellationToken token, Action<string> progress = null)
        {
            var start = new ProcessStartInfo(clipperPython())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.Environment["PYTHONIOENCODING"] = "utf-8";
            AppInfo.PrepareChildProcess(start);
            start.ArgumentList.Add("-u");
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "clipper.py"));
            foreach (string arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Could not start Clipper.");
            string failure = null;
            async Task ReadOutput()
            {
                while (await process.StandardOutput.ReadLineAsync() is string line)
                {
                    if (line.StartsWith("RESULT: FAIL ", StringComparison.Ordinal)) failure = line[13..];
                    progress?.Invoke(line);
                }
            }
            var stdout = ReadOutput();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                throw;
            }
            finally { await Task.WhenAll(stdout, stderr); }
            if (process.ExitCode != 0)
                throw new IOException(failure ?? (string.IsNullOrWhiteSpace(stderr.Result) ? "Clipper could not finish." : stderr.Result.Trim()));
        }

        static bool IsActionError(Exception ex) => ex is IOException || ex is UnauthorizedAccessException ||
            ex is System.Runtime.InteropServices.ExternalException || ex is ArgumentException || ex is InvalidOperationException;

        Control BuildCard(ClipRun run, LibraryClip clip, out Action<ClipVariant, Image> show)
        {
            var card = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Margin = new Padding(0, 0, S(12), S(12)), Padding = new Padding(S(12)), Tag = "card"
            };
            CheckBox check = null;
            card.Paint += (s, e) => DesktopStyle.PaintCard(e.Graphics, new RectangleF(0.5f, 0.5f, card.Width - 2, card.Height - 2), S(14),
                glow: check != null && (check.Checked || check.Focused));  // a rounded card, glowing when ticked or focused
            int width = S(190);
            var thumbnail = new PictureBox
            {
                Size = new Size(width, width * 16 / 9), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 0, S(7)),  // 9:16, like the clips
                AccessibleName = "Thumbnail for " + clip.Title
            };
            var selected = selectedVariants.TryGetValue(clip.FilePath, out string saved)
                ? clip.Variants.FirstOrDefault(variant => variant.Layout == saved) ?? clip.Variants[0] : clip.Variants[0];
            var images = new Dictionary<ClipVariant, Image>();
            thumbnail.Disposed += (s, e) =>
            {
                foreach (var image in images.Values) image?.Dispose();
            };
            show = (variant, image) =>
            {
                if (thumbnail.IsDisposed) { image?.Dispose(); return; }
                images[variant] = image;
                if (variant == selected) thumbnail.Image = image;
            };
            if (clip.Variants.Count > 1)
            {
                var toggle = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, S(4)) };
                var buttons = new List<DesktopButton>();
                foreach (var variant in clip.Variants)
                {
                    var button = AddButton(toggle, variant.Layout == "split" ? "Split" : "Fit", 59, () =>
                    {
                        selected = variant;
                        selectedVariants[clip.FilePath] = selected.Layout;
                        thumbnail.Image = images.GetValueOrDefault(selected);
                        for (int i = 0; i < buttons.Count; i++)
                            buttons[i].Style = clip.Variants[i] == selected ? ButtonStyle.Primary : ButtonStyle.Secondary;
                        foreach (var item in buttons) item.Invalidate();
                    }, variant == selected ? ButtonStyle.Primary : ButtonStyle.Secondary);
                    button.Height = S(26);
                    buttons.Add(button);
                }
                card.Controls.Add(toggle);
            }
            card.Controls.Add(thumbnail);
            if (run.Status is ClipRunStatus.Done or ClipRunStatus.Stopped)
            {
                check = new CheckBox
                {
                    Size = new Size(S(21), S(21)), Location = new Point(S(5), S(5)), FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false, AccessibleName = "Select " + clip.Title, AutoCheck = false,  // PickClicked ticks it
                    Checked = clip.Variants.Any(variant => picked.Contains(variant.FilePath, StringComparer.OrdinalIgnoreCase))
                };
                check.CheckedChanged += (s, e) =>
                {
                    if (check.Checked) picked.Add(selected.FilePath);
                    else picked.RemoveAll(path => clip.Variants.Any(variant => string.Equals(path, variant.FilePath, StringComparison.OrdinalIgnoreCase)));
                    card.Invalidate();
                    UpdateActions();
                };
                int index = cells.Count;
                cells.Add((check, run, clip, card));
                check.Click += (s, e) => PickClicked(index);
                thumbnail.Click += (s, e) => PickClicked(index);        // the whole picture is a bigger target for Shift+click
                thumbnail.Cursor = Cursors.Hand;
                check.PreviewKeyDown += (s, e) =>
                {
                    if (e.KeyCode is Keys.Up or Keys.Down or Keys.Left or Keys.Right) e.IsInputKey = true;
                };
                check.KeyDown += (s, e) => PickKey(index, e);
                check.GotFocus += (s, e) => card.Invalidate();
                check.LostFocus += (s, e) => card.Invalidate();
                thumbnail.Controls.Add(check);
                picks.Add(check);
            }
            var title = TextLabel(clip.Title, font: titleFont);
            title.AutoSize = false;                                    // two lines, so every card is the same height
            title.Size = new Size(width, titleFont.Height * 2 + S(2));
            title.AutoEllipsis = true;
            card.Controls.Add(title);

            string duration = "Length unavailable";
            if (clip.Duration > 0 && clip.Duration < TimeSpan.MaxValue.TotalSeconds)
            {
                var length = TimeSpan.FromSeconds(Math.Round(clip.Duration));
                duration = length.TotalHours >= 1 ? length.ToString(@"h\:mm\:ss") : length.ToString(@"m\:ss");
            }
            string score = clip.Score.HasValue ? "Score " + clip.Score.Value.ToString("0.###") : "Score unavailable";
            string trigger = clip.TriggerLabel != null ? "  ·  " + clip.TriggerLabel : "";   // what set a live clip off
            string pov = clip.PovLabel.Length > 0 ? "  ·  " + clip.PovLabel : "";
            var metadata = TextLabel(duration + "  ·  " + score + trigger + pov, "muted");
            metadata.MaximumSize = new Size(width, 0);
            card.Controls.Add(metadata);
            var reason = TextLabel(clip.Reason ?? "", "muted");          // always there (maybe empty) to keep cards even
            reason.AutoSize = false;
            reason.Size = new Size(width, Font.Height * 2 + S(2));
            reason.AutoEllipsis = true;
            card.Controls.Add(reason);
            var tips = new ToolTip();                                   // the full title and reason on hover
            tips.SetToolTip(title, clip.Title);
            if (!string.IsNullOrWhiteSpace(clip.Reason)) tips.SetToolTip(reason, clip.Reason);
            card.Disposed += (s, e) => tips.Dispose();

            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(4), 0, 0) };
            AddButton(actions, "Play", 42, () => Open(selected.FilePath), ButtonStyle.Primary);
            AddButton(actions, "Folder", 47, () => ShowInFolder(selected.FilePath));
            AddButton(actions, "Copy", 40, () => Clipboard.SetText(ClipLibrary.ShareText(clip)));   // description, credit and hashtags
            AddDeleteButton(actions, "Delete", 46, run, () => DeleteRequested(run, clip, clip.FilePath));
            card.Controls.Add(actions);

            string stale = ClipDialogs.TranslationStaleNote(run.Folder, clip.Number);
            if (stale != null)
            {
                var note = TextLabel(stale, "muted");
                note.MaximumSize = new Size(width, 0);
                card.Controls.Add(note);
            }
            var edits = new FlowLayoutPanel
            {
                AutoSize = true, WrapContents = true, MaximumSize = new Size(width, 0), Margin = new Padding(0, S(2), 0, 0)
            };
            var recut = AddButton(edits, "Trim / re-layout", 112, () => RecutRequested(run, clip, selected));
            var captions = AddButton(edits, "Edit captions", 108, () => CaptionsRequested(run, clip, selected));
            var cover = AddButton(edits, "Cover", 62, () => CoverRequested(run, clip));
            string why = !CanDelete(run) ? "Stop the job first"
                : !ClipLibrary.CanRecut(run.Folder, clip.Number) ? "This clip's original footage wasn't kept" : null;
            if (why != null)
            {
                recut.Enabled = false;
                captions.Enabled = false;
                var tip = new ToolTip();
                tip.SetToolTip(edits, why);                             // the disabled button cannot receive hover
                edits.Disposed += (s, e) => tip.Dispose();
            }
            else
            {
                deleteButtons.Add(recut);                               // busy while deleting or combining, like Delete
                deleteButtons.Add(captions);
            }
            // A cover comes from the finished clip, so it only needs the run to be stopped, not the original footage.
            if (CanDelete(run)) deleteButtons.Add(cover);
            else cover.Enabled = false;
            card.Controls.Add(edits);
            return card;
        }

        void ResizeRuns()
        {
            int width = Math.Max(1, viewport.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
            var limit = new Size(width, 0); // reserve space so adding a scrollbar does not move the cards
            foreach (Control run in runsPanel.Controls)
            {
                run.MaximumSize = limit;
                foreach (Control row in run.Controls) row.MaximumSize = limit;
            }
            foreach (var chat in liveChats.Values) chat.Width = Math.Min(S(650), width);
        }

        Label TextLabel(string text, object tone = null, Font font = null) => new Label
        {
            Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, S(3)),
            Tag = tone, Font = font ?? Font
        };

        DesktopButton AddButton(FlowLayoutPanel row, string text, int width, Action click, ButtonStyle style = ButtonStyle.Secondary, bool last = false)
        {
            var button = new DesktopButton
            {
                Text = text, Style = style, Size = new Size(S(width), S(32)), Margin = new Padding(0, 0, last ? 0 : S(5), 0)
            };
            button.Click += (s, e) => RunAction(click);
            row.Controls.Add(button);
            return button;
        }

        void RunAction(Action action)
        {
            try { action(); }
            catch (Exception ex) when (IsActionError(ex))
            {
                ClipDialogs.Error(this, S, ex.Message);
            }
        }

        static void Open(string target)
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }

        static Image LoadThumbnail(string ffmpeg, ClipRun run, LibraryClip clip, ClipVariant variant, CancellationToken token)
        {
            try
            {
                string cache = ClipLibrary.ThumbnailPath(run.Folder, clip.Number, variant);
                string folder = Path.GetDirectoryName(cache);
                if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) >= File.GetLastWriteTimeUtc(variant.FilePath))
                {
                    var image = ReadThumbnail(cache);
                    if (image != null) return image;
                }

                Directory.CreateDirectory(folder);
                string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".jpg");
                try
                {
                    token.ThrowIfCancellationRequested();
                    var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
                    string midpoint = (clip.Duration / 2).ToString("0.###", CultureInfo.InvariantCulture);
                    foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-ss", midpoint,
                        "-i", variant.FilePath, "-frames:v", "1", "-vf", "scale=-2:320", "-threads", "1", temp })
                        start.ArgumentList.Add(arg);
                    using var process = Process.Start(start);
                    if (process == null) return null;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(15));
                    try { process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException)
                    {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        process.WaitForExit();
                        return null;
                    }
                    if (process.ExitCode != 0 || !File.Exists(temp)) return null;
                    File.Move(temp, cache, true); // publish only a complete JPEG
                    return ReadThumbnail(cache);
                }
                finally { File.Delete(temp); }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Win32Exception)
            {
                return null; // missing FFmpeg or unreadable clip: keep the placeholder
            }
        }

        static Image ReadThumbnail(string path)
        {
            try
            {
                using var image = Image.FromFile(path);
                return new Bitmap(image); // release the file before the picture is shown
            }
            catch (ArgumentException) { return null; } // a damaged cache entry can be rebuilt
            catch (OutOfMemoryException) { return null; } // GDI+ can report a bad JPEG this way
        }

        void ApplyTheme()
        {
            var p = DesktopStyle.Current;
            void Recolor(Control control, Color background)
            {
                if (control is LiveChatPanel chat)
                {
                    chat.ApplyTheme();
                    return;
                }
                if (control is TextBox || control is ComboBox || control is NumericUpDown)   // the filter bar's boxes
                {
                    control.BackColor = control is ComboBox ? p.ComboBoxBack : p.TextBoxBack;
                    control.ForeColor = control is ComboBox ? p.ComboBoxFore : p.TextBoxFore;
                    control.Invalidate();
                    return;
                }
                bool card = Equals(control.Tag, "card");
                control.BackColor = control is PictureBox ? p.Line : background;   // a card keeps the page colour behind its rounded corners
                if (card)
                {
                    control.ForeColor = p.Ink;
                    foreach (Control child in control.Controls) Recolor(child, p.Card);
                    control.Invalidate();
                    return;
                }
                control.ForeColor = control.Tag switch
                {
                    "muted" or ClipRunStatus.NotStarted or ClipRunStatus.Stopped => p.Muted,
                    ClipRunStatus.Done => p.StatusDone,
                    ClipRunStatus.Running => p.StatusRunning,
                    "live" or ClipRunStatus.Failed => p.StatusFailed,
                    _ => p.Ink
                };
                if (control is LinkLabel link)
                    link.LinkColor = link.VisitedLinkColor = link.ActiveLinkColor = p.PrimaryFill;
                if (control is CheckBox check)
                {
                    check.BackColor = p.Card;
                    check.FlatAppearance.BorderColor = p.Muted;
                    check.FlatAppearance.CheckedBackColor = p.Selected;
                }
                foreach (Control child in control.Controls) Recolor(child, control.BackColor);
            }
            Recolor(this, p.Surface);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DesktopStyle.ThemeChanged -= ApplyTheme;
                searchDelay.Dispose();
                refresh?.Cancel();
                combining?.Cancel();
                foreach (var chat in liveChats.Values) chat.Dispose();
                liveChats.Clear();
            }
            base.Dispose(disposing);
            if (disposing)
            {
                headingFont.Dispose();
                titleFont.Dispose();
            }
        }
    }

#if !PRO
    /// The free edition never shows live chat (that is NightShift Pro); this keeps ClipsPage's bookkeeping compiling.
    sealed class LiveChatPanel : Control
    {
        public void Start() { }
        public void Stop() { }
        public void ApplyTheme() { }
    }
#endif
}