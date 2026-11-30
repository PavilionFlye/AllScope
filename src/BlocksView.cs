using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>One line in the Blocks &amp; changes tab: a section heading, a note, or something that can be undone.</summary>
    internal sealed class ChangeItem
    {
        public bool IsHeader, IsNote;
        public string Title = "", Line2, Line3, Right, Right2;
        public Color Dot = Color.Empty, RightColor = Color.Empty;
        public bool Faded;
        public string Button, Button2, Button3;
        public Color ButtonColor = Color.Empty;
        public Action Click, Click2, Click3;
        /// <summary>Optional colour for the size/right text and the row's left edge accent.</summary>
        public Color Accent = Color.Empty;
        /// <summary>Which column it goes in when the window is wide: 0 = left, 1 = right.</summary>
        public int Column;

        public static ChangeItem Header(string title, string sub, int column) { return new ChangeItem { IsHeader = true, Title = title, Line2 = sub, Column = column }; }
        public static ChangeItem Note(string text, int column) { return new ChangeItem { IsNote = true, Title = text, Column = column }; }

        public string Sig() { return IsHeader + "|" + IsNote + "|" + Title + "|" + Line2 + "|" + Line3 + "|" + Right + "|" + Right2 + "|" + Dot.ToArgb() + "|" + Faded + "|" + Button + "|" + Button2 + "|" + Button3 + "|" + Column; }
    }

    /// <summary>A painted, scrolling list of <see cref="ChangeItem"/>s with buttons on the rows.</summary>
    internal sealed class ChangeList : Control
    {
        List<ChangeItem> _items = new List<ChangeItem>();
        readonly List<KeyValuePair<RectangleF, Action>> _hits = new List<KeyValuePair<RectangleF, Action>>();
        RectangleF _hover = RectangleF.Empty;
        int _scroll, _content;
        bool _dragThumb; int _dragStartY, _dragStartScroll;

        public ChangeList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Panel;
        }

        public void SetItems(List<ChangeItem> items) { _items = items; _heights.Clear(); ClampScroll(); Invalidate(); }

        // ---- layout: long text wraps (up to a few lines) and the row grows to fit, instead of being cut off
        static readonly Bitmap _mbmp = new Bitmap(1, 1);
        static readonly Graphics _mg = Graphics.FromImage(_mbmp);
        readonly Dictionary<ChangeItem, KeyValuePair<int, int>> _heights = new Dictionary<ChangeItem, KeyValuePair<int, int>>();
        static readonly StringFormat Wrap = new StringFormat { Trimming = StringTrimming.EllipsisWord };
        static readonly StringFormat OneLine = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
        const int MaxLine2Lines = 3;

        float RowWidth { get { return Math.Max(Theme.F(120), Width - Theme.F(18)); } }

        /// <summary>Height of text wrapped to <paramref name="w"/>, capped at <paramref name="maxLines"/> lines.</summary>
        static float WrapHeight(string text, Font f, float w, int maxLines)
        {
            if (string.IsNullOrEmpty(text) || w < 10) return 0;
            float line = f.GetHeight(_mg);
            float h = _mg.MeasureString(text, f, (int)w, Wrap).Height;
            return Math.Min(h, line * maxLines + 1);
        }

        /// <summary>How wide the text column of a normal row is (row minus dot, buttons and the right-hand column).</summary>
        float TextWidth(ChangeItem it, float rowW)
        {
            float x = Theme.F(4) + Theme.F(14) + (it.Dot.IsEmpty ? 0 : Theme.F(18));
            float bx = Theme.F(4) + rowW - Theme.F(4) - Theme.F(10);
            foreach (var b in new[] { it.Click != null ? it.Button : null, it.Click2 != null ? it.Button2 : null, it.Click3 != null ? it.Button3 : null })
                if (b != null) bx -= Theme.W(_mg, b, Theme.UiSmallBold) + Theme.F(24) + Theme.F(8);
            float rw = 0;
            if (it.Right != null || it.Right2 != null)
            {
                rw = Math.Max(Theme.W(_mg, it.Right ?? "", Theme.UiSmall), Theme.W(_mg, it.Right2 ?? "", Theme.UiSmall)) + Theme.F(6);
                rw = Math.Min(rw, Math.Max(0, (bx - x) * 0.4f)) + Theme.F(12);
            }
            return Math.Max(0, bx - rw - x);
        }

        int HeightOf(ChangeItem it)
        {
            int w = (int)RowWidth;
            int key = w * 64 + (int)(Theme.UiSmall.Size * 4);   // width and text size (zoom) both change the wrap
            KeyValuePair<int, int> c;
            if (_heights.TryGetValue(it, out c) && c.Key == key) return c.Value;
            int h;
            if (it.IsHeader)
                h = Theme.S(34) + (it.Line2 != null ? (int)Math.Ceiling(WrapHeight(it.Line2, Theme.UiSmall, w - Theme.F(16), MaxLine2Lines)) + Theme.S(2) : 0);
            else if (it.IsNote)
                h = Math.Max(Theme.S(34), (int)Math.Ceiling(WrapHeight(it.Title, Theme.UiSmall, w - Theme.F(4) - Theme.F(20), 6)) + Theme.S(18));
            else
            {
                float tw = TextWidth(it, w);
                float l2 = it.Line2 != null ? WrapHeight(it.Line2, Theme.UiSmall, tw, MaxLine2Lines) : 0;
                h = Math.Max(Theme.S(it.Line3 != null ? 70 : it.Line2 != null ? 54 : 40), (int)Math.Ceiling(Theme.F(27) + l2 + (it.Line3 != null ? Theme.F(17) : 0) + Theme.F(12)));
            }
            _heights[it] = new KeyValuePair<int, int>(key, h);
            return h;
        }

        int ContentHeight() { int h = Theme.S(4); foreach (var it in _items) h += HeightOf(it); return h + Theme.S(12); }
        int MaxScroll { get { return Math.Max(0, _content - Height); } }
        void ClampScroll() { _content = ContentHeight(); _scroll = Math.Max(0, Math.Min(MaxScroll, _scroll)); }

        protected override void OnResize(EventArgs e) { ClampScroll(); base.OnResize(e); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { _heights.Clear(); base.OnDpiChangedAfterParent(e); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int old = _scroll;
            _scroll -= e.Delta * Theme.S(60) / 120;
            ClampScroll();
            if (old != _scroll) { Invalidate(); UpdateHover(PointToClient(Cursor.Position)); }
            base.OnMouseWheel(e);
        }

        protected override void OnMouseEnter(EventArgs e) { var f = FindForm(); if (f != null && Form.ActiveForm == f) Focus(); base.OnMouseEnter(e); }

        RectangleF ThumbRect()
        {
            if (MaxScroll <= 0) return RectangleF.Empty;
            float h = Math.Max(Theme.F(30), Height * (float)Height / _content);
            float y = (Height - h) * _scroll / MaxScroll;
            return new RectangleF(Width - Theme.F(8), y, Theme.F(6), h);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            var t = ThumbRect();
            if (!t.IsEmpty && e.X >= Width - Theme.S(12)) { _dragThumb = true; _dragStartY = e.Y; _dragStartScroll = _scroll; Capture = true; }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { if (_dragThumb) { _dragThumb = false; Capture = false; } base.OnMouseUp(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragThumb)
            {
                var t = ThumbRect();
                float track = Height - t.Height;
                if (track > 0) { _scroll = _dragStartScroll + (int)((e.Y - _dragStartY) * MaxScroll / track); ClampScroll(); Invalidate(); }
            }
            else UpdateHover(e.Location);
            base.OnMouseMove(e);
        }

        void UpdateHover(Point p)
        {
            var hit = _hits.Where(h => h.Key.Contains(p)).Select(h => h.Key).DefaultIfEmpty(RectangleF.Empty).Last();
            if (hit != _hover) { _hover = hit; Invalidate(); }
            Cursor = hit.IsEmpty ? Cursors.Default : Cursors.Hand;
        }

        protected override void OnMouseLeave(EventArgs e) { if (!_hover.IsEmpty) { _hover = RectangleF.Empty; Invalidate(); } base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !_dragThumb)
                for (int i = _hits.Count - 1; i >= 0; i--)
                    if (_hits[i].Key.Contains(e.Location)) { var a = _hits[i].Value; BeginInvoke(a); break; }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            _hits.Clear();
            _content = ContentHeight();
            float y = Theme.F(4) - _scroll;
            float left = Theme.F(4), right = Width - Theme.F(14);
            foreach (var it in _items)
            {
                int h = HeightOf(it);
                if (y + h >= 0 && y <= Height) DrawItem(g, it, new RectangleF(left, y, right - left, h));
                y += h;
            }
            var t = ThumbRect();
            if (!t.IsEmpty) Theme.FillRound(g, Theme.A(Theme.TextFaint, _dragThumb ? 200 : 120), t, Theme.F(3));
        }

        void DrawItem(Graphics g, ChangeItem it, RectangleF r)
        {
            if (it.IsHeader)
            {
                g.DrawString(it.Title, Theme.TinyBold, Theme.Brush(Theme.TextDim), new RectangleF(r.X + Theme.F(8), r.Y + Theme.F(14), r.Width, Theme.F(16)), Theme.Left);
                if (it.Line2 != null)
                    g.DrawString(it.Line2, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(r.X + Theme.F(8), r.Y + Theme.F(30), r.Width - Theme.F(8), r.Height - Theme.F(30)), Wrap);
                if (it.Button != null && it.Click != null) DrawButton(g, it.Button, it.ButtonColor, r.Right, r.Y + Theme.F(8), it.Click);
                return;
            }
            if (it.IsNote)
            {
                var nr = new RectangleF(r.X + Theme.F(4), r.Y + Theme.F(3), r.Width - Theme.F(4), r.Height - Theme.F(6));
                Theme.FillRound(g, Theme.PanelAlt, nr, Theme.F(6));
                using (var sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord })
                    g.DrawString(it.Title, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(nr.X + Theme.F(12), nr.Y + Theme.F(2), nr.Width - Theme.F(20), nr.Height - Theme.F(4)), sf);
                return;
            }
            var box = new RectangleF(r.X + Theme.F(4), r.Y + Theme.F(3), r.Width - Theme.F(4), r.Height - Theme.F(6));
            Theme.FillRound(g, Theme.PanelAlt, box, Theme.F(8));
            var textCol = it.Faded ? Theme.TextFaint : Theme.Text;
            float x = box.X + Theme.F(14);
            if (!it.Dot.IsEmpty)
            {
                g.FillEllipse(Theme.Brush(Theme.A(it.Dot, it.Faded ? 90 : 255)), x, box.Y + Theme.F(13), Theme.F(8), Theme.F(8));
                x += Theme.F(18);
            }
            // buttons on the right, then the date column, then the text gets whatever is left
            float bx = box.Right - Theme.F(10);
            if (it.Button != null && it.Click != null) bx = DrawButton(g, it.Button, it.ButtonColor, bx, box.Y + (box.Height - Theme.F(28)) / 2, it.Click) - Theme.F(8);
            if (it.Button2 != null && it.Click2 != null) bx = DrawButton(g, it.Button2, Color.Empty, bx, box.Y + (box.Height - Theme.F(28)) / 2, it.Click2) - Theme.F(8);
            if (it.Button3 != null && it.Click3 != null) bx = DrawButton(g, it.Button3, Color.Empty, bx, box.Y + (box.Height - Theme.F(28)) / 2, it.Click3) - Theme.F(8);
            if (!it.Accent.IsEmpty) using (var ab = new SolidBrush(it.Accent)) g.FillRectangle(ab, box.X, box.Y + Theme.F(6), Theme.F(3), box.Height - Theme.F(12));
            float rw = 0;
            if (it.Right != null || it.Right2 != null)
            {
                rw = Math.Max(Theme.W(g, it.Right ?? "", Theme.UiSmall), Theme.W(g, it.Right2 ?? "", Theme.UiSmall)) + Theme.F(6);
                rw = Math.Min(rw, Math.Max(0, (bx - x) * 0.4f));
                if (it.Right != null) g.DrawString(it.Right, Theme.UiSmall, Theme.Brush(it.RightColor.IsEmpty ? Theme.TextFaint : it.RightColor), new RectangleF(bx - rw, box.Y + Theme.F(9), rw, Theme.F(16)), Theme.Right);
                if (it.Right2 != null) g.DrawString(it.Right2, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(bx - rw, box.Y + Theme.F(27), rw, Theme.F(16)), Theme.Right);
                rw += Theme.F(12);
            }
            float tw = Math.Max(0, bx - rw - x);
            g.DrawString(it.Title, Theme.UiBold, Theme.Brush(textCol), new RectangleF(x, box.Y + Theme.F(7), tw, Theme.F(20)), OneLine);
            float l2h = it.Line2 != null ? WrapHeight(it.Line2, Theme.UiSmall, tw, MaxLine2Lines) : 0;
            if (it.Line2 != null) g.DrawString(it.Line2, Theme.UiSmall, Theme.Brush(it.Faded ? Theme.TextFaint : Theme.TextDim), new RectangleF(x, box.Y + Theme.F(27), tw, l2h + 1), Wrap);
            if (it.Line3 != null) g.DrawString(it.Line3, Theme.MonoSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, box.Y + Theme.F(27) + Math.Max(Theme.F(17), l2h + Theme.F(1)), tw, Theme.F(15)), Theme.Left);
        }

        /// <summary>Draws a pill button ending at <paramref name="right"/>; returns its left edge.</summary>
        float DrawButton(Graphics g, string text, Color color, float right, float y, Action click)
        {
            float w = Theme.W(g, text, Theme.UiSmallBold) + Theme.F(24);
            var b = new RectangleF(right - w, y, w, Theme.F(28));
            bool hov = Hover(b);
            var c = color.IsEmpty ? Theme.TextDim : color;
            Theme.FillRound(g, hov ? Theme.A(c, 60) : Theme.A(c, 22), b, Theme.F(6));
            Theme.DrawRound(g, Theme.A(c, hov ? 200 : 120), 1f, b, Theme.F(6));
            g.DrawString(text, Theme.UiSmallBold, Theme.Brush(Theme.Text), b, Theme.CenterMid);
            _hits.Add(new KeyValuePair<RectangleF, Action>(b, click));
            return b.X;
        }

        bool Hover(RectangleF r) { return !_hover.IsEmpty && Math.Abs(_hover.X - r.X) < 0.5f && Math.Abs(_hover.Y - r.Y) < 0.5f && Math.Abs(_hover.Width - r.Width) < 0.5f; }
    }

    /// <summary>
    /// The Blocks &amp; changes tab: every block AllScope put in place, the other changes it made
    /// (startup entries, Connection fixes) and the choices you made (hidden suggestions, apps counted as games),
    /// each with a way to undo it. Two columns when the window is wide.
    /// </summary>
    internal sealed class BlocksView : Control
    {
        readonly Card _card = new Card("BLOCKS & CHANGES");
        readonly ButtonRow _bar = new ButtonRow();
        readonly ChangeList _left = new ChangeList(), _right = new ChangeList(), _attempts = new ChangeList();
        public readonly PillTabs Pages = new PillTabs("Blocks & changes", "Stopped attempts") { Height = Theme.S(30) };
        readonly Panel _body = new Panel();
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly FlatButton RemoveAll = new FlatButton("Remove all blocks") { Glyph = "block" };
        public readonly FlatButton HostsFile = new FlatButton("Open hosts file folder") { Glyph = "doc" };
        public readonly FlatButton Firewall = new FlatButton("Where are they in Windows?") { Glyph = "shield" };
        List<ChangeItem> _items = new List<ChangeItem>();
        string _sig = "";

        public BlocksView()
        {
            BackColor = Theme.Bg;
            _card.Dock = DockStyle.Fill;
            _card.SetSubtitle("Everything AllScope changed on this PC, and how to undo it");
            _bar.Dock = DockStyle.Top;
            _bar.AddLeft(Pages);
            _bar.AddLeft(_status);
            Pages.SelectedChanged += (s, e) => LayoutColumns();
            _bar.AddRight(RemoveAll);
            _bar.AddRight(HostsFile);
            _bar.AddRight(Firewall);
            _body.Dock = DockStyle.Fill;
            _body.BackColor = Theme.Panel;
            _body.Padding = new Padding(Theme.S(10), Theme.S(2), Theme.S(6), Theme.S(4));
            _body.Controls.Add(_left);
            _body.Controls.Add(_right);
            _body.Controls.Add(_attempts);
            _body.Resize += (s, e) => LayoutColumns();
            _card.Controls.Add(_body);
            _card.Controls.Add(_bar);
            Controls.Add(_card);
        }

        public bool Wide { get { return _body.Width >= Theme.S(1180); } }

        void LayoutColumns()
        {
            var r = _body.DisplayRectangle;
            bool att = Pages.Selected == 1;
            _attempts.Visible = att;
            _left.Visible = !att;
            RemoveAll.Visible = HostsFile.Visible = Firewall.Visible = !att;
            _bar.Relayout();
            if (att) { _attempts.SetBounds(r.X, r.Y, r.Width, r.Height); _right.Visible = false; return; }
            if (Wide)
            {
                int gap = Theme.S(16), w = (r.Width - gap) / 2;
                _left.SetBounds(r.X, r.Y, w, r.Height);
                _right.SetBounds(r.X + w + gap, r.Y, r.Width - w - gap, r.Height);
                _right.Visible = true;
            }
            else
            {
                _left.SetBounds(r.X, r.Y, r.Width, r.Height);
                _right.Visible = false;
            }
            Distribute();
        }

        bool _wasWide;
        void Distribute()
        {
            bool wide = Wide;
            if (wide)
            {
                _left.SetItems(_items.Where(i => i.Column == 0).ToList());
                _right.SetItems(_items.Where(i => i.Column == 1).ToList());
            }
            else _left.SetItems(_items.ToList());
            _wasWide = wide;
        }

        public void SetAttempts(List<ChangeItem> items, int total)
        {
            _attempts.SetItems(items);
            string b = total > 0 ? total.ToString("N0") : null;
            if (!Pages.Badges.ContainsKey(1) || Pages.Badges[1] != b)
            {
                if (b == null) Pages.Badges.Remove(1); else { Pages.Badges[1] = b; Pages.BadgeColors[1] = Theme.Bad; }
                Pages.Invalidate(); _bar.Relayout();
            }
        }

        public void SetStatus(string text, Color color)
        {
            if (_status.Text != text) { _status.Text = text; _bar.Relayout(); }
            _status.ForeColor = color;
        }

        public void SetItems(List<ChangeItem> items)
        {
            string sig = string.Join("\n", items.Select(i => i.Sig()));
            if (sig == _sig && _wasWide == Wide) { _items = items; RebindActions(items); return; }
            _sig = sig;
            _items = items;
            Distribute();
        }

        // Same rows as before: keep the scroll position and just swap in the new click handlers.
        void RebindActions(List<ChangeItem> items) { Distribute(); }
    }
}

namespace AllScope
{
    /// <summary>
    /// A <see cref="ChangeList"/> that splits into two side-by-side lists (by <see cref="ChangeItem.Column"/>)
    /// when it's wide enough, and shows everything in one list otherwise.
    /// </summary>
    internal sealed class TwoColumnList : Control
    {
        readonly ChangeList _left = new ChangeList(), _right = new ChangeList();
        List<ChangeItem> _items = new List<ChangeItem>();
        public int WideAt = 1100;

        public TwoColumnList()
        {
            BackColor = Theme.Panel;
            Controls.Add(_left); Controls.Add(_right);
        }

        bool Wide { get { return Width >= Theme.S(WideAt) && _items.Any(i => i.Column == 1); } }

        public void SetItems(List<ChangeItem> items) { _items = items; Distribute(); }

        void Distribute()
        {
            if (Wide)
            {
                int gap = Theme.S(16), w = (Width - gap) / 2;
                _left.SetBounds(0, 0, w, Height);
                _right.SetBounds(w + gap, 0, Width - w - gap, Height);
                _right.Visible = true;
                _left.SetItems(_items.Where(i => i.Column == 0).ToList());
                _right.SetItems(_items.Where(i => i.Column == 1).ToList());
            }
            else
            {
                _left.SetBounds(0, 0, Width, Height);
                _right.Visible = false;
                _left.SetItems(_items);
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Distribute(); }
    }
}
