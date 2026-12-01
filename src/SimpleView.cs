using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>What a tab shows in Basic mode: one plain verdict, a few plain rows, and the obvious buttons.</summary>
    internal sealed class SimplePage
    {
        public string Area = "", Headline = "", Detail = "";
        public int Level = -1;   // -1 off / not checked, 0 good, 1 worth a look, 2 problem
        public readonly List<SimpleAction> Actions = new List<SimpleAction>();
        public readonly List<SimpleSection> Sections = new List<SimpleSection>();
        /// <summary>One line under the buttons, e.g. what "Show full details" adds.</summary>
        public string Hint;

        public SimpleSection Section(string heading, string empty = null)
        {
            var s = new SimpleSection { Heading = heading, Empty = empty };
            Sections.Add(s);
            return s;
        }
    }

    internal sealed class SimpleSection
    {
        public string Heading, Empty, Note;
        public readonly List<SimpleRow> Rows = new List<SimpleRow>();
        public SimpleRow Add(string label, string value = null, string sub = null, int level = -2)
        {
            var r = new SimpleRow { Label = label, Value = value, Sub = sub, Level = level };
            Rows.Add(r);
            return r;
        }
    }

    internal sealed class SimpleRow
    {
        public string Label, Value, Sub;
        /// <summary>-2 no dot, -1 grey, 0 good, 1 worth a look, 2 problem.</summary>
        public int Level = -2;
        public Color? Dot;
        public string Button;
        public Action Click;
        public Color ButtonColor = Theme.Accent;
    }

    internal sealed class SimpleAction
    {
        public string Text, Glyph;
        public Action Run;
        public bool Primary;
    }

    /// <summary>Draws a <see cref="SimplePage"/>: centred column, big verdict, buttons, then the plain sections. Scrolls with the wheel.</summary>
    internal sealed class SimpleView : Control
    {
        SimplePage _page = new SimplePage();
        string _actionSig;
        readonly List<FlatButton> _buttons = new List<FlatButton>();
        readonly FlatButton _details = new FlatButton("Show Full Details") { Glyph = "menu" };
        readonly List<KeyValuePair<RectangleF, SimpleRow>> _rowButtons = new List<KeyValuePair<RectangleF, SimpleRow>>();
        int _scroll, _contentH;
        PointF _hover = new PointF(-1, -1);
        /// <summary>"Show full details": the tab's Advanced view.</summary>
        public event Action DetailsClicked;

        public SimpleView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            _details.BackColor = Theme.Bg;
            _details.Click += (s, e) => DetailsClicked?.Invoke();
            Controls.Add(_details);
        }

        public static Color LevelColor(int level)
        {
            return level == 2 ? Theme.Bad : level == 1 ? Theme.Warn : level == 0 ? Theme.Good : Theme.TextFaint;
        }

        public void Set(SimplePage p)
        {
            _page = p ?? new SimplePage();
            string sig = string.Join("|", _page.Actions.Select(a => a.Text + (a.Primary ? "*" : "")));
            if (sig != _actionSig)
            {
                _actionSig = sig;
                var old = _buttons.ToList();
                _buttons.Clear();
                foreach (var b in old) { Controls.Remove(b); b.Dispose(); }
                foreach (var a in _page.Actions)
                {
                    var act = a;
                    var b = new FlatButton(a.Text) { Glyph = a.Glyph ?? (a.Primary ? "dot" : null), On = a.Primary, BackColor = Theme.Bg, Height = Theme.S(34) };
                    b.Width = b.PreferredWidth() + Theme.S(10);
                    b.Click += (s, e) => { var cur = ((Control)s).Tag as SimpleAction; try { cur?.Run?.Invoke(); } catch (Exception ex) { Log.Write("Simple view action: " + ex.Message); } };
                    _buttons.Add(b);
                    Controls.Add(b);
                }
            }
            // keep the button handlers pointing at the latest actions
            for (int i = 0; i < _buttons.Count && i < _page.Actions.Count; i++) _buttons[i].Tag = _page.Actions[i];
            LayoutButtons();
            Invalidate();
        }

        RectangleF Column()
        {
            float w = Math.Min(Width - Theme.F(48), Theme.F(1040));
            return new RectangleF((Width - w) / 2f, Theme.F(18), w, Height);
        }

        float HeadBottom;   // y (unscrolled) where the buttons go

        void LayoutButtons()
        {
            var col = Column();
            _details.Width = _details.PreferredWidth() + Theme.S(6);
            _details.Location = new Point((int)(col.Right - _details.Width), (int)col.Y + Theme.S(2) - _scroll);
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp)) HeadBottom = MeasureHead(g, col);
            int x = (int)col.X, y = (int)HeadBottom + Theme.S(4) - _scroll;
            foreach (var b in _buttons)
            {
                if (x + b.Width > col.Right && x > col.X) { x = (int)col.X; y += b.Height + Theme.S(8); }
                b.Location = new Point(x, y);
                x += b.Width + Theme.S(8);
            }
        }

        float MeasureHead(Graphics g, RectangleF col)
        {
            float y = col.Y + Theme.F(38);
            float w = col.Width - Theme.F(30);
            y += g.MeasureString(_page.Headline ?? "", Theme.Hero, (int)w).Height + Theme.F(4);
            if (!string.IsNullOrEmpty(_page.Detail)) y += g.MeasureString(_page.Detail, Theme.Ui, (int)w).Height + Theme.F(10);
            return y + Theme.F(6);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutButtons(); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int max = Math.Max(0, _contentH - Height);
            int s = Math.Max(0, Math.Min(max, _scroll - e.Delta / 120 * Theme.S(60)));
            if (s != _scroll) { _scroll = s; LayoutButtons(); Invalidate(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hover = e.Location;
            bool over = _rowButtons.Any(h => h.Key.Contains(e.Location));
            Cursor = over ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = new PointF(-1, -1); Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            Focus();
            foreach (var h in _rowButtons)
                if (h.Key.Contains(e.Location) && h.Value.Click != null)
                {
                    try { h.Value.Click(); } catch (Exception ex) { Log.Write("Simple view row: " + ex.Message); }
                    return;
                }
        }

        /// <summary>
        /// Width the text really takes when drawn into a box (DrawString pads it; the tight typographic measure doesn't,
        /// which cut "87 MB used" to "87 MB us…" on Windows).
        /// </summary>
        static float FullW(Graphics g, string s, Font f) { return g.MeasureString(s ?? "", f).Width + Theme.F(2); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Scenes.On) Scenes.Backdrop(g, this); else g.Clear(BackColor);
            Theme.Quality(g);
            _rowButtons.Clear();
            var col = Column();
            float off = -_scroll;

            // ---- verdict
            var lc = LevelColor(_page.Level);
            float y = col.Y + off;
            float dot = Theme.F(12);
            g.FillEllipse(Theme.Brush(lc), col.X, y + Theme.F(4), dot, dot);
            g.DrawString((_page.Area ?? "").ToUpperInvariant(), Theme.Label, Theme.Brush(Theme.TextDim), col.X + dot + Theme.F(10), y);
            y += Theme.F(38);
            float w = col.Width - Theme.F(30);
            var hs = g.MeasureString(_page.Headline ?? "", Theme.Hero, (int)w);
            g.DrawString(_page.Headline ?? "", Theme.Hero, Theme.Brush(_page.Level >= 1 ? lc : Theme.Text), new RectangleF(col.X, y, w, hs.Height + 2));
            y += hs.Height + Theme.F(4);
            if (!string.IsNullOrEmpty(_page.Detail))
            {
                var ds = g.MeasureString(_page.Detail, Theme.Ui, (int)w);
                g.DrawString(_page.Detail, Theme.Ui, Theme.Brush(Theme.TextDim), new RectangleF(col.X, y, w, ds.Height + 2));
                y += ds.Height + Theme.F(10);
            }
            y += Theme.F(6);
            if (_buttons.Count > 0) y = _buttons.Max(b => b.Bottom) + Theme.F(10);
            if (!string.IsNullOrEmpty(_page.Hint))
            {
                var ts = g.MeasureString(_page.Hint, Theme.UiSmall, (int)col.Width);
                g.DrawString(_page.Hint, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(col.X, y, col.Width, ts.Height + 2));
                y += ts.Height + Theme.F(6);
            }
            y += Theme.F(12);

            // ---- sections
            foreach (var sec in _page.Sections)
            {
                g.DrawString((sec.Heading ?? "").ToUpperInvariant(), Theme.TinyBold, Theme.Brush(Theme.TextDim), col.X + Theme.F(2), y);
                y += Theme.F(20);
                if (!string.IsNullOrEmpty(sec.Note))
                {
                    var ns = g.MeasureString(sec.Note, Theme.UiSmall, (int)col.Width);
                    g.DrawString(sec.Note, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(col.X + Theme.F(2), y, col.Width, ns.Height + 2));
                    y += ns.Height + Theme.F(6);
                }
                if (sec.Rows.Count == 0)
                {
                    if (!string.IsNullOrEmpty(sec.Empty)) { g.DrawString(sec.Empty, Theme.UiSmall, Theme.Brush(Theme.TextFaint), col.X + Theme.F(2), y); y += Theme.F(26); }
                    y += Theme.F(14);
                    continue;
                }
                float rowBase = Theme.F(sec.Rows.Any(r => !string.IsNullOrEmpty(r.Sub)) ? 58 : 44);
                // rows with only a label (steps, notes) wrap onto more lines when they're long
                bool anyDot = sec.Rows.Any(r => r.Level > -2 || r.Dot.HasValue);
                Func<SimpleRow, float> availOf = r => col.Width - Theme.F(anyDot ? 70 : 50) - (string.IsNullOrEmpty(r.Button) ? 0 : FullW(g, r.Button, Theme.UiSmallBold) + Theme.F(40))
                                  - (string.IsNullOrEmpty(r.Value) ? 0 : Math.Min(FullW(g, r.Value, Theme.UiBold) + Theme.F(18), col.Width * 0.4f));
                var heights = sec.Rows.Select(r =>
                {
                    float avail = Math.Max(40, availOf(r));
                    if (!string.IsNullOrEmpty(r.Sub))
                    {
                        float sh = Math.Min(g.MeasureString(r.Sub, Theme.UiSmall, (int)avail).Height, Theme.UiSmall.GetHeight(g) * 3 + 1);
                        return Math.Max(rowBase, Theme.F(31) + sh + Theme.F(10));
                    }
                    float h = g.MeasureString(r.Label ?? "", Theme.Ui, (int)avail).Height;
                    return Math.Max(rowBase, h + Theme.F(22));
                }).ToList();
                var card = new RectangleF(col.X, y, col.Width, heights.Sum() + Theme.F(4));
                Theme.FillRound(g, Scenes.Fill(Theme.Panel), card, Theme.F(10));
                Theme.DrawRound(g, Theme.A(Theme.Border, 200), 1f, card, Theme.F(10));
                y += Theme.F(2);
                for (int i = 0; i < sec.Rows.Count; i++)
                {
                    var r = sec.Rows[i];
                    float rowH0 = heights[i];
                    var rr = new RectangleF(col.X, y, col.Width, rowH0);
                    if (i > 0) g.DrawLine(Theme.Pen(Theme.A(Theme.Border, 150), 1), rr.X + Theme.F(16), rr.Y, rr.Right - Theme.F(16), rr.Y);
                    float x = rr.X + Theme.F(18);
                    if (r.Level > -2 || r.Dot.HasValue)
                        g.FillEllipse(Theme.Brush(r.Dot ?? LevelColor(r.Level)), x, rr.Y + (string.IsNullOrEmpty(r.Sub) ? rowH0 / 2 - Theme.F(4) : Theme.F(15)), Theme.F(8), Theme.F(8));
                    if (anyDot) x += Theme.F(20);
                    // right side: button, then value
                    float right = rr.Right - Theme.F(16);
                    if (!string.IsNullOrEmpty(r.Button))
                    {
                        float bw = FullW(g, r.Button, Theme.UiSmallBold) + Theme.F(26);
                        var br = new RectangleF(right - bw, rr.Y + (string.IsNullOrEmpty(r.Sub) ? (rowH0 - Theme.F(30)) / 2 : Theme.F(10)), bw, Theme.F(30));
                        bool hov = br.Contains(_hover);
                        Theme.FillRound(g, Theme.Mix(hov ? Theme.PanelAlt : Theme.PanelHover, r.ButtonColor, 0.16f), br, Theme.F(6));
                        Theme.DrawRound(g, Theme.A(r.ButtonColor, hov ? 230 : 150), 1f, br, Theme.F(6));
                        g.DrawString(r.Button, Theme.UiSmallBold, Theme.Brush(Theme.Text), br, Theme.CenterMid);
                        _rowButtons.Add(new KeyValuePair<RectangleF, SimpleRow>(br, r));
                        right = br.X - Theme.F(14);
                    }
                    float valW = 0;
                    if (!string.IsNullOrEmpty(r.Value))
                    {
                        valW = Math.Min(FullW(g, r.Value, Theme.UiBold) + Theme.F(4), col.Width * 0.4f);
                        g.DrawString(r.Value, Theme.UiBold, Theme.Brush(r.Level >= 1 ? LevelColor(r.Level) : Theme.Text), new RectangleF(right - valW, rr.Y, valW, string.IsNullOrEmpty(r.Sub) ? rowH0 : Theme.F(40)), Theme.RightMid);
                        right -= valW + Theme.F(14);
                    }
                    float tw = Math.Max(Theme.F(40), right - x);
                    if (string.IsNullOrEmpty(r.Sub))
                        using (var wrap = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord })
                            g.DrawString(r.Label ?? "", Theme.Ui, Theme.Brush(Theme.Text), new RectangleF(x, rr.Y, tw, rowH0), wrap);
                    else
                    {
                        g.DrawString(Theme.FitParts(g, r.Label ?? "", Theme.UiBold, tw), Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(x, rr.Y + Theme.F(9), tw, Theme.F(20)), Theme.Left);
                        using (var wrap = new StringFormat { Trimming = StringTrimming.EllipsisWord })
                            g.DrawString(r.Sub, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, rr.Y + Theme.F(31), tw, rowH0 - Theme.F(36)), wrap);
                    }
                    y += rowH0;
                }
                y = card.Bottom + Theme.F(22);
            }
            _contentH = (int)(y - off + Theme.F(20));
            if (_contentH > Height)
            {
                float th = Math.Max(Theme.F(30), Height * (float)Height / _contentH);
                float ty = (Height - th) * _scroll / Math.Max(1, _contentH - Height);
                Theme.FillRound(g, Theme.A(Theme.TextFaint, 120), new RectangleF(Width - Theme.F(8), ty, Theme.F(5), th), Theme.F(2));
            }
        }
    }
}
