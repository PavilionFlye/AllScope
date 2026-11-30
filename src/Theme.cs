using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace AllScope
{
    internal static class Theme
    {
        public static float Scale = 1f;
        public static int S(float v) { return (int)Math.Round(v * Scale); }
        public static float F(float v) { return v * Scale; }

        // ---- colours: set once at startup from the chosen palette (Options > Appearance), before any window exists ----
        public static Color Bg, Panel, PanelAlt, PanelHover, Border, Text, TextDim, TextFaint, Accent, Good, Warn, Bad;
        public static bool IsLight;
        /// <summary>Slightly raised fields (tables, text boxes), alternate rows, selection, sunken areas and the radar's glow.</summary>
        public static Color Field, FieldAlt, RowAlt, Selection, Deep, Glow, MenuSelected;
        public static Palette Current;

        // ---- fonts and sizes ----
        public static Font Ui, UiBold, UiSmall, UiSmallBold, Tiny, TinyBold, Title, Subtitle, Mono, MonoSmall, Big, Stat;
        public static string Family = "Segoe UI";
        public static float TextScale = 1f;
        public static bool BoldText;
        public static bool ReducedMotion;

        static Theme() { ApplyPalette(Palette.Find("Midnight"), null); }

        public static void ApplyPalette(Palette p, string accent)
        {
            Current = p;
            Bg = p.Bg; Panel = p.Panel; PanelAlt = p.PanelAlt; PanelHover = p.PanelHover; Border = p.Border;
            Text = p.Text; TextDim = p.TextDim; TextFaint = p.TextFaint;
            Accent = p.Accent; Good = p.Good; Warn = p.Warn; Bad = p.Bad;
            IsLight = p.Light;
            var ac = Palette.AccentByName(accent, p.Light);
            if (ac.HasValue) Accent = ac.Value;
            Field = Mix(Panel, Text, IsLight ? 0.02f : 0.025f);
            FieldAlt = Mix(Panel, Text, IsLight ? 0.045f : 0.045f);
            RowAlt = Mix(Panel, Text, IsLight ? 0.03f : 0.018f);
            Selection = Mix(Panel, Accent, IsLight ? 0.16f : 0.22f);
            Deep = IsLight ? Mix(Bg, Panel, 0.4f) : Mix(Bg, Panel, 0.35f);
            Glow = Mix(Panel, Accent, IsLight ? 0.07f : 0.06f);
            MenuSelected = Mix(PanelAlt, Accent, 0.14f);
        }

        public static void Init(float dpiX)
        {
            Scale = (dpiX > 0 ? dpiX / 96f : 1f) * TextScale;
            string semi = Family == "Segoe UI" ? "Segoe UI Semibold" : Family;
            FontStyle semiStyle = Family == "Segoe UI" ? FontStyle.Regular : FontStyle.Bold;
            string body = BoldText ? semi : Family;
            FontStyle bodyStyle = BoldText ? semiStyle : FontStyle.Regular;
            float k = TextScale;
            Ui = MakeFont(body, 9f * k, bodyStyle, FontStyle.Bold);
            UiBold = MakeFont(semi, 9.5f * k, semiStyle, FontStyle.Bold);
            UiSmall = MakeFont(body, 8.25f * k, bodyStyle, FontStyle.Bold);
            UiSmallBold = MakeFont(semi, 8.25f * k, semiStyle, FontStyle.Bold);
            Tiny = MakeFont(body, 7.5f * k, bodyStyle, FontStyle.Bold);
            TinyBold = MakeFont(semi, 7.5f * k, semiStyle, FontStyle.Bold);
            Title = MakeFont(semi, 15f * k, semiStyle, FontStyle.Bold);
            Subtitle = MakeFont(body, 8.25f * k, bodyStyle, FontStyle.Bold);
            Mono = MakeFont("Consolas", 8.75f * k, BoldText ? FontStyle.Bold : FontStyle.Regular);
            MonoSmall = MakeFont("Consolas", 7.75f * k, BoldText ? FontStyle.Bold : FontStyle.Regular);
            Big = MakeFont(semi, 12f * k, semiStyle, FontStyle.Bold);
            Stat = MakeFont(semi, 13f * k, semiStyle, FontStyle.Bold);
        }

        /// <summary>A plain font in the chosen family, scaled by the text size setting (for the Connection and Memory views).</summary>
        public static Font Font(float points, bool bold = false)
        {
            return MakeFont(Family, points * TextScale, bold || BoldText ? FontStyle.Bold : FontStyle.Regular);
        }

        static readonly HashSet<string> Installed = InstalledFamilies();

        static HashSet<string> InstalledFamilies()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { using (var c = new InstalledFontCollection()) foreach (var f in c.Families) set.Add(f.Name); } catch { }
            return set;
        }

        /// <summary>Uses the family if installed; otherwise falls back (e.g. "Segoe UI Semibold" -> bold Segoe UI / Sans Serif).</summary>
        static Font MakeFont(string family, float size, FontStyle style, FontStyle fallbackStyle = FontStyle.Regular)
        {
            try
            {
                if (Installed.Contains(family)) return new Font(family, size, style, GraphicsUnit.Point);
                string baseFamily = family.Replace(" Semibold", "").Replace(" Light", "");
                FontStyle st = style | fallbackStyle;
                if (Installed.Contains(baseFamily)) return new Font(baseFamily, size, st, GraphicsUnit.Point);
                if (family == "Consolas") return new Font(FontFamily.GenericMonospace, size, st, GraphicsUnit.Point);
                return new Font(FontFamily.GenericSansSerif, size, st, GraphicsUnit.Point);
            }
            catch { return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point); }
        }

        // ---- cached GDI+ objects (UI thread only) ----
        static readonly Dictionary<int, SolidBrush> Brushes = new Dictionary<int, SolidBrush>();
        static readonly Dictionary<long, Pen> Pens = new Dictionary<long, Pen>();

        public static SolidBrush Brush(Color c)
        {
            int k = c.ToArgb();
            SolidBrush b;
            if (!Brushes.TryGetValue(k, out b))
            {
                if (Brushes.Count > 4000) { foreach (var x in Brushes.Values) x.Dispose(); Brushes.Clear(); }
                b = new SolidBrush(c);
                Brushes[k] = b;
            }
            return b;
        }

        public static Pen Pen(Color c, float width)
        {
            long k = ((long)(uint)c.ToArgb() << 16) | (long)(width * 100);
            Pen p;
            if (!Pens.TryGetValue(k, out p))
            {
                if (Pens.Count > 2000) { foreach (var x in Pens.Values) x.Dispose(); Pens.Clear(); }
                p = new Pen(c, width);
                Pens[k] = p;
            }
            return p;
        }

        public static Color A(Color c, int alpha) { return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c.R, c.G, c.B); }
        public static Color A(Color c, float alpha01) { return A(c, (int)(alpha01 * 255)); }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
        {
            using (var p = RoundRect(r, radius)) g.FillPath(Brush(c), p);
        }

        public static void DrawRound(Graphics g, Color c, float width, RectangleF r, float radius)
        {
            using (var p = RoundRect(r, radius)) g.DrawPath(Pen(c, width), p);
        }

        public static string Bytes(double b)
        {
            if (b < 1024) return ((long)b) + " B";
            if (b < 1024 * 1024) return (b / 1024).ToString(b < 10 * 1024 ? "0.0" : "0") + " KB";
            if (b < 1024.0 * 1024 * 1024) return (b / 1024 / 1024).ToString(b < 10.0 * 1024 * 1024 ? "0.0" : "0") + " MB";
            return (b / 1024 / 1024 / 1024).ToString("0.00") + " GB";
        }

        public static string Rate(double bytesPerSec) { return Bytes(bytesPerSec) + "/s"; }

        public static Color GradeColor(string grade)
        {
            switch (grade)
            {
                case "A": return Good;
                case "B": return IsLight ? Color.FromArgb(77, 124, 15) : Color.FromArgb(163, 230, 53);
                case "C": return IsLight ? Color.FromArgb(161, 98, 7) : Color.FromArgb(250, 215, 70);
                case "D": return Warn;
                case "F": return Bad;
                default: return TextFaint;
            }
        }

        public static StringFormat NoWrap(StringAlignment h = StringAlignment.Near, StringAlignment v = StringAlignment.Near)
        {
            var f = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, Alignment = h, LineAlignment = v };
            return f;
        }

        public static readonly StringFormat Left = NoWrap();
        public static readonly StringFormat LeftMid = NoWrap(StringAlignment.Near, StringAlignment.Center);
        public static readonly StringFormat RightMid = NoWrap(StringAlignment.Far, StringAlignment.Center);
        public static readonly StringFormat CenterMid = NoWrap(StringAlignment.Center, StringAlignment.Center);
        public static readonly StringFormat Right = NoWrap(StringAlignment.Far, StringAlignment.Near);
        public static readonly StringFormat Center = NoWrap(StringAlignment.Center, StringAlignment.Near);

        static readonly StringFormat Typo = MakeTypo();
        static StringFormat MakeTypo()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
            return f;
        }

        /// <summary>Exact text width (no GDI+ padding), so text can be laid out piece by piece.</summary>
        public static float W(Graphics g, string s, Font f) { return g.MeasureString(s ?? "", f, PointF.Empty, Typo).Width; }

        public static void Quality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        /// <summary>Draws a small radar glyph used as the logo and the "All" row icon.</summary>
        public static void DrawLogo(Graphics g, RectangleF r, float sweepDeg)
        {
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, rad = Math.Min(r.Width, r.Height) / 2;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - rad, cy - rad, rad * 2, rad * 2);
                using (var pg = new PathGradientBrush(path) { CenterColor = A(Accent, 70), SurroundColors = new[] { A(Accent, 10) } })
                    g.FillPath(pg, path);
            }
            g.DrawEllipse(Pen(A(Accent, 200), Math.Max(1f, rad / 9)), cx - rad, cy - rad, rad * 2, rad * 2);
            g.DrawEllipse(Pen(A(Accent, 110), Math.Max(1f, rad / 12)), cx - rad * 0.55f, cy - rad * 0.55f, rad * 1.1f, rad * 1.1f);
            for (int i = 0; i < 8; i++)
                g.FillPie(Brush(A(Accent, 90 - i * 11)), cx - rad, cy - rad, rad * 2, rad * 2, sweepDeg - (i + 1) * 6, 6);
            float bx = cx + rad * 0.42f, by = cy - rad * 0.38f, br = Math.Max(1.5f, rad * 0.18f);
            g.FillEllipse(Brush(A(Bad, 90)), bx - br * 2, by - br * 2, br * 4, br * 4);
            g.FillEllipse(Brush(Bad), bx - br, by - br, br * 2, br * 2);
            g.FillEllipse(Brush(Text), cx - rad * 0.1f, cy - rad * 0.1f, rad * 0.2f, rad * 0.2f);
        }
    }
}
