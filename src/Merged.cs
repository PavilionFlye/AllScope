using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using DropScope.UI;
using MemScope.UI;
using DS = DropScope.Core;
using MSC = MemScope.Core;

namespace AllScope
{
    /// <summary>
    /// The Connection (DropScope) and Memory (MemScope) tabs, and how they feed the rest of AllScope:
    /// one tray icon, one Suggestions list, and cross-checks (which apps were using the network when the connection
    /// dropped, whether RAM was short at the time, and what a memory-hungry app also sends).
    /// </summary>
    internal sealed partial class MainForm
    {
        ConnectionView _connView;
        MemoryView _memView;
        HomeView _homeView;
        readonly LiveListView _liveList = new LiveListView();
        ButtonRow _liveBar;
        PillTabs _mapMode;
        FlatButton _zoomIn, _zoomOut, _zoomReset, _expandAll, _fullBtn, _allAppsBtn, _activeBtn;
        Card _radarFrame;
        Panel _sRight, _sBottom;
        Panel _sLeft;
        double _lastTabTags, _lastHome, _lastUpSample;
        long _lastUpTotal = -1;
        readonly Queue<float> _upSpark = new Queue<float>();

        // ------------------------------------------------------------------ setup

        void BuildModules()
        {
            _connView = new ConnectionView { Dock = DockStyle.Fill, Visible = false };
            _memView = new MemoryView { Dock = DockStyle.Fill, Visible = false };
            if (_demo)
            {
                _connView.DemoKey = Program.Arg("--demo-conn") ?? "backhaul";
                _memView.DemoKey = Program.Arg("--demo-mem") ?? "app_leak";
            }
            // demo: the example day is in the past, so show what the made-up games are doing now instead
            _connView.NetworkAppsAt = _demo ? (Func<long, long, List<string>>)((a, b) => NetworkAppsAt(UnixMs - Math.Min(b - a, 120000), UnixMs)) : NetworkAppsAt;
            _connView.MemoryNoteAt = (a, b) => _memView.PressureNote(a, b);
            _connView.StateChanged += () => { BuildSuggestions(); if (_suggestView.Visible) RefreshSuggestionsView(); UpdateTray(); };
            _memView.Analyzed += () => { BuildSuggestions(); if (_suggestView.Visible) RefreshSuggestionsView(); UpdateTray(); };
            _memView.NetworkNoteFor = NetworkNoteForMemoryGroup;
            _memView.ReadsClicked += ShowReadsExplanation;
            _memView.Checked += note =>
            {
                string what = note.Contains(": ") ? note.Substring(note.IndexOf(": ") + 2) : note;
                int paren = what.IndexOf(" (");
                Flash("Memory re-checked: " + (paren > 0 ? what.Substring(0, paren) : what));
                _feed.Add(new FeedItem { IsInfo = true, Text = "Memory " + char.ToLower(note[0]) + note.Substring(1) + "." });
                BuildSuggestions(); if (_suggestView.Visible) RefreshSuggestionsView();
            };

            _homeView = new HomeView { Dock = DockStyle.Fill, Visible = false };
            _homeView.OpenTab += t => { if (t == TrackersStat) ShowTrackers(); else ShowTab(t); };
            _homeView.Hidden = _settings.HomeHidden;
            _homeView.CardLayout = _settings.HomeLayout;
            _homeView.LayoutChanged += () => { _settings.HomeLayout = _homeView.CardLayout; _settings.Save(); };
            _homeView.ModeChanged += SetBasicMode;
            _header.ModeChanged += SetBasicMode;
            _header.Order = (_settings.HeaderOrder ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            _header.Hidden = new HashSet<string>((_settings.HeaderHidden ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries));
            _header.LayoutChanged += () =>
            {
                _settings.HeaderOrder = string.Join("|", _header.Order);
                _settings.HeaderHidden = string.Join("|", _header.Hidden);
                _settings.Save();
            };
            _homeView.BasicMode = _settings.BasicMode;
            _homeView.CustomizeClicked += () =>
            {
                using (var f = new CustomizeHomeForm(_settings.HomeHidden, () => { _homeView.VisibilityChanged(); _settings.HomeLayout = _homeView.CardLayout; _settings.Save(); }, () => _homeView.ResetLayout())) f.ShowDialog(this);
            };
            _homeView.OpenApp += key => ShowOnMap(key);
            _homeView.OpenSuggestion += key =>
            {
                ShowTab(TabStrip.Suggestions);
                if (_appList.SelectedIndex != 0) { _appList.SelectedIndex = 0; RefreshSuggestionsView(); }
                int i = _suggestView.List.Items.FindIndex(s => s.Key == key);
                if (i >= 0) _suggestView.List.SelectedIndex = i;
            };
            _liveList.AppClicked += key =>
            {
                if (key == _appList.SelectedKey) { _appList.SelectedIndex = 0; return; }
                int i = _appList.Apps.FindIndex(a => a.App.Key == key);
                if (i >= 0) _appList.SelectedIndex = i + 1;
            };
            _liveList.DestClicked += key => ShowServer(key);
            _liveList.RowContextMenu += (key, isApp, pt) => OnRadarRightClick(key, isApp, pt);
            _liveList.SortCol = _settings.LiveSort; _liveList.SortDesc = _settings.LiveSortDesc;
            _liveList.SortChanged += () => { _settings.LiveSort = _liveList.SortCol; _settings.LiveSortDesc = _liveList.SortDesc; _settings.Save(); _liveList.SetData(_snap, _appList.SelectedKey); };
            BuildBlocksTab();
            BuildDiskTab();
            BuildHeatTab();
            BuildDriversTab();
            BuildAudioTab();
            UndoFileWatch();
            BuildDownloadCheck();
            BuildGlobe();
            StartUpdateChecks();
        }

        // ------------------------------------------------------------------ Live Network Map toolbar (map / list, zoom, network buttons)

        void BuildLiveBar()
        {
            if (_centerBtn == null) { _centerBtn = new FlatButton("Center: This PC ▾") { Glyph = "filter" }; _centerBtn.Click += (s, e) => CenterMenu(); }
            _liveBar = new ButtonRow { Dock = DockStyle.Top, Height = Theme.S(42), Padding = new Padding(Theme.S(10), Theme.S(6), Theme.S(10), Theme.S(2)) };
            _mapMode = new PillTabs("Map", "Globe", "List") { Height = Theme.S(30) };
            // always opens on the map; List is one click away (and stays for the rest of the session)
            _settings.LiveList = false;
            _mapMode.Selected = 0;
            _mapMode.SelectedChanged += (s, e) => SetLiveMode(_mapMode.Selected);
            _zoomOut = new FlatButton("−") { };
            _zoomIn = new FlatButton("+") { };
            _zoomReset = new FlatButton("Fit") { Glyph = "dot" };
            _zoomOut.Click += (s, e) => { if (_globe.Visible) _globe.ZoomBy(1 / 1.6f); else _radar.ZoomBy(1 / 1.6f); };
            _zoomIn.Click += (s, e) => { if (_globe.Visible) _globe.ZoomBy(1.6f); else _radar.ZoomBy(1.6f); };
            _zoomReset.Click += (s, e) => { if (_globe.Visible) _globe.ResetZoom(); else _radar.ResetZoom(); };
            _expandAll = new FlatButton("Expand All");
            _expandAll.Click += (s, e) =>
            {
                _liveList.SetAllExpanded(!_liveList.AllExpanded);
                _expandAll.Text = _liveList.AllExpanded ? "Collapse All" : "Expand All";
                _liveList.SetData(_snap, _appList.SelectedKey);
                _liveBar.Relayout();
            };
            _fullBtn = new FlatButton("Full Screen") { Glyph = "full" };
            // back to everything after clicking an app (same as Esc, or "All games" in the list)
            _allAppsBtn = new FlatButton("All Apps") { Glyph = "back", Enabled = false };
            _allAppsBtn.Click += (s, e) => { if (_appList.SelectedIndex > 0) _appList.SelectedIndex = 0; };
            _fullBtn.Click += (s, e) => ToggleFullScreen();
            // only the servers moving data right now (the last few seconds)
            _activeBtn = new FlatButton("Active Only (last " + ActiveLabel(_settings.ActiveSeconds) + ")") { Glyph = "pulse", On = _settings.ActiveOnly, OnColor = Theme.Good };
            // right-click: how far back counts as "active"
            _activeBtn.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var m = DarkMenus.New();
                var head = DarkMenus.Item("Count a server as active if it moved data in the last…", null); head.Enabled = false; m.Items.Add(head);
                foreach (int sec in ActiveChoices)
                {
                    int ss = sec;
                    var it = DarkMenus.Item("   " + ActiveLabel(sec), () => { SetActiveSeconds(ss); if (!_settings.ActiveOnly) { _settings.ActiveOnly = true; _activeBtn.On = true; _settings.Save(); RefreshViews(); } });
                    it.Checked = _settings.ActiveSeconds == sec;
                    m.Items.Add(it);
                }
                m.Show(_activeBtn, new Point(0, _activeBtn.Height + Theme.S(4)));
            };
            _activeBtn.Click += (s, e) =>
            {
                _settings.ActiveOnly = !_settings.ActiveOnly;
                _activeBtn.On = _settings.ActiveOnly;
                _settings.Save();
                _activeBtn.Invalidate();
                RefreshViews();
            };
            _radar.ZoomChanged += (s, e) => UpdateZoomButtons();
            _globe.ZoomChanged += (s, e) => UpdateZoomButtons();
            _header.Copy.Text = "Copy";
            _header.Export.Text = "Report";
            foreach (var b in new[] { _header.Pause, _header.Snapshot, _header.Copy, _header.Export, _zoomIn, _zoomOut, _zoomReset, _expandAll, _fullBtn, _allAppsBtn, _centerBtn, _activeBtn }) b.BackColor = Theme.Panel;
            _liveBar.AddLeft(_header.Pause);
            _liveBar.AddLeft(_mapMode);
            _liveBar.AddLeft(_centerBtn);
            _liveBar.AddLeft(_allAppsBtn);
            _liveBar.AddLeft(_activeBtn);
            _liveBar.AddLeft(_zoomOut);
            _liveBar.AddLeft(_zoomIn);
            _liveBar.AddLeft(_zoomReset);
            _liveBar.AddLeft(_expandAll);
            _liveBar.AddRight(_fullBtn);
            _liveBar.AddRight(_header.Export);
            _liveBar.AddRight(_header.Copy);
            _liveBar.AddRight(_header.Snapshot);
            SetLiveMode(0, false);
            UpdateZoomButtons();
        }

        /// <summary>0 = map, 1 = globe, 2 = list.</summary>
        void SetLiveMode(int mode, bool save = true)
        {
            bool list = mode == 2, globe = mode == 1;
            if (_settings.LiveList != list) { _settings.LiveList = list; if (save) _settings.Save(); }
            _liveList.Visible = list;
            _radar.Visible = mode == 0;
            _globe.Visible = globe;
            // (buttons are disabled rather than hidden, so the toolbar doesn't jump around)
            _header.Snapshot.Enabled = !list;   // the snapshot is a picture of the map or globe
            _expandAll.Enabled = list;
            _activeBtn.Enabled = !list;   // a map and globe filter
            UpdateZoomButtons();
            if (list) { _liveList.SetData(_snap, _appList.SelectedKey); _radar.Reset(); }
            if (globe) ShowGlobe();
            else _globe.Reset();
            _liveBar.Relayout();
        }

        // ------------------------------------------------------------------ full screen (Live Network Map only)

        bool _fullScreen;
        FormBorderStyle _fsBorder;
        FormWindowState _fsState;
        Rectangle _fsBounds;
        Padding _fsPadding;

        /// <summary>Just the map (or list) and its toolbar, filling the whole monitor. F11 or Esc to leave.</summary>
        void ToggleFullScreen()
        {
            SuspendLayout();
            if (!_fullScreen)
            {
                if (_tabs.Selected != TabStrip.LiveMap) ShowTab(TabStrip.LiveMap);
                _fsBorder = FormBorderStyle; _fsState = WindowState; _fsBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds; _fsPadding = Padding;
                _fullScreen = true;
                foreach (var c in new Control[] { _header, _tabs, _appsCard, _sLeft, _feedCard, _tableCard, _sRight, _sBottom }) c.Visible = false;
                Padding = new Padding(0);
                FormBorderStyle = FormBorderStyle.None;
                if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                Bounds = Screen.FromControl(this).Bounds;
                TopMost = false;
                _fullBtn.Text = "Exit Full Screen  (Esc)";
            }
            else
            {
                _fullScreen = false;
                FormBorderStyle = _fsBorder;
                Padding = _fsPadding;
                foreach (var c in new Control[] { _header, _tabs, _feedCard, _tableCard, _sRight, _sBottom }) c.Visible = true;
                SwitchTab();   // puts the apps list back
                Bounds = _fsBounds;
                if (_fsState == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
                _fullBtn.Text = "Full Screen";
            }
            ResumeLayout(true);
            _liveBar.Relayout();
            Activate();
        }

        void UpdateZoomButtons()
        {
            if (_globe.Visible)
            {
                _zoomReset.Enabled = _globe.Zoomed;
                _zoomOut.Enabled = _globe.Zoom > 1.01f;
                _zoomIn.Enabled = _globe.Zoom < GlobeView.MaxZoom - 0.01f;
                _zoomReset.Text = _globe.Zoom > 1.01f ? _globe.Zoom.ToString("0.0") + "×  Home" : "Home";
                _liveBar.Relayout();
                return;
            }
            bool z = !_settings.LiveList && _radar.Zoomed;
            bool map = !_settings.LiveList;
            _zoomReset.Enabled = z;
            _zoomOut.Enabled = map && _radar.Zoom > 1.01f;
            _zoomIn.Enabled = map && _radar.Zoom < RadarView.MaxZoom - 0.01f;
            _zoomReset.Text = z ? _radar.Zoom.ToString("0.0") + "×  Fit" : "Fit";
            _liveBar.Relayout();
        }

        // ------------------------------------------------------------------ header numbers from every monitor

        DownloadsPopup _downloads;

        /// <summary>What's downloading right now (DOWNLOAD in the top bar), with the way into the download-speed check.</summary>
        void ShowDownloads(Point at)
        {
            if (_downloads != null && !_downloads.IsDisposed) { _downloads.Close(); return; }
            _downloads = new DownloadsPopup(() => _fullSnap);
            _downloads.WhyClicked += () => { ShowDetail(TabStrip.Connection); _connView.ShowExtraPage(); };
            _downloads.AppClicked += key => ShowOnMap(key);
            _downloads.ShowAt(this, at);
        }

        /// <summary>Header "DOWNLOAD" number: what's downloading now, and why it might be slow.</summary>
        const int DownloadStat = 102;
        double _downSmooth;

        /// <summary>Bytes per second the way launchers show it (MB/s), e.g. "4.8 MB/s".</summary>
        static string RateText(double bytesPerSec)
        {
            if (bytesPerSec < 1000) return "0 KB/s";
            if (bytesPerSec < 1e6) return (bytesPerSec / 1e3).ToString("0") + " KB/s";
            return (bytesPerSec / 1e6).ToString(bytesPerSec < 1e7 ? "0.0" : "0") + " MB/s";
        }

        void UpdateHeaderStats(Snapshot snap)
        {
            double down = 0; foreach (var av in _fullSnap.Apps) down += av.DownRate;   // the whole PC, same as the list it opens
            _downSmooth = _downSmooth * 0.5 + down * 0.5;   // steadier number, still follows a download within a couple of seconds
            var list = new List<HeaderStat>
            {
                new HeaderStat("DOWNLOAD ↓", RateText(_downSmooth), _downSmooth >= 1e6 ? Theme.Accent : Theme.Text, DownloadStat, true),
                new HeaderStat("RECEIVED ↓", Theme.Bytes(snap.Recv), Theme.Text, TabStrip.LiveMap),
                new HeaderStat("SENT ↑", Theme.Bytes(snap.Sent), Theme.Text, TabStrip.LiveMap),
                new HeaderStat("TRACKERS", snap.TrackerCompanies.ToString(), snap.TrackerCompanies > 0 ? Theme.Bad : Theme.Good, TrackersStat, true),
                new HeaderStat("BLOCKS", ActiveBlocks.ToString("N0"), ActiveBlocks > 0 ? Theme.Good : Theme.TextFaint, TabStrip.Blocks),
                new HeaderStat("ATTEMPTS", _blockedTotal.ToString("N0"), _blockedTotal > 0 ? Theme.Bad : Theme.TextFaint, AttemptsStat),
            };
            // connection
            bool lost;
            float ms = _connView.LatestInternetMs(out lost);
            var r = _connView.Result;
            bool connExample = _connView.Session != null && _connView.Session.IsExample;
            if (_connView.Monitoring)
                list.Add(new HeaderStat("PING", lost ? "LOST" : float.IsNaN(ms) ? "…" : Math.Round(ms) + " ms", lost ? Theme.Bad : ms > 80 ? Theme.Warn : Theme.Good, TabStrip.Connection, true));
            else
                list.Add(new HeaderStat("PING", connExample ? "example" : "off", Theme.TextFaint, TabStrip.Connection, true));
            if (r != null && (!connExample || _demo))
                list.Add(new HeaderStat("INCIDENTS", r.Incidents.Count.ToString(), r.Incidents.Count == 0 ? Theme.Good : r.Healthy ? Theme.TextDim : Theme.Warn, TabStrip.Connection));
            else
                list.Add(new HeaderStat("INCIDENTS", "–", Theme.TextFaint, TabStrip.Connection));
            // memory
            var x = _memView.Latest;
            bool memExample = _memView.Session != null && _memView.Session.IsExample;
            if (x.TotalPhys > 0)
            {
                double pct = 100.0 * x.InUse / x.TotalPhys;
                list.Add(new HeaderStat("RAM", Math.Round(pct) + "%", memExample && !_demo ? Theme.TextFaint : pct >= 90 ? Theme.Bad : pct >= 80 ? Theme.Warn : Theme.Text, TabStrip.Memory, true));
            }
            else list.Add(new HeaderStat("RAM", "–", Theme.TextFaint, TabStrip.Memory, true));
            var an = _memView.Analysis;
            if (an != null && (!memExample || _demo))
            {
                int leaks = an.Findings.Count(f => f.Kind == MSC.FindingKind.MemoryLeak || f.Kind == MSC.FindingKind.HandleLeak || f.Kind == MSC.FindingKind.GdiLeak || f.Kind == MSC.FindingKind.DriverLeak);
                list.Add(new HeaderStat("LEAKS", leaks.ToString(), leaks > 0 ? Theme.Bad : Theme.Good, TabStrip.Memory));
            }
            else list.Add(new HeaderStat("LEAKS", "–", Theme.TextFaint, TabStrip.Memory));
            // heat, disk, drivers
            var hs = HeatNow();
            if (hs != null)
            {
                double t = HeatTemp(hs);
                double fan = FanRpm();
                list.Add(new HeaderStat("HEAT", !double.IsNaN(t) ? t.ToString("0") + "°C" : "CPU " + Pct(hs.Cpu), hs.Cpu >= 50 || hs.Gpu >= 60 || t >= 85 ? Theme.Warn : Theme.Text, TabStrip.Heat, true));
                if (!double.IsNaN(fan)) list.Add(new HeaderStat("FANS", fan.ToString("N0") + " rpm", Theme.Text, TabStrip.Heat));
            }
            var sd = SystemDrive();
            if (sd != null)
            {
                double freePct = sd.Total > 0 ? 100.0 * sd.Free / sd.Total : 100;
                list.Add(new HeaderStat("DISK FREE", Theme.Bytes(sd.Free), freePct < 10 ? Theme.Bad : freePct < 20 ? Theme.Warn : Theme.Text, TabStrip.Disk, true));
            }
            if (_drvUpdates != null) list.Add(new HeaderStat("DRIVERS", _drvUpdates.Count(u => !u.Installed) + " new", _drvUpdates.Any(u => !u.Installed) ? Theme.Good : Theme.TextDim, TabStrip.Drivers));
            else if (_drivers != null) { int old = _drivers.Count(d => !d.Inbox && d.AgeDays > 3 * 365); list.Add(new HeaderStat("DRIVERS", old + " old", old > 0 ? Theme.Warn : Theme.Good, TabStrip.Drivers)); }
            if (_settings.BasicMode) list.RemoveAll(st => BasicHiddenStats.Contains(st.Label));
            _header.Stats = list;
        }

        // ------------------------------------------------------------------ Home tab

        void SampleUpload(double now)
        {
            if (now - _lastUpSample < 1) return;
            double dt = _lastUpSample > 0 ? now - _lastUpSample : 1;
            _lastUpSample = now;
            long total = _fullSnap.Sent;
            if (_lastUpTotal >= 0) _upSpark.Enqueue((float)(Math.Max(0, total - _lastUpTotal) / Math.Max(0.5, dt)));
            _lastUpTotal = total;
            while (_upSpark.Count > 120) _upSpark.Dequeue();
        }

        static string GradeOf(AppView av) { return string.IsNullOrEmpty(av.Grade) ? "-" : av.Grade; }

        void RefreshHome()
        {
            var d = new HomeData();
            var snap = _fullSnap;
            // network
            var net = d.Network;
            net.Tab = TabStrip.LiveMap;
            net.Title = "LIVE NETWORK MAP";
            net.Big = Theme.Bytes(snap.Sent) + " sent";
            net.Sub = snap.TrackerCompanies + " tracker compan" + (snap.TrackerCompanies == 1 ? "y" : "ies") + "  ·  " + ActiveBlocks + (ActiveBlocks == 1 ? " block" : " blocks") + "  ·  " + snap.Apps.Count + " app" + (snap.Apps.Count == 1 ? "" : "s");
            net.Spark = _upSpark.ToArray();
            net.SparkCaption = "upload, last 2 min";
            net.Accent = Theme.Accent;
            net.State = _monitor.Paused ? "PAUSED" : _demo ? "DEMO" : "LIVE";
            net.StateColor = _monitor.Paused ? Theme.Warn : _demo ? Theme.Warn : Theme.Good;
            var worst = snap.Apps.Where(a => a.TrackerCount > 0).OrderByDescending(a => a.TrackerCount).ThenByDescending(a => a.Sent).FirstOrDefault();
            if (worst != null) { net.Foot = "Most trackers: " + worst.App.Name + " (grade " + GradeOf(worst) + ", " + worst.TrackerCount + ")"; net.FootColor = Theme.Bad; }
            else if (snap.Apps.Count > 0) { net.Foot = "No trackers seen so far"; net.FootColor = Theme.Good; }
            else net.Foot = "Waiting for apps to use the network";
            var bySent = snap.Apps.Where(a => a.Sent > 0).OrderByDescending(a => a.Sent).Take(12).ToList();
            if (bySent.Count > 0)
            {
                long maxSent = Math.Max(1, bySent[0].Sent);
                net.Rows.Add(HomeData.Row.Head("MOST DATA SENT"));
                foreach (var a in bySent)
                    net.Rows.Add(new HomeData.Row { Label = a.App.Name + (a.TrackerCount > 0 ? "  ·  " + a.TrackerCount + (a.TrackerCount == 1 ? " tracker" : " trackers") : ""), Value = Theme.Bytes(a.Sent), Dot = Theme.GradeColor(GradeOf(a)), Bar = (float)a.Sent / maxSent, ValueColor = Theme.Text });
            }

            // connection
            var con = d.Connection;
            con.Tab = TabStrip.Connection;
            con.Title = "CONNECTION";
            con.Accent = Color.FromArgb(45, 212, 191);
            con.SparkCaption = "ping, last 5 min";
            var r = _connView.Result;
            bool example = _connView.Session != null && _connView.Session.IsExample;
            bool lost;
            float ms = _connView.LatestInternetMs(out lost);
            if (_connView.Monitoring)
            {
                con.State = "LIVE"; con.StateColor = Theme.Good;
                con.Big = lost ? "Connection lost" : float.IsNaN(ms) ? "…" : Math.Round(ms) + " ms ping";
                con.BigColor = lost ? Theme.Bad : ms > 80 ? Theme.Warn : Theme.Text;
                con.Spark = _connView.RecentInternetMs(300);
            }
            else if (example)
            {
                con.State = "EXAMPLE"; con.StateColor = Theme.Accent;
                con.Big = "Example day"; con.BigColor = Theme.TextDim;
                con.Spark = _connView.RecentInternetMs(300);
                con.SparkCaption = "ping, end of the example";
            }
            else
            {
                con.State = "OFF"; con.StateColor = Theme.TextFaint;
                con.Big = _connView.SetupDone ? "Not monitoring" : "Not set up";
                con.BigColor = Theme.TextDim;
            }
            if (r != null && (!example || _demo))
            {
                int lossy = r.Incidents.Count(i => i.LossTicks > 0);
                con.Sub = r.Incidents.Count + " incident" + (r.Incidents.Count == 1 ? "" : "s") + (lossy > 0 ? " (" + lossy + " with drops)" : "") + " in " + DS.TimeUtil.Duration(r.MonitoredSeconds);
                if (r.Healthy || r.Top == null) { con.Foot = "No significant problems"; con.FootColor = Theme.Good; }
                else { con.Foot = "Most likely cause: " + DS.Texts.ShortCulpritName(r.Top.Culprit, r.Session.Topology); con.FootColor = Theme.Warn; }
            }
            else
            {
                con.Sub = _connView.Monitoring ? "Diagnosis after the first couple of minutes" : "Press Start on the Connection tab to find where drops start";
                con.Foot = _connView.Monitoring ? _connView.LiveStatus : "";
            }
            if (r != null && (!example || _demo))
            {
                var links = r.Stats.Where(st => st.Target != null && (st.Sent > 0 || st.SilentTicks > 0)).ToList();
                if (links.Count > 0)
                {
                    con.Rows.Add(HomeData.Row.Head("EACH LINK  ·  TYPICAL PING  ·  LOST"));
                    foreach (var st in links)
                    {
                        if (st.SilentAtEnd || (st.SilentTicks > 0 && st.Sent < 60))
                        {
                            con.Rows.Add(new HomeData.Row { Label = st.Target.Label, Value = "ignoring pings (path OK)", Dot = Theme.TextFaint, ValueColor = Theme.TextDim });
                            continue;
                        }
                        Color c = st.LossPct >= 2 ? Theme.Bad : st.LossPct >= 0.3 || st.P95Ms > 150 ? Theme.Warn : Theme.Good;
                        con.Rows.Add(new HomeData.Row { Label = st.Target.Label, Value = Math.Round(st.MedianMs) + " ms  ·  " + (st.LossPct >= 0.05 ? st.LossPct.ToString(st.LossPct < 10 ? "0.0" : "0") + "%" : "0%"), Dot = c, ValueColor = Theme.Text });
                    }
                }
                var recent = r.Incidents.OrderByDescending(ep => ep.StartMs).Take(10).ToList();
                if (recent.Count > 0)
                {
                    con.Rows.Add(HomeData.Row.Head("LATEST INCIDENTS"));
                    foreach (var ep in recent)
                    {
                        var when = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ep.StartMs).ToLocalTime();
                        string layer = DS.Texts.LayerName(ep.Layer, r.Session.Topology, r.HasNode, r.HasIsp);
                        con.Rows.Add(new HomeData.Row { Label = when.ToString(when.Date == DateTime.Today ? "HH:mm" : "ddd HH:mm") + "  ·  " + layer, Value = DS.TimeUtil.Duration(Math.Max(1, ep.DurationSec)) + (ep.LossTicks > 0 ? "  ·  drops" : ""), Dot = ep.LossTicks > 0 ? Theme.Bad : Theme.Warn });
                    }
                }
            }

            // memory
            var mem = d.Memory;
            mem.Tab = TabStrip.Memory;
            mem.Title = "MEMORY";
            mem.Accent = Color.FromArgb(178, 140, 255);
            mem.SparkPercent = true;
            mem.SparkCaption = "RAM in use, last hour";
            var x = _memView.Latest;
            bool memEx = _memView.Session != null && _memView.Session.IsExample;
            mem.State = _memView.Tracking ? "LIVE" : memEx ? "EXAMPLE" : "OFF";
            mem.StateColor = _memView.Tracking ? Theme.Good : memEx ? Theme.Accent : Theme.TextFaint;
            if (x.TotalPhys > 0)
            {
                double pct = 100.0 * x.InUse / x.TotalPhys;
                mem.Big = Math.Round(pct) + "% RAM in use";
                mem.BigColor = pct >= 90 ? Theme.Bad : pct >= 80 ? Theme.Warn : Theme.Text;
                mem.Sub = MSC.TimeUtil.Bytes(x.InUse) + " of " + MSC.TimeUtil.Bytes(x.TotalPhys) + "  ·  committed " + Math.Round(x.CommitPct) + "% of the limit";
                mem.Spark = _memView.RecentRamPct(240);
            }
            else { mem.Big = _memView.Tracking ? "Collecting…" : "Not tracking"; mem.BigColor = Theme.TextDim; mem.Sub = "One sample every 15 seconds"; }
            var an = _memView.Analysis;
            if (an != null)
            {
                var top = an.Findings.Where(f => f.Sev <= MSC.Severity.Medium).OrderBy(f => f.Sev).FirstOrDefault();
                if (top != null) { mem.Foot = top.Title; mem.FootColor = top.Sev == MSC.Severity.High ? Theme.Bad : Theme.Warn; }
                else if (an.ReclaimableBytes >= 50L << 20) { mem.Foot = "≈" + MSC.TimeUtil.Bytes(an.ReclaimableBytes) + " could be freed (Clean up)"; mem.FootColor = Theme.Accent; }
                else { mem.Foot = an.EnoughForTrends ? "No leaks or idle hogs" : "Leak checks start after 90 minutes"; mem.FootColor = an.EnoughForTrends ? Theme.Good : Theme.TextDim; }
                var hogs = an.Groups.Where(gr => gr.Running && gr.NowPrivate > 0).OrderByDescending(gr => gr.NowPrivate).Take(12).ToList();
                if (hogs.Count > 0)
                {
                    long maxRam = Math.Max(1, hogs[0].NowPrivate);
                    mem.Rows.Add(HomeData.Row.Head("MOST RAM NOW"));
                    foreach (var gr in hogs)
                    {
                        bool flagged = gr.Findings.Any(f => f.Sev <= MSC.Severity.Medium);
                        mem.Rows.Add(new HomeData.Row { Label = gr.Display + (gr.NowCount > 1 ? "  ·  " + gr.NowCount + " processes" : ""), Value = MSC.TimeUtil.Bytes(gr.NowPrivate), Dot = flagged ? Theme.Warn : Color.FromArgb(178, 140, 255), Bar = (float)gr.NowPrivate / maxRam, ValueColor = flagged ? Theme.Warn : Theme.Text });
                    }
                }
            }

            // suggestions
            var worth = _suggestions.Where(s => s.Sev == Severity.High || s.Sev == Severity.Medium || s.Sev == Severity.Low).ToList();
            d.TopTotal = worth.Count;
            d.Top = worth.Take(24).ToList();

            // ---- heat & fans, disk, drivers (second row)
            var ht = d.Heat; ht.Tab = TabStrip.Heat; ht.Title = "HEAT & FANS";
            var hs = HeatNow();
            if (hs != null)
            {
                double t = HeatTemp(hs), fan = FanRpm();
                ht.Big = !double.IsNaN(t) ? t.ToString("0") + "°C" : "CPU " + Pct(hs.Cpu);
                ht.BigColor = t >= 85 ? Theme.Bad : t >= 75 || hs.Cpu >= 50 || hs.Gpu >= 60 ? Theme.Warn : Theme.Text;
                var busy = hs.TopCpu.Concat(hs.TopGpu).OrderByDescending(k => k.Value).FirstOrDefault();
                ht.Sub = "CPU " + Pct(hs.Cpu) + " · GPU " + Pct(hs.Gpu) + (!double.IsNaN(fan) ? " · fans " + fan.ToString("N0") + " rpm" : "") + (busy.Key != null && busy.Value >= 10 ? " · " + busy.Key : "");
                List<HeatSample> hh; lock (_heat.Sync) hh = _heat.History.Skip(Math.Max(0, _heat.History.Count - 90)).ToList();
                ht.Spark = hh.Select(x => (float)Math.Min(100, x.Cpu)).ToArray(); ht.SparkPercent = true;
                ht.SparkCaption = "CPU, last few minutes";
                ht.Accent = Color.FromArgb(251, 146, 60);
                ht.Rows.Add(HomeData.Row.Head("TEMPERATURES & FANS"));
                Func<double, Color> tc = v => v >= 85 ? Theme.Bad : v >= 75 ? Theme.Warn : Theme.Text;
                double cpuT = !double.IsNaN(hs.CpuTemp) ? hs.CpuTemp : hs.Temp;
                if (!double.IsNaN(cpuT)) ht.Rows.Add(new HomeData.Row { Label = "CPU", Value = cpuT.ToString("0") + "°C", ValueColor = tc(cpuT) });
                if (!double.IsNaN(hs.GpuTemp)) ht.Rows.Add(new HomeData.Row { Label = "Graphics card", Value = hs.GpuTemp.ToString("0") + "°C", ValueColor = tc(hs.GpuTemp) });
                foreach (var f in hs.Fans.Take(6)) ht.Rows.Add(new HomeData.Row { Label = f.Key, Value = f.Value.ToString("N0") + " rpm" });
                if (!double.IsNaN(hs.GpuFan)) ht.Rows.Add(new HomeData.Row { Label = "Graphics card fan", Value = hs.GpuFan.ToString("N0") + (hs.GpuFan <= 100 ? " %" : " rpm") });
                if (ht.Rows.Count == 1) ht.Rows.Add(new HomeData.Row { Label = "No temperature sensors readable", LabelColor = Theme.TextFaint });
                var busyList = hs.TopCpu.Select(k => new { k.Key, k.Value, Gpu = false }).Concat(hs.TopGpu.Select(k => new { k.Key, k.Value, Gpu = true })).Where(k => k.Value >= 1).OrderByDescending(k => k.Value).Take(8).ToList();
                if (busyList.Count > 0)
                {
                    ht.Rows.Add(HomeData.Row.Head("BUSIEST RIGHT NOW"));
                    foreach (var b in busyList) ht.Rows.Add(new HomeData.Row { Label = b.Key, Value = b.Value.ToString("0") + "% " + (b.Gpu ? "GPU" : "CPU"), Bar = (float)Math.Min(1, b.Value / 100), Dot = b.Gpu ? Color.FromArgb(96, 165, 250) : Color.FromArgb(251, 146, 60) });
                }
            }
            else { ht.Big = "…"; ht.Sub = "Measuring"; }
            var dk = d.Disk; dk.Tab = TabStrip.Disk; dk.Title = "DISK SPACE";
            var sd = SystemDrive();
            if (sd != null)
            {
                double freePct = sd.Total > 0 ? 100.0 * sd.Free / sd.Total : 100;
                dk.Big = Theme.Bytes(sd.Free) + " free";
                dk.BigColor = freePct < 10 ? Theme.Bad : freePct < 20 ? Theme.Warn : Theme.Text;
                long could = _disk == null ? 0 : _disk.Items.Where(i => i.Kind == "os" || i.Kind == "wu" || i.Kind == "do" || i.Kind == "dumps" || i.Kind == "recycle" || i.Kind == "temp" || i.Kind == "extra" || ((i.Kind == "steam" || i.Kind == "epic" || i.Kind == "program" || i.Kind == "folder") && i.Bytes >= ((long)_settings.DiskMinMB << 20) && IsUnused(i))).Sum(i => i.Bytes);
                dk.Sub = "on " + sd.Root.TrimEnd('\\') + " (" + freePct.ToString("0") + "%)" + (_disk == null ? " · scan to find space to free" : " · up to " + Theme.Bytes(could) + " you could free");
                var drives = _disk != null && _disk.Drives.Count > 0 ? _disk.Drives : new List<DriveSummary> { sd };
                dk.Rows.Add(HomeData.Row.Head("DRIVES  ·  FREE"));
                foreach (var dr in drives.OrderByDescending(dd => dd.IsSystem).ThenBy(dd => dd.Root))
                {
                    double fp = dr.Total > 0 ? 100.0 * dr.Free / dr.Total : 100;
                    Color c = fp < 10 ? Theme.Bad : fp < 20 ? Theme.Warn : Theme.Good;
                    dk.Rows.Add(new HomeData.Row { Label = dr.Root.TrimEnd('\\') + (string.IsNullOrEmpty(dr.Label) ? "" : "  " + dr.Label) + (dr.IsSystem ? "  ·  Windows" : ""), Value = Theme.Bytes(dr.Free) + " of " + Theme.Bytes(dr.Total), Bar = dr.Total > 0 ? (float)(1 - (double)dr.Free / dr.Total) : 0, Dot = c, ValueColor = Theme.Text });
                }
                if (_disk != null)
                {
                    var big = _disk.Items.Where(i => i.Bytes >= 200L << 20 && (i.Kind == "os" || i.Kind == "wu" || i.Kind == "do" || i.Kind == "dumps" || i.Kind == "recycle" || i.Kind == "temp" || IsUnused(i))).OrderByDescending(i => i.Bytes).Take(10).ToList();
                    if (big.Count > 0)
                    {
                        dk.Rows.Add(HomeData.Row.Head("BIGGEST YOU COULD FREE"));
                        foreach (var i in big) dk.Rows.Add(new HomeData.Row { Label = i.Name + (i.LastUsed.HasValue ? "  ·  last used " + i.LastUsed.Value.ToString("MMM yyyy") : ""), Value = Theme.Bytes(i.Bytes), ValueColor = Theme.Text });
                    }
                }
            }
            var dv = d.Drivers; dv.Tab = TabStrip.Drivers; dv.Title = "DRIVERS";
            if (_drvUpdates != null && _drvUpdates.Any(u => !u.Installed)) { int n = _drvUpdates.Count(u => !u.Installed); dv.Big = n + (n == 1 ? " update" : " updates"); dv.BigColor = Theme.Good; dv.Sub = "from Windows Update · install them on the Drivers tab"; }
            else if (_drivers != null)
            {
                int old = _drivers.Count(x => !x.Inbox && x.AgeDays > 3 * 365);
                var gpu = _drivers.FirstOrDefault(x => x.Class == "DISPLAY" && !x.Inbox);
                dv.Big = old > 0 ? old + " over 3 years old" : "Up to date-ish"; dv.BigColor = old > 0 ? Theme.Warn : Theme.Text;
                dv.Sub = (gpu != null && gpu.Date.HasValue ? "graphics driver from " + gpu.Date.Value.ToString("MMM yyyy") + " · " : "") + (_drvUpdates == null ? "check Windows Update for newer ones" : "Windows Update has nothing newer");
            }
            else { dv.Big = "–"; dv.BigColor = Theme.TextFaint; dv.Sub = "open the Drivers tab to check"; }
            if (_drvUpdates != null && _drvUpdates.Any(u => !u.Installed))
            {
                dv.Rows.Add(HomeData.Row.Head("NEWER DRIVERS FROM WINDOWS UPDATE"));
                foreach (var u in _drvUpdates.Where(u => !u.Installed).Take(12)) dv.Rows.Add(new HomeData.Row { Label = u.Title, Value = u.Date.HasValue ? u.Date.Value.ToString("MMM yyyy") : "", Dot = Theme.Good });
            }
            if (_drivers != null)
            {
                var oldest = _drivers.Where(dd => !dd.Inbox && dd.Date.HasValue).OrderBy(dd => dd.Date.Value).Take(12).ToList();
                if (oldest.Count > 0)
                {
                    dv.Rows.Add(HomeData.Row.Head("OLDEST DRIVERS"));
                    foreach (var od in oldest) dv.Rows.Add(new HomeData.Row { Label = od.Device, Value = od.Date.Value.ToString("MMM yyyy"), Dot = od.AgeDays > 3 * 365 ? Theme.Warn : Theme.TextFaint, ValueColor = od.AgeDays > 3 * 365 ? Theme.Warn : Theme.TextDim });
                }
            }

            // audio
            var au = d.Audio; au.Tab = TabStrip.Audio; au.Title = "AUDIO";
            bool eqOn = _settings.EqOutOn || _settings.EqInOn;
            au.Big = eqOn ? "EQ on" : "EQ off"; au.BigColor = eqOn ? Theme.Good : Theme.TextDim;
            au.Sub = (_settings.EqOutOn ? "headphones: " + (_settings.EqPreset ?? "Flat") + (_settings.EqCorrectionOn ? " + correction" : "") : "headphone EQ off") + " · " + (_settings.EqInOn ? "mic chain on" : "mic chain off");
            {
                var outDev = _audioDevices.FirstOrDefault(ad => ad.Guid == _settings.EqOutDevice);
                var inDev = _audioDevices.FirstOrDefault(ad => ad.Guid == _settings.EqInDevice);
                au.Rows.Add(HomeData.Row.Head("HEADPHONES"));
                au.Rows.Add(new HomeData.Row { Label = "EQ", Value = _settings.EqOutOn ? (_settings.EqPreset ?? "Flat") : "off", Dot = _settings.EqOutOn ? Theme.Good : Theme.TextFaint, ValueColor = _settings.EqOutOn ? Theme.Text : Theme.TextFaint });
                au.Rows.Add(new HomeData.Row { Label = "Correction", Value = _settings.EqCorrectionOn ? (_settings.EqCorrectionName ?? "on") : "off", Dot = _settings.EqCorrectionOn ? Theme.Good : Theme.TextFaint, ValueColor = _settings.EqCorrectionOn ? Theme.Text : Theme.TextFaint });
                if (outDev != null) au.Rows.Add(new HomeData.Row { Label = "Device", Value = outDev.Name, ValueColor = Theme.TextDim });
                au.Rows.Add(HomeData.Row.Head("MICROPHONE"));
                au.Rows.Add(new HomeData.Row { Label = "Mic chain", Value = _settings.EqInOn ? _settings.MicFilters.Count + (_settings.MicFilters.Count == 1 ? " effect" : " effects") + "  ·  " + StrengthNames[Math.Max(0, Math.Min(2, _settings.MicStrength))] : "off", Dot = _settings.EqInOn ? Theme.Good : Theme.TextFaint, ValueColor = _settings.EqInOn ? Theme.Text : Theme.TextFaint });
                if (inDev != null) au.Rows.Add(new HomeData.Row { Label = "Device", Value = inDev.Name, ValueColor = Theme.TextDim });
            }

            // blocks & changes (a fourth tile on wide windows)
            var bt = d.Blocks;
            bt.Tab = TabStrip.Blocks;
            bt.Title = "BLOCKS & CHANGES";
            var rules = _blocks.Rules().OrderByDescending(r => r.Created).ToList();
            long stopped = _blockedTotal;
            int otherChanges = _changes.Items().Count(c => !c.UndoneAt.HasValue);
            bt.Big = rules.Count + (rules.Count == 1 ? " block" : " blocks");
            bt.BigColor = rules.Count > 0 ? Theme.Good : Theme.Text;
            bt.Sub = stopped.ToString("N0") + (stopped == 1 ? " attempt" : " attempts") + " stopped  ·  " + otherChanges + (otherChanges == 1 ? " other change" : " other changes");
            bt.Rows.Add(HomeData.Row.Head(rules.Count > 0 ? "LATEST BLOCKS" : "BLOCKS"));
            foreach (var rl in rules.Take(30))
                bt.Rows.Add(new HomeData.Row { Label = rl.Scope == BlockScope.WholeApp ? rl.AppName : rl.Label, Value = rl.Scope == BlockScope.WholeApp ? "all internet" : rl.Scope == BlockScope.AppOnly ? rl.AppName : "every app", Dot = rl.Scope == BlockScope.WholeApp ? Theme.Bad : Categories.Get(rl.Cat).Color });
            if (rules.Count == 0) bt.Rows.Add(new HomeData.Row { Label = "Nothing blocked yet", LabelColor = Theme.TextFaint });
            var recentChanges = _changes.Items().Where(c => !c.UndoneAt.HasValue).OrderByDescending(c => c.When).Take(10).ToList();
            if (recentChanges.Count > 0)
            {
                bt.Rows.Add(HomeData.Row.Head("OTHER CHANGES"));
                foreach (var c in recentChanges) bt.Rows.Add(new HomeData.Row { Label = c.Title, Value = c.When.ToString("MMM d"), Dot = Theme.Accent });
            }
            bt.Foot = rules.Count > 0 ? "Undo any of them on the Blocks & Changes tab" : "Block trackers from Suggestions or the map";
            bt.FootColor = Theme.TextDim;

            // apps right now: network activity + the same program's memory
            foreach (var av in snap.Apps.OrderByDescending(a => a.UpRate).ThenByDescending(a => a.App.LastSeen).ThenByDescending(a => a.Sent).Take(40))
            {
                var row = new HomeData.AppNow { Key = av.App.Key, Name = av.App.Name, Grade = GradeOf(av), UpRate = av.UpRate, DownRate = av.DownRate, Sent = av.Sent, Recv = av.Recv, Trackers = av.TrackerCount, Servers = av.Dests.Count };
                MSC.AppGroup g = null;
                foreach (var p in av.App.ExePaths()) { g = _memView.GroupForExe(FileNameNoExt(p)); if (g != null) break; }
                if (g != null) { row.Ram = MSC.TimeUtil.Bytes(g.NowPrivate); row.RamWarn = g.Findings.Any(f => f.Sev <= MSC.Severity.Medium); }
                d.Apps.Add(row);
            }
            BuildBasicCards(d);
            _homeView.SetData(d);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_demo && Program.Arg("--basic") != null) _settings.BasicMode = true;
            if (_settings.BasicMode) ApplyMode();
            SwitchTab();   // opens on Home
            try { _connView.Begin(); } catch (Exception ex) { Log.Write("Connection start: " + ex); }
            try { _memView.Begin(); } catch (Exception ex) { Log.Write("Memory start: " + ex); }
            if (StartedInTray && _tray != null) BeginInvoke((Action)(() => { Hide(); Opacity = 1; }));   // started at sign-in: stay in the tray
            StartupChecks();
            if (!_demo) SingleInstance.Listen(this, ShowFromTray);
            int tab;
            if (_demo && Program.Arg("--demo-blocks") != null) SeedDemoBlocks();
            if (int.TryParse(Program.Arg("--tab"), out tab) && tab >= 0 && tab < TabStrip.Count) _tabs.Selected = tab;
            if (Program.Arg("--quiet-banner") != null) _connView.DemoQuietBanner();
            if (Program.Arg("--downloads") != null) { var dt = new Timer { Interval = 4000 }; dt.Tick += (s2, e2) => { dt.Stop(); ShowDownloads(PointToScreen(new Point(ClientSize.Width / 2 - Theme.S(200), Theme.S(60)))); }; dt.Start(); }
            if (Program.Arg("--egg") != null) { var et = new Timer { Interval = 3000 }; et.Tick += (s2, e2) => { et.Stop(); ShowEgg(); }; et.Start(); }
            if (Program.Arg("--earlier") != null) { BuildSuggestions(); _suggestView.Scope.Selected = 1; }
            int page;
            if (int.TryParse(Program.Arg("--page"), out page))
            {
                if (_tabs.Selected == TabStrip.Connection) _connView.SelectPage(page);
                if (_tabs.Selected == TabStrip.Memory) _memView.SelectPage(page);
            }
            if (Program.Arg("--zoom-incident") != null) _connView.ZoomToTopIncident();
            if (_demo && Program.Arg("--attempts") != null) ShowAttempts();
            if (_demo && Program.Arg("--trackers") != null) { var tt = new Timer { Interval = 5000 }; tt.Tick += (s2, e2) => { tt.Stop(); tt.Dispose(); ShowTrackers(); }; tt.Start(); }
            if (_demo && Program.Arg("--wu") != null) CheckDriverUpdates();
            if (_demo && Program.Arg("--reads") != null) BeginInvoke((Action)ShowReadsExplanation);
            {
                // read the driver list in the background a little after start, so Home and the header have it
                var dt = new Timer { Interval = _demo ? 500 : 15000 };
                dt.Tick += (s2, e2) => { dt.Stop(); dt.Dispose(); LoadDrivers(); };
                dt.Start();
            }
            if (_demo && Program.Arg("--memsearch") != null) _memView.SetSearch(int.Parse(Program.Arg("--mempage") ?? "1"), Program.Arg("--memsearch"));
            if (_demo && Program.Arg("--fullscreen") != null) BeginInvoke((Action)ToggleFullScreen);
            if (_demo && Program.Arg("--list") != null) _mapMode.Selected = 2;
            if (_demo && Program.Arg("--globe") != null) _mapMode.Selected = 1;
            if (_demo && Program.Arg("--allapps") != null) SetAppFilter(2, 2);
            if (_demo && Program.Arg("--switch-theme") != null)
            {
                // screenshots/testing of switching themes while running
                var th = new Timer { Interval = 7000 };
                th.Tick += (s2, e2) => { th.Stop(); th.Dispose(); ApplyThemeLive(Program.Arg("--switch-theme"), null, false); };
                th.Start();
            }
            if (_demo && Program.Arg("--settings") != null)
            {
                // screenshots of the Settings window (--settings N picks the section; --settings-fw also opens the firewall rules)
                var st = new Timer { Interval = 6000 };
                st.Tick += (s2, e2) =>
                {
                    st.Stop(); st.Dispose();
                    if (Program.Arg("--settings-fw") != null) { var t2 = new Timer { Interval = 1500 }; t2.Tick += (s3, e3) => { t2.Stop(); t2.Dispose(); ShowFirewallRules(); }; t2.Start(); }
                    int n; ShowSettings(int.TryParse(Program.Arg("--settings"), out n) ? n : 0);
                };
                st.Start();
            }
            if (_demo && Program.Arg("--about") != null)
            {
                var ab = new Timer { Interval = 1500 };
                ab.Tick += (s2, e2) => { ab.Stop(); ab.Dispose(); ShowAbout(); };
                ab.Start();
            }
            if (_demo && Program.Arg("--traymenu") != null)
            {
                var tm = new Timer { Interval = 6000 };
                tm.Tick += (s2, e2) => { tm.Stop(); tm.Dispose(); FillTrayMenu(); _trayMenu.Show(this, new Point(Width - Theme.S(420), Theme.S(120))); };
                tm.Start();
            }
            if (_demo && Program.Arg("--focus") != null)
            {
                // screenshots: pick an app by name once it has shown up, and its first server
                var ft = new Timer { Interval = 9000 };
                ft.Tick += (s2, e2) =>
                {
                    ft.Stop(); ft.Dispose();
                    int i = _appList.Apps.FindIndex(a => a.App.Name.IndexOf(Program.Arg("--focus"), StringComparison.OrdinalIgnoreCase) >= 0);
                    if (i >= 0) _appList.SelectedIndex = i + 1;
                    if (_table.Count > 0) _table.SelectedIndex = 0;
                };
                ft.Start();
            }
            if (_demo && Program.Arg("--devices") != null) BeginInvoke((Action)(() => { ShowDevices(true); ScanDevices(); if (Program.Arg("--devices") == "one") { _devSel = _devices[6]; ShowDevices(true); } }));
            if (_demo && Program.Arg("--dlcheck") != null) BeginInvoke((Action)(() => { _connView.ShowExtraPage(); RunDownloadCheck(); }));
            if (_demo && Program.Arg("--oldwin") != null)
                BeginInvoke((Action)(() => DiskRemoveOs(new SpaceItem { Kind = "os", Name = "Windows on D:", Path = @"D:\" })));
            if (_demo && Program.Arg("--mic") != null)
            {
                // screenshot hook: analyzer on; with "--mic compare", take a "before" after 3 s and tick two filters
                _settings.EqInOn = true;
                BeginInvoke((Action)(() => { StartMicAnalyzer(); RefreshAudioView(); }));
                if (Program.Arg("--mic") == "compare")
                {
                    var t = new Timer { Interval = 3500 };
                    t.Tick += (s2, e2) =>
                    {
                        t.Stop(); t.Dispose();
                        _audioView.Scope.Snapshot();
                        _audioView.MicChecks[1].Checked = true; _audioView.MicChecks[3].Checked = true;
                        RefreshAudioView();
                    };
                    t.Start();
                }
            }
            if (_demo && Program.Arg("--check-again") != null)
            {
                var t = new Timer { Interval = 4000 };
                t.Tick += (s2, e2) => { t.Stop(); t.Dispose(); _memView.RefreshNow(); };
                t.Start();
            }
            string sel = Program.Arg("--select");
            if (sel != null) _memView.SelectGroup(sel);
            if (_demo && Program.Arg("--appearance-preview") != null)
                BeginInvoke((Action)(() => { using (var f = new AppearanceForm(_settings)) f.ShowDialog(this); }));
            if (_demo && Program.Arg("--setup-preview") != null)   // screenshots of the setup window; nothing is saved
                BeginInvoke((Action)(() => { using (var f = new SetupForm(new DS.AppSettings())) f.ShowDialog(this); }));
        }

        /// <summary>Screenshots only: a few made-up blocks and changes (demo mode never touches the system).</summary>
        void SeedDemoBlocks()
        {
            _blocks.Simulate = true;
            _blocks.Add(new BlockRule { Scope = BlockScope.Everywhere, Label = "Meta (Facebook SDK)", Cat = Category.Analytics, GroupKey = "meta", Hosts = { "graph.facebook.com", "app-measurement.facebook.com" }, AutoExtend = true, Created = DateTime.Now.AddMinutes(-42), Attempts = 17 });
            _blocks.Add(new BlockRule { Scope = BlockScope.Everywhere, Label = "Spotify ad tracking", Cat = Category.Advertising, GroupKey = "spotifyads", Hosts = { "spclient.wg.spotify.com", "adeventtracker.spotify.com" }, Created = DateTime.Now.AddMinutes(-3) });
            _blocks.Add(new BlockRule { Scope = BlockScope.AppOnly, Label = "Unity Ads", Cat = Category.Advertising, GroupKey = "unityads", AppKey = "idlefarm", AppName = "Idle Farm Tycoon", Ips = { "34.120.10.4", "34.120.10.9" }, Programs = { @"C:\Games\IdleFarm\IdleFarm.exe" }, Created = DateTime.Now.AddDays(-1).AddHours(-2) });
            _changes.Add(new ChangeEntry { Kind = "startup", Title = "Contoso SyncAgent no longer starts with Windows", Detail = "Startup entry turned off (HKCU Run). Same switch as Task Manager > Startup apps.", StartupName = "Contoso SyncAgent", ApprovedKey = "HKCU\\Software\\demo", HasUndo = true, When = DateTime.Now.AddHours(-5) });
            _changes.Add(new ChangeEntry { Kind = "fix", Title = "Turn off Energy-Efficient Ethernet", Detail = "Stops the adapter from dropping into power-saving mode between packets.", FixKey = "eee_off", HasUndo = true, When = DateTime.Now.AddHours(-26) });
            var old = new ChangeEntry { Kind = "fix", Title = "Flush the DNS cache", Detail = "Clears cached lookups.", FixKey = "dns_flush", When = DateTime.Now.AddDays(-2) };
            _changes.Add(old); _changes.MarkUndone(old);
            _settings.Dismissed.Add("unknown|pixelkart"); _settings.DismissedTitles["unknown|pixelkart"] = "Pixel Kart Online talks to a server AllScope doesn't recognise";
        }

        void ShutdownModules()
        {
            try { _heat?.Dispose(); } catch { }
            try { _viz?.Dispose(); _talk?.Dispose(); _mic?.Dispose(); } catch { }
            try { _connView?.Shutdown(); } catch (Exception ex) { Log.Write("Connection stop: " + ex.Message); }
            try { _memView?.Shutdown(); } catch (Exception ex) { Log.Write("Memory stop: " + ex.Message); }
        }

        void ShowAppearance()
        {
            using (var f = new AppearanceForm(_settings))
            {
                f.ShowDialog(this);
                if (!f.Applied) return;
                _settings.ThemeName = f.ThemeName; _settings.Accent = f.Accent; _settings.TextSize = f.TextSize;
                _settings.FontFamily = f.FontFamily; _settings.BoldText = f.BoldText; _settings.ReducedMotion = f.ReducedMotion;
                _settings.DisplayFont = f.DisplayFont == "Same as text" ? "" : f.DisplayFont; _settings.Scene = f.Scene; _settings.CardOpacity = f.CardOpacity;
                Scenes.Current = f.Scene ?? "None"; Scenes.Opacity = Math.Max(40, Math.Min(100, f.CardOpacity)); Scenes.Reset();
                _settings.Save();
                if (!f.NeedsRestart)
                {
                    try { ApplyThemeLive(f.ThemeName, f.Accent, f.ReducedMotion); return; }
                    catch (Exception ex) { Log.Write("Live theme switch: " + ex); }   // fall back to restarting
                }
                try { Program.Restart(); }
                catch (Exception ex) { DarkDialog.Info(this, "Couldn't restart", "Your new look is saved and will apply next time AllScope starts. (" + ex.Message + ")"); return; }
                ExitApp();
            }
        }

        void ShowTab(int t)
        {
            if (_tabs.Selected != t) _tabs.Selected = t;
        }

        /// <summary>Opens a tab on its full view, even in Basic mode (for "show me this incident / app / page" buttons).</summary>
        void ShowDetail(int t)
        {
            bool was = _detailTabs.Contains(t);
            if (_settings.BasicMode) _detailTabs.Add(t);
            if (_tabs.Selected != t) _tabs.Selected = t;
            else if (!was && _settings.BasicMode) SwitchTab();
        }

        // ------------------------------------------------------------------ tab strip values (ping, RAM) and tray text

        void UpdateTabTags(double now)
        {
            if (now - _lastTabTags < 1) return;
            _lastTabTags = now;
            bool lost;
            float ms = _connView.LatestInternetMs(out lost);
            if (_connView.Monitoring)
            {
                bool problem = _connView.LiveStatus.StartsWith("Problem", StringComparison.OrdinalIgnoreCase);
                string tag = lost ? "LOST" : float.IsNaN(ms) ? "…" : Math.Round(ms) + " ms";
                Color c = lost || problem ? Theme.Bad : ms > 80 ? Theme.Warn : Theme.Good;
                _tabs.SetTag(TabStrip.Connection, tag, c, lost || problem ? Theme.Bad : Theme.Good);
            }
            else if (_connView.Session != null && _connView.Session.IsExample) _tabs.SetTag(TabStrip.Connection, "example", Theme.TextFaint, Color.Empty);
            else _tabs.SetTag(TabStrip.Connection, _connView.SetupDone ? "off" : "set up", Theme.TextFaint, Color.Empty);

            var x = _memView.Latest;
            if (x.TotalPhys > 0)
            {
                double pct = 100.0 * x.InUse / x.TotalPhys;
                Color c = pct >= 90 ? Theme.Bad : pct >= 80 ? Theme.Warn : Theme.TextDim;
                bool ex = _memView.Session != null && _memView.Session.IsExample;
                _tabs.SetTag(TabStrip.Memory, Math.Round(pct) + "%", ex ? Theme.TextFaint : c, _memView.Tracking ? (pct >= 90 ? Theme.Bad : Theme.Good) : Color.Empty);
            }
            else _tabs.SetTag(TabStrip.Memory, _memView.Tracking ? "…" : "off", Theme.TextFaint, Color.Empty);

            int nb = ActiveBlocks;
            _tabs.SetTag(TabStrip.Blocks, nb > 0 ? nb.ToString() : null, Theme.Good, Color.Empty);
        }

        void UpdateTray()
        {
            if (_tray == null) return;
            var parts = new List<string> { "AllScope" };
            parts.Add(_monitor.Paused ? "paused" : _fullSnap.TrackerCompanies + " trackers");
            string c = _connView != null ? _connView.ShortSummary() : null;
            if (!string.IsNullOrEmpty(c)) parts.Add("net: " + c);
            string m = _memView != null ? _memView.ShortSummary() : null;
            if (!string.IsNullOrEmpty(m)) parts.Add(m);
            string t = string.Join(" · ", parts);
            if (t.Length > 63) t = t.Substring(0, 63);
            try { if (_tray.Text != t) _tray.Text = t; } catch { }
        }

        // ------------------------------------------------------------------ network history for the Connection tab's incidents

        sealed class NetBucket { public long Slot; public readonly Dictionary<string, long[]> Apps = new Dictionary<string, long[]>(); }
        const int NetBucketMs = 5000, NetHistoryBuckets = 26 * 3600 / 5;
        readonly Queue<NetBucket> _netHist = new Queue<NetBucket>();
        readonly Dictionary<string, string> _netNames = new Dictionary<string, string>();
        NetBucket _netCur;

        static long UnixMs { get { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; } }

        void NetHistAdd(AppGroup app, long sent, long recv)
        {
            if (sent + recv <= 0) return;
            long slot = UnixMs / NetBucketMs;
            if (_netCur == null || _netCur.Slot != slot)
            {
                _netCur = new NetBucket { Slot = slot };
                _netHist.Enqueue(_netCur);
                while (_netHist.Count > NetHistoryBuckets) _netHist.Dequeue();
            }
            long[] v;
            if (!_netCur.Apps.TryGetValue(app.Key, out v)) { v = new long[2]; _netCur.Apps[app.Key] = v; _netNames[app.Key] = app.Name; }
            v[0] += sent; v[1] += recv;
        }

        /// <summary>The apps that moved the most data between two times (ms since 1970, UTC), busiest first.</summary>
        List<string> NetworkAppsAt(long fromMs, long toMs)
        {
            var sum = new Dictionary<string, long[]>();
            long a = fromMs / NetBucketMs - 1, b = toMs / NetBucketMs;
            foreach (var bk in _netHist)
            {
                if (bk.Slot < a || bk.Slot > b) continue;
                foreach (var kv in bk.Apps)
                {
                    long[] s;
                    if (!sum.TryGetValue(kv.Key, out s)) { s = new long[2]; sum[kv.Key] = s; }
                    s[0] += kv.Value[0]; s[1] += kv.Value[1];
                }
            }
            double secs = Math.Max(5, (toMs - fromMs) / 1000.0);
            return sum.Where(kv => kv.Value[0] + kv.Value[1] >= 64 * 1024)
                .OrderByDescending(kv => kv.Value[0] + kv.Value[1]).Take(6)
                .Select(kv =>
                {
                    string name; _netNames.TryGetValue(kv.Key, out name);
                    double upMbps = kv.Value[0] * 8 / secs / 1e6, downMbps = kv.Value[1] * 8 / secs / 1e6;
                    string rate = "↑ " + Theme.Bytes(kv.Value[0]) + "  ↓ " + Theme.Bytes(kv.Value[1]);
                    string note = upMbps >= 2 && upMbps > downMbps ? "  (uploading hard: " + upMbps.ToString("0.#") + " Mbps)" : downMbps >= 20 ? "  (big download: " + downMbps.ToString("0") + " Mbps)" : "";
                    return (name ?? kv.Key) + "   " + rate + note;
                }).ToList();
        }

        /// <summary>For the Memory tab's app details: what the same program did on the network this session.</summary>
        string NetworkNoteForMemoryGroup(string group)
        {
            var av = NetworkAppForExe(group, null);
            if (av == null) return null;
            string s = "Network this session: ↑ " + Theme.Bytes(av.Sent) + " to " + av.Dests.Count + " server" + (av.Dests.Count == 1 ? "" : "s");
            if (av.TrackerCount > 0) s += ", " + av.TrackerCount + " tracker" + (av.TrackerCount == 1 ? "" : "s");
            return s + " (see Live Network Map)";
        }

        /// <summary>Finds the network app that is the same program as a memory group (matched by exe name or path).</summary>
        AppView NetworkAppForExe(string group, string path)
        {
            if (string.IsNullOrEmpty(group) && string.IsNullOrEmpty(path)) return null;
            foreach (var av in _fullSnap.Apps)
            {
                foreach (var p in av.App.ExePaths())
                {
                    if (!string.IsNullOrEmpty(path) && string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return av;
                    string fn = FileNameNoExt(p);
                    if (!string.IsNullOrEmpty(group) && string.Equals(fn, group, StringComparison.OrdinalIgnoreCase)) return av;
                }
            }
            return null;
        }

        static string FileNameNoExt(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            int i = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
            string f = i >= 0 ? p.Substring(i + 1) : p;
            int d = f.LastIndexOf('.');
            return d > 0 ? f.Substring(0, d) : f;
        }

        // ------------------------------------------------------------------ suggestions from the Connection and Memory tabs

        void AddModuleSuggestions(List<Suggestion> list)
        {
            try { AddConnectionSuggestions(list); } catch (Exception ex) { Log.Write("Connection suggestions: " + ex.Message); }
            try { AddMemorySuggestions(list); } catch (Exception ex) { Log.Write("Memory suggestions: " + ex.Message); }
        }

        void AddConnectionSuggestions(List<Suggestion> list)
        {
            var r = _connView.Result;
            if (r == null || r.Session == null) return;
            bool example = r.Session.IsExample;
            if (example && !_demo) return;   // an example loaded to look at isn't something to act on
            var topo = r.Session.Topology;
            if (r.Healthy || r.Top == null)
            {
                if (!r.EnoughData || example) return;
                var ok = new Suggestion
                {
                    Key = "conn:healthy", Sev = Severity.Normal, Area = "CONNECTION", Subject = "your network",
                    Title = "No significant connection problems",
                    Reason = "Monitored for " + DS.TimeUtil.Duration(r.MonitoredSeconds) + " with nothing that reached the internet.",
                    Detail = string.IsNullOrEmpty(r.Headline) ? "Short blips at single hops (routers answering pings slowly) are ignored because traffic through them was fine." : r.Headline,
                    NormalText = "Yes. Routers answer pings at low priority, so a slow hop on its own isn't a problem as long as everything beyond it is fine.",
                    Stat = r.Incidents.Count + " incidents"
                };
                ok.Actions.Add(new SuggestedAction { Label = "Open Connection", Glyph = "dot", Run = () => ShowTab(TabStrip.Connection) });
                list.Add(ok);
                return;
            }
            var top = r.Top;
            double hours = Math.Max(0.1, r.MonitoredSeconds / 3600);
            int lossy = r.Incidents.Count(x => x.LossTicks > 0);
            var sev = top.Score >= 0.6 && (lossy >= 3 || r.Incidents.Count >= 6) ? Severity.High : r.Confidence == "Low" ? Severity.Low : Severity.Medium;
            var s = new Suggestion
            {
                Key = "conn:" + top.Culprit + (example ? ":example" : ""),
                Sev = sev,
                Area = "CONNECTION",
                Subject = example ? "example: " + r.Session.Name.Replace("Example: ", "") : DS.Texts.ShortCulpritName(top.Culprit, topo),
                Title = (lossy > 0 ? "Connection drops: " : "Lag spikes: ") + DS.Texts.ShortCulpritName(top.Culprit, topo),
                Reason = r.Incidents.Count + " incident" + (r.Incidents.Count == 1 ? "" : "s") + " in " + DS.TimeUtil.Duration(r.MonitoredSeconds) + (lossy > 0 ? ", " + lossy + " with lost packets" : "") + " · confidence " + r.Confidence.ToLowerInvariant(),
                Stat = (r.Incidents.Count / hours).ToString(r.Incidents.Count / hours >= 10 ? "0" : "0.#") + "/hour",
                SortBytes = (long)(r.TotalWeight * 1000),
            };
            var detail = new List<string>();
            if (!string.IsNullOrEmpty(r.Headline)) detail.Add(r.Headline);
            if (top.Evidence.Count > 0) detail.Add("Why: " + string.Join(" ", top.Evidence.Take(3)));
            if (top.NextSteps.Count > 0) detail.Add("Next: " + top.NextSteps[0]);
            // cross-check: who was using the network during the worst incidents
            var worst = r.Incidents.OrderByDescending(x => x.Weight).Take(3).ToList();
            string busiest = null;
            if ((!example || _demo) && worst.Count > 0)
            {
                var counts = new Dictionary<string, int>();
                foreach (var ep in worst)
                    foreach (var line in _connView.NetworkAppsAt(ep.StartMs - 60000, ep.EndMs + 5000).Take(2))
                    {
                        string name = line.Split(new[] { "   " }, StringSplitOptions.None)[0];
                        int n; counts.TryGetValue(name, out n); counts[name] = n + 1;
                    }
                busiest = counts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault();
                if (busiest != null) detail.Add("During the worst incidents, the busiest app on the network was " + busiest + (top.Culprit == DS.Culprit.Bufferbloat ? ": its transfers are likely what's filling the line." : "."));
            }
            s.Detail = string.Join("\n\n", detail);
            s.NormalText = top.Culprit == DS.Culprit.Bufferbloat
                ? "Some latency while uploading is normal, but a well-behaved connection stays under ~30 ms extra. Big rises mean the router's queue fills up; turning on SQM / Smart Queue (or capping the app's upload speed) usually fixes it."
                : "A few brief blips a day are normal on any home network. Repeated drops that start at the same place, and carry through to the internet, aren't: that's what this is based on.";
            s.Actions.Add(new SuggestedAction { Label = "See the Diagnosis", Glyph = "doc", Primary = true, Run = () => { ShowDetail(TabStrip.Connection); _connView.ShowDiagnosis(); } });
            if (worst.Count > 0) { var ep0 = worst[0]; s.Actions.Add(new SuggestedAction { Label = "Show the Worst Incident", Glyph = "dot", Run = () => { ShowDetail(TabStrip.Connection); _connView.JumpTo(ep0); } }); }
            s.Actions.Add(new SuggestedAction { Label = "Diagnose Again", Glyph = "doc", Run = () => _connView.RefreshNow() });
            if (DS.Fixes.RecommendedFor(r).Count > 0) s.Actions.Add(new SuggestedAction { Label = "PC-side Fixes", Glyph = "shield", Run = () => { ShowDetail(TabStrip.Connection); _connView.ShowFixes(); } });
            if (busiest != null)
            {
                var av = _fullSnap.Apps.FirstOrDefault(x => x.App.Name == busiest);
                if (av != null) { string key = av.App.Key; s.Actions.Add(new SuggestedAction { Label = "Show " + busiest + " on the Map", Glyph = "dot", Run = () => ShowOnMap(key) }); }
            }
            list.Add(s);
        }

        void AddMemorySuggestions(List<Suggestion> list)
        {
            var a = _memView.Analysis;
            if (a == null) return;
            bool example = a.Session != null && a.Session.IsExample;
            if (example && !_demo) return;
            foreach (var f in a.Findings.Where(x => x.Sev != MSC.Severity.Info).OrderBy(x => x.Sev).Take(12))
            {
                var g = f.Group != null ? a.Groups.FirstOrDefault(x => x.Group == f.Group) : null;
                var s = new Suggestion
                {
                    Key = "mem:" + f.Kind + ":" + (f.Group ?? f.Tag ?? "") + (example ? ":example" : ""),
                    Sev = f.Sev == MSC.Severity.High ? Severity.High : f.Sev == MSC.Severity.Medium ? Severity.Medium : Severity.Low,
                    Area = "MEMORY",
                    Subject = example ? "example: " + (g != null ? g.Display : a.Session.Name.Replace("Example: ", "")) : (g != null ? g.Display : f.Tag != null ? "driver tag " + f.Tag : "this PC"),
                    Title = f.Title,
                    Reason = FirstSentence(f.Detail),
                    Detail = f.Detail,
                    Stat = f.RateMBh >= 1 ? "+" + Math.Round(f.RateMBh) + " MB/h" : f.Bytes >= 1 << 20 ? MSC.TimeUtil.Bytes(f.Bytes) : null,
                    SortBytes = (long)f.Bytes,
                    NormalText = MemoryNormalText(f.Kind),
                };
                if (!example && g != null)
                {
                    var av = NetworkAppForExe(g.Group, g.Path);
                    if (av != null)
                    {
                        s.App = av;
                        s.Detail += "\n\nThe same program on the network this session: ↑ " + Theme.Bytes(av.Sent) + " to " + av.Dests.Count + " server" + (av.Dests.Count == 1 ? "" : "s") + (av.TrackerCount > 0 ? ", including " + av.TrackerCount + " tracker" + (av.TrackerCount == 1 ? "" : "s") : "") + ".";
                    }
                }
                bool first = true;
                foreach (var k in f.Actions.Distinct().Take(3))
                {
                    var kk = k; var ff = f; var gg = g;
                    bool confirm = MemScope.Platform.MemActions.NeedsConfirm(k);
                    s.Actions.Add(new SuggestedAction { Label = FindingCard.Label(k), Glyph = confirm ? "shield" : "doc", Primary = first && confirm, Run = () => { ShowDetail(TabStrip.Memory); _memView.DoAction(kk, gg, ff); } });
                    if (confirm) first = false;
                }
                if (g != null) { string grp = g.Group; s.Actions.Add(new SuggestedAction { Label = "Show in Memory", Glyph = "dot", Run = () => { ShowDetail(TabStrip.Memory); _memView.SelectGroup(grp); } }); }
                else s.Actions.Add(new SuggestedAction { Label = "Open Memory", Glyph = "dot", Run = () => ShowTab(TabStrip.Memory) });
                s.Actions.Add(new SuggestedAction { Label = _memView.Checking ? "Checking…" : "Check Again", Glyph = "dot", Run = () => { _memView.RefreshNow(); BuildSuggestions(); if (_suggestView.Visible) RefreshSuggestionsView(); } });
                list.Add(s);
            }
        }

        static string FirstSentence(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = s.IndexOf(". ", StringComparison.Ordinal);
            return i > 0 && i < 160 ? s.Substring(0, i + 1) : (s.Length > 160 ? s.Substring(0, 157) + "…" : s);
        }

        static string MemoryNormalText(MSC.FindingKind k)
        {
            switch (k)
            {
                case MSC.FindingKind.MemoryLeak:
                case MSC.FindingKind.HandleLeak:
                case MSC.FindingKind.GdiLeak:
                    return "No. Normal apps grow while you use them and level off (caches do the same). This one has climbed steadily for hours without coming back down, which is what a leak looks like. Restarting it gives the memory back until the app is fixed.";
                case MSC.FindingKind.DriverLeak:
                    return "No. Driver memory normally stays flat. A tag that only grows is a driver leak; only a driver update (or a reboot) gives it back.";
                case MSC.FindingKind.IdleBackground:
                    return "Common, but avoidable. Launchers and device tools often start with Windows and sit in the background all day without being opened.";
                case MSC.FindingKind.Hog:
                    return "Unusual. It's far bigger than that kind of app normally is.";
                case MSC.FindingKind.Pressure:
                    return "Not ideal. When RAM runs out, Windows reads pages back from disk, which is what causes stutter in games.";
                default:
                    return null;
            }
        }
    }
}
