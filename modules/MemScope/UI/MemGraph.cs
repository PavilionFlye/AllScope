using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using MemScope.Core;

namespace MemScope.UI
{
    /// <summary>
    /// Memory timeline. System mode: RAM in use (area), committed memory (line), installed RAM, pressure/paging strip, your actions.
    /// Series mode: one app's private memory over time.
    /// </summary>
    internal sealed class MemGraph : Control
    {
        private const double GB = 1024.0 * 1024 * 1024;
        public string Caption = "";
        public string EmptyText = "No data yet.";
        public long SpanMs = 0;            // 0 = whole session

        private MemSession _s;
        private long[] _t = new long[0];
        private double[] _inUse = new double[0], _commit = new double[0], _avail = new double[0], _faults = new double[0];
        private bool[] _pressure = new bool[0];
        private long _total, _limit;
        private List<KeyValuePair<long, long>> _series;
        private string _seriesNote = "";
        private List<ActionMark> _marks = new List<ActionMark>();
        private long _from, _to;
        private int _hoverX = -1;
        private Rectangle _plot;
        private float S = 1f;
        private readonly Font _f = AllScope.Theme.Font(8.25f), _fb = AllScope.Theme.Font(8.5f, true), _fs = AllScope.Theme.Font(7.5f), _fc = AllScope.Theme.Font(9.5f, true);

        public MemGraph()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { using (var g = CreateGraphics()) S = Math.Max(1f, g.DpiX / 96f) * AllScope.Theme.TextScale; } catch { S = 1f; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _f.Dispose(); _fb.Dispose(); _fs.Dispose(); _fc.Dispose(); }
            base.Dispose(disposing);
        }

        public void SetSystem(MemSession s)
        {
            _s = s; _series = null;
            if (s == null) { _t = new long[0]; Invalidate(); return; }
            int n = s.Sys.Count;
            long last = n > 0 ? s.Sys[n - 1].TimeMs : 0;
            long from = SpanMs > 0 ? last - SpanMs : long.MinValue;
            var t = new List<long>(n); var iu = new List<double>(n); var cm = new List<double>(n); var av = new List<double>(n); var hf = new List<double>(n); var pr = new List<bool>(n);
            _total = 0; _limit = 0;
            for (int i = 0; i < n; i++)
            {
                var x = s.Sys[i];
                if (x.TimeMs < from) continue;
                t.Add(x.TimeMs); iu.Add(x.InUse); cm.Add(x.CommitUsed); av.Add(x.AvailPhys);
                hf.Add(float.IsNaN(x.HardFaultsPerSec) ? 0 : x.HardFaultsPerSec);
                pr.Add(x.TotalPhys > 0 && (x.AvailPct < 10 || x.AvailPhys < (1L << 30) || x.CommitPct > 90));
                _total = Math.Max(_total, x.TotalPhys); _limit = Math.Max(_limit, x.CommitLimit);
            }
            _t = t.ToArray(); _inUse = iu.ToArray(); _commit = cm.ToArray(); _avail = av.ToArray(); _faults = hf.ToArray(); _pressure = pr.ToArray();
            _marks = s.ActionsSnapshot();
            if (_t.Length > 0) { _from = _t[0]; _to = Math.Max(_t[_t.Length - 1], _from + 60000); }
            Invalidate();
        }

        public void SetSeries(MemSession s, List<KeyValuePair<long, long>> series, string caption, string note)
        {
            _s = s; _series = series ?? new List<KeyValuePair<long, long>>(); Caption = caption; _seriesNote = note ?? "";
            _marks = s != null ? s.ActionsSnapshot() : new List<ActionMark>();
            _from = long.MaxValue; _to = long.MinValue;
            if (s != null && s.Sys.Count > 0) { _from = s.Sys[0].TimeMs; _to = s.Sys[s.Sys.Count - 1].TimeMs; }
            if (_series.Count > 0) { _from = Math.Min(_from, _series[0].Key); _to = Math.Max(_to, _series[_series.Count - 1].Key); }
            if (_from == long.MaxValue) { _from = 0; _to = 60000; }
            if (_to < _from + 60000) _to = _from + 60000;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _hoverX = e.X; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hoverX = -1; Invalidate(); }

        private float X(long t) { return _plot.Left + (float)((t - _from) / (double)Math.Max(1, _to - _from) * _plot.Width); }
        private long T(int x) { return _from + (long)((x - _plot.Left) / (double)Math.Max(1, _plot.Width) * (_to - _from)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int left = (int)(52 * S), right = (int)(14 * S), top = (int)(28 * S), bottom = (int)(_series == null ? 40 * S : 26 * S);
            _plot = new Rectangle(left, top, Math.Max(10, Width - left - right), Math.Max(10, Height - top - bottom));
            bool empty = _series == null ? _t.Length < 2 : _series.Count < 2;
            if (!string.IsNullOrEmpty(Caption)) TextRenderer.DrawText(g, Caption, _fc, new Point((int)(8 * S), (int)(5 * S)), Theme.Header);
            if (empty)
            {
                TextRenderer.DrawText(g, EmptyText, _f, _plot, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            if (_series == null) PaintSystem(g); else PaintSeries(g);
        }

        private double NiceMax(double v)
        {
            // 4 grid steps of a "nice" size
            double gb = v / GB;
            double[] steps = { 0.0625, 0.125, 0.25, 0.5, 1, 2, 3, 4, 5, 6, 8, 10, 12, 16, 20, 24, 32, 40, 48, 64, 96, 128, 192, 256 };
            foreach (var s in steps) if (gb <= s * 4) return s * 4 * GB;
            return Math.Ceiling(gb / 1024) * 1024 * GB;
        }

        private void YAxis(Graphics g, double yMax, Func<double, float> Y)
        {
            int ticks = 4;
            using (var pen = new Pen(Theme.Grid))
                for (int i = 0; i <= ticks; i++)
                {
                    double v = yMax * i / ticks;
                    float y = Y(v);
                    g.DrawLine(pen, _plot.Left, y, _plot.Right, y);
                    string lab = v >= GB || v == 0 ? (v / GB).ToString(v / GB >= 10 || v == 0 ? "0" : "0.#") + " GB" : (v / (1024 * 1024)).ToString("0") + " MB";
                    var sz = TextRenderer.MeasureText(lab, _fs);
                    TextRenderer.DrawText(g, lab, _fs, new Point(_plot.Left - sz.Width - (int)(4 * S), (int)(y - sz.Height / 2)), Theme.Muted);
                }
        }

        private void XAxis(Graphics g)
        {
            long span = _to - _from;
            long[] steps = { 60000, 300000, 900000, 1800000, 3600000, 7200000, 10800000, 21600000, 43200000, 86400000, 172800000 };
            long step = steps.FirstOrDefault(st => span / st <= Math.Max(3, _plot.Width / (int)(90 * S))) ;
            if (step == 0) step = steps[steps.Length - 1];
            int off = _s != null ? _s.UtcOffsetMinutes : 0;
            long localFrom = _from + off * 60000L;
            long first = (localFrom / step + 1) * step - off * 60000L;
            bool days = span > 20 * 3600000L;
            using (var pen = new Pen(Theme.Grid) { DashStyle = DashStyle.Dot })
                for (long t = first; t <= _to; t += step)
                {
                    float x = X(t);
                    g.DrawLine(pen, x, _plot.Top, x, _plot.Bottom);
                    var dt = new DateTime(1970, 1, 1).AddMilliseconds(t + off * 60000L);
                    string lab = days && (dt.Hour == 0 && dt.Minute == 0) ? dt.ToString("ddd d") : dt.ToString("HH:mm");
                    var sz = TextRenderer.MeasureText(lab, _fs);
                    TextRenderer.DrawText(g, lab, _fs, new Point((int)(x - sz.Width / 2), _plot.Bottom + (int)(3 * S)), Theme.Muted);
                }
        }

        private void Marks(Graphics g)
        {
            using (var pen = new Pen(Theme.Marker, 1.2f * S) { DashStyle = DashStyle.Dash })
            using (var br = new SolidBrush(Theme.Marker))
                foreach (var m in _marks)
                {
                    if (m.TimeMs < _from || m.TimeMs > _to) continue;
                    float x = X(m.TimeMs);
                    g.DrawLine(pen, x, _plot.Top, x, _plot.Bottom);
                    g.FillPolygon(br, new[] { new PointF(x - 4 * S, _plot.Top - 7 * S), new PointF(x + 4 * S, _plot.Top - 7 * S), new PointF(x, _plot.Top - 1) });
                }
        }

        private void PaintSystem(Graphics g)
        {
            double yMax = NiceMax(Math.Max(_total, _commit.Max()) * 1.04);
            Func<double, float> Y = v => _plot.Bottom - (float)(v / yMax * _plot.Height);
            YAxis(g, yMax, Y);
            XAxis(g);

            // per-column max (so short peaks stay visible), lines broken at gaps
            int W = _plot.Width;
            var colIu = new double[W]; var colCm = new double[W]; var has = new bool[W]; var colPr = new bool[W]; var colPg = new bool[W];
            for (int i = 0; i < _t.Length; i++)
            {
                int c = (int)(X(_t[i]) - _plot.Left); if (c < 0 || c >= W) continue;
                if (!has[c] || _inUse[i] > colIu[c]) colIu[c] = _inUse[i];
                if (!has[c] || _commit[i] > colCm[c]) colCm[c] = _commit[i];
                has[c] = true;
                if (_pressure[i]) colPr[c] = true;
                if (_faults[i] >= 300) colPg[c] = true;
            }
            long gapMs = (_s != null ? _s.IntervalMs : 15000) * 4L;
            var segments = new List<List<int>>(); List<int> cur = null; long lastT = long.MinValue; int lastC = -1;
            for (int i = 0; i < _t.Length; i++)
            {
                int c = (int)(X(_t[i]) - _plot.Left); if (c < 0 || c >= W) continue;
                if (cur == null || _t[i] - lastT > gapMs) { cur = new List<int>(); segments.Add(cur); }
                if (c != lastC) cur.Add(c);
                lastT = _t[i]; lastC = c;
            }
            using (var fill = new SolidBrush(Color.FromArgb(150, Theme.InUseFill)))
            using (var line = new Pen(Theme.InUse, 1.6f * S))
            using (var cpen = new Pen(Theme.Commit, 1.4f * S))
                foreach (var seg in segments)
                {
                    if (seg.Count < 2) continue;
                    var pts = seg.Select(c => new PointF(_plot.Left + c, Y(colIu[c]))).ToList();
                    var poly = new List<PointF>(pts) { new PointF(pts[pts.Count - 1].X, _plot.Bottom), new PointF(pts[0].X, _plot.Bottom) };
                    g.FillPolygon(fill, poly.ToArray());
                    g.DrawLines(line, pts.ToArray());
                    g.DrawLines(cpen, seg.Select(c => new PointF(_plot.Left + c, Y(colCm[c]))).ToArray());
                }
            // installed RAM + commit limit
            using (var dash = new Pen(Theme.Limit, 1f * S) { DashStyle = DashStyle.Dash })
            {
                float yr = Y(_total);
                g.DrawLine(dash, _plot.Left, yr, _plot.Right, yr);
                TextRenderer.DrawText(g, "Installed RAM " + TimeUtil.Bytes(_total), _fs, new Point(_plot.Left + (int)(4 * S), (int)(yr - 14 * S)), Theme.Muted);
                if (_limit > 0 && _limit <= yMax)
                {
                    float yl = Y(_limit);
                    g.DrawLine(dash, _plot.Left, yl, _plot.Right, yl);
                    TextRenderer.DrawText(g, "Commit limit " + TimeUtil.Bytes(_limit), _fs, new Point(_plot.Left + (int)(4 * S), (int)(yl - 14 * S)), Theme.Muted);
                }
            }
            // pressure / paging strip
            int sy = _plot.Bottom + (int)(18 * S), sh = (int)(6 * S);
            using (var gb = new SolidBrush(Theme.GoodBg))
                g.FillRectangle(gb, _plot.Left, sy, _plot.Width, sh);
            using (var pb = new SolidBrush(Theme.Paging))
            using (var rb = new SolidBrush(Theme.Pressure))
                for (int c = 0; c < W; c++)
                {
                    if (colPr[c] && colPg[c]) g.FillRectangle(rb, _plot.Left + c, sy, 1, sh);
                    else if (colPr[c] || colPg[c]) g.FillRectangle(pb, _plot.Left + c, sy, 1, sh);
                }
            Marks(g);
            Legend(g, new[] { Tuple.Create("RAM in use", Theme.InUse), Tuple.Create("Committed", Theme.Commit), Tuple.Create("Low memory / paging", Theme.Paging), Tuple.Create("Your actions", Theme.Marker) });
            Hover(g, i => new[]
            {
                "In use " + TimeUtil.Bytes(_inUse[i]) + " of " + TimeUtil.Bytes(_total),
                "Available " + TimeUtil.Bytes(_avail[i]),
                "Committed " + TimeUtil.Bytes(_commit[i]) + (_limit > 0 ? " of " + TimeUtil.Bytes(_limit) : ""),
                "Pages read from disk " + Math.Round(_faults[i]) + "/s"
            }, _t);
        }

        private void PaintSeries(Graphics g)
        {
            double max = Math.Max(_series.Max(p => (double)p.Value), 64.0 * 1024 * 1024);
            double yMax = NiceMax(max * 1.12);
            Func<double, float> Y = v => _plot.Bottom - (float)(v / yMax * _plot.Height);
            YAxis(g, yMax, Y);
            XAxis(g);
            long gapMs = (_s != null ? _s.IntervalMs : 15000) * 4L;
            var segs = new List<List<PointF>>(); List<PointF> cur = null; long last = long.MinValue; int lastC = int.MinValue;
            foreach (var p in _series)
            {
                if (p.Key < _from) continue;
                int c = (int)X(p.Key);
                if (cur == null || p.Key - last > gapMs) { cur = new List<PointF>(); segs.Add(cur); lastC = int.MinValue; }
                var pt = new PointF(X(p.Key), Y(p.Value));
                if (c == lastC) { if (pt.Y < cur[cur.Count - 1].Y) cur[cur.Count - 1] = pt; }
                else cur.Add(pt);
                last = p.Key; lastC = c;
            }
            using (var fill = new SolidBrush(Theme.SeriesFill))
            using (var pen = new Pen(Theme.Series, 1.6f * S))
                foreach (var seg in segs)
                {
                    if (seg.Count < 2) { if (seg.Count == 1) g.FillEllipse(AllScope.Theme.Brush(Theme.Series), seg[0].X - 2, seg[0].Y - 2, 4, 4); continue; }
                    var poly = new List<PointF>(seg) { new PointF(seg[seg.Count - 1].X, _plot.Bottom), new PointF(seg[0].X, _plot.Bottom) };
                    g.FillPolygon(fill, poly.ToArray());
                    g.DrawLines(pen, seg.ToArray());
                }
            Marks(g);
            if (_seriesNote.Length > 0)
            {
                var sz = TextRenderer.MeasureText(_seriesNote, _fb);
                TextRenderer.DrawText(g, _seriesNote, _fb, new Point(_plot.Right - sz.Width, (int)(6 * S)), _seriesNote.StartsWith("+") ? Theme.Bad : Theme.Muted);
            }
            var ts = _series.Select(p => p.Key).ToArray();
            Hover(g, i => new[] { "Private memory " + TimeUtil.Bytes(_series[i].Value) }, ts);
        }

        private void Legend(Graphics g, Tuple<string, Color>[] items)
        {
            int x = _plot.Right;
            for (int i = items.Length - 1; i >= 0; i--)
            {
                var sz = TextRenderer.MeasureText(items[i].Item1, _fs);
                x -= sz.Width;
                TextRenderer.DrawText(g, items[i].Item1, _fs, new Point(x, (int)(8 * S)), Theme.Text);
                x -= (int)(14 * S);
                using (var b = new SolidBrush(items[i].Item2)) g.FillRectangle(b, x, (int)(11 * S), (int)(10 * S), (int)(8 * S));
                x -= (int)(12 * S);
            }
        }

        private void Hover(Graphics g, Func<int, string[]> lines, long[] times)
        {
            if (_hoverX < _plot.Left || _hoverX > _plot.Right || times.Length == 0) return;
            long t = T(_hoverX);
            int idx = Array.BinarySearch(times, t);
            if (idx < 0) idx = ~idx;
            if (idx >= times.Length) idx = times.Length - 1;
            if (idx > 0 && Math.Abs(times[idx - 1] - t) < Math.Abs(times[idx] - t)) idx--;
            float x = X(times[idx]);
            using (var pen = new Pen(Color.FromArgb(120, Theme.Text))) g.DrawLine(pen, x, _plot.Top, x, _plot.Bottom);
            var text = new List<string> { (_s != null ? _s.ToLocal(times[idx]) : new DateTime(1970, 1, 1).AddMilliseconds(times[idx])).ToString("ddd HH:mm:ss") };
            text.AddRange(lines(idx));
            foreach (var m in _marks) if (Math.Abs(X(m.TimeMs) - x) < 4 * S) text.Add("▶ " + m.What);
            int w = text.Max(s => TextRenderer.MeasureText(s, _f).Width) + (int)(12 * S), h = text.Count * (int)(15 * S) + (int)(8 * S);
            int bx = (int)x + (int)(10 * S); if (bx + w > Width - 4) bx = (int)x - w - (int)(10 * S);
            int by = _plot.Top + (int)(6 * S);
            using (var b = new SolidBrush(Theme.HoverBg)) g.FillRectangle(b, bx, by, w, h);
            using (var p = new Pen(Theme.Border)) g.DrawRectangle(p, bx, by, w, h);
            for (int i = 0; i < text.Count; i++)
                TextRenderer.DrawText(g, text[i], i == 0 ? _fb : _f, new Point(bx + (int)(6 * S), by + (int)(4 * S) + i * (int)(15 * S)), Theme.Text);
        }
    }
}
