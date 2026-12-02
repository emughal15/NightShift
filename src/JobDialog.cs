// JobDialog.cs - the "Add job" / "Edit job" window.
using System;                               // basic .NET types
using System.Collections.Generic;           // List<>
using System.Diagnostics;                   // starting programs
using System.Drawing;                       // sizes and fonts
using System.IO;                            // files
using System.Linq;                          // Select()
using System.Runtime.InteropServices;       // P/Invoke for SetWindowTheme
using System.Text;                          // UTF-8, StringBuilder
using System.Text.RegularExpressions;       // checking the progress pattern
using System.Threading;                     // ManualResetEventSlim
using System.Windows.Forms;                 // windows and controls

namespace NightShift
{
    static class JobDialog
    {
        /// Set by MainForm to check if the queue is active (running or waiting to run).
        public static Func<bool> QueueIsActive = () => false;

        /// Set by JobTester when a test is running.
        public static bool TestIsRunning = false;

        /// Shows the window for one job. Returns true if OK was pressed (the job is then changed).
        public static bool Edit(IWin32Window owner, Job job, string title)
        {
            using (var f = new Form())
            {
                DesktopStyle.Dress(f);                                           // themed title bar
                float k; using (var g = f.CreateGraphics()) k = g.DpiX / 96f;   // screen scale
                Func<int, int> S = px => (int)(px * k);                          // scale a size
                var p = DesktopStyle.Current;
                f.Text = title;
                f.Font = new Font("Segoe UI", 10f);
                f.BackColor = p.Surface;
                f.ForeColor = p.Ink;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;                 // fixed size, no maximize
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;                // over the main window
                f.AutoSize = true;                                               // grows to fit its contents
                f.AutoSizeMode = AutoSizeMode.GrowAndShrink;

                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Padding = new Padding(S(22)), BackColor = p.Surface };  // label | box | button
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(440)));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                f.Controls.Add(t);

                var name = Row(t, "Name", job.Name, null);                     // one row per setting
                var type = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
                type.Items.Add("PowerShell script (.ps1)");
                type.Items.Add("Program or command (e.g. python.exe)");
                type.SelectedIndex = job.Type == JobType.Command ? 1 : 0;
                AddRow(t, "Type", type, null);
                var run = Row(t, "Script or program", job.Run, "file");
                var args = Row(t, "Arguments", job.Arguments, null);
                var wd = Row(t, "Run in folder", job.WorkingFolder, "folder");
                var log = Row(t, "Log file to show", job.LogFile, "file");
                var rx = Row(t, "Progress pattern", job.ProgressRegex, null);
                var label = Row(t, "Progress word", job.ProgressLabel, null);
                var done = Row(t, "Done if this file exists", job.DoneIfExists, "file");
                var est = new DesktopNumber { Minimum = 0, Maximum = 100000, Value = Math.Clamp(job.EstimateMinutes, 0, 100000), Width = S(90) };
                AddRow(t, "Rough length (minutes)", est, null);
                var check = Row(t, "Check command", job.CheckCommand, null);    // runs after the job succeeds
                var pass = Row(t, "Check passes if output has", job.CheckPassPattern, null);  // regex the check's output must match
                var preflight = Row(t, "Preflight command", job.PreflightCommand, null);  // runs before the job starts
                var pauseAfter = new CheckBox { Text = "Pause the queue after this job", Checked = job.PauseAfter, AutoSize = true };  // one-time stop
                AddRow(t, "", pauseAfter, null);

                var help = new Label
                {
                    AutoSize = true,
                    MaximumSize = new Size(S(640), 0),
                    ForeColor = p.Muted,
                    Padding = new Padding(0, S(6), 0, S(6)),
                    Text = "Blank boxes are fine. Run in folder: blank = the script's own folder. " +
                           "Log file: blank = show what the job prints. " +
                           "Progress pattern: a regex with two numbers, e.g.  Prompt (\\d+)/(\\d+)  shows 10/19 and a progress bar. " +
                           "Done if this file exists: the queue skips the job when that file is there (e.g. the finished video). " +
                           "Rough length: used for the finish-time guess. Jobs should be resumable: Pause stops them, Resume starts them again. " +
                           "Check command: run after the job succeeds (e.g. a script that checks the video); the job's note then says check PASS or FAIL. " +
                           "Check passes if output has: a regex, e.g.  RESULT: OK  (blank = exit code 0 is enough). " +
                           "Preflight command: run before the job starts (e.g. a script that checks prerequisites); if it exits non-zero or times out after 120 s, the job is not started and the queue pauses."
                };
                t.Controls.Add(help, 0, t.RowCount);
                t.SetColumnSpan(help, 3);
                t.RowCount++;

                var ok = new DesktopButton { Text = "Save job", Style = ButtonStyle.Primary, Size = new Size(S(99), S(34)) };
                var cancel = new DesktopButton { Text = "Cancel", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel };
                var test = new DesktopButton { Text = "Test Job", Size = new Size(S(99), S(34)) };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
                row.Controls.Add(cancel);
                row.Controls.Add(ok);
                row.Controls.Add(test);
                t.Controls.Add(row, 0, t.RowCount);
                t.SetColumnSpan(row, 3);
                t.RowCount++;
                f.AcceptButton = ok;                                             // Enter = OK
                f.CancelButton = cancel;                                         // Esc = Cancel

                ok.Click += (s, e) =>                                            // check before closing
                {
                    if (name.Text.Trim() == "") { DesktopMessage.Show(f, "Give the job a name.", "NightShift"); return; }
                    if (run.Text.Trim() == "") { DesktopMessage.Show(f, "Choose the script or program to run.", "NightShift"); return; }
                    if (rx.Text.Trim() != "")
                    {
                        try { new Regex(rx.Text.Trim()); }
                        catch (ArgumentException ex) { DesktopMessage.Show(f, "The progress pattern isn't a valid regex:\n" + ex.Message, "NightShift"); return; }
                    }
                    if (pass.Text.Trim() != "")                                  // the check's pass pattern must be a valid regex too
                    {
                        try { new Regex(pass.Text.Trim()); }
                        catch (ArgumentException ex) { DesktopMessage.Show(f, "The check pattern isn't a valid regex:\n" + ex.Message, "NightShift"); return; }
                    }
                    f.DialogResult = DialogResult.OK;                            // all fine: close
                };

                test.Click += (s, e) =>                                          // run a test of this job with current values
                {
                    if (JobDialog.QueueIsActive() || JobDialog.TestIsRunning)
                    {
                        DesktopMessage.Show(f, "Cannot test: the queue is running or another test is in progress.", "NightShift");
                        return;
                    }
                    if (name.Text.Trim() == "") { DesktopMessage.Show(f, "Give the job a name.", "NightShift"); return; }
                    if (run.Text.Trim() == "") { DesktopMessage.Show(f, "Choose the script or program to run.", "NightShift"); return; }
                    if (rx.Text.Trim() != "")
                    {
                        try { new Regex(rx.Text.Trim()); }
                        catch (ArgumentException ex) { DesktopMessage.Show(f, "The progress pattern isn't a valid regex:\n" + ex.Message, "NightShift"); return; }
                    }
                    if (pass.Text.Trim() != "")
                    {
                        try { new Regex(pass.Text.Trim()); }
                        catch (ArgumentException ex) { DesktopMessage.Show(f, "The check pattern isn't a valid regex:\n" + ex.Message, "NightShift"); return; }
                    }

                    var testJob = new Job
                    {
                        Name = name.Text.Trim(),
                        Type = type.SelectedIndex == 1 ? JobType.Command : JobType.PowerShell,
                        Run = run.Text.Trim(),
                        Arguments = args.Text.Trim(),
                        WorkingFolder = wd.Text.Trim(),
                        LogFile = log.Text.Trim(),
                        ProgressRegex = rx.Text.Trim(),
                        ProgressLabel = label.Text.Trim(),
                        DoneIfExists = done.Text.Trim(),
                        EstimateMinutes = (int)est.Value,
                        CheckCommand = check.Text.Trim(),
                        CheckPassPattern = pass.Text.Trim(),
                        PreflightCommand = preflight.Text.Trim(),
                        PauseAfter = pauseAfter.Checked
                    };

                    var confirm = DesktopMessage.Show(f,
                        "This runs the real command with the values above.\n" +
                        "It can create or overwrite output files.\n\n" +
                        "Run the test now?",
                        "Test Job", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    if (confirm != DialogResult.Yes) return;

                    test.Enabled = false;
                    ok.Enabled = false;
                    cancel.Enabled = false;
                    JobDialog.TestIsRunning = true;

                    try
                    {
                        var result = JobTester.Run(f, testJob, S, line =>
                        {
                            if (f.InvokeRequired) f.BeginInvoke(new Action(() => line()));
                            else line();
                        });

                        if (result != null)
                            DesktopMessage.Show(f, result, "Test Result", MessageBoxButtons.OK, result.StartsWith("FAIL") ? MessageBoxIcon.Error : MessageBoxIcon.Information);
                    }
                    finally
                    {
                        JobDialog.TestIsRunning = false;
                        test.Enabled = true;
                        ok.Enabled = true;
                        cancel.Enabled = true;
                    }
                };

                test.Enabled = !JobDialog.QueueIsActive() && !JobDialog.TestIsRunning;

                if (f.ShowDialog(owner) != DialogResult.OK) return false;       // cancelled: change nothing
                job.Name = name.Text.Trim();                                     // copy the boxes into the job
                job.Type = type.SelectedIndex == 1 ? JobType.Command : JobType.PowerShell;
                job.Run = run.Text.Trim();
                job.Arguments = args.Text.Trim();
                job.WorkingFolder = wd.Text.Trim();
                job.LogFile = log.Text.Trim();
                job.ProgressRegex = rx.Text.Trim();
                job.ProgressLabel = label.Text.Trim();
                job.DoneIfExists = done.Text.Trim();
                job.EstimateMinutes = (int)est.Value;
                job.CheckCommand = check.Text.Trim();
                job.CheckPassPattern = pass.Text.Trim();
                job.PreflightCommand = preflight.Text.Trim();
                job.PauseAfter = pauseAfter.Checked;
                return true;
            }
        }

        static TextBox Row(TableLayoutPanel t, string text, string value, string browse)  // a label + text box (+ Browse button)
        {
            var box = new TextBox { Text = value ?? "", Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, AccessibleName = text };
            Button b = null;
            if (browse != null)                                                  // a Browse... button for files or folders
            {
                b = new DesktopButton { Text = "Browse", AutoSize = true, Padding = new Padding(7, 0, 7, 0) };
                b.Click += (s, e) =>
                {
                    if (browse == "folder")
                    {
                        using (var d = new FolderBrowserDialog { SelectedPath = box.Text })
                            if (d.ShowDialog() == DialogResult.OK) box.Text = d.SelectedPath;
                    }
                    else
                    {
                        using (var d = new OpenFileDialog { CheckFileExists = false })
                        {
                            try { if (box.Text != "") d.FileName = box.Text; } catch { }
                            if (d.ShowDialog() == DialogResult.OK) box.Text = d.FileName;
                        }
                    }
                };
            }
            AddRow(t, text, box, b);
            return box;
        }

        static void AddRow(TableLayoutPanel t, string text, Control c, Control extra)  // put one row in the table
        {
            int r = t.RowCount;
            t.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 0, 8, 0) }, 0, r);
            t.Controls.Add(c, 1, r);
            if (extra != null) t.Controls.Add(extra, 2, r);
            t.RowCount++;
        }

        /// The "Add from template" window: pick a template, fill in its few fields. Returns the new jobs, or null if cancelled.
        public static System.Collections.Generic.List<Job> FromTemplate(IWin32Window owner, Config cfg, Type initialTemplate = null)
        {
            var templates = cfg.TemplatesForPicker();
            using (var f = new Form())
            {
                DesktopStyle.Dress(f);                                           // themed title bar
                float k; using (var g = f.CreateGraphics()) k = g.DpiX / 96f;   // screen scale
                Func<int, int> S = px => (int)(px * k);                          // scale a size
                var p = DesktopStyle.Current;
                f.Text = "Add from template";
                f.Font = new Font("Segoe UI", 10f);
                f.BackColor = p.Surface;
                f.ForeColor = p.Ink;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.AutoSize = true;
                f.AutoSizeMode = AutoSizeMode.GrowAndShrink;

                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(S(22)), BackColor = p.Surface };  // label | box
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(420)));
                f.Controls.Add(t);

                var pick = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };  // the template list
                foreach (var tp in templates) pick.Items.Add(tp.Name);
                AddRow(t, "Template", pick, null);
                var fieldsPanel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = p.Surface };  // the template's fields
                fieldsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                fieldsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                t.Controls.Add(fieldsPanel, 0, t.RowCount);
                t.SetColumnSpan(fieldsPanel, 2);
                t.RowCount++;
                // Which jobs it adds. Narrower than the fields so a long line wraps instead of widening the label column.
                var preview = new Label { AutoSize = true, MaximumSize = new Size(S(500), 0), ForeColor = p.Muted, Padding = new Padding(0, S(6), 0, S(6)) };
                t.Controls.Add(preview, 0, t.RowCount);
                t.SetColumnSpan(preview, 2);
                t.RowCount++;

                var boxes = new Dictionary<string, Control>();                    // one input per field
                void ApplyTheme()
                {
                    var palette = DesktopStyle.Current;
                    f.BackColor = t.BackColor = fieldsPanel.BackColor = palette.Surface;
                    f.ForeColor = palette.Ink;
                    preview.ForeColor = palette.Muted;
                    foreach (var box in boxes.Values)
                    {
                        box.BackColor = box is ComboBox ? palette.ComboBoxBack : palette.TextBoxBack;
                        box.ForeColor = box is ComboBox ? palette.ComboBoxFore : palette.TextBoxFore;
                    }
                    pick.BackColor = palette.ComboBoxBack;
                    pick.ForeColor = palette.ComboBoxFore;
                }
                Action showFields = () =>                                        // rebuild the field boxes for the chosen template
                {
                    var tp = templates[pick.SelectedIndex];
                    var clipper = tp as ClipperTemplate;
#if PRO
                    var liveWatch = tp as LiveWatchTemplate;
                    var topClips = tp as TopClipsTemplate;
#else
                    object liveWatch = null;                                      // Live watch and Top clips are in NightShift Pro
                    object topClips = null;
#endif
                    fieldsPanel.SuspendLayout();
                    while (fieldsPanel.Controls.Count > 0) fieldsPanel.Controls[0].Dispose();
                    fieldsPanel.RowCount = 0;
                    boxes.Clear();
                    foreach (var field in tp.Fields)
                    {
                        Control box;
#if PRO
                        string value = clipper?.DefaultValue(field) ?? liveWatch?.DefaultValue(field) ?? topClips?.DefaultValue(field) ?? "";
#else
                        string value = clipper?.DefaultValue(field) ?? "";
#endif
                        bool clipTemplate = clipper != null || liveWatch != null || topClips != null;
                        string[] choices = field switch
                        {
                            ClipperTemplate.UseAi when clipTemplate => new[] { "yes", "no" },
                            ClipperTemplate.Layout when clipTemplate => new[] { "fit", "split", "crop", "both", "horizontal" },
#if PRO
                            LiveWatchTemplate.Sensitivity when liveWatch != null => new[] { "normal", "low", "high" },
                            TopClipsTemplate.From when topClips != null => TopClipsTemplate.Periods,
#endif
                            _ => null
                        };
                        if (choices != null)
                        {
                            var choice = new DesktopCombo { DropDownStyle = ComboBoxStyle.DropDownList };
                            choice.Items.AddRange(choices);
                            choice.SelectedItem = value;
                            box = choice;
                        }
                        else box = new TextBox
                        {
                            BorderStyle = BorderStyle.FixedSingle, Text = value,
                            PlaceholderText = liveWatch != null && field == "Channel" ? "e.g. fanum, kick.com/xqc, https://youtube.com/@ohnepixel/live" :
                                topClips != null && field == "Channel" ? "e.g. jynxzi, kick.com/xqc (up to 5)" :
                                topClips != null && field == "Stage clips scoring" ? "Blank = off, or e.g. 3 (100 views is about 3)" :
                                liveWatch != null && field == ClipperTemplate.FacecamBox ? "Blank finds it automatically, or e.g. 17,70,14,30, or per channel: 12,66,22,34; auto" :
                                clipTemplate && field == ClipperTemplate.FacecamBox ? "Blank finds it automatically, or e.g. 17,70,14,30" : ""
                        };
                        box.Dock = DockStyle.Fill;
                        box.AccessibleName = field;
                        boxes[field] = box;
                        AddRow(fieldsPanel, field, box, null);
                    }
                    fieldsPanel.ResumeLayout();
                    const string addsOne = "Adds one job. The clips and review page are saved under clips next to nightshift.json.";
                    preview.Text = clipper != null || liveWatch != null || topClips != null
                        ? addsOne
                        : "Adds " + tp.Jobs.Count + " job(s): " + string.Join(", ", tp.Jobs.ConvertAll(j => j.Name)) +
                          "\n{Field} in the template becomes what you type; {Field:safe} becomes a file-name version of it.";
#if PRO
                    // Typing channels fills in the facecam boxes used for them last time ("auto" for new ones),
                    // unless you've typed your own box.
                    if (liveWatch != null && boxes.TryGetValue(LiveWatchTemplate.Channel, out var channelBox) &&
                        boxes.TryGetValue(ClipperTemplate.FacecamBox, out var camBox))
                    {
                        string filled = "";
                        channelBox.TextChanged += (s, e) =>
                        {
                            if (camBox.Text.Trim().Length > 0 && camBox.Text != filled) return;
                            filled = liveWatch.RememberedBoxes(channelBox.Text);
                            camBox.Text = filled;
                            preview.Text = filled.Length > 0
                                ? "Facecam box filled in from last time (auto = find it from the stream). " + addsOne
                                : addsOne;
                        };
                    }
#endif
                    ApplyTheme();
                };
                DesktopStyle.ThemeChanged += ApplyTheme;
                f.Disposed += (s, e) => DesktopStyle.ThemeChanged -= ApplyTheme;
                pick.SelectedIndexChanged += (s, e) => showFields();
                pick.SelectedIndex = Math.Max(0, templates.FindIndex(tp => tp.GetType() == initialTemplate));

                var ok = new DesktopButton { Text = "Add jobs", Style = ButtonStyle.Primary, Size = new Size(S(99), S(34)) };
                var cancel = new DesktopButton { Text = "Cancel", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
                row.Controls.Add(cancel);
                row.Controls.Add(ok);
#if PRO
                // Live watch: record a few seconds of each channel and show the split layout before adding the job.
                var check = new DesktopButton
                {
                    Text = "Check facecam", Size = new Size(S(150), S(34)), AccessibleName = "Check facecam",
                    Margin = new Padding(3, 3, S(24), 3)
                };
                row.Controls.Add(check);
                void ShowCheck() => check.Visible = templates[pick.SelectedIndex] is LiveWatchTemplate;
                pick.SelectedIndexChanged += (s, e) => ShowCheck();
                ShowCheck();
                CancellationTokenSource checking = null;
                f.FormClosed += (s, e) => checking?.Cancel();
                check.Click += async (s, e) =>
                {
                    if (checking != null) { checking.Cancel(); return; }      // second click stops it
                    if (!boxes.TryGetValue(LiveWatchTemplate.Channel, out var channelBox) ||
                        !boxes.TryGetValue(ClipperTemplate.FacecamBox, out var camBox)) return;
                    IReadOnlyList<string> channels;
                    try { channels = LiveWatchTemplate.ChannelNames(channelBox.Text); }
                    catch (ArgumentException ex) { DesktopMessage.Show(f, ex.Message, "NightShift"); channelBox.Focus(); return; }
                    string[] typed = camBox.Text.Trim().Length == 0 ? new[] { "auto" } : camBox.Text.Split(';').Select(box => box.Trim()).ToArray();
                    if (typed.Length > 1 && typed.Length != channels.Count)
                    {
                        DesktopMessage.Show(f, "Enter one facecam box for all channels, or one per channel in the same order, separated by ;.", "NightShift");
                        camBox.Focus();
                        return;
                    }
                    checking = new CancellationTokenSource();
                    var token = checking.Token;
                    string said = preview.Text;
                    check.Text = "Stop checking";
                    preview.Text = "Recording a few seconds of " + string.Join(", ", channels) + " to check the facecam (about 30 seconds)...";
                    string root = Path.Combine(Path.GetTempPath(), "nightshift-facecam-check-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var results = await System.Threading.Tasks.Task.WhenAll(channels.Select((channel, i) =>
                            FacecamCheck.Run(cfg, channel, typed.Length == 1 ? typed[0] : typed[i],
                                Path.Combine(root, i.ToString(System.Globalization.CultureInfo.InvariantCulture)), token)));
                        if (f.IsDisposed || token.IsCancellationRequested) return;
                        preview.Text = said;
                        string chosen = FacecamCheck.ShowResults(f, results, S);
                        if (chosen != null && !camBox.IsDisposed) camBox.Text = chosen;
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        checking.Dispose();
                        checking = null;
                        if (!f.IsDisposed)
                        {
                            check.Text = "Check facecam";
                            if (preview.Text.StartsWith("Recording a few seconds", StringComparison.Ordinal)) preview.Text = said;
                        }
                        try { if (Directory.Exists(root)) Directory.Delete(root, true); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                    }
                };
#endif
                t.Controls.Add(row, 0, t.RowCount);
                t.SetColumnSpan(row, 2);
                t.RowCount++;
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                List<Job> jobs = null;
                ok.Click += (s, e) =>                                            // validate before closing the window
                {
                    var values = new Dictionary<string, string>();
                    var template = templates[pick.SelectedIndex];
                    foreach (var kv in boxes)
                    {
                        bool builtIn = template is ClipperTemplate || template.Name.StartsWith("Live watch") || template.Name.StartsWith("Top clips");
                        bool optional = builtIn && (kv.Key == ClipperTemplate.FacecamBox || kv.Key == "Stage clips scoring");   // blank = find it / off
                        if (!optional && kv.Value.Text.Trim() == "") { DesktopMessage.Show(f, "Fill in \"" + kv.Key + "\".", "NightShift"); kv.Value.Focus(); return; }
                        values[kv.Key] = kv.Value.Text.Trim();
                    }
                    try { jobs = template.Make(values); }
                    catch (ArgumentException ex) { DesktopMessage.Show(f, ex.Message, "NightShift"); return; }
                    f.DialogResult = DialogResult.OK;
                };

                return f.ShowDialog(owner) == DialogResult.OK ? jobs : null;
            }
        }
    }

    /// Runs a single job as a test, showing live output and reporting the result.
    static class JobTester
    {
        /// Runs the job and returns a result message, or null if the user cancelled the confirmation.
        public static string Run(IWin32Window owner, Job job, Func<int, int> S, Action<Action> invokeOnUI)
        {
            string result = null;
            var done = new ManualResetEventSlim(false);

            var p = DesktopStyle.Current;
            var logForm = new Form
            {
                Text = "Test Job: " + job.Name,
                Font = new Font("Segoe UI", 10f),
                BackColor = p.Surface,
                ForeColor = p.Ink,
                FormBorderStyle = FormBorderStyle.Sizable,
                MaximizeBox = true,
                MinimizeBox = true,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(S(700), S(400))
            };
            DesktopStyle.Dress(logForm);                                         // themed title bar
            try { logForm.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(S(12)), BackColor = p.Surface };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(44)));
            logForm.Controls.Add(layout);

            var logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5f),
                BackColor = p.TextBoxBack,
                ForeColor = p.TextBoxFore,
                BorderStyle = BorderStyle.None
            };
            layout.Controls.Add(logBox, 0, 0);

            var closeBtn = new DesktopButton { Text = "Close", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel, Enabled = false };
            var btnPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
            btnPanel.Controls.Add(closeBtn);
            layout.Controls.Add(btnPanel, 0, 1);

            var logPath = Path.Combine(Path.GetTempPath(), "nightshift-test-" + Guid.NewGuid().ToString("N") + ".log");
            var logTail = new LogTail(logPath, 0);

            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    var cfg = new Config { FilePath = logPath }; // minimal config for path resolution
                    cfg.Jobs = new List<Job>(); // not used by test

                    // Build the process start info (reusing Runner's logic)
                    var psi = new ProcessStartInfo
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                    };

                    string run = job.Run;
                    if (!Path.IsPathRooted(run))
                    {
                        // Try to find it next to the exe or in PATH
                        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                        string local = Path.Combine(exeDir, run);
                        run = File.Exists(local) ? local : run;
                    }

                    string args = job.LaunchArguments();
                    if (job.Type == JobType.Command)
                    {
                        psi.FileName = run;
                        psi.Arguments = args;
                    }
                    else
                    {
                        psi.FileName = "powershell.exe";
                        psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + run + "\" " + args;
                    }

                    string wd = job.WorkingFolder;
                    if (string.IsNullOrWhiteSpace(wd))
                    {
                        try { wd = Path.GetDirectoryName(run); } catch { wd = ""; }
                    }
                    if (string.IsNullOrWhiteSpace(wd) || !Directory.Exists(wd))
                        wd = AppInfo.IsPackaged ? AppInfo.DataFolder : AppDomain.CurrentDomain.BaseDirectory;
                    psi.WorkingDirectory = wd;

                    Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                    using (var capture = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true })
                    {
                        capture.WriteLine("=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + psi.FileName + " " + psi.Arguments);
                        capture.WriteLine("Working folder: " + wd);
                        capture.WriteLine("---");

                        var proc = new Process { StartInfo = psi };
                        proc.OutputDataReceived += (s, e) => { if (e.Data != null) lock (capture) capture.WriteLine(e.Data); };
                        proc.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (capture) capture.WriteLine(e.Data); };

                        invokeOnUI(() => AppendLog(logBox, "Starting " + job.Name + "..."));
                        invokeOnUI(() => AppendLog(logBox, "Command: " + psi.FileName + " " + psi.Arguments));
                        invokeOnUI(() => AppendLog(logBox, "Folder: " + wd));
                        invokeOnUI(() => AppendLog(logBox, "---"));

                        proc.Start();
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();

                        DateTime start = DateTime.Now;
                        while (!proc.HasExited)
                        {
                            System.Threading.Thread.Sleep(200);
                            invokeOnUI(() => UpdateLog(logBox, logTail));
                        }
                        proc.WaitForExit();
                        int exitCode = proc.ExitCode;

                        invokeOnUI(() => UpdateLog(logBox, logTail));
                        TimeSpan elapsed = DateTime.Now - start;

                        string checkResult = "";
                        if (exitCode == 0 && !string.IsNullOrWhiteSpace(job.CheckCommand))
                        {
                            invokeOnUI(() => AppendLog(logBox, "---"));
                            invokeOnUI(() => AppendLog(logBox, "Running output check: " + job.CheckCommand));
                            checkResult = RunCheck(job, wd, logPath, line => invokeOnUI(() => AppendLog(logBox, line)));
                        }

                        string summary = exitCode == 0 ? "PASS" : "FAIL (exit code " + exitCode + ")";
                        if (checkResult != "") summary += "  |  Check: " + checkResult;

                        invokeOnUI(() => AppendLog(logBox, "---"));
                        invokeOnUI(() => AppendLog(logBox, "Result: " + summary + "  (" + (int)elapsed.TotalSeconds + " s)"));

                        result = summary;
                    }
                }
                catch (Exception ex)
                {
                    result = "FAIL: " + ex.Message;
                    invokeOnUI(() => AppendLog(logBox, "Error: " + ex.Message));
                }
                finally
                {
                    done.Set();
                    invokeOnUI(() => { closeBtn.Text = "Close"; closeBtn.Enabled = true; });
                }
            }) { IsBackground = true, Name = "TestJob" };
            thread.Start();

            closeBtn.Click += (s, e) =>
            {
                if (!done.IsSet)
                {
                    var ans = DesktopMessage.Show(logForm, "The test is still running. Close anyway?", "Test Job", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (ans != DialogResult.Yes) return;
                }
                logForm.Close();
            };

            logForm.FormClosing += (s, e) =>
            {
                if (!done.IsSet)
                {
                    e.Cancel = true; // block X, Alt+F4, Close button while worker runs
                }
            };

            logForm.ShowDialog(owner);
            return result;
        }

        static void AppendLog(TextBox box, string line)
        {
            if (box.TextLength > 200000) box.Text = box.Text.Substring(box.TextLength - 100000);
            box.AppendText(line + Environment.NewLine);
            box.SelectionStart = box.TextLength;
            box.ScrollToCaret();
        }

        static void UpdateLog(TextBox box, LogTail tail)
        {
            var lines = tail.ReadNew();
            if (lines.Count > 0)
            {
                if (box.TextLength > 200000) box.Text = box.Text.Substring(box.TextLength - 100000);
                box.AppendText(string.Join(Environment.NewLine, lines) + Environment.NewLine);
                box.SelectionStart = box.TextLength;
                box.ScrollToCaret();
            }
        }

        static string RunCheck(Job job, string workingDir, string jobLogPath, Action<string> logLine)
        {
            string cmd = Environment.ExpandEnvironmentVariables(job.CheckCommand.Trim());
            var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + cmd + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workingDir,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            AppInfo.PrepareChildProcess(psi);

            string checkLogPath = jobLogPath + ".check";
            var output = new StringBuilder();

            try
            {
                using (var checkLog = new StreamWriter(new FileStream(checkLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true })
                {
                    checkLog.WriteLine("=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + cmd);

                    var proc = new Process { StartInfo = psi };
                    DataReceivedEventHandler grab = (s, e) =>
                    {
                        if (e.Data == null) return;
                        lock (output) { output.AppendLine(e.Data); try { checkLog.WriteLine(e.Data); } catch { } logLine(e.Data); }
                    };
                    proc.OutputDataReceived += grab;
                    proc.ErrorDataReceived += grab;

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    if (!proc.WaitForExit(60 * 60 * 1000)) // 60 min timeout
                    {
                        try { proc.Kill(); } catch { }
                        return "FAIL (timed out after 60 min)";
                    }

                    int code = proc.ExitCode;
                    string outText = output.ToString();
                    bool pass = code == 0;

                    string pattern = (job.CheckPassPattern ?? "").Trim();
                    if (pass && pattern != "")
                    {
                        try { pass = Regex.IsMatch(outText, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline); }
                        catch { pass = false; outText += "\n(the pass pattern isn't a valid regex)"; }
                    }

                    checkLog.WriteLine(pass ? "NightShift: PASS" : "NightShift: FAIL (exit code " + code + ")");
                    return pass ? "PASS" : "FAIL: " + LastLine(outText);
                }
            }
            catch (Exception ex)
            {
                return "FAIL: " + ex.Message;
            }
        }

        static string LastLine(string output)
        {
            var lines = (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            return lines.Count == 0 ? "no output" : lines[lines.Count - 1];
        }
    }

    /// Opens a dialog to trim and export a video clip using FFmpeg.
    static class TrimExportDialog
    {
        /// Shows the dialog for a job. Returns true if an export was started.
        public static bool Show(IWin32Window owner, Job job, Config cfg, Func<int, int> S)
        {
            // Try to find the output file from the job's DoneIfExists or CheckCommand
            string defaultFile = "";
            string doneFile = cfg.FullPath(job.DoneIfExists);
            if (!string.IsNullOrWhiteSpace(doneFile) && File.Exists(doneFile))
                defaultFile = doneFile;

            using (var f = new Form())
            {
                DesktopStyle.Dress(f);                                           // themed title bar
                var p = DesktopStyle.Current;
                f.Text = "Trim & Export: " + job.Name;
                f.Font = new Font("Segoe UI", 10f);
                f.BackColor = p.Surface;
                f.ForeColor = p.Ink;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.ClientSize = new Size(S(600), S(500));
                try { f.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 10, Padding = new Padding(S(16)), BackColor = p.Surface };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(120)));
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                for (int i = 0; i < 10; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles[9] = new RowStyle(SizeType.Percent, 100); // spacer
                f.Controls.Add(layout);

                // Source file
                layout.Controls.Add(new Label { Text = "Video file:", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) }, 0, 0);
                var srcBox = new TextBox { Text = defaultFile, Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
                var srcBrowse = new DesktopButton { Text = "Browse", AutoSize = true, Padding = new Padding(7, 0, 7, 0) };
                srcBrowse.Click += (s, e) =>
                {
                    using (var d = new OpenFileDialog { Filter = "MP4 files|*.mp4|All files|*.*", CheckFileExists = true })
                        if (d.ShowDialog() == DialogResult.OK) srcBox.Text = d.FileName;
                };
                var srcPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
                srcPanel.Controls.Add(srcBox);
                srcPanel.Controls.Add(srcBrowse);
                layout.Controls.Add(srcPanel, 1, 0);

                // Clip preview (thumbnail + info)
                layout.Controls.Add(new Label { Text = "Preview:", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) }, 0, 1);
                var previewPanel = new Panel { Dock = DockStyle.Fill, Height = S(160), BorderStyle = BorderStyle.FixedSingle, BackColor = p.Rail };
                var previewImg = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = p.Rail };
                var previewInfo = new Label { Dock = DockStyle.Bottom, Height = S(60), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(8)), ForeColor = p.Muted, Font = new Font("Segoe UI", 9f) };
                previewPanel.Controls.Add(previewImg);
                previewPanel.Controls.Add(previewInfo);
                layout.Controls.Add(previewPanel, 1, 1);

                // Duration label (will be filled after probing)
                var durLabel = new Label { Text = "Duration: unknown", AutoSize = true, ForeColor = p.Muted, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) };
                layout.Controls.Add(new Label(), 0, 2); // empty label cell
                layout.Controls.Add(durLabel, 1, 2);

                // Start time
                layout.Controls.Add(new Label { Text = "Start time:", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) }, 0, 3);
                var startBox = new TextBox { Text = "00:00:00", Width = S(100), BorderStyle = BorderStyle.FixedSingle };
                layout.Controls.Add(startBox, 1, 3);

                // End time
                layout.Controls.Add(new Label { Text = "End time:", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) }, 0, 4);
                var endBox = new TextBox { Text = "", Width = S(100), BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "leave blank = to end" };
                layout.Controls.Add(endBox, 1, 4);

                // Output file
                layout.Controls.Add(new Label { Text = "Save as:", AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 4, 8, 0) }, 0, 5);
                var outBox = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
                var outBrowse = new DesktopButton { Text = "Browse", AutoSize = true, Padding = new Padding(7, 0, 7, 0) };
                outBrowse.Click += (s, e) =>
                {
                    using (var d = new SaveFileDialog { Filter = "MP4 files|*.mp4", DefaultExt = "mp4", OverwritePrompt = false })
                    {
                        if (!string.IsNullOrWhiteSpace(srcBox.Text))
                            d.FileName = Path.GetFileNameWithoutExtension(srcBox.Text) + "-trim.mp4";
                        if (d.ShowDialog() == DialogResult.OK) outBox.Text = d.FileName;
                    }
                };
                var outPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
                outPanel.Controls.Add(outBox);
                outPanel.Controls.Add(outBrowse);
                layout.Controls.Add(outPanel, 1, 5);

                // Re-encode checkbox
                var reencode = new CheckBox { Text = "Re-encode (slower, exact cuts)", AutoSize = true, Checked = false };
                layout.Controls.Add(new Label(), 0, 6);
                layout.Controls.Add(reencode, 1, 6);

                // Buttons
                var ok = new DesktopButton { Text = "Export", Style = ButtonStyle.Primary, Size = new Size(S(99), S(34)) };
                var cancel = new DesktopButton { Text = "Cancel", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel };
                var btnRow = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
                btnRow.Controls.Add(cancel);
                btnRow.Controls.Add(ok);
                layout.Controls.Add(btnRow, 1, 7);
                f.AcceptButton = ok;
                f.CancelButton = cancel;

                bool exportStarted = false;

                // Probe duration and preview when source file changes
                Action<string> probeFile = (path) =>
                {
                    durLabel.Text = "Duration: probing...";
                    previewInfo.Text = "Loading preview...";
                    var probeThread = new System.Threading.Thread(() =>
                    {
                        string dur = ProbeDuration(cfg, path);
                        string previewPath = ExtractPreviewFrame(cfg, path, dur);
                        f.BeginInvoke(new Action(() =>
                        {
                            durLabel.Text = "Duration: " + (dur ?? "unknown");
                            if (!string.IsNullOrEmpty(dur) && endBox.Text == "")
                                endBox.Text = dur;
                            if (!string.IsNullOrEmpty(previewPath))
                            {
                                try
                                {
                                    using (var fs = new FileStream(previewPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                                    {
                                        previewImg.Image = Image.FromStream(fs);
                                    }
                                    previewInfo.Text = "Preview frame (start of clip)";
                                }
                                catch { previewInfo.Text = "Could not load preview"; }
                            }
                            else
                            {
                                previewInfo.Text = "Preview not available";
                            }
                        }));
                    }) { IsBackground = true };
                    probeThread.Start();
                };

                srcBox.TextChanged += (s, e) => { if (File.Exists(srcBox.Text)) probeFile(srcBox.Text); };

                // Initial probe
                if (!string.IsNullOrEmpty(defaultFile)) probeFile(defaultFile);

                ok.Click += (s, e) =>
                {
                    if (!ValidateAndExport(f, job, cfg, S, srcBox.Text, startBox.Text, endBox.Text, outBox.Text, reencode.Checked, durLabel.Text))
                        return;
                    exportStarted = true;
                    f.DialogResult = DialogResult.OK;
                };

                f.ShowDialog(owner);
                return exportStarted;
            }
        }

        static bool ValidateAndExport(Form owner, Job job, Config cfg, Func<int, int> S,
            string src, string startStr, string endStr, string dst, bool reencode, string durLabel)
        {
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            { DesktopMessage.Show(owner, "Choose a valid source video file.", "NightShift"); return false; }
            if (string.IsNullOrWhiteSpace(dst))
            { DesktopMessage.Show(owner, "Choose a destination file.", "NightShift"); return false; }
            if (Path.GetFullPath(src) == Path.GetFullPath(dst))
            { DesktopMessage.Show(owner, "Destination must be different from the source.", "NightShift"); return false; }
            if (File.Exists(dst))
            { DesktopMessage.Show(owner, "Destination file already exists. Choose a different name.", "NightShift"); return false; }

            // Parse start/end
            TimeSpan start, end;
            if (!TryParseTime(startStr, out start))
            { DesktopMessage.Show(owner, "Start time must be HH:MM:SS or MM:SS.", "NightShift"); return false; }
            bool hasEnd = TryParseTime(endStr, out end);

            // Get duration from label or probe
            TimeSpan duration = TimeSpan.Zero;
            if (durLabel.StartsWith("Duration: "))
            {
                var durStr = durLabel.Substring("Duration: ".Length);
                if (!TryParseTime(durStr, out duration))
                {
                    duration = ProbeDuration(cfg, src) != null ? TimeSpan.Parse(ProbeDuration(cfg, src)) : TimeSpan.Zero;
                }
            }

            if (duration > TimeSpan.Zero)
            {
                if (start >= duration)
                { DesktopMessage.Show(owner, "Start time must be before the end of the video.", "NightShift"); return false; }
                if (hasEnd && end > duration)
                { DesktopMessage.Show(owner, "End time must be within the video duration.", "NightShift"); return false; }
            }
            if (hasEnd && end <= start)
            { DesktopMessage.Show(owner, "End time must be after start time.", "NightShift"); return false; }

            // Find FFmpeg
            string ffmpeg = FindFfmpeg(cfg);
            if (ffmpeg == null)
            {
                var msg = "FFmpeg not found.\n\n" +
                          "Install FFmpeg and add it to your PATH,\n" +
                          "or set \"FfmpegPath\" in nightshift.json to the full path of ffmpeg.exe.\n" +
                          "Download: https://ffmpeg.org/download.html";
                DesktopMessage.Show(owner, msg, "NightShift", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            // Build FFmpeg arguments (no -y flag, so it refuses to overwrite)
            string args = BuildFfmpegArgs(src, dst, start, hasEnd ? end : (TimeSpan?)null, reencode,
                string.Equals(ffmpeg, Config.BundledFfmpeg, StringComparison.OrdinalIgnoreCase));

            // Run export in background with progress window
            RunExport(owner, ffmpeg, args, S);
            return true;
        }

        static bool TryParseTime(string s, out TimeSpan t)
        {
            t = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            var parts = s.Split(':');
            if (parts.Length == 2) // MM:SS
            {
                return int.TryParse(parts[0], out int m) && int.TryParse(parts[1], out int sec) && m >= 0 && sec >= 0 && sec < 60
                    && (t = new TimeSpan(0, m, sec)) != TimeSpan.MinValue;
            }
            if (parts.Length == 3) // HH:MM:SS
            {
                return int.TryParse(parts[0], out int h) && int.TryParse(parts[1], out int m) && int.TryParse(parts[2], out int sec)
                    && h >= 0 && m >= 0 && m < 60 && sec >= 0 && sec < 60
                    && (t = new TimeSpan(h, m, sec)) != TimeSpan.MinValue;
            }
            return false;
        }

        static string FindFfmpeg(Config cfg)
        {
            string configured = cfg.FfmpegFor();
            if (File.Exists(configured)) return configured;
            // Try PATH
            string pathVar = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVar))
            {
                foreach (string dir in pathVar.Split(Path.PathSeparator))
                {
                    string p = Path.Combine(dir.Trim('"'), "ffmpeg.exe");
                    if (File.Exists(p)) return p;
                }
            }
            // Try next to exe
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string local = Path.Combine(exeDir, "ffmpeg.exe");
            if (File.Exists(local)) return local;
            return null;
        }

        static string FindFfprobe(Config cfg)
        {
            // First, check the configured ffmpeg path's directory for ffprobe
            string ffmpeg = cfg.FfmpegFor();
            if (ffmpeg.Length > 0)
            {
                string ffmpegDir = Path.GetDirectoryName(ffmpeg);
                if (!string.IsNullOrEmpty(ffmpegDir))
                {
                    string p = Path.Combine(ffmpegDir, "ffprobe.exe");
                    if (File.Exists(p)) return p;
                }
            }
            // Try PATH
            string pathVar = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVar))
            {
                foreach (string dir in pathVar.Split(Path.PathSeparator))
                {
                    string p = Path.Combine(dir.Trim('"'), "ffprobe.exe");
                    if (File.Exists(p)) return p;
                }
            }
            // Try next to exe
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string local = Path.Combine(exeDir, "ffprobe.exe");
            if (File.Exists(local)) return local;
            return null;
        }

        static string ProbeDuration(Config cfg, string file)
        {
            // Prefer ffprobe for duration
            string ffprobe = FindFfprobe(cfg);
            string ffmpeg = FindFfmpeg(cfg);
            string tool = ffprobe ?? ffmpeg;

            if (tool == null) return null;

            var psi = new ProcessStartInfo(tool, "-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"" + file + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            try
            {
                using (var proc = Process.Start(psi))
                {
                    proc.WaitForExit(10000);
                    string output = proc.StandardOutput.ReadToEnd().Trim();
                    if (double.TryParse(output, out double sec))
                    {
                        var ts = TimeSpan.FromSeconds(sec);
                        return string.Format("{0:D2}:{1:D2}:{2:D2}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
                    }
                }
            }
            catch { }
            return null;
        }

        static string ExtractPreviewFrame(Config cfg, string file, string durationStr)
        {
            string ffmpeg = FindFfmpeg(cfg);
            if (ffmpeg == null) return null;

            // Extract a frame at 1 second (or at start if duration < 1s)
            TimeSpan seek = TimeSpan.FromSeconds(1);
            if (!string.IsNullOrEmpty(durationStr) && TryParseTime(durationStr, out TimeSpan dur) && dur < TimeSpan.FromSeconds(1))
                seek = TimeSpan.Zero;

            string tempFile = Path.Combine(Path.GetTempPath(), "nightshift-preview-" + Guid.NewGuid().ToString("N") + ".jpg");
            var psi = new ProcessStartInfo(ffmpeg, "-y -ss " + seek.ToString(@"hh\:mm\:ss") + " -i \"" + file + "\" -vframes 1 -q:v 2 \"" + tempFile + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            try
            {
                using (var proc = Process.Start(psi))
                {
                    proc.WaitForExit(10000);
                    if (proc.ExitCode == 0 && File.Exists(tempFile))
                        return tempFile;
                }
            }
            catch { }
            return null;
        }

        static string BuildFfmpegArgs(string src, string dst, TimeSpan start, TimeSpan? end, bool reencode, bool bundled)
        {
            var sb = new StringBuilder();
            // No -y flag: refuse to overwrite existing file
            if (reencode)
            {
                // Exact trimming: output seeking (-ss after -i) with -t for duration
                // This decodes from start to exact frame, then encodes exact duration
                sb.Append("-i \"").Append(src).Append("\" ");
                sb.Append("-ss ").Append(start.ToString(@"hh\:mm\:ss")).Append(" ");
                if (end.HasValue)
                {
                    TimeSpan duration = end.Value - start;
                    sb.Append("-t ").Append(duration.ToString(@"hh\:mm\:ss")).Append(" ");
                }
                sb.Append(bundled ? "-c:v h264_mf -hw_encoding 0 -b:v 8M -pix_fmt yuv420p "
                    : "-c:v libx264 -preset medium -crf 20 ");
                sb.Append("-c:a aac -b:a 192k ");
            }
            else
            {
                // Fast copy mode: input seeking (keyframe-limited, as before)
                sb.Append("-ss ").Append(start.ToString(@"hh\:mm\:ss")).Append(" ");
                sb.Append("-i \"").Append(src).Append("\" ");
                if (end.HasValue)
                    sb.Append("-to ").Append(end.Value.ToString(@"hh\:mm\:ss")).Append(" ");
                sb.Append("-c copy ");
            }
            sb.Append("\"").Append(dst).Append("\"");
            return sb.ToString();
        }

        static void RunExport(IWin32Window owner, string ffmpeg, string args, Func<int, int> S)
        {
            var p = DesktopStyle.Current;
            var logForm = new Form
            {
                Text = "Exporting...",
                Font = new Font("Segoe UI", 10f),
                BackColor = p.Surface,
                ForeColor = p.Ink,
                FormBorderStyle = FormBorderStyle.Sizable,
                MaximizeBox = true,
                MinimizeBox = true,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(S(600), S(350))
            };
            DesktopStyle.Dress(logForm);                                         // themed title bar
            try { logForm.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(S(12)), BackColor = p.Surface };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(44)));
            logForm.Controls.Add(layout);

            var logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5f),
                BackColor = p.TextBoxBack,
                ForeColor = p.TextBoxFore,
                BorderStyle = BorderStyle.None
            };
            layout.Controls.Add(logBox, 0, 0);

            var closeBtn = new DesktopButton { Text = "Close", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel, Enabled = false };
            var btnPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
            btnPanel.Controls.Add(closeBtn);
            layout.Controls.Add(btnPanel, 0, 1);

            var done = new ManualResetEventSlim(false);

            var thread = new System.Threading.Thread(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo(ffmpeg, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                    };
                    logForm.BeginInvoke(new Action(() => AppendLog(logBox, "Running: " + ffmpeg + " " + args)));
                    logForm.BeginInvoke(new Action(() => AppendLog(logBox, "---")));

                    var proc = new Process { StartInfo = psi };
                    proc.OutputDataReceived += (s, e) => { if (e.Data != null) logForm.BeginInvoke(new Action(() => AppendLog(logBox, e.Data))); };
                    proc.ErrorDataReceived += (s, e) => { if (e.Data != null) logForm.BeginInvoke(new Action(() => AppendLog(logBox, e.Data))); };

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();

                    int code = proc.ExitCode;
                    logForm.BeginInvoke(new Action(() => AppendLog(logBox, "---")));
                    if (code == 0)
                        logForm.BeginInvoke(new Action(() => AppendLog(logBox, "Export completed successfully.")));
                    else
                        logForm.BeginInvoke(new Action(() => AppendLog(logBox, "FFmpeg exited with code " + code + ".")));
                }
                catch (Exception ex)
                {
                    logForm.BeginInvoke(new Action(() => AppendLog(logBox, "Error: " + ex.Message)));
                }
                finally
                {
                    done.Set();
                    logForm.BeginInvoke(new Action(() => { closeBtn.Text = "Close"; closeBtn.Enabled = true; }));
                }
            }) { IsBackground = true, Name = "TrimExport" };
            thread.Start();

            closeBtn.Click += (s, e) => { if (done.IsSet) logForm.Close(); };
            logForm.FormClosing += (s, e) => { if (!done.IsSet) e.Cancel = true; };

            logForm.ShowDialog(owner);
        }

        static void AppendLog(TextBox box, string line)
        {
            if (box.TextLength > 200000) box.Text = box.Text.Substring(box.TextLength - 100000);
            box.AppendText(line + Environment.NewLine);
            box.SelectionStart = box.TextLength;
            box.ScrollToCaret();
        }
    }
}
