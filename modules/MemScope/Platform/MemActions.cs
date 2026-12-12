using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using MemScope.Core;

namespace MemScope.Platform
{
    /// <summary>What an action will do, shown to the user before anything happens.</summary>
    public sealed class ActionPlan
    {
        public ActionKind Kind;
        public AppGroup Group;
        public Finding Finding;
        public StartupItem Startup;
        public List<Target> Targets = new List<Target>();
        public List<string> Services = new List<string>();
        public string StartCommand = "";      // what "start it again" runs
        public string Title = "";
        public string What = "";              // plain description of the effect
        public string Caveat = "";
        public bool CanRun = true;
        public string WhyNot = "";
        public bool NeedsConfirm = true;
        public bool NeedsAdmin;
        public long Bytes;                    // memory held by the targets right now

        public sealed class Target { public int Pid; public string Name = ""; public long Private, Ws; public bool HasWindow; public string Path = ""; }
    }

    public sealed class ActionResult
    {
        public bool Ok;
        public string Message = "";
        public string UndoLabel;
        public Func<ActionResult> Undo;
        public string[] AdminScript;          // if some part needs an elevated, visible PowerShell window
        public string AdminTitle;
    }

    public static class MemActions
    {
        private static readonly HashSet<string> CriticalServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "BrokerInfrastructure", "Power", "PlugPlay", "SamSs", "EventLog", "Schedule",
            "SystemEventsBroker", "CoreMessagingRegistrar", "gpsvc", "ProfSvc", "UserManager", "StateRepository", "WinDefend", "WdNisSvc",
            "mpssvc", "BFE", "Dnscache", "nsi", "Dhcp", "TimeBrokerSvc", "CryptSvc", "AppXSvc", "camsvc", "KeyIso", "VaultSvc", "Netlogon",
            "LanmanWorkstation", "LanmanServer", "TermService", "Sense", "SecurityHealthService"
        };

        // Apps with an official "please exit" switch (graceful, saves state)
        private static readonly Dictionary<string, string> GracefulExit = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "steam", "-shutdown" }
        };

        public static bool NeedsConfirm(ActionKind k)
        {
            return k == ActionKind.CloseApp || k == ActionKind.EndProcess || k == ActionKind.RestartApp || k == ActionKind.TrimMemory ||
                   k == ActionKind.DisableStartup || k == ActionKind.RestartService || k == ActionKind.WslShutdown;
        }

        // ------------------------------------------------------------------ planning
        public static ActionPlan Plan(ActionKind k, AppGroup g, Finding f, MemSession s)
        {
            var p = new ActionPlan { Kind = k, Group = g, Finding = f, Startup = g != null ? g.Startup : null, NeedsConfirm = NeedsConfirm(k) };
            string name = g != null ? g.Display : "";
            if (s != null && s.IsExample && p.NeedsConfirm)
            {
                p.CanRun = false;
                p.WhyNot = "This is an example session, so nothing on your PC is touched. Start tracking (or open one of your own sessions) to use the actions.";
            }

            switch (k)
            {
                case ActionKind.CloseApp:
                case ActionKind.EndProcess:
                case ActionKind.RestartApp:
                case ActionKind.TrimMemory:
                    if (g == null) { p.CanRun = false; p.WhyNot = "No app selected."; break; }
                    if (g.IsSystem && !(k == ActionKind.RestartApp && g.Group == "explorer") && k != ActionKind.TrimMemory)
                    { p.CanRun = false; p.WhyNot = name + " is part of Windows (or your security software), so AllScope won't close it."; }
                    if (p.CanRun || s == null || !s.IsExample) FindTargets(p, g);
                    p.Bytes = p.Targets.Count > 0 ? p.Targets.Sum(t => t.Private) : (s != null && s.IsExample ? g.NowPrivate : 0);
                    if (p.CanRun && p.Targets.Count == 0) { p.CanRun = false; p.WhyNot = name + " isn't running right now."; }
                    p.StartCommand = StartCommandFor(g, p.Targets);
                    break;
                case ActionKind.DisableStartup:
                    if (p.Startup == null) { p.CanRun = false; p.WhyNot = "No startup entry was found for " + name + "."; break; }
                    p.NeedsAdmin = p.Startup.NeedsAdmin;
                    break;
                case ActionKind.RestartService:
                    {
                        string svcs = f != null && f.Instance != null && !string.IsNullOrEmpty(f.Instance.Services) ? f.Instance.Services : g != null ? g.Services : "";
                        var all = svcs.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        p.Services = all.Where(x => !CriticalServices.Contains(x)).ToList();
                        if (p.Services.Count == 0)
                        { p.CanRun = false; p.WhyNot = all.Count == 0 ? "No service name is known for this process." : "That service (" + string.Join(", ", all) + ") is core to Windows and can't be restarted safely while Windows runs. A reboot clears it."; }
                        p.NeedsAdmin = true;
                        if (f != null && f.Instance != null) p.Bytes = (long)f.Bytes;
                        break;
                    }
                case ActionKind.WslShutdown:
                    if (g != null) FindTargets(p, g);
                    p.Bytes = p.Targets.Sum(t => Math.Max(t.Private, t.Ws));
                    break;
            }
            Describe(p, name);
            return p;
        }

        private static void Describe(ActionPlan p, string name)
        {
            string list = p.Targets.Count > 0 ? string.Join(", ", p.Targets.GroupBy(t => t.Name).Select(x => x.Key + ".exe" + (x.Count() > 1 ? " ×" + x.Count() : ""))) :
                          p.Group != null ? string.Join(", ", p.Group.Instances.Select(i => i.Name + ".exe").Distinct()) : "";
            string mem = p.Bytes > 0 ? " (" + TimeUtil.Bytes(p.Bytes) + " right now)" : "";
            switch (p.Kind)
            {
                case ActionKind.CloseApp:
                    p.Title = "Close " + name;
                    p.What = "Asks " + name + " to close, like clicking its X or choosing Exit" + mem + "." + (list.Length > 0 ? " Processes: " + list + "." : "");
                    if (p.Targets.Count > 0 && !p.Targets.Any(t => t.HasWindow) && !GracefulExit.ContainsKey(p.Group.Group))
                        p.What += " It has no open window, so AllScope ends its processes instead.";
                    p.Caveat = "Anything unsaved in " + name + " could be lost. You can start it again from here afterwards.";
                    break;
                case ActionKind.EndProcess:
                    p.Title = "End " + name;
                    p.What = "Ends these processes immediately: " + list + mem + ".";
                    p.Caveat = "Like Task Manager's End task: no chance to save. You can start it again from here afterwards.";
                    break;
                case ActionKind.RestartApp:
                    p.Title = "Restart " + name;
                    p.What = "Closes " + name + (list.Length > 0 ? " (" + list + ")" : "") + mem + " and starts it again" + (p.StartCommand.Length > 0 ? " with: " + p.StartCommand : "") + ". Restarting gives back everything a leak has piled up.";
                    p.Caveat = p.Group != null && p.Group.Category == AppCategory.Browser ? "Save anything you're typing first. The browser reopens your tabs only if 'Continue where you left off' is on; otherwise press Ctrl+Shift+T after it restarts to bring them back." :
                               p.Group != null && p.Group.Group == "explorer" ? "The taskbar and open File Explorer windows disappear for a few seconds and come back." :
                               "Save anything open in " + name + " first.";
                    if (p.StartCommand.Length == 0) p.Caveat += " AllScope couldn't work out how to start it again, so you'll need to reopen it yourself.";
                    break;
                case ActionKind.TrimMemory:
                    p.Title = "Trim " + name + "'s memory";
                    p.What = "Asks Windows to take back the RAM " + name + " isn't actively touching" + (list.Length > 0 ? " (" + list + ")" : "") + ". It keeps running; whatever it needs later is read back in.";
                    p.Caveat = "This is a short-term relief for idle apps, not a fix: a leaking app keeps growing. Trimming an app you're about to use makes it briefly sluggish.";
                    break;
                case ActionKind.DisableStartup:
                    p.Title = "Stop " + name + " starting with Windows";
                    p.What = p.Startup == null ? "" : "Turns off the startup entry '" + p.Startup.Name + "' (" + p.Startup.Source + "), exactly like Task Manager's Startup tab does. The entry itself is kept, so you can turn it back on.";
                    p.Caveat = (p.NeedsAdmin ? "This entry is for all users, so it's changed in a visible administrator PowerShell window. " : "") + "It's still running now; close it too if you want the memory back today.";
                    break;
                case ActionKind.RestartService:
                    p.Title = "Restart service " + string.Join(", ", p.Services);
                    p.What = "Opens a PowerShell window as administrator and runs: Restart-Service -Name " + string.Join(",", p.Services.Select(x => "'" + x + "'")) + " -Force. A restarted service starts fresh, which releases what it leaked.";
                    p.Caveat = "It runs in a visible PowerShell window. Features that depend on this service pause for a few seconds.";
                    break;
                case ActionKind.WslShutdown:
                    p.Title = "Shut down WSL";
                    p.What = "Runs 'wsl --shutdown', which stops all WSL Linux distributions and the VM that holds their memory" + mem + ".";
                    p.Caveat = "Anything running inside WSL (and Docker Desktop, if it uses WSL) stops. Opening a WSL terminal starts it again.";
                    break;
            }
        }

        private static void FindTargets(ActionPlan p, AppGroup g)
        {
            var paths = new HashSet<string>(g.Instances.Select(i => i.Path).Where(x => !string.IsNullOrEmpty(x)), StringComparer.OrdinalIgnoreCase);
            Process[] procs;
            try { procs = Process.GetProcesses(); } catch { return; }
            HashSet<int> windows;
            try { windows = MemNative.VisibleWindowPids(); } catch { windows = new HashSet<int>(); }
            int self = Process.GetCurrentProcess().Id;
            foreach (var pr in procs)
            {
                try
                {
                    if (pr.Id == self || pr.Id <= 4) continue;
                    string n = pr.ProcessName;
                    if (!string.Equals(KnownApps.Family(n), g.Group, StringComparison.OrdinalIgnoreCase)) continue;
                    string path = ImagePath(pr.Id);
                    // generic names (python, java, node...) can belong to unrelated programs: only take the same executable files we saw
                    if (paths.Count > 0 && !string.IsNullOrEmpty(path) && !paths.Contains(path) && !SameFolderTree(path, paths)) continue;
                    p.Targets.Add(new ActionPlan.Target { Pid = pr.Id, Name = n, Private = pr.PrivateMemorySize64, Ws = pr.WorkingSet64, HasWindow = windows.Contains(pr.Id), Path = path ?? "" });
                }
                catch { }
                finally { pr.Dispose(); }
            }
        }

        private static bool SameFolderTree(string path, HashSet<string> known)
        {
            foreach (var k in known)
            {
                string d = Path.GetDirectoryName(k);
                if (!string.IsNullOrEmpty(d) && d.Count(c => c == '\\') >= 3 && path.StartsWith(Path.GetDirectoryName(d) ?? d, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string ImagePath(int pid)
        {
            IntPtr h = MemNative.OpenProcess(MemNative.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try { var sb = new System.Text.StringBuilder(1024); int len = sb.Capacity; return MemNative.QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString() : null; }
            finally { MemNative.CloseHandle(h); }
        }

        private static string StartCommandFor(AppGroup g, List<ActionPlan.Target> targets)
        {
            if (g == null) return "";
            if (g.Group == "explorer") return "explorer.exe";
            if (g.Startup != null && !string.IsNullOrEmpty(g.Startup.Command)) return g.Startup.Command;
            string main = targets.Where(t => t.HasWindow && t.Path.Length > 0).Select(t => t.Path).FirstOrDefault()
                       ?? targets.Where(t => string.Equals(t.Name, g.Group, StringComparison.OrdinalIgnoreCase) && t.Path.Length > 0).Select(t => t.Path).FirstOrDefault()
                       ?? g.Instances.Where(i => string.Equals(i.Name, g.Group, StringComparison.OrdinalIgnoreCase) && i.Path.Length > 0).Select(i => i.Path).FirstOrDefault()
                       ?? (g.Path ?? "");
            return string.IsNullOrEmpty(main) ? "" : "\"" + main + "\"";
        }

        // ------------------------------------------------------------------ execution
        public static ActionResult Execute(ActionPlan p, MemMonitor mon)
        {
            if (!p.CanRun) return new ActionResult { Ok = false, Message = p.WhyNot };
            ActionResult r;
            try
            {
                switch (p.Kind)
                {
                    case ActionKind.CloseApp: r = Close(p, graceful: true); break;
                    case ActionKind.EndProcess: r = Close(p, graceful: false); break;
                    case ActionKind.RestartApp: r = Restart(p); break;
                    case ActionKind.TrimMemory: r = Trim(p); break;
                    case ActionKind.DisableStartup: r = SetStartup(p.Startup, false, mon); break;
                    case ActionKind.RestartService:
                        r = new ActionResult
                        {
                            Ok = true, AdminTitle = "Restart service " + string.Join(", ", p.Services),
                            AdminScript = new[] { "Restart-Service -Name " + string.Join(",", p.Services.Select(x => "'" + x + "'")) + " -Force -Verbose", "Get-Service -Name " + string.Join(",", p.Services.Select(x => "'" + x + "'")) + " | Format-Table -AutoSize Name, Status, DisplayName" },
                            Message = "Opened an administrator PowerShell window to restart the service."
                        };
                        break;
                    case ActionKind.WslShutdown:
                        using (Process.Start(new ProcessStartInfo("wsl.exe", "--shutdown") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal })) { }
                        r = new ActionResult { Ok = true, Message = "Asked WSL to shut down. Its memory is returned within a few seconds." };
                        break;
                    default: r = new ActionResult { Ok = false, Message = "Not an action." }; break;
                }
            }
            catch (Exception ex) { r = new ActionResult { Ok = false, Message = ex.Message }; }
            if (mon != null && r.Ok && r.AdminScript == null) mon.MarkAction(p.Title + (p.Bytes > 0 ? " (" + TimeUtil.Bytes(p.Bytes) + ")" : ""));
            return r;
        }

        private static ActionResult Close(ActionPlan p, bool graceful)
        {
            var targets = p.Targets;
            var denied = new List<int>();
            string grace;
            if (graceful && GracefulExit.TryGetValue(p.Group.Group, out grace))
            {
                string exe = targets.Where(t => string.Equals(t.Name, p.Group.Group, StringComparison.OrdinalIgnoreCase)).Select(t => t.Path).FirstOrDefault(x => !string.IsNullOrEmpty(x));
                if (exe != null) { try { using (Process.Start(new ProcessStartInfo(exe, grace) { UseShellExecute = true })) { } } catch { } }
                if (WaitGone(targets, 15000)) return Closed(p, "closed itself");
            }
            else if (graceful && p.Group.Group != "explorer" && targets.Any(t => t.HasWindow))
            {
                MemNative.CloseWindowsOf(new HashSet<int>(targets.Select(t => t.Pid)));
                if (WaitGone(targets, 8000)) return Closed(p, "closed");
                // still around: a window may be asking "save changes?", or the app just went to the tray (Discord, Steam, Teams...)
                HashSet<int> visible;
                try { visible = MemNative.VisibleWindowPids(); } catch { visible = new HashSet<int>(); }
                var left = Alive(targets);
                if (left.Any(t => visible.Contains(t.Pid)))
                    return new ActionResult { Ok = false, Message = p.Group.Display + " is still open; it may be asking you something (like saving changes) or it minimized to the tray. Check its window, or use End process." };
            }
            foreach (var t in Alive(targets))
            {
                try { using (var pr = Process.GetProcessById(t.Pid)) { pr.Kill(); } }
                catch (Win32Exception) { denied.Add(t.Pid); }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
            }
            WaitGone(targets.Where(t => !denied.Contains(t.Pid)).ToList(), 5000);
            var r = Closed(p, graceful ? "closed" : "ended");
            if (denied.Count > 0)
            {
                r.AdminTitle = "End " + p.Group.Display + " (admin)";
                r.AdminScript = new[] { "Stop-Process -Id " + string.Join(",", denied) + " -Force -Verbose" };
                r.Message += " " + denied.Count + " process(es) refused to close directly; a visible administrator PowerShell window ends them.";
            }
            return r;
        }

        private static ActionResult Closed(ActionPlan p, string verb)
        {
            var r = new ActionResult { Ok = true, Message = p.Group.Display + " " + verb + (p.Bytes > 0 ? ", about " + TimeUtil.Bytes(p.Bytes) + " given back." : ".") };
            if (!string.IsNullOrEmpty(p.StartCommand))
            {
                string cmd = p.StartCommand;
                r.UndoLabel = "Start " + p.Group.Display + " Again";
                r.Undo = () => StartCommand(cmd);
            }
            return r;
        }

        private static ActionResult Restart(ActionPlan p)
        {
            var closed = Close(p, graceful: true);
            if (!closed.Ok) return closed;
            if (p.Group.Group == "explorer")
            {
                Thread.Sleep(3000); // Windows normally restarts the shell itself
                if (Process.GetProcessesByName("explorer").Length == 0) StartCommand("explorer.exe");
                return new ActionResult { Ok = true, Message = "Explorer restarted." };
            }
            if (string.IsNullOrEmpty(p.StartCommand)) { closed.Message += " Start it again yourself when you need it."; return closed; }
            Thread.Sleep(1500);
            var st = StartCommand(p.StartCommand);
            return new ActionResult { Ok = st.Ok, Message = st.Ok ? p.Group.Display + " restarted" + (p.Bytes > 0 ? " (it was holding " + TimeUtil.Bytes(p.Bytes) + ")." : ".") : closed.Message + " Couldn't start it again: " + st.Message, AdminScript = closed.AdminScript, AdminTitle = closed.AdminTitle };
        }

        public static ActionResult StartCommand(string cmd)
        {
            try
            {
                string exe = StartupScanner.ExeFromCommand(cmd);
                string args = "";
                string c = Environment.ExpandEnvironmentVariables(cmd.Trim());
                int at = c.StartsWith("\"") ? c.IndexOf('"', 1) + 1 : c.IndexOf(exe, StringComparison.OrdinalIgnoreCase) + exe.Length;
                if (at > 0 && at < c.Length) args = c.Substring(at).Trim();
                string wd = null;
                try { string d = Path.GetDirectoryName(exe); if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) wd = d; } catch { }
                // merged into AllScope, which runs as administrator: start the app as the signed-in user, like Windows does at sign-in
                AllScope.UserShell.Start(exe, args, wd);
                return new ActionResult { Ok = true, Message = "Started." };
            }
            catch (Exception ex) { return new ActionResult { Ok = false, Message = ex.Message }; }
        }

        private static ActionResult Trim(ActionPlan p)
        {
            long before = 0, after = 0; int done = 0, denied = 0;
            foreach (var t in p.Targets)
            {
                IntPtr h = MemNative.OpenProcess(MemNative.PROCESS_QUERY_LIMITED_INFORMATION | MemNative.PROCESS_SET_QUOTA, false, t.Pid);
                if (h == IntPtr.Zero) { denied++; continue; }
                try { if (MemNative.EmptyWorkingSet(h)) done++; } finally { MemNative.CloseHandle(h); }
            }
            Thread.Sleep(300);
            foreach (var t in p.Targets)
            {
                before += t.Ws;
                try { using (var pr = Process.GetProcessById(t.Pid)) after += pr.WorkingSet64; } catch { }
            }
            long freed = Math.Max(0, before - after);
            return new ActionResult
            {
                Ok = done > 0,
                Message = done == 0 ? "Windows didn't allow trimming " + p.Group.Display + " (it may run as administrator)." :
                          "Trimmed " + p.Group.Display + ": its RAM use dropped by about " + TimeUtil.Bytes(freed) + "." + (denied > 0 ? " " + denied + " process(es) were skipped (they run as administrator)." : "")
            };
        }

        // ------------------------------------------------------------------ startup entries
        /// <summary>Raised when a startup entry is turned on or off (or the admin window to do it opened).</summary>
        public static event Action<StartupItem, bool> StartupChanged;

        public static ActionResult SetStartup(StartupItem it, bool enable, MemMonitor mon)
        {
            var r = SetStartupCore(it, enable, mon);
            if (r.Ok) try { StartupChanged?.Invoke(it, enable); } catch { }
            return r;
        }

        private static ActionResult SetStartupCore(StartupItem it, bool enable, MemMonitor mon)
        {
            string hive, sub, val;
            StartupScanner.SplitApproved(it, out hive, out sub, out val);
            byte[] data = new byte[12];
            data[0] = (byte)(enable ? 2 : 3);
            if (!enable) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            if (hive == "HKLM")
            {
                string psPath = "HKLM:\\" + sub;
                string bytes = string.Join(",", data.Select(b => b.ToString()));
                return new ActionResult
                {
                    Ok = true,
                    AdminTitle = (enable ? "Turn on" : "Turn off") + " startup entry " + val.Replace("'", ""),
                    AdminScript = new[]
                    {
                        "$k = '" + psPath.Replace("'", "''") + "'",
                        "if (-not (Test-Path $k)) { New-Item -Path $k | Out-Null }",
                        "New-ItemProperty -Path $k -Name '" + val.Replace("'", "''") + "' -PropertyType Binary -Value ([byte[]](" + bytes + ")) -Force | Out-Null",
                        "Write-Host 'Done. Startup entry " + val.Replace("'", "''") + " is now " + (enable ? "on" : "off") + ".' -ForegroundColor Green"
                    },
                    Message = "Opened an administrator PowerShell window to " + (enable ? "turn on" : "turn off") + " '" + it.Name + "'.",
                    UndoLabel = enable ? null : "Turn It Back On",
                    Undo = enable ? (Func<ActionResult>)null : () => SetStartup(it, true, mon)
                };
            }
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var k = b.CreateSubKey(sub))
                    k.SetValue(val, data, RegistryValueKind.Binary);
                it.Enabled = enable;
                if (mon != null) { mon.MarkAction((enable ? "Turned on" : "Turned off") + " startup entry " + it.Name); mon.RefreshStartup(); }
                return new ActionResult
                {
                    Ok = true, Message = "'" + it.Name + "' will " + (enable ? "" : "no longer ") + "start when you sign in.",
                    UndoLabel = enable ? "Turn It Off Again" : "Turn It Back On",
                    Undo = () => SetStartup(it, !enable, mon)
                };
            }
            catch (Exception ex) { return new ActionResult { Ok = false, Message = "Couldn't change the startup entry: " + ex.Message }; }
        }

        // ------------------------------------------------------------------ helpers
        private static List<ActionPlan.Target> Alive(List<ActionPlan.Target> targets)
        {
            var res = new List<ActionPlan.Target>();
            foreach (var t in targets)
            {
                try { using (var pr = Process.GetProcessById(t.Pid)) if (!pr.HasExited && pr.ProcessName == t.Name) res.Add(t); } catch { }
            }
            return res;
        }

        private static bool WaitGone(List<ActionPlan.Target> targets, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (Alive(targets).Count == 0) return true;
                Thread.Sleep(250);
            }
            return Alive(targets).Count == 0;
        }

        public static void OpenLocation(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            AllScope.UserShell.ShowInFolder(path);
        }

        public static void OpenDeviceManager()
        {
            try { using (Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true })) { } } catch { }
        }
    }

    /// <summary>
    /// Runs a command in a normal, visible Windows PowerShell window that stays open. Admin commands go through the
    /// standard UAC prompt. No hidden windows, no encoded commands, no execution-policy changes.
    /// </summary>
    public static class ScriptRunner
    {
        public enum Outcome { Started, Cancelled, Failed }

        public static string ToCommand(string title, string[] lines)
        {
            return "Write-Host 'AllScope: " + (title ?? "").Replace("'", "") + "' -ForegroundColor Cyan; " + string.Join("; ", lines);
        }

        public static Outcome Run(string title, string[] lines, bool admin, out string error)
        {
            error = null;
            string cmd = AllScope.ScriptWindow.Wrap(ToCommand(title, lines));
            if (cmd.IndexOf('"') >= 0) { error = "Internal error: script contains a double quote."; return Outcome.Failed; }
            string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(ps)) ps = "powershell.exe";
            var psi = new ProcessStartInfo { FileName = ps, Arguments = "-NoProfile -Command \"" + cmd + "\"", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal };
            if (admin) psi.Verb = "runas";
            try { using (Process.Start(psi)) { } return Outcome.Started; }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Outcome.Cancelled; }
            catch (Exception ex) { error = ex.Message; return Outcome.Failed; }
        }
    }
}
