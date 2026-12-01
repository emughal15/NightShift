// Edition.cs - NightShift is open core: the free edition is this repository; NightShift Pro adds Live watch and auto-post (Reels, YouTube Shorts, TikTok drafts).
using System;
using System.Diagnostics;
using System.Windows.Forms;

namespace NightShift
{
    public static class Edition
    {
        /// Where people buy NightShift Pro (the Gumroad product page). Set this once the product exists.
        public const string ProUrl = "https://mughaleb.gumroad.com/l/nightshift-pro";
        public const string ProPrice = "$19.99 a year";
        public const int TrialDays = 7;

#if PRO
        public static readonly bool IsPro = true;
        public const string Name = "NightShift Pro";
#else
        public static readonly bool IsPro = false;
        public const string Name = "NightShift";
#endif

        public static void OpenProPage(Action<string> log = null)
        {
            try { Process.Start(new ProcessStartInfo(ProUrl) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception ex) { log?.Invoke("Could not open the NightShift Pro page: " + ex.Message); }
        }

        /// The free edition's answer when someone reaches for a Pro feature.
        public static void ShowProOffer(IWin32Window owner, string feature, string what)
        {
            var buy = new TaskDialogButton("See NightShift Pro");
            var page = new TaskDialogPage
            {
                Caption = "NightShift",
                Heading = feature + " is part of NightShift Pro",
                Text = what + "\n\nNightShift Pro is " + ProPrice + ", with a " + TrialDays + "-day free trial. " +
                       "Everything else in NightShift stays free and open source.",
                AllowCancel = true,
                Buttons = { buy, TaskDialogButton.Close }
            };
            if (TaskDialog.ShowDialog(owner, page) == buy) OpenProPage();
        }

        public const string LiveWatchPitch = "Live watch keeps an eye on up to three Twitch or YouTube streams while they're live, " +
            "spots the moments chat goes wild, and has a captioned vertical clip ready minutes later.";
        public const string ReelsPitch = "Auto-post publishes the clips you choose to Instagram and Facebook Reels and YouTube Shorts, " +
            "or sends them to your TikTok drafts, best score first.";
    }
}
