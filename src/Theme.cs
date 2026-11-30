using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;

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
        /// <summary>Small capitals-style section labels ("MEMORY"), header stat labels.</summary>
        public static Font Label;
        /// <summary>The font for headings, big numbers and section labels ("" = the same as the text font).</summary>
        public static string DisplayFamily = "";
        /// <summary>The big number on a large Home card.</summary>
        public static Font Hero;
        /// <summary>Card borders: a touch softer than <see cref="Border"/>.</summary>
        public static Color CardBorder, CardTop;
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
            CardBorder = Mix(Border, Panel, IsLight ? 0.1f : 0.28f);
            CardTop = Mix(Panel, Text, IsLight ? 0f : 0.022f);
        }

        /// <summary>The font choices that are installed here (Segoe UI Variable is Windows 11's).</summary>
        /// <summary>Choices for headings and numbers: the text font, the bundled fonts, and a couple of Windows' own.</summary>
        public static string[] DisplayChoices()
        {
            var l = new List<string> { "Same as text" };
            l.AddRange(BundledFonts.Names.Where(BundledFonts.Has));
            if (Installed.Contains("Bahnschrift")) l.Add("Bahnschrift");
            if (HasVariable()) l.Add("Segoe UI Variable");
            return l.ToArray();
        }

        public static string[] FontChoices()
        {
            return Palette.Fonts.Where(f => f != "Segoe UI Variable" || HasVariable()).ToArray();
        }

        static bool HasVariable() { return Installed.Contains("Segoe UI Variable Text") && Installed.Contains("Segoe UI Variable Display"); }

        /// <summary>The first installed family starting with one of these names (Windows lists Segoe UI Variable's weights as their own families, sometimes cut short).</summary>
        static string FirstInstalled(params string[] prefixes)
        {
            foreach (var p in prefixes)
            {
                if (Installed.Contains(p)) return p;
                var hit = Installed.Where(n => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.Length).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        public static void Init(float dpiX)
        {
            Scale = (dpiX > 0 ? dpiX / 96f : 1f) * TextScale;
            string family = Family;
            if (family == "Segoe UI Variable" && !HasVariable()) family = "Segoe UI";
            string text = family, semi, display, displaySemi;
            FontStyle semiStyle = FontStyle.Regular;
            if (family == "Segoe UI Variable")
            {
                // Windows 11's UI font: the Text cut for reading sizes, the Display cut for big numbers
                text = "Segoe UI Variable Text";
                semi = FirstInstalled("Segoe UI Variable Text Semibold", "Segoe UI Variable Text Semib") ?? text;
                display = "Segoe UI Variable Display";
                displaySemi = FirstInstalled("Segoe UI Variable Display Semibold", "Segoe UI Variable Display Semib") ?? display;
                if (semi == text) semiStyle = FontStyle.Bold;
            }
            else if (family == "Segoe UI") { semi = "Segoe UI Semibold"; display = family; displaySemi = semi; }
            else { semi = family; display = family; displaySemi = family; semiStyle = FontStyle.Bold; }
            // headings and numbers can have a font of their own (the bundled ones carry AllScope's look)
            FontStyle displayStyle = semiStyle;
            if (!string.IsNullOrEmpty(DisplayFamily) && DisplayFamily != family)
            {
                if (BundledFonts.Has(DisplayFamily)) { display = DisplayFamily; displaySemi = BundledFonts.Has(DisplayFamily + " SemiBold") ? DisplayFamily + " SemiBold" : DisplayFamily; displayStyle = displaySemi == display ? FontStyle.Bold : FontStyle.Regular; }
                else if (DisplayFamily == "Bahnschrift" && Installed.Contains("Bahnschrift")) { display = "Bahnschrift"; displaySemi = Installed.Contains("Bahnschrift SemiBold") ? "Bahnschrift SemiBold" : "Bahnschrift"; displayStyle = displaySemi == display ? FontStyle.Bold : FontStyle.Regular; }
                else if (DisplayFamily == "Segoe UI Variable" && HasVariable()) { display = "Segoe UI Variable Display"; displaySemi = FirstInstalled("Segoe UI Variable Display Semibold", "Segoe UI Variable Display Semib") ?? display; displayStyle = displaySemi == display ? FontStyle.Bold : FontStyle.Regular; }
            }
            else if (family == "Segoe UI Variable" || family == "Segoe UI") displayStyle = FontStyle.Regular;
            else displayStyle = FontStyle.Bold;
            string body = BoldText ? semi : text;
            FontStyle bodyStyle = BoldText ? semiStyle : FontStyle.Regular;
            float k = TextScale;
            // one type scale for the whole app: 7.75 labels, 8.25 small, 9 body, 9.5 emphasis, 12 headings, 16 numbers, 22 hero
            Ui = MakeFont(body, 9f * k, bodyStyle, FontStyle.Bold);
            UiBold = MakeFont(semi, 9.5f * k, semiStyle, FontStyle.Bold);
            UiSmall = MakeFont(body, 8.25f * k, bodyStyle, FontStyle.Bold);
            UiSmallBold = MakeFont(semi, 8.25f * k, semiStyle, FontStyle.Bold);
            Tiny = MakeFont(body, 7.5f * k, bodyStyle, FontStyle.Bold);
            TinyBold = MakeFont(semi, 7.5f * k, semiStyle, FontStyle.Bold);
            Label = MakeFont(displaySemi, 7.75f * k, displayStyle, FontStyle.Bold);
            Title = MakeFont(displaySemi, 16f * k, displayStyle, FontStyle.Bold);
            Hero = MakeFont(displaySemi, 22f * k, displayStyle, FontStyle.Bold);
            Subtitle = MakeFont(body, 8.25f * k, bodyStyle, FontStyle.Bold);
            Mono = MakeFont("Consolas", 8.75f * k, BoldText ? FontStyle.Bold : FontStyle.Regular);
            MonoSmall = MakeFont("Consolas", 7.75f * k, BoldText ? FontStyle.Bold : FontStyle.Regular);
            Big = MakeFont(displaySemi, 12f * k, displayStyle, FontStyle.Bold);
            Stat = MakeFont(displaySemi, 16f * k, displayStyle, FontStyle.Bold);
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
                // the fonts bundled in AllScope come first
                var bundled = BundledFonts.Find(family);
                if (bundled != null)
                {
                    if (bundled.IsStyleAvailable(style)) return new Font(bundled, size, style, GraphicsUnit.Point);
                    return new Font(bundled, size, FontStyle.Regular, GraphicsUnit.Point);
                }
                string bundledBase = family.Replace(" SemiBold", "");
                if (bundledBase != family && BundledFonts.Has(bundledBase)) return MakeFont(bundledBase, size, style | fallbackStyle);
                if (Installed.Contains(family)) return new Font(family, size, style, GraphicsUnit.Point);
                string baseFamily = family.Replace(" Semibold", "").Replace(" Light", "");
                if (baseFamily.StartsWith("Segoe UI Variable") && !Installed.Contains(baseFamily)) baseFamily = "Segoe UI";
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
            if (r.Width < 1 || r.Height < 1) { p.AddRectangle(new RectangleF(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height))); return p; }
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

        /// <summary>A card: soft border, a faint lift at the top on dark themes, a shadow on light ones.</summary>
        public static void Card(Graphics g, RectangleF r, bool hover, float radius = -1)
        {
            if (radius < 0) radius = F(12);
            if (IsLight)
            {
                FillRound(g, A(Color.Black, 10), new RectangleF(r.X, r.Y + F(2), r.Width, r.Height), radius);
                FillRound(g, A(Color.Black, 6), new RectangleF(r.X - F(1), r.Y + F(1), r.Width + F(2), r.Height + F(2)), radius + F(1));
            }
            using (var p = RoundRect(r, radius))
            {
                Color body = Scenes.Fill(hover ? Mix(Panel, Accent, 0.03f) : Panel);
                g.FillPath(Brush(body), p);
                if (CardTop != Panel && r.Height > 4 && !Scenes.On)
                {
                    // a faint lift at the top, fading into the card (clipped: gradient brushes repeat past their size)
                    float topH = Math.Min(r.Height, F(110));
                    var band = new RectangleF(r.X, r.Y - 1, r.Width, topH + 1);
                    using (var br = new LinearGradientBrush(new RectangleF(band.X, band.Y - 1, band.Width, band.Height + 2), hover ? Mix(CardTop, Accent, 0.04f) : CardTop, body, LinearGradientMode.Vertical))
                    {
                        var st = g.Save();
                        g.SetClip(band, CombineMode.Intersect);
                        g.FillPath(br, p);
                        g.Restore(st);
                    }
                }
                g.DrawPath(Pen(hover ? A(Accent, 120) : CardBorder, 1f), p);
            }
        }

        /// <summary>
        /// Text that never ends in "…" if it can help it: when it's too wide, whole " · " parts are dropped from the end
        /// first. Only a single part that still doesn't fit gets cut.
        /// </summary>
        public static string FitParts(Graphics g, string text, Font f, float width)
        {
            if (string.IsNullOrEmpty(text) || W(g, text, f) <= width) return text ?? "";
            var parts = System.Text.RegularExpressions.Regex.Split(text, @"\s+·\s+");
            for (int n = parts.Length - 1; n >= 1; n--)
            {
                string t = string.Join("  ·  ", parts.Take(n));
                if (W(g, t, f) <= width) return t;
            }
            return parts[0];
        }

        /// <summary>Draws text that wraps onto as many lines as fit in <paramref name="r"/> (dropping " · " parts before cutting). Returns the height used.</summary>
        public static float DrawWrapped(Graphics g, string text, Font f, Color c, RectangleF r)
        {
            if (string.IsNullOrEmpty(text) || r.Width <= 1) return 0;
            float lh = f.GetHeight(g);
            int lines = Math.Max(1, (int)((r.Height + 1) / lh));
            string t = text;
            using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord })
            {
                SizeF need = g.MeasureString(t, f, (int)r.Width, sf);
                if (need.Height > lines * lh + 1)
                {
                    var parts = System.Text.RegularExpressions.Regex.Split(text, @"\s+·\s+");
                    for (int n = parts.Length - 1; n >= 1; n--)
                    {
                        string tt = string.Join("  ·  ", parts.Take(n));
                        if (g.MeasureString(tt, f, (int)r.Width, sf).Height <= lines * lh + 1) { t = tt; break; }
                        t = tt;
                    }
                    need = g.MeasureString(t, f, (int)r.Width, sf);
                }
                float h = Math.Min(lines * lh, need.Height);
                g.DrawString(t, f, Brush(c), new RectangleF(r.X, r.Y, r.Width, Math.Max(lh, (float)Math.Ceiling(h / lh) * lh + 1)), sf);
                return Math.Max(lh, h);
            }
        }

        public static string Cap(string x) { return string.IsNullOrEmpty(x) ? x : char.ToUpperInvariant(x[0]) + x.Substring(1); }

        /// <summary>A crisp "›" chevron.</summary>
        public static void Chevron(Graphics g, Color c, float cx, float cy, float size)
        {
            var pen = Pen(c, Math.Max(1.2f, F(1.5f)));
            g.DrawLines(pen, new[] { new PointF(cx - size * 0.3f, cy - size * 0.55f), new PointF(cx + size * 0.3f, cy), new PointF(cx - size * 0.3f, cy + size * 0.55f) });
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

        /// <summary>Crisper ClearType text on Windows (everything is drawn on solid backgrounds); grey anti-aliasing elsewhere.</summary>
        public static readonly TextRenderingHint TextHint = Environment.OSVersion.Platform == PlatformID.Win32NT ? TextRenderingHint.ClearTypeGridFit : TextRenderingHint.AntiAliasGridFit;

        public static void Quality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextHint;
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
