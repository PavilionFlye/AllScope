using System;
using System.Collections.Generic;
using System.Drawing;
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
            Height = Theme.S(66);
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
            g.Clear(BackColor);
            Theme.Quality(g);
            float logo = Theme.F(36);
            Theme.DrawLogo(g, new RectangleF(Theme.F(16), (Height - logo) / 2, logo, logo), _sweep);
            float x = Theme.F(16) + logo + Theme.F(12);
            float lw = Theme.W(g, "All", Theme.Title);
            float tx = x + Theme.F(2);
            g.DrawString("All", Theme.Title, Theme.Brush(Theme.Text), tx, Theme.F(9), StringFormat.GenericTypographic);
            g.DrawString("Scope", Theme.Title, Theme.Brush(Theme.Accent), tx + lw, Theme.F(9), StringFormat.GenericTypographic);

            // headline numbers, grouped by source
            float sx = x + Theme.F(270);
            g.DrawString(StatusText, Theme.UiSmall, Theme.Brush(StatusColor), new RectangleF(x + Theme.F(1), Theme.F(38), sx - x - Theme.F(16), Theme.F(18)), Theme.Left);
            float right = ButtonsLeft() - Theme.F(16);
            float colW = Theme.F(94);
            _statRects.Clear();
            bool first = true;
            for (int i = 0; i < Stats.Count; i++)
            {
                var st = Stats[i];
                if (st.GroupStart && !first) sx += Theme.F(14);
                if (sx + colW > right) break;
                var cell = new RectangleF(sx - Theme.F(8), Theme.F(8), colW, Height - Theme.F(16));
                if (i == _hoverStat && st.Tab >= 0) Theme.FillRound(g, Theme.PanelHover, cell, Theme.F(6));
                if (st.GroupStart && !first) g.DrawLine(Theme.Pen(Theme.Border, 1f), sx - Theme.F(15), Theme.F(16), sx - Theme.F(15), Height - Theme.F(16));
                g.DrawString(st.Label, Theme.TinyBold, Theme.Brush(Theme.TextFaint), new RectangleF(sx, Theme.F(13), colW, Theme.F(16)), Theme.Left);
                g.DrawString(st.Value, Theme.Stat, Theme.Brush(st.Color), new RectangleF(sx - Theme.F(1), Theme.F(27), colW - Theme.F(6), Theme.F(28)), Theme.Left);
                _statRects.Add(new KeyValuePair<RectangleF, int>(cell, i));
                sx += colW;
                first = false;
            }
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
