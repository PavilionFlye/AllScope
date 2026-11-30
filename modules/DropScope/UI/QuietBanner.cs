using System;
using System.Drawing;
using System.Windows.Forms;
using LS = AllScope;

namespace DropScope.UI
{
    /// <summary>A one-message strip above the live graph: a hop that stopped answering pings, or one that was found at a new address.</summary>
    internal sealed class QuietBanner : Panel
    {
        public event Action FindClicked, HideClicked;
        public string Key { get; private set; }
        private string _title = "", _body = "";
        private Color _color = LS.Theme.Warn;
        private readonly LS.FlatButton _find = new LS.FlatButton("Find it again") { Glyph = "dot" };
        private readonly LS.FlatButton _hide = new LS.FlatButton("Hide");

        public QuietBanner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = LS.Theme.Panel;
            _find.Click += (s, e) => FindClicked?.Invoke();
            _hide.Click += (s, e) => HideClicked?.Invoke();
            Controls.Add(_find); Controls.Add(_hide);
            Height = LS.Theme.S(70);
        }

        public void Show(string title, string body, Color color, string findText, string key, bool canHide)
        {
            bool same = Visible && Key == key && _title == title && _body == body && _color == color;
            Key = key; _title = title; _body = body; _color = color;
            _find.Visible = findText != null;
            if (findText != null) _find.Text = findText;
            _hide.Text = canHide ? "Hide" : "OK";
            if (!Visible) Visible = true;
            if (!same) { Relayout(); Invalidate(); }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        private int TextRight { get { return Width - LS.Theme.S(16) - (_find.Visible ? _find.Width + LS.Theme.S(8) : 0) - _hide.Width; } }

        private static Graphics _measure;

        private void Relayout()
        {
            _hide.Width = _hide.PreferredWidth();
            _find.Width = _find.PreferredWidth();
            int pad = LS.Theme.S(8);
            int textW = Math.Max(LS.Theme.S(120), TextRight - LS.Theme.S(30));
            int h;
            if (_measure == null) _measure = Graphics.FromImage(new Bitmap(1, 1));
            var g = _measure;
            {
                h = (int)Math.Ceiling(g.MeasureString(_title, LS.Theme.UiBold, textW).Height + g.MeasureString(_body, LS.Theme.UiSmall, textW).Height) + LS.Theme.S(26);
            }
            h = Math.Max(LS.Theme.S(56), h);
            if (Height != h) Height = h;
            int cy = (Height - pad) / 2 - _hide.Height / 2 + LS.Theme.S(2);
            _hide.Location = new Point(Width - LS.Theme.S(12) - _hide.Width, cy);
            _find.Location = new Point(_hide.Left - LS.Theme.S(8) - _find.Width, cy);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(LS.Theme.Panel);
            LS.Theme.Quality(g);
            var r = new RectangleF(0.5f, LS.Theme.F(2), Width - 1.5f, Height - LS.Theme.F(10));
            LS.Theme.FillRound(g, LS.Theme.Mix(LS.Theme.PanelAlt, _color, 0.10f), r, LS.Theme.F(8));
            LS.Theme.DrawRound(g, LS.Theme.A(_color, 150), 1f, r, LS.Theme.F(8));
            using (var b = new SolidBrush(_color)) g.FillRectangle(b, r.Left + LS.Theme.F(1), r.Top + LS.Theme.F(8), LS.Theme.F(4), r.Height - LS.Theme.F(16));
            float x = LS.Theme.F(18), w = TextRight - x - LS.Theme.F(12);
            float y = r.Top + LS.Theme.F(8);
            y += LS.Theme.DrawWrapped(g, _title, LS.Theme.UiBold, LS.Theme.Text, new RectangleF(x, y, w, 200));
            LS.Theme.DrawWrapped(g, _body, LS.Theme.UiSmall, LS.Theme.TextDim, new RectangleF(x, y + LS.Theme.F(2), w, 400));
        }
    }
}
