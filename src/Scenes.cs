using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// Background scenes: painted in code (no image files), shown behind the top bar, the tabs, the window's margins and
    /// Home, with Home's cards see-through by the chosen amount. Text is always drawn solid on top.
    /// </summary>
    internal static class Scenes
    {
        public static readonly string[] Names = { "None", "Aurora", "Nebula", "Synthwave", "Circuit", "Deep sea", "Dunes" };

        /// <summary>The chosen scene ("None" for a plain background).</summary>
        public static string Current = "None";
        /// <summary>How solid Home's cards are with a scene on, 40-100 (%).</summary>
        public static int Opacity = 82;

        public static bool On { get { return Current != null && Current != "None"; } }

        static Bitmap _cache;
        static Size _cacheSize;
        static string _cacheKey;

        /// <summary>A card's fill: see-through by <see cref="Opacity"/> when a scene is on.</summary>
        public static Color Fill(Color c) { return On ? Color.FromArgb(Math.Max(0, Math.Min(255, Opacity * 255 / 100)), c) : c; }

        /// <summary>Forget the rendered scene (after a theme or scene change).</summary>
        public static void Reset() { if (_cache != null) { _cache.Dispose(); _cache = null; } _cacheKey = null; }

        /// <summary>The scene at the window's size, dimmed toward the theme so text stays readable. Cached.</summary>
        public static Bitmap Get(Size size)
        {
            if (!On || size.Width < 8 || size.Height < 8) return null;
            string key = Current + "|" + Theme.Bg.ToArgb() + "|" + Theme.IsLight;
            if (_cache != null && _cacheSize == size && _cacheKey == key) return _cache;
            Reset();
            // paint at up to 1600 px wide and scale up: the scenes are soft, and this keeps resizing quick
            float k = Math.Min(1f, 1600f / size.Width);
            int rw = Math.Max(8, (int)(size.Width * k)), rh = Math.Max(8, (int)(size.Height * k));
            using (var small = Render(Current, rw, rh))
            {
                var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new Rectangle(0, 0, size.Width, size.Height));
                    // a veil of the theme's background, so any theme reads well on it
                    using (var veil = new SolidBrush(Color.FromArgb(Theme.IsLight ? 150 : 70, Theme.Bg))) g.FillRectangle(veil, 0, 0, size.Width, size.Height);
                }
                _cache = bmp; _cacheSize = size; _cacheKey = key;
            }
            return _cache;
        }

        /// <summary>
        /// Paints what's behind a control: the scene (the part under it) or, with no scene, the control's background colour.
        /// <paramref name="veil"/> adds a light wash for the top bar and tabs.
        /// </summary>
        public static void Backdrop(Graphics g, Control c, bool veil = false)
        {
            var form = On ? c.FindForm() : null;
            var bmp = form != null ? Get(form.ClientSize) : null;
            if (bmp == null) { g.Clear(c.BackColor); return; }
            Point at;
            try { at = form.PointToClient(c.PointToScreen(Point.Empty)); } catch { g.Clear(c.BackColor); return; }
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = Environment.OSVersion.Platform == PlatformID.Win32NT ? CompositingMode.SourceCopy : CompositingMode.SourceOver;
            g.DrawImage(bmp, new Rectangle(0, 0, c.Width, c.Height), new Rectangle(at.X, at.Y, c.Width, c.Height), GraphicsUnit.Pixel);
            g.Restore(state);
            if (veil) using (var b = new SolidBrush(Color.FromArgb(Theme.IsLight ? 70 : 60, Theme.Bg))) g.FillRectangle(b, 0, 0, c.Width, c.Height);
        }

        // ------------------------------------------------------------------ the scenes

        /// <summary>Paints a scene at this size (also used for the small previews in Appearance).</summary>
        public static Bitmap Render(string name, int w, int h)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var rnd = new Random(name.GetHashCode() & 0xffff);
                switch (name)
                {
                    case "Aurora": Aurora(g, w, h, rnd); break;
                    case "Nebula": Nebula(g, w, h, rnd); break;
                    case "Synthwave": Synthwave(g, w, h, rnd); break;
                    case "Circuit": Circuit(g, w, h, rnd); break;
                    case "Deep sea": DeepSea(g, w, h, rnd); break;
                    case "Dunes": Dunes(g, w, h, rnd); break;
                    default: g.Clear(Theme.Bg); break;
                }
            }
            return bmp;
        }

        static void Vertical(Graphics g, RectangleF r, params Color[] stops)
        {
            using (var br = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), stops[0], stops[stops.Length - 1], LinearGradientMode.Vertical))
            {
                if (stops.Length > 2)
                {
                    var blend = new ColorBlend(stops.Length) { Colors = stops, Positions = new float[stops.Length] };
                    for (int i = 0; i < stops.Length; i++) blend.Positions[i] = i / (float)(stops.Length - 1);
                    br.InterpolationColors = blend;
                }
                g.FillRectangle(br, r);
            }
        }

        static void Stars(Graphics g, int w, int h, Random rnd, int n, float maxY, int alpha)
        {
            float s = Math.Max(1f, w / 1400f);
            for (int i = 0; i < n; i++)
            {
                float x = (float)rnd.NextDouble() * w, y = (float)Math.Pow(rnd.NextDouble(), 1.4) * maxY;
                float r = (float)(0.4 + rnd.NextDouble() * (rnd.NextDouble() < 0.06 ? 1.6 : 0.8)) * s;
                using (var b = new SolidBrush(Color.FromArgb((int)(alpha * (0.3 + rnd.NextDouble() * 0.7)), 235, 240, 255))) g.FillEllipse(b, x - r, y - r, r * 2, r * 2);
            }
        }

        static void Glow(Graphics g, float cx, float cy, float rx, float ry, Color c)
        {
            if (rx < 1 || ry < 1) return;
            using (var p = new GraphicsPath())
            {
                p.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
                using (var br = new PathGradientBrush(p) { CenterColor = c, SurroundColors = new[] { Color.FromArgb(0, c) } }) g.FillPath(br, p);
            }
        }

        static void Aurora(Graphics g, int w, int h, Random rnd)
        {
            Vertical(g, new RectangleF(0, 0, w, h), Color.FromArgb(3, 6, 14), Color.FromArgb(6, 18, 30), Color.FromArgb(10, 28, 40));
            Stars(g, w, h, rnd, w / 5, h * 0.75f, 200);
            var colors = new[] { Color.FromArgb(52, 211, 153), Color.FromArgb(45, 212, 191), Color.FromArgb(167, 139, 250) };
            for (int band = 0; band < 3; band++)
            {
                double phase = rnd.NextDouble() * 6, freq = 1.2 + rnd.NextDouble() * 1.4;
                float baseY = h * (0.22f + band * 0.11f), amp = h * (0.06f + (float)rnd.NextDouble() * 0.05f), thick = h * (0.16f + band * 0.03f);
                for (int layer = 0; layer < 6; layer++)
                {
                    var top = new List<PointF>();
                    for (int i = 0; i <= 48; i++)
                    {
                        float x = w * i / 48f;
                        float y = baseY + (float)(Math.Sin(i / 48.0 * Math.PI * freq + phase) * amp + Math.Sin(i / 48.0 * Math.PI * 5.3 + phase * 2) * amp * 0.25) + layer * thick * 0.06f;
                        top.Add(new PointF(x, y));
                    }
                    using (var p = new GraphicsPath())
                    {
                        p.AddLines(top.ToArray());
                        var bottom = top.Select(pt => new PointF(pt.X, pt.Y + thick * (0.5f + layer * 0.1f))).Reverse().ToArray();
                        p.AddLines(bottom);
                        p.CloseFigure();
                        var c = colors[band];
                        using (var br = new LinearGradientBrush(new RectangleF(0, baseY - amp * 2, w, thick * 2 + amp * 4), Color.FromArgb(0, c), Color.FromArgb(0, c), LinearGradientMode.Vertical))
                        {
                            br.InterpolationColors = new ColorBlend(4) { Colors = new[] { Color.FromArgb(0, c), Color.FromArgb(34, c), Color.FromArgb(10, c), Color.FromArgb(0, c) }, Positions = new[] { 0f, 0.35f, 0.7f, 1f } };
                            g.FillPath(br, p);
                        }
                    }
                }
            }
            // mountains
            Ridge(g, w, h, rnd, h * 0.80f, h * 0.10f, Color.FromArgb(8, 14, 24));
            Ridge(g, w, h, rnd, h * 0.88f, h * 0.07f, Color.FromArgb(4, 8, 14));
        }

        static void Ridge(Graphics g, int w, int h, Random rnd, float baseY, float amp, Color c)
        {
            var pts = new List<PointF> { new PointF(0, h) };
            float y = baseY;
            for (int i = 0; i <= 40; i++)
            {
                y = Math.Max(baseY - amp, Math.Min(baseY + amp * 0.4f, y + (float)(rnd.NextDouble() - 0.5) * amp * 0.9f));
                pts.Add(new PointF(w * i / 40f, y));
            }
            pts.Add(new PointF(w, h));
            using (var b = new SolidBrush(c)) g.FillPolygon(b, pts.ToArray());
        }

        static void Nebula(Graphics g, int w, int h, Random rnd)
        {
            Vertical(g, new RectangleF(0, 0, w, h), Color.FromArgb(6, 4, 16), Color.FromArgb(10, 6, 24));
            var cols = new[] { Color.FromArgb(236, 72, 153), Color.FromArgb(139, 92, 246), Color.FromArgb(59, 130, 246), Color.FromArgb(34, 211, 238) };
            for (int i = 0; i < 22; i++)
            {
                float cx = w * (0.15f + (float)rnd.NextDouble() * 0.7f), cy = h * (0.2f + (float)rnd.NextDouble() * 0.6f);
                float rx = w * (0.12f + (float)rnd.NextDouble() * 0.22f), ry = rx * (0.4f + (float)rnd.NextDouble() * 0.5f);
                Glow(g, cx, cy, rx, ry, Color.FromArgb(26 + rnd.Next(30), cols[rnd.Next(cols.Length)]));
            }
            Stars(g, w, h, rnd, w / 3, h, 230);
            for (int i = 0; i < 7; i++)
            {
                float x = (float)rnd.NextDouble() * w, y = (float)rnd.NextDouble() * h, s = Math.Max(2, w / 400f);
                Glow(g, x, y, s * 6, s * 6, Color.FromArgb(120, 220, 230, 255));
                using (var p = new Pen(Color.FromArgb(90, 230, 240, 255), 1f)) { g.DrawLine(p, x - s * 5, y, x + s * 5, y); g.DrawLine(p, x, y - s * 5, x, y + s * 5); }
            }
        }

        static void Synthwave(Graphics g, int w, int h, Random rnd)
        {
            float horizon = h * 0.62f;
            Vertical(g, new RectangleF(0, 0, w, horizon), Color.FromArgb(14, 4, 34), Color.FromArgb(46, 10, 72), Color.FromArgb(120, 28, 110));
            Stars(g, w, (int)horizon, rnd, w / 8, horizon * 0.7f, 160);
            // the sun, with its stripes
            float sr = Math.Min(w, h) * 0.2f, sx = w * 0.5f, sy = horizon - sr * 0.35f;
            Glow(g, sx, sy, sr * 2.4f, sr * 2.0f, Color.FromArgb(70, 255, 90, 170));
            var sun = new RectangleF(sx - sr, sy - sr, sr * 2, sr * 2);
            using (var br = new LinearGradientBrush(new RectangleF(sun.X, sun.Y - 1, sun.Width, sun.Height + 2), Color.FromArgb(255, 220, 90), Color.FromArgb(255, 60, 140), LinearGradientMode.Vertical)) g.FillEllipse(br, sun);
            using (var cut = new SolidBrush(Color.FromArgb(120, 28, 110)))
                for (int i = 0; i < 6; i++)
                {
                    float y = sy + sr * (0.1f + i * 0.17f), th = sr * (0.03f + i * 0.018f);
                    g.FillRectangle(cut, sun.X - 2, y, sun.Width + 4, th);
                }
            // far mountains
            Ridge(g, w, h, rnd, horizon - h * 0.02f, h * 0.05f, Color.FromArgb(40, 10, 60));
            // the floor and its grid
            Vertical(g, new RectangleF(0, horizon, w, h - horizon), Color.FromArgb(30, 4, 46), Color.FromArgb(10, 0, 20));
            using (var pen = new Pen(Color.FromArgb(150, 236, 72, 200), Math.Max(1f, w / 1200f)))
            {
                float vx = w * 0.5f;
                for (int i = -22; i <= 22; i++) g.DrawLine(pen, vx + i * w * 0.012f, horizon, vx + i * w * 0.12f, h);
                for (int i = 1; i < 16; i++) { float t = (float)Math.Pow(i / 16.0, 2.1); float y = horizon + (h - horizon) * t; g.DrawLine(pen, 0, y, w, y); }
            }
            using (var p = new Pen(Color.FromArgb(200, 255, 120, 220), Math.Max(1.5f, w / 800f))) g.DrawLine(p, 0, horizon, w, horizon);
        }

        static void Circuit(Graphics g, int w, int h, Random rnd)
        {
            Vertical(g, new RectangleF(0, 0, w, h), Color.FromArgb(3, 10, 14), Color.FromArgb(5, 16, 22));
            float cell = Math.Max(14, w / 64f);
            int cols = (int)(w / cell) + 1, rows = (int)(h / cell) + 1;
            var used = new HashSet<long>();
            var teal = Color.FromArgb(45, 212, 191);
            float lw = Math.Max(1f, cell / 12f);
            for (int t = 0; t < cols * rows / 9; t++)
            {
                int x = rnd.Next(cols), y = rnd.Next(rows);
                if (used.Contains(x * 10000L + y)) continue;
                var pts = new List<PointF> { new PointF(x * cell, y * cell) };
                int dx = rnd.Next(2) == 0 ? 1 : -1, dy = 0;
                if (rnd.Next(2) == 0) { dy = dx; dx = 0; }
                int len = 3 + rnd.Next(12);
                for (int s = 0; s < len; s++)
                {
                    if (rnd.NextDouble() < 0.25) { if (dx != 0) { dy = rnd.Next(2) == 0 ? 1 : -1; } else { dx = rnd.Next(2) == 0 ? 1 : -1; } if (rnd.NextDouble() < 0.5) { if (dx != 0 && dy != 0) { } else if (dx != 0) dy = 0; else dx = 0; } }
                    x += dx; y += dy;
                    if (x < 0 || y < 0 || x > cols || y > rows || used.Contains(x * 10000L + y)) break;
                    used.Add(x * 10000L + y);
                    pts.Add(new PointF(x * cell, y * cell));
                }
                if (pts.Count < 3) continue;
                int a = 40 + rnd.Next(70);
                using (var pen = new Pen(Color.FromArgb(a, teal), lw) { LineJoin = LineJoin.Round }) g.DrawLines(pen, pts.ToArray());
                var end = pts[pts.Count - 1];
                float pr = cell * 0.16f;
                using (var b = new SolidBrush(Color.FromArgb(Math.Min(255, a + 60), teal))) g.FillEllipse(b, end.X - pr, end.Y - pr, pr * 2, pr * 2);
                if (rnd.NextDouble() < 0.15) Glow(g, end.X, end.Y, cell * 1.2f, cell * 1.2f, Color.FromArgb(70, teal));
            }
            Glow(g, w * 0.7f, h * 0.3f, w * 0.5f, h * 0.5f, Color.FromArgb(28, 59, 130, 246));
        }

        static void DeepSea(Graphics g, int w, int h, Random rnd)
        {
            Vertical(g, new RectangleF(0, 0, w, h), Color.FromArgb(6, 44, 70), Color.FromArgb(3, 22, 40), Color.FromArgb(1, 8, 16));
            // light rays from the surface
            for (int i = 0; i < 9; i++)
            {
                float x = w * (float)rnd.NextDouble(), top = w * (0.02f + (float)rnd.NextDouble() * 0.04f), spread = w * (0.08f + (float)rnd.NextDouble() * 0.12f), slant = w * 0.15f;
                using (var p = new GraphicsPath())
                {
                    p.AddPolygon(new[] { new PointF(x - top, 0), new PointF(x + top, 0), new PointF(x + slant + spread, h * 0.9f), new PointF(x + slant - spread, h * 0.9f) });
                    using (var br = new LinearGradientBrush(new RectangleF(0, -1, w, h * 0.9f + 2), Color.FromArgb(26, 180, 230, 255), Color.FromArgb(0, 180, 230, 255), LinearGradientMode.Vertical)) g.FillPath(br, p);
                }
            }
            // drifting specks
            for (int i = 0; i < w / 6; i++)
            {
                float x = (float)rnd.NextDouble() * w, y = (float)rnd.NextDouble() * h, r = (float)(0.6 + rnd.NextDouble() * 1.6) * Math.Max(1, w / 1400f);
                using (var b = new SolidBrush(Color.FromArgb(30 + rnd.Next(70), 190, 235, 255))) g.FillEllipse(b, x, y, r, r);
            }
            Ridge(g, w, h, rnd, h * 0.93f, h * 0.05f, Color.FromArgb(2, 10, 18));
        }

        static void Dunes(Graphics g, int w, int h, Random rnd)
        {
            Vertical(g, new RectangleF(0, 0, w, h), Color.FromArgb(34, 16, 70), Color.FromArgb(150, 60, 110), Color.FromArgb(240, 150, 100));
            Glow(g, w * 0.68f, h * 0.52f, w * 0.3f, h * 0.3f, Color.FromArgb(90, 255, 210, 150));
            using (var b = new SolidBrush(Color.FromArgb(235, 255, 225, 170))) g.FillEllipse(b, w * 0.68f - h * 0.07f, h * 0.45f, h * 0.14f, h * 0.14f);
            var layers = new[] { Color.FromArgb(150, 70, 90), Color.FromArgb(108, 44, 78), Color.FromArgb(70, 28, 62), Color.FromArgb(40, 16, 42), Color.FromArgb(22, 10, 26) };
            for (int i = 0; i < layers.Length; i++)
            {
                float baseY = h * (0.56f + i * 0.09f), amp = h * (0.05f + i * 0.012f);
                double ph = rnd.NextDouble() * 6;
                using (var p = new GraphicsPath())
                {
                    var pts = new List<PointF>();
                    for (int k = 0; k <= 60; k++)
                    {
                        float x = w * k / 60f;
                        pts.Add(new PointF(x, baseY + (float)(Math.Sin(k / 60.0 * Math.PI * (1.4 + i * 0.3) + ph) * amp + Math.Sin(k / 60.0 * Math.PI * 3.7 + ph * 1.7) * amp * 0.35)));
                    }
                    p.AddCurve(pts.ToArray(), 0.4f);
                    p.AddLine(w, h, 0, h);
                    p.CloseFigure();
                    using (var b = new SolidBrush(layers[i])) g.FillPath(b, p);
                }
            }
        }
    }
}
