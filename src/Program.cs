// Program.cs - where NightShift starts.
using System;                       // basic .NET types
using System.Threading;             // Mutex (stops a second copy opening)
using System.Windows.Forms;         // windows and buttons

namespace NightShift
{
    static class Program
    {
        [STAThread]                                                                  // windows need this mode
        static void Main(string[] args)
        {
            bool byWindows = Array.Exists(args, a => string.Equals(a, Startup.Flag, StringComparison.OrdinalIgnoreCase));  // started at sign-in?
            bool first;                                                              // true if no other NightShift is open
            using (var one = new Mutex(true, @"Local\NightShift-single-instance", out first))  // a name only one copy can hold
            {
                if (!first)                                                          // another copy holds it
                {
                    if (byWindows) return;                                           // at sign-in, just quietly do nothing
                    MessageBox.Show("NightShift is already open.", "NightShift");    // say so
                    return;                                                          // and quit (two queues would fight over the GPU)
                }
                ApplicationConfiguration.Initialize();
                Application.Run(new MainForm(byWindows));                            // open the main window (minimized if Windows started it) and wait until it closes
            }
        }
    }
}
