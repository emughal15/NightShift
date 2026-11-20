using System;
using System.Collections.Generic;
using System.Globalization;

namespace NightShift
{
    public sealed record ChatLogEntry(DateTimeOffset Timestamp, string User, string Message)
    {
        public bool IsSpike => User == "\u26A1NightShift";
    }

    public sealed class ChatLogReader
    {
        readonly LogTail tail;

        public ChatLogReader(string path)
        {
            tail = new LogTail(path, 1 << 20, followRotation: true);
        }

        public List<ChatLogEntry> ReadNew()
        {
            var entries = new List<ChatLogEntry>();
            foreach (string line in tail.ReadNew())
            {
                string[] fields = line.Split('\t', 3);
                if (fields.Length == 3 && fields[1].Length > 0 &&
                    DateTimeOffset.TryParse(fields[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var timestamp))
                    entries.Add(new ChatLogEntry(timestamp, fields[1], fields[2]));
            }
            return entries;
        }
    }
}
