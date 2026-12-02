using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("AllScope")]
[assembly: AssemblyProduct("AllScope")]
[assembly: AssemblyDescription("Network privacy, connection drops and memory, 3 in 1")]
[assembly: AssemblyVersion("1.16.2.0")]
[assembly: AssemblyFileVersion("1.16.2.0")]

namespace AllScope
{
    internal static class Program
    {
        /// <summary>Where this copy was started from (kept from the start: an update renames the running file).</summary>
        public static readonly string ExePath = Application.ExecutablePath;

        [STAThread]
        static int Main(string[] args)
        {
            bool demo = args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Crash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(e.ExceptionObject as Exception);

            float dpi = 96;
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX; } catch { }
            Settings.Load().ApplyAppearance(dpi);

            if (!demo && !IsAdmin())
            {
                // The manifest normally takes care of this; this is the fallback.
                try
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args)) { Verb = "runas", UseShellExecute = true });
                    return 0;
                }
                catch (Win32Exception)
                {
                    MessageBox.Show("AllScope needs administrator rights, because Windows only lets administrators watch other programs' network activity.\n\nRight-click AllScope.exe and choose \"Run as administrator\".",
                        "AllScope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }
            }

            bool created;
            bool oldFree;
            using (var oldApp = new Mutex(true, "Local\\LeakScope.SingleInstance", out oldFree))
            using (var mutex = new Mutex(true, "Local\\AllScope.SingleInstance", out created))
            {
                if (Arg("--restarted") != null)
                {
                    // Restarting to apply a new look: wait for the previous AllScope window to finish closing.
                    // It holds the legacy LeakScope name too (so LeakScope can't run alongside it), so wait for both;
                    // otherwise it looks as if the old LeakScope were running.
                    if (!created) try { created = mutex.WaitOne(20000); } catch (AbandonedMutexException) { created = true; }
                    if (!oldFree) try { oldFree = oldApp.WaitOne(20000); } catch (AbandonedMutexException) { oldFree = true; }
                }
                // Check for another AllScope first: a running AllScope also holds the LeakScope name,
                // so the LeakScope message would be wrong for it.
                if (!created && !demo)
                {
                    // already running (maybe in the tray): bring that one to the front instead
                    if (SingleInstance.AskRunningToShow()) return 0;
                    MessageBox.Show("AllScope is already running. Look for its icon in the system tray.", "AllScope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                if (!oldFree && !demo)
                {
                    MessageBox.Show("The older LeakScope is still running. AllScope replaces it (your blocks and settings carry over), so exit LeakScope from its tray icon first, then start AllScope again.", "AllScope", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                Log.Write("AllScope starting" + (demo ? " (demo)" : "") + ", OS " + Environment.OSVersion + ", 64-bit=" + Environment.Is64BitProcess + ", DPI " + dpi);
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) Application.AddMessageFilter(new WheelRedirect());
                TitleBar.Install();
                Application.Run(new MainForm(demo));
            }
            return 0;
        }

        /// <summary>Value after a command-line switch ("--tab 2" -> "2"); "" for a switch with no value; null if absent.</summary>
        public static string Arg(string name)
        {
            var a = Environment.GetCommandLineArgs();
            for (int i = 1; i < a.Length; i++)
                if (string.Equals(a[i], name, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[i + 1] : "";
            return null;
        }

        /// <summary>Starts a fresh copy of AllScope (to apply appearance changes, or after an update); the caller then exits.</summary>
        public static void Restart(params string[] extra)
        {
            var old = Environment.GetCommandLineArgs().Skip(1).ToList();
            var args = new List<string>();
            for (int i = 0; i < old.Count; i++)
            {
                if (old[i] == "--restarted") continue;
                if (old[i] == "--updated") { if (i + 1 < old.Count && !old[i + 1].StartsWith("--")) i++; continue; }   // only for the first start after an update
                args.Add(old[i]);
            }
            args.Add("--restarted");
            if (extra != null) args.AddRange(extra);
            var psi = new ProcessStartInfo(ExePath, string.Join(" ", args.Select(a => a.Contains(" ") ? "\"" + a + "\"" : a))) { UseShellExecute = false };
            using (Process.Start(psi)) { }
        }

        static bool IsAdmin()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        static int _crashShown;

        static void Crash(Exception ex)
        {
            Log.Write("Unhandled: " + ex);
            if (Interlocked.Exchange(ref _crashShown, 1) == 0)
            {
                try
                {
                    MessageBox.Show("Something went wrong:\n\n" + (ex != null ? ex.Message : "unknown error") + "\n\nDetails were written to %LOCALAPPDATA%\\AllScope\\allscope.log",
                        "AllScope", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
                Interlocked.Exchange(ref _crashShown, 0);
            }
        }
    }
}
