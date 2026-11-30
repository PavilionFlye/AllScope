using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MemScope.Core;
using MemScope.Platform;
using LS = AllScope;

namespace MemScope.UI
{
    /// <summary>
    /// MemScope, as AllScope's Memory tab: where RAM goes, what leaks, what sits idle, and when the PC actually ran short.
    /// Same engine and session files as MemScope 1.0.0 (Documents\MemScope\Sessions), so an open session carries on.
    /// </summary>
    internal sealed class MemoryView : UserControl
    {
        public const string EngineVersion = "1.0.0";

        public string DemoKey;
        /// <summary>Raised after every analysis (for AllScope's Suggestions tab and header).</summary>
        public event Action Analyzed;
        /// <summary>Network apps for a memory app group (for "this app also sent X"), or null. Not required.</summary>
        public Func<string, string> NetworkNoteFor;

        private MemSession _session;
        private MemMonitor _mon;
        private MemAnalysis _an;
        private volatile bool _analyzing;
        private bool _analyzeAgain;
        private DateTime _lastAnalysis = DateTime.MinValue;
        private string _selGroup;
        private Mutex _standaloneGuard;
        private bool _blockedByStandalone;

        private readonly LS.Card _card = new LS.Card("MEMORY");
        private readonly LS.ButtonRow _bar = new LS.ButtonRow();
        private readonly LS.PillTabs _tabs = new LS.PillTabs("Overview", "Apps", "Startup", "Drivers & kernel", "Full report");
        /// <summary>Filters whichever page is open: findings, apps, startup entries, driver tags.</summary>
        private readonly LS.SearchBox _search = new LS.SearchBox { Placeholder = "Search apps, startup, drivers…" };
        private readonly Panel _pages = new Panel { Dock = DockStyle.Fill, BackColor = LS.Theme.Panel };
        private readonly List<Panel> _page = new List<Panel>();
        private LS.FlatButton _btnTrack, _btnClean, _btnRefresh, _btnRefresh2, _bMore;
        private Label _checkedLbl;
        private LS.ButtonRow _cardsHead;
        private readonly Label _status = new Label { AutoSize = true, ForeColor = LS.Theme.TextDim, BackColor = Color.Transparent };
        private ContextMenuStrip _more;

        // overview
        private readonly Tiles _tiles = new Tiles();
        /// <summary>The "reads from disk" tile was clicked (AllScope explains what's reading).</summary>
        public event Action ReadsClicked;
        public MemAnalysis LatestAnalysis { get { return _an; } }
        private readonly MemGraph _graph = new MemGraph { Dock = DockStyle.Fill, EmptyText = "Collecting the first samples (one every 15 seconds)…" };
        private readonly LS.PillTabs _span = new LS.PillTabs("Last hour", "6 hours", "24 hours", "Everything");
        private readonly LS.ScrollHost _cards = new LS.ScrollHost { Dock = DockStyle.Fill, BackColor = LS.Theme.Panel };
        // apps
        private readonly LS.DarkListView _apps = new LS.DarkListView();
        private readonly MemGraph _appGraph = new MemGraph { Dock = DockStyle.Fill, EmptyText = "Pick an app above to see its memory over time." };
        private readonly FlowLayoutPanel _appButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = LS.Theme.S(44), Padding = new Padding(0, LS.Theme.S(6), 0, 0), BackColor = LS.Theme.Panel };
        private readonly Label _appInfo = new Label { Dock = DockStyle.Top, Height = LS.Theme.S(48), Padding = new Padding(LS.Theme.S(2), LS.Theme.S(8), LS.Theme.S(8), 0), Font = LS.Theme.UiSmall, ForeColor = LS.Theme.TextDim, BackColor = LS.Theme.Panel };
        private int _appSortCol = 2; private bool _appSortDesc = true;
        // startup
        private readonly LS.DarkListView _startup = new LS.DarkListView();
        // drivers
        private readonly LS.DarkListView _pool = new LS.DarkListView();
        private readonly Label _poolInfo = new Label { Dock = DockStyle.Top, Height = LS.Theme.S(60), Padding = new Padding(LS.Theme.S(2), LS.Theme.S(8), LS.Theme.S(10), 0), Font = LS.Theme.Ui, ForeColor = LS.Theme.Text, BackColor = LS.Theme.Panel };
        private readonly FlowLayoutPanel _poolButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = LS.Theme.S(44), Padding = new Padding(0, LS.Theme.S(6), 0, 0), BackColor = LS.Theme.Panel };
        // report
        private readonly RichTextBox _report = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = LS.DarkUi.Field, ForeColor = LS.Theme.Text, DetectUrls = false };

        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer { Interval = 5000 };

        public MemoryView()
        {
            BackColor = LS.Theme.Bg;
            Font = LS.Theme.Ui;
            BuildLayout();
            _uiTimer.Tick += (s, e) => { UpdateStatus(); if (_mon != null && _mon.Running && (DateTime.UtcNow - _lastAnalysis).TotalSeconds >= 60) Analyze(); };
            _uiTimer.Start();
            LS.DarkUi.DarkScrollbars(this);
        }

        // ================================================================== public surface for AllScope
        public MemAnalysis Analysis { get { return _an; } }
        public MemSession Session { get { return _session; } }
        public bool Tracking { get { return _mon != null && _mon.Running; } }

        public SysMem Latest
        {
            get
            {
                var s = _session;
                if (s == null) return default(SysMem);
                lock (s.Sync) return s.Sys.Count > 0 ? s.Sys[s.Sys.Count - 1] : default(SysMem);
            }
        }

        /// <summary>RAM in use (%) for the last <paramref name="n"/> samples (15 s apart); NaN where there's none.</summary>
        public float[] RecentRamPct(int n)
        {
            var res = new float[n];
            for (int i = 0; i < n; i++) res[i] = float.NaN;
            var s = _session;
            if (s == null) return res;
            lock (s.Sync)
            {
                int c = s.Sys.Count;
                for (int j = 0; j < n; j++)
                {
                    int i = c - n + j;
                    if (i < 0) continue;
                    var x = s.Sys[i];
                    if (x.TotalPhys > 0) res[j] = (float)(100.0 * x.InUse / x.TotalPhys);
                }
            }
            return res;
        }

        /// <summary>Private memory now for the program with this exe name (e.g. "steam"), or null.</summary>
        public AppGroup GroupForExe(string exeName)
        {
            var a = _an;
            if (a == null || string.IsNullOrEmpty(exeName)) return null;
            return a.Groups.FirstOrDefault(g => g.Running && string.Equals(g.Group, exeName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Was memory short (low available RAM, near the commit limit, or heavy paging) between two times? Null when fine or unknown.</summary>
        public string PressureNote(long fromMs, long toMs)
        {
            var s = _session;
            if (s == null || s.IsExample) return null;
            double minAvail = 100, maxCommit = 0, maxFaults = 0; int n = 0;
            lock (s.Sync)
            {
                for (int i = s.Sys.Count - 1; i >= 0; i--)
                {
                    var x = s.Sys[i];
                    if (x.TimeMs < fromMs - 15000) break;
                    if (x.TimeMs > toMs + 15000 || x.TotalPhys <= 0) continue;
                    n++;
                    minAvail = Math.Min(minAvail, x.AvailPct);
                    maxCommit = Math.Max(maxCommit, x.CommitPct);
                    if (!float.IsNaN(x.HardFaultsPerSec)) maxFaults = Math.Max(maxFaults, x.HardFaultsPerSec);
                }
            }
            if (n == 0) return null;
            var parts = new List<string>();
            if (minAvail < 10) parts.Add("only " + Math.Round(minAvail) + "% of RAM was free");
            if (maxCommit > 90) parts.Add("committed memory was at " + Math.Round(maxCommit) + "% of the limit");
            if (maxFaults >= 300) parts.Add("Windows was reading " + Math.Round(maxFaults) + " pages/s back from the page file");
            if (parts.Count == 0) return "RAM was fine at the time (" + Math.Round(minAvail) + "% free), so memory isn't the cause.";
            return string.Join(", ", parts) + ". Running short of RAM can stall the PC itself, which shows up as lag even when the network is fine.";
        }

        public void Begin()
        {
            if (DemoKey != null) { LoadExample(DemoKey); return; }
            if (MemMonitor.IsMono) { UpdateStatus(); return; }
            StartTracking(ContinueSessions);
        }

        /// <summary>Set by AllScope's "pick up where it left off" option: carry on the last session if it's from since Windows started.</summary>
        public bool ContinueSessions = true;

        public void Shutdown()
        {
            _uiTimer.Stop();
            StopTracking();
            try { _standaloneGuard?.Dispose(); } catch { }
        }

        public void SelectPage(int i) { _tabs.Selected = i; }

        // "Check again": 0 = idle, 1 = waiting for the fresh sample, 2 = waiting for the analysis of it
        private int _checkState;
        private HashSet<string> _checkBefore;
        private string _checkNote;
        private DateTime _checkNoteAt, _checkStarted;
        /// <summary>Raised when a "Check again" finishes, with a one-line result ("2 cleared", "nothing changed").</summary>
        public event Action<string> Checked;
        public bool Checking { get { return _checkState != 0; } }

        /// <summary>Takes a fresh sample now and re-checks everything (startup entries too), so fixed problems drop off.</summary>
        public void RefreshNow()
        {
            if (_session == null) return;
            if (_checkState != 0 && (DateTime.UtcNow - _checkStarted).TotalSeconds < 20) return;   // already on it
            _checkBefore = new HashSet<string>(CurrentProblems());
            _checkStarted = DateTime.UtcNow;
            SetCheckButtons(true);
            _checkNote = null;
            UpdateStatus();
            if (Tracking)
            {
                _checkState = 1;
                var mon = _mon;
                Task.Run(() =>
                {
                    try { mon.RefreshStartup(); } catch { }
                    mon.SampleNow();   // the sample that follows triggers the new analysis
                });
            }
            else { _checkState = 2; Analyze(); }
            // never leave the button stuck if a sample doesn't arrive
            var t = new System.Windows.Forms.Timer { Interval = 20000 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); if (_checkState != 0 && (DateTime.UtcNow - _checkStarted).TotalSeconds >= 19) FinishCheck("Checked again: no new sample arrived, so nothing changed"); };
            t.Start();
        }

        private void SetCheckButtons(bool checking)
        {
            _btnRefresh.Text = checking ? "Checking…" : "Refresh"; _btnRefresh.Enabled = !checking; _bar.Relayout();
            _btnRefresh2.Text = checking ? "Checking…" : "Check again"; _btnRefresh2.Enabled = !checking;
            _checkedLbl.Text = checking ? "" : _checkNote != null ? "✓ " + _checkNote : "";
            _cardsHead.Relayout();
        }

        /// <summary>The problems on the list now (what Check again compares before vs after).</summary>
        private List<string> CurrentProblems()
        {
            if (_an == null) return new List<string>();
            return _an.Findings.Where(f => f.Sev != Severity.Info).Select(f => f.Kind + "|" + (f.Group ?? f.Tag ?? "") + "|" + (f.Instance != null ? f.Instance.Index.ToString() : "")).ToList();
        }

        private void FinishCheck(string note)
        {
            _checkState = 0;
            _checkNote = note; _checkNoteAt = DateTime.UtcNow;
            SetCheckButtons(false);
            UpdateStatus();
            Checked?.Invoke(note);
            // let the note fade back to the normal status line after a while
            var t = new System.Windows.Forms.Timer { Interval = 10500 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); UpdateStatus(); };
            t.Start();
        }

        private void CheckAnalyzed()
        {
            var after = new HashSet<string>(CurrentProblems());
            int cleared = _checkBefore == null ? 0 : _checkBefore.Count(k => !after.Contains(k));
            int added = _checkBefore == null ? 0 : after.Count(k => !_checkBefore.Contains(k));
            string what = cleared > 0 && added > 0 ? cleared + " cleared, " + added + " new"
                        : cleared > 0 ? cleared + (cleared == 1 ? " problem cleared" : " problems cleared")
                        : added > 0 ? added + (added == 1 ? " new problem" : " new problems")
                        : after.Count == 0 ? "all clear" : "no change (" + after.Count + (after.Count == 1 ? " problem still there)" : " problems still there)");
            FinishCheck("Checked again at " + DateTime.Now.ToString("HH:mm:ss") + ": " + what);
        }

        public void SelectGroup(string group) { _selGroup = group; _tabs.Selected = 1; FillApps(); }

        // The standalone MemScope's "already running" name: holding it means the two never write the same session at once.
        private bool AcquireStandaloneGuard()
        {
            if (_standaloneGuard != null) return true;
            try
            {
                var m = new Mutex(false, "MemScope_SingleInstance_4b9e");
                bool got;
                try { got = m.WaitOne(0); } catch (AbandonedMutexException) { got = true; }
                if (!got) { m.Dispose(); _blockedByStandalone = true; return false; }
                _standaloneGuard = m; _blockedByStandalone = false;
                return true;
            }
            catch { return true; }
        }

        // ================================================================== layout
        private void BuildLayout()
        {
            SuspendLayout();
            _card.Dock = DockStyle.Fill;
            _btnTrack = new LS.FlatButton("Stop tracking") { Glyph = "pause" };
            _btnTrack.Click += (s, e) => { if (Tracking) StopTracking(); else StartTracking(true); };
            _btnClean = new LS.FlatButton("Clean up…") { Glyph = "shield", On = true, OnColor = LS.Theme.Accent };
            _btnClean.Click += (s, e) => ShowCleanup();
            _btnRefresh = new LS.FlatButton("Refresh") { Glyph = "dot" };
            _btnRefresh.Click += (s, e) => RefreshNow();
            _bar.AddLeft(_btnTrack); _bar.AddLeft(_btnClean); _bar.AddLeft(_btnRefresh); _bar.AddLeft(_status);
            _bMore = new LS.FlatButton("More") { Glyph = "menu" };
            _bMore.Click += (s, e) => { BuildMoreMenu(); _more.Show(_bMore, new Point(0, _bMore.Height + LS.Theme.S(4))); };
            _bar.AddRight(_bMore);
            _bar.Dock = DockStyle.Top;

            var pillRow = new Panel { Dock = DockStyle.Top, Height = LS.Theme.S(40), BackColor = LS.Theme.Panel, Padding = new Padding(LS.Theme.S(12), LS.Theme.S(4), LS.Theme.S(12), LS.Theme.S(4)) };
            _tabs.Dock = DockStyle.Left; _tabs.Width = LS.Theme.S(600);
            _search.Dock = DockStyle.Right; _search.Width = LS.Theme.S(300);
            _search.QueryChanged += (s, e) => ApplySearch();
            pillRow.Controls.Add(_tabs);
            pillRow.Controls.Add(_search);
            _tabs.SelectedChanged += (s, e) => { for (int k = 0; k < _page.Count; k++) _page[k].Visible = k == _tabs.Selected; if (_tabs.Selected == 0) LayoutCards(); };
            pillRow.Resize += (s, e) => _search.Width = Math.Max(LS.Theme.S(160), Math.Min(LS.Theme.S(320), pillRow.ClientSize.Width - _tabs.Width - LS.Theme.S(40)));

            _page.Add(BuildOverview());
            _page.Add(BuildApps());
            _page.Add(BuildStartup());
            _page.Add(BuildDrivers());
            var rp = new Panel { BackColor = LS.DarkUi.Field, Padding = new Padding(LS.Theme.S(14), LS.Theme.S(10), LS.Theme.S(10), LS.Theme.S(10)) };
            rp.Controls.Add(_report);
            _page.Add(rp);
            foreach (var p in _page) { p.Dock = DockStyle.Fill; p.Visible = false; _pages.Controls.Add(p); }
            _page[0].Visible = true;
            _pages.Padding = new Padding(LS.Theme.S(10), 0, LS.Theme.S(10), LS.Theme.S(2));

            _card.Controls.Add(_pages);
            _card.Controls.Add(pillRow);
            _card.Controls.Add(_bar);
            Controls.Add(_card);
            ResumeLayout(true);
        }

        private void BuildMoreMenu()
        {
            _more?.Dispose();
            _more = LS.DarkMenus.New();
            var ex = LS.DarkMenus.Sub("Examples: made-up sessions of each problem");
            foreach (var sc in MemScenarios.All.Where(x => x.ShowInMenu))
            {
                var key = sc.Key;
                var mi = LS.DarkMenus.Item(sc.Title, () => LoadExample(key));
                mi.ToolTipText = sc.Description;
                ex.DropDownItems.Add(mi);
            }
            _more.Items.Add(ex);
            if (_session != null && _session.IsExample && DemoKey == null && !MemMonitor.IsMono)
                _more.Items.Add(LS.DarkMenus.Item("Back to tracking this PC", () => StartTracking(true)));
            _more.Items.Add(new ToolStripSeparator());
            _more.Items.Add(LS.DarkMenus.Item("Open a saved session…", OpenSession));
            var save = LS.DarkMenus.Item("Save report…", SaveReport); save.Enabled = _an != null; _more.Items.Add(save);
            _more.Items.Add(LS.DarkMenus.Item("Open the sessions folder", () => LS.UserShell.OpenFolder(MemIO.DefaultRoot())));
            _more.Items.Add(new ToolStripSeparator());
            _more.Items.Add(LS.DarkMenus.Item("How the Memory tab works", () => LS.DarkDialog.Info(this, "How the Memory tab works", HelpText)));
        }

        private static Label SectionLabel(string text)
        {
            return new Label { Text = text, AutoSize = false, Font = LS.Theme.TinyBold, ForeColor = LS.Theme.TextDim, BackColor = LS.Theme.Panel, TextAlign = ContentAlignment.MiddleLeft };
        }

        private Panel BuildOverview()
        {
            var p = new Panel { BackColor = LS.Theme.Panel };
            _tiles.Dock = DockStyle.Top; _tiles.Height = LS.Theme.S(84); _tiles.BackColor = LS.Theme.Panel;
            _tiles.TileClicked += i => { if (i == 2) ReadsClicked?.Invoke(); };
            var graphHost = new Panel { Dock = DockStyle.Top, Height = LS.Theme.S(270), BackColor = LS.Theme.Panel, Padding = new Padding(0, 0, 0, LS.Theme.S(4)) };
            _graph.BackColor = LS.DarkUi.Field;
            graphHost.Controls.Add(_graph);
            _span.Selected = 3;
            _span.SelectedChanged += (s, e) => { long[] spans = { 3600000L, 6 * 3600000L, 24 * 3600000L, 0 }; _graph.SpanMs = spans[_span.Selected]; _graph.SetSystem(_session); };
            var spanBar = new LS.ButtonRow { Dock = DockStyle.Top, Height = LS.Theme.S(38), Padding = new Padding(0, LS.Theme.S(6), 0, LS.Theme.S(2)) };
            var cap = SectionLabel("MEMORY OVER TIME"); cap.AutoSize = true;
            spanBar.AddLeft(cap); spanBar.AddRight(_span);
            // heading with its own Refresh (same as the toolbar's), right where you look after fixing something
            var cardsHead = new LS.ButtonRow { Dock = DockStyle.Top, Height = LS.Theme.S(36), Padding = new Padding(0, LS.Theme.S(4), LS.Theme.S(8), LS.Theme.S(2)) };
            var headLbl = SectionLabel("WHAT THE MEMORY CHECK FOUND"); headLbl.AutoSize = true;
            _btnRefresh2 = new LS.FlatButton("Check again") { Glyph = "dot" };
            _btnRefresh2.Click += (s, e) => RefreshNow();
            cardsHead.AddLeft(headLbl); cardsHead.AddLeft(_btnRefresh2);
            _checkedLbl = new Label { AutoSize = true, Font = LS.Theme.UiSmall, ForeColor = LS.Theme.Good, BackColor = Color.Transparent };
            cardsHead.AddLeft(_checkedLbl);
            _cardsHead = cardsHead;
            _cards.Resize += (s, e) => LayoutCards();
            _cards.Scrolled += () => PlaceCards();
            var gap = new Panel { Dock = DockStyle.Top, Height = LS.Theme.S(6), BackColor = LS.Theme.Panel };
            // the graph takes about a third of the page, so the findings list keeps room to read (and grows on big windows)
            p.Resize += (s, e) =>
            {
                int gh = Math.Max(LS.Theme.S(150), Math.Min(LS.Theme.S(460), (int)(p.Height * 0.3)));
                if (graphHost.Height != gh) graphHost.Height = gh;
            };
            p.Controls.Add(_cards);
            p.Controls.Add(cardsHead);
            p.Controls.Add(graphHost);
            p.Controls.Add(spanBar);
            p.Controls.Add(gap);
            p.Controls.Add(_tiles);
            return p;
        }

        private Panel BuildApps()
        {
            var p = new Panel { BackColor = LS.Theme.Panel };
            foreach (var c in new[] { Tuple.Create("App", 200), Tuple.Create("Kind", 100), Tuple.Create("Memory (private)", 118), Tuple.Create("In RAM", 80), Tuple.Create("Peak", 80), Tuple.Create("Trend", 90), Tuple.Create("Handles", 70), Tuple.Create("GDI", 55), Tuple.Create("Last used", 110), Tuple.Create("Starts with Windows", 130), Tuple.Create("Note", 260) })
                _apps.Columns.Add(c.Item1, LS.Theme.S(c.Item2), c.Item1 == "App" || c.Item1 == "Kind" || c.Item1 == "Note" || c.Item1 == "Last used" || c.Item1.StartsWith("Starts") ? HorizontalAlignment.Left : HorizontalAlignment.Right);
            _apps.ColumnClick += (s, e) => { if (_appSortCol == e.Column) _appSortDesc = !_appSortDesc; else { _appSortCol = e.Column; _appSortDesc = e.Column >= 2 && e.Column <= 7; } FillApps(); };
            _apps.SelectedIndexChanged += (s, e) => { if (_apps.SelectedItems.Count > 0 && _apps.SelectedItems[0].Tag is AppGroup) { _selGroup = ((AppGroup)_apps.SelectedItems[0].Tag).Group; ShowApp(); } };
            _apps.Dock = DockStyle.Fill;
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = LS.Theme.Border, SplitterWidth = LS.Theme.S(6) };
            split.Panel1.BackColor = LS.Theme.Panel; split.Panel2.BackColor = LS.Theme.Panel;
            split.Panel1.Controls.Add(_apps);
            _appGraph.BackColor = LS.DarkUi.Field;
            split.Panel2.Controls.Add(_appGraph); split.Panel2.Controls.Add(_appInfo); split.Panel2.Controls.Add(_appButtons);
            p.Controls.Add(split);
            p.Layout += (s, e) => { try { if (split.Height > 400 && split.SplitterDistance < 120) split.SplitterDistance = (int)(split.Height * 0.52); } catch { } };
            return p;
        }

        private Panel BuildStartup()
        {
            var p = new Panel { BackColor = LS.Theme.Panel };
            foreach (var c in new[] { Tuple.Create("Name", 200), Tuple.Create("Status", 70), Tuple.Create("Memory now", 100), Tuple.Create("Last used", 120), Tuple.Create("Where", 170), Tuple.Create("Command", 520) })
                _startup.Columns.Add(c.Item1, LS.Theme.S(c.Item2), c.Item1 == "Memory now" ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            _startup.Dock = DockStyle.Fill;
            var info = new Label
            {
                Dock = DockStyle.Top, Height = LS.Theme.S(44), Padding = new Padding(LS.Theme.S(2), LS.Theme.S(8), LS.Theme.S(10), 0), ForeColor = LS.Theme.TextDim, Font = LS.Theme.Ui, BackColor = LS.Theme.Panel,
                Text = "Programs that start when you sign in. Turning one off works exactly like Task Manager's Startup tab: the entry is kept, just switched off, so you can turn it back on here or in Task Manager."
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = LS.Theme.S(44), Padding = new Padding(0, LS.Theme.S(6), 0, 0), BackColor = LS.Theme.Panel };
            var off = Ui.Btn("Turn off"); var on = Ui.Btn("Turn on"); var loc = Ui.Btn("Open file location"); var refresh = Ui.Btn("Refresh");
            off.Click += (s, e) => StartupToggle(false);
            on.Click += (s, e) => StartupToggle(true);
            loc.Click += (s, e) => { var it = SelStartup(); if (it != null) MemActions.OpenLocation(it.ExePath); };
            refresh.Click += (s, e) => { if (_mon != null) { _mon.RefreshStartup(); Analyze(); } };
            bar.Controls.AddRange(new Control[] { off, on, loc, refresh });
            foreach (Control b in bar.Controls) b.Margin = new Padding(0, 0, LS.Theme.S(8), 0);
            _startup.SelectedIndexChanged += (s, e) => { var it = SelStartup(); off.Enabled = it != null && it.Enabled; on.Enabled = it != null && !it.Enabled; loc.Enabled = it != null; };
            off.Enabled = on.Enabled = loc.Enabled = false;
            p.Controls.Add(_startup); p.Controls.Add(info); p.Controls.Add(bar);
            return p;
        }

        private Panel BuildDrivers()
        {
            var p = new Panel { BackColor = LS.Theme.Panel };
            foreach (var c in new[] { Tuple.Create("Pool tag", 80), Tuple.Create("Kind", 90), Tuple.Create("Now", 90), Tuple.Create("At start", 90), Tuple.Create("Trend", 100), Tuple.Create("Driver file(s) using this tag", 620) })
                _pool.Columns.Add(c.Item1, LS.Theme.S(c.Item2), c.Item1 == "Now" || c.Item1 == "At start" || c.Item1 == "Trend" ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            _pool.MultiSelect = true;
            _pool.Dock = DockStyle.Fill;
            var find = Ui.Btn("Find driver for selected tags"); var dev = Ui.Btn("Open Device Manager");
            find.Click += (s, e) => FindDrivers(_pool.SelectedItems.Cast<ListViewItem>().Where(i => i.Tag is PoolTagTrend).Select(i => ((PoolTagTrend)i.Tag).Tag).ToList());
            dev.Click += (s, e) => MemActions.OpenDeviceManager();
            find.Margin = new Padding(0, 0, LS.Theme.S(8), 0);
            _poolButtons.Controls.AddRange(new Control[] { find, dev });
            p.Controls.Add(_pool); p.Controls.Add(_poolInfo); p.Controls.Add(_poolButtons);
            return p;
        }

        // ================================================================== sessions
        public void StartTracking(bool continueLast)
        {
            if (MemMonitor.IsMono) { UpdateStatus(); return; }
            if (DemoKey != null) return;
            StopTracking();
            if (!AcquireStandaloneGuard())
            {
                UpdateStatus();
                LS.DarkDialog.Info(this, "MemScope is still running", "The separate MemScope app is open, and both can't record the same session at once. Exit MemScope from its tray icon (\"Stop tracking and exit\"), then press Start tracking here. Its session carries on in AllScope.");
                return;
            }
            MemSession s = null; string folder = null;
            if (continueLast)
            {
                string last = MemSettings.Get("last_session");
                if (!string.IsNullOrEmpty(last) && Directory.Exists(last))
                {
                    try
                    {
                        var loaded = MemIO.Load(last);
                        long boot = TimeUtil.NowMs() - (long)GetTickCount64();
                        if (loaded.Sys.Count > 0 && loaded.Sys[loaded.Sys.Count - 1].TimeMs > boot) { s = loaded; folder = last; }
                    }
                    catch (Exception ex) { LS.Log.Write("Couldn't continue the memory session: " + ex.Message); }
                }
            }
            if (s == null)
            {
                s = MemMonitor.NewSession();
                folder = Path.Combine(MemIO.DefaultRoot(), DateTime.Now.ToString("yyyy-MM-dd HHmm"));
                int n = 2; while (Directory.Exists(folder)) folder = Path.Combine(MemIO.DefaultRoot(), DateTime.Now.ToString("yyyy-MM-dd HHmm") + " (" + n++ + ")");
            }
            _session = s;
            try { _mon = new MemMonitor(s, folder); }
            catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't create the session folder", ex.Message); return; }
            MemSettings.Set("last_session", folder);
            int seen = 0;
            _mon.Sampled += () =>
            {
                int c = Interlocked.Increment(ref seen);
                // re-check after every sample (every 15 s), so an app you close drops off the list right away
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        OnSample();
                        if (_checkState == 1) _checkState = 2;   // the fresh sample "Check again" asked for
                        if (c >= 2 || _checkState == 2) Analyze();
                    }));
                }
                catch { }
            };
            _mon.Start();
            ShowSession();
            if (s.Sys.Count > 0) Analyze();
            UpdateStatus();
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern ulong GetTickCount64();

        public void StopTracking()
        {
            if (_mon == null) return;
            var m = _mon; _mon = null;
            try { m.Dispose(); } catch { }
            UpdateStatus();
        }

        public void LoadExample(string key)
        {
            StopTracking();
            var sc = MemScenarios.Find(key);
            _session = MemScenarios.Generate(key, 1);
            _session.IsExample = true;
            _session.ExampleDescription = sc.Description;
            _session.Name = "Example: " + sc.Title;
            ShowSession();
            Analyze(sync: true);
        }

        private void OpenSession()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick a memory session folder (Documents\\MemScope\\Sessions\\…)", SelectedPath = MemIO.DefaultRoot() })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!File.Exists(Path.Combine(d.SelectedPath, "system.csv"))) { LS.DarkDialog.Info(this, "Not a memory session", "That folder has no system.csv, so it isn't a MemScope session."); return; }
                try
                {
                    var s = MemIO.Load(d.SelectedPath);
                    StopTracking();
                    _session = s;
                    ShowSession();
                    Analyze(sync: true);
                }
                catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't open it", ex.Message); }
            }
        }

        private void ShowSession()
        {
            _an = null; _selGroup = null;
            _graph.SetSystem(_session);
            _tiles.Set(_session, null, _mon);
            _apps.Items.Clear(); _startup.Items.Clear(); _pool.Items.Clear(); _report.Clear(); _report.Tag = null;
            _appGraph.SetSeries(null, null, "", "");
            ClearCards("Analyzing…");
            UpdateStatus();
        }

        private void OnSample()
        {
            if (_session == null) return;
            if (!Visible) return;   // hidden or in the tray: just keep collecting
            _graph.SetSystem(_session);
            _tiles.Set(_session, _an, _mon);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && _session != null) { _graph.SetSystem(_session); _tiles.Set(_session, _an, _mon); LayoutCards(); }
        }

        // ================================================================== analysis
        public void Analyze(bool sync = false)
        {
            var s = _session;
            if (s == null) return;
            if (_analyzing) { _analyzeAgain = true; return; }
            _analyzing = true; _lastAnalysis = DateTime.UtcNow;
            bool forCheck = _checkState == 2;
            Action work = () =>
            {
                MemAnalysis a = null; Exception err = null;
                try { a = MemAnalyzer.Analyze(s); } catch (Exception ex) { err = ex; }
                Action ui = () =>
                {
                    _analyzing = false;
                    if (err != null) { ClearCards("Analysis failed: " + err.Message); LS.Log.Write("Memory analysis failed: " + err); return; }
                    if (s != _session) return;
                    _an = a; ShowAnalysis();
                    if (forCheck && _checkState == 2) CheckAnalyzed();
                    Analyzed?.Invoke();
                    if (_analyzeAgain) { _analyzeAgain = false; Analyze(); }
                };
                if (sync || !IsHandleCreated) ui(); else try { BeginInvoke(ui); } catch { }
            };
            if (sync) work(); else Task.Run(work);
        }

        private void ShowAnalysis()
        {
            var a = _an;
            if (a == null) return;
            _tiles.Set(_session, a, _mon);
            BuildCards();
            FillApps();
            FillStartup();
            FillPool();
            ReportView.Render(_report, MemReport.Build(a));
            int n = CleanupForm.Propose(a).Count(p => p.Checked);
            _btnClean.Text = n > 0 ? "Clean up (" + n + ")…" : "Clean up…";
            UpdateStatus();
            if (_mon != null && a.HasPoolTags)
            {
                var want = a.PoolTags.Where(p => p.SlopeMBh >= 10 && string.IsNullOrEmpty(p.Drivers)).Select(p => p.Tag).Take(8).ToList();
                if (want.Count > 0) _mon.ResolveDriversAsync(want, () => { try { BeginInvoke((Action)(() => Analyze())); } catch { } });
            }
        }

        // ================================================================== overview cards
        private readonly List<Control> _cardList = new List<Control>();
        private string _cardsSig = "";

        // Old cards are disposed, never just removed: this runs for days and must not leak window handles itself.
        private static void DisposeChildren(Control parent)
        {
            var old = parent.Controls.Cast<Control>().ToList();
            parent.Controls.Clear();
            foreach (var c in old) c.Dispose();
        }

        private void ClearCards(string text)
        {
            _cardsSig = "";
            DisposeChildren(_cards); _cardList.Clear();
            var l = new Label { Text = text, AutoSize = true, Location = new Point(LS.Theme.S(4), LS.Theme.S(6)), ForeColor = LS.Theme.TextDim, Font = LS.Theme.Ui, BackColor = LS.Theme.Panel };
            _cards.Controls.Add(l); _cardList.Add(l);
        }

        private void BuildCards()
        {
            var a = _an;
            var fs = a.Findings.Where(f => _search.Matches(f.Title, f.Detail, f.Group, f.Tag)).OrderBy(f => f.Sev).ThenByDescending(f => f.Bytes).ToList();
            // Same findings as before (only their numbers moved, which happens every 15 s)? Update the text in
            // place, so the list doesn't rebuild and jump back to the top while you're scrolling it.
            string sig = a.EnoughForTrends + "|" + _search.Query + "|" + string.Join("|", fs.Select(f => f.Kind + ":" + f.Sev + ":" + f.Group + ":" + f.Tag + ":" + (f.Instance != null ? f.Instance.Index : -1) + ":" + string.Join(",", f.Actions)));
            if (sig == _cardsSig && _cardList.Count > 0)
            {
                bool changed = false;
                foreach (var c in _cardList.OfType<FindingCard>()) changed |= c.Rebind(fs, a.Groups);
                if (changed) LayoutCards();
                return;
            }
            _cards.SuspendLayout();
            DisposeChildren(_cards); _cardList.Clear();
            _cardsSig = sig;
            if (!a.EnoughForTrends)
            {
                var c = new InfoCard("Leak detection needs time", "Leaks only show up as steady growth over hours, so AllScope needs at least 90 minutes of data before it calls anything a leak (you have " + TimeUtil.Duration(a.Seconds) + "). Leave it running in the tray, ideally through a normal day of use. Idle apps and oversized apps are already checked.", Theme.Accent);
                _cards.Controls.Add(c); _cardList.Add(c);
            }
            for (int i = 0; i < fs.Count; i++)
            {
                var f = fs[i];
                var card = new FindingCard(f, a.Groups.FirstOrDefault(g => g.Group == f.Group), i);
                card.ActionClicked += (k, fi, g) => DoAction(k, g, fi);
                _cards.Controls.Add(card); _cardList.Add(card);
            }
            if (fs.Count == 0) { ClearCards(_search.Query.Length > 0 ? "Nothing here matches \"" + _search.Query + "\"." : "Nothing to report yet."); _cardsSig = sig; }
            _cards.ResumeLayout();
            LayoutCards();

        }

        private void LayoutCards()
        {
            int w = Math.Max(LS.Theme.S(300), _cards.ContentWidth);
            foreach (var c in _cardList)
            {
                if (c is Label) continue;
                var card = (CardBase)c;
                card.Width = w;
                card.Relayout();
            }
            PlaceCards();
        }

        /// <summary>Positions the cards for the current scroll offset (scrolling only moves them).</summary>
        private void PlaceCards()
        {
            int y = 0;
            _cards.SuspendLayout();
            foreach (var c in _cardList)
            {
                if (c is Label) { y = c.Bottom + _cards.Offset + LS.Theme.S(8); continue; }
                c.Location = new Point(0, y - _cards.Offset);
                y += c.Height + LS.Theme.S(8);
            }
            _cards.ResumeLayout(false);
            _cards.SetContentHeight(y);
        }

        // ================================================================== apps tab
        private void FillApps()
        {
            var a = _an; if (a == null) return;
            var groups = a.Groups.Where(g => g.Running || g.PeakPrivate >= 50L << 20 || g.Findings.Count > 0 || _search.Query.Length > 0)
                .Where(g => _search.Matches(g.Display, g.Group, g.Path, KindName(g.Category), g.Startup != null ? g.Startup.Name : null)).ToList();
            Func<AppGroup, IComparable> key;
            switch (_appSortCol)
            {
                case 0: key = g => g.Display; break;
                case 1: key = g => g.Category.ToString(); break;
                case 3: key = g => g.NowWs; break;
                case 4: key = g => g.PeakPrivate; break;
                case 5: key = g => TrendText(g, a).Length > 0 ? g.SlopeMBh : -1e9; break;
                case 6: key = g => g.NowHandles; break;
                case 7: key = g => g.NowGdi; break;
                case 8: key = g => g.LastForegroundMs; break;
                case 9: key = g => g.Startup != null && g.Startup.Enabled ? 1 : 0; break;
                case 10: key = g => g.Findings.Count == 0 ? 9 : (int)g.Findings.Min(f => f.Sev); break;
                default: key = g => g.Running ? g.NowPrivate : -1; break;
            }
            groups = (_appSortDesc ? groups.OrderByDescending(key) : groups.OrderBy(key)).ToList();
            long now = a.ToMs;
            if (_selGroup == null && groups.Count > 0)
            {
                // start on the app that most needs a look
                var first = groups.Where(g => g.Findings.Any(f => f.Sev <= Severity.Low)).OrderBy(g => g.Findings.Min(f => (int)f.Sev)).FirstOrDefault() ?? groups[0];
                _selGroup = first.Group;
            }
            _apps.BeginUpdate();
            _apps.Items.Clear();
            ListViewItem sel = null;
            foreach (var g in groups)
            {
                var top = g.Findings.OrderBy(f => f.Sev).FirstOrDefault();
                var it = new ListViewItem(new[]
                {
                    g.Display + (g.NowCount > 1 ? "  (" + g.NowCount + ")" : ""),
                    KindName(g.Category),
                    g.Running ? TimeUtil.Bytes(g.NowPrivate) : "not running",
                    g.Running ? TimeUtil.Bytes(g.NowWs) : "",
                    TimeUtil.Bytes(g.PeakPrivate),
                    TrendText(g, a),
                    g.NowHandles > 0 ? g.NowHandles.ToString("N0") : "",
                    g.NowGdi > 0 ? g.NowGdi.ToString("N0") : "",
                    LastUsed(g, now),
                    g.Startup == null ? "" : g.Startup.Enabled ? "Yes" : "Turned off",
                    top == null ? "" : NoteFor(top)
                }) { Tag = g, UseItemStyleForSubItems = false };
                foreach (ListViewItem.ListViewSubItem si in it.SubItems) si.ForeColor = g.Running ? LS.Theme.Text : LS.Theme.TextFaint;
                if (top != null && top.Sev <= Severity.Medium) it.SubItems[10].ForeColor = Theme.Sev(top.Sev);
                if (g.IsSystem) it.SubItems[1].ForeColor = LS.Theme.TextFaint;
                if (TrendText(g, a).Length > 0) it.SubItems[5].ForeColor = LS.Theme.Warn;
                _apps.Items.Add(it);
                if (g.Group == _selGroup) sel = it;
            }
            _apps.EndUpdate();
            _apps.StretchLast();
            if (sel != null) { sel.Selected = true; if (sel.Index > 0) sel.EnsureVisible(); }
            ShowApp();
        }

        private static string TrendText(AppGroup g, MemAnalysis a)
        {
            if (!g.Running || g.TrackedSec < 3600 || g.TrackedSec < 0.6 * a.Seconds || g.SlopeMBh < 5 || g.Rho < 0.6) return "";
            return "+" + Math.Round(g.SlopeMBh) + " MB/h";
        }

        public static string KindName(AppCategory c)
        {
            switch (c)
            {
                case AppCategory.System: return "Windows";
                case AppCategory.Security: return "Security";
                case AppCategory.Launcher: return "Game launcher";
                case AppCategory.Peripheral: return "Device app";
                case AppCategory.CloudSync: return "Cloud sync";
                case AppCategory.GpuTool: return "GPU tool";
                case AppCategory.VirtualMachine: return "Virtual machine";
                case AppCategory.Dev: return "Developer";
                case AppCategory.WebView: return "Web view";
                case AppCategory.Unknown: return "App";
                default: return c.ToString();
            }
        }

        private static string NoteFor(Finding f)
        {
            switch (f.Kind)
            {
                case FindingKind.MemoryLeak: return "Leaking memory (" + Math.Round(f.RateMBh) + " MB/h)";
                case FindingKind.HandleLeak: return "Leaking handles";
                case FindingKind.GdiLeak: return "Leaking GDI objects";
                case FindingKind.IdleBackground: return "Idle in the background";
                case FindingKind.Hog: return "Much bigger than usual";
                case FindingKind.UsageGrowth: return "Grew while you used it (normal)";
                case FindingKind.CacheNormal: return "Grew then levelled off (cache)";
                default: return f.Title;
            }
        }

        private string LastUsed(AppGroup g, long now)
        {
            if (g.IsSystem) return "";
            if (g.ForegroundSamples == 0) return g.EverWindow ? "not this session" : "never";
            long ago = now - g.LastForegroundMs;
            return ago < 120000 ? "now" : TimeUtil.Duration(ago / 1000.0) + " ago";
        }

        private void ShowApp()
        {
            DisposeChildren(_appButtons);
            var g = _an?.Groups.FirstOrDefault(x => x.Group == _selGroup);
            if (g == null) { _appInfo.Text = ""; _appGraph.SetSeries(null, null, "", ""); return; }
            string note = g.TrackedSec >= 3600 && g.SlopeMBh >= 5 ? "+" + Math.Round(g.SlopeMBh) + " MB/hour" : "";
            _appGraph.SetSeries(_session, g.Series, g.Display + " – private memory", note);
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(g.Path)) parts.Add(g.Path);
            if (!string.IsNullOrEmpty(g.Services)) parts.Add("Service(s): " + g.Services);
            if (g.Startup != null) parts.Add("Starts with Windows via " + g.Startup.Source + (g.Startup.Enabled ? "" : " (turned off)"));
            string net = NetworkNoteFor != null && !_session.IsExample ? SafeNet(g) : null;
            if (!string.IsNullOrEmpty(net)) parts.Add(net);
            string adv = KnownApps.Advice(g.Category, g.Group);
            _appInfo.Text = string.Join("   ·   ", parts) + (string.IsNullOrEmpty(adv) ? "" : "\n" + adv);
            var kinds = new List<ActionKind>();
            if (g.Category == AppCategory.VirtualMachine && g.Group.Contains("vmmem")) kinds.Add(ActionKind.WslShutdown);
            else if (!g.IsSystem) kinds.AddRange(new[] { ActionKind.CloseApp, ActionKind.EndProcess, ActionKind.RestartApp, ActionKind.TrimMemory });
            else if (g.Group == "explorer") kinds.Add(ActionKind.RestartApp);
            if (!string.IsNullOrEmpty(g.Services)) kinds.Add(ActionKind.RestartService);
            if (g.Startup != null && g.Startup.Enabled) kinds.Add(ActionKind.DisableStartup);
            if (g.Category == AppCategory.Browser) kinds.Add(ActionKind.BrowserTaskManager);
            if (!string.IsNullOrEmpty(g.Path)) kinds.Add(ActionKind.OpenLocation);
            var topF = g.Findings.Where(x => x.Sev <= Severity.Low).OrderBy(x => x.Sev).FirstOrDefault();
            ActionKind? primary = topF != null ? topF.Actions.Where(MemActions.NeedsConfirm).Select(x => (ActionKind?)x).FirstOrDefault() : null;
            foreach (var k in kinds)
            {
                var b = Ui.Btn(FindingCard.Label(k), primary == k);
                b.Margin = new Padding(0, 0, LS.Theme.S(8), 0);
                var kk = k; var f = g.Findings.FirstOrDefault(x => x.Actions.Contains(kk));
                b.Click += (s, e) => DoAction(kk, g, f);
                b.Enabled = g.Running || k == ActionKind.DisableStartup || k == ActionKind.OpenLocation || k == ActionKind.BrowserTaskManager;
                _appButtons.Controls.Add(b);
            }
            if (g.IsSystem && kinds.Count <= 1) _appButtons.Controls.Add(new Label { Text = "Part of Windows or your security software: AllScope only reports on it.", AutoSize = true, ForeColor = LS.Theme.TextDim, Padding = new Padding(4, 8, 0, 0) });
        }

        private string SafeNet(AppGroup g) { try { return NetworkNoteFor(g.Group); } catch { return null; } }

        // ================================================================== startup tab
        private void FillStartup()
        {
            var items = _session.StartupSnapshot();
            var a = _an;
            _startup.BeginUpdate(); _startup.Items.Clear();
            foreach (var it in items.OrderBy(i => i.Enabled ? 0 : 1).ThenBy(i => i.Name))
            {
                if (!_search.Matches(it.Name, it.Source, it.Command, it.ExePath)) continue;
                var g = a?.Groups.FirstOrDefault(x => x.Startup == it) ?? a?.Groups.FirstOrDefault(x => x.Startup != null && x.Startup.Name == it.Name && x.Startup.Source == it.Source);
                var li = new ListViewItem(new[]
                {
                    it.Name, it.Enabled ? "On" : "Off",
                    g != null && g.Running ? TimeUtil.Bytes(g.NowPrivate) : "",
                    g != null ? LastUsed(g, a.ToMs) : "",
                    it.Source, it.Command
                }) { Tag = it, UseItemStyleForSubItems = false };
                foreach (ListViewItem.ListViewSubItem si in li.SubItems) si.ForeColor = it.Enabled ? LS.Theme.Text : LS.Theme.TextFaint;
                li.SubItems[1].ForeColor = it.Enabled ? Theme.Good : LS.Theme.TextFaint;
                _startup.Items.Add(li);
            }
            if (items.Count == 0) _startup.Items.Add(new ListViewItem(_session.IsExample ? "(examples include only the startup entries that matter to them)" : "(no startup entries found)") { ForeColor = LS.Theme.TextDim });
            _startup.EndUpdate();
            _startup.StretchLast();
        }

        /// <summary>Screenshots / links from elsewhere: open a page with a search filled in.</summary>
        public void SetSearch(int page, string q) { _tabs.Selected = page; _search.Query = q; }

        private void ApplySearch()
        {
            if (_an == null) return;
            BuildCards();
            FillApps();
            if (_session != null) FillStartup();
            FillPool();
        }

        private StartupItem SelStartup() { return _startup.SelectedItems.Count > 0 ? _startup.SelectedItems[0].Tag as StartupItem : null; }

        private void StartupToggle(bool enable)
        {
            var it = SelStartup(); if (it == null) return;
            if (_session.IsExample) { LS.DarkDialog.Info(this, "Example session", "This is an example session, so nothing on your PC is changed."); return; }
            var g = _an?.Groups.FirstOrDefault(x => x.Startup == it) ?? new AppGroup { Group = it.Name, Display = it.Name, Startup = it };
            if (!enable)
            {
                var p = MemActions.Plan(ActionKind.DisableStartup, g, null, _session);
                p.Startup = it;
                using (var d = new ConfirmForm(p)) if (d.ShowDialog(this) != DialogResult.OK) return;
                RunPlans(new List<ActionPlan> { p });
                return;
            }
            var r = MemActions.SetStartup(it, true, _mon);
            if (r.AdminScript != null) RunAdmin(this, r.AdminTitle, r.AdminScript);
            else if (!r.Ok) LS.DarkDialog.Info(this, "Couldn't turn it on", r.Message);
            AfterChange();
        }

        // ================================================================== drivers tab
        private void FillPool()
        {
            var a = _an;
            bool live = _mon != null;
            string kernel = a.Latest.TotalPhys > 0 ? "Kernel memory now: paged pool " + TimeUtil.Bytes(a.Latest.PoolPaged) + ", non-paged pool " + TimeUtil.Bytes(a.Latest.PoolNonpaged) +
                (a.EnoughForTrends ? " (trend " + Fmt(a.PagedSlopeMBh) + " and " + Fmt(a.NonpagedSlopeMBh) + " MB/hour)." : ".") : "";
            if (!a.HasPoolTags)
                _poolInfo.Text = kernel + "\n" + (live && !_mon.PoolTagsAvailable ? "Windows didn't give out per-driver memory (pool tags) right now. Everything else works without it." : "No per-driver data in this session.");
            else
                _poolInfo.Text = kernel + "\nDrivers label their memory with 4-letter pool tags. A tag that only grows means that driver leaks; only a driver update (or a reboot) gives the memory back.";
            _pool.BeginUpdate(); _pool.Items.Clear();
            foreach (var p in a.PoolTags.Where(t => _search.Matches(t.Tag, t.Drivers)).Take(200))
            {
                var li = new ListViewItem(new[] { p.Tag, p.Nonpaged ? "Non-paged" : "Paged", TimeUtil.Bytes(p.Now), TimeUtil.Bytes(p.First), a.EnoughForTrends ? Fmt(p.SlopeMBh) + " MB/h" : "", p.Drivers ?? "" }) { Tag = p, UseItemStyleForSubItems = false };
                foreach (ListViewItem.ListViewSubItem si in li.SubItems) si.ForeColor = LS.Theme.Text;
                if (p.SlopeMBh >= 20 && a.EnoughForTrends) li.SubItems[4].ForeColor = Theme.Bad;
                _pool.Items.Add(li);
            }
            _pool.EndUpdate();
            _pool.StretchLast();
        }

        private static string Fmt(double mbh) { return Math.Abs(mbh) < 0.5 ? "0" : (mbh > 0 ? "+" : "") + Math.Round(mbh, Math.Abs(mbh) < 10 ? 1 : 0); }

        private void FindDrivers(List<string> tags)
        {
            if (tags == null || tags.Count == 0) { LS.DarkDialog.Info(this, "Pick a tag first", "Select one or more pool tags in the list first."); return; }
            if (_session.IsExample) { LS.DarkDialog.Info(this, "Example session", "On your PC this searches C:\\Windows\\System32\\drivers for the driver files that use these tags (like 'findstr /m /l TAG *.sys')."); return; }
            UseWaitCursor = true;
            var s = _session;
            Task.Run(() =>
            {
                Dictionary<string, string> res = null;
                try { res = DriverLookup.FindDrivers(tags); } catch { }
                if (res != null) lock (s.Sync) foreach (var kv in res) s.PoolTagDrivers[kv.Key] = kv.Value;
                try { if (!string.IsNullOrEmpty(s.FolderPath)) MemIO.WriteIni(s, Path.Combine(s.FolderPath, "session.ini")); } catch { }
                try { BeginInvoke((Action)(() => { UseWaitCursor = false; Analyze(); })); } catch { }
            });
        }

        // ================================================================== actions
        public void DoAction(ActionKind k, AppGroup g, Finding f)
        {
            switch (k)
            {
                case ActionKind.OpenLocation: MemActions.OpenLocation(g != null && !string.IsNullOrEmpty(g.Path) ? g.Path : g?.Startup?.ExePath); return;
                case ActionKind.OpenDeviceManager: MemActions.OpenDeviceManager(); return;
                case ActionKind.FindDriver: _tabs.Selected = 3; if (f != null && f.Tag != null) FindDrivers(new List<string> { f.Tag }); return;
                case ActionKind.BrowserTaskManager:
                    LS.DarkDialog.Info(this, "Which tab is it?", "Browsers hide which tab or extension is using memory inside one big group of processes. To see it:\n\n" +
                        "1. Switch to the browser and press Shift+Esc (Chrome, Edge, Brave). Firefox: open about:processes.\n" +
                        "2. Sort by Memory. A tab or extension that keeps climbing is the leak; close or disable it.\n" +
                        "3. Edge: Settings > System and performance > Efficiency (sleeping tabs). Chrome: Settings > Performance > Memory Saver.");
                    return;
            }
            if (g == null) return;
            var plan = MemActions.Plan(k, g, f, _session);
            using (var d = new ConfirmForm(plan)) if (d.ShowDialog(this) != DialogResult.OK) return;
            RunPlans(new List<ActionPlan> { plan });
        }

        public void ShowCleanup()
        {
            if (_an == null) { LS.DarkDialog.Info(this, "Not yet", "Give AllScope a minute to collect some memory data first."); return; }
            List<CleanupForm.Proposal> props;
            UseWaitCursor = true;
            try { props = CleanupForm.Propose(_an); } finally { UseWaitCursor = false; }
            using (var d = new CleanupForm(props, _session.IsExample))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Selected.Count == 0) return;
                RunPlans(d.Selected);
            }
        }

        private void RunPlans(List<ActionPlan> plans)
        {
            UseWaitCursor = true; Enabled = false;
            _status.Text = "Working…";
            var mon = _mon;
            Task.Run(() =>
            {
                var results = new List<KeyValuePair<string, ActionResult>>();
                foreach (var p in plans)
                {
                    ActionResult r;
                    try { r = MemActions.Execute(p, mon); } catch (Exception ex) { r = new ActionResult { Ok = false, Message = ex.Message }; }
                    results.Add(new KeyValuePair<string, ActionResult>(p.Title, r));
                }
                BeginInvoke((Action)(() =>
                {
                    UseWaitCursor = false; Enabled = true;
                    foreach (var r in results.Where(x => x.Value.AdminScript != null))
                    {
                        var o = RunAdmin(this, r.Value.AdminTitle, r.Value.AdminScript);
                        if (o == ScriptRunner.Outcome.Cancelled) { r.Value.Ok = false; r.Value.Message = "You said No to the Windows permission prompt, so nothing was changed."; }
                        else if (o == ScriptRunner.Outcome.Started && mon != null) mon.MarkAction(r.Key);
                    }
                    using (var d = new ResultsForm(results)) { d.Changed += AfterChange; d.ShowDialog(this); }
                    AfterChange();
                }));
            });
        }

        public static ScriptRunner.Outcome RunAdmin(IWin32Window owner, string title, string[] script)
        {
            string err;
            var o = ScriptRunner.Run(title, script, true, out err);
            if (o == ScriptRunner.Outcome.Failed) LS.DarkDialog.Info(owner, "Couldn't open PowerShell", err);
            return o;
        }

        private void AfterChange()
        {
            if (_mon != null)
            {
                // startup entries changed by an admin window take a moment
                var t = new System.Windows.Forms.Timer { Interval = 4000 };
                t.Tick += (s, e) => { t.Stop(); t.Dispose(); if (_mon != null) { _mon.RefreshStartup(); Analyze(); } };
                t.Start();
            }
            Analyze();
        }

        // ================================================================== save / status
        private void SaveReport()
        {
            if (_an == null) return;
            using (var d = new SaveFileDialog { Filter = "Text file|*.txt", FileName = "AllScope memory report " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, MemReport.ToPlainText(MemReport.Build(_an), "AllScope memory report")); }
                catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't save it", ex.Message); }
            }
        }

        private void UpdateStatus()
        {
            string t; Color c = LS.Theme.TextDim;
            if (_session == null)
                t = MemMonitor.IsMono ? "Live tracking needs Windows. Try an example (More)." : _blockedByStandalone ? "MemScope is open separately: exit it to track here" : "Not tracking";
            else if (_session.IsExample) { t = "EXAMPLE: " + _session.Name.Replace("Example: ", "") + "  ·  nothing on your PC is changed"; c = LS.Theme.Accent; }
            else
            {
                int n = _session.Sys.Count;
                double sec = n > 1 ? (_session.Sys[n - 1].TimeMs - _session.Sys[0].TimeMs) / 1000.0 : 0;
                bool on = Tracking;
                t = (on ? "● Tracking" : "Stopped") + "  ·  " + TimeUtil.Duration(sec) + " of data";
                c = on ? LS.Theme.Good : LS.Theme.TextDim;
            }
            if (_blockedByStandalone && _session == null) c = LS.Theme.Warn;
            if (_checkState != 0) { t = "Checking again: taking a fresh sample…"; c = LS.Theme.Accent; }
            else if (_checkNote != null && (DateTime.UtcNow - _checkNoteAt).TotalSeconds < 10) { t = "✓ " + _checkNote; c = LS.Theme.Good; }
            if (_status.Text != t) { _status.Text = t; _bar.Relayout(); }
            _status.ForeColor = c;
            bool tracking = Tracking;
            string bt = tracking ? "Stop tracking" : "Start tracking";
            if (_btnTrack.Text != bt) { _btnTrack.Text = bt; _btnTrack.Glyph = tracking ? "pause" : "dot"; _btnTrack.On = !tracking; _bar.Relayout(); }
            _btnTrack.Enabled = DemoKey == null && !MemMonitor.IsMono;
            _card.SetSubtitle(_session == null ? "Where your RAM goes, what leaks and what sits idle" : _session.IsExample ? (_session.ExampleDescription ?? "") : "Sample every 15 s  ·  " + Path.GetFileName(_session.FolderPath ?? ""));
        }

        /// <summary>One line for the tray tooltip.</summary>
        public string ShortSummary()
        {
            var x = Latest;
            if (x.TotalPhys <= 0) return null;
            return Math.Round(100.0 * x.InUse / x.TotalPhys) + "% RAM in use";
        }

        private const string HelpText =
            "AllScope samples memory every 15 seconds: overall RAM and committed memory, every app using more than 20 MB, handle and GDI counts, which app you're actually using, and driver memory by pool tag.\n\n" +
            "• Leak: memory that climbs steadily for hours and never levels off. Apps that grow while you use them, or grow and then flatten (caches), are not leaks. It needs 90 minutes of data before it calls anything a leak.\n" +
            "• Idle: background apps you never opened this session that still hold memory.\n" +
            "• Oversized: an app far bigger than that kind of app normally is.\n" +
            "• Low memory / paging: when RAM runs short, Windows reads pages back from disk; that's what causes stutter.\n\n" +
            "Nothing is changed without asking. Each action shows exactly what it will do first. Closing is like clicking X, turning off a startup entry works like Task Manager's Startup tab, and admin steps open a visible PowerShell window.\n\n" +
            "It never empties the standby list: cached memory is free memory with useful data in it, and throwing it away makes things slower, not faster.\n\n" +
            "Sessions are saved in Documents\\MemScope\\Sessions (the same place the separate MemScope used, so its history carries on).";
    }

    /// <summary>MemScope's small settings file (%APPDATA%\MemScope\settings.ini), kept so a running session carries over from the separate app.</summary>
    internal static class MemSettings
    {
        private static string PathFor() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MemScope", "settings.ini"); }
        public static string Get(string key)
        {
            try { foreach (var l in File.ReadAllLines(PathFor())) { int i = l.IndexOf('='); if (i > 0 && l.Substring(0, i) == key) return l.Substring(i + 1); } } catch { }
            return null;
        }
        public static void Set(string key, string value)
        {
            try
            {
                var p = PathFor(); Directory.CreateDirectory(Path.GetDirectoryName(p));
                var lines = File.Exists(p) ? File.ReadAllLines(p).Where(l => !l.StartsWith(key + "=")).ToList() : new List<string>();
                lines.Add(key + "=" + value);
                File.WriteAllLines(p, lines);
            }
            catch { }
        }
    }
}
