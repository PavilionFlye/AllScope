using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;

namespace AllScope
{
    /// <summary>
    /// "Start AllScope when I sign in": a Task Scheduler task that starts AllScope at sign-in, in the tray,
    /// with administrator rights. (The Run key can't start a program that needs administrator rights.)
    /// </summary>
    internal static class StartupTask
    {
        public const string Name = "AllScope";
        public const string TrayArg = "--tray";

        static bool? _on;
        static readonly object Sync = new object();

        /// <summary>Whether the task is there (cached; <see cref="Refresh"/> reads it again).</summary>
        public static bool IsOn { get { lock (Sync) return _on ?? false; } }

        /// <summary>Reads the task once (off the UI thread), and points it at this copy if AllScope was moved.</summary>
        public static void Refresh()
        {
            string cmd;
            bool on = Query(out cmd);
            lock (Sync) _on = on;
            if (on && cmd != null && !string.Equals(cmd.Trim('"'), Program.ExePath, StringComparison.OrdinalIgnoreCase))
            {
                string err = Create();
                Log.Write(err == null ? "Startup task moved to " + Program.ExePath : "Startup task move: " + err);
            }
        }

        /// <summary>Turns it on or off. Returns null when it worked, else what went wrong.</summary>
        public static string Set(bool on)
        {
            string err = on ? Create() : Delete();
            string cmd;
            bool now = Query(out cmd);
            lock (Sync) _on = now;
            if (err == null && now != on) err = on ? "Task Scheduler didn't keep the task." : "Task Scheduler still has the task.";
            return err;
        }

        static string Create()
        {
            string xml = TaskXml(Program.ExePath, Environment.UserDomainName + "\\" + Environment.UserName);
            string file = Path.Combine(Path.GetTempPath(), "AllScope-startup-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                string output;
                int code = Run("/Create /TN \"" + Name + "\" /XML \"" + file + "\" /F", out output);
                return code == 0 ? null : (output.Trim().Length > 0 ? output.Trim() : "schtasks exit code " + code);
            }
            catch (Exception ex) { return ex.Message; }
            finally { try { File.Delete(file); } catch { } }
        }

        static string Delete()
        {
            string output;
            int code = Run("/Delete /TN \"" + Name + "\" /F", out output);
            return code == 0 || !Query(out output) ? null : output.Trim();
        }

        /// <summary>True if the task exists; <paramref name="command"/> is the program it starts.</summary>
        static bool Query(out string command)
        {
            command = null;
            string output;
            if (Run("/Query /TN \"" + Name + "\" /XML", out output) != 0) return false;
            int a = output.IndexOf("<Command>", StringComparison.OrdinalIgnoreCase), b = output.IndexOf("</Command>", StringComparison.OrdinalIgnoreCase);
            if (a >= 0 && b > a) command = SecurityElement.FromString("<c>" + output.Substring(a + 9, b - a - 9) + "</c>")?.Text;
            return true;
        }

        static int Run(string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd(), e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } output = "Task Scheduler didn't answer."; return -1; }
                    output = (o + "\n" + e).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }

        /// <summary>At sign-in (after a short wait so Windows settles), in the tray, with highest rights; no time limit, runs on battery.</summary>
        internal static string TaskXml(string exe, string user)
        {
            Func<string, string> esc = SecurityElement.Escape;
            string dir = null;
            try { dir = Path.GetDirectoryName(exe); } catch { }
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Starts AllScope in the tray when you sign in.</Description></RegistrationInfo>\r\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + esc(user) + "</UserId><Delay>PT15S</Delay></LogonTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + esc(exe) + "</Command><Arguments>" + TrayArg + "</Arguments>" + (string.IsNullOrEmpty(dir) ? "" : "<WorkingDirectory>" + esc(dir) + "</WorkingDirectory>") + "</Exec></Actions>\r\n" +
                "</Task>\r\n";
        }
    }
}
