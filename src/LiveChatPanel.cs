using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NightShift
{
    sealed class LiveChatPanel : UserControl
    {
        const int MaxLines = 200;
        const int GetFirstVisibleLine = 0x00CE, LineScroll = 0x00B6, VerticalScrollMessage = 0x0115;
        const int VerticalBar = 1, ScrollBottom = 7;
        readonly ChatLogReader reader;
        readonly Timer timer = new Timer { Interval = 1000 };
        readonly Font bold = new Font("Segoe UI", 10f, FontStyle.Bold);
        readonly Queue<(ChatLogEntry entry, int length)> displayed = new();
        readonly List<DateTimeOffset> recent = new();
        ThemeMode? appliedTheme;
        readonly Label rate = new Label { Text = "0.0 msg/s", AutoSize = true, Dock = DockStyle.Right };
        readonly RichTextBox text = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, DetectUrls = false, HideSelection = false,
            ScrollBars = RichTextBoxScrollBars.Vertical, AccessibleName = "Live Twitch chat"
        };

        public string RunFolder { get; }

        public LiveChatPanel(string folder, Func<int, int> scale)
        {
            RunFolder = folder;
            reader = new ChatLogReader(Path.Combine(folder, "chat.log"));
            Height = scale(250);
            Padding = new Padding(scale(10));
            Margin = new Padding(0, scale(8), 0, scale(8));
            var header = new Panel { Dock = DockStyle.Top, Height = scale(26) };
            header.Controls.Add(new Label { Text = "Chat", Font = bold, AutoSize = true, Dock = DockStyle.Left });
            header.Controls.Add(rate);
            Controls.Add(text);
            Controls.Add(header);
            DesktopStyle.FollowThemeNatively(text);
            timer.Tick += (s, e) => UpdateChat();
        }

        public void Start()
        {
            if (timer.Enabled || IsDisposed) return;
            UpdateChat();
            timer.Start();
        }

        // LogTail opens and closes its file during each read.
        public void Stop() => timer.Stop();

        void UpdateChat()
        {
            var entries = reader.ReadNew();
            var now = DateTimeOffset.UtcNow;
            var cutoff = now.AddSeconds(-5);
            recent.RemoveAll(at => at <= cutoff);
            foreach (var entry in entries)
                if (!entry.IsSpike && entry.Timestamp > cutoff && entry.Timestamp <= now) recent.Add(entry.Timestamp);
            rate.Text = (recent.Count / 5.0).ToString("0.0", CultureInfo.CurrentCulture) + " msg/s";
            if (entries.Count == 0) return;

            int skip = Math.Max(0, entries.Count - MaxLines);
            int drop = Math.Max(0, displayed.Count + entries.Count - skip - MaxLines);
            int removed = 0;
            for (int i = 0; i < drop; i++) removed += displayed.Dequeue().length;
            PreserveScroll(removed, () =>
            {
                if (removed > 0)
                {
                    text.Select(0, removed);
                    text.SelectedText = "";
                }
                for (int i = skip; i < entries.Count; i++) Append(entries[i]);
            });
        }

        void Append(ChatLogEntry entry)
        {
            var p = DesktopStyle.Current;
            int start = text.TextLength;
            string prefix = entry.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  ";
            if (entry.IsSpike)
                Write(prefix + entry.User + ": " + entry.Message + "\n", p.PrimaryFill, bold);
            else
            {
                Write(prefix, p.Ink, text.Font);
                Write(entry.User + ": ", p.Muted, text.Font);
                Write(entry.Message + "\n", p.Ink, text.Font);
            }
            displayed.Enqueue((entry, text.TextLength - start));
        }

        void Write(string value, Color color, Font font)
        {
            text.Select(text.TextLength, 0);
            text.SelectionColor = color;
            text.SelectionFont = font;
            text.SelectedText = value;
        }

        public void ApplyTheme()
        {
            if (appliedTheme == DesktopStyle.CurrentMode) return;
            appliedTheme = DesktopStyle.CurrentMode;
            var p = DesktopStyle.Current;
            BackColor = p.Rail;
            ForeColor = p.Ink;
            rate.ForeColor = p.Muted;
            text.ForeColor = p.Ink;
            text.BackColor = p.Surface;
            if (displayed.Count == 0) return;
            PreserveScroll(0, () =>
            {
                var rows = displayed.ToArray();
                displayed.Clear();
                text.Clear();
                foreach (var row in rows) Append(row.entry);
            });
        }

        void PreserveScroll(int removed, Action update)
        {
            IntPtr handle = text.Handle;
            var scroll = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = 7 };
            bool follow = !GetScrollInfo(handle, VerticalBar, ref scroll) || scroll.Position + (long)scroll.Page >= scroll.Max;
            int anchor = FirstVisibleLine(handle);
            int firstChar = Math.Max(0, text.GetFirstCharIndexFromLine(anchor));
            int selection = text.SelectionStart, length = text.SelectionLength;
            text.ReadOnly = false;                                        // a read-only box beeps on every programmatic edit
            try { update(); }
            finally { text.ReadOnly = true; }
            int start = Math.Clamp(selection - removed, 0, text.TextLength);
            int end = Math.Clamp(selection + length - removed, start, text.TextLength);
            text.Select(start, end - start);
            if (follow)
                SendMessage(handle, VerticalScrollMessage, new IntPtr(ScrollBottom), IntPtr.Zero);
            else
            {
                int line = text.GetLineFromCharIndex(Math.Clamp(firstChar - removed, 0, text.TextLength));
                SendMessage(handle, LineScroll, IntPtr.Zero, new IntPtr(line - FirstVisibleLine(handle)));
            }
        }

        static int FirstVisibleLine(IntPtr handle) => SendMessage(handle, GetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32();

        [StructLayout(LayoutKind.Sequential)]
        struct ScrollInfo
        {
            public uint Size, Mask;
            public int Min, Max;
            public uint Page;
            public int Position, TrackPosition;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetScrollInfo(IntPtr handle, int bar, ref ScrollInfo info);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
            if (disposing) bold.Dispose();
        }
    }
}
