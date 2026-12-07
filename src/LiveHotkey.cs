// LiveHotkey.cs - the "Clip that" hotkey for Live watch. While a Live watch job runs, NightShift owns the key combo
// (RegisterHotKey); each press adds a line to clip-requests.jsonl in every channel's run folder, and livewatch.py
// clips that moment the way it clips a moderator's !clip.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace NightShift
{
    public static class LiveHotkey
    {
        public const string Default = "Ctrl+Alt+C";
        public const string RequestFile = "clip-requests.jsonl";     // read by livewatch.py
        public const int WM_HOTKEY = 0x0312;
        public const int Id = 0x4E53;                                 // the main window's hotkey
        const uint ModAlt = 1, ModControl = 2, ModShift = 4, ModWin = 8, ModNoRepeat = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        /// "Ctrl+Alt+C" -> modifiers and key. A combo needs Ctrl, Alt or Win (Shift alone would steal typing), or an F key.
        public static bool TryParse(string text, out uint modifiers, out Keys key)
        {
            modifiers = 0;
            key = Keys.None;
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (string raw in text.Split('+'))
            {
                string part = raw.Trim();
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": case "control": modifiers |= ModControl; continue;
                    case "alt": modifiers |= ModAlt; continue;
                    case "shift": modifiers |= ModShift; continue;
                    case "win": case "windows": modifiers |= ModWin; continue;
                }
                if (key != Keys.None || part.Length == 0) return false;      // two keys, or "Ctrl++"
                key = KeyFromName(part);
                if (key == Keys.None) return false;
            }
            bool function = key >= Keys.F1 && key <= Keys.F24;
            return key != Keys.None && ((modifiers & (ModControl | ModAlt | ModWin)) != 0 || function);
        }

        static Keys KeyFromName(string name)
        {
            if (name.Length == 1 && char.IsLetter(name[0]) && name[0] < 128) return Keys.A + (char.ToUpperInvariant(name[0]) - 'A');
            if (name.Length == 1 && char.IsDigit(name[0])) return Keys.D0 + (name[0] - '0');
            if (Enum.TryParse(name, true, out Keys parsed) && parsed != Keys.None && (parsed & Keys.Modifiers) == 0 && !IsModifierKey(parsed))
                return parsed;
            return Keys.None;
        }

        static bool IsModifierKey(Keys key) => key is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey or Keys.ShiftKey
            or Keys.LShiftKey or Keys.RShiftKey or Keys.Menu or Keys.LMenu or Keys.RMenu or Keys.LWin or Keys.RWin;

        /// The text for a key press from a KeyDown (KeyData), or null while only modifiers are held or the combo can't be a hotkey.
        public static string Format(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            if (key == Keys.None || IsModifierKey(key)) return null;
            var parts = new List<string>();
            if ((keyData & Keys.Control) != 0) parts.Add("Ctrl");
            if ((keyData & Keys.Alt) != 0) parts.Add("Alt");
            if ((keyData & Keys.Shift) != 0) parts.Add("Shift");
            parts.Add(KeyName(key));
            string text = string.Join("+", parts);
            return TryParse(text, out _, out _) ? text : null;
        }

        static string KeyName(Keys key) =>
            key >= Keys.A && key <= Keys.Z ? ((char)('A' + (key - Keys.A))).ToString()
            : key >= Keys.D0 && key <= Keys.D9 ? ((char)('0' + (key - Keys.D0))).ToString()
            : key.ToString();

        /// The saved form of a typed combo ("ctrl + alt + c" -> "Ctrl+Alt+C"), "" for off, or null if it isn't a hotkey.
        public static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            if (!TryParse(text, out uint modifiers, out Keys key)) return null;
            var parts = new List<string>();
            if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((modifiers & ModShift) != 0) parts.Add("Shift");
            if ((modifiers & ModWin) != 0) parts.Add("Win");
            parts.Add(KeyName(key));
            return string.Join("+", parts);
        }

        /// Claims the combo for this window. False when another app already owns it.
        public static bool Register(IntPtr window, int id, string text)
        {
            if (!TryParse(text, out uint modifiers, out Keys key)) return false;
            return RegisterHotKey(window, id, modifiers | ModNoRepeat, (uint)key);
        }

        public static void Unregister(IntPtr window, int id) => UnregisterHotKey(window, id);

        /// True if no other app owns the combo right now (Settings checks a new combo before saving it).
        public static bool Free(IntPtr window, string text)
        {
            const int probe = Id + 1;
            if (!Register(window, probe, text)) return false;
            Unregister(window, probe);
            return true;
        }

        /// One press: a line in each run folder's clip-requests.jsonl. Returns the folders it reached.
        public static List<string> Request(IEnumerable<string> folders, DateTimeOffset at)
        {
            var reached = new List<string>();
            string line = "{\"time\":" + (at.ToUnixTimeMilliseconds() / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) +
                ",\"source\":\"hotkey\"}\n";
            foreach (string folder in folders ?? Enumerable.Empty<string>())
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    using (var file = new FileStream(Path.Combine(folder, RequestFile), FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(line);
                        file.Write(bytes, 0, bytes.Length);                   // one write, so the reader never sees half a line
                    }
                    reached.Add(folder);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return reached;
        }
    }
}
