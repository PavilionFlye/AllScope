using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    internal sealed partial class MainForm
    {
        /// <summary>The header's TRACKERS number: the tracking companies themselves, not just the map.</summary>
        const int TrackersStat = 101;

        void ShowTrackers()
        {
            var rows = TrackerRows();
            string pick = null; bool block = false;
            using (var f = new TrackersForm(rows))
            {
                f.ShowDialog(this);
                pick = f.Picked; block = f.BlockPicked;
            }
            if (pick == null) return;
            if (block) BlockEverywhere(pick);
            else ShowServer(pick);
        }

        List<TrackersForm.Row> TrackerRows()
        {
            // the same count as the header: each company an app actually sent data to, from its connections
            var byGroup = new Dictionary<string, TrackersForm.Row>(StringComparer.OrdinalIgnoreCase);
            foreach (var av in _fullSnap.Apps)
                foreach (var ep in av.App.Endpoints())
                {
                    var c = ep.Class;
                    if (c == null || !c.Info.IsTracker || ep.Sent == 0) continue;
                    TrackersForm.Row r;
                    if (!byGroup.TryGetValue(c.Company, out r))
                    {
                        r = new TrackersForm.Row { GroupKey = c.GroupKey, Company = c.Company, Kind = c.Info.Label, Color = c.Info.Color, Blocked = _blocks.ForGroup(c.GroupKey, null) != null };
                        byGroup[c.Company] = r;
                    }
                    r.Sent += ep.Sent; r.Recv += ep.Recv;
                    if (!r.Apps.Contains(av.App.Name)) r.Apps.Add(av.App.Name);
                }
            return byGroup.Values.OrderBy(r => r.Blocked).ThenByDescending(r => r.Sent + r.Recv).ToList();
        }
    }

    /// <summary>Every tracking company seen so far: what it is, which apps used it, how much went to it, and Block / Show.</summary>
    internal sealed class TrackersForm : Form
    {
        public sealed class Row
        {
            public string GroupKey, Company, Kind;
            public Color Color;
            public long Sent, Recv, LastSeen;
            public bool Blocked;
            public readonly List<string> Apps = new List<string>();
        }

        /// <summary>The company picked (its group), and whether to block it or just show it on the map.</summary>
        public string Picked;
        public bool BlockPicked;

        public TrackersForm(List<Row> rows)
        {
            Text = "AllScope – Trackers";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            KeyPreview = true;
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            int pad = Theme.S(22), W = Theme.S(760);
            int open = rows.Count(r => !r.Blocked);
            Controls.Add(new Label { Text = rows.Count == 0 ? "No trackers seen" : rows.Count == 1 ? "1 tracking company" : rows.Count + " tracking companies", UseMnemonic = false, Font = Theme.Big, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, pad), BackColor = Theme.Panel });
            string intro = rows.Count == 0
                ? "None of your apps has talked to an advertising, marketing or analytics company so far. They show up here as soon as one does."
                : "Advertising, marketing and analytics companies your apps have sent data to since AllScope started" + (open < rows.Count ? " (" + (rows.Count - open) + " already blocked)" : "") + ". Block one to stop every app reaching it, or Show to see it on the map. Blocks can be undone on Blocks & Changes.";
            Controls.Add(new Label { Text = intro, UseMnemonic = false, Font = Theme.UiSmall, ForeColor = Theme.TextDim, Location = new Point(pad, pad + Theme.S(34)), Size = new Size(W - pad * 2, Theme.S(36)), BackColor = Theme.Panel });
            int top = pad + Theme.S(78);
            var list = new RowList(rows) { Location = new Point(pad, top), Width = W - pad * 2 };
            list.Height = Math.Min(Theme.S(460), Math.Max(Theme.S(60), list.ContentHeight));
            list.Picked += (key, block) => { Picked = key; BlockPicked = block; Close(); };
            Controls.Add(list);
            var done = new DarkButton("Close", true) { Size = new Size(Theme.S(96), Theme.S(34)) };
            done.Location = new Point(W - pad - done.Width, list.Bottom + Theme.S(14));
            done.Click += (o, e) => Close();
            Controls.Add(done);
            AcceptButton = done;
            ClientSize = new Size(W, done.Bottom + pad);
        }

        sealed class RowList : Control
        {
            readonly List<Row> _rows;
            readonly List<KeyValuePair<RectangleF, Action>> _hits = new List<KeyValuePair<RectangleF, Action>>();
            RectangleF _hover = RectangleF.Empty;
            float _scroll;
            public event Action<string, bool> Picked;
            float RowH { get { return Theme.F(58); } }
            public int ContentHeight { get { return (int)Math.Ceiling(Math.Max(1, _rows.Count) * RowH); } }

            public RowList(List<Row> rows)
            {
                _rows = rows;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                BackColor = Theme.Panel;
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                _scroll = Math.Max(0, Math.Min(Math.Max(0, ContentHeight - Height), _scroll - e.Delta / 120f * RowH));
                Invalidate(); base.OnMouseWheel(e);
            }
            protected override void OnMouseEnter(EventArgs e) { Focus(); base.OnMouseEnter(e); }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                var h = _hits.Where(k => k.Key.Contains(e.Location)).Select(k => k.Key).DefaultIfEmpty(RectangleF.Empty).Last();
                if (h != _hover) { _hover = h; Invalidate(); }
                Cursor = h.IsEmpty ? Cursors.Default : Cursors.Hand;
                base.OnMouseMove(e);
            }
            protected override void OnMouseLeave(EventArgs e) { _hover = RectangleF.Empty; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseClick(MouseEventArgs e)
            {
                for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].Key.Contains(e.Location)) { _hits[i].Value(); break; }
                base.OnMouseClick(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(BackColor);
                Theme.Quality(g);
                _hits.Clear();
                if (_rows.Count == 0) { g.DrawString("Nothing yet.", Theme.Ui, Theme.Brush(Theme.Good), new RectangleF(0, 0, Width, Height), Theme.CenterMid); return; }
                float y = -_scroll, rh = RowH;
                foreach (var r in _rows)
                {
                    if (y + rh < 0) { y += rh; continue; }
                    if (y > Height) break;
                    var row = new RectangleF(0, y + Theme.F(2), Width - Theme.F(8), rh - Theme.F(4));
                    Theme.FillRound(g, Theme.PanelAlt, row, Theme.F(8));
                    g.FillEllipse(Theme.Brush(r.Color), row.X + Theme.F(12), row.Y + Theme.F(14), Theme.F(9), Theme.F(9));
                    float x = row.X + Theme.F(30);
                    // buttons on the right
                    float bx = row.Right - Theme.F(10);
                    string key = r.GroupKey;
                    if (r.Blocked)
                    {
                        float bw = Theme.W(g, "Blocked", Theme.UiSmallBold) + Theme.F(20);
                        var br = new RectangleF(bx - bw, row.Y + (row.Height - Theme.F(28)) / 2, bw, Theme.F(28));
                        Theme.FillRound(g, Theme.A(Theme.Good, 34), br, Theme.F(14));
                        g.DrawString("Blocked", Theme.UiSmallBold, Theme.Brush(Theme.Good), br, Theme.CenterMid);
                        bx = br.X - Theme.F(8);
                    }
                    else
                    {
                        float bw = Theme.W(g, "Block", Theme.UiSmallBold) + Theme.F(28);
                        var br = new RectangleF(bx - bw, row.Y + (row.Height - Theme.F(28)) / 2, bw, Theme.F(28));
                        bool h = _hover == br;
                        Theme.FillRound(g, Theme.A(Theme.Bad, h ? 70 : 40), br, Theme.F(14));
                        g.DrawString("Block", Theme.UiSmallBold, Theme.Brush(Theme.Text), br, Theme.CenterMid);
                        _hits.Add(new KeyValuePair<RectangleF, Action>(br, () => { var p = Picked; if (p != null) p(key, true); }));
                        bx = br.X - Theme.F(8);
                    }
                    {
                        float bw = Theme.W(g, "Show", Theme.UiSmallBold) + Theme.F(28);
                        var br = new RectangleF(bx - bw, row.Y + (row.Height - Theme.F(28)) / 2, bw, Theme.F(28));
                        bool h = _hover == br;
                        Theme.DrawRound(g, Theme.A(Theme.Accent, h ? 220 : 140), 1f, br, Theme.F(14));
                        g.DrawString("Show", Theme.UiSmallBold, Theme.Brush(Theme.Accent), br, Theme.CenterMid);
                        _hits.Add(new KeyValuePair<RectangleF, Action>(br, () => { var p = Picked; if (p != null) p(key, false); }));
                        bx = br.X - Theme.F(14);
                    }
                    // amount
                    string amt = Theme.Bytes(r.Sent) + " sent";
                    float aw = Theme.W(g, amt, Theme.UiSmallBold) + Theme.F(4);
                    g.DrawString(amt, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(bx - aw, row.Y, aw, row.Height), Theme.RightMid);
                    bx -= aw + Theme.F(14);
                    // name, kind, apps
                    float nw = bx - x;
                    g.DrawString(r.Company, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(x, row.Y + Theme.F(7), nw, Theme.F(20)), Theme.Left);
                    string kind = r.Kind.ToUpperInvariant();
                    float kw = Theme.W(g, kind, Theme.Label) + Theme.F(12);
                    var kr = new RectangleF(x, row.Y + Theme.F(30), kw, Theme.F(16));
                    Theme.FillRound(g, Theme.A(r.Color, 40), kr, Theme.F(8));
                    g.DrawString(kind, Theme.Label, Theme.Brush(r.Color), kr, Theme.CenterMid);
                    string apps = "used by " + string.Join(", ", r.Apps.Take(3)) + (r.Apps.Count > 3 ? " and " + (r.Apps.Count - 3) + " more" : "");
                    g.DrawString(apps, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(kr.Right + Theme.F(8), kr.Y - Theme.F(1), bx - kr.Right - Theme.F(8), Theme.F(18)), Theme.Left);
                    y += rh;
                }
                if (ContentHeight > Height)
                {
                    float th = Math.Max(Theme.F(24), Height * (float)Height / ContentHeight), ty = (Height - th) * (_scroll / (ContentHeight - Height));
                    Theme.FillRound(g, Theme.A(Theme.TextFaint, 90), new RectangleF(Width - Theme.F(4), ty, Theme.F(4), th), Theme.F(2));
                }
            }
        }
    }
}
