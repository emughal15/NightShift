// JobDialog.cs - the "Add job" / "Edit job" window.
using System;                               // basic .NET types
using System.Drawing;                       // sizes and fonts
using System.Text.RegularExpressions;       // checking the progress pattern
using System.Windows.Forms;                 // windows and controls

namespace NightShift
{
    static class JobDialog
    {
        /// Shows the window for one job. Returns true if OK was pressed (the job is then changed).
        public static bool Edit(IWin32Window owner, Job job, string title)
        {
            using (var f = new Form())
            {
                float k; using (var g = f.CreateGraphics()) k = g.DpiX / 96f;   // screen scale
                Func<int, int> S = px => (int)(px * k);                          // scale a size
                f.Text = title;
                f.Font = new Font("Segoe UI", 10f);
                f.BackColor = Color.White;
                f.ForeColor = DesktopStyle.Ink;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;                 // fixed size, no maximize
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;                // over the main window
                f.AutoSize = true;                                               // grows to fit its contents
                f.AutoSizeMode = AutoSizeMode.GrowAndShrink;

                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Padding = new Padding(S(22)) };  // label | box | button
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(440)));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                f.Controls.Add(t);

                var name = Row(t, "Name", job.Name, null);                     // one row per setting
                var type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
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
                var est = new NumericUpDown { Minimum = 0, Maximum = 100000, Value = Math.Clamp(job.EstimateMinutes, 0, 100000), Width = S(90) };
                AddRow(t, "Rough length (minutes)", est, null);
                var check = Row(t, "Check command", job.CheckCommand, null);    // runs after the job succeeds
                var pass = Row(t, "Check passes if output has", job.CheckPassPattern, null);  // regex the check's output must match
                var pauseAfter = new CheckBox { Text = "Pause the queue after this job", Checked = job.PauseAfter, AutoSize = true };  // one-time stop
                AddRow(t, "", pauseAfter, null);

                var help = new Label
                {
                    AutoSize = true,
                    MaximumSize = new Size(S(640), 0),
                    ForeColor = DesktopStyle.Muted,
                    Padding = new Padding(0, S(6), 0, S(6)),
                    Text = "Blank boxes are fine. Run in folder: blank = the script's own folder. " +
                           "Log file: blank = show what the job prints. " +
                           "Progress pattern: a regex with two numbers, e.g.  Prompt (\\d+)/(\\d+)  shows 10/19 and a progress bar. " +
                           "Done if this file exists: the queue skips the job when that file is there (e.g. the finished video). " +
                           "Rough length: used for the finish-time guess. Jobs should be resumable: Pause stops them, Resume starts them again. " +
                           "Check command: run after the job succeeds (e.g. a script that checks the video); the job's note then says check PASS or FAIL. " +
                           "Check passes if output has: a regex, e.g.  RESULT: OK  (blank = exit code 0 is enough)."
                };
                t.Controls.Add(help, 0, t.RowCount);
                t.SetColumnSpan(help, 3);
                t.RowCount++;

                var ok = new DesktopButton { Text = "Save job", Style = ButtonStyle.Primary, Size = new Size(S(99), S(34)) };
                var cancel = new DesktopButton { Text = "Cancel", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
                row.Controls.Add(cancel);
                row.Controls.Add(ok);
                t.Controls.Add(row, 0, t.RowCount);
                t.SetColumnSpan(row, 3);
                t.RowCount++;
                f.AcceptButton = ok;                                             // Enter = OK
                f.CancelButton = cancel;                                         // Esc = Cancel

                ok.Click += (s, e) =>                                            // check before closing
                {
                    if (name.Text.Trim() == "") { MessageBox.Show(f, "Give the job a name.", "NightShift"); return; }
                    if (run.Text.Trim() == "") { MessageBox.Show(f, "Choose the script or program to run.", "NightShift"); return; }
                    if (rx.Text.Trim() != "")
                    {
                        try { new Regex(rx.Text.Trim()); }
                        catch (ArgumentException ex) { MessageBox.Show(f, "The progress pattern isn't a valid regex:\n" + ex.Message, "NightShift"); return; }
                    }
                    if (pass.Text.Trim() != "")                                  // the check's pass pattern must be a valid regex too
                    {
                        try { new Regex(pass.Text.Trim()); }
                        catch (ArgumentException ex) { MessageBox.Show(f, "The check pattern isn't a valid regex:\n" + ex.Message, "NightShift"); return; }
                    }
                    f.DialogResult = DialogResult.OK;                            // all fine: close
                };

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
        public static System.Collections.Generic.List<Job> FromTemplate(IWin32Window owner, Config cfg)
        {
            if (cfg.Templates.Count == 0)                                        // nothing to pick from
            {
                MessageBox.Show(owner, "There are no templates yet.\n\nAdd one under \"Templates\" in nightshift.json (see the README and examples\\video-queue.json).", "NightShift");
                return null;
            }
            using (var f = new Form())
            {
                float k; using (var g = f.CreateGraphics()) k = g.DpiX / 96f;   // screen scale
                Func<int, int> S = px => (int)(px * k);                          // scale a size
                f.Text = "Add from template";
                f.Font = new Font("Segoe UI", 10f);
                f.BackColor = Color.White;
                f.ForeColor = DesktopStyle.Ink;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.AutoSize = true;
                f.AutoSizeMode = AutoSizeMode.GrowAndShrink;

                var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(S(22)) };  // label | box
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(420)));
                f.Controls.Add(t);

                var pick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };  // the template list
                foreach (var tp in cfg.Templates) pick.Items.Add(tp.Name);
                AddRow(t, "Template", pick, null);
                var fieldsPanel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill, Margin = Padding.Empty };  // the template's fields
                fieldsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                fieldsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                t.Controls.Add(fieldsPanel, 0, t.RowCount);
                t.SetColumnSpan(fieldsPanel, 2);
                t.RowCount++;
                var preview = new Label { AutoSize = true, MaximumSize = new Size(S(600), 0), ForeColor = DesktopStyle.Muted, Padding = new Padding(0, S(6), 0, S(6)) };  // which jobs it adds
                t.Controls.Add(preview, 0, t.RowCount);
                t.SetColumnSpan(preview, 2);
                t.RowCount++;

                var boxes = new System.Collections.Generic.Dictionary<string, TextBox>();  // one text box per field
                Action showFields = () =>                                        // rebuild the field boxes for the chosen template
                {
                    var tp = cfg.Templates[pick.SelectedIndex];
                    fieldsPanel.SuspendLayout();
                    fieldsPanel.Controls.Clear();
                    fieldsPanel.RowCount = 0;
                    boxes.Clear();
                    foreach (var field in tp.Fields)
                    {
                        var box = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, AccessibleName = field };
                        boxes[field] = box;
                        AddRow(fieldsPanel, field, box, null);
                    }
                    fieldsPanel.ResumeLayout();
                    preview.Text = "Adds " + tp.Jobs.Count + " job(s): " + string.Join(", ", tp.Jobs.ConvertAll(j => j.Name)) +
                                   "\n{Field} in the template becomes what you type; {Field:safe} becomes a file-name version of it.";
                };
                pick.SelectedIndexChanged += (s, e) => showFields();
                pick.SelectedIndex = 0;                                          // show the first template's fields

                var ok = new DesktopButton { Text = "Add jobs", Style = ButtonStyle.Primary, Size = new Size(S(99), S(34)) };
                var cancel = new DesktopButton { Text = "Cancel", Size = new Size(S(80), S(34)), DialogResult = DialogResult.Cancel };
                var row = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
                row.Controls.Add(cancel);
                row.Controls.Add(ok);
                t.Controls.Add(row, 0, t.RowCount);
                t.SetColumnSpan(row, 2);
                t.RowCount++;
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                ok.Click += (s, e) =>                                            // every field must be filled in
                {
                    foreach (var kv in boxes)
                        if (kv.Value.Text.Trim() == "") { MessageBox.Show(f, "Fill in \"" + kv.Key + "\".", "NightShift"); kv.Value.Focus(); return; }
                    f.DialogResult = DialogResult.OK;
                };

                if (f.ShowDialog(owner) != DialogResult.OK) return null;        // cancelled
                var values = new System.Collections.Generic.Dictionary<string, string>();
                foreach (var kv in boxes) values[kv.Key] = kv.Value.Text.Trim(); // what was typed
                return cfg.Templates[pick.SelectedIndex].Make(values);          // the finished jobs
            }
        }
    }
}
