// TrialNotice.cs - the Pro trial countdown and the two one-time reminders. The owner build never shows either.
using System;

namespace NightShift
{
    public static class TrialNotice
    {
        public enum Kind { None, ThreeDays, Ended }

        /// "Pro trial: N days left", "Pro trial: last day", or null when there is nothing to show.
        public static string Text(DateTime nowUtc, DateTime endsUtc, bool licensed, bool owner)
        {
            if (owner || licensed || nowUtc >= endsUtc) return null;
            var left = endsUtc - nowUtc;
            if (left.TotalHours < 24) return "Pro trial: last day";
            int days = (int)Math.Ceiling(left.TotalDays);
            return "Pro trial: " + days + (days == 1 ? " day left" : " days left");
        }

        /// Which reminder is due. Each one is due only while its "shown" flag is still clear.
        public static Kind Due(DateTime nowUtc, DateTime endsUtc, bool licensed, bool owner, bool threeDayShown, bool endedShown)
        {
            if (owner || licensed) return Kind.None;
            if (nowUtc >= endsUtc) return endedShown ? Kind.None : Kind.Ended;
            if ((endsUtc - nowUtc).TotalDays <= 3 && !threeDayShown) return Kind.ThreeDays;
            return Kind.None;
        }

        public static void Mark(Config cfg, Kind kind)
        {
            if (cfg == null) return;
            if (kind == Kind.ThreeDays) cfg.TrialThreeDayShown = true;
            else if (kind == Kind.Ended) cfg.TrialEndedShown = true;
        }

        /// What Tonight should paint right now.
        public static string Live()
        {
#if PRO_OWNER
            return null;
#elif PRO
            return Text(DateTime.UtcNow, ProLicense.TrialEndsUtc, ProLicense.Licensed, owner: false);
#else
            return null;
#endif
        }
    }
}
