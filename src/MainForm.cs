// MainForm.cs - the main window: buttons, the job list, the progress bar and the log view.
using System;                       // basic .NET types
using System.Collections.Generic;   // List
using System.Diagnostics;           // opening folders
using System.Drawing;               // colours, fonts, sizes
using System.IO;                    // files
using System.Linq;                  // Any()
using System.Net.Http;
using System.Runtime.InteropServices; // P/Invoke for SetWindowTheme
using System.Threading.Tasks;
using System.Windows.Forms;         // windows and controls

namespace NightShift
{
    // Custom colour table for ContextMenuStrip theming
    sealed class MenuColorTable : ProfessionalColorTable
    {
        readonly DesktopStyle.Palette p;
        public MenuColorTable(DesktopStyle.Palette palette) { p = palette; }
        public override Color MenuItemSelected => p.Selected;
        public override Color MenuItemSelectedGradientBegin => p.Selected;
        public override Color MenuItemSelectedGradientEnd => p.Selected;
        public override Color MenuItemBorder => p.Line;
        public override Color MenuBorder => p.Line;
        public override Color ToolStripDropDownBackground => p.Surface;
        public override Color ImageMarginGradientBegin => p.Rail;
        public override Color ImageMarginGradientMiddle => p.Rail;
        public override Color ImageMarginGradientEnd => p.Rail;
        public override Color MenuItemPressedGradientBegin => p.PrimaryFill;
        public override Color MenuItemPressedGradientMiddle => p.PrimaryFill;
        public override Color MenuItemPressedGradientEnd => p.PrimaryFill;
        public override Color SeparatorDark => p.Line;
        public override Color SeparatorLight => p.Line;
    }

    public class MainForm : Form
    {
        Config cfg;                                                   // settings and jobs
        Runner runner;                                                // the queue engine
#if PRO
        ReelsPoster[] posters = Array.Empty<ReelsPoster>();            // NightShift Pro: auto-post to Reels, Shorts, TikTok drafts
#endif
        float k = 1;                                                  // screen scale (1 = 100%, 1.5 = 150%)
        readonly ThemedListView list = new ThemedListView();          // the job list
        readonly DesktopButton startBtn = new DesktopButton(), pauseBtn = new DesktopButton(), resumeBtn = new DesktopButton();
        readonly DesktopButton addBtn = new DesktopButton { Style = ButtonStyle.Primary }, editBtn = new DesktopButton(), removeBtn = new DesktopButton();
        readonly DesktopButton upBtn = new DesktopButton(), downBtn = new DesktopButton(), resetBtn = new DesktopButton();
        readonly DesktopButton queueNav = new DesktopButton(), settingsNav = new DesktopButton(), clipsNav = new DesktopButton();
        readonly DesktopButton upNextNav = new DesktopButton();
        readonly Panel queuePage = new Panel { Dock = DockStyle.Fill };
        readonly Label pageTitle = new Label();
        readonly Label emptyQueue = new Label();
        readonly ToolTip buttonTips = new ToolTip();
        SettingsPage settingsPage;
        ClipsPage clipsPage;
        string runningClipFolder;                                   // refresh the library when a Clipper run starts or stops
        long lastClipsRefresh;
        readonly Label progressText = new Label();                   // "short14: 10/19, 1:02:11 elapsed..."
        readonly DesktopProgress bar = new DesktopProgress();         // the bar (drawn by us so it follows the theme)
        readonly TextBox jobLog = new TextBox(), events = new TextBox();  // the two log views
        readonly SplitContainer split = new SplitContainer();         // list on top, logs below
        readonly CardPanel listCard = new CardPanel(), bottomCard = new CardPanel();  // the rounded cards they sit on
        TonightPage tonightPage;                                      // the dashboard
        UpNextPage upNextPage;                                        // Pro: clips waiting to post
        readonly DesktopButton tonightNav = new DesktopButton();
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel();  // the line at the bottom
        readonly ToolStripStatusLabel awakeLabel = new ToolStripStatusLabel();  // "PC kept awake"
        readonly ToolStripStatusLabel reportLabel = new ToolStripStatusLabel();  // "Last report" link
        readonly Timer timer = new Timer();                           // ticks once a second
        readonly Panel undoBar = new Panel { Dock = DockStyle.Bottom, Visible = false };
        readonly LinkLabel undoLink = new LinkLabel { AutoSize = true };
        readonly Timer undoTimer = new Timer();                       // hides the removal bar
        JobRemoval pendingRemoval;                                    // the last removal, until the bar expires
        LogTail viewTail;                                             // follows the log being shown
        Job viewJob;                                                  // the job whose log is shown
        string viewPath;                                              // and that log's path
        Job followed;                                                 // the last job auto-selected when it started
        DateTime lastSave = DateTime.Now;                             // when settings were last written
        string eventsPath;                                            // NightShift's own event log file
        readonly DesktopButton templateBtn = new DesktopButton();     // "From template"
        readonly Label gpuText = new Label();                         // "GPU 87%  |  17.2 / 20.0 GB  |  62 °C"
        readonly ContextMenuStrip jobMenu = new ContextMenuStrip();   // the right-click menu on a job
        readonly NotifyIcon alertIcon = new NotifyIcon();             // only used to show alert pop-ups (hidden the rest of the time)
        readonly Timer alertIconTimer = new Timer { Interval = 30000 };  // hides that icon again after 30 s
        volatile GpuSample gpuNow;                                    // the latest GPU reading (from the background thread)
        volatile bool closing;                                        // tells the GPU thread to stop
        readonly bool startedByWindows;                               // opened by the "start with Windows" entry
        DateTime? autoStartAt;                                        // when to start the queue after a Windows start (null = don't)

        public MainForm() : this(false) { }                           // a normal start

        public MainForm(bool startedByWindows)
        {
            this.startedByWindows = startedByWindows;
            Text = "NightShift";                                      // window title
            Font = new Font("Segoe UI", 10f);
            var p = DesktopStyle.Current;
            BackColor = p.Surface;
            ForeColor = p.Ink;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }  // the moon icon from the exe
            using (var g = CreateGraphics()) k = g.DpiX / 96f;        // how much the screen is scaled
            StartPosition = FormStartPosition.CenterScreen;           // open in the middle
            var workingArea = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(S(1140), workingArea.Width - S(32)), Math.Min(S(770), workingArea.Height - S(72)));
            MinimumSize = new Size(S(740), S(460));
            BuildLayout();                                            // make the controls
            LoadConfig();                                             // read nightshift.json
            clipsPage.UseFilter(cfg.ClipsFilter);                     // the Clips page opens with its last search and filters
            clipsPage.FilterChanged += () => Save();
            timer.Interval = 1000;                                    // once a second...
            timer.Tick += (s, e) => OnTimer();                        // ...run OnTimer
            timer.Start();
            Shown += async (s, e) =>
            {
                PlaceSplitter();
                RefreshAll();
                ApplyTheme();
                if (await SetupWizard.NeededAtStartup(cfg))            // first run, or a required part is missing later
                    ShowSetupWizard();
                else
                    await ShowOllamaNotice();                          // old configs only; new users see Ollama in the wizard
                RemindAboutTrial();

                // Schedule auto-update check (1 min delay so it doesn't slow launch)
                UpdateChecker.ScheduleStartupCheck(cfg);
            };
            Resize += (s, e) => { if (!splitterPlaced) PlaceSplitter(); };  // started minimized: place it the first time the window opens up

            // Subscribe to theme changes
            DesktopStyle.ThemeChanged += OnThemeChanged;

            alertIcon.Icon = Icon ?? SystemIcons.Information;         // the pop-up shows NightShift's icon
            alertIcon.Text = "NightShift";
            alertIcon.BalloonTipClicked += (s, e) =>                  // clicking the pop-up brings the window back
            {
                ShowFromAlert();
                if (popupReport != null) OpenReport(popupReport);      // a morning report pop-up opens the report
                else if (popupClip is var (folder, number))            // a clip alert opens the Clips page on that clip
                {
                    clipsPage.Reveal(folder, number);
                    ShowClips();
                }
            };
            alertIconTimer.Tick += (s, e) => { alertIcon.Visible = false; alertIconTimer.Stop(); };  // tidy the icon away again

            var gpuThread = new System.Threading.Thread(() =>         // reads the GPU every 2 s without slowing the window down
            {
                var gpu = new Gpu();
                while (!closing)
                {
                    gpuNow = gpu.Sample();
                    System.Threading.Thread.Sleep(2000);
                }
            }) { IsBackground = true, Name = "GPU reader" };
            gpuThread.Start();

            if (startedByWindows)                                     // opened by Windows at sign-in
            {
                WindowState = FormWindowState.Minimized;              // start minimized
                if (cfg.ResumeOnStartup && cfg.Jobs.Any(j => JobStatus.CanRun(j.Status)))
                {
                    autoStartAt = DateTime.Now.AddMinutes(1);         // give Windows a minute to settle, then run the queue
                    AddEvent("Started with Windows: the queue starts at " + autoStartAt.Value.ToString("HH:mm") + ".");
                }
            }
        }

        int S(int px) { return (int)(px * k); }                       // scale a size for the screen

        bool splitterPlaced;                                          // has the list/log divider been placed yet?
        void PlaceSplitter()                                          // put the divider about halfway down
        {
            if (WindowState == FormWindowState.Minimized || split.Height < S(200)) return;  // minimized: no room yet (this crashed at startup)
            try { split.SplitterDistance = split.Height * 48 / 100; splitterPlaced = true; } catch { }  // too small after all: try again on the next resize
        }

        void BuildLayout()
        {
            var p = DesktopStyle.Current;
            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty, BackColor = p.Surface };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(178)));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.Controls.Add(BuildSidebar(), 0, 0);
            shell.Controls.Add(new Panel { BackColor = p.Line, Dock = DockStyle.Fill, Margin = Padding.Empty }, 1, 0);

            var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, BackColor = p.Surface };
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, S(66)));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pageTitle.Text = "Queue";
            pageTitle.Dock = DockStyle.Fill;
            pageTitle.TextAlign = ContentAlignment.MiddleLeft;
            pageTitle.Padding = new Padding(S(30), 0, 0, 0);
            pageTitle.Margin = Padding.Empty;
            pageTitle.Font = new Font("Segoe UI Semibold", 13f);
            pageTitle.ForeColor = p.Ink;
            main.Controls.Add(pageTitle, 0, 0);

            BuildQueuePage();
            settingsPage = new SettingsPage(S) { Dock = DockStyle.Fill, Visible = false };
            settingsPage.SaveRequested += (s, e) =>
            {
                string problem = settingsPage.Problem();                     // check the boxes first
                if (problem != null) { DesktopMessage.Show(this, problem, "NightShift"); return; }
                settingsPage.ApplyTo(cfg);
                try { Startup.Set(cfg.StartWithWindows); }                   // add or remove the "start with Windows" entry
                catch (Exception ex) { AddEvent("Could not change starting with Windows: " + ex.Message); }
                if (Save())
                {
                    AddEvent("Settings saved.");
                    hotkeyRefused = null;                                    // say again if the new combo is taken
                    UpdateHotkey();
                    ShowQueue();
                }
                else DesktopMessage.Show(this, "NightShift could not save the settings. See NightShift events for details.", "NightShift");
            };
            settingsPage.TestAlertRequested += (s, e) => TestAlerts();
            settingsPage.CancelRequested += (s, e) => ShowQueue();
            settingsPage.SetupAgainRequested += (s, e) => ShowSetupWizard();
            settingsPage.CleanupRequested += (s, e) => CleanUpNow(settingsPage.CleanupDays);
            clipsPage = new ClipsPage(S, () => AddFromTemplate(typeof(ClipperTemplate)), AddLiveWatch,
                RefreshClips, OpenClipsFolder, () => ClipperTemplate.PythonFor(cfg), () =>
                {
                    var args = new System.Collections.Generic.List<string>();
                    ClipperTemplate.AddCaptionArguments(cfg, args, quote: false);
                    return args;
                }, AddTopClips)
                { Dock = DockStyle.Fill, Visible = false };
            upNextPage = new UpNextPage(S) { Dock = DockStyle.Fill, Visible = false };

            tonightPage = new TonightPage(S) { Dock = DockStyle.Fill };
            tonightPage.OpenQueue += ShowQueue;
            tonightPage.OpenClips += ShowClips;
            tonightPage.OpenProSettings += () => ShowSettings(proSection: true);
            tonightPage.UpdateNowRequested += asset =>
            {
                if (asset != null)
                    UpdateChecker.RequestInstall(asset, this);
            };
            queuePage.Visible = false;                                   // NightShift opens on the Tonight dashboard
            pageTitle.Text = "Tonight";

            var pages = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = p.Surface };
            pages.Controls.Add(tonightPage);
            pages.Controls.Add(settingsPage);
            pages.Controls.Add(clipsPage);
            pages.Controls.Add(upNextPage);
            pages.Controls.Add(queuePage);
            main.Controls.Add(pages, 0, 1);
            shell.Controls.Add(main, 2, 0);
            Controls.Add(shell);
        }

        Control BuildSidebar()
        {
            var p = DesktopStyle.Current;
            var sidebar = new Panel { BackColor = p.Rail, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(S(11)) };
            var nav = new FlowLayoutPanel
            {
                BackColor = p.Rail, Dock = DockStyle.Top, AutoSize = true, TabIndex = 0,
                FlowDirection = FlowDirection.TopDown, WrapContents = false
            };
            var brand = new Label
            {
                Text = "NightShift", Font = new Font("Segoe UI Semibold", 14f), TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(S(46), 0, 0, 0), Size = new Size(S(154), S(45)), Margin = new Padding(0, 0, 0, S(9)),
                ForeColor = p.Ink
            };
            brand.Paint += (s, e) => DesktopStyle.PaintMoon(e.Graphics, new RectangleF(S(12), (brand.Height - S(26)) / 2f, S(26), S(26)));
            nav.Controls.Add(brand);
            ConfigureNav(tonightNav, "Tonight", "\uE80F", (s, e) => ShowTonight());
            ConfigureNav(queueNav, "Queue", "\uE8FD", (s, e) => ShowQueue());
            ConfigureNav(settingsNav, "Settings", "\uE713", (s, e) => ShowSettings());
            ConfigureNav(clipsNav, "Clips", "\uE714", (s, e) => ShowClips());
            ConfigureNav(upNextNav, "Up next", "\uE724", (s, e) => ShowUpNext());
            tonightNav.Selected = true;
            nav.Controls.Add(tonightNav);
            nav.Controls.Add(queueNav);
            nav.Controls.Add(clipsNav);
            nav.Controls.Add(upNextNav);

            var bottomNav = new FlowLayoutPanel
            {
                BackColor = p.Rail, Dock = DockStyle.Bottom, AutoSize = true, TabIndex = 1,
                FlowDirection = FlowDirection.TopDown, WrapContents = false
            };
            bottomNav.Controls.Add(settingsNav);
            var folder = new DesktopButton { Dock = DockStyle.Bottom, TabIndex = 2 };
            ConfigureNav(folder, "Open folder", "\uE8A5", (s, e) => OpenFolder());
            buttonTips.SetToolTip(folder, "Open the folder with settings and logs");
            sidebar.Controls.Add(nav);
            sidebar.Controls.Add(bottomNav);
            sidebar.Controls.Add(folder);                             // dock the bottommost button first
            return sidebar;
        }

        void ConfigureNav(DesktopButton button, string text, string glyph, EventHandler click)
        {
            button.Text = text;
            button.Glyph = glyph;
            button.Style = ButtonStyle.Navigation;
            button.Size = new Size(S(154), S(39));
            button.Margin = new Padding(0, 0, 0, S(3));
            button.Click += click;
        }

        void BuildQueuePage()
        {
            queuePage.Padding = new Padding(S(30), 0, S(30), S(12));
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, S(10)) };
            AddButton(buttons, addBtn, "Add job", "Add a job to the end of the queue", (s, e) => AddJob());
            AddButton(buttons, templateBtn, "From template", "Add jobs from a template: you only type a few fields", (s, e) => AddFromTemplate());
            AddButton(buttons, startBtn, "Start", "Run the queue from the first unfinished job", (s, e) => runner.Start());
            AddButton(buttons, pauseBtn, "Pause", "Stop the running job until you resume", (s, e) => runner.Pause());
            AddButton(buttons, resumeBtn, "Resume", "Carry on after a pause", (s, e) => runner.Resume());
            AddButton(buttons, editBtn, "Edit", "Change the selected job", (s, e) => EditJob());
            AddButton(buttons, removeBtn, "Remove", "Take the selected job out of the queue", (s, e) => RemoveJob());
            AddButton(buttons, upBtn, "Up", "Move the selected job earlier", (s, e) => MoveJob(-1));
            AddButton(buttons, downBtn, "Down", "Move the selected job later", (s, e) => MoveJob(1));
            AddButton(buttons, resetBtn, "Reset", "Mark the selected job as waiting again", (s, e) => ResetJob());

            list.Dock = DockStyle.Fill;
            list.BorderStyle = BorderStyle.None;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = true;                                // Shift/Ctrl pick several jobs to remove or reset
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete) { e.Handled = true; RemoveJob(); }
                else if (e.KeyCode == Keys.Z && e.Control) { e.Handled = true; UndoRemove(); }
                else if (e.KeyCode == Keys.A && e.Control) { e.Handled = true; foreach (ListViewItem item in list.Items) item.Selected = true; }
            };
            list.AccessibleName = "Queued jobs";
            list.Columns.Add("Job", S(185));
            list.Columns.Add("Status", S(76));
            list.Columns.Add("Progress", S(76));
            list.Columns.Add("Elapsed", S(69));
            list.Columns.Add("Finish (est.)", S(98));
            list.Columns.Add("Note", S(165));
            list.ClientSizeChanged += (s, e) =>
            {
                int extra = Math.Max(0, list.ClientSize.Width - S(669) - SystemInformation.VerticalScrollBarWidth);
                list.Columns[0].Width = S(185) + extra / 2;
                list.Columns[5].Width = S(165) + extra - extra / 2;
            };
            list.DoubleClick += (s, e) => EditJob();
            list.HandleCreated += (s, e) => ApplyListViewTheme();  // theme headers and scrollbars when handle is ready
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.SetValue(list, true);                             // no flicker while rows update every second
            list.OwnerDraw = true;                                  // rows and headers drawn with the current palette
            list.DrawColumnHeader += DrawListHeader;
            list.DrawItem += (s, e) => { };                         // each cell is drawn in DrawSubItem
            list.DrawSubItem += DrawListCell;
            list.MouseMove += (s, e) => { var it = list.GetItemAt(e.X, e.Y); if (it != null) list.Invalidate(it.Bounds); };  // owner-draw hover fix
            var pauseAfterItem = new ToolStripMenuItem("Pause the queue after this one");  // the one-time stop
            pauseAfterItem.Click += (s, e) => TogglePauseAfter();
            jobMenu.Items.Add(pauseAfterItem);
            jobMenu.Items.Add(new ToolStripSeparator());
            var trimExportItem = new ToolStripMenuItem("Trim & Export");
            trimExportItem.Click += (s, e) => TrimExportJob();
            jobMenu.Items.Add(trimExportItem);
            var openOutputItem = new ToolStripMenuItem("Open Output Folder");
            openOutputItem.Click += (s, e) => OpenOutputFolder();
            jobMenu.Items.Add(openOutputItem);
            var openReviewItem = new ToolStripMenuItem("Open clip review");
            openReviewItem.Click += (s, e) => OpenClipReview();
            jobMenu.Items.Add(openReviewItem);
            var editItem = jobMenu.Items.Add("Edit", null, (s, e) => EditJob());
            var resetItem = jobMenu.Items.Add("Reset", null, (s, e) => ResetJob());
            var removeItem = jobMenu.Items.Add("Remove", null, (s, e) => RemoveJob());
            jobMenu.Opening += (s, e) =>                                    // set up the menu for the job under the mouse
            {
                var many = SelectedJobs;
                if (many.Count > 1)                                         // several jobs: only Reset and Remove make sense
                {
                    foreach (ToolStripItem item in jobMenu.Items) item.Enabled = item == resetItem || item == removeItem;
                    resetItem.Enabled = removeItem.Enabled = many.Any(job => job != runner.Current);
                    return;
                }
                foreach (ToolStripItem item in jobMenu.Items) item.Enabled = true;
                var sel = Selected;
                if (sel == null) { e.Cancel = true; return; }               // clicked on empty space
                pauseAfterItem.Checked = sel.PauseAfter;
                pauseAfterItem.Enabled = JobStatus.CanRun(sel.Status) || sel.Status == JobStatus.Running;  // only jobs still to end
                trimExportItem.Enabled = sel.Status == JobStatus.Done;       // only completed jobs
                bool hasOutput = sel.Status == JobStatus.Done && HasResolvableOutput(sel);
                openOutputItem.Enabled = hasOutput;
                openReviewItem.Available = !string.IsNullOrWhiteSpace(sel.ClipReview);
                openReviewItem.Enabled = sel.Status == JobStatus.Done && File.Exists(cfg.FullPath(sel.ClipReview));
                if (!hasOutput) openOutputItem.ToolTipText = "No output file or folder found for this job.";
                else openOutputItem.ToolTipText = null;
                bool busy = sel == runner.Current;
                editItem.Enabled = resetItem.Enabled = removeItem.Enabled = !busy;  // can't edit/reset/remove the running job
            };
            list.MouseDown += (s, e) =>                                     // a right-click also selects the row under the mouse
            {
                if (e.Button != MouseButtons.Right) return;
                var hit = list.HitTest(e.Location).Item;
                if (hit != null && !hit.Selected) SelectRow(hit.Index);    // keep a multi-selection the click is inside
            };
            list.ContextMenuStrip = jobMenu;
            list.SelectedIndexChanged += (s, e) => { if (Selected != null) ShowLogFor(Selected); RefreshButtons(); };

            var p = DesktopStyle.Current;

            emptyQueue.Dock = DockStyle.Fill;
            emptyQueue.Text = "Your queue is empty\r\n\r\nSelect Add job to schedule a script or program.";
            emptyQueue.TextAlign = ContentAlignment.MiddleCenter;
            emptyQueue.ForeColor = p.Muted;
            emptyQueue.BackColor = p.Card;

            progressText.AutoSize = true;
            progressText.ForeColor = p.Muted;
            progressText.Padding = new Padding(0, S(8), 0, S(5));
            bar.Dock = DockStyle.Fill;
            bar.Maximum = 1000;
            bar.Margin = new Padding(0, 0, 0, S(4));

            var mono = new Font("Consolas", 9.5f);
            foreach (var box in new[] { jobLog, events })
            {
                box.Multiline = true;
                box.ReadOnly = true;
                box.WordWrap = false;
                box.ScrollBars = ScrollBars.Both;
                box.Dock = DockStyle.Fill;
                box.Font = mono;
                box.BackColor = p.TextBoxBack;
                box.ForeColor = p.TextBoxFore;
                box.BorderStyle = BorderStyle.None;
                DesktopStyle.FollowThemeNatively(box);                  // dark scrollbars, also when the handle is made later or remade
            }
            jobLog.AccessibleName = "Job log";
            events.AccessibleName = "NightShift events";

            var logArea = new Panel { Dock = DockStyle.Fill, BackColor = p.TextBoxBack, Padding = new Padding(S(10)) };
            logArea.Controls.Add(events);
            logArea.Controls.Add(jobLog);
            var logButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, S(5), 0, S(4)) };
            var jobLogTab = new DesktopButton { Style = ButtonStyle.Navigation, Selected = true };
            var eventsTab = new DesktopButton { Style = ButtonStyle.Navigation };
            void SelectLog(bool showJobLog)
            {
                jobLogTab.Selected = showJobLog;
                eventsTab.Selected = !showJobLog;
                jobLog.Visible = showJobLog;
                events.Visible = !showJobLog;
            }
            AddButton(logButtons, jobLogTab, "Job log", "Show output from the selected job", (s, e) => SelectLog(true));
            AddButton(logButtons, eventsTab, "NightShift events", "Show queue and settings events", (s, e) => SelectLog(false));
            jobLogTab.Width = S(92);
            eventsTab.Width = S(145);
            jobLogTab.AutoSize = eventsTab.AutoSize = false;
            SelectLog(true);

            gpuText.AutoSize = true;                                        // the GPU line
            gpuText.ForeColor = p.Muted;
            gpuText.Padding = new Padding(0, S(8), 0, 0);
            gpuText.Text = "GPU: reading...";
            gpuText.AccessibleName = "Graphics card";

            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty, BackColor = p.Card };
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, S(13)));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bottom.Controls.Add(gpuText, 0, 0);
            bottom.Controls.Add(progressText, 0, 1);
            bottom.Controls.Add(bar, 0, 2);
            bottom.Controls.Add(logButtons, 0, 3);
            bottom.Controls.Add(logArea, 0, 4);

            listCard.Dock = DockStyle.Fill;                                  // the job list sits on a rounded card
            listCard.Padding = new Padding(S(12), S(10), S(12), S(12));
            listCard.Controls.Add(list);
            listCard.Controls.Add(emptyQueue);
            bottomCard.Dock = DockStyle.Fill;                                // GPU, progress and logs on a second card
            bottomCard.Padding = new Padding(S(16), S(6), S(16), S(14));
            bottomCard.Controls.Add(bottom);

            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterWidth = S(10);
            split.BackColor = p.Surface;
            split.Panel1.BackColor = p.Surface;
            split.Panel2.BackColor = p.Surface;
            split.Panel1.Controls.Add(listCard);
            split.Panel2.Controls.Add(bottomCard);
            list.SmallImageList = new ImageList { ImageSize = new Size(1, S(30)) };  // taller, airier rows

            var strip = new StatusStrip { BackColor = p.StatusStripBack, ForeColor = p.StatusStripFore, SizingGrip = false };
            status.Spring = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            strip.Items.Add(status);
            strip.Items.Add(awakeLabel);
            reportLabel.Spring = false;
            reportLabel.TextAlign = ContentAlignment.MiddleRight;
            reportLabel.LinkBehavior = LinkBehavior.HoverUnderline;
            reportLabel.LinkColor = p.PrimaryFill;
            reportLabel.VisitedLinkColor = p.PrimaryFill;
            reportLabel.ActiveLinkColor = p.PrimaryFill;
            reportLabel.Click += (s, e) => ShowMorningReport();
            reportLabel.Text = "Last report: never";
            strip.Items.Add(reportLabel);

            undoBar.Height = S(36);
            undoBar.Padding = new Padding(S(12), 0, S(12), 0);
            undoLink.LinkBehavior = LinkBehavior.HoverUnderline;
            undoLink.LinkClicked += (s, e) => UndoRemove();
            undoTimer.Interval = JobRemoval.Seconds * 1000;
            undoTimer.Tick += (s, e) => HideUndoBar();
            undoBar.Controls.Add(undoLink);
            PaintUndoBar();

            queuePage.Controls.Add(split);
            queuePage.Controls.Add(buttons);
            queuePage.Controls.Add(undoBar);                          // just above the status line
            queuePage.Controls.Add(strip);
        }

        void PaintUndoBar()
        {
            var p = DesktopStyle.Current;
            undoBar.BackColor = p.AccentTint;
            undoLink.BackColor = p.AccentTint;
            undoLink.ForeColor = p.Ink;
            undoLink.LinkColor = p.Accent;
            undoLink.ActiveLinkColor = p.Accent;
            undoLink.VisitedLinkColor = p.Accent;
            undoLink.DisabledLinkColor = p.Muted;
        }

        void ShowUndoBar()
        {
            if (pendingRemoval == null) return;
            undoLink.Text = pendingRemoval.Text;
            int at = undoLink.Text.LastIndexOf("Undo", StringComparison.Ordinal);
            undoLink.LinkArea = at < 0 ? new LinkArea(0, 0) : new LinkArea(at, 4);
            undoLink.Top = Math.Max(0, (undoBar.Height - undoLink.Height) / 2);
            undoLink.Left = undoBar.Padding.Left;
            PaintUndoBar();
            undoBar.Visible = true;
            undoTimer.Stop();
            undoTimer.Start();
        }

        void HideUndoBar()
        {
            undoTimer.Stop();
            pendingRemoval = null;                                    // only the last removal, and only while the bar shows
            undoBar.Visible = false;
        }

        void AddButton(FlowLayoutPanel row, DesktopButton button, string text, string tip, EventHandler click)
        {
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(S(61), S(34));
            button.Padding = new Padding(S(6), 0, S(6), 0);
            button.Margin = new Padding(0, 0, S(6), S(4));
            button.Click += click;
            buttonTips.SetToolTip(button, tip);
            row.Controls.Add(button);
        }

        void ShowPage(Control page, DesktopButton nav, string title)  // show one page, light up its sidebar button
        {
            foreach (var other in new Control[] { tonightPage, queuePage, settingsPage, clipsPage, upNextPage }) other.Visible = other == page;
            foreach (var button in new[] { tonightNav, queueNav, settingsNav, clipsNav, upNextNav }) button.Selected = button == nav;
            pageTitle.Text = title;
        }

        void ShowTonight()
        {
            ApplyConfiguredTheme();                                    // undo an unsaved theme preview from Settings
            ShowPage(tonightPage, tonightNav, "Tonight");
            UpdateTonight(clipsToo: true);
        }

        void ShowQueue()
        {
            ApplyConfiguredTheme();                                    // undo an unsaved theme preview from Settings
            ShowPage(queuePage, queueNav, "Queue");
        }

        void ShowSettings() => ShowSettings(false);

        void ShowSettings(bool proSection)
        {
            if (!settingsPage.Visible)
            {
                settingsPage.LoadFrom(cfg);
                ShowPage(settingsPage, settingsNav, "Settings");
            }
            if (proSection) settingsPage.ShowProSection();
        }

        void RemindAboutTrial()
        {
#if PRO && !PRO_OWNER
            if (cfg == null) return;
            var now = DateTime.UtcNow;
            var due = TrialNotice.Due(now, ProLicense.TrialEndsUtc, ProLicense.Licensed, owner: false, cfg.TrialThreeDayShown, cfg.TrialEndedShown);
            if (due == TrialNotice.Kind.None) return;
            string heading, body;
            if (due == TrialNotice.Kind.ThreeDays)
            {
                heading = TrialNotice.Text(now, ProLicense.TrialEndsUtc, false, false);
                body = "Live watch, Top clips and auto-post stay included until the trial ends.";
            }
            else
            {
                heading = "NightShift Pro";
                body = "Your Pro trial ended. Live watch, Top clips and auto-post need a key. Everything else stays free.";
            }
            int choice = DesktopMessage.Choose(this, "NightShift", heading, body, "Buy", "Later");
            TrialNotice.Mark(cfg, due);
            Save();
            if (choice == 0) Edition.OpenProPage();
#endif
        }

        void ShowClips()
        {
            ApplyConfiguredTheme();                                 // undo an unsaved theme preview from Settings
            ShowPage(clipsPage, clipsNav, "Clips");
            RefreshClips();
        }

        void ShowUpNext()
        {
            ApplyConfiguredTheme();
            ShowPage(upNextPage, upNextNav, "Up next");
            string ffmpeg = cfg != null && File.Exists(Config.BundledFfmpeg) ? Config.BundledFfmpeg : cfg?.FfmpegFor() ?? "";
            upNextPage.Activate(this, cfg?.Folder ?? "", ffmpeg);
        }

        void ShowSetupWizard()
        {
            var wizard = new SetupWizard(cfg, S);
            bool openClips = false;
            wizard.OpenClips += () => openClips = true;
            wizard.ShowDialog(this);
            if (openClips) ShowClips();
            else RefreshClips();
        }

        string ClipsFolder => cfg.ClipsFolder;

        void UpdateTonight(bool clipsToo = false)                     // feed the dashboard (once a second, even while hidden, for the GPU chart)
        {
            if (cfg == null || tonightPage == null) return;
            var s = new TonightSnapshot { Gpu = gpuNow, JobCount = cfg.Jobs.Count };
            s.State = runner.State switch
            {
                QueueState.Running => "Queue running",
                QueueState.Paused => "Paused",
                QueueState.WaitingForGame => "Waiting for a game",
                QueueState.WaitingForHours => "Outside run hours",
                QueueState.Resting => "GPU break",
                QueueState.CoolingDown => "Cooling down",
                _ => "Idle"
            };
            var cur = runner.Current;
            var next = cur ?? cfg.Jobs.FirstOrDefault(j => JobStatus.CanRun(j.Status));
            if (next != null)
            {
                s.Running = cur != null;
                s.JobName = next.Name;
                s.JobNumber = cfg.Jobs.IndexOf(next) + 1;
                s.Elapsed = next.ElapsedSeconds;
                if (cur != null)
                {
                    var parts = new System.Collections.Generic.List<string>();
                    if (cur.ProgressTotal > 0)
                    {
                        parts.Add((string.IsNullOrWhiteSpace(cur.ProgressLabel) ? "step" : cur.ProgressLabel.Trim()) + " " + cur.ProgressCurrent + " of " + cur.ProgressTotal);
                        s.Progress = (double)cur.ProgressCurrent / cur.ProgressTotal;
                    }
                    parts.Add("started " + DateTime.Now.AddSeconds(-cur.ElapsedSeconds).ToString("h:mm tt"));
                    s.JobDetail = string.Join("  ·  ", parts);
                    var fin = runner.CurrentFinish();
                    s.Finish = fin.HasValue ? "~" + fin.Value.ToString("h:mm tt") : "";
                }
                else s.JobDetail = runner.State == QueueState.Idle ? "Next up. Press Start on the Queue page to run it." : progressText.Text;
            }
            int at = cur != null ? cfg.Jobs.IndexOf(cur) : -1;
            var lastDone = cfg.Jobs.LastOrDefault(j => j.Status == JobStatus.Done);
            if (cur != null) s.Rows.Add(new TonightRow(at + 1, cur.Name, cur.Status,
                cur.ProgressTotal > 0 ? "Rendering " + (cur.ProgressCurrent * 100 / cur.ProgressTotal) + "%" : "Running"));
            foreach (var j in cfg.Jobs.Where(j => j != cur && JobStatus.CanRun(j.Status)).Take(3))
            {
                int est = runner.EstimatedSeconds(j);
                s.Rows.Add(new TonightRow(cfg.Jobs.IndexOf(j) + 1, j.Name, j.Status,
                    j.Status == JobStatus.Paused ? "Paused" : est > 0 ? "Queued  ·  ~" + Span(est) : "Queued"));
            }
            if (lastDone != null) s.Rows.Add(new TonightRow(cfg.Jobs.IndexOf(lastDone) + 1, lastDone.Name, lastDone.Status,
                "Done  ·  " + Span(lastDone.ElapsedSeconds)));
            tonightPage.ShowSnapshot(s);
            if (clipsToo) tonightPage.LoadClips(ClipsFolder, Path.Combine(cfg.Folder, "to-upload"));
        }

        static string Span(int seconds) => seconds >= 3600 ? (seconds / 3600) + "h " + (seconds % 3600 / 60) + "m" : Math.Max(1, seconds / 60) + "m";

        async Task ShowOllamaNotice()
        {
            if (!cfg.SetupDone || cfg.OllamaNoticeShown) return;   // new users get this inside the wizard; the flag stays for old configs
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(2) };
            try
            {
                using var response = await http.GetAsync("http://localhost:11434/api/tags");
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }                            // the local server is unavailable
            catch (TaskCanceledException) { }                           // the local server did not respond
            if (closing || IsDisposed) return;

            int choice = DesktopMessage.Choose(this, "NightShift", "Ollama is optional",
                "NightShift can make clips while Ollama is offline. For AI titles and clip selection, " +
                "install or start Ollama, then run this in PowerShell:\n\nollama pull gemma4:12b",
                "Open ollama.com", "OK");
            cfg.OllamaNoticeShown = true;
            Save();
            if (choice == 0)
            {
                try { Process.Start(new ProcessStartInfo("https://ollama.com/") { UseShellExecute = true })?.Dispose(); }
                catch (System.ComponentModel.Win32Exception ex) { AddEvent("Could not open ollama.com: " + ex.Message); }
            }
        }

        void RefreshClips()
        {
            lastClipsRefresh = Environment.TickCount64;
            string ffmpeg = cfg.FfmpegFor();
            clipsPage.RefreshRuns(ClipsFolder, ffmpeg == "" ? "ffmpeg.exe" : ffmpeg, runningClipFolder);
        }

        void OpenClipsFolder()
        {
            Directory.CreateDirectory(ClipsFolder);
            using var process = Process.Start(new ProcessStartInfo(ClipsFolder) { UseShellExecute = true });
        }

        void LoadConfig()
        {
            string path = Config.FindPath();                           // where nightshift.json is (or will be)
            try { cfg = Config.Load(path); }
            catch (Exception ex)                                       // the file has a mistake in it
            {
                DesktopMessage.Show("NightShift could not read its settings file:\n" + path + "\n\n" + ex.Message +
                    "\n\nFix the file (or delete it to start fresh) and open NightShift again.", "NightShift", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.Exit(1);                                   // can't go on without settings
            }
            ApplyConfiguredTheme();                                     // apply theme from config (System/Light/Dark)
            runner = new Runner(cfg);                                  // the engine
            runner.Logged += AddEvent;                                 // its messages go to the events tab
            runner.Changed += () =>
            {
                Save();
                RefreshAll();
                var activeClip = cfg.Jobs.FirstOrDefault(j => j.Status == JobStatus.Running && !string.IsNullOrWhiteSpace(j.ClipReview));
                string folder = activeClip == null ? null : cfg.FullPath(activeClip.WorkingFolder);
                if (string.Equals(runningClipFolder, folder, StringComparison.OrdinalIgnoreCase)) return;
                runningClipFolder = folder;
                if (clipsPage.Visible) RefreshClips();
            };
            runner.Alerted += (kind, title, msg) =>                    // alerts: pop-up, Discord, ntfy
            {
                popupReport = kind == AlertKind.MorningReport ? lastReportPath : null;  // what clicking this pop-up opens
                _ = SendAlert(cfg, title, msg);
            };
            runner.MorningReportReady += (shortText, html) => ShowMorningReportInWindow(shortText, html);  // morning report
#if PRO
            posters = new[] { PostTarget.Reels, PostTarget.Shorts, PostTarget.TikTok }
                .Select(target => new ReelsPoster(cfg, target: target)).ToArray();  // auto-post, beside the queue
            foreach (var poster in posters)
            {
                string title = poster.Target.Prefix + " failed";
                poster.Logged += AddEvent;
                poster.Failed += reason =>
                {
                    if (!Notifier.Wanted(cfg, AlertKind.JobFailed)) return;
                    popupReport = null;
                    _ = SendAlert(cfg, title, reason);
                };
            }
#endif
            eventsPath = Path.Combine(cfg.LogsFolder, "nightshift-events.log");
            AddEvent("Settings file: " + cfg.FilePath);

            JobDialog.QueueIsActive = () => runner != null && runner.State != QueueState.Idle;
        }

        bool Save()
        {
            try { cfg.Save(); lastSave = DateTime.Now; return true; }
            catch (Exception ex) { AddEvent("Could not save settings: " + ex.Message); return false; }
        }

        void AddEvent(string msg)                                      // one line in the events tab, the events file and the status bar
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
            events.AppendText(line + Environment.NewLine);
            status.Text = msg;
            try { Directory.CreateDirectory(cfg.LogsFolder); File.AppendAllText(eventsPath, line + Environment.NewLine); } catch { }
        }

        void OnTimer()                                                 // once a second
        {
#if PRO
            foreach (var poster in posters) poster.Tick(DateTime.Now);
#endif
            if (autoStartAt.HasValue && DateTime.Now >= autoStartAt.Value)  // the minute after a Windows start is up
            {
                autoStartAt = null;
                if (runner.State == QueueState.Idle) runner.Start();   // run the queue (unless you already did something)
            }
            var g = gpuNow;                                            // the latest GPU reading
            if (g != null)
            {
                runner.ReportGpu(g.Percent, DateTime.Now);             // lets the engine warn about an idle GPU
                runner.ReportTemp(g.TempC, DateTime.Now);              // and pause while the GPU is too hot (thermal guard)
                string words = GpuWords(g);
                if (gpuText.Text != words) gpuText.Text = words;
            }
            runner.Tick();                                             // let the engine work (includes morning report check)
            UpdateHotkey();                                            // the clip hotkey is NightShift's only while Live watch runs
            CheckClipAlerts();                                         // good new clips (every 20 s)
            CheckFootageCleanup();                                     // old re-cut footage (at startup, then once a day)
            if (clipsPage.Visible && runningClipFolder != null && runner.Current?.KeepRunningDuringGames == true &&
                Environment.TickCount64 - lastClipsRefresh >= 15000) RefreshClips();
            if (runner.JobRunning && (DateTime.Now - lastSave).TotalSeconds >= 60) Save();  // save the elapsed time every minute
            UpdateLogView();                                           // new log lines
            RefreshAll();                                              // redraw
            UpdateTonight(clipsToo: tonightPage.Visible);              // the dashboard (clip counts reload at most once a minute)

            // Check for updates periodically (once a day, handled by UpdateChecker)
            CheckForUpdateBanner();
        }

        DateTime lastUpdateBannerCheck = DateTime.MinValue;
        async void CheckForUpdateBanner()
        {
            // Only check once every 30 minutes to avoid spamming the manifest
            if (DateTime.UtcNow - lastUpdateBannerCheck < TimeSpan.FromMinutes(30)) return;
            lastUpdateBannerCheck = DateTime.UtcNow;

            var result = UpdateChecker.GetLastResult();
            if (result.UpdateAvailable && result.Manifest != null)
            {
                // Show banner on Tonight page
                tonightPage.ShowUpdateBanner(result);
            }
            else if (!string.IsNullOrEmpty(result.Error) && tonightPage.Visible)
            {
                // Could log the error to events
                // AddEvent("Update check: " + result.Error);
            }
        }

        Job Selected { get { return list.SelectedIndices.Count == 1 && list.SelectedIndices[0] < cfg.Jobs.Count ? cfg.Jobs[list.SelectedIndices[0]] : null; } }  // the selected job

        List<Job> SelectedJobs => list.SelectedIndices.Cast<int>().Where(i => i < cfg.Jobs.Count).OrderBy(i => i)
            .Select(i => cfg.Jobs[i]).ToList();                                // every selected job, in queue order

        void SelectRow(int i)
        {
            if (i < 0 || i >= list.Items.Count) return;
            list.SelectedIndices.Clear();
            list.Items[i].Selected = true;
            list.Items[i].Focused = true;
            // Only call EnsureVisible if not in BeginUpdate to avoid layout issues
            if (!_refreshAllInProgress)
            {
                list.EnsureVisible(i);
            }
            else
            {
                _revealRow = i;  // remember to scroll after BeginUpdate ends
            }
        }

        // Guard to prevent re-entrant RefreshAll calls
        bool _refreshAllInProgress = false;
        int _revealRow = -1;                    // row to scroll into view after BeginUpdate ends

        void RefreshAll()
        {
            if (cfg == null) return;

            // Ensure we're on the UI thread - if not, marshal and return
            if (InvokeRequired)
            {
                BeginInvoke(new Action(RefreshAll));
                return;
            }

            // Self-heal: if items exist but none visible (TopItem == null), force re-layout
            if (list.Items.Count > 0 && list.TopItem == null && list.IsHandleCreated)
            {
                list.Refresh();  // Force native control to re-layout
            }

            // Guard against re-entrancy
            if (_refreshAllInProgress)
            {
                return;
            }
            _refreshAllInProgress = true;

            try
            {
                emptyQueue.Visible = cfg.Jobs.Count == 0;
                list.Visible = cfg.Jobs.Count > 0;
                if (list.Items.Count != cfg.Jobs.Count)                    // jobs added or removed: rebuild the rows
                {
                    list.BeginUpdate();
                    try
                    {
                        list.Items.Clear();
                        foreach (var j in cfg.Jobs) list.Items.Add(new ListViewItem(new[] { "", "", "", "", "", "" }));
                    }
                    finally
                    {
                        list.EndUpdate();
                    }
                    // Invalidate the entire ListView area to clear any stray tooltip fragments or stale paint
                    if (list.IsHandleCreated) list.Invalidate(true);
                }

            bool running = runner.State == QueueState.Running;         // finish times only make sense while running
            DateTime? cursor = DateTime.Now;                           // when the jobs so far are expected to end
            for (int i = 0; i < cfg.Jobs.Count; i++)
            {
                var j = cfg.Jobs[i];
                var item = list.Items[i];
                string eta = "";
                if (j == runner.Current)                               // the running job
                {
                    cursor = runner.CurrentFinish();
                    eta = cursor.HasValue ? "~" + When(cursor.Value) : "?";
                }
                else if (running && JobStatus.CanRun(j.Status))        // a job still to come
                {
                    int length = cursor.HasValue ? runner.EstimatedSeconds(j) : 0;
                    if (length > 0)
                    {
                        cursor = cursor.Value.AddSeconds(Math.Max(60, length - j.ElapsedSeconds));
                        eta = "~" + When(cursor.Value);
                    }
                    else cursor = null;                                // one unknown length makes later times unknown
                }
                SetText(item, 0, (i + 1) + ". " + j.Name + (j.PauseAfter ? "  (then pause)" : ""));  // shows the one-time stop
                SetText(item, 1, j.Status);
                SetText(item, 2, ProgressWords(j));
                SetText(item, 3, j.ElapsedSeconds > 0 ? Clock(j.ElapsedSeconds) : "");
                SetText(item, 4, eta);
                SetText(item, 5, j.Note);
                var p = DesktopStyle.Current;
                Color c = j.Status == JobStatus.Running ? p.StatusRunning : j.Status == JobStatus.Failed ? p.StatusFailed :
                          j.Status == JobStatus.Paused ? p.StatusPaused : j.Status == JobStatus.Done ? p.StatusDone : p.Ink;
                if (item.ForeColor != c) item.ForeColor = c;           // colour by status
            }

            var cur = runner.Current;                                  // the progress line and bar
            if (cur != null)
            {
                if (followed != cur) { followed = cur; SelectRow(cfg.Jobs.IndexOf(cur)); ShowLogFor(cur); }  // a job just started: show it
                var fin = runner.CurrentFinish();
                string p = ProgressWords(cur);
                progressText.Text = cur.Name + (p != "" ? ":  " + p : "") + "   |   " + Clock(cur.ElapsedSeconds) + " elapsed" + (fin.HasValue ? "   |   finish ~" + When(fin.Value) : "");
                if (cur.ProgressTotal > 0)
                {
                    if (bar.Style != ProgressBarStyle.Continuous) bar.Style = ProgressBarStyle.Continuous;
                    bar.Value = Math.Max(0, Math.Min(1000, cur.ProgressCurrent * 1000 / cur.ProgressTotal));
                }
                else if (bar.Style != ProgressBarStyle.Marquee) bar.Style = ProgressBarStyle.Marquee;  // no numbers yet: a moving bar
            }
            else
            {
                if (bar.Style != ProgressBarStyle.Continuous) bar.Style = ProgressBarStyle.Continuous;
                bar.Value = 0;
                int left = cfg.Jobs.Count(j => JobStatus.CanRun(j.Status));
                switch (runner.State)
                {
                    case QueueState.WaitingForGame:
                        progressText.Text = "Waiting for " + string.Join(", ", runner.GamesSeen) + " to close. Jobs left: " + left + "."; break;
                    case QueueState.Paused:
                        progressText.Text = "Paused. Press Resume to carry on. Jobs left: " + left + "."; break;
                    case QueueState.WaitingForHours:
                        progressText.Text = "Outside run hours: starts again at " + When(cfg.NextRunStart(DateTime.Now)) + ". Jobs left: " + left + "."; break;
                    case QueueState.Resting:
                        progressText.Text = "GPU break until " + When(runner.RestUntil) + ". Jobs left: " + left + "."; break;
                    case QueueState.CoolingDown:
                        progressText.Text = "Cooling down: " + (runner.LastTempC.HasValue ? runner.LastTempC.Value.ToString("0") + " °C" : "temperature n/a") +
                            ", resumes at " + cfg.ThermalResumeC + " °C. Jobs left: " + left + "."; break;
                    case QueueState.Running:
                        progressText.Text = runner.ChecksRunning > 0 && left == 0 ? "Waiting for the output check to finish..." : "Starting the next job..."; break;
                    default:
                        progressText.Text = left > 0 ? "Idle. Press Start to run " + left + " job(s)." : "Idle. Nothing left to run: add a job, or Reset one."; break;
                }
            }

            string state = runner.State == QueueState.WaitingForGame ? "waiting for game"
                         : runner.State == QueueState.WaitingForHours ? "outside run hours"
                         : runner.State == QueueState.Resting ? "GPU break"
                         : runner.State == QueueState.CoolingDown ? "cooling down"
                         : runner.State.ToString().ToLowerInvariant();
            string title = "NightShift - " + state;
            if (Text != title) Text = title;
            RefreshButtons();
        }
        finally
        {
            _refreshAllInProgress = false;
        }
        // Scroll to the running job after BeginUpdate/EndUpdate is fully complete
        if (_revealRow >= 0 && list.IsHandleCreated)
        {
            list.EnsureVisible(_revealRow);
            _revealRow = -1;
        }
    }

        void RefreshButtons()
        {
            if (cfg == null) return;
            var sel = Selected;
            bool busy = sel != null && sel == runner.Current;          // the selected job is the running one
            bool testRunning = JobDialog.TestIsRunning;
            startBtn.Enabled = !testRunning && runner.State == QueueState.Idle && cfg.Jobs.Any(j => JobStatus.CanRun(j.Status));
            pauseBtn.Enabled = runner.State != QueueState.Idle && runner.State != QueueState.Paused;  // working, or waiting to work
            resumeBtn.Enabled = runner.State == QueueState.Paused;
            editBtn.Enabled = sel != null && !busy;
            bool anyIdle = SelectedJobs.Any(job => job != runner.Current);   // one or more jobs that aren't running
            removeBtn.Enabled = anyIdle;
            resetBtn.Enabled = anyIdle;
            upBtn.Enabled = sel != null && cfg.Jobs.IndexOf(sel) > 0;
            downBtn.Enabled = sel != null && cfg.Jobs.IndexOf(sel) < cfg.Jobs.Count - 1;
            string awake = KeepAwake.IsOn ? "PC kept awake" : "";      // show when we're keeping the PC awake
            if (awakeLabel.Text != awake) awakeLabel.Text = awake;
        }

        void OnThemeChanged()                                           // theme changed: re-apply colours to all controls
        {
            if (InvokeRequired) { BeginInvoke(new Action(OnThemeChanged)); return; }
            ApplyTheme();
        }

        void ApplyTheme()                                               // walk the control tree and apply current palette
        {
            var p = DesktopStyle.Current;
            BackColor = p.Surface;
            ForeColor = p.Ink;
            queuePage.BackColor = p.Surface;
            pageTitle.ForeColor = p.Ink;
            if (pageTitle.Parent != null) pageTitle.Parent.BackColor = p.Surface;                  // the title strip
            if (pageTitle.Parent?.Parent != null) pageTitle.Parent.Parent.BackColor = p.Surface;    // the window shell
            if (queuePage.Parent != null) queuePage.Parent.BackColor = p.Surface;                  // the page holder
            reportLabel.LinkColor = reportLabel.VisitedLinkColor = reportLabel.ActiveLinkColor = p.PrimaryFill;
            bar.Invalidate();

            // Sidebar
            if (Controls.Count > 0 && Controls[0] is TableLayoutPanel shell)
            {
                if (shell.Controls.Count > 0 && shell.Controls[0] is Panel sidebar)
                {
                    sidebar.BackColor = p.Rail;
                    foreach (Control c in sidebar.Controls)
                    {
                        if (c is FlowLayoutPanel nav)
                        {
                            nav.BackColor = p.Rail;
                            foreach (Control nc in nav.Controls)
                            {
                                if (nc is Label lbl) lbl.ForeColor = p.Ink;
                            }
                        }
                    }
                }
                // Vertical divider
                if (shell.Controls.Count > 1 && shell.Controls[1] is Panel divider)
                    divider.BackColor = p.Line;
            }

            // Split container and its two cards
            split.BackColor = p.Surface;
            split.Panel1.BackColor = p.Surface;
            split.Panel2.BackColor = p.Surface;
            listCard.Invalidate();
            bottomCard.Invalidate();

            // ListView
            list.BackColor = p.Card;
            list.ForeColor = p.Ink;

            // Empty queue label
            emptyQueue.ForeColor = p.Muted;
            emptyQueue.BackColor = p.Card;

            // Progress text
            progressText.ForeColor = p.Muted;
            gpuText.ForeColor = p.Muted;

            // Log area
            foreach (var box in new[] { jobLog, events })
            {
                box.BackColor = p.TextBoxBack;
                box.ForeColor = p.TextBoxFore;
            }

            // Log area panel
            foreach (Control c in bottomCard.Controls)
            {
                if (c is TableLayoutPanel bottom)
                {
                    bottom.BackColor = p.Card;
                    foreach (Control bc in bottom.Controls)
                    {
                        if (bc is Panel logArea) logArea.BackColor = p.TextBoxBack;
                        if (bc is FlowLayoutPanel || bc is Label) bc.BackColor = p.Card;
                        if (bc is FlowLayoutPanel logBtns)
                        {
                            foreach (Control lc in logBtns.Controls)
                                if (lc is DesktopButton db) db.Invalidate();
                        }
                    }
                }
            }

            PaintUndoBar();

            // Status strip
            if (queuePage.Controls.Count > 0)
            {
                foreach (Control c in queuePage.Controls)
                    if (c is StatusStrip strip)
                    {
                        strip.BackColor = p.StatusStripBack;
                        strip.ForeColor = p.StatusStripFore;
                    }
            }

            // Context menu (jobMenu)
            jobMenu.BackColor = p.Surface;
            jobMenu.ForeColor = p.Ink;
            jobMenu.Renderer = new ToolStripProfessionalRenderer(new MenuColorTable(p));

            // Native scrollbars and header, then list item colours (status colours)
            ApplyListViewTheme();
            RefreshAll();
            list.Invalidate();

            // Dark title bar
            if (IsHandleCreated)
                DarkTitleBar.Set(Handle, DesktopStyle.CurrentMode == ThemeMode.Dark);
        }

        void DrawListHeader(object sender, DrawListViewColumnHeaderEventArgs e)  // a column header in the current palette
        {
            var p = DesktopStyle.Current;
            using (var back = new SolidBrush(p.Card)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var line = new Pen(p.Line))
            {
                e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                if (e.ColumnIndex < list.Columns.Count - 1)
                    e.Graphics.DrawLine(line, e.Bounds.Right - 1, e.Bounds.Top + S(6), e.Bounds.Right - 1, e.Bounds.Bottom - S(6));
            }
            var text = Rectangle.Inflate(e.Bounds, -S(6), 0);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, list.Font, text, p.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        void DrawListCell(object sender, DrawListViewSubItemEventArgs e)  // one cell: palette background, status-coloured text
        {
            var p = DesktopStyle.Current;
            var bounds = e.Bounds;
            if (e.ColumnIndex == 0) bounds.Width = list.Columns[0].Width;   // the first cell's bounds cover the whole row
            using (var back = new SolidBrush(p.Card)) e.Graphics.FillRectangle(back, bounds);
            if (e.Item.Selected)                                           // a rounded blue highlight across the row
            {
                var row = e.Item.Bounds;
                row.Width = Math.Min(row.Width, list.ClientSize.Width) - 1;
                e.Graphics.SetClip(bounds);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var path = DesktopStyle.Rounded(new RectangleF(row.X + 1, row.Y + 2, row.Width - 2, row.Height - 4), S(8));
                using var fill = new SolidBrush(p.AccentTint);
                e.Graphics.FillPath(fill, path);
                e.Graphics.ResetClip();
            }
            else if (e.ItemIndex < list.Items.Count - 1)                  // a faint divider between rows
                using (var line = new Pen(Color.FromArgb(DesktopStyle.CurrentMode == ThemeMode.Dark ? 60 : 255, p.CardLine)))
                    e.Graphics.DrawLine(line, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
            var text = Rectangle.Inflate(bounds, -S(6), 0);
            if (e.ColumnIndex == 1 && e.SubItem.Text.Length > 0)          // status as a small pill
            {
                var size = TextRenderer.MeasureText(e.SubItem.Text, list.Font);
                var pill = new RectangleF(text.X - S(2), bounds.Y + (bounds.Height - S(22)) / 2f, Math.Min(size.Width + S(10), text.Width + S(4)), S(22));
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var pp = DesktopStyle.Rounded(pill, S(11));
                using var pb = new SolidBrush(Color.FromArgb(DesktopStyle.CurrentMode == ThemeMode.Dark ? 34 : 28, e.Item.ForeColor));
                e.Graphics.FillPath(pb, pp);
                text = Rectangle.Round(new RectangleF(pill.X + S(5), bounds.Y, pill.Width, bounds.Height));
            }
            bool runningRow = e.Item.ForeColor == p.StatusRunning;
            Color color = e.ColumnIndex == 1 ? e.Item.ForeColor                  // the status pill keeps the status colour
                : e.ColumnIndex == 0 ? (runningRow ? p.AccentLight : p.Ink)     // job names stay readable
                : runningRow ? p.Ink : p.Muted;                                  // details are quieter
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, text, color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        const int LVM_GETHEADER = 0x101F;
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        void ApplyListViewTheme()                                      // dark or light scrollbars and header area for the native parts
        {
            bool dark = DesktopStyle.CurrentMode == ThemeMode.Dark;
            if (list.IsHandleCreated)
            {
                SetWindowTheme(list.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);  // dark scrollbars (ThemedListView clears the column lines it draws)
                IntPtr header = SendMessage(list.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero) SetWindowTheme(header, dark ? "DarkMode_ItemsView" : "ItemsView", null);  // the empty part right of the last column
                list.Invalidate(true);
            }
            foreach (var box in new[] { jobLog, events })
                if (box.IsHandleCreated) SetWindowTheme(box.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
        }

        // Read system theme from Windows registry (HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme)
        static bool IsSystemLightTheme() { return DesktopStyle.IsSystemLight(); }

        // Get effective theme mode based on config (System/Light/Dark)
        ThemeMode GetEffectiveThemeMode()
        {
            if (cfg.Theme != ThemeMode.System)
                return cfg.Theme;
            return IsSystemLightTheme() ? ThemeMode.Light : ThemeMode.Dark;
        }

        // Apply theme on startup and when config changes
        void ApplyConfiguredTheme()
        {
            var mode = GetEffectiveThemeMode();
            DesktopStyle.SetTheme(mode);
            // ApplyListViewTheme is called from ApplyTheme which is triggered by ThemeChanged event
        }

        // Handle system theme change messages (WM_SETTINGCHANGE / WM_THEMECHANGED)
        const int WM_SETTINGCHANGE = 0x001A;
        const int WM_THEMECHANGED = 0x031A;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == LiveHotkey.WM_HOTKEY && m.WParam.ToInt32() == LiveHotkey.Id)
            {
                ClipHotkeyPressed();
                return;
            }
            base.WndProc(ref m);
            if ((m.Msg == WM_SETTINGCHANGE || m.Msg == WM_THEMECHANGED) && cfg?.Theme == ThemeMode.System)
            {
                // System theme may have changed; re-evaluate
                var newMode = IsSystemLightTheme() ? ThemeMode.Light : ThemeMode.Dark;
                if (newMode != DesktopStyle.CurrentMode)
                {
                    DesktopStyle.SetTheme(newMode);
                }
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        static void SetText(ListViewItem item, int col, string text)  // change a cell only if it differs (no flicker)
        {
            if (item.SubItems[col].Text != text) item.SubItems[col].Text = text;
        }

        static string ProgressWords(Job j)                             // "clip 10/19", or "" if none
        {
            if (j.Status == JobStatus.Done) return "done";             // finished
            if (j.Status != JobStatus.Running || j.ProgressTotal <= 0) return "";  // no numbers to show
            return (string.IsNullOrWhiteSpace(j.ProgressLabel) ? "" : j.ProgressLabel.Trim() + " ") + j.ProgressCurrent + "/" + j.ProgressTotal;
        }

        static string Clock(int seconds) { var t = TimeSpan.FromSeconds(seconds); return (int)t.TotalHours + t.ToString(@"\:mm\:ss"); }  // 1:02:11

        static string When(DateTime t) { return t.Date == DateTime.Today ? t.ToString("h:mm tt") : t.ToString("ddd h:mm tt"); }     // 3:40 AM, or Sat 3:40 AM

        void ShowLogFor(Job job)                                       // show a job's log in the Job log tab
        {
            string path = job == null ? null : runner.LogPathFor(job);
            if (job == viewJob && path == viewPath) return;            // already showing it
            viewJob = job;
            viewPath = path;
            jobLog.Clear();
            viewTail = path == null ? null : new LogTail(path, 64 * 1024);  // the last 64 KB, then new lines as they come
            if (path != null && !File.Exists(path)) jobLog.AppendText("(no log yet: " + path + ")" + Environment.NewLine);
            UpdateLogView();
        }

        void UpdateLogView()
        {
            if (viewTail == null) return;
            var lines = viewTail.ReadNew();
            if (lines.Count == 0) return;
            if (jobLog.TextLength > 400000) jobLog.Text = jobLog.Text.Substring(jobLog.TextLength - 200000);  // keep the box from growing forever
            jobLog.AppendText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
        }

        void AddJob()
        {
            var j = new Job();
            if (!JobDialog.Edit(this, j, "Add job")) return;           // cancelled
            cfg.Jobs.Add(j);
            Save();
            RefreshAll();
            SelectRow(cfg.Jobs.Count - 1);
        }

        void EditJob()
        {
            var j = Selected;
            if (j == null) return;
            if (j == runner.Current) { DesktopMessage.Show(this, "Pause the queue before editing the running job.", "NightShift"); return; }
            var copy = j.Copy();                                       // edit a copy, so Cancel changes nothing
            if (!JobDialog.Edit(this, copy, "Edit job")) return;
            int i = cfg.Jobs.IndexOf(j);
            cfg.Jobs[i] = copy;
            Save();
            viewJob = null;                                            // its log file may have changed
            RefreshAll();
            ShowLogFor(copy);
        }

        void RemoveJob()
        {
            var jobs = SelectedJobs.Where(job => job != runner.Current).ToList();   // the running job stays
            if (jobs.Count == 0) return;
            string what = jobs.Count == 1 ? "\"" + jobs[0].Name + "\"" : jobs.Count + " jobs";
            if (DesktopMessage.Show(this, "Remove " + what + " from the queue?\n(Their files are not touched.)", "NightShift", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            int i = cfg.Jobs.IndexOf(jobs[0]);
            pendingRemoval = JobRemoval.Take(cfg.Jobs, jobs, DateTime.UtcNow);      // replaces any removal still on the bar
            Save();
            ShowUndoBar();
            RefreshAll();
            SelectRow(Math.Min(i, cfg.Jobs.Count - 1));
        }

        void UndoRemove()
        {
            if (pendingRemoval == null || !pendingRemoval.Active(DateTime.UtcNow)) return;
            int i = pendingRemoval.Items[0].Index;
            if (!pendingRemoval.Undo(cfg.Jobs, DateTime.UtcNow)) return;
            HideUndoBar();
            Save();
            RefreshAll();
            SelectRow(Math.Min(i, Math.Max(0, cfg.Jobs.Count - 1)));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Z) && queuePage.Visible && undoBar.Visible)
            {
                UndoRemove();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void MoveJob(int by)
        {
            var j = Selected;
            if (j == null) return;
            int i = cfg.Jobs.IndexOf(j), to = i + by;
            if (to < 0 || to >= cfg.Jobs.Count) return;
            cfg.Jobs.RemoveAt(i);
            cfg.Jobs.Insert(to, j);
            Save();
            RefreshAll();
            SelectRow(to);
        }

        void ResetJob()
        {
            var jobs = SelectedJobs.Where(job => job != runner.Current).ToList();
            if (jobs.Count == 0) return;
            foreach (var j in jobs)
            {
                j.Status = JobStatus.Waiting;                          // runs again next time
                j.ElapsedSeconds = 0;
                j.Failures = 0;
                j.Note = "";
            }
            Save();
            RefreshAll();
        }

        void AddLiveWatch()                                            // Clips page > "Live watch"
        {
#if PRO
            if (!ProLicense.Require(this, "Live watch")) return;
            AddFromTemplate(typeof(LiveWatchTemplate));
#else
            Edition.ShowProOffer(this, "Live watch", Edition.LiveWatchPitch);
#endif
        }
        void AddTopClips()                                             // Clips page > "Top clips"
        {
#if PRO
            if (!ProLicense.Require(this, "Top clips")) return;
            AddFromTemplate(typeof(TopClipsTemplate));
#else
            Edition.ShowProOffer(this, "Top clips", Edition.TopClipsPitch);
#endif
        }
        void AddFromTemplate(Type initialTemplate = null)              // "From template": a few fields in, a set of jobs out
        {
            var jobs = JobDialog.FromTemplate(this, cfg, initialTemplate);
            if (jobs == null || jobs.Count == 0) return;               // cancelled
            cfg.Jobs.AddRange(jobs);                                   // add them to the end of the queue
            Save();
            AddEvent("Added " + jobs.Count + " job(s) from a template: " + string.Join(", ", jobs.Select(j => j.Name)) + ".");
            RefreshAll();
            if (initialTemplate != null) ShowQueue();
            SelectRow(cfg.Jobs.Count - jobs.Count);
        }

        void TogglePauseAfter()                                        // right-click > "Pause the queue after this one"
        {
            var j = Selected;
            if (j == null) return;
            j.PauseAfter = !j.PauseAfter;                              // switch it on or off
            Save();
            AddEvent(j.PauseAfter ? "The queue will pause after " + j.Name + "." : "No pause after " + j.Name + ".");
            RefreshAll();
        }

        void TrimExportJob()                                           // right-click > "Trim & Export"
        {
            var j = Selected;
            if (j == null || j.Status != JobStatus.Done) return;
            TrimExportDialog.Show(this, j, cfg, S);
        }

        bool HasResolvableOutput(Job job)                           // can we find an output file or folder for this job?
        {
            if (job == null) return false;
            if (!string.IsNullOrWhiteSpace(job.ClipReview))
                return Directory.Exists(Path.GetDirectoryName(cfg.FullPath(job.ClipReview)));
            string doneFile = cfg.FullPath(job.DoneIfExists);
            if (!string.IsNullOrWhiteSpace(doneFile) && File.Exists(doneFile)) return true;
            if (!string.IsNullOrWhiteSpace(doneFile) && Directory.Exists(Path.GetDirectoryName(doneFile))) return true;
            return false;
        }

        void OpenOutputFolder()                                     // right-click > "Open Output Folder"
        {
            var j = Selected;
            if (j == null || j.Status != JobStatus.Done) return;

            string doneFile = cfg.FullPath(j.DoneIfExists);
            string targetPath = null;

            if (!string.IsNullOrWhiteSpace(j.ClipReview))
            {
                targetPath = Path.GetDirectoryName(cfg.FullPath(j.ClipReview));
            }
            else if (!string.IsNullOrWhiteSpace(doneFile) && File.Exists(doneFile))
            {
                targetPath = doneFile;  // select the file
            }
            else if (!string.IsNullOrWhiteSpace(doneFile))
            {
                string dir = Path.GetDirectoryName(doneFile);
                if (Directory.Exists(dir)) targetPath = dir;  // open the folder
            }

            if (targetPath == null)
            {
                DesktopMessage.Show(this, "Could not locate an output file or folder for this job.\n\nThe job's \"Done if this file exists\" path is not set or does not exist.", "NightShift", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                if (File.Exists(targetPath))
                    Process.Start("explorer.exe", "/select,\"" + targetPath + "\"");
                else
                    Process.Start("explorer.exe", "\"" + targetPath + "\"");
            }
            catch (Exception ex)
            {
                AddEvent("Could not open output folder: " + ex.Message);
            }
        }

        void OpenClipReview()
        {
            var job = Selected;
            if (job == null || job.Status != JobStatus.Done) return;
            string page = cfg.FullPath(job.ClipReview);
            if (!File.Exists(page)) return;
            try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
            catch (Exception ex) { AddEvent("Could not open clip review: " + ex.Message); }
        }

        async Task<bool> SendAlert(Config settings, string title, string msg, (string Folder, int Number)? clip = null, string picture = null)
        {                                                              // one alert: a Windows pop-up and/or web messages
            AddEvent("Alert: " + title + ": " + msg.Replace("\n", "; "));
            popupClip = clip;                                          // what clicking this pop-up opens (null = just the window)
            if (settings.AlertPopup) ShowPopup(title, msg);            // the pop-up
            var web = Notifier.Build(settings, title, msg, picture);   // Discord / ntfy, if set up (Discord can take the clip's picture)
            if (web.Count == 0) return true;                           // only the pop-up was wanted
            return await Notifier.Send(web, line => BeginInvoke(new Action(() => AddEvent(line))));  // false if a web message failed
        }

        void ShowPopup(string title, string msg)                       // a Windows notification (a balloon from a hidden-until-needed icon)
        {
            alertIcon.Visible = true;                                  // Windows needs the icon to show the pop-up
            alertIcon.ShowBalloonTip(10000, "NightShift: " + title, msg.Length > 250 ? msg.Substring(0, 247) + "..." : msg, ToolTipIcon.Info);
            alertIconTimer.Stop();
            alertIconTimer.Start();                                    // hide the icon again in 30 s
        }

        void ShowFromAlert()                                           // clicking a pop-up brings NightShift to the front
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        void TestAlerts()                                              // the "Test alerts" button in Settings
        {
            var trial = new Config();                                  // a throwaway copy, so unsaved boxes can be tried
            settingsPage.ApplyAlertsTo(trial);
            string title = "Test alert", msg = "This is a test from NightShift. Alerts work.";
            popupClip = null;
            ShowPopup(title, msg);                                     // always show the pop-up for a test
            var web = Notifier.Build(trial, title, msg);
            if (web.Count == 0) { DesktopMessage.Show(this, "A test pop-up was shown.\n\nNo Discord webhook or ntfy topic is set, so nothing would be posted.", "NightShift"); return; }
            var answer = DesktopMessage.Show(this, "A test pop-up was shown. These would be posted:\n\n" + Notifier.Preview(web) + "\n\nSend them now?",
                "NightShift", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) _ = Notifier.Send(web, line => BeginInvoke(new Action(() => AddEvent(line))));
        }

        static string GpuWords(GpuSample g)                            // "GPU 87%  |  memory 17.2 / 20.0 GB  |  62 °C"
        {
            if (g.Error != null) return "GPU: not available (" + g.Error + ")";
            string pct = g.Percent.HasValue ? g.Percent.Value.ToString("0") + "%" : "...";
            string mem = "memory " + Gpu.GB(g.UsedBytes) + (g.TotalBytes > 0 ? " / " + Gpu.GB(g.TotalBytes) : "") + " GB";
            string temp = g.TempC.HasValue ? g.TempC.Value.ToString("0") + " °C" : "temperature n/a";
            return "GPU " + pct + "   |   " + mem + "   |   " + temp;
        }

        void OpenFolder()
        {
            try { Process.Start("explorer.exe", "\"" + cfg.Folder + "\""); } catch (Exception ex) { AddEvent("Could not open the folder: " + ex.Message); }
        }

        string lastReportPath;                                         // the newest morning report file
        string popupReport;                                            // the report the current pop-up opens (null = none)
        (string Folder, int Number)? popupClip;                        // the clip the current pop-up opens (null = none)

        /// The "Last report" link: opens the newest saved report (it never rebuilds one).
        void ShowMorningReport()
        {
            string path = lastReportPath;
            if (path == null || !File.Exists(path))                    // e.g. after a restart: find the newest on disk
            {
                try
                {
                    path = new DirectoryInfo(cfg.LogsFolder).GetFiles("*report-*.html")
                        .OrderByDescending(f => f.LastWriteTime).Select(f => f.FullName).FirstOrDefault();
                }
                catch { path = null; }
            }
            if (path == null) { DesktopMessage.Show(this, "No morning report has been made yet.", "NightShift"); return; }
            OpenReport(path);
        }

        void OpenReport(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { AddEvent("Could not open the report: " + ex.Message); }
        }

        /// The runner made a morning report: save it (the alert that follows carries the pop-up). It isn't opened by itself.
        void ShowMorningReportInWindow(string shortText, string html)
        {
            try
            {
                Directory.CreateDirectory(cfg.LogsFolder);
                string path = Path.Combine(cfg.LogsFolder, "report-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm") + ".html");  // one file per report
                File.WriteAllText(path, html);
                lastReportPath = path;
                AddEvent("Morning report saved: " + path);
                reportLabel.Text = "Last report: " + DateTime.Now.ToString("ddd HH:mm");
            }
            catch (Exception ex) { AddEvent("Could not save the morning report: " + ex.Message); }
        }

        // ---- Clip hotkey (Live watch) -------------------------------------------------------------------------------
        string hotkeyHeld;                                             // the combo NightShift holds now (null = none)
        string hotkeyRefused;                                          // a combo Windows refused (said once in the events)

        /// Holds the clip hotkey while a Live watch job runs, and lets go of it when it stops or the setting changes.
        void UpdateHotkey()
        {
            if (cfg == null || !IsHandleCreated || closing) return;
            bool live = runner?.Current?.KeepRunningDuringGames == true && runningClipFolder != null;
            string want = live ? cfg.ClipHotkey ?? "" : "";
            if (string.Equals(want, hotkeyHeld ?? "", StringComparison.OrdinalIgnoreCase)) return;
            if (hotkeyHeld != null)
            {
                LiveHotkey.Unregister(Handle, LiveHotkey.Id);
                hotkeyHeld = null;
            }
            if (want.Length == 0) return;
            if (LiveHotkey.Register(Handle, LiveHotkey.Id, want))
            {
                hotkeyHeld = want;
                hotkeyRefused = null;
                AddEvent("Clip hotkey " + want + " is on while Live watch runs.");
            }
            else if (!string.Equals(hotkeyRefused, want, StringComparison.OrdinalIgnoreCase))
            {
                hotkeyRefused = want;
                AddEvent("The clip hotkey " + want + " is taken by another app. Pick another in Settings > Clipper.");
            }
        }

        void ClipHotkeyPressed()
        {
            var folders = ClipLibrary.RunningFolders(runningClipFolder);
            var reached = LiveHotkey.Request(folders, DateTimeOffset.UtcNow);
            if (reached.Count == 0)
            {
                AddEvent("Clip hotkey: no Live watch is running.");
                return;
            }
            System.Media.SystemSounds.Asterisk.Play();
            popupClip = null;
            popupReport = null;
            ShowPopup("Clip marked", reached.Count == 1 ? "The last moments will be clipped." : "The last moments will be clipped on " + reached.Count + " channels.");
            AddEvent("Clip hotkey pressed: marked a clip in " + string.Join(", ", reached.Select(Path.GetFileName)) + ".");
        }

        // ---- Clip alerts -------------------------------------------------------------------------------------------
        ClipAlerts clipAlerts;
        DateTime nextClipScan, clipAlertsSince;
        bool clipScanBusy;

        async void CheckClipAlerts()
        {
            if (cfg == null || clipScanBusy || closing || DateTime.Now < nextClipScan) return;
            nextClipScan = DateTime.Now.AddSeconds(20);
            if (!Notifier.Wanted(cfg, AlertKind.ClipMade))
            {
                clipAlertsSince = default;                             // off: clips made meanwhile never alert later
                return;
            }
            if (clipAlertsSince == default) clipAlertsSince = DateTime.Now.AddSeconds(-30);
            clipAlerts ??= new ClipAlerts(cfg.Folder);
            var alerts = clipAlerts;
            string folder = ClipsFolder, running = runningClipFolder;
            double minimum = cfg.ClipAlertMinScore;
            var since = clipAlertsSince;
            clipScanBusy = true;
            try
            {
                List<ClipAlertMessage> due;
                try
                {
                    due = await Task.Run(() =>
                    {
                        alerts.Scan(ClipLibrary.Load(folder, running), minimum, since, DateTime.Now);
                        return alerts.Due(DateTime.Now);
                    });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { due = null; }
                catch (Exception ex)                                   // never let a scan crash the window
                {
                    alerts.Failed(DateTime.Now);
                    TryAddEvent("Clip alerts failed: " + ex.Message);
                    return;
                }
                if (due == null || closing || IsDisposed) { alerts.Failed(DateTime.Now); return; }
                if (due.Count == 0) return;
                bool sent = true;
                try
                {
                    foreach (var message in due)
                    {
                        popupReport = null;
                        if (!await SendAlert(cfg, message.Title, message.Text, (message.Folder, message.Number), message.Thumbnail))
                        {
                            sent = false;
                            break;
                        }
                    }
                }
                catch (Exception ex) { sent = false; TryAddEvent("Clip alerts failed: " + ex.Message); }
                if (sent) alerts.Sent(); else alerts.Failed(DateTime.Now);
            }
            finally { clipScanBusy = false; }
        }

        /// AddEvent that cannot throw (it runs from async callbacks that may fire while the window is closing).
        void TryAddEvent(string msg)
        {
            try { AddEvent(msg); } catch { }
        }

        // ---- Storage cleanup ---------------------------------------------------------------------------------------
        bool cleaning;
        DateTime nextCleanupCheck;

        /// The automatic cleanup: a minute after startup, then once a day, only when it's switched on.
        void CheckFootageCleanup()
        {
            if (cfg == null || cleaning || !cfg.CleanFootage || DateTime.Now < nextCleanupCheck) return;
            if (nextCleanupCheck == default)
            {
                nextCleanupCheck = DateTime.Now.AddMinutes(1);         // let startup settle first
                return;
            }
            nextCleanupCheck = DateTime.Now.AddHours(1);
            if (DateTime.Now - cfg.LastFootageClean < TimeSpan.FromDays(1)) return;
            cfg.LastFootageClean = DateTime.Now;
            Save();
            _ = CleanFootage(cfg.CleanFootageDays, ask: false);
        }

        void CleanUpNow(int days) => _ = CleanFootage(days, ask: true);

        /// Moves re-cut footage older than `days` to the Recycle Bin. "Clean up now" shows the list and asks first; the
        /// automatic one runs quietly at low priority and logs what it freed.
        async Task CleanFootage(int days, bool ask)
        {
            if (cleaning) return;
            cleaning = true;
            try
            {
                string clips = ClipsFolder, config = cfg.Folder;
                var running = ClipLibrary.RunningFolders(runningClipFolder);
                var plan = await Task.Run(() => FootageCleanup.Plan(clips, days, DateTime.Now, running, FootageCleanup.StagedTitles(config)));
                if (closing || IsDisposed) return;
                long bytes = plan.Sum(file => file.Bytes);
                if (plan.Count == 0)
                {
                    if (ask) DesktopMessage.Show(this, "No re-cut footage is older than " + days + " days.", "Clean up");
                    return;
                }
                if (ask)
                {
                    var runs = plan.Select(file => Path.GetFileName(Path.GetDirectoryName(file.FilePath) is string dir &&
                        string.Equals(Path.GetFileName(dir), "moments", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(dir) : Path.GetDirectoryName(file.FilePath)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    string list = string.Join("\n", runs.Take(8).Select(run => "  " + run)) + (runs.Count > 8 ? "\n  and " + (runs.Count - 8) + " more" : "");
                    if (DesktopMessage.Show(this, "Move " + plan.Count + (plan.Count == 1 ? " footage file" : " footage files") + " (" + FootageCleanup.Size(bytes) +
                        ") older than " + days + " days to the Recycle Bin?\n\nFrom:\n" + list +
                        "\n\nThe finished clips stay. These clips can't be trimmed or re-laid-out afterwards.",
                        "Clean up", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                }
                var (freed, failed) = await Task.Run(() =>
                {
                    var thread = System.Threading.Thread.CurrentThread;
                    var before = thread.Priority;
                    thread.Priority = System.Threading.ThreadPriority.BelowNormal;   // the cleanup never slows a render down
                    try { return FootageCleanup.Run(plan, FootageCleanup.RecycleQuietly); }
                    finally { thread.Priority = before; }
                });
                if (closing || IsDisposed) return;
                AddEvent("Cleanup: moved " + FootageCleanup.Size(freed) + " of re-cut footage older than " + days + " days to the Recycle Bin" +
                    (failed.Count > 0 ? "; " + failed.Count + " could not be moved (" + failed[0] + ")." : "."));
                if (ask)
                {
                    DesktopMessage.Show(this, "Moved " + FootageCleanup.Size(freed) + " to the Recycle Bin." +
                        (failed.Count > 0 ? "\n\n" + failed.Count + " could not be moved:\n" + string.Join("\n", failed.Take(4)) : ""), "Clean up");
                    settingsPage.MeasureStorage();
                }
                if (clipsPage.Visible) RefreshClips();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                AddEvent("Cleanup failed: " + ex.Message);
                if (ask && !IsDisposed) DesktopMessage.Show(this, "Could not clean up: " + ex.Message, "Clean up");
            }
            finally { cleaning = false; }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // During a crash-induced shutdown, suppress the "job running" prompt and proceed directly
            if (Program._crashShutdown)
            {
                // fall through to normal shutdown
            }
            else if (runner != null && runner.JobRunning && e.CloseReason == CloseReason.UserClosing)  // a job is running: ask first
            {
                var answer = DesktopMessage.Show(this, "A job is running. Closing NightShift stops it (it starts again next time you press Start).\n\nClose anyway?",
                    "NightShift", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) { e.Cancel = true; return; }
            }
            timer.Stop();
            closing = true;                                           // stop reading the GPU
            if (hotkeyHeld != null && IsHandleCreated) LiveHotkey.Unregister(Handle, LiveHotkey.Id);   // give the combo back
            hotkeyHeld = null;
            alertIcon.Visible = false;                                // no icon left behind
            alertIcon.Dispose();
#if PRO
            foreach (var poster in posters) poster.Stop();            // stop an upload in progress
#endif
            if (runner != null) runner.Shutdown();                    // stop the job and let the PC sleep again
            if (cfg != null) Save();
            base.OnFormClosing(e);
        }
    }
}
