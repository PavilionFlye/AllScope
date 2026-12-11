using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DS = DropScope.Core;
using MSC = MemScope.Core;

namespace AllScope
{
    // Basic mode for every tab: each one opens on a plain page (one verdict, a few rows in everyday words, the obvious
    // buttons). "Show full details" swaps in the tab's Advanced view; a strip at the top switches back.
    internal sealed partial class MainForm
    {
        SimpleView _simple;
        Panel _detailStrip;
        Label _detailStripText;
        readonly HashSet<int> _detailTabs = new HashSet<int>();
        double _lastSimple;

        static readonly int[] SimpleTabs = { TabStrip.LiveMap, TabStrip.Suggestions, TabStrip.Connection, TabStrip.Memory, TabStrip.Heat, TabStrip.Disk, TabStrip.Blocks };

        void BuildSimpleTabs()
        {
            _simple = new SimpleView { Dock = DockStyle.Fill, Visible = false };
            _simple.DetailsClicked += () => { _detailTabs.Add(_tabs.Selected); SwitchTab(); };
            _detailStrip = new Panel { Dock = DockStyle.Top, Height = Theme.S(40), Visible = false, BackColor = Theme.Bg, Padding = new Padding(Theme.S(16), Theme.S(4), Theme.S(16), Theme.S(4)) };
            var back = new FlatButton("Back to the Simple View") { Glyph = "back", BackColor = Theme.Bg, Dock = DockStyle.Left };
            back.Width = back.PreferredWidth() + Theme.S(8);
            back.Click += (s, e) => { _detailTabs.Remove(_tabs.Selected); SwitchTab(); };
            _detailStripText = new Label { Dock = DockStyle.Fill, UseMnemonic = false, ForeColor = Theme.TextDim, Font = Theme.UiSmall, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(Theme.S(12), 0, 0, 0), BackColor = Color.Transparent };
            _detailStrip.Controls.Add(_detailStripText);
            _detailStrip.Controls.Add(back);
        }

        bool SimpleFor(int tab) { return _settings.BasicMode && SimpleTabs.Contains(tab) && !_detailTabs.Contains(tab); }

        /// <summary>After SwitchTab has shown the tab's normal view: in Basic mode, cover it with the simple page.</summary>
        void ApplySimple(int t)
        {
            if (_simple == null) return;
            bool simple = SimpleFor(t);
            bool details = _settings.BasicMode && SimpleTabs.Contains(t) && !simple;
            if (simple)
            {
                foreach (Control c in new Control[] { _livePanel, _suggestView, _connView, _memView, _blocksView, _diskView, _heatView, _appsCard, _sLeft }) c.Visible = false;
                RefreshSimple(true);
            }
            _simple.Visible = simple;
            if (details) _detailStripText.Text = "Full details for " + TabStrip.NameOf(t) + ". Everything here is for people who like the numbers; the simple view has what matters.";
            _detailStrip.Visible = details;
        }

        void RefreshSimple(bool force = false)
        {
            if (_simple == null || (!force && !_simple.Visible)) return;
            try { _simple.Set(BuildSimple(_tabs.Selected)); }
            catch (Exception ex) { Log.Write("Simple view: " + ex); }
        }

        SimplePage BuildSimple(int t)
        {
            var d = new HomeData();
            BuildBasicCards(d);
            Func<string, HomeData.Status> st = id => d.Basic.FirstOrDefault(x => x.Id == id) ?? new HomeData.Status { Headline = "", Level = -1 };
            Action<SimplePage, HomeData.Status> verdict = (p, s) => { p.Area = s.Title; p.Headline = s.Headline; p.Detail = s.Detail; p.Level = s.Level; };
            var page = new SimplePage();
            switch (t)
            {
                case TabStrip.Connection: verdict(page, st("internet")); SimpleConnection(page); break;
                case TabStrip.LiveMap: verdict(page, st("privacy")); SimplePrivacy(page); break;
                case TabStrip.Suggestions: SimpleSuggestions(page); break;
                case TabStrip.Memory: verdict(page, st("memory")); SimpleMemory(page); break;
                case TabStrip.Heat: verdict(page, st("temperature")); SimpleHeat(page); break;
                case TabStrip.Disk: verdict(page, st("storage")); SimpleDisk(page); break;
                case TabStrip.Blocks: verdict(page, st("blocks")); SimpleBlocks(page); break;
            }
            return page;
        }

        // ------------------------------------------------------------------ connection

        static string HopName(DS.TargetRole role, string label)
        {
            switch (role)
            {
                case DS.TargetRole.Loopback: return "This PC";
                case DS.TargetRole.MeshNode: return "The mesh node your PC plugs into";
                case DS.TargetRole.Gateway: return "Your router";
                case DS.TargetRole.IspHop: return "Your internet provider";
                case DS.TargetRole.Internet: return "The internet";
                default: return label;
            }
        }

        void SimpleConnection(SimplePage p)
        {
            var r = _connView.Result;
            bool on = _connView.Monitoring;
            p.Actions.Add(new SimpleAction { Text = on ? "Stop Checking" : (_connView.SetupDone ? "Start Checking" : "Set It Up"), Primary = !on, Run = () => { if (_connView.Monitoring) _connView.StopMonitoring(); else _connView.StartMonitoring(); RefreshSimple(); } });
            if (on) p.Actions.Add(new SimpleAction { Text = "I Just Had a Problem", Glyph = "dot", Run = () => { _connView.MarkDrop(); RefreshSimple(); } });
            p.Actions.Add(new SimpleAction { Text = "Why Is My Download Slow?", Glyph = "doc", Run = () => { ShowDetail(TabStrip.Connection); _connView.ShowExtraPage(); } });
            p.Hint = on ? "AllScope checks every step between your PC and the internet once a second, so when something drops out it can tell where." : null;

            var path = p.Section("Each step from your PC to the internet", on ? "Measuring… the first results take a few seconds." : "Start checking to see how each step is doing.");
            if (r != null)
            {
                var stats = r.Stats.Where(s => s.Target != null && s.Target.Role != DS.TargetRole.LanDevice && s.Target.Role != DS.TargetRole.Service && (s.Sent > 0 || s.SilentTicks > 0)).ToList();
                foreach (var g in stats.GroupBy(s => s.Target.Role).OrderBy(g => DS.Analyzer.HopRank(g.Key)))
                {
                    var list = g.ToList();
                    var s0 = list[0];
                    if (list.All(s => s.SilentAtEnd || (s.SilentTicks > 0 && s.Sent < 60)))
                    {
                        path.Add(HopName(g.Key, s0.Target.Label), "ignores pings, fine", "It doesn't answer AllScope's checks, but everything past it works, so traffic gets through.", -1);
                        continue;
                    }
                    var ok = list.Where(s => s.Sent > 0).ToList();
                    double loss = ok.Count > 0 ? ok.Average(s => s.LossPct) : 0, med = ok.Count > 0 ? ok.Average(s => s.MedianMs) : 0, p95 = ok.Count > 0 ? ok.Max(s => s.P95Ms) : 0;
                    int lvl = loss >= 2 ? 2 : loss >= 0.3 || p95 > 150 ? 1 : 0;
                    string value = lvl == 2 ? "drops out" : lvl == 1 ? (loss >= 0.3 ? "drops now and then" : "slow at times") : "fine";
                    string sub = "Usually answers in " + Math.Round(med) + " ms" + (loss >= 0.05 ? " · missed " + loss.ToString(loss < 10 ? "0.0" : "0") + "% of checks" : " · never missed a check");
                    path.Add(HopName(g.Key, s0.Target.Label), value, sub, lvl);
                }
            }

            if (r != null && !r.Healthy && r.Top != null)
            {
                var what = p.Section("What's most likely behind it");
                what.Note = DS.Texts.Meaning(r.Top.Culprit, r.Session.Topology);
                int n = 0;
                foreach (var step in DS.Texts.Steps(r.Top.Culprit, r.Session.Topology, r).Take(6)) what.Add((++n) + ".  " + step);
            }

            var inc = p.Section("Latest problems", r != null ? "None so far." : null);
            if (r != null)
                foreach (var ep in r.Incidents.OrderByDescending(e => e.StartMs).Take(6))
                {
                    var when = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ep.StartMs).ToLocalTime();
                    string where = DS.Texts.LayerName(ep.Layer, r.Session.Topology, r.HasNode, r.HasIsp);
                    inc.Add((when.Date == DateTime.Today ? "Today " : when.ToString("ddd ")) + when.ToString("h:mm tt"), DS.TimeUtil.Duration(Math.Max(1, ep.DurationSec)),
                        (ep.LossTicks > 0 ? "Connection dropped" : "Lag spike") + " · started at: " + where.ToLowerInvariant(), ep.LossTicks > 0 ? 2 : 1);
                }
        }

        // ------------------------------------------------------------------ privacy (Live Network Map)

        void SimplePrivacy(SimplePage p)
        {
            var snap = _fullSnap;
            var rows = TrackerRows();
            int open = rows.Count(r => !r.Blocked);
            if (open > 0) p.Actions.Add(new SimpleAction { Text = "Block All " + open + (open == 1 ? " Tracker" : " Trackers"), Primary = true, Glyph = "shield", Run = () => BlockAllTrackers(rows.Where(r => !r.Blocked).ToList()) });
            p.Actions.Add(new SimpleAction { Text = "See the Trackers", Glyph = "doc", Run = ShowTrackers });
            p.Hint = "Trackers are companies that collect data about you for advertising and analytics. Blocking them rarely breaks anything, and you can undo it on the Blocks tab.";

            var apps = p.Section("Apps using the internet", "Apps show up here as soon as they go online.");
            foreach (var av in snap.Apps.OrderByDescending(a => a.TrackerCount).ThenByDescending(a => a.Sent + a.Recv).Take(14))
            {
                var groups = av.Dests.Values.Where(dv => dv.Class.Info.IsTracker && !dv.Class.IsGuess && !dv.Blocked).Select(dv => dv.Class.GroupKey).Distinct().ToList();
                string sub = av.InternetBlocked ? "Its internet is blocked" : groups.Count > 0 ? "Sends data to " + groups.Count + (groups.Count == 1 ? " tracking company" : " tracking companies") : av.TrackerCount > 0 ? "Its trackers are blocked" : "No trackers";
                var row = apps.Add(av.App.Name, Theme.Bytes(av.Sent + av.Recv) + " used", sub, groups.Count > 0 ? 1 : 0);
                if (groups.Count > 0) { var a = av; var gs = groups; row.Button = "Block Its Trackers"; row.ButtonColor = Theme.Bad; row.Click = () => { BlockGroups(a, gs, "trackers"); RefreshSimple(); }; }
            }

            var tr = p.Section("Tracking companies", "None seen yet.");
            foreach (var r in rows.Take(10))
            {
                var row = tr.Add(r.Company, r.Blocked ? "blocked" : Theme.Bytes(r.Sent) + " sent", r.Kind + " · used by " + string.Join(", ", r.Apps.Take(3)) + (r.Apps.Count > 3 ? " +" + (r.Apps.Count - 3) : ""), r.Blocked ? 0 : 1);
                if (!r.Blocked) { string gk = r.GroupKey; row.Button = "Block"; row.ButtonColor = Theme.Bad; row.Click = () => { BlockEverywhere(gk); RefreshSimple(); }; }
            }
        }

        void BlockAllTrackers(List<TrackersForm.Row> rows)
        {
            if (rows.Count == 0) return;
            if (!DarkDialog.Confirm(this, "Block " + rows.Count + (rows.Count == 1 ? " tracker?" : " trackers?"),
                "Every app on this PC stops reaching " + string.Join(", ", rows.Take(6).Select(r => r.Company)) + (rows.Count > 6 ? " and " + (rows.Count - 6) + " more" : "") + ". Apps keep working; a few free games stop showing ad rewards. Undo any of them on the Blocks tab.", null, "Block Them", Theme.Bad)) return;
            foreach (var r in rows) { try { BlockEverywhere(r.GroupKey); } catch (Exception ex) { Log.Write("Block all trackers: " + ex.Message); } }
            RefreshSimple();
        }

        // ------------------------------------------------------------------ suggestions

        void SimpleSuggestions(SimplePage p)
        {
            var now = _suggestions.Where(s => s.Sev == Severity.High || s.Sev == Severity.Medium || s.Sev == Severity.Low).ToList();
            int urgent = now.Count(s => s.Sev != Severity.Low);
            p.Area = "Suggestions";
            p.Level = now.Any(s => s.Sev == Severity.High) ? 2 : urgent > 0 ? 1 : 0;
            p.Headline = urgent > 0 ? urgent + (urgent == 1 ? " thing is worth a look" : " things are worth a look") : now.Count > 0 ? "Nothing urgent" : "Nothing needs you";
            p.Detail = urgent > 0 ? "Each one says what's going on and gives you the button to fix it. Ignore anything that looks fine to you." : "AllScope keeps watching and lists anything worth your attention here.";
            var list = p.Section("Worth a look", "Nothing right now.");
            foreach (var s in now.Take(12))
            {
                var row = list.Add(s.Title, null, s.Reason, s.Sev == Severity.High ? 2 : s.Sev == Severity.Medium ? 1 : -1);
                var act = s.Actions.FirstOrDefault(a => a.Primary) ?? s.Actions.FirstOrDefault();
                if (act != null) { row.Button = act.Label; row.ButtonColor = act.Color; var run = act.Run; row.Click = () => { run(); BuildSuggestions(); RefreshSimple(); }; }
            }
            int earlier = _suggestions.Count(s => s.Sev == Severity.Earlier);
            if (earlier > 0)
            {
                var e = p.Section("Earlier");
                var row = e.Add(earlier == 1 ? "1 thing happened and stopped" : earlier + " things happened and stopped", null, "Kept with when it happened and what else was going on, in case you want to decide about it.", -1);
                row.Button = "See Them";
                row.Click = () => { ShowDetail(TabStrip.Suggestions); _suggestView.Scope.Selected = 1; };
            }
        }

        // ------------------------------------------------------------------ memory

        void SimpleMemory(SimplePage p)
        {
            var an = _memView.Analysis;
            if (!_memView.Tracking) p.Actions.Add(new SimpleAction { Text = "Start Watching Memory", Primary = true, Run = () => { _memView.StartTracking(true); RefreshSimple(); } });
            p.Actions.Add(new SimpleAction { Text = "Free Up Memory", Glyph = "dot", Primary = _memView.Tracking, Run = () => _memView.ShowCleanup() });
            p.Hint = "Memory (RAM) is your PC's short-term workspace. When it runs low, everything slows down. Closing apps you aren't using gives it back.";
            if (an != null)
            {
                var findings = an.Findings.Where(f => f.Sev <= MSC.Severity.Medium).OrderBy(f => f.Sev).Take(5).ToList();
                if (findings.Count > 0)
                {
                    var w = p.Section("Worth knowing");
                    foreach (var f in findings) w.Add(f.Title, null, f.Detail, f.Sev == MSC.Severity.High ? 2 : 1);
                }
                var hogs = an.Groups.Where(gr => gr.Running && gr.NowPrivate > 0).OrderByDescending(gr => gr.NowPrivate).Take(10).ToList();
                var top = p.Section("Using the most memory right now");
                foreach (var gr in hogs)
                {
                    bool flagged = gr.Findings.Any(f => f.Sev <= MSC.Severity.Medium);
                    top.Add(gr.Display, MSC.TimeUtil.Bytes(gr.NowPrivate), null, flagged ? 1 : -2);
                }
            }
        }

        // ------------------------------------------------------------------ heat

        void SimpleHeat(SimplePage p)
        {
            var hs = HeatNow();
            p.Hint = "Under about 80°C is normal. Games and big jobs warm things up; it only matters if it stays very hot or the fans get loud with nothing running.";
            if (hs == null) return;
            var temps = p.Section("Temperatures", "No temperature sensors could be read.");
            Func<double, int> lv = v => v >= 90 ? 2 : v >= 80 ? 1 : 0;
            double cpuT = !double.IsNaN(hs.CpuTemp) ? hs.CpuTemp : hs.Temp;
            if (!double.IsNaN(cpuT)) temps.Add("Processor", cpuT.ToString("0") + "°C", Math.Round(hs.Cpu) + "% busy", lv(cpuT));
            if (!double.IsNaN(hs.GpuTemp)) temps.Add("Graphics card", hs.GpuTemp.ToString("0") + "°C", Math.Round(hs.Gpu) + "% busy", lv(hs.GpuTemp));
            if (hs.Fans.Count > 0) temps.Add("Fans", hs.Fans.Max(f => f.Value).ToString("N0") + " rpm", hs.Fans.Count == 1 ? "1 fan" : hs.Fans.Count + " fans", -2);
            var busy = hs.TopCpu.Select(k => new { k.Key, k.Value, Gpu = false }).Concat(hs.TopGpu.Select(k => new { k.Key, k.Value, Gpu = true })).Where(k => k.Value >= 3).OrderByDescending(k => k.Value).Take(6).ToList();
            var b = p.Section("Making it work hardest right now", "Nothing is working hard.");
            foreach (var k in busy) b.Add(k.Key, Math.Round(k.Value) + "%", k.Gpu ? "of the graphics card" : "of the processor", k.Value >= 50 ? 1 : -2);
        }

        // ------------------------------------------------------------------ disk

        void SimpleDisk(SimplePage p)
        {
            bool scanning = _diskCts != null;
            string which = string.IsNullOrEmpty(_settings.DiskDrive) ? "all drives" : _settings.DiskDrive;
            p.Actions.Add(new SimpleAction { Text = scanning ? "Stop Looking" : _disk == null ? "Find Space to Free" : "Look Again", Primary = !scanning, Glyph = "dot", Run = () => { if (_diskCts != null) _diskCts.Cancel(); else StartDiskScan(); RefreshSimple(); } });
            p.Actions.Add(new SimpleAction { Text = "See Everything on the Drive", Glyph = "dot", Run = () => { SetDiskMode(true); _diskView.Mode.Selected = 1; ShowDetail(TabStrip.Disk); } });
            p.Hint = scanning ? "Looking on " + which + "… (" + (_diskProgress ?? "starting") + ")" : "Looks on " + which + " for big games and programs you haven't used in a while. Nothing is removed unless you say so.";
            var drives = _demo && _disk != null ? _disk.Drives : FixedDrives();
            var ds = p.Section("Your drives");
            foreach (var d in drives)
            {
                double fp = d.Total > 0 ? 100.0 * d.Free / d.Total : 100;
                string key = d.Root.TrimEnd('\\');
                var row = ds.Add(key + "  " + (string.IsNullOrEmpty(d.Label) ? "" : d.Label) + (d.IsSystem ? "  ·  Windows drive" : ""), fp.ToString("0") + "% free", Theme.Bytes(d.Free) + " free of " + Theme.Bytes(d.Total), fp < 10 ? 2 : fp < 20 ? 1 : 0);
                if (drives.Count > 1 && !_demo && !scanning && !string.Equals(_settings.DiskDrive, key, StringComparison.OrdinalIgnoreCase)) { string k = key; row.Button = "Look on " + key + " Only"; row.Click = () => { _settings.DiskDrive = k; _settings.Save(); StartDiskScan(); RefreshSimple(); }; }
            }
            if (_disk != null)
            {
                long minBytes = (long)_settings.DiskMinMB << 20;
                var items = _disk.Items.Where(i => (i.Kind == "steam" || i.Kind == "epic" || i.Kind == "program" || i.Kind == "folder" || i.Kind == "os") && i.Bytes >= minBytes && IsUnused(i)).OrderByDescending(i => i.Bytes).Take(8).ToList();
                var free = p.Section("Biggest things you haven't used lately", "Nothing big and unused found.");
                free.Note = items.Count > 0 ? "Together about " + Theme.Bytes(items.Sum(i => i.Bytes)) + ". Open the full details to uninstall or move any of them." : null;
                foreach (var it in items) { var row = free.Add(it.Name, Theme.Bytes(it.Bytes), it.Source + " · " + UsedText(it), -2); row.Button = "Details"; row.Click = () => ShowDetail(TabStrip.Disk); }
            }
        }

        // ------------------------------------------------------------------ blocks

        void SimpleBlocks(SimplePage p)
        {
            var rules = _blocks.Rules().OrderByDescending(r => r.Created).ToList();
            var bl = p.Section("What's blocked", "Nothing yet. Block a tracker from the Live Network Map or Suggestions.");
            foreach (var rl in rules.Take(30))
            {
                string what = rl.Scope == BlockScope.WholeApp ? rl.AppName : rl.Label;
                string sub = rl.Scope == BlockScope.WholeApp ? "All of its internet is blocked" : rl.Scope == BlockScope.AppOnly ? "Blocked for " + rl.AppName : "Blocked for every app";
                var row = bl.Add(what, null, sub + " · since " + rl.Created.ToString("MMM d"), 0);
                var r = rl; row.Button = "Undo"; row.ButtonColor = Theme.Good; row.Click = () => { ConfirmUnblock(r); RefreshSimple(); };
            }
            var changes = _changes.Items().Where(c => !c.UndoneAt.HasValue).OrderByDescending(c => c.When).Take(8).ToList();
            if (changes.Count > 0)
            {
                var ch = p.Section("Other changes AllScope made");
                ch.Note = "Undo these from the full details.";
                foreach (var c in changes) ch.Add(c.Title, c.When.ToString("MMM d"), null, -2);
            }
        }
    }
}
