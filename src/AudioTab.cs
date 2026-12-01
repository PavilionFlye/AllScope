using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AllScope
{
    /// <summary>A sound device Windows knows about (from its own list in the registry).</summary>
    internal sealed class AudioDevice
    {
        public string Guid, Name, Interface;
        public bool Capture;
        public string Display { get { return Name + (string.IsNullOrEmpty(Interface) ? "" : " (" + Interface + ")"); } }
        public bool LooksFocusrite { get { return (Display ?? "").IndexOf("focusrite", StringComparison.OrdinalIgnoreCase) >= 0 || (Display ?? "").IndexOf("scarlett", StringComparison.OrdinalIgnoreCase) >= 0; } }
    }

    /// <summary>One parametric filter (what AutoEq files and the mic chain use).</summary>
    internal sealed class EqFilter
    {
        public string Type = "PK";   // PK, LSC, HSC, HP
        public double Fc, Gain, Q = 0.71;
        public string ToApo()
        {
            var ci = CultureInfo.InvariantCulture;
            if (Type == "HP") return "Filter: ON HP Fc " + Fc.ToString("0.#", ci) + " Hz";
            return "Filter: ON " + Type + " Fc " + Fc.ToString("0.#", ci) + " Hz Gain " + Gain.ToString("0.0", ci) + " dB Q " + Q.ToString("0.00", ci);
        }

        /// <summary>Magnitude in dB at frequency f (RBJ cookbook biquads at 48 kHz), for drawing the curve.</summary>
        public double DbAt(double f)
        {
            double fs = 48000, w0 = 2 * Math.PI * Fc / fs, cos = Math.Cos(w0), sin = Math.Sin(w0), A = Math.Pow(10, Gain / 40), alpha = sin / (2 * Math.Max(0.1, Q));
            double b0, b1, b2, a0, a1, a2;
            switch (Type)
            {
                case "LSC":
                    { double sq = 2 * Math.Sqrt(A) * alpha; b0 = A * ((A + 1) - (A - 1) * cos + sq); b1 = 2 * A * ((A - 1) - (A + 1) * cos); b2 = A * ((A + 1) - (A - 1) * cos - sq); a0 = (A + 1) + (A - 1) * cos + sq; a1 = -2 * ((A - 1) + (A + 1) * cos); a2 = (A + 1) + (A - 1) * cos - sq; }
                    break;
                case "HSC":
                    { double sq = 2 * Math.Sqrt(A) * alpha; b0 = A * ((A + 1) + (A - 1) * cos + sq); b1 = -2 * A * ((A - 1) + (A + 1) * cos); b2 = A * ((A + 1) + (A - 1) * cos - sq); a0 = (A + 1) - (A - 1) * cos + sq; a1 = 2 * ((A - 1) - (A + 1) * cos); a2 = (A + 1) - (A - 1) * cos - sq; }
                    break;
                case "HP":
                    b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = (1 + cos) / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha;
                    break;
                default:
                    b0 = 1 + alpha * A; b1 = -2 * cos; b2 = 1 - alpha * A; a0 = 1 + alpha / A; a1 = -2 * cos; a2 = 1 - alpha / A;
                    break;
            }
            double w = 2 * Math.PI * f / fs;
            double cr = Math.Cos(w), ci2 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            double nr = b0 + b1 * cr + b2 * c2, ni = -(b1 * ci2 + b2 * s2);
            double dr = a0 + a1 * cr + a2 * c2, di = -(a1 * ci2 + a2 * s2);
            double mag = Math.Sqrt((nr * nr + ni * ni) / (dr * dr + di * di));
            return 20 * Math.Log10(Math.Max(1e-9, mag));
        }

        /// <summary>Reads AutoEq / REW style lines: "Preamp: -6.4 dB" and "Filter 1: ON PK Fc 105 Hz Gain 5.5 dB Q 0.70".</summary>
        public static List<EqFilter> Parse(string text, out double preamp)
        {
            preamp = 0;
            var list = new List<EqFilter>();
            var ci = CultureInfo.InvariantCulture;
            foreach (var raw in text.Split('\n'))
            {
                string l = raw.Trim();
                var pm = Regex.Match(l, @"^Preamp:\s*(-?[0-9.]+)\s*dB", RegexOptions.IgnoreCase);
                if (pm.Success) { preamp += double.Parse(pm.Groups[1].Value, ci); continue; }
                var m = Regex.Match(l, @"^Filter\s*\d*:\s*ON\s+(PK|PEQ|LSC|HSC|LS|HS|HP|HPQ)\b.*?Fc\s+([0-9.]+)\s*Hz(?:.*?Gain\s+(-?[0-9.]+)\s*dB)?(?:.*?Q\s+([0-9.]+))?", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string t = m.Groups[1].Value.ToUpperInvariant();
                t = t == "PEQ" ? "PK" : t == "LS" ? "LSC" : t == "HS" ? "HSC" : t == "HPQ" ? "HP" : t;
                list.Add(new EqFilter
                {
                    Type = t, Fc = double.Parse(m.Groups[2].Value, ci),
                    Gain = m.Groups[3].Success ? double.Parse(m.Groups[3].Value, ci) : 0,
                    Q = m.Groups[4].Success ? double.Parse(m.Groups[4].Value, ci) : 0.71,
                });
            }
            return list;
        }
    }

    /// <summary>
    /// Talks to Equalizer APO (free, open source), the Windows audio driver component that does the actual
    /// equalizing, the way FxSound's own driver does. AllScope writes its settings into Equalizer APO's config folder.
    /// </summary>
    internal static class EqApo
    {
        public static string InstallPath()
        {
            try
            {
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\EqualizerAPO"))
                {
                    var p = k?.GetValue("InstallPath") as string;
                    if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                }
            }
            catch { }
            string def = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO");
            return Directory.Exists(def) ? def : null;
        }

        public static string ConfigPath()
        {
            try
            {
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\EqualizerAPO"))
                {
                    var p = k?.GetValue("ConfigPath") as string;
                    if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                }
            }
            catch { }
            var ip = InstallPath();
            return ip != null ? Path.Combine(ip, "config") : null;
        }

        internal enum ApoState { Unknown, Active, NotOnDevice, EnhancementsOff }

        const string DisableSysFx = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";   // Windows' "Audio enhancements" switch (1 = off)
        static readonly Dictionary<string, bool> _eapoClsid = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether Equalizer APO actually runs on a device: it has to be installed on that device (its Configurator
        /// does that per device), and Windows' "Audio enhancements" must be on for it, or Windows skips every
        /// effect, Equalizer APO included. Read from the registry; changes nothing.
        /// </summary>
        public static ApoState DeviceState(string guid, bool capture)
        {
            if (string.IsNullOrEmpty(guid)) return ApoState.Unknown;
            try
            {
                using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var dev = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\" + (capture ? "Capture" : "Render") + "\\" + guid))
                {
                    if (dev == null) return ApoState.Unknown;
                    bool eapo = false, off = false;
                    foreach (var sub in new[] { "FxProperties", "Properties" })
                        using (var k = dev.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            foreach (var name in k.GetValueNames())
                            {
                                var v = k.GetValue(name);
                                if (name.Equals(DisableSysFx, StringComparison.OrdinalIgnoreCase)) { try { if (Convert.ToInt32(v) == 1) off = true; } catch { } }
                                if (sub != "FxProperties") continue;
                                var arr = v as string[] ?? (v is string ? new[] { (string)v } : new string[0]);
                                foreach (var x in arr) if (IsEapo(hk, x)) eapo = true;
                            }
                        }
                    // Equalizer APO keeps what it replaced on each device it's installed on, to put back on uninstall
                    using (var child = hk.OpenSubKey(@"SOFTWARE\EqualizerAPO\Child APOs\" + guid)) if (child != null) eapo = true;
                    if (!eapo) return ApoState.NotOnDevice;
                    return off ? ApoState.EnhancementsOff : ApoState.Active;
                }
            }
            catch { return ApoState.Unknown; }
        }

        static bool IsEapo(RegistryKey hklm, string clsid)
        {
            if (string.IsNullOrEmpty(clsid) || clsid[0] != '{' || clsid.Length < 38) return false;
            clsid = clsid.Substring(0, 38);
            bool yes;
            lock (_eapoClsid)
                if (_eapoClsid.TryGetValue(clsid, out yes)) return yes;
            yes = false;
            try
            {
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Classes\CLSID\" + clsid + @"\InprocServer32"))
                {
                    var dll = k != null ? k.GetValue(null) as string : null;
                    yes = dll != null && dll.IndexOf("EqualizerAPO", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { }
            lock (_eapoClsid) _eapoClsid[clsid] = yes;
            return yes;
        }

        /// <summary>Turns Windows' "Audio enhancements" back on for a device (admin; takes effect when audio restarts).</summary>
        public static bool EnableEnhancements(string guid, bool capture)
        {
            bool changed = false;
            using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                foreach (var sub in new[] { "FxProperties", "Properties" })
                    using (var k = hk.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\" + (capture ? "Capture" : "Render") + "\\" + guid + "\\" + sub, true))
                    {
                        if (k == null || k.GetValue(DisableSysFx) == null) continue;
                        k.SetValue(DisableSysFx, 0, RegistryValueKind.DWord);
                        changed = true;
                    }
            return changed;
        }

        public static List<AudioDevice> Devices()
        {
            var list = new List<AudioDevice>();
            foreach (var kind in new[] { "Render", "Capture" })
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\" + kind))
                    {
                        if (root == null) continue;
                        foreach (var g in root.GetSubKeyNames())
                        {
                            using (var k = root.OpenSubKey(g))
                            {
                                if (k == null) continue;
                                if (Convert.ToInt32(k.GetValue("DeviceState") ?? 0) != 1) continue;   // only plugged-in, enabled devices
                                using (var p = k.OpenSubKey("Properties"))
                                {
                                    if (p == null) continue;
                                    list.Add(new AudioDevice
                                    {
                                        Guid = g, Capture = kind == "Capture",
                                        Name = p.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string ?? "Audio device",
                                        Interface = p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string,
                                    });
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            return list;
        }
    }

    /// <summary>The 10-band graphic EQ with draggable handles, drawn over the total curve.</summary>
    internal sealed class EqCurve : Control
    {
        public static readonly double[] DefaultFreqs = { 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
        /// <summary>Each band's frequency: drag the Hz tag under a point (or right-click it) to move it, like FxSound.</summary>
        public double[] Bands = (double[])DefaultFreqs.Clone();
        public double[] Gains = new double[10];
        int _fdrag = -1, _fhover = -1;
        const double MinRatio = 1.2;   // neighbouring bands stay at least this far apart
        public List<EqFilter> Correction = new List<EqFilter>();   // drawn too (AutoEq), not editable here
        public List<EqFilter> Effects = new List<EqFilter>();      // the effect sliders, drawn into the total
        public bool CorrectionOn;
        public bool Enabled2 = true;
        public event Action Changed;
        int _drag = -1, _hover = -1;
        const double Range = 12;

        public EqCurve()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel; Cursor = Cursors.Hand;
        }

        RectangleF Plot { get { return new RectangleF(Theme.F(40), Theme.F(14), Width - Theme.F(56), Height - Theme.F(64)); } }
        RectangleF TagRect(int i)
        {
            var p = Plot; string t = Hz(Bands[i]);
            float w = Theme.F(14) + TextRenderer.MeasureText(t, Theme.Tiny).Width;
            return new RectangleF(X(Bands[i]) - w / 2, p.Bottom + Theme.F(26), w, Theme.F(18));
        }
        public static string Hz(double f) { return f >= 1000 ? (f / 1000).ToString(f >= 10000 ? "0.#" : "0.##") + "k" : f.ToString("0"); }
        double FreqFromX(float x) { var p = Plot; return Math.Pow(10, Math.Log10(20) + (x - p.X) / p.Width * (Math.Log10(20000) - Math.Log10(20))); }
        int TagAt(Point pt) { for (int i = 0; i < 10; i++) { var t = TagRect(i); t.Inflate(Theme.F(3), Theme.F(4)); if (t.Contains(pt)) return i; } return -1; }

        /// <summary>Moves band i, kept between its neighbours and rounded to a tidy value.</summary>
        public void SetFreq(int i, double f)
        {
            double lo = i == 0 ? 20 : Bands[i - 1] * MinRatio, hi = i == 9 ? 20000 : Bands[i + 1] / MinRatio;
            f = Math.Max(lo, Math.Min(hi, f));
            double step = f < 100 ? 1 : f < 1000 ? 5 : f < 10000 ? 50 : 100;
            f = Math.Round(f / step) * step;
            f = Math.Max(lo, Math.Min(hi, f));
            if (Math.Abs(Bands[i] - f) < 0.01) return;
            Bands[i] = f; Invalidate(); Changed?.Invoke();
        }
        public event Action<int, Point> TagMenu;
        float X(double f) { var p = Plot; return p.X + (float)((Math.Log10(f) - Math.Log10(20)) / (Math.Log10(20000) - Math.Log10(20)) * p.Width); }
        float Y(double db) { var p = Plot; return p.Y + p.Height / 2 - (float)(db / Range * p.Height / 2); }
        double DbFromY(float y) { var p = Plot; return Math.Max(-Range, Math.Min(Range, -(y - p.Y - p.Height / 2) / (p.Height / 2) * Range)); }

        /// <summary>Graphic EQ gain at f: linear between bands on a log-frequency scale, flat outside (as Equalizer APO does).</summary>
        public double GraphicAt(double f)
        {
            if (f <= Bands[0]) return Gains[0];
            if (f >= Bands[9]) return Gains[9];
            for (int i = 0; i < 9; i++)
                if (f <= Bands[i + 1])
                {
                    double t = (Math.Log10(f) - Math.Log10(Bands[i])) / (Math.Log10(Bands[i + 1]) - Math.Log10(Bands[i]));
                    return Gains[i] + (Gains[i + 1] - Gains[i]) * t;
                }
            return 0;
        }

        bool InPlot(Point pt) { var p = Plot; return pt.Y <= p.Bottom + Theme.F(6); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            int t = TagAt(e.Location);
            if (t >= 0 && e.Button == MouseButtons.Right) { TagMenu?.Invoke(t, e.Location); return; }
            if (t >= 0) { _fdrag = t; Invalidate(); return; }
            if (!InPlot(e.Location)) return;
            if (e.Button == MouseButtons.Right) { int n = Nearest(e.X); if (n >= 0) TagMenu?.Invoke(n, e.Location); return; }
            _drag = Nearest(e.X);
            if (_drag >= 0)
            {
                // Shift+drag moves the point sideways too (frequency and gain at once)
                if ((ModifierKeys & Keys.Shift) != 0) SetFreq(_drag, FreqFromX(e.X));
                Set(_drag, DbFromY(e.Y));
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _drag = -1; _fdrag = -1; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_fdrag >= 0) { SetFreq(_fdrag, FreqFromX(e.X)); return; }
            if (_drag >= 0)
            {
                if ((ModifierKeys & Keys.Shift) != 0) SetFreq(_drag, FreqFromX(e.X));
                Set(_drag, DbFromY(e.Y));
            }
            int ft = TagAt(e.Location);
            int h = ft >= 0 ? ft : InPlot(e.Location) ? Nearest(e.X) : -1;
            Cursor = ft >= 0 ? Cursors.SizeWE : Cursors.Hand;
            if (h != _hover || ft != _fhover) { _hover = h; _fhover = ft; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; _fhover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int t = TagAt(e.Location);
            if (t >= 0) { SetFreq(t, DefaultFreqs[t]); return; }
            if (!InPlot(e.Location)) return;
            int i = Nearest(e.X); if (i >= 0) Set(i, 0);
            base.OnMouseDoubleClick(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int t = TagAt(e.Location);
            if (t >= 0) SetFreq(t, Bands[t] * (e.Delta > 0 ? 1.06 : 1 / 1.06));   // wheel over the Hz tag: nudge the frequency
            else { int i = Nearest(e.X); if (i >= 0) Set(i, Gains[i] + (e.Delta > 0 ? 0.5 : -0.5)); }
            var h = e as HandledMouseEventArgs; if (h != null) h.Handled = true;
            base.OnMouseWheel(e);
        }

        int Nearest(int x)
        {
            int best = -1; float bd = Theme.F(30);
            for (int i = 0; i < Bands.Length; i++) { float d = Math.Abs(X(Bands[i]) - x); if (d < bd) { bd = d; best = i; } }
            return best;
        }

        void Set(int i, double db) { db = Math.Round(Math.Max(-Range, Math.Min(Range, db)) * 2) / 2; if (Gains[i] == db) return; Gains[i] = db; Invalidate(); Changed?.Invoke(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            var p = Plot;
            Theme.FillRound(g, Theme.Field, new RectangleF(p.X - Theme.F(6), p.Y - Theme.F(6), p.Width + Theme.F(12), p.Height + Theme.F(12)), Theme.F(8));
            var grid = Theme.Pen(Theme.A(Theme.TextFaint, 40), 1f);
            foreach (var db in new[] { -12, -6, 0, 6, 12 })
            {
                g.DrawLine(db == 0 ? Theme.Pen(Theme.A(Theme.TextFaint, 90), 1f) : grid, p.X, Y(db), p.Right, Y(db));
                g.DrawString((db > 0 ? "+" : "") + db, Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, Y(db) - Theme.F(7), p.X - Theme.F(8), Theme.F(14)), Theme.Right);
            }
            foreach (var f in new[] { 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 })
            {
                g.DrawLine(grid, X(f), p.Y, X(f), p.Bottom);
                g.DrawString(f >= 1000 ? (f / 1000) + "k" : f.ToString(), Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(X(f) - Theme.F(20), p.Bottom + Theme.F(8), Theme.F(40), Theme.F(14)), Theme.CenterMid);
            }
            // total response (what you'll hear): correction + graphic
            var pts = new List<PointF>();
            var cpts = new List<PointF>();
            for (int i = 0; i <= 200; i++)
            {
                double f = Math.Pow(10, Math.Log10(20) + i / 200.0 * (Math.Log10(20000) - Math.Log10(20)));
                double corr = CorrectionOn ? Correction.Sum(c => c.DbAt(f)) : 0;
                double fx = Effects.Sum(c => c.DbAt(f));
                pts.Add(new PointF(X(f), Y(Math.Max(-Range, Math.Min(Range, GraphicAt(f) + corr + fx)))));
                if (CorrectionOn && Correction.Count > 0) cpts.Add(new PointF(X(f), Y(Math.Max(-Range, Math.Min(Range, corr)))));
            }
            var col = Enabled2 ? Theme.Accent : Theme.TextFaint;
            using (var path = new GraphicsPath())
            {
                path.AddLines(pts.ToArray());
                path.AddLine(pts[pts.Count - 1].X, pts[pts.Count - 1].Y, pts[pts.Count - 1].X, Y(0));
                path.AddLine(pts[pts.Count - 1].X, Y(0), pts[0].X, Y(0));
                path.CloseFigure();
                using (var b = new SolidBrush(Theme.A(col, 40))) g.FillPath(b, path);
            }
            if (cpts.Count > 1) g.DrawLines(Theme.Pen(Theme.A(Color.FromArgb(168, 85, 247), 200), Theme.F(1.4f)), cpts.ToArray());
            g.DrawLines(Theme.Pen(col, Theme.F(2.2f)), pts.ToArray());
            // handles
            for (int i = 0; i < Bands.Length; i++)
            {
                float x = X(Bands[i]), y = Y(Gains[i]);
                bool hot = i == _hover || i == _drag;
                g.FillEllipse(Theme.Brush(hot ? Theme.Text : col), x - Theme.F(hot ? 7 : 5.5f), y - Theme.F(hot ? 7 : 5.5f), Theme.F(hot ? 14 : 11), Theme.F(hot ? 14 : 11));
                g.FillEllipse(Theme.Brush(Theme.Field), x - Theme.F(2.5f), y - Theme.F(2.5f), Theme.F(5), Theme.F(5));
                if (hot) g.DrawString(Hz(Bands[i]) + " Hz   " + (Gains[i] > 0 ? "+" : "") + Gains[i].ToString("0.0") + " dB", Theme.UiSmallBold, Theme.Brush(Theme.Text), x + Theme.F(10), y - Theme.F(20));
                // the Hz tag under the axis: drag sideways to move the band
                var tg = TagRect(i);
                bool th = i == _fhover || i == _fdrag;
                bool moved = Math.Abs(Bands[i] - DefaultFreqs[i]) > 0.01;
                g.DrawLine(Theme.Pen(Theme.A(col, th ? 160 : 50), 1f), x, p.Bottom, x, tg.Y);
                Theme.FillRound(g, th ? Theme.A(col, 90) : Theme.Field, tg, Theme.F(5));
                Theme.DrawRound(g, th ? col : moved ? Theme.A(col, 160) : Theme.Border, 1f, tg, Theme.F(5));
                g.DrawString(Hz(Bands[i]), Theme.Tiny, Theme.Brush(th || moved ? Theme.Text : Theme.TextDim), tg, Theme.CenterMid);
            }
            g.DrawString("Hz:", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, p.Bottom + Theme.F(26), p.X - Theme.F(8), Theme.F(18)), Theme.Right);
            if (cpts.Count > 1)
                g.DrawString("purple: headphone correction · blue: what you hear", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(p.X, p.Y + Theme.F(2), p.Width - Theme.F(6), Theme.F(14)), Theme.Right);
        }
    }

    /// <summary>A labelled horizontal slider (FxSound-style effect knob), 0..Max or -Max..Max when Centered.</summary>
    internal sealed class EffectSlider : Control
    {
        public string Label, LeftHint, RightHint;
        double _value;
        public double Max = 10;
        /// <summary>Always kept inside the slider's range (old settings or hand-edited presets can't push it off the end).</summary>
        public double Value { get { return _value; } set { _value = double.IsNaN(value) ? 0 : Math.Max(Min, Math.Min(Max, value)); } }
        public bool Centered;
        public Color Color = Theme.Accent;
        public bool Active = true;
        public event Action Changed;
        bool _drag, _hover;

        public EffectSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(50); Cursor = Cursors.Hand;
        }

        RectangleF Track { get { return new RectangleF(Theme.F(8), Theme.F(26), Width - Theme.F(16), Theme.F(6)); } }
        double Min { get { return Centered ? -Max : 0; } }
        float XOf(double v) { var t = Track; return t.X + (float)((v - Min) / (Max - Min)) * t.Width; }

        void SetFrom(int x)
        {
            var t = Track;
            double v = Min + (x - t.X) / t.Width * (Max - Min);
            v = Math.Round(Math.Max(Min, Math.Min(Max, v)) * 2) / 2;
            if (v == Value) return;
            Value = v; Invalidate(); Changed?.Invoke();
        }

        protected override void OnMouseDown(MouseEventArgs e) { _drag = true; SetFrom(e.X); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _drag = false; base.OnMouseUp(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (_drag) SetFrom(e.X); if (!_hover) { _hover = true; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { Value = 0; Invalidate(); Changed?.Invoke(); base.OnMouseDoubleClick(e); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Value = Math.Max(Min, Math.Min(Max, Value + (e.Delta > 0 ? 0.5 : -0.5))); Invalidate(); Changed?.Invoke();
            var h = e as HandledMouseEventArgs; if (h != null) h.Handled = true;
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            Theme.Quality(g);
            var c = Active ? Color : Theme.TextFaint;
            g.DrawString(Label, Theme.UiSmallBold, Theme.Brush(Theme.Text), Theme.F(8), Theme.F(2));
            string val = Centered ? (Value == 0 ? "0" : (Value > 0 ? "+" : "") + Value.ToString("0.#")) : Value.ToString("0.#");
            g.DrawString(val, Theme.UiSmallBold, Theme.Brush(c), new RectangleF(0, Theme.F(2), Width - Theme.F(8), Theme.F(18)), Theme.Right);
            var t = Track;
            Theme.FillRound(g, Theme.Field, t, t.Height / 2);
            float x0 = Centered ? XOf(0) : t.X, x1 = XOf(Value);
            var fill = new RectangleF(Math.Min(x0, x1), t.Y, Math.Abs(x1 - x0), t.Height);
            if (fill.Width > 1) Theme.FillRound(g, c, fill, t.Height / 2);
            if (Centered) g.FillRectangle(Theme.Brush(Theme.TextFaint), XOf(0) - 1, t.Y - Theme.F(3), 2, t.Height + Theme.F(6));
            float r = Theme.F(_drag || _hover ? 8 : 7);
            g.FillEllipse(Theme.Brush(Theme.Text), x1 - r, t.Y + t.Height / 2 - r, r * 2, r * 2);
            g.FillEllipse(Theme.Brush(c), x1 - r + Theme.F(3), t.Y + t.Height / 2 - r + Theme.F(3), r * 2 - Theme.F(6), r * 2 - Theme.F(6));
            if (LeftHint != null) g.DrawString(LeftHint, Theme.Tiny, Theme.Brush(Theme.TextFaint), t.X, t.Bottom + Theme.F(3));
            if (RightHint != null) g.DrawString(RightHint, Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(0, t.Bottom + Theme.F(3), t.Right, Theme.F(14)), Theme.Right);
        }
    }

    /// <summary>The music visualizer: spectrum bars with falling peak caps, coloured low → high.</summary>
    internal sealed class Visualizer : Control
    {
        public AudioCapture Source;
        public bool Paused;
        public string Message;
        readonly float[] _bars = new float[AudioCapture.Bars], _peaks = new float[AudioCapture.Bars];

        public Visualizer()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        static Color Hue(double t)
        {
            // cyan → blue → purple → pink across the spectrum
            Color[] stops = { Color.FromArgb(34, 211, 238), Color.FromArgb(59, 130, 246), Color.FromArgb(168, 85, 247), Color.FromArgb(244, 114, 182) };
            t = Math.Max(0, Math.Min(0.999, t)) * (stops.Length - 1);
            int i = (int)t; double f = t - i;
            Color a = stops[i], b = stops[i + 1];
            return Color.FromArgb((int)(a.R + (b.R - a.R) * f), (int)(a.G + (b.G - a.G) * f), (int)(a.B + (b.B - a.B) * f));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            Theme.FillRound(g, Theme.Deep, r, Theme.F(10));
            if (Source != null) Source.Read(_bars, _peaks);
            int n = _bars.Length;
            float pad = Theme.F(14), gap = Theme.F(3), bw = Math.Max(2, (r.Width - pad * 2 - gap * (n - 1)) / n), h = r.Height - Theme.F(30);
            float baseY = r.Bottom - Theme.F(16);
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                float v = Paused ? 0 : _bars[i];
                if (v > 0.02f) any = true;
                float x = r.X + pad + i * (bw + gap);
                var c = Hue((double)i / (n - 1));
                float bh = Math.Max(Theme.F(2), v * h);
                using (var lg = new LinearGradientBrush(new RectangleF(x, baseY - h, bw, h + 1), Theme.A(c, 255), Theme.A(c, 90), LinearGradientMode.Vertical))
                    g.FillRectangle(lg, x, baseY - bh, bw, bh);
                // reflection
                using (var rb = new SolidBrush(Theme.A(c, 35))) g.FillRectangle(rb, x, baseY + Theme.F(2), bw, Math.Min(Theme.F(10), bh * 0.15f));
                float pk = Paused ? 0 : _peaks[i];
                if (pk > 0.03f) g.FillRectangle(Theme.Brush(Theme.A(Color.White, 200)), x, baseY - pk * h - Theme.F(3), bw, Theme.F(2));
            }
            string msg = Message ?? (!any ? "Play some music: the visualizer shows what your PC is playing" : null);
            if (msg != null) g.DrawString(msg, Theme.UiSmall, Theme.Brush(Theme.TextFaint), r, Theme.CenterMid);
        }
    }

    internal sealed class AudioView : Control
    {
        readonly Card _card = new Card("AUDIO");
        public readonly ButtonRow Bar = new ButtonRow();
        public readonly FlatButton Power = new FlatButton("Sound Effects: Off") { Glyph = "dot" };
        public readonly FlatButton Preset = new FlatButton("Preset: Flat ▾") { Glyph = "menu" };
        public readonly FlatButton OutDevice = new FlatButton("Output: …") { Glyph = "filter" };
        public readonly FlatButton Install = new FlatButton("Install Equalizer APO…") { Glyph = "dot", On = true };
        public readonly FlatButton Configurator = new FlatButton("Equalizer APO Devices") { Glyph = "doc" };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly Visualizer Viz = new Visualizer { Dock = DockStyle.Fill };
        public readonly EffectSlider Clarity = new EffectSlider { Label = "Clarity", LeftHint = "off", RightHint = "crisp" };
        public readonly EffectSlider Bass = new EffectSlider { Label = "Bass Boost", LeftHint = "off", RightHint = "heavy", Color = Color.FromArgb(168, 85, 247) };
        public readonly EffectSlider Loudness = new EffectSlider { Label = "Quiet Listening (loudness)", LeftHint = "off", RightHint = "full lows/highs at low volume", Color = Color.FromArgb(34, 197, 94) };
        public readonly EffectSlider Stereo = new EffectSlider { Label = "Stereo Width", Centered = true, LeftHint = "narrow (headphone crossfeed)", RightHint = "wide", Color = Color.FromArgb(251, 146, 60) };
        public readonly EffectSlider Boost = new EffectSlider { Label = "Volume Boost (dB)", Max = 12, LeftHint = "off", RightHint = "+12 dB", Color = Color.FromArgb(244, 114, 182) };
        public readonly FlatButton Level = new FlatButton("Level: Loud ▾") { Glyph = "filter" };
        public readonly FlatButton Correction = new FlatButton("Headphone Correction (AutoEq)…") { Glyph = "filter" };
        public readonly EqCurve Curve = new EqCurve { Dock = DockStyle.Fill };
        // microphone
        public readonly FlatButton InOn = new FlatButton("Mic Chain: Off") { Glyph = "dot" };
        public readonly FlatButton InDevice = new FlatButton("Input: …") { Glyph = "filter" };
        public readonly FlatButton Talk = new FlatButton("Talkback: Off") { Glyph = "dot" };
        public readonly FlatButton MicStrength = new FlatButton("Strength: Normal ▾") { Glyph = "filter" };
        /// <summary>Whether the mic chain is really being applied, and what to do if not (clickable when there's a fix).</summary>
        public readonly Label MicStatus = new Label { Dock = DockStyle.Top, Height = 40, BackColor = Color.Transparent, Padding = new Padding(4, 2, 0, 0) };
        public Action MicFix;
        public readonly CheckBox[] MicChecks;
        public static readonly string[] MicNames = { "Cut rumble (high-pass 80 Hz)", "Less boom (−3 dB ~200 Hz)", "Less mud (−2 dB ~400 Hz)", "More clarity (+3 dB ~4.5 kHz)", "Tame harshness / esses (−2 dB ~7.5 kHz)", "Air (+2 dB above 10 kHz)" };
        public readonly Label Tips = new Label { ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public ButtonRow MicBar, EqBar;
        public readonly Panel Meter = new Panel { Width = 140, Height = 10 };
        public readonly MicScope Scope = new MicScope { Dock = DockStyle.Fill };
        public readonly FlatButton Analyze = new FlatButton("Analyzer: Off") { Glyph = "dot" };
        public readonly FlatButton Compare = new FlatButton("Compare: Take \"Before\"") { Glyph = "dot" };
        public ButtonRow ScopeBar;
        public float MicLevel;

        public AudioView()
        {
            BackColor = Theme.Bg;
            _card.Dock = DockStyle.Fill;
            _card.SetSubtitle("System-wide sound effects and EQ for any output, a voice chain for any mic, and a visualizer");
            Bar.Dock = DockStyle.Top;
            Bar.AddLeft(Power); Bar.AddLeft(Preset); Bar.AddLeft(OutDevice); Bar.AddLeft(Install); Bar.AddLeft(_status);
            Bar.AddRight(Configurator);

            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.S(12), Theme.S(4), Theme.S(12), Theme.S(8)) };
            var vizHost = new Panel { Dock = DockStyle.Top, Height = Theme.S(150), BackColor = Theme.Panel, Padding = new Padding(0, 0, 0, Theme.S(8)) };
            vizHost.Controls.Add(Viz);

            // effects (left) + EQ (right)
            var mid = new Panel { Dock = DockStyle.Top, Height = Theme.S(318), BackColor = Theme.Panel };
            var fx = new Panel { Dock = DockStyle.Left, Width = Theme.S(360), BackColor = Theme.Panel, Padding = new Padding(0, 0, Theme.S(16), 0) };
            var fxTitle = new Label { Text = "EFFECTS", Font = Theme.TinyBold, ForeColor = Theme.TextDim, Dock = DockStyle.Top, Height = Theme.S(22), BackColor = Theme.Panel };
            foreach (var sl in new[] { Boost, Stereo, Loudness, Bass, Clarity }) { sl.Dock = DockStyle.Top; fx.Controls.Add(sl); }
            fx.Controls.Add(fxTitle);
            var eq = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            EqBar = new ButtonRow { Dock = DockStyle.Top, Height = Theme.S(34) };
            EqBar.AddLeft(new Label { Text = "EQUALIZER  ·  drag points up/down · drag a Hz tag sideways to move a band · right-click for more", Font = Theme.TinyBold, ForeColor = Theme.TextDim, AutoSize = true, BackColor = Color.Transparent });
            EqBar.AddRight(Correction);
            EqBar.AddRight(Level);
            eq.Controls.Add(Curve); eq.Controls.Add(EqBar);
            mid.Controls.Add(eq); mid.Controls.Add(fx);

            // microphone
            MicBar = new ButtonRow { Dock = DockStyle.Top, Height = Theme.S(44) };
            MicBar.AddLeft(new Label { Text = "MICROPHONE", Font = Theme.TinyBold, ForeColor = Theme.TextDim, AutoSize = true, BackColor = Color.Transparent });
            MicBar.AddLeft(InOn); MicBar.AddLeft(InDevice); MicBar.AddLeft(Talk); MicBar.AddLeft(Meter);
            Meter.Paint += (s, e) =>
            {
                var g = e.Graphics; g.Clear(Theme.Panel);
                var r = new RectangleF(0, Meter.Height / 2f - Theme.F(4), Meter.Width - 1, Theme.F(8));
                Theme.FillRound(g, Theme.Field, r, r.Height / 2);
                float v = Math.Min(1, MicLevel * 1.4f);
                if (v > 0.01f) Theme.FillRound(g, v > 0.9f ? Theme.Bad : v > 0.6f ? Theme.Warn : Theme.Good, new RectangleF(r.X, r.Y, r.Width * v, r.Height), r.Height / 2);
            };
            var micPanel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(34), BackColor = Theme.Panel, Padding = new Padding(Theme.S(4), 0, 0, 0) };
            MicChecks = MicNames.Select(n => new CheckBox { Text = n, AutoSize = true, ForeColor = Theme.Text, Font = Theme.UiSmall, BackColor = Theme.Panel, Margin = new Padding(0, Theme.S(4), Theme.S(18), Theme.S(4)) }).ToArray();
            foreach (var c in MicChecks) micPanel.Controls.Add(c);
            MicStrength.Height = Theme.S(26); MicStrength.Width = MicStrength.PreferredWidth() + Theme.S(30); MicStrength.BackColor = Theme.Panel;
            MicStrength.Margin = new Padding(0, Theme.S(1), Theme.S(8), Theme.S(1));
            micPanel.Controls.Add(MicStrength);
            Tips.Dock = DockStyle.Fill; Tips.Font = Theme.UiSmall; Tips.Padding = new Padding(Theme.S(4), Theme.S(6), 0, 0);

            // bottom: mic controls + tips on the left, the mic analyzer on the right
            var bottom = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            var left = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            MicStatus.Font = Theme.UiSmall;
            MicStatus.Click += (s, e) => { if (MicFix != null) MicFix(); };
            left.Controls.Add(Tips); left.Controls.Add(MicStatus); left.Controls.Add(micPanel); left.Controls.Add(MicBar);
            var scopeHost = new Panel { Dock = DockStyle.Right, Width = Theme.S(560), BackColor = Theme.Panel, Padding = new Padding(Theme.S(14), 0, 0, 0) };
            ScopeBar = new ButtonRow { Dock = DockStyle.Top, Height = Theme.S(44) };
            ScopeBar.AddLeft(new Label { Text = "MIC ANALYZER", Font = Theme.TinyBold, ForeColor = Theme.TextDim, AutoSize = true, BackColor = Color.Transparent });
            ScopeBar.AddLeft(Analyze); ScopeBar.AddLeft(Compare);
            scopeHost.Controls.Add(Scope); scopeHost.Controls.Add(ScopeBar);
            bottom.Controls.Add(left); bottom.Controls.Add(scopeHost);
            body.Controls.Add(bottom);
            body.Controls.Add(mid);
            body.Controls.Add(vizHost);
            body.Resize += (s, e) =>
            {
                vizHost.Height = Math.Max(Theme.S(70), Math.Min(Theme.S(240), (int)(body.Height * 0.13)));
                mid.Height = Math.Max(Theme.S(22 + 5 * 50 + 8), Math.Min(Theme.S(440), (int)(body.Height * 0.38)));
                fx.Width = Math.Max(Theme.S(300), Math.Min(Theme.S(460), body.Width / 3));
                scopeHost.Width = Math.Max(Theme.S(420), (int)((body.ClientSize.Width - body.Padding.Horizontal) * 0.46));
                int lw = Math.Max(1, body.ClientSize.Width - body.Padding.Horizontal - scopeHost.Width);
                int mh = micPanel.GetPreferredSize(new Size(lw, 0)).Height;
                if (mh > 0 && micPanel.Height != mh + Theme.S(4)) micPanel.Height = mh + Theme.S(4);
                FitMicStatus(lw);
            };
            _card.Controls.Add(body);
            _card.Controls.Add(Bar);
            Controls.Add(_card);
        }

        public void SetMicStatus(string text, Color color, Action fix)
        {
            MicFix = fix;
            MicStatus.Cursor = fix != null ? Cursors.Hand : Cursors.Default;
            if (MicStatus.Text != text) MicStatus.Text = text;
            MicStatus.ForeColor = color;
            FitMicStatus(MicStatus.Width);
        }

        void FitMicStatus(int width)
        {
            if (width <= 0) return;
            int h = TextRenderer.MeasureText(MicStatus.Text + " ", MicStatus.Font, new Size(Math.Max(50, width - Theme.S(8)), 0), TextFormatFlags.WordBreak).Height + Theme.S(8);
            if (MicStatus.Height != h) MicStatus.Height = h;
        }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    /// <summary>A sound preset: effects plus the 10 EQ bands.</summary>
    internal sealed class SoundPreset
    {
        public string Name;
        public double Clarity, Bass, Loudness, Width, Boost;
        public double[] Eq = new double[10];
        /// <summary>Band frequencies (null = the standard 31 Hz…16 kHz bands).</summary>
        public double[] Freqs;
        public bool User;

        public string Serialize()
        {
            var ci = CultureInfo.InvariantCulture;
            return Name.Replace("|", " ") + "|" + string.Join(";", new[] { Clarity, Bass, Loudness, Width, Boost }.Select(x => x.ToString("0.#", ci))) + "|" + string.Join(";", Eq.Select(x => x.ToString("0.#", ci)))
                + (Freqs != null && !Freqs.SequenceEqual(EqCurve.DefaultFreqs) ? "|" + string.Join(";", Freqs.Select(x => x.ToString("0.#", ci))) : "");
        }

        public static SoundPreset Parse(string s)
        {
            var p = s.Split('|');
            if (p.Length != 3 && p.Length != 4) return null;
            var ci = CultureInfo.InvariantCulture;
            Func<string, double[]> nums = x => x.Split(';').Select(v => { double d; double.TryParse(v, NumberStyles.Float, ci, out d); return d; }).ToArray();
            var fx = nums(p[1]); var eq = nums(p[2]);
            if (fx.Length < 5 || eq.Length < 10) return null;
            double[] fr = p.Length == 4 ? nums(p[3]) : null;
            if (fr != null && (fr.Length != 10 || !MainForm.EqFreqsValid(fr))) fr = null;
            return new SoundPreset { Name = p[0], Clarity = fx[0], Bass = fx[1], Loudness = fx[2], Width = fx[3], Boost = fx[4], Eq = eq.Take(10).ToArray(), Freqs = fr, User = true };
        }

        static SoundPreset P(string n, double cl, double ba, double lo, double wi, double bo, params double[] eq) { return new SoundPreset { Name = n, Clarity = cl, Bass = ba, Loudness = lo, Width = wi, Boost = bo, Eq = eq }; }

        //                                     clarity bass loud width boost   31   62  125  250  500   1k   2k   4k   8k  16k
        /// <summary>A saved preset name matched to its built-in spelling (names were re-capitalized in 1.15.5).</summary>
        public static string Canonical(string name)
        {
            var b = BuiltIn.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return b != null ? b.Name : name;
        }

        public static readonly SoundPreset[] BuiltIn =
        {
            P("Flat",                0, 0, 0,  0, 0,     0,   0,   0,   0,   0,   0,   0,   0,   0,   0),
            P("General",             4, 3, 0,  2, 0,     0,   1,   1,   0,   0,   0, 0.5,   1,   1, 0.5),
            P("Music",               4, 5, 0,  3, 0,     2,   2,   1,   0,   0,   0,   0,   1, 1.5,   2),
            P("Gaming (footsteps)",  6, 2, 0,  4, 0,     0,   0,  -1,  -1,   0,   1,   2,   3,   2,   0),
            P("Movies & TV",         4, 4, 2,  4, 0,     2,   1,   0,   0,   1,   2,   2,   1,   0,   0),
            P("Voice & Podcasts",    6, 0, 0,  0, 0,    -4,  -3,  -1,   0,   1,   2,   3,   2,   0,  -2),
            P("Bass Boost",          2, 8, 0,  2, 0,     5,   4,   2,   1,   0,   0,   0,   0,   0,   0),
            P("Quiet Listening",     3, 2, 6,  0, 0,     0,   0,   0,   0,   0,   0,   0,   0,   0,   0),
            P("Headphones (relaxed)",2, 2, 0, -5, 0,     1,   1,   0,   0,   0,   0,  -1,  -1,   0,   0),
        };
    }

    internal sealed partial class MainForm
    {
        AudioView _audioView;
        List<AudioDevice> _audioDevices = new List<AudioDevice>();
        List<EqFilter> _autoEq = new List<EqFilter>();
        double _autoEqPreamp;
        string _audioError;
        Timer _audioWrite, _vizTimer;
        bool _audioLoaded, _audioApplying;
        AudioCapture _viz;
        AudioCapture.Talkback _talk;

        static readonly EqFilter[][] MicFilters =
        {
            new[] { new EqFilter { Type = "HP", Fc = 80, Q = 0.71 } },
            new[] { new EqFilter { Type = "PK", Fc = 200, Gain = -3, Q = 1.0 } },
            new[] { new EqFilter { Type = "PK", Fc = 400, Gain = -2, Q = 1.2 } },
            new[] { new EqFilter { Type = "PK", Fc = 4500, Gain = 3, Q = 0.9 } },
            new[] { new EqFilter { Type = "PK", Fc = 7500, Gain = -2, Q = 2.0 } },
            new[] { new EqFilter { Type = "HSC", Fc = 10000, Gain = 2, Q = 0.71 } },
        };

        static readonly string[] StrengthNames = { "Subtle", "Normal", "Strong" };
        static readonly double[] StrengthScale = { 0.6, 1.0, 2.0 };
        static readonly string[] MicBaseNames = { "Cut rumble", "Less boom", "Less mud", "More clarity", "Tame harshness / esses", "Air" };

        double MicScale { get { return StrengthScale[Math.Max(0, Math.Min(2, _settings.MicStrength))]; } }

        /// <summary>The mic filters at the chosen strength (the rumble cut stays as it is; only boosts and cuts scale).</summary>
        IEnumerable<EqFilter> MicChain(int k)
        {
            double s = MicScale;
            foreach (var f in MicFilters[k])
                yield return new EqFilter { Type = f.Type, Fc = f.Fc, Q = f.Q, Gain = f.Gain * s };
        }

        /// <summary>"Less boom (−3 dB ~200 Hz)", with the dB the current strength really uses.</summary>
        string MicLabel(int k)
        {
            var f = MicChain(k).First();
            string hz = f.Fc >= 1000 ? (f.Fc / 1000).ToString("0.#", CultureInfo.InvariantCulture) + " kHz" : f.Fc.ToString("0") + " Hz";
            if (f.Type == "HP") return MicBaseNames[k] + " (high-pass " + hz + ")";
            string db = (f.Gain > 0 ? "+" : "−") + Math.Abs(f.Gain).ToString("0.#", CultureInfo.InvariantCulture) + " dB";
            return MicBaseNames[k] + " (" + db + (f.Type == "HSC" ? " above " : " ~") + hz + ")";
        }

        void MicStrengthMenu()
        {
            var m = DarkMenus.New();
            string[] help = { "half as much: barely there", "the default", "twice as much: easy to hear, can sound processed" };
            for (int i = 0; i < 3; i++)
            {
                int k = i;
                var it = DarkMenus.Item(StrengthNames[i] + "   (" + help[i] + ")", () => { _settings.MicStrength = k; _settings.Save(); QueueAudioWrite(); RefreshAudioView(); });
                it.Checked = _settings.MicStrength == i;
                m.Items.Add(it);
            }
            m.Show(_audioView.MicStrength, new Point(0, _audioView.MicStrength.Height));
        }

        // whether Equalizer APO really runs on the chosen mic/output (registry reads, cached for a few seconds)
        EqApo.ApoState _micState, _outState;
        string _stateKey;
        DateTime _stateAt;

        void CheckApoStates()
        {
            string key = _settings.EqInDevice + "|" + _settings.EqOutDevice;
            if (key == _stateKey && (DateTime.UtcNow - _stateAt).TotalSeconds < 5) return;
            _stateKey = key; _stateAt = DateTime.UtcNow;
            _micState = _demo ? EqApo.ApoState.Active : EqApo.DeviceState(_settings.EqInDevice, true);
            _outState = _demo ? EqApo.ApoState.Active : EqApo.DeviceState(_settings.EqOutDevice, false);
        }

        void OpenApoConfigurator()
        {
            string ip = EqApo.InstallPath();
            string exe = ip != null ? Path.Combine(ip, "Configurator.exe") : null;
            if (exe == null || !File.Exists(exe)) { DarkDialog.Info(this, "Configurator not found", "Equalizer APO's Configurator.exe wasn't found. Reinstalling Equalizer APO puts it back."); return; }
            try { System.Diagnostics.Process.Start(exe); } catch (Exception ex) { DarkDialog.Info(this, "Couldn't open the Configurator", ex.Message); }
        }

        void TurnOnEnhancements(string guid, bool capture, string name)
        {
            if (!DarkDialog.Confirm(this, "Turn audio enhancements on for " + name + "?",
                "Windows has \"Audio enhancements\" turned off for this device, and that switches off every effect on it, Equalizer APO included.\n\n" +
                "AllScope will turn them back on and restart Windows' audio service. Sound cuts out for a second or two, and apps that are using audio may need a moment to pick it up again.",
                null, "Turn on and Restart Audio", Theme.Accent)) return;
            try
            {
                if (!EqApo.EnableEnhancements(guid, capture)) throw new Exception("the setting wasn't where AllScope expected it");
                string err;
                DriverHealth.PowerShell("Restart-Service -Name Audiosrv -Force", 30000, out err);
                _stateKey = null;
                RefreshAudioView();
            }
            catch (Exception ex)
            {
                Log.Write("Enable enhancements: " + ex.Message);
                DarkDialog.Info(this, "Couldn't change it from here", "Windows didn't let AllScope change this (" + ex.Message + "). You can do it yourself: Sound settings > " + name + " > Audio enhancements: Device default effects. The Recording tab of the classic Sound panel opens next.");
                try { System.Diagnostics.Process.Start("control.exe", "mmsys.cpl,,1"); } catch { }
            }
        }

        /// <summary>The line under the mic effects: is the chain really doing something, and if not, why (and a fix).</summary>
        void UpdateMicStatus(bool installed)
        {
            var v = _audioView;
            var inDev = _audioDevices.FirstOrDefault(d => d.Guid == _settings.EqInDevice);
            string name = inDev != null ? inDev.Name : "your mic";
            if (!installed) { v.SetMicStatus("Install Equalizer APO first (button at the top). It's what applies these effects.", Theme.TextDim, null); return; }
            if (!_settings.EqInOn) { v.SetMicStatus("The mic chain is off, so the ticks above don't change anything yet. Turn it on with \"Mic Chain\".", Theme.TextDim, null); return; }
            if (_settings.MicFilters.Count == 0) { v.SetMicStatus("Nothing is ticked, so the chain is on but leaves your voice as it is.", Theme.TextDim, null); return; }
            CheckApoStates();
            string guid = _settings.EqInDevice;
            switch (_micState)
            {
                case EqApo.ApoState.NotOnDevice:
                    v.SetMicStatus("Not applied: Equalizer APO isn't set up on " + name + ", so Windows never runs it there. Click here to open its Configurator, tick " + name + " under Capture devices, OK, then restart Windows.", Theme.Warn, OpenApoConfigurator);
                    break;
                case EqApo.ApoState.EnhancementsOff:
                    v.SetMicStatus("Not applied: Windows has \"Audio enhancements\" turned off for " + name + ", which switches Equalizer APO off on it. Click here to turn them back on.", Theme.Warn, () => TurnOnEnhancements(guid, true, name));
                    break;
                case EqApo.ApoState.Active:
                    v.SetMicStatus("Working: Equalizer APO is processing " + name + ". Apps hear the changed voice, except ones that take the mic in exclusive mode or through ASIO. " +
                        (_settings.MicStrength == 2 ? "" : "The changes are gentle on purpose; Strength: Strong makes them easy to hear, and Compare in the analyzer shows the difference."), Theme.Good, null);
                    break;
                default:
                    v.SetMicStatus("Couldn't check whether Equalizer APO is active on " + name + ". If nothing changes, open \"Equalizer APO Devices\" and make sure it's ticked under Capture devices.", Theme.TextDim, OpenApoConfigurator);
                    break;
            }
        }

        IEnumerable<SoundPreset> AllPresets() { return SoundPreset.BuiltIn.Concat(_settings.UserPresets.Select(SoundPreset.Parse).Where(p => p != null)); }

        void BuildAudioTab()
        {
            _audioView = new AudioView { Dock = DockStyle.Fill, Visible = false };
            var v = _audioView;
            for (int i = 0; i < 10; i++) v.Curve.Gains[i] = i < _settings.EqBands.Length ? _settings.EqBands[i] : 0;
            if (_settings.EqFreqs != null && _settings.EqFreqs.Length == 10 && EqFreqsValid(_settings.EqFreqs)) Array.Copy(_settings.EqFreqs, v.Curve.Bands, 10);
            v.Curve.TagMenu += (i, pt) => BandMenu(i, pt);
            v.Clarity.Value = _settings.FxClarity; v.Bass.Value = _settings.FxBass; v.Loudness.Value = _settings.FxLoudness; v.Stereo.Value = _settings.FxWidth; v.Boost.Value = _settings.FxBoost;
            LoadAutoEq();
            Action custom = () => { if (_audioApplying) return; _settings.EqPreset = "Custom"; QueueAudioWrite(); RefreshAudioView(); };
            v.Curve.Changed += custom;
            foreach (var sl in new[] { v.Clarity, v.Bass, v.Loudness, v.Stereo, v.Boost }) sl.Changed += custom;
            v.Power.Click += (s, e) => { if (!AudioReady()) return; _settings.EqOutOn = !_settings.EqOutOn; QueueAudioWrite(); RefreshAudioView(); };
            v.Preset.Click += (s, e) => PresetMenu();
            v.InOn.Click += (s, e) => { if (!AudioReady()) return; _settings.EqInOn = !_settings.EqInOn; QueueAudioWrite(); RefreshAudioView(); };
            v.MicStrength.Click += (s, e) => MicStrengthMenu();
            v.OutDevice.Click += (s, e) => PickAudioDevice(v.OutDevice, false);
            v.InDevice.Click += (s, e) => PickAudioDevice(v.InDevice, true);
            v.Talk.Click += (s, e) => ToggleTalkback();
            v.Analyze.Click += (s, e) => { if (_mic != null) StopMicAnalyzer(); else StartMicAnalyzer(); RefreshAudioView(); };
            v.Compare.Click += (s, e) =>
            {
                if (v.Scope.HasSnapshot) v.Scope.ClearSnapshot();
                else if (_mic == null) { StartMicAnalyzer(); v.Scope.Hint = "Talk for a few seconds, then press Compare again."; }
                else if (!v.Scope.Snapshot()) DarkDialog.Info(this, "Keep talking", "The analyzer needs a few seconds of your voice before it can take a \"before\". Talk normally (read something out loud), then press Compare again.");
                RefreshAudioView();
            };
            v.Scope.ChainAt = f => MicChainAt(f);
            for (int i = 0; i < v.MicChecks.Length; i++)
            {
                int k = i;
                v.MicChecks[i].Checked = _settings.MicFilters.Contains(k);
                v.MicChecks[i].CheckedChanged += (s, e) => { if (v.MicChecks[k].Checked) _settings.MicFilters.Add(k); else _settings.MicFilters.Remove(k); QueueAudioWrite(); RefreshAudioView(); };
            }
            v.Correction.Click += (s, e) => CorrectionMenu();
            v.Level.Click += (s, e) =>
            {
                var m = DarkMenus.New();
                string[] modes = { "Loud: boosts make it louder (like FxSound; very loud songs can crackle)", "Balanced: half the boost comes back off", "Never distort: everything is lowered by the biggest boost (quieter)" };
                for (int i = 0; i < 3; i++) { int k = i; var it = DarkMenus.Item(modes[i], () => { _settings.EqLevelMode = k; QueueAudioWrite(); RefreshAudioView(); }); it.Checked = _settings.EqLevelMode == i; m.Items.Add(it); }
                m.Show(v.Level, new Point(0, v.Level.Height + Theme.S(4)));
            };
            v.Install.Click += (s, e) => InstallEqApo();
            v.Configurator.Click += (s, e) =>
            {
                string ip = _demo ? null : EqApo.InstallPath();
                if (ip == null) { InstallEqApo(); return; }
                Shell(Path.Combine(ip, "Configurator.exe"));
            };
            _audioWrite = new Timer { Interval = 300 };
            _audioWrite.Tick += (s, e) => { _audioWrite.Stop(); WriteAudioConfig(); };
            _vizTimer = new Timer { Interval = 33 };
            _vizTimer.Tick += (s, e) =>
            {
                v.Viz.Invalidate();
                if (_mic != null)
                {
                    v.Scope.Tick();
                    if (_talk == null) { v.MicLevel = (float)Math.Pow(10, _mic.PeakDb / 20); v.Meter.Invalidate(); }
                    if (!_mic.Running && _mic.Error != null) { string err = _mic.Error; StopMicAnalyzer(); RefreshAudioView(); DarkDialog.Info(this, "Mic analyzer stopped", err); }
                }
                if (_talk != null) { v.MicLevel = _talk.Level; v.Meter.Invalidate(); if (!_talk.Running && _talk.Error != null) { string err = _talk.Error; StopTalkback(); DarkDialog.Info(this, "Talkback stopped", err); } }
            };
            v.Tips.Text =
                "Tips\n" +
                "• Equalizer APO only changes devices you tick in its Configurator (\"Equalizer APO Devices\" above): tick the output you listen on and the mic you use.\n" +
                "• Talkback plays your mic, with the chain above, into your headphones so you hear changes as you make them. Use headphones: speakers will feed back.\n" +
                "• The mic changes are small on purpose (2-3 dB at Normal strength), so they're easier to see than hear; Strength: Strong doubles them. Mic analyzer: talk, press Compare, tick or untick a filter, keep talking: the yellow strip shows how much each frequency moved, the dashed line what the filter should do.\n" +
                "• Set your mic gain so loud speech peaks around −12 dB (the meter stays out of the red). Quiet dynamic mics often use an inline booster (Cloudlifter, FetHead); those need 48V phantom power switched on.\n" +
                "• Level: \"Loud\" (default) keeps boosts louder like FxSound. FxSound also has a built-in limiter that stops the loudest moments from crackling; Equalizer APO doesn't, so if a loud song crackles pick \"Balanced\" or lower the boosts.\n" +
                "• High-impedance headphones (250 Ω and up) need a strong headphone output; if they sound thin or quiet at full volume, the output may be the limit, not the EQ.";
        }

        void PresetMenu()
        {
            var m = DarkMenus.New();
            foreach (var p in SoundPreset.BuiltIn)
            {
                var pr = p; var it = DarkMenus.Item(p.Name, () => ApplyPreset(pr)); it.Checked = _settings.EqPreset == p.Name; m.Items.Add(it);
            }
            var user = AllPresets().Where(p => p.User).ToList();
            if (user.Count > 0)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(new ToolStripLabel("YOUR PRESETS") { ForeColor = Theme.TextFaint, Font = Theme.TinyBold });
                foreach (var p in user) { var pr = p; var it = DarkMenus.Item(p.Name, () => ApplyPreset(pr)); it.Checked = _settings.EqPreset == p.Name; m.Items.Add(it); }
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenus.Item("Save Current Sound as a Preset…", SavePreset));
            if (user.Any(p => p.Name == _settings.EqPreset)) m.Items.Add(DarkMenus.Item("Delete \"" + _settings.EqPreset + "\"", () =>
            {
                _settings.UserPresets.RemoveAll(x => x.StartsWith(_settings.EqPreset + "|"));
                _settings.EqPreset = "Custom"; _settings.Save(); RefreshAudioView();
            }));
            m.Show(_audioView.Preset, new Point(0, _audioView.Preset.Height + Theme.S(4)));
        }

        void ApplyPreset(SoundPreset p)
        {
            var v = _audioView;
            _audioApplying = true;
            v.Clarity.Value = p.Clarity; v.Bass.Value = p.Bass; v.Loudness.Value = p.Loudness; v.Stereo.Value = p.Width; v.Boost.Value = p.Boost;
            Array.Copy(p.Eq, v.Curve.Gains, 10);
            Array.Copy(p.Freqs ?? EqCurve.DefaultFreqs, v.Curve.Bands, 10);
            _audioApplying = false;
            _settings.EqPreset = p.Name;
            foreach (Control c in new Control[] { v.Clarity, v.Bass, v.Loudness, v.Stereo, v.Boost, v.Curve }) c.Invalidate();
            QueueAudioWrite(); RefreshAudioView();
        }

        internal static bool EqFreqsValid(double[] f)
        {
            for (int i = 0; i < f.Length; i++) { if (f[i] < 20 || f[i] > 20000 || double.IsNaN(f[i])) return false; if (i > 0 && f[i] <= f[i - 1]) return false; }
            return true;
        }

        /// <summary>Right-click a point or its Hz tag: type an exact frequency, or put it back.</summary>
        void BandMenu(int i, Point pt)
        {
            var c = _audioView.Curve;
            var m = DarkMenus.New();
            m.Items.Add(DarkMenus.Item("Set Frequency… (now " + EqCurve.Hz(c.Bands[i]) + " Hz)", () =>
            {
                string t = Prompt("Band " + (i + 1) + " frequency", "Frequency in Hz (" + EqCurve.Hz(i == 0 ? 20 : c.Bands[i - 1] * 1.2) + " to " + EqCurve.Hz(i == 9 ? 20000 : c.Bands[i + 1] / 1.2) + "; \"2k\" works too):", c.Bands[i].ToString("0"));
                if (string.IsNullOrWhiteSpace(t)) return;
                t = t.Trim().ToLowerInvariant().Replace("hz", "").Trim();
                double mul = 1; if (t.EndsWith("k")) { mul = 1000; t = t.Substring(0, t.Length - 1); }
                double f; if (double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) c.SetFreq(i, f * mul);
            }));
            var reset = DarkMenus.Item("Back to " + EqCurve.Hz(EqCurve.DefaultFreqs[i]) + " Hz", () => c.SetFreq(i, EqCurve.DefaultFreqs[i]));
            reset.Enabled = Math.Abs(c.Bands[i] - EqCurve.DefaultFreqs[i]) > 0.01; m.Items.Add(reset);
            var all = DarkMenus.Item("All Bands Back to Standard Frequencies", () => { Array.Copy(EqCurve.DefaultFreqs, c.Bands, 10); c.Invalidate(); _settings.EqPreset = "Custom"; QueueAudioWrite(); RefreshAudioView(); });
            all.Enabled = !c.Bands.SequenceEqual(EqCurve.DefaultFreqs); m.Items.Add(all);
            m.Items.Add(DarkMenus.Item("Gain Back to 0 dB", () => { c.Gains[i] = 0; c.Invalidate(); _settings.EqPreset = "Custom"; QueueAudioWrite(); RefreshAudioView(); }));
            m.Show(c, pt);
        }

        void SavePreset()
        {
            string name = Prompt("Save Preset", "Name for this sound:", _settings.EqPreset == "Custom" ? "My sound" : _settings.EqPreset + " (mine)");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim().Replace("|", " ");
            var v = _audioView;
            var p = new SoundPreset { Name = name, Clarity = v.Clarity.Value, Bass = v.Bass.Value, Loudness = v.Loudness.Value, Width = v.Stereo.Value, Boost = v.Boost.Value, Eq = v.Curve.Gains.ToArray(), Freqs = v.Curve.Bands.ToArray() };
            _settings.UserPresets.RemoveAll(x => x.StartsWith(name + "|"));
            _settings.UserPresets.Add(p.Serialize());
            _settings.EqPreset = name; _settings.Save(); RefreshAudioView();
        }

        string Prompt(string title, string label, string initial)
        {
            using (var f = new Form { Text = "AllScope – " + title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, BackColor = Theme.Panel, ForeColor = Theme.Text, AutoScaleMode = AutoScaleMode.None })
            {
                int pad = Theme.S(18), W = Theme.S(380);
                var l = new Label { Text = label, AutoSize = true, Location = new Point(pad, pad), Font = Theme.Ui, ForeColor = Theme.Text };
                var tb = new TextBox { Text = initial, Location = new Point(pad, pad + Theme.S(28)), Width = W - pad * 2, Font = Theme.Ui, BackColor = Theme.Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                var ok = new DarkButton("Save", true) { Size = new Size(Theme.S(90), Theme.S(32)), Location = new Point(W - pad - Theme.S(90), pad + Theme.S(70)), DialogResult = DialogResult.OK };
                var cancel = new DarkButton("Cancel") { Size = new Size(Theme.S(90), Theme.S(32)), Location = new Point(W - pad - Theme.S(190), pad + Theme.S(70)), DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.ClientSize = new Size(W, pad * 2 + Theme.S(102));
                return f.ShowDialog(this) == DialogResult.OK ? tb.Text : null;
            }
        }

        bool AudioReady()
        {
            if (_demo || EqApo.ConfigPath() != null) return true;
            InstallEqApo();
            return false;
        }

        void InstallEqApo()
        {
            if (_demo) { DarkDialog.Info(this, "Demo mode", "Made-up data: nothing is installed."); return; }
            string body = "The sound effects, EQ and mic chain work through Equalizer APO, a free, open-source audio component for Windows (FxSound installs its own one the same way; Windows needs one to change the sound of every app).\n\n" +
                "1. AllScope opens its download page. Run the installer.\n" +
                "2. In the Configurator window it shows at the end, tick the output you listen on (Playback devices) and your mic (Capture devices), then OK. It may ask to restart.\n" +
                "3. Come back here: everything works right away.\n\n" +
                "The visualizer and talkback work without it.";
            if (DarkDialog.Confirm(this, "Install Equalizer APO?", body, null, "Open the Download Page", Theme.Accent))
                Shell("https://sourceforge.net/projects/equalizerapo/files/latest/download");
        }

        void LoadAutoEq()
        {
            try
            {
                string f = Path.Combine(AppPaths.DataDir, "headphone-correction.txt");
                if (File.Exists(f)) _autoEq = EqFilter.Parse(File.ReadAllText(f), out _autoEqPreamp);
            }
            catch { _autoEq = new List<EqFilter>(); }
        }

        void CorrectionMenu()
        {
            var m = DarkMenus.New();
            if (_autoEq.Count > 0)
            {
                var on = DarkMenus.Item("Use the Correction (" + (_settings.EqCorrectionName ?? "Imported") + ")", () => { _settings.EqCorrectionOn = !_settings.EqCorrectionOn; QueueAudioWrite(); RefreshAudioView(); });
                on.Checked = _settings.EqCorrectionOn; m.Items.Add(on);
                m.Items.Add(DarkMenus.Item("Remove It", () =>
                {
                    try { File.Delete(Path.Combine(AppPaths.DataDir, "headphone-correction.txt")); } catch { }
                    _autoEq.Clear(); _settings.EqCorrectionOn = false; _settings.EqCorrectionName = null; QueueAudioWrite(); RefreshAudioView();
                }));
                m.Items.Add(new ToolStripSeparator());
            }
            m.Items.Add(DarkMenus.Item("Import an AutoEq / Equalizer APO File…", ImportCorrection));
            m.Items.Add(DarkMenus.Item("Find the One for Your Headphones (AutoEq)", () =>
            {
                Shell("https://autoeq.app/");
                DarkDialog.Info(this, "Headphone correction", "AutoEq has measured corrections for thousands of headphones.\n\nOn the page that opened: pick your headphones, choose Equalizer APO as the app, download the ParametricEQ file, then use \"Import an AutoEq / Equalizer APO file…\" here.");
            }));
            m.Show(_audioView.Correction, new Point(0, _audioView.Correction.Height + Theme.S(4)));
        }

        void ImportCorrection()
        {
            using (var d = new OpenFileDialog { Filter = "Equalizer settings (*.txt)|*.txt|All files|*.*", Title = "Import a headphone correction (AutoEq ParametricEQ.txt)" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string text = File.ReadAllText(d.FileName);
                    double pre; var list = EqFilter.Parse(text, out pre);
                    if (list.Count == 0) { DarkDialog.Info(this, "Nothing to import", "That file has no \"Filter: ON …\" lines. Use the ParametricEQ file from AutoEq (Equalizer APO format)."); return; }
                    File.WriteAllText(Path.Combine(AppPaths.DataDir, "headphone-correction.txt"), "Preamp: " + pre.ToString("0.0", CultureInfo.InvariantCulture) + " dB\r\n" + string.Join("\r\n", list.Select(f => f.ToApo())));
                    _autoEq = list; _autoEqPreamp = pre;
                    _settings.EqCorrectionOn = true;
                    _settings.EqCorrectionName = Path.GetFileNameWithoutExtension(d.FileName).Replace(" ParametricEQ", "");
                    QueueAudioWrite(); RefreshAudioView();
                }
                catch (Exception ex) { DarkDialog.Info(this, "Couldn't read it", ex.Message); }
            }
        }

        void PickAudioDevice(Control anchor, bool capture)
        {
            var m = DarkMenus.New();
            var list = _audioDevices.Where(d => d.Capture == capture).ToList();
            if (list.Count == 0) m.Items.Add(DarkMenus.Item(capture ? "No microphones found" : "No outputs found", () => { }));
            foreach (var d in list)
            {
                var dev = d;
                var it = DarkMenus.Item(d.Display, () =>
                {
                    if (capture) _settings.EqInDevice = dev.Guid; else _settings.EqOutDevice = dev.Guid;
                    if (_talk != null) { StopTalkback(); ToggleTalkback(); }
                    QueueAudioWrite(); RefreshAudioView();
                });
                it.Checked = (capture ? _settings.EqInDevice : _settings.EqOutDevice) == d.Guid;
                m.Items.Add(it);
            }
            m.Show(anchor, new Point(0, anchor.Height + Theme.S(4)));
        }

        static string GuidOf(string mmId) { if (mmId == null) return null; int i = mmId.LastIndexOf('.'); return i >= 0 ? mmId.Substring(i + 1) : mmId; }

        void LoadAudioDevices()
        {
            if (_demo)
            {
                _audioDevices = new List<AudioDevice>
                {
                    new AudioDevice { Guid = "{demo-out}", Name = "Headphones", Interface = "USB Audio Interface" },
                    new AudioDevice { Guid = "{demo-hdmi}", Name = "Monitor speakers", Interface = "HDMI Audio" },
                    new AudioDevice { Guid = "{demo-in}", Name = "Microphone", Interface = "USB Audio Interface", Capture = true },
                };
            }
            else _audioDevices = EqApo.Devices();
            // first time: Windows' default output and mic
            if (string.IsNullOrEmpty(_settings.EqOutDevice) || !_audioDevices.Any(d => d.Guid == _settings.EqOutDevice && !d.Capture))
            {
                string def = _demo ? null : GuidOf(AudioCapture.DefaultDeviceId(false));
                _settings.EqOutDevice = _audioDevices.Where(d => !d.Capture).OrderByDescending(d => string.Equals(d.Guid, def, StringComparison.OrdinalIgnoreCase)).Select(d => d.Guid).FirstOrDefault();
            }
            if (string.IsNullOrEmpty(_settings.EqInDevice) || !_audioDevices.Any(d => d.Guid == _settings.EqInDevice && d.Capture))
            {
                string def = _demo ? null : GuidOf(AudioCapture.DefaultDeviceId(true));
                _settings.EqInDevice = _audioDevices.Where(d => d.Capture).OrderByDescending(d => string.Equals(d.Guid, def, StringComparison.OrdinalIgnoreCase)).Select(d => d.Guid).FirstOrDefault();
            }
        }

        void QueueAudioWrite()
        {
            var v = _audioView;
            _settings.EqBands = v.Curve.Gains.ToArray();
            _settings.EqFreqs = v.Curve.Bands.ToArray();
            _settings.FxClarity = v.Clarity.Value; _settings.FxBass = v.Bass.Value; _settings.FxLoudness = v.Loudness.Value; _settings.FxWidth = v.Stereo.Value; _settings.FxBoost = v.Boost.Value;
            _settings.Save();
            v.Curve.Effects = EffectFilters();
            v.Curve.Invalidate();
            _audioWrite.Stop(); _audioWrite.Start();
        }

        /// <summary>The effect sliders as filters (also drawn in the EQ curve).</summary>
        List<EqFilter> EffectFilters()
        {
            var v = _audioView;
            var l = new List<EqFilter>();
            if (v.Clarity.Value > 0) { l.Add(new EqFilter { Type = "HSC", Fc = 8000, Gain = v.Clarity.Value * 0.6, Q = 0.71 }); l.Add(new EqFilter { Type = "PK", Fc = 3000, Gain = v.Clarity.Value * 0.25, Q = 1.0 }); }
            if (v.Bass.Value > 0) l.Add(new EqFilter { Type = "LSC", Fc = 105, Gain = v.Bass.Value * 0.9, Q = 0.71 });
            if (v.Loudness.Value > 0) { l.Add(new EqFilter { Type = "LSC", Fc = 60, Gain = v.Loudness.Value * 0.7, Q = 0.71 }); l.Add(new EqFilter { Type = "HSC", Fc = 10000, Gain = v.Loudness.Value * 0.4, Q = 0.71 }); }
            return l;
        }

        /// <summary>Writes AllScope.txt in Equalizer APO's config folder and makes config.txt include it. Equalizer APO picks it up instantly.</summary>
        void WriteAudioConfig()
        {
            if (_demo) { RefreshAudioView(); return; }
            string dir = EqApo.ConfigPath();
            if (dir == null) { RefreshAudioView(); return; }
            try
            {
                var ci = CultureInfo.InvariantCulture;
                var v = _audioView;
                var sb = new StringBuilder();
                sb.AppendLine("# Written by AllScope (Audio tab). Change it there: edits here are replaced.");
                if (_settings.EqOutOn && !string.IsNullOrEmpty(_settings.EqOutDevice))
                {
                    sb.AppendLine("Device: " + _settings.EqOutDevice);
                    if (_settings.EqCorrectionOn && _autoEq.Count > 0)
                    {
                        sb.AppendLine("# headphone correction: " + (_settings.EqCorrectionName ?? "imported"));
                        // its own level drop follows the Level setting too: Loud keeps none, Balanced half, Never distort all of it
                        double cp = _autoEqPreamp * (_settings.EqLevelMode == 2 ? 1 : _settings.EqLevelMode == 1 ? 0.5 : 0);
                        if (Math.Abs(cp) >= 0.05) sb.AppendLine("Preamp: " + cp.ToString("0.0", ci) + " dB");
                        foreach (var f in _autoEq) sb.AppendLine(f.ToApo());
                    }
                    var fx = EffectFilters();
                    if (fx.Count > 0) { sb.AppendLine("# effects"); foreach (var f in fx) sb.AppendLine(f.ToApo()); }
                    var gains = v.Curve.Gains;
                    sb.AppendLine("GraphicEQ: " + string.Join("; ", v.Curve.Bands.Select((b, i) => b.ToString(ci) + " " + gains[i].ToString("0.0", ci))));
                    // the biggest boost anywhere (EQ + effects), for the Level setting below
                    double peak = 0;
                    for (int i = 0; i <= 120; i++) { double f = Math.Pow(10, Math.Log10(20) + i / 120.0 * 3); peak = Math.Max(peak, v.Curve.GraphicAt(f) + fx.Sum(x => x.DbAt(f))); }
                    // Loud (default, like FxSound): boosts make it louder, nothing is pulled down; very loud songs may clip.
                    // Balanced: pull down by half the biggest boost. Never distort: pull down by all of it (quieter).
                    double comp = _settings.EqLevelMode == 2 ? Math.Max(0, peak) : _settings.EqLevelMode == 1 ? Math.Max(0, peak) / 2 : 0;
                    double pre = -comp + v.Boost.Value;
                    if (Math.Abs(pre) >= 0.05) sb.AppendLine("Preamp: " + pre.ToString("0.0", ci) + " dB");
                    double w = v.Stereo.Value;
                    if (w > 0) { double k = w * 0.04; sb.AppendLine("Copy: L=" + (1 + k).ToString("0.###", ci) + "*L+" + (-k).ToString("0.###", ci) + "*R R=" + (1 + k).ToString("0.###", ci) + "*R+" + (-k).ToString("0.###", ci) + "*L"); }
                    else if (w < 0) { double c = -w * 0.03; sb.AppendLine("Copy: L=" + (1 - c).ToString("0.###", ci) + "*L+" + c.ToString("0.###", ci) + "*R R=" + (1 - c).ToString("0.###", ci) + "*R+" + c.ToString("0.###", ci) + "*L"); }
                }
                if (_settings.EqInOn && !string.IsNullOrEmpty(_settings.EqInDevice))
                {
                    sb.AppendLine("Device: " + _settings.EqInDevice);
                    foreach (int k in _settings.MicFilters.Where(x => x >= 0 && x < MicFilters.Length).OrderBy(x => x)) foreach (var f in MicChain(k)) sb.AppendLine(f.ToApo());
                }
                sb.AppendLine("Device: all");
                File.WriteAllText(Path.Combine(dir, "AllScope.txt"), sb.ToString());
                EnsureIncluded(dir);
                _audioError = null;
            }
            catch (Exception ex) { _audioError = ex.Message; }
            RefreshAudioView();
        }

        /// <summary>
        /// config.txt is Equalizer APO's main file. The first time, AllScope keeps a copy and replaces it with a line that
        /// loads AllScope's settings (its installer leaves a demo EQ in there that would stack with ours).
        /// </summary>
        void EnsureIncluded(string dir)
        {
            string cfg = Path.Combine(dir, "config.txt");
            string text = File.Exists(cfg) ? File.ReadAllText(cfg) : "";
            if (text.IndexOf("Include: AllScope.txt", StringComparison.OrdinalIgnoreCase) >= 0) return;
            string backup = Path.Combine(dir, "config.before-AllScope.txt");
            if (text.Length > 0 && !File.Exists(backup)) File.Copy(cfg, backup);
            File.WriteAllText(cfg, "# AllScope manages the equalizer (Audio tab). Your previous settings are in config.before-AllScope.txt.\r\nInclude: AllScope.txt\r\n");
        }

        // ------------------------------------------------------------------ visualizer + talkback

        /// <summary>The visualizer only listens while the Audio tab is open.</summary>
        MicAnalyzer _mic;
        string _micGuid;

        /// <summary>The mic chain's response at f in dB (0 when the chain is off).</summary>
        double MicChainAt(double f)
        {
            if (!_settings.EqInOn) return 0;
            double d = 0;
            foreach (int k in _settings.MicFilters) if (k >= 0 && k < MicFilters.Length) foreach (var flt in MicChain(k)) d += flt.DbAt(f);
            return d;
        }

        void StartMicAnalyzer()
        {
            if (_mic != null) return;
            _micGuid = _settings.EqInDevice;
            _mic = new MicAnalyzer(_micGuid, _demo);
            if (_demo) _mic.DemoChain = f => MicChainAt(f);
            _audioView.Scope.Source = _mic;
            _mic.Start();
            _vizTimer.Start();
        }

        void StopMicAnalyzer()
        {
            if (_mic != null) { _mic.Stop(); _mic = null; }
            _audioView.Scope.Source = null; _audioView.Scope.ClearSnapshot(); _audioView.Scope.Invalidate();
            if (_talk == null) { _audioView.MicLevel = 0; _audioView.Meter.Invalidate(); }
        }

        void AudioTabShown(bool shown)
        {
            if (shown)
            {
                if (_viz == null) { _viz = new AudioCapture(_demo); _audioView.Viz.Source = _viz; _viz.Start(); }
                _vizTimer.Start();
            }
            else
            {
                if (_viz != null) { _viz.Stop(); _viz = null; _audioView.Viz.Source = null; }
                if (_talk == null) StopMicAnalyzer();   // don't keep the mic open behind your back
                if (_talk == null) _vizTimer.Stop();
            }
        }

        void ToggleTalkback()
        {
            if (_talk != null) { StopTalkback(); RefreshAudioView(); return; }
            if (_demo) { DarkDialog.Info(this, "Demo mode", "Talkback plays your mic into your headphones; in demo mode nothing is played."); return; }
            if (!_settings.TalkbackWarned)
            {
                if (!DarkDialog.Confirm(this, "Hear yourself?", "Talkback plays your mic, with the mic chain applied, into " + (_audioDevices.FirstOrDefault(d => d.Guid == _settings.EqOutDevice)?.Display ?? "your output") + " so you hear changes as you make them.\n\nWear headphones: through speakers it feeds back into the mic (a loud howl).", null, "Start Talkback", Theme.Accent)) return;
                _settings.TalkbackWarned = true; _settings.Save();
            }
            _talk = new AudioCapture.Talkback(_settings.EqInDevice, _settings.EqOutDevice);
            _talk.Start();
            StartMicAnalyzer();   // see the change as well as hear it
            _vizTimer.Start();
            RefreshAudioView();
        }

        void StopTalkback()
        {
            if (_talk != null) { _talk.Stop(); _talk = null; }
            _audioView.MicLevel = 0; _audioView.Meter.Invalidate();
            if (!_audioView.Visible) _vizTimer.Stop();
        }

        void RefreshAudioView()
        {
            if (!_audioLoaded) { _audioLoaded = true; LoadAudioDevices(); _audioView.Curve.Effects = EffectFilters(); }
            var v = _audioView;
            bool installed = _demo || EqApo.ConfigPath() != null;
            v.Install.Visible = !installed; v.Install.Enabled = !installed;
            var outDev = _audioDevices.FirstOrDefault(d => d.Guid == _settings.EqOutDevice);
            var inDev = _audioDevices.FirstOrDefault(d => d.Guid == _settings.EqInDevice);
            if (_mic != null && _micGuid != _settings.EqInDevice) { StopMicAnalyzer(); StartMicAnalyzer(); }   // input changed
            v.Analyze.Text = "Analyzer: " + (_mic != null ? "On" : "Off"); v.Analyze.On = _mic != null; v.Analyze.OnColor = Theme.Good;
            v.Compare.Text = v.Scope.HasSnapshot ? "Compare: Clear \"Before\"" : "Compare: Take \"Before\"";
            v.Compare.On = v.Scope.HasSnapshot; v.Compare.OnColor = Color.FromArgb(251, 191, 36);
            v.Analyze.Invalidate(); v.Compare.Invalidate(); v.ScopeBar.Relayout();
            v.Power.Text = "Sound Effects: " + (_settings.EqOutOn ? "On" : "Off"); v.Power.On = _settings.EqOutOn; v.Power.OnColor = Theme.Good;
            v.Preset.Text = "Preset: " + (_settings.EqPreset ?? "Flat") + " ▾";
            v.InOn.Text = "Mic Chain: " + (_settings.EqInOn ? "On" : "Off"); v.InOn.On = _settings.EqInOn; v.InOn.OnColor = Theme.Good;
            v.Talk.Text = "Talkback: " + (_talk != null ? "On" : "Off"); v.Talk.On = _talk != null; v.Talk.OnColor = Theme.Warn;
            v.MicStrength.Text = "Strength: " + StrengthNames[Math.Max(0, Math.Min(2, _settings.MicStrength))] + " ▾";
            v.MicStrength.Width = v.MicStrength.PreferredWidth() + Theme.S(10);
            for (int i = 0; i < v.MicChecks.Length && i < MicFilters.Length; i++) { string t = MicLabel(i); if (v.MicChecks[i].Text != t) v.MicChecks[i].Text = t; }
            UpdateMicStatus(installed);
            v.Meter.Visible = _talk != null;
            v.OutDevice.Text = "Output: " + (outDev != null ? outDev.Display : "Pick One");
            v.InDevice.Text = "Input: " + (inDev != null ? inDev.Display : "Pick One");
            v.Level.Text = "Level: " + (new[] { "Loud", "Balanced", "Never distort" })[Math.Max(0, Math.Min(2, _settings.EqLevelMode))] + " ▾";
            v.Correction.Text = _autoEq.Count > 0 ? "Correction: " + (_settings.EqCorrectionName ?? "imported") + (_settings.EqCorrectionOn ? " (on)" : " (off)") : "Headphone Correction (AutoEq)…";
            v.Correction.On = _settings.EqCorrectionOn && _autoEq.Count > 0;
            v.Curve.Correction = _autoEq; v.Curve.CorrectionOn = _settings.EqCorrectionOn;
            v.Curve.Enabled2 = _settings.EqOutOn;
            foreach (var sl in new[] { v.Clarity, v.Bass, v.Loudness, v.Stereo, v.Boost }) { sl.Active = _settings.EqOutOn; sl.Invalidate(); }
            v.Curve.Invalidate();
            foreach (var b in new[] { v.Power, v.Preset, v.InOn, v.Talk, v.OutDevice, v.InDevice, v.Correction, v.Level, v.MicStrength }) b.Invalidate();
            v.Bar.Relayout(); v.MicBar.Relayout(); v.EqBar.Relayout();
            if (!installed) v.SetStatus("Equalizer APO isn't installed yet (the free audio component that does the processing)", Theme.Warn);
            else if (_audioError != null) v.SetStatus("Couldn't write the settings: " + _audioError, Theme.Bad);
            else if (_settings.EqOutOn && _outState == EqApo.ApoState.NotOnDevice) v.SetStatus("Not applied: Equalizer APO isn't set up on " + (outDev != null ? outDev.Name : "this output") + ". Open \"Equalizer APO Devices\" and tick it under Playback devices.", Theme.Warn);
            else if (_settings.EqOutOn && _outState == EqApo.ApoState.EnhancementsOff) v.SetStatus("Not applied: Windows has audio enhancements turned off for " + (outDev != null ? outDev.Name : "this output") + " (Sound settings > the device > Audio enhancements).", Theme.Warn);
            else v.SetStatus(_demo ? "demo: nothing is changed" : "", Theme.TextDim);
        }
    }
}
