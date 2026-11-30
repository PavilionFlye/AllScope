using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>"Live map" / "Suggestions" switcher with a count badge.</summary>
    /// <summary>
    /// The main tabs. Tabs keep a fixed id (LiveMap, Suggestions...) but can be dragged into any order;
    /// <see cref="Order"/> is the left-to-right order of ids, saved in settings.
    /// </summary>
    internal sealed class TabStrip : Control
    {
        public const int LiveMap = 0, Suggestions = 1, Connection = 2, Memory = 3, Home = 4, Blocks = 5, Disk = 6, Heat = 7, Drivers = 8, Audio = 9;
        public const int Count = 10;
        static readonly string[] Names = { "Live Network Map", "Suggestions", "Connection", "Memory", "Home", "Blocks & changes", "Disk space", "Heat & fans", "Drivers", "Audio" };
        /// <summary>Shorter names, used before falling back to icons when the window is narrow.</summary>
        static readonly string[] Short = { "Map", "Suggest", "Connection", "Memory", "Home", "Blocks", "Disk", "Heat", "Drivers", "Audio" };
        static readonly string[] Reserve = { null, null, "999 ms", "100%", null, "99", null, "100°", "99", "off" };
        public static readonly int[] DefaultOrder = { Home, LiveMap, Suggestions, Connection, Memory, Heat, Disk, Drivers, Audio, Blocks };
        int[] _order = (int[])DefaultOrder.Clone();
        int _selected = Home, _hover = -1;
        public int Badge;
        public Color BadgeColor = Theme.Warn;
        public string Hint = "";
        /// <summary>Small live value shown in a tab (ping on Connection, RAM on Memory), by tab id.</summary>
        public readonly string[] Tags = new string[Count];
        public readonly Color[] TagColors = Enumerable.Repeat(Theme.TextDim, Count).ToArray();
        public readonly Color[] Dots = Enumerable.Repeat(Color.Empty, Count).ToArray();
        public event EventHandler SelectedChanged;
        /// <summary>Raised after the user drags a tab to a new place.</summary>
        public event EventHandler OrderChanged;

        // dragging
        int _pressId = -1, _dragId = -1;
        Point _pressAt;
        float _dragX, _grabOffset;

        public TabStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Height = Theme.S(46);
            Cursor = Cursors.Hand;
        }

        public int Selected
        {
            get { return _selected; }
            set { if (_selected == value) return; _selected = value; Invalidate(); var h = SelectedChanged; if (h != null) h(this, EventArgs.Empty); }
        }

        public int[] Order
        {
            get { return (int[])_order.Clone(); }
            set
            {
                // accept an order of distinct, known tab ids; tabs it doesn't mention (added in a newer
                // version) go at the end, anything broken falls back to the default
                if (value != null) value = value.Where(v => v >= 0 && v < Names.Length).ToArray();   // tabs since removed (File watch)
                if (value == null || value.Length == 0 || value.Distinct().Count() != value.Length) _order = (int[])DefaultOrder.Clone();
                else _order = value.Concat(DefaultOrder.Where(id => !value.Contains(id))).ToArray();
                Invalidate();
            }
        }

        public static string NameOf(int id) { return Names[id]; }

        /// <summary>Tabs left out (Basic mode hides the technical ones). The order still remembers where they go.</summary>
        public readonly HashSet<int> Hidden = new HashSet<int>();
        int[] Vis { get { return _order.Where(id => !Hidden.Contains(id)).ToArray(); } }

        public void SetHidden(IEnumerable<int> ids)
        {
            Hidden.Clear();
            foreach (var id in ids) if (id != Home) Hidden.Add(id);
            Invalidate();
        }

        public void SetTag(int id, string text, Color color, Color dot)
        {
            if (Tags[id] == text && TagColors[id] == color && Dots[id] == dot) return;
            Tags[id] = text; TagColors[id] = color; Dots[id] = dot;
            Invalidate();
        }

        readonly ToolTip _tip = new ToolTip();

        // How much the tabs had to squeeze to fit: 0 = full, 1 = no live values, 2 = short names, 3 = icons only (except the selected tab).
        int _squeeze;

        void Fit(Graphics g)
        {
            for (_squeeze = 0; _squeeze < 3; _squeeze++)
            {
                float x = Theme.F(10);
                foreach (int id in Vis) x += TabWidth(g, id) + Theme.F(8);
                if (x <= Width) return;
            }
        }

        float TagWidth(Graphics g, int id)
        {
            if (Reserve[id] == null || _squeeze >= 1) return 0;
            float w = Theme.W(g, Reserve[id], Theme.MonoSmall);
            if (!string.IsNullOrEmpty(Tags[id])) w = Math.Max(w, Theme.W(g, Tags[id], Theme.MonoSmall));
            return w + Theme.F(22);
        }

        bool IconOnly(int id) { return _squeeze >= 3 && id != _selected; }
        string Label(int id) { return _squeeze >= 2 && id != _selected ? Short[id] : Names[id]; }

        float TabWidth(Graphics g, int id)
        {
            if (IconOnly(id)) return Theme.F(id == Suggestions ? 76 : 44);
            return Theme.W(g, Label(id), Theme.UiBold) + Theme.F(id == Suggestions ? 88 : 52) + TagWidth(g, id);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        /// <summary>Where the row of tabs starts: centred in the window when it fits.</summary>
        float StartX(Graphics g)
        {
            float total = -Theme.F(8);
            foreach (int id in Vis) total += TabWidth(g, id) + Theme.F(8);
            return Math.Max(Theme.F(10), (Width - total) / 2f);
        }

        /// <summary>Where each tab sits, in display order (ignores any drag in progress).</summary>
        RectangleF[] TabRects(Graphics g, int[] order)
        {
            var rects = new RectangleF[Names.Length];
            float x = StartX(g);
            foreach (int id in order)
            {
                float w = TabWidth(g, id);
                rects[id] = new RectangleF(x, Theme.F(4), w, Height - Theme.F(14));
                x += w + Theme.F(8);
            }
            return rects;
        }

        /// <summary>The order the tabs would have if the dragged tab were dropped now.</summary>
        int[] DragOrder(Graphics g)
        {
            var rest = Vis.Where(id => id != _dragId).ToList();
            float center = _dragX + TabWidth(g, _dragId) / 2;
            float x = StartX(g);
            int at = rest.Count;
            for (int i = 0; i < rest.Count; i++)
            {
                float w = TabWidth(g, rest[i]);
                if (center < x + w / 2) { at = i; break; }
                x += w + Theme.F(8);
            }
            rest.Insert(at, _dragId);
            return rest.ToArray();
        }

        int HitTab(Point p)
        {
            using (var g = CreateGraphics())
            {
                Fit(g);
                var rects = TabRects(g, Vis);
                for (int i = 0; i < rects.Length; i++) if (!Hidden.Contains(i) && rects[i].Contains(p)) return i;
            }
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int h = HitTab(e.Location);
                if (h >= 0) { Selected = h; _pressId = h; _pressAt = e.Location; }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_pressId >= 0 && _dragId < 0 && Math.Abs(e.X - _pressAt.X) > Theme.S(6))
            {
                _dragId = _pressId;
                using (var g = CreateGraphics()) _grabOffset = _pressAt.X - TabRects(g, Vis)[_dragId].X;
                Capture = true;
            }
            if (_dragId >= 0)
            {
                _dragX = e.X - _grabOffset;
                Cursor = Cursors.SizeWE;
                Invalidate();
            }
            else
            {
                int h = HitTab(e.Location);
                if (h != _hover)
                {
                    _hover = h; Invalidate();
                    // squeezed to an icon: say which tab it is
                    if (h >= 0 && (IconOnly(h) || Label(h) != Names[h])) _tip.Show(Names[h], this, e.X + Theme.S(12), Height - Theme.S(4), 2500); else _tip.Hide(this);
                }
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragId >= 0)
            {
                int[] newOrder;
                using (var g = CreateGraphics()) newOrder = DragOrder(g).Concat(_order.Where(id => Hidden.Contains(id))).ToArray();
                bool changed = !newOrder.SequenceEqual(_order);
                _order = newOrder;
                _dragId = -1;
                Capture = false;
                Cursor = Cursors.Hand;
                Invalidate();
                if (changed) { var h = OrderChanged; if (h != null) h(this, EventArgs.Empty); }
            }
            _pressId = -1;
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e) { if (_dragId < 0) { _hover = -1; Invalidate(); } base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Scenes.Backdrop(g, this);
            Theme.Quality(g);
            Fit(g);
            var rects = TabRects(g, _dragId >= 0 ? DragOrder(g) : Vis);
            for (int id = 0; id < Names.Length; id++)
            {
                if (id == _dragId || Hidden.Contains(id)) continue;
                DrawTab(g, id, rects[id], false);
            }
            if (_dragId >= 0)
            {
                var slot = rects[_dragId];
                Theme.DrawRound(g, Theme.A(Theme.Accent, 90), 1f, slot, Theme.F(8));   // where it will land
                var r = new RectangleF(Math.Max(0, Math.Min(Width - slot.Width, _dragX)), slot.Y, slot.Width, slot.Height);
                DrawTab(g, _dragId, r, true);
            }
            if (!string.IsNullOrEmpty(Hint) && _dragId < 0)
            {
                float right = rects.Where((r, i) => !Hidden.Contains(i)).Max(r => r.Right);
                // only when it fits whole (a cut-off "4 worth a look (3 hig" helps nobody)
                if (Theme.W(g, Hint, Theme.UiSmall) <= Width - right - Theme.F(24))
                    g.DrawString(Hint, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(right + Theme.F(16), Theme.F(4), Width - right - Theme.F(24), Height - Theme.F(14)), Theme.LeftMid);
            }
        }

        void DrawTab(Graphics g, int i, RectangleF r, bool dragging)
        {
            bool sel = i == _selected;
            if (dragging) { Theme.FillRound(g, Theme.Mix(Theme.PanelAlt, Theme.Accent, 0.15f), r, Theme.F(8)); Theme.DrawRound(g, Theme.Accent, 1.5f, r, Theme.F(8)); }
            else if (sel || i == _hover) Theme.FillRound(g, sel ? Theme.PanelAlt : Theme.PanelHover, r, Theme.F(8));
            if (sel && !dragging) Theme.DrawRound(g, Theme.A(Theme.Accent, 120), 1f, r, Theme.F(8));
            float x = r.X + Theme.F(14), cy = r.Y + r.Height / 2;
            var c = sel ? Theme.Accent : Theme.TextDim;
            var pen = Theme.Pen(c, Theme.F(1.6f));
            switch (i)
            {
                case Home:
                    // a small 2x2 grid of tiles: the overview
                    for (int k = 0; k < 4; k++)
                    {
                        var t = new RectangleF(x + Theme.F(1) + (k % 2) * Theme.F(7.5f), cy - Theme.F(7) + (k / 2) * Theme.F(7.5f), Theme.F(6), Theme.F(6));
                        if (k == 0) Theme.FillRound(g, c, t, Theme.F(1.5f)); else Theme.DrawRound(g, c, pen.Width * 0.8f, t, Theme.F(1.5f));
                    }
                    break;
                case LiveMap:
                    Theme.DrawLogo(g, new RectangleF(x, cy - Theme.F(8), Theme.F(16), Theme.F(16)), 300);
                    break;
                case Suggestions:
                    g.DrawEllipse(pen, x + Theme.F(1), cy - Theme.F(7), Theme.F(14), Theme.F(14));
                    g.DrawLine(pen, x + Theme.F(8), cy - Theme.F(3), x + Theme.F(8), cy + Theme.F(2));
                    g.FillEllipse(Theme.Brush(c), x + Theme.F(7), cy + Theme.F(3.5f), Theme.F(2.2f), Theme.F(2.2f));
                    break;
                case Connection:
                    for (int b = 0; b < 4; b++)
                    {
                        float bh = Theme.F(4 + b * 3.2f);
                        g.FillRectangle(Theme.Brush(c), x + Theme.F(1 + b * 3.8f), cy + Theme.F(7) - bh, Theme.F(2.6f), bh);
                    }
                    break;
                case Disk:
                    // a drive: rounded box with a light
                    Theme.DrawRound(g, pen.Color, pen.Width, new RectangleF(x + Theme.F(1), cy - Theme.F(5), Theme.F(14), Theme.F(10)), Theme.F(2));
                    g.FillEllipse(Theme.Brush(pen.Color), x + Theme.F(10), cy - Theme.F(1), Theme.F(3), Theme.F(3));
                    break;
                case Heat:
                    // a fan: three blades around a hub
                    for (int b = 0; b < 3; b++)
                    {
                        double a = b * Math.PI * 2 / 3 - Math.PI / 2;
                        float bx = x + Theme.F(8) + (float)Math.Cos(a) * Theme.F(4), by = cy + (float)Math.Sin(a) * Theme.F(4);
                        g.DrawEllipse(pen, bx - Theme.F(3), by - Theme.F(3), Theme.F(6), Theme.F(6));
                    }
                    break;
                case Audio:
                    // equalizer sliders
                    for (int q = 0; q < 4; q++)
                    {
                        float bx = x + Theme.F(2 + q * 4);
                        g.DrawLine(pen, bx, cy - Theme.F(7), bx, cy + Theme.F(7));
                        float ky = cy + Theme.F(q % 2 == 0 ? -3 : 3);
                        g.FillRectangle(Theme.Brush(pen.Color), bx - Theme.F(1.8f), ky - Theme.F(1.5f), Theme.F(3.6f), Theme.F(3));
                    }
                    break;
                case Drivers:
                    // a chip with pins
                    Theme.DrawRound(g, pen.Color, pen.Width, new RectangleF(x + Theme.F(3), cy - Theme.F(5), Theme.F(10), Theme.F(10)), Theme.F(2));
                    for (int q = 0; q < 3; q++)
                    {
                        float o = Theme.F(5 + q * 3);
                        g.DrawLine(pen, x + o, cy - Theme.F(5), x + o, cy - Theme.F(8)); g.DrawLine(pen, x + o, cy + Theme.F(5), x + o, cy + Theme.F(8));
                    }
                    break;
                case Blocks:
                    // a circle with a slash: blocked
                    g.DrawEllipse(pen, x + Theme.F(1), cy - Theme.F(7), Theme.F(14), Theme.F(14));
                    g.DrawLine(pen, x + Theme.F(3.2f), cy - Theme.F(4.8f), x + Theme.F(12.8f), cy + Theme.F(4.8f));
                    break;
                case Memory:
                    var chip = new RectangleF(x + Theme.F(2.5f), cy - Theme.F(5.5f), Theme.F(11), Theme.F(11));
                    Theme.DrawRound(g, c, pen.Width, chip, Theme.F(2));
                    for (int b = 0; b < 3; b++)
                    {
                        float px = chip.X + Theme.F(2.2f + b * 3.3f);
                        g.DrawLine(pen, px, chip.Y - Theme.F(2.5f), px, chip.Y);
                        g.DrawLine(pen, px, chip.Bottom, px, chip.Bottom + Theme.F(2.5f));
                    }
                    break;
            }
            if (IconOnly(i))
            {
                if (i == Suggestions && Badge > 0)
                {
                    string bs = Badge.ToString();
                    float bw2 = Math.Max(Theme.F(20), Theme.W(g, bs, Theme.TinyBold) + Theme.F(12));
                    var br2 = new RectangleF(r.Right - bw2 - Theme.F(8), cy - Theme.F(9), bw2, Theme.F(18));
                    Theme.FillRound(g, BadgeColor, br2, br2.Height / 2);
                    g.DrawString(bs, Theme.TinyBold, Theme.Brush(Theme.Bg), br2, Theme.CenterMid);
                }
                return;
            }
            float tw = Theme.W(g, Label(i), Theme.UiBold);
            g.DrawString(Label(i), Theme.UiBold, Theme.Brush(sel || dragging ? Theme.Text : Theme.TextDim), new RectangleF(x + Theme.F(22), r.Y, tw + Theme.F(8), r.Height), Theme.LeftMid);
            if (i == Suggestions && Badge > 0)
            {
                string b = Badge.ToString();
                float bw = Math.Max(Theme.F(20), Theme.W(g, b, Theme.TinyBold) + Theme.F(12));
                var br = new RectangleF(r.Right - bw - Theme.F(10), cy - Theme.F(9), bw, Theme.F(18));
                Theme.FillRound(g, BadgeColor, br, br.Height / 2);
                g.DrawString(b, Theme.TinyBold, Theme.Brush(Theme.Bg), br, Theme.CenterMid);
            }
            if (Reserve[i] != null && _squeeze == 0 && (!string.IsNullOrEmpty(Tags[i]) || !Dots[i].IsEmpty))
            {
                float tx = x + Theme.F(22) + tw + Theme.F(10);
                if (!Dots[i].IsEmpty)
                {
                    g.FillEllipse(Theme.Brush(Theme.A(Dots[i], 60)), tx - Theme.F(1), cy - Theme.F(4.5f), Theme.F(9), Theme.F(9));
                    g.FillEllipse(Theme.Brush(Dots[i]), tx + Theme.F(1.5f), cy - Theme.F(2), Theme.F(4), Theme.F(4));
                }
                if (!string.IsNullOrEmpty(Tags[i]))
                    g.DrawString(Tags[i], Theme.MonoSmall, Theme.Brush(TagColors[i]), new RectangleF(tx + Theme.F(11), r.Y, r.Right - tx - Theme.F(11), r.Height), Theme.LeftMid);
            }
        }
    }

    internal sealed class SuggestionList : RowListControl
    {
        public List<Suggestion> Items = new List<Suggestion>();

        public SuggestionList()
        {
            RowHeight = Theme.S(80);
            EmptyText = "Nothing to suggest right now.\nStart a game and AllScope will point out anything worth a look:\nwho it sends data to, where connection drops start, and what's eating RAM.";
        }

        public string SelectedKey { get { int i = SelectedIndex; return i >= 0 && i < Items.Count ? Items[i].Key : null; } }
        public Suggestion Selected { get { int i = SelectedIndex; return i >= 0 && i < Items.Count ? Items[i] : null; } }

        public void SetItems(List<Suggestion> items)
        {
            string keep = SelectedKey;
            Items = items;
            Count = items.Count;
            int idx = keep == null ? -1 : items.FindIndex(s => s.Key == keep);
            SetSelectedSilently(idx >= 0 ? idx : (items.Count > 0 ? 0 : -1));
        }

        protected override void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover)
        {
            var s = Items[index];
            var col = Suggestion.ColorOf(s.Sev);
            if (selected) g.FillRectangle(Theme.Brush(Theme.PanelAlt), r);
            else if (hover) g.FillRectangle(Theme.Brush(Theme.PanelHover), r);
            g.FillRectangle(Theme.Brush(Theme.A(col, selected ? 255 : 200)), r.X, r.Y + Theme.S(10), Theme.S(3), r.Height - Theme.S(20));
            g.DrawLine(Theme.Pen(Theme.A(Theme.Border, 160), 1), r.X + Theme.S(12), r.Bottom - 1, r.Right - Theme.S(12), r.Bottom - 1);

            float x = r.X + Theme.F(16), right = r.Right - Theme.F(14);
            string tag = Suggestion.TagOf(s.Sev);
            float tw = Theme.W(g, tag, Theme.TinyBold) + Theme.F(10);
            var tr = new RectangleF(x, r.Y + Theme.F(10), tw, Theme.F(16));
            Theme.FillRound(g, Theme.A(col, 45), tr, Theme.F(3));
            g.DrawString(tag, Theme.TinyBold, Theme.Brush(col), tr, Theme.CenterMid);
            string appName = s.App != null ? s.App.App.Name : (s.Subject ?? "");
            float statW = Theme.F(96);
            float ax = tr.Right + Theme.F(6);
            if (!string.IsNullOrEmpty(s.Area))
            {
                float aw = Theme.W(g, s.Area, Theme.TinyBold) + Theme.F(10);
                var ar = new RectangleF(ax, tr.Y, aw, tr.Height);
                Theme.DrawRound(g, Theme.A(Theme.TextDim, 120), 1f, ar, Theme.F(3));
                g.DrawString(s.Area, Theme.TinyBold, Theme.Brush(Theme.TextDim), ar, Theme.CenterMid);
                ax = ar.Right + Theme.F(2);
            }
            g.DrawString(appName, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(ax + Theme.F(4), r.Y + Theme.F(9), right - ax - statW - Theme.F(8), Theme.F(18)), Theme.Left);
            if (!string.IsNullOrEmpty(s.Stat))
                g.DrawString(s.Stat, Theme.Mono, Theme.Brush(s.Sev == Severity.Normal ? Theme.Good : Theme.TextDim), new RectangleF(right - statW, r.Y + Theme.F(9), statW, Theme.F(18)), Theme.Right);
            g.DrawString(s.Title, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(x, r.Y + Theme.F(31), right - x, Theme.F(20)), Theme.Left);
            g.DrawString(s.Reason ?? "", Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, r.Y + Theme.F(53), right - x, Theme.F(18)), Theme.Left);
        }
    }

    /// <summary>Right side of the Suggestions tab: the why, whether it's normal, related servers/processes, and buttons.</summary>
    internal sealed class SuggestionDetail : Control
    {
        Suggestion _s;
        List<KeyValuePair<int, string>> _procs = new List<KeyValuePair<int, string>>();
        string _buttonSig;
        readonly List<FlatButton> _buttons = new List<FlatButton>();
        readonly FlatButton _hide = new FlatButton("Hide") { BackColor = Theme.Panel, Glyph = "x" };
        public event Action<Suggestion> HideRequested;
        public event Action<DestView> ServerClicked;
        readonly List<KeyValuePair<RectangleF, DestView>> _serverRects = new List<KeyValuePair<RectangleF, DestView>>();

        public SuggestionDetail()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Controls.Add(_hide);
            _hide.Click += (s, e) => { var h = HideRequested; if (h != null && _s != null) h(_s); };
        }

        public Suggestion Current { get { return _s; } }

        public void Set(Suggestion s, List<KeyValuePair<int, string>> procs)
        {
            _s = s;
            _procs = procs ?? new List<KeyValuePair<int, string>>();
            string sig = s == null ? "" : s.Key + "|" + string.Join("|", s.Actions.Select(a => a.Label));
            if (sig != _buttonSig)
            {
                _buttonSig = sig;
                // Take the old buttons out of the list BEFORE removing them: removing a control re-runs the layout,
                // which measures every button in _buttons, and a disposed one can't be measured (that was the crash).
                var old = _buttons.ToList();
                _buttons.Clear();
                SuspendLayout();
                foreach (var b in old) { Controls.Remove(b); b.Dispose(); }
                ResumeLayout(false);
                if (s != null)
                    foreach (var a in s.Actions)
                    {
                        var act = a;
                        var b = new FlatButton(a.Label) { Glyph = a.Glyph, On = a.Primary, OnColor = a.Color, BackColor = Theme.Panel };
                        b.Click += (o, e) => { if (act.Run != null) act.Run(); };
                        _buttons.Add(b);
                        Controls.Add(b);
                    }
                PerformLayout();
            }
            _hide.Visible = s != null && s.Sev != Severity.Learning;
            _hide.Text = s != null && s.Sev == Severity.Earlier ? "Forget it" : s != null && s.Sev == Severity.Normal ? "Hide" : "Hide, it's expected";
            PerformLayout();
            Invalidate();
        }

        float _buttonsTop;

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_hide == null) return;
            int h = Theme.S(32), pad = Theme.S(18), gap = Theme.S(8);
            var all = new List<FlatButton>(_buttons);
            if (_hide.Visible) all.Add(_hide);
            // greedy rows, laid out from the bottom up so the primary action stays first
            var rows = new List<List<FlatButton>>();
            var cur = new List<FlatButton>();
            int x = pad;
            foreach (var b in all)
            {
                int w = Math.Min(b.PreferredWidth(), Width - pad * 2);
                if (cur.Count > 0 && x + w > Width - pad) { rows.Add(cur); cur = new List<FlatButton>(); x = pad; }
                cur.Add(b);
                x += w + gap;
            }
            if (cur.Count > 0) rows.Add(cur);
            int y = Height - Theme.S(14) - rows.Count * h - (rows.Count - 1) * gap;
            _buttonsTop = y;
            foreach (var row in rows)
            {
                x = pad;
                foreach (var b in row)
                {
                    int w = Math.Min(b.PreferredWidth(), Width - pad * 2);
                    b.SetBounds(x, y, w, h);
                    x += w + gap;
                }
                y += h + gap;
            }
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            foreach (var kv in _serverRects)
                if (kv.Key.Contains(e.Location)) { var h = ServerClicked; if (h != null) h(kv.Value); return; }
            base.OnMouseClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = _serverRects.Any(kv => kv.Key.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        float Para(Graphics g, string text, Font f, Color c, float x, float y, float w)
        {
            if (string.IsNullOrEmpty(text)) return y;
            var sz = g.MeasureString(text, f, (int)w);
            g.DrawString(text, f, Theme.Brush(c), new RectangleF(x, y, w, sz.Height + 2));
            return y + sz.Height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            _serverRects.Clear();
            float pad = Theme.F(18), x = pad, w = Width - pad * 2;
            float bottomLimit = (_buttonsTop > 0 ? _buttonsTop : Height - Theme.F(60)) - Theme.F(12);
            if (_s == null)
            {
                g.DrawString("Select a suggestion to see the details.", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, Theme.F(16), w, Theme.F(20)), Theme.Left);
                return;
            }
            g.SetClip(new RectangleF(0, 0, Width, bottomLimit));
            var col = Suggestion.ColorOf(_s.Sev);
            float y = Theme.F(6);
            string tag = Suggestion.TagOf(_s.Sev);
            float tw = Theme.W(g, tag, Theme.TinyBold) + Theme.F(10);
            var tr = new RectangleF(x, y, tw, Theme.F(17));
            Theme.FillRound(g, Theme.A(col, 50), tr, Theme.F(3));
            g.DrawString(tag, Theme.TinyBold, Theme.Brush(col), tr, Theme.CenterMid);
            string subj = _s.App != null ? _s.App.App.Name : _s.Subject;
            if (!string.IsNullOrEmpty(_s.Area)) subj = _s.Area.Substring(0, 1) + _s.Area.Substring(1).ToLowerInvariant() + (string.IsNullOrEmpty(subj) ? "" : "  ·  " + subj);
            if (!string.IsNullOrEmpty(subj)) g.DrawString(subj, Theme.UiSmallBold, Theme.Brush(Theme.TextDim), new RectangleF(tr.Right + Theme.F(8), y, w, Theme.F(18)), Theme.Left);
            y += Theme.F(24);
            y = Para(g, _s.Title, Theme.Big, Theme.Text, x, y, w) + Theme.F(4);
            y = Para(g, _s.Detail, Theme.Ui, Theme.TextDim, x, y, w) + Theme.F(12);

            // "Is this normal?" box
            if (!string.IsNullOrEmpty(_s.NormalText))
            {
                var ts = g.MeasureString(_s.NormalText, Theme.UiSmall, (int)(w - Theme.F(28)));
                var box = new RectangleF(x, y, w, ts.Height + Theme.F(36));
                Theme.FillRound(g, Theme.Mix(Theme.Panel, col, 0.07f), box, Theme.F(8));
                Theme.DrawRound(g, Theme.A(col, 90), 1f, box, Theme.F(8));
                g.DrawString(_s.NormalTitle, Theme.TinyBold, Theme.Brush(col), new RectangleF(x + Theme.F(14), y + Theme.F(8), w - Theme.F(28), Theme.F(16)), Theme.Left);
                g.DrawString(_s.NormalText, Theme.UiSmall, Theme.Brush(Theme.Text), new RectangleF(x + Theme.F(14), y + Theme.F(26), w - Theme.F(28), ts.Height + 2));
                y = box.Bottom + Theme.F(14);
            }

            // related servers
            if (_s.Servers.Count > 0)
            {
                g.DrawString("RELATED SERVERS  (click one to see every app that used it)", Theme.TinyBold, Theme.Brush(Theme.TextFaint), x, y);
                y += Theme.F(18);
                foreach (var d in _s.Servers.Take(6))
                {
                    if (y + Theme.F(22) > bottomLimit) break;
                    var info = d.Class.Info;
                    var row = new RectangleF(x - Theme.F(6), y, w + Theme.F(12), Theme.F(22));
                    _serverRects.Add(new KeyValuePair<RectangleF, DestView>(row, d));
                    g.FillEllipse(Theme.Brush(info.Color), x, y + Theme.F(7), Theme.F(7), Theme.F(7));
                    float col1 = x + Theme.F(14), col2 = x + w * 0.48f, col3 = x + w * 0.78f;
                    g.DrawString(d.Display, Theme.Mono, Theme.Brush(d.Blocked ? Theme.TextFaint : Theme.Text), new RectangleF(col1, y + Theme.F(2), col2 - col1 - Theme.F(6), Theme.F(18)), Theme.Left);
                    g.DrawString(d.Class.Company, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(col2, y + Theme.F(2), col3 - col2 - Theme.F(6), Theme.F(18)), Theme.Left);
                    string amt = d.Blocked ? "BLOCKED" : "↑ " + Theme.Bytes(d.Sent) + "  ↓ " + Theme.Bytes(d.Recv);
                    g.DrawString(amt, d.Blocked ? Theme.TinyBold : Theme.MonoSmall, Theme.Brush(d.Blocked ? Theme.Good : Theme.TextDim), new RectangleF(col3, y + Theme.F(3), x + w - col3, Theme.F(18)), Theme.Right);
                    y += Theme.F(22);
                }
                if (_s.Servers.Count > 6) { g.DrawString("+" + (_s.Servers.Count - 6) + " more", Theme.UiSmall, Theme.Brush(Theme.TextFaint), x + Theme.F(14), y); y += Theme.F(18); }
                y += Theme.F(10);
            }

            // related processes
            if (_procs.Count > 0 && y + Theme.F(40) < bottomLimit)
            {
                g.DrawString("RELATED PROCESSES (RUNNING NOW)", Theme.TinyBold, Theme.Brush(Theme.TextFaint), x, y);
                y += Theme.F(18);
                foreach (var p in _procs.Take(4))
                {
                    if (y + Theme.F(20) > bottomLimit) break;
                    string path = p.Value ?? "";
                    int i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
                    string exe = i >= 0 ? path.Substring(i + 1) : path;
                    float ew = Theme.W(g, exe, Theme.UiSmallBold) + Theme.F(8);
                    g.DrawString(exe, Theme.UiSmallBold, Theme.Brush(Theme.Text), x, y);
                    g.DrawString("PID " + p.Key, Theme.MonoSmall, Theme.Brush(Theme.Accent), x + ew, y + Theme.F(1));
                    float pw = Theme.W(g, "PID " + p.Key, Theme.MonoSmall) + Theme.F(10);
                    g.DrawString(path, Theme.MonoSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x + ew + pw, y + Theme.F(1), w - ew - pw, Theme.F(16)), Theme.Left);
                    y += Theme.F(20);
                }
                if (_procs.Count > 4) { g.DrawString("+" + (_procs.Count - 4) + " more processes", Theme.UiSmall, Theme.Brush(Theme.TextFaint), x, y); y += Theme.F(18); }
                y += Theme.F(8);
            }
            else if (_s.App != null && _procs.Count == 0 && y + Theme.F(30) < bottomLimit && _s.Sev != Severity.Normal)
            {
                g.DrawString("RELATED PROCESSES", Theme.TinyBold, Theme.Brush(Theme.TextFaint), x, y);
                g.DrawString(_s.App.App.Name + " isn't running right now.", Theme.UiSmall, Theme.Brush(Theme.TextFaint), x, y + Theme.F(18));
                y += Theme.F(44);
            }

            if (_s.AlsoSeenIn.Count > 0 && y + Theme.F(30) < bottomLimit)
            {
                g.DrawString("ALSO USED BY", Theme.TinyBold, Theme.Brush(Theme.TextFaint), x, y);
                Para(g, string.Join(", ", _s.AlsoSeenIn), Theme.UiSmall, Theme.TextDim, x, y + Theme.F(18), w);
            }
            g.ResetClip();
            g.DrawLine(Theme.Pen(Theme.Border, 1), x, bottomLimit, x + w, bottomLimit);
        }
    }

    /// <summary>The whole Suggestions tab.</summary>
    internal sealed class SuggestionsView : Panel
    {
        public readonly SuggestionList List = new SuggestionList();
        public readonly SuggestionDetail Detail = new SuggestionDetail();
        readonly Card _listCard = new Card("SUGGESTED ACTIONS");
        readonly Card _detailCard = new Card("DETAILS");

        /// <summary>"Now" (things happening or standing) and "Earlier" (spikes and uploads that stopped).</summary>
        public readonly PillTabs Scope = new PillTabs("Now", "Earlier");

        public SuggestionsView()
        {
            BackColor = Theme.Bg;
            List.Dock = DockStyle.Fill;
            _listCard.Controls.Add(List);
            var pillRow = new Panel { Dock = DockStyle.Top, Height = Theme.S(40), BackColor = Theme.Panel, Padding = new Padding(Theme.S(10), Theme.S(4), Theme.S(10), Theme.S(4)) };
            Scope.Dock = DockStyle.Fill;
            pillRow.Controls.Add(Scope);
            _listCard.Controls.Add(pillRow);
            Detail.Dock = DockStyle.Fill;
            _detailCard.Controls.Add(Detail);
            _listCard.Dock = DockStyle.Left;
            _detailCard.Dock = DockStyle.Fill;
            var gap = new Panel { Dock = DockStyle.Left, Width = Theme.S(10), BackColor = Theme.Bg };
            Controls.Add(_detailCard);
            Controls.Add(gap);
            Controls.Add(_listCard);
        }

        public void SetScope(string scope, int count)
        {
            _listCard.SetSubtitle(scope + "  ·  " + count + (count == 1 ? " item" : " items"));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _listCard.Width = (int)(Width * 0.45);
        }
    }
}
