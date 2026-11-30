using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Everything the Home tab shows, gathered by the main window from all three monitors.</summary>
    internal sealed class HomeData
    {
        /// <summary>One line of detail, shown when a card is big enough.</summary>
        public sealed class Row
        {
            public string Label, Value;
            public Color Dot = Color.Empty, ValueColor = Theme.TextDim, LabelColor = Theme.Text;
            public float Bar = -1;          // 0..1 to draw a share bar under the row
            public bool Header;             // a small section heading inside the list
            public static Row Head(string text) { return new Row { Label = text, Header = true }; }
        }

        public sealed class Tile
        {
            public string Title, Big, Sub, Foot;
            public Color BigColor = Theme.Text, FootColor = Theme.TextDim, Accent = Theme.Accent;
            public string State;              // "LIVE", "OFF", "EXAMPLE"...
            public Color StateColor = Theme.Good;
            public float[] Spark;             // recent values, oldest first (NaN = no data, < 0 = lost)
            public bool SparkPercent;         // 0..100 scale instead of auto
            public string SparkCaption;
            public int Tab;
            /// <summary>Details, shown in order as the card gets bigger.</summary>
            public List<Row> Rows = new List<Row>();
        }

        public sealed class AppNow
        {
            public string Key, Name, Grade;
            public double UpRate, DownRate;
            public long Sent, Recv;
            public int Servers;
            public int Trackers;
            public string Ram;                // from the Memory tab, when it's the same program
            public bool RamWarn;
        }

        /// <summary>A plain-language status card for Basic mode.</summary>
        public sealed class Status
        {
            public string Id, Title, Headline, Detail, Action;
            public int Level;   // -1 off / not checked, 0 good, 1 worth a look, 2 problem
            public int Tab;
        }
        public List<Status> Basic = new List<Status>();

        public Tile Network = new Tile(), Connection = new Tile(), Memory = new Tile(), Blocks = new Tile();
        public Tile Heat = new Tile(), Disk = new Tile(), Drivers = new Tile(), Audio = new Tile();
        public List<Suggestion> Top = new List<Suggestion>();
        public int TopTotal;
        public List<AppNow> Apps = new List<AppNow>();

        public Tile TileOf(string id)
        {
            switch (id)
            {
                case "network": return Network; case "connection": return Connection; case "memory": return Memory;
                case "heat": return Heat; case "disk": return Disk; case "drivers": return Drivers; case "audio": return Audio;
                case "blocks": return Blocks;
                default: return null;
            }
        }
    }

    /// <summary>
    /// The Home tab: a card for every monitor. Drag a card to move it, drag its edge or corner to resize it; bigger
    /// cards show more (charts, then details). Click a card to open its tab. The layout is saved.
    /// </summary>
    internal sealed class HomeView : Control
    {
        HomeData _d = new HomeData();
        readonly List<KeyValuePair<RectangleF, Action>> _hits = new List<KeyValuePair<RectangleF, Action>>();
        RectangleF _hoverRect = RectangleF.Empty;
        string _hoverCard;

        public event Action<int> OpenTab;
        /// <summary>Cards switched off with Customize (ids as in <see cref="Sections"/>).</summary>
        public HashSet<string> Hidden = new HashSet<string>();
        public event Action CustomizeClicked;
        /// <summary>Raised after a card is moved, resized, hidden or the layout reset (save it).</summary>
        public event Action LayoutChanged;
        public static readonly string[][] Sections =
        {
            new[] { "network", "Live Network Map" }, new[] { "connection", "Connection" }, new[] { "memory", "Memory" },
            new[] { "heat", "Heat & fans" }, new[] { "disk", "Disk space" }, new[] { "drivers", "Drivers" }, new[] { "audio", "Audio" },
            new[] { "blocks", "Blocks & changes" }, new[] { "suggestions", "Worth a look (suggestions)" }, new[] { "apps", "Apps right now" },
        };
        /// <summary>Basic mode: plain status cards instead of the board (see <see cref="DrawBasic"/>).</summary>
        public bool BasicMode;
        /// <summary>The Basic | Advanced switch at the top was clicked (true = Basic).</summary>
        public event Action<bool> ModeChanged;
        public event Action<string> OpenSuggestion;   // suggestion key
        public event Action<string> OpenApp;          // network app key

        List<HomeCell> _cells = HomeLayout.Default();

        // geometry of the last paint
        float _colW, _rowH, _gap, _top, _scroll, _maxScroll;

        // dragging and resizing
        enum Op { None, Move, ResizeW, ResizeH, ResizeWH }
        Op _pressOp = Op.None, _op = Op.None;
        HomeCell _pressCell, _opCell;
        Point _pressAt;
        PointF _grab;
        List<HomeCell> _start, _preview;
        float _frozenRowH;
        PointF _mouse;
        bool _dragging;
        string _swapWith;   // the card the dragged one would swap with

        // cards glide to their new places
        readonly Dictionary<string, RectangleF> _shown = new Dictionary<string, RectangleF>();
        readonly Timer _anim = new Timer { Interval = 15 };

        public HomeView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            _anim.Tick += (s, e) => Invalidate();
        }

        protected override void Dispose(bool disposing) { if (disposing) _anim.Dispose(); base.Dispose(disposing); }

        /// <summary>The saved layout ("id:x,y,w,h;…").</summary>
        public string CardLayout
        {
            get { return HomeLayout.Save(_cells); }
            set { _cells = HomeLayout.Parse(value); _shown.Clear(); Invalidate(); }
        }

        public void ResetLayout()
        {
            _cells = HomeLayout.Default();
            Changed();
        }

        /// <summary>After cards were shown or hidden: close the gaps.</summary>
        public void VisibilityChanged()
        {
            var vis = Visible_();
            HomeLayout.Compact(vis, null);
            Invalidate();
        }

        public void HideCard(string id)
        {
            Hidden.Add(id);
            VisibilityChanged();
            Changed();
        }

        void Changed() { _shown.Clear(); Invalidate(); var h = LayoutChanged; if (h != null) h(); }

        List<HomeCell> Visible_() { return _cells.Where(c => !Hidden.Contains(c.Id)).ToList(); }

        public void SetData(HomeData d) { _d = d ?? new HomeData(); if (_op == Op.None) Invalidate(); }

        // ---------------- geometry ----------------

        void Measure(List<HomeCell> cells)
        {
            _gap = Theme.F(12);
            _top = Theme.F(36);
            float viewH = Height - _top;
            _colW = (Width - Theme.F(2) - _gap * (HomeLayout.Cols - 1)) / HomeLayout.Cols;
            int rows = Math.Max(1, cells.Count == 0 ? 1 : cells.Max(c => c.Bottom));
            if (_op != Op.None) _rowH = _frozenRowH;
            else
            {
                // rows are sized so the standard layout (12 rows) fills the window: a bigger window means bigger cards
                // (and more in them). Moving cards never changes their size; a taller layout scrolls.
                const int R = 12;
                float fit = (viewH - _gap * (R - 1)) / R;
                _rowH = Math.Max(Theme.F(30), Math.Min(Theme.F(110), fit));
            }
            float contentH = rows * (_rowH + _gap) - _gap;
            _maxScroll = contentH - viewH > 1 ? contentH - viewH : 0;
            _scroll = Math.Max(0, Math.Min(_maxScroll, _scroll));
        }

        RectangleF CellRect(HomeCell c) { return CellRect(c.X, c.Y, c.W, c.H); }

        RectangleF CellRect(int x, int y, int w, int h)
        {
            return new RectangleF((float)Math.Round(x * (_colW + _gap)), (float)Math.Round(_top + y * (_rowH + _gap) - _scroll),
                (float)Math.Round(w * _colW + (w - 1) * _gap), (float)Math.Round(h * _rowH + (h - 1) * _gap));
        }

        HomeCell CardAt(PointF p)
        {
            if (BasicMode || p.Y < _top) return null;
            foreach (var c in Visible_()) { var r = Shown(c); if (r.Contains(p)) return c; }
            return null;
        }

        RectangleF Shown(HomeCell c) { RectangleF r; return _shown.TryGetValue(c.Id, out r) ? r : CellRect(c); }

        Op EdgeAt(HomeCell c, PointF p)
        {
            var r = Shown(c);
            float grip = Theme.F(18), edge = Theme.F(7);
            if (p.X >= r.Right - grip && p.Y >= r.Bottom - grip) return Op.ResizeWH;
            if (p.X >= r.Right - edge) return Op.ResizeW;
            if (p.Y >= r.Bottom - edge) return Op.ResizeH;
            return Op.Move;
        }

        static Cursor CursorFor(Op op)
        {
            switch (op)
            {
                case Op.ResizeWH: return Cursors.SizeNWSE;
                case Op.ResizeW: return Cursors.SizeWE;
                case Op.ResizeH: return Cursors.SizeNS;
                default: return Cursors.Default;
            }
        }

        // ---------------- mouse ----------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left)
            {
                var c = CardAt(e.Location);
                _pressCell = c;
                _pressAt = e.Location;
                _pressOp = c != null ? EdgeAt(c, e.Location) : Op.None;
                if (c != null) { var r = Shown(c); _grab = new PointF(e.X - r.X, e.Y - r.Y); }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouse = e.Location;
            if (_pressCell != null && _op == Op.None && e.Button == MouseButtons.Left
                && (Math.Abs(e.X - _pressAt.X) > Theme.S(6) || Math.Abs(e.Y - _pressAt.Y) > Theme.S(6)))
                BeginOp();
            if (_op != Op.None) { UpdateOp(); return; }

            var hit = _hits.Where(h => h.Key.Contains(e.Location)).Select(h => h.Key).DefaultIfEmpty(RectangleF.Empty).Last();
            var card = CardAt(e.Location);
            string id = card != null ? card.Id : null;
            if (hit != _hoverRect || id != _hoverCard) { _hoverRect = hit; _hoverCard = id; Invalidate(); }
            Op edge = card != null ? EdgeAt(card, e.Location) : Op.None;
            Cursor = edge != Op.None && edge != Op.Move ? CursorFor(edge) : hit.IsEmpty ? Cursors.Default : Cursors.Hand;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_op != Op.None) EndOp(true);
            else if (e.Button == MouseButtons.Left && _pressCell != null && _pressOp != Op.Move && _pressOp != Op.None) { /* a click on an edge does nothing */ }
            else if (e.Button == MouseButtons.Left)
            {
                // a click: the innermost (last added) target wins, so a row inside a card beats the card
                for (int i = _hits.Count - 1; i >= 0; i--)
                    if (_hits[i].Key.Contains(e.Location)) { _hits[i].Value(); break; }
            }
            else if (e.Button == MouseButtons.Right) CardMenu(e.Location);
            _pressCell = null; _pressOp = Op.None;
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && _op != Op.None) EndOp(false);
            base.OnKeyDown(e);
        }

        protected override void OnLostFocus(EventArgs e) { if (_op != Op.None) EndOp(false); base.OnLostFocus(e); }

        protected override void OnMouseLeave(EventArgs e) { _hoverRect = RectangleF.Empty; _hoverCard = null; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_maxScroll > 0) { _scroll = Math.Max(0, Math.Min(_maxScroll, _scroll - e.Delta / 120f * Theme.F(60))); _shown.Clear(); Invalidate(); }
            base.OnMouseWheel(e);
        }

        void BeginOp()
        {
            _op = _pressOp;
            _opCell = _pressCell;
            _frozenRowH = _rowH;
            _start = _cells.Select(c => c.Clone()).ToList();
            _preview = _start.Select(c => c.Clone()).ToList();
            _dragging = true;
            Capture = true;
            Cursor = _op == Op.Move ? Cursors.SizeAll : CursorFor(_op);
            UpdateOp();
        }

        void UpdateOp()
        {
            var orig = _start.First(c => c.Id == _opCell.Id);
            var prev = _start.Select(c => c.Clone()).ToList();
            var me = prev.First(c => c.Id == _opCell.Id);
            float unitX = _colW + _gap, unitY = _rowH + _gap;
            if (_op == Op.Move)
            {
                // over the middle of another card: swap places with it
                var vis0 = prev.Where(c => !Hidden.Contains(c.Id) && c != me).ToList();
                var target = vis0.FirstOrDefault(c => { var cr = CellRect(_start.First(x => x.Id == c.Id)); cr.Inflate(-cr.Width * 0.22f, -cr.Height * 0.22f); return cr.Contains(_mouse); });
                if (target != null)
                {
                    _swapWith = target.Id;
                    HomeLayout.Swap(prev.Where(c => !Hidden.Contains(c.Id)).ToList(), me, target, orig);
                    _preview = prev;
                    Invalidate();
                    return;
                }
                _swapWith = null;
                me.X = (int)Math.Round((_mouse.X - _grab.X) / unitX);
                me.Y = (int)Math.Round((_mouse.Y - _grab.Y - _top + _scroll) / unitY);
            }
            else
            {
                var r = CellRect(orig);
                if (_op == Op.ResizeW || _op == Op.ResizeWH) me.W = (int)Math.Round((_mouse.X - r.X + _gap) / unitX);
                if (_op == Op.ResizeH || _op == Op.ResizeWH) me.H = (int)Math.Round((_mouse.Y - r.Y + _gap) / unitY);
                me.W = Math.Min(me.W, HomeLayout.Cols - me.X);
            }
            // only the visible cards take part; hidden ones keep their spot
            var vis = prev.Where(c => !Hidden.Contains(c.Id)).ToList();
            HomeLayout.Arrange(vis, me, orig.Y);
            _preview = prev;
            // scroll when dragging near the bottom or top
            if (_mouse.Y > Height - Theme.F(30)) _scroll += Theme.F(12);
            else if (_mouse.Y < _top + Theme.F(20) && _scroll > 0) _scroll -= Theme.F(12);
            Invalidate();
        }

        void EndOp(bool keep)
        {
            bool changed = keep && _preview != null && HomeLayout.Save(_preview) != HomeLayout.Save(_cells);
            if (keep && _preview != null) _cells = _preview;
            if (_op == Op.Move && _opCell != null && keep)
            {
                // glide from where it was dropped
                var size = CellRect(_start.First(c => c.Id == _opCell.Id));
                _shown[_opCell.Id] = new RectangleF(_mouse.X - _grab.X, _mouse.Y - _grab.Y, size.Width, size.Height);
            }
            _op = Op.None; _opCell = null; _start = _preview = null; _dragging = false; _swapWith = null;
            Capture = false;
            Cursor = Cursors.Default;
            if (changed) { var h = LayoutChanged; if (h != null) h(); }
            Invalidate();
        }

        void CardMenu(Point p)
        {
            var c = CardAt(p);
            var m = DarkMenus.New();
            if (c != null)
            {
                string name = Sections.First(s => s[0] == c.Id)[1];
                m.Items.Add(DarkMenus.Item("Hide \"" + name.Replace("&", "&&") + "\"", () => HideCard(c.Id)));
                m.Items.Add(new ToolStripSeparator());
            }
            m.Items.Add(DarkMenus.Item("Customize Home…", () => { var h = CustomizeClicked; if (h != null) h(); }));
            m.Items.Add(DarkMenus.Item("Reset the layout", ResetLayout));
            m.Show(this, p);
        }

        // ---------------- drawing ----------------

        void Hit(RectangleF r, Action a) { _hits.Add(new KeyValuePair<RectangleF, Action>(r, a)); }
        bool Hover(RectangleF r) { return !_hoverRect.IsEmpty && _hoverRect == r && _op == Op.None; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Scenes.Backdrop(g, this);
            Theme.Quality(g);
            _hits.Clear();
            var layout = _op != Op.None && _preview != null ? _preview : _cells;
            var vis = layout.Where(c => !Hidden.Contains(c.Id)).ToList();
            Measure(vis);
            float w = Width;

            // title row: what this page is, Basic | Advanced, how to arrange it, Customize
            g.DrawString("Home", Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(Theme.F(2), 0, Theme.F(80), Theme.F(28)), Theme.LeftMid);
            float hx = Theme.F(2) + Theme.W(g, "Home", Theme.UiBold) + Theme.F(14);
            hx = DrawModeSwitch(g, hx) + Theme.F(14);
            if (BasicMode)
            {
                _top = Theme.F(36);
                DrawBasic(g);
                return;
            }
            string cz = "Customize";
            float cw = Theme.W(g, cz, Theme.UiSmallBold) + Theme.F(34);
            var cr = new RectangleF(w - cw - Theme.F(2), Theme.F(1), cw, Theme.F(26));
            string hint = _dragging ? (_op == Op.Move ? (_swapWith != null ? "Drop to swap places with " + Sections.First(x => x[0] == _swapWith)[1] + "  ·  Esc to cancel" : "Drop it where you want it (cards below move down)  ·  Esc to cancel") : "Bigger cards show more  ·  Esc to cancel") : "Drag a card to move it  ·  drag its edge or corner to resize  ·  right-click for more";
            g.DrawString(Theme.FitParts(g, hint, Theme.UiSmall, cr.X - hx - Theme.F(12)), Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(hx, 0, cr.X - hx - Theme.F(8), Theme.F(28)), Theme.LeftMid);
            bool ch = Hover(cr);
            Theme.FillRound(g, Scenes.Fill(ch ? Theme.PanelAlt : Theme.Panel), cr, Theme.F(7));
            Theme.DrawRound(g, ch ? Theme.A(Theme.Accent, 120) : Theme.CardBorder, 1f, cr, Theme.F(7));
            DrawGear(g, cr.X + Theme.F(15), cr.Y + cr.Height / 2, ch ? Theme.Accent : Theme.TextDim);
            g.DrawString(cz, Theme.UiSmallBold, Theme.Brush(ch ? Theme.Accent : Theme.TextDim), new RectangleF(cr.X + Theme.F(24), cr.Y, cr.Width - Theme.F(28), cr.Height), Theme.LeftMid);
            Hit(cr, () => { var h = CustomizeClicked; if (h != null) h(); });

            if (vis.Count == 0)
            {
                g.DrawString("Everything is switched off. Press Customize to choose what Home shows.", Theme.Ui, Theme.Brush(Theme.TextDim), new RectangleF(0, _top, w, Theme.F(60)), Theme.CenterMid);
                return;
            }

            var clip = g.Clip;
            g.SetClip(new RectangleF(0, _top - Theme.F(4), w, Height - _top + Theme.F(4)));
            bool moving = false;
            foreach (var c in vis)
            {
                var target = CellRect(c);
                var r = Animate(c.Id, target, ref moving);
                if (_op == Op.Move && c.Id == _opCell.Id)
                {
                    // where it'll land
                    using (var pen = new Pen(Theme.A(Theme.Accent, 170), Theme.F(1.5f)) { DashStyle = DashStyle.Dash })
                    using (var path = Theme.RoundRect(target, Theme.F(12)))
                    {
                        g.FillPath(Theme.Brush(Theme.A(Theme.Accent, 18)), path);
                        g.DrawPath(pen, path);
                    }
                    continue;
                }
                DrawCard(g, c, r);
            }
            // the card being moved, under the mouse
            if (_op == Op.Move && _opCell != null)
            {
                var me = vis.First(c => c.Id == _opCell.Id);
                var size = CellRect(_start.First(c => c.Id == me.Id));
                var r = new RectangleF(_mouse.X - _grab.X, _mouse.Y - _grab.Y, size.Width, size.Height);
                Theme.FillRound(g, Theme.A(Color.Black, Theme.IsLight ? 30 : 90), new RectangleF(r.X + Theme.F(4), r.Y + Theme.F(8), r.Width, r.Height), Theme.F(14));
                var saved = _hits.Count;
                DrawCard(g, me, r);
                _hits.RemoveRange(saved, _hits.Count - saved);
            }
            g.Clip = clip;
            if (moving && !Theme.ReducedMotion) { if (!_anim.Enabled) _anim.Start(); } else _anim.Stop();

            // scrollbar
            if (_maxScroll > 0)
            {
                float viewH = Height - _top, total = viewH + _maxScroll;
                float th = Math.Max(Theme.F(30), viewH * viewH / total), ty = _top + (viewH - th) * (_scroll / _maxScroll);
                Theme.FillRound(g, Theme.A(Theme.TextFaint, 90), new RectangleF(w - Theme.F(5), ty, Theme.F(4), th), Theme.F(2));
            }
        }

        /// <summary>The Basic | Advanced pill. Returns where it ends.</summary>
        float DrawModeSwitch(Graphics g, float x)
        {
            string[] names = { "Basic", "Advanced" };
            float h = Theme.F(26), pad = Theme.F(12);
            float w0 = Theme.W(g, names[0], Theme.UiSmallBold) + pad * 2, w1 = Theme.W(g, names[1], Theme.UiSmallBold) + pad * 2;
            var outer = new RectangleF(x, Theme.F(1), w0 + w1 + Theme.F(4), h);
            Theme.FillRound(g, Scenes.Fill(Theme.Panel), outer, h / 2);
            Theme.DrawRound(g, Theme.CardBorder, 1f, outer, h / 2);
            float cx = outer.X + Theme.F(2);
            for (int i = 0; i < 2; i++)
            {
                float w = i == 0 ? w0 : w1;
                var r = new RectangleF(cx, outer.Y + Theme.F(2), w, h - Theme.F(4));
                bool on = (i == 0) == BasicMode;
                bool hov = Hover(r);
                if (on) Theme.FillRound(g, Theme.A(Theme.Accent, Theme.IsLight ? 50 : 70), r, r.Height / 2);
                else if (hov) Theme.FillRound(g, Theme.PanelHover, r, r.Height / 2);
                g.DrawString(names[i], Theme.UiSmallBold, Theme.Brush(on ? Theme.Text : hov ? Theme.Text : Theme.TextDim), r, Theme.CenterMid);
                bool basic = i == 0;
                if (!on) Hit(r, () => { var e = ModeChanged; if (e != null) e(basic); });
                else Hit(r, () => { });
                cx += w;
            }
            return outer.Right;
        }

        // ---------------- Basic mode ----------------

        static Color LevelColor(int level) { return level < 0 ? Theme.TextFaint : level == 0 ? Theme.Good : level == 1 ? Theme.Warn : Theme.Bad; }
        static string LevelWord(int level) { return level < 0 ? "OFF" : level == 0 ? "GOOD" : level == 1 ? "CHECK" : "PROBLEM"; }

        /// <summary>
        /// Basic mode: one sentence on how things are, then a plain card per area (good / worth a look / problem) and the
        /// few suggestions that matter. No charts or numbers you'd need to know how to read.
        /// </summary>
        void DrawBasic(Graphics g)
        {
            float w = Width - Theme.F(2), gap = Theme.F(14);
            float y0 = _top - _scroll;
            var cards = _d.Basic;
            int problems = cards.Count(c => c.Level == 2), checks = cards.Count(c => c.Level == 1);
            var urgent = _d.Top.Where(t => t.Sev == Severity.High || t.Sev == Severity.Medium).Take(5).ToList();

            // the banner
            var banner = new RectangleF(0, y0, w, Theme.F(96));
            Theme.Card(g, banner, false, Theme.F(14));
            int level = problems > 0 ? 2 : checks > 0 || urgent.Any(t => t.Sev == Severity.High) ? 1 : 0;
            if (cards.Count == 0) level = -1;
            Color lc = LevelColor(level);
            float ic = Theme.F(52);
            var icr = new RectangleF(banner.X + Theme.F(22), banner.Y + (banner.Height - ic) / 2, ic, ic);
            g.FillEllipse(Theme.Brush(Theme.A(lc, 40)), icr);
            g.DrawEllipse(Theme.Pen(lc, Theme.F(2)), icr);
            var pen = Theme.Pen(lc, Theme.F(3));
            if (level <= 0)
                g.DrawLines(pen, new[] { new PointF(icr.X + ic * 0.28f, icr.Y + ic * 0.52f), new PointF(icr.X + ic * 0.44f, icr.Y + ic * 0.67f), new PointF(icr.X + ic * 0.73f, icr.Y + ic * 0.36f) });
            else
            {
                g.DrawLine(pen, icr.X + ic / 2, icr.Y + ic * 0.25f, icr.X + ic / 2, icr.Y + ic * 0.58f);
                g.FillEllipse(Theme.Brush(lc), icr.X + ic / 2 - Theme.F(2.5f), icr.Y + ic * 0.68f, Theme.F(5), Theme.F(5));
            }
            float tx = icr.Right + Theme.F(20);
            string head = cards.Count == 0 ? "Getting started…" : problems > 0 ? (problems == 1 ? "One thing needs attention" : problems + " things need attention")
                : checks > 0 ? (checks == 1 ? "One thing worth a look" : checks + " things worth a look") : "Everything looks good";
            var issues = cards.Where(c => c.Level >= 1).OrderByDescending(c => c.Level).Select(c => c.Title + ": " + c.Headline.ToLowerInvariant()).ToList();
            string sub = issues.Count > 0 ? Theme.Cap(string.Join("  ·  ", issues)) : cards.Count == 0 ? "AllScope is taking its first look at this PC." : "Internet, privacy, memory, temperatures and storage all look fine right now.";
            g.DrawString(head, Theme.Hero, Theme.Brush(Theme.Text), new RectangleF(tx, banner.Y + Theme.F(16), banner.Right - tx - Theme.F(20), Theme.F(40)), Theme.Left);
            Theme.DrawWrapped(g, sub, Theme.Ui, Theme.TextDim, new RectangleF(tx, banner.Y + Theme.F(56), banner.Right - tx - Theme.F(20), Theme.F(36)));

            // the cards
            int cols = w >= Theme.F(1050) ? 3 : 2;
            int rows = (cards.Count + cols - 1) / cols;
            float cw = (w - gap * (cols - 1)) / cols;
            float todoMin = urgent.Count > 0 ? Theme.F(90) + urgent.Count * Theme.F(40) : Theme.F(0);
            float avail = Height - _top - banner.Height - gap - (urgent.Count > 0 ? todoMin + gap : 0);
            float ch = rows > 0 ? Math.Max(Theme.F(172), Math.Min(Theme.F(240), (avail - gap * (rows - 1)) / rows)) : 0;
            float y = banner.Bottom + gap;
            for (int i = 0; i < cards.Count; i++)
            {
                var r = new RectangleF((i % cols) * (cw + gap), y + (i / cols) * (ch + gap), cw, ch);
                DrawStatusCard(g, cards[i], r);
            }
            y += rows * (ch + gap);

            // what to do
            if (urgent.Count > 0)
            {
                float th = Theme.F(58) + urgent.Count * Theme.F(40);
                var tr = new RectangleF(0, y, w, th);
                Theme.Card(g, tr, false);
                g.DrawString("WORTH DOING", Theme.Label, Theme.Brush(Theme.TextDim), new RectangleF(tr.X + Theme.F(18), tr.Y + Theme.F(14), tr.Width, Theme.F(16)), Theme.Left);
                var all = new RectangleF(tr.Right - Theme.F(150), tr.Y + Theme.F(10), Theme.F(134), Theme.F(22));
                bool ah = Hover(all);
                g.DrawString("All suggestions", Theme.UiSmallBold, Theme.Brush(ah ? Theme.Accent : Theme.TextFaint), new RectangleF(all.X, all.Y, all.Width - Theme.F(12), all.Height), Theme.RightMid);
                Theme.Chevron(g, ah ? Theme.Accent : Theme.TextFaint, all.Right - Theme.F(3), all.Y + all.Height / 2, Theme.F(7));
                Hit(all, () => { var h = OpenTab; if (h != null) h(TabStrip.Suggestions); });
                float ry = tr.Y + Theme.F(40);
                foreach (var sgg in urgent)
                {
                    var rr = new RectangleF(tr.X + Theme.F(8), ry, tr.Width - Theme.F(16), Theme.F(38));
                    string key = sgg.Key;
                    Hit(rr, () => { var h = OpenSuggestion; if (h != null) h(key); });
                    if (Hover(rr)) Theme.FillRound(g, Theme.PanelHover, rr, Theme.F(8));
                    var col = Suggestion.ColorOf(sgg.Sev);
                    g.FillEllipse(Theme.Brush(col), rr.X + Theme.F(12), rr.Y + rr.Height / 2 - Theme.F(4), Theme.F(8), Theme.F(8));
                    float bw = Theme.W(g, "Show me", Theme.UiSmallBold) + Theme.F(26);
                    g.DrawString(sgg.Title, Theme.Ui, Theme.Brush(Theme.Text), new RectangleF(rr.X + Theme.F(30), rr.Y, rr.Width - bw - Theme.F(40), rr.Height), Theme.LeftMid);
                    var br = new RectangleF(rr.Right - bw - Theme.F(6), rr.Y + Theme.F(7), bw, rr.Height - Theme.F(14));
                    Theme.DrawRound(g, Theme.A(Theme.Accent, 140), 1f, br, br.Height / 2);
                    g.DrawString("Show me", Theme.UiSmallBold, Theme.Brush(Theme.Accent), br, Theme.CenterMid);
                    ry += Theme.F(40);
                }
                y += th + gap;
            }
            float contentH = y - y0 - gap;
            float viewH = Height - _top;
            _maxScroll = contentH - viewH > 1 ? contentH - viewH : 0;
            if (_maxScroll > 0)
            {
                float total = viewH + _maxScroll;
                float th2 = Math.Max(Theme.F(30), viewH * viewH / total), ty = _top + (viewH - th2) * (_scroll / _maxScroll);
                Theme.FillRound(g, Theme.A(Theme.TextFaint, 90), new RectangleF(Width - Theme.F(5), ty, Theme.F(4), th2), Theme.F(2));
            }
        }

        void DrawStatusCard(Graphics g, HomeData.Status c, RectangleF r)
        {
            int tab = c.Tab;
            Hit(r, () => { var h = OpenTab; if (h != null) h(tab); });
            bool hover = Hover(r);
            Theme.Card(g, r, hover);
            Color lc = LevelColor(c.Level);
            float pad = Theme.F(18), x = r.X + pad, right = r.Right - pad;
            // icon + title + status chip
            float ic = Theme.F(34);
            var icr = new RectangleF(x, r.Y + Theme.F(16), ic, ic);
            Theme.FillRound(g, Theme.A(lc, 34), icr, Theme.F(10));
            DrawAreaIcon(g, c.Id, icr, lc);
            string word = LevelWord(c.Level);
            float sw = Theme.W(g, word, Theme.Label) + Theme.F(16);
            var sr = new RectangleF(right - sw, icr.Y + (ic - Theme.F(20)) / 2, sw, Theme.F(20));
            Theme.FillRound(g, Theme.A(lc, 36), sr, Theme.F(10));
            g.DrawString(word, Theme.Label, Theme.Brush(lc), sr, Theme.CenterMid);
            g.DrawString(c.Title, Theme.UiBold, Theme.Brush(Theme.TextDim), new RectangleF(icr.Right + Theme.F(12), icr.Y, sr.X - icr.Right - Theme.F(18), ic), Theme.LeftMid);
            // the headline and a sentence
            float y = icr.Bottom + Theme.F(12);
            float hh = Theme.Title.GetHeight(g) + Theme.F(2);
            g.DrawString(Theme.FitParts(g, c.Headline ?? "", Theme.Title, right - x), Theme.Title, Theme.Brush(Theme.Text), new RectangleF(x - Theme.F(1), y, right - x + Theme.F(2), hh), Theme.Left);
            y += hh + Theme.F(4);
            float actionH = Theme.F(22);
            Theme.DrawWrapped(g, c.Detail, Theme.Ui, Theme.TextDim, new RectangleF(x, y, right - x, Math.Max(0, r.Bottom - Theme.F(14) - actionH - y)));
            if (!string.IsNullOrEmpty(c.Action))
            {
                var ar = new RectangleF(x, r.Bottom - Theme.F(12) - actionH, right - x, actionH);
                float aw = Theme.W(g, c.Action, Theme.UiSmallBold);
                g.DrawString(c.Action, Theme.UiSmallBold, Theme.Brush(hover ? Theme.Accent : Theme.A(Theme.Accent, 210)), ar, Theme.LeftMid);
                Theme.Chevron(g, Theme.Accent, ar.X + aw + Theme.F(9), ar.Y + ar.Height / 2, Theme.F(7));
            }
        }

        static void DrawAreaIcon(Graphics g, string id, RectangleF r, Color c)
        {
            var pen = Theme.Pen(c, Theme.F(1.8f));
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, s = r.Width * 0.28f;
            switch (id)
            {
                case "internet":
                    for (int i = 1; i <= 3; i++) { float rr = s * 0.42f * i; g.DrawArc(pen, cx - rr, cy + s * 0.55f - rr, rr * 2, rr * 2, 225, 90); }
                    g.FillEllipse(Theme.Brush(c), cx - Theme.F(2), cy + s * 0.55f - Theme.F(2), Theme.F(4), Theme.F(4));
                    break;
                case "privacy":
                    using (var p = new GraphicsPath())
                    {
                        p.AddBezier(cx - s * 1.2f, cy, cx - s * 0.5f, cy - s * 0.9f, cx + s * 0.5f, cy - s * 0.9f, cx + s * 1.2f, cy);
                        p.AddBezier(cx + s * 1.2f, cy, cx + s * 0.5f, cy + s * 0.9f, cx - s * 0.5f, cy + s * 0.9f, cx - s * 1.2f, cy);
                        g.DrawPath(pen, p);
                    }
                    g.FillEllipse(Theme.Brush(c), cx - s * 0.35f, cy - s * 0.35f, s * 0.7f, s * 0.7f);
                    break;
                case "memory":
                    g.DrawRectangle(pen, cx - s, cy - s * 0.65f, s * 2, s * 1.3f);
                    for (int i = 0; i < 4; i++) { float px = cx - s * 0.75f + i * s * 0.5f; g.DrawLine(pen, px, cy + s * 0.65f, px, cy + s * 1.0f); g.DrawLine(pen, px, cy - s * 0.65f, px, cy - s * 1.0f); }
                    break;
                case "temperature":
                    g.DrawLine(Theme.Pen(c, Theme.F(3f)), cx, cy - s * 1.05f, cx, cy + s * 0.3f);
                    g.FillEllipse(Theme.Brush(c), cx - s * 0.45f, cy + s * 0.2f, s * 0.9f, s * 0.9f);
                    break;
                case "storage":
                    g.DrawRectangle(pen, cx - s * 1.1f, cy - s * 0.55f, s * 2.2f, s * 1.1f);
                    g.FillEllipse(Theme.Brush(c), cx + s * 0.55f, cy - Theme.F(2), Theme.F(4), Theme.F(4));
                    g.DrawLine(pen, cx - s * 0.8f, cy, cx + s * 0.2f, cy);
                    break;
                case "blocks":
                    g.DrawEllipse(pen, cx - s, cy - s, s * 2, s * 2);
                    g.DrawLine(pen, cx - s * 0.7f, cy + s * 0.7f, cx + s * 0.7f, cy - s * 0.7f);
                    break;
            }
        }

        RectangleF Animate(string id, RectangleF target, ref bool moving)
        {
            RectangleF cur;
            if (Theme.ReducedMotion || !_shown.TryGetValue(id, out cur)) { _shown[id] = target; return target; }
            float k = 0.3f;
            var next = new RectangleF(cur.X + (target.X - cur.X) * k, cur.Y + (target.Y - cur.Y) * k, cur.Width + (target.Width - cur.Width) * k, cur.Height + (target.Height - cur.Height) * k);
            if (Math.Abs(next.X - target.X) < 0.6f && Math.Abs(next.Y - target.Y) < 0.6f && Math.Abs(next.Width - target.Width) < 0.6f && Math.Abs(next.Height - target.Height) < 0.6f) next = target;
            else moving = true;
            _shown[id] = next;
            return next;
        }

        bool _paintErrorLogged;

        void DrawCard(Graphics g, HomeCell c, RectangleF r)
        {
            if (r.Width < Theme.F(20) || r.Height < Theme.F(20)) return;
            var state = g.Save();
            try { DrawCardInner(g, c, r); }
            catch (Exception ex)
            {
                // one card failing to draw must never take the page down
                if (!_paintErrorLogged) { _paintErrorLogged = true; Log.Write("Home card " + c.Id + ": " + ex); }
            }
            finally { g.Restore(state); }
        }

        void DrawCardInner(Graphics g, HomeCell c, RectangleF r)
        {
            bool resizing = _op != Op.None && _op != Op.Move && _opCell != null && _opCell.Id == c.Id;
            switch (c.Id)
            {
                case "suggestions": DrawSuggestions(g, r); break;
                case "apps": DrawApps(g, r); break;
                default: DrawTile(g, _d.TileOf(c.Id) ?? new HomeData.Tile { Title = c.Id.ToUpperInvariant() }, r); break;
            }
            if (resizing) Theme.DrawRound(g, Theme.Accent, Theme.F(1.5f), r, Theme.F(12));
            // the resize grip, on the card under the mouse
            if ((_hoverCard == c.Id && _op == Op.None) || resizing)
            {
                var pen = Theme.Pen(Theme.A(resizing ? Theme.Accent : Theme.TextFaint, 200), Theme.F(1.3f));
                float bx = r.Right - Theme.F(6), by = r.Bottom - Theme.F(6);
                for (int i = 1; i <= 3; i++) g.DrawLine(pen, bx - Theme.F(3.5f) * i, by, bx, by - Theme.F(3.5f) * i);
            }
        }

        static void DrawGear(Graphics g, float cx, float cy, Color c)
        {
            float r = Theme.F(4.2f);
            var pen = Theme.Pen(c, Theme.F(1.4f));
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                g.DrawLine(pen, cx + (float)Math.Cos(a) * r, cy + (float)Math.Sin(a) * r, cx + (float)Math.Cos(a) * (r + Theme.F(2.2f)), cy + (float)Math.Sin(a) * (r + Theme.F(2.2f)));
            }
        }

        /// <summary>Card title row: label, optional state pill, chevron. Returns the y below it.</summary>
        float CardHeader(Graphics g, string title, string state, Color stateColor, RectangleF r, float pad, bool hover, string link = null, Action linkClick = null)
        {
            float x = r.X + pad, right = r.Right - pad, y = r.Y + Theme.F(14);
            float rightEdge = right;
            if (link == null)
            {
                Theme.Chevron(g, hover ? Theme.Accent : Theme.TextFaint, right - Theme.F(3), y + Theme.F(6), Theme.F(8));
                rightEdge -= Theme.F(14);
            }
            else
            {
                float lw = Theme.W(g, link, Theme.UiSmallBold) + Theme.F(14);
                var lr = new RectangleF(right - lw, y - Theme.F(3), lw, Theme.F(18));
                bool lh = Hover(lr);
                g.DrawString(link, Theme.UiSmallBold, Theme.Brush(lh ? Theme.Accent : Theme.TextFaint), new RectangleF(lr.X, lr.Y, lr.Width - Theme.F(12), lr.Height), Theme.RightMid);
                Theme.Chevron(g, lh ? Theme.Accent : Theme.TextFaint, lr.Right - Theme.F(3), lr.Y + lr.Height / 2, Theme.F(7));
                if (linkClick != null) Hit(lr, linkClick);
                rightEdge = lr.X - Theme.F(8);
            }
            if (!string.IsNullOrEmpty(state))
            {
                float sw = Theme.W(g, state, Theme.Label) + Theme.F(14);
                var sr = new RectangleF(rightEdge - sw, y - Theme.F(2), sw, Theme.F(17));
                Theme.FillRound(g, Theme.A(stateColor, 34), sr, Theme.F(8));
                if (state == "LIVE") g.FillEllipse(Theme.Brush(stateColor), sr.X + Theme.F(6), sr.Y + sr.Height / 2 - Theme.F(2.5f), Theme.F(5), Theme.F(5));
                g.DrawString(state, Theme.Label, Theme.Brush(stateColor), new RectangleF(sr.X + (state == "LIVE" ? Theme.F(5) : 0), sr.Y, sr.Width, sr.Height), Theme.CenterMid);
                rightEdge = sr.X - Theme.F(8);
            }
            g.DrawString(Theme.FitParts(g, title ?? "", Theme.Label, rightEdge - x), Theme.Label, Theme.Brush(Theme.TextDim), new RectangleF(x, y - Theme.F(1), rightEdge - x, Theme.F(16)), Theme.Left);
            return y + Theme.F(22);
        }

        void DrawTile(Graphics g, HomeData.Tile t, RectangleF r)
        {
            int tab = t.Tab;
            Hit(r, () => { var h = OpenTab; if (h != null) h(tab); });
            bool hover = Hover(r);
            Theme.Card(g, r, hover);
            float pad = r.Width < Theme.F(230) ? Theme.F(13) : Theme.F(16);
            float x = r.X + pad, right = r.Right - pad;
            float y = CardHeader(g, t.Title, t.State, t.StateColor, r, pad, hover);

            // the big number: bigger on big cards
            bool large = r.Height >= Theme.F(250) && r.Width >= Theme.F(300);
            Font hero = large ? Theme.Hero : Theme.Title;
            string big = t.Big ?? "–";
            if (Theme.W(g, big, hero) > right - x) hero = Theme.Title;
            float bigH = hero.GetHeight(g) + Theme.F(2);
            g.DrawString(big, hero, Theme.Brush(t.BigColor), new RectangleF(x - Theme.F(1), y, right - x + Theme.F(2), bigH), Theme.Left);
            float bigW = Theme.W(g, big, hero);
            y += bigH + Theme.F(2);

            float bottom = r.Bottom - Theme.F(12);
            bool roomForFoot = !string.IsNullOrEmpty(t.Foot) && bottom - y >= Theme.F(44);
            float footH = roomForFoot ? Theme.UiSmall.GetHeight(g) + Theme.F(2) : 0;
            float footY = bottom - footH;

            // the line under the number: wraps onto a second line rather than being cut, when there's room
            if (!string.IsNullOrEmpty(t.Sub) && y + Theme.F(14) < (roomForFoot ? footY : bottom))
            {
                float lines = r.Height >= Theme.F(170) && Theme.W(g, t.Sub, Theme.UiSmall) > right - x ? 2 : 1;
                float lh = Theme.UiSmall.GetHeight(g);
                float used = Theme.DrawWrapped(g, t.Sub, Theme.UiSmall, Theme.TextDim, new RectangleF(x, y, right - x, Math.Min(lines * lh + 1, (roomForFoot ? footY : bottom) - y)));
                y += used + Theme.F(10);
            }
            if (roomForFoot)
            {
                g.DrawString(Theme.FitParts(g, t.Foot, Theme.UiSmallBold, right - x), Theme.UiSmallBold, Theme.Brush(t.FootColor), new RectangleF(x, footY, right - x, footH), Theme.LeftMid);
                bottom = footY - Theme.F(10);
            }

            var area = new RectangleF(x, y, right - x, bottom - y);
            bool spark = t.Spark != null;
            bool rows = t.Rows != null && t.Rows.Count > 0;
            if (area.Height < Theme.F(30))
            {
                // a short card: a small sparkline next to the number
                if (spark && t.Spark.Length > 2)
                {
                    float sx = x + bigW + Theme.F(16);
                    var sp = new RectangleF(sx, r.Y + Theme.F(42), Math.Max(0, right - sx), Theme.F(22));
                    if (sp.Width > Theme.F(40)) DrawSpark(g, t, sp, false);
                }
                return;
            }
            if (spark && rows && area.Width >= Theme.F(520) && area.Height >= Theme.F(90))
            {
                float cw = (float)Math.Round(area.Width * 0.56f);
                DrawSpark(g, t, new RectangleF(area.X, area.Y, cw, area.Height), true);
                DrawRows(g, t.Rows, new RectangleF(area.X + cw + Theme.F(18), area.Y, area.Width - cw - Theme.F(18), area.Height));
            }
            else if (spark && rows)
            {
                float chartH = area.Height < Theme.F(130) ? area.Height : Math.Max(Theme.F(80), Math.Min(Theme.F(190), area.Height * 0.48f));
                DrawSpark(g, t, new RectangleF(area.X, area.Y, area.Width, chartH), true);
                float ry = area.Y + chartH + Theme.F(12);
                if (area.Bottom - ry >= Theme.F(40)) DrawRows(g, t.Rows, new RectangleF(area.X, ry, area.Width, area.Bottom - ry));
            }
            else if (spark) DrawSpark(g, t, area, true);
            else if (rows) DrawRows(g, t.Rows, area);
        }

        /// <summary>Detail rows, as many as fit, with "+N more" when some don't.</summary>
        void DrawRows(Graphics g, List<HomeData.Row> rows, RectangleF r)
        {
            float rh = Math.Max(Theme.F(23), Theme.UiSmall.GetHeight(g) + Theme.F(9));
            float hh = Theme.F(22);
            float y = r.Y;
            int shownData = 0, totalData = rows.Count(x => !x.Header);
            if (r.Height < hh + rh * 2) rows = rows.Where(x => !x.Header).ToList();   // tight: skip the headings
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                float need = row.Header ? hh + rh : rh;   // a heading only goes in if its first row fits too
                bool last = y + need + rh > r.Bottom + Theme.F(1);
                if (y + need > r.Bottom + Theme.F(1)) break;
                if (row.Header)
                {
                    if (i > 0) y += Theme.F(4);
                    g.DrawString(row.Label, Theme.Label, Theme.Brush(Theme.TextFaint), new RectangleF(r.X, y, r.Width, hh), Theme.LeftMid);
                    y += hh;
                    continue;
                }
                int left = totalData - shownData - 1;
                if (last && left > 0)
                {
                    g.DrawString("+" + (left + 1) + " more", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(r.X, y, r.Width, rh), Theme.LeftMid);
                    break;
                }
                float lx = r.X;
                if (row.Bar > 0)
                {
                    // a share bar: a faint fill behind the row
                    var col = row.Dot != Color.Empty ? row.Dot : Theme.Accent;
                    Theme.FillRound(g, Theme.A(col, Theme.IsLight ? 34 : 26), new RectangleF(r.X - Theme.F(4), y + Theme.F(1), Math.Max(Theme.F(6), (r.Width + Theme.F(8)) * Math.Min(1, row.Bar)), rh - Theme.F(2)), Theme.F(4));
                }
                if (row.Dot != Color.Empty)
                {
                    g.FillEllipse(Theme.Brush(row.Dot), lx + Theme.F(1), y + rh / 2 - Theme.F(3.5f), Theme.F(7), Theme.F(7));
                    lx += Theme.F(15);
                }
                string val = row.Value ?? "";
                float vw = string.IsNullOrEmpty(val) ? 0 : Math.Min(r.Width * 0.55f, Theme.W(g, val, Theme.UiSmallBold) + Theme.F(4));
                g.DrawString(Theme.FitParts(g, val, Theme.UiSmallBold, r.Width * 0.55f), Theme.UiSmallBold, Theme.Brush(row.ValueColor), new RectangleF(r.Right - vw - Theme.F(2), y, vw + Theme.F(2), rh), Theme.RightMid);
                g.DrawString(row.Label ?? "", Theme.UiSmall, Theme.Brush(row.LabelColor), new RectangleF(lx, y, r.Right - vw - lx - Theme.F(10), rh), Theme.LeftMid);
                y += rh;
                shownData++;
            }
        }

        void DrawSpark(Graphics g, HomeData.Tile t, RectangleF r, bool full)
        {
            if (r.Width < Theme.F(8) || r.Height < Theme.F(8)) return;
            Theme.FillRound(g, Scenes.On ? Color.FromArgb(Math.Min(255, Scenes.Opacity * 255 / 100 * 3 / 4), Theme.Deep) : Theme.Deep, r, Theme.F(6));
            var v = t.Spark;
            if (full)
            {
                // faint guide lines at quarters
                for (int i = 1; i < 4; i++) g.DrawLine(Theme.Pen(Theme.A(Theme.TextFaint, 22), 1f), r.X + Theme.F(4), r.Y + r.Height * i / 4f, r.Right - Theme.F(4), r.Y + r.Height * i / 4f);
                if (!string.IsNullOrEmpty(t.SparkCaption) && r.Height >= Theme.F(40))
                    g.DrawString(t.SparkCaption, Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(r.X + Theme.F(6), r.Y + Theme.F(4), r.Width - Theme.F(12), Theme.F(14)), Theme.Right);
            }
            if (v == null || v.Length < 2 || v.All(f => float.IsNaN(f)))
            {
                if (full) g.DrawString("no data yet", Theme.UiSmall, Theme.Brush(Theme.TextFaint), r, Theme.CenterMid);
                return;
            }
            var inner = new RectangleF(r.X + Theme.F(1), r.Y + Theme.F(full ? 8 : 2), r.Width - Theme.F(2), r.Height - Theme.F(full ? 9 : 3));
            float max = t.SparkPercent ? 100 : Math.Max(1e-3f, v.Where(f => !float.IsNaN(f) && f > 0).DefaultIfEmpty(1).Max() * 1.15f);
            float dx = inner.Width / (v.Length - 1);
            var pts = new List<PointF>();
            PointF lastPt = PointF.Empty;
            var clip = g.Clip;
            g.SetClip(r, CombineMode.Intersect);
            Action flush = () =>
            {
                if (pts.Count >= 2)
                {
                    using (var path = new GraphicsPath())
                    {
                        path.AddLines(pts.ToArray());
                        path.AddLine(pts[pts.Count - 1], new PointF(pts[pts.Count - 1].X, r.Bottom));
                        path.AddLine(new PointF(pts[pts.Count - 1].X, r.Bottom), new PointF(pts[0].X, r.Bottom));
                        path.CloseFigure();
                        using (var br = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Theme.A(t.Accent, 64), Theme.A(t.Accent, 4), LinearGradientMode.Vertical)) g.FillPath(br, path);
                    }
                    g.DrawLines(Theme.Pen(t.Accent, Theme.F(1.6f)), pts.ToArray());
                    lastPt = pts[pts.Count - 1];
                }
                pts.Clear();
            };
            for (int i = 0; i < v.Length; i++)
            {
                float x = inner.X + i * dx;
                if (float.IsNaN(v[i])) { flush(); continue; }
                if (v[i] < 0)
                {
                    flush();
                    g.FillRectangle(Theme.Brush(Theme.A(Theme.Bad, 200)), x - Math.Max(1, dx / 2), r.Y, Math.Max(2, dx), r.Height);
                    continue;
                }
                pts.Add(new PointF(x, inner.Bottom - Math.Min(1, v[i] / max) * (inner.Height - Theme.F(2))));
            }
            flush();
            g.Clip = clip;
            if (full && !lastPt.IsEmpty)
            {
                float d = Theme.F(3.5f);
                g.FillEllipse(Theme.Brush(Theme.A(t.Accent, 60)), lastPt.X - d * 2, lastPt.Y - d * 2, d * 4, d * 4);
                g.FillEllipse(Theme.Brush(t.Accent), lastPt.X - d, lastPt.Y - d, d * 2, d * 2);
            }
        }

        void DrawSuggestions(Graphics g, RectangleF r)
        {
            bool hover = false;
            Theme.Card(g, r, hover);
            float pad = Theme.F(16);
            float x = r.X + pad, right = r.Right - pad;
            string allText = _d.TopTotal > _d.Top.Count ? "All " + _d.TopTotal : "Suggestions";
            float y = CardHeader(g, "WORTH A LOOK", _d.TopTotal > 0 ? _d.TopTotal.ToString() : null, Theme.Warn, r, pad, false, allText, () => { var h = OpenTab; if (h != null) h(TabStrip.Suggestions); });
            if (_d.Top.Count == 0)
            {
                g.DrawString("Nothing needs your attention right now.", Theme.Ui, Theme.Brush(Theme.Good), new RectangleF(x, y + Theme.F(4), right - x, Theme.F(22)), Theme.Left);
                return;
            }
            // more room: each row gets its reason line and the number on the right
            float avail = r.Bottom - Theme.F(8) - y;
            bool narrow = r.Width < Theme.F(300);
            bool roomy = !narrow && avail >= Math.Min(_d.Top.Count, 6) * Theme.F(66);
            float rowH = roomy ? Theme.F(66) : narrow ? Theme.F(30) : Theme.F(48);
            int shown = 0;
            foreach (var s in _d.Top)
            {
                bool lastSlot = y + rowH * 2 > r.Bottom - Theme.F(8);
                if (y + rowH > r.Bottom - Theme.F(8)) break;
                if (lastSlot && _d.Top.Count - shown > 1)
                {
                    g.DrawString("+" + (_d.TopTotal - shown) + " more on Suggestions", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, y, right - x, Theme.F(22)), Theme.LeftMid);
                    break;
                }
                var rr = new RectangleF(r.X + Theme.F(6), y, r.Width - Theme.F(12), rowH - Theme.F(2));
                string key = s.Key;
                Hit(rr, () => { var h = OpenSuggestion; if (h != null) h(key); });
                if (Hover(rr)) Theme.FillRound(g, Theme.PanelHover, rr, Theme.F(7));
                var col = Suggestion.ColorOf(s.Sev);
                Theme.FillRound(g, col, new RectangleF(rr.X + Theme.F(4), rr.Y + Theme.F(7), Theme.F(3), rr.Height - Theme.F(14)), Theme.F(1.5f));
                float tx = x + Theme.F(4);
                if (narrow)
                {
                    g.DrawString(s.Title, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(tx, y, right - tx, rowH), Theme.LeftMid);
                    y += rowH; shown++;
                    continue;
                }
                string tag = Suggestion.TagOf(s.Sev);
                float tw = Theme.W(g, tag, Theme.Label) + Theme.F(12);
                var tr = new RectangleF(tx, y + Theme.F(6), tw, Theme.F(16));
                Theme.FillRound(g, Theme.A(col, 40), tr, Theme.F(8));
                g.DrawString(tag, Theme.Label, Theme.Brush(col), tr, Theme.CenterMid);
                string area = s.Area ?? "NETWORK";
                float aw = Theme.W(g, area, Theme.Label) + Theme.F(12);
                var ar = new RectangleF(tr.Right + Theme.F(6), tr.Y, aw, tr.Height);
                Theme.DrawRound(g, Theme.A(Theme.TextDim, 90), 1f, ar, Theme.F(8));
                g.DrawString(area, Theme.Label, Theme.Brush(Theme.TextDim), ar, Theme.CenterMid);
                float statW = 0;
                if (roomy && !string.IsNullOrEmpty(s.Stat))
                {
                    statW = Math.Min(Theme.F(150), Theme.W(g, s.Stat, Theme.UiSmall) + Theme.F(8));
                    g.DrawString(s.Stat, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(right - statW, tr.Y, statW, tr.Height), Theme.RightMid);
                }
                string who = s.App != null ? s.App.App.Name : s.Subject ?? "";
                g.DrawString(who, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(ar.Right + Theme.F(8), tr.Y, right - statW - ar.Right - Theme.F(12), tr.Height), Theme.LeftMid);
                g.DrawString(s.Title, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(tx, y + Theme.F(25), right - tx, Theme.F(18)), Theme.Left);
                if (roomy && !string.IsNullOrEmpty(s.Reason))
                    g.DrawString(s.Reason, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(tx, y + Theme.F(44), right - tx, Theme.F(17)), Theme.Left);
                y += rowH; shown++;
            }
        }

        void DrawApps(Graphics g, RectangleF r)
        {
            Theme.Card(g, r, false);
            float pad = Theme.F(16);
            float x = r.X + pad, right = r.Right - pad;
            float y = CardHeader(g, "APPS RIGHT NOW", null, Theme.Good, r, pad, false, "Live Network Map", () => { var h = OpenTab; if (h != null) h(TabStrip.LiveMap); });
            // columns by width: name + upload; then sent and RAM; then download, received and servers
            float tableW = right - x;
            var cols = new List<Tuple<string, float, Func<HomeData.AppNow, string>, Func<HomeData.AppNow, Color>>>();
            Func<HomeData.AppNow, Color> dim = a => Theme.TextDim;
            cols.Add(Tuple.Create("UPLOAD", Theme.F(76), (Func<HomeData.AppNow, string>)(a => a.UpRate > 0 ? Theme.Rate(a.UpRate) : "–"), (Func<HomeData.AppNow, Color>)(a => a.UpRate > 0 ? Theme.Text : Theme.TextFaint)));
            if (tableW >= Theme.F(360)) cols.Add(Tuple.Create("SENT", Theme.F(64), (Func<HomeData.AppNow, string>)(a => Theme.Bytes(a.Sent)), dim));
            if (tableW >= Theme.F(430)) cols.Add(Tuple.Create("RAM", Theme.F(64), (Func<HomeData.AppNow, string>)(a => a.Ram ?? "–"), (Func<HomeData.AppNow, Color>)(a => a.RamWarn ? Theme.Warn : a.Ram != null ? Theme.TextDim : Theme.TextFaint)));
            if (tableW >= Theme.F(600)) cols.Insert(1, Tuple.Create("DOWNLOAD", Theme.F(80), (Func<HomeData.AppNow, string>)(a => a.DownRate > 0 ? Theme.Rate(a.DownRate) : "–"), (Func<HomeData.AppNow, Color>)(a => a.DownRate > 0 ? Theme.TextDim : Theme.TextFaint)));
            if (tableW >= Theme.F(700)) cols.Insert(3, Tuple.Create("RECEIVED", Theme.F(70), (Func<HomeData.AppNow, string>)(a => Theme.Bytes(a.Recv)), dim));
            if (tableW >= Theme.F(780)) cols.Insert(0, Tuple.Create("SERVERS", Theme.F(60), (Func<HomeData.AppNow, string>)(a => a.Servers.ToString()), dim));
            float colsW = cols.Sum(c => c.Item2);
            float cx0 = right - colsW;
            float cx = cx0;
            foreach (var c in cols) { g.DrawString(c.Item1, Theme.Label, Theme.Brush(Theme.TextFaint), new RectangleF(cx, y, c.Item2, Theme.F(14)), Theme.Right); cx += c.Item2; }
            y += Theme.F(20);
            if (_d.Apps.Count == 0)
            {
                g.DrawString("No apps on the network yet.", Theme.Ui, Theme.Brush(Theme.TextFaint), new RectangleF(x, y, right - x, Theme.F(20)), Theme.Left);
                return;
            }
            float rowH = Theme.F(34);
            double maxRate = Math.Max(1, _d.Apps.Max(a => a.UpRate));
            int shown = 0;
            foreach (var a in _d.Apps)
            {
                if (y + rowH > r.Bottom - Theme.F(8)) break;
                if (y + rowH * 2 > r.Bottom - Theme.F(8) && _d.Apps.Count - shown > 1)
                {
                    g.DrawString("+" + (_d.Apps.Count - shown) + " more on the Live Network Map", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, y, right - x, rowH), Theme.LeftMid);
                    break;
                }
                var rr = new RectangleF(r.X + Theme.F(6), y, r.Width - Theme.F(12), rowH - Theme.F(2));
                string key = a.Key;
                Hit(rr, () => { var h = OpenApp; if (h != null) h(key); });
                if (Hover(rr)) Theme.FillRound(g, Theme.PanelHover, rr, Theme.F(7));
                float cy = y + rowH / 2 - Theme.F(1);
                var gb = new RectangleF(x, cy - Theme.F(9), Theme.F(18), Theme.F(18));
                Color gc = Theme.GradeColor(a.Grade);
                g.FillEllipse(Theme.Brush(Theme.A(gc, 30)), gb);
                g.DrawEllipse(Theme.Pen(gc, Theme.F(1.3f)), gb);
                g.DrawString(a.Grade, Theme.Label, Theme.Brush(gc), new RectangleF(gb.X, gb.Y + Theme.F(0.5f), gb.Width, gb.Height), Theme.CenterMid);
                float nameEnd = cx0 - Theme.F(10);
                float nw = Math.Min(Theme.W(g, a.Name, Theme.UiSmallBold), nameEnd - gb.Right - Theme.F(8));
                g.DrawString(a.Name, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(gb.Right + Theme.F(9), y, nameEnd - gb.Right - Theme.F(9), rowH), Theme.LeftMid);
                if (a.Trackers > 0)
                {
                    string tk = a.Trackers + (a.Trackers == 1 ? " tracker" : " trackers");
                    float tx = gb.Right + Theme.F(17) + nw;
                    if (tx + Theme.W(g, tk, Theme.Tiny) < nameEnd)
                        g.DrawString(tk, Theme.Tiny, Theme.Brush(Theme.Bad), new RectangleF(tx, y, nameEnd - tx, rowH), Theme.LeftMid);
                }
                cx = cx0;
                foreach (var c in cols)
                {
                    if (c.Item1 == "UPLOAD" && a.UpRate > 0)
                    {
                        float frac = (float)(a.UpRate / maxRate);
                        Theme.FillRound(g, Theme.A(Theme.Accent, 150), new RectangleF(cx + c.Item2 - Theme.F(64) * frac, cy + Theme.F(10), Theme.F(64) * frac, Theme.F(2)), Theme.F(1));
                    }
                    g.DrawString(c.Item3(a), Theme.UiSmall, Theme.Brush(c.Item4(a)), new RectangleF(cx, y, c.Item2, rowH - Theme.F(2)), Theme.RightMid);
                    cx += c.Item2;
                }
                y += rowH; shown++;
            }
        }
    }
}

namespace AllScope
{
    /// <summary>Choose which cards the Home tab shows. Changes apply as you tick.</summary>
    internal sealed class CustomizeHomeForm : Form
    {
        public CustomizeHomeForm(HashSet<string> hidden, Action changed, Action reset)
        {
            Text = "AllScope – Customize Home";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            KeyPreview = true;
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Enter) Close(); };
            int pad = Theme.S(22), W = Theme.S(460), y = pad;
            Controls.Add(new Label { Text = "Customize Home", Font = Theme.Big, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, y) });
            y += Theme.S(34);
            Controls.Add(new Label { Text = "Pick which cards Home shows. On Home itself, drag a card to move it and drag its edge or bottom-right corner to resize it: bigger cards show more detail.", Font = Theme.UiSmall, ForeColor = Theme.TextDim, Location = new Point(pad, y), Size = new Size(W - pad * 2, Theme.S(50)) });
            y += Theme.S(54);
            foreach (var sec in HomeView.Sections)
            {
                string id = sec[0];
                var cb = new CheckBox { Text = sec[1], Checked = !hidden.Contains(id), AutoSize = true, Location = new Point(pad, y), ForeColor = Theme.Text, Font = Theme.Ui, BackColor = Theme.Panel };
                cb.CheckedChanged += (o, e) => { if (cb.Checked) hidden.Remove(id); else hidden.Add(id); changed(); };
                Controls.Add(cb);
                y += Theme.S(30);
            }
            y += Theme.S(10);
            var all = new DarkButton("Show everything") { Size = new Size(Theme.S(150), Theme.S(34)), Location = new Point(pad, y) };
            all.Click += (o, e) => { hidden.Clear(); changed(); foreach (var c in Controls.OfType<CheckBox>()) c.Checked = true; };
            var rs = new DarkButton("Reset the layout") { Size = new Size(Theme.S(150), Theme.S(34)), Location = new Point(pad + Theme.S(160), y) };
            rs.Click += (o, e) => reset();
            var done = new DarkButton("Done", true) { Size = new Size(Theme.S(96), Theme.S(34)), Location = new Point(W - pad - Theme.S(96), y) };
            done.Click += (o, e) => Close();
            Controls.Add(all); Controls.Add(rs); Controls.Add(done);
            AcceptButton = done;
            ClientSize = new Size(W, y + Theme.S(34) + pad);
        }
    }
}
