using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// Opens from DOWNLOAD in the top bar: what's downloading right now, how fast, and mostly from whom. Live, one line per
    /// app, nothing else. "Why is it slow?" leads to the download check.
    /// </summary>
    internal sealed class DownloadsPopup : Form
    {
        readonly Func<Snapshot> _snap;
        readonly Timer _timer = new Timer { Interval = 1000 };
        readonly FlatButton _why = new FlatButton("Why Is It Slow?") { Glyph = "dot" };
        // per server: bytes received at the last refresh, to tell where each app's download is coming from right now
        readonly Dictionary<string, long> _lastRecv = new Dictionary<string, long>();
        readonly Dictionary<string, double> _smooth = new Dictionary<string, double>();
        List<Row> _rows = new List<Row>();
        double _total;
        bool _primed;
        public event Action WhyClicked;
        public event Action<string> AppClicked;
        readonly List<KeyValuePair<RectangleF, string>> _hits = new List<KeyValuePair<RectangleF, string>>();
        int _hover = -1;

        const int MaxRows = 8;
        const double MinRate = 2000;   // below 2 KB/s is chatter, not a download

        sealed class Row { public string Key, Name, From; public double Rate; }

        public DownloadsPopup(Func<Snapshot> snap)
        {
            _snap = snap;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Border;
            DoubleBuffered = true;
            KeyPreview = true;
            Width = Theme.S(440);
            _why.BackColor = Theme.PanelAlt;
            _why.Click += (s, e) => { Close(); WhyClicked?.Invoke(); };
            Controls.Add(_why);
            _timer.Tick += (s, e) => Refresh2();
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            Deactivate += (s, e) => Close();
            FormClosed += (s, e) => { _timer.Stop(); _timer.Dispose(); };
            Refresh2();
            _timer.Start();
        }

        /// <summary>Shows it under the point the user clicked, kept on screen.</summary>
        public void ShowAt(IWin32Window owner, Point screen)
        {
            var wa = Screen.FromPoint(screen).WorkingArea;
            int x = Math.Max(wa.Left + 8, Math.Min(screen.X - Width / 2, wa.Right - Width - 8));
            Location = new Point(x, Math.Min(screen.Y + Theme.S(18), wa.Bottom - Height - 8));
            Show(owner);
        }

        void Refresh2()
        {
            Snapshot snap;
            try { snap = _snap(); } catch { return; }
            if (snap == null) return;
            var rows = new List<Row>();
            foreach (var av in snap.Apps)
            {
                // where this app's data is coming from since the last second (by company, falling back to the server name)
                string from = null; long best = 0;
                foreach (var d in av.Dests.Values)
                {
                    long was;
                    _lastRecv.TryGetValue(d.Key, out was);
                    long got = _primed ? d.Recv - was : 0;
                    _lastRecv[d.Key] = d.Recv;
                    if (got > best) { best = got; from = !string.IsNullOrEmpty(d.Class.Company) && d.Class.Company != "Unknown" ? d.Class.Company : d.Display; }
                }
                double sm, r = av.DownRate;
                _smooth[av.App.Key] = sm = _smooth.TryGetValue(av.App.Key, out sm) ? sm * 0.4 + r * 0.6 : r;
                if (sm < MinRate) continue;
                rows.Add(new Row { Key = av.App.Key, Name = av.App.Name, Rate = sm, From = from });
            }
            _primed = true;
            // keep the "from" line steady: only replace it when there's a new answer
            foreach (var row in rows)
            {
                var old = _rows.FirstOrDefault(o => o.Key == row.Key);
                if (row.From == null && old != null) row.From = old.From;
            }
            _rows = rows.OrderByDescending(x => x.Rate).ToList();
            _total = _rows.Sum(x => x.Rate);
            int n = Math.Min(MaxRows, _rows.Count);
            int h = Theme.S(64) + (n == 0 ? Theme.S(54) : n * Theme.S(52)) + (_rows.Count > MaxRows ? Theme.S(24) : 0) + Theme.S(56);
            if (Height != h)
            {
                int bottom = Top + h;
                var wa = Screen.FromControl(this).WorkingArea;
                Height = h;
                if (bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - h - 8);
            }
            _why.Width = _why.PreferredWidth() + Theme.S(6);
            _why.Location = new Point(Width - _why.Width - Theme.S(14), Height - _why.Height - Theme.S(12));
            Invalidate();
        }

        static string RateText(double b)
        {
            if (b < 1e6) return (b / 1e3).ToString("0") + " KB/s";
            return (b / 1e6).ToString(b < 1e7 ? "0.0" : "0") + " MB/s";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Quality(g);
            g.Clear(Theme.Border);
            g.FillRectangle(Theme.Brush(Theme.PanelAlt), 1, 1, Width - 2, Height - 2);
            _hits.Clear();
            float pad = Theme.F(18), y = Theme.F(16);
            g.DrawString("DOWNLOADING NOW", Theme.Label, Theme.Brush(Theme.TextDim), pad, y + Theme.F(3));
            string tot = RateText(_total);
            var tsz = g.MeasureString(tot, Theme.Title);
            g.DrawString(tot, Theme.Title, Theme.Brush(_total >= 1e6 ? Theme.Accent : Theme.Text), Width - pad - tsz.Width, y - Theme.F(4));
            y = Theme.F(64);
            if (_rows.Count == 0)
            {
                g.DrawString("Nothing is downloading right now.", Theme.Ui, Theme.Brush(Theme.TextDim), pad, y + Theme.F(12));
                return;
            }
            float rowH = Theme.F(52);
            double max = _rows[0].Rate;
            for (int i = 0; i < Math.Min(MaxRows, _rows.Count); i++)
            {
                var r = _rows[i];
                var rr = new RectangleF(Theme.F(6), y, Width - Theme.F(12), rowH);
                if (i == _hover) Theme.FillRound(g, Theme.PanelHover, rr, Theme.F(8));
                _hits.Add(new KeyValuePair<RectangleF, string>(rr, r.Key));
                string rate = RateText(r.Rate);
                float rw = Theme.W(g, rate, Theme.UiBold);
                float nameW = Width - pad * 2 - rw - Theme.F(16);
                g.DrawString(Theme.FitParts(g, r.Name, Theme.UiBold, nameW), Theme.UiBold, Theme.Brush(Theme.Text), pad, y + Theme.F(7));
                g.DrawString(rate, Theme.UiBold, Theme.Brush(Theme.Text), Width - pad - rw, y + Theme.F(7));
                if (!string.IsNullOrEmpty(r.From))
                    g.DrawString(Theme.FitParts(g, "from " + r.From, Theme.UiSmall, nameW), Theme.UiSmall, Theme.Brush(Theme.TextDim), pad, y + Theme.F(28));
                // share of the fastest one, as a thin bar along the bottom of the row
                float bw = (float)((Width - pad * 2) * Math.Max(0.02, r.Rate / max));
                var track = new RectangleF(pad, y + rowH - Theme.F(5), Width - pad * 2, Theme.F(3));
                Theme.FillRound(g, Theme.A(Theme.Border, 160), track, Theme.F(1.5f));
                Theme.FillRound(g, Theme.Accent, new RectangleF(track.X, track.Y, bw, track.Height), Theme.F(1.5f));
                y += rowH;
            }
            if (_rows.Count > MaxRows)
                g.DrawString("+" + (_rows.Count - MaxRows) + " more, each under " + RateText(_rows[MaxRows - 1].Rate), Theme.UiSmall, Theme.Brush(Theme.TextFaint), pad, y + Theme.F(4));
            g.DrawString("Click an app to see it on the map", Theme.UiSmall, Theme.Brush(Theme.TextFaint), pad, Height - Theme.F(36));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = _hits.FindIndex(kv => kv.Key.Contains(e.Location));
            if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            foreach (var kv in _hits)
                if (kv.Key.Contains(e.Location)) { string k = kv.Value; Close(); AppClicked?.Invoke(k); return; }
        }
    }
}
