using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>CPU, GPU and temperature over the last half hour, with the busy stretches shaded.</summary>
    internal sealed class HeatGraph : Control
    {
        List<HeatSample> _data = new List<HeatSample>();
        List<LoudMoment> _moments = new List<LoudMoment>();
        public int Minutes = 30;
        int _hoverX = -1;

        public HeatGraph()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        public void Set(List<HeatSample> d, List<LoudMoment> m) { _data = d; _moments = m; Invalidate(); }
        protected override void OnMouseMove(MouseEventArgs e) { _hoverX = e.X; Invalidate(); base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hoverX = -1; Invalidate(); base.OnMouseLeave(e); }

        static readonly Color CpuC = Color.FromArgb(34, 211, 238), GpuC = Color.FromArgb(168, 85, 247), TempC = Color.FromArgb(251, 146, 60), GTempC = Color.FromArgb(244, 114, 182);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            var plot = new RectangleF(Theme.F(44), Theme.F(26), Width - Theme.F(96), Height - Theme.F(50));
            if (plot.Width < 50 || plot.Height < 30) return;
            Theme.FillRound(g, Theme.Field, new RectangleF(plot.X - Theme.F(6), plot.Y - Theme.F(6), plot.Width + Theme.F(12), plot.Height + Theme.F(12)), Theme.F(8));
            DateTime end = DateTime.Now, start = end.AddMinutes(-Minutes);
            Func<DateTime, float> X = t => plot.X + (float)((t - start).TotalSeconds / (end - start).TotalSeconds) * plot.Width;
            Func<double, float> Y = v => plot.Bottom - (float)(Math.Max(0, Math.Min(100, v)) / 100.0) * plot.Height;
            Func<double, float> YT = c => plot.Bottom - (float)((Math.Max(20, Math.Min(100, c)) - 20) / 80.0) * plot.Height;   // 20..100 °C
            // grid
            var gp = Theme.Pen(Theme.A(Theme.TextFaint, 40), 1f);
            for (int p = 0; p <= 100; p += 25)
            {
                g.DrawLine(gp, plot.X, Y(p), plot.Right, Y(p));
                g.DrawString(p + "%", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, Y(p) - Theme.F(7), plot.X - Theme.F(8), Theme.F(14)), Theme.Right);
                g.DrawString((20 + p * 0.8).ToString("0") + "°", Theme.Tiny, Theme.Brush(Theme.A(TempC, 200)), new RectangleF(plot.Right + Theme.F(8), Y(p) - Theme.F(7), Theme.F(40), Theme.F(14)), Theme.Left);
            }
            for (int m = 0; m <= Minutes; m += Minutes >= 60 ? 15 : 5)
            {
                var t = end.AddMinutes(-m);
                g.DrawString(m == 0 ? "now" : m + " min", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(X(t) - Theme.F(30), plot.Bottom + Theme.F(6), Theme.F(60), Theme.F(14)), Theme.CenterMid);
            }
            // busy stretches
            foreach (var mo in _moments)
            {
                if (mo.End < start) continue;
                float x1 = Math.Max(plot.X, X(mo.Start)), x2 = Math.Min(plot.Right, X(mo.Open ? end : mo.End));
                if (x2 - x1 < 1) x2 = x1 + 2;
                using (var b = new SolidBrush(Theme.A(mo.Marked ? Theme.Accent : Theme.Warn, 34))) g.FillRectangle(b, x1, plot.Y, x2 - x1, plot.Height);
            }
            var pts = _data.Where(s => s.When >= start).ToList();
            if (pts.Count >= 2)
            {
                g.SetClip(plot);
                // One sample a second is several per pixel: average them into ~3 px buckets and smooth lightly,
                // otherwise every 1-second blip draws a spike and the lines turn into a zigzag.
                float bucket = Theme.F(3);
                Line(g, Smooth(pts, s => s.Gpu, X, Y, bucket), GpuC, true);
                Line(g, Smooth(pts, s => s.Cpu, X, Y, bucket), CpuC, true);
                var tp = Smooth(pts, s => !double.IsNaN(s.CpuTemp) ? s.CpuTemp : s.Temp, X, YT, bucket);
                if (tp.Length >= 2) Line(g, tp, TempC, false);
                var gt = Smooth(pts, s => s.GpuTemp, X, YT, bucket);
                if (gt.Length >= 2) Line(g, gt, GTempC, false);
                g.ResetClip();
            }
            // legend
            float lx = plot.X;
            foreach (var l in new[] { Tuple.Create("CPU", CpuC), Tuple.Create("GPU", GpuC), Tuple.Create("Temperature", TempC), Tuple.Create("GPU temperature", GTempC), Tuple.Create("Busy stretch", Theme.Warn) })
            {
                if (l.Item1 == "Temperature" && !_data.Any(s => !double.IsNaN(s.Temp) || !double.IsNaN(s.CpuTemp))) continue;
                if (l.Item1 == "GPU temperature" && !_data.Any(s => !double.IsNaN(s.GpuTemp))) continue;
                g.FillRectangle(Theme.Brush(l.Item2), lx, Theme.F(8), Theme.F(10), Theme.F(4));
                g.DrawString(l.Item1, Theme.Tiny, Theme.Brush(Theme.TextDim), lx + Theme.F(14), Theme.F(2));
                lx += Theme.F(22) + Theme.W(g, l.Item1, Theme.Tiny) + Theme.F(12);
            }
            // hover readout
            if (_hoverX >= plot.X && _hoverX <= plot.Right && pts.Count > 0)
            {
                var t = start.AddSeconds((_hoverX - plot.X) / plot.Width * (end - start).TotalSeconds);
                var s = pts.OrderBy(p => Math.Abs((p.When - t).TotalSeconds)).First();
                g.DrawLine(Theme.Pen(Theme.A(Theme.Text, 120), 1f), _hoverX, plot.Y, _hoverX, plot.Bottom);
                var lines = new List<string> { s.When.ToString("HH:mm:ss"), "CPU " + s.Cpu.ToString("0") + "%   GPU " + s.Gpu.ToString("0") + "%" };
                if (!double.IsNaN(s.CpuTemp)) lines.Add("CPU " + s.CpuTemp.ToString("0") + "°C");
                else if (!double.IsNaN(s.Temp)) lines.Add("Temperature " + s.Temp.ToString("0") + "°C");
                foreach (var f in s.Fans.Take(3)) lines.Add(f.Key + "  " + f.Value.ToString("N0") + " rpm");
                if (!double.IsNaN(s.GpuTemp)) lines.Add("GPU " + s.GpuTemp.ToString("0") + "°C" + (!double.IsNaN(s.GpuFan) ? ", GPU fan " + s.GpuFan.ToString("0") + "%" : ""));
                foreach (var a in s.TopCpu.Take(3)) lines.Add(a.Key + "  " + a.Value.ToString("0") + "% CPU");
                float w = lines.Max(l => Theme.W(g, l, Theme.UiSmall)) + Theme.F(16), h = lines.Count * Theme.F(16) + Theme.F(10);
                float bx = _hoverX + Theme.F(12); if (bx + w > Width) bx = _hoverX - w - Theme.F(12);
                var box = new RectangleF(bx, plot.Y + Theme.F(4), w, h);
                Theme.FillRound(g, Theme.Deep, box, Theme.F(6));
                Theme.DrawRound(g, Theme.Border, 1f, box, Theme.F(6));
                for (int i = 0; i < lines.Count; i++) g.DrawString(lines[i], i == 0 ? Theme.UiSmallBold : Theme.UiSmall, Theme.Brush(i == 0 ? Theme.Text : Theme.TextDim), box.X + Theme.F(8), box.Y + Theme.F(5) + i * Theme.F(16));
            }
        }

        /// <summary>Bucket by screen x (mean per bucket, NaN skipped), then a 5-tap weighted average. Gaps over 15 s break nothing; they're just bridged.</summary>
        internal static PointF[] Smooth(List<HeatSample> pts, Func<HeatSample, double> val, Func<DateTime, float> X, Func<double, float> Y, float bucket)
        {
            var xs = new List<float>(); var vs = new List<double>();
            float bx = float.NaN; double sum = 0; int n = 0; float xsum = 0;
            foreach (var s in pts)
            {
                double v = val(s); if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                float x = X(s.When);
                if (n > 0 && x - bx >= bucket) { xs.Add(xsum / n); vs.Add(sum / n); n = 0; sum = 0; xsum = 0; }
                if (n == 0) bx = x;
                sum += v; xsum += x; n++;
            }
            if (n > 0) { xs.Add(xsum / n); vs.Add(sum / n); }
            var outp = new PointF[xs.Count];
            double[] w = { 1, 2, 3, 2, 1 };
            for (int i = 0; i < xs.Count; i++)
            {
                double a = 0, ws = 0;
                for (int k = -2; k <= 2; k++) { int j = i + k; if (j < 0 || j >= xs.Count) continue; a += vs[j] * w[k + 2]; ws += w[k + 2]; }
                outp[i] = new PointF(xs[i], Y(a / ws));
            }
            return outp;
        }

        static void Line(Graphics g, PointF[] p, Color c, bool fill)
        {
            if (p.Length < 2) return;
            if (fill)
                using (var path = new GraphicsPath())
                {
                    path.AddLines(p);
                    float bottom = 100000;
                    path.AddLine(p[p.Length - 1].X, p[p.Length - 1].Y, p[p.Length - 1].X, bottom);
                    path.AddLine(p[p.Length - 1].X, bottom, p[0].X, bottom);
                    path.CloseFigure();
                    using (var b = new SolidBrush(Theme.A(c, 28))) g.FillPath(b, path);
                }
            g.DrawLines(Theme.Pen(c, Theme.F(1.6f)), p);
        }
    }

    internal sealed class HeatView : Control
    {
        readonly Card _card = new Card("HEAT & FANS");
        public readonly ButtonRow Bar = new ButtonRow();
        public readonly FlatButton Mark = new FlatButton("My Fans Just Kicked Up") { Glyph = "dot", On = true, OnColor = Theme.Warn };
        public readonly PillTabs Span = new PillTabs("30 Min", "2 Hours") { Height = Theme.S(30) };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly HeatGraph Graph = new HeatGraph { Dock = DockStyle.Top };
        public readonly ChangeList Now = new ChangeList(), Moments = new ChangeList();
        readonly Panel _cols = new Panel { Dock = DockStyle.Fill };

        public HeatView()
        {
            BackColor = Theme.Bg;
            _card.Dock = DockStyle.Fill;
            _card.SetSubtitle("What makes your PC work hard (that's what spins the fans up)");
            Bar.Dock = DockStyle.Top;
            Bar.AddLeft(Mark); Bar.AddLeft(_status);
            Bar.AddRight(Span);
            _cols.BackColor = Theme.Panel;
            _cols.Controls.Add(Now); _cols.Controls.Add(Moments);
            _cols.Resize += (s, e) =>
            {
                int gap = Theme.S(14), w = (_cols.ClientSize.Width - gap) * 2 / 5;
                Now.SetBounds(0, 0, w, _cols.ClientSize.Height);
                Moments.SetBounds(w + gap, 0, _cols.ClientSize.Width - w - gap, _cols.ClientSize.Height);
            };
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.S(10), Theme.S(2), Theme.S(6), Theme.S(4)) };
            body.Controls.Add(_cols);
            body.Controls.Add(Graph);
            body.Resize += (s, e) => Graph.Height = Math.Max(Theme.S(170), Math.Min(Theme.S(380), (int)(body.Height * 0.38)));
            _card.Controls.Add(body);
            _card.Controls.Add(Bar);
            Controls.Add(_card);
        }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    internal sealed partial class MainForm
    {
        HeatView _heatView;
        HeatMonitor _heat;
        double _lastHeatView;

        void BuildHeatTab()
        {
            _heatView = new HeatView { Dock = DockStyle.Fill, Visible = false };
            _heat = new HeatMonitor(_demo);
            _heat.Start();
            _heatView.Mark.Click += (s, e) =>
            {
                var m = _heat.Mark();
                RefreshHeatView();
                var top = m.Top(m.CpuByApp, 1).Concat(m.Top(m.GpuByApp, 1)).OrderByDescending(k => k.Value).FirstOrDefault();
                Flash(top.Key != null ? "Marked: " + top.Key + " was the busiest" : "Marked: nothing was busy");
            };
            _heatView.Span.SelectedChanged += (s, e) => { _heatView.Graph.Minutes = _heatView.Span.Selected == 0 ? 30 : 120; RefreshHeatView(); };
        }

        static string Also(IEnumerable<string> names) { var l = names.ToList(); return l.Count > 0 ? "  +  " + string.Join(", ", l) : ""; }

        static string Pct(double v) { return v.ToString(v < 10 ? "0.0" : "0") + "%"; }

        void RefreshHeatView()
        {
            List<HeatSample> hist; List<LoudMoment> moments;
            lock (_heat.Sync) { hist = _heat.History.ToList(); moments = _heat.Moments.ToList(); }
            _heatView.Graph.Set(hist, moments);
            var last = hist.LastOrDefault();

            // ---- busy right now
            var now = new List<ChangeItem>();
            now.Add(ChangeItem.Header("BUSY RIGHT NOW", last == null ? "Measuring…" : "CPU " + Pct(last.Cpu) + (_heat.HasGpu || !double.IsNaN(last.GpuTemp) ? "  ·  GPU " + Pct(last.Gpu) : "") + (last.Clock > 0 ? "  ·  clock " + last.Clock.ToString("0") + "% of base" : ""), 0));
            if (last != null)
            {
                foreach (var a in last.TopCpu.Take(6))
                    now.Add(new ChangeItem { Dot = Color.FromArgb(34, 211, 238), Title = a.Key, Line2 = HeatMonitor.Explain(a.Key) ?? "CPU", Right = Pct(a.Value) + " CPU", RightColor = a.Value >= 25 ? Theme.Warn : Theme.Text });
                foreach (var a in last.TopGpu.Where(x => x.Value >= 3).Take(4))
                    now.Add(new ChangeItem { Dot = Color.FromArgb(168, 85, 247), Title = a.Key, Line2 = "Using the graphics card", Right = Pct(a.Value) + " GPU", RightColor = a.Value >= 50 ? Theme.Warn : Theme.Text });
                if (last.TopCpu.Count == 0 && last.TopGpu.Count == 0) now.Add(ChangeItem.Note("Nothing busy. Your PC is idling.", 0));
            }
            now.Add(ChangeItem.Header("FANS & TEMPERATURES", null, 0));
            if (last != null)
            {
                if (!double.IsNaN(last.CpuTemp)) now.Add(new ChangeItem { Dot = Color.FromArgb(251, 146, 60), Title = "CPU", Line2 = "Temperature", Right = last.CpuTemp.ToString("0") + "°C", RightColor = last.CpuTemp >= 85 ? Theme.Bad : last.CpuTemp >= 75 ? Theme.Warn : Theme.Text });
                foreach (var f in last.Fans)
                    now.Add(new ChangeItem { Dot = Theme.Accent, Title = f.Key, Line2 = "Fan speed", Right = f.Value.ToString("N0") + " rpm" });
                if (!double.IsNaN(last.GpuTemp)) now.Add(new ChangeItem { Dot = Color.FromArgb(244, 114, 182), Title = _heat.GpuName ?? "Graphics card", Line2 = "Temperature" + (!double.IsNaN(last.GpuFan) ? " · fan " + last.GpuFan.ToString("0") + "%" : ""), Right = last.GpuTemp.ToString("0") + "°C" });
                if (double.IsNaN(last.CpuTemp) && !double.IsNaN(last.Temp)) now.Add(ChangeItem.Note("Windows' temperature sensor: " + last.Temp.ToString("0") + "°C (often the motherboard, not the CPU itself).", 0));
            }
            if (!_heat.HasFans)
            {
                bool running = !_demo && SensorBridge.Running();
                bool installed = running || (!_demo && SensorBridge.FindExe() != null);
                if (running)
                    now.Add(new ChangeItem
                    {
                        IsHeader = true, Title = "LIBREHARDWAREMONITOR IS RUNNING, BUT ALLSCOPE CAN'T READ IT YET",
                        Line2 = "Newer versions only share their sensors through their small built-in web server, which is off by default. Turn it on once and fans show up here (it stays on).",
                        Button = "Turn It On for Me", ButtonColor = Theme.Accent, Click = () => TurnOnLhmWebServer(),
                        Button2 = "Do It Myself", Click2 = () => DarkDialog.Info(this, "Turn on LibreHardwareMonitor's web server",
                            "1. Open LibreHardwareMonitor (it may be in the tray by the clock).\n2. Options menu → Remote Web Server → Run.\n3. Leave the port at " + SensorBridge.Port + " and leave authentication off.\n4. If Windows Firewall asks, \"Private networks\" is enough (or Cancel: AllScope reads it on this PC only).\n\nFans appear here within a few seconds." +
                            (string.IsNullOrEmpty(SensorBridge.Problem) ? "" : "\n\nWhat AllScope tried:\n" + SensorBridge.Problem)),
                    });
                else
                    now.Add(new ChangeItem
                    {
                        IsHeader = true, Title = "FAN SPEEDS NEED A HELPER",
                        Line2 = installed ? "LibreHardwareMonitor is installed but not running. Start it and AllScope shows every fan." : "Reading fans needs a hardware driver. LibreHardwareMonitor (free, open source) has one; AllScope reads it.",
                        Button = installed ? "Start It" : "Set Up Fan Speeds…", ButtonColor = Theme.Accent, Click = () => SetUpFanSensors(),
                    });
            }
            _heatView.Now.SetItems(now);

            // ---- busy stretches
            var mi = new List<ChangeItem>();
            var list = moments.OrderByDescending(m => m.Start).ToList();
            mi.Add(ChangeItem.Header("BUSY STRETCHES  ·  " + list.Count, "When CPU stayed over 50% or GPU over 60% (fans usually follow), and when you pressed \"My Fans Just Kicked Up\". Newest first.", 0));
            if (list.Count == 0) mi.Add(ChangeItem.Note("None yet. AllScope keeps watching while it's open, even on other tabs.", 0));
            foreach (var m in list.Take(60))
            {
                var tc = m.Top(m.CpuByApp, 3); var tg = m.Top(m.GpuByApp, 2);
                var lead = tc.Concat(tg).OrderByDescending(k => k.Value).FirstOrDefault();
                string who = lead.Key ?? "nothing in particular";
                string why = lead.Key != null ? HeatMonitor.Explain(lead.Key) : null;
                var dur = (m.Open ? DateTime.Now : m.End) - m.Start;
                mi.Add(new ChangeItem
                {
                    Dot = m.Marked ? Theme.Accent : m.Open ? Theme.Bad : Theme.Warn,
                    Title = (m.Marked ? "You marked: " : m.Open ? "Now: " : "") + who + Also(tc.Concat(tg).Where(k => k.Key != lead.Key && k.Value >= 8).Select(k => k.Key).Distinct().Take(2)),
                    Line2 = why ?? "CPU peak " + Pct(m.PeakCpu) + "  ·  GPU peak " + Pct(m.PeakGpu),
                    Line3 = "CPU peak " + Pct(m.PeakCpu) + "  ·  GPU peak " + Pct(m.PeakGpu) + (!double.IsNaN(m.PeakTemp) ? "  ·  " + m.PeakTemp.ToString("0") + "°C" : "") + (!double.IsNaN(m.PeakGpuTemp) ? "  ·  GPU " + m.PeakGpuTemp.ToString("0") + "°C" : "") + (m.PeakFan > 0 ? "  ·  fans up to " + m.PeakFan.ToString("N0") + " rpm" : "")
                        + "  ·  " + string.Join(", ", tc.Select(k => k.Key + " " + Pct(k.Value))),
                    Right = m.Start.Date == DateTime.Today ? m.Start.ToString("HH:mm") : m.Start.ToString("MMM d HH:mm"),
                    Right2 = dur.TotalMinutes >= 1 ? (int)dur.TotalMinutes + " min " + dur.Seconds + " s" : (int)dur.TotalSeconds + " s",
                });
            }
            _heatView.Moments.SetItems(mi);

            if (last != null)
                _heatView.SetStatus("CPU " + Pct(last.Cpu) + "  ·  GPU " + Pct(last.Gpu) + (!double.IsNaN(last.Temp) ? "  ·  " + last.Temp.ToString("0") + "°C" : "") + (!double.IsNaN(last.GpuTemp) ? "  ·  GPU " + last.GpuTemp.ToString("0") + "°C" : ""),
                    last.Cpu >= 50 || last.Gpu >= 60 ? Theme.Warn : Theme.TextDim);
            UpdateHeatTag(last);
        }

        void UpdateHeatTag(HeatSample last)
        {
            if (last == null) return;
            double t = !double.IsNaN(last.Temp) ? last.Temp : last.GpuTemp;
            string tag = !double.IsNaN(t) ? t.ToString("0") + "°" : Pct(last.Cpu);
            _tabs.SetTag(TabStrip.Heat, tag, last.Cpu >= 50 || last.Gpu >= 60 ? Theme.Warn : Theme.TextFaint, Color.Empty);
        }
    }
}

namespace AllScope
{
    internal sealed partial class MainForm
    {
        DriveSummary _sysDrive; DateTime _sysDriveAt;

        /// <summary>The Windows drive's size and free space (read every 10 s; cheap).</summary>
        DriveSummary SystemDrive()
        {
            if (_demo) return new DriveSummary { Root = @"C:\", Total = 1000L << 30, Free = 212L << 30, IsSystem = true };
            if (_sysDrive != null && (DateTime.Now - _sysDriveAt).TotalSeconds < 10) return _sysDrive;
            try
            {
                string w = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var d = new System.IO.DriveInfo(string.IsNullOrEmpty(w) ? "/" : System.IO.Path.GetPathRoot(w));
                _sysDrive = new DriveSummary { Root = d.RootDirectory.FullName, Total = d.TotalSize, Free = d.AvailableFreeSpace, IsSystem = true };
            }
            catch { _sysDrive = null; }
            _sysDriveAt = DateTime.Now;
            return _sysDrive;
        }

        /// <summary>
        /// Closes LibreHardwareMonitor, switches on its web server in its own settings file (port 8085, no password),
        /// and starts it again. It runs as administrator, so this needs one admin prompt.
        /// </summary>
        void TurnOnLhmWebServer()
        {
            if (_demo) { DarkDialog.Info(this, "Demo mode", "Made-up data: nothing is changed."); return; }
            string exe = SensorBridge.FindExe();
            if (!DarkDialog.Confirm(this, "Turn on LibreHardwareMonitor's web server?",
                "AllScope closes LibreHardwareMonitor for a moment, switches on Options → Remote Web Server in its settings (port " + SensorBridge.Port + ", no password), and starts it again.\n\nIt only shares sensor readings (temperatures, fans, loads). If Windows Firewall asks, you can choose Cancel: AllScope reads it on this PC.",
                null, "Turn It On", Theme.Accent)) return;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            sb.AppendLine("$p = Get-Process LibreHardwareMonitor -ErrorAction SilentlyContinue | Select-Object -First 1");
            sb.AppendLine("$exe = $null; if ($p) { try { $exe = $p.MainModule.FileName } catch { } }");
            if (exe != null) sb.AppendLine("if (-not $exe) { $exe = " + Q(exe) + " }");
            sb.AppendLine("if (-not $exe) { $f = Get-ChildItem -Path (Join-Path $env:LOCALAPPDATA 'Microsoft\\WinGet\\Packages'), (Join-Path $env:ProgramFiles 'WinGet\\Packages'), (Join-Path $env:ProgramFiles 'LibreHardwareMonitor') -Recurse -Filter LibreHardwareMonitor.exe -ErrorAction SilentlyContinue | Select-Object -First 1; if ($f) { $exe = $f.FullName } }");
            sb.AppendLine("if (-not $exe) { Write-Host 'Could not find LibreHardwareMonitor.exe. Turn it on yourself: Options > Remote Web Server > Run.' -ForegroundColor Yellow; return }");
            sb.AppendLine("Write-Host ('Using ' + $exe)");
            sb.AppendLine("Get-Process LibreHardwareMonitor -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null }");
            sb.AppendLine("Start-Sleep -Seconds 2");
            sb.AppendLine("Get-Process LibreHardwareMonitor -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("Start-Sleep -Milliseconds 800");
            sb.AppendLine("$cfg = Join-Path (Split-Path $exe) 'LibreHardwareMonitor.config'");
            sb.AppendLine("[xml]$x = if (Test-Path $cfg) { Get-Content -Raw -LiteralPath $cfg } else { '<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><appSettings /></configuration>' }");
            sb.AppendLine("$as = $x.configuration.SelectSingleNode('appSettings'); if (-not $as) { $as = $x.CreateElement('appSettings'); $x.configuration.AppendChild($as) | Out-Null }");
            sb.AppendLine("function SetKey($k, $v) { $n = $as.SelectSingleNode(\"add[@key='$k']\"); if (-not $n) { $n = $x.CreateElement('add'); $n.SetAttribute('key', $k); $as.AppendChild($n) | Out-Null }; $n.SetAttribute('value', $v) }");
            sb.AppendLine("SetKey 'runWebServerMenuItem' 'true'; SetKey 'listenerPort' '" + SensorBridge.Port + "'; SetKey 'authenticationEnabled' 'false'");
            sb.AppendLine("$x.Save($cfg); Write-Host 'Web server switched on in its settings.' -ForegroundColor Green");
            sb.AppendLine("Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe)");
            sb.AppendLine("Write-Host 'Started again. Fans appear in AllScope within a few seconds.' -ForegroundColor Green");
            sb.AppendLine("Write-Host 'If they do not: in LibreHardwareMonitor open Options > Remote Web Server and make sure Run is ticked.'");
            string err = RunVisibleScript("LibreHardwareMonitor web server", sb.ToString(), true);
            if (err != null) DarkDialog.Info(this, "Couldn't finish", err + "\n\nYou can do it yourself: LibreHardwareMonitor → Options → Remote Web Server → Run.");
        }

        /// <summary>Asks before installing anything: LibreHardwareMonitor via winget, then starts it.</summary>
        void SetUpFanSensors()
        {
            if (_demo) { DarkDialog.Info(this, "Demo mode", "Made-up data: nothing is installed."); return; }
            string exe = SensorBridge.FindExe();
            if (exe != null)
            {
                try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(exe) })) { } }
                catch (Exception ex) { DarkDialog.Info(this, "Couldn't start it", ex.Message); return; }
                DarkDialog.Info(this, "LibreHardwareMonitor started", "Fans show up here within a few seconds.\n\nSo it's always there: in LibreHardwareMonitor's Options menu, tick Start Minimized, Minimize To Tray and Run On Windows Startup.");
                return;
            }
            string body = "Windows has no built-in way to read CPU and case fan speeds; it takes a small hardware-access driver. LibreHardwareMonitor is a free, open-source monitor that has one, and AllScope reads its sensors (fans, CPU temperature) while it runs.\n\n" +
                "AllScope installs it with Windows' own package manager (winget) in a PowerShell window, then starts it.\n\n" +
                "Afterwards, in its Options menu tick Start Minimized, Minimize To Tray and Run On Windows Startup so it's always there.";
            if (!DarkDialog.Confirm(this, "Install LibreHardwareMonitor for fan speeds?", body, "It loads a hardware driver; a few antivirus tools warn about that kind of driver.", "Install It", Theme.Accent)) return;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("winget install -e --id LibreHardwareMonitor.LibreHardwareMonitor --accept-package-agreements --accept-source-agreements");
            sb.AppendLine("$exe = Get-ChildItem -Path (Join-Path $env:LOCALAPPDATA 'Microsoft\\WinGet\\Packages'), (Join-Path $env:ProgramFiles 'WinGet\\Packages') -Recurse -Filter LibreHardwareMonitor.exe -ErrorAction SilentlyContinue | Select-Object -First 1");
            sb.AppendLine("if ($exe) { Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName; Write-Host 'Started. Fans appear in AllScope in a few seconds.' -ForegroundColor Green } else { Write-Host 'Installed, but AllScope could not find it to start it: open LibreHardwareMonitor from the Start menu.' -ForegroundColor Yellow }");
            string err = RunVisibleScript("Installing LibreHardwareMonitor", sb.ToString(), true);
            if (!string.IsNullOrEmpty(err)) DarkDialog.Info(this, "Couldn't start PowerShell", err);
        }

        double FanRpm() { var s = HeatNow(); return s != null && s.Fans.Count > 0 ? s.Fans.Max(f => f.Value) : double.NaN; }
        double CpuSensorTemp() { var s = HeatNow(); return s != null ? s.CpuTemp : double.NaN; }

        HeatSample HeatNow() { if (_heat == null) return null; lock (_heat.Sync) return _heat.History.LastOrDefault(); }

        /// <summary>The most meaningful temperature we have: a real CPU sensor, then Windows' zone, then the GPU.</summary>
        double HeatTemp(HeatSample s)
        {
            double cpu = CpuSensorTemp();
            if (!double.IsNaN(cpu)) return cpu;
            return !double.IsNaN(s.Temp) ? s.Temp : s.GpuTemp;
        }
    }
}

namespace AllScope
{
    internal sealed partial class MainForm
    {
        /// <summary>
        /// "Reads from disk" explained: Windows counts the page file AND programs loading files the same way, so a
        /// spike with plenty of free RAM is just something loading. Shows what was reading at the recent spikes.
        /// </summary>
        void ShowReadsExplanation()
        {
            var x = _memView.Latest;
            bool ramShort = x.TotalPhys > 0 && (x.AvailPct < 10 || x.CommitPct > 90);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Windows' \"pages read from disk\" counts two different things the same way:");
            sb.AppendLine("  • memory that was pushed out to the page file and is needed again (only happens when RAM runs short; that's what causes stutter), and");
            sb.AppendLine("  • programs loading their files into memory: a game streaming a level, an app starting, an update installing, a virus scan.");
            sb.AppendLine();
            if (x.TotalPhys > 0)
                sb.AppendLine("Right now: " + (float.IsNaN(x.HardFaultsPerSec) ? "?" : Math.Round(x.HardFaultsPerSec).ToString()) + " reads/s with " + Math.Round(x.AvailPct) + "% of your RAM free" +
                    (ramShort ? ", which is short, so some of it really is the page file." : ", so it's files loading, not the page file."));
            List<HeatSample> hist;
            lock (_heat.Sync) hist = _heat.History.ToList();
            var spikes = new List<HeatSample>();
            foreach (var s in hist.Where(h => !double.IsNaN(h.PageReads) && h.PageReads >= 300).Reverse())
                if (spikes.Count == 0 || (spikes[spikes.Count - 1].When - s.When).TotalSeconds > 60) { spikes.Add(s); if (spikes.Count >= 8) break; }
            sb.AppendLine();
            if (spikes.Count == 0) sb.AppendLine("No big spikes in the last " + (hist.Count > 0 ? Math.Max(1, (int)(DateTime.Now - hist[0].When).TotalMinutes) + " minutes" : "while") + " AllScope has been watching.");
            else
            {
                sb.AppendLine("Recent spikes and what was reading from disk at the time:");
                foreach (var s in spikes)
                {
                    string who = s.TopRead.Count > 0 ? string.Join(", ", s.TopRead.Take(3).Select(k => k.Key + " " + Theme.Bytes((long)k.Value) + "/s")) : "nothing stood out (Windows itself)";
                    sb.AppendLine("  " + s.When.ToString("HH:mm:ss") + "  " + Math.Round(s.PageReads) + "/s  →  " + who);
                }
            }
            sb.AppendLine();
            if (ramShort)
                sb.AppendLine("To get rid of the page-file part: close apps you aren't using before gaming (the Memory tab's Clean up lists idle ones), and check the leaks it finds. If it happens often, more RAM is the real fix.");
            else
                sb.AppendLine("Nothing to clean up: with free RAM these reads are normal and don't come from the page file. If a spike lines up with a stutter in a game, the reader listed above is the culprit (often Windows Search indexing, a Defender scan or a launcher updating in the background); pause it or let it finish first.");
            sb.AppendLine();
            sb.Append("Page file tip: leave it \"System managed\" on your fastest SSD. Turning it off doesn't make these reads go away and can make games crash when RAM fills up.");
            DarkDialog.Info(this, "What \"reads from disk\" means", sb.ToString());
        }
    }
}
