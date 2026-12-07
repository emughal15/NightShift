using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
        readonly DesktopSwitch twoPov = new DesktopSwitch { AccessibleName = "Make two-POV clips" };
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
        readonly DesktopSwitch clipAlerts = new DesktopSwitch { AccessibleName = "Alert when a good clip is made" };
        readonly NumericUpDown clipAlertMin = new DesktopNumber
        {
            AccessibleName = "Lowest clip score for an alert", Minimum = 2, Maximum = 5, DecimalPlaces = 1, Increment = 0.5m, Value = 3
        };
        bool clipAlertsChosen;                                  // set by hand (else it follows whether Discord or ntfy is set)
        bool loading;                                           // LoadFrom is filling the boxes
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
        // Get help
        readonly DesktopButton helpFile = new DesktopButton { Text = "Make file", AccessibleName = "Make a help file" };
        readonly DesktopButton emailSupport = new DesktopButton { Text = "Email", AccessibleName = "Email support" };
        // FFmpeg
        readonly TextBox ffmpegPath = new TextBox { AccessibleName = "FFmpeg path" };
        readonly TextBox pythonPath = new TextBox { AccessibleName = "Python path" };
        readonly TextBox ollamaModel = new TextBox { AccessibleName = "Ollama model" };
        readonly ComboBox captionStyle = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Caption style" };
        readonly ComboBox captionPosition = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Caption position" };
        readonly ComboBox translateTo = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Also make a copy in" };
        readonly TextBox captionKeywords = new TextBox { AccessibleName = "Caption highlight words" };
        readonly DesktopSwitch hookBanner = new DesktopSwitch { AccessibleName = "Hook banner" };
        readonly DesktopSwitch makeCovers = new DesktopSwitch { AccessibleName = "Make covers" };
        // Clip hotkey (Live watch): a box that records the keys pressed in it
        readonly TextBox clipHotkey = new TextBox { AccessibleName = "Clip hotkey", ReadOnly = true, ShortcutsEnabled = false };
        readonly DesktopButton clearHotkey = new DesktopButton { Text = "Clear", AccessibleName = "Turn the clip hotkey off" };
        readonly Label hotkeyNote = new Label { AutoSize = true, Text = "" };
        string hotkey = LiveHotkey.Default;                     // what Save keeps ("" = off)
        // Storage
        readonly Label storageUse = new Label { AutoSize = true, Text = "" };
        readonly DesktopSwitch cleanFootage = new DesktopSwitch { AccessibleName = "Delete old re-cut footage" };
        readonly NumericUpDown cleanDays = new DesktopNumber { AccessibleName = "Delete re-cut footage older than this many days", Minimum = 3, Maximum = 90, Value = 14 };
        readonly DesktopButton cleanNow = new DesktopButton { Text = "Clean up now", AccessibleName = "Clean up re-cut footage now" };
        readonly TextBox brandChannel = new TextBox { AccessibleName = "Branding channel" };
        readonly TextBox brandLogo = new TextBox { AccessibleName = "Logo image" };
        readonly ComboBox brandCorner = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Logo corner" };
        readonly NumericUpDown brandSize = new DesktopNumber { AccessibleName = "Logo size percent", Minimum = 5, Maximum = 25, Value = 12 };
        readonly NumericUpDown brandOpacity = new DesktopNumber { AccessibleName = "Logo opacity percent", Minimum = 20, Maximum = 100, Value = 80 };
        readonly TextBox brandWatermark = new TextBox { AccessibleName = "Watermark text" };
        readonly TextBox brandEndCard = new TextBox { AccessibleName = "End card line" };
        readonly DesktopButton brandBrowse = new DesktopButton { Text = "Browse", AccessibleName = "Choose logo image" };
        readonly DesktopButton brandPreviewBtn = new DesktopButton { Text = "Preview", AccessibleName = "Preview branding" };
        readonly PictureBox brandPicture = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
        readonly Label brandStatus = new Label { AutoSize = true, Text = "" };
        Dictionary<string, ChannelBrand> brandDraft = new Dictionary<string, ChannelBrand>(StringComparer.OrdinalIgnoreCase);
        string brandShown = "";
        bool loadingBrand;
        string configFolder = AppInfo.IsPackaged ? AppInfo.DataFolder : AppContext.BaseDirectory;
        readonly ComboBox theme = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "Theme" };
        Config cfg;
        Label proHeading;
#if PRO && !PRO_OWNER
        Label proHelp;
#endif
#if PRO && !PRO_OWNER
        TextBox proKey;
        Label proKeyMessage;
        bool? proKeyOk;
#endif

        public event EventHandler SaveRequested;
        public event EventHandler CancelRequested;
        public event EventHandler TestAlertRequested;           // the "Test alerts" button (the main window shows the preview)
        public event EventHandler SetupAgainRequested;          // "Run setup again" button
        public event EventHandler CleanupRequested;             // Storage > "Clean up now" (the main window knows what is running)

        /// The days in the Storage box, saved or not ("Clean up now" uses what is typed).
        public int CleanupDays => (int)cleanDays.Value;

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
            clipAlerts.CheckedChanged += (s, e) => { if (!loading) clipAlertsChosen = true; };
            AddSetting("\uE714", "When a good clip is made", "Live watch, Top clips or a clip job made a clip scoring at least this. Three or more in a minute come as one message, and Discord gets the clip's cover picture (never the video). Clicking the pop-up opens the clip. On once Discord or ntfy is set.", clipAlerts,
                field: Pair("Score at least", Input(clipAlertMin, 32), "", new Label { AutoSize = true }));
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

            if (!AppInfo.IsPackaged)                                                  // the Store updates the app; the portable updater stays off
            {
                Section("Auto-update");
                AddSetting("\uE8A5", "Check for updates", "Automatically check for new NightShift versions once a day.", checkUpdates,
                    field: checkNowBtn);
                checkNowBtn.Click += (s, e) => CheckForUpdatesClicked();   // once: LoadFrom runs each time Settings opens
            }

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
            AddSetting("\uE8B8", "Make two-POV clips", "When two or three channels in one Live watch react to the same moment, also make one stacked clip. Off by default. One-channel jobs are unchanged.", twoPov);
            AddSetting("\uE765", "Clip hotkey", "While Live watch runs, press this anywhere (even in a game) to clip the last moments, whatever the chat is doing. Click the box and press the keys; Clear turns it off. Two presses within 10 seconds make one clip.", clearHotkey,
                field: HotkeyRow());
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
            AddSetting("\uE91B", "Make covers", "A 1080x1920 cover picture next to each new clip: its sharpest, most expressive frame with the hook big across the top. Auto-post uses it as the YouTube Shorts thumbnail. The Cover button on a clip picks another frame. On by default.", makeCovers);
            translateTo.Items.AddRange(Config.TranslateLanguages);
            AddSetting("\uE8C1", "Also make a copy in", "Makes a second copy of each new clip with its captions, hook and post text in this language, saved in the clips folder under the language's name. Needs Use AI on the job. Off by default.", translateTo);

            Section("Branding");
            brandCorner.Items.AddRange(ChannelBrand.Corners);
            brandCorner.MinimumSize = new Size(S(160), S(28));
            brandChannel.Leave += OnChannelCommitted;
            brandBrowse.Click += (s, e) =>
            {
                using var dialog = new OpenFileDialog { Filter = "PNG image|*.png", CheckFileExists = true, Title = "Logo image" };
                if (dialog.ShowDialog(this) == DialogResult.OK) brandLogo.Text = dialog.FileName;
            };
            brandPreviewBtn.Click += async (s, e) => await PreviewBranding();
            AddSetting("\uE8B9", "Channel branding", "A PNG logo or an @handle on new clips for one channel, and an optional 1.5 second end card on a blurred last frame. Off until you set it. The logo is drawn after the captions and stays out of the TikTok and Reels buttons.",
                field: BrandingFields());

            Section("Storage");
            AddSetting("\uEDA2", "Clips folder", "What the clips folder holds. Footage is kept so a clip can be trimmed or re-laid-out later.",
                field: storageUse);
            AddSetting("\uE74D", "Delete old re-cut footage", "Moves footage kept for re-cuts (a video's source.mp4 and live moments) to the Recycle Bin once it's older than this. Finished clips, covers and post text are never touched, nor a run that is running or has a clip waiting in to-upload, to-reels, to-shorts or to-tiktok. Checked at startup and once a day. Off by default.", cleanFootage,
                field: Pair("Older than (days)", Input(cleanDays, 32), "", new Label { AutoSize = true }));
            cleanNow.Click += (s, e) => CleanupRequested?.Invoke(this, EventArgs.Empty);
            AddSetting("\uE74D", "Clean up now", "Shows what would go, using the days above, and asks first. Old clips' trim and re-layout buttons stop working once their footage is gone.", cleanNow);

            Section(Edition.Name);                                                              // open core: Live watch and auto-post
#if PRO_OWNER
            AddSetting("\uE8D7", "NightShift Pro", "NightShift Pro is unlocked on this PC.");
#elif PRO
            var proRow = ProKeyRow();
            AddSetting("\uE8D7", "NightShift Pro", ProHelp(), field: proRow);
            proRow.Dock = DockStyle.Top;                                 // keep the key row its own height
            proHelp = descriptions.Count > 0 ? descriptions[^1] : null;
#else
            var proButton = new DesktopButton { Text = "Get Pro", AccessibleName = "Get NightShift Pro" };
            proButton.Click += (s, e) => Edition.ShowProOffer(FindForm(), "Live watch, Top clips and auto-post", Edition.LiveWatchPitch + " " + Edition.ReelsPitch);
            AddSetting("\uE8D7", "NightShift Pro", "Adds Live watch, Top clips and auto-post for " + Edition.ProPrice + ", free for the first " + Edition.TrialDays + " days. The rest of NightShift stays free and open source.", proButton);
#endif

            var setupAgainBtn = new DesktopButton { Text = "Run setup again", AccessibleName = "Run the first-time setup wizard again" };
            setupAgainBtn.Click += (s, e) => SetupAgainRequested?.Invoke(this, EventArgs.Empty);
            AddSetting("", "First-run setup", "Re-run the setup wizard to check components and install missing tools.", setupAgainBtn);

            Section("Get help");
            helpFile.Click += async (s, e) => await MakeHelpFile();
            emailSupport.Click += (s, e) => EmailSupport();
            AddSetting("", "Make a help file", "Saves one zip on your Desktop to send to support: the NightShift version and setup checks, your settings with every key, token and webhook hidden, and the newest logs. Sign-ins, your license key and clip videos are never included.", helpFile);
            AddSetting("", "Email support", "Opens a new email to NightShift support. Attach the help file so we can see what went wrong.", emailSupport);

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
            if (title == Edition.Name) proHeading = label;
            int row = AddRow();
            rows.Controls.Add(label, 0, row);
            rows.SetColumnSpan(label, 3);
        }

        /// Tonight's trial pill opens Settings here.
        public void ShowProSection()
        {
            if (proHeading == null) return;
            var at = viewport.PointToClient(proHeading.Parent.PointToScreen(proHeading.Location));
            viewport.AutoScrollPosition = new Point(0, Math.Max(0, at.Y - viewport.AutoScrollPosition.Y - S(8)));   // the heading at the top, not just in view
        }

#if PRO && !PRO_OWNER
        static string ProHelp()
        {
            if (ProLicense.Licensed) return ProLicense.Status;
            string when = ProLicense.TrialEndsUtc.ToLocalTime().ToString("dddd d MMMM yyyy");
            if (ProLicense.InTrial) return "Trial ends " + when + ". Then " + Edition.ProPrice + ". The key is in the Gumroad receipt.";
            return "Your free trial ended " + when + ". Live watch, Top clips and auto-post need a key. Everything else stays free.";
        }

        Control ProKeyRow()
        {
            proKey = new TextBox { AccessibleName = "NightShift Pro license key", PlaceholderText = "License key from your Gumroad receipt" };
            var framed = Input(proKey, 34);
            framed.Width = S(280);
            framed.Margin = new Padding(0, 0, S(8), S(8));
            var buy = new DesktopButton { Text = "Buy Pro (" + Edition.ProPrice.Replace(" a year", "/yr") + ")", AccessibleName = "Buy NightShift Pro", Size = new Size(S(168), S(34)), Margin = new Padding(0, 0, S(8), S(8)) };
            var activate = new DesktopButton { Text = "Activate", Style = ButtonStyle.Primary, AccessibleName = "Activate license key", Size = new Size(S(100), S(34)), Margin = new Padding(0, 0, 0, S(8)) };
            proKeyMessage = new Label { AutoSize = true, MaximumSize = new Size(S(520), 0), ForeColor = DesktopStyle.Current.Muted, Margin = new Padding(0, S(4), 0, 0) };
            buy.Click += (s, e) => Edition.OpenProPage();
            activate.Click += async (s, e) =>
            {
                activate.Enabled = false;
                proKeyOk = null;
                proKeyMessage.ForeColor = DesktopStyle.Current.Muted;
                proKeyMessage.Text = "Checking with Gumroad...";
                string why = await ProLicense.Activate(proKey.Text);
                if (IsDisposed) return;
                activate.Enabled = true;
                proKeyOk = why == null;
                proKeyMessage.ForeColor = why == null ? DesktopStyle.Current.StatusDone : DesktopStyle.Current.StatusFailed;
                proKeyMessage.Text = why ?? "Thanks! NightShift Pro is active.";
            };
            var line = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty };
            line.Controls.Add(framed);
            line.Controls.Add(buy);
            line.Controls.Add(activate);
            var stack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
            stack.Controls.Add(line);
            stack.Controls.Add(proKeyMessage);
            return stack;
        }
#endif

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
            loading = true;
            if (!string.IsNullOrWhiteSpace(cfg.FilePath)) configFolder = Path.GetDirectoryName(cfg.FilePath);
            awake.Checked = cfg.KeepAwake;
            retry.Checked = cfg.RetryOnce;
#if PRO
            autoPost.Checked = cfg.AutoPostReels;
            keepFootage.Checked = cfg.KeepLiveFootage;
            zoomOnYells.Checked = cfg.ZoomOnYells;
            followAction.Checked = cfg.FollowAction;
            twoPov.Checked = cfg.TwoPov;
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
            ffmpegPath.Text = cfg.FfmpegPath;                                     // FFmpeg
            pythonPath.Text = cfg.PythonPath;
            ollamaModel.Text = cfg.OllamaModel;
            captionStyle.SelectedIndex = Math.Max(0, Array.IndexOf(Config.CaptionStyles, cfg.CaptionStyle));
            captionPosition.SelectedIndex = Math.Max(0, Array.IndexOf(Config.CaptionPositions, cfg.CaptionPosition));
            translateTo.SelectedIndex = Math.Max(0, Array.IndexOf(Config.TranslateLanguages, cfg.TranslateTo));
            captionKeywords.Text = cfg.CaptionKeywords;
            hookBanner.Checked = cfg.HookBanner;
            makeCovers.Checked = cfg.MakeCovers;
            ShowHotkey(cfg.ClipHotkey ?? "", "");
            clipAlerts.Checked = cfg.ClipAlertsOn;
            clipAlertMin.Value = (decimal)Math.Clamp(cfg.ClipAlertMinScore, 2.0, 5.0);
            clipAlertsChosen = cfg.AlertOnClips.HasValue;
            cleanFootage.Checked = cfg.CleanFootage;
            cleanDays.Value = Math.Clamp(cfg.CleanFootageDays, 3, 90);
            MeasureStorage();
            LoadBranding(cfg);
            theme.SelectedIndex = (int)cfg.Theme;                                 // theme
#if PRO && !PRO_OWNER
            if (descriptions.Count > 0 && proHelp != null) proHelp.Text = ProHelp();
#endif
            loading = false;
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
            if (ReadBrand().On && BrandKey(brandChannel.Text).Length == 0)
                return "Enter the channel this branding is for.";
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
            cfg.TwoPov = twoPov.Checked;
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
            cfg.MakeCovers = makeCovers.Checked;
#if PRO
            cfg.ClipHotkey = LiveHotkey.Normalize(hotkey) ?? cfg.ClipHotkey;
#endif
            cfg.CleanFootage = cleanFootage.Checked;
            cfg.CleanFootageDays = (int)cleanDays.Value;
            SaveBranding(cfg);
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

        /// The hotkey box: click it and press the combo. Backspace or Clear turns it off; a combo another app owns is refused.
        Control HotkeyRow()
        {
            var frame = Input(clipHotkey, 32);
            frame.Width = S(190);
            frame.Margin = new Padding(0, 0, S(12), 0);
            clipHotkey.Cursor = Cursors.Hand;
            clipHotkey.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Tab && (e.Modifiers == Keys.None || e.Modifiers == Keys.Shift)) return;   // let focus move on
                e.Handled = true;
                e.SuppressKeyPress = true;
                if ((e.KeyCode == Keys.Back || e.KeyCode == Keys.Delete) && e.Modifiers == Keys.None)
                {
                    ShowHotkey("", "");
                    return;
                }
                string combo = LiveHotkey.Format(e.KeyData);
                if (combo == null) return;                                // only modifiers so far, or not a usable combo
                bool ours = string.Equals(combo, cfg?.ClipHotkey, StringComparison.OrdinalIgnoreCase);   // NightShift holds it while Live watch runs
                if (!ours && IsHandleCreated && !LiveHotkey.Free(Handle, combo))
                {
                    ShowHotkey(hotkey, "That key is taken");               // keep the old one
                    hotkeyNote.ForeColor = DesktopStyle.Current.StatusFailed;
                    return;
                }
                ShowHotkey(combo, "");
            };
            clearHotkey.Click += (s, e) => ShowHotkey("", "");
            hotkeyNote.Margin = new Padding(0, S(8), 0, 0);
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Height = S(34) };
            row.Controls.Add(frame);
            row.Controls.Add(hotkeyNote);
            return row;
        }

        void ShowHotkey(string combo, string note)
        {
            hotkey = combo ?? "";
            clipHotkey.Text = hotkey.Length == 0 ? "Off" : hotkey;
            hotkeyNote.Text = note;
            hotkeyNote.ForeColor = DesktopStyle.Current.Muted;
        }

        /// Fills in Storage > Clips folder in the background (a big folder takes a moment to add up).
        public async void MeasureStorage()
        {
            string folder = cfg?.ClipsFolder;
            if (string.IsNullOrWhiteSpace(folder)) return;
            storageUse.ForeColor = DesktopStyle.Current.Muted;
            storageUse.Text = "Adding up…";
            StorageUse use;
            try { use = await Task.Run(() => FootageCleanup.Measure(folder)); }
            catch (Exception) { use = null; }                          // never let a background sum crash the app
            if (IsDisposed) return;
            storageUse.ForeColor = DesktopStyle.Current.Ink;
            storageUse.Text = use == null ? "Could not read the clips folder." :
                "Finished clips: " + FootageCleanup.Size(use.ClipBytes) + "     Footage kept for re-cuts: " + FootageCleanup.Size(use.FootageBytes);
        }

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

        /// Get help > Make a help file: says what goes in, then writes the zip to the Desktop and shows it in Explorer.
        async Task MakeHelpFile()
        {
            if (cfg == null) return;
            if (DesktopMessage.Show(FindForm(), "The help file will hold " + HelpPack.Describe(cfg) + "\n\nSave it to your Desktop?",
                "Get help", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            helpFile.Enabled = false;
            helpFile.Text = "Making…";
            string path = HelpPack.DefaultPath(DateTime.Now), error = null;
            try
            {
                string about = await Task.Run(() => HelpPack.About(cfg, System.Threading.CancellationToken.None));
                await Task.Run(() => HelpPack.Make(cfg, path, about));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) { error = ex.Message; }
            if (IsDisposed) return;
            helpFile.Enabled = true;
            helpFile.Text = "Make file";
            if (error != null)
            {
                DesktopMessage.Show(FindForm(), "Could not make the help file: " + error, "Get help");
                return;
            }
            try { Process.Start("explorer.exe", "/select,\"" + path + "\"")?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { DesktopMessage.Show(FindForm(), "The help file is ready:\n" + path, "Get help"); }
        }

        void EmailSupport()
        {
            string version = typeof(SettingsPage).Assembly.GetName().Version?.ToString(3) ?? "";
            string url = "mailto:" + Edition.SupportEmail + "?subject=" + Uri.EscapeDataString("NightShift help") +
                "&body=" + Uri.EscapeDataString("What happened:\n\n\n" + Edition.Name + " " + version +
                ". The help file from Settings > Get help is attached.");
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception)
            {
                DesktopMessage.Show(FindForm(), "No email app is set up on this PC." + (Edition.SupportEmail.Length > 0
                    ? " Write to " + Edition.SupportEmail + " and attach the help file." : ""), "Email support");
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
            cfg.AlertOnClips = clipAlertsChosen ? clipAlerts.Checked : null;      // untouched: on once Discord or ntfy is set
            cfg.ClipAlertMinScore = (double)clipAlertMin.Value;
        }

        static List<string> ParseLines(TextBox field) => field.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToList();

        static string BrandKey(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return "";
#if PRO
            return LiveWatchTemplate.ChannelName(text) ?? text;
#else
            return text;
#endif
        }

        Control BrandingFields()
        {
            var grid = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, S(8))
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            void Row(string caption, Control field)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.Controls.Add(new Label
                {
                    Text = caption, AutoSize = true, ForeColor = DesktopStyle.Current.Muted,
                    Margin = new Padding(0, S(4), 0, S(2))
                }, 0, grid.RowCount++);
                field.Dock = DockStyle.Fill;
                field.Margin = new Padding(0, 0, 0, S(8));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.Controls.Add(field, 0, grid.RowCount++);
            }
            Row("Channel", Input(brandChannel, 34));
            var logoLine = new Panel { Height = S(36), Margin = Padding.Empty };
            var logoBox = Input(brandLogo, 34);
            logoBox.Dock = DockStyle.Fill;                          // the path fills the row up to Browse
            logoBox.Margin = new Padding(0, 0, S(8), 0);
            brandBrowse.Size = new Size(S(110), S(32));
            brandBrowse.Dock = DockStyle.Right;
            brandBrowse.Margin = new Padding(S(8), S(2), 0, 0);
            logoLine.Controls.Add(logoBox);                         // fill is docked after the right edge is taken
            logoLine.Controls.Add(brandBrowse);
            Row("Logo (PNG)", logoLine);
            Row("Corner", brandCorner);
            var sizeLine = Pair("Size % of width", Input(brandSize, 34), "Opacity %", Input(brandOpacity, 34));
            Row("Size and opacity", sizeLine);
            Row("Watermark", Input(brandWatermark, 34));
            Row("End card line", Input(brandEndCard, 34));
            brandPreviewBtn.Size = new Size(S(110), S(32));
            brandPreviewBtn.Margin = new Padding(0, S(4), 0, S(6));
            brandStatus.ForeColor = DesktopStyle.Current.Muted;
            brandStatus.Margin = new Padding(S(12), S(8), 0, 0);
            var previewLine = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Dock = DockStyle.Fill };
            previewLine.Controls.Add(brandPreviewBtn);
            previewLine.Controls.Add(brandStatus);
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(previewLine, 0, grid.RowCount++);
            brandPicture.Height = S(180);
            brandPicture.Dock = DockStyle.Top;
            brandPicture.Visible = false;
            brandPicture.Margin = new Padding(0, S(6), 0, S(8));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(brandPicture, 0, grid.RowCount++);
            return grid;
        }

        ChannelBrand ReadBrand()
        {
            var brand = new ChannelBrand
            {
                Logo = brandLogo.Text.Trim(),
                Corner = brandCorner.SelectedIndex >= 0 ? ChannelBrand.Corners[brandCorner.SelectedIndex] : "top-right",
                Size = (int)brandSize.Value,
                Opacity = (int)brandOpacity.Value,
                Watermark = brandWatermark.Text.Trim(),
                EndCard = brandEndCard.Text.Trim()
            };
            brand.Clamp();
            return brand;
        }

        void SaveKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            var brand = ReadBrand();
            if (brand.On) brandDraft[key] = brand;
            else brandDraft.Remove(key);
        }

        void ShowBrand(string key)
        {
            loadingBrand = true;
            brandShown = key ?? "";
            brandChannel.Text = brandShown;
            brandDraft.TryGetValue(brandShown, out var brand);
            brand ??= new ChannelBrand();
            brandLogo.Text = brand.Logo ?? "";
            brandCorner.SelectedIndex = Math.Max(0, Array.IndexOf(ChannelBrand.Corners, brand.Corner));
            brandSize.Value = Math.Clamp(brand.Size, (int)brandSize.Minimum, (int)brandSize.Maximum);
            brandOpacity.Value = Math.Clamp(brand.Opacity, (int)brandOpacity.Minimum, (int)brandOpacity.Maximum);
            brandWatermark.Text = brand.Watermark ?? "";
            brandEndCard.Text = brand.EndCard ?? "";
            loadingBrand = false;
        }

        void OnChannelCommitted(object sender, EventArgs e)
        {
            if (loadingBrand) return;
            string next = BrandKey(brandChannel.Text);
            if (string.Equals(next, brandShown, StringComparison.OrdinalIgnoreCase)) return;
            // The channel box was still empty while the logo was filled in: keep those fields for the name just typed.
            if (brandShown.Length == 0 && next.Length > 0 && !brandDraft.ContainsKey(next) && ReadBrand().On)
            {
                brandShown = next;
                SaveKey(next);
                return;
            }
            SaveKey(brandShown);
            ShowBrand(next);
        }

        void LoadBranding(Config cfg)
        {
            brandDraft = new Dictionary<string, ChannelBrand>(StringComparer.OrdinalIgnoreCase);
            if (cfg.Branding != null)
                foreach (var pair in cfg.Branding)
                    if (pair.Value != null && !string.IsNullOrWhiteSpace(pair.Key))
                        brandDraft[pair.Key.Trim()] = pair.Value;
            ShowBrand(brandDraft.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? "");
        }

        void SaveBranding(Config cfg)
        {
            string key = BrandKey(brandChannel.Text);
            if (brandShown.Length > 0 && key.Length > 0 && !string.Equals(key, brandShown, StringComparison.OrdinalIgnoreCase))
                brandDraft.Remove(brandShown);
            SaveKey(key);
            brandShown = key;
            cfg.Branding = new Dictionary<string, ChannelBrand>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in brandDraft)
                if (pair.Value != null && pair.Value.On)
                    cfg.Branding[pair.Key] = pair.Value;
        }

        static string PreviewSource(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            var clips = new List<(string Path, DateTime When)>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(folder, "*.mp4", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal)) continue;
                    if (!string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "clips", StringComparison.OrdinalIgnoreCase)) continue;
                    clips.Add((path, File.GetLastWriteTimeUtc(path)));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            foreach (var clip in clips.OrderByDescending(item => item.When))
            {
                string run = Path.GetDirectoryName(Path.GetDirectoryName(clip.Path));
                if (string.IsNullOrEmpty(run)) continue;
                string source = Path.Combine(run, "source.mp4");
                if (File.Exists(source)) return source;              // the raw frame, so branding is drawn once
                string name = Path.GetFileName(clip.Path);
                int dash = name.IndexOf(" - ", StringComparison.Ordinal);
                if (dash == 2)
                {
                    string moment = Path.Combine(run, "moments", name.Substring(0, 2) + ".mp4");
                    if (File.Exists(moment)) return moment;
                }
                if (!File.Exists(Path.Combine(run, "brand.json"))) return clip.Path;  // this render was never branded
            }
            return null;
        }

        async Task PreviewBranding()
        {
            if (cfg == null) return;
            var brand = ReadBrand();
            if (!brand.On)
            {
                brandStatus.Text = "Branding is off.";
                return;
            }
            if (BrandKey(brandChannel.Text).Length == 0)
            {
                brandStatus.Text = "Enter the channel this branding is for.";
                return;
            }
            string clip = PreviewSource(cfg.ClipsFolder);
            if (clip == null)
            {
                brandStatus.Text = "No clip to preview yet.";
                return;
            }
            string ffmpeg = File.Exists(Config.BundledFfmpeg) ? Config.BundledFfmpeg : cfg.FfmpegFor();
            if (string.IsNullOrEmpty(ffmpeg)) ffmpeg = "ffmpeg";
            string script = Path.Combine(AppContext.BaseDirectory, "tools", "clipper", "clipper.py");
            if (!File.Exists(script))
            {
                brandStatus.Text = "Clipper was not found.";
                return;
            }
            string jpg = Path.Combine(Path.GetTempPath(), "nightshift-brand-" + Guid.NewGuid().ToString("N") + ".jpg");
            var args = new List<string>
            {
                "-u", script, "--preview-brand", "--source", clip, "--preview-layout", jpg,
                "--ffmpeg", ffmpeg, "--at", "1"
            };
            ClipperTemplate.AddBrandingArguments(brand, args, quote: false);
            brandPreviewBtn.Enabled = false;
            brandStatus.Text = "Rendering a frame...";
            string error = null;
            try { error = await Task.Run(() => RunBrandPreview(ClipperTemplate.PythonFor(cfg), args)); }
            catch (Exception ex) { error = ex.Message; }
            if (IsDisposed) return;
            brandPreviewBtn.Enabled = true;
            if (error != null || !File.Exists(jpg))
            {
                brandStatus.Text = string.IsNullOrWhiteSpace(error) ? "Could not preview the branding." : error.Trim();
                return;
            }
            try
            {
                using var stream = new FileStream(jpg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var image = Image.FromStream(stream);
                var old = brandPicture.Image;
                brandPicture.Image = image;
                brandPicture.Visible = true;
                old?.Dispose();
                brandStatus.Text = Path.GetFileName(clip);
            }
            catch (Exception ex) { brandStatus.Text = ex.Message; }
            try { File.Delete(jpg); } catch (IOException) { }
        }

        static string RunBrandPreview(string python, List<string> args)
        {
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            AppInfo.PrepareChildProcess(start);
            using var proc = Process.Start(start);
            if (proc == null) return "Could not start the preview.";
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(60000))
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
                return "The preview took too long.";
            }
            if (proc.ExitCode == 0) return null;
            string line = stdout.Split('\n').LastOrDefault(part => part.Contains("RESULT:", StringComparison.Ordinal)) ?? stderr;
            return string.IsNullOrWhiteSpace(line) ? "Could not preview the branding." : line.Trim();
        }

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
            foreach (var combo in new[] { theme, captionStyle, captionPosition, translateTo, brandCorner })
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
#if PRO && !PRO_OWNER
            if (proKeyMessage != null && proKeyOk.HasValue)
                proKeyMessage.ForeColor = proKeyOk.Value ? p.StatusDone : p.StatusFailed;
#endif
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DesktopStyle.ThemeChanged -= OnThemeChanged;
            base.Dispose(disposing);
        }
    }
}
