using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    internal sealed class HeaderStat
    {
        public string Label, Value;
        public Color Color = Theme.Text;
        public int Tab = -1;          // tab to open when clicked
        public bool GroupStart;       // first stat of a source (network / connection / memory)
        public HeaderStat(string label, string value, Color color, int tab, bool groupStart = false) { Label = label; Value = value; Color = color; Tab = tab; GroupStart = groupStart; }
    }

    /// <summary>Top bar: logo, status line, headline numbers from every monitor (click one to open its tab), and Options.</summary>
    internal sealed class HeaderBar : Control
    {
        public List<HeaderStat> Stats = new List<HeaderStat>();
        public event Action<int> StatClicked;
        /// <summary>The user's order for the numbers (labels), and the ones they've hidden. Empty order = the built-in one.</summary>
        public List<string> Order = new List<string>();
        public HashSet<string> Hidden = new HashSet<string>();
        /// <summary>Raised after the user drags a number to a new place, hides one, or resets.</summary>
        public event Action LayoutChanged;
        /// <summary>Basic | Advanced switch, available on every tab.</summary>
        public bool BasicMode;
        public event Action<bool> ModeChanged;
        RectangleF _modeBasic, _modeAdv;
        int _hoverMode = -1;
        // widths only ever grow (until the window or text size changes), so changing numbers never shuffle the bar
        readonly Dictionary<string, float> _sticky = new Dictionary<string, float>();
        int _dragIdx = -1; bool _dragging; float _dragX, _dragGrab; Point _downAt;
        readonly List<KeyValuePair<RectangleF, int>> _statRects = new List<KeyValuePair<RectangleF, int>>();
        int _hoverStat = -1;
        public readonly FlatButton Pause = new FlatButton("Monitoring") { Glyph = "dot", On = true, OnColor = Theme.Good };
        public readonly FlatButton Filter = new FlatButton("Games only") { Glyph = "filter", On = true };
        public readonly FlatButton Snapshot = new FlatButton("Snapshot") { Glyph = "camera" };
        public readonly FlatButton Copy = new FlatButton("Copy summary") { Glyph = "copy" };
        public readonly FlatButton Export = new FlatButton("Export report") { Glyph = "doc" };
        public readonly FlatButton Menu = new FlatButton("Options") { Glyph = "menu" };
        /// <summary>"1.9.1 is out": only shown when GitHub has a newer release.</summary>
        public readonly FlatButton UpdateButton = new FlatButton("") { Glyph = "dot", Visible = false };
        /// <summary>Whether the update button is in use (Control.Visible also reads false while the window is hidden).</summary>
        public bool UpdateShown { get { return _updateShown; } set { _updateShown = value; UpdateButton.Visible = value; RelayoutButtons(); } }
        bool _updateShown;

        public string StatusText = "";
        public Color StatusColor = Theme.TextDim;
        public long Sent, Recv;
        public int Trackers, Apps;
        public long Blocked;
        float _sweep;
        readonly List<FlatButton> _buttons;

        public HeaderBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            // only Options lives here; the Live Network Map's own buttons sit on that tab
            _buttons = new List<FlatButton> { UpdateButton, Menu };
            foreach (var b in _buttons) { b.BackColor = Theme.Bg; Controls.Add(b); }
            Height = Theme.S(74);
        }

        public void Tick(float dt)
        {
            _sweep = (_sweep + dt * 120) % 360;
            Invalidate(new Rectangle(0, 0, Theme.S(60), Height));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_buttons == null) return;
            int x = Width - Theme.S(14);
            int h = Theme.S(32);
            int gap = Theme.S(8);
            for (int i = _buttons.Count - 1; i >= 0; i--)
            {
                var b = _buttons[i];
                if (b == UpdateButton && !_updateShown) continue;
                int w = Math.Max(Theme.S(48), b.PreferredWidth());
                x -= w;
                b.SetBounds(x, (Height - h) / 2, w, h);
                x -= gap;
            }
        }

        public void RelayoutButtons() { PerformLayout(); Invalidate(); }

        int ButtonsLeft()
        {
            int min = Width;
            if (_buttons == null) return min;
            foreach (var b in _buttons) if (b != UpdateButton || _updateShown) min = Math.Min(min, b.Left);
            return min;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Scenes.Backdrop(g, this);
            Theme.Quality(g);
            // left: logo, name, status line
            float logo = Theme.F(38);
            float lx = Theme.F(18);
            Theme.DrawLogo(g, new RectangleF(lx, (Height - logo) / 2, logo, logo), _sweep);
            float x = lx + logo + Theme.F(12);
            float lw = Theme.W(g, "All", Theme.Title);
            float titleW = lw + Theme.W(g, "Scope", Theme.Title);
            float ty = Height / 2f - Theme.F(23);
            g.DrawString("All", Theme.Title, Theme.Brush(Theme.Text), x, ty, StringFormat.GenericTypographic);
            g.DrawString("Scope", Theme.Title, Theme.Brush(Theme.Accent), x + lw, ty, StringFormat.GenericTypographic);
            float right = DrawModeSwitch(g, ButtonsLeft() - Theme.F(12)) - Theme.F(20);
            // the status line gets the room it needs (within reason); never cut mid-word if a part can go instead
            float statusMax = Math.Max(Theme.F(160), Math.Min(Theme.F(330), (right - x) * 0.3f));
            string status = Theme.FitParts(g, StatusText ?? "", Theme.UiSmall, statusMax);
            float statusW = Math.Min(statusMax, Theme.W(g, status, Theme.UiSmall));
            g.DrawString(status, Theme.UiSmall, Theme.Brush(StatusColor), new RectangleF(x + Theme.F(1), Height / 2f + Theme.F(4), statusMax + Theme.F(4), Theme.F(18)), Theme.Left);
            float leftEnd = x + Math.Max(titleW, statusW) + Theme.F(28);

            // centre: the headline numbers, each column as wide as it needs; least important ones go first when short of room
            float pad = Theme.F(14), groupGap = Theme.F(18);
            bool custom = Order.Count > 0;
            var shown = Ordered().Where(i => !Hidden.Contains(Stats[i].Label)).ToList();
            Func<int, float> colW = i =>
            {
                var st = Stats[i];
                // digits measured at their widest, so "131" and "147" take the same room
                string tpl = System.Text.RegularExpressions.Regex.Replace(st.Value ?? "", "[0-9]", "8");
                float w = Math.Max(Theme.W(g, st.Label, Theme.Label), Math.Max(Theme.W(g, st.Value ?? "", Theme.Stat), Theme.W(g, tpl, Theme.Stat))) + pad * 2;
                float was;
                if (_sticky.TryGetValue(st.Label, out was) && was > w) w = was; else _sticky[st.Label] = w;
                return w;
            };
            Func<int, bool> gap = i => !custom && Stats[i].GroupStart;
            Func<float> total = () =>
            {
                float t = 0;
                for (int k = 0; k < shown.Count; k++) { t += colW(shown[k]); if (k > 0 && gap(shown[k])) t += groupGap; }
                return t;
            };
            while (shown.Count > 0 && total() > right - leftEnd)
            {
                var extras = shown.Skip(1).Where(i => !gap(i)).ToList();
                shown.Remove(extras.Count > 0 ? extras[extras.Count - 1] : shown[shown.Count - 1]);
            }
            float tw = total();
            float sx = (Width - tw) / 2f;
            sx = Math.Max(leftEnd, Math.Min(right - tw, sx));
            _statRects.Clear();
            float top = Theme.F(10), cellH = Height - Theme.F(20);
            for (int k = 0; k < shown.Count; k++)
            {
                int i = shown[k];
                var st = Stats[i];
                if (k > 0 && gap(i))
                {
                    g.DrawLine(Theme.Pen(Theme.CardBorder, 1f), sx + groupGap / 2, Theme.F(18), sx + groupGap / 2, Height - Theme.F(18));
                    sx += groupGap;
                }
                float w = colW(i);
                var cell = new RectangleF(sx, top, w, cellH);
                _statRects.Add(new KeyValuePair<RectangleF, int>(cell, i));
                if (_dragging && i == _dragIdx)
                {
                    // its slot stays as an outline; the number itself follows the mouse (drawn last)
                    using (var pen = new Pen(Theme.A(Theme.Accent, 150), 1f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                    using (var path = Theme.RoundRect(cell, Theme.F(8))) g.DrawPath(pen, path);
                    sx += w;
                    continue;
                }
                if (i == _hoverStat && st.Tab >= 0 && !_dragging) Theme.FillRound(g, Theme.PanelHover, cell, Theme.F(8));
                float labelH = Theme.Label.GetHeight(g), valueH = Theme.Stat.GetHeight(g);
                float y0 = top + (cellH - labelH - valueH) / 2f - Theme.F(1);
                g.DrawString(st.Label, Theme.Label, Theme.Brush(Theme.TextFaint), new RectangleF(sx, y0, w, labelH + Theme.F(2)), Theme.Center);
                g.DrawString(st.Value, Theme.Stat, Theme.Brush(st.Color), new RectangleF(sx - Theme.F(4), y0 + labelH, w + Theme.F(8), valueH + Theme.F(2)), Theme.Center);
                sx += w;
            }
            if (_dragging && _dragIdx >= 0 && _dragIdx < Stats.Count)
            {
                var st = Stats[_dragIdx];
                float w = colW(_dragIdx);
                var cell = new RectangleF(_dragX - _dragGrab, top, w, cellH);
                Theme.FillRound(g, Theme.A(Color.Black, Theme.IsLight ? 25 : 80), new RectangleF(cell.X + Theme.F(3), cell.Y + Theme.F(5), cell.Width, cell.Height), Theme.F(8));
                Theme.FillRound(g, Theme.PanelAlt, cell, Theme.F(8));
                Theme.DrawRound(g, Theme.A(Theme.Accent, 180), 1f, cell, Theme.F(8));
                float labelH = Theme.Label.GetHeight(g), valueH = Theme.Stat.GetHeight(g);
                float y0 = top + (cellH - labelH - valueH) / 2f - Theme.F(1);
                g.DrawString(st.Label, Theme.Label, Theme.Brush(Theme.TextFaint), new RectangleF(cell.X, y0, w, labelH + Theme.F(2)), Theme.Center);
                g.DrawString(st.Value, Theme.Stat, Theme.Brush(st.Color), new RectangleF(cell.X - Theme.F(4), y0 + labelH, w + Theme.F(8), valueH + Theme.F(2)), Theme.Center);
            }
            // a hairline under the whole bar
            g.DrawLine(Theme.Pen(Theme.A(Theme.CardBorder, 160), 1f), 0, Height - 1, Width, Height - 1);
        }

        /// <summary>Stat indices in display order: the user's order first, anything new in its built-in place after.</summary>
        List<int> Ordered()
        {
            var idx = Enumerable.Range(0, Stats.Count).ToList();
            if (Order.Count == 0) return idx;
            return idx.OrderBy(i => { int o = Order.IndexOf(Stats[i].Label); return o >= 0 ? o : 1000 + i; }).ToList();
        }

        /// <summary>Forget measured widths (window resized, text size or font changed).</summary>
        public void ResetWidths() { _sticky.Clear(); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); _sticky.Clear(); }

        /// <summary>The Basic | Advanced pill, drawn so it ends at <paramref name="right"/>. Returns where it starts.</summary>
        float DrawModeSwitch(Graphics g, float right)
        {
            string[] names = { "Basic", "Advanced" };
            float h = Theme.F(28), pad = Theme.F(12);
            float w0 = Theme.W(g, names[0], Theme.UiSmallBold) + pad * 2, w1 = Theme.W(g, names[1], Theme.UiSmallBold) + pad * 2;
            var outer = new RectangleF(right - (w0 + w1 + Theme.F(4)), (Height - h) / 2f, w0 + w1 + Theme.F(4), h);
            Theme.FillRound(g, Scenes.Fill(Theme.Panel), outer, h / 2);
            Theme.DrawRound(g, Theme.CardBorder, 1f, outer, h / 2);
            float cx = outer.X + Theme.F(2);
            for (int i = 0; i < 2; i++)
            {
                float w = i == 0 ? w0 : w1;
                var r = new RectangleF(cx, outer.Y + Theme.F(2), w, h - Theme.F(4));
                bool on = (i == 0) == BasicMode;
                if (on) Theme.FillRound(g, Theme.A(Theme.Accent, Theme.IsLight ? 50 : 70), r, r.Height / 2);
                else if (_hoverMode == i) Theme.FillRound(g, Theme.PanelHover, r, r.Height / 2);
                g.DrawString(names[i], Theme.UiSmallBold, Theme.Brush(on || _hoverMode == i ? Theme.Text : Theme.TextDim), r, Theme.CenterMid);
                if (i == 0) _modeBasic = r; else _modeAdv = r;
                cx += w;
            }
            return outer.X;
        }

        int StatAt(Point p)
        {
            foreach (var kv in _statRects) if (kv.Key.Contains(p)) return kv.Value;
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _downAt = e.Location;
            if (e.Button != MouseButtons.Left) return;
            int h = StatAt(e.Location);
            if (h < 0) return;
            _dragIdx = h; _dragging = false;
            var cell = _statRects.First(kv => kv.Value == h).Key;
            _dragGrab = e.X - cell.X; _dragX = e.X;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragIdx >= 0 && e.Button == MouseButtons.Left)
            {
                if (!_dragging && Math.Abs(e.X - _downAt.X) > Theme.S(6)) { _dragging = true; Cursor = Cursors.SizeWE; }
                if (_dragging) { _dragX = e.X; Invalidate(); base.OnMouseMove(e); return; }
            }
            int hm = _modeBasic.Contains(e.Location) ? 0 : _modeAdv.Contains(e.Location) ? 1 : -1;
            if (hm != _hoverMode) { _hoverMode = hm; Invalidate(); }
            int h = StatAt(e.Location);
            if (h != _hoverStat) { _hoverStat = h; Invalidate(); }
            Cursor = (h >= 0 && Stats[h].Tab >= 0) || hm >= 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) { _dragIdx = -1; return; }
            // drop: the number goes before the first shown column whose middle is right of the mouse
            var order = Ordered().Select(i => Stats[i].Label).ToList();
            foreach (var l in Order) if (!order.Contains(l)) order.Add(l);   // keep places of numbers not on screen right now
            string me = Stats[_dragIdx].Label;
            order.Remove(me);
            string before = null;
            foreach (var kv in _statRects.OrderBy(kv => kv.Key.X))
            {
                if (kv.Value == _dragIdx) continue;
                if (e.X < kv.Key.X + kv.Key.Width / 2) { before = Stats[kv.Value].Label; break; }
            }
            int at = before == null ? -1 : order.IndexOf(before);
            if (at < 0)
            {
                // after the last shown column
                var lastShown = _statRects.Where(kv => kv.Value != _dragIdx).OrderBy(kv => kv.Key.X).Select(kv => Stats[kv.Value].Label).LastOrDefault();
                at = lastShown == null ? order.Count : order.IndexOf(lastShown) + 1;
            }
            order.Insert(Math.Max(0, Math.Min(order.Count, at)), me);
            Order = order;
            _dragging = false; _dragIdx = -1; Cursor = Cursors.Default;
            Invalidate();
            var lc = LayoutChanged; if (lc != null) lc();
        }

        protected override void OnMouseLeave(EventArgs e) { if (_hoverStat >= 0 || _hoverMode >= 0) { _hoverStat = -1; _hoverMode = -1; Invalidate(); } base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (Math.Abs(e.X - _downAt.X) > Theme.S(6)) return;   // that was a drag
            if (e.Button == MouseButtons.Left && (_modeBasic.Contains(e.Location) || _modeAdv.Contains(e.Location)))
            {
                bool basic = _modeBasic.Contains(e.Location);
                if (basic != BasicMode) { var mc = ModeChanged; if (mc != null) mc(basic); }
                return;
            }
            int h = StatAt(e.Location);
            if (e.Button == MouseButtons.Right) { StatMenu(h, e.Location); return; }
            if (h >= 0 && h < Stats.Count && Stats[h].Tab >= 0) { var c = StatClicked; if (c != null) c(Stats[h].Tab); }
        }

        void StatMenu(int h, Point at)
        {
            var m = DarkMenus.New();
            if (h >= 0)
            {
                string lbl = Stats[h].Label;
                m.Items.Add(DarkMenus.Item("Hide " + lbl.Replace("&", "&&"), () => { Hidden.Add(lbl); Changed(); }));
            }
            var hidden = Hidden.Where(l => Stats.Any(st => st.Label == l)).ToList();
            foreach (var l in hidden) { string ll = l; m.Items.Add(DarkMenus.Item("Show " + l.Replace("&", "&&"), () => { Hidden.Remove(ll); Changed(); })); }
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            var tip = DarkMenus.Item("Drag a number sideways to move it", null); tip.Enabled = false; m.Items.Add(tip);
            m.Items.Add(DarkMenus.Item("Reset order and show all", () => { Order = new List<string>(); Hidden.Clear(); Changed(); }));
            m.Show(this, at);
        }

        void Changed() { _sticky.Clear(); Invalidate(); var lc = LayoutChanged; if (lc != null) lc(); }
    }
}
