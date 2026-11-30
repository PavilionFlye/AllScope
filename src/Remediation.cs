using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Blocking, unblocking and ending tasks.</summary>
    internal sealed partial class MainForm
    {
        readonly BlockManager _blocks = new BlockManager();
        readonly Dictionary<string, int> _attemptsByApp = new Dictionary<string, int>();
        readonly Dictionary<string, DateTime> _attemptFeedSeen = new Dictionary<string, DateTime>();
        long _blockedTotal;

        /// <summary>Every app + hostname a block has stopped this session, for the Stopped attempts list.</summary>
        sealed class AttemptRow { public string App, Host, Rule; public Category Cat; public int Count; public DateTime First, Last; }
        readonly Dictionary<string, AttemptRow> _attemptLog = new Dictionary<string, AttemptRow>(StringComparer.OrdinalIgnoreCase);
        bool _busy;
        double _lastExtend;

        sealed class GroupFacts
        {
            public string GroupKey, Label;
            public Category Cat;
            public readonly List<string> Hosts = new List<string>();
            public readonly List<string> NamedIps = new List<string>();
            public readonly List<string> UnnamedIps = new List<string>();
            public readonly List<AppGroup> Apps = new List<AppGroup>();
            public IEnumerable<string> AllIps { get { return NamedIps.Concat(UnnamedIps).Distinct(); } }
        }

        GroupFacts Collect(string groupKey, AppGroup onlyApp)
        {
            var f = new GroupFacts { GroupKey = groupKey, Label = "this server" };
            foreach (var app in _monitor.Processes.Apps())
            {
                if (onlyApp != null && app != onlyApp) continue;
                foreach (var ep in app.Endpoints())
                {
                    var c = ep.Class;
                    if (c == null || c.GroupKey != groupKey || ep.Ip.IsLocal) continue;
                    f.Label = c.Company;
                    f.Cat = c.Cat;
                    var h = ep.Host;
                    if (h != null)
                    {
                        if (!f.Hosts.Contains(h.Name)) f.Hosts.Add(h.Name);
                        if (!f.NamedIps.Contains(ep.Ip.Text)) f.NamedIps.Add(ep.Ip.Text);
                    }
                    else if (!f.UnnamedIps.Contains(ep.Ip.Text)) f.UnnamedIps.Add(ep.Ip.Text);
                    if (!f.Apps.Contains(app)) f.Apps.Add(app);
                }
            }
            return f;
        }

        AppGroup AppByKey(string key) { return _monitor.Processes.Apps().FirstOrDefault(a => a.Key == key); }

        static string ListText(IEnumerable<string> items, int max)
        {
            var l = items.ToList();
            return string.Join(", ", l.Take(max)) + (l.Count > max ? " and " + (l.Count - max) + " more" : "");
        }

        /// <summary>
        /// Some groups are a whole platform under one name: Google's servers all reverse-resolve to 1e100.net, so in apps
        /// whose lookups AllScope can't see (Firefox with secure DNS), "Google Cloud" means every Google service.
        /// </summary>
        static string BigProviderWarning(GroupFacts f)
        {
            string l = (f.Label ?? "").ToLowerInvariant();
            if (l.Contains("google") || f.Hosts.Any(h => h.EndsWith("1e100.net", StringComparison.OrdinalIgnoreCase)))
                return "This is Google's own network (its servers are all named …1e100.net). Blocking it can also block Google Search, YouTube, Gmail, Maps and sign-in with Google, in every app.";
            if (l.Contains("amazon") || l.Contains("aws") || l.Contains("cloudflare") || l.Contains("akamai") || l.Contains("azure") || l.Contains("microsoft"))
                return "This is a big cloud or content network that many unrelated websites and apps run on. Blocking it can break a lot more than one service.";
            return null;
        }

        string FirewallWarning()
        {
            if (_demo) return null;
            var on = Firewall.IsOn();
            return on == false ? "Windows Firewall is switched off on this PC (often because another security product manages the firewall), so this block may not take effect." : null;
        }

        static string NeededWarning(Category c)
        {
            switch (c)
            {
                case Category.Services: return "This looks like something the game needs (logins, matchmaking, store, chat). Blocking it may stop it from working online.";
                case Category.Gameplay: return "This is probably the actual game server. Blocking it will most likely disconnect you from multiplayer.";
                case Category.AntiCheat: return "Games with anti-cheat usually refuse to run if it can't reach its servers.";
                case Category.Cloud: return "Cloud servers are shared by lots of companies. Blocking these may break things besides the thing you're after.";
                default: return null;
            }
        }

        // ------------------------------------------------------------------ menus

        void ShowAppMenu(AppView av, Point screenPos)
        {
            if (av == null) return;
            var app = av.App;
            _appMenu.Items.Clear();
            bool system = app.Kind == AppKind.System || Safety.IsProtectedPath(app.ExePath);

            var end = Item("End task", (s, e) => EndTask(app));
            end.Enabled = !system;
            _appMenu.Items.Add(end);

            var whole = _blocks.ForApp(app.Key);
            var net = Item(whole != null ? "Allow internet access again" : "Block internet access", (s, e) =>
            {
                if (whole != null) Unblock(whole); else BlockApp(app);
            });
            net.Enabled = !system;
            _appMenu.Items.Add(net);

            int trackers = UnblockedTrackerGroups(av).Count;
            if (trackers > 0) _appMenu.Items.Add(Item("Block its " + trackers + (trackers == 1 ? " tracker" : " trackers") + " (ads, marketing, analytics)", (s, e) => BlockTrackers(av)));
            if (system) _appMenu.Items.Add(new ToolStripMenuItem("Windows components can't be blocked or ended") { Enabled = false });

            _appMenu.Items.Add(new ToolStripSeparator());
            bool builtIn = app.Kind == AppKind.Game || app.Kind == AppKind.Launcher || app.Kind == AppKind.AntiCheat;
            var mark = Item(builtIn ? "Detected as a game automatically" : "Count this as a game", (s, e) =>
            {
                if (_settings.MarkedGames.Contains(app.Key)) _settings.MarkedGames.Remove(app.Key); else _settings.MarkedGames.Add(app.Key);
                _settings.Save();
                RefreshViews();
            }, builtIn || _settings.MarkedGames.Contains(app.Key));
            mark.Enabled = !builtIn;
            _appMenu.Items.Add(mark);
            _appMenu.Items.Add(Item("Copy summary for " + app.Name, (s, e) => CopySummary(app.Key)));
            var open = Item("Show the program file", (s, e) => SafeStart("explorer.exe", "/select,\"" + app.ExePath + "\""));
            open.Enabled = !string.IsNullOrEmpty(app.ExePath) && File.Exists(app.ExePath);
            _appMenu.Items.Add(open);
            _appMenu.Show(screenPos);
        }

        /// <summary>Menu for a destination (a company/server group). <paramref name="app"/> may be null when no single app is in context.</summary>
        void ShowDestMenu(string groupKey, string label, string host, AppGroup app, Point screenPos)
        {
            if (string.IsNullOrEmpty(groupKey) || groupKey == "__more") return;
            _appMenu.Items.Clear();
            var existing = _blocks.ForGroup(groupKey, app != null ? app.Key : null) ?? _blocks.ForHost(host);
            if (existing != null)
            {
                _appMenu.Items.Add(Item("Unblock " + existing.Label + (existing.Scope == BlockScope.AppOnly ? " (for " + existing.AppName + ")" : ""), (s, e) => Unblock(existing)));
            }
            else
            {
                var f = Collect(groupKey, null);
                var everywhere = Item("Block " + label + " for every app", (s, e) => BlockEverywhere(groupKey));
                if (f.Hosts.Any(Safety.IsMicrosoftHost)) { everywhere.Enabled = false; everywhere.Text += " (not for Microsoft servers)"; }
                _appMenu.Items.Add(everywhere);
                if (app != null)
                    _appMenu.Items.Add(Item("Block " + label + " for " + app.Name + " only", (s, e) => BlockForApp(groupKey, app)));
            }
            _appMenu.Items.Add(new ToolStripSeparator());
            if (!string.IsNullOrEmpty(host))
            {
                _appMenu.Items.Add(Item("Copy server name", (s, e) => { try { Clipboard.SetText(host); } catch { } }));
                _appMenu.Items.Add(Item("Look it up on the web", (s, e) => SafeStart("https://duckduckgo.com/?q=" + Uri.EscapeDataString("\"" + Classifier.BaseDomain(host) + "\" what is"), null)));
            }
            _appMenu.Show(screenPos);
        }

        List<string> UnblockedTrackerGroups(AppView av)
        {
            return av.Dests.Values
                .Where(d => d.Class.Info.IsTracker && !d.Class.IsGuess && !d.Blocked)
                .Select(d => d.Class.GroupKey).Distinct().ToList();
        }

        // ------------------------------------------------------------------ actions

        void RunJob(string doneMessage, Func<string> job)
        {
            if (_busy) { DarkDialog.Info(this, "One moment", "AllScope is still applying the last change."); return; }
            _busy = true;
            Task.Run(() =>
            {
                string err;
                try { err = job(); }
                catch (Exception ex) { err = ex.Message; Log.Write("Block job: " + ex); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _busy = false;
                        if (err == null) { if (doneMessage != null) _feed.Add(new FeedItem { IsInfo = true, Text = doneMessage }); }
                        else DarkDialog.Info(this, "That didn't work", err);
                        RefreshViews();
                        // a new or removed rule changes what's worth suggesting: rebuild now, not at the next tab switch
                        BuildSuggestions();
                        if (_suggestView.Visible) RefreshSuggestionsView();
                    }));
                }
                catch { _busy = false; }
            });
        }

        /// <summary>Closes open TCP connections from these apps to these addresses (or all of the apps' connections when ips is null).</summary>
        int CloseConnections(IEnumerable<string> ips, IEnumerable<AppGroup> apps)
        {
            if (_blocks.Simulate) return 0;
            var pids = new HashSet<int>();
            foreach (var a in apps) foreach (var kv in _monitor.Processes.FindProcesses(a)) pids.Add(kv.Key);
            if (pids.Count == 0) return 0;
            HashSet<NetAddr> remotes = null;
            if (ips != null)
            {
                remotes = new HashSet<NetAddr>();
                foreach (var s in ips) { IPAddress ip; if (IPAddress.TryParse(s, out ip)) { var a = NetAddr.FromIP(ip); if (!a.V6) remotes.Add(a); } }
                if (remotes.Count == 0) return 0;
            }
            return TcpReset.Close(remotes, pids);
        }

        void BlockEverywhere(string groupKey)
        {
            var f = Collect(groupKey, null);
            if (f.Hosts.Count == 0 && f.UnnamedIps.Count == 0) { DarkDialog.Info(this, "Nothing to block yet", "AllScope hasn't seen any connections to this yet."); return; }
            var rule = new BlockRule
            {
                Scope = BlockScope.Everywhere, Label = f.Label, Cat = f.Cat, GroupKey = groupKey,
                Hosts = f.Hosts.ToList(), Ips = f.UnnamedIps.ToList(), AutoExtend = true   // big providers use thousands of addresses: keep up
            };
            string guard = BlockManager.Validate(rule);
            if (guard != null) { DarkDialog.Info(this, "Can't block that", guard); return; }

            var body = "Every app on this PC will be stopped from reaching " + f.Label + ".\n";
            if (rule.Hosts.Count > 0) body += "\n•  Added to the Windows hosts file: " + ListText(rule.Hosts, 4);
            if (rule.Ips.Count > 0) body += "\n•  Windows Firewall rule for: " + ListText(rule.Ips, 4);
            if (rule.AutoExtend) body += "\n•  New servers from " + f.Label + " get added automatically while AllScope runs.";
            body += "\n\nOpen connections are closed so it takes effect right away. Undo it any time on the Blocks & changes tab.";
            if (rule.Ips.Count > 0) body += "\n\nApps that look names up privately (Firefox and Chrome with secure DNS) are blocked by address. A brand-new address can get a moment through before it's added, and an already-open HTTP/3 session can carry on until it goes quiet or the app restarts.";
            string warn = BigProviderWarning(f) ?? NeededWarning(f.Cat) ?? (rule.Ips.Count > 0 ? FirewallWarning() : null);
            if (!DarkDialog.Confirm(this, "Block " + f.Label + "?", body, warn, "Block", Theme.Bad)) return;
            var ips = f.AllIps.ToList();
            var apps = f.Apps.ToList();
            RunJob("Blocked " + f.Label + " for every app.", () =>
            {
                string err = _blocks.Add(rule);
                if (err == null) CloseConnections(ips, apps);
                return err;
            });
        }

        void BlockForApp(string groupKey, AppGroup app)
        {
            var f = Collect(groupKey, app);
            _monitor.Processes.FindProcesses(app);   // picks up every exe the app is running right now
            var programs = app.ExePaths().Where(p => !Safety.IsProtectedPath(p)).ToList();
            var rule = new BlockRule
            {
                Scope = BlockScope.AppOnly, Label = f.Label, Cat = f.Cat, AppKey = app.Key, AppName = app.Name, GroupKey = groupKey,
                Ips = f.AllIps.ToList(), Programs = programs, AutoExtend = true
            };
            string guard = BlockManager.Validate(rule);
            if (guard != null) { DarkDialog.Info(this, "Can't block that", guard); return; }
            var body = app.Name + " won't be able to reach " + f.Label + ". Other apps aren't affected.\n\n" +
                       "•  Windows Firewall rule for the " + rule.Ips.Count + (rule.Ips.Count == 1 ? " address" : " addresses") + " it has used: " + ListText(rule.Ips, 3) + "\n" +
                       "•  Applies to: " + ListText(programs.Select(Path.GetFileName), 3) +
                       (rule.AutoExtend ? "\n•  New addresses get added automatically while AllScope runs." : "") +
                       "\n\nUndo it any time on the Blocks & changes tab.";
            string warn = NeededWarning(f.Cat) ?? FirewallWarning();
            if (!DarkDialog.Confirm(this, "Block " + f.Label + " for " + app.Name + "?", body, warn, "Block", Theme.Bad)) return;
            var ips = rule.Ips.ToList();
            RunJob("Blocked " + f.Label + " for " + app.Name + ".", () =>
            {
                string err = _blocks.Add(rule);
                if (err == null) CloseConnections(ips, new[] { app });
                return err;
            });
        }

        void BlockApp(AppGroup app)
        {
            if (app.Kind == AppKind.System || Safety.IsProtectedPath(app.ExePath))
            {
                DarkDialog.Info(this, "Can't block that", "AllScope won't block Windows system programs. That could break your internet or Windows itself.");
                return;
            }
            _monitor.Processes.FindProcesses(app);   // records every exe the app is running right now
            var programs = app.ExePaths().Where(p => !Safety.IsProtectedPath(p)).ToList();
            var rule = new BlockRule { Scope = BlockScope.WholeApp, Label = app.Name, AppKey = app.Key, AppName = app.Name, Programs = programs, Cat = Category.Unknown };
            string guard = BlockManager.Validate(rule);
            if (guard != null) { DarkDialog.Info(this, "Can't block that", guard); return; }
            var body = "Windows Firewall will block every outgoing connection from " + app.Name + ".\n\n" +
                       "•  Programs: " + ListText(programs.Select(Path.GetFileName), 4) + "\n" +
                       "•  Its open connections are closed now.\n\n" +
                       "Undo it any time with \"Allow internet access again\".";
            bool gameLike = ViewModel.IsGameLike(app, _settings);
            string warn = (gameLike ? "If this is a game, it won't be able to log in or play online while it's blocked." : null) ?? FirewallWarning();
            if (!DarkDialog.Confirm(this, "Block " + app.Name + " from the internet?", body, warn, "Block", Theme.Bad)) return;
            RunJob(app.Name + " is now blocked from the internet.", () =>
            {
                string err = _blocks.Add(rule);
                if (err == null) CloseConnections(null, new[] { app });
                return err;
            });
        }

        void BlockTrackers(AppView av) { BlockGroups(av, UnblockedTrackerGroups(av), "trackers"); }

        /// <summary>Blocks several companies at once (for every app via the hosts file; Microsoft ones only for this app).</summary>
        void BlockGroups(AppView av, List<string> groups, string what)
        {
            if (groups.Count == 0) { DarkDialog.Info(this, "Already blocked", "Everything here is already blocked."); return; }
            var rules = new List<BlockRule>();
            var names = new List<string>();
            var ips = new List<string>();
            foreach (var g in groups)
            {
                var f = Collect(g, null);
                BlockRule r;
                if (f.Hosts.Any(Safety.IsMicrosoftHost))
                {
                    var mine = Collect(g, av.App);
                    _monitor.Processes.FindProcesses(av.App);
                    r = new BlockRule { Scope = BlockScope.AppOnly, Label = f.Label, Cat = f.Cat, AppKey = av.App.Key, AppName = av.App.Name, GroupKey = g, Ips = mine.AllIps.ToList(), Programs = av.App.ExePaths().Where(p => !Safety.IsProtectedPath(p)).ToList(), AutoExtend = true };
                }
                else r = new BlockRule { Scope = BlockScope.Everywhere, Label = f.Label, Cat = f.Cat, GroupKey = g, Hosts = f.Hosts.ToList(), Ips = f.UnnamedIps.ToList(), AutoExtend = true };
                if (BlockManager.Validate(r) != null) continue;
                rules.Add(r);
                names.Add(f.Label + " (" + Categories.Get(f.Cat).Short.ToLowerInvariant() + ")" + (r.Scope == BlockScope.AppOnly ? ", for " + av.App.Name + " only" : ""));
                ips.AddRange(f.AllIps);
            }
            if (rules.Count == 0) { DarkDialog.Info(this, "Nothing to block", "AllScope couldn't build a safe block for these."); return; }
            var body = "These " + rules.Count + " companies will be blocked for every app on this PC:\n\n" + string.Join("\n", names.Select(n => "•  " + n)) +
                       "\n\nTheir hostnames go into the Windows hosts file, and new ones are added automatically while AllScope runs. Undo any of them on the Blocks & changes tab.";
            string warn = what == "telemetry"
                ? "Blocking telemetry is usually safe, but some launchers and online modes expect it. If something stops working, unblock it."
                : "Most games keep working; the ads and tracking calls just fail. A few free games stop giving rewards for watching ads, or won't start until ads can load. If that happens, unblock the ad networks.";
            if (!DarkDialog.Confirm(this, "Block " + av.App.Name + "'s " + what + "?", body, warn, "Block " + rules.Count, Theme.Bad)) return;
            var apps = new[] { av.App };
            RunJob("Blocked " + rules.Count + " " + (rules.Count == 1 && what == "trackers" ? "tracker" : what) + " used by " + av.App.Name + ".", () =>
            {
                var errors = new List<string>();
                foreach (var r in rules) { string e = _blocks.Add(r); if (e != null) errors.Add(r.Label + ": " + e); }
                CloseConnections(ips, apps);
                return errors.Count == 0 ? null : string.Join("\n", errors);
            });
        }

        void Unblock(BlockRule rule)
        {
            RunJob("Unblocked " + rule.Label + (rule.Scope == BlockScope.WholeApp ? " (internet access restored)." : "."), () => _blocks.Remove(rule));
        }

        void EndTask(AppGroup app)
        {
            if (app.Kind == AppKind.System || Safety.IsProtectedPath(app.ExePath))
            {
                DarkDialog.Info(this, "Can't end that", "AllScope won't end Windows system processes.");
                return;
            }
            var procs = _monitor.Processes.FindProcesses(app);
            if (procs.Count == 0) { DarkDialog.Info(this, app.Name + " isn't running", "AllScope couldn't find any running processes for it."); return; }
            var names = procs.Select(p => Path.GetFileName(p.Value)).GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                             .Select(gr => gr.Count() > 1 ? gr.Key + " ×" + gr.Count() : gr.Key).ToList();
            string body = "Force-closes " + procs.Count + (procs.Count == 1 ? " process" : " processes") + ": " + ListText(names, 5) + ".\n\nAnything unsaved in it will be lost. Its launcher may start it again; block its internet access instead if you want it to stay quiet.";
            string warn = app.Kind == AppKind.AntiCheat ? "Ending anti-cheat while a game is running usually closes the game too." : null;
            if (!DarkDialog.Confirm(this, "End " + app.Name + "?", body, warn, "End task", Theme.Bad)) return;
            var failed = new List<string>();
            int killed = _monitor.Processes.Kill(procs, failed);
            if (killed > 0)
            {
                // drop it off the map now: forget the selection and re-read what's running instead of waiting a minute
                ViewModel.Ended[app.Key] = DateTime.UtcNow;
                if (_appList.SelectedKey == app.Key && _appList.SelectedIndex > 0) _appList.SelectedIndex = 0;
                _lastRunningScan = DateTime.MinValue;
                var t = new Timer { Interval = 700 };
                t.Tick += (s2, e2) => { t.Stop(); t.Dispose(); _lastRunningScan = DateTime.MinValue; RefreshViews(); };
                t.Start();
            }
            _feed.Add(new FeedItem { IsInfo = true, Text = "Ended " + app.Name + " (" + killed + (killed == 1 ? " process)." : " processes).") });
            if (failed.Count > 0) DarkDialog.Info(this, "Some processes couldn't be ended", ListText(failed, 6) + "\n\nProtected processes (like some anti-cheat) can't be closed from another program.");
        }

        void ShowBlocks()
        {
            ShowTab(TabStrip.Blocks);
        }

        // ------------------------------------------------------------------ keeping blocks current

        /// <summary>A blocked tracker that rotates to new servers gets those added too (only for data-collecting categories).</summary>
        void ExtendBlocks(double now)
        {
            if (_busy || now - _lastExtend < 3) return;
            _lastExtend = now;
            foreach (var rule in _blocks.Rules())
            {
                if (!rule.AutoExtend || rule.Scope == BlockScope.WholeApp) continue;
                AppGroup app = rule.Scope == BlockScope.AppOnly ? AppByKey(rule.AppKey) : null;
                if (rule.Scope == BlockScope.AppOnly && app == null) continue;
                var f = Collect(rule.GroupKey, app);
                var newHosts = rule.Scope == BlockScope.Everywhere
                    ? f.Hosts.Where(h => !rule.Hosts.Contains(h, StringComparer.OrdinalIgnoreCase) && !Safety.IsMicrosoftHost(h) && HostsFile.IsValidHost(h)).ToList()
                    : new List<string>();
                var candidates = rule.Scope == BlockScope.Everywhere ? f.UnnamedIps : f.AllIps.ToList();
                var newIps = candidates.Where(ip => !rule.Ips.Contains(ip)).ToList();
                if (newHosts.Count == 0 && newIps.Count == 0) continue;
                var r = rule;
                var apps = f.Apps.ToList();
                var reset = newIps.Concat(f.NamedIps).ToList();
                RunJob(null, () =>
                {
                    string err = _blocks.Extend(r, newHosts, newIps);
                    if (err == null) CloseConnections(reset, apps);
                    else { r.AutoExtend = false; Log.Write("Auto-extend for " + r.Label + " turned off: " + err); }
                    return null;   // background upkeep: never pop up a dialog
                });
                return;   // one at a time
            }
        }

        AppGroup AppForAttempt(int pid, string host)
        {
            AppGroup app = pid > 4 ? _monitor.Processes.GetApp(pid) : null;
            bool viaService = app == null || (app.ExePath ?? "").EndsWith("svchost.exe", StringComparison.OrdinalIgnoreCase);
            if (!viaService) return app;
            foreach (var a in _monitor.Processes.Apps())
                foreach (var ep in a.Endpoints())
                {
                    var h = ep.Host;
                    if (h != null && string.Equals(h.Name, host, StringComparison.OrdinalIgnoreCase)) return a;
                }
            return app;
        }

        /// <summary>Lookups answered 0.0.0.0 by a AllScope hosts block: count them and show them.</summary>
        void DrainBlockedAttempts(bool showing)
        {
            KeyValuePair<int, string> sk;
            int guard = 0;
            while (guard++ < 500 && _monitor.Sinkholed.TryDequeue(out sk))
            {
                var rule = _blocks.ForHost(sk.Value);
                if (rule == null) continue;
                rule.Attempts++;
                _blockedTotal++;
                var app = AppForAttempt(sk.Key, sk.Value);
                if (app != null)
                {
                    int n;
                    _attemptsByApp.TryGetValue(app.Key, out n);
                    _attemptsByApp[app.Key] = n + 1;
                }
                string fk = (app != null ? app.Key : "?") + "|" + sk.Value;
                AttemptRow ar;
                if (!_attemptLog.TryGetValue(fk, out ar)) _attemptLog[fk] = ar = new AttemptRow { App = app != null ? app.Name : "An app (via Windows' DNS service)", Host = sk.Value, Rule = rule.Label, Cat = rule.Cat, First = DateTime.Now };
                ar.Count++; ar.Last = DateTime.Now;
                DateTime last;
                if (!_attemptFeedSeen.TryGetValue(fk, out last) || (DateTime.Now - last).TotalSeconds > 60)
                {
                    _attemptFeedSeen[fk] = DateTime.Now;
                    _feed.Add(new FeedItem { IsBlocked = true, App = app != null ? app.Name : "An app", Dest = sk.Value, Company = rule.Label, Cat = rule.Cat });
                }
                if (showing && app != null && rule.GroupKey != null) _radar.PulseBlocked(app.Key, rule.GroupKey);
            }
        }

        /// <summary>Marks blocked apps/servers in the snapshot so every view can show it.</summary>
        void ApplyBlockState(Snapshot snap)
        {
            var ext = _demo ? new HashSet<string>() : HostsFile.External();
            foreach (var av in snap.Apps)
            {
                av.InternetBlocked = _blocks.ForApp(av.App.Key) != null;
                int n;
                _attemptsByApp.TryGetValue(av.App.Key, out n);
                av.BlockedAttempts = n;
                var blockedTrackers = new HashSet<string>();
                foreach (var dv in av.Dests.Values)
                {
                    // a rule of ours, or the host blocked in the hosts file by another tool or by hand
                    dv.Blocked = av.InternetBlocked || _blocks.IsDestBlocked(av.App.Key, dv.Class.GroupKey, dv.Display)
                                 || (ext.Count > 0 && (ext.Contains(dv.Display) || dv.Endpoints.Count > 0 && dv.Endpoints.All(ep => ep.Host != null && ep.Host.Name != null && ext.Contains(ep.Host.Name))));
                    if (dv.Blocked && dv.Class.Info.IsTracker) blockedTrackers.Add(dv.Class.GroupKey);
                }
                av.BlockedTrackers = blockedTrackers.Count;
            }
        }
    }
}
