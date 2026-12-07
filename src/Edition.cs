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
        public const int TrialDays = 14;                 // everything in Pro is free for this long, no key or card
        /// Where Settings > Get help > Email support writes to. Empty opens a new email with only the subject filled in.
        public const string SupportEmail = "";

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
            int choice = DesktopMessage.Choose(owner, "NightShift", feature + " is part of NightShift Pro",
                what + "\n\nNightShift Pro is " + ProPrice + ", with a " + TrialDays + "-day free trial. " +
                "Everything else in NightShift stays free and open source.",
                "See NightShift Pro", "Close");
            if (choice == 0) OpenProPage();
        }

        public const string LiveWatchPitch = "Live watch keeps an eye on up to three Twitch, Kick or YouTube streams while they're live, " +
            "spots the moments chat goes wild, the streamer yells or a mod types !clip, and has a captioned vertical clip ready minutes later.";
        public const string TopClipsPitch = "Top clips takes the most-viewed clips viewers made on a Twitch or Kick channel today or this week " +
            "and turns them into captioned vertical clips with an AI title, crediting the streamer.";
        public const string ReelsPitch = "Auto-post publishes the clips you choose to Instagram and Facebook Reels and YouTube Shorts, " +
            "or sends them to your TikTok drafts, best score first.";
    }
}
