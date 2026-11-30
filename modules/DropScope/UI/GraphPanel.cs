using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using DropScope.Core;

namespace DropScope.UI
{
    /// <summary>
    /// Stacked timeline: one lane per monitored hop (in path order), plus a lane for the PC's link/load.
    /// Incidents are shaded in the lane where they started. Wheel = zoom, drag = zoom to selection,
    /// Shift+wheel or Ctrl+drag = pan, double-click = zoom out, hover = values at that moment.
    /// </summary>
    internal sealed class GraphPanel : Control
    {
        public SessionData Session;
        public AnalysisResult Result;
        public long ViewStart, ViewEnd;
        public bool FollowLive = true;
        public long LiveSpanMs = 30 * 60 * 1000L; // <=0 means "all"
        public event Action ViewChanged;
        public event Action<Episode> EpisodeClicked;

        private float S = 1f;
        private Font _f, _fb, _fs, _fBig;
        private int _hoverX = -1, _hoverY = -1;
        // lanes scroll when there are more targets than fit: wheel over the lane names (or the bar on the right)
        private int _laneScroll, _laneOverflow;
        private Rectangle _laneView, _laneBar;
        private bool _barDrag; private int _barGrab;
        private int _dragX = -1, _dragCur = -1;
        private bool _panning; private int _panX; private long _panStart, _panEnd;
        private Rectangle _plot;
        private readonly Stack<KeyValuePair<long, long>> _zoomHistory = new Stack<KeyValuePair<long, long>>();
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public GraphPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            MakeFonts();
        }

        private void MakeFonts()
        {
            _f?.Dispose(); _fb?.Dispose(); _fs?.Dispose(); _fBig?.Dispose();
            _f = AllScope.Theme.Font(8.5f);
            _fb = AllScope.Theme.Font(8.5f, true);
            _fs = AllScope.Theme.Font(7.5f);
            _fBig = AllScope.Theme.Font(11f);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { using (var g = CreateGraphics()) S = Math.Max(1f, g.DpiX / 96f) * AllScope.Theme.TextScale; } catch { S = 1f; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _f?.Dispose(); _fb?.Dispose(); _fs?.Dispose(); _fBig?.Dispose(); }
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ view control
        public long DataStart { get { return Session != null && Session.TickCount > 0 ? Session.TimeMs[0] : 0; } }
        public long DataEnd { get { return Session != null && Session.TickCount > 0 ? Session.TimeMs[Session.TickCount - 1] + Session.IntervalMs : 0; } }

        public void SetSession(SessionData s, AnalysisResult r)
        {
            Session = s; Result = r; _zoomHistory.Clear();
            if (s != null && s.TickCount > 0) { if (FollowLive) UpdateLive(); else ShowAll(); }
            Invalidate();
        }

        public void ShowLast(long spanMs)
        {
            FollowLive = true; LiveSpanMs = spanMs;
            UpdateLive(); Invalidate(); ViewChanged?.Invoke();
        }

        public void ShowAll()
        {
            if (Session == null || Session.TickCount == 0) return;
            ViewStart = DataStart; ViewEnd = Math.Max(DataEnd, DataStart + 60000);
            Invalidate(); ViewChanged?.Invoke();
        }

        public void ZoomTo(long a, long b, bool remember = true)
        {
            if (b - a < 20000) { long c = (a + b) / 2; a = c - 10000; b = c + 10000; }
            if (remember) _zoomHistory.Push(new KeyValuePair<long, long>(ViewStart, ViewEnd));
            FollowLive = false;
            ViewStart = a; ViewEnd = b;
            Invalidate(); ViewChanged?.Invoke();
        }

        public void ZoomOut()
        {
            if (_zoomHistory.Count > 0) { var z = _zoomHistory.Pop(); FollowLive = false; ViewStart = z.Key; ViewEnd = z.Value; }
            else { long span = ViewEnd - ViewStart, c = (ViewStart + ViewEnd) / 2; ViewStart = c - span * 2; ViewEnd = c + span * 2; Clamp(); }
            Invalidate(); ViewChanged?.Invoke();
        }

        public void OnNewData()
        {
            if (FollowLive) UpdateLive();
            Invalidate();
        }

        private void UpdateLive()
        {
            if (Session == null || Session.TickCount == 0) return;
            long end = DataEnd;
            ViewEnd = end;
            ViewStart = LiveSpanMs > 0 ? end - LiveSpanMs : DataStart;
            if (ViewEnd - ViewStart < 60000) ViewStart = ViewEnd - 60000;
        }

        private void Clamp()
        {
            if (Session == null || Session.TickCount == 0) return;
            long span = ViewEnd - ViewStart;
            long ds = DataStart, de = DataEnd;
            if (span > de - ds + 60000) { ViewStart = ds; ViewEnd = Math.Max(de, ds + 60000); return; }
            if (ViewStart < ds) { ViewStart = ds; ViewEnd = ds + span; }
            if (ViewEnd > de + span / 10) { ViewEnd = de + span / 10; ViewStart = ViewEnd - span; }
        }

        // ------------------------------------------------------------------ mouse
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Session == null || _plot.Width <= 0) return;
            // over the lane names or the scrollbar: scroll the lanes instead of zooming
            if (_laneOverflow > 0 && (e.X < _plot.Left || e.X >= _laneBar.Left - 4 * S) && e.Y >= _laneView.Top && e.Y <= _laneView.Bottom)
            {
                _laneScroll = Math.Max(0, Math.Min(_laneOverflow, _laneScroll - Math.Sign(e.Delta) * (int)(60 * S)));
                Invalidate(); return;
            }
            long span = ViewEnd - ViewStart;
            if ((ModifierKeys & Keys.Shift) != 0)
            {
                long d = (long)(span * 0.15 * -Math.Sign(e.Delta));
                ViewStart += d; ViewEnd += d; FollowLive = false; Clamp();
            }
            else
            {
                double f = e.Delta > 0 ? 1 / 1.35 : 1.35;
                double frac = Math.Max(0, Math.Min(1, (e.X - _plot.Left) / (double)_plot.Width));
                long at = ViewStart + (long)(span * frac);
                long ns = Math.Max(20000, (long)(span * f));
                ViewStart = at - (long)(ns * frac); ViewEnd = ViewStart + ns;
                FollowLive = false; Clamp();
                if (ViewEnd >= DataEnd && e.Delta < 0) { FollowLive = true; LiveSpanMs = ViewEnd - ViewStart; }
            }
            Invalidate(); ViewChanged?.Invoke();
        }

        /// <summary>The "what do the colours mean" box (toggled from the link under the lane names, or L).</summary>
        public bool ShowLegend;
        private RectangleF _legendLink, _legendBox;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.L) { ShowLegend = !ShowLegend; Invalidate(); }
            else if (e.KeyCode == Keys.Escape && ShowLegend) { ShowLegend = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && (_legendLink.Contains(e.Location) || (ShowLegend && _legendBox.Contains(e.Location))))
            {
                ShowLegend = _legendLink.Contains(e.Location) ? !ShowLegend : false;   // the link toggles; clicking the box closes it
                Invalidate();
                return;
            }
            if (_laneOverflow > 0 && e.Button == MouseButtons.Left && e.X >= _laneBar.Left - 4 * S && e.X <= _laneBar.Right + 4 * S && e.Y >= _laneBar.Top && e.Y <= _laneBar.Bottom)
            {
                var th = Thumb();
                if (e.Y < th.Top || e.Y > th.Bottom) { _laneScroll = Math.Max(0, Math.Min(_laneOverflow, _laneScroll + (e.Y < th.Top ? -1 : 1) * _laneView.Height)); Invalidate(); return; }
                _barDrag = true; _barGrab = e.Y - th.Top; Capture = true; return;
            }
            base.OnMouseDown(e);
            Focus();
            if (!_plot.Contains(e.Location)) return;
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && (ModifierKeys & Keys.Control) != 0))
            { _panning = true; _panX = e.X; _panStart = ViewStart; _panEnd = ViewEnd; Cursor = Cursors.SizeWE; return; }
            if (e.Button == MouseButtons.Left) { _dragX = e.X; _dragCur = e.X; }
        }

        Rectangle Thumb()
        {
            if (_laneOverflow <= 0) return Rectangle.Empty;
            float total = _laneView.Height + _laneOverflow;
            int h = Math.Max((int)(24 * S), (int)(_laneBar.Height * _laneView.Height / total));
            int y = _laneBar.Top + (int)((_laneBar.Height - h) * (_laneScroll / (float)_laneOverflow));
            return new Rectangle(_laneBar.Left, y, _laneBar.Width, h);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_barDrag)
            {
                int h = Thumb().Height;
                float f = (e.Y - _barGrab - _laneBar.Top) / (float)Math.Max(1, _laneBar.Height - h);
                _laneScroll = Math.Max(0, Math.Min(_laneOverflow, (int)(f * _laneOverflow)));
                Invalidate(); return;
            }
            base.OnMouseMove(e);
            _hoverX = e.X; _hoverY = e.Y;
            if (_panning && _plot.Width > 0)
            {
                long span = _panEnd - _panStart;
                long d = (long)((double)(_panX - e.X) / _plot.Width * span);
                ViewStart = _panStart + d; ViewEnd = _panEnd + d; FollowLive = false; Clamp();
                ViewChanged?.Invoke();
            }
            if (_dragX >= 0) _dragCur = e.X;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_barDrag) { _barDrag = false; Capture = false; return; }
            base.OnMouseUp(e);
            if (_panning) { _panning = false; Cursor = Cursors.Default; return; }
            if (_dragX >= 0 && e.Button == MouseButtons.Left)
            {
                int a = Math.Min(_dragX, e.X), b = Math.Max(_dragX, e.X);
                _dragX = -1;
                if (b - a > 6) ZoomTo(XToTime(a), XToTime(b));
                else
                {
                    var ep = EpisodeAt(e.X);
                    if (ep != null) EpisodeClicked?.Invoke(ep);
                }
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); ZoomOut(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hoverX = -1; Invalidate(); }

        private long XToTime(int x)
        {
            if (_plot.Width <= 0) return ViewStart;
            return ViewStart + (long)((double)(x - _plot.Left) / _plot.Width * (ViewEnd - ViewStart));
        }

        private float TimeToX(long t)
        {
            return _plot.Left + (float)((double)(t - ViewStart) / Math.Max(1, ViewEnd - ViewStart) * _plot.Width);
        }

        private Episode EpisodeAt(int x)
        {
            if (Result == null) return null;
            long t = XToTime(x);
            long tol = (long)((ViewEnd - ViewStart) / (double)Math.Max(1, _plot.Width) * 3);
            return Result.Incidents.FirstOrDefault(ep => t >= ep.StartMs - tol && t <= ep.EndMs + tol);
        }

        // ------------------------------------------------------------------ painting
        protected override void OnPaint(PaintEventArgs pe)
        {
            var g = pe.Graphics;
            g.Clear(Theme.Bg);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Render(g, ClientRectangle);
        }

        public void Render(Graphics g, Rectangle area)
        {
            var s = Session;
            int lw = (int)(205 * S), axisH = (int)(34 * S), stripH = (int)(9 * S), pcH = (int)(58 * S), rightPad = (int)(10 * S);
            if (s == null || s.TickCount == 0)
            {
                string msg = s == null ? "Press  Start monitoring  to begin, or pick an example to see what each kind of problem looks like."
                                       : "Waiting for the first measurements...";
                var sz = g.MeasureString(msg, _fBig, area.Width - 40);
                g.DrawString(msg, _fBig, new SolidBrush(Theme.Muted), new RectangleF(area.Left + (area.Width - sz.Width) / 2, area.Top + area.Height / 2 - 30, sz.Width + 2, sz.Height + 4));
                _plot = Rectangle.Empty;
                return;
            }
            int K = s.Targets.Count;
            bool hasDns = s.Dns.Count > 0;
            int dnsH = hasDns ? (int)(20 * S) : 0;
            int top = area.Top + stripH + (int)(2 * S);
            int avail = area.Height - (top - area.Top) - pcH - dnsH - axisH;
            // lanes share the space, but never get smaller than a readable minimum: past that they scroll
            int minLane = (int)(40 * S);
            int laneH = Math.Max(minLane, K > 0 ? avail / K : avail);
            int viewH = Math.Max(minLane, Math.Min(laneH * K, avail));
            _laneOverflow = Math.Max(0, laneH * K - viewH);
            _laneScroll = Math.Max(0, Math.Min(_laneOverflow, _laneScroll));
            _plot = new Rectangle(area.Left + lw, top, Math.Max(10, area.Width - lw - rightPad), pcH + viewH + dnsH);
            int W = _plot.Width;
            long vs = ViewStart, ve = Math.Max(ViewStart + 1000, ViewEnd);
            double span = ve - vs;

            float pxPerTick = (float)(W * Math.Max(100, s.IntervalMs) / span);
            float colW = Math.Max(1f, pxPerTick);
            _maxGapCols = Math.Max(1, (int)Math.Ceiling(pxPerTick * 2.5));
            // ---- aggregate visible ticks into pixel columns
            int n = s.TickCount;
            int ia = Math.Max(0, s.TickAtOrBefore(vs));
            int ib = Math.Min(n - 1, Math.Max(0, s.TickAtOrBefore(ve)));
            var mn = new float[K, W]; var mx = new float[K, W]; var sum = new float[K, W]; var cnt = new int[K, W]; var lost = new int[K, W]; var pr = new int[K, W];
            var link = new byte[W]; var rxA = new float[W]; var txA = new float[W]; var cpuA = new float[W]; var slow = new bool[W];
            var hist = new int[K][];
            for (int k = 0; k < K; k++) hist[k] = new int[2002];
            for (int x = 0; x < W; x++) { link[x] = SysSample.Unknown; cpuA[x] = float.NaN; for (int k = 0; k < K; k++) { mn[k, x] = float.MaxValue; mx[k, x] = 0; } }
            float bestSpeed = 0;
            for (int i = ia; i <= ib; i++) { var sy = s.Sys[i]; if (sy.Link == SysSample.LinkUp && sy.LinkMbps > bestSpeed) bestSpeed = sy.LinkMbps; }
            if (s.Nic.StartSpeedMbps > bestSpeed) bestSpeed = (float)s.Nic.StartSpeedMbps;
            // pass 1: per-target medians over the visible range
            for (int i = ia; i <= ib; i++)
            {
                var row = s.Rtt[i];
                for (int k = 0; k < K && k < row.Length; k++) { float v = row[k]; if (!float.IsNaN(v) && v >= 0) hist[k][Math.Min(2001, (int)v)]++; }
            }
            var medAll = new float[K];
            var spikeThr = new float[K];
            for (int k = 0; k < K; k++)
            {
                int tot = 0; for (int q = 0; q < hist[k].Length; q++) tot += hist[k][q];
                medAll[k] = HistPct(hist[k], tot, 0.5f);
                spikeThr[k] = medAll[k] + (s.Targets[k].Role == TargetRole.Loopback ? 10 : Math.Max(25, medAll[k] * 0.75f));
            }
            // Trouble only counts as "real" at a tick when the internet-facing targets were hit at that same tick
            // (same rule the diagnosis uses). Inner-hop blips without that are drawn gray.
            var inetIdx = Enumerable.Range(0, K).Where(k => s.Targets[k].Role == TargetRole.Internet).ToArray();
            if (inetIdx.Length == 0) inetIdx = Enumerable.Range(0, K).Where(k => s.Targets[k].Role != TargetRole.Loopback && s.Targets[k].Role != TargetRole.LanDevice && s.Targets[k].Role != TargetRole.Service).Reverse().Take(1).ToArray();
            var realSpike = new bool[K, W]; var quietSpike = new bool[K, W]; var realLost = new int[K, W];
            // hops that stopped answering while everything past them worked: drawn as "not answering", not as loss
            int qa = Math.Max(0, ia - 3600);
            var silent = Analyzer.SilentMask(s, qa, ib + 1);
            var quiet = new int[K, W];
            // pass 2: aggregate into columns
            for (int i = ia; i <= ib; i++)
            {
                long t = s.TimeMs[i];
                if (t < vs - s.IntervalMs || t > ve) continue;
                int x = (int)((t - vs) / span * W);
                if (x < 0 || x >= W) continue;
                var row = s.Rtt[i];
                var sy = s.Sys[i];
                int have = 0, hit = 0;
                foreach (int k in inetIdx)
                {
                    if (k >= row.Length || float.IsNaN(row[k])) continue;
                    have++;
                    if (row[k] < 0 || row[k] > spikeThr[k]) hit++;
                }
                bool through = (have > 0 && (have <= 2 ? hit == have : hit * 2 > have)) || sy.Link == SysSample.LinkDown || sy.Link == SysSample.AdapterMissing;
                for (int k = 0; k < K && k < row.Length; k++)
                {
                    float v = row[k];
                    if (float.IsNaN(v)) continue;
                    if (silent[k] != null && silent[k][i - qa]) { quiet[k, x]++; continue; }
                    pr[k, x]++;
                    bool loopK = s.Targets[k].Role == TargetRole.Loopback;
                    if (v < 0) { lost[k, x]++; if (through || loopK) realLost[k, x]++; continue; }
                    if (v < mn[k, x]) mn[k, x] = v;
                    if (v > mx[k, x]) mx[k, x] = v;
                    sum[k, x] += v; cnt[k, x]++;
                    if (v > spikeThr[k]) { if (through || loopK) realSpike[k, x] = true; else quietSpike[k, x] = true; }
                }
                byte ls = sy.Link;
                link[x] = Worse(link[x], ls);
                if (ls == SysSample.LinkUp && bestSpeed > 0 && sy.LinkMbps > 0 && sy.LinkMbps < bestSpeed * 0.95) slow[x] = true;
                rxA[x] = Math.Max(rxA[x], Analyzer.Plausible(sy.RxMbps, sy.LinkMbps, s.Nic.StartSpeedMbps));
                txA[x] = Math.Max(txA[x], Analyzer.Plausible(sy.TxMbps, sy.LinkMbps, s.Nic.StartSpeedMbps));
                if (!float.IsNaN(sy.Cpu)) cpuA[x] = float.IsNaN(cpuA[x]) ? sy.Cpu : Math.Max(cpuA[x], sy.Cpu);
            }

            // ---- lanes geometry
            var laneRect = new Rectangle[K];
            int y = top + pcH - _laneScroll;
            for (int k = 0; k < K; k++) { laneRect[k] = new Rectangle(area.Left, y, area.Width, laneH); y += laneH; }
            _laneView = new Rectangle(area.Left, top + pcH, area.Width, viewH);
            _laneBar = new Rectangle(area.Right - (int)(6 * S), _laneView.Top + 2, (int)(5 * S), viewH - 4);
            y = _laneView.Bottom;
            var pcRect = new Rectangle(area.Left, top, area.Width, pcH);
            var dnsRect = new Rectangle(area.Left, y, area.Width, dnsH);
            int axisY = y + dnsH;

            using (var laneAlt = new SolidBrush(Theme.LaneAlt))
            using (var gridPen = new Pen(Theme.Grid))
            using (var txt = new SolidBrush(Theme.Text))
            using (var muted = new SolidBrush(Theme.Muted))
            {
                g.FillRectangle(laneAlt, pcRect);
                g.SetClip(_laneView);
                for (int k = 0; k < K; k++) if (k % 2 == 1) g.FillRectangle(laneAlt, laneRect[k]);
                g.ResetClip();
                // time grid + axis
                long step = NiceStep(span, W, 95 * S);
                long first = (vs / step + 1) * step;
                for (long t = first; t < ve; t += step)
                {
                    float gx = TimeToX(t);
                    g.DrawLine(gridPen, gx, top, gx, axisY);
                    string lab = TimeLabel(t, step);
                    var sz = g.MeasureString(lab, _fs);
                    g.DrawString(lab, _fs, muted, gx - sz.Width / 2, axisY + 3 * S);
                }
                g.DrawLine(gridPen, _plot.Left, axisY, _plot.Right, axisY);
                DrawLegend(g, area.Left + 8 * S, axisY + 3 * S, muted);
                g.DrawLine(gridPen, _plot.Left, top, _plot.Left, axisY);
                g.SetClip(_laneView);
                for (int k = 0; k <= K; k++) g.DrawLine(gridPen, area.Left, top + pcH + laneH * k - _laneScroll, area.Right, top + pcH + laneH * k - _laneScroll);
                g.ResetClip();
                g.DrawLine(gridPen, area.Left, _laneView.Bottom, area.Right, _laneView.Bottom);

                // incidents: top strip + shading in the lane where each started
                if (Result != null)
                {
                    foreach (var ep in Result.Incidents)
                    {
                        if (ep.EndMs < vs || ep.StartMs > ve) continue;
                        float x1 = TimeToX(ep.StartMs), x2 = Math.Max(x1 + 2 * S, TimeToX(ep.EndMs));
                        x1 = Math.Max(_plot.Left, x1); x2 = Math.Min(_plot.Right, x2);
                        if (x2 <= x1) continue;
                        var col = Theme.Layer(ep.Layer);
                        using (var b = new SolidBrush(col)) g.FillRectangle(b, x1, area.Top + 1, x2 - x1, stripH);
                        using (var b = new SolidBrush(Color.FromArgb(38, col)))
                        {
                            foreach (var rr in OriginRects(ep.Layer, pcRect, laneRect, dnsRect))
                            {
                                var vis = rr.Top >= _laneView.Top && rr.Bottom <= _laneView.Bottom + laneH + _laneOverflow + 1 && rr != pcRect && rr != dnsRect ? Rectangle.Intersect(rr, _laneView) : rr;
                                if (vis.Height > 0) g.FillRectangle(b, x1, vis.Top, x2 - x1, vis.Height);
                            }
                        }
                    }
                }

                // ---- PC lane
                DrawLaneLabel(g, pcRect, Theme.Role(TargetRole.Loopback), "THIS PC", "Link & load", ShortNic(s.Nic.Description), LinkSummary(link, slow), txt, muted);
                float bandH = 7 * S;
                for (int x = 0; x < W; x++)
                {
                    if (link[x] == SysSample.Unknown) continue;
                    Color c = link[x] == SysSample.LinkUp ? (slow[x] ? Theme.LinkSlow : Theme.LinkUp) : link[x] == SysSample.AdapterMissing ? Theme.Missing : Theme.Loss;
                    using (var b = new SolidBrush(c)) g.FillRectangle(b, _plot.Left + x, pcRect.Top + 3 * S, colW, bandH);
                }
                float maxTp = 1;
                for (int x = 0; x < W; x++) maxTp = Math.Max(maxTp, Math.Max(rxA[x], txA[x]));
                float ly0 = pcRect.Bottom - 3 * S, lh = pcRect.Height - bandH - 10 * S;
                Func<float, float> tpY = v => ly0 - (float)(Math.Log10(1 + v) / Math.Log10(1 + maxTp)) * lh;
                using (var pRx = new Pen(Color.FromArgb(150, Theme.Rx), 1f))
                using (var pTx = new Pen(Color.FromArgb(170, Theme.Tx), 1f))
                using (var pCpu = new Pen(Color.FromArgb(150, Theme.Cpu), 1f))
                {
                    for (int x = 0; x < W; x++)
                    {
                        if (rxA[x] > 0.05) g.DrawLine(pRx, _plot.Left + x, ly0, _plot.Left + x, tpY(rxA[x]));
                    }
                    DrawSeries(g, pTx, W, x => txA[x] > 0.05 ? tpY(txA[x]) : float.NaN);
                    DrawSeries(g, pCpu, W, x => float.IsNaN(cpuA[x]) ? float.NaN : ly0 - cpuA[x] / 100f * lh);
                }
                string tpLab = "↓" + FmtMbps(MaxOf(rxA)) + "  ↑" + FmtMbps(MaxOf(txA)) + " peak · CPU";
                g.DrawString(tpLab, _fs, muted, _plot.Right - g.MeasureString(tpLab, _fs).Width - 2, pcRect.Top + bandH + 3 * S);
                using (var cpuB = new SolidBrush(Theme.Cpu)) g.FillRectangle(cpuB, _plot.Right - 4 * S, pcRect.Top + bandH + 7 * S, 3 * S, 3 * S);

                // ---- target lanes (clipped to the scrolling viewport)
                g.SetClip(_laneView);
                for (int k = 0; k < K; k++)
                {
                    var tgt = s.Targets[k];
                    var lr = laneRect[k];
                    if (lr.Bottom < _laneView.Top || lr.Top > _laneView.Bottom) continue;
                    var h = hist[k];
                    int total = 0; for (int q = 0; q < h.Length; q++) total += h[q];
                    float med = HistPct(h, total, 0.5f), p95 = HistPct(h, total, 0.95f), p99 = HistPct(h, total, 0.995f);
                    int probes = 0, lostN = 0, quietN = 0; for (int x = 0; x < W; x++) { probes += pr[k, x]; lostN += lost[k, x]; quietN += quiet[k, x]; }
                    string stats = total > 0 ? "med " + med.ToString("0", IC) + " · p95 " + p95.ToString("0", IC) + " ms" : quietN > 0 ? "not answering pings" : "no replies";
                    if (probes > 0) stats += " · loss " + (100.0 * lostN / probes).ToString(lostN == 0 ? "0" : "0.0", IC) + "%";
                    string cur = "";
                    var last = s.Rtt[ib];
                    bool quietNow = silent[k] != null && silent[k][ib - qa];
                    if (FollowLive && k < last.Length) cur = float.IsNaN(last[k]) ? "" : quietNow ? "  now: quiet (path OK)" : last[k] < 0 ? "  now: LOST" : "  now: " + last[k].ToString("0", IC) + " ms";
                    DrawLaneLabel(g, lr, Theme.Role(tgt.Role), Theme.RoleName(tgt.Role), tgt.Label, tgt.Address + cur, stats, txt, muted);

                    float ymax = NiceMax(Math.Max(Math.Max(10, med * 3), p99 * 1.15f));
                    float yb = lr.Bottom - 3 * S, yh = lr.Height - 9 * S;
                    Func<float, float> Y = v => yb - Math.Min(1f, v / ymax) * yh;
                    using (var lab = new SolidBrush(Color.FromArgb(160, Theme.Muted)))
                        g.DrawString(ymax.ToString("0", IC) + " ms", _fs, lab, _plot.Left + 2, lr.Top + 1);
                    bool isLoop = tgt.Role == TargetRole.Loopback;
                    using (var rangePen = new Pen(Theme.Range))
                    using (var spikePen = new Pen(Theme.Spike))
                    using (var quietPen = new Pen(Theme.Ignored))
                    using (var capBrush = new SolidBrush(Theme.Spike))
                    using (var capQuiet = new SolidBrush(Theme.Ignored))
                    {
                        for (int x = 0; x < W; x++)
                        {
                            if (cnt[k, x] == 0) continue;
                            float a = Y(mn[k, x]), b = Y(mx[k, x]);
                            if (b > a - 1) b = a - 1;
                            bool real = realSpike[k, x];
                            g.DrawLine(real ? spikePen : quietSpike[k, x] ? quietPen : rangePen, _plot.Left + x, a, _plot.Left + x, b);
                            if (mx[k, x] > ymax) g.FillRectangle(real ? capBrush : capQuiet, _plot.Left + x - 1, lr.Top + 2 * S, 3, 3 * S);
                        }
                    }
                    if (quietN > 0)
                        using (var qb = new HatchBrush(HatchStyle.WideUpwardDiagonal, Color.FromArgb(70, Theme.Muted), Color.FromArgb(18, Theme.Muted)))
                        {
                            for (int x = 0; x < W; x++)
                                if (quiet[k, x] > 0 && pr[k, x] == 0) g.FillRectangle(qb, _plot.Left + x, lr.Top + 1, colW, lr.Height - 2);
                            if (quietN * 2 > quietN + probes)
                            {
                                string qt = "Not answering pings here, but traffic gets through (hops past it answer). Not an outage.";
                                var qsz = g.MeasureString(qt, _fs);
                                float qx = _plot.Left + (_plot.Width - qsz.Width) / 2, qy = lr.Top + (lr.Height - qsz.Height) / 2;
                                using (var bg = new SolidBrush(Color.FromArgb(210, Theme.Bg))) g.FillRectangle(bg, qx - 6 * S, qy - 1, qsz.Width + 12 * S, qsz.Height + 2);
                                g.DrawString(qt, _fs, muted, qx, qy);
                            }
                        }
                    for (int x = 0; x < W; x++)
                    {
                        if (lost[k, x] == 0) continue;
                        bool real = realLost[k, x] > 0;
                        float frac = (float)(real ? realLost[k, x] : lost[k, x]) / Math.Max(1, pr[k, x]);
                        var baseCol = real ? Theme.Loss : Theme.IgnoredLoss;
                        using (var lb = new SolidBrush(Color.FromArgb((int)((real ? 70 : 60) + (real ? 185 : 90) * frac), baseCol)))
                            g.FillRectangle(lb, _plot.Left + x, lr.Top + 1, colW, lr.Height - 2);
                    }
                    using (var line = new Pen(Theme.Line, 1.4f * S))
                        DrawSeries(g, line, W, x => cnt[k, x] > 0 ? Y(sum[k, x] / cnt[k, x]) : float.NaN);
                }

                g.ResetClip();
                if (_laneOverflow > 0)
                {
                    // scrollbar, plus how many lanes are out of view
                    using (var track = new SolidBrush(Color.FromArgb(40, Theme.Muted))) g.FillRectangle(track, _laneBar);
                    using (var thumb = new SolidBrush(Color.FromArgb(_barDrag ? 230 : 160, Theme.Muted))) g.FillRectangle(thumb, Thumb());
                    int above = laneRect.Count(lr => lr.Bottom <= _laneView.Top + laneH / 2), below = laneRect.Count(lr => lr.Top >= _laneView.Bottom - laneH / 2);
                    string more = (above > 0 ? "▲ " + above + " more" : "") + (above > 0 && below > 0 ? "   " : "") + (below > 0 ? "▼ " + below + " more" : "") + "  (scroll over the names)";
                    var msz = g.MeasureString(more, _fs);
                    // bottom-right of the lanes, next to the scrollbar (clear of the lane names)
                    float hx = _laneBar.Left - msz.Width - 10 * S, hy = _laneView.Bottom - msz.Height - 3 * S;
                    using (var bg = new SolidBrush(Color.FromArgb(225, Theme.Bg))) g.FillRectangle(bg, hx - 4 * S, hy, msz.Width + 6 * S, msz.Height);
                    g.DrawString(more, _fs, muted, hx - 1 * S, hy);
                }

                // ---- DNS lane
                if (hasDns)
                {
                    g.DrawString("DNS lookups", _fb, txt, dnsRect.Left + 8 * S, dnsRect.Top + 3 * S);
                    using (var ok = new SolidBrush(Color.FromArgb(120, Theme.Good)))
                    using (var bad = new SolidBrush(Theme.Loss))
                    {
                        for (int d = 0; d < s.Dns.Count; d++)
                        {
                            var ds = s.Dns[d];
                            if (ds.TimeMs < vs || ds.TimeMs > ve) continue;
                            float x = TimeToX(ds.TimeMs);
                            bool fail = !float.IsNaN(ds.SystemMs) && ds.SystemMs < 0;
                            bool pubFail = !float.IsNaN(ds.PublicMs) && ds.PublicMs < 0;
                            if (fail || pubFail) g.FillRectangle(bad, x - 1, dnsRect.Top + (fail ? 3 * S : 11 * S), 2.5f * S, 6 * S);
                            else if (span < 6 * 3600 * 1000L) g.FillRectangle(ok, x, dnsRect.Top + 7 * S, 1, 6 * S);
                        }
                    }
                }

                // ---- Windows events & user markers
                var evs = s.EventsSnapshot();
                foreach (var e in evs)
                {
                    if (e.Historical || e.TimeMs < vs || e.TimeMs > ve) continue;
                    if (!EventClassifier.IsNetworkFault(e.Kind) && e.Kind != EventKind.Sleep && e.Kind != EventKind.Resume && e.Kind != EventKind.LinkUp) continue;
                    float x = TimeToX(e.TimeMs);
                    Color c = e.Kind == EventKind.LinkUp || e.Kind == EventKind.Resume || e.Kind == EventKind.Sleep ? Theme.Muted : Theme.Loss;
                    using (var b = new SolidBrush(c))
                        g.FillPolygon(b, new[] { new PointF(x - 4 * S, pcRect.Top + bandH + 4 * S), new PointF(x + 4 * S, pcRect.Top + bandH + 4 * S), new PointF(x, pcRect.Top + bandH + 11 * S) });
                }
                using (var mp = new Pen(Theme.Marker, 1.5f * S) { DashStyle = DashStyle.Dash })
                using (var mb = new SolidBrush(Theme.Marker))
                using (var cp = new Pen(Theme.Good, 1.5f * S) { DashStyle = DashStyle.Dash })
                using (var cb = new SolidBrush(Theme.Good))
                using (var ip = new Pen(Theme.Muted, 1.2f * S) { DashStyle = DashStyle.Dot })
                using (var ib2 = new SolidBrush(Theme.Muted))
                {
                    foreach (var m in s.MarkersSnapshot())
                    {
                        if (m.TimeMs < vs || m.TimeMs > ve) continue;
                        float x = TimeToX(m.TimeMs);
                        bool change = Fixes.IsChangeMarker(m), info = Fixes.IsInfoMarker(m);
                        var pen = change ? cp : info ? ip : mp; var br = change ? cb : info ? ib2 : mb;
                        g.DrawLine(pen, x, top, x, axisY);
                        g.FillPolygon(br, new[] { new PointF(x, top), new PointF(x + 9 * S, top + 4 * S), new PointF(x, top + 8 * S) });
                        if (change) g.DrawString(m.Note.Substring(Fixes.MarkerPrefix.Length), _fs, br, x + 11 * S, top);
                        else if (info) g.DrawString(m.Note.Substring(Fixes.InfoPrefix.Length), _fs, br, x + 11 * S, top);
                    }
                }

                // ---- selection
                if (_dragX >= 0 && Math.Abs(_dragCur - _dragX) > 2)
                    using (var sb = new SolidBrush(Color.FromArgb(50, Theme.Accent)))
                        g.FillRectangle(sb, Math.Min(_dragX, _dragCur), top, Math.Abs(_dragCur - _dragX), axisY - top);

                // ---- hover readout
                if (_hoverX >= _plot.Left && _hoverX <= _plot.Right && _dragX < 0 && !_panning)
                    DrawHover(g, area, top, axisY, txt, muted);
                if (ShowLegend) DrawLegendBox(g, area, top, axisY);
            }
        }

        // under the lane names: a link that opens the full legend
        private void DrawLegend(Graphics g, float x, float y, Brush muted)
        {
            string t = ShowLegend ? "▾ Hide legend" : "▸ Show legend";
            var sz = g.MeasureString(t, _fb);
            _legendLink = new RectangleF(x - 2, y - 1, sz.Width + 4, sz.Height + 2);
            using (var b = new SolidBrush(Theme.Accent)) g.DrawString(t, _fb, b, x, y);
        }

        enum Sw { Band, Bars, Line, Fill, Tri, Dash, Tick, Strip, Gap }

        /// <summary>Everything the graph can draw, with what it means. Drawn over the graph, top right.</summary>
        private void DrawLegendBox(Graphics g, Rectangle area, int top, int axisY)
        {
            var rows = new List<Tuple<Sw, Color, string>>();
            Action<string> head = h => rows.Add(Tuple.Create(Sw.Gap, Color.Empty, h));
            Action<Sw, Color, string> row = (k, c, t) => rows.Add(Tuple.Create(k, c, t));
            head("THIS PC (top lane)");
            row(Sw.Band, Theme.LinkUp, "Connected");
            row(Sw.Band, Theme.LinkSlow, "Connected, but the link speed dropped");
            row(Sw.Band, Theme.Loss, "Disconnected");
            row(Sw.Band, Theme.Missing, "Network adapter missing");
            row(Sw.Bars, Theme.Rx, "Download speed");
            row(Sw.Line, Theme.Tx, "Upload speed");
            row(Sw.Line, Theme.Cpu, "CPU use");
            row(Sw.Tri, Theme.Loss, "Windows logged a network problem");
            row(Sw.Tri, Theme.Muted, "Sleep, wake or reconnect");
            head("EACH HOP (one lane per device on the way out)");
            row(Sw.Line, Theme.Line, "Ping time (average)");
            row(Sw.Bars, Theme.Range, "Fastest to slowest ping at that moment");
            row(Sw.Bars, Theme.Spike, "Slow, and it reached the internet (counts)");
            row(Sw.Bars, Theme.Ignored, "Slow only at that hop (ignored: routers answer pings last)");
            row(Sw.Fill, Theme.Loss, "Pings lost (darker = more lost)");
            row(Sw.Fill, Theme.IgnoredLoss, "Lost only at that hop (ignored)");
            head("DNS LOOKUPS");
            row(Sw.Tick, Color.FromArgb(160, Theme.Good), "Lookup worked");
            row(Sw.Tick, Theme.Loss, "Failed (upper: your DNS, lower: public DNS)");
            head("PROBLEMS FOUND (strip at the top + shading where it started)");
            row(Sw.Strip, Theme.Layer(FaultLayer.LinkDown), "Your connection dropped");
            row(Sw.Strip, Theme.Layer(FaultLayer.LocalStall), "This PC froze up");
            row(Sw.Strip, Theme.Layer(FaultLayer.PcSegment), "Between this PC and the first device");
            row(Sw.Strip, Theme.Layer(FaultLayer.GatewaySegment), "On the way to your router");
            row(Sw.Strip, Theme.Layer(FaultLayer.IspSegment), "Between your router and your ISP");
            row(Sw.Strip, Theme.Layer(FaultLayer.Upstream), "Past your ISP (the wider internet)");
            row(Sw.Strip, Theme.Layer(FaultLayer.DnsOnly), "Only DNS (names) failing");
            head("MARKS");
            row(Sw.Dash, Theme.Marker, "You marked a drop");
            row(Sw.Dash, Theme.Good, "A fix you applied");
            row(Sw.Gap, Theme.Muted, "Blank stretch: no data (asleep, or AllScope closed)");

            float lh = Math.Max(_fs.GetHeight(g), 15 * S) + 2 * S, pad = 10 * S, sw = 18 * S;
            float colW = 0;
            foreach (var r in rows) colW = Math.Max(colW, g.MeasureString(r.Item3, r.Item1 == Sw.Gap && r.Item2.IsEmpty ? _fb : _fs).Width + (r.Item2.IsEmpty ? 0 : sw + 6 * S));
            colW += 14 * S;
            float maxH = Math.Max(120 * S, axisY - top - 8 * S) - pad * 2;
            // fill columns top to bottom, as many as it takes to fit the graph's height
            var cols = new List<List<Tuple<Sw, Color, string>>> { new List<Tuple<Sw, Color, string>>() };
            float y = 0;
            foreach (var r in rows)
            {
                bool isHead = r.Item1 == Sw.Gap && r.Item2.IsEmpty;
                float need = isHead ? lh * 1.25f : lh;
                if (y + need > maxH && cols[cols.Count - 1].Count > 0) { cols.Add(new List<Tuple<Sw, Color, string>>()); y = 0; }
                cols[cols.Count - 1].Add(r); y += need;
            }
            float w = cols.Count * colW + pad * 2, h = 0;
            foreach (var c in cols) { float ch = 0; foreach (var r in c) ch += r.Item1 == Sw.Gap && r.Item2.IsEmpty ? lh * 1.25f : lh; h = Math.Max(h, ch); }
            h += pad * 2;
            float bx = Math.Max(area.Left + 4 * S, _plot.Right - w - 6 * S), by = top + 4 * S;
            _legendBox = new RectangleF(bx, by, w, h);
            using (var bg = new SolidBrush(Theme.HoverBg)) g.FillRectangle(bg, _legendBox);
            using (var border = new Pen(Theme.Grid)) g.DrawRectangle(border, bx, by, w, h);
            using (var txt = new SolidBrush(Theme.Text))
            using (var muted = new SolidBrush(Theme.Muted))
            {
                for (int ci = 0; ci < cols.Count; ci++)
                {
                    float x = bx + pad + ci * colW, yy = by + pad;
                    foreach (var r in cols[ci])
                    {
                        bool isHead = r.Item1 == Sw.Gap && r.Item2.IsEmpty;
                        if (isHead) { if (yy > by + pad) yy += lh * 0.25f; g.DrawString(r.Item3, _fb, muted, x, yy); yy += lh; continue; }
                        float cy = yy + lh / 2 - 1;
                        DrawSwatch(g, r.Item1, r.Item2, x, cy, sw);
                        g.DrawString(r.Item3, _fs, txt, x + sw + 6 * S, yy);
                        yy += lh;
                    }
                }
            }
        }

        private void DrawSwatch(Graphics g, Sw kind, Color c, float x, float cy, float w)
        {
            using (var b = new SolidBrush(c))
            using (var p = new Pen(c, 1.6f * S))
            {
                switch (kind)
                {
                    case Sw.Band: g.FillRectangle(b, x, cy - 3.5f * S, w, 7 * S); break;
                    case Sw.Strip: g.FillRectangle(b, x, cy - 3 * S, w, 6 * S); break;
                    case Sw.Fill: g.FillRectangle(b, x, cy - 6 * S, w, 12 * S); break;
                    case Sw.Line: g.DrawLine(p, x, cy + 2 * S, x + w * 0.35f, cy - 3 * S); g.DrawLine(p, x + w * 0.35f, cy - 3 * S, x + w * 0.65f, cy + 1 * S); g.DrawLine(p, x + w * 0.65f, cy + 1 * S, x + w, cy - 2 * S); break;
                    case Sw.Bars: for (int i = 0; i < 5; i++) { float bh = (4 + (i * 7 % 5) * 2) * S; g.FillRectangle(b, x + i * w / 5, cy + 6 * S - bh, Math.Max(1, w / 5 - 1.5f * S), bh); } break;
                    case Sw.Tri: g.FillPolygon(b, new[] { new PointF(x + w / 2 - 5 * S, cy - 4 * S), new PointF(x + w / 2 + 5 * S, cy - 4 * S), new PointF(x + w / 2, cy + 4 * S) }); break;
                    case Sw.Dash: using (var dp = new Pen(c, 1.5f * S) { DashStyle = DashStyle.Dash }) g.DrawLine(dp, x + w / 2, cy - 7 * S, x + w / 2, cy + 7 * S); g.FillPolygon(b, new[] { new PointF(x + w / 2, cy - 7 * S), new PointF(x + w / 2 + 8 * S, cy - 3.5f * S), new PointF(x + w / 2, cy) }); break;
                    case Sw.Tick: g.FillRectangle(b, x + w / 2 - 1.2f * S, cy - 4 * S, 2.5f * S, 8 * S); break;
                    case Sw.Gap: using (var gp = new Pen(c, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(gp, x, cy - 5 * S, w, 10 * S); break;
                }
            }
        }

        private IEnumerable<Rectangle> OriginRects(FaultLayer l, Rectangle pc, Rectangle[] lanes, Rectangle dns)
        {
            var s = Session;
            Func<TargetRole, IEnumerable<Rectangle>> roles = r => Enumerable.Range(0, lanes.Length).Where(k => s.Targets[k].Role == r).Select(k => lanes[k]);
            switch (l)
            {
                case FaultLayer.LinkDown: return new[] { pc };
                case FaultLayer.LocalStall: return roles(TargetRole.Loopback);
                case FaultLayer.PcSegment: return roles(TargetRole.MeshNode);
                case FaultLayer.GatewaySegment: return roles(TargetRole.Gateway);
                case FaultLayer.IspSegment: return roles(TargetRole.IspHop);
                case FaultLayer.Upstream: return roles(TargetRole.Internet);
                case FaultLayer.DnsOnly: return dns.Height > 0 ? new[] { dns } : new Rectangle[0];
                default: return new Rectangle[0];
            }
        }

        private void DrawLaneLabel(Graphics g, Rectangle lr, Color chip, string role, string title, string sub, string stats, Brush txt, Brush muted)
        {
            float x = lr.Left + 8 * S, y = lr.Top + 3 * S;
            var rs = g.MeasureString(role, _fs);
            using (var cb = new SolidBrush(chip)) FillRound(g, cb, x, y + 1, rs.Width + 6 * S, rs.Height, 3 * S);
            g.DrawString(role, _fs, Brushes.White, x + 3 * S, y + 1);
            float lineH = _f.GetHeight(g);
            var clip = new RectangleF(x + rs.Width + 10 * S, y, _plot.Left - (x + rs.Width + 10 * S) - 6 * S, lineH);
            g.DrawString(title, _fb, txt, clip, new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            float w = _plot.Left - lr.Left - 14 * S;
            if (lr.Height > lineH * 2.2) g.DrawString(sub, _fs, muted, new RectangleF(x, y + lineH + 1, w, lineH), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            if (lr.Height > lineH * 3.2) g.DrawString(stats, _fs, muted, new RectangleF(x, y + lineH * 2 + 1, w, lineH), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
        }

        private void DrawHover(Graphics g, Rectangle area, int top, int axisY, Brush txt, Brush muted)
        {
            var s = Session;
            long t = XToTime(_hoverX);
            int i = s.TickAtOrBefore(t);
            if (i < 0) return;
            using (var p = new Pen(Color.FromArgb(140, Theme.Text)) { DashStyle = DashStyle.Dot })
                g.DrawLine(p, _hoverX, top, _hoverX, axisY);
            var lines = new List<KeyValuePair<string, Color>>();
            lines.Add(new KeyValuePair<string, Color>(s.ToLocal(s.TimeMs[i]).ToString("ddd MMM d  HH:mm:ss", IC), Theme.Text));
            var sy = s.Sys[i];
            string link = sy.Link == SysSample.LinkUp ? "up " + FmtSpeed(sy.LinkMbps) : sy.Link == SysSample.LinkDown ? "DOWN" : sy.Link == SysSample.AdapterMissing ? "ADAPTER MISSING" : "?";
            lines.Add(new KeyValuePair<string, Color>("Link " + link + " · ↓" + FmtMbps(sy.RxMbps) + " ↑" + FmtMbps(sy.TxMbps) + " · CPU " + (float.IsNaN(sy.Cpu) ? "?" : sy.Cpu.ToString("0", IC) + "%"),
                sy.Link == SysSample.LinkUp ? Theme.Muted : Theme.Loss));
            var row = s.Rtt[i];
            int h0 = Math.Max(0, i - 3600);
            var silent = Analyzer.SilentMask(s, h0, Math.Min(s.TickCount, i + 3600));
            for (int k = 0; k < s.Targets.Count && k < row.Length; k++)
            {
                float v = row[k];
                bool q = silent[k] != null && silent[k][i - h0];
                string vv = float.IsNaN(v) ? "—" : q ? "no reply (ignoring pings; path past it fine)" : v < 0 ? "LOST" : v.ToString("0", IC) + " ms";
                lines.Add(new KeyValuePair<string, Color>(s.Targets[k].Label + ": " + vv, q ? Theme.Muted : v < 0 ? Theme.Loss : Theme.Text));
            }
            if (Result != null)
            {
                var ep = Result.Incidents.FirstOrDefault(e => t >= e.StartMs && t <= e.EndMs);
                if (ep != null)
                {
                    lines.Add(new KeyValuePair<string, Color>("Incident: " + Texts.LayerName(ep.Layer, s.Topology, Result.HasNode, Result.HasIsp), Theme.Layer(ep.Layer)));
                    lines.Add(new KeyValuePair<string, Color>(TimeUtil.Duration(Math.Max(1, ep.DurationSec)) + (ep.LossTicks > 0 ? ", " + ep.LossTicks + " s lost" : "") + ", worst +" + Math.Round(ep.MaxExcessMs) + " ms (click for details)", Theme.Muted));
                }
            }
            foreach (var m in s.MarkersSnapshot())
                if (Math.Abs(m.TimeMs - t) < (ViewEnd - ViewStart) / Math.Max(1, _plot.Width) * 4)
                    lines.Add(Fixes.IsChangeMarker(m)
                        ? new KeyValuePair<string, Color>("You applied: " + m.Note.Substring(Fixes.MarkerPrefix.Length), Theme.Good)
                        : Fixes.IsInfoMarker(m) ? new KeyValuePair<string, Color>(m.Note.Substring(Fixes.InfoPrefix.Length), Theme.Muted)
                        : new KeyValuePair<string, Color>("You marked a drop" + (string.IsNullOrEmpty(m.Note) ? "" : ": " + m.Note), Theme.Marker));
            foreach (var e in s.EventsSnapshot())
                if (!e.Historical && e.Kind != EventKind.Unknown && Math.Abs(e.TimeMs - t) < Math.Max(3000, (ViewEnd - ViewStart) / Math.Max(1, _plot.Width) * 4))
                    lines.Add(new KeyValuePair<string, Color>("Log: " + EventClassifier.Describe(e.Kind) + " (" + e.Provider + " " + e.Id + ")", EventClassifier.IsNetworkFault(e.Kind) ? Theme.Loss : Theme.Muted));

            float lh = _f.GetHeight(g) + 1;
            float w = 0;
            foreach (var l in lines) w = Math.Max(w, g.MeasureString(l.Key, _f).Width);
            float h = lh * lines.Count + 8 * S;
            w += 14 * S;
            float bx = _hoverX + 14 * S, by = Math.Max(top + 4, Math.Min(_hoverY - h / 2, axisY - h - 4));
            if (bx + w > area.Right - 4) bx = _hoverX - 14 * S - w;
            using (var bg = new SolidBrush(Theme.HoverBg))
            using (var border = new Pen(Theme.Grid))
            {
                FillRound(g, bg, bx, by, w, h, 5 * S);
                using (var path = Round(bx, by, w, h, 5 * S)) g.DrawPath(border, path);
            }
            float yy = by + 4 * S;
            foreach (var l in lines)
            {
                using (var b = new SolidBrush(l.Value)) g.DrawString(l.Key, l.Key == lines[0].Key ? _fb : _f, b, bx + 7 * S, yy);
                yy += lh;
            }
        }

        // ------------------------------------------------------------------ helpers
        private static byte Worse(byte a, byte b)
        {
            Func<byte, int> rank = x => x == SysSample.AdapterMissing ? 3 : x == SysSample.LinkDown ? 2 : x == SysSample.LinkUp ? 1 : 0;
            return rank(b) > rank(a) ? b : a;
        }

        private int _maxGapCols = 1;

        private void DrawSeries(Graphics g, Pen p, int W, Func<int, float> yAt)
        {
            var pts = new List<PointF>();
            float x0 = _plot.Left;
            Action flush = () => { if (pts.Count >= 2) g.DrawLines(p, pts.ToArray()); else if (pts.Count == 1) g.DrawRectangle(p, pts[0].X, pts[0].Y, 0.5f, 0.5f); pts.Clear(); };
            int gap = 0;
            for (int x = 0; x < W; x++)
            {
                float y = yAt(x);
                // when zoomed in, one sample spans several pixels: bridge those empty columns, but break at real gaps
                if (float.IsNaN(y)) { if (++gap > _maxGapCols) flush(); continue; }
                gap = 0;
                pts.Add(new PointF(x0 + x, y));
            }
            flush();
        }

        private static float MaxOf(float[] a) { float m = 0; foreach (var v in a) if (!float.IsNaN(v) && v > m) m = v; return m; }

        private static string FmtMbps(float v)
        {
            if (float.IsNaN(v)) return "?";
            if (v >= 1000) return (v / 1000).ToString("0.0", IC) + " Gbps";
            if (v >= 10) return v.ToString("0", IC) + " Mbps";
            if (v >= 1) return v.ToString("0.0", IC) + " Mbps";
            return (v * 1000).ToString("0", IC) + " kbps";
        }

        private static string FmtSpeed(float mbps) { return mbps >= 1000 ? (mbps / 1000).ToString("0.#", IC) + " Gbps" : mbps.ToString("0", IC) + " Mbps"; }

        private static string ShortNic(string d) { return string.IsNullOrEmpty(d) ? "Network adapter" : d.Replace("(R)", "").Replace("(TM)", "").Replace("  ", " "); }

        private static string LinkSummary(byte[] link, bool[] slow)
        {
            int down = 0, sl = 0;
            for (int x = 0; x < link.Length; x++) { if (link[x] == SysSample.LinkDown || link[x] == SysSample.AdapterMissing) down++; if (slow[x]) sl++; }
            if (down > 0) return "link DROPPED in view" + (sl > 0 ? " · slower speed seen" : "");
            if (sl > 0) return "link at reduced speed in view";
            return "link stable in view";
        }

        private static float HistPct(int[] h, int total, float p)
        {
            if (total == 0) return 0;
            int target = (int)Math.Ceiling(p * total), acc = 0;
            for (int i = 0; i < h.Length; i++) { acc += h[i]; if (acc >= target) return i; }
            return h.Length - 1;
        }

        private static float NiceMax(float v)
        {
            float[] steps = { 5, 10, 20, 25, 50, 75, 100, 150, 200, 300, 500, 750, 1000, 1500, 2000 };
            foreach (var s in steps) if (v <= s) return s;
            return 2000;
        }

        private static long NiceStep(double spanMs, int width, float minPx)
        {
            long[] steps = { 1000, 2000, 5000, 10000, 15000, 30000, 60000, 120000, 300000, 600000, 900000, 1800000, 3600000, 7200000, 10800000, 21600000, 43200000, 86400000, 172800000 };
            foreach (var st in steps) if (st / spanMs * width >= minPx) return st;
            return 604800000L;
        }

        private string TimeLabel(long t, long step)
        {
            var d = Session.ToLocal(t);
            if (step < 60000) return d.ToString("HH:mm:ss", IC);
            if (step >= 86400000) return d.ToString("ddd MMM d", IC);
            if (d.Hour == 0 && d.Minute == 0) return d.ToString("ddd HH:mm", IC);
            return d.ToString("HH:mm", IC);
        }

        private static GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void FillRound(Graphics g, Brush b, float x, float y, float w, float h, float r)
        {
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Round(x, y, w, h, r)) g.FillPath(b, p);
            g.SmoothingMode = old;
        }
    }
}
