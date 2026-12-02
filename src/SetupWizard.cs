using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Forms;
using DS = DropScope.Core;
using DSP = DropScope.Platform;

namespace AllScope
{
    /// <summary>Where the fan-speed helper (LibreHardwareMonitor) stands.</summary>
    internal enum FanHelper { Checking, Showing, RunningNoServer, InstalledNotRunning, NotInstalled }

    /// <summary>
    /// First-time setup: Basic or Advanced, how this PC is connected (router, mesh node, ISP), the fan-speed helper,
    /// and how AllScope runs (sign-in, tray, notifications). Shown on the very first start; Options → First-Time Setup runs it again.
    /// Every step can be skipped, and everything in it is also in Settings.
    /// </summary>
    internal sealed class SetupWizard : Form
    {
        /// <summary>What the wizard needs from the main window.</summary>
        public sealed class Host
        {
            public Settings Settings;
            public bool Demo;
            public Func<DS.AppSettings> ConnConfig;                 // the Connection tab's current setup
            public Action<DS.AppSettings, bool> ApplyConn;          // save it; true = start watching now
            public Func<bool> OpenConnAdvanced;                     // the full Setup window; true if saved
            public Func<Tuple<FanHelper, int>> FanStatus;           // where the helper stands, and how many fans show
            public Action FanSetUp, FanWebServer;
            public Action<bool> SetBasic;
        }

        enum Step { Welcome, Connection, Fans, Running, Done }
        static readonly string[] StepNames = { "Welcome", "Your Connection", "Fan Speeds", "While It Runs", "All Set" };

        readonly Host _host;
        Step _step;
        readonly Panel _rail = new Panel(), _body = new Panel(), _foot = new Panel();
        readonly FlatButton _next = new FlatButton("Next") { On = true }, _back = new FlatButton("Back"), _skip = new FlatButton("Skip Setup"), _more = new FlatButton("More Options…");
        readonly Timer _poll = new Timer { Interval = 3000 };
        int _y;

        // choices (kept when going Back and forth)
        bool _basic;
        int _conn = -1;                 // card index: 0 Wi-Fi, 1 router, 2 mesh node, 3 switch / wall jack
        int _backhaul = 0, _isp = 5;    // mesh link (Wireless, Wired, Not sure) and internet type (index into IspNames)
        string _routerIp = "", _nodeIp = "";
        bool _watch = true, _startup, _tray, _notify, _updates;
        bool _connSkipped = true;
        Tuple<FanHelper, int> _fan = Tuple.Create(FanHelper.Checking, 0);

        // what was found on this PC
        DSP.NetDiscovery.AdapterChoice _adapter;
        bool _wireless;
        List<DSP.NetDiscovery.Hop> _hops;
        bool _tracing, _detected, _finding;
        string _traceNote = "", _findNote = "";

        // live controls on the current page
        TextBox _routerBox, _nodeBox;
        Label _traceLbl, _findLbl, _fanHead, _fanLine;
        FlatButton _fanBtn, _findBtn;
        Panel _fanDot;

        static readonly string[] ConnTitles = { "Wi-Fi", "Cable Into the Router", "Cable Into a Mesh Node", "Cable Into a Switch or Wall Jack" };
        static readonly string[] ConnDescs =
        {
            "Wireless, to your router or to a mesh point.",
            "An Ethernet cable straight into the main router.",
            "A cable into a mesh point or extender that links back to the main router.",
            "A switch, dock or wall port sits between this PC and the router.",
        };
        static readonly DS.ConnectionType[] ConnTypes = { DS.ConnectionType.WiFi, DS.ConnectionType.EthernetToRouter, DS.ConnectionType.EthernetViaMesh, DS.ConnectionType.EthernetViaSwitch };
        static readonly string[] BackNames = { "Wireless", "Wired", "Not Sure" };
        static readonly string[] IspNames = { "Fiber", "Cable", "DSL", "5G / Fixed Wireless", "Satellite", "Not Sure" };

        /// <summary>After closing: the user asked for the Appearance window.</summary>
        public bool WantsAppearance { get; private set; }

        public SetupWizard(Host host, int start = 0)
        {
            _host = host;
            var s = host.Settings;
            _basic = s.BasicMode; _tray = s.CloseToTray; _notify = s.Notify; _updates = s.UpdateChecks;
            _startup = host.Demo ? true : StartupTask.IsOn || !s.SetupWizardDone;   // suggested on: a monitor is most useful when it's always running

            var cfg = host.ConnConfig != null ? host.ConnConfig() : null;
            if (cfg != null && cfg.SetupDone)
            {
                _conn = Array.IndexOf(ConnTypes, cfg.Topology.Connection);
                _backhaul = cfg.Topology.Backhaul == DS.BackhaulType.Wireless ? 0 : cfg.Topology.Backhaul == DS.BackhaulType.None ? 2 : 1;
                _isp = cfg.Topology.Isp == DS.IspType.Other ? 5 : Math.Min(4, (int)cfg.Topology.Isp);
                var gw = cfg.Targets.FirstOrDefault(t => t.Role == DS.TargetRole.Gateway);
                var node = cfg.Targets.FirstOrDefault(t => t.Role == DS.TargetRole.MeshNode);
                if (gw != null) _routerIp = gw.Address;
                if (node != null) _nodeIp = node.Address;
                _watch = cfg.ResumeMonitoringOnLaunch || !cfg.SetupDone;
            }

            int dc;
            if (host.Demo && int.TryParse(Program.Arg("--wizard-conn"), out dc) && dc >= 0 && dc < 4) _conn = dc;   // screenshots
            if (host.Demo && Program.Arg("--wizard-found") != null) { _nodeIp = "192.168.68.2"; _findNote = "Found it: 192.168.68.2 answers in 1 ms and is made by the same company as your router."; }

            Text = "AllScope setup";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            KeyPreview = true;
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(Theme.S(940), work.Width - Theme.S(20)), Math.Min(Theme.S(730), work.Height - Theme.S(60)));   // scrolls on a small screen

            _rail.Dock = DockStyle.Left; _rail.Width = Theme.S(230); _rail.BackColor = Theme.PanelAlt;
            _rail.Paint += PaintRail;
            _rail.MouseClick += (o, e) => { int i = RailHit(e.Location); if (i >= 0 && i < (int)_step) Go((Step)i); };
            _rail.MouseMove += (o, e) => _rail.Cursor = RailHit(e.Location) is int i && i >= 0 && i < (int)_step ? Cursors.Hand : Cursors.Default;

            _foot.Dock = DockStyle.Bottom; _foot.Height = Theme.S(68); _foot.BackColor = Theme.Panel;
            _foot.Paint += (o, e) => e.Graphics.DrawLine(Theme.Pen(Theme.Border, 1), 0, 0, _foot.Width, 0);
            foreach (var b in new[] { _next, _back, _skip, _more }) { b.BackColor = Theme.Panel; b.Height = Theme.S(36); _foot.Controls.Add(b); }
            _next.Click += (o, e) => Next();
            _back.Click += (o, e) => { if (_step > 0) Go(_step - 1); };
            _skip.Click += (o, e) => Close();
            _more.Click += (o, e) => OpenAdvanced();
            _foot.Resize += (o, e) => LayoutFoot();

            _body.Dock = DockStyle.Fill; _body.BackColor = Theme.Panel; _body.AutoScroll = true;

            Controls.Add(_body);
            Controls.Add(_foot);
            Controls.Add(_rail);
            DarkUi.DarkScrollbars(this);

            KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
                else if (e.KeyCode == Keys.Enter && !(ActiveControl is TextBox)) { Next(); e.Handled = true; }
            };
            _poll.Tick += (o, e) => { if (_step == Step.Fans) RefreshFans(); };
            FormClosed += (o, e) => { _poll.Stop(); _poll.Dispose(); };

            Go((Step)Math.Max(0, Math.Min((int)Step.Done, start)));
            Shown += (o, e) => { Detect(); _next.Focus(); };
        }

        // ------------------------------------------------------------------ navigation

        void Next()
        {
            if (!Commit(_step)) return;
            if (_step == Step.Done) { Close(); return; }
            Go(_step + 1);
        }

        /// <summary>Applies what this step chose. False keeps the user on it.</summary>
        bool Commit(Step s)
        {
            var st = _host.Settings;
            switch (s)
            {
                case Step.Welcome:
                    if (_host.SetBasic != null) _host.SetBasic(_basic); else st.BasicMode = _basic;
                    break;
                case Step.Connection:
                    ReadBoxes();
                    if (_conn < 0) { _connSkipped = true; break; }   // nothing picked: leave it for later
                    IPAddress a;
                    if (_routerIp.Length > 0 && !IPAddress.TryParse(_routerIp, out a)) { Warn("The router address doesn't look right", "Type it like 192.168.1.1, or leave it empty and AllScope pings internet servers only."); return false; }
                    if (_conn == 2 && _nodeIp.Length > 0 && !IPAddress.TryParse(_nodeIp, out a)) { Warn("The mesh node address doesn't look right", "Type it like 192.168.68.2 (it's in your mesh app under the node's details), press Find It, or leave it empty."); return false; }
                    ApplyConnection();
                    break;
                case Step.Running:
                    st.CloseToTray = _tray; st.Notify = _notify; st.UpdateChecks = _updates;
                    if (!_host.Demo && _startup != StartupTask.IsOn)
                    {
                        Cursor = Cursors.WaitCursor;
                        string err = StartupTask.Set(_startup);
                        Cursor = Cursors.Default;
                        if (err != null) { Warn(_startup ? "Couldn't set AllScope to start when you sign in" : "Couldn't stop AllScope starting when you sign in", err); _startup = StartupTask.IsOn; Render(); return false; }
                    }
                    st.Save();
                    break;
            }
            return true;
        }

        void Warn(string title, string body) { DarkDialog.Info(this, title, body); }

        void Go(Step s)
        {
            _step = s;
            Render();
            _rail.Invalidate();
            if (s == Step.Fans) { RefreshFans(); _poll.Start(); } else _poll.Stop();
        }

        void LayoutFoot()
        {
            int pad = Theme.S(24), h = _next.Height, y = (_foot.Height - h) / 2;
            _next.Width = Math.Max(Theme.S(110), _next.PreferredWidth());
            _back.Width = Math.Max(Theme.S(90), _back.PreferredWidth());
            _skip.Width = Math.Max(Theme.S(110), _skip.PreferredWidth());
            _next.Location = new Point(_foot.Width - pad - _next.Width, y);
            _back.Location = new Point(_next.Left - Theme.S(10) - _back.Width, y);
            _skip.Location = new Point(pad, y);
            _more.Width = Math.Max(Theme.S(110), _more.PreferredWidth());
            _more.Location = new Point(_back.Visible ? _back.Left - Theme.S(10) - _more.Width : _next.Left - Theme.S(10) - _more.Width, y);
        }

        // ------------------------------------------------------------------ left rail

        Rectangle RailRow(int i) { return new Rectangle(Theme.S(14), Theme.S(120) + i * Theme.S(46), _rail.Width - Theme.S(28), Theme.S(40)); }
        int RailHit(Point p) { for (int i = 0; i < StepNames.Length; i++) if (RailRow(i).Contains(p)) return i; return -1; }

        void PaintRail(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Quality(g);
            int pad = Theme.S(24);
            TextRenderer.DrawText(g, "AllScope", Theme.Title, new Point(pad, Theme.S(28)), Theme.Text, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "First-Time Setup", Theme.UiSmall, new Point(pad, Theme.S(28) + Theme.Title.Height + Theme.S(4)), Theme.TextDim, TextFormatFlags.NoPadding);
            for (int i = 0; i < StepNames.Length; i++)
            {
                var r = RailRow(i);
                bool cur = i == (int)_step, done = i < (int)_step;
                if (cur) Theme.FillRound(g, Theme.Mix(Theme.PanelAlt, Theme.Accent, 0.14f), r, Theme.F(8));
                float d = Theme.F(24), cx = r.X + Theme.F(12), cy = r.Y + (r.Height - d) / 2f;
                var dot = new RectangleF(cx, cy, d, d);
                if (done) { g.FillEllipse(Theme.Brush(Theme.Mix(Theme.PanelAlt, Theme.Good, 0.85f)), dot); DrawCheck(g, dot, Theme.Bg); }
                else
                {
                    if (cur) g.FillEllipse(Theme.Brush(Theme.Accent), dot);
                    else g.DrawEllipse(Theme.Pen(Theme.A(Theme.Text, 70), Theme.F(1.4f)), dot);
                    TextRenderer.DrawText(g, (i + 1).ToString(), Theme.TinyBold, Rectangle.Round(dot), cur ? Theme.Bg : Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
                var tr = new Rectangle((int)(dot.Right + Theme.F(12)), r.Y, r.Right - (int)(dot.Right + Theme.F(12)), r.Height);
                TextRenderer.DrawText(g, StepNames[i], cur ? Theme.UiBold : Theme.Ui, tr, cur ? Theme.Text : done ? Theme.TextDim : Theme.TextFaint, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }
            string foot = "Everything here is also in Settings. Options → First-Time Setup runs this again.";
            var fr = new Rectangle(pad, _rail.Height - Theme.S(96), _rail.Width - pad * 2, Theme.S(80));
            TextRenderer.DrawText(g, foot, Theme.UiSmall, fr, Theme.TextFaint, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.Bottom);
        }

        static void DrawCheck(Graphics g, RectangleF r, Color c)
        {
            var pen = Theme.Pen(c, Math.Max(1.6f, Theme.F(2f)));
            g.DrawLines(pen, new[] { new PointF(r.X + r.Width * 0.28f, r.Y + r.Height * 0.52f), new PointF(r.X + r.Width * 0.44f, r.Y + r.Height * 0.67f), new PointF(r.X + r.Width * 0.72f, r.Y + r.Height * 0.36f) });
        }

        // ------------------------------------------------------------------ pages

        int Inner { get { return _body.ClientSize.Width - Theme.S(48) - Theme.S(16); } }   // room for a scrollbar

        void Render()
        {
            _body.SuspendLayout();
            _body.AutoScrollPosition = Point.Empty;
            foreach (Control c in _body.Controls.Cast<Control>().ToList()) { _body.Controls.Remove(c); c.Dispose(); }
            _routerBox = _nodeBox = null; _traceLbl = _findLbl = _fanHead = _fanLine = null; _fanBtn = _findBtn = null; _fanDot = null;
            _y = Theme.S(24);
            switch (_step)
            {
                case Step.Welcome: PageWelcome(); break;
                case Step.Connection: PageConnection(); break;
                case Step.Fans: PageFans(); break;
                case Step.Running: PageRunning(); break;
                case Step.Done: PageDone(); break;
            }
            _body.Controls.Add(new Panel { Location = new Point(0, _y), Size = new Size(1, Theme.S(4)), BackColor = Theme.Panel });   // bottom margin when it scrolls
            _body.ResumeLayout();

            _back.Visible = _step > 0;
            _skip.Visible = _step < Step.Done;
            _more.Visible = _step == Step.Connection;
            _next.Text = _step == Step.Done ? "Finish" : _step == Step.Welcome ? "Let's Go" : "Next";
            LayoutFoot();
            _next.Invalidate();
        }

        int X0 { get { return Theme.S(32); } }

        void Title(string t, string sub)
        {
            Add(Wrapped(t, Theme.Big, Theme.Text, Inner), Theme.S(8));
            if (sub != null) Add(Wrapped(sub, Theme.Ui, Theme.TextDim, Inner), Theme.S(20));
        }

        void Section(string t) { Add(Wrapped(t, Theme.TinyBold, Theme.TextFaint, Inner), Theme.S(8)); }

        Label Para(string t, Color c, int after = 14) { var l = Wrapped(t, Theme.Ui, c, Inner); Add(l, Theme.S(after)); return l; }

        void Add(Control c, int after)
        {
            c.Location = new Point(X0, _y);
            _body.Controls.Add(c);
            _y += c.Height + after;
        }

        static Label Wrapped(string text, Font font, Color fore, int width)
        {
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
            var sz = TextRenderer.MeasureText(text ?? "", font, new Size(width - Theme.S(4), int.MaxValue), flags);
            return new Label { Text = text, Font = font, ForeColor = fore, BackColor = Theme.Panel, AutoSize = false, UseMnemonic = false, Size = new Size(width, sz.Height + Theme.S(4)) };
        }

        FlatButton Button(string text, Action click, bool primary = false)
        {
            var b = new FlatButton(text) { On = primary, BackColor = Theme.Panel, Height = Theme.S(34) };
            b.Width = Math.Max(Theme.S(96), b.PreferredWidth());
            b.Click += (o, e) => click();
            return b;
        }

        void PageWelcome()
        {
            Title("Welcome to AllScope", "A few quick questions so everything works on this PC: how much detail you want, how your internet is set up, and the helper that reads fan speeds. It takes about a minute, and you can change all of it later.");
            Section("HOW MUCH DO YOU WANT TO SEE?");
            var cards = new ChoiceCards(Inner, 2,
                new[] { "Basic", "Advanced" },
                new[]
                {
                    "Plain words. Is the internet OK, is anything tracking you, is the PC running hot or getting full, and the few things worth doing about it.",
                    "Every number. Servers and companies, ping graphs, per-app memory, drivers and the sound equalizer. For people who like the details.",
                }) { Selected = _basic ? 0 : 1 };
            cards.Picked += i => _basic = i == 0;
            Add(cards, Theme.S(14));
            Para("Switch any time with Basic | Advanced at the top of the window.", Theme.TextFaint);
        }

        void PageConnection()
        {
            Title("How Does This PC Get Online?", "AllScope pings each device between this PC and the internet, so when the connection drops or lags it can tell where it broke: this PC, the router, a mesh node or your provider.");
            var cards = new ChoiceCards(Inner, 2, ConnTitles, ConnDescs) { Selected = _conn };
            if (_conn < 0 && _detected) cards.Hint = _wireless ? 0 : -1;
            cards.Picked += i => { ReadBoxes(); _conn = i; Render(); };
            Add(cards, Theme.S(16));
            if (_conn < 0) { Para("Pick one to continue, or press Next to set it up later on the Connection tab.", Theme.TextFaint); return; }

            Section("WHAT ALLSCOPE FOUND");
            _routerBox = FieldRow("Main Router", _routerIp, "192.168.1.1", null, null);
            _traceLbl = Para(TraceText(), Theme.TextDim, 8);
            if (_conn == 2)
            {
                _nodeBox = FieldRow("Mesh Node", _nodeIp, "its IP, e.g. 192.168.68.2", "Find It", FindNode);
                _findLbl = Para(_findNote.Length > 0 ? _findNote : "The node your cable goes into. With it, AllScope can tell a bad cable or node apart from a weak mesh link or a router problem. Find It pings every device and picks the likeliest one; it's also in your mesh app under the node's details.", Theme.TextDim, 8);
                var back = Pills("Link to the router", BackNames, _backhaul, i => _backhaul = i);
                Add(back, Theme.S(6));
            }
            var isp = Pills("Internet type", IspNames, _isp, i => _isp = i);
            Add(isp, Theme.S(14));
            Toggle("Watch My Connection Now and Whenever AllScope Opens",
                "Records quietly in the background. When something goes wrong, the Connection tab shows where. Recordings stay on this PC.",
                _watch, v => _watch = v);
        }

        TextBox FieldRow(string label, string value, string hint, string button, Action click)
        {
            int h = Theme.S(36), lw = Theme.S(130);
            var row = new Panel { Size = new Size(Inner, h), BackColor = Theme.Panel };
            var l = new Label { Text = label, Font = Theme.UiBold, ForeColor = Theme.Text, BackColor = Theme.Panel, AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(0, 0, lw, h), TextAlign = ContentAlignment.MiddleLeft };
            int bw = 0;
            FlatButton b = null;
            if (button != null) { b = Button(button, click); bw = b.Width + Theme.S(10); b.Location = new Point(Inner - b.Width, (h - b.Height) / 2); }
            var field = new Panel { BackColor = Theme.Field, Bounds = new Rectangle(lw, 0, Math.Min(Theme.S(260), Inner - lw - bw), h) };
            var tb = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Ui, Text = value ?? "" };
            tb.Location = new Point(Theme.S(10), (h - tb.PreferredHeight) / 2 + Theme.S(1));
            tb.Width = field.Width - Theme.S(20);
            var ph = new Label { Text = hint, Font = Theme.Ui, ForeColor = Theme.TextFaint, BackColor = Theme.Field, AutoSize = true, UseMnemonic = false, Location = tb.Location, Cursor = Cursors.IBeam, Visible = tb.Text.Length == 0 };
            ph.Click += (o, e) => tb.Focus();
            tb.TextChanged += (o, e) => ph.Visible = tb.Text.Length == 0;
            tb.GotFocus += (o, e) => field.Invalidate();
            tb.LostFocus += (o, e) => { field.Invalidate(); ReadBoxes(); };
            field.Paint += (o, e) => e.Graphics.DrawRectangle(Theme.Pen(tb.Focused ? Theme.Accent : Theme.Border, 1), 0, 0, field.Width - 1, field.Height - 1);
            field.Controls.Add(ph); field.Controls.Add(tb); ph.BringToFront();
            row.Controls.Add(l); row.Controls.Add(field);
            if (b != null) { b.Location = new Point(field.Right + Theme.S(10), (h - b.Height) / 2); row.Controls.Add(b); if (button == "Find It") _findBtn = b; }
            Add(row, Theme.S(8));
            return tb;
        }

        Control Pills(string label, string[] items, int sel, Action<int> picked)
        {
            int h = Theme.S(34), lw = Theme.S(130);
            var row = new Panel { Size = new Size(Inner, h), BackColor = Theme.Panel };
            row.Controls.Add(new Label { Text = label, Font = Theme.UiBold, ForeColor = Theme.Text, BackColor = Theme.Panel, AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(0, 0, lw, h), TextAlign = ContentAlignment.MiddleLeft });
            var p = new PillTabs(items) { Bounds = new Rectangle(lw, 0, Inner - lw, h), BackColor = Theme.Panel };
            p.Selected = Math.Max(0, Math.Min(items.Length - 1, sel));
            p.SelectedChanged += (o, e) => picked(p.Selected);
            row.Controls.Add(p);
            return row;
        }

        void Toggle(string title, string desc, bool on, Action<bool> set)
        {
            int sw = Theme.S(44), gap = Theme.S(16), tw = Inner - sw - gap;
            var t = Wrapped(title, Theme.UiBold, Theme.Text, tw);
            var d = Wrapped(desc, Theme.UiSmall, Theme.TextDim, tw);
            var row = new Panel { Size = new Size(Inner, t.Height + Theme.S(2) + d.Height), BackColor = Theme.Panel };
            var tg = new ToggleSwitch { On = on, Location = new Point(0, Theme.S(1)) };
            tg.Toggled += (o, e) => set(tg.On);
            t.Location = new Point(sw + gap, 0); d.Location = new Point(sw + gap, t.Height + Theme.S(2));
            t.Cursor = d.Cursor = Cursors.Hand;
            t.Click += (o, e) => { tg.On = !tg.On; set(tg.On); };
            d.Click += (o, e) => { tg.On = !tg.On; set(tg.On); };
            row.Controls.Add(tg); row.Controls.Add(t); row.Controls.Add(d);
            Add(row, Theme.S(16));
        }

        void PageFans()
        {
            Title("Fan Speeds and CPU Temperature", "Windows can't read fan speeds or the processor's own temperature by itself; that takes a small hardware driver. LibreHardwareMonitor is a free, open-source monitor that has one, and AllScope reads it while it runs.");
            int h = Theme.S(96);
            var card = new Panel { Size = new Size(Inner, h), BackColor = Theme.Panel };
            card.Paint += (o, e) => { var g = e.Graphics; Theme.Quality(g); Theme.FillRound(g, Theme.PanelAlt, new RectangleF(0, 0, card.Width - 1, card.Height - 1), Theme.F(10)); };
            _fanDot = new Panel { Bounds = new Rectangle(Theme.S(18), Theme.S(24), Theme.S(12), Theme.S(12)), BackColor = Theme.PanelAlt };
            _fanDot.Paint += (o, e) => { Theme.Quality(e.Graphics); e.Graphics.FillEllipse(Theme.Brush(FanColor()), 0, 0, _fanDot.Width - 1, _fanDot.Height - 1); };
            _fanBtn = Button("…", FanAction, true);
            _fanBtn.BackColor = Theme.PanelAlt;
            int textW = Inner - Theme.S(44) - Theme.S(230);
            _fanHead = new Label { Font = Theme.UiBold, ForeColor = Theme.Text, BackColor = Theme.PanelAlt, AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(Theme.S(42), Theme.S(18), textW, Theme.S(24)) };
            _fanLine = new Label { Font = Theme.UiSmall, ForeColor = Theme.TextDim, BackColor = Theme.PanelAlt, AutoSize = false, UseMnemonic = false, Bounds = new Rectangle(Theme.S(42), Theme.S(44), textW, h - Theme.S(52)) };
            card.Controls.Add(_fanDot); card.Controls.Add(_fanHead); card.Controls.Add(_fanLine); card.Controls.Add(_fanBtn);
            Add(card, Theme.S(18));
            ShowFan();
            Para("Once it's set up, open LibreHardwareMonitor's Options menu and tick Start Minimized, Minimize To Tray and Run On Windows Startup, so it's always there when AllScope is.", Theme.TextDim);
            Para("Not needed? Press Next. Heat & Fans still shows Windows' own temperature and what's keeping the processor busy, and the same button is there later.", Theme.TextFaint);
        }

        Color FanColor()
        {
            switch (_fan.Item1)
            {
                case FanHelper.Showing: return Theme.Good;
                case FanHelper.RunningNoServer: case FanHelper.InstalledNotRunning: return Theme.Warn;
                case FanHelper.Checking: return Theme.TextFaint;
                default: return Theme.Accent;
            }
        }

        void ShowFan()
        {
            if (_fanHead == null) return;
            string head, line, btn = null;
            switch (_fan.Item1)
            {
                case FanHelper.Showing:
                    head = "Fan speeds are showing";
                    line = (_fan.Item2 > 0 ? _fan.Item2 + (_fan.Item2 == 1 ? " fan" : " fans") + " and the processor temperature" : "The sensors") + " are coming through. Nothing else to do.";
                    break;
                case FanHelper.RunningNoServer:
                    head = "LibreHardwareMonitor is running, but AllScope can't read it yet";
                    line = "Newer versions share their sensors through a small built-in web server that's off at first. Turn it on once and it stays on.";
                    btn = "Turn It On for Me";
                    break;
                case FanHelper.InstalledNotRunning:
                    head = "LibreHardwareMonitor is installed, but not running";
                    line = "Start it and the fans show up within a few seconds.";
                    btn = "Start It";
                    break;
                case FanHelper.NotInstalled:
                    head = "Not set up yet";
                    line = "AllScope can install LibreHardwareMonitor with Windows' own package manager (winget) and start it. It asks first, and you see every step.";
                    btn = "Set Up Fan Speeds…";
                    break;
                default:
                    head = "Checking…"; line = "Looking for LibreHardwareMonitor on this PC."; break;
            }
            _fanHead.Text = head; _fanLine.Text = line;
            _fanBtn.Visible = btn != null;
            if (btn != null)
            {
                _fanBtn.Text = btn;
                _fanBtn.Width = Math.Max(Theme.S(120), _fanBtn.PreferredWidth());
                _fanBtn.Location = new Point(_fanBtn.Parent.Width - Theme.S(18) - _fanBtn.Width, (_fanBtn.Parent.Height - _fanBtn.Height) / 2);
            }
            _fanDot.Invalidate();
        }

        void FanAction()
        {
            if (_fan.Item1 == FanHelper.RunningNoServer) { if (_host.FanWebServer != null) _host.FanWebServer(); }
            else if (_host.FanSetUp != null) _host.FanSetUp();
            RefreshFans();
        }

        void RefreshFans()
        {
            if (_host.FanStatus == null) return;
            Task.Run(() => { try { return _host.FanStatus(); } catch { return Tuple.Create(FanHelper.NotInstalled, 0); } })
                .ContinueWith(t => { try { BeginInvoke((Action)(() => { _fan = t.Result; ShowFan(); })); } catch { } });
        }

        void PageRunning()
        {
            Title("While AllScope Runs", "A connection or memory problem is easiest to pin down when AllScope was already watching when it happened.");
            Toggle("Start AllScope When I Sign In",
                "It starts in the tray a few seconds after you sign in to Windows, so recordings don't have gaps. Windows only lets a program that needs administrator rights start by itself through Task Scheduler, so AllScope adds a task there named AllScope. Turning this off removes it.",
                _startup, v => _startup = v);
            Toggle("Keep Watching in the Tray When I Close the Window",
                "Closing the window leaves AllScope running next to the clock. Right-click its icon to exit.",
                _tray, v => _tray = v);
            Toggle("Notify Me About New Trackers",
                "A Windows notification when an app starts talking to a tracking company it hasn't used before (while the window is minimized or in the tray).",
                _notify, v => _notify = v);
            Toggle("Tell Me When a New Version Is Out",
                "Checks GitHub about once a day. Only the latest version number is fetched; nothing about you is sent. Updating is always your call.",
                _updates, v => _updates = v);
        }

        void PageDone()
        {
            Title("All Set", "Here's how AllScope is set up. Everything is in Settings if you want to change it.");
            Summary(true, _basic ? "Basic mode" : "Advanced mode", _basic ? "Plain words and the few things worth doing." : "Every number and every tab.");
            if (!_connSkipped)
            {
                var parts = new List<string> { ConnTitles[_conn] };
                if (_routerIp.Length > 0) parts.Add("router " + _routerIp);
                if (_conn == 2) parts.Add(_nodeIp.Length > 0 ? "node " + _nodeIp : "no mesh node yet");
                Summary(true, _watch ? "Watching your connection" : "Connection set up", string.Join(" · ", parts) + (_watch ? "" : ". Press Start Monitoring on the Connection tab when you want it."));
            }
            else Summary(false, "Connection not set up yet", "The Connection tab asks when you start monitoring there.");
            bool fans = _fan.Item1 == FanHelper.Showing;
            Summary(fans, fans ? "Fan speeds are showing" : "Fan speeds not set up", fans ? "From LibreHardwareMonitor." : "Heat & Fans has the Set Up Fan Speeds button whenever you want it.");
            Summary(_startup, _startup ? "Starts when you sign in" : "Starts when you open it", _tray ? "Closing the window keeps it in the tray." : "Closing the window exits.");
            _y += Theme.S(8);
            var look = Button("Change the Look…", () => { WantsAppearance = true; Close(); });
            Add(look, Theme.S(6));
            Para("Themes, accent colour, text size and font. It opens after you finish here.", Theme.TextFaint);
        }

        void Summary(bool ok, string head, string line)
        {
            int dot = Theme.S(22), gap = Theme.S(14), tw = Inner - dot - gap;
            var t = Wrapped(head, Theme.UiBold, Theme.Text, tw);
            var d = Wrapped(line, Theme.UiSmall, Theme.TextDim, tw);
            var row = new Panel { Size = new Size(Inner, Math.Max(dot, t.Height + d.Height + Theme.S(2))), BackColor = Theme.Panel };
            var icon = new Panel { Bounds = new Rectangle(0, 0, dot, dot), BackColor = Theme.Panel };
            icon.Paint += (o, e) =>
            {
                var g = e.Graphics; Theme.Quality(g);
                var r = new RectangleF(0.5f, 0.5f, dot - 1.5f, dot - 1.5f);
                if (ok) { g.FillEllipse(Theme.Brush(Theme.Good), r); DrawCheck(g, r, Theme.Bg); }
                else g.DrawEllipse(Theme.Pen(Theme.A(Theme.Text, 80), Theme.F(1.4f)), r);
            };
            t.Location = new Point(dot + gap, 0); d.Location = new Point(dot + gap, t.Height + Theme.S(2));
            row.Controls.Add(icon); row.Controls.Add(t); row.Controls.Add(d);
            Add(row, Theme.S(16));
        }

        // ------------------------------------------------------------------ connection: detect, find the node, save

        void ReadBoxes()
        {
            if (_routerBox != null && !_routerBox.IsDisposed) _routerIp = _routerBox.Text.Trim();
            if (_nodeBox != null && !_nodeBox.IsDisposed) _nodeIp = _nodeBox.Text.Trim();
        }

        string TraceText()
        {
            if (_tracing) return "Tracing the route to the internet to find your provider's first hops (up to 20 seconds)…";
            if (_traceNote.Length > 0) return _traceNote;
            return "";
        }

        /// <summary>Finds the adapter, the router and (in the background) the route past it.</summary>
        void Detect()
        {
            if (_detected || _tracing) return;
            if (_host.Demo)
            {
                _wireless = false; _detected = true;
                if (_routerIp.Length == 0) _routerIp = "192.168.68.1";
                _traceNote = "Past the router: 2 hops at your internet provider (100.64.0.1, 72.14.208.1). AllScope pings both, plus Cloudflare, Google and Quad9.";
                if (_step == Step.Connection) Render();
                return;
            }
            _tracing = true;
            if (_step == Step.Connection && _traceLbl != null) _traceLbl.Text = TraceText();
            string want = _host.ConnConfig != null ? _host.ConnConfig().AdapterId : null;
            Task.Run(() =>
            {
                var ads = DSP.NetDiscovery.Adapters();
                var ad = ads.FirstOrDefault(a => a.Id == want && a.Gateway != null) ?? ads.FirstOrDefault(a => a.IsDefaultRoute) ?? ads.FirstOrDefault();
                List<DSP.NetDiscovery.Hop> hops = null;
                try { hops = DSP.NetDiscovery.Traceroute(IPAddress.Parse("1.1.1.1"), 10, 1000); } catch (Exception ex) { Log.Write("Setup traceroute: " + ex.Message); }
                return Tuple.Create(ad, hops);
            }).ContinueWith(t =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _tracing = false; _detected = true;
                        if (t.IsFaulted) { _traceNote = "Couldn't look at the network adapters: " + t.Exception.GetBaseException().Message; Rerender(); return; }
                        _adapter = t.Result.Item1; _hops = t.Result.Item2;
                        _wireless = _adapter != null && _adapter.Nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                        ReadBoxes();
                        if (_routerIp.Length == 0 && _adapter != null && _adapter.Gateway != null) _routerIp = _adapter.Gateway.ToString();
                        _traceNote = RouteNote();
                        Rerender();
                    }));
                }
                catch { }
            });
        }

        void Rerender()
        {
            if (_step != Step.Connection) return;
            var focus = ActiveControl;
            if (focus == _routerBox || focus == _nodeBox) { if (_traceLbl != null) _traceLbl.Text = TraceText(); return; }   // don't pull the page out from under someone typing
            Render();
        }

        string RouteNote()
        {
            if (_adapter == null) return "No network adapter with an internet route was found. Connect, then press More Options… (or set it up later on the Connection tab).";
            var isp = _hops == null ? new List<DS.TargetInfo>() : DSP.NetDiscovery.SuggestTargets(_adapter.Gateway, _hops, null).Where(x => x.Role == DS.TargetRole.IspHop).ToList();
            string adapter = "Adapter: " + _adapter.Nic.Name + (_wireless ? " (Wi-Fi)" : "") + ".";
            if (isp.Count == 0) return adapter + " The route past the router didn't answer, which some providers do. AllScope pings Cloudflare, Google and Quad9 instead.";
            return adapter + " Past the router: " + isp.Count + (isp.Count == 1 ? " hop" : " hops") + " at your internet provider (" + string.Join(", ", isp.Select(x => x.Address)) + "). AllScope pings " + (isp.Count == 1 ? "it" : "both") + ", plus Cloudflare, Google and Quad9.";
        }

        async void FindNode()
        {
            if (_finding) return;
            ReadBoxes();
            if (_host.Demo)
            {
                _nodeIp = "192.168.68.2";
                _findNote = "Found it: 192.168.68.2 answers in 1 ms and is made by the same company as your router.";
                Render();
                return;
            }
            if (_adapter == null) { _findNote = "Still looking at the network: try again in a few seconds."; Render(); return; }
            _finding = true;
            if (_findBtn != null) { _findBtn.Enabled = false; _findBtn.Text = "Looking…"; }
            if (_findLbl != null) _findLbl.Text = "Pinging every device on your network (about 20 seconds)…";
            List<DSP.NetDiscovery.LanDevice> list = null;
            string err = null;
            try { list = await DSP.NetDiscovery.ScanLan(_adapter, true, msg => { try { BeginInvoke((Action)(() => { if (_findLbl != null && !_findLbl.IsDisposed) _findLbl.Text = msg; })); } catch { } }); }
            catch (Exception ex) { err = ex.Message; }
            _finding = false;
            if (IsDisposed) return;
            var best = list == null ? null : list.FirstOrDefault(d => d.Likely);
            if (err != null) _findNote = "Couldn't scan: " + err;
            else if (best != null)
            {
                _nodeIp = best.Address.ToString();
                _findNote = "Found it: " + _nodeIp + (best.MedianMs >= 0 ? " answers in " + best.MedianMs + " ms" : "") + (best.SameVendorAsRouter ? " and is made by the same company as your router." : ".") + " If that's not it, More Options… lists every device.";
            }
            else _findNote = "Couldn't tell which device it is. Type its IP from your mesh app, or press More Options… to pick from every device AllScope found.";
            Render();
        }

        void OpenAdvanced()
        {
            ReadBoxes();
            if (_conn >= 0) ApplyConnection();
            if (_host.OpenConnAdvanced == null || !_host.OpenConnAdvanced()) return;
            var cfg = _host.ConnConfig();
            _conn = Math.Max(0, Array.IndexOf(ConnTypes, cfg.Topology.Connection));
            var gw = cfg.Targets.FirstOrDefault(t => t.Role == DS.TargetRole.Gateway);
            var node = cfg.Targets.FirstOrDefault(t => t.Role == DS.TargetRole.MeshNode);
            _routerIp = gw != null ? gw.Address : "";
            _nodeIp = node != null ? node.Address : "";
            _watch = cfg.ResumeMonitoringOnLaunch;
            Render();
        }

        void ApplyConnection()
        {
            _connSkipped = false;
            if (_host.ApplyConn == null) return;
            var old = _host.ConnConfig();
            var type = ConnTypes[_conn];
            var topo = new DS.Topology
            {
                Connection = type,
                Backhaul = _conn == 2 ? (_backhaul == 0 ? DS.BackhaulType.Wireless : _backhaul == 1 ? DS.BackhaulType.WiredEthernet : DS.BackhaulType.Wireless)
                         : old.SetupDone && type == DS.ConnectionType.WiFi ? old.Topology.Backhaul : DS.BackhaulType.None,
                Isp = _isp >= 5 ? DS.IspType.Other : (DS.IspType)_isp,
            };
            IPAddress gw;
            if (!IPAddress.TryParse(_routerIp, out gw)) gw = null;
            string node = _conn == 2 && _nodeIp.Length > 0 ? _nodeIp : null;
            var targets = DSP.NetDiscovery.SuggestTargets(gw, _hops, node);
            if (_hops == null)
            {
                // the route wasn't traced: keep the provider hops already set up
                int at = targets.FindIndex(t => t.Role == DS.TargetRole.Internet);
                targets.InsertRange(at < 0 ? targets.Count : at, old.Targets.Where(t => t.Role == DS.TargetRole.IspHop));
            }
            targets.AddRange(old.Targets.Where(t => t.Role == DS.TargetRole.Service || t.Role == DS.TargetRole.LanDevice));
            foreach (var t in targets)
            {
                var was = old.Targets.FirstOrDefault(o => o.Role == t.Role && string.Equals(o.Address, t.Address, StringComparison.OrdinalIgnoreCase));
                if (was != null) { t.Mac = was.Mac; t.Enabled = was.Enabled || t.Role == DS.TargetRole.Gateway || t.Role == DS.TargetRole.MeshNode; t.Label = was.Label.Length > 0 ? was.Label : t.Label; }
            }
            var ids = new HashSet<string>();
            int n = 0;
            foreach (var t in targets) { if (string.IsNullOrEmpty(t.Id) || !ids.Add(t.Id)) { t.Id = "t" + n; while (!ids.Add(t.Id)) t.Id += "x"; } n++; }
            targets = targets.OrderBy(t => t.Role == DS.TargetRole.LanDevice ? 2.5 : (double)(int)t.Role).ToList();
            var res = new DS.AppSettings
            {
                Topology = topo, Targets = targets,
                IntervalMs = old.IntervalMs, TimeoutMs = old.TimeoutMs, Sensitivity = old.Sensitivity,
                AdapterId = _adapter != null ? _adapter.Id : old.AdapterId,
                DataFolder = old.DataFolder, SetupDone = true, MinimizeToTray = old.MinimizeToTray,
                ResumeMonitoringOnLaunch = _watch, LastSessionFolder = old.LastSessionFolder,
            };
            _host.ApplyConn(res, _watch);
        }

        // ------------------------------------------------------------------ a row of choice cards

        sealed class ChoiceCards : Control
        {
            readonly string[] _titles, _descs;
            readonly int _cols;
            int _sel = -1, _hover = -1;
            public int Hint = -1;   // what AllScope detected (marked, not picked)
            public event Action<int> Picked;
            Rectangle[] _rects;

            public ChoiceCards(int width, int cols, string[] titles, string[] descs)
            {
                _titles = titles; _descs = descs; _cols = cols;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                BackColor = Theme.Panel;
                TabStop = true;
                Cursor = Cursors.Hand;
                int gap = Theme.S(12), cw = (width - gap * (cols - 1)) / cols, rows = (titles.Length + cols - 1) / cols;
                int h = 0;
                for (int i = 0; i < titles.Length; i++) h = Math.Max(h, CardHeight(cw, i));
                _rects = new Rectangle[titles.Length];
                for (int i = 0; i < titles.Length; i++) _rects[i] = new Rectangle((i % cols) * (cw + gap), (i / cols) * (h + gap), cw, h);
                Size = new Size(width, rows * h + (rows - 1) * gap);
            }

            int TextW(int cw) { return cw - Theme.S(18) - Theme.S(44); }

            int CardHeight(int cw, int i)
            {
                var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
                int th = TextRenderer.MeasureText(_titles[i], Theme.UiBold, new Size(TextW(cw), int.MaxValue), flags).Height;
                int dh = TextRenderer.MeasureText(_descs[i], Theme.UiSmall, new Size(TextW(cw), int.MaxValue), flags).Height;
                return Theme.S(14) + th + Theme.S(4) + dh + Theme.S(14);
            }

            public int Selected { get { return _sel; } set { _sel = value; Invalidate(); } }

            void Pick(int i) { if (i < 0) return; _sel = i; Invalidate(); var h = Picked; if (h != null) h(i); }

            int Hit(Point p) { for (int i = 0; i < _rects.Length; i++) if (_rects[i].Contains(p)) return i; return -1; }
            protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseClick(MouseEventArgs e) { Focus(); Pick(Hit(e.Location)); base.OnMouseClick(e); }
            protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                int d = e.KeyCode == Keys.Left ? -1 : e.KeyCode == Keys.Right ? 1 : e.KeyCode == Keys.Up ? -_cols : e.KeyCode == Keys.Down ? _cols : 0;
                if (d != 0) { int n = _sel < 0 ? 0 : _sel + d; if (n >= 0 && n < _titles.Length) Pick(n); e.Handled = true; }
                base.OnKeyDown(e);
            }
            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Theme.Quality(g);
                for (int i = 0; i < _rects.Length; i++)
                {
                    var r = _rects[i];
                    bool sel = i == _sel, hov = i == _hover;
                    var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1.5f, r.Height - 1.5f);
                    Theme.FillRound(g, sel ? Theme.Mix(Theme.PanelAlt, Theme.Accent, 0.13f) : hov ? Theme.PanelHover : Theme.PanelAlt, rf, Theme.F(10));
                    Theme.DrawRound(g, sel ? Theme.Accent : Theme.A(Theme.Text, Focused && _sel < 0 && i == 0 ? 90 : 28), sel ? Theme.F(2f) : 1f, rf, Theme.F(10));
                    // radio
                    float d = Theme.F(18);
                    var rr = new RectangleF(r.Right - Theme.F(18) - d, r.Y + Theme.F(14), d, d);
                    if (sel) { g.FillEllipse(Theme.Brush(Theme.Accent), rr); var inner = RectangleF.Inflate(rr, -Theme.F(5), -Theme.F(5)); g.FillEllipse(Theme.Brush(Theme.Bg), inner); }
                    else g.DrawEllipse(Theme.Pen(Theme.A(Theme.Text, 90), Theme.F(1.4f)), rr);
                    int tx = r.X + Theme.S(18), tw = TextW(r.Width);
                    var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
                    var tsz = TextRenderer.MeasureText(_titles[i], Theme.UiBold, new Size(tw, int.MaxValue), flags);
                    TextRenderer.DrawText(g, _titles[i], Theme.UiBold, new Rectangle(tx, r.Y + Theme.S(14), tw, tsz.Height), Theme.Text, flags);
                    if (i == Hint && !sel)
                    {
                        var tag = "detected";
                        var ts = TextRenderer.MeasureText(tag, Theme.TinyBold, Size.Empty, TextFormatFlags.NoPadding);
                        var tr = new RectangleF(tx + Math.Min(tsz.Width, tw) + Theme.F(8), r.Y + Theme.F(14) + (tsz.Height - ts.Height - Theme.F(4)) / 2f, ts.Width + Theme.F(12), ts.Height + Theme.F(4));
                        Theme.FillRound(g, Theme.A(Theme.Accent, 45), tr, tr.Height / 2);
                        TextRenderer.DrawText(g, tag, Theme.TinyBold, Rectangle.Round(tr), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                    TextRenderer.DrawText(g, _descs[i], Theme.UiSmall, new Rectangle(tx, r.Y + Theme.S(14) + tsz.Height + Theme.S(4), tw, r.Height), Theme.TextDim, flags);
                }
            }
        }
    }
}
