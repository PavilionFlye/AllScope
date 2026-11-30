using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// The precise mic view on the Audio tab: your voice's spectrum (live + average while talking), a dBFS level
    /// meter with peak hold, and "Compare": freeze the average, change the mic chain, and the bottom strip shows
    /// exactly how much each frequency moved (with a dashed line for what the chain says it should be).
    /// </summary>
    internal sealed class MicScope : Control
    {
        public MicAnalyzer Source;
        /// <summary>Current mic chain response at f (dB), for the dashed "expected" line.</summary>
        public Func<double, double> ChainAt;
        double[] _snap, _snapChain;
        readonly double[] _live = new double[MicAnalyzer.Points], _avg = new double[MicAnalyzer.Points];
        bool _haveAvg;
        int _hoverX = -1;
        public string Hint = "Turn on the analyzer and talk normally.";

        const double Lo = 40, Hi = 16000, Floor = -96, TopDb = 0;
        const int DiffRange = 6;   // the strip shows ±6 dB: mic tweaks are 2-3 dB

        public MicScope()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        public bool HasSnapshot { get { return _snap != null; } }

        /// <summary>Freeze the current average as "before". Returns false until there's enough talk to compare.</summary>
        public bool Snapshot()
        {
            if (Source == null) return false;
            var live = new double[MicAnalyzer.Points]; var avg = new double[MicAnalyzer.Points];
            if (!Source.Read(live, avg)) return false;
            _snap = avg;
            _snapChain = MicAnalyzer.Freq.Select(f => ChainAt == null ? 0 : ChainAt(f)).ToArray();
            Invalidate();
            return true;
        }
        public void ClearSnapshot() { _snap = null; _snapChain = null; Invalidate(); }

        public void Tick()
        {
            if (Source != null) _haveAvg = Source.Read(_live, _avg);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e) { _hoverX = e.X; Invalidate(); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hoverX = -1; Invalidate(); base.OnMouseLeave(e); }

        static readonly Color LiveC = Color.FromArgb(94, 234, 212), AvgC = Color.FromArgb(56, 189, 248), SnapC = Color.FromArgb(148, 163, 184), DiffC = Color.FromArgb(251, 191, 36);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            float meterW = Theme.F(64);
            var all = new RectangleF(Theme.F(38), Theme.F(8), Width - Theme.F(38) - meterW - Theme.F(14), Height - Theme.F(28));
            if (all.Width < 80 || all.Height < 60) return;
            bool diff = _snap != null;
            float diffH = diff ? Math.Max(Theme.F(46), all.Height * 0.36f) : 0;
            var plot = new RectangleF(all.X, all.Y, all.Width, all.Height - (diff ? diffH + Theme.F(10) : 0));
            var dplot = new RectangleF(all.X, plot.Bottom + Theme.F(10), all.Width, diffH);
            Func<double, float> X = f => plot.X + (float)((Math.Log10(f) - Math.Log10(Lo)) / (Math.Log10(Hi) - Math.Log10(Lo)) * plot.Width);
            Func<double, float> Y = db => plot.Bottom - (float)((Math.Max(Floor, Math.Min(TopDb, db)) - Floor) / (TopDb - Floor)) * plot.Height;
            Theme.FillRound(g, Theme.Field, new RectangleF(plot.X - Theme.F(4), plot.Y - Theme.F(4), plot.Width + Theme.F(8), plot.Height + Theme.F(8)), Theme.F(6));
            var grid = Theme.Pen(Theme.A(Theme.TextFaint, 36), 1f);
            for (int db = -90; db <= 0; db += 15)
            {
                g.DrawLine(grid, plot.X, Y(db), plot.Right, Y(db));
                if (plot.Height > Theme.F(90) || db % 30 == 0)
                    g.DrawString(db.ToString(), Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, Y(db) - Theme.F(7), plot.X - Theme.F(6), Theme.F(14)), Theme.Right);
            }
            var lastPlot = diff ? dplot : plot;
            foreach (var f in new[] { 50, 100, 200, 500, 1000, 2000, 5000, 10000 })
            {
                g.DrawLine(grid, X(f), plot.Y, X(f), plot.Bottom);
                if (diff) g.DrawLine(grid, X(f), dplot.Y, X(f), dplot.Bottom);
                g.DrawString(f >= 1000 ? (f / 1000) + "k" : f.ToString(), Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(X(f) - Theme.F(20), lastPlot.Bottom + Theme.F(6), Theme.F(40), Theme.F(14)), Theme.CenterMid);
            }
            g.DrawString("dBFS", Theme.Tiny, Theme.Brush(Theme.TextFaint), plot.X + Theme.F(4), plot.Y + Theme.F(2));

            var fr = MicAnalyzer.Freq;
            if (Source != null)
            {
                g.SetClip(plot);
                // live: filled, faint
                var lp = fr.Select((f, i) => new PointF(X(f), Y(_live[i]))).ToArray();
                using (var path = new GraphicsPath())
                {
                    path.AddLines(lp); path.AddLine(lp[lp.Length - 1].X, lp[lp.Length - 1].Y, lp[lp.Length - 1].X, plot.Bottom + 2); path.AddLine(lp[lp.Length - 1].X, plot.Bottom + 2, lp[0].X, plot.Bottom + 2); path.CloseFigure();
                    using (var b = new SolidBrush(Theme.A(LiveC, 34))) g.FillPath(b, path);
                }
                g.DrawLines(Theme.Pen(Theme.A(LiveC, 140), Theme.F(1f)), lp);
                if (_snap != null)
                    using (var pen = new Pen(Theme.A(SnapC, 200), Theme.F(1.4f)) { DashStyle = DashStyle.Dash })
                        g.DrawLines(pen, fr.Select((f, i) => new PointF(X(f), Y(_snap[i]))).ToArray());
                if (_haveAvg) g.DrawLines(Theme.Pen(AvgC, Theme.F(2.2f)), fr.Select((f, i) => new PointF(X(f), Y(_avg[i]))).ToArray());
                g.ResetClip();
            }
            else
                g.DrawString(Hint, Theme.UiSmall, Theme.Brush(Theme.TextDim), plot, Theme.CenterMid);

            // legend
            float lx = plot.Right - Theme.F(4);
            foreach (var l in (diff ? new[] { Tuple.Create("before", SnapC), Tuple.Create("average voice", AvgC), Tuple.Create("live", LiveC) } : new[] { Tuple.Create("average voice", AvgC), Tuple.Create("live", LiveC) }))
            {
                float w = Theme.W(g, l.Item1, Theme.Tiny);
                lx -= w;
                g.DrawString(l.Item1, Theme.Tiny, Theme.Brush(Theme.TextDim), lx, plot.Y + Theme.F(2));
                lx -= Theme.F(14); g.FillRectangle(Theme.Brush(l.Item2), lx, plot.Y + Theme.F(8), Theme.F(10), Theme.F(3)); lx -= Theme.F(12);
            }

            // difference strip: average now minus "before", with the chain's expected change dashed
            double[] d = null;
            if (diff)
            {
                Func<double, float> YD = v => dplot.Y + dplot.Height / 2 - (float)(Math.Max(-DiffRange, Math.Min(DiffRange, v)) / DiffRange * dplot.Height / 2);
                Theme.FillRound(g, Theme.Field, new RectangleF(dplot.X - Theme.F(4), dplot.Y - Theme.F(4), dplot.Width + Theme.F(8), dplot.Height + Theme.F(8)), Theme.F(6));
                foreach (var v in new[] { -DiffRange / 2, 0, DiffRange / 2 })
                {
                    g.DrawLine(v == 0 ? Theme.Pen(Theme.A(Theme.TextFaint, 90), 1f) : grid, dplot.X, YD(v), dplot.Right, YD(v));
                    g.DrawString((v > 0 ? "+" : "") + v, Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, YD(v) - Theme.F(7), dplot.X - Theme.F(6), Theme.F(14)), Theme.Right);
                }
                g.SetClip(dplot);
                if (_haveAvg)
                {
                    d = Diff();
                    var dp = fr.Select((f, i) => new PointF(X(f), YD(d[i]))).ToArray();
                    using (var path = new GraphicsPath())
                    {
                        path.AddLines(dp); path.AddLine(dp[dp.Length - 1].X, dp[dp.Length - 1].Y, dp[dp.Length - 1].X, YD(0)); path.AddLine(dp[dp.Length - 1].X, YD(0), dp[0].X, YD(0)); path.CloseFigure();
                        using (var b = new SolidBrush(Theme.A(DiffC, 50))) g.FillPath(b, path);
                    }
                    g.DrawLines(Theme.Pen(DiffC, Theme.F(1.8f)), dp);
                }
                if (ChainAt != null && _snapChain != null)
                    using (var pen = new Pen(Theme.A(Theme.Text, 170), Theme.F(1.2f)) { DashStyle = DashStyle.Dash })
                        g.DrawLines(pen, fr.Select((f, i) => new PointF(X(f), YD(ChainAt(f) - _snapChain[i]))).ToArray());
                g.ResetClip();
                g.DrawString("change since \"before\" (dB)  ·  dashed: what the chain should do", Theme.Tiny, Theme.Brush(Theme.TextFaint), dplot.X + Theme.F(4), dplot.Y + Theme.F(1));
            }

            // level meter (dBFS) with the sweet spot for speech marked
            var m = new RectangleF(Width - meterW, all.Y, Theme.F(16), lastPlot.Bottom - all.Y);
            Func<double, float> YM = db => m.Bottom - (float)((Math.Max(-60, Math.Min(0, db)) + 60) / 60) * m.Height;
            Theme.FillRound(g, Theme.Field, m, Theme.F(4));
            using (var b = new SolidBrush(Theme.A(Theme.Good, 40))) g.FillRectangle(b, m.X, YM(-6), m.Width, YM(-24) - YM(-6));
            for (int db = -60; db <= 0; db += 12)
                g.DrawString(db.ToString(), Theme.Tiny, Theme.Brush(Theme.TextFaint), m.Right + Theme.F(4), YM(db) - Theme.F(7));
            if (Source != null)
            {
                double rms = Source.RmsDb, pk = Source.PeakDb, hold = Source.HoldDb;
                Color c = pk > -1 ? Theme.Bad : pk > -6 ? Theme.Warn : Theme.Good;
                if (rms > -60) g.FillRectangle(Theme.Brush(Theme.A(c, 230)), m.X + Theme.F(3), YM(rms), m.Width - Theme.F(6), m.Bottom - YM(rms));
                if (pk > -60) g.FillRectangle(Theme.Brush(Theme.A(c, 110)), m.X + Theme.F(3), YM(pk), m.Width - Theme.F(6), Math.Max(0, YM(rms) - YM(pk)));
                if (hold > -60) g.FillRectangle(Theme.Brush(Theme.Text), m.X, YM(hold) - 1, m.Width, Theme.F(2));
                // numbers under the plot
                // numbers along the top of the plot
                string t = "RMS " + Db(rms) + "   peak " + Db(hold) + (Source.Clips > 0 ? "   CLIPPED ×" + Source.Clips : "");
                float tx = plot.X + Theme.F(40);
                g.DrawString(t, Theme.TinyBold, Theme.Brush(Source.Clips > 0 ? Theme.Bad : Theme.Text), tx, plot.Y + Theme.F(2));
                string learn = !_haveAvg ? "talk for a few seconds…" : Source.Confidence < 1 ? "learning your voice " + (Source.Confidence * 100).ToString("0") + "%" : null;
                if (learn != null) g.DrawString(learn, Theme.Tiny, Theme.Brush(Theme.TextFaint), tx, plot.Y + Theme.F(16));
            }

            // hover
            if (Source != null && _hoverX >= plot.X && _hoverX <= plot.Right)
            {
                double f = Math.Pow(10, Math.Log10(Lo) + (_hoverX - plot.X) / plot.Width * (Math.Log10(Hi) - Math.Log10(Lo)));
                int i = Math.Max(0, Math.Min(MicAnalyzer.Points - 1, (int)Math.Round(12 * Math.Log(f / 40, 2))));
                g.DrawLine(Theme.Pen(Theme.A(Theme.Text, 110), 1f), _hoverX, plot.Y, _hoverX, lastPlot.Bottom);
                var lines = new List<string> { EqCurve.Hz(fr[i]) + " Hz", "live " + Db(_live[i]) };
                if (_haveAvg) lines.Add("average " + Db(_avg[i]));
                if (_snap != null && d != null) lines.Add("change " + (d[i] >= 0 ? "+" : "") + d[i].ToString("0.0") + " dB" + (ChainAt != null && _snapChain != null ? " (chain " + ((ChainAt(fr[i]) - _snapChain[i]) >= 0 ? "+" : "") + (ChainAt(fr[i]) - _snapChain[i]).ToString("0.0") + ")" : ""));
                float w = lines.Max(l => Theme.W(g, l, Theme.UiSmall)) + Theme.F(14), h = lines.Count * Theme.F(15) + Theme.F(8);
                float bx = _hoverX + Theme.F(10); if (bx + w > plot.Right) bx = _hoverX - w - Theme.F(10);
                var box = new RectangleF(bx, plot.Y + Theme.F(16), w, h);
                Theme.FillRound(g, Theme.Deep, box, Theme.F(5)); Theme.DrawRound(g, Theme.Border, 1f, box, Theme.F(5));
                for (int k = 0; k < lines.Count; k++) g.DrawString(lines[k], k == 0 ? Theme.UiSmallBold : Theme.UiSmall, Theme.Brush(k == 0 ? Theme.Text : Theme.TextDim), box.X + Theme.F(7), box.Y + Theme.F(4) + k * Theme.F(15));
            }
        }

        static string Db(double v) { return v <= -119 ? "—" : v.ToString("0.0") + " dB"; }

        /// <summary>Average now minus "before", smoothed over neighbouring points (a few dB of voice-to-voice noise otherwise).</summary>
        double[] Diff()
        {
            int n = MicAnalyzer.Points;
            var raw = new double[n];
            for (int i = 0; i < n; i++) raw[i] = double.IsNaN(_avg[i]) || double.IsNaN(_snap[i]) ? 0 : _avg[i] - _snap[i];
            // level-match: a louder or quieter sentence moves everything; take that out (median), keep the shape
            var sorted = raw.Skip(12).Take(n - 24).OrderBy(x => x).ToArray();
            double med = sorted.Length > 0 ? sorted[sorted.Length / 2] : 0;
            if (ChainAt != null && _snapChain != null)
            {
                // ...but the chain itself may shift the level (e.g. an air shelf): add back the chain's own median
                var cs = MicAnalyzer.Freq.Select((f, i) => ChainAt(f) - _snapChain[i]).Skip(12).Take(n - 24).OrderBy(x => x).ToArray();
                if (cs.Length > 0) med -= cs[cs.Length / 2];
            }
            var outp = new double[n];
            for (int i = 0; i < n; i++)
            {
                double s = 0, w = 0;
                for (int k = -3; k <= 3; k++) { int j = i + k; if (j < 0 || j >= n) continue; double wk = 4 - Math.Abs(k); s += (raw[j] - med) * wk; w += wk; }
                outp[i] = s / w;
            }
            return outp;
        }
    }
}
