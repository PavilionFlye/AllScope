using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DropScope.Core;
using DropScope.Platform;
using LS = AllScope;

namespace DropScope.UI
{
    /// <summary>
    /// DropScope, as AllScope's Connection tab: pings every hop between this PC and the internet once a second and
    /// works out where drops and lag spikes start. Same engine, settings and session files as DropScope 1.1.1.
    /// </summary>
    internal sealed class ConnectionView : UserControl
    {
        public const string EngineVersion = "1.1.1";
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        // what the host (AllScope's main window) can plug in
        public string DemoKey;
        /// <summary>Which apps were using the network between two times (local ms since epoch, UTC-based like the session). One line per app.</summary>
        public Func<long, long, List<string>> NetworkAppsAt;
        /// <summary>A one-line note about memory pressure between two times, or null.</summary>
        public Func<long, long, string> MemoryNoteAt;
        /// <summary>Raised after each diagnosis and whenever monitoring starts or stops.</summary>
        public event Action StateChanged;

        private AppSettings _cfg;
        private readonly string _cfgPath = AppSettings.DefaultPath();
        private ProbeMonitor _mon;
        private SessionData _session;
        private AnalysisResult _result;
        private volatile bool _newData;
        private bool _analysisRunning;
        private DateTime _lastAutoAnalysis = DateTime.MinValue;
        private DateTime _lastStats = DateTime.MinValue;
        private Mutex _standaloneGuard;
        private bool _blockedByStandalone;
        private string _markNote;
        private DateTime _markNoteAt;

        // layout
        private readonly LS.Card _card = new LS.Card("CONNECTION");
        private readonly LS.ButtonRow _bar = new LS.ButtonRow();
        private readonly LS.PillTabs _tabs = new LS.PillTabs("Live Graph", "Diagnosis", "Fixes", "Windows Logs", "Download Speed");
        /// <summary>The "Download speed" page: AllScope fills it (the Steam/Epic download check).</summary>
        public readonly Panel ExtraPage = new Panel { BackColor = LS.Theme.Panel };
        private readonly Panel _pages = new Panel { Dock = DockStyle.Fill, BackColor = LS.Theme.Panel };
        private readonly List<Panel> _page = new List<Panel>();
        private LS.FlatButton _bStart, _bMark, _bSetup, _bDiag, _bLive, _bMore;
        private readonly List<LS.FlatButton> _rangeButtons = new List<LS.FlatButton>();
        private readonly Label _status = new Label { AutoSize = true, ForeColor = LS.Theme.TextDim, BackColor = Color.Transparent };

        // pages
        private readonly GraphPanel _graph = new GraphPanel();
        private readonly HScrollBar _scroll = new HScrollBar();
        private readonly DataGridView _stats = LS.DarkUi.NewGrid();
        private readonly RichTextBox _report = new RichTextBox();
        private readonly DataGridView _inc = LS.DarkUi.NewGrid();
        private readonly DataGridView _logs = LS.DarkUi.NewGrid();
        private readonly CheckBox _logNetOnly = new CheckBox(), _logHistory = new CheckBox(), _autoDiag = new CheckBox();
        private readonly Label _diagInfo = new Label();
        private readonly LS.DarkListView _fixList = new LS.DarkListView();
        private readonly Label _fxTitle = new Label(), _fxState = new Label(), _fxWhat = new Label(), _fxWhy = new Label(), _fxNote = new Label();
        private readonly TextBox _fxScript = new TextBox();
        private LS.DarkButton _fxRun, _fxUndo;
        private NicInfo _fxNic; private string _fxDns = "";
        private readonly System.Windows.Forms.Timer _ui = new System.Windows.Forms.Timer();
        private ContextMenuStrip _more;
        private readonly QuietBanner _banner = new QuietBanner();
        private volatile bool _quietDirty;
        private readonly HashSet<string> _bannerHidden = new HashSet<string>();
        private string _movedNote; private DateTime _movedAt;

        private sealed class FixItem { public FixDef Fix; public bool Recommended; }

        public ConnectionView()
        {
            _cfg = AppSettings.Load(_cfgPath);
            BackColor = LS.Theme.Bg;
            Font = LS.Theme.Ui;
            BuildLayout();
            _ui.Interval = 1000;
            _ui.Tick += (s, e) => UiTick();
            _ui.Start();
            UpdateButtons();
            LS.DarkUi.DarkScrollbars(this);
        }

        // ================================================================== public surface for AllScope
        public bool Monitoring { get { return _mon != null && _mon.Running; } }
        public bool SetupDone { get { return _cfg.SetupDone && _cfg.Targets.Count(t => t.Enabled) > 0; } }
        public AnalysisResult Result { get { return _result; } }
        public SessionData Session { get { return _session; } }
        public string LiveStatus { get { return _mon != null && _mon.Running ? _mon.LiveStatus ?? "" : ""; } }

        /// <summary>Latest round-trip time to the internet servers (median of them), or NaN.</summary>
        public float LatestInternetMs(out bool lost)
        {
            lost = false;
            var s = _session;
            if (s == null || s.TickCount == 0 || !Monitoring) return float.NaN;
            var row = s.Rtt[s.TickCount - 1];
            var vals = new List<float>(); int lostN = 0, n = 0;
            for (int k = 0; k < s.Targets.Count && k < row.Length; k++)
            {
                if (s.Targets[k].Role != TargetRole.Internet || float.IsNaN(row[k])) continue;
                n++;
                if (row[k] < 0) lostN++; else vals.Add(row[k]);
            }
            if (n > 0 && lostN * 2 > n) { lost = true; return float.NaN; }
            if (vals.Count == 0) return float.NaN;
            vals.Sort();
            return vals[vals.Count / 2];
        }

        /// <summary>The last <paramref name="n"/> seconds of the internet servers' median ping (NaN = no data, -1 = lost).</summary>
        public float[] RecentInternetMs(int n)
        {
            var s = _session;
            var res = new float[n];
            for (int i = 0; i < n; i++) res[i] = float.NaN;
            if (s == null || s.TickCount == 0) return res;
            int count = s.TickCount;
            var inet = Enumerable.Range(0, s.Targets.Count).Where(k => s.Targets[k].Role == TargetRole.Internet).ToArray();
            if (inet.Length == 0) return res;
            var vals = new List<float>();
            for (int j = 0; j < n; j++)
            {
                int i = count - n + j;
                if (i < 0) continue;
                var row = s.Rtt[i];
                vals.Clear(); int lost = 0, have = 0;
                foreach (int k in inet)
                {
                    if (k >= row.Length || float.IsNaN(row[k])) continue;
                    have++;
                    if (row[k] < 0) lost++; else vals.Add(row[k]);
                }
                if (have == 0) continue;
                if (lost * 2 > have) { res[j] = -1; continue; }
                vals.Sort();
                res[j] = vals.Count > 0 ? vals[vals.Count / 2] : float.NaN;
            }
            return res;
        }

        /// <summary>Called once the main window is up.</summary>
        public void Begin()
        {
            if (DemoKey != null) { LoadExample(DemoKey); return; }
            if (!AcquireStandaloneGuard()) return;
            if (SetupDone && _cfg.ResumeMonitoringOnLaunch) ContinueMonitoring();
        }

        /// <summary>Set by AllScope's "pick up where it left off" option.</summary>
        public bool ContinueSessions = true;
        public const double ContinueWithinHours = 12, ContinueSessionDays = 7;

        /// <summary>
        /// At start-up: carries on the last session when it was recorded recently with the same setup, so an update or
        /// restart doesn't throw away the history the diagnosis needs. Otherwise starts a new one.
        /// </summary>
        private void ContinueMonitoring()
        {
            string folder = _cfg.LastSessionFolder;
            if (!ContinueSessions || string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) { StartMonitoring(); return; }
            _report.Text = "Picking up the last session…";
            string nic = _cfg.AdapterId;
            Task.Run(() =>
            {
                SessionData s = null; string why = null;
                try
                {
                    s = SessionIO.Load(folder);
                    if (!ProbeMonitor.CanContinue(s, _cfg, nic, ContinueWithinHours, ContinueSessionDays, out why)) s = null;
                }
                catch (Exception ex) { why = ex.Message; s = null; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (Monitoring) return;
                        if (s == null) LS.Log.Write("Connection: starting a new session (" + why + ")");
                        StartMonitoring(s);
                    }));
                }
                catch { }
            });
        }

        public void Shutdown()
        {
            _ui.Stop();
            try { _mon?.Stop(); } catch { }
            try { if (DemoKey == null) _cfg.Save(_cfgPath); } catch { }
            try { _standaloneGuard?.Dispose(); } catch { }
        }

        public void SelectPage(int i) { _tabs.Selected = i; }

        // The standalone DropScope uses this name for "already running". Holding it means the two can't write the same session at once.
        private bool AcquireStandaloneGuard()
        {
            if (_standaloneGuard != null) return true;
            try
            {
                bool created;
                var m = new Mutex(true, "DropScope_SingleInstance_7c1f", out created);
                if (!created) { m.Dispose(); _blockedByStandalone = true; UpdateButtons(); return false; }
                _standaloneGuard = m;
                _blockedByStandalone = false;
                return true;
            }
            catch { return true; }
        }

        // ================================================================== layout
        private void BuildLayout()
        {
            SuspendLayout();
            _card.Dock = DockStyle.Fill;

            _bStart = new LS.FlatButton("Start Monitoring") { Glyph = "dot", OnColor = LS.Theme.Good };
            _bStart.Click += (s, e) => { if (Monitoring) StopMonitoring(); else StartMonitoring(); };
            _bMark = new LS.FlatButton("Mark a Drop") { Glyph = "dot", OnColor = LS.Theme.Accent, On = true };
            _bMark.Click += (s, e) => MarkDrop();
            _bSetup = new LS.FlatButton("Setup") { Glyph = "menu" };
            _bSetup.Click += (s, e) => OpenSetup();
            _bDiag = new LS.FlatButton("Diagnose Now") { Glyph = "doc" };
            _bDiag.Click += (s, e) => RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, true);
            _bar.AddLeft(_bStart); _bar.AddLeft(_bMark); _bar.AddLeft(_bSetup); _bar.AddLeft(_bDiag);
            _bar.AddLeft(_status);

            _bMore = new LS.FlatButton("More") { Glyph = "menu" };
            _bMore.Click += (s, e) => { BuildMoreMenu(); _more.Show(_bMore, new Point(0, _bMore.Height + LS.Theme.S(4))); };
            _bar.AddRight(_bMore);
            _bLive = new LS.FlatButton("Live") { Glyph = "dot", OnColor = LS.Theme.Good };
            _bLive.Click += (s, e) => _graph.ShowLast(_graph.LiveSpanMs);
            _bar.AddRight(_bLive);
            foreach (var r in new[] { Tuple.Create("All", 0L), Tuple.Create("24 h", 24 * 3600000L), Tuple.Create("12 h", 12 * 3600000L), Tuple.Create("2 h", 2 * 3600000L), Tuple.Create("30 min", 30 * 60000L), Tuple.Create("5 min", 5 * 60000L) })
            {
                var span = r.Item2;
                var b = new LS.FlatButton(r.Item1);
                b.Click += (s, e) => { if (span == 0) { _graph.LiveSpanMs = 0; _graph.FollowLive = true; _graph.ShowLast(0); } else _graph.ShowLast(span); };
                _rangeButtons.Add(b);
                _bar.AddRight(b);
            }

            var pillRow = new Panel { Dock = DockStyle.Top, Height = LS.Theme.S(40), BackColor = LS.Theme.Panel, Padding = new Padding(LS.Theme.S(12), LS.Theme.S(4), LS.Theme.S(12), LS.Theme.S(4)) };
            _tabs.Dock = DockStyle.Left; _tabs.Width = LS.Theme.S(660);
            pillRow.Controls.Add(_tabs);
            _tabs.SelectedChanged += (s, e) => ShowPage(_tabs.Selected);

            _page.Add(BuildGraphPage());
            _page.Add(BuildDiagnosisPage());
            _page.Add(BuildFixesPage());
            _page.Add(BuildLogsPage());
            _page.Add(ExtraPage);
            foreach (var p in _page) { p.Dock = DockStyle.Fill; p.Visible = false; _pages.Controls.Add(p); }
            _page[0].Visible = true;
            _page[0].Resize += (s, e) => SizeStats();
            _pages.Padding = new Padding(LS.Theme.S(10), 0, LS.Theme.S(10), LS.Theme.S(2));

            _bar.Dock = DockStyle.Top;
            _card.Controls.Add(_pages);
            _card.Controls.Add(pillRow);
            _card.Controls.Add(_bar);
            Controls.Add(_card);
            ResumeLayout(true);
        }

        public void ShowExtraPage() { _tabs.Selected = _page.Count - 1; }

        private void ShowPage(int i)
        {
            for (int k = 0; k < _page.Count; k++) _page[k].Visible = k == i;
            bool graph = i == 0;
            foreach (var b in _rangeButtons) b.Visible = graph;
            _bLive.Visible = graph;
            _bar.Relayout();
            if (i == 0) { _graph.OnNewData(); UpdateStats(true); }
            if (i == 2) RefreshFixes();
        }

        private Panel BuildGraphPage()
        {
            var p = new Panel { BackColor = LS.Theme.Panel };
            _graph.Dock = DockStyle.Fill;
            _graph.ViewChanged += () => SyncScroll();
            _graph.EpisodeClicked += ep => ShowIncident(ep);
            var cm = LS.DarkMenus.New();
            cm.Items.Add(LS.DarkMenus.Item("Diagnose Just This Visible Range", () => RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity, FromMs = _graph.ViewStart, ToMs = _graph.ViewEnd }, true)));
            cm.Items.Add(LS.DarkMenus.Item("Diagnose the Whole Session", () => RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, true)));
            cm.Items.Add(new ToolStripSeparator());
            cm.Items.Add(LS.DarkMenus.Item("Zoom Out", () => _graph.ZoomOut()));
            cm.Items.Add(LS.DarkMenus.Item("Show Whole Session", () => { _graph.FollowLive = false; _graph.ShowAll(); }));
            cm.Items.Add(LS.DarkMenus.Item("Follow Live", () => _graph.ShowLast(_graph.LiveSpanMs > 0 ? _graph.LiveSpanMs : 30 * 60000L)));
            _graph.ContextMenuStrip = cm;
            _scroll.Dock = DockStyle.Bottom;
            _scroll.Scroll += (s, e) => OnScroll();
            _stats.Dock = DockStyle.Bottom;
            _stats.Height = LS.Theme.S(170);
            foreach (var c in new[] { "Target", "Role", "Address", "Now", "Median", "95th pct", "Worst", "Loss %", "Slow replies", "Problem time" }) _stats.Columns.Add(c.Replace(" ", ""), c);
            _stats.Columns[0].FillWeight = 180; _stats.Columns[2].FillWeight = 120; _stats.Columns[9].FillWeight = 140;
            var hint = new Label
            {
                Dock = DockStyle.Bottom, Height = LS.Theme.S(26), ForeColor = LS.Theme.TextFaint, Font = LS.Theme.UiSmall, Padding = new Padding(LS.Theme.S(4), LS.Theme.S(6), 0, 0),
                Text = "Wheel = zoom · drag = zoom to selection · Shift+wheel / Ctrl+drag = pan · double-click = zoom out · click a colored band = incident details · right-click = diagnose this range"
            };
            var gap = new Panel { Dock = DockStyle.Bottom, Height = LS.Theme.S(6), BackColor = LS.Theme.Panel };
            _banner.Dock = DockStyle.Top; _banner.Visible = false;
            _banner.FindClicked += () => FindQuietHopAgain();
            _banner.HideClicked += () => { if (_banner.Key != null) _bannerHidden.Add(_banner.Key); _movedNote = null; UpdateBanner(); };
            p.Controls.Add(_graph);
            p.Controls.Add(_banner);
            p.Controls.Add(_scroll);
            p.Controls.Add(hint);
            p.Controls.Add(gap);
            p.Controls.Add(_stats);
            return p;
        }

        private Panel BuildDiagnosisPage()
        {
            var p = new Panel { BackColor = LS.Theme.Panel };
            var top = new LS.ButtonRow { Dock = DockStyle.Top, Padding = new Padding(0, LS.Theme.S(2), 0, LS.Theme.S(4)) };
            var bRun = new LS.FlatButton("Run Diagnosis Now") { Glyph = "doc", On = true };
            bRun.Click += (s, e) => RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, true);
            _autoDiag.Text = "Refresh automatically while monitoring (every 2 min)";
            _autoDiag.Checked = true; _autoDiag.AutoSize = true; _autoDiag.ForeColor = LS.Theme.TextDim; _autoDiag.BackColor = LS.Theme.Panel;
            _diagInfo.AutoSize = true; _diagInfo.ForeColor = LS.Theme.TextFaint; _diagInfo.BackColor = LS.Theme.Panel;
            top.AddLeft(bRun); top.AddLeft(_autoDiag); top.AddRight(_diagInfo);
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = LS.Theme.Border, SplitterWidth = LS.Theme.S(6) };
            split.Panel1.BackColor = LS.Theme.Panel; split.Panel2.BackColor = LS.Theme.Panel;
            _report.Dock = DockStyle.Fill; _report.ReadOnly = true; _report.BorderStyle = BorderStyle.None; _report.BackColor = LS.DarkUi.Field; _report.ForeColor = LS.Theme.Text; _report.DetectUrls = false;
            _report.Text = "Run the diagnosis (or let it refresh automatically while monitoring)."; _report.Tag = null;
            var reportHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(LS.Theme.S(14), LS.Theme.S(10), LS.Theme.S(10), LS.Theme.S(6)), BackColor = LS.DarkUi.Field };
            reportHost.Controls.Add(_report);
            split.Panel1.Controls.Add(reportHost);
            _inc.Dock = DockStyle.Fill;
            foreach (var c in new[] { "Start", "Duration", "Where it started", "Worst", "Lost (s)", "Load before", "CPU", "Windows log", "You marked" }) _inc.Columns.Add(c.Replace(" ", ""), c);
            _inc.Columns[2].FillWeight = 260; _inc.Columns[7].FillWeight = 180; _inc.Columns[0].FillWeight = 140;
            _inc.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0 && _inc.Rows[e.RowIndex].Tag is Episode) JumpTo((Episode)_inc.Rows[e.RowIndex].Tag); };
            var incHead = new Label { Dock = DockStyle.Top, Height = LS.Theme.S(26), Text = "INCIDENTS  ·  double-click one to see it on the graph", Font = LS.Theme.TinyBold, ForeColor = LS.Theme.TextDim, Padding = new Padding(LS.Theme.S(2), LS.Theme.S(8), 0, 0), BackColor = LS.Theme.Panel };
            split.Panel2.Controls.Add(_inc);
            split.Panel2.Controls.Add(incHead);
            p.Controls.Add(split);
            p.Controls.Add(top);
            p.Layout += (s, e) => { try { if (split.Height > 300 && split.SplitterDistance < 100) split.SplitterDistance = (int)(split.Height * 0.62); } catch { } };
            return p;
        }

        private Panel BuildFixesPage()
        {
            var t = new Panel { BackColor = LS.Theme.Panel };
            var left = new Panel { Dock = DockStyle.Left, Width = LS.Theme.S(340), Padding = new Padding(0, LS.Theme.S(4), LS.Theme.S(10), LS.Theme.S(8)), BackColor = LS.Theme.Panel };
            var lh = new Label { Dock = DockStyle.Top, Height = LS.Theme.S(54), ForeColor = LS.Theme.TextDim, BackColor = LS.Theme.Panel, Text = "PC-side fixes. ★ = suggested by the current diagnosis. Router, backhaul and ISP problems need physical changes (see Diagnosis)." };
            _fixList.Dock = DockStyle.Fill;
            _fixList.Columns.Add("Fix", LS.Theme.S(320));
            _fixList.HeaderStyle = ColumnHeaderStyle.None;
            _fixList.SelectedIndexChanged += (s, e) => ShowFix();
            left.Controls.Add(_fixList); left.Controls.Add(lh);

            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(LS.Theme.S(12), LS.Theme.S(4), LS.Theme.S(4), LS.Theme.S(8)), BackColor = LS.Theme.Panel };
            _fxTitle.Dock = DockStyle.Top; _fxTitle.Height = LS.Theme.S(30); _fxTitle.Font = LS.Theme.Big; _fxTitle.ForeColor = LS.Theme.Text;
            _fxState.Dock = DockStyle.Top; _fxState.Height = LS.Theme.S(24); _fxState.Font = LS.Theme.UiBold;
            _fxWhat.Dock = DockStyle.Top; _fxWhat.Height = LS.Theme.S(46); _fxWhat.ForeColor = LS.Theme.Text;
            _fxWhy.Dock = DockStyle.Top; _fxWhy.Height = LS.Theme.S(52); _fxWhy.ForeColor = LS.Theme.TextDim;
            var runs = new Label { Dock = DockStyle.Top, Height = LS.Theme.S(22), Text = "EXACTLY WHAT RUNS (IN A NORMAL, VISIBLE POWERSHELL WINDOW)", Font = LS.Theme.TinyBold, ForeColor = LS.Theme.TextDim };
            _fxScript.Dock = DockStyle.Fill; _fxScript.Multiline = true; _fxScript.ReadOnly = true; _fxScript.ScrollBars = ScrollBars.Both; _fxScript.WordWrap = false;
            _fxScript.TabStop = false; _fxScript.Font = LS.Theme.Mono; _fxScript.BackColor = LS.DarkUi.Field; _fxScript.ForeColor = LS.Theme.Text; _fxScript.BorderStyle = BorderStyle.FixedSingle;
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = LS.Theme.S(46), Padding = new Padding(0, LS.Theme.S(8), 0, 0), BackColor = LS.Theme.Panel };
            _fxRun = new LS.DarkButton("Run as Administrator", true) { AutoSize = true, Margin = new Padding(0, 0, LS.Theme.S(8), 0) };
            _fxRun.Click += (s, e) => RunFix(false);
            _fxUndo = new LS.DarkButton("Undo") { AutoSize = true, Margin = new Padding(0, 0, LS.Theme.S(8), 0) };
            _fxUndo.Click += (s, e) => RunFix(true);
            var save = new LS.DarkButton("Save All Fixes as .ps1 Files...") { AutoSize = true, Margin = new Padding(0, 0, LS.Theme.S(8), 0) };
            save.Click += (s, e) => SaveFixScripts();
            var refresh = new LS.DarkButton("Re-Check Current Settings") { AutoSize = true, Margin = new Padding(0) };
            refresh.Click += (s, e) => RefreshFixes();
            buttons.Controls.AddRange(new Control[] { _fxRun, _fxUndo, save, refresh });
            _fxNote.Dock = DockStyle.Bottom; _fxNote.Height = LS.Theme.S(48); _fxNote.ForeColor = LS.Theme.TextFaint; _fxNote.Padding = new Padding(0, LS.Theme.S(6), 0, 0);
            _fxNote.Text = "No extra prompt: AllScope already runs as administrator. While monitoring, each change is marked on the timeline: the brief adapter restart it causes isn't counted as a fault, and the Diagnosis compares before vs. after.";
            right.Controls.Add(_fxScript); right.Controls.Add(_fxNote); right.Controls.Add(buttons);
            right.Controls.Add(runs); right.Controls.Add(_fxWhy); right.Controls.Add(_fxWhat); right.Controls.Add(_fxState); right.Controls.Add(_fxTitle);
            t.Controls.Add(right); t.Controls.Add(left);
            return t;
        }

        private Panel BuildLogsPage()
        {
            var t = new Panel { BackColor = LS.Theme.Panel };
            var lp = new LS.ButtonRow { Dock = DockStyle.Top, Padding = new Padding(0, LS.Theme.S(2), 0, LS.Theme.S(4)) };
            _logNetOnly.Text = "Network-relevant only"; _logNetOnly.Checked = true; _logNetOnly.AutoSize = true;
            _logHistory.Text = "Include the 30 days before monitoring"; _logHistory.Checked = true; _logHistory.AutoSize = true;
            foreach (var cb in new[] { _logNetOnly, _logHistory }) { cb.ForeColor = LS.Theme.TextDim; cb.BackColor = LS.Theme.Panel; }
            _logNetOnly.CheckedChanged += (s, e) => FillLogs();
            _logHistory.CheckedChanged += (s, e) => FillLogs();
            lp.AddLeft(_logNetOnly); lp.AddLeft(_logHistory);
            _logs.Dock = DockStyle.Fill;
            foreach (var c in new[] { "Time", "What it means", "Level", "Source", "ID", "Message" }) _logs.Columns.Add(c.Replace(" ", ""), c);
            _logs.Columns[5].FillWeight = 380; _logs.Columns[1].FillWeight = 170; _logs.Columns[0].FillWeight = 165; _logs.Columns[2].FillWeight = 70; _logs.Columns[4].FillWeight = 50;
            _logs.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                var ev = _logs.Rows[e.RowIndex].Tag as EventEntry;
                if (ev == null) return;
                if (!ev.Historical && _session != null) { _tabs.Selected = 0; _graph.ZoomTo(ev.TimeMs - 120000, ev.TimeMs + 120000); }
                else LS.DarkDialog.Info(this, ev.Provider + " " + ev.Id, ev.Message);
            };
            t.Controls.Add(_logs);
            t.Controls.Add(lp);
            return t;
        }

        private void BuildMoreMenu()
        {
            _more?.Dispose();
            _more = LS.DarkMenus.New();
            var ex = LS.DarkMenus.Sub("Examples: a simulated day of each problem");
            foreach (var sc in ScenarioGenerator.All.Where(x => x.ShowInMenu))
            {
                var key = sc.Key;
                var mi = LS.DarkMenus.Item(sc.Title, () => LoadExample(key));
                mi.ToolTipText = sc.Description;
                ex.DropDownItems.Add(mi);
            }
            _more.Items.Add(ex);
            _more.Items.Add(new ToolStripSeparator());
            _more.Items.Add(LS.DarkMenus.Item("Open a Saved Session...", OpenSession));
            _more.Items.Add(LS.DarkMenus.Item("Open the Data Folder", () => LS.UserShell.OpenFolder(_session != null && !string.IsNullOrEmpty(_session.FolderPath) ? _session.FolderPath : _cfg.EffectiveDataFolder)));
            _more.Items.Add(new ToolStripSeparator());
            var rep = LS.DarkMenus.Item("Export Diagnosis Report (.txt)...", ExportReport); rep.Enabled = _result != null; _more.Items.Add(rep);
            var inc = LS.DarkMenus.Item("Export Incidents (.csv)...", ExportIncidents); inc.Enabled = _result != null; _more.Items.Add(inc);
            _more.Items.Add(new ToolStripSeparator());
            _more.Items.Add(LS.DarkMenus.Item("How to Use the Connection Tab", ShowHelp));
            _more.Items.Add(LS.DarkMenus.Item("How the Diagnosis Works", ShowMethod));
        }

        // ================================================================== fixes
        private void RefreshFixes()
        {
            _fxNic = null; _fxDns = "";
            try
            {
                var ni = string.IsNullOrEmpty(_cfg.AdapterId) ? null : NetDiscovery.FindById(_cfg.AdapterId);
                if (ni != null) { _fxNic = NetDiscovery.ReadNicInfo(ni); _fxDns = NetDiscovery.FirstDnsServer(ni); }
            }
            catch { }
            var rec = Fixes.RecommendedFor(_result);
            string keep = _fixList.SelectedItems.Count > 0 ? ((FixItem)_fixList.SelectedItems[0].Tag).Fix.Key : null;
            _fixList.BeginUpdate();
            _fixList.Items.Clear();
            ListViewItem first = null, match = null;
            foreach (var f in Fixes.All.OrderByDescending(f => rec.Contains(f)))
            {
                bool r = rec.Contains(f);
                var it = new ListViewItem((r ? "★  " : "     ") + f.Title) { Tag = new FixItem { Fix = f, Recommended = r }, ForeColor = r ? LS.Theme.Warn : LS.Theme.Text };
                _fixList.Items.Add(it);
                if (first == null) first = it;
                if (f.Key == keep) match = it;
            }
            var sel = match ?? first;
            _fixList.EndUpdate();
            _fixList.StretchLast();
            if (sel != null) sel.Selected = true;
            ShowFix();
        }

        private FixItem SelectedFix { get { return _fixList.SelectedItems.Count > 0 ? _fixList.SelectedItems[0].Tag as FixItem : null; } }

        private void ShowFix()
        {
            var it = SelectedFix;
            if (it == null) return;
            var f = it.Fix;
            _fxTitle.Text = f.Title;
            string state = _fxNic != null ? f.State(_fxNic, _fxDns) : (string.IsNullOrEmpty(_cfg.AdapterId) ? "No adapter selected yet: open Setup first." : "Adapter not found right now.");
            _fxState.Text = (it.Recommended ? "Suggested by the diagnosis.  " : "") + state;
            _fxState.ForeColor = state.Contains("already done") ? LS.Theme.Good : it.Recommended ? LS.Theme.Warn : LS.Theme.Text;
            _fxWhat.Text = "What it does: " + f.What + (f.RestartsAdapter ? " Your connection drops for a few seconds." : "");
            _fxWhy.Text = "When it helps: " + f.Why;
            string desc = _fxNic != null ? _fxNic.Description : "";
            if (f.Url != null)
            {
                bool intel = desc.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0;
                _fxScript.Text = intel ? "Opens: " + f.Url : "Opens Device Manager. Your adapter (" + desc + ") isn't Intel: get its driver from the chipset maker or your motherboard/PC maker's support page.";
                _fxRun.Text = intel ? "Open the Download Page" : "Open Device Manager";
                _fxUndo.Visible = false;
            }
            else
            {
                _fxScript.Text = string.Join("\r\n", Fixes.AppScript(f, false, _cfg.AdapterId, desc));
                _fxScript.SelectionStart = 0; _fxScript.SelectionLength = 0;
                _fxRun.Text = f.NeedsAdmin ? "Run as Administrator" : "Run";
                _fxUndo.Visible = f.UndoBody != null;
                _fxUndo.Text = f.UndoTitle != null ? "Undo: " + f.UndoTitle : "Undo";
            }
            _fxRun.Enabled = DemoKey == null && (f.Url != null || !string.IsNullOrEmpty(_cfg.AdapterId)) && !(_session != null && _session.IsExample && f.Url == null);
            _fxUndo.Enabled = _fxRun.Enabled;
        }

        private void RunFix(bool undo)
        {
            var it = SelectedFix;
            if (it == null) return;
            var f = it.Fix;
            if (f.Url != null)
            {
                if (_fxRun.Text.StartsWith("Open the")) FixRunner.OpenUrl(f.Url);
                else { try { using (Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true })) { } } catch { } }
                return;
            }
            RunFixScript(f, undo);
        }

        /// <summary>Raised after a fix (or its undo) was started in PowerShell, so AllScope can list it with the other changes.</summary>
        public event Action<FixDef, bool> FixRan;

        /// <summary>Runs a fix's Undo from elsewhere (the Blocks &amp; changes tab). Returns an error, or null.</summary>
        public string UndoFix(string key)
        {
            var f = Fixes.All.FirstOrDefault(x => x.Key == key);
            if (f == null || f.UndoBody == null) return "That change has no undo.";
            if (string.IsNullOrEmpty(_cfg.AdapterId)) return "No network adapter is set up on the Connection tab (open Setup there first).";
            if (_fxNic == null) RefreshFixes();
            return RunFixScript(f, true) ? null : "";
        }

        private bool RunFixScript(FixDef f, bool undo)
        {
            string desc = _fxNic != null ? _fxNic.Description : "";
            string title = undo ? f.Title + " - " + f.UndoTitle : f.Title;
            if (f.RestartsAdapter && !LS.DarkDialog.Confirm(this, title, "Your connection will drop for a few seconds while the adapter restarts.", null, "Continue", LS.Theme.Warn)) return false;
            string err;
            var res = FixRunner.Run(title, Fixes.AppScript(f, undo, _cfg.AdapterId, desc), f.NeedsAdmin, out err, f.KeepOpen);
            if (res == FixRunner.Outcome.Cancelled) return false;
            if (res == FixRunner.Outcome.Failed) { LS.DarkDialog.Info(this, "Couldn't start PowerShell", err); return false; }
            if (f.NeedsAdmin && Monitoring) { _mon.MarkChange(undo ? "Undo: " + f.Title : f.Title); _graph.Invalidate(); }
            else if (f.NeedsAdmin) Note("Tip: start monitoring first so AllScope can compare before vs. after.");
            FixRan?.Invoke(f, undo);
            var t = new System.Windows.Forms.Timer { Interval = 8000 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); RefreshFixes(); };
            t.Start();
            return true;
        }

        private void SaveFixScripts()
        {
            string dir = Path.Combine(Path.GetDirectoryName(_cfg.EffectiveDataFolder.TrimEnd('\\', '/')) ?? _cfg.EffectiveDataFolder, "Fixes");
            try
            {
                Directory.CreateDirectory(dir);
                int n = 1;
                foreach (var f in Fixes.All.Where(x => x.Url == null))
                {
                    string baseName = n.ToString("00", IC) + "-" + f.Key.Replace('_', '-');
                    File.WriteAllText(Path.Combine(dir, baseName + ".ps1"), string.Join("\r\n", Fixes.FileScript(f, false)) + "\r\n", new UTF8Encoding(true));
                    if (f.UndoBody != null) File.WriteAllText(Path.Combine(dir, baseName + "-undo.ps1"), string.Join("\r\n", Fixes.FileScript(f, true)) + "\r\n", new UTF8Encoding(true));
                    n++;
                }
                LS.UserShell.OpenFolder(dir);
            }
            catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't save the scripts", ex.Message); }
        }

        // ================================================================== actions
        /// <summary>Where the recordings are saved (for Settings).</summary>
        public string DataFolder { get { return _cfg.EffectiveDataFolder; } }

        /// <summary>Start monitoring when AllScope starts (also set when you start it by hand).</summary>
        public bool AutoStart
        {
            get { return _cfg.ResumeMonitoringOnLaunch; }
            set { _cfg.ResumeMonitoringOnLaunch = value; try { if (DemoKey == null) _cfg.Save(_cfgPath); } catch { } }
        }

        /// <summary>The current setup (what gets pinged, how this PC is connected). Read it, don't change it: use <see cref="ApplyQuickSetup"/>.</summary>
        public AppSettings Config { get { return _cfg; } }

        /// <summary>Saves a setup made outside the Setup window (first-time setup). Restarts a running recording if
        /// what gets pinged changed; <paramref name="startNow"/> starts monitoring if it isn't running.</summary>
        public void ApplyQuickSetup(AppSettings res, bool startNow)
        {
            if (DemoKey != null || res == null) return;
            bool changed = !_cfg.Targets.Where(t => t.Enabled).Select(t => t.Address).SequenceEqual(res.Targets.Where(t => t.Enabled).Select(t => t.Address), StringComparer.OrdinalIgnoreCase)
                           || _cfg.AdapterId != res.AdapterId;
            _cfg = res;
            try { _cfg.Save(_cfgPath); } catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't save settings", ex.Message); }
            if (Monitoring && changed) { StopMonitoring(); StartMonitoring(); }
            else if (startNow && !Monitoring) StartMonitoring();
            UpdateButtons();
        }

        public bool OpenSetup()
        {
            if (DemoKey != null) { LS.DarkDialog.Info(this, "Demo mode", "Setup is turned off in demo mode. Run AllScope normally to set up connection monitoring."); return false; }
            using (var f = new SetupForm(_cfg))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return false;
                _cfg = f.Result;
                _cfg.SetupDone = true;
                try { _cfg.Save(_cfgPath); } catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't save settings", ex.Message); }
                if (Monitoring && LS.DarkDialog.Confirm(this, "Restart monitoring?", "Restart monitoring with the new setup? This starts a new session; the current one stays saved.", null, "Restart", LS.Theme.Accent))
                { StopMonitoring(); StartMonitoring(); }
                UpdateButtons();
                return true;
            }
        }

        public void StartMonitoring() { StartMonitoring(null); }

        private void StartMonitoring(SessionData resume)
        {
            if (Monitoring) return;
            if (DemoKey != null) { LS.DarkDialog.Info(this, "Demo mode", "Monitoring is turned off in demo mode. The graph shows a simulated day."); return; }
            if (!AcquireStandaloneGuard())
            {
                LS.DarkDialog.Info(this, "DropScope is still running", "The separate DropScope app is open, and both can't record at the same time. Exit DropScope from its tray icon (its sessions and setup carry over here), then press Start monitoring again.");
                return;
            }
            if (!SetupDone)
            {
                if (!LS.DarkDialog.Confirm(this, "Set Up Connection Monitoring", "First, tell AllScope about your network. It auto-detects your router and ISP hops; the one thing worth adding yourself is the mesh node (or switch) your PC is plugged into. The Setup window can find it for you.\n\nLeave monitoring running through good and bad periods, and press Mark a drop when you notice lag.", null, "Open Setup", LS.Theme.Accent)) return;
                if (!OpenSetup()) return;
            }
            try
            {
                var mon = new ProbeMonitor(_cfg, _cfg.AdapterId);
                mon.Ticked += () => _newData = true;
                mon.SilenceChanged += (k, q) => _quietDirty = true;
                mon.MacLearned += (k, mac) => { try { BeginInvoke((Action)(() => RememberMac(mon, k, mac))); } catch { } };
                mon.TargetMoved += (k, old, now) => { try { BeginInvoke((Action)(() => HopMoved(mon, k, old, now))); } catch { } };
                mon.Start(EngineVersion + " (AllScope " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + ")", resume);
                _mon = mon;
                _session = mon.Session;
                _result = null;
                _graph.FollowLive = true;
                if (_graph.LiveSpanMs == 0 || _graph.LiveSpanMs > 2 * 3600000L) _graph.LiveSpanMs = 30 * 60000L;
                _graph.SetSession(_session, null);
                _graph.Result = null;
                _cfg.LastSessionFolder = mon.Folder;
                _cfg.ResumeMonitoringOnLaunch = true;   // keep going next time AllScope opens (turn off in Setup)
                try { _cfg.Save(_cfgPath); } catch { }
                _report.Text = resume != null
                    ? "Carried on from the last session (" + resume.ToLocal(resume.StartMs).ToString("ddd HH:mm", IC) + "), so nothing recorded so far is lost. The gap while AllScope was closed isn't counted as a problem."
                    : "Monitoring started. The diagnosis refreshes every 2 minutes; it becomes meaningful after a bad period has been captured.";
                _report.Tag = null;
                _inc.Rows.Clear();
                _tabs.Selected = 0;
                if (resume != null) RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, false);
            }
            catch (Exception ex)
            {
                LS.DarkDialog.Info(this, "Couldn't start monitoring", ex.Message);
            }
            UpdateButtons();
            StateChanged?.Invoke();
        }

        public void StopMonitoring()
        {
            if (_mon == null) return;
            UseWaitCursor = true;
            try { _mon.Stop(); } finally { UseWaitCursor = false; }
            UpdateButtons();
            if (_session != null && _session.TickCount > 0) RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, false);
            StateChanged?.Invoke();
        }

        public void MarkDrop()
        {
            if (!Monitoring)
            {
                LS.DarkDialog.Info(this, "Start monitoring first", "Mark a drop records the moment you noticed a problem, so the diagnosis can line it up with the measurements.");
                return;
            }
            _mon.MarkDrop("");
            Note("Marked at " + DateTime.Now.ToString("HH:mm:ss", IC));
            _graph.Invalidate();
        }

        public void LoadExample(string key)
        {
            if (Monitoring)
            {
                if (!LS.DarkDialog.Confirm(this, "Load an example?", "Loading an example stops the current monitoring session (its data is saved).", null, "Load It", LS.Theme.Accent)) return;
                StopMonitoring();
            }
            UseWaitCursor = true;
            try
            {
                _session = ScenarioGenerator.Generate(key, 1);
                var r0 = Analyzer.Analyze(_session);
                if (!r0.Healthy)
                    foreach (var ep in r0.Incidents.OrderByDescending(x => x.Weight).Take(2)) _session.Markers.Add(new Marker { TimeMs = ep.StartMs + 4000, Note = "noticed lag" });
                _graph.FollowLive = false;
                _graph.SetSession(_session, null);
                _graph.ShowAll();
                RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, false, synchronous: true);
            }
            finally { UseWaitCursor = false; }
            UpdateButtons();
            StateChanged?.Invoke();
        }

        private void OpenSession()
        {
            using (var d = new FolderBrowserDialog { Description = "Pick a connection session folder (each session is a folder named by date/time).", SelectedPath = Directory.Exists(_cfg.EffectiveDataFolder) ? _cfg.EffectiveDataFolder : "" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    UseWaitCursor = true;
                    var s = SessionIO.Load(d.SelectedPath);
                    if (Monitoring) StopMonitoring();
                    _session = s;
                    _graph.FollowLive = false;
                    _graph.SetSession(s, null);
                    _graph.ShowAll();
                    RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, true);
                }
                catch (Exception ex) { LS.DarkDialog.Info(this, "Couldn't open that folder", ex.Message); }
                finally { UseWaitCursor = false; }
            }
            UpdateButtons();
        }

        private void RunDiagnosis(AnalysisOptions opt, bool switchTab, bool synchronous = false)
        {
            if (_session == null) { LS.DarkDialog.Info(this, "Nothing to diagnose yet", "Start monitoring, open a saved session, or load an example (More menu)."); return; }
            if (_analysisRunning) return;
            _analysisRunning = true;
            var s = _session;
            _diagInfo.Text = "Analyzing...";
            if (switchTab) _tabs.Selected = 1;
            Action<AnalysisResult, Exception> done = (res, err) =>
            {
                _analysisRunning = false;
                _lastAutoAnalysis = DateTime.Now;
                if (err != null) { _diagInfo.Text = "Analysis failed: " + err.Message; LS.Log.Write("Connection analysis failed: " + err); return; }
                if (s != _session) return;
                _result = res;
                _graph.Result = res;
                _graph.Invalidate();
                ShowResult(res, opt);
                StateChanged?.Invoke();
            };
            if (synchronous)
            {
                AnalysisResult res = null; Exception err = null;
                try { res = Analyzer.Analyze(s, opt); } catch (Exception ex) { err = ex; }
                done(res, err);
                return;
            }
            Task.Run(() => Analyzer.Analyze(s, opt)).ContinueWith(t =>
            {
                try { BeginInvoke((Action)(() => done(t.IsFaulted ? null : t.Result, t.IsFaulted ? t.Exception.GetBaseException() : null))); } catch { }
            });
        }

        private void ShowResult(AnalysisResult r, AnalysisOptions opt)
        {
            ReportView.Render(_report, ReportBuilder.Build(r));
            string range = opt.FromMs != long.MinValue ? "visible range " + r.Session.ToLocal(r.FromMs).ToString("ddd HH:mm", IC) + " → " + r.Session.ToLocal(r.ToMs).ToString("ddd HH:mm", IC) : "whole session";
            _diagInfo.Text = "Diagnosed " + range + " at " + DateTime.Now.ToString("HH:mm:ss", IC);
            _inc.SuspendLayout();
            _inc.Rows.Clear();
            foreach (var ep in r.Incidents.OrderByDescending(e => e.StartMs).Take(2000))
            {
                string log = string.Join(", ", ep.NearbyEvents.Where(x => EventClassifier.IsNetworkFault(x.Kind)).Select(x => EventClassifier.Describe(x.Kind)).Distinct());
                int idx = _inc.Rows.Add(
                    r.Session.ToLocal(ep.StartMs).ToString("ddd MMM d  HH:mm:ss", IC),
                    TimeUtil.Duration(Math.Max(1, ep.DurationSec)),
                    Texts.LayerName(ep.Layer, r.Session.Topology, r.HasNode, r.HasIsp),
                    ep.Layer == FaultLayer.DnsOnly ? "DNS failed" : ep.LossTicks > 0 ? "lost " + ep.LossTicks + " s" : "+" + Math.Round(ep.MaxExcessMs) + " ms",
                    ep.LossTicks,
                    ep.ThroughputMbps.ToString(ep.ThroughputMbps >= 10 ? "0" : "0.0", IC) + " Mbps" + (ep.HighThroughput ? " (high)" : ""),
                    ep.MaxCpu > 0 ? ep.MaxCpu.ToString("0", IC) + "%" : "",
                    log,
                    ep.UserMarked ? "yes" : "");
                _inc.Rows[idx].Tag = ep;
                _inc.Rows[idx].Cells[2].Style.ForeColor = Theme.Layer(ep.Layer);
            }
            _inc.ResumeLayout();
            FillLogs();
            UpdateStats(true);
            if (_tabs.Selected == 2) RefreshFixes();
            UpdateButtons();
        }

        /// <summary>One line for the tray tooltip.</summary>
        public string ShortSummary()
        {
            var r = _result;
            if (r == null) return Monitoring ? "monitoring" : null;
            if (r.Healthy) return "no significant problems";
            return r.Top != null ? Texts.ShortCulpritName(r.Top.Culprit, r.Session.Topology) : null;
        }

        private void FillLogs()
        {
            _logs.SuspendLayout();
            _logs.Rows.Clear();
            if (_session != null)
            {
                var evs = _session.EventsSnapshot();
                foreach (var e in evs.OrderByDescending(x => x.TimeMs))
                {
                    if (e.Historical && !_logHistory.Checked) continue;
                    if (_logNetOnly.Checked && !(EventClassifier.IsNetworkFault(e.Kind) || e.Kind == EventKind.LinkUp || e.Kind == EventKind.Sleep || e.Kind == EventKind.Resume || e.Kind == EventKind.UnexpectedShutdown)) continue;
                    int i = _logs.Rows.Add(_session.ToLocal(e.TimeMs).ToString("yyyy-MM-dd HH:mm:ss", IC) + (e.Historical ? "  (before)" : ""),
                        EventClassifier.Describe(e.Kind) + (e.SpeedMbps > 0 ? " @ " + (e.SpeedMbps >= 1000 ? (e.SpeedMbps / 1000).ToString("0.#", IC) + " Gbps" : e.SpeedMbps + " Mbps") : ""),
                        e.LevelText, e.Provider, e.Id, e.Message.Replace("\r", " ").Replace("\n", " "));
                    _logs.Rows[i].Tag = e;
                    if (EventClassifier.IsNetworkFault(e.Kind)) _logs.Rows[i].Cells[1].Style.ForeColor = Theme.Bad;
                    if (_logs.Rows.Count >= 3000) break;
                }
            }
            _logs.ResumeLayout();
        }

        /// <summary>The incident details, plus what AllScope's other monitors saw at that moment.</summary>
        public string IncidentText(Episode ep, bool includeZoomQuestion)
        {
            var s = _result != null ? _result.Session : _session;
            var sb = new StringBuilder();
            sb.AppendLine(s.ToLocal(ep.StartMs).ToString("dddd MMM d, HH:mm:ss", IC) + "  (" + TimeUtil.Duration(Math.Max(1, ep.DurationSec)) + ")");
            sb.AppendLine();
            sb.AppendLine("Started at: " + Texts.LayerName(ep.Layer, s.Topology, _result.HasNode, _result.HasIsp));
            sb.AppendLine(ep.LossTicks > 0 ? "Internet traffic lost for " + ep.LossTicks + " s" : "Worst extra delay: +" + Math.Round(ep.MaxExcessMs) + " ms");
            if (ep.Rates.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Share of probes affected at each hop during the incident:");
                foreach (var kv in ep.Rates) if (!double.IsNaN(kv.Value)) sb.AppendLine("   " + Texts.LayerName(kv.Key, s.Topology, _result.HasNode, _result.HasIsp).Split('(')[0].Trim() + ": " + Math.Round(kv.Value * 100) + "%");
            }
            sb.AppendLine();
            sb.AppendLine("This PC was transferring " + ep.ThroughputMbps.ToString("0.0", IC) + " Mbps" + (ep.HighThroughput ? " (high for this session)" : "") + ", CPU peak " + ep.MaxCpu.ToString("0", IC) + "%");
            if (ep.Procs != null && ep.Procs.Top.Count > 0) sb.AppendLine("Busiest processes (CPU): " + string.Join(", ", ep.Procs.Top.Take(4).Select(x => x.Key + " " + x.Value.ToString("0", IC) + "%")));
            // cross-checks from the other two monitors
            var apps = NetworkAppsAt != null && (!s.IsExample || DemoKey != null) ? SafeList(() => NetworkAppsAt(ep.StartMs - 60000, ep.EndMs + 5000)) : null;
            if (apps != null && apps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Apps using the network in the minute before and during it (from the Live Network Map):");
                foreach (var a in apps.Take(5)) sb.AppendLine("   " + a);
            }
            string mem = MemoryNoteAt != null && !s.IsExample ? SafeStr(() => MemoryNoteAt(ep.StartMs - 60000, ep.EndMs + 5000)) : null;
            if (!string.IsNullOrEmpty(mem)) { sb.AppendLine(); sb.AppendLine("Memory: " + mem); }
            if (ep.NearbyEvents.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Windows log entries within a minute:");
                foreach (var e in ep.NearbyEvents.Take(8)) sb.AppendLine("   " + s.ToLocal(e.TimeMs).ToString("HH:mm:ss", IC) + "  " + EventClassifier.Describe(e.Kind) + " (" + e.Provider + " " + e.Id + ")");
            }
            if (ep.UserMarked) { sb.AppendLine(); sb.AppendLine("You pressed Mark a drop around this time."); }
            return sb.ToString().TrimEnd();
        }

        private static List<string> SafeList(Func<List<string>> f) { try { return f(); } catch (Exception ex) { LS.Log.Write("Network cross-check: " + ex.Message); return null; } }
        private static string SafeStr(Func<string> f) { try { return f(); } catch (Exception ex) { LS.Log.Write("Memory cross-check: " + ex.Message); return null; } }

        private void ShowIncident(Episode ep)
        {
            if (_result == null) return;
            if (LS.DarkDialog.Confirm(this, "Incident Details", IncidentText(ep, true), null, "Zoom the Graph to It", LS.Theme.Accent)) JumpTo(ep);
        }

        public void JumpTo(Episode ep)
        {
            _tabs.Selected = 0;
            long pad = Math.Max(90000, (ep.EndMs - ep.StartMs));
            _graph.ZoomTo(ep.StartMs - pad, ep.EndMs + pad);
        }

        public void ShowDiagnosis() { _tabs.Selected = 1; }

        /// <summary>Runs the diagnosis again now (whole session).</summary>
        public void RefreshNow() { if (_session != null) RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, false); }
        public void ShowFixes() { _tabs.Selected = 2; }

        private void ExportReport()
        {
            if (_result == null) return;
            using (var d = new SaveFileDialog { Filter = "Text file|*.txt", FileName = "AllScope connection report " + DateTime.Now.ToString("yyyy-MM-dd HHmm", IC) + ".txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(d.FileName, ReportBuilder.ToPlainText(ReportBuilder.Build(_result), "AllScope connection diagnosis – " + _result.Session.Name), new UTF8Encoding(true));
            }
        }

        private void ExportIncidents()
        {
            if (_result == null) return;
            using (var d = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "AllScope incidents " + DateTime.Now.ToString("yyyy-MM-dd HHmm", IC) + ".csv" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var sb = new StringBuilder("start_local,end_local,duration_s,started_at,lost_s,worst_extra_ms,throughput_mbps,cpu_max,windows_log,user_marked\r\n");
                var s = _result.Session;
                foreach (var ep in _result.Incidents)
                    sb.Append(string.Join(",", s.ToLocal(ep.StartMs).ToString("yyyy-MM-dd HH:mm:ss", IC), s.ToLocal(ep.EndMs).ToString("yyyy-MM-dd HH:mm:ss", IC),
                        ep.DurationSec.ToString("0", IC), Q(Texts.LayerName(ep.Layer, s.Topology, _result.HasNode, _result.HasIsp)), ep.LossTicks,
                        Math.Round(ep.MaxExcessMs).ToString(IC), ep.ThroughputMbps.ToString("0.0", IC), ep.MaxCpu.ToString("0", IC),
                        Q(string.Join("; ", ep.NearbyEvents.Select(x => EventClassifier.Describe(x.Kind)).Distinct())), ep.UserMarked ? "1" : "0")).Append("\r\n");
                File.WriteAllText(d.FileName, sb.ToString(), new UTF8Encoding(true));
            }
        }

        private static string Q(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }

        private void ShowHelp()
        {
            LS.DarkDialog.Info(this, "How to Use the Connection Tab",
                "1. Setup: pick your adapter, confirm your network layout, and add the mesh node your PC plugs into (use Find my mesh node).\n\n" +
                "2. Start monitoring and leave it running through good and bad periods. It uses almost no bandwidth (one small ping per target per second), and keeps going while AllScope sits in the tray.\n\n" +
                "3. When you notice lag or a drop, press Mark a drop (here or on the tray icon).\n\n" +
                "4. The Diagnosis refreshes every 2 minutes. You can also select a bad period on the graph, right-click, and diagnose just that.\n\n" +
                "5. Follow the steps for the top suspect, then keep monitoring to confirm the fix (compare before/after).\n\n" +
                "Reading the graph: each lane is one hop, ordered from your PC outward. Red = lost packets, orange = spikes. A problem that starts at a hop shows up in that lane AND every lane below it. Colored bands at the top mark incidents, colored by where they started.\n\n" +
                "Clicking an incident also shows which apps were using the network then (from the Live Network Map) and whether memory was running short (from the Memory tab).");
        }

        private void ShowMethod()
        {
            LS.DarkDialog.Info(this, "How the Diagnosis Works",
                "Every second, AllScope pings each hop on the way out (this PC's loopback, the mesh node, the main router, the ISP's first routers, three big public servers) at the same moment, and records your adapter's link state, speed, error counters, throughput, CPU, DNS response, and the relevant Windows event logs.\n\n" +
                "Localization: a real fault at one point affects everything beyond it. So for each incident it finds the first hop where trouble appears AND carries through to all later hops. A hop that's slow on its own while later hops are fine is just a router answering pings at low priority, which is ignored.\n\n" +
                "Then it decides between suspects using evidence: link drops, speed changes and receive errors (cable); driver resets and the adapter disappearing (adapter/driver); problems at the node with a clean link (mesh node); node fine but router lost (backhaul/router); router fine but ISP lost (ISP line); only distant targets lost and worse in the evening (ISP congestion); latency rising while you transfer data (bufferbloat); even the loopback stalling (software on the PC); DNS failing while pings work (DNS). Regular timing points to scheduled tasks or mesh channel scans.");
        }

        // ================================================================== periodic UI refresh
        private void Note(string s) { _markNote = s; _markNoteAt = DateTime.Now; UpdateStatusText(); }

        private void UiTick()
        {
            if (_newData)
            {
                _newData = false;
                if (_tabs.Selected == 0 && Visible) _graph.OnNewData();
                if (Visible) SyncScroll();
            }
            if (_quietDirty || (Monitoring && DateTime.Now.Second % 5 == 0)) { _quietDirty = false; UpdateBanner(); }
            if (Visible && (DateTime.Now - _lastStats).TotalSeconds >= 3) UpdateStats(false);
            UpdateStatusText();
            if (Monitoring && _autoDiag.Checked && !_analysisRunning && (DateTime.Now - _lastAutoAnalysis).TotalSeconds >= 120 && _session != null && _session.TickCount > 120)
                RunDiagnosis(new AnalysisOptions { Sensitivity = _cfg.Sensitivity }, false);
        }

        private void UpdateStatusText()
        {
            string t;
            Color c = LS.Theme.TextDim;
            if (_markNote != null && (DateTime.Now - _markNoteAt).TotalSeconds < 6) { t = _markNote; c = LS.Theme.Accent; }
            else if (_blockedByStandalone && !Monitoring) { t = "DropScope is open separately: exit it to monitor here"; c = LS.Theme.Warn; }
            else if (Monitoring)
            {
                string live = _mon.LiveStatus ?? "";
                t = "● " + (live.Length > 0 ? live : "Monitoring") + (_session != null ? "  ·  " + TimeUtil.Duration(_session.TickCount * _session.IntervalMs / 1000.0) + " recorded" : "");
                c = live.StartsWith("Problem") ? LS.Theme.Bad : LS.Theme.Good;
            }
            else if (_session != null && _session.IsExample) { t = "EXAMPLE: " + _session.Name.Replace("Example: ", "") + "  ·  simulated data"; c = LS.Theme.Accent; }
            else if (_session != null) t = "Stopped  ·  " + TimeUtil.Duration(_session.TickCount * _session.IntervalMs / 1000.0) + " of data";
            else t = SetupDone ? "Not monitoring" : "Not set up yet: press Start monitoring";
            if (_status.Text != t) { _status.Text = t; _bar.Relayout(); }
            if (_status.ForeColor != c) _status.ForeColor = c;
            string sub = _session == null ? "Pings every hop to the internet once a second and works out where drops start" : _session.IsExample ? "Example session (nothing on your PC is used)" : _session.Name;
            _card.SetSubtitle(sub);
        }

        private void UpdateButtons()
        {
            bool running = Monitoring;
            _bStart.Text = running ? "Stop Monitoring" : "Start Monitoring";
            _bStart.Glyph = running ? "pause" : "dot";
            _bStart.On = !running;
            _bMark.Enabled = running;
            _bDiag.Enabled = _session != null;
            _bar.Relayout();
        }

        private void SyncScroll()
        {
            if (_session == null || _session.TickCount == 0) { _scroll.Enabled = false; return; }
            long ds = _graph.DataStart, de = _graph.DataEnd;
            long span = Math.Max(1000, _graph.ViewEnd - _graph.ViewStart);
            long total = Math.Max(span, de - ds);
            _scroll.Enabled = total > span;
            int max = 10000;
            int large = (int)Math.Max(1, Math.Min(max, (double)span / total * max));
            _scroll.Minimum = 0; _scroll.Maximum = max; _scroll.LargeChange = large; _scroll.SmallChange = Math.Max(1, large / 10);
            int v = (int)((double)(_graph.ViewStart - ds) / total * max);
            _scroll.Value = Math.Max(0, Math.Min(max - large + 1, v));
        }

        private void OnScroll()
        {
            if (_session == null) return;
            long ds = _graph.DataStart, de = _graph.DataEnd;
            long span = _graph.ViewEnd - _graph.ViewStart;
            long total = Math.Max(span, de - ds);
            long start = ds + (long)((double)_scroll.Value / 10000 * total);
            _graph.FollowLive = start + span >= de;
            _graph.ViewStart = start; _graph.ViewEnd = start + span;
            _graph.Invalidate();
        }

        // ================================================================== quiet hops (not answering pings) and moved nodes
        private TargetInfo CfgTarget(TargetInfo t)
        {
            return _cfg.Targets.FirstOrDefault(x => x.Id == t.Id) ?? _cfg.Targets.FirstOrDefault(x => x.Role == t.Role && x.Label == t.Label);
        }

        private void RememberMac(ProbeMonitor mon, int k, string mac)
        {
            if (mon != _mon || k >= mon.Session.Targets.Count) return;
            var c = CfgTarget(mon.Session.Targets[k]);
            if (c == null || string.Equals(c.Mac, mac, StringComparison.OrdinalIgnoreCase)) return;
            c.Mac = mac;
            try { _cfg.Save(_cfgPath); } catch { }
        }

        private void HopMoved(ProbeMonitor mon, int k, string old, string now)
        {
            if (mon != _mon || k >= mon.Session.Targets.Count) return;
            var t = mon.Session.Targets[k];
            var c = CfgTarget(t);
            if (c != null) { c.Address = now; c.Mac = t.Mac; try { _cfg.Save(_cfgPath); } catch { } }
            LS.Log.Write("Connection: " + t.Label + " moved from " + old + " to " + now + " (found by hardware address)");
            _movedNote = t.Label + " had moved: it's at " + now + " now (it was " + old + "). Your mesh system gave it a new address; AllScope found it by its hardware address and pings the new one from here on.";
            _movedAt = DateTime.Now;
            UpdateBanner();
            _graph.Invalidate();
        }

        private void UpdateBanner()
        {
            var mon = _mon;
            if (_movedNote != null && (DateTime.Now - _movedAt).TotalMinutes < 30)
            {
                _banner.Show("Found it at its new address", _movedNote, LS.Theme.Good, null, "moved:" + _movedAt.Ticks, false);
                return;
            }
            _movedNote = null;
            if (mon == null || !mon.Running) { _banner.Visible = false; return; }
            var s = mon.Session;
            for (int k = 0; k < s.Targets.Count; k++)
            {
                if (!mon.IsSilent(k)) continue;
                var t = s.Targets[k];
                string key = t.Id + "@" + t.Address;
                if (_bannerHidden.Contains(key)) continue;
                string since = TimeUtil.Duration(Math.Max(1, (TimeUtil.NowMs() - mon.SilentSinceMs(k)) / 1000.0));
                string why = mon.QuietWhy(k);
                string role = Theme.RoleName(t.Role).ToLowerInvariant();
                string body = "It hasn't answered a ping for " + since + ", but everything past it (your router and the internet) answers fine, so traffic is getting through: this isn't an outage, and it's left out of the diagnosis. " +
                              "Usually the device's address changed (mesh systems hand out new ones) or it stopped answering pings." +
                              (why != null ? "  Checked: " + why + "." : string.IsNullOrEmpty(t.Mac) ? "" : "  Looking for it by its hardware address…");
                _banner.Show(t.Label + " (" + t.Address + ") isn't answering pings", body, LS.Theme.Warn, "Find It Again", key, true);
                return;
            }
            _banner.Visible = false;
        }

        private void FindQuietHopAgain()
        {
            var mon = _mon;
            if (mon == null || !mon.Running) return;
            int k = Enumerable.Range(0, mon.Session.Targets.Count).FirstOrDefault(i => mon.IsSilent(i));
            if (!mon.IsSilent(k)) return;
            var ad = NetDiscovery.Adapters().FirstOrDefault(a => a.Id == _cfg.AdapterId) ?? NetDiscovery.Adapters().FirstOrDefault();
            if (ad == null) return;
            using (var f = new NodeFinderForm(ad))
            {
                if (f.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(f.SelectedIp)) return;
                System.Net.IPAddress ip;
                if (!System.Net.IPAddress.TryParse(f.SelectedIp, out ip)) return;
                var t = mon.Session.Targets[k];
                string old = t.Address;
                if (old == f.SelectedIp) return;
                t.Mac = NativeMethods.ArpTable().Where(e => e.Address.Equals(ip)).Select(e => e.Mac).FirstOrDefault() ?? "";
                mon.Retarget(k, ip, "You pointed " + t.Label + " at " + f.SelectedIp + " (was " + old + ")");
                var c = CfgTarget(t);
                if (c != null) { c.Address = f.SelectedIp; c.Mac = t.Mac; try { _cfg.Save(_cfgPath); } catch { } }
                UpdateBanner();
                UpdateStats(true);
                _graph.Invalidate();
            }
        }

        private void UpdateStats(bool force)
        {
            _lastStats = DateTime.Now;
            var s = _session;
            if (s == null || s.TickCount == 0) { _stats.Rows.Clear(); return; }
            if (!force && _tabs.Selected != 0) return;
            long a = _graph.ViewStart, b = _graph.ViewEnd;
            int ia = Math.Max(0, s.TickAtOrBefore(a)), ib = s.TickAtOrBefore(b);
            int K = s.Targets.Count;
            var hist = new int[K][]; var lost = new int[K]; var sent = new int[K]; var worst = new float[K]; var quiet = new int[K];
            for (int k = 0; k < K; k++) hist[k] = new int[2002];
            int qa = Math.Max(0, ia - 3600);
            var silent = ib >= 0 ? Analyzer.SilentMask(s, qa, ib + 1) : new bool[K][];
            for (int i = ia; i <= ib && i >= 0; i++)
            {
                var row = s.Rtt[i];
                for (int k = 0; k < K && k < row.Length; k++)
                {
                    float v = row[k];
                    if (float.IsNaN(v)) continue;
                    if (silent[k] != null && silent[k][i - qa]) { quiet[k]++; continue; }
                    sent[k]++;
                    if (v < 0) { lost[k]++; continue; }
                    hist[k][Math.Min(2001, (int)v)]++;
                    if (v > worst[k]) worst[k] = v;
                }
            }
            var badSec = new Dictionary<string, double>();
            if (_result != null)
            {
                foreach (var ep in _result.Incidents)
                {
                    if (ep.EndMs < a || ep.StartMs > b) continue;
                    string key = ep.Layer.ToString();
                    badSec[key] = (badSec.ContainsKey(key) ? badSec[key] : 0) + Math.Max(1, ep.DurationSec);
                }
            }
            if (_stats.Rows.Count != K)
            {
                _stats.Rows.Clear(); for (int k = 0; k < K; k++) _stats.Rows.Add();
                SizeStats();
            }
            var last = ib >= 0 ? s.Rtt[ib] : null;
            for (int k = 0; k < K; k++)
            {
                int tot = hist[k].Sum();
                int kk = k;
                Func<double, string> pct = p => { if (tot == 0) return "—"; int target = (int)Math.Ceiling(p * tot), acc = 0; for (int i = 0; i < hist[kk].Length; i++) { acc += hist[kk][i]; if (acc >= target) return i + " ms"; } return "—"; };
                var t = s.Targets[k];
                var row = _stats.Rows[k];
                row.Cells[0].Value = t.Label; row.Cells[1].Value = Theme.RoleName(t.Role); row.Cells[2].Value = t.Address;
                bool quietNow = ib >= 0 && silent[k] != null && silent[k][ib - qa];
                row.Cells[3].Value = last == null || k >= last.Length || float.IsNaN(last[k]) ? "—" : quietNow ? "no reply" : last[k] < 0 ? "LOST" : last[k].ToString("0", IC) + " ms";
                row.Cells[3].Style.ForeColor = quietNow ? LS.Theme.TextDim : last != null && k < last.Length && last[k] < 0 ? Theme.Bad : Theme.Text;
                row.Cells[4].Value = pct(0.5); row.Cells[5].Value = pct(0.95); row.Cells[6].Value = tot > 0 ? worst[k].ToString("0", IC) + " ms" : "—";
                double lp = sent[k] > 0 ? 100.0 * lost[k] / sent[k] : 0;
                row.Cells[7].Value = sent[k] == 0 && quiet[k] > 0 ? "not answering" : lp.ToString(lp == 0 ? "0" : "0.00", IC);
                row.Cells[7].Style.ForeColor = sent[k] == 0 && quiet[k] > 0 ? LS.Theme.TextDim : lp >= 1 ? Theme.Bad : lp > 0 ? Theme.Warn : Theme.Text;
                var st = _result?.Stats.FirstOrDefault(x => x.Target.Id == t.Id);
                row.Cells[8].Value = st != null ? st.Spikes.ToString(IC) : "";
                string lk = LayerKeyFor(t.Role);
                string started = lk != null && badSec.ContainsKey(lk) ? "started here: " + TimeUtil.Duration(badSec[lk]) : "";
                if (quiet[k] > 0) started = (started.Length > 0 ? started + " · " : "") + "ignored pings " + TimeUtil.Duration(quiet[k] * s.IntervalMs / 1000.0) + " (path past it fine)";
                row.Cells[9].Value = started;
                row.Cells[9].Style.ForeColor = quiet[k] > 0 && started.StartsWith("ignored") ? LS.Theme.TextDim : Theme.Text;
                row.Cells[0].Style.ForeColor = Theme.Role(t.Role) == Color.FromArgb(75, 85, 99) ? Theme.Muted : LS.Theme.Mix(Theme.Role(t.Role), LS.Theme.IsLight ? Color.Black : Color.White, 0.25f);
            }
        }

        /// <summary>Tall enough for every hop (no scrollbar), but never more than ~40% of the page.</summary>
        private void SizeStats()
        {
            int rows = Math.Max(3, _stats.Rows.Count);
            int want = _stats.ColumnHeadersHeight + rows * _stats.RowTemplate.Height + 3;
            int cap = _page.Count > 0 && _page[0].Height > 200 ? (int)(_page[0].Height * 0.42) : want;
            int h = Math.Max(LS.Theme.S(100), Math.Min(want, cap));
            if (_stats.Height != h) _stats.Height = h;
        }

        private static string LayerKeyFor(TargetRole r)
        {
            switch (r)
            {
                case TargetRole.Loopback: return FaultLayer.LocalStall.ToString();
                case TargetRole.MeshNode: return FaultLayer.PcSegment.ToString();
                case TargetRole.Gateway: return FaultLayer.GatewaySegment.ToString();
                case TargetRole.IspHop: return FaultLayer.IspSegment.ToString();
                case TargetRole.Internet: return FaultLayer.Upstream.ToString();
                default: return null;
            }
        }

        // ------------------------------------------------------------------ test hooks (screenshots)
        public void ZoomToTopIncident()
        {
            var ep = _result?.Incidents.OrderByDescending(x => x.Weight).FirstOrDefault();
            if (ep != null) JumpTo(ep);
        }

        /// <summary>Screenshot hook: shows the quiet-hop banner as it would look live.</summary>
        public void DemoQuietBanner()
        {
            _banner.Show("Mesh node (office) (192.168.4.23) isn't answering pings",
                "It hasn't answered a ping for 9 h 36 min, but everything past it (your router and the internet) answers fine, so traffic is getting through: this isn't an outage, and it's left out of the diagnosis. Usually the device's address changed (mesh systems hand out new ones) or it stopped answering pings.  Checked: not found on your network right now.",
                LS.Theme.Warn, "Find It Again", "demo", true);
        }

        public Episode TopIncident { get { return _result?.Incidents.OrderByDescending(x => x.Weight).FirstOrDefault(); } }
    }
}
