using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace NightShift
{
    sealed class SettingsPage : Panel
    {
        readonly Func<int, int> scale;
        readonly Panel viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        readonly TableLayoutPanel rows = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 3 };
        readonly List<Label> descriptions = new List<Label>();
        readonly DesktopSwitch awake = new DesktopSwitch { AccessibleName = "Keep the PC awake" };
        readonly DesktopSwitch retry = new DesktopSwitch { AccessibleName = "Retry failed jobs" };
        readonly DesktopSwitch autoPost = new DesktopSwitch { AccessibleName = "Auto-post to Reels" };
        readonly DesktopSwitch keepFootage = new DesktopSwitch { AccessibleName = "Keep live footage for edits" };
        readonly DesktopSwitch zoomOnYells = new DesktopSwitch { AccessibleName = "Zoom in when the streamer yells" };
        readonly DesktopSwitch followAction = new DesktopSwitch { AccessibleName = "Follow the action" };
        readonly DesktopSwitch postShorts = new DesktopSwitch { AccessibleName = "Post to YouTube Shorts" };
        readonly DesktopSwitch postTikTok = new DesktopSwitch { AccessibleName = "Send to TikTok drafts" };
        readonly DesktopButton connectYouTube = new DesktopButton { Text = "Connect", AccessibleName = "Connect YouTube" };
        readonly DesktopButton connectTikTok = new DesktopButton { Text = "Connect", AccessibleName = "Connect TikTok" };
        readonly TextBox powerShell = new TextBox { AccessibleName = "PowerShell program" };
        readonly TextBox games = new TextBox { AccessibleName = "Game process names", Multiline = true, ScrollBars = ScrollBars.Vertical };
        readonly TextBox closeBefore = new TextBox { AccessibleName = "Programs to close before jobs", Multiline = true, ScrollBars = ScrollBars.Vertical };
        readonly NumericUpDown delay = new DesktopNumber { AccessibleName = "Resume delay in seconds", Minimum = 0, Maximum = 3600 };
        // Run hours and GPU breaks
        readonly DesktopSwitch hoursOn = new DesktopSwitch { AccessibleName = "Only run during set hours" };
        readonly TextBox runFrom = new TextBox { AccessibleName = "Run from (24-hour time)" };          // e.g. 23:00
        readonly TextBox runUntil = new TextBox { AccessibleName = "Run until (24-hour time)" };        // e.g. 09:00
        readonly NumericUpDown restAfter = new DesktopNumber { AccessibleName = "Break after this many hours", Minimum = 0, Maximum = 48, DecimalPlaces = 1, Increment = 0.5m };
        readonly NumericUpDown restFor = new DesktopNumber { AccessibleName = "Break length in minutes", Minimum = 1, Maximum = 600 };
        // Thermal guard
        readonly DesktopSwitch thermalOn = new DesktopSwitch { AccessibleName = "Thermal guard" };
        readonly NumericUpDown thermalPause = new DesktopNumber { AccessibleName = "Pause at this GPU temperature (°C)", Minimum = 40, Maximum = 110 };
        readonly NumericUpDown thermalResume = new DesktopNumber { AccessibleName = "Resume at this GPU temperature (°C)", Minimum = 40, Maximum = 110 };
        readonly NumericUpDown thermalHot = new DesktopNumber { AccessibleName = "Seconds the GPU must stay hot", Minimum = 0, Maximum = 3600 };
        // Alerts
        readonly DesktopSwitch popup = new DesktopSwitch { AccessibleName = "Windows notifications" };
        readonly DesktopSwitch onDone = new DesktopSwitch { AccessibleName = "Alert when a job finishes" };
        readonly DesktopSwitch onFail = new DesktopSwitch { AccessibleName = "Alert when something fails" };
        readonly DesktopSwitch onQueue = new DesktopSwitch { AccessibleName = "Alert when the queue is done or paused" };
        readonly DesktopSwitch morningReport = new DesktopSwitch { AccessibleName = "Morning report" };
        readonly TextBox morningReportAt = new TextBox { AccessibleName = "Morning report time (24-hour)" };
        readonly TextBox discord = new TextBox { AccessibleName = "Discord webhook URL" };
        readonly TextBox ntfyTopic = new TextBox { AccessibleName = "ntfy topic" };
        readonly TextBox ntfyServer = new TextBox { AccessibleName = "ntfy server" };
        // The graphics card
        readonly DesktopSwitch warnGpu = new DesktopSwitch { AccessibleName = "Warn about other GPU users" };
        readonly NumericUpDown gpuMinMB = new DesktopNumber { AccessibleName = "Minimum GPU memory in MB", Minimum = 0, Maximum = 100000, Increment = 100 };
        readonly TextBox closeGpu = new TextBox { AccessibleName = "GPU users to close", Multiline = true, ScrollBars = ScrollBars.Vertical };
        readonly NumericUpDown idleMinutes = new DesktopNumber { AccessibleName = "GPU idle warning minutes", Minimum = 0, Maximum = 600 };
        // Stall recovery and disk space
        readonly NumericUpDown stallMinutes = new DesktopNumber { AccessibleName = "Stall kill minutes", Minimum = 0, Maximum = 600 };
        readonly NumericUpDown minFreeGB = new DesktopNumber { AccessibleName = "Minimum free disk space (GB)", Minimum = 0, Maximum = 10000, DecimalPlaces = 1, Increment = 0.5m };
        // Graceful pause
        readonly DesktopSwitch gracefulPause = new DesktopSwitch { AccessibleName = "Graceful pause" };
        readonly NumericUpDown gracefulPauseMaxMinutes = new DesktopNumber { AccessibleName = "Graceful pause max wait minutes", Minimum = 0, Maximum = 600 };
        // Starting with Windows
        readonly DesktopSwitch startup = new DesktopSwitch { AccessibleName = "Start with Windows" };
        readonly DesktopSwitch resumeStartup = new DesktopSwitch { AccessibleName = "Resume the queue at startup" };
        // Auto-update
        readonly DesktopSwitch checkUpdates = new DesktopSwitch { AccessibleName = "Check for updates" };
        readonly DesktopButton checkNowBtn = new DesktopButton { Text = "Check now", AccessibleName = "Check for updates now" };
        // FFmpeg
        readonly TextBox ffmpegPath = new TextBox { AccessibleName = "FFmpeg path" };
        readonly TextBox pythonPath = new TextBox { AccessibleName = "Python path" };
        readonly TextBox ollamaModel = new TextBox { AccessibleName = "Ollama model" };
        readonly ComboBox captionStyle = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Caption style" };
        readonly ComboBox captionPosition = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Caption position" };
        readonly ComboBox translateTo = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Also make a copy in" };
        readonly TextBox captionKeywords = new TextBox { AccessibleName = "Caption highlight words" };
        readonly DesktopSwitch hookBanner = new DesktopSwitch { AccessibleName = "Hook banner" };
        string configFolder = AppContext.BaseDirectory;
        readonly ComboBox theme = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Theme" };
        Config cfg;

        public event EventHandler SaveRequested;
        public event EventHandler CancelRequested;
        public event EventHandler TestAlertRequested;           // the "Test alerts" button (the main window shows the preview)
        public event EventHandler SetupAgainRequested;          // "Run setup again" button

        public SettingsPage(Func<int, int> scale)
        {
            this.scale = scale;
            BackColor = DesktopStyle.Current.Surface;
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(36)));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(126)));
            rows.Padding = new Padding(0, S(30), 0, S(28));
            viewport.Controls.Add(rows);
            Controls.Add(viewport);
            viewport.BackColor = DesktopStyle.Current.Surface;
            DesktopStyle.FollowThemeNatively(viewport);                       // the page's own scrollbar

            // Subscribe to theme changes
            DesktopStyle.ThemeChanged += OnThemeChanged;

            var intro = new Label
            {
                Text = "Queue preferences", AutoSize = true, ForeColor = DesktopStyle.Current.Ink,
                Font = new Font("Segoe UI Semibold", 15f), Margin = new Padding(0, 0, 0, S(6))
            };
            int introRow = AddRow();
            rows.Controls.Add(intro, 0, introRow);
            rows.SetColumnSpan(intro, 3);
            var subtitle = Description("Choose how NightShift runs jobs and shares your PC with games.");
            subtitle.Margin = new Padding(0, 0, 0, S(26));
            rows.Controls.Add(subtitle, 0, AddRow());
            rows.SetColumnSpan(subtitle, 3);

            AddSetting("\uE7E8", "Keep the PC awake", "Prevent sleep while the queue is active.", awake);
            AddSetting("\uE895", "Retry failed jobs", "Run a failed job one more time before moving on.", retry);
            AddSetting("\uE823", "Resume delay", "Seconds to wait after the last game closes.", Input(delay, 32));
            AddSetting("\uE756", "PowerShell program", "Use powershell.exe for Windows PowerShell or pwsh.exe for PowerShell 7.",
                field: Input(powerShell, 34));
            AddSetting("\uE7FC", "Games", "Pause when a listed process is running. Use one name or wildcard per line, such as FortniteClient*.",
                field: Input(games, 58));
            AddSetting("\uE711", "Close before each job", "Enter a process name, path, or command-line wildcard per line.",
                field: Input(closeBefore, 58));

            Section("Run hours and GPU breaks");                                                  // feature: quiet hours / GPU break
            AddSetting("\uE823", "Only run during set hours", "Outside these hours a running job is paused, and it carries on when they start again. 24-hour times; 23:00 to 09:00 runs overnight.", hoursOn,
                field: Pair("From", Input(runFrom, 32), "until", Input(runUntil, 32)));
            AddSetting("\uE916", "GPU break", "After this many hours of jobs in a row, rest the GPU between jobs. 0 hours = never.",
                field: Pair("Hours of jobs", Input(restAfter, 32), "then rest (minutes)", Input(restFor, 32)));
            AddSetting("", "Thermal guard", "Pause the queue while the GPU stays too hot, and carry on once it has cooled. The running job restarts, as after a game. Needs a driver that reports temperature (see the GPU panel).", thermalOn,
                field: Pair("Pause at (°C)", Input(thermalPause, 32), "resume at (°C)", Input(thermalResume, 32)));
            AddSetting("", "Ignore short spikes", "The GPU must stay at or over the pause temperature this many seconds first.",
                field: Pair("Seconds", Input(thermalHot, 32), "", new Label { AutoSize = true }));

            Section("Alerts");                                                                    // feature: alerts
            AddSetting("\uEA8F", "Windows notifications", "Show a pop-up notification for the alerts switched on below.", popup);
            AddSetting("\uE930", "When a job finishes", "Includes the check result if the job has a check command.", onDone);
            AddSetting("\uE783", "When something fails", "A job fails, its check fails, or the GPU looks stuck.", onFail);
            AddSetting("\uE8FD", "When the queue is done or paused", "The queue finished, or paused after a job you marked.", onQueue);
            AddSetting("\uE823", "Morning report", "Send a summary when the night run ends (at the time below, or when the queue finishes, run hours end, or you pause with nothing left).", morningReport,
                field: Pair("At (24-hour)", Input(morningReportAt, 32), "", new Label { AutoSize = true }));
            AddSetting("\uE8BD", "Discord webhook", "Paste a webhook URL to post alerts to a Discord channel. Leave empty for off. Keep it private: anyone with it can post.",
                field: Input(discord, 34));
            AddSetting("\uE8EA", "ntfy topic", "Sends alerts to the ntfy phone app. Pick a long, hard-to-guess topic name (anyone who knows it can read them). Empty = off.",
                field: Pair("Topic", Input(ntfyTopic, 32), "server", Input(ntfyServer, 32)));
            var test = new DesktopButton { Text = "Test alerts", AccessibleName = "Test alerts" };
            test.Click += (s, e) => TestAlertRequested?.Invoke(this, EventArgs.Empty);
            AddSetting("\uE9D9", "Try it", "Shows a test notification, then shows what would be posted to Discord and ntfy and asks before sending. Uses the boxes as typed here.", test);

            Section("The graphics card");                                                        // feature: other GPU users + idle warning
            AddSetting("\uE7F4", "Warn about other GPU users", "Before each job, list other programs holding a lot of GPU memory (for example a second copy of your render app left open).", warnGpu);
            AddSetting("\uE950", "Counts as a GPU user from (MB)", "Programs holding less GPU memory than this are ignored.", Input(gpuMinMB, 32));
            AddSetting("\uE711", "Close these GPU users", "Before each job, close programs that hold GPU memory AND match a line here (name, path or command-line wildcard, e.g. *wgp.py*). NightShift's own jobs are never closed.",
                field: Input(closeGpu, 58));
            AddSetting("\uE9F5", "Idle GPU warning (minutes)", "Warn if a job runs but the GPU stays under 5% this long (stuck, or still loading). 0 = off.", Input(idleMinutes, 32));

            Section("Stall recovery and disk space");                                                // feature: auto-recover stalled jobs + disk guard
            AddSetting("\uE9F5", "Auto-recover stalled jobs (minutes)", "If a job produces no log output for this long while the GPU is under 5%, kill and retry it. 0 = off.", Input(stallMinutes, 32));
            AddSetting("\uE8A5", "Minimum free disk space (GB)", "Before starting a job, pause the queue if the job's working folder has less free space. 0 = off.", Input(minFreeGB, 32));

            Section("Graceful pause");                                                               // feature: let the current step finish before pausing
            AddSetting("\uE895", "Graceful pause", "Pause lets the current step finish (detected by progress advance) before stopping the job.", gracefulPause);
            AddSetting("\uE823", "Max wait for progress (minutes)", "If the job has no progress pattern or the step doesn't advance this long, fall back to immediate stop. 0 = wait forever.", Input(gracefulPauseMaxMinutes, 32));

            Section("Starting with Windows");                                                    // feature: start with Windows
            AddSetting("\uE7E8", "Start with Windows", "Open NightShift minimized when you sign in.", startup);
            AddSetting("\uE768", "Resume the queue at startup", "One minute after Windows starts it, run the queue if jobs are left.", resumeStartup);

            Section("Auto-update");                                                   // feature: check for app updates
            AddSetting("\uE8A5", "Check for updates", "Automatically check for new NightShift versions once a day.", checkUpdates,
                field: checkNowBtn);

            Section("FFmpeg");                                                        // feature: trim & export
            AddSetting("\uE756", "FFmpeg path", "Leave empty to use bundled FFmpeg or search PATH. Used by Trim & Export and Clipper.",
                field: Input(ffmpegPath, 34));
            Section("Clipper");
#if PRO
            AddSetting("\uE898", "Auto-post to Reels", "Publish only the clips you copy into the to-reels folder to Instagram and your Facebook Page, best score first. Staged clips wait for you. Waits for games. Set up metapost.json first.", autoPost);
            AddSetting("\uE898", "Post to YouTube Shorts", "Upload only the clips you copy into the to-shorts folder to your YouTube channel, best score first. The first line of the clip's .txt is the title. Waits for games. Put your Google app's client ID and secret in youtube.json, then Connect and sign in in your browser.", postShorts,
                field: ConnectRow(connectYouTube, PostTarget.Shorts, "YouTube"));
            AddSetting("\uE898", "Send to TikTok drafts", "Send only the clips you copy into the to-tiktok folder to your TikTok inbox as drafts, best score first. Open TikTok to add the caption and post. TikTok holds up to 5 waiting drafts a day. Put your TikTok app's client key and secret in tiktok.json, then Connect.", postTikTok,
                field: ConnectRow(connectTikTok, PostTarget.TikTok, "TikTok"));
            AddSetting("\uE7F8", "Keep live footage for edits", "Keep each live clip's raw footage so you can trim it or change its layout on the Clips page. Uses roughly 50\u2013150 MB per clip. Deleting a clip deletes its footage too.", keepFootage);
            AddSetting("\uE8A3", "Zoom in when the streamer yells", "Live clips punch in on the streamer for a moment each time they yell, scream or laugh loudly. On by default. Applies to new clips.", zoomOnYells);
            AddSetting("\uE7C5", "Follow the action", "In the split layout, the gameplay half slides toward where the action is instead of always showing the middle. It stays centred when it can't tell. On by default. Applies to new clips.", followAction);
#endif
            AddSetting("\uE756", "Python path", "Leave empty to use bundled Python when available, or enter the path to a Python with the Clipper packages installed.",
                field: Input(pythonPath, 34));
            AddSetting("\uE756", "Ollama model", "Local model used when a Clipper job has Use AI enabled.",
                field: Input(ollamaModel, 34));
            captionStyle.Items.AddRange(Config.CaptionStyles);
            AddSetting("\uE8D2", "Caption style", "bold: white, word by word (the original). yellow: the word being said turns yellow. boxed: on a dark box. clean: smaller and plain. off: no captions. Applies to new clips.", captionStyle);
            captionPosition.Items.AddRange(Config.CaptionPositions);
            AddSetting("\uE8D2", "Caption position", "auto puts captions where each layout has room. Top, middle or bottom puts them there in every layout.", captionPosition);
            AddSetting("\uE8D2", "Highlight words", "Comma-separated words coloured when they're said, such as the streamer's catchphrases. Words in CAPS and big reactions like insane or clutch get coloured too, except in the plain bold style with this box empty.",
                field: Input(captionKeywords, 34));
            AddSetting("\uE8D2", "Hook banner", "A short line across the top of each clip for the first 2.5 seconds. On by default. Re-cut can change or clear it.", hookBanner);
            translateTo.Items.AddRange(Config.TranslateLanguages);
            AddSetting("\uE8C1", "Also make a copy in", "Makes a second copy of each new clip with its captions, hook and post text in this language, saved in the clips folder under the language's name. Needs Use AI on the job. Off by default.", translateTo);

            Section(Edition.Name);                                                              // open core: Live watch and auto-post
            var proButton = new DesktopButton { Text = Edition.IsPro ? "License" : "Get Pro", AccessibleName = Edition.IsPro ? "NightShift Pro license" : "Get NightShift Pro" };
#if PRO
            proButton.Click += (s, e) => ProLicense.ShowLicense(FindForm());
            AddSetting("", "NightShift Pro", "Live watch, Top clips and auto-post. Everything is free for " + Edition.TrialDays + " days, with no key or card; then " + Edition.ProPrice + ". See your trial or enter your Gumroad license key.", proButton);
#else
            proButton.Click += (s, e) => Edition.ShowProOffer(FindForm(), "Live watch, Top clips and auto-post", Edition.LiveWatchPitch + " " + Edition.ReelsPitch);
            AddSetting("", "NightShift Pro", "Adds Live watch, Top clips and auto-post for " + Edition.ProPrice + ", free for the first " + Edition.TrialDays + " days. The rest of NightShift stays free and open source.", proButton);
#endif

            var setupAgainBtn = new DesktopButton { Text = "Run setup again", AccessibleName = "Run the first-time setup wizard again" };
            setupAgainBtn.Click += (s, e) => SetupAgainRequested?.Invoke(this, EventArgs.Empty);
            AddSetting("", "First-run setup", "Re-run the setup wizard to check components and install missing tools.", setupAgainBtn);

            Section("Appearance");                                                        // feature: theme
            theme.Items.AddRange(new object[] { "System", "Light", "Dark" });
            theme.SelectedIndexChanged += (s, e) => DesktopStyle.SetTheme((ThemeMode)theme.SelectedIndex);
            AddSetting("\uE790", "Theme", "System follows Windows; Light and Dark override it.", theme);

            var actions = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill,
                Margin = new Padding(0, S(6), 0, 0), WrapContents = false
            };
            var save = new DesktopButton { Text = "Save settings", Style = ButtonStyle.Primary, Size = new Size(S(119), S(36)), Margin = Padding.Empty };
            var cancel = new DesktopButton { Text = "Cancel", Size = new Size(S(80), S(36)), Margin = new Padding(0, 0, S(8), 0) };
            save.Click += (s, e) => SaveRequested?.Invoke(this, EventArgs.Empty);
            cancel.Click += (s, e) => CancelRequested?.Invoke(this, EventArgs.Empty);
            actions.Controls.Add(save);
            actions.Controls.Add(cancel);
            rows.Controls.Add(actions, 1, AddRow());
            rows.SetColumnSpan(actions, 2);

            viewport.ClientSizeChanged += (s, e) => PositionRows();
            // The rows are first laid out narrow (very tall), then shrink once the page has its real width. The
            // scroll range doesn't follow on its own, which left thousands of pixels of empty page below Save.
            rows.SizeChanged += (s, e) => { if (viewport.IsHandleCreated) viewport.BeginInvoke(new Action(() => viewport.PerformLayout())); };
            PositionRows();
        }

        int S(int size) => scale(size);

        int AddRow()
        {
            rows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return rows.RowCount++;
        }

        Label Description(string text)
        {
            var label = new Label { Text = text, AutoSize = true, ForeColor = DesktopStyle.Current.Muted, Margin = new Padding(0, S(4), 0, 0) };
            descriptions.Add(label);
            return label;
        }

        void AddSetting(string glyph, string title, string help, Control action = null, Control field = null)
        {
            int row = AddRow();
            rows.Controls.Add(new Label
            {
                Text = glyph, Font = new Font("Segoe MDL2 Assets", 13f), AutoSize = true,
                ForeColor = DesktopStyle.Current.Ink, Margin = new Padding(0, S(2), 0, 0), AccessibleName = title
            }, 0, row);
            var text = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, field == null ? S(18) : S(8))
            };
            text.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = DesktopStyle.Current.Ink, Margin = Padding.Empty });
            text.Controls.Add(Description(help));
            rows.Controls.Add(text, 1, row);
            if (action == null) rows.SetColumnSpan(text, 2);
            else
            {
                action.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                action.Margin = Padding.Empty;
                action.Size = new Size(S(action is DesktopSwitch ? 42 : 110), S(32));
                rows.Controls.Add(action, 2, row);
            }
            if (field != null)
            {
                field.Dock = DockStyle.Fill;
                field.Margin = new Padding(0, 0, 0, S(18));
                rows.Controls.Add(field, 1, AddRow());
                rows.SetColumnSpan(field, 2);
            }
        }

        void Section(string title)                                                               // a heading between groups of settings
        {
            var label = new Label { Text = title, AutoSize = true, ForeColor = DesktopStyle.Current.Ink, Font = new Font("Segoe UI Semibold", 12f), Margin = new Padding(0, S(14), 0, S(12)) };
            int row = AddRow();
            rows.Controls.Add(label, 0, row);
            rows.SetColumnSpan(label, 3);
        }

        Control Pair(string label1, Control box1, string label2, Control box2)                  // two small boxes on one line, e.g. From [23:00] until [09:00]
        {
            var line = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Height = S(34) };
            foreach (var part in new[] { (label1, box1), (label2, box2) })
            {
                line.Controls.Add(new Label { Text = part.Item1, AutoSize = true, ForeColor = DesktopStyle.Current.Muted, Margin = new Padding(0, S(8), S(8), 0) });  // the label
                part.Item2.Width = S(part.Item1.Length > 10 ? 110 : 150);                       // the box
                part.Item2.Margin = new Padding(0, 0, S(18), 0);
                line.Controls.Add(part.Item2);
            }
            return line;
        }

        Panel Input(Control field, int height)
        {
            if (field is TextBox textBox) textBox.BorderStyle = BorderStyle.None;
            if (field is NumericUpDown numeric) numeric.BorderStyle = BorderStyle.None;
            var frame = new Panel { Height = S(height), BackColor = DesktopStyle.Current.Line, Padding = new Padding(1) };
            var interior = new Panel { BackColor = DesktopStyle.Current.Surface, Dock = DockStyle.Fill, Padding = new Padding(S(9), S(6), S(8), S(5)) };
            inputs.Add((frame, interior, field));
            ThemeInput(frame, interior, field);
            if (field is TextBox || field is NumericUpDown) DesktopStyle.FollowThemeNatively(field);  // dark scrollbars / spin buttons
            field.Dock = DockStyle.Fill;
            interior.Controls.Add(field);
            frame.Controls.Add(interior);
            return frame;
        }

        void PositionRows()
        {
            int width = Math.Min(S(770), Math.Max(S(320), viewport.ClientSize.Width - S(64) - SystemInformation.VerticalScrollBarWidth));
            rows.SuspendLayout();
            rows.MinimumSize = new Size(width, 0);
            rows.MaximumSize = new Size(width, 0);
            foreach (var label in descriptions) label.MaximumSize = new Size(width - S(174), 0);
            rows.Left = Math.Max(S(20), (viewport.ClientSize.Width - width) / 2);
            rows.ResumeLayout();
        }

        public void LoadFrom(Config cfg)
        {
            this.cfg = cfg;
            if (!string.IsNullOrWhiteSpace(cfg.FilePath)) configFolder = Path.GetDirectoryName(cfg.FilePath);
            awake.Checked = cfg.KeepAwake;
            retry.Checked = cfg.RetryOnce;
#if PRO
            autoPost.Checked = cfg.AutoPostReels;
            keepFootage.Checked = cfg.KeepLiveFootage;
            zoomOnYells.Checked = cfg.ZoomOnYells;
            followAction.Checked = cfg.FollowAction;
            postShorts.Checked = cfg.AutoPostShorts;
            postTikTok.Checked = cfg.AutoPostTikTok;
            connectYouTube.Text = PostConnect.IsConnected(cfg, PostTarget.Shorts) ? "Reconnect" : "Connect";
            connectTikTok.Text = PostConnect.IsConnected(cfg, PostTarget.TikTok) ? "Reconnect" : "Connect";
#endif
            delay.Value = Math.Clamp(cfg.ResumeDelaySeconds, 0, 3600);
            powerShell.Text = cfg.PowerShell;
            games.Lines = cfg.Games.ToArray();
            closeBefore.Lines = cfg.CloseBeforeJob.ToArray();
            hoursOn.Checked = cfg.RunHoursOn;                                     // run hours and breaks
            runFrom.Text = cfg.RunFrom;
            runUntil.Text = cfg.RunUntil;
            restAfter.Value = (decimal)Math.Clamp(cfg.RestAfterHours, 0, 48);
            restFor.Value = Math.Clamp(cfg.RestMinutes, 1, 600);
            thermalOn.Checked = cfg.ThermalGuardOn;                               // thermal guard
            thermalPause.Value = Math.Clamp(cfg.ThermalPauseC, 40, 110);
            thermalResume.Value = Math.Clamp(cfg.ThermalResumeC, 40, 110);
            thermalHot.Value = Math.Clamp(cfg.ThermalHotSeconds, 0, 3600);
            popup.Checked = cfg.AlertPopup;                                       // alerts
            onDone.Checked = cfg.AlertOnJobDone;
            onFail.Checked = cfg.AlertOnJobFailed;
            onQueue.Checked = cfg.AlertOnQueueDone;
            morningReport.Checked = cfg.AlertMorningReport;
            morningReportAt.Text = cfg.MorningReportAt;
            discord.Text = cfg.DiscordWebhook;
            ntfyTopic.Text = cfg.NtfyTopic;
            ntfyServer.Text = cfg.NtfyServer;
            warnGpu.Checked = cfg.WarnGpuUsers;                                   // the graphics card
            gpuMinMB.Value = Math.Clamp(cfg.GpuUserMinMB, 0, 100000);
            closeGpu.Lines = cfg.CloseGpuUsers.ToArray();
            idleMinutes.Value = Math.Clamp(cfg.GpuIdleWarnMinutes, 0, 600);
            stallMinutes.Value = Math.Clamp(cfg.StallKillMinutes, 0, 600);        // stall recovery
            minFreeGB.Value = (decimal)Math.Clamp(cfg.MinFreeGB, 0, 10000);       // disk space guard
            gracefulPause.Checked = cfg.GracefulPause;                            // graceful pause
            gracefulPauseMaxMinutes.Value = Math.Clamp(cfg.GracefulPauseMaxMinutes, 0, 600);
            startup.Checked = cfg.StartWithWindows;                               // starting with Windows
            resumeStartup.Checked = cfg.ResumeOnStartup;
            checkUpdates.Checked = cfg.CheckForUpdates;                         // auto-update
            checkNowBtn.Click += (s, e) => CheckForUpdatesClicked();
            ffmpegPath.Text = cfg.FfmpegPath;                                     // FFmpeg
            pythonPath.Text = cfg.PythonPath;
            ollamaModel.Text = cfg.OllamaModel;
            captionStyle.SelectedIndex = Math.Max(0, Array.IndexOf(Config.CaptionStyles, cfg.CaptionStyle));
            captionPosition.SelectedIndex = Math.Max(0, Array.IndexOf(Config.CaptionPositions, cfg.CaptionPosition));
            translateTo.SelectedIndex = Math.Max(0, Array.IndexOf(Config.TranslateLanguages, cfg.TranslateTo));
            captionKeywords.Text = cfg.CaptionKeywords;
            hookBanner.Checked = cfg.HookBanner;
            theme.SelectedIndex = (int)cfg.Theme;                                 // theme
        }

        /// Checks the boxes before saving. Returns a problem to show, or null if all is fine.
        public string Problem()
        {
            if (hoursOn.Checked && (Config.ParseClock(runFrom.Text) == null || Config.ParseClock(runUntil.Text) == null))
                return "Run hours need two times like 23:00 and 09:00.";
            if (!Config.ThermalLimitsOk((int)thermalPause.Value, (int)thermalResume.Value))
                return "The thermal guard must resume at a lower temperature than it pauses at.";
            if (morningReportAt.Text.Trim() != "" && Config.ParseClock(morningReportAt.Text) == null)
                return "The morning report time needs a 24-hour time like 08:00, or leave it empty.";
            foreach (var url in new[] { discord.Text.Trim(), ntfyServer.Text.Trim() })
                if (url != "" && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http")))
                    return "This isn't a web address: " + url;
            if (ollamaModel.Text.Trim() != "" && !ClipperTemplate.ValidModel(ollamaModel.Text.Trim()))
                return "Enter an Ollama model name such as llama3.1 or llama3.1:8b.";
            return Config.PythonPathProblem(pythonPath.Text, configFolder);
        }

        public void ApplyTo(Config cfg)
        {
            cfg.KeepAwake = awake.Checked;
            cfg.RetryOnce = retry.Checked;
#if PRO
            cfg.AutoPostReels = autoPost.Checked;
            cfg.KeepLiveFootage = keepFootage.Checked;
            cfg.ZoomOnYells = zoomOnYells.Checked;
            cfg.FollowAction = followAction.Checked;
            cfg.AutoPostShorts = postShorts.Checked;
            cfg.AutoPostTikTok = postTikTok.Checked;
#endif
            cfg.ResumeDelaySeconds = (int)delay.Value;
            cfg.PowerShell = string.IsNullOrWhiteSpace(powerShell.Text) ? "powershell.exe" : powerShell.Text.Trim();
            cfg.Games = ParseLines(games);
            cfg.CloseBeforeJob = ParseLines(closeBefore);
            cfg.RunHoursOn = hoursOn.Checked;                                     // run hours and breaks
            cfg.RunFrom = runFrom.Text.Trim();
            cfg.RunUntil = runUntil.Text.Trim();
            cfg.RestAfterHours = (double)restAfter.Value;
            cfg.RestMinutes = (int)restFor.Value;
            cfg.ThermalGuardOn = thermalOn.Checked;                               // thermal guard
            cfg.ThermalPauseC = (int)thermalPause.Value;
            cfg.ThermalResumeC = (int)thermalResume.Value;
            cfg.ThermalHotSeconds = (int)thermalHot.Value;
            ApplyAlertsTo(cfg);                                                   // alerts
            cfg.WarnGpuUsers = warnGpu.Checked;                                   // the graphics card
            cfg.GpuUserMinMB = (int)gpuMinMB.Value;
            cfg.CloseGpuUsers = ParseLines(closeGpu);
            cfg.GpuIdleWarnMinutes = (int)idleMinutes.Value;
            cfg.StallKillMinutes = (int)stallMinutes.Value;                       // stall recovery
            cfg.MinFreeGB = (double)minFreeGB.Value;                              // disk space guard
            cfg.GracefulPause = gracefulPause.Checked;                            // graceful pause
            cfg.GracefulPauseMaxMinutes = (int)gracefulPauseMaxMinutes.Value;
            cfg.StartWithWindows = startup.Checked;                               // starting with Windows
            cfg.ResumeOnStartup = resumeStartup.Checked;
            cfg.CheckForUpdates = checkUpdates.Checked;                         // auto-update
            cfg.FfmpegPath = ffmpegPath.Text.Trim();                              // FFmpeg
            cfg.PythonPath = string.IsNullOrWhiteSpace(pythonPath.Text) ? Config.DefaultPython : pythonPath.Text.Trim();
            cfg.OllamaModel = string.IsNullOrWhiteSpace(ollamaModel.Text) ? Config.DefaultOllamaModel : ollamaModel.Text.Trim();
            cfg.CaptionStyle = Config.CaptionStyles[Math.Max(0, captionStyle.SelectedIndex)];
            cfg.CaptionPosition = Config.CaptionPositions[Math.Max(0, captionPosition.SelectedIndex)];
            cfg.TranslateTo = Config.TranslateLanguages[Math.Max(0, translateTo.SelectedIndex)];
            cfg.CaptionKeywords = captionKeywords.Text.Trim();
            cfg.HookBanner = hookBanner.Checked;
            cfg.Theme = (ThemeMode)theme.SelectedIndex;                           // theme
        }

#if PRO
        /// The Connect button under a posting switch: sign-in happens in your browser, on Google's or TikTok's own page.
        Control ConnectRow(DesktopButton button, PostTarget target, string name)
        {
            button.Size = new Size(S(110), S(32));
            button.Margin = Padding.Empty;
            button.Click += async (s, e) =>
            {
                if (cfg == null) return;
                button.Enabled = false;
                button.Text = "Waiting…";
                (bool Ok, string Message) result;
                try { result = await PostConnect.ConnectAsync(cfg, target); }
                catch (Exception ex) { result = (false, ex.Message); }
                if (IsDisposed) return;
                button.Enabled = true;
                button.Text = PostConnect.IsConnected(cfg, target) ? "Reconnect" : "Connect";
                string setup = PostConnect.SetupPath(cfg, target);
                if (result.Ok || !File.Exists(setup) || PostConnect.IsConnected(cfg, target))
                    DesktopMessage.Show(FindForm(), result.Message, "Connect " + name);
                else if (DesktopMessage.Show(FindForm(), result.Message + "\n\nOpen " + target.SetupFile + " in Notepad?", "Connect " + name,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    var notepad = new System.Diagnostics.ProcessStartInfo("notepad.exe") { UseShellExecute = false };
                    notepad.ArgumentList.Add(setup);
                    try { System.Diagnostics.Process.Start(notepad)?.Dispose(); } catch (Exception ex) { DesktopMessage.Show(FindForm(), ex.Message, "NightShift"); }
                }
            };
            var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
            row.Controls.Add(button);
            return row;
        }
#endif

        async void CheckForUpdatesClicked()
        {
            checkNowBtn.Enabled = false;
            var result = await UpdateChecker.CheckNowAsync(cfg);
            checkNowBtn.Enabled = true;
            if (result.Error != "")
            {
                DesktopMessage.Show(FindForm(), "Update check failed: " + result.Error, "NightShift");
            }
            else if (result.UpdateAvailable)
            {
                var manifest = result.Manifest;
                var asset = manifest.ForCurrentEdition();
                var msg = "NightShift " + manifest.Version + " is ready.\n\n" + manifest.Notes + "\n\nUpdate now?";
                if (DesktopMessage.Show(FindForm(), msg, "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    UpdateChecker.RequestInstall(asset, FindForm());
                }
            }
            else
            {
                DesktopMessage.Show(FindForm(), "You're on the latest version.", "NightShift");
            }
        }

        /// Copies just the alert boxes (the "Test alerts" button uses this on a throwaway copy of the settings).
        public void ApplyAlertsTo(Config cfg)
        {
            cfg.AlertPopup = popup.Checked;
            cfg.AlertOnJobDone = onDone.Checked;
            cfg.AlertOnJobFailed = onFail.Checked;
            cfg.AlertOnQueueDone = onQueue.Checked;
            cfg.AlertMorningReport = morningReport.Checked;
            cfg.MorningReportAt = morningReportAt.Text.Trim();
            cfg.DiscordWebhook = discord.Text.Trim();
            cfg.NtfyTopic = ntfyTopic.Text.Trim();
            cfg.NtfyServer = string.IsNullOrWhiteSpace(ntfyServer.Text) ? "https://ntfy.sh" : ntfyServer.Text.Trim();
        }

        static List<string> ParseLines(TextBox field) => field.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToList();

        readonly List<(Panel frame, Panel interior, Control field)> inputs = new List<(Panel, Panel, Control)>();  // every framed box, for theme changes

        static void ThemeInput(Panel frame, Panel interior, Control field)  // light: white boxes as before; dark: slightly raised boxes
        {
            var p = DesktopStyle.Current;
            Color back = DesktopStyle.CurrentMode == ThemeMode.Dark ? p.TextBoxBack : p.Surface;
            frame.BackColor = p.Line;
            interior.BackColor = back;
            field.BackColor = back;
            field.ForeColor = p.TextBoxFore;
        }

        void OnThemeChanged()
        {
            if (InvokeRequired) { BeginInvoke(new Action(OnThemeChanged)); return; }
            var p = DesktopStyle.Current;
            BackColor = p.Surface;
            viewport.BackColor = p.Surface;
            foreach (var (frame, interior, field) in inputs) ThemeInput(frame, interior, field);
            foreach (var combo in new[] { theme, captionStyle, captionPosition, translateTo })
            {
                combo.BackColor = p.ComboBoxBack;
                combo.ForeColor = p.ComboBoxFore;
            }
            foreach (var label in descriptions) label.ForeColor = p.Muted;
            foreach (Control c in rows.Controls)
            {
                if (c is Label lbl && c.Parent == rows) lbl.ForeColor = p.Ink;
                if (c is FlowLayoutPanel flp)
                {
                    foreach (Control fc in flp.Controls)
                    {
                        if (fc is Label flbl) flbl.ForeColor = p.Ink;
                    }
                }
            }
            foreach (Control c in Controls)
            {
                if (c is DesktopButton db) db.Invalidate();
                if (c is DesktopSwitch ds) ds.Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DesktopStyle.ThemeChanged -= OnThemeChanged;
            base.Dispose(disposing);
        }
    }
}
