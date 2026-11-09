// MainForm.cs - the main window: buttons, the job list, the progress bar and the log view.
using System;                       // basic .NET types
using System.Diagnostics;           // opening folders
using System.Drawing;               // colours, fonts, sizes
using System.IO;                    // files
using System.Linq;                  // Any()
using System.Windows.Forms;         // windows and controls

namespace NightShift
{
    public class MainForm : Form
    {
        Config cfg;                                                   // settings and jobs
        Runner runner;                                                // the queue engine
        float k = 1;                                                  // screen scale (1 = 100%, 1.5 = 150%)
        readonly ListView list = new ListView();                      // the job list
        readonly DesktopButton startBtn = new DesktopButton(), pauseBtn = new DesktopButton(), resumeBtn = new DesktopButton();
        readonly DesktopButton addBtn = new DesktopButton { Style = ButtonStyle.Primary }, editBtn = new DesktopButton(), removeBtn = new DesktopButton();
        readonly DesktopButton upBtn = new DesktopButton(), downBtn = new DesktopButton(), resetBtn = new DesktopButton();
        readonly DesktopButton queueNav = new DesktopButton(), settingsNav = new DesktopButton();
        readonly Panel queuePage = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        readonly Label pageTitle = new Label();
        readonly Label emptyQueue = new Label();
        readonly ToolTip buttonTips = new ToolTip();
        SettingsPage settingsPage;
        readonly Label progressText = new Label();                   // "short14: 10/19, 1:02:11 elapsed..."
        readonly ProgressBar bar = new ProgressBar();                 // the bar
        readonly TextBox jobLog = new TextBox(), events = new TextBox();  // the two log views
        readonly SplitContainer split = new SplitContainer();         // list on top, logs below
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel();  // the line at the bottom
        readonly ToolStripStatusLabel awakeLabel = new ToolStripStatusLabel();  // "PC kept awake"
        readonly Timer timer = new Timer();                           // ticks once a second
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
            BackColor = Color.White;
            ForeColor = DesktopStyle.Ink;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }  // the moon icon from the exe
            using (var g = CreateGraphics()) k = g.DpiX / 96f;        // how much the screen is scaled
            StartPosition = FormStartPosition.CenterScreen;           // open in the middle
            var workingArea = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(S(1140), workingArea.Width - S(32)), Math.Min(S(770), workingArea.Height - S(72)));
            MinimumSize = new Size(S(740), S(460));
            BuildLayout();                                            // make the controls
            LoadConfig();                                             // read nightshift.json
            timer.Interval = 1000;                                    // once a second...
            timer.Tick += (s, e) => OnTimer();                        // ...run OnTimer
            timer.Start();
            Shown += (s, e) => { PlaceSplitter(); RefreshAll(); };
            Resize += (s, e) => { if (!splitterPlaced) PlaceSplitter(); };  // started minimized: place it the first time the window opens up

            alertIcon.Icon = Icon ?? SystemIcons.Information;         // the pop-up shows NightShift's icon
            alertIcon.Text = "NightShift";
            alertIcon.BalloonTipClicked += (s, e) => ShowFromAlert(); // clicking the pop-up brings the window back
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
            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(178)));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.Controls.Add(BuildSidebar(), 0, 0);
            shell.Controls.Add(new Panel { BackColor = DesktopStyle.Line, Dock = DockStyle.Fill, Margin = Padding.Empty }, 1, 0);

            var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, S(66)));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pageTitle.Text = "Queue";
            pageTitle.Dock = DockStyle.Fill;
            pageTitle.TextAlign = ContentAlignment.MiddleLeft;
            pageTitle.Padding = new Padding(S(30), 0, 0, 0);
            pageTitle.Margin = Padding.Empty;
            pageTitle.Font = new Font("Segoe UI Semibold", 13f);
            main.Controls.Add(pageTitle, 0, 0);

            BuildQueuePage();
            settingsPage = new SettingsPage(S) { Dock = DockStyle.Fill, Visible = false };
            settingsPage.SaveRequested += (s, e) =>
            {
                string problem = settingsPage.Problem();                     // check the boxes first
                if (problem != null) { MessageBox.Show(this, problem, "NightShift"); return; }
                settingsPage.ApplyTo(cfg);
                try { Startup.Set(cfg.StartWithWindows); }                   // add or remove the "start with Windows" entry
                catch (Exception ex) { AddEvent("Could not change starting with Windows: " + ex.Message); }
                if (Save())
                {
                    AddEvent("Settings saved.");
                    ShowQueue();
                }
                else MessageBox.Show(this, "NightShift could not save the settings. See NightShift events for details.", "NightShift");
            };
            settingsPage.TestAlertRequested += (s, e) => TestAlerts();
            settingsPage.CancelRequested += (s, e) => ShowQueue();

            var pages = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            pages.Controls.Add(settingsPage);
            pages.Controls.Add(queuePage);
            main.Controls.Add(pages, 0, 1);
            shell.Controls.Add(main, 2, 0);
            Controls.Add(shell);
        }

        Control BuildSidebar()
        {
            var sidebar = new Panel { BackColor = DesktopStyle.Rail, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(S(11)) };
            var nav = new FlowLayoutPanel
            {
                BackColor = DesktopStyle.Rail, Dock = DockStyle.Top, AutoSize = true,
                FlowDirection = FlowDirection.TopDown, WrapContents = false
            };
            var brand = new Label
            {
                Text = "NightShift", Font = new Font("Segoe UI Semibold", 14f), TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(S(12), 0, 0, 0), Size = new Size(S(154), S(45)), Margin = new Padding(0, 0, 0, S(9))
            };
            nav.Controls.Add(brand);
            ConfigureNav(queueNav, "Queue", "\uE8FD", (s, e) => ShowQueue());
            ConfigureNav(settingsNav, "Settings", "\uE713", (s, e) => ShowSettings());
            queueNav.Selected = true;
            nav.Controls.Add(queueNav);
            nav.Controls.Add(settingsNav);

            var folder = new DesktopButton { Dock = DockStyle.Bottom };
            ConfigureNav(folder, "Open folder", "\uE8A5", (s, e) => OpenFolder());
            buttonTips.SetToolTip(folder, "Open the folder with settings and logs");
            sidebar.Controls.Add(nav);
            sidebar.Controls.Add(folder);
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
            list.MultiSelect = false;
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
            jobMenu.Items.Add("Edit", null, (s, e) => EditJob());
            jobMenu.Items.Add("Reset", null, (s, e) => ResetJob());
            jobMenu.Items.Add("Remove", null, (s, e) => RemoveJob());
            jobMenu.Opening += (s, e) =>                                    // set up the menu for the job under the mouse
            {
                var sel = Selected;
                if (sel == null) { e.Cancel = true; return; }               // clicked on empty space
                pauseAfterItem.Checked = sel.PauseAfter;
                pauseAfterItem.Enabled = JobStatus.CanRun(sel.Status) || sel.Status == JobStatus.Running;  // only jobs still to end
                trimExportItem.Enabled = sel.Status == JobStatus.Done;       // only completed jobs
                bool hasOutput = sel.Status == JobStatus.Done && HasResolvableOutput(sel);
                openOutputItem.Enabled = hasOutput;
                if (!hasOutput) openOutputItem.ToolTipText = "No output file or folder found for this job.";
                else openOutputItem.ToolTipText = null;
                bool busy = sel == runner.Current;
                jobMenu.Items[3].Enabled = jobMenu.Items[4].Enabled = jobMenu.Items[5].Enabled = jobMenu.Items[6].Enabled = !busy;  // can't edit/reset/remove the running job
            };
            list.MouseDown += (s, e) =>                                     // a right-click also selects the row under the mouse
            {
                if (e.Button != MouseButtons.Right) return;
                var hit = list.HitTest(e.Location).Item;
                if (hit != null) SelectRow(hit.Index);
            };
            list.ContextMenuStrip = jobMenu;
            list.SelectedIndexChanged += (s, e) => { if (Selected != null) ShowLogFor(Selected); RefreshButtons(); };

            emptyQueue.Dock = DockStyle.Fill;
            emptyQueue.Text = "Your queue is empty\r\n\r\nSelect Add job to schedule a script or program.";
            emptyQueue.TextAlign = ContentAlignment.MiddleCenter;
            emptyQueue.ForeColor = DesktopStyle.Muted;
            emptyQueue.BackColor = DesktopStyle.Rail;

            progressText.AutoSize = true;
            progressText.ForeColor = DesktopStyle.Muted;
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
                box.BackColor = DesktopStyle.Rail;
                box.ForeColor = DesktopStyle.Ink;
                box.BorderStyle = BorderStyle.None;
            }
            jobLog.AccessibleName = "Job log";
            events.AccessibleName = "NightShift events";

            var logArea = new Panel { Dock = DockStyle.Fill, BackColor = DesktopStyle.Rail, Padding = new Padding(S(10)) };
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
            gpuText.ForeColor = DesktopStyle.Muted;
            gpuText.Padding = new Padding(0, S(8), 0, 0);
            gpuText.Text = "GPU: reading...";
            gpuText.AccessibleName = "Graphics card";

            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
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

            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterWidth = S(5);
            split.BackColor = DesktopStyle.Rail;
            split.Panel1.BackColor = Color.White;
            split.Panel2.BackColor = Color.White;
            split.Panel1.Controls.Add(list);
            split.Panel1.Controls.Add(emptyQueue);
            split.Panel2.Controls.Add(bottom);

            var strip = new StatusStrip { BackColor = Color.White, ForeColor = DesktopStyle.Muted, SizingGrip = false };
            status.Spring = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            strip.Items.Add(status);
            strip.Items.Add(awakeLabel);

            queuePage.Controls.Add(split);
            queuePage.Controls.Add(buttons);
            queuePage.Controls.Add(strip);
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

        void ShowQueue()
        {
            settingsPage.Visible = false;
            queuePage.Visible = true;
            queueNav.Selected = true;
            settingsNav.Selected = false;
            pageTitle.Text = "Queue";
        }

        void ShowSettings()
        {
            if (settingsPage.Visible) return;
            settingsPage.LoadFrom(cfg);
            queuePage.Visible = false;
            settingsPage.Visible = true;
            queueNav.Selected = false;
            settingsNav.Selected = true;
            pageTitle.Text = "Settings";
        }

        void LoadConfig()
        {
            string path = Config.FindPath();                           // where nightshift.json is (or will be)
            try { cfg = Config.Load(path); }
            catch (Exception ex)                                       // the file has a mistake in it
            {
                MessageBox.Show("NightShift could not read its settings file:\n" + path + "\n\n" + ex.Message +
                    "\n\nFix the file (or delete it to start fresh) and open NightShift again.", "NightShift", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.Exit(1);                                   // can't go on without settings
            }
            runner = new Runner(cfg);                                  // the engine
            runner.Logged += AddEvent;                                 // its messages go to the events tab
            runner.Changed += () => { Save(); RefreshAll(); };         // any change: save the file and redraw
            runner.Alerted += (kind, title, msg) => SendAlert(cfg, title, msg);  // alerts: pop-up, Discord, ntfy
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
            if (autoStartAt.HasValue && DateTime.Now >= autoStartAt.Value)  // the minute after a Windows start is up
            {
                autoStartAt = null;
                if (runner.State == QueueState.Idle) runner.Start();   // run the queue (unless you already did something)
            }
            var g = gpuNow;                                            // the latest GPU reading
            if (g != null)
            {
                runner.ReportGpu(g.Percent, DateTime.Now);             // lets the engine warn about an idle GPU
                string words = GpuWords(g);
                if (gpuText.Text != words) gpuText.Text = words;
            }
            runner.Tick();                                             // let the engine work
            if (runner.JobRunning && (DateTime.Now - lastSave).TotalSeconds >= 60) Save();  // save the elapsed time every minute
            UpdateLogView();                                           // new log lines
            RefreshAll();                                              // redraw
        }

        Job Selected { get { return list.SelectedIndices.Count == 1 && list.SelectedIndices[0] < cfg.Jobs.Count ? cfg.Jobs[list.SelectedIndices[0]] : null; } }  // the selected job

        void SelectRow(int i)
        {
            if (i < 0 || i >= list.Items.Count) return;
            list.SelectedIndices.Clear();
            list.Items[i].Selected = true;
            list.Items[i].Focused = true;
            list.EnsureVisible(i);
        }

        void RefreshAll()
        {
            if (cfg == null) return;
            emptyQueue.Visible = cfg.Jobs.Count == 0;
            list.Visible = cfg.Jobs.Count > 0;
            if (list.Items.Count != cfg.Jobs.Count)                    // jobs added or removed: rebuild the rows
            {
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var j in cfg.Jobs) list.Items.Add(new ListViewItem(new[] { "", "", "", "", "", "" }));
                list.EndUpdate();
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
                    if (cursor.HasValue && j.EstimateMinutes > 0)
                    {
                        cursor = cursor.Value.AddSeconds(Math.Max(60, j.EstimateMinutes * 60 - j.ElapsedSeconds));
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
                Color c = j.Status == JobStatus.Running ? Color.RoyalBlue : j.Status == JobStatus.Failed ? Color.Firebrick :
                          j.Status == JobStatus.Paused ? Color.DarkOrange : j.Status == JobStatus.Done ? Color.SeaGreen : SystemColors.WindowText;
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
                    case QueueState.Running:
                        progressText.Text = runner.ChecksRunning > 0 && left == 0 ? "Waiting for the output check to finish..." : "Starting the next job..."; break;
                    default:
                        progressText.Text = left > 0 ? "Idle. Press Start to run " + left + " job(s)." : "Idle. Nothing left to run: add a job, or Reset one."; break;
                }
            }

            string state = runner.State == QueueState.WaitingForGame ? "waiting for game"
                         : runner.State == QueueState.WaitingForHours ? "outside run hours"
                         : runner.State == QueueState.Resting ? "GPU break"
                         : runner.State.ToString().ToLowerInvariant();
            string title = "NightShift - " + state;
            if (Text != title) Text = title;
            RefreshButtons();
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
            removeBtn.Enabled = sel != null && !busy;
            resetBtn.Enabled = sel != null && !busy;
            upBtn.Enabled = sel != null && cfg.Jobs.IndexOf(sel) > 0;
            downBtn.Enabled = sel != null && cfg.Jobs.IndexOf(sel) < cfg.Jobs.Count - 1;
            string awake = KeepAwake.IsOn ? "PC kept awake" : "";      // show when we're keeping the PC awake
            if (awakeLabel.Text != awake) awakeLabel.Text = awake;
        }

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
            if (j == runner.Current) { MessageBox.Show(this, "Pause the queue before editing the running job.", "NightShift"); return; }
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
            var j = Selected;
            if (j == null || j == runner.Current) return;
            if (MessageBox.Show(this, "Remove \"" + j.Name + "\" from the queue?\n(Its files are not touched.)", "NightShift", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            int i = cfg.Jobs.IndexOf(j);
            cfg.Jobs.Remove(j);
            Save();
            RefreshAll();
            SelectRow(Math.Min(i, cfg.Jobs.Count - 1));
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
            var j = Selected;
            if (j == null || j == runner.Current) return;
            j.Status = JobStatus.Waiting;                              // runs again next time
            j.ElapsedSeconds = 0;
            j.Failures = 0;
            j.Note = "";
            Save();
            RefreshAll();
        }

        void AddFromTemplate()                                         // "From template": a few fields in, a set of jobs out
        {
            var jobs = JobDialog.FromTemplate(this, cfg);
            if (jobs == null || jobs.Count == 0) return;               // cancelled
            cfg.Jobs.AddRange(jobs);                                   // add them to the end of the queue
            Save();
            AddEvent("Added " + jobs.Count + " job(s) from a template: " + string.Join(", ", jobs.Select(j => j.Name)) + ".");
            RefreshAll();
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

            if (!string.IsNullOrWhiteSpace(doneFile) && File.Exists(doneFile))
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
                MessageBox.Show(this, "Could not locate an output file or folder for this job.\n\nThe job's \"Done if this file exists\" path is not set or does not exist.", "NightShift", MessageBoxButtons.OK, MessageBoxIcon.Information);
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

        void SendAlert(Config settings, string title, string msg)     // one alert: a Windows pop-up and/or web messages
        {
            AddEvent("Alert: " + title + ": " + msg);
            if (settings.AlertPopup) ShowPopup(title, msg);            // the pop-up
            var web = Notifier.Build(settings, title, msg);            // Discord / ntfy, if set up
            if (web.Count > 0) Notifier.Send(web, line => BeginInvoke(new Action(() => AddEvent(line))));  // results arrive on another thread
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
            ShowPopup(title, msg);                                     // always show the pop-up for a test
            var web = Notifier.Build(trial, title, msg);
            if (web.Count == 0) { MessageBox.Show(this, "A test pop-up was shown.\n\nNo Discord webhook or ntfy topic is set, so nothing would be posted.", "NightShift"); return; }
            var answer = MessageBox.Show(this, "A test pop-up was shown. These would be posted:\n\n" + Notifier.Preview(web) + "\n\nSend them now?",
                "NightShift", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) Notifier.Send(web, line => BeginInvoke(new Action(() => AddEvent(line))));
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

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (runner != null && runner.JobRunning && e.CloseReason == CloseReason.UserClosing)  // a job is running: ask first
            {
                var answer = MessageBox.Show(this, "A job is running. Closing NightShift stops it (it starts again next time you press Start).\n\nClose anyway?",
                    "NightShift", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) { e.Cancel = true; return; }
            }
            timer.Stop();
            closing = true;                                           // stop reading the GPU
            alertIcon.Visible = false;                                // no icon left behind
            alertIcon.Dispose();
            if (runner != null) runner.Shutdown();                    // stop the job and let the PC sleep again
            if (cfg != null) Save();
            base.OnFormClosing(e);
        }
    }
}
