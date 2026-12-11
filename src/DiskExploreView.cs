using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Explore Drive: every folder by size, a map of the drive where each box is a file, and what kinds of files fill it.</summary>
    internal sealed class DiskExplorer : Control
    {
        public readonly Crumbs Path = new Crumbs { Dock = DockStyle.Top };
        public readonly SpaceDetails Details = new SpaceDetails { Dock = DockStyle.Top };
        public readonly DirList List = new DirList { Dock = DockStyle.Fill };
        public readonly KindLegend Legend = new KindLegend { Dock = DockStyle.Right };
        public readonly Treemap Map = new Treemap { Dock = DockStyle.Bottom };
        readonly Panel _middle = new Panel { Dock = DockStyle.Fill };
        readonly Panel _gap = new Panel { Dock = DockStyle.Bottom };
        readonly Label _empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };

        DirScan.Result _res;
        public DirScan.Result Result { get { return _res; } }

        /// <summary>Delete asked for (the main window confirms and does it).</summary>
        public event Action<DirNode> DeleteAsked;
        /// <summary>A hint's button ("Open Disk Cleanup" etc.).</summary>
        public event Action<string> ActionAsked;

        public DiskExplorer()
        {
            BackColor = Theme.Panel;
            _empty.BackColor = Theme.Panel; _empty.ForeColor = Theme.TextDim; _empty.Font = Theme.Ui;
            _empty.Text = "Pick a drive and press Scan to see every folder and file on it, biggest first, with a map of what fills it.";
            _gap.Height = Theme.S(8); _gap.BackColor = Theme.Panel;
            Legend.Width = Theme.S(290);
            _middle.Controls.Add(List);
            _middle.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Theme.S(10), BackColor = Theme.Panel });
            _middle.Controls.Add(Legend);
            Controls.Add(_middle);
            Controls.Add(_gap);
            Controls.Add(Map);
            Controls.Add(Details);
            Controls.Add(Path);
            Controls.Add(_empty);
            _empty.BringToFront();

            List.SelectedChanged += n => { Map.Selected = n; Details.Show(n); };
            List.Activated += n => { if (n != null && n.IsDir) Zoom(n); };
            Map.SelectedChanged += n => { List.Select(n, true); Details.Show(n); };
            Map.Activated += n => { if (n != null && n.IsDir) Zoom(n); };
            Path.Picked += n => Zoom(n);
            Legend.Picked += k => { Map.Highlight = k; };
            List.MenuAsked += (n, p) => Menu(n, List, p);
            Map.MenuAsked += (n, p) => Menu(n, Map, p);
            Details.DeleteClicked += n => { var h = DeleteAsked; if (h != null && n != null) h(n); };
            Details.ShowClicked += n => ShowInExplorer(n);
            Details.ActionClicked += a => { var h = ActionAsked; if (h != null) h(a); };
            List.KeyDown += (o, e) => { if (e.KeyCode == Keys.Delete && List.Selected != null && SpaceHints.CanDelete(List.Selected)) { var h = DeleteAsked; if (h != null) h(List.Selected); } };
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Map.Height = Math.Max(Theme.S(160), (int)((Height - Path.Height - Details.Height) * 0.46));
        }

        public void SetResult(DirScan.Result r)
        {
            _res = r;
            _empty.Visible = r == null;
            List.SetRoot(r != null ? r.Root : null);
            Legend.Set(r);
            Map.Highlight = null;
            Zoom(r != null ? r.Root : null);
            List.Select(r != null ? r.Root : null, true);
            Map.Selected = r != null ? r.Root : null;
            Details.Show(r != null ? r.Root : null);
        }

        public void SetEmptyText(string t) { _empty.Text = t; }

        public void Zoom(DirNode n)
        {
            Map.Root = n;
            Path.Set(n);
            if (n != null && List.Selected == null) List.Select(n, true);
        }

        /// <summary>After a delete or anything else that changed the sizes.</summary>
        public void Changed()
        {
            List.Rebuild();
            Legend.Set(_res);
            Map.Relayout();
            Details.Show(List.Selected);
            Path.Invalidate();
        }

        static void ShowInExplorer(DirNode n)
        {
            if (n == null) return;
            string p = n.FullPath;
            if (n.IsGroup || n.IsDir) UserShell.Open(p); else UserShell.ShowInFolder(p);
        }

        void Menu(DirNode n, Control at, Point p)
        {
            if (n == null) return;
            var m = DarkMenus.New();
            m.Items.Add(DarkMenus.Item(n.IsDir || n.IsGroup ? "Open in Explorer" : "Show in Explorer", () => ShowInExplorer(n)));
            if (n.IsDir && Map.Root != n) m.Items.Add(DarkMenus.Item("Zoom the Map In Here", () => Zoom(n)));
            if (Map.Root != null && Map.Root.Parent != null) m.Items.Add(DarkMenus.Item("Zoom Out", () => Zoom(Map.Root.Parent)));
            m.Items.Add(DarkMenus.Item("Copy the Path", () => { try { Clipboard.SetText(n.FullPath); } catch { } }));
            m.Items.Add(new ToolStripSeparator());
            if (SpaceHints.CanDelete(n)) m.Items.Add(DarkMenus.Item("Delete (to the Recycle Bin)…", () => { var h = DeleteAsked; if (h != null) h(n); }));
            else { var it = DarkMenus.Item("Can't Delete This Here", null); it.Enabled = false; m.Items.Add(it); }
            m.Show(at, p);
        }
    }

    // ------------------------------------------------------------------------------------------------ path

    /// <summary>Where the map is: C:\ › Users › Player. Click a part to go back up.</summary>
    internal sealed class Crumbs : Control
    {
        readonly List<KeyValuePair<RectangleF, DirNode>> _hits = new List<KeyValuePair<RectangleF, DirNode>>();
        DirNode _at;
        int _hover = -1;
        public event Action<DirNode> Picked;

        public Crumbs()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel; Height = Theme.S(34);
        }

        public void Set(DirNode n) { _at = n; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            _hits.Clear();
            if (_at == null) return;
            var chain = new List<DirNode>();
            for (var n = _at; n != null; n = n.Parent) chain.Insert(0, n);
            float x = Theme.F(2), cy = Height / 2f;
            // keep the end visible: drop parts from the front while it's too long
            Func<DirNode, string> label = n => n.Parent == null ? n.Name.TrimEnd('\\') : n.Name;
            int from = 0;
            float total = chain.Sum(n => g.MeasureString(label(n), Theme.UiBold).Width + Theme.F(26));
            while (from < chain.Count - 1 && total > Width - Theme.F(40)) { total -= g.MeasureString(label(chain[from]), Theme.UiBold).Width + Theme.F(26); from++; }
            if (from > 0) { g.DrawString("…", Theme.UiBold, Theme.Brush(Theme.TextFaint), x, cy - Theme.UiBold.Height / 2f); x += Theme.F(18); }
            for (int i = from; i < chain.Count; i++)
            {
                var n = chain[i];
                string t = label(n);
                var sz = g.MeasureString(t, Theme.UiBold);
                var r = new RectangleF(x, cy - Theme.F(13), sz.Width + Theme.F(10), Theme.F(26));
                bool last = i == chain.Count - 1;
                if (!last && _hits.Count == _hover) Theme.FillRound(g, Theme.PanelHover, r, Theme.F(6));
                if (!last) _hits.Add(new KeyValuePair<RectangleF, DirNode>(r, n));
                g.DrawString(t, Theme.UiBold, Theme.Brush(last ? Theme.Text : Theme.TextDim), r, Theme.CenterMid);
                x = r.Right + Theme.F(2);
                if (!last) { Theme.Chevron(g, Theme.TextFaint, x + Theme.F(6), cy, Theme.F(9)); x += Theme.F(14); }
            }
            string size = Theme.Bytes(_at.Size);
            g.DrawString(size, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x + Theme.F(8), 0, Width, Height), Theme.LeftMid);
        }

        int Hit(Point p) { for (int i = 0; i < _hits.Count; i++) if (_hits[i].Key.Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e) { int h = Hit(e.Location); if (h >= 0 && Picked != null) Picked(_hits[h].Value); base.OnMouseClick(e); }
    }

    // ------------------------------------------------------------------------------------------------ details of what's selected

    internal sealed class SpaceDetails : Control
    {
        readonly Label _head = new Label { AutoSize = false, UseMnemonic = false, AutoEllipsis = true };
        readonly Label _hint = new Label { AutoSize = false, UseMnemonic = false };
        readonly FlatButton _show = new FlatButton("Show in Explorer");
        readonly FlatButton _act = new FlatButton("…");
        readonly FlatButton _del = new FlatButton("Delete…");
        DirNode _n;
        string _action;
        readonly bool[] _shown = new bool[3];   // show, action, delete (Visible reads false while the tab is hidden)
        public event Action<DirNode> DeleteClicked, ShowClicked;
        public event Action<string> ActionClicked;

        public SpaceDetails()
        {
            BackColor = Theme.Panel;
            _head.Font = Theme.UiBold; _head.ForeColor = Theme.Text; _head.BackColor = Theme.Panel;
            _hint.Font = Theme.UiSmall; _hint.ForeColor = Theme.TextDim; _hint.BackColor = Theme.Panel;
            foreach (var b in new[] { _show, _act, _del }) { b.BackColor = Theme.Panel; b.Height = Theme.S(30); Controls.Add(b); }
            _show.Click += (o, e) => { if (_n != null && ShowClicked != null) ShowClicked(_n); };
            _del.Click += (o, e) => { if (_n != null && DeleteClicked != null) DeleteClicked(_n); };
            _act.Click += (o, e) => { if (_action != null && ActionClicked != null) ActionClicked(_action); };
            Controls.Add(_head); Controls.Add(_hint);
            Height = Theme.S(58);
            Show(null);
        }

        public void Show(DirNode n)
        {
            _n = n;
            if (n == null) { _head.Text = ""; _hint.Text = ""; _shown[0] = _shown[1] = _shown[2] = false; _show.Visible = _act.Visible = _del.Visible = false; return; }
            string what = n.IsGroup ? n.Name : n.Name;
            var parts = new List<string> { Theme.Bytes(n.Size) };
            if (n.IsDir) parts.Add(n.Files.ToString("N0") + (n.Files == 1 ? " file" : " files"));
            if (n.Parent != null && n.Parent.Size > 0) parts.Add(((double)n.Size / n.Parent.Size * 100).ToString(n.Size * 1000 < n.Parent.Size ? "0.0" : "0") + "% of " + (n.Parent.Parent == null ? n.Parent.Name.TrimEnd('\\') : n.Parent.Name));
            if (n.Modified > DateTime.MinValue && !(n.IsGroup && n.Kind == FileKind.Unlisted)) parts.Add("changed " + Ago(n.Modified));
            if (n.Denied) parts.Add("Windows wouldn't let AllScope look inside");
            _head.Text = what + "  ·  " + string.Join("  ·  ", parts);
            var h = SpaceHints.For(n);
            _hint.Text = h != null ? h.Text : n.IsGroup && n.Kind == FileKind.Small ? "All the files under 1 MB in this folder, added together." : n.IsDir ? "" : FileKinds.Name(n.Kind) + ".";
            _action = h != null ? h.ActionTarget : null;
            _shown[1] = h != null && h.Action != null;
            if (_shown[1]) _act.Text = h.Action;
            _shown[0] = !(n.IsGroup && n.Kind == FileKind.Unlisted);
            _show.Text = n.IsDir || n.IsGroup ? "Open in Explorer" : "Show in Explorer";
            _shown[2] = SpaceHints.CanDelete(n);
            _show.Visible = _shown[0]; _act.Visible = _shown[1]; _del.Visible = _shown[2];
            Relayout();
        }

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalDays < 1) return "today";
            if (d.TotalDays < 2) return "yesterday";
            if (d.TotalDays < 60) return (int)d.TotalDays + " days ago";
            if (d.TotalDays < 730) return (int)(d.TotalDays / 30.4) + " months ago";
            return (int)(d.TotalDays / 365.25) + " years ago";
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }

        void Relayout()
        {
            int x = Width;
            var order = new[] { _del, _act, _show };
            var on = new[] { _shown[2], _shown[1], _shown[0] };
            for (int i = 0; i < order.Length; i++)
            {
                var b = order[i];
                if (!on[i]) continue;
                b.Width = Math.Max(Theme.S(80), b.PreferredWidth());
                x -= b.Width;
                b.Location = new Point(x, (Height - b.Height) / 2 - Theme.S(2));
                x -= Theme.S(8);
            }
            int w = Math.Max(Theme.S(100), x - Theme.S(12));
            _head.Bounds = new Rectangle(Theme.S(2), Theme.S(4), w, Theme.UiBold.Height + Theme.S(4));
            _hint.Bounds = new Rectangle(Theme.S(2), _head.Bottom + Theme.S(1), w, Height - _head.Bottom - Theme.S(4));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.DrawLine(Theme.Pen(Theme.Border, 1), 0, Height - 1, Width, Height - 1);
        }
    }

    // ------------------------------------------------------------------------------------------------ the folder list

    /// <summary>Every folder and file by size, opened like a tree; the bar is its share of the folder it's in.</summary>
    internal sealed class DirList : Control
    {
        DirNode _root;
        readonly HashSet<DirNode> _open = new HashSet<DirNode>();
        List<DirNode> _rows = new List<DirNode>();
        int _top, _sel = -1, _hover = -1;
        bool _dragThumb; int _dragY0, _dragTop0;
        public event Action<DirNode> SelectedChanged, Activated;
        public event Action<DirNode, Point> MenuAsked;

        public DirList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Panel; TabStop = true;
        }

        int RowH { get { return Theme.S(26); } }
        int HeadH { get { return Theme.S(24); } }
        int VisRows { get { return Math.Max(1, (Height - HeadH) / RowH); } }
        public DirNode Selected { get { return _sel >= 0 && _sel < _rows.Count ? _rows[_sel] : null; } }

        public void SetRoot(DirNode r)
        {
            _root = r; _open.Clear(); _top = 0; _sel = -1;
            if (r != null) _open.Add(r);
            Rebuild();
        }

        public void Rebuild()
        {
            var sel = Selected;
            _rows = new List<DirNode>();
            if (_root != null) Add(_root);
            _sel = sel != null ? _rows.IndexOf(sel) : -1;
            Clamp();
            Invalidate();
        }

        void Add(DirNode n)
        {
            _rows.Add(n);
            if (n.IsDir && _open.Contains(n)) foreach (var k in n.Kids) Add(k);
        }

        void Clamp() { _top = Math.Max(0, Math.Min(_top, _rows.Count - VisRows)); }

        void EnsureVisible()
        {
            if (_sel < 0) { Clamp(); return; }
            if (_sel < _top || _sel >= _top + VisRows) _top = _sel - VisRows / 3;
            Clamp();
        }

        /// <summary>Selects <paramref name="n"/>, opening the folders above it, and scrolls to it.</summary>
        public void Select(DirNode n, bool quiet)
        {
            if (n == null) { _sel = -1; Invalidate(); return; }
            bool rebuilt = false;
            for (var a = n.Parent; a != null; a = a.Parent) if (_open.Add(a)) rebuilt = true;
            if (rebuilt) Rebuild();
            int i = _rows.IndexOf(n);
            if (i < 0) return;
            _sel = i;
            EnsureVisible();
            Invalidate();
            if (!quiet && SelectedChanged != null) SelectedChanged(n);
        }

        void Pick(int i)
        {
            if (i < 0 || i >= _rows.Count) return;
            _sel = i;
            if (_sel < _top) _top = _sel; else if (_sel >= _top + VisRows) _top = _sel - VisRows + 1;
            Clamp(); Invalidate();
            if (SelectedChanged != null) SelectedChanged(_rows[i]);
        }

        void Toggle(DirNode n)
        {
            if (n == null || !n.IsDir || n.Kids.Count == 0) return;
            if (!_open.Remove(n)) _open.Add(n);
            Rebuild();
        }

        // columns (from the right): modified, files, size, share bar
        int ColMod { get { return Theme.S(110); } }
        int ColFiles { get { return Theme.S(90); } }
        int ColSize { get { return Theme.S(90); } }
        int ColBar { get { return Theme.S(120); } }
        int ScrollW { get { return Theme.S(10); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            int w = Width - ScrollW - Theme.S(4);
            int xMod = w - ColMod, xFiles = xMod - ColFiles, xSize = xFiles - ColSize, xBar = xSize - ColBar - Theme.S(8);
            var head = Theme.TinyBold;
            Action<string, int, int, StringFormat> col = (t, x, cw, f) => g.DrawString(t, head, Theme.Brush(Theme.TextFaint), new RectangleF(x, 0, cw, HeadH), f);
            col("NAME", Theme.S(6), xBar, Theme.LeftMid);
            col("SHARE", xBar, ColBar, Theme.LeftMid);
            col("SIZE", xSize, ColSize - Theme.S(8), Theme.RightMid);
            col("FILES", xFiles, ColFiles - Theme.S(8), Theme.RightMid);
            col("CHANGED", xMod, ColMod - Theme.S(4), Theme.RightMid);
            g.DrawLine(Theme.Pen(Theme.Border, 1), 0, HeadH - 1, w, HeadH - 1);
            if (_root == null) return;
            int vis = VisRows;
            for (int r = 0; r <= vis && _top + r < _rows.Count; r++)
            {
                int i = _top + r;
                var n = _rows[i];
                int y = HeadH + r * RowH;
                var row = new Rectangle(0, y, w, RowH);
                if (i == _sel) Theme.FillRound(g, Focused ? Theme.Mix(Theme.Panel, Theme.Accent, 0.22f) : Theme.Mix(Theme.Panel, Theme.Accent, 0.12f), row, Theme.F(5));
                else if (i == _hover) Theme.FillRound(g, Theme.PanelHover, row, Theme.F(5));
                int depth = n.Depth;
                float x = Theme.S(6) + depth * Theme.S(16);
                float cy = y + RowH / 2f;
                if (n.IsDir && n.Kids.Count > 0)
                {
                    bool open = _open.Contains(n);
                    var pen = Theme.Pen(Theme.TextDim, Math.Max(1.2f, Theme.F(1.4f)));
                    float s = Theme.F(4);
                    if (open) g.DrawLines(pen, new[] { new PointF(x + Theme.F(2), cy - s / 2), new PointF(x + Theme.F(2) + s, cy + s / 2), new PointF(x + Theme.F(2) + 2 * s, cy - s / 2) });
                    else g.DrawLines(pen, new[] { new PointF(x + Theme.F(4), cy - s), new PointF(x + Theme.F(4) + s, cy), new PointF(x + Theme.F(4), cy + s) });
                }
                x += Theme.S(16);
                // swatch: the kind of file (for a folder, what most of it is)
                var sw = new RectangleF(x, cy - Theme.F(5), Theme.F(10), Theme.F(10));
                if (n.IsDir) Theme.DrawRound(g, FileKinds.Color(n.Kind), Math.Max(1.2f, Theme.F(1.5f)), sw, Theme.F(2));
                else Theme.FillRound(g, FileKinds.Color(n.Kind), sw, Theme.F(2));
                x += Theme.S(16);
                string name = n.Parent == null ? n.Name.TrimEnd('\\') + "  (everything)" : n.Name;
                var nf = n.IsDir ? Theme.UiBold : n.IsGroup ? Theme.Ui : Theme.Ui;
                var nc = n.IsGroup ? Theme.TextDim : Theme.Text;
                g.DrawString(name, nf, Theme.Brush(nc), new RectangleF(x, y, Math.Max(0, xBar - x - Theme.S(8)), RowH), Theme.LeftMid);
                // share of the folder it's in
                double share = n.Parent != null && n.Parent.Size > 0 ? (double)n.Size / n.Parent.Size : 1;
                var bar = new RectangleF(xBar, cy - Theme.F(4), ColBar - Theme.S(44), Theme.F(8));
                Theme.FillRound(g, Theme.Field, bar, bar.Height / 2);
                if (bar.Width * share >= 1) Theme.FillRound(g, Theme.A(FileKinds.Color(n.Kind), 230), new RectangleF(bar.X, bar.Y, (float)(bar.Width * share), bar.Height), bar.Height / 2);
                g.DrawString((share * 100).ToString(share < 0.1 ? "0.0" : "0") + "%", Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(bar.Right + Theme.S(4), y, Theme.S(40), RowH), Theme.LeftMid);
                g.DrawString(Theme.Bytes(n.Size), Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(xSize, y, ColSize - Theme.S(8), RowH), Theme.RightMid);
                string files = (n.IsDir || n.IsGroup) && n.Files > 0 ? n.Files.ToString("N0") : "";
                g.DrawString(files, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(xFiles, y, ColFiles - Theme.S(8), RowH), Theme.RightMid);
                string mod = n.Modified > DateTime.MinValue && !(n.IsGroup && n.Kind == FileKind.Unlisted) ? n.Modified.ToString("MMM d, yyyy") : "";
                g.DrawString(mod, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(xMod, y, ColMod - Theme.S(4), RowH), Theme.RightMid);
            }
            // scrollbar
            if (_rows.Count > vis)
            {
                var track = Track();
                var thumb = Thumb(track);
                Theme.FillRound(g, Theme.A(Theme.Text, _dragThumb ? 110 : 60), thumb, thumb.Width / 2);
            }
        }

        RectangleF Track() { return new RectangleF(Width - ScrollW + Theme.F(2), HeadH + Theme.F(2), ScrollW - Theme.F(4), Height - HeadH - Theme.F(4)); }
        RectangleF Thumb(RectangleF track)
        {
            float frac = Math.Min(1f, VisRows / (float)Math.Max(1, _rows.Count));
            float h = Math.Max(Theme.F(28), track.Height * frac);
            float y = track.Y + (track.Height - h) * (_rows.Count <= VisRows ? 0 : _top / (float)(_rows.Count - VisRows));
            return new RectangleF(track.X, y, track.Width, h);
        }

        int RowAt(Point p) { if (p.Y < HeadH || p.X > Width - ScrollW) return -1; int i = _top + (p.Y - HeadH) / RowH; return i < _rows.Count ? i : -1; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.X > Width - ScrollW && _rows.Count > VisRows)
            {
                var th = Thumb(Track());
                if (th.Contains(e.Location)) { _dragThumb = true; _dragY0 = e.Y; _dragTop0 = _top; }
                else { _top += e.Y < th.Y ? -VisRows : VisRows; Clamp(); Invalidate(); }
                return;
            }
            int i = RowAt(e.Location);
            if (i < 0) return;
            var n = _rows[i];
            float arrowX = Theme.S(6) + n.Depth * Theme.S(16);
            if (e.Button == MouseButtons.Left && n.IsDir && e.X >= arrowX - Theme.S(4) && e.X <= arrowX + Theme.S(18)) { Toggle(n); return; }
            Pick(i);
            if (e.Button == MouseButtons.Right && MenuAsked != null) MenuAsked(n, e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragThumb)
            {
                var tr = Track(); var th = Thumb(tr);
                float span = tr.Height - th.Height;
                if (span > 0) { _top = _dragTop0 + (int)Math.Round((e.Y - _dragY0) / span * (_rows.Count - VisRows)); Clamp(); Invalidate(); }
                return;
            }
            int h = RowAt(e.Location);
            if (h != _hover) { _hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { if (_dragThumb) { _dragThumb = false; Invalidate(); } base.OnMouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int i = RowAt(e.Location);
            if (i >= 0 && e.Button == MouseButtons.Left) { var n = _rows[i]; Toggle(n); if (Activated != null && n.IsDir) Activated(n); }
            base.OnMouseDoubleClick(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e) { _top -= Math.Sign(e.Delta) * 3; Clamp(); Invalidate(); base.OnMouseWheel(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnResize(EventArgs e) { EnsureVisible(); base.OnResize(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || k == Keys.PageUp || k == Keys.PageDown || k == Keys.Home || k == Keys.End || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var n = Selected;
            switch (e.KeyCode)
            {
                case Keys.Up: Pick(Math.Max(0, _sel - 1)); break;
                case Keys.Down: Pick(Math.Min(_rows.Count - 1, _sel + 1)); break;
                case Keys.PageUp: Pick(Math.Max(0, _sel - VisRows)); break;
                case Keys.PageDown: Pick(Math.Min(_rows.Count - 1, _sel + VisRows)); break;
                case Keys.Home: Pick(0); break;
                case Keys.End: Pick(_rows.Count - 1); break;
                case Keys.Right: if (n != null && n.IsDir && !_open.Contains(n)) Toggle(n); else Pick(Math.Min(_rows.Count - 1, _sel + 1)); break;
                case Keys.Left: if (n != null && n.IsDir && _open.Contains(n) && n.Parent != null) Toggle(n); else if (n != null && n.Parent != null) Pick(_rows.IndexOf(n.Parent)); break;
                case Keys.Enter: if (n != null && n.IsDir && Activated != null) Activated(n); break;
                case Keys.Apps: if (n != null && MenuAsked != null) MenuAsked(n, new Point(Theme.S(40), HeadH + (_sel - _top + 1) * RowH)); break;
            }
            base.OnKeyDown(e);
        }
    }

    // ------------------------------------------------------------------------------------------------ kinds of files

    internal sealed class KindLegend : Control
    {
        DirScan.Result _res;
        readonly List<KeyValuePair<RectangleF, FileKind>> _hits = new List<KeyValuePair<RectangleF, FileKind>>();
        FileKind? _sel;
        int _hover = -1;
        public event Action<FileKind?> Picked;

        public KindLegend()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        public void Set(DirScan.Result r) { _res = r; _sel = null; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            _hits.Clear();
            g.DrawString("WHAT FILLS IT", Theme.TinyBold, Theme.Brush(Theme.TextFaint), new RectangleF(Theme.F(10), 0, Width, Theme.F(24)), Theme.LeftMid);
            if (_res == null) return;
            long total = Math.Max(1, _res.KindBytes.Sum());
            float y = Theme.F(26), rh = Theme.F(30);
            var kinds = FileKinds.Shown.Where(k => _res.KindBytes[(int)k] > 0).OrderByDescending(k => _res.KindBytes[(int)k]).ToList();
            foreach (var k in kinds)
            {
                if (y + rh > Height) break;
                long b = _res.KindBytes[(int)k];
                var r = new RectangleF(0, y, Width - 1, rh - Theme.F(2));
                bool sel = _sel == k;
                if (sel) Theme.FillRound(g, Theme.Mix(Theme.Panel, Theme.Accent, 0.18f), r, Theme.F(6));
                else if (_hits.Count == _hover) Theme.FillRound(g, Theme.PanelHover, r, Theme.F(6));
                _hits.Add(new KeyValuePair<RectangleF, FileKind>(r, k));
                bool dim = _sel != null && !sel;
                var col = FileKinds.Color(k);
                Theme.FillRound(g, dim ? Theme.A(col, 80) : col, new RectangleF(r.X + Theme.F(10), r.Y + Theme.F(7), Theme.F(12), Theme.F(12)), Theme.F(3));
                g.DrawString(FileKinds.Name(k), Theme.UiSmall, Theme.Brush(dim ? Theme.TextFaint : Theme.Text), new RectangleF(r.X + Theme.F(30), r.Y + Theme.F(2), r.Width - Theme.F(110), Theme.F(18)), Theme.Left);
                g.DrawString(Theme.Bytes(b), Theme.UiSmallBold, Theme.Brush(dim ? Theme.TextFaint : Theme.Text), new RectangleF(r.X, r.Y + Theme.F(2), r.Width - Theme.F(8), Theme.F(18)), Theme.Right);
                var bar = new RectangleF(r.X + Theme.F(30), r.Bottom - Theme.F(7), r.Width - Theme.F(38), Theme.F(3));
                Theme.FillRound(g, Theme.Field, bar, bar.Height / 2);
                float fw = (float)(bar.Width * b / (double)total);
                if (fw >= 1) Theme.FillRound(g, dim ? Theme.A(col, 80) : col, new RectangleF(bar.X, bar.Y, fw, bar.Height), bar.Height / 2);
                y += rh;
            }
            if (y + Theme.F(40) < Height)
                g.DrawString(_sel == null ? "Click a kind to light it up on the map." : "Click it again to show everything.", Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(Theme.F(10), y + Theme.F(6), Width - Theme.F(20), Theme.F(40)));
        }

        int Hit(Point p) { for (int i = 0; i < _hits.Count; i++) if (_hits[i].Key.Contains(p)) return i; return -1; }
        protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h >= 0) { var k = _hits[h].Value; _sel = _sel == k ? (FileKind?)null : k; Invalidate(); if (Picked != null) Picked(_sel); }
            base.OnMouseClick(e);
        }
    }

    // ------------------------------------------------------------------------------------------------ the map

    /// <summary>
    /// A treemap: every file is a box sized by how much space it takes, nested inside boxes for its folders, shaded as
    /// cushions so the folders stand out (van Wijk and van de Wetering's cushion treemaps).
    /// </summary>
    internal sealed class Treemap : Control
    {
        DirNode _root, _sel, _hoverNode;
        FileKind? _hl;
        Bitmap _bmp;
        bool _dirty = true;
        Point _mouse;
        public event Action<DirNode> SelectedChanged, Activated;
        public event Action<DirNode, Point> MenuAsked;

        const double H0 = 0.40, F = 0.80, Ambient = 0.30, Diffuse = 0.80;
        static readonly double Lx, Ly, Lz;
        static Treemap() { double lx = -1, ly = -1, lz = 10, len = Math.Sqrt(lx * lx + ly * ly + lz * lz); Lx = lx / len; Ly = ly / len; Lz = lz / len; }

        public Treemap()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Panel;
        }

        public DirNode Root { get { return _root; } set { _root = value; _dirty = true; Invalidate(); } }
        public DirNode Selected { get { return _sel; } set { _sel = value; Invalidate(); } }
        public FileKind? Highlight { get { return _hl; } set { _hl = value; _dirty = true; Invalidate(); } }
        public void Relayout() { _dirty = true; Invalidate(); }

        protected override void OnResize(EventArgs e) { _dirty = true; base.OnResize(e); }

        protected override void Dispose(bool disposing) { if (disposing && _bmp != null) { _bmp.Dispose(); _bmp = null; } base.Dispose(disposing); }

        Rectangle MapRect { get { return new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (_root == null || _root.Size <= 0) return;
            if (_dirty || _bmp == null || _bmp.Width != MapRect.Width || _bmp.Height != MapRect.Height) Render();
            g.DrawImageUnscaled(_bmp, MapRect.Location);
            Theme.Quality(g);
            if (_sel != null && _sel.IsUnder(_root) && _sel.Box.Width > 0)
            {
                var b = _sel.Box;
                g.DrawRectangle(new Pen(Color.FromArgb(230, 255, 255, 255), Math.Max(2f, Theme.F(2))), b.X + 1, b.Y + 1, Math.Max(1, b.Width - 2), Math.Max(1, b.Height - 2));
                g.DrawRectangle(new Pen(Color.FromArgb(160, 0, 0, 0), 1f), b.X, b.Y, b.Width, b.Height);
            }
            if (_hoverNode != null) Tip(g, _hoverNode);
        }

        void Tip(Graphics g, DirNode n)
        {
            string a = n.Parent == null ? n.Name : n.Name;
            string b = Theme.Bytes(n.Size) + (n.IsDir ? "  ·  " + n.Files.ToString("N0") + " files" : "") + "  ·  " + FileKinds.Name(n.Kind);
            string c = n.IsGroup ? (n.Parent != null ? n.Parent.FullPath : "") : n.FullPath;
            var f1 = Theme.UiSmallBold; var f2 = Theme.UiSmall;
            float w = Math.Max(g.MeasureString(a, f1).Width, Math.Max(g.MeasureString(b, f2).Width, g.MeasureString(c, f2).Width)) + Theme.F(20);
            w = Math.Min(w, Width - Theme.F(10));
            float h = Theme.F(8) + f1.Height + f2.Height * 2 + Theme.F(8);
            float x = _mouse.X + Theme.F(16), y = _mouse.Y + Theme.F(18);
            if (x + w > Width) x = _mouse.X - w - Theme.F(8);
            if (y + h > Height) y = _mouse.Y - h - Theme.F(8);
            x = Math.Max(2, x); y = Math.Max(2, y);
            var r = new RectangleF(x, y, w, h);
            Theme.FillRound(g, Theme.A(Theme.Bg, 240), r, Theme.F(6));
            Theme.DrawRound(g, Theme.Border, 1f, r, Theme.F(6));
            g.DrawString(a, f1, Theme.Brush(Theme.Text), new RectangleF(x + Theme.F(10), y + Theme.F(6), w - Theme.F(20), f1.Height), Theme.Left);
            g.DrawString(b, f2, Theme.Brush(Theme.TextDim), new RectangleF(x + Theme.F(10), y + Theme.F(6) + f1.Height, w - Theme.F(20), f2.Height), Theme.Left);
            g.DrawString(c, f2, Theme.Brush(Theme.TextFaint), new RectangleF(x + Theme.F(10), y + Theme.F(6) + f1.Height + f2.Height, w - Theme.F(20), f2.Height), Theme.Left);
        }

        // ---- layout + cushions

        int[] _px; int _w, _h;

        void Render()
        {
            var mr = MapRect;
            if (_bmp == null || _bmp.Width != mr.Width || _bmp.Height != mr.Height) { if (_bmp != null) _bmp.Dispose(); _bmp = new Bitmap(mr.Width, mr.Height, PixelFormat.Format32bppArgb); }
            _w = mr.Width; _h = mr.Height;
            if (_px == null || _px.Length != _w * _h) _px = new int[_w * _h];
            int bg = Theme.Panel.ToArgb();
            for (int i = 0; i < _px.Length; i++) _px[i] = bg;
            Clear(_root);
            if (_root != null && _root.Size > 0) Lay(_root, new RectangleF(0, 0, _w, _h), new double[4], H0);
            var data = _bmp.LockBits(new Rectangle(0, 0, _w, _h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(_px, 0, data.Scan0, _px.Length); } finally { _bmp.UnlockBits(data); }
            _dirty = false;
        }

        static void Clear(DirNode n)
        {
            var stack = new Stack<DirNode>(); stack.Push(n);
            while (stack.Count > 0) { var x = stack.Pop(); if (x.Box.Width == 0 && x.Box.Height == 0 && x != n) continue; x.Box = RectangleF.Empty; if (x.IsDir) foreach (var k in x.Kids) stack.Push(k); }
        }

        void Lay(DirNode n, RectangleF r, double[] s, double h)
        {
            n.Box = r;
            var s2 = (double[])s.Clone();
            Ridge(r.Left, r.Right, h, ref s2[0], ref s2[2]);
            Ridge(r.Top, r.Bottom, h, ref s2[1], ref s2[3]);
            bool leaf = !n.IsDir || n.Kids.Count == 0 || r.Width < 3 || r.Height < 3;
            if (leaf) { Fill(r, s2, Shade(n)); return; }
            var kids = n.Kids.Where(k => k.Size > 0).ToList();
            if (kids.Count == 0) { Fill(r, s2, Shade(n)); return; }
            var rects = Squarify(kids.Select(k => (double)k.Size).ToList(), r);
            for (int i = 0; i < kids.Count; i++) Lay(kids[i], rects[i], s2, h * F);
        }

        Color Shade(DirNode n)
        {
            var c = FileKinds.Color(n.Kind);
            if (_hl != null && n.Kind != _hl.Value) c = Theme.Mix(Theme.Panel, c, 0.22f);
            return c;
        }

        static void Ridge(double x1, double x2, double h, ref double a, ref double b)
        {
            double w = x2 - x1;
            if (w <= 0) return;
            a += 4 * h * (x2 + x1) / w;
            b -= 4 * h / w;
        }

        void Fill(RectangleF r, double[] s, Color c)
        {
            int x0 = Math.Max(0, (int)Math.Round(r.Left)), x1 = Math.Min(_w, (int)Math.Round(r.Right));
            int y0 = Math.Max(0, (int)Math.Round(r.Top)), y1 = Math.Min(_h, (int)Math.Round(r.Bottom));
            if (x1 <= x0 || y1 <= y0) return;
            double cr = c.R, cg = c.G, cb = c.B;
            for (int y = y0; y < y1; y++)
            {
                double ny = -(2 * s[3] * (y + 0.5) + s[1]);
                int row = y * _w;
                for (int x = x0; x < x1; x++)
                {
                    double nx = -(2 * s[2] * (x + 0.5) + s[0]);
                    double cos = (nx * Lx + ny * Ly + Lz) / Math.Sqrt(nx * nx + ny * ny + 1);
                    double i = Ambient + Diffuse * Math.Max(0, cos);
                    int R = (int)Math.Min(255, cr * i), G = (int)Math.Min(255, cg * i), B = (int)Math.Min(255, cb * i);
                    _px[row + x] = unchecked((int)0xFF000000) | (R << 16) | (G << 8) | B;
                }
            }
        }

        /// <summary>Squarified layout (Bruls, Huizing, van Wijk): rows of boxes as close to square as possible.</summary>
        internal static RectangleF[] Squarify(List<double> sizes, RectangleF r)
        {
            int n = sizes.Count;
            var res = new RectangleF[n];
            double total = sizes.Sum();
            if (total <= 0) return res;
            double scale = r.Width * (double)r.Height / total;
            double x = r.X, y = r.Y, w = r.Width, h = r.Height;
            int i = 0;
            while (i < n)
            {
                double side = Math.Min(w, h);
                if (side <= 0) { for (; i < n; i++) res[i] = new RectangleF((float)x, (float)y, 0, 0); break; }
                int j = i;
                double sum = 0, worst = double.MaxValue;
                while (j < n)
                {
                    double a = sizes[j] * scale;
                    double ns = sum + a;
                    double max = sizes[i] * scale, min = a;   // sorted biggest first
                    double wr = Math.Max(side * side * max / (ns * ns), ns * ns / (side * side * min));
                    if (wr > worst) break;
                    worst = wr; sum = ns; j++;
                }
                double thick = sum / side;
                double pos = 0;
                for (int k = i; k < j; k++)
                {
                    double len = sizes[k] * scale / thick;
                    if (w >= h) res[k] = new RectangleF((float)x, (float)(y + pos), (float)thick, (float)len);
                    else res[k] = new RectangleF((float)(x + pos), (float)y, (float)len, (float)thick);
                    pos += len;
                }
                if (w >= h) { x += thick; w -= thick; } else { y += thick; h -= thick; }
                i = j;
            }
            return res;
        }

        // ---- picking

        DirNode At(Point p)
        {
            var n = _root;
            if (n == null || !n.Box.Contains(p)) return null;
            while (n.IsDir)
            {
                DirNode next = null;
                foreach (var k in n.Kids) if (k.Box.Width > 0 && k.Box.Contains(p)) { next = k; break; }
                if (next == null) break;
                n = next;
            }
            return n;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouse = e.Location;
            var n = At(e.Location);
            if (n != _hoverNode || n != null) { _hoverNode = n; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hoverNode = null; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            var n = At(e.Location);
            if (n != null)
            {
                _sel = n; Invalidate();
                if (SelectedChanged != null) SelectedChanged(n);
                if (e.Button == MouseButtons.Right && MenuAsked != null) MenuAsked(n, e.Location);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            var n = At(e.Location);
            // zoom into the folder the file is in (or the folder itself)
            var d = n == null ? null : n.IsDir ? n : n.Parent;
            if (d != null && d != _root && Activated != null) Activated(d);
            base.OnMouseDoubleClick(e);
        }
    }
}
