// JobRemoval.cs - one undoable queue removal. A second removal replaces it.
using System;
using System.Collections.Generic;

namespace NightShift
{
    /// The jobs just taken out of the queue, and where they sat.
    public sealed class JobRemoval
    {
        public const int Seconds = 10;
        public readonly List<(int Index, Job Job)> Items = new List<(int, Job)>();
        public DateTime ExpiresUtc { get; private set; }

        public string Text => Items.Count == 1
            ? "Removed " + Items[0].Job.Name + ". Undo"
            : "Removed " + Items.Count + " jobs. Undo";

        public bool Active(DateTime now) => Items.Count > 0 && now < ExpiresUtc;

        /// Take these jobs out, remembering each one's position, status and note.
        public static JobRemoval Take(IList<Job> queue, IEnumerable<Job> removing, DateTime now)
        {
            var chosen = new HashSet<Job>(removing);
            var batch = new JobRemoval { ExpiresUtc = now.AddSeconds(Seconds) };
            for (int i = 0; i < queue.Count; i++)
                if (chosen.Contains(queue[i])) batch.Items.Add((i, queue[i]));
            for (int i = queue.Count - 1; i >= 0; i--)
                if (chosen.Contains(queue[i])) queue.RemoveAt(i);
            return batch;
        }

        /// Put them back. Does nothing once the bar would have expired.
        public bool Undo(IList<Job> queue, DateTime now)
        {
            if (!Active(now)) return false;
            foreach (var item in Items)
                queue.Insert(Math.Min(Math.Max(item.Index, 0), queue.Count), item.Job);
            Items.Clear();
            return true;
        }
    }
}
