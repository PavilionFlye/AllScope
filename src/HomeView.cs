using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Everything the Home tab shows, gathered by the main window from all three monitors.</summary>
    internal sealed class HomeData
    {
        public sealed class Tile
        {
            public string Title, Big, Sub, Foot;
            public Color BigColor = Theme.Text, FootColor = Theme.TextDim, Accent = Theme.Accent;
            public string State;              // "LIVE", "OFF", "EXAMPLE"...
            public Color StateColor = Theme.Good;
            public float[] Spark;             // recent values, oldest first (NaN = no data, < 0 = lost)
            public bool SparkPercent;         // 0..100 scale instead of auto
            public string SparkCaption;
            public int Tab;
            /// <summary>Shown instead of a sparkline (the Blocks tile lists the latest blocks).</summary>
            public List<KeyValuePair<string, Color>> Lines;
        }

        public sealed class AppNow
        {
            public string Key, Name, Grade;
            public double UpRate, DownRate;
            public long Sent, Recv;
            public int Servers;
            public int Trackers;
            public string Ram;                // from the Memory tab, when it's the same program
            public bool RamWarn;
        }

        public Tile Network = new Tile(), Connection = new Tile(), Memory = new Tile(), Blocks = new Tile();
        /// <summary>The PC check-ups, in a smaller second row.</summary>
        public Tile Heat = new Tile(), Disk = new Tile(), Drivers = new Tile(), Audio = new Tile();
        public List<Suggestion> Top = new List<Suggestion>();
        public int TopTotal;
        public List<AppNow> Apps = new List<AppNow>();
    }

    /// <summary>The Home tab: the essentials from every monitor on one page. Everything is clickable.</summary>
    internal sealed class HomeView : Control
    {
        HomeData _d = new HomeData();
        readonly List<KeyValuePair<RectangleF, Action>> _hits = new List<KeyValuePair<RectangleF, Action>>();
        RectangleF _hoverRect = RectangleF.Empty;

        public event Action<int> OpenTab;
        /// <summary>Sections switched off with Customize (ids as in <see cref="Sections"/>).</summary>
        public HashSet<string> Hidden = new HashSet<string>();
        public event Action CustomizeClicked;
        public static readonly string[][] Sections =
        {
            new[] { "network", "Live Network Map" }, new[] { "connection", "Connection" }, new[] { "memory", "Memory" },
            new[] { "heat", "Heat & fans" }, new[] { "disk", "Disk space" }, new[] { "drivers", "Drivers" }, new[] { "audio", "Audio" },
            new[] { "blocks", "Blocks & changes" }, new[] { "suggestions", "Worth a look (suggestions)" }, new[] { "apps", "Apps right now" },
        };
        bool On(string id) { return !Hidden.Contains(id); }
        public event Action<string> OpenSuggestion;   // suggestion key
        public event Action<string> OpenApp;          // network app key

        public HomeView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }

        public void SetData(HomeData d) { _d = d ?? new HomeData(); Invalidate(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var hit = _hits.Where(h => h.Key.Contains(e.Location)).Select(h => h.Key).DefaultIfEmpty(RectangleF.Empty).Last();
            if (hit != _hoverRect) { _hoverRect = hit; Invalidate(); }
            Cursor = hit.IsEmpty ? Cursors.Default : Cursors.Hand;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hoverRect = RectangleF.Empty; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            // the innermost (last added) target wins, so a row inside a card beats the card
            for (int i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].Key.Contains(e.Location)) { _hits[i].Value(); break; }
            base.OnMouseClick(e);
        }

        void Hit(RectangleF r, Action a) { _hits.Add(new KeyValuePair<RectangleF, Action>(r, a)); }
        bool Hover(RectangleF r) { return !_hoverRect.IsEmpty && _hoverRect == r; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            _hits.Clear();
            float gap = Theme.F(10);
            float w = Width, h = Height;
            // a slim title row with Customize
            float headH = Theme.F(26);
            g.DrawString("AllScope  |  Home", Theme.UiSmallBold, Theme.Brush(Theme.TextDim), new RectangleF(Theme.F(4), 0, w / 2, headH), Theme.LeftMid);
            string cz = "⚙  Customize";
            float cw = Theme.W(g, cz, Theme.UiSmallBold) + Theme.F(16);
            var cr = new RectangleF(w - cw - Theme.F(2), Theme.F(1), cw, headH - Theme.F(4));
            bool ch = Hover(cr);
            Theme.FillRound(g, ch ? Theme.PanelAlt : Theme.Panel, cr, Theme.F(6));
            g.DrawString(cz, Theme.UiSmallBold, Theme.Brush(ch ? Theme.Accent : Theme.TextDim), cr, Theme.CenterMid);
            Hit(cr, () => CustomizeClicked?.Invoke());
            float y = headH + Theme.F(6);

            // Bigger windows get taller tiles (bigger graphs), a fourth tile for blocks, and more rows/columns below.
            bool four = w >= Theme.F(1500);
            var big = new List<HomeData.Tile>();
            if (On("network")) big.Add(_d.Network);
            if (On("connection")) big.Add(_d.Connection);
            if (On("memory")) big.Add(_d.Memory);
            var small = new List<HomeData.Tile>();
            if (On("heat")) small.Add(_d.Heat);
            if (On("disk")) small.Add(_d.Disk);
            if (On("drivers")) small.Add(_d.Drivers);
            if (On("audio")) small.Add(_d.Audio);
            if (On("blocks")) { if (four && big.Count < 4 && big.Count > 0) big.Add(_d.Blocks); else small.Add(_d.Blocks); }
            bool panels = On("suggestions") || On("apps");
            float sh = Theme.F(104);
            float rest = h - y - (small.Count > 0 ? sh + gap : 0);
            float tileH = panels ? Math.Min(Theme.F(300), Math.Max(Theme.F(160), h * 0.3f)) : Math.Max(Theme.F(160), rest - 1);
            if (big.Count > 0)
            {
                float tw = (w - gap * (big.Count - 1)) / big.Count;
                for (int i = 0; i < big.Count; i++) DrawTile(g, big[i], new RectangleF(i * (tw + gap), y, tw - 1, tileH));
                y += tileH + gap;
            }
            if (small.Count > 0)
            {
                // more than 4 small tiles: two rows
                int fit = Math.Max(1, (int)((w + gap) / (Theme.F(230) + gap)));
                int rows = (small.Count + fit - 1) / fit;
                int perRow = (small.Count + rows - 1) / rows;
                for (int row = 0; row * perRow < small.Count; row++)
                {
                    var part = small.Skip(row * perRow).Take(perRow).ToList();
                    float sw = (w - gap * (part.Count - 1)) / part.Count;
                    for (int i = 0; i < part.Count; i++) DrawSmallTile(g, part[i], new RectangleF(i * (sw + gap), y, sw - 1, sh));
                    y += sh + gap;
                }
            }
            float bh = h - y - 1;
            if (bh < Theme.F(60) || !panels)
            {
                if (big.Count == 0 && small.Count == 0)
                    g.DrawString("Everything is switched off. Press Customize to choose what Home shows.", Theme.Ui, Theme.Brush(Theme.TextDim), new RectangleF(0, y, w, Theme.F(60)), Theme.CenterMid);
                return;
            }
            if (On("suggestions") && On("apps"))
            {
                float lw = (w - gap) * (w >= Theme.F(1700) ? 0.5f : 0.55f);
                DrawSuggestions(g, new RectangleF(0, y, lw, bh));
                DrawApps(g, new RectangleF(lw + gap, y, w - lw - gap - 1, bh));
            }
            else if (On("suggestions")) DrawSuggestions(g, new RectangleF(0, y, w - 1, bh));
            else DrawApps(g, new RectangleF(0, y, w - 1, bh));
        }

        void Panel(Graphics g, RectangleF r, bool hover)
        {
            Theme.FillRound(g, hover ? Theme.Mix(Theme.Panel, Theme.Accent, 0.04f) : Theme.Panel, r, Theme.F(10));
            Theme.DrawRound(g, hover ? Theme.A(Theme.Accent, 110) : Theme.Border, 1f, r, Theme.F(10));
        }

        void DrawTile(Graphics g, HomeData.Tile t, RectangleF r)
        {
            int tab = t.Tab;
            Hit(r, () => { var h = OpenTab; if (h != null) h(tab); });
            Panel(g, r, Hover(r));
            float x = r.X + Theme.F(16), right = r.Right - Theme.F(16);
            float y = r.Y + Theme.F(12);
            g.DrawString(t.Title ?? "", Theme.TinyBold, Theme.Brush(Theme.TextDim), new RectangleF(x, y, right - x, Theme.F(16)), Theme.Left);
            if (!string.IsNullOrEmpty(t.State))
            {
                float sw = Theme.W(g, t.State, Theme.TinyBold) + Theme.F(12);
                var sr = new RectangleF(right - sw - Theme.F(16), y - Theme.F(1), sw, Theme.F(16));
                Theme.FillRound(g, Theme.A(t.StateColor, 40), sr, Theme.F(4));
                g.DrawString(t.State, Theme.TinyBold, Theme.Brush(t.StateColor), sr, Theme.CenterMid);
            }
            g.DrawString("›", Theme.UiBold, Theme.Brush(Hover(r) ? Theme.Accent : Theme.TextFaint), new RectangleF(right - Theme.F(10), y - Theme.F(3), Theme.F(12), Theme.F(18)), Theme.Left);
            y += Theme.F(20);
            g.DrawString(t.Big ?? "–", Theme.Title, Theme.Brush(t.BigColor), new RectangleF(x - Theme.F(1), y, right - x, Theme.F(30)), Theme.Left);
            y += Theme.F(30);
            g.DrawString(t.Sub ?? "", Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, y, right - x, Theme.F(18)), Theme.Left);
            y += Theme.F(22);
            float footH = Theme.F(22);
            var spark = new RectangleF(x, y, right - x, r.Bottom - y - footH - Theme.F(14));
            if (t.Lines != null) DrawLines(g, t.Lines, spark);
            else if (spark.Height > Theme.F(16)) DrawSpark(g, t, spark);
            g.DrawString(t.Foot ?? "", Theme.UiSmall, Theme.Brush(t.FootColor), new RectangleF(x, r.Bottom - footH - Theme.F(8), right - x, footH), Theme.LeftMid);
        }

        void DrawSmallTile(Graphics g, HomeData.Tile t, RectangleF r)
        {
            int tab = t.Tab;
            Hit(r, () => { var h = OpenTab; if (h != null) h(tab); });
            Panel(g, r, Hover(r));
            float x = r.X + Theme.F(16), right = r.Right - Theme.F(16), y = r.Y + Theme.F(12);
            g.DrawString(t.Title ?? "", Theme.TinyBold, Theme.Brush(Theme.TextDim), new RectangleF(x, y, right - x, Theme.F(16)), Theme.Left);
            g.DrawString("›", Theme.UiBold, Theme.Brush(Hover(r) ? Theme.Accent : Theme.TextFaint), new RectangleF(right - Theme.F(10), y - Theme.F(3), Theme.F(12), Theme.F(18)), Theme.Left);
            y += Theme.F(20);
            g.DrawString(t.Big ?? "–", Theme.Title, Theme.Brush(t.BigColor), new RectangleF(x - Theme.F(1), y, right - x, Theme.F(30)), Theme.Left);
            // a small sparkline to the right of the big number when there's history
            if (t.Spark != null && t.Spark.Length > 2)
            {
                float bw = Theme.W(g, t.Big ?? "–", Theme.Title) + Theme.F(16);
                var sp = new RectangleF(x + bw, y + Theme.F(4), Math.Max(0, right - x - bw), Theme.F(24));
                if (sp.Width > Theme.F(40)) DrawSpark(g, t, sp);
            }
            y += Theme.F(32);
            g.DrawString(t.Sub ?? "", Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, y, right - x, Theme.F(18)), Theme.Left);
        }

        void DrawLines(Graphics g, List<KeyValuePair<string, Color>> lines, RectangleF r)
        {
            float lh = Theme.F(20), y = r.Y;
            foreach (var l in lines)
            {
                if (y + lh > r.Bottom + Theme.F(2)) break;
                g.FillEllipse(Theme.Brush(l.Value), r.X + Theme.F(1), y + lh / 2 - Theme.F(3), Theme.F(6), Theme.F(6));
                g.DrawString(l.Key, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(r.X + Theme.F(14), y, r.Width - Theme.F(14), lh), Theme.LeftMid);
                y += lh;
            }
        }

        void DrawSpark(Graphics g, HomeData.Tile t, RectangleF r)
        {
            g.FillRectangle(Theme.Brush(Theme.Deep), r);
            var v = t.Spark;
            if (!string.IsNullOrEmpty(t.SparkCaption))
                g.DrawString(t.SparkCaption, Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(r.X + Theme.F(4), r.Y + Theme.F(2), r.Width - Theme.F(8), Theme.F(14)), Theme.Right);
            if (v == null || v.Length < 2 || v.All(f => float.IsNaN(f)))
            {
                g.DrawString("no data yet", Theme.UiSmall, Theme.Brush(Theme.TextFaint), r, Theme.CenterMid);
                return;
            }
            float max = t.SparkPercent ? 100 : Math.Max(1e-3f, v.Where(f => !float.IsNaN(f) && f > 0).DefaultIfEmpty(1).Max() * 1.15f);
            float dx = r.Width / (v.Length - 1);
            var pts = new List<PointF>();
            Action flush = () =>
            {
                if (pts.Count >= 2)
                {
                    using (var path = new GraphicsPath())
                    {
                        path.AddLines(pts.ToArray());
                        path.AddLine(pts[pts.Count - 1], new PointF(pts[pts.Count - 1].X, r.Bottom));
                        path.AddLine(new PointF(pts[pts.Count - 1].X, r.Bottom), new PointF(pts[0].X, r.Bottom));
                        path.CloseFigure();
                        using (var br = new LinearGradientBrush(r, Theme.A(t.Accent, 70), Theme.A(t.Accent, 5), LinearGradientMode.Vertical)) g.FillPath(br, path);
                    }
                    g.DrawLines(Theme.Pen(t.Accent, Theme.F(1.5f)), pts.ToArray());
                }
                pts.Clear();
            };
            for (int i = 0; i < v.Length; i++)
            {
                float x = r.X + i * dx;
                if (float.IsNaN(v[i])) { flush(); continue; }
                if (v[i] < 0)
                {
                    flush();
                    g.FillRectangle(Theme.Brush(Theme.A(Theme.Bad, 200)), x - Math.Max(1, dx / 2), r.Y, Math.Max(2, dx), r.Height);
                    continue;
                }
                pts.Add(new PointF(x, r.Bottom - Math.Min(1, v[i] / max) * (r.Height - Theme.F(4))));
            }
            flush();
        }

        void DrawSuggestions(Graphics g, RectangleF r)
        {
            Panel(g, r, false);
            float x = r.X + Theme.F(16), right = r.Right - Theme.F(16);
            float y = r.Y + Theme.F(12);
            g.DrawString("WORTH A LOOK", Theme.TinyBold, Theme.Brush(Theme.TextDim), x, y);
            var all = new RectangleF(right - Theme.F(120), y - Theme.F(3), Theme.F(120), Theme.F(18));
            string allText = _d.TopTotal > _d.Top.Count ? "All " + _d.TopTotal + " suggestions ›" : "Suggestions ›";
            g.DrawString(allText, Theme.UiSmallBold, Theme.Brush(Hover(all) ? Theme.Accent : Theme.TextFaint), all, Theme.Right);
            Hit(all, () => { var h = OpenTab; if (h != null) h(TabStrip.Suggestions); });
            y += Theme.F(26);
            if (_d.Top.Count == 0)
            {
                g.DrawString("Nothing needs your attention right now.", Theme.Ui, Theme.Brush(Theme.Good), new RectangleF(x, y, right - x, Theme.F(20)), Theme.Left);
                return;
            }
            // with room to spare (big window), each row also gets its reason line and the number on the right
            float avail = r.Bottom - Theme.F(6) - y;
            bool roomy = avail >= Math.Min(_d.Top.Count, 8) * Theme.F(64);
            float rowH = roomy ? Theme.F(64) : Theme.F(46);
            foreach (var s in _d.Top)
            {
                if (y + rowH > r.Bottom - Theme.F(6)) break;
                var rr = new RectangleF(r.X + Theme.F(6), y, r.Width - Theme.F(12), rowH);
                string key = s.Key;
                Hit(rr, () => { var h = OpenSuggestion; if (h != null) h(key); });
                if (Hover(rr)) Theme.FillRound(g, Theme.PanelHover, rr, Theme.F(6));
                var col = Suggestion.ColorOf(s.Sev);
                g.FillRectangle(Theme.Brush(col), rr.X + Theme.F(4), rr.Y + Theme.F(8), Theme.F(3), rowH - Theme.F(16));
                float tx = x + Theme.F(4);
                string tag = Suggestion.TagOf(s.Sev);
                float tw = Theme.W(g, tag, Theme.TinyBold) + Theme.F(10);
                var tr = new RectangleF(tx, y + Theme.F(6), tw, Theme.F(15));
                Theme.FillRound(g, Theme.A(col, 45), tr, Theme.F(3));
                g.DrawString(tag, Theme.TinyBold, Theme.Brush(col), tr, Theme.CenterMid);
                float ax = tr.Right + Theme.F(6);
                string area = s.Area ?? "NETWORK";
                float aw = Theme.W(g, area, Theme.TinyBold) + Theme.F(10);
                var ar = new RectangleF(ax, tr.Y, aw, tr.Height);
                Theme.DrawRound(g, Theme.A(Theme.TextDim, 110), 1f, ar, Theme.F(3));
                g.DrawString(area, Theme.TinyBold, Theme.Brush(Theme.TextDim), ar, Theme.CenterMid);
                string who = s.App != null ? s.App.App.Name : s.Subject ?? "";
                g.DrawString(who, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(ar.Right + Theme.F(8), tr.Y - Theme.F(1), right - ar.Right - Theme.F(8), Theme.F(16)), Theme.Left);
                float statW = 0;
                if (roomy && !string.IsNullOrEmpty(s.Stat))
                {
                    statW = Math.Min(Theme.F(140), Theme.W(g, s.Stat, Theme.MonoSmall) + Theme.F(8));
                    g.DrawString(s.Stat, Theme.MonoSmall, Theme.Brush(Theme.TextDim), new RectangleF(right - statW, tr.Y, statW, Theme.F(16)), Theme.Right);
                }
                g.DrawString(s.Title, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(tx, y + Theme.F(24), right - tx, Theme.F(18)), Theme.Left);
                if (roomy && !string.IsNullOrEmpty(s.Reason))
                    g.DrawString(s.Reason, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(tx, y + Theme.F(42), right - tx, Theme.F(17)), Theme.Left);
                y += rowH;
            }
        }

        void DrawApps(Graphics g, RectangleF r)
        {
            Panel(g, r, false);
            float x = r.X + Theme.F(16), right = r.Right - Theme.F(16);
            float y = r.Y + Theme.F(12);
            g.DrawString("APPS RIGHT NOW", Theme.TinyBold, Theme.Brush(Theme.TextDim), x, y);
            var link = new RectangleF(right - Theme.F(140), y - Theme.F(3), Theme.F(140), Theme.F(18));
            g.DrawString("Live Network Map ›", Theme.UiSmallBold, Theme.Brush(Hover(link) ? Theme.Accent : Theme.TextFaint), link, Theme.Right);
            Hit(link, () => { var h = OpenTab; if (h != null) h(TabStrip.LiveMap); });
            y += Theme.F(24);
            float cRate = right - Theme.F(200), cSent = right - Theme.F(120), cRam = right - Theme.F(60);
            // wide: download and received too, and how many servers it talks to
            bool wide = r.Width >= Theme.F(820);
            float cDown = 0, cRecv = 0, cSrv = 0;
            if (wide)
            {
                cRam = right - Theme.F(60); cRecv = right - Theme.F(130); cSent = right - Theme.F(200); cDown = right - Theme.F(290); cRate = right - Theme.F(380); cSrv = right - Theme.F(450);
                g.DrawString("DOWNLOAD", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(cDown, y, Theme.F(80), Theme.F(14)), Theme.Right);
                g.DrawString("RECEIVED", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(cRecv, y, Theme.F(64), Theme.F(14)), Theme.Right);
                g.DrawString("SERVERS", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(cSrv, y, Theme.F(60), Theme.F(14)), Theme.Right);
            }
            g.DrawString("UPLOAD NOW", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(cRate, y, Theme.F(80), Theme.F(14)), Theme.Right);
            g.DrawString("SENT", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(cSent, y, Theme.F(60), Theme.F(14)), Theme.Right);
            g.DrawString("RAM", Theme.Tiny, Theme.Brush(Theme.TextFaint), new RectangleF(cRam, y, Theme.F(60), Theme.F(14)), Theme.Right);
            y += Theme.F(18);
            if (_d.Apps.Count == 0)
            {
                g.DrawString("No apps on the network yet.", Theme.Ui, Theme.Brush(Theme.TextFaint), new RectangleF(x, y, right - x, Theme.F(20)), Theme.Left);
                return;
            }
            float rowH = Theme.F(34);
            double maxRate = Math.Max(1, _d.Apps.Max(a => a.UpRate));
            foreach (var a in _d.Apps)
            {
                if (y + rowH > r.Bottom - Theme.F(6)) break;
                var rr = new RectangleF(r.X + Theme.F(6), y, r.Width - Theme.F(12), rowH);
                string key = a.Key;
                Hit(rr, () => { var h = OpenApp; if (h != null) h(key); });
                if (Hover(rr)) Theme.FillRound(g, Theme.PanelHover, rr, Theme.F(6));
                float cy = y + rowH / 2;
                var gb = new RectangleF(x, cy - Theme.F(9), Theme.F(18), Theme.F(18));
                Color gc = Theme.GradeColor(a.Grade);
                g.DrawEllipse(Theme.Pen(gc, Theme.F(1.5f)), gb);
                g.DrawString(a.Grade, Theme.TinyBold, Theme.Brush(gc), gb, Theme.CenterMid);
                string nm = a.Name + (a.Trackers > 0 ? "   " + a.Trackers + " tracker" + (a.Trackers == 1 ? "" : "s") : "");
                float nameEnd = (wide ? cSrv : cRate) - Theme.F(70);
                g.DrawString(a.Name, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(gb.Right + Theme.F(8), y, nameEnd - gb.Right, rowH), Theme.LeftMid);
                if (a.Trackers > 0)
                {
                    float nw = Math.Min(Theme.W(g, a.Name, Theme.UiSmallBold), nameEnd - gb.Right);
                    g.DrawString(a.Trackers + " tracker" + (a.Trackers == 1 ? "" : "s"), Theme.Tiny, Theme.Brush(Theme.Bad), new RectangleF(gb.Right + Theme.F(14) + nw, y, Theme.F(70), rowH), Theme.LeftMid);
                }
                // rate bar
                float frac = (float)(a.UpRate / maxRate);
                if (a.UpRate > 0) g.FillRectangle(Theme.Brush(Theme.A(Theme.Accent, 150)), cRate + Theme.F(80) - Theme.F(70) * frac, cy + Theme.F(9), Theme.F(70) * frac, Theme.F(2));
                g.DrawString(a.UpRate > 0 ? Theme.Rate(a.UpRate) : "–", Theme.MonoSmall, Theme.Brush(a.UpRate > 0 ? Theme.Text : Theme.TextFaint), new RectangleF(cRate, y, Theme.F(80), rowH), Theme.RightMid);
                g.DrawString(Theme.Bytes(a.Sent), Theme.MonoSmall, Theme.Brush(Theme.TextDim), new RectangleF(cSent, y, Theme.F(60), rowH), Theme.RightMid);
                if (wide)
                {
                    g.DrawString(a.DownRate > 0 ? Theme.Rate(a.DownRate) : "–", Theme.MonoSmall, Theme.Brush(a.DownRate > 0 ? Theme.TextDim : Theme.TextFaint), new RectangleF(cDown, y, Theme.F(80), rowH), Theme.RightMid);
                    g.DrawString(Theme.Bytes(a.Recv), Theme.MonoSmall, Theme.Brush(Theme.TextDim), new RectangleF(cRecv, y, Theme.F(64), rowH), Theme.RightMid);
                    g.DrawString(a.Servers.ToString(), Theme.MonoSmall, Theme.Brush(Theme.TextDim), new RectangleF(cSrv, y, Theme.F(60), rowH), Theme.RightMid);
                }
                g.DrawString(a.Ram ?? "–", Theme.MonoSmall, Theme.Brush(a.RamWarn ? Theme.Warn : a.Ram != null ? Theme.TextDim : Theme.TextFaint), new RectangleF(cRam, y, Theme.F(60), rowH), Theme.RightMid);
                y += rowH;
            }
        }
    }
}

namespace AllScope
{
    /// <summary>Choose which sections the Home tab shows. Changes apply as you tick.</summary>
    internal sealed class CustomizeHomeForm : Form
    {
        public CustomizeHomeForm(HashSet<string> hidden, Action changed)
        {
            Text = "AllScope – Customize Home";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            KeyPreview = true;
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Enter) Close(); };
            int pad = Theme.S(22), W = Theme.S(440), y = pad;
            Controls.Add(new Label { Text = "Customize Home", Font = Theme.Big, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, y) });
            y += Theme.S(34);
            Controls.Add(new Label { Text = "Pick what the Home tab shows. Tiles you switch off make room for the rest.", Font = Theme.UiSmall, ForeColor = Theme.TextDim, Location = new Point(pad, y), Size = new Size(W - pad * 2, Theme.S(36)) });
            y += Theme.S(40);
            foreach (var sec in HomeView.Sections)
            {
                string id = sec[0];
                var cb = new CheckBox { Text = sec[1], Checked = !hidden.Contains(id), AutoSize = true, Location = new Point(pad, y), ForeColor = Theme.Text, Font = Theme.Ui, BackColor = Theme.Panel };
                cb.CheckedChanged += (o, e) => { if (cb.Checked) hidden.Remove(id); else hidden.Add(id); changed(); };
                Controls.Add(cb);
                y += Theme.S(30);
            }
            y += Theme.S(10);
            var all = new DarkButton("Show everything") { Size = new Size(Theme.S(150), Theme.S(34)), Location = new Point(pad, y) };
            all.Click += (o, e) => { hidden.Clear(); changed(); foreach (var c in Controls.OfType<CheckBox>()) c.Checked = true; };
            var done = new DarkButton("Done", true) { Size = new Size(Theme.S(96), Theme.S(34)), Location = new Point(W - pad - Theme.S(96), y) };
            done.Click += (o, e) => Close();
            Controls.Add(all); Controls.Add(done);
            AcceptButton = done;
            ClientSize = new Size(W, y + Theme.S(34) + pad);
        }
    }
}
