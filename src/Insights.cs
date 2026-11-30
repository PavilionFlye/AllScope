using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Suggestions tab, per-app "what's normal" learning, and the server → apps history.</summary>
    internal sealed partial class MainForm
    {
        TabStrip _tabs;
        Panel _livePanel;
        SuggestionsView _suggestView;
        readonly Dictionary<string, AppActivity> _activity = new Dictionary<string, AppActivity>();
        readonly Baselines _baselines = new Baselines();
        List<Suggestion> _suggestions = new List<Suggestion>();
        Snapshot _fullSnap = new Snapshot();
        double _lastSuggest, _lastBaselineSave;
        string _serverFilter;
        bool _keepServerFilter;

        sealed class AppUse { public string AppKey, Name; public long Sent, Recv, LastSeen; }
        Dictionary<string, List<AppUse>> _usage = new Dictionary<string, List<AppUse>>();
        readonly Dictionary<string, KeyValuePair<DateTime, List<KeyValuePair<int, string>>>> _procCache = new Dictionary<string, KeyValuePair<DateTime, List<KeyValuePair<int, string>>>>();

        AppActivity Activity(string key)
        {
            AppActivity a;
            if (!_activity.TryGetValue(key, out a)) { a = new AppActivity(); _activity[key] = a; }
            return a;
        }

        void SaveBaselines()
        {
            try { _baselines.Merge(_activity, k => { var a = AppByKey(k); return a != null ? a.Name : null; }); }
            catch (Exception ex) { Log.Write("Baselines: " + ex.Message); }
        }

        // ------------------------------------------------------------------ tabs

        void SwitchTab()
        {
            int t = _tabs.Selected;
            if (_fullScreen && t != TabStrip.LiveMap) ToggleFullScreen();
            SuspendLayout();
            _livePanel.Visible = t == TabStrip.LiveMap;
            _suggestView.Visible = t == TabStrip.Suggestions;
            _connView.Visible = t == TabStrip.Connection;
            _homeView.Visible = t == TabStrip.Home;
            _memView.Visible = t == TabStrip.Memory;
            _blocksView.Visible = t == TabStrip.Blocks;
            _diskView.Visible = t == TabStrip.Disk;
            _heatView.Visible = t == TabStrip.Heat;
            _drvView.Visible = t == TabStrip.Drivers;
            _audioView.Visible = t == TabStrip.Audio;
            AudioTabShown(t == TabStrip.Audio);
            bool side = t == TabStrip.LiveMap || t == TabStrip.Suggestions;   // the apps list belongs to the network tabs
            _appsCard.Visible = side && !_fullScreen;
            _sLeft.Visible = side && !_fullScreen;
            ApplySimple(t);
            ResumeLayout(true);
            if (t == TabStrip.Suggestions) { BuildSuggestions(); RefreshSuggestionsView(); }
            else if (t == TabStrip.Home) RefreshHome();
            else if (t == TabStrip.LiveMap) RefreshViews();
            else if (t == TabStrip.Blocks) RefreshBlocksView();
            else if (t == TabStrip.Disk) { if (_disk == null && _demo) StartDiskScan(); else RefreshDiskView(); }
            else if (t == TabStrip.Heat) RefreshHeatView();
            else if (t == TabStrip.Drivers) { LoadDrivers(); RefreshDriversView(); }
            else if (t == TabStrip.Audio) RefreshAudioView();
        }

        // ------------------------------------------------------------------ everything-snapshot and server usage

        /// <summary>All apps (ignores the games-only filter) so suggestions and server history see everything.</summary>
        void BuildFullSnapshot()
        {
            var all = new Settings { AppKind = 2, AppState = 2 };
            foreach (var m in _settings.MarkedGames) all.MarkedGames.Add(m);
            _fullSnap = ViewModel.Build(_monitor, all, _up, _down);
            ApplyBlockState(_fullSnap);
        }

        /// <summary>For every server group: which apps talked to it, how much and when (closed connections included).</summary>
        void BuildUsage()
        {
            var usage = new Dictionary<string, List<AppUse>>();
            foreach (var av in _fullSnap.Apps)
            {
                foreach (var dv in av.Dests.Values)
                {
                    string g = dv.Class.GroupKey;
                    List<AppUse> list;
                    if (!usage.TryGetValue(g, out list)) { list = new List<AppUse>(); usage[g] = list; }
                    var u = list.FirstOrDefault(x => x.AppKey == av.App.Key);
                    if (u == null) { u = new AppUse { AppKey = av.App.Key, Name = av.App.Name }; list.Add(u); }
                    u.Sent += dv.Sent;
                    u.Recv += dv.Recv;
                    u.LastSeen = Math.Max(u.LastSeen, dv.LastSeen);
                }
            }
            foreach (var l in usage.Values) l.Sort((a, b) => b.LastSeen.CompareTo(a.LastSeen));
            _usage = usage;
        }

        static string Ago(long ticks)
        {
            var span = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - ticks);
            if (span.TotalSeconds < 5) return "now";
            if (span.TotalSeconds < 60) return (int)span.TotalSeconds + "s ago";
            if (span.TotalMinutes < 60) return (int)span.TotalMinutes + "m ago";
            return (int)span.TotalHours + "h ago";
        }

        List<KeyValuePair<string, string>> UsageLines(string groupKey)
        {
            var result = new List<KeyValuePair<string, string>>();
            List<AppUse> list;
            if (groupKey == null || !_usage.TryGetValue(groupKey, out list)) return result;
            foreach (var u in list) result.Add(new KeyValuePair<string, string>(u.AppKey, u.Name + "   ↑ " + Theme.Bytes(u.Sent) + "  ·  " + Ago(u.LastSeen)));
            return result;
        }

        string UsageText(string groupKey)
        {
            List<AppUse> list;
            if (groupKey == null || !_usage.TryGetValue(groupKey, out list) || list.Count == 0) return null;
            return "Used by: " + string.Join("   ", list.Take(4).Select(u => u.Name + " (↑ " + Theme.Bytes(u.Sent) + ", " + Ago(u.LastSeen) + ")")) + (list.Count > 4 ? "   +" + (list.Count - 4) + " more" : "");
        }

        void SetServerFilter(string groupKey)
        {
            _serverFilter = groupKey;
            _tableCard.ActionText = groupKey != null ? "Show all servers" : null;
            _radar.SelectDest(groupKey);
        }

        /// <summary>Shows every app that has talked to a server, on the map and in the table.</summary>
        void ShowServer(string groupKey)
        {
            if (string.IsNullOrEmpty(groupKey) || groupKey == "__more") return;
            ShowDetail(TabStrip.LiveMap);
            _keepServerFilter = true;
            try
            {
                SetServerFilter(groupKey);
                if (_appList.SelectedIndex != 0) _appList.SelectedIndex = 0; else RefreshViews();
            }
            finally { _keepServerFilter = false; }
            // pick the app that used it most recently
            if (_table.Rows.Count > 0)
            {
                int best = 0;
                for (int i = 1; i < _table.Rows.Count; i++) if (_table.Rows[i].LastSeen > _table.Rows[best].LastSeen) best = i;
                _table.SelectedIndex = best;
            }
        }

        void ShowOnMap(string appKey)
        {
            ShowDetail(TabStrip.LiveMap);
            if (!_snap.ByKey.ContainsKey(appKey)) SetAppFilter(2, 2);
            int i = _appList.Apps.FindIndex(a => a.App.Key == appKey);
            if (i >= 0) _appList.SelectedIndex = i + 1;
        }

        // ------------------------------------------------------------------ suggestions

        void BuildSuggestions()
        {
            try
            {
                _suggestions = SuggestionEngine.Build(_fullSnap, _activity, _baselines, _settings, this, _demo ? 1 : 3);
                var extra = new List<Suggestion>();
                AddModuleSuggestions(extra);
                extra.RemoveAll(s => _settings.Dismissed.Contains(s.Key));
                if (extra.Count > 0)
                {
                    _suggestions.AddRange(extra);
                    _suggestions.Sort((a, b) =>
                    {
                        int c = ((int)a.Sev).CompareTo((int)b.Sev);
                        return c != 0 ? c : b.SortBytes.CompareTo(a.SortBytes);
                    });
                }
                TrackEarlier();
                int actionable = _suggestions.Count(s => s.Sev == Severity.High || s.Sev == Severity.Medium || s.Sev == Severity.Low);
                _tabs.Badge = actionable;
                _tabs.BadgeColor = _suggestions.Any(s => s.Sev == Severity.High) ? Theme.Bad : _suggestions.Any(s => s.Sev == Severity.Medium) ? Theme.Warn : Suggestion.ColorOf(Severity.Low);
                int high = _suggestions.Count(s => s.Sev == Severity.High), med = _suggestions.Count(s => s.Sev == Severity.Medium);
                _tabs.Hint = high + med > 0 ? (high + med) + " worth a look" + (high > 0 ? " (" + high + " high)" : "") : "Nothing urgent";
                _tabs.Invalidate();
            }
            catch (Exception ex) { Log.Write("Suggestions: " + ex); }
        }

        // ------------------------------------------------------------------ "Earlier": episodic suggestions that have stopped

        EarlierLog _earlierLog;
        DateTime _earlierSaved;
        EarlierLog _earlier
        {
            get
            {
                if (_earlierLog == null)
                {
                    _earlierLog = new EarlierLog();
                    if (_demo)
                    {
                        _earlierLog.FilePath = System.IO.Path.Combine(AppPaths.DataDir, "earlier-demo.txt");
                        try { System.IO.File.Delete(_earlierLog.FilePath); } catch { }
                        if (Program.Arg("--earlier") != null) DemoEarlier(_earlierLog);
                    }
                }
                return _earlierLog;
            }
        }

        /// <summary>Screenshot hook: a Slack upload spike that stopped an hour ago.</summary>
        static void DemoEarlier(EarlierLog log)
        {
            var t0 = DateTime.Now.AddMinutes(-95);
            log.Now = () => t0;
            var s = new Suggestion
            {
                Key = "volume|demo-slack", Title = "Slack is uploading 4.6× more than usual", Reason = "Mostly cloud storage and hosting: Amazon Web Services, Slack",
                Stat = "4.6× usual", BlockGroup = "aws", BlockCompany = "Amazon Web Services",
            };
            log.Seen(s, "demo-slack", "Slack", "files.slack.com  (Slack)  ↑ 182 MB\nslack-edge.com  (Slack)  ↑ 9.4 MB\nec2-3-91-12-4.compute-1.amazonaws.com  (Amazon Web Services)  ↑ 2.1 MB", "Zoom ↑ 31 MB, Chrome ↑ 2.2 MB");
            log.Now = () => t0.AddMinutes(27);
            log.Seen(s, "demo-slack", "Slack", null, null);
            log.CloseAllExcept(new string[0]);
            log.Now = () => DateTime.Now;
        }

        static string EarlierKey(EarlierEvent e) { return "earlier|" + e.Key + "|" + e.Start.Ticks; }

        /// <summary>Which other apps were busy uploading over the last 15 minutes ("Zoom ↑ 30 MB, Chrome ↑ 2 MB").</summary>
        string OthersBusy(string exceptKey)
        {
            var busy = new List<KeyValuePair<string, long>>();
            foreach (var kv in _activity)
            {
                if (kv.Key == exceptKey) continue;
                long sent = kv.Value.SentLastMinutes(15);
                if (sent < 100 * 1024) continue;
                AppView av;
                string name = _fullSnap.ByKey.TryGetValue(kv.Key, out av) ? av.App.Name : null;
                if (name == null || (av.App.Kind == AppKind.System)) continue;
                busy.Add(new KeyValuePair<string, long>(name, sent));
            }
            return string.Join(", ", busy.OrderByDescending(b => b.Value).Take(4).Select(b => b.Key + " ↑ " + Theme.Bytes(b.Value)));
        }

        /// <summary>
        /// Episodic suggestions (data spikes, big uploads) stay in the list only while they're happening. When they stop they
        /// move to "Earlier" with when, how much, where to and what else was busy, so you can still decide about them.
        /// </summary>
        void TrackEarlier()
        {
            var ongoing = new HashSet<string>();
            foreach (var s in _suggestions.Where(x => x.Episodic).ToList())
            {
                string appKey = s.App != null ? s.App.App.Key : null, appName = s.App != null ? s.App.App.Name : s.Subject;
                string servers = string.Join("\n", s.Servers.Take(4).Select(d => d.Display + "  (" + d.Class.Company + ")  ↑ " + Theme.Bytes(d.Sent)));
                var before = _earlier.Before(s.Key);
                if (s.Ongoing)
                {
                    ongoing.Add(s.Key);
                    _earlier.Seen(s, appKey, appName, servers, OthersBusy(appKey));
                    var past = before.Where(e => (DateTime.Now - e.LastActive).TotalMinutes > EarlierLog.JoinMinutes).ToList();
                    if (past.Count > 0) s.NormalText = (s.NormalText ?? "") + "\n\nThis happened before too: " + string.Join("; ", past.Take(3).Select(EarlierLog.When)) + ".";
                }
                else if (before.Count == 0 && !_earlier.Items.Any(e => e.Key == s.Key))
                {
                    // it happened earlier this session, before AllScope was watching for it (or before a restart): record it once
                    var e = _earlier.Seen(s, appKey, appName, servers, "");
                    e.Start = DateTime.MinValue;
                }
            }
            _earlier.CloseAllExcept(ongoing);
            _suggestions.RemoveAll(x => x.Episodic && !x.Ongoing);
            foreach (var e in _earlier.Closed().Take(25)) _suggestions.Add(EarlierSuggestion(e));
            if ((DateTime.Now - _earlierSaved).TotalSeconds > 30) { _earlierSaved = DateTime.Now; _earlier.Save(); }
        }

        Suggestion EarlierSuggestion(EarlierEvent e)
        {
            AppView av = null;
            if (!string.IsNullOrEmpty(e.AppKey)) _fullSnap.ByKey.TryGetValue(e.AppKey, out av);
            string when = e.Start == DateTime.MinValue ? "Earlier this session (before " + e.LastActive.ToString("h:mm tt") + ")" : EarlierLog.When(e);
            var sb = new System.Text.StringBuilder();
            sb.Append("When: ").Append(when).Append('\n');
            if (!string.IsNullOrEmpty(e.Stat)) sb.Append("How much: ").Append(e.Stat).Append(string.IsNullOrEmpty(e.Reason) ? "" : "  ·  " + e.Reason).Append('\n');
            if (!string.IsNullOrEmpty(e.Servers)) sb.Append("Where it went:\n   ").Append(e.Servers.Replace("\n", "\n   ")).Append('\n');
            sb.Append("Other apps busy then: ").Append(string.IsNullOrEmpty(e.Others) ? "none that sent much" : e.Others).Append('\n');
            if (e.Times > 1) sb.Append("This was time number ").Append(e.Times).Append(" for this.\n");
            sb.Append("\nShould you block it? If you were sending a file, on a call, sharing your screen or updating something then, that explains it and there's nothing to do. " +
                      "If it keeps happening when you're not doing anything like that, blocking makes sense. AllScope will list it here again if it does.");
            var s = new Suggestion
            {
                Key = EarlierKey(e), Sev = Severity.Earlier, App = av, Subject = e.AppName,
                Title = EarlierLog.PastTitle(e.Title),
                Reason = when + (e.Times > 1 ? "  ·  happened " + e.Times + " times" : ""),
                Stat = Ago(e.LastActive.ToUniversalTime().Ticks),
                SortBytes = e.LastActive.Ticks,
                Detail = "This has stopped. It isn't a warning any more, but AllScope kept the details so you can decide about it with the full picture.",
                NormalTitle = "What was going on then?",
                NormalText = sb.ToString(),
            };
            var app = string.IsNullOrEmpty(e.AppKey) ? null : AppByKey(e.AppKey);
            if (app != null && !string.IsNullOrEmpty(e.BlockGroup) && _blocks.ForGroup(e.BlockGroup, app.Key) == null)
            {
                string gk = e.BlockGroup;
                s.Actions.Add(new SuggestedAction { Label = "Block " + (string.IsNullOrEmpty(e.BlockCompany) ? "it" : e.BlockCompany) + " for this app", Glyph = "block", Color = Theme.Warn, Run = () => BlockForApp(gk, app) });
            }
            if (app != null) { string k = app.Key; s.Actions.Add(new SuggestedAction { Label = "Show on map", Glyph = "dot", Run = () => ShowOnMap(k) }); }
            return s;
        }

        void RefreshSuggestionsView()
        {
            string key = _appList.SelectedKey;
            var all = key == null ? _suggestions : _suggestions.Where(s => s.App != null && s.App.App.Key == key).ToList();
            bool earlier = _suggestView.Scope.Selected == 1;
            var items = all.Where(s => (s.Sev == Severity.Earlier) == earlier).ToList();
            int nEarlier = all.Count(s => s.Sev == Severity.Earlier);
            _suggestView.Scope.Badges[1] = nEarlier > 0 ? nEarlier.ToString() : null;
            _suggestView.Scope.BadgeColors[1] = Theme.TextDim;
            int nNow = all.Count - nEarlier;
            _suggestView.Scope.Badges[0] = nNow > 0 ? nNow.ToString() : null;
            _suggestView.Scope.BadgeColors[0] = _tabs.BadgeColor;
            _suggestView.Scope.Invalidate();
            _suggestView.List.EmptyText = earlier
                ? "Nothing here yet.\nWhen something AllScope flags stops (a burst of uploading, a data spike), it moves here with when it happened,\nwhere the data went and what else was busy, so it doesn't stay a warning."
                : "Nothing to suggest right now.\nStart a game and AllScope will point out anything worth a look:\nwho it sends data to, where connection drops start, and what's eating RAM.";
            _suggestView.List.SetItems(items);
            AppView av = null;
            if (key != null) _fullSnap.ByKey.TryGetValue(key, out av);
            _suggestView.SetScope(key == null ? "everything AllScope has seen" : (av != null ? av.App.Name : "this app"), items.Count);
            UpdateSuggestionDetail();
        }

        void UpdateSuggestionDetail()
        {
            var s = _suggestView.List.Selected;
            List<KeyValuePair<int, string>> procs = null;
            if (s != null && s.App != null) procs = ProcsFor(s.App.App);
            _suggestView.Detail.Set(s, procs);
        }

        List<KeyValuePair<int, string>> ProcsFor(AppGroup app)
        {
            KeyValuePair<DateTime, List<KeyValuePair<int, string>>> c;
            if (_procCache.TryGetValue(app.Key, out c) && (DateTime.Now - c.Key).TotalSeconds < 5) return c.Value;
            List<KeyValuePair<int, string>> list;
            try { list = _monitor.Processes.FindProcesses(app); }
            catch { list = new List<KeyValuePair<int, string>>(); }
            _procCache[app.Key] = new KeyValuePair<DateTime, List<KeyValuePair<int, string>>>(DateTime.Now, list);
            return list;
        }

        // ------------------------------------------------------------------ what the suggestion buttons do

        void IRemedies.BlockGroups(AppView av, List<string> groupKeys, string what)
        {
            var live = groupKeys.Where(g => _blocks.ForGroup(g, av.App.Key) == null).ToList();
            BlockGroups(av, live, what);
        }
        void IRemedies.BlockForApp(string groupKey, AppGroup app) { BlockForApp(groupKey, app); }
        void IRemedies.BlockApp(AppGroup app) { BlockApp(app); }
        void IRemedies.EndTask(AppGroup app) { EndTask(app); }
        void IRemedies.ShowOnMap(string appKey) { ShowOnMap(appKey); }
        void IRemedies.ShowBlocks() { ShowBlocks(); }
        void IRemedies.LookUp(string host)
        {
            SafeStart("https://duckduckgo.com/?q=" + Uri.EscapeDataString("\"" + Classifier.BaseDomain(host) + "\" what is"), null);
        }
    }
}
