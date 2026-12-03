using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AllScope
{
    internal sealed partial class MainForm : Form, IRemedies
    {
        readonly bool _demo;
        readonly Settings _settings;
        readonly TrafficMonitor _monitor;
        EtwCapture _etw;
        DemoFeeder _demoFeeder;

        readonly HeaderBar _header = new HeaderBar();
        readonly AppListView _appList = new AppListView();
        readonly RadarView _radar = new RadarView();
        readonly FeedView _feed = new FeedView();
        readonly DestTable _table = new DestTable();
        readonly DetailStrip _detail = new DetailStrip();
        Card _appsCard, _feedCard, _tableCard;
        NotifyIcon _tray;
        ContextMenuStrip _trayMenu, _optionsMenu, _appMenu;

        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly DateTime _started = DateTime.Now;
        double _lastRefresh, _lastRadar, _lastDnsSeed, _lastBalloon = -100;
        int _frame;
        bool _covered;
        double _lastCoverCheck;
        readonly List<Delta> _deltas = new List<Delta>();
        readonly Dictionary<string, RateMeter> _up = new Dictionary<string, RateMeter>();
        readonly Dictionary<string, RateMeter> _down = new Dictionary<string, RateMeter>();
        readonly HashSet<string> _announced = new HashSet<string>();
        readonly HashSet<string> _trackersAnnounced = new HashSet<string>();
        readonly List<string> _pendingBalloon = new List<string>();
        Snapshot _snap = new Snapshot();
        bool _exiting;
        Icon _icon;

        public MainForm(bool demo)
        {
            _demo = demo;
            if (StartedInTray) Opacity = 0;   // started at sign-in: don't flash the window before it goes to the tray
            _settings = Settings.Load();
            _settings.EqPreset = SoundPreset.Canonical(_settings.EqPreset);
            _blocks.Simulate = demo;
            if (!demo) _blocks.Load();
            _baselines.InMemoryOnly = demo;
            if (!demo) _baselines.Load();
            else
            {
                // pretend AllScope has watched these made-up games before
                _baselines.Seed("lib:steam:galaxy raiders", "Galaxy Raiders", 340, new Dictionary<Category, double> { { Category.Gameplay, 520 * 1024 }, { Category.Services, 25 * 1024 }, { Category.Telemetry, 30 * 1024 }, { Category.Analytics, 6 * 1024 } });
                _baselines.Seed("lib:epic:pixel kart online", "Pixel Kart Online", 600, new Dictionary<Category, double> { { Category.Gameplay, 360 * 1024 }, { Category.Telemetry, 200 * 1024 }, { Category.Services, 70 * 1024 }, { Category.Crash, 2 * 1024 } });
            }
            _monitor = new TrafficMonitor();
            _monitor.Names.OwnerLookups = _settings.OwnerLookups;
            Classifier.SelfExe = demo ? DemoFeeder.SelfPath : Application.ExecutablePath;

            Text = "AllScope";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Ui;
            StartPosition = FormStartPosition.CenterScreen;
            var wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(Theme.S(1380), wa.Width - 40), Math.Min(Theme.S(860), wa.Height - 40));
            MinimumSize = new Size(Math.Min(Theme.S(980), wa.Width - 20), Math.Min(Theme.S(620), wa.Height - 20));
            RestoreWindowPlacement();
            _icon = LoadIcon();
            if (_icon != null) Icon = _icon;
            KeyPreview = true;

            BuildLayout();
            BuildMenus();
            BuildTray();
            ApplySettingsToUi();

            _radar.Demo = demo;
            // pick up where the last run left off (before monitoring starts adding to it)
            RestoreSession();
            _feed.Add(new FeedItem { IsInfo = true, Text = _resumeNote ?? (demo ? "Demo mode: made-up games and sample traffic." : "AllScope started. Keeping an eye out...") });

            if (demo)
            {
                _demoFeeder = new DemoFeeder(_monitor);
                _demoFeeder.BlockState = DemoBlockState;
                _monitor.Processes.DemoPids = () => _demoFeeder.Pids;
                _monitor.Processes.DemoKill = _demoFeeder.Kill;
                _demoFeeder.Start();
            }
            else
            {
                _etw = new EtwCapture(_monitor);
                if (!_etw.Start())
                    _feed.Add(new FeedItem { IsInfo = true, Text = "Couldn't start monitoring: " + _etw.Error });
                ThreadPool.QueueUserWorkItem(_ => _monitor.Names.SeedFromWindowsDnsCache());
            }

            _timer.Interval = 15;
            _timer.Tick += OnFrame;
            _timer.Start();
        }

        /// <summary>The window's own background: the scene, when one is chosen (it shows in the margins around everything).</summary>
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Scenes.On) Scenes.Backdrop(e.Graphics, this);
            else base.OnPaintBackground(e);
        }

        // ------------------------------------------------------------------ layout

        void BuildLayout()
        {
            SuspendLayout();
            BuildModules();
            int gap = Theme.S(10);
            Padding = new Padding(gap, 0, gap, gap);

            _appsCard = new Card("APPS & GAMES") { Dock = DockStyle.Left, Width = Theme.S(318) };
            _appList.Dock = DockStyle.Fill;
            _appsCard.Controls.Add(_appList);

            _feedCard = new Card("LIVE FEED") { Dock = DockStyle.Right, Width = Theme.S(340) };
            _feed.Dock = DockStyle.Fill;
            _feedCard.Controls.Add(_feed);

            _tableCard = new Card("SERVERS") { Dock = DockStyle.Bottom, Height = Theme.S(262) };
            _table.Dock = DockStyle.Fill;
            _detail.Dock = DockStyle.Bottom;
            _tableCard.Controls.Add(_table);
            _tableCard.Controls.Add(_detail);

            var radarFrame = new Card("") { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(1)) };
            _radarFrame = radarFrame;
            _radar.Dock = DockStyle.Fill;
            _liveList.Dock = DockStyle.Fill;
            _liveList.Visible = false;
            BuildLiveBar();
            radarFrame.Controls.Add(_radar);
            radarFrame.Controls.Add(_liveList);
            radarFrame.Controls.Add(_globe);
            BuildDevices(radarFrame);
            radarFrame.Controls.Add(_liveBar);

            _header.Dock = DockStyle.Top;

            // spacers so the cards have gaps between them
            _sLeft = new Panel { Dock = DockStyle.Left, Width = gap, BackColor = Theme.Bg };
            var sRight = new Panel { Dock = DockStyle.Right, Width = gap, BackColor = Theme.Bg };
            var sBottom = new Panel { Dock = DockStyle.Bottom, Height = gap, BackColor = Theme.Bg };
            _sRight = sRight; _sBottom = sBottom;

            // Live map tab: radar + feed + server table
            _livePanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            // big windows: the server table, live feed and apps list grow too, instead of only the radar
            _livePanel.Resize += (s, e) =>
            {
                int th = Math.Max(Theme.S(262), Math.Min(Theme.S(560), (int)(_livePanel.Height * 0.32)));
                if (_tableCard.Height != th) _tableCard.Height = th;
                int fw = Math.Max(Theme.S(340), Math.Min(Theme.S(460), (int)(_livePanel.Width * 0.2)));
                if (_feedCard.Width != fw) _feedCard.Width = fw;
                int aw = Math.Max(Theme.S(318), Math.Min(Theme.S(400), (int)(ClientSize.Width * 0.15)));
                if (_appsCard.Width != aw) _appsCard.Width = aw;
            };
            // Dock order: the last control added is laid out first (outermost)
            _livePanel.Controls.Add(radarFrame);
            _livePanel.Controls.Add(sRight);
            _livePanel.Controls.Add(_feedCard);
            _livePanel.Controls.Add(sBottom);
            _livePanel.Controls.Add(_tableCard);

            _suggestView = new SuggestionsView { Dock = DockStyle.Fill, Visible = false };
            _tabs = new TabStrip { Dock = DockStyle.Top };

            _tableCard.ActionClicked += (s, e) => { SetServerFilter(null); RefreshViews(); };

            // Dock order: last added is outermost. Header, then the full-width tab strip, then the apps card on the left
            // (only for Live map and Suggestions), then whichever tab is showing.
            BuildSimpleTabs();
            Controls.Add(_simple);
            Controls.Add(_livePanel);
            Controls.Add(_suggestView);
            Controls.Add(_homeView);
            Controls.Add(_connView);
            Controls.Add(_memView);
            Controls.Add(_blocksView);
            Controls.Add(_diskView);
            Controls.Add(_heatView);
            Controls.Add(_drvView);
            Controls.Add(_audioView);
            Controls.Add(_sLeft);
            Controls.Add(_appsCard);
            Controls.Add(_detailStrip);
            Controls.Add(_tabs);
            Controls.Add(_header);
            ResumeLayout(true);

            _appList.SelectionChanged += (s, e) =>
            {
                bool one = _appList.SelectedIndex > 0;
                _allAppsBtn.Enabled = one; _allAppsBtn.On = one;
                _allAppsBtn.Invalidate();
                if (!_keepServerFilter) SetServerFilter(null);
                _radar.Reset();
                RefreshViews();
                if (_suggestView.Visible) RefreshSuggestionsView();
            };
            _tabs.SelectedChanged += (s, e) => SwitchTab();
            _suggestView.List.SelectionChanged += (s, e) => UpdateSuggestionDetail();
            _suggestView.Scope.SelectedChanged += (s, e) => RefreshSuggestionsView();
            _suggestView.Detail.HideRequested += sug =>
            {
                if (sug.Sev == Severity.Earlier)
                {
                    var ev = _earlier.Items.FirstOrDefault(x => EarlierKey(x) == sug.Key);
                    if (ev != null) { _earlier.Forget(ev); _earlier.Save(); }
                    BuildSuggestions();
                    RefreshSuggestionsView();
                    return;
                }
                _settings.Dismissed.Add(sug.Key);
                _settings.DismissedTitles[sug.Key] = (sug.Area != null ? sug.Area + ": " : "") + sug.Title;
                _settings.Save();
                BuildSuggestions();
                RefreshSuggestionsView();
            };
            _suggestView.Detail.ServerClicked += dv => ShowServer(dv.Class.GroupKey);
            _feed.ItemClicked += it => { if (it.GroupKey != null) ShowServer(it.GroupKey); };
            _appList.RowRightClicked += (s, idx) => ShowAppMenu(_appList.AppAt(idx), Cursor.Position);
            _table.SelectedRowChanged += (s, e) =>
            {
                var row = _table.SelectedRow;
                _detail.UsedBy = row != null ? UsageText(row.Class.GroupKey) : null;
                _detail.SetRow(row);
                _radar.SelectDest(row != null ? row.Class.GroupKey : _serverFilter);
            };
            _table.RowRightClicked += (s, idx) => { var r = _table.SelectedRow; if (r != null) ShowDestMenuFor(r, Cursor.Position); };
            _detail.Actions.Click += (s, e) => { var r = _detail.Row; if (r != null) ShowDestMenuFor(r, _detail.Actions.PointToScreen(new Point(0, _detail.Actions.Height + Theme.S(4)))); };
            _radar.NodeRightClicked += OnRadarRightClick;
            _radar.AppClicked += key =>
            {
                // click a game to focus it; click the focused game again to go back to everything
                if (key == _appList.SelectedKey) { _appList.SelectedIndex = 0; return; }
                int i = _appList.Apps.FindIndex(a => a.App.Key == key);
                if (i >= 0) _appList.SelectedIndex = i + 1;
            };
            _radar.ActTrackers.Click += (s, e) => { var av = FocusedApp(); if (av != null) BlockTrackers(av); };
            _radar.ActInternet.Click += (s, e) =>
            {
                var av = FocusedApp();
                if (av == null) return;
                var rule = _blocks.ForApp(av.App.Key);
                if (rule != null) Unblock(rule); else BlockApp(av.App);
            };
            _radar.ActKill.Click += (s, e) => { var av = FocusedApp(); if (av != null) EndTask(av.App); };
            _radar.DestClicked += (s, key) => ShowServer(key);

            _tabs.Order = _settings.TabOrder;
            _tabs.OrderChanged += (s, e) => { _settings.TabOrder = _tabs.Order; _settings.Save(); };
            _header.StatClicked += t => { if (t == AttemptsStat) ShowAttempts(); else if (t == TrackersStat) ShowTrackers(); else if (t == DownloadStat) ShowDownloads(Cursor.Position); else ShowTab(t); };
            _appsCard.ActionClicked += (s, e) => ShowAppFilterMenu();
            _header.Pause.Click += (s, e) => TogglePause();
            _header.Filter.Click += (s, e) => SetAppFilter(_settings.AppKind == 0 ? 2 : 0, _settings.AppState);
            _header.Snapshot.Click += (s, e) => TakeSnapshot();
            _header.Copy.Click += (s, e) => CopySummary(_appList.SelectedKey);
            _header.Export.Click += (s, e) => ExportReport();
            _header.Menu.Click += (s, e) => _optionsMenu.Show(_header.Menu, new Point(0, _header.Menu.Height + Theme.S(4)));
        }

        internal sealed class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.PanelAlt; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemBorder { get { return Theme.Border; } }
            public override Color MenuItemSelected { get { return Theme.MenuSelected; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.MenuSelected; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.MenuSelected; } }
            public override Color ImageMarginGradientBegin { get { return Theme.PanelAlt; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.PanelAlt; } }
            public override Color ImageMarginGradientEnd { get { return Theme.PanelAlt; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.PanelAlt; } }
            public override Color CheckBackground { get { return Theme.A(Theme.Accent, 60); } }
            public override Color CheckSelectedBackground { get { return Theme.A(Theme.Accent, 90); } }
            public override Color CheckPressedBackground { get { return Theme.A(Theme.Accent, 90); } }
        }

        internal sealed class DarkRenderer : ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Theme.Text : Theme.TextFaint;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                r.Inflate(-2, -2);
                var g = e.Graphics;
                Theme.Quality(g);
                Theme.FillRound(g, Theme.A(Theme.Accent, 60), r, 3);
                var p = Theme.Pen(Theme.Accent, Math.Max(1.6f, Theme.F(1.8f)));
                g.DrawLines(p, new[] { new PointF(r.X + r.Width * 0.22f, r.Y + r.Height * 0.52f), new PointF(r.X + r.Width * 0.42f, r.Y + r.Height * 0.72f), new PointF(r.X + r.Width * 0.78f, r.Y + r.Height * 0.3f) });
            }
        }

        ContextMenuStrip NewMenu()
        {
            return new ContextMenuStrip { Renderer = new DarkRenderer(), BackColor = Theme.PanelAlt, ForeColor = Theme.Text, Font = Theme.Ui, ShowImageMargin = true };
        }

        ToolStripMenuItem Item(string text, EventHandler click, bool check = false)
        {
            var it = new ToolStripMenuItem(DarkMenus.MenuText(text)) { ForeColor = Theme.Text, Checked = check };
            if (click != null) it.Click += click;
            return it;
        }

        void BuildMenus()
        {
            _optionsMenu = NewMenu();
            var settings = Item("Settings…", (s, e) => ShowSettings());
            settings.Font = Theme.UiBold;
            _optionsMenu.Items.AddRange(new ToolStripItem[]
            {
                settings,
                Item("Appearance (themes, text size, font)…", (s, e) => ShowAppearance()),
                Item("First-Time Setup…", (s, e) => ShowSetupWizard()),
                Item("Blocks & Changes", (s, e) => ShowTab(TabStrip.Blocks)),
                new ToolStripSeparator(),
                Item("Check for Updates Now", (s, e) => CheckForUpdate(true)),
                Item("Report a Problem…", (s, e) => ReportProblem()),
                Item("About AllScope / What It Can and Can't See", (s, e) => ShowAbout()),
                new ToolStripSeparator(),
                Item("Exit AllScope", (s, e) => ExitApp()),
            });
            _appMenu = NewMenu();
        }

        void ApplySettingsToUi()
        {
            if (_connView != null) _connView.ContinueSessions = _settings.ResumeData;
            if (_memView != null) _memView.ContinueSessions = _settings.ResumeData;
            _radar.ShowInbound = _settings.ShowIncoming;
            _globe.ShowInbound = _settings.ShowIncoming;
            _header.Filter.On = _settings.GamesOnly;
            _header.Filter.Text = _settings.GamesOnly ? "Games Only" : "All Apps";
            _appsCard.ActionText = "Filter ▾"; _appsCard.ActionGlyph = "filter";
            _appsCard.Title = (_settings.AppKind == 0 ? "GAMES & LAUNCHERS" : _settings.AppKind == 1 ? "OTHER SOFTWARE" : "ALL APPS") + (_settings.AppState == 1 ? " · HISTORY" : _settings.AppState == 2 ? " · NOW + HISTORY" : "");
            _appList.AllTitle = AllTitle();
            _header.RelayoutButtons();
            if (_liveBar != null) _liveBar.Relayout();
        }

        void BuildTray()
        {
            try
            {
                _trayMenu = NewMenu();
                _trayMenu.Items.Add(Item("Open AllScope", (s, e) => ShowFromTray()));   // filled in properly each time it opens
                _trayMenu.Opening += (s, e) => { try { FillTrayMenu(); } catch (Exception ex) { Log.Write("Tray menu: " + ex); } };
                _tray = new NotifyIcon { Icon = _icon ?? SystemIcons.Application, Text = "AllScope", ContextMenuStrip = _trayMenu, Visible = true };
                _tray.DoubleClick += (s, e) => ShowFromTray();
                _tray.BalloonTipClicked += (s, e) => ShowFromTray();
            }
            catch (Exception ex) { Log.Write("Tray: " + ex.Message); }
        }

        Icon LoadIcon()
        {
            try
            {
                var ic = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ic != null && ic.Width >= 16) return ic;
            }
            catch { }
            try
            {
                using (var bmp = new Bitmap(64, 64))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        Theme.Quality(g);
                        g.Clear(Color.Transparent);
                        g.FillEllipse(Theme.Brush(Theme.Bg), 1, 1, 62, 62);
                        Theme.DrawLogo(g, new RectangleF(4, 4, 56, 56), 300);
                    }
                    return Icon.FromHandle(bmp.GetHicon());
                }
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ frame loop

        RateMeter Meter(Dictionary<string, RateMeter> d, string key)
        {
            RateMeter m;
            if (!d.TryGetValue(key, out m)) { m = new RateMeter(); d[key] = m; }
            return m;
        }

        bool WindowShowing { get { return Visible && WindowState != FormWindowState.Minimized; } }

        double _lastLogo;

        void OnFrame(object sender, EventArgs e)
        {
            try
            {
                double now = _clock.Elapsed.TotalSeconds;
                bool showing = WindowShowing;
                _timer.Interval = showing ? 15 : 250;

                _deltas.Clear();
                _monitor.Drain(_deltas);
                DrainBlockedAttempts(showing);
                int ver = _monitor.Names.Version;
                foreach (var d in _deltas)
                {
                    var ep = d.Ep;
                    if (ep.Ip.IsLocal) continue;
                    var app = ep.App;
                    Meter(_up, app.Key).Add(d.Sent);
                    Meter(_down, app.Key).Add(d.Recv);
                    NetHistAdd(app, d.Sent, d.Recv);
                    if (ep.Class == null || ep.ClassStamp != ver) { ep.Class = Classifier.Classify(ep, app.Name); ep.ClassStamp = ver; }
                    if (ep.Class.Cat != Category.Local) Activity(app.Key).Add(ep.Class.Cat, d.Sent, d.Recv);
                    if (!showing || !_livePanel.Visible) continue;
                    _radar.Pulse(app.Key, ep.Class.GroupKey, ep.Class.Cat, d.Sent, d.Recv);
                    if (_globe.Visible) _globe.Pulse(CountryOf(ep.Ip), ep.Class.Cat, d.Sent, d.Recv);
                }

                if (now - _lastRefresh >= 0.5) { _lastRefresh = now; RefreshViews(); }
                if (showing) UpdateTabTags(now);
                SampleUpload(now);
                if (showing && _homeView.Visible && now - _lastHome >= 1) { _lastHome = now; RefreshHome(); }
                if (showing && _simple != null && _simple.Visible && now - _lastSimple >= 2) { _lastSimple = now; RefreshSimple(); }
                if (showing && _blocksView.Visible && now - _lastBlocksView >= 1) { _lastBlocksView = now; RefreshBlocksView(); }
                if (showing && now - _lastHeatView >= 2)
                {
                    _lastHeatView = now;
                    if (_heatView.Visible) RefreshHeatView();
                    else { HeatSample hs; lock (_heat.Sync) hs = _heat.History.LastOrDefault(); UpdateHeatTag(hs); }
                }
                if (now - _lastSuggest >= 2) { _lastSuggest = now; BuildSuggestions(); if (showing && _suggestView.Visible) RefreshSuggestionsView(); }
                if (now - _lastBaselineSave >= 300) { _lastBaselineSave = now; SaveBaselines(); }
                if (now - _lastResumeSave >= 120) { _lastResumeSave = now; SaveSession(false); }
                if (!_demo && now - _lastDnsSeed >= 120) { _lastDnsSeed = now; ThreadPool.QueueUserWorkItem(_ => _monitor.Names.SeedFromWindowsDnsCache()); }

                if (showing && now - _lastCoverCheck > 1) { _lastCoverCheck = now; _covered = CoveredByFullscreenApp(); }
                // The logo's radar sweep keeps turning on every tab (about 30 fps is plenty for it).
                if (showing && !_covered && now - _lastLogo >= 0.033)
                {
                    _header.Tick((float)Math.Min(0.1, now - _lastLogo));
                    _lastLogo = now;
                }
                else if (!showing || _covered) _lastLogo = now;
                if (showing && !_covered && _livePanel.Visible)
                {
                    // full frame rate while AllScope is focused, half while something else has focus,
                    // and none at all while a fullscreen game covers it
                    bool focused = ActiveForm == this;
                    if (focused || (_frame++ & 1) == 0)
                    {
                        float rdt = (float)(now - _lastRadar);
                        _lastRadar = now;
                        if (_radar.Visible) { _radar.Advance(rdt); _radar.Invalidate(); }
                        else if (_globe.Visible) { _globe.Advance(rdt); _globe.Invalidate(); }
                        else _liveList.Tick(rdt);
                        _appList.Tick(rdt);
                        _appList.Invalidate(new Rectangle(0, 0, Theme.S(64), _appList.RowHeight));
                    }
                }
                else _lastRadar = now;
                FlushBalloons(now, showing);
            }
            catch (Exception ex) { Log.Write("Frame: " + ex); }
        }

        /// <summary>True when another app is fullscreen on the monitor AllScope is on (so nobody can see the animation).</summary>
        bool CoveredByFullscreenApp()
        {
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == Handle || fg == Native.GetShellWindow()) return false;
                var cls = new StringBuilder(64);
                Native.GetClassName(fg, cls, cls.Capacity);
                string c = cls.ToString();
                if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return false;   // the desktop isn't a game
                Native.RECT r;
                if (!Native.GetWindowRect(fg, out r)) return false;
                var screen = Screen.FromHandle(fg);
                if (screen.DeviceName != Screen.FromHandle(Handle).DeviceName) return false;
                var b = screen.Bounds;
                return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
            }
            catch { return false; }
        }

        void LoadIcons(Snapshot snap)
        {
            foreach (var av in snap.Apps)
            {
                var app = av.App;
                if (app.IconTried) continue;
                app.IconTried = true;
                try
                {
                    if (!string.IsNullOrEmpty(app.ExePath) && File.Exists(app.ExePath))
                        using (var ic = Icon.ExtractAssociatedIcon(app.ExePath))
                            if (ic != null) app.Icon = ic.ToBitmap();
                }
                catch { }
            }
        }

        DateTime _lastRunningScan;

        /// <summary>Which programs are running, so apps that have closed can drop off the map (every 5 s, off the UI thread).</summary>
        void ScanRunning()
        {
            if (_demo || (DateTime.UtcNow - _lastRunningScan).TotalSeconds < 5) return;
            _lastRunningScan = DateTime.UtcNow;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var p in System.Diagnostics.Process.GetProcesses()) { try { set.Add(p.ProcessName.ToLowerInvariant()); } catch { } finally { p.Dispose(); } }
                    ViewModel.Running = set;
                }
                catch { }
            });
        }

        /// <summary>How recent "active" is for the map and globe's Active only filter.</summary>
        long ActiveWindowTicks { get { return Math.Max(1, _settings.ActiveSeconds) * TimeSpan.TicksPerSecond; } }

        /// <summary>The choices for how far back "Active only" looks.</summary>
        static readonly int[] ActiveChoices = { 5, 15, 30, 60, 300 };
        static string ActiveLabel(int sec) { return sec < 60 ? sec + " s" : sec % 60 == 0 ? (sec / 60) + " min" : sec + " s"; }

        void SetActiveSeconds(int sec)
        {
            _settings.ActiveSeconds = sec;
            _settings.Save();
            if (_activeBtn != null) { _activeBtn.Text = "Active Only (last " + ActiveLabel(sec) + ")"; _liveBar.Relayout(); _activeBtn.Invalidate(); }
            RefreshViews();
        }

        void RefreshViews()
        {
            ScanRunning();
            ViewModel.KeepKey = _appList.SelectedKey;
            var snap = ViewModel.Build(_monitor, _settings, _up, _down);
            _snap = snap;
            LoadIcons(snap);
            ApplyBlockState(snap);
            BuildFullSnapshot();
            BuildUsage();

            string keep = _appList.SelectedKey;
            _appList.GamesOnly = _settings.GamesOnly;
            _appList.SetData(snap, keep);
            string focus = _appList.SelectedKey;
            AppView focusView = null;
            if (focus != null) snap.ByKey.TryGetValue(focus, out focusView);

            // radar ("Active only": just the servers that moved data in the last few seconds, and the apps using them)
            bool activeOnly = _settings.ActiveOnly;
            long activeSince = DateTime.UtcNow.Ticks - ActiveWindowTicks;
            var rApps = snap.Apps.Where(av => !activeOnly || av.App.Key == focus || av.Dests.Values.Any(dv => dv.LastSeen >= activeSince)).Select(av => new RadarApp
            {
                Key = av.App.Key, Name = av.App.Name, Grade = av.Grade, Icon = av.App.Icon,
                Sent = av.Sent, Recv = av.Recv, UpRate = av.UpRate, Trackers = av.TrackerCount, Blocked = av.InternetBlocked
            }).ToList();
            var groups = new Dictionary<string, RadarDest>();
            var hostSets = new Dictionary<string, List<string>>();
            var appSets = new Dictionary<string, HashSet<string>>();
            IEnumerable<AppView> scope = focusView != null ? new[] { focusView } : (IEnumerable<AppView>)snap.Apps;
            double up = 0, down = 0;
            foreach (var av in scope)
            {
                up += av.UpRate; down += av.DownRate;
                foreach (var dv in av.Dests.Values)
                {
                    if (activeOnly && dv.LastSeen < activeSince) continue;
                    string key = dv.Class.GroupKey;
                    RadarDest rd;
                    if (!groups.TryGetValue(key, out rd))
                    {
                        rd = new RadarDest { Key = key, Label = dv.Class.Company, Cat = dv.Class.Cat, FirstAppKey = av.App.Key, Note = dv.Class.Note, Guess = dv.Class.IsGuess, Blocked = true, Self = dv.Class.Self };
                        groups[key] = rd;
                        hostSets[key] = new List<string>();
                        appSets[key] = new HashSet<string>();
                    }
                    rd.Sent += dv.Sent;
                    if (!dv.Blocked) rd.Blocked = false;
                    rd.Users = UsageLines(key);
                    rd.Recv += dv.Recv;
                    if (!dv.Class.IsGuess) rd.Guess = false;
                    if (!hostSets[key].Contains(dv.Display)) hostSets[key].Add(dv.Display);
                    appSets[key].Add(av.App.Key);
                }
            }
            foreach (var kv in groups)
            {
                var hs = hostSets[kv.Key];
                kv.Value.Hosts = string.Join(", ", hs.Take(3)) + (hs.Count > 3 ? " (+" + (hs.Count - 3) + " more)" : "");
                kv.Value.Apps = appSets[kv.Key].Count;
            }
            _radar.Title = focusView != null ? focusView.App.Name : AllTitle();
            _radar.Live = !_monitor.Paused;
            _radar.Status = _monitor.Paused ? "PAUSED" : "LIVE";
            _radar.EmptyMessage = activeOnly ? "Nothing is moving data right now" : _settings.GamesOnly && snap.HiddenApps > 0 ? "No games talking to the internet yet" : "Waiting for network activity...";
            _radar.EmptyHint = activeOnly ? "\"Active Only\" is on: servers show up here while data is going to or from them (the last " + ActiveLabel(_settings.ActiveSeconds) + "). Click it again to see every server so far."
                : _settings.GamesOnly
                ? "Start a game and AllScope will map every company it talks to." + (snap.HiddenApps > 0 ? "\n(" + snap.HiddenApps + " other apps are hidden. Switch to \"All Apps\" to see them.)" : "")
                : "Anything on this PC that uses the internet will show up here.";
            _radar.SetModel(rApps, groups.Values.ToList(), up, down, focus);
            if (_globe.Visible) UpdateGlobe(scope, up, down);
            if (focusView != null)
            {
                bool canAct = focusView.App.Kind != AppKind.System && !Safety.IsProtectedPath(focusView.App.ExePath);
                _radar.SetActions(true, UnblockedTrackerGroups(focusView).Count, focusView.TrackerCount, focusView.InternetBlocked, canAct);
            }
            else _radar.SetActions(false, 0, 0, false, false);

            // table (a selected server shows every app that ever used it, from all apps)
            List<DestView> rows;
            if (_serverFilter != null)
            {
                rows = _fullSnap.Apps.SelectMany(a => a.Dests.Values).Where(d => d.Class.GroupKey == _serverFilter).ToList();
                _table.SetRows(rows, true);
                string company = rows.Count > 0 ? rows[0].Class.Company : "this server";
                int apps = rows.Select(r => r.App.App.Key).Distinct().Count();
                _tableCard.Title = "SERVER";
                _tableCard.SetSubtitle(company + "  ·  used by " + apps + (apps == 1 ? " app" : " apps") + " this session, including closed connections");
            }
            else
            {
                rows = focusView != null ? focusView.Dests.Values.ToList() : snap.Apps.SelectMany(a => a.Dests.Values).ToList();
                _table.SetRows(rows, focusView == null);
                _tableCard.Title = "SERVERS";
                _tableCard.SetSubtitle((focusView != null ? focusView.App.Name : (_settings.GamesOnly ? "all games" : "all apps")) + "  ·  " + rows.Count + " destinations  ·  click a column to sort");
            }
            _detail.UsedBy = _table.SelectedRow != null ? UsageText(_table.SelectedRow.Class.GroupKey) : null;
            _detail.SetRow(_table.SelectedRow);

            // header
            _header.Sent = snap.Sent;
            _header.Recv = snap.Recv;
            _header.Trackers = snap.TrackerCompanies;
            _header.Apps = snap.Apps.Count;
            _header.Blocked = _blockedTotal;
            UpdateHeaderStats(snap);
            SetStatus(snap);
            _header.Invalidate();
            if (_liveList.Visible) _liveList.SetData(snap, focus);

            Announce(snap);
            ExtendBlocks(_clock.Elapsed.TotalSeconds);
            UpdateTray();
        }

        string _flash; DateTime _flashAt;

        /// <summary>Shows a short message under the logo for a few seconds (whatever tab is open).</summary>
        void Flash(string text)
        {
            _flash = text; _flashAt = DateTime.UtcNow;
            _header.StatusText = "✓ " + text; _header.StatusColor = Theme.Good; _header.Invalidate();
        }

        void SetStatus(Snapshot snap)
        {
            string text;
            Color col = Theme.TextDim;
            if (_flash != null && (DateTime.UtcNow - _flashAt).TotalSeconds < 8) { text = "✓ " + _flash; col = Theme.Good; }
            else if (_demo) { text = "Demo mode  ·  made-up apps and sample traffic"; col = Theme.Warn; }
            else if (_etw == null || (!_etw.Running && _etw.Error != null)) { text = _etw != null && _etw.Error != null ? _etw.Error : "Not monitoring"; col = Theme.Bad; }
            else if (_monitor.Paused) { text = "Paused. Click Monitoring to resume"; col = Theme.Warn; }
            else if (_monitor.Events == 0 && _clock.Elapsed.TotalSeconds > 20) { text = "No network events received yet..."; col = Theme.Warn; }
            else
            {
                text = "Keeping an eye out" + (_etw.DnsEnabled ? "" : " (hostnames limited)");
                if (snap.HiddenApps > 0) text += "  ·  " + snap.HiddenApps + " non-game apps hidden";
            }
            _header.StatusText = text;
            _header.StatusColor = col;
        }

        void Announce(Snapshot snap)
        {
            long readyBefore = DateTime.UtcNow.AddSeconds(-4).Ticks;
            foreach (var av in snap.Apps)
            {
                foreach (var dv in av.Dests.Values.OrderBy(d => d.Endpoints.Min(ep => ep.FirstSeen)))
                {
                    var c = dv.Class;
                    string key = av.App.Key + "\n" + (c.Cat == Category.Gameplay ? "gameplay|" + c.Company : dv.Display);
                    if (_announced.Contains(key)) continue;
                    bool ready = c.Cat == Category.Gameplay || c.Conf == Confidence.Owner || c.Conf == Confidence.Reverse
                                 || dv.Endpoints.Any(ep => ep.Host != null) || dv.Endpoints.Min(ep => ep.FirstSeen) < readyBefore;
                    if (!ready) continue;
                    _announced.Add(key);
                    bool tracker = c.Info.IsTracker && !c.IsGuess && _trackersAnnounced.Add(av.App.Key + "\n" + c.GroupKey);
                    _feed.Add(new FeedItem { App = av.App.Name, Dest = c.Cat == Category.Gameplay ? "game server" : dv.Display, Company = c.Company, Cat = c.Cat, IsTracker = tracker, GroupKey = c.GroupKey, Self = c.Self });
                    if (tracker)
                    {
                        _radar.ShowBanner("NEW TRACKER DETECTED", av.App.Name + "  →  " + c.Company + "  (" + c.Info.Label + ")", c.Info.Color);
                        _pendingBalloon.Add(av.App.Name + " → " + c.Company);
                    }
                }
            }
        }

        void FlushBalloons(double now, bool showing)
        {
            if (_pendingBalloon.Count == 0) return;
            if (showing || !_settings.Notify || _tray == null) { _pendingBalloon.Clear(); return; }
            if (now - _lastBalloon < 15) return;
            _lastBalloon = now;
            string body = _pendingBalloon.Count == 1 ? _pendingBalloon[0] : string.Join("\n", _pendingBalloon.Take(3)) + (_pendingBalloon.Count > 3 ? "\n+" + (_pendingBalloon.Count - 3) + " more" : "");
            try { _tray.ShowBalloonTip(5000, _pendingBalloon.Count == 1 ? "New tracker detected" : _pendingBalloon.Count + " new trackers detected", body, ToolTipIcon.Warning); } catch { }
            _pendingBalloon.Clear();
        }

        // ------------------------------------------------------------------ actions

        void SelectTableGroup(string groupKey)
        {
            for (int i = 0; i < _table.Rows.Count; i++)
            {
                if (_table.Rows[i].Class.GroupKey == groupKey) { _table.SelectedIndex = i; break; }
            }
        }

        void TogglePause()
        {
            _monitor.Paused = !_monitor.Paused;
            _header.Pause.On = !_monitor.Paused;
            _header.Pause.Text = _monitor.Paused ? "Paused" : "Monitoring";
            _header.Pause.Glyph = _monitor.Paused ? "pause" : "dot";
            _header.Pause.OnColor = Theme.Good;
            _header.RelayoutButtons();
            _liveBar.Relayout();
            _feed.Add(new FeedItem { IsInfo = true, Text = _monitor.Paused ? "Monitoring paused." : "Monitoring resumed." });
            RefreshViews();
        }

        string AllTitle()
        {
            string k = _settings.AppKind == 0 ? "All Games" : _settings.AppKind == 1 ? "All Software" : "All Apps";
            return k + (_settings.AppState == 1 ? " (closed)" : "");
        }

        /// <summary>The apps card's Filter menu: what kind of apps, and running now / history.</summary>
        void ShowAppFilterMenu()
        {
            var m = DarkMenus.New();
            m.Items.Add(new ToolStripLabel("SHOW") { ForeColor = Theme.TextFaint, Font = Theme.TinyBold });
            string[] kinds = { "Games, launchers and anti-cheat", "Other software", "Everything" };
            for (int i = 0; i < 3; i++) { int k = i; var it = DarkMenus.Item(kinds[i], () => SetAppFilter(k, _settings.AppState)); it.Checked = _settings.AppKind == i; m.Items.Add(it); }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripLabel("WHEN") { ForeColor = Theme.TextFaint, Font = Theme.TinyBold });
            string[] states = { "Running now", "History (closed since AllScope started)", "Both" };
            for (int i = 0; i < 3; i++) { int st = i; var it = DarkMenus.Item(states[i], () => SetAppFilter(_settings.AppKind, st)); it.Checked = _settings.AppState == i; m.Items.Add(it); }
            var r = _appsCard.ActionBounds;
            m.Show(_appsCard, new Point(r.Left, r.Bottom + Theme.S(4)));
        }

        void SetAppFilter(int kind, int state)
        {
            _settings.AppKind = kind; _settings.AppState = state;
            _settings.Save();
            ApplySettingsToUi();
            _appList.SetSelectedSilently(0);
            _radar.Reset();
            RefreshViews();
        }

        void ResetStats()
        {
            _monitor.Reset();
            _radar.Reset();
            _announced.Clear();
            _trackersAnnounced.Clear();
            _up.Clear();
            _down.Clear();
            ForgetSavedSession();
            _feed.Add(new FeedItem { IsInfo = true, Text = "Stats reset." });
            RefreshViews();
        }

        void TakeSnapshot()
        {
            try
            {
                using (var bmp = _globe.Visible ? _globe.Snapshot() : _radar.Snapshot())
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AllScope");
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, "AllScope-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                    bmp.Save(file, ImageFormat.Png);
                    bool copied = false;
                    try { Clipboard.SetImage(bmp); copied = true; } catch { }
                    _feed.Add(new FeedItem { IsInfo = true, Text = "Snapshot saved to Pictures\\AllScope" + (copied ? " and copied. Paste it straight into Discord." : ".") });
                }
            }
            catch (Exception ex) { _feed.Add(new FeedItem { IsInfo = true, Text = "Snapshot failed: " + ex.Message }); }
        }

        void CopySummary(string appKey)
        {
            try
            {
                AppView av = null;
                if (appKey != null) _snap.ByKey.TryGetValue(appKey, out av);
                string text = av != null ? Report.TextSummary(av, DateTime.Now - _started) : Report.TextSummaryAll(_snap, DateTime.Now - _started);
                Clipboard.SetText(text);
                _feed.Add(new FeedItem { IsInfo = true, Text = "Summary copied" + (av != null ? " for " + av.App.Name : "") + ". Paste it anywhere." });
            }
            catch (Exception ex) { _feed.Add(new FeedItem { IsInfo = true, Text = "Copy failed: " + ex.Message }); }
        }

        void ExportReport()
        {
            try
            {
                using (var dlg = new SaveFileDialog
                {
                    Filter = "Web page (*.html)|*.html",
                    FileName = "AllScope-report-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm") + ".html",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    File.WriteAllText(dlg.FileName, Report.Html(_snap, DateTime.Now - _started, _settings.GamesOnly), new UTF8Encoding(false));
                    _feed.Add(new FeedItem { IsInfo = true, Text = "Report saved: " + Path.GetFileName(dlg.FileName) });
                    SafeStart(dlg.FileName, null);
                }
            }
            catch (Exception ex) { _feed.Add(new FeedItem { IsInfo = true, Text = "Export failed: " + ex.Message }); }
        }

        AppView FocusedApp()
        {
            string key = _appList.SelectedKey;
            AppView av;
            return key != null && _snap.ByKey.TryGetValue(key, out av) ? av : null;
        }

        void ShowDestMenuFor(DestView row, Point screenPos)
        {
            ShowDestMenu(row.Class.GroupKey, row.Class.Company, row.Class.Cat == Category.Gameplay ? null : row.Display, row.App.App, screenPos);
        }

        void OnRadarRightClick(string key, bool isApp, Point screenPos)
        {
            if (isApp)
            {
                AppView av;
                if (_snap.ByKey.TryGetValue(key, out av)) ShowAppMenu(av, screenPos);
                return;
            }
            var focus = FocusedApp();
            DestView sample = null;
            foreach (var av in focus != null ? new[] { focus } : _snap.Apps.ToArray())
                foreach (var dv in av.Dests.Values)
                    if (dv.Class.GroupKey == key && (sample == null || dv.Sent > sample.Sent)) sample = dv;
            if (sample == null) return;
            ShowDestMenu(key, sample.Class.Company, sample.Class.Cat == Category.Gameplay ? null : sample.Display, focus != null ? focus.App : null, screenPos);
        }

        /// <summary>Demo mode: 0 = not blocked, 1 = hosts-blocked (lookup answered 0.0.0.0), 2 = firewall-blocked (silent).</summary>
        int DemoBlockState(int pid, string host, string ip)
        {
            var app = _monitor.Processes.TryGetApp(pid);
            string appKey = app != null ? app.Key : null;
            if (appKey != null && _blocks.ForApp(appKey) != null) return 2;
            if (host != null && _blocks.ForHost(host) != null) return 1;
            foreach (var r in _blocks.Rules())
                if (r.Ips.Contains(ip) && (r.Scope == BlockScope.Everywhere || r.AppKey == appKey)) return 2;
            return 0;
        }

        void ShowAbout()
        {
            using (var f = new AboutForm()) f.ShowDialog(this);
        }

        static void SafeStart(string file, string args)
        {
            try
            {
                // AllScope runs as administrator: start pages, files and folders as the signed-in user instead
                UserShell.Start(file, args ?? "", null);
            }
            catch (Exception ex) { Log.Write("Start " + file + ": " + ex.Message); }
        }

        // ------------------------------------------------------------------ tray / lifetime

        void ShowFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        void ExitApp()
        {
            _exiting = true;
            Close();
        }

        void RestoreWindowPlacement()
        {
            string size = _demo ? Program.Arg("--size") : null;   // screenshots at a given size
            if (size != null)
            {
                var p = size.Split('x');
                int w, h;
                if (p.Length == 2 && int.TryParse(p[0], out w) && int.TryParse(p[1], out h)) { StartPosition = FormStartPosition.Manual; Bounds = new Rectangle(0, 0, w, h); }
                return;
            }
            var r = _settings.WindowRect;
            if (r.IsEmpty) return;
            // only if it's still (mostly) on a screen: monitors get unplugged
            var screen = Screen.AllScreens.FirstOrDefault(sc => { var i = Rectangle.Intersect(sc.WorkingArea, r); return i.Width >= 200 && i.Height >= 150; });
            if (screen == null) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(r.X, r.Y, Math.Min(r.Width, screen.WorkingArea.Width), Math.Min(r.Height, screen.WorkingArea.Height));
            if (_settings.WindowMax) WindowState = FormWindowState.Maximized;
        }

        void SaveWindowPlacement()
        {
            try
            {
                if (_demo || _fullScreen || WindowState == FormWindowState.Minimized) return;
                var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                if (r.Width < 200 || r.Height < 150) return;
                bool max = WindowState == FormWindowState.Maximized;
                if (r == _settings.WindowRect && max == _settings.WindowMax) return;
                _settings.WindowRect = r; _settings.WindowMax = max;
                _settings.Save();
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveWindowPlacement();
            if (!_exiting && e.CloseReason == CloseReason.UserClosing && _settings.CloseToTray && _tray != null)
            {
                e.Cancel = true;
                Hide();
                if (!_settings.TrayHintShown)
                {
                    _settings.TrayHintShown = true;
                    _settings.Save();
                    try { _tray.ShowBalloonTip(6000, "AllScope is still watching", "It keeps monitoring from the tray. Right-click the tray icon to exit.", ToolTipIcon.Info); } catch { }
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            SaveBaselines();
            SaveSession(true);
            ShutdownModules();
            try { if (_etw != null) _etw.Dispose(); } catch { }
            try { if (_demoFeeder != null) _demoFeeder.Dispose(); } catch { }
            try { _monitor.Dispose(); } catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            _settings.Save();
            base.OnFormClosed(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            EggKey(keyData);
            if (keyData == (Keys.Control | Keys.Q)) { ExitApp(); return true; }
            if (keyData == Keys.F11 && _tabs.Selected == TabStrip.LiveMap) { ToggleFullScreen(); return true; }
            if (keyData == Keys.Escape && _fullScreen) { ToggleFullScreen(); return true; }
            bool networkTab = _tabs.Selected == TabStrip.LiveMap || _tabs.Selected == TabStrip.Suggestions;
            if (networkTab && keyData == Keys.Escape && _appList.SelectedIndex > 0) { _appList.SelectedIndex = 0; return true; }
            if (networkTab && keyData == (Keys.Control | Keys.C) && !(ActiveControl is TextBoxBase) && !(ActiveControl is DataGridView)) { CopySummary(_appList.SelectedKey); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    internal sealed class AboutForm : Form
    {
        public AboutForm()
        {
            Text = "About AllScope";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.S(620), Theme.S(640));

            var sb = new StringBuilder();
            sb.AppendLine("AllScope " + UpdateCheck.Current.ToString(3) + ": LeakScope's network monitor (Live Network Map), with the Connection tab from DropScope " + DropScope.UI.ConnectionView.EngineVersion + " and the Memory tab from MemScope " + MemScope.UI.MemoryView.EngineVersion + ")");
            sb.AppendLine();
            sb.AppendLine("Free, with no ads or tracking. Download, source code and updates: " + UpdateCheck.RepoUrl.Replace("https://", ""));
            sb.AppendLine();
            sb.AppendLine("Three tools in one, with a Home tab that sums them up. The Live Network Map shows which servers your games (and other apps) talk to, how much data they send, and what kind of company runs each server. The Connection tab finds where network drops and lag spikes start, and the Memory tab shows where your RAM goes. Suggestions collects what's worth a look from all three.");
            sb.AppendLine();
            sb.AppendLine("HOW IT WORKS");
            sb.AppendLine("It reads Windows' own built-in network event log (ETW), the same source Resource Monitor uses. It never injects into a game, hooks anything or reads game memory, so it doesn't touch anti-cheat. That's also why it needs administrator rights.");
            sb.AppendLine();
            sb.AppendLine("WHAT IT CAN'T SEE");
            sb.AppendLine("The contents. Almost all game traffic is encrypted (HTTPS/TLS), so AllScope shows where data goes and how much, not what's inside. It also can't see what a company does with data once it arrives. The categories tell you what kind of business that company is in, and ad networks and data brokers exist to use data for advertising.");
            sb.AppendLine();
            sb.AppendLine("CATEGORIES");
            foreach (var c in Categories.All)
                if (c.Id != Category.Local) sb.AppendLine("•  " + c.Label + ": " + c.Description);
            sb.AppendLine();
            sb.AppendLine("SUGGESTIONS");
            sb.AppendLine("The Suggestions tab lists what's worth a look: trackers, apps sending far more than they usually do (AllScope learns each app's normal amount after about 20 minutes of activity), big one-way uploads, heavy telemetry, background uploads and unidentified servers. It also explains things that look odd but are normal, like Discord using Google Cloud.");
            sb.AppendLine();
            sb.AppendLine("WHO USED A SERVER");
            sb.AppendLine("Click any server on the radar, in the live feed or in a suggestion to see every app that has talked to it this session, including connections that already closed.");
            sb.AppendLine();
            sb.AppendLine("BLOCKING AND ENDING TASKS");
            sb.AppendLine("Right-click a game or a server (in the list, the table or on the radar), or use the buttons under the radar when a game is selected.");
            sb.AppendLine("•  Block trackers / block a server for every app: its hostnames go into a marked section of the Windows hosts file, so lookups for them fail. AllScope counts every lookup that gets stopped.");
            sb.AppendLine("•  Block a server for one app, or block an app's internet completely: a Windows Firewall rule named \"AllScope block ...\".");
            sb.AppendLine("•  End task: force-closes every process belonging to the app.");
            sb.AppendLine("Blocks stay in place when AllScope is closed. Undo them on the Blocks & Changes tab (or Remove All Blocks before you delete AllScope). Windows' own components can't be blocked or ended, and Microsoft servers can only be blocked per app.");
            sb.AppendLine();
            sb.AppendLine("CONNECTION TAB (was DropScope)");
            sb.AppendLine("Pings every hop between your PC and the internet once a second (this PC, the mesh node or switch you plug into, your router, the ISP's first routers and three public servers) and records your adapter's link, speed, errors and the relevant Windows logs. A real fault affects everything beyond it, so each incident is pinned on the first hop where trouble starts and carries through. Click an incident to see which apps were using the network then, and whether RAM was short. Fixes run in a normal, visible PowerShell window and most have an Undo. Setup and sessions are shared with DropScope (Documents\\DropScope).");
            sb.AppendLine();
            sb.AppendLine("MEMORY TAB (was MemScope)");
            sb.AppendLine("Samples RAM every 15 seconds and points out leaks (steady growth for hours, never coming back down), idle background apps, oversized apps and the moments you actually ran short. Nothing changes without asking, and it never empties the standby list. Sessions are shared with MemScope (Documents\\MemScope).");
            sb.AppendLine();
            sb.AppendLine("PRIVACY GRADE");
            sb.AppendLine("Based on how many advertising, marketing, analytics, telemetry and crash-reporting companies an app sent data to. A = none, F = lots. A \"?\" means AllScope guessed from the server's name.");
            sb.AppendLine();
            sb.AppendLine("GLOBE");
            sb.AppendLine("The Globe button on the Live Network Map shows the same traffic by country: your country in the middle, an arc to every country a server sits in. It uses DB-IP's free country list, which AllScope downloads only after you click the button on the globe and then refreshes about once a month. Every lookup happens on this PC. A country is where an address is registered, which for big cloud and CDN companies isn't always where the machine physically is.");
            sb.AppendLine();
            sb.AppendLine("YOUR PRIVACY");
            sb.AppendLine("AllScope doesn't collect or send anything about you. What it does fetch from the internet: optional lookups to the public internet registries (RDAP) to find out who owns unnamed servers (turn them off under Options), the Connection tab's pings to the hops you set up, a check of GitHub for a new version every few hours (also under Options), a DNS lookup now and then to Cloudflare's 1.1.1.1 while connection monitoring is on, and, only when you ask for them, DB-IP's country list for the globe, the IEEE list of network-card makers for the device scan, and Cloudflare's speed test for the download check. Each of these shows up in AllScope's own map and list, tagged ALLSCOPE with what it was for.");
            sb.AppendLine();
            sb.AppendLine("CREDITS");
            sb.AppendLine("IP Geolocation by DB-IP (db-ip.com), used under CC BY 4.0. World outlines from Natural Earth (public domain) via world-atlas. Device makers from the IEEE registry.");

            var text = new TextBox
            {
                Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.Panel, ForeColor = Theme.Text, Font = Theme.Ui, Text = sb.ToString().Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"),
                Location = new Point(Theme.S(22), Theme.S(20)), Size = new Size(Theme.S(576), Theme.S(550)), TabStop = false,
            };
            var ok = new FlatButton("Close") { Location = new Point(Theme.S(620 - 22 - 100), Theme.S(590)), Size = new Size(Theme.S(100), Theme.S(32)), BackColor = Theme.Panel, On = true };
            ok.Click += (s, e) => Close();
            var gh = new FlatButton("AllScope on GitHub") { BackColor = Theme.Panel, Height = Theme.S(32) };
            gh.Width = Math.Max(Theme.S(150), gh.PreferredWidth());
            gh.Location = new Point(Theme.S(22), ok.Top);
            gh.Click += (s, e) => { try { UserShell.Start(UpdateCheck.RepoUrl, "", null); } catch (Exception ex) { Log.Write("Open GitHub: " + ex.Message); } };
            Controls.Add(text);
            Controls.Add(gh);
            Controls.Add(ok);
            CancelButton = null;
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            Shown += (s, e) => { text.SelectionStart = 0; text.SelectionLength = 0; ok.Focus(); };
        }
    }
}
