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
            float right = ButtonsLeft() - Theme.F(20);
            // the status line gets the room it needs (within reason); never cut mid-word if a part can go instead
            float statusMax = Math.Max(Theme.F(160), Math.Min(Theme.F(330), (right - x) * 0.3f));
            string status = Theme.FitParts(g, StatusText ?? "", Theme.UiSmall, statusMax);
            float statusW = Math.Min(statusMax, Theme.W(g, status, Theme.UiSmall));
            g.DrawString(status, Theme.UiSmall, Theme.Brush(StatusColor), new RectangleF(x + Theme.F(1), Height / 2f + Theme.F(4), statusMax + Theme.F(4), Theme.F(18)), Theme.Left);
            float leftEnd = x + Math.Max(titleW, statusW) + Theme.F(28);

            // centre: the headline numbers, each column as wide as it needs; least important ones go first when short of room
            float pad = Theme.F(14), groupGap = Theme.F(18);
            var shown = new List<int>();
            for (int i = 0; i < Stats.Count; i++) shown.Add(i);
            Func<int, float> colW = i => Math.Max(Theme.W(g, Stats[i].Label, Theme.Label), Theme.W(g, Stats[i].Value, Theme.Stat)) + pad * 2;
            Func<float> total = () =>
            {
                float t = 0;
                for (int k = 0; k < shown.Count; k++) { t += colW(shown[k]); if (k > 0 && Stats[shown[k]].GroupStart) t += groupGap; }
                return t;
            };
            while (shown.Count > 0 && total() > right - leftEnd)
            {
                var extras = shown.Skip(1).Where(i => !Stats[i].GroupStart).ToList();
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
                if (k > 0 && st.GroupStart)
                {
                    g.DrawLine(Theme.Pen(Theme.CardBorder, 1f), sx + groupGap / 2, Theme.F(18), sx + groupGap / 2, Height - Theme.F(18));
                    sx += groupGap;
                }
                float w = colW(i);
                var cell = new RectangleF(sx, top, w, cellH);
                if (i == _hoverStat && st.Tab >= 0) Theme.FillRound(g, Theme.PanelHover, cell, Theme.F(8));
                float labelH = Theme.Label.GetHeight(g), valueH = Theme.Stat.GetHeight(g);
                float y0 = top + (cellH - labelH - valueH) / 2f - Theme.F(1);
                g.DrawString(st.Label, Theme.Label, Theme.Brush(Theme.TextFaint), new RectangleF(sx, y0, w, labelH + Theme.F(2)), Theme.Center);
                g.DrawString(st.Value, Theme.Stat, Theme.Brush(st.Color), new RectangleF(sx - Theme.F(4), y0 + labelH, w + Theme.F(8), valueH + Theme.F(2)), Theme.Center);
                _statRects.Add(new KeyValuePair<RectangleF, int>(cell, i));
                sx += w;
            }
            // a hairline under the whole bar
            g.DrawLine(Theme.Pen(Theme.A(Theme.CardBorder, 160), 1f), 0, Height - 1, Width, Height - 1);
        }

        int StatAt(Point p)
        {
            foreach (var kv in _statRects) if (kv.Key.Contains(p)) return kv.Value;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = StatAt(e.Location);
            if (h != _hoverStat) { _hoverStat = h; Invalidate(); }
            Cursor = h >= 0 && Stats[h].Tab >= 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { if (_hoverStat >= 0) { _hoverStat = -1; Invalidate(); } base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = StatAt(e.Location);
            if (h >= 0 && h < Stats.Count && Stats[h].Tab >= 0) { var c = StatClicked; if (c != null) c(Stats[h].Tab); }
            base.OnMouseClick(e);
        }
    }
}
