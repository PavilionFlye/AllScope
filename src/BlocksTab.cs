using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using MemScope.Core;
using MemScope.Platform;

namespace AllScope
{
    /// <summary>The Blocks &amp; changes tab: what AllScope has put in place and how to undo it.</summary>
    internal sealed partial class MainForm
    {
        BlocksView _blocksView;
        /// <summary>Header stat id for ATTEMPTS (not a real tab: opens the Stopped attempts list).</summary>
        const int AttemptsStat = 100;

        void ShowAttempts()
        {
            ShowTab(TabStrip.Blocks);
            _blocksView.Pages.Selected = 1;
            RefreshBlocksView();
        }
        readonly ChangeLog _changes = new ChangeLog();
        double _lastBlocksView;

        void BuildBlocksTab()
        {
            _changes.Simulate = _demo;
            _changes.Load();
            _blocksView = new BlocksView { Dock = DockStyle.Fill, Visible = false };
            _blocksView.RemoveAll.Click += (s, e) => RemoveAllBlocks();
            _blocksView.Pages.SelectedChanged += (s, e) => RefreshBlocksView();
            _blocksView.HostsFile.Click += (s, e) =>
            {
                try { using (Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + HostsFile.PathName + "\"") { UseShellExecute = true })) { } } catch { }
            };
            _blocksView.Firewall.Click += (s, e) => ShowSettings(SettingsSafety);
            // the other tabs report the changes they make
            MemActions.StartupChanged += (it, enabled) =>
            {
                if (_demo) return;
                _changes.StartupChanged(it.Name, it.Source, it.ApprovedKey, it.NeedsAdmin, enabled);
                PostRefreshBlocks();
            };
            _connView.FixRan += (f, undo) =>
            {
                if (_demo) return;
                _changes.FixRan(f.Key, f.Title, f.What, f.UndoBody != null, undo);
                PostRefreshBlocks();
            };
        }

        void PostRefreshBlocks()
        {
            try { if (IsHandleCreated) BeginInvoke((Action)(() => { _lastBlocksView = 0; if (_blocksView.Visible) RefreshBlocksView(); })); } catch { }
        }

        int ActiveBlocks { get { return _blocks.Rules().Count; } }

        void RemoveAllBlocks()
        {
            var all = _blocks.Rules();
            if (all.Count == 0) return;
            if (!DarkDialog.Confirm(this, "Remove all " + all.Count + (all.Count == 1 ? " block?" : " blocks?"), "Every hosts-file entry and firewall rule AllScope added will be removed. The other changes on this tab stay as they are.", null, "Remove all", Theme.Warn)) return;
            RunJob("Removed all " + all.Count + " blocks.", () =>
            {
                var errors = new List<string>();
                foreach (var r in all) { string e = _blocks.Remove(r); if (e != null) errors.Add(r.Label + ": " + e); }
                return errors.Count > 0 ? string.Join("\n", errors) : null;
            });
        }

        void ConfirmUnblock(BlockRule r)
        {
            string what = r.Scope == BlockScope.WholeApp ? r.AppName + " gets its internet access back." : r.Label + " can be reached again" + (r.Scope == BlockScope.AppOnly ? " by " + r.AppName : " by every app") + ".";
            if (!DarkDialog.Confirm(this, "Unblock " + r.Label + "?", what, null, "Unblock", Theme.Good)) return;
            Unblock(r);
        }

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalHours < 1) return (int)d.TotalMinutes + " min ago";
            if (t.Date == DateTime.Today) return "today " + t.ToString("HH:mm");
            if (t.Date == DateTime.Today.AddDays(-1)) return "yesterday " + t.ToString("HH:mm");
            return t.ToString("MMM d, HH:mm");
        }

        void RefreshBlocksView()
        {
            var items = new List<ChangeItem>();
            var rules = _blocks.Rules().OrderByDescending(r => r.Created).ToList();

            // ---- network blocks (left column when wide)
            items.Add(ChangeItem.Header("NETWORK BLOCKS  ·  " + rules.Count,
                "They stay in place when AllScope is closed (hosts file, and firewall rules named \"AllScope block …\").", 0));
            if (rules.Count == 0)
                items.Add(ChangeItem.Note("Nothing is blocked. Block a tracker from Suggestions, or right-click a game or server on the Live Network Map.", 0));
            foreach (var r in rules)
            {
                var rule = r;
                string detail = r.Hosts.Count > 0 ? string.Join(", ", r.Hosts.Take(4)) + (r.Hosts.Count > 4 ? "  +" + (r.Hosts.Count - 4) + " more" : "")
                              : r.Ips.Count > 0 ? string.Join(", ", r.Ips.Take(4)) + (r.Ips.Count > 4 ? "  +" + (r.Ips.Count - 4) + " more" : "")
                              : string.Join(", ", r.Programs.Select(p => Path.GetFileName(p)).Take(3));
                items.Add(new ChangeItem
                {
                    Column = 0,
                    Dot = r.Scope == BlockScope.WholeApp ? Theme.Bad : Categories.Get(r.Cat).Color,
                    Title = r.Scope == BlockScope.WholeApp ? r.AppName + ": all internet access" : r.Label + (r.Scope == BlockScope.AppOnly ? "  (for " + r.AppName + ")" : ""),
                    Line2 = r.Describe() + (r.AutoExtend ? "  ·  new addresses added automatically" : ""),
                    Line3 = detail.Length > 0 ? detail : null,
                    Right = r.Attempts > 0 ? r.Attempts + (r.Attempts == 1 ? " attempt stopped" : " attempts stopped") : (r.Hosts.Count > 0 ? "no attempts yet" : null),
                    RightColor = r.Attempts > 0 ? Theme.Good : Color.Empty,
                    Right2 = "added " + Ago(r.Created),
                    Button = "Unblock", ButtonColor = Theme.Good, Click = () => ConfirmUnblock(rule),
                });
            }

            // ---- other changes (right column when wide)
            var changes = _changes.Items();
            foreach (var c in changes.Where(c => !_demo && c.Kind == "startup" && !c.UndoneAt.HasValue).ToList())
            {
                // turned back on somewhere else (Task Manager, the app's own settings)? then it's no longer in effect
                var on = StartupScanner.IsOn(new StartupItem { Name = c.StartupName, ApprovedKey = c.ApprovedKey, Source = c.StartupSource });
                if (on == true) _changes.MarkUndone(c);
            }
            changes = _changes.Items().OrderBy(c => c.UndoneAt.HasValue).ThenByDescending(c => c.UndoneAt ?? c.When).ToList();
            int active = changes.Count(c => !c.UndoneAt.HasValue);
            items.Add(ChangeItem.Header("OTHER CHANGES  ·  " + active, "Startup apps turned off from the Memory tab and fixes run from the Connection tab.", 1));
            if (changes.Count == 0)
                items.Add(ChangeItem.Note("None yet. \"Don't start with Windows\" on the Memory tab and the Connection tab's Fixes show up here.", 1));
            foreach (var c in changes)
            {
                var ch = c;
                bool undone = c.UndoneAt.HasValue;
                var it = new ChangeItem
                {
                    Column = 1, Title = c.Title, Line2 = c.Detail, Faded = undone,
                    Dot = c.Kind == "fix" ? Color.FromArgb(77, 163, 255) : Color.FromArgb(167, 139, 250),
                    Right = undone ? "undone " + Ago(c.UndoneAt.Value) : (c.Kind == "fix" ? "run " : "") + Ago(c.When),
                };
                if (undone) { it.Button = "Remove from list"; it.Click = () => { _changes.Remove(ch); RefreshBlocksView(); }; }
                else if (c.Kind == "startup") { it.Button = "Turn it back on"; it.ButtonColor = Theme.Accent; it.Click = () => UndoStartup(ch); }
                else if (c.Kind == "fix")
                {
                    if (c.HasUndo) { it.Button = "Undo"; it.ButtonColor = Theme.Accent; it.Click = () => UndoFixChange(ch); }
                    it.Button2 = "Forget"; it.Click2 = () => { _changes.Remove(ch); RefreshBlocksView(); };
                }
                items.Add(it);
            }

            // ---- your choices
            var hidden = _settings.Dismissed.ToList();
            var marked = _settings.MarkedGames.ToList();
            items.Add(new ChangeItem
            {
                IsHeader = true, Column = 1, Title = "YOUR CHOICES  ·  " + (hidden.Count + marked.Count), Line2 = "Suggestions you hid and apps you told AllScope to count as games.",
                Button = hidden.Count > 1 ? "Show all hidden again" : null, ButtonColor = Theme.Accent,
                Click = () => { _settings.Dismissed.Clear(); _settings.Save(); BuildSuggestions(); RefreshSuggestionsView(); RefreshBlocksView(); }
            });
            if (hidden.Count + marked.Count == 0) items.Add(ChangeItem.Note("None. \"Hide\" on a suggestion and \"Count this as a game\" show up here.", 1));
            foreach (var k in hidden)
            {
                string key = k, title;
                if (!_settings.DismissedTitles.TryGetValue(k, out title)) title = FriendlyKey(k);
                items.Add(new ChangeItem
                {
                    Column = 1, Dot = Theme.TextFaint, Title = "Hidden suggestion: " + title, Line2 = "It won't show on the Suggestions tab or Home.",
                    Button = "Show again", Click = () =>
                    {
                        _settings.Dismissed.Remove(key); _settings.DismissedTitles.Remove(key); _settings.Save();
                        BuildSuggestions(); RefreshSuggestionsView(); RefreshBlocksView();
                    }
                });
            }
            foreach (var k in marked)
            {
                string key = k;
                var app = AppByKey(k);
                items.Add(new ChangeItem
                {
                    Column = 1, Dot = Theme.Accent, Title = "Counted as a game: " + (app != null ? app.Name : Path.GetFileName(k)), Line2 = "Shows with the games on the Live Network Map.",
                    Button = "Stop counting it", Click = () => { _settings.MarkedGames.Remove(key); _settings.Save(); RefreshViews(); RefreshBlocksView(); }
                });
            }

            _blocksView.SetItems(items);
            RefreshAttemptsList();
            string st = rules.Count == 0 ? "Nothing blocked" : rules.Count + (rules.Count == 1 ? " block" : " blocks") + " in place  ·  " + _blockedTotal.ToString("N0") + (_blockedTotal == 1 ? " attempt" : " attempts") + " stopped this session";
            if (active > 0) st += "  ·  " + active + (active == 1 ? " other change" : " other changes");
            _blocksView.SetStatus(st, rules.Count > 0 ? Theme.Good : Theme.TextDim);
            _blocksView.RemoveAll.Enabled = rules.Count > 0;
        }

        void RefreshAttemptsList()
        {
            var items = new List<ChangeItem>();
            var rows = _attemptLog.Values.OrderByDescending(a => a.Last).ToList();
            items.Add(ChangeItem.Header("STOPPED ATTEMPTS  ·  " + _blockedTotal.ToString("N0") + " this session",
                "Each time an app looked up a hostname you blocked, Windows answered \"nowhere\" instead. Newest first; same app and hostname are counted together.", 0));
            if (rows.Count == 0)
                items.Add(ChangeItem.Note(ActiveBlocks == 0 ? "Nothing is blocked yet, so nothing has been stopped." :
                    "Nothing stopped yet this session. Apps usually only try again when they restart or their cached lookup runs out; blocks that use the firewall only stop traffic silently.", 0));
            foreach (var a in rows)
            {
                items.Add(new ChangeItem
                {
                    Dot = Categories.Get(a.Cat).Color,
                    Title = a.App + "  →  " + a.Host,
                    Line2 = "Stopped by your block on " + a.Rule + "  ·  " + Categories.Get(a.Cat).Label,
                    Right = a.Count.ToString("N0") + (a.Count == 1 ? " attempt" : " attempts"), RightColor = Theme.Bad,
                    Right2 = a.Count > 1 ? "last " + a.Last.ToString("HH:mm:ss") + ", first " + a.First.ToString("HH:mm") : a.Last.ToString("HH:mm:ss"),
                });
            }
            _blocksView.SetAttempts(items, (int)Math.Min(int.MaxValue, _blockedTotal));
        }

        static string FriendlyKey(string k)
        {
            int bar = k.IndexOf('|');
            string kind = bar > 0 ? k.Substring(0, bar) : k, rest = bar > 0 ? k.Substring(bar + 1) : "";
            rest = Path.GetFileNameWithoutExtension(rest.Split('|')[0]);
            return kind + (rest.Length > 0 ? " (" + rest + ")" : "");
        }

        void UndoStartup(ChangeEntry c)
        {
            var it = new StartupItem { Name = c.StartupName, Source = c.StartupSource, ApprovedKey = c.ApprovedKey, NeedsAdmin = c.NeedsAdmin, Enabled = false };
            var r = MemActions.SetStartup(it, true, null);
            if (r.AdminScript != null) MemScope.UI.MemoryView.RunAdmin(this, r.AdminTitle, r.AdminScript);
            else if (!r.Ok) DarkDialog.Info(this, "Couldn't turn it back on", r.Message);
            _memView.RefreshNow();
            RefreshBlocksView();
        }

        void UndoFixChange(ChangeEntry c)
        {
            string err = _connView.UndoFix(c.FixKey);
            if (err == null) { _changes.MarkUndone(c); RefreshBlocksView(); }
            else if (err.Length > 0) DarkDialog.Info(this, "Couldn't undo that", err);
        }
    }
}
