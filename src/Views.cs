using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Left column: "All games" plus one row per app, with privacy grade and a stacked bar of where its data went.</summary>
    internal sealed class AppListView : RowListControl
    {
        public List<AppView> Apps = new List<AppView>();
        public Snapshot Snap;
        public bool GamesOnly = true;
        /// <summary>Title of the first row ("All games", "All software", "All apps"...).</summary>
        public string AllTitle;
        float _sweep;

        public AppListView()
        {
            RowHeight = Theme.S(64);
            EmptyText = "";
        }

        public void Tick(float dt) { _sweep = (_sweep + dt * 120) % 360; }

        public string SelectedKey
        {
            get { int i = SelectedIndex; return i >= 1 && i - 1 < Apps.Count ? Apps[i - 1].App.Key : null; }
        }

        public AppView AppAt(int index) { return index >= 1 && index - 1 < Apps.Count ? Apps[index - 1] : null; }

        public void SetData(Snapshot snap, string keepKey)
        {
            Snap = snap;
            Apps = snap.Apps;
            int sel = 0;
            if (keepKey != null)
            {
                int i = Apps.FindIndex(a => a.App.Key == keepKey);
                sel = i >= 0 ? i + 1 : 0;
            }
            Count = Apps.Count + 1;
            SetSelectedSilently(sel);
            Invalidate();
        }

        protected override void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover)
        {
            if (selected) g.FillRectangle(Theme.Brush(Theme.PanelAlt), r);
            else if (hover) g.FillRectangle(Theme.Brush(Theme.PanelHover), r);
            if (selected) g.FillRectangle(Theme.Brush(Theme.Accent), r.X, r.Y + Theme.S(10), Theme.S(3), r.Height - Theme.S(20));
            g.DrawLine(Theme.Pen(Theme.A(Theme.Border, 160), 1), r.X + Theme.S(12), r.Bottom - 1, r.Right - Theme.S(12), r.Bottom - 1);

            float iconSize = Theme.F(34);
            var iconRect = new RectangleF(r.X + Theme.F(14), r.Y + (r.Height - iconSize) / 2 - Theme.F(4), iconSize, iconSize);
            float textX = iconRect.Right + Theme.F(12);
            float gradeW = Theme.F(34);
            float textW = r.Right - textX - gradeW - Theme.F(16);

            if (index == 0)
            {
                Theme.DrawLogo(g, iconRect, _sweep);
                string title = AllTitle ?? (GamesOnly ? "All games" : "All apps");
                g.DrawString(title, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(textX, r.Y + Theme.F(10), textW, Theme.F(20)), Theme.Left);
                int n = Apps.Count;
                string line = n == 0 ? "Nothing yet" : n + (n == 1 ? " app" : " apps") + "  ·  ↑ " + Theme.Bytes(Snap != null ? Snap.Sent : 0);
                g.DrawString(line, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(textX, r.Y + Theme.F(30), textW + gradeW, Theme.F(18)), Theme.Left);
                if (Snap != null && Snap.TrackerCompanies > 0)
                {
                    string t = Snap.TrackerCompanies + (Snap.TrackerCompanies == 1 ? " tracker company" : " tracker companies");
                    g.DrawString(t, Theme.TinyBold, Theme.Brush(Theme.Bad), new RectangleF(textX, r.Y + Theme.F(46), textW + gradeW, Theme.F(16)), Theme.Left);
                }
                return;
            }

            var av = AppAt(index);
            if (av == null) return;
            var app = av.App;
            if (app.Icon != null) g.DrawImage(app.Icon, iconRect);
            else DrawInitial(g, iconRect, app.Name);

            g.DrawString(app.Name, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(textX, r.Y + Theme.F(9), textW, Theme.F(20)), Theme.Left);

            // second line: kind tag, upload total, tracker count
            float x = textX, y = r.Y + Theme.F(30);
            string tag = KindTag(app.Kind, av.IsGameLike) + (av.Closed ? " · CLOSED" : "");
            var tagSize = g.MeasureString(tag, Theme.TinyBold);
            var tagRect = new RectangleF(x, y + Theme.F(1), tagSize.Width + Theme.F(6), Theme.F(15));
            Theme.FillRound(g, Theme.A(Theme.TextFaint, 60), tagRect, Theme.F(3));
            g.DrawString(tag, Theme.TinyBold, Theme.Brush(Theme.TextDim), tagRect, Theme.CenterMid);
            x = tagRect.Right + Theme.F(5);
            if (av.InternetBlocked)
            {
                var bs = g.MeasureString("BLOCKED", Theme.TinyBold);
                var br = new RectangleF(x, y + Theme.F(1), bs.Width + Theme.F(6), Theme.F(15));
                Theme.FillRound(g, Theme.A(Theme.Good, 45), br, Theme.F(3));
                g.DrawString("BLOCKED", Theme.TinyBold, Theme.Brush(Theme.Good), br, Theme.CenterMid);
                x = br.Right + Theme.F(5);
            }
            x += Theme.F(2);
            string up = "↑ " + Theme.Bytes(av.Sent);
            g.DrawString(up, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, y, textW, Theme.F(18)), Theme.Left);
            x += g.MeasureString(up, Theme.UiSmall).Width + Theme.F(4);
            if (av.TrackerCount > 0)
            {
                bool allBlocked = av.BlockedTrackers >= av.TrackerCount;
                string t = av.TrackerCount + (av.TrackerCount == 1 ? " tracker" : " trackers");
                float avail = Math.Max(0, textX + textW + gradeW - x);
                g.DrawString(t, Theme.UiSmallBold, Theme.Brush(allBlocked ? Theme.TextDim : Theme.Bad), new RectangleF(x, y, avail, Theme.F(18)), Theme.Left);
                if (av.BlockedTrackers > 0)
                {
                    float tw = Theme.W(g, t, Theme.UiSmallBold) + Theme.F(4);
                    string b = allBlocked ? "all blocked" : av.BlockedTrackers + " blocked";
                    g.DrawString(b, Theme.UiSmallBold, Theme.Brush(Theme.Good), new RectangleF(x + tw, y, Math.Max(0, avail - tw), Theme.F(18)), Theme.Left);
                }
            }

            // stacked bar: where the uploaded bytes went
            var bar = new RectangleF(textX, r.Bottom - Theme.F(14), textW, Theme.F(4));
            Theme.FillRound(g, Theme.A(Theme.TextFaint, 50), bar, bar.Height / 2);
            long total = av.SentByCat.Sum();
            if (total > 0)
            {
                using (var clip = Theme.RoundRect(bar, bar.Height / 2))
                {
                    var old = g.Clip;
                    g.SetClip(clip, CombineMode.Intersect);
                    float bx = bar.X;
                    for (int c = 0; c < av.SentByCat.Length; c++)
                    {
                        if (av.SentByCat[c] <= 0) continue;
                        float w = bar.Width * av.SentByCat[c] / total;
                        g.FillRectangle(Theme.Brush(Categories.All[c].Color), bx, bar.Y, Math.Max(w, 1.5f), bar.Height);
                        bx += w;
                    }
                    g.Clip = old;
                }
            }

            // grade badge
            var gc = Theme.GradeColor(av.Grade);
            float gd = Theme.F(30);
            var gr = new RectangleF(r.Right - gd - Theme.F(14), r.Y + (r.Height - gd) / 2 - Theme.F(2), gd, gd);
            g.FillEllipse(Theme.Brush(Theme.A(gc, 30)), gr);
            g.DrawEllipse(Theme.Pen(gc, Theme.F(2)), gr);
            g.DrawString(av.Grade, Theme.Big, Theme.Brush(gc), new RectangleF(gr.X - 4, gr.Y, gr.Width + 8, gr.Height + Theme.F(1)), Theme.CenterMid);
        }

        static string KindTag(AppKind k, bool gameLike)
        {
            switch (k)
            {
                case AppKind.Game: return "GAME";
                case AppKind.Launcher: return "LAUNCHER";
                case AppKind.AntiCheat: return "ANTI-CHEAT";
                case AppKind.System: return "WINDOWS";
                default: return gameLike ? "GAME" : "APP";
            }
        }

        public static void DrawInitial(Graphics g, RectangleF r, string name)
        {
            int h = 0;
            foreach (char c in name ?? "") h = h * 31 + c;
            var hues = new[] { Theme.Accent, Color.FromArgb(129, 140, 248), Color.FromArgb(244, 114, 182), Color.FromArgb(52, 211, 153), Color.FromArgb(251, 191, 36) };
            var col = hues[Math.Abs(h) % hues.Length];
            Theme.FillRound(g, Theme.A(col, 45), r, r.Width * 0.28f);
            Theme.DrawRound(g, Theme.A(col, 140), 1f, r, r.Width * 0.28f);
            string ch = string.IsNullOrEmpty(name) ? "?" : name.Substring(0, 1).ToUpperInvariant();
            g.DrawString(ch, Theme.Big, Theme.Brush(col), new RectangleF(r.X - 4, r.Y, r.Width + 8, r.Height + Theme.F(1)), Theme.CenterMid);
        }
    }

    internal sealed class FeedItem
    {
        public DateTime Time = DateTime.Now;
        public string App;
        public string Dest;
        public string Company;
        public Category Cat;
        public bool IsTracker;
        public bool IsInfo;
        public bool IsBlocked;
        public string Text;
        public string GroupKey;   // the server group, so clicking the item can show it
        public bool Self;         // AllScope's own connection (Company then says what it was for)
    }

    /// <summary>Right column: newest-first log of first contacts and new trackers.</summary>
    internal sealed class FeedView : RowListControl
    {
        public readonly List<FeedItem> Items = new List<FeedItem>();

        public FeedView()
        {
            RowHeight = Theme.S(48);
            Selectable = false;
            EmptyText = "First contacts with new servers show up here.";
        }

        public event Action<FeedItem> ItemClicked;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int i = IndexAt(e.Location);
            if (i >= 0 && i < Items.Count && e.Button == MouseButtons.Left)
            {
                var h = ItemClicked;
                if (h != null) h(Items[i]);
            }
            base.OnMouseClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexAt(e.Location);
            Cursor = i >= 0 && i < Items.Count && Items[i].GroupKey != null ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        public void Add(FeedItem item)
        {
            Items.Insert(0, item);
            if (Items.Count > 400) Items.RemoveAt(Items.Count - 1);
            Count = Items.Count;
        }

        protected override void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover)
        {
            var it = Items[index];
            var info = Categories.Get(it.Cat);
            Color col = it.IsInfo ? Theme.Accent : it.IsBlocked ? Theme.Good : it.Self ? Theme.Accent : info.Color;
            if (it.IsTracker) g.FillRectangle(Theme.Brush(Theme.A(Theme.Bad, 18)), r);
            else if (it.IsBlocked) g.FillRectangle(Theme.Brush(Theme.A(Theme.Good, 12)), r);
            else if (hover) g.FillRectangle(Theme.Brush(Theme.PanelHover), r);
            if (it.IsTracker) g.FillRectangle(Theme.Brush(Theme.Bad), r.X, r.Y + Theme.S(6), Theme.S(2), r.Height - Theme.S(12));
            g.DrawLine(Theme.Pen(Theme.A(Theme.Border, 120), 1), r.X + Theme.S(12), r.Bottom - 1, r.Right - Theme.S(12), r.Bottom - 1);

            float x = r.X + Theme.F(14), y1 = r.Y + Theme.F(7), y2 = r.Y + Theme.F(25);
            float dot = Theme.F(7);
            g.FillEllipse(Theme.Brush(Theme.A(col, 60)), x - 2, y1 + Theme.F(4) - 2, dot + 4, dot + 4);
            g.FillEllipse(Theme.Brush(col), x, y1 + Theme.F(4), dot, dot);
            x += Theme.F(16);
            string time = it.Time.ToString("HH:mm:ss");
            g.DrawString(time, Theme.MonoSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, y1 + Theme.F(1), Theme.F(60), Theme.F(16)), Theme.Left);
            float tx = x + Theme.F(56);
            float w = r.Right - tx - Theme.F(8);

            if (it.IsInfo)
            {
                g.DrawString(it.Text, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(tx, y1, w, Theme.F(34)), new StringFormat { Trimming = StringTrimming.EllipsisWord });
                return;
            }

            float aw = Math.Min(w * 0.55f, Theme.W(g, it.App, Theme.UiSmallBold) + Theme.F(4));
            g.DrawString(it.App, Theme.UiSmallBold, Theme.Brush(Theme.TextDim), new RectangleF(tx, y1, aw + Theme.F(2), Theme.F(16)), Theme.Left);
            float ax = tx + aw + Theme.F(2);
            g.DrawString("→", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(ax, y1, Theme.F(16), Theme.F(16)), Theme.Left);
            ax += Theme.F(16);
            g.DrawString(it.Dest, Theme.UiSmall, Theme.Brush(Theme.Text), new RectangleF(ax, y1, Math.Max(0, tx + w - ax), Theme.F(16)), Theme.Left);

            string tag = it.IsBlocked ? "BLOCKED" : it.IsTracker ? "NEW TRACKER" : it.Self ? "ALLSCOPE" : info.Tag;
            var ts = g.MeasureString(tag, Theme.TinyBold);
            var tagRect = new RectangleF(tx, y2, ts.Width + Theme.F(6), Theme.F(15));
            Theme.FillRound(g, Theme.A(it.IsTracker ? Theme.Bad : col, 45), tagRect, Theme.F(3));
            g.DrawString(tag, Theme.TinyBold, Theme.Brush(it.IsTracker ? Theme.Mix(Theme.Bad, Theme.Text, 0.3f) : col), tagRect, Theme.CenterMid);
            string rest = it.IsBlocked ? it.Company + "  ·  stopped by your block" : it.Company + (it.IsTracker ? "  ·  " + info.Label : "");
            g.DrawString(rest, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(tagRect.Right + Theme.F(6), y2 - Theme.F(1), Math.Max(0, r.Right - tagRect.Right - Theme.F(14)), Theme.F(16)), Theme.Left);
        }
    }

    /// <summary>Bottom table: every server the selected app (or all apps) talked to.</summary>
    internal sealed class DestTable : RowListControl
    {
        enum Col { App, Dest, Who, Cat, Sent, Recv, Proto, Seen }

        sealed class Column { public Col Id; public string Title; public float Weight; public bool Right; }

        public List<DestView> Rows = new List<DestView>();
        public bool ShowApp;
        Col _sort = Col.Sent;
        bool _desc = true;
        string _selectedKey;

        public event EventHandler SelectedRowChanged;

        public DestTable()
        {
            RowHeight = Theme.S(28);
            HeaderHeight = Theme.S(30);
            EmptyText = "No traffic yet for this selection.";
            SelectionChanged += (s, e) =>
            {
                var r = SelectedRow;
                _selectedKey = r != null ? r.Key : null;
                var h = SelectedRowChanged;
                if (h != null) h(this, EventArgs.Empty);
            };
        }

        public DestView SelectedRow { get { int i = SelectedIndex; return i >= 0 && i < Rows.Count ? Rows[i] : null; } }

        List<Column> Columns()
        {
            var cols = new List<Column>();
            if (ShowApp) cols.Add(new Column { Id = Col.App, Title = "APP", Weight = 1.2f });
            cols.Add(new Column { Id = Col.Dest, Title = "SERVER", Weight = 2.4f });
            cols.Add(new Column { Id = Col.Who, Title = "WHO RUNS IT", Weight = 1.7f });
            cols.Add(new Column { Id = Col.Cat, Title = "WHAT IT IS", Weight = 1.5f });
            cols.Add(new Column { Id = Col.Sent, Title = "SENT ↑", Weight = 0.8f, Right = true });
            cols.Add(new Column { Id = Col.Recv, Title = "RECEIVED ↓", Weight = 0.9f, Right = true });
            cols.Add(new Column { Id = Col.Proto, Title = "PROTOCOL", Weight = 1.1f });
            cols.Add(new Column { Id = Col.Seen, Title = "LAST SEEN", Weight = 0.8f, Right = true });
            return cols;
        }

        float[] ColumnX(List<Column> cols, out float pad)
        {
            pad = Theme.F(14);
            float total = cols.Sum(c => c.Weight);
            float avail = RowWidth - pad * 2;
            var xs = new float[cols.Count + 1];
            xs[0] = pad;
            for (int i = 0; i < cols.Count; i++) xs[i + 1] = xs[i] + avail * cols[i].Weight / total;
            return xs;
        }

        public void SetRows(List<DestView> rows, bool showApp)
        {
            ShowApp = showApp;
            Rows = rows;
            SortRows();
            Count = Rows.Count;
            int idx = _selectedKey == null ? -1 : Rows.FindIndex(r => r.Key == _selectedKey);
            SetSelectedSilently(idx);
            if (idx < 0) _selectedKey = null;
        }

        void SortRows()
        {
            Comparison<DestView> cmp;
            switch (_sort)
            {
                case Col.App: cmp = (a, b) => string.Compare(a.App.App.Name, b.App.App.Name, StringComparison.OrdinalIgnoreCase); break;
                case Col.Dest: cmp = (a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase); break;
                case Col.Who: cmp = (a, b) => string.Compare(a.Class.Company, b.Class.Company, StringComparison.OrdinalIgnoreCase); break;
                case Col.Cat: cmp = (a, b) => ((int)a.Class.Cat).CompareTo((int)b.Class.Cat); break;
                case Col.Recv: cmp = (a, b) => a.Recv.CompareTo(b.Recv); break;
                case Col.Proto: cmp = (a, b) => string.Compare(a.Proto, b.Proto, StringComparison.Ordinal); break;
                case Col.Seen: cmp = (a, b) => a.LastSeen.CompareTo(b.LastSeen); break;
                default: cmp = (a, b) => a.Sent.CompareTo(b.Sent); break;
            }
            Rows.Sort((a, b) =>
            {
                int c = cmp(a, b);
                if (_desc) c = -c;
                return c != 0 ? c : string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase);
            });
        }

        protected override void OnHeaderClick(Point p)
        {
            var cols = Columns();
            float pad;
            var xs = ColumnX(cols, out pad);
            for (int i = 0; i < cols.Count; i++)
            {
                if (p.X >= xs[i] && p.X < xs[i + 1])
                {
                    if (_sort == cols[i].Id) _desc = !_desc;
                    else { _sort = cols[i].Id; _desc = cols[i].Id == Col.Sent || cols[i].Id == Col.Recv || cols[i].Id == Col.Seen; }
                    SortRows();
                    int idx = _selectedKey == null ? -1 : Rows.FindIndex(r => r.Key == _selectedKey);
                    SetSelectedSilently(idx);
                    Invalidate();
                    return;
                }
            }
        }

        protected override void DrawHeader(Graphics g, Rectangle r)
        {
            g.FillRectangle(Theme.Brush(Theme.Panel), r);
            g.DrawLine(Theme.Pen(Theme.Border, 1), r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
            var cols = Columns();
            float pad;
            var xs = ColumnX(cols, out pad);
            for (int i = 0; i < cols.Count; i++)
            {
                var c = cols[i];
                string t = c.Title + (_sort == c.Id ? (_desc ? "  ▼" : "  ▲") : "");
                var rc = new RectangleF(xs[i] + Theme.F(4), r.Y, xs[i + 1] - xs[i] - Theme.F(8), r.Height);
                g.DrawString(t, Theme.TinyBold, Theme.Brush(_sort == c.Id ? Theme.Text : Theme.TextFaint), rc, c.Right ? Theme.RightMid : Theme.LeftMid);
            }
        }

        protected override void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover)
        {
            var row = Rows[index];
            if (selected) g.FillRectangle(Theme.Brush(Theme.PanelAlt), r);
            else if (hover) g.FillRectangle(Theme.Brush(Theme.PanelHover), r);
            else if (index % 2 == 1) g.FillRectangle(Theme.Brush(Theme.RowAlt), r);
            if (selected) g.FillRectangle(Theme.Brush(Theme.Accent), r.X, r.Y + Theme.S(4), Theme.S(3), r.Height - Theme.S(8));

            var cols = Columns();
            float pad;
            var xs = ColumnX(cols, out pad);
            var info = row.Class.Info;
            bool fresh = !row.Blocked && DateTime.UtcNow.Ticks - row.LastSeen < TimeSpan.TicksPerSecond * 3;
            int ta = row.Blocked ? 120 : 255;
            for (int i = 0; i < cols.Count; i++)
            {
                var c = cols[i];
                var rc = new RectangleF(xs[i] + Theme.F(4), r.Y, xs[i + 1] - xs[i] - Theme.F(8), r.Height);
                switch (c.Id)
                {
                    case Col.App:
                        g.DrawString(row.App.App.Name, Theme.UiSmall, Theme.Brush(Theme.TextDim), rc, Theme.LeftMid);
                        break;
                    case Col.Dest:
                        g.DrawString(row.Display, Theme.Mono, Theme.Brush(Theme.A(Theme.Text, ta)), rc, Theme.LeftMid);
                        if (row.Blocked)
                        {
                            float tw = Math.Min(rc.Width, Theme.W(g, row.Display, Theme.Mono));
                            g.DrawLine(Theme.Pen(Theme.A(Theme.TextDim, 150), 1f), rc.X, rc.Y + rc.Height / 2, rc.X + tw, rc.Y + rc.Height / 2);
                        }
                        break;
                    case Col.Who:
                        g.DrawString(row.Class.Company ?? "", Theme.UiSmall, Theme.Brush(Theme.Text), rc, Theme.LeftMid);
                        break;
                    case Col.Cat:
                        {
                            float d = Theme.F(7);
                            Color lc = row.Class.Self ? Theme.Accent : info.Color;
                            g.FillEllipse(Theme.Brush(lc), rc.X, rc.Y + (rc.Height - d) / 2, d, d);
                            string label = row.Class.Self ? "AllScope: " + row.Class.Why : info.Label + (row.Class.IsGuess ? " ?" : "");
                            g.DrawString(label, Theme.UiSmallBold, Theme.Brush(lc), new RectangleF(rc.X + d + Theme.F(6), rc.Y, rc.Width - d - Theme.F(6), rc.Height), Theme.LeftMid);
                            break;
                        }
                    case Col.Sent:
                        g.DrawString(Theme.Bytes(row.Sent), Theme.Mono, Theme.Brush(row.Sent > 0 ? Theme.Text : Theme.TextFaint), rc, Theme.RightMid);
                        break;
                    case Col.Recv:
                        g.DrawString(Theme.Bytes(row.Recv), Theme.Mono, Theme.Brush(Theme.TextDim), rc, Theme.RightMid);
                        break;
                    case Col.Proto:
                        g.DrawString(row.Proto ?? "", Theme.MonoSmall, Theme.Brush(Theme.TextFaint), rc, Theme.LeftMid);
                        break;
                    case Col.Seen:
                        if (row.Blocked)
                        {
                            var bs = g.MeasureString("BLOCKED", Theme.TinyBold);
                            var br = new RectangleF(rc.Right - bs.Width - Theme.F(6), rc.Y + (rc.Height - Theme.F(15)) / 2, bs.Width + Theme.F(6), Theme.F(15));
                            Theme.FillRound(g, Theme.A(Theme.Good, 45), br, Theme.F(3));
                            g.DrawString("BLOCKED", Theme.TinyBold, Theme.Brush(Theme.Good), br, Theme.CenterMid);
                        }
                        else g.DrawString(fresh ? "now" : Ago(row.LastSeen), Theme.UiSmall, Theme.Brush(fresh ? Theme.Good : Theme.TextFaint), rc, Theme.RightMid);
                        break;
                }
            }
        }

        static string Ago(long ticks)
        {
            var span = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - ticks);
            if (span.TotalSeconds < 60) return (int)span.TotalSeconds + "s ago";
            if (span.TotalMinutes < 60) return (int)span.TotalMinutes + "m ago";
            return (int)span.TotalHours + "h ago";
        }
    }

    /// <summary>Explains the category of the selected table row.</summary>
    internal sealed class DetailStrip : Control
    {
        DestView _row;
        public string Hint = "Select a server to see what it is. Right-click it to block it.";
        public readonly FlatButton Actions = new FlatButton("Block / actions") { Glyph = "block", BackColor = Theme.Panel, Visible = false };
        public string UsedBy;

        public DetailStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Controls.Add(Actions);
            Height = Theme.S(64);
        }

        public DestView Row { get { return _row; } }

        public void SetRow(DestView row)
        {
            _row = row;
            Actions.Visible = row != null && row.Class.Cat != Category.Local;
            if (row != null) Actions.Text = row.Blocked ? "Unblock / actions" : "Block / actions";
            Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Actions == null) return;
            int w = Actions.PreferredWidth(), h = Theme.S(30);
            Actions.SetBounds(Width - w - Theme.S(14), Theme.S(10), w, h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            g.DrawLine(Theme.Pen(Theme.Border, 1), Theme.S(12), 0, Width - Theme.S(12), 0);
            float x = Theme.F(14);
            if (_row == null)
            {
                g.DrawString(Hint, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, 0, Width - x * 2, Height), Theme.LeftMid);
                return;
            }
            var info = _row.Class.Info;
            bool self = _row.Class.Self;
            string tag = self ? "ALLSCOPE" : info.Tag;
            Color tagCol = self ? Theme.Accent : info.Color;
            var ts = g.MeasureString(tag, Theme.TinyBold);
            var tagRect = new RectangleF(x, Theme.F(7), ts.Width + Theme.F(8), Theme.F(16));
            Theme.FillRound(g, Theme.A(tagCol, 50), tagRect, Theme.F(3));
            g.DrawString(tag, Theme.TinyBold, Theme.Brush(tagCol), tagRect, Theme.CenterMid);
            string head = (_row.Class.Company ?? "") + "  ·  " + _row.Display;
            string how = Categories.ConfidenceText(_row.Class.Conf);
            if (!string.IsNullOrEmpty(_row.Class.Note)) how = string.IsNullOrEmpty(how) ? _row.Class.Note : how + ": " + _row.Class.Note;
            float right = Actions.Visible ? Actions.Left - Theme.F(12) : Width - x;
            g.DrawString(head + (_row.Blocked ? "   (blocked)" : ""), Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(tagRect.Right + Theme.F(8), Theme.F(6), Math.Max(0, right - tagRect.Right - Theme.F(8)), Theme.F(18)), Theme.Left);
            if (self)
            {
                // AllScope's own connection: say plainly why it happened (two lines; who-used-it is just AllScope)
                g.DrawString(_row.Class.Note, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, Theme.F(25), Math.Max(0, right - x), Theme.F(36)), new StringFormat { Trimming = StringTrimming.EllipsisWord });
                return;
            }
            string body = info.Description + (string.IsNullOrEmpty(how) ? "" : "   [" + how + "]");
            g.DrawString(body, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, Theme.F(25), Math.Max(0, right - x), Theme.F(18)), Theme.Left);
            if (!string.IsNullOrEmpty(UsedBy))
                g.DrawString(UsedBy, Theme.UiSmallBold, Theme.Brush(Theme.Accent), new RectangleF(x, Theme.F(43), Width - x * 2, Theme.F(18)), Theme.Left);
        }
    }
}
