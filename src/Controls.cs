using System;
using System.Drawing;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Flicker-free, dark, owner-drawn scrolling list.</summary>
    internal class RowListControl : Control
    {
        public int RowHeight = Theme.S(56);
        public int HeaderHeight;
        public string EmptyText;
        public bool Selectable = true;
        int _count;
        float _scroll;
        int _selected = -1;
        int _hover = -1;
        bool _dragThumb;
        float _dragStartY, _dragStartScroll;

        public event EventHandler SelectionChanged;
        public event EventHandler<int> RowRightClicked;
        public event EventHandler<int> RowDoubleClicked;

        public RowListControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
        }

        public int Count
        {
            get { return _count; }
            set { _count = value; if (_selected >= _count) _selected = _count - 1; Clamp(); Invalidate(); }
        }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                int v = Math.Max(-1, Math.Min(_count - 1, value));
                if (v == _selected) return;
                _selected = v;
                Invalidate();
                var h = SelectionChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        /// <summary>Changes the selection without raising SelectionChanged (used when the list is rebuilt).</summary>
        public void SetSelectedSilently(int index) { _selected = Math.Max(-1, Math.Min(_count - 1, index)); Invalidate(); }

        public int HoverIndex { get { return _hover; } }

        int ContentHeight { get { return _count * RowHeight; } }
        int ViewHeight { get { return Math.Max(0, Height - HeaderHeight); } }
        bool HasScrollbar { get { return ContentHeight > ViewHeight; } }
        protected int RowWidth { get { return Width - (HasScrollbar ? Theme.S(8) : 0); } }

        void Clamp()
        {
            float max = Math.Max(0, ContentHeight - ViewHeight);
            if (_scroll > max) _scroll = max;
            if (_scroll < 0) _scroll = 0;
        }

        protected virtual void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover) { }
        protected virtual void DrawHeader(Graphics g, Rectangle r) { }
        protected virtual void OnHeaderClick(Point p) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            if (_count > 0 && RowHeight > 0)
            {
                int first = (int)(_scroll / RowHeight);
                int y = HeaderHeight - (int)(_scroll - first * RowHeight);
                g.SetClip(new Rectangle(0, HeaderHeight, Width, ViewHeight));
                for (int i = first; i < _count && y < Height; i++, y += RowHeight)
                    DrawRow(g, i, new Rectangle(0, y, RowWidth, RowHeight), i == _selected, i == _hover);
                g.ResetClip();
            }
            else if (!string.IsNullOrEmpty(EmptyText))
            {
                var r = new RectangleF(Theme.S(16), HeaderHeight, Width - Theme.S(32), ViewHeight);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(EmptyText, Theme.UiSmall, Theme.Brush(Theme.TextFaint), r, sf);
            }
            if (HeaderHeight > 0) DrawHeader(g, new Rectangle(0, 0, Width, HeaderHeight));
            if (HasScrollbar)
            {
                var t = ThumbRect();
                Theme.FillRound(g, Theme.A(Theme.TextFaint, _dragThumb ? 200 : 120), t, t.Width / 2);
            }
        }

        RectangleF ThumbRect()
        {
            float vh = ViewHeight, ch = ContentHeight;
            float th = Math.Max(Theme.S(28), vh * vh / Math.Max(1, ch));
            float ty = HeaderHeight + (vh - th) * (_scroll / Math.Max(1, ch - vh));
            return new RectangleF(Width - Theme.S(6), ty + 2, Theme.S(3.5f), th - 4);
        }

        public int IndexAt(Point p)
        {
            if (p.Y < HeaderHeight || RowHeight <= 0) return -1;
            int idx = (int)((p.Y - HeaderHeight + _scroll) / RowHeight);
            return idx >= 0 && idx < _count ? idx : -1;
        }

        public void ScrollToTop() { _scroll = 0; Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scroll -= e.Delta / 120f * RowHeight * 1.5f;
            Clamp();
            UpdateHover(e.Location);
            Invalidate();
            base.OnMouseWheel(e);
        }

        void UpdateHover(Point p)
        {
            int idx = IndexAt(p);
            if (idx != _hover) { _hover = idx; Invalidate(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragThumb)
            {
                float vh = ViewHeight, ch = ContentHeight;
                float th = Math.Max(Theme.S(28), vh * vh / Math.Max(1, ch));
                float ratio = (ch - vh) / Math.Max(1, vh - th);
                _scroll = _dragStartScroll + (e.Y - _dragStartY) * ratio;
                Clamp();
                Invalidate();
                return;
            }
            UpdateHover(e.Location);
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hover != -1) { _hover = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (HasScrollbar && e.X >= Width - Theme.S(10) && e.Y >= HeaderHeight)
            {
                _dragThumb = true;
                _dragStartY = e.Y;
                _dragStartScroll = _scroll;
                return;
            }
            if (e.Y < HeaderHeight) { OnHeaderClick(e.Location); return; }
            int idx = IndexAt(e.Location);
            if (idx >= 0 && Selectable) SelectedIndex = idx;
            if (e.Button == MouseButtons.Right && idx >= 0)
            {
                var h = RowRightClicked;
                if (h != null) h(this, idx);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragThumb) { _dragThumb = false; Invalidate(); }
            base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int idx = IndexAt(e.Location);
            if (idx >= 0)
            {
                var h = RowDoubleClicked;
                if (h != null) h(this, idx);
            }
            base.OnMouseDoubleClick(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Up || keyData == Keys.Down) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Selectable && _count > 0)
            {
                if (e.KeyCode == Keys.Down) { SelectedIndex = Math.Min(_count - 1, _selected + 1); EnsureVisible(_selected); }
                if (e.KeyCode == Keys.Up) { SelectedIndex = Math.Max(0, _selected - 1); EnsureVisible(_selected); }
            }
            base.OnKeyDown(e);
        }

        void EnsureVisible(int i)
        {
            float top = i * RowHeight, bottom = top + RowHeight;
            if (top < _scroll) _scroll = top;
            if (bottom > _scroll + ViewHeight) _scroll = bottom - ViewHeight;
            Clamp();
            Invalidate();
        }

        protected override void OnResize(EventArgs e) { Clamp(); base.OnResize(e); }
    }

    /// <summary>Flat dark button with hover state; optional "on" state for toggles.</summary>
    internal sealed class FlatButton : Control
    {
        bool _hover, _down;
        public bool On;
        public Color OnColor = Theme.Accent;
        public string Glyph;          // drawn before the text: "dot", "camera", "copy", "doc", "menu"
        /// <summary>Set by a toolbar that's run out of room: only the glyph shows (the text becomes a tooltip).</summary>
        public bool IconOnly;
        static readonly ToolTip _tip = new ToolTip();

        public FlatButton(string text)
        {
            Text = text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Theme.Panel;
            Height = Theme.S(30);
        }

        static Graphics _measure;

        /// <summary>Width that fits the text. Measured off-screen, so it works before the button has a window (or after it's gone).</summary>
        public int PreferredWidth()
        {
            if (_measure == null) _measure = Graphics.FromImage(new Bitmap(1, 1));
            if (IconOnly && Glyph != null) return Theme.S(36);
            float w = _measure.MeasureString(Text ?? "", Theme.UiSmallBold).Width;
            return (int)Math.Ceiling(w) + Theme.S(Glyph != null ? 40 : 24);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true; Invalidate();
            if (IconOnly && Glyph != null) try { _tip.SetToolTip(this, Text); } catch { } else try { _tip.SetToolTip(this, null); } catch { }
            base.OnMouseEnter(e);
        }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Scenes.On && Parent is HeaderBar) Scenes.Backdrop(g, this);   // sits on the scene like the bar does
            else g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            Theme.Quality(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            bool hover = _hover && Enabled;
            Color fill = _down ? Theme.Border : hover ? Theme.PanelAlt : Theme.PanelHover;
            if (On) fill = Theme.Mix(fill, OnColor, 0.14f);
            Theme.FillRound(g, fill, r, Theme.F(6));
            if (!Enabled) fill = Theme.Panel;
            Theme.DrawRound(g, On && Enabled ? Theme.A(OnColor, 170) : (hover ? Theme.A(Theme.TextFaint, 200) : Theme.Border), 1f, r, Theme.F(6));
            float x = Theme.F(12);
            float cy = Height / 2f;
            if (IconOnly && Glyph != null)
            {
                DrawGlyph(g, Glyph, (Width - Theme.F(10)) / 2f, cy, !Enabled ? Theme.TextFaint : On ? OnColor : Theme.TextDim);
                return;
            }
            if (Glyph != null)
            {
                DrawGlyph(g, Glyph, x, cy, !Enabled ? Theme.TextFaint : On ? OnColor : Theme.TextDim);
                x += Theme.F(16);
            }
            Color tc = !Enabled ? Theme.TextFaint : On ? Theme.Text : Theme.Mix(Theme.TextDim, Theme.Text, hover ? 0.7f : 0.35f);
            g.DrawString(Text, Theme.UiSmallBold, Theme.Brush(tc),
                new RectangleF(x, 0, Width - x - Theme.F(6), Height), Theme.LeftMid);
        }

        static void DrawGlyph(Graphics g, string glyph, float x, float cy, Color c)
        {
            float s = Theme.F(10);
            var pen = Theme.Pen(c, Math.Max(1.2f, Theme.F(1.4f)));
            switch (glyph)
            {
                case "dot":
                    g.FillEllipse(Theme.Brush(Theme.A(c, 70)), x - 1, cy - s / 2 - 1, s + 2, s + 2);
                    g.FillEllipse(Theme.Brush(c), x + s * 0.2f, cy - s * 0.3f, s * 0.6f, s * 0.6f);
                    break;
                case "pause":
                    g.FillRectangle(Theme.Brush(c), x + s * 0.15f, cy - s * 0.4f, s * 0.25f, s * 0.8f);
                    g.FillRectangle(Theme.Brush(c), x + s * 0.6f, cy - s * 0.4f, s * 0.25f, s * 0.8f);
                    break;
                case "camera":
                    Theme.DrawRound(g, c, pen.Width, new RectangleF(x, cy - s * 0.35f, s, s * 0.75f), s * 0.15f);
                    g.DrawEllipse(pen, x + s * 0.3f, cy - s * 0.15f, s * 0.4f, s * 0.4f);
                    g.DrawLine(pen, x + s * 0.3f, cy - s * 0.45f, x + s * 0.6f, cy - s * 0.45f);
                    break;
                case "copy":
                    g.DrawRectangle(pen, x + s * 0.3f, cy - s * 0.5f, s * 0.65f, s * 0.75f);
                    g.DrawRectangle(pen, x, cy - s * 0.25f, s * 0.65f, s * 0.75f);
                    break;
                case "doc":
                    g.DrawRectangle(pen, x + s * 0.1f, cy - s * 0.5f, s * 0.75f, s);
                    g.DrawLine(pen, x + s * 0.3f, cy - s * 0.15f, x + s * 0.65f, cy - s * 0.15f);
                    g.DrawLine(pen, x + s * 0.3f, cy + s * 0.15f, x + s * 0.65f, cy + s * 0.15f);
                    break;
                case "filter":
                    g.DrawLine(pen, x, cy - s * 0.35f, x + s, cy - s * 0.35f);
                    g.DrawLine(pen, x + s * 0.2f, cy, x + s * 0.8f, cy);
                    g.DrawLine(pen, x + s * 0.4f, cy + s * 0.35f, x + s * 0.6f, cy + s * 0.35f);
                    break;
                case "block":
                    g.DrawEllipse(pen, x, cy - s / 2, s, s);
                    g.DrawLine(pen, x + s * 0.18f, cy + s * 0.32f, x + s * 0.82f, cy - s * 0.32f);
                    break;
                case "x":
                    g.DrawLine(pen, x + s * 0.15f, cy - s * 0.35f, x + s * 0.85f, cy + s * 0.35f);
                    g.DrawLine(pen, x + s * 0.15f, cy + s * 0.35f, x + s * 0.85f, cy - s * 0.35f);
                    break;
                case "shield":
                    using (var path = new System.Drawing.Drawing2D.GraphicsPath())
                    {
                        path.AddLines(new[] { new PointF(x + s * 0.5f, cy - s * 0.55f), new PointF(x + s * 0.95f, cy - s * 0.35f), new PointF(x + s * 0.85f, cy + s * 0.2f), new PointF(x + s * 0.5f, cy + s * 0.55f), new PointF(x + s * 0.15f, cy + s * 0.2f), new PointF(x + s * 0.05f, cy - s * 0.35f) });
                        path.CloseFigure();
                        g.DrawPath(pen, path);
                    }
                    break;
                case "back":
                    g.DrawLine(pen, x, cy, x + s, cy);
                    g.DrawLines(pen, new[] { new PointF(x + s * 0.4f, cy - s * 0.4f), new PointF(x, cy), new PointF(x + s * 0.4f, cy + s * 0.4f) });
                    break;
                case "full":
                    // four corners: go big
                    float k = s * 0.35f;
                    g.DrawLines(pen, new[] { new PointF(x, cy - s * 0.5f + k), new PointF(x, cy - s * 0.5f), new PointF(x + k, cy - s * 0.5f) });
                    g.DrawLines(pen, new[] { new PointF(x + s - k, cy - s * 0.5f), new PointF(x + s, cy - s * 0.5f), new PointF(x + s, cy - s * 0.5f + k) });
                    g.DrawLines(pen, new[] { new PointF(x, cy + s * 0.5f - k), new PointF(x, cy + s * 0.5f), new PointF(x + k, cy + s * 0.5f) });
                    g.DrawLines(pen, new[] { new PointF(x + s - k, cy + s * 0.5f), new PointF(x + s, cy + s * 0.5f), new PointF(x + s, cy + s * 0.5f - k) });
                    break;
                case "pulse":
                    // a heartbeat line: "active right now"
                    g.DrawLines(pen, new[] { new PointF(x - s * 0.05f, cy), new PointF(x + s * 0.25f, cy), new PointF(x + s * 0.4f, cy - s * 0.45f), new PointF(x + s * 0.6f, cy + s * 0.45f), new PointF(x + s * 0.75f, cy), new PointF(x + s * 1.05f, cy) });
                    break;
                case "menu":
                    for (int i = -1; i <= 1; i++) g.FillEllipse(Theme.Brush(c), x + s * 0.5f - s * 0.12f + i * s * 0.36f, cy - s * 0.12f, s * 0.24f, s * 0.24f);
                    break;
            }
        }
    }

    /// <summary>Panel with a dark rounded background, border and small caps title.</summary>
    internal sealed class Card : Panel
    {
        string _title;
        public string Subtitle;
        public Color TitleColor = Theme.TextDim;
        string _action;
        RectangleF _actionRect;
        public Rectangle ActionBounds { get { return Rectangle.Round(_actionRect); } }
        /// <summary>"x" (clear something) or "filter" (opens a filter menu).</summary>
        public string ActionGlyph = "x";
        bool _actionHover;
        public event EventHandler ActionClicked;

        /// <summary>Optional clickable link at the right of the title bar (null hides it).</summary>
        public string ActionText
        {
            get { return _action; }
            set { if (_action != value) { _action = value; Invalidate(new Rectangle(0, 0, Width, Theme.S(34))); } }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = _action != null && _actionRect.Contains(e.Location);
            if (h != _actionHover) { _actionHover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(new Rectangle(0, 0, Width, Theme.S(34))); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { if (_actionHover) { _actionHover = false; Cursor = Cursors.Default; Invalidate(); } base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_action != null && _actionRect.Contains(e.Location)) { var h = ActionClicked; if (h != null) h(this, EventArgs.Empty); }
            base.OnMouseClick(e);
        }

        public Card(string title)
        {
            _title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Padding = new Padding(Theme.S(1), Theme.S(34), Theme.S(1), Theme.S(8));
        }

        public string Title { get { return _title; } set { if (_title != value) { _title = value; Invalidate(); } } }

        public void SetSubtitle(string s) { if (Subtitle != s) { Subtitle = s; Invalidate(new Rectangle(0, 0, Width, Theme.S(34))); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            Theme.Quality(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, Theme.Panel, r, Theme.F(10));
            Theme.DrawRound(g, Theme.Border, 1f, r, Theme.F(10));
            float x = Theme.F(14);
            float actionW = 0;
            if (_action != null)
            {
                actionW = Theme.W(g, _action, Theme.UiSmallBold) + Theme.F(30);
                _actionRect = new RectangleF(Width - actionW - Theme.F(10), Theme.F(5), actionW, Theme.F(24));
                Theme.FillRound(g, _actionHover ? Theme.A(Theme.Accent, 60) : Theme.A(Theme.Accent, 28), _actionRect, Theme.F(6));
                Theme.DrawRound(g, Theme.A(Theme.Accent, 140), 1f, _actionRect, Theme.F(6));
                var xp = Theme.Pen(Theme.Accent, Theme.F(1.6f));
                float cx = _actionRect.X + Theme.F(12), cy = _actionRect.Y + _actionRect.Height / 2;
                if (ActionGlyph == "filter")
                {
                    g.DrawLine(xp, cx - Theme.F(5), cy - Theme.F(3.5f), cx + Theme.F(5), cy - Theme.F(3.5f));
                    g.DrawLine(xp, cx - Theme.F(3), cy, cx + Theme.F(3), cy);
                    g.DrawLine(xp, cx - Theme.F(1), cy + Theme.F(3.5f), cx + Theme.F(1), cy + Theme.F(3.5f));
                }
                else
                {
                    g.DrawLine(xp, cx - Theme.F(3.5f), cy - Theme.F(3.5f), cx + Theme.F(3.5f), cy + Theme.F(3.5f));
                    g.DrawLine(xp, cx - Theme.F(3.5f), cy + Theme.F(3.5f), cx + Theme.F(3.5f), cy - Theme.F(3.5f));
                }
                g.DrawString(_action, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(_actionRect.X + Theme.F(22), _actionRect.Y, actionW - Theme.F(24), _actionRect.Height), Theme.LeftMid);
                actionW += Theme.F(16);
            }
            var titleRect = new RectangleF(x, Theme.F(10), Width - x * 2 - actionW, Theme.F(18));
            g.DrawString(_title, Theme.TinyBold, Theme.Brush(TitleColor), titleRect, Theme.Left);
            if (!string.IsNullOrEmpty(Subtitle))
            {
                float tw = g.MeasureString(_title, Theme.TinyBold).Width;
                g.DrawString(Subtitle, Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(x + tw + Theme.F(6), Theme.F(10), Math.Max(0, Width - x * 2 - tw - Theme.F(6) - actionW), Theme.F(18)), Theme.Left);
            }
        }
    }
}
