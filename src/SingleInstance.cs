using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// Starting AllScope while it's already running (a shortcut, a Stream Deck / HubDeck button, the Start menu) brings the
    /// running one to the front, out of the tray if it's there, instead of a second copy or an "already running" message.
    /// The new copy sets a named event and exits; the running copy waits on it.
    /// </summary>
    internal static class SingleInstance
    {
        const string ShowEventName = "Local\\AllScope.Show";
        const int ASFW_ANY = -1;

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>In the copy that's starting: asks the running one to come to the front. False if it couldn't be reached.</summary>
        public static bool AskRunningToShow()
        {
            try
            {
                try { AllowSetForegroundWindow(ASFW_ANY); } catch { }   // the button press gave this copy the right to take the foreground: pass it on
                using (var ev = EventWaitHandle.OpenExisting(ShowEventName))
                {
                    ev.Set();
                    return true;
                }
            }
            catch (Exception ex) { Log.Write("Bring AllScope to the front: " + ex.Message); return false; }
        }

        /// <summary>In the running copy: brings <paramref name="form"/> to the front whenever another copy asks.</summary>
        public static void Listen(Form form, Action show)
        {
            EventWaitHandle ev;
            try { ev = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); }
            catch (Exception ex) { Log.Write("Show event: " + ex.Message); return; }
            var t = new Thread(() =>
            {
                while (true)
                {
                    try { ev.WaitOne(); } catch { return; }
                    if (form.IsDisposed) return;
                    try
                    {
                        form.BeginInvoke((Action)(() =>
                        {
                            show();
                            try { form.TopMost = true; form.TopMost = false; SetForegroundWindow(form.Handle); } catch { }
                        }));
                    }
                    catch { return; }
                }
            }) { IsBackground = true, Name = "AllScope show" };
            t.Start();
            form.FormClosed += (o, e) => { try { ev.Dispose(); } catch { } };
        }
    }
}
