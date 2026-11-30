using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>
    /// The Live Network Map as a list: each app, with the servers it talks to underneath, busiest first.
    /// Rows light up while data is moving, with the live upload rate. Click an app to fold it, a server to see who used it.
    /// </summary>
    internal sealed class LiveListView : RowListControl
    {
        sealed class Row
        {
            public bool IsApp;
            public AppView App;
            public DestView Dest;
            public string Key;
            public double Rate;       // bytes/s sent, smoothed
            public float Flash;       // 0..1, fades after data moves
        }

        sealed class RateState { public long Sent; public double Rate; public float Flash; public double At; }

        readonly List<Row> _rows = new List<Row>();
        readonly Dictionary<string, RateState> _rates = new Dictionary<string, RateState>();
        // Apps start folded (just one line each); the arrow opens one, or "Expand all" opens them all.
        readonly HashSet<string> _expanded = new HashSet<string>();
        bool _allOpen, _focused;

        public bool AllExpanded { get { return _allOpen; } }

        public void SetAllExpanded(bool open) { _allOpen = open; _expanded.Clear(); Invalidate(); }

        bool IsOpen(string appKey) { return _allOpen ? !_expanded.Contains(appKey) : _expanded.Contains(appKey); }   // in "all open" mode the set holds the ones folded
        readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        string _selectedKey;

        public event Action<string> AppClicked;          // app key
        public event Action<string> DestClicked;         // server group key
        public event Action<string, bool, Point> RowContextMenu;   // key (app key or group key), isApp, screen point

        public LiveListView()
        {
            RowHeight = Theme.S(30);
            HeaderHeight = Theme.S(30);
            EmptyText = "Waiting for network activity...\nStart a game and AllScope will list every server it talks to.";
            SelectionChanged += (s, e) =>
            {
                int i = SelectedIndex;
                if (i >= 0 && i < _rows.Count) _selectedKey = _rows[i].Key;
            };
            RowRightClicked += (s, i) =>
            {
                if (i < 0 || i >= _rows.Count) return;
                var r = _rows[i];
                var h = RowContextMenu;
                if (h != null) h(r.IsApp ? r.App.App.Key : r.Dest.Class.GroupKey, r.IsApp, Cursor.Position);
            };
        }

        double Now { get { return _clock.Elapsed.TotalSeconds; } }

        double Track(string key, long sent)
        {
            double now = Now;
            RateState st;
            if (!_rates.TryGetValue(key, out st)) { _rates[key] = new RateState { Sent = sent, At = now }; return 0; }
            double dt = now - st.At;
            if (dt < 0.2) return st.Rate;
            long d = Math.Max(0, sent - st.Sent);
            double inst = d / dt;
            st.Rate = st.Rate * 0.55 + inst * 0.45;
            if (st.Rate < 1) st.Rate = 0;
            if (d > 0) st.Flash = 1;
            st.Sent = sent; st.At = now;
            return st.Rate;
        }

        float FlashOf(string key) { RateState st; return _rates.TryGetValue(key, out st) ? st.Flash : 0; }

        /// <summary>Rebuilds the rows from a snapshot (all apps, or just the focused one).</summary>
        public void SetData(Snapshot snap, string focusKey)
        {
            _rows.Clear();
            _focused = focusKey != null;
            var apps = snap.Apps.Where(a => focusKey == null || a.App.Key == focusKey).ToList();
            var appRows = new List<Row>();
            foreach (var av in apps)
            {
                var ar = new Row { IsApp = true, App = av, Key = "a|" + av.App.Key };
                ar.Rate = Track(ar.Key, av.Sent);
                var dests = new List<Row>();
                foreach (var dv in av.Dests.Values)
                {
                    if (dv.Class.Cat == Category.Local) continue;
                    var dr = new Row { Dest = dv, App = av, Key = "d|" + dv.Key };
                    dr.Rate = Track(dr.Key, dv.Sent);
                    dests.Add(dr);
                }
                ar.Dest = null;
                appRows.Add(ar);
                ar.Flash = 0;
                _children[ar.Key] = Sorted(dests).ToList();
            }
            foreach (var ar in Sorted(appRows))
            {
                _rows.Add(ar);
                if (focusKey == null && !IsOpen(ar.App.App.Key)) continue;
                _rows.AddRange(_children[ar.Key]);
            }
            Count = _rows.Count;
            int idx = _selectedKey == null ? -1 : _rows.FindIndex(r => r.Key == _selectedKey);
            SetSelectedSilently(idx);
        }

        readonly Dictionary<string, List<Row>> _children = new Dictionary<string, List<Row>>();

        /// <summary>Click a column title to sort by it (again to flip). 0 name, 1 servers, 2 live, 3 sent, 4 received, 5 last seen.</summary>
        public int SortCol = 2;
        public bool SortDesc = true;
        public event Action SortChanged;

        IEnumerable<Row> Sorted(List<Row> rows)
        {
            Func<Row, IComparable> key;
            switch (SortCol)
            {
                case 0: key = r => r.IsApp ? r.App.App.Name : r.Dest.Display; break;
                case 1: key = r => r.IsApp ? (IComparable)r.App.Dests.Count : r.Dest.Class.Company ?? ""; break;
                case 3: key = r => r.IsApp ? r.App.Sent : r.Dest.Sent; break;
                case 4: key = r => r.IsApp ? r.App.Recv : r.Dest.Recv; break;
                case 5: key = r => r.IsApp ? r.App.App.LastSeen : r.Dest.LastSeen; break;
                default: key = r => r.Rate; break;
            }
            var o = SortDesc ? rows.OrderByDescending(key) : rows.OrderBy(key);
            return o.ThenByDescending(r => r.IsApp ? r.App.Sent : r.Dest.Sent);
        }

        /// <summary>Fades the "data just moved" highlights.</summary>
        public void Tick(float dt)
        {
            foreach (var st in _rates.Values) if (st.Flash > 0) st.Flash = Math.Max(0, st.Flash - dt * 1.6f);
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left && e.Y < HeaderHeight)
            {
                float pad; var xs = Cols(out pad);
                for (int c = 0; c < xs.Length - 1; c++)
                    if (e.X >= xs[c] && e.X < xs[c + 1])
                    {
                        if (SortCol == c) SortDesc = !SortDesc; else { SortCol = c; SortDesc = c != 0; }
                        SortChanged?.Invoke();
                        Invalidate();
                        break;
                    }
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int i = IndexAt(e.Location);
            if (i < 0 || i >= _rows.Count) return;
            var r = _rows[i];
            if (r.IsApp) { if (e.X >= Theme.S(30)) { var h = AppClicked; if (h != null) h(r.App.App.Key); } }
            else { var h = DestClicked; if (h != null) h(r.Dest.Class.GroupKey); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            // the little arrow folds/unfolds an app
            int i = IndexAt(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0 && i < _rows.Count && _rows[i].IsApp && e.X < Theme.S(30))
            {
                string k = _rows[i].App.App.Key;
                if (!_expanded.Remove(k)) _expanded.Add(k);
                Invalidate();
                return;
            }
            base.OnMouseDown(e);
        }

        // columns: name | what it is | live ↑ | sent | received | last seen
        float[] Cols(out float pad)
        {
            pad = Theme.F(12);
            float w = RowWidth - pad * 2;
            float[] weights = { 3.2f, 1.6f, 1.2f, 0.9f, 0.9f, 0.8f };
            var xs = new float[weights.Length + 1];
            xs[0] = pad;
            float tot = weights.Sum();
            for (int i = 0; i < weights.Length; i++) xs[i + 1] = xs[i] + w * weights[i] / tot;
            return xs;
        }

        protected override void DrawHeader(Graphics g, Rectangle r)
        {
            g.FillRectangle(Theme.Brush(Theme.Panel), r);
            g.DrawLine(Theme.Pen(Theme.Border, 1), r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
            float pad;
            var xs = Cols(out pad);
            string[] titles = { "APP / SERVER", "SERVERS / WHO", "LIVE ↑", "SENT ↑", "RECEIVED ↓", "LAST SEEN" };
            for (int i = 0; i < titles.Length; i++)
            {
                var rc = new RectangleF(xs[i] + Theme.F(4), r.Y, xs[i + 1] - xs[i] - Theme.F(8), r.Height);
                string t = titles[i] + (i == SortCol ? (SortDesc ? "  ▼" : "  ▲") : "");
                g.DrawString(t, Theme.TinyBold, Theme.Brush(i == SortCol ? Theme.Accent : Theme.TextFaint), rc, i >= 2 ? Theme.RightMid : Theme.LeftMid);
            }
        }

        static string Ago(long ticks)
        {
            var span = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - ticks);
            if (span.TotalSeconds < 3) return "now";
            if (span.TotalSeconds < 60) return (int)span.TotalSeconds + "s ago";
            if (span.TotalMinutes < 60) return (int)span.TotalMinutes + "m ago";
            return (int)span.TotalHours + "h ago";
        }

        protected override void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover)
        {
            if (index >= _rows.Count) return;
            var row = _rows[index];
            float flash = FlashOf(row.Key);
            Color tint = row.IsApp ? Theme.Accent : row.Dest.Class.Info.Color;
            if (row.IsApp) g.FillRectangle(Theme.Brush(Theme.RowAlt), r);
            if (selected) g.FillRectangle(Theme.Brush(Theme.PanelAlt), r);
            else if (hover) g.FillRectangle(Theme.Brush(Theme.PanelHover), r);
            if (flash > 0 && !(row.Dest != null && row.Dest.Blocked)) g.FillRectangle(Theme.Brush(Theme.A(tint, (int)(38 * flash))), r);
            if (selected) g.FillRectangle(Theme.Brush(Theme.Accent), r.X, r.Y + Theme.S(4), Theme.S(3), r.Height - Theme.S(8));
            g.DrawLine(Theme.Pen(Theme.A(Theme.Border, row.IsApp ? 200 : 90), 1), r.X, r.Bottom - 1, r.Right, r.Bottom - 1);

            float pad;
            var xs = Cols(out pad);
            float cy = r.Y + r.Height / 2f;
            Func<int, RectangleF> cell = i => new RectangleF(xs[i] + Theme.F(4), r.Y, xs[i + 1] - xs[i] - Theme.F(8), r.Height);

            if (row.IsApp)
            {
                var av = row.App;
                bool open = IsOpen(av.App.Key) || _focused;
                // fold arrow
                float ax = r.X + Theme.F(12);
                var ap = Theme.Pen(Theme.TextDim, Theme.F(1.5f));
                if (open) g.DrawLines(ap, new[] { new PointF(ax, cy - Theme.F(2)), new PointF(ax + Theme.F(4), cy + Theme.F(2)), new PointF(ax + Theme.F(8), cy - Theme.F(2)) });
                else g.DrawLines(ap, new[] { new PointF(ax + Theme.F(2), cy - Theme.F(4)), new PointF(ax + Theme.F(6), cy), new PointF(ax + Theme.F(2), cy + Theme.F(4)) });
                float x = r.X + Theme.F(30);
                // grade badge
                var gb = new RectangleF(x, cy - Theme.F(9), Theme.F(18), Theme.F(18));
                Color gc = Theme.GradeColor(av.Grade);
                g.DrawEllipse(Theme.Pen(gc, Theme.F(1.5f)), gb);
                g.DrawString(av.Grade, Theme.TinyBold, Theme.Brush(gc), gb, Theme.CenterMid);
                x += Theme.F(26);
                string name = av.App.Name + (av.TrackerCount > 0 ? "" : "");
                var nr = new RectangleF(x, r.Y, xs[1] - x, r.Height);
                g.DrawString(name, Theme.UiBold, Theme.Brush(Theme.Text), nr, Theme.LeftMid);
                float nw = Theme.W(g, name, Theme.UiBold);
                string sub = av.Dests.Count + " server" + (av.Dests.Count == 1 ? "" : "s") + (av.TrackerCount > 0 ? "  ·  " + av.TrackerCount + " tracker" + (av.TrackerCount == 1 ? "" : "s") : "") + (av.InternetBlocked ? "  ·  INTERNET BLOCKED" : "");
                if (x + nw + Theme.F(10) < xs[2])
                    g.DrawString(sub, Theme.UiSmall, Theme.Brush(av.TrackerCount > 0 || av.InternetBlocked ? Theme.A(Theme.Bad, 220) : Theme.TextFaint), new RectangleF(x + nw + Theme.F(10), r.Y, xs[2] - x - nw - Theme.F(10), r.Height), Theme.LeftMid);
            }
            else
            {
                var dv = row.Dest;
                var info = dv.Class.Info;
                int ta = dv.Blocked ? 120 : 255;
                float x = r.X + Theme.F(56);
                // live dot
                float dot = Theme.F(6);
                g.FillEllipse(Theme.Brush(Theme.A(info.Color, (int)(70 + 185 * Math.Max(flash, row.Rate > 0 ? 0.6f : 0.15f)))), x - Theme.F(14), cy - dot / 2, dot, dot);
                string text = dv.Display;
                var nr = new RectangleF(x, r.Y, xs[1] - x, r.Height);
                using (var font = dv.Blocked ? new Font(Theme.Mono, FontStyle.Strikeout) : null)
                    g.DrawString(text, font ?? Theme.Mono, Theme.Brush(Theme.A(Theme.Text, ta)), nr, Theme.LeftMid);
                // what it is
                var c1 = cell(1);
                string tag = dv.Blocked ? "BLOCKED" : dv.Class.Self ? "AllScope" : info.Short + (dv.Class.IsGuess ? " ?" : "");
                Color tc = dv.Blocked ? Theme.Good : dv.Class.Self ? Theme.Accent : info.Color;
                float tw = Math.Min(c1.Width, Theme.W(g, tag, Theme.TinyBold) + Theme.F(12));
                var tr = new RectangleF(c1.X, cy - Theme.F(9), tw, Theme.F(18));
                Theme.FillRound(g, Theme.A(tc, 40), tr, Theme.F(4));
                g.DrawString(tag, Theme.TinyBold, Theme.Brush(tc), tr, Theme.CenterMid);
                if (c1.Width - tw > Theme.F(30))
                    g.DrawString(dv.Class.Self ? dv.Class.Why : dv.Class.Company ?? "", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(tr.Right + Theme.F(6), r.Y, c1.Right - tr.Right - Theme.F(6), r.Height), Theme.LeftMid);
            }

            // live rate with a small bar
            var rc = cell(2);
            if (row.Rate > 0)
            {
                float frac = (float)Math.Min(1, Math.Log10(1 + row.Rate / 256.0) / 4);
                var bar = new RectangleF(rc.X, cy + Theme.F(8), rc.Width * frac, Theme.F(2.5f));
                g.FillRectangle(Theme.Brush(Theme.A(tint, 200)), bar);
                g.DrawString(Theme.Rate(row.Rate), Theme.Mono, Theme.Brush(Theme.Text), rc, Theme.RightMid);
            }
            else g.DrawString("–", Theme.Mono, Theme.Brush(Theme.TextFaint), rc, Theme.RightMid);
            long sent = row.IsApp ? row.App.Sent : row.Dest.Sent, recv = row.IsApp ? row.App.Recv : row.Dest.Recv;
            long seen = row.IsApp ? row.App.App.LastSeen : row.Dest.LastSeen;
            g.DrawString(Theme.Bytes(sent), Theme.Mono, Theme.Brush(row.IsApp ? Theme.Text : Theme.TextDim), cell(3), Theme.RightMid);
            g.DrawString(Theme.Bytes(recv), Theme.Mono, Theme.Brush(Theme.TextFaint), cell(4), Theme.RightMid);
            string ago = Ago(seen);
            g.DrawString(ago, Theme.UiSmall, Theme.Brush(ago == "now" ? Theme.Good : Theme.TextFaint), cell(5), Theme.RightMid);
        }
    }
}
