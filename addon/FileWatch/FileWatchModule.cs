using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    internal sealed class FileWatchView : Control
    {
        readonly Card _card = new Card("FILE WATCH");
        public readonly ButtonRow Bar = new ButtonRow();
        public readonly FlatButton Power = new FlatButton("Watching: off") { Glyph = "dot" };
        public readonly FlatButton Clear = new FlatButton("Clear the list") { Glyph = "x" };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly TwoColumnList List = new TwoColumnList { Dock = DockStyle.Fill };

        public FileWatchView()
        {
            BackColor = Theme.Bg;
            _card.Dock = DockStyle.Fill;
            _card.SetSubtitle("Tells you when a program reads your browser passwords, cookies, Discord/Steam logins or wallets that has no business doing so");
            Bar.Dock = DockStyle.Top;
            Bar.AddLeft(Power); Bar.AddLeft(_status);
            Bar.AddRight(Clear);
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.S(10), Theme.S(2), Theme.S(6), Theme.S(4)) };
            body.Controls.Add(List);
            _card.Controls.Add(body);
            _card.Controls.Add(Bar);
            Controls.Add(_card);
        }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    /// <summary>
    /// The File watch tab, as an optional add-on (AllScope.FileWatch.dll). It lives outside AllScope.exe because
    /// it has to know where browsers and apps keep passwords and logins, and antivirus treats any program carrying
    /// that list as a password stealer. Keeping it separate keeps AllScope.exe clean for everyone who doesn't want it.
    /// </summary>
    internal sealed class FileWatchModule : IAddonTab
    {
        readonly IAddonHost _host;
        Settings _settings { get { return _host.Settings; } }
        bool _demo { get { return _host.Demo; } }
        Form Owner { get { return _host.Owner; } }
        void BeginInvoke(Delegate d) { try { _host.Owner.BeginInvoke(d); } catch { } }
        void Shell(string url) { _host.OpenUrl(url); }
        public Control View { get { return _fwView; } }
        public void Refresh() { RefreshFileWatchView(); }
        public void Shutdown() { StopFwWatcher(); }

        public FileWatchModule(IAddonHost host) { _host = host; BuildFileWatchTab(); }

        FileWatchView _fwView;
        List<WatchTarget> _fwTargets = new List<WatchTarget>();
        readonly List<WatchAlert> _fwAlerts = new List<WatchAlert>();
        readonly Dictionary<string, int> _fwExpected = new Dictionary<string, int>();   // "App what|exe" -> reads seen (shows it works)
        readonly ConcurrentQueue<Tuple<DateTime, string, string, int>> _fwQueue = new ConcurrentQueue<Tuple<DateTime, string, string, int>>();
        IDisposable _fwWatcher;   // a SecurityLogListener (kept as IDisposable so the type only loads on Windows)
        Timer _fwTimer;
        string _fwError;
        DateTime _fwArmedAt;

        string FwAlertFile { get { return Path.Combine(AppPaths.DataDir, "filewatch.txt"); } }

        void BuildFileWatchTab()
        {
            _fwView = new FileWatchView { Dock = DockStyle.Fill, Visible = false };
            _fwView.Power.Click += (s, e) => { if (_settings.FileWatchOn) StopFileWatch(); else StartFileWatch(); };
            _fwView.Clear.Click += (s, e) => { _fwAlerts.Clear(); SaveFwAlerts(); RefreshFileWatchView(); };
            try { if (File.Exists(FwAlertFile)) foreach (var l in File.ReadAllLines(FwAlertFile)) { var a = WatchAlert.Parse(l); if (a != null) _fwAlerts.Add(a); } } catch { }
            _fwTimer = new Timer { Interval = 1000 };
            _fwTimer.Tick += (s, e) => DrainFileWatch();
            if (_demo) { DemoFileWatch(); return; }
            if (_settings.FileWatchOn)
            {
                // once the window is up (its callbacks need it)
                var once = new Timer { Interval = 1500 };
                once.Tick += (s, e) => { once.Stop(); once.Dispose(); ResumeFileWatch(); };
                once.Start();
            }
        }

        void SaveFwAlerts() { try { File.WriteAllLines(FwAlertFile, _fwAlerts.OrderByDescending(a => a.Last).Take(300).Select(a => a.Line())); } catch { } }

        // ------------------------------------------------------------------ on / off

        void StartFileWatch()
        {
            if (_demo) { DarkDialog.Info(Owner, "Demo mode", "Made-up data: nothing on your PC is changed."); return; }
            var targets = FileWatch.Targets();
            string list = string.Join("\n", targets.GroupBy(t => t.App).Select(g => "  • " + g.Key + ": " + string.Join(", ", g.Select(t => t.What).Distinct())));
            string body = "AllScope asks Windows to note every time a program reads these files:\n" + (targets.Count > 0 ? list : "  (none of the usual ones were found on this PC)") +
                          "\n\nThe programs that own them (your browser reading its own passwords, Steam its logins) are expected and stay quiet. Anything else shows up here, even if it happened while AllScope was closed." +
                          "\n\nHow: Windows' own file auditing (Security event log, almost no CPU). Turning it off undoes everything.";
            if (!DarkDialog.Confirm(Owner, "Watch your sensitive files?", body, null, "Start watching", Theme.Accent)) return;
            Task.Run(() =>
            {
                string err = null;
                string prev = FileWatch.AuditPolicy();
                if (prev == null) err = "Couldn't read Windows' audit policy (AllScope needs to run as administrator).";
                else err = FileWatch.EnablePolicy(prev);
                var armed = new List<string>(); var fails = new List<string>();
                if (err == null)
                    foreach (var t in targets) { string e; if (FileWatch.Arm(t, out e)) armed.Add((t.Folder ? "D|" : "F|") + t.Path); else fails.Add(t.App + " " + t.What + ": " + e); }
                BeginInvoke((Action)(() =>
                {
                    if (err != null) { DarkDialog.Info(Owner, "Couldn't start watching", err); return; }
                    if (_settings.FileWatchPrev == null) _settings.FileWatchPrev = prev;   // keep the very first one, to put it back exactly
                    _settings.FileWatchOn = true;
                    foreach (var a in armed) if (!_settings.FileWatchArmed.Contains(a)) _settings.FileWatchArmed.Add(a);
                    _settings.FileWatchLast = DateTime.UtcNow.Ticks;
                    _settings.Save();
                    _fwTargets = targets; _fwArmedAt = DateTime.Now;
                    _fwError = fails.Count > 0 ? fails.Count + " couldn't be watched: " + string.Join("; ", fails.Take(3)) : null;
                    StartFwWatcher();
                    RefreshFileWatchView();
                }));
            });
        }

        void StopFileWatch()
        {
            if (!DarkDialog.Confirm(Owner, "Stop watching?", "AllScope removes the audit entries it added to your files and puts Windows' audit setting back the way it was.", null, "Stop and undo", Theme.Warn)) return;
            StopFwWatcher();
            var armed = _settings.FileWatchArmed.ToList(); string prev = _settings.FileWatchPrev;
            Task.Run(() =>
            {
                foreach (var a in armed) FileWatch.Disarm(a.Substring(2), a.StartsWith("D|"));
                FileWatch.RestorePolicy(prev);
                BeginInvoke((Action)(() =>
                {
                    _settings.FileWatchOn = false; _settings.FileWatchArmed.Clear(); _settings.FileWatchPrev = null; _settings.Save();
                    RefreshFileWatchView();
                }));
            });
        }

        /// <summary>At start-up: make sure everything is still armed (browsers replace some files), catch up on reads while closed, then listen.</summary>
        void ResumeFileWatch()
        {
            Task.Run(() =>
            {
                var targets = FileWatch.Targets();
                var armed = new List<string>();
                string pol = FileWatch.AuditPolicy();
                if (pol != null && pol.IndexOf("Success", StringComparison.OrdinalIgnoreCase) < 0) FileWatch.EnablePolicy(pol);   // something switched it off
                foreach (var t in targets) { string e; if (FileWatch.Arm(t, out e)) armed.Add((t.Folder ? "D|" : "F|") + t.Path); }
                BeginInvoke((Action)(() =>
                {
                    foreach (var a in armed) if (!_settings.FileWatchArmed.Contains(a)) _settings.FileWatchArmed.Add(a);
                    _settings.Save();
                    _fwTargets = targets; _fwArmedAt = DateTime.Now;
                    StartFwWatcher();
                    RefreshFileWatchView();
                }));
            });
        }

        void StartFwWatcher()
        {
            StopFwWatcher();
            // catch up from the last event we handled (reads while AllScope was closed), then listen
            long last = _settings.FileWatchLast;
            try { _fwWatcher = SecurityLogListener.Start(last, (when, obj, proc, pid) => _fwQueue.Enqueue(Tuple.Create(when, obj, proc, pid)), err => _fwError = err); }
            catch (Exception ex) { _fwError = "Couldn't listen to the Security log: " + ex.Message; }
            _fwTimer.Start();
        }

        void StopFwWatcher()
        {
            try { if (_fwWatcher != null) _fwWatcher.Dispose(); } catch { }
            _fwWatcher = null;
            _fwTimer?.Stop();
        }

        void DrainFileWatch()
        {
            bool changed = false, fresh = false;
            Tuple<DateTime, string, string, int> it;
            int n = 0;
            while (n++ < 2000 && _fwQueue.TryDequeue(out it))
            {
                var t = FileWatch.Match(_fwTargets, it.Item2);
                if (t == null) continue;
                if (it.Item1.ToUniversalTime().Ticks > _settings.FileWatchLast) _settings.FileWatchLast = it.Item1.ToUniversalTime().Ticks;
                string exe = FileWatch.Exe(it.Item3) + ".exe";
                if (!FileWatch.Unexpected(t, it.Item3, _settings.FileWatchTrusted))
                {
                    string k = t.App + " " + t.What + "|" + exe;
                    int c; _fwExpected.TryGetValue(k, out c); _fwExpected[k] = c + 1;
                    continue;
                }
                var a = _fwAlerts.FirstOrDefault(x => x.TargetKey == t.Key && string.Equals(x.Exe, it.Item3, StringComparison.OrdinalIgnoreCase) && (it.Item1 - x.Last).TotalMinutes < 30);
                if (a != null) { a.Count++; if (it.Item1 > a.Last) a.Last = it.Item1; a.Pid = it.Item4; }
                else { _fwAlerts.Add(new WatchAlert { When = it.Item1, Last = it.Item1, Exe = it.Item3, Pid = it.Item4, TargetKey = t.Key, App = t.App, What = t.What, File = it.Item2 }); fresh = true; }
                changed = true;
            }
            if (changed) { SaveFwAlerts(); _settings.Save(); }
            if (fresh)
                try { var last = _fwAlerts.OrderByDescending(x => x.When).First(); _host.Notify("Unexpected read: " + last.App + " " + last.What, FileWatch.Exe(last.Exe) + ".exe read it. Open AllScope > File watch."); } catch { }
            // browsers sometimes replace a watched file with a fresh copy: re-arm every 10 minutes
            if ((DateTime.Now - _fwArmedAt).TotalMinutes >= 10 && _settings.FileWatchOn)
            {
                _fwArmedAt = DateTime.Now;
                var targets = _fwTargets.ToList();
                Task.Run(() => { foreach (var t in targets) { string e; FileWatch.Arm(t, out e); } });
            }
            if (changed || n > 1 || _fwView.Visible) RefreshFileWatchView();
        }

        // ------------------------------------------------------------------ view

        void RefreshFileWatchView()
        {
            if (_fwView == null) return;
            var v = _fwView;
            bool on = _settings.FileWatchOn || _demo;
            v.Power.Text = "Watching: " + (on ? "on" : "off"); v.Power.On = on; v.Power.OnColor = Theme.Good; v.Power.Invalidate();
            var items = new List<ChangeItem>();
            var alerts = _fwAlerts.OrderByDescending(a => a.Last).ToList();
            items.Add(ChangeItem.Header("UNEXPECTED READS" + (alerts.Count > 0 ? "  ·  " + alerts.Count : ""), on
                ? (alerts.Count == 0 ? "Nothing yet. Each line here is a program that read one of your sensitive files without being the app that owns it." : "Programs that read a sensitive file they don't own. Not always bad (a backup tool, a password importer), but worth a look.")
                : "Turn watching on to see which programs read your sensitive files.", 0));
            foreach (var a in alerts.Take(100))
            {
                var al = a;
                string name = FileWatch.Exe(a.Exe) + ".exe";
                bool running = false;
                if (!_demo && a.Pid > 0) try { using (var p = Process.GetProcessById(a.Pid)) running = !p.HasExited && string.Equals(p.ProcessName + ".exe", name, StringComparison.OrdinalIgnoreCase); } catch { }
                items.Add(new ChangeItem
                {
                    Dot = Theme.Bad, Accent = Theme.Bad, Column = 0,
                    Title = name + " read " + a.App + "'s " + a.What,
                    Line2 = a.Exe, Line3 = a.File,
                    Right = a.Last.ToString(a.Last.Date == DateTime.Today ? "HH:mm" : "MMM d HH:mm"), Right2 = a.Count > 1 ? a.Count + " times" : running ? "still running" : null, RightColor = Theme.Bad,
                    Button = "Trust it…", Click = () => TrustFwProgram(al),
                    Button2 = "Open folder", Click2 = () => { try { Process.Start("explorer.exe", "/select,\"" + al.Exe + "\""); } catch { } },
                    Button3 = running ? "End task" : "Look it up", Click3 = () =>
                    {
                        if (running) { if (DarkDialog.Confirm(Owner, "End " + name + "?", "Force-closes it (process " + al.Pid + ").", null, "End task", Theme.Bad)) try { using (var p = Process.GetProcessById(al.Pid)) p.Kill(); } catch (Exception ex) { DarkDialog.Info(Owner, "Couldn't end it", ex.Message); } RefreshFileWatchView(); }
                        else Shell("https://www.google.com/search?q=" + Uri.EscapeDataString("\"" + name + "\" " + (al.Exe ?? "")));
                    },
                });
            }
            if (on)
            {
                items.Add(ChangeItem.Note("If you don't recognise a program here: end it, block its internet (Live Network Map), scan with Windows Security, and change the passwords for that browser/app from another device. Logged-in sessions (cookies, Discord token) need a log-out-everywhere.", 0));
                // right column: what's watched, and proof it works
                var tg = _demo ? FileWatch.DemoTargets() : _fwTargets;
                items.Add(ChangeItem.Header("WATCHED  ·  " + tg.Count + " FILES", "Only the app that owns each one is expected to read it.", 1));
                foreach (var g in tg.GroupBy(t => t.App))
                    items.Add(new ChangeItem { Dot = Theme.Good, Column = 1, Title = g.Key, Line2 = string.Join(", ", g.Select(t => t.What).Distinct()), Line3 = "expected: " + string.Join(", ", g.First().Expected.Take(3).Select(x => x + ".exe")) });
                if (_fwExpected.Count > 0)
                {
                    items.Add(ChangeItem.Header("EXPECTED READS (THIS SESSION)", "Shows the watch is working.", 1));
                    foreach (var kv in _fwExpected.OrderByDescending(x => x.Value).Take(8))
                    {
                        var p = kv.Key.Split('|');
                        items.Add(new ChangeItem { Dot = Theme.TextFaint, Column = 1, Title = p[1] + " → " + p[0], Right = kv.Value + "×", Faded = true });
                    }
                }
                var trusted = _settings.FileWatchTrusted.ToList();
                if (trusted.Count > 0)
                {
                    items.Add(ChangeItem.Header("YOU TRUSTED", null, 1));
                    foreach (var t in trusted)
                    {
                        var tt = t; var p = t.Split('|');
                        items.Add(new ChangeItem { Column = 1, Title = p[1] + ".exe", Line2 = p[0] == "*" ? "for every watched file" : p[0].EndsWith(":*") ? "for all of " + p[0].Replace(":*", "") + "'s files" : "for " + p[0], Button = "Remove", Click = () => { _settings.FileWatchTrusted.Remove(tt); _settings.Save(); RefreshFileWatchView(); } });
                    }
                }
            }
            items.Add(ChangeItem.Note("How it works: Windows' own file auditing notes each read of these files in the Security event log (event 4663), with the program that did it. AllScope reads that log, so it needs no driver and costs almost no CPU, and it catches reads that happened while AllScope was closed. Turning it off removes the audit entries and restores Windows' audit setting.", on ? 1 : 0));
            v.List.SetItems(items);
            v.Clear.Visible = alerts.Count > 0; v.Bar.Relayout();
            v.SetStatus(_fwError ?? (on ? (alerts.Count == 0 ? "No unexpected reads" : alerts.Count + " unexpected " + (alerts.Count == 1 ? "read" : "reads")) : "Off"), _fwError != null ? Theme.Warn : alerts.Count > 0 ? Theme.Bad : on ? Theme.Good : Theme.TextDim);
            _host.SetTag(alerts.Count > 0 ? alerts.Count.ToString() : on ? null : "off", alerts.Count > 0 ? Theme.Bad : Theme.TextFaint);
        }

        void TrustFwProgram(WatchAlert a)
        {
            string exe = FileWatch.Exe(a.Exe);
            if (exe.Length == 0) return;
            string family = a.TargetKey.Split(':')[0];
            var m = DarkMenus.New();
            m.Items.Add(DarkMenus.Item("Trust " + exe + ".exe for " + a.App + "'s " + a.What, () => AddTrust(a.TargetKey + "|" + exe)));
            m.Items.Add(DarkMenus.Item("Trust it for all of " + a.App + "'s files", () => AddTrust(family + ":*|" + exe)));
            m.Items.Add(DarkMenus.Item("Trust it for every watched file (a backup or security tool)", () => AddTrust("*|" + exe)));
            m.Show(Cursor.Position);
        }

        void AddTrust(string rule)
        {
            _settings.FileWatchTrusted.Add(rule);
            var p = rule.Split('|');
            _fwAlerts.RemoveAll(a => string.Equals(FileWatch.Exe(a.Exe), p[1], StringComparison.OrdinalIgnoreCase) && (p[0] == "*" || p[0] == a.TargetKey || (p[0].EndsWith(":*") && a.TargetKey.StartsWith(p[0].Substring(0, p[0].Length - 1)))));
            _settings.Save(); SaveFwAlerts(); RefreshFileWatchView();
        }

        void DemoFileWatch()
        {
            var now = DateTime.Now;
            _fwAlerts.Clear();
            _fwAlerts.Add(new WatchAlert { When = now.AddMinutes(-42), Last = now.AddMinutes(-41), Count = 3, Exe = @"C:\Users\Alex\AppData\Local\Temp\fr33-sk1ns\launcher.exe", TargetKey = "chrome:Default:pw", App = "Chrome", What = "saved passwords", File = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Login Data" });
            _fwAlerts.Add(new WatchAlert { When = now.AddMinutes(-41), Last = now.AddMinutes(-41), Exe = @"C:\Users\Alex\AppData\Local\Temp\fr33-sk1ns\launcher.exe", TargetKey = "discord:token", App = "Discord", What = "login token", File = @"C:\Users\Alex\AppData\Roaming\discord\Local Storage\leveldb\000123.ldb" });
            _fwAlerts.Add(new WatchAlert { When = now.AddDays(-2), Last = now.AddDays(-2), Exe = @"C:\Program Files\Bitwarden\Bitwarden.exe", TargetKey = "chrome:Default:pw", App = "Chrome", What = "saved passwords", File = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Login Data" });
            _fwExpected["Chrome saved passwords|chrome.exe"] = 4; _fwExpected["Discord login token|Discord.exe"] = 37; _fwExpected["Steam remembered logins|steam.exe"] = 2;
            _settings.FileWatchTrusted.Add("*|backblaze");
        }
    }
}
