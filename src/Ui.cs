using System;                               // Action
using System.Threading;                     // Interlocked
using System.Windows.Forms;                 // Control

namespace NightShift
{
    /// <summary>
    /// Safe way for a background thread to update a window (2026-12-04 crash fix).
    /// Control.BeginInvoke throws when the window does not exist yet or is already closed, and an exception on a
    /// background thread closes NightShift (it did on 2026-12-04 from the Trim/Export preview probe, mid render).
    /// Ui.Post waits for the window if it is not shown yet and drops the update if the window is gone.
    /// </summary>
    static class Ui
    {
        public static void Post(Control c, Action a)
        {
            if (c == null || a == null || c.IsDisposed || c.Disposing) return;
            try
            {
                if (c.IsHandleCreated) { c.BeginInvoke(a); return; }
                int ran = 0;
                EventHandler h = null;
                h = (s, e) =>
                {
                    c.HandleCreated -= h;
                    if (Interlocked.Exchange(ref ran, 1) == 1) return;
                    try { c.BeginInvoke(a); } catch (InvalidOperationException) { }   // also covers ObjectDisposedException
                };
                c.HandleCreated += h;
                if (c.IsHandleCreated) h(c, EventArgs.Empty);   // the window appeared between the check and the subscribe
            }
            catch (InvalidOperationException) { }               // closed while we were posting (ObjectDisposedException too)
        }
    }
}
