using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>A real Button (keeps DialogResult, AcceptButton, keyboard focus) painted like AllScope's flat buttons.</summary>
    internal class DarkButton : Button
    {
        bool _hover, _down;
        public bool Primary;
        public Color AccentColor = Theme.Accent;

        public DarkButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            Font = Theme.UiSmallBold;
            Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false;
        }

        public DarkButton(string text, bool primary = false) : this() { Text = text; Primary = primary; }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var sz = TextRenderer.MeasureText(Text ?? "", Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return new Size(sz.Width + Theme.S(28), Math.Max(Theme.S(30), sz.Height + Theme.S(12)));
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            Theme.Quality(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            bool hover = _hover && Enabled;
            Color fill = _down ? Theme.Border : hover ? Theme.PanelAlt : Theme.PanelHover;
            if (Primary && Enabled) fill = Theme.Mix(fill, AccentColor, hover ? 0.26f : 0.18f);
            if (!Enabled) fill = Theme.Mix(Theme.Panel, Theme.PanelHover, 0.5f);
            Theme.FillRound(g, fill, r, Theme.F(6));
            Color border = !Enabled ? Theme.Border : Primary ? Theme.A(AccentColor, 190) : hover ? Theme.A(Theme.TextFaint, 220) : Theme.Border;
            if (Focused && ShowFocusCues && Enabled) border = Theme.A(AccentColor, 230);
            Theme.DrawRound(g, border, 1f, r, Theme.F(6));
            Color tc = !Enabled ? Theme.TextFaint : Primary ? Theme.Text : Theme.Mix(Theme.TextDim, Theme.Text, hover ? 0.8f : 0.45f);
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), tc, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Applies AllScope's dark look to ordinary WinForms controls (used for the Connection and Memory dialogs).</summary>
    internal static class DarkUi
    {
        public static Color Field { get { return Theme.Field; } }
        public static Color FieldAlt { get { return Theme.FieldAlt; } }
        public static Color Selection { get { return Theme.Selection; } }

        static bool Light(Color c) { return c.A > 0 && c.GetBrightness() > 0.55f; }
        static bool Dark(Color c) { return c.GetBrightness() < 0.42f; }

        public static void Apply(Control root)
        {
            if (root == null) return;
            Style(root);
            foreach (Control c in root.Controls) Apply(c);
        }

        static void Style(Control c)
        {
            if (c is DarkButton || c is DarkListView) return;
            if (c is Form)
            {
                c.BackColor = Theme.Panel; c.ForeColor = Theme.Text;
                return;
            }
            var btn = c as Button;
            if (btn != null)
            {
                btn.FlatStyle = FlatStyle.Flat;
                btn.FlatAppearance.BorderColor = Theme.Border;
                btn.FlatAppearance.MouseOverBackColor = Theme.PanelAlt;
                btn.FlatAppearance.MouseDownBackColor = Theme.Border;
                btn.BackColor = Theme.PanelHover; btn.ForeColor = Theme.Text; btn.UseVisualStyleBackColor = false;
                return;
            }
            var grid = c as DataGridView;
            if (grid != null) { StyleGrid(grid); return; }
            var lv = c as ListView;
            if (lv != null) { lv.BackColor = Field; lv.ForeColor = Theme.Text; lv.BorderStyle = BorderStyle.None; return; }
            if (c is TextBoxBase || c is ListBox || c is NumericUpDown || c is DomainUpDown)
            {
                c.BackColor = Field; c.ForeColor = Theme.Text;
                var tb = c as TextBox; if (tb != null && tb.BorderStyle == BorderStyle.Fixed3D) tb.BorderStyle = BorderStyle.FixedSingle;
                var lb = c as ListBox; if (lb != null) lb.BorderStyle = BorderStyle.FixedSingle;
                var nu = c as NumericUpDown; if (nu != null) nu.BorderStyle = BorderStyle.FixedSingle;
                return;
            }
            var cb = c as ComboBox;
            if (cb != null) { cb.FlatStyle = FlatStyle.Flat; cb.BackColor = Field; cb.ForeColor = Theme.Text; return; }
            var chk = c as CheckBox;
            if (chk != null)
            {
                if (Dark(chk.ForeColor)) chk.ForeColor = Theme.Text;
                if (Light(chk.BackColor)) chk.BackColor = Color.Transparent;
                return;
            }
            var rb = c as RadioButton;
            if (rb != null) { if (Dark(rb.ForeColor)) rb.ForeColor = Theme.Text; return; }
            var link = c as LinkLabel;
            if (link != null) { link.LinkColor = Theme.Accent; link.ActiveLinkColor = Theme.Text; link.VisitedLinkColor = Theme.Accent; }
            var gb = c as GroupBox;
            if (gb != null) { gb.ForeColor = Theme.TextDim; gb.BackColor = Theme.Panel; return; }
            var l = c as Label;
            if (l != null)
            {
                if (Dark(l.ForeColor)) l.ForeColor = Theme.Text;
                if (Light(l.BackColor)) l.BackColor = Color.Transparent;
                return;
            }
            var sc = c as SplitContainer;
            if (sc != null) { sc.BackColor = Theme.Border; sc.Panel1.BackColor = Theme.Panel; sc.Panel2.BackColor = Theme.Panel; return; }
            if (c is Panel || c is TabPage || c is UserControl)
            {
                if (Light(c.BackColor) || c.BackColor == SystemColors.Control) c.BackColor = Theme.Panel;
                if (Dark(c.ForeColor)) c.ForeColor = Theme.Text;
            }
        }

        public static void StyleGrid(DataGridView g)
        {
            g.BackgroundColor = Field;
            g.BorderStyle = BorderStyle.None;
            g.GridColor = Theme.Border;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            g.ColumnHeadersDefaultCellStyle.BackColor = Theme.PanelAlt;
            g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextDim;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.PanelAlt;
            g.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.TextDim;
            g.ColumnHeadersDefaultCellStyle.Font = Theme.UiSmallBold;
            g.DefaultCellStyle.BackColor = Field;
            g.DefaultCellStyle.ForeColor = Theme.Text;
            g.DefaultCellStyle.SelectionBackColor = Selection;
            g.DefaultCellStyle.SelectionForeColor = Theme.Text;
            g.DefaultCellStyle.Font = Theme.Ui;
            g.AlternatingRowsDefaultCellStyle.BackColor = FieldAlt;
            g.AlternatingRowsDefaultCellStyle.ForeColor = Theme.Text;
            g.RowsDefaultCellStyle.BackColor = Field;
            g.RowHeadersDefaultCellStyle.BackColor = Theme.PanelAlt;
            g.RowHeadersDefaultCellStyle.ForeColor = Theme.TextDim;
            g.RowTemplate.Height = Theme.S(24);
        }

        /// <summary>A DataGridView set up as a read-only list in the dark style.</summary>
        public static DataGridView NewGrid()
        {
            var g = new DataGridView
            {
                ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = Theme.S(28)
            };
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(g, true, null);
            StyleGrid(g);
            return g;
        }

        /// <summary>Dark dialogs: the dark styling plus dark scrollbars.</summary>
        public static void PrepareDialog(Form f)
        {
            f.BackColor = Theme.Panel;
            f.ForeColor = Theme.Text;
            Apply(f);
            DarkScrollbars(f);
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);
        static bool _noTheme;

        /// <summary>
        /// Windows 10 1809+ draws scrollbars (and list headers) dark for windows using the "DarkMode_Explorer" theme.
        /// Applied to every control as its window is created, including ones added later. Harmless where unsupported.
        /// </summary>
        public static void DarkScrollbars(Control root)
        {
            if (root == null || _noTheme || Theme.IsLight) return;   // light themes keep Windows' normal scrollbars
            Hook(root);
        }

        static void Hook(Control c)
        {
            if (c.IsHandleCreated) ApplyTheme(c); else c.HandleCreated += (s, e) => ApplyTheme((Control)s);
            c.ControlAdded += (s, e) => Hook(e.Control);
            foreach (Control k in c.Controls) Hook(k);
        }

        /// <summary>After switching between a light and a dark theme: Windows' scrollbars follow.</summary>
        public static void RethemeScrollbars(Control root)
        {
            if (_noTheme || root == null) return;
            ApplyTheme(root);
            foreach (Control k in root.Controls) RethemeScrollbars(k);
        }

        static void ApplyTheme(Control c)
        {
            if (_noTheme) return;
            if (!(c is ScrollBar || c is TextBoxBase || c is ListBox || c is ListView || c is DataGridView || c is ScrollableControl && ((ScrollableControl)c).AutoScroll)) return;
            if (!c.IsHandleCreated) return;
            try { SetWindowTheme(c.Handle, Theme.IsLight ? "Explorer" : "DarkMode_Explorer", null); }
            catch (DllNotFoundException) { _noTheme = true; }
            catch (EntryPointNotFoundException) { _noTheme = true; }
            catch { }
        }
    }

    /// <summary>ListView drawn in the dark style (headers included). The last column stretches to the edge.</summary>
    internal sealed class DarkListView : ListView
    {
        public DarkListView()
        {
            OwnerDraw = true;
            DoubleBuffered = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = false;
            BorderStyle = BorderStyle.None;
            BackColor = DarkUi.Field;
            ForeColor = Theme.Text;
            Font = Theme.Ui;
            // row height comes from the small image list
            SmallImageList = new ImageList { ImageSize = new Size(1, Theme.S(26)) };
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); StretchLast(); }
        protected override void OnColumnWidthChanged(ColumnWidthChangedEventArgs e) { base.OnColumnWidthChanged(e); }

        bool _stretching;
        public void StretchLast()
        {
            if (_stretching || Columns.Count == 0) return;
            _stretching = true;
            try
            {
                int used = 0;
                for (int i = 0; i < Columns.Count - 1; i++) used += Columns[i].Width;
                int w = ClientSize.Width - used - SystemInformation.VerticalScrollBarWidth - 2;   // room for a scrollbar, so there is never a horizontal one
                if (w > Theme.S(80)) Columns[Columns.Count - 1].Width = w;
            }
            finally { _stretching = false; }
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            var g = e.Graphics;
            g.FillRectangle(Theme.Brush(Theme.PanelAlt), e.Bounds);
            g.DrawLine(Theme.Pen(Theme.Border, 1f), e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            if (e.ColumnIndex > 0) g.DrawLine(Theme.Pen(Theme.Border, 1f), e.Bounds.Left, e.Bounds.Top + 4, e.Bounds.Left, e.Bounds.Bottom - 5);
            var r = Rectangle.Inflate(e.Bounds, -Theme.S(6), 0);
            TextRenderer.DrawText(g, e.Header.Text, Theme.UiSmallBold, r, Theme.TextDim, Align(e.Header.TextAlign) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { e.DrawDefault = false; }

        // Windows sometimes repaints only part of an owner-drawn row on hover; repaint the whole row instead.
        int _hot = -1;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var it = GetItemAt(e.X, e.Y);
            int i = it != null ? it.Index : -1;
            if (i == _hot) return;
            if (_hot >= 0 && _hot < Items.Count) Invalidate(Items[_hot].Bounds);
            if (it != null) Invalidate(it.Bounds);
            _hot = i;
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            var g = e.Graphics;
            bool sel = e.Item.Selected;
            Color bg = sel ? DarkUi.Selection : (e.ItemIndex % 2 == 1 ? DarkUi.FieldAlt : DarkUi.Field);
            g.FillRectangle(Theme.Brush(bg), e.Bounds);
            if (sel && e.ColumnIndex == 0) g.FillRectangle(Theme.Brush(Theme.Accent), e.Bounds.Left, e.Bounds.Top, Theme.S(3), e.Bounds.Height);
            Color fc = e.Item.UseItemStyleForSubItems || e.SubItem == null ? e.Item.ForeColor : e.SubItem.ForeColor;
            if (fc == SystemColors.WindowText || fc.IsEmpty) fc = Theme.Text;
            var font = e.Item.UseItemStyleForSubItems || e.SubItem == null ? e.Item.Font : e.SubItem.Font;
            var r = Rectangle.Inflate(e.Bounds, -Theme.S(6), 0);
            if (e.ColumnIndex == 0) r.X += Theme.S(2);
            string text = e.SubItem != null ? e.SubItem.Text : e.Item.Text;
            TextRenderer.DrawText(g, text, font ?? Font, r, fc, Align(Columns[e.ColumnIndex].TextAlign) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        static TextFormatFlags Align(HorizontalAlignment a)
        {
            return a == HorizontalAlignment.Right ? TextFormatFlags.Right : a == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left;
        }
    }

    /// <summary>Small segmented control for the sections inside the Connection and Memory tabs.</summary>
    internal sealed class PillTabs : Control
    {
        public readonly List<string> Items = new List<string>();
        public readonly Dictionary<int, string> Badges = new Dictionary<int, string>();
        public readonly Dictionary<int, Color> BadgeColors = new Dictionary<int, Color>();
        int _selected, _hover = -1;
        public event EventHandler SelectedChanged;

        public PillTabs(params string[] items)
        {
            Items.AddRange(items);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(32);
            BackColor = Theme.Panel;
        }

        public int Selected
        {
            get { return _selected; }
            set
            {
                if (value < 0 || value >= Items.Count || value == _selected) return;
                _selected = value; Invalidate();
                var h = SelectedChanged; if (h != null) h(this, EventArgs.Empty);
            }
        }

        RectangleF Rect(Graphics g, int i)
        {
            float x = 0;
            for (int k = 0; k < Items.Count; k++)
            {
                float w = Theme.W(g, Items[k], Theme.UiSmallBold) + Theme.F(26);
                string b;
                if (Badges.TryGetValue(k, out b) && !string.IsNullOrEmpty(b)) w += Theme.W(g, b, Theme.TinyBold) + Theme.F(16);
                if (k == i) return new RectangleF(x, Theme.F(2), w, Height - Theme.F(4));
                x += w + Theme.F(4);
            }
            return RectangleF.Empty;
        }

        public float ContentWidth { get { using (var g = CreateGraphics()) { var r = Rect(g, Items.Count - 1); return r.Right; } } }

        int Hit(Point p)
        {
            using (var g = CreateGraphics())
                for (int i = 0; i < Items.Count; i++) if (Rect(g, i).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e) { int h = Hit(e.Location); if (h != _hover) { _hover = h; Invalidate(); } Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { int h = Hit(e.Location); if (h >= 0) Selected = h; base.OnMouseDown(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            Theme.Quality(g);
            for (int i = 0; i < Items.Count; i++)
            {
                var r = Rect(g, i);
                bool sel = i == _selected;
                if (sel) { Theme.FillRound(g, Theme.Mix(Theme.PanelAlt, Theme.Accent, 0.12f), r, r.Height / 2); Theme.DrawRound(g, Theme.A(Theme.Accent, 150), 1f, r, r.Height / 2); }
                else if (i == _hover) Theme.FillRound(g, Theme.PanelHover, r, r.Height / 2);
                g.DrawString(Items[i], Theme.UiSmallBold, Theme.Brush(sel ? Theme.Text : Theme.TextDim), new RectangleF(r.X + Theme.F(13), r.Y, r.Width, r.Height), Theme.LeftMid);
                string b;
                if (Badges.TryGetValue(i, out b) && !string.IsNullOrEmpty(b))
                {
                    float bw = Theme.W(g, b, Theme.TinyBold) + Theme.F(10);
                    var br = new RectangleF(r.Right - bw - Theme.F(9), r.Y + r.Height / 2 - Theme.F(8), bw, Theme.F(16));
                    Color c; if (!BadgeColors.TryGetValue(i, out c)) c = Theme.Warn;
                    Theme.FillRound(g, c, br, br.Height / 2);
                    g.DrawString(b, Theme.TinyBold, Theme.Brush(Theme.Bg), br, Theme.CenterMid);
                }
            }
        }
    }

    /// <summary>
    /// Starts programs, folders and web pages as the signed-in user rather than as administrator.
    /// AllScope runs elevated (it needs that for the network trace and firewall), and anything it starts would
    /// inherit that. So user programs are started by Explorer (Microsoft's documented IShellDispatch2 route),
    /// exactly as if you double-clicked them. Falls back to a normal start if Explorer isn't available.
    /// </summary>
    internal static class UserShell
    {
        static bool? _elevated;
        public static bool Elevated
        {
            get
            {
                if (_elevated == null)
                {
                    try { _elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
                    catch { _elevated = false; }
                }
                return _elevated.Value;
            }
        }

        static bool OnWindows { get { return Environment.OSVersion.Platform == PlatformID.Win32NT; } }

        /// <summary>Opens a file, folder or URL (like double-clicking it).</summary>
        public static void Open(string target) { Start(target, "", null); }

        /// <summary>Starts a program with arguments as the signed-in user.</summary>
        public static void Start(string file, string args, string workDir)
        {
            if (string.IsNullOrEmpty(file)) return;
            if (OnWindows && Elevated)
            {
                try { ViaExplorer(file, args ?? "", workDir ?? ""); return; }
                catch (Exception ex) { Log.Write("Unelevated start failed (" + ex.Message + "); starting directly: " + file); }
            }
            var psi = new ProcessStartInfo(file, args ?? "") { UseShellExecute = true };
            if (!string.IsNullOrEmpty(workDir)) psi.WorkingDirectory = workDir;
            using (Process.Start(psi)) { }
        }

        /// <summary>Opens Explorer with the file selected.</summary>
        public static void ShowInFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Start(explorer, "/select,\"" + path + "\"", null);
            }
            catch (Exception ex) { Log.Write("Show in folder: " + ex.Message); }
        }

        public static void OpenFolder(string path)
        {
            try { Directory.CreateDirectory(path); Open(path); } catch (Exception ex) { Log.Write("Open folder: " + ex.Message); }
        }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        interface IShellWindows
        {
            int Count { get; }
            [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
            [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
            int Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass);
            int RegisterPending(int threadId, ref object loc, ref object locRoot, int swClass);
            void Revoke(int cookie);
            void OnNavigate(int cookie, ref object loc);
            void OnActivated(int cookie, [MarshalAs(UnmanagedType.VariantBool)] bool active);
            [return: MarshalAs(UnmanagedType.IDispatch)] object FindWindowSW(ref object loc, ref object locRoot, int swClass, out int hwnd, int options);
            void OnCreated(int cookie, [MarshalAs(UnmanagedType.IUnknown)] object punk);
            void ProcessAttachDetach([MarshalAs(UnmanagedType.VariantBool)] bool attach);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IServiceProvider
        {
            [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object obj);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser
        {
            void GetWindow(out IntPtr hwnd);
            void ContextSensitiveHelp(int enter);
            void InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
            void SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
            void RemoveMenusSB(IntPtr hmenuShared);
            void SetStatusTextSB(IntPtr text);
            void EnableModelessSB(int enable);
            void TranslateAcceleratorSB(IntPtr msg, ushort id);
            void BrowseObject(IntPtr pidl, uint flags);
            void GetViewStateStream(uint mode, out IntPtr stream);
            void GetControlWindow(uint id, out IntPtr hwnd);
            void SendControlMsg(uint id, uint msg, IntPtr w, IntPtr l, out IntPtr ret);
            void QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out IShellView view);
            void OnViewWindowActive([MarshalAs(UnmanagedType.Interface)] IShellView view);
            void SetToolbarItems(IntPtr buttons, uint count, uint flags);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellView
        {
            void GetWindow(out IntPtr hwnd);
            void ContextSensitiveHelp(int enter);
            [PreserveSig] int TranslateAccelerator(IntPtr msg);
            void EnableModeless(int enable);
            void UIActivate(uint state);
            void Refresh();
            void CreateViewWindow(IntPtr previous, IntPtr folderSettings, IntPtr browser, IntPtr rect, out IntPtr hwnd);
            void DestroyViewWindow();
            void GetCurrentInfo(IntPtr folderSettings);
            void AddPropertySheetPages(uint reserved, IntPtr addPage, IntPtr lparam);
            void SaveViewState();
            void SelectItem(IntPtr pidl, uint flags);
            [PreserveSig] int GetItemObject(uint item, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object obj);
        }

        static void ViaExplorer(string file, string args, string dir)
        {
            var clsid = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");   // CLSID_ShellWindows
            object windows = null, disp = null, browserObj = null, folderView = null, app = null;
            IShellView view = null;
            try
            {
                windows = Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
                var sw = (IShellWindows)windows;
                object loc = 0;          // CSIDL_DESKTOP
                object root = null;      // VT_EMPTY
                int hwnd;
                disp = sw.FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out hwnd, 1 /* SWFO_NEEDDISPATCH */);
                if (disp == null) throw new InvalidOperationException("the desktop window isn't available");
                var sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");   // SID_STopLevelBrowser
                var iidBrowser = typeof(IShellBrowser).GUID;
                int hr = ((IServiceProvider)disp).QueryService(ref sid, ref iidBrowser, out browserObj);
                if (hr != 0 || browserObj == null) throw new COMException("QueryService failed", hr);
                ((IShellBrowser)browserObj).QueryActiveShellView(out view);
                var iidDispatch = new Guid("00020400-0000-0000-C000-000000000046");
                hr = view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref iidDispatch, out folderView);
                if (hr != 0 || folderView == null) throw new COMException("GetItemObject failed", hr);
                app = folderView.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, folderView, null);
                app.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, app, new object[] { file, args, dir, "", 1 });
            }
            finally
            {
                foreach (var o in new[] { app, folderView, (object)view, browserObj, disp, windows })
                    try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
            }
        }
    }
}

namespace AllScope
{
    /// <summary>A row of buttons: some packed from the left, some from the right. Hidden controls take no space.</summary>
    internal sealed class ButtonRow : Panel
    {
        readonly List<Control> _left = new List<Control>(), _right = new List<Control>();
        public int Gap = Theme.S(6);

        public ButtonRow()
        {
            Height = Theme.S(38);
            BackColor = Theme.Panel;
            Padding = new Padding(Theme.S(12), Theme.S(2), Theme.S(12), Theme.S(4));
        }

        public T AddLeft<T>(T c) where T : Control { _left.Add(c); Controls.Add(c); return c; }
        public T AddRight<T>(T c) where T : Control { _right.Add(c); Controls.Add(c); return c; }

        static int WidthOf(Control c)
        {
            var fb = c as FlatButton;
            if (fb != null) return fb.PreferredWidth();
            var pt = c as PillTabs;
            if (pt != null) return (int)Math.Ceiling(pt.ContentWidth) + 2;
            if (c is Label || c is CheckBox || c is DarkButton) return c.GetPreferredSize(Size.Empty).Width;
            return c.Width;
        }

        /// <summary>
        /// When everything doesn't fit, buttons with a glyph shrink to just the glyph (right side first, from the
        /// left end of that group), and labels shorten with "...".
        /// </summary>
        void Squeeze()
        {
            var all = _left.Concat(_right).OfType<FlatButton>().ToList();
            foreach (var b in all) b.IconOnly = false;
            Func<int> need = () =>
            {
                int t = Padding.Horizontal;
                foreach (var c in _left.Concat(_right)) if (c.Visible && !(c is Label)) t += WidthOf(c) + Gap;
                return t + (_left.Concat(_right).Any(c => c is Label && c.Visible) ? Theme.S(60) : 0);   // a little room for a status label
            };
            var order = _right.OfType<FlatButton>().Reverse().Concat(_left.OfType<FlatButton>().Reverse()).Where(b => b.Glyph != null && b.Visible).ToList();
            foreach (var b in order)
            {
                if (need() <= Width) break;
                b.IconOnly = true;
            }
            foreach (var b in all) b.Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            Squeeze();
            int h = Height - Padding.Vertical, y = Padding.Top;
            // Right side first, so the left side knows how much room it has.
            int rx = Width - Padding.Right;
            foreach (var c in _right)
            {
                if (!c.Visible) continue;
                int w = WidthOf(c);
                int ch = c is Label || c is CheckBox ? Math.Min(h, c.GetPreferredSize(Size.Empty).Height) : Math.Min(h, Theme.S(30));
                rx -= w;
                c.SetBounds(rx, y + (h - ch) / 2, w, ch);
                rx -= Gap;
            }
            int limit = rx;
            int x = Padding.Left;
            foreach (var c in _left)
            {
                if (!c.Visible) continue;
                int w = WidthOf(c);
                var lbl = c as Label;
                if (lbl != null)
                {
                    // Status text shrinks with "..." instead of running under the right-hand buttons
                    // (matters with larger text sizes and fonts).
                    if (lbl.AutoSize) { lbl.AutoSize = false; lbl.AutoEllipsis = true; lbl.TextAlign = ContentAlignment.MiddleLeft; }
                    w = Math.Max(0, Math.Min(w, limit - x));
                }
                int ch = c is Label || c is CheckBox ? Math.Min(h, c.GetPreferredSize(Size.Empty).Height) : Math.Min(h, Theme.S(30));
                c.SetBounds(x, y + (h - ch) / 2, w, ch);
                x += w + Gap;
            }
        }

        public void Relayout() { PerformLayout(); Invalidate(true); }
    }

    internal static class DarkMenus
    {
        public static ContextMenuStrip New()
        {
            return new ContextMenuStrip { Renderer = new MainForm.DarkRenderer(), BackColor = Theme.PanelAlt, ForeColor = Theme.Text, Font = Theme.Ui, ShowImageMargin = true };
        }

        /// <summary>Menus treat a single & as a keyboard-shortcut marker and hide it ("Blocks  changes"); show it as written.</summary>
        public static string MenuText(string text) { return text == null ? null : System.Text.RegularExpressions.Regex.Replace(text, "(?<!&)&(?!&)", "&&"); }

        public static ToolStripMenuItem Item(string text, Action a)
        {
            var mi = new ToolStripMenuItem(MenuText(text)) { ForeColor = Theme.Text };
            if (a != null) mi.Click += (s, e) => a();
            return mi;
        }

        /// <summary>Submenus need the dark renderer too.</summary>
        public static ToolStripMenuItem Sub(string text)
        {
            var mi = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
            mi.DropDown.Renderer = new MainForm.DarkRenderer();
            mi.DropDown.BackColor = Theme.PanelAlt;
            return mi;
        }
    }
}

namespace AllScope
{
    /// <summary>
    /// A scrolling container that doesn't rely on WinForms' AutoScroll (which loses its range, or jumps back to a
    /// focused button, when the children are re-laid out). The owner positions the children itself at
    /// <c>y - Offset</c>, tells the host the total height, and re-lays out on <see cref="Scrolled"/>.
    /// The wheel works anywhere over it, including over the children; the bar on the right can be dragged.
    /// </summary>
    internal sealed class ScrollHost : Control
    {
        int _offset, _content;
        bool _drag; int _dragY, _dragOffset;
        bool _hoverBar;
        public event Action Scrolled;

        public ScrollHost()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
        }

        public int Offset { get { return _offset; } }
        /// <summary>Width the children should use (leaves room for the bar).</summary>
        public int ContentWidth { get { return Math.Max(10, Width - BarWidth - Theme.S(4)); } }
        public int BarWidth { get { return Theme.S(10); } }
        int Max { get { return Math.Max(0, _content - Height); } }

        public void SetContentHeight(int h)
        {
            _content = h;
            int o = Math.Max(0, Math.Min(Max, _offset));
            if (o != _offset) { _offset = o; Scrolled?.Invoke(); }
            Invalidate();
        }

        public void ScrollTo(int offset)
        {
            int o = Math.Max(0, Math.Min(Max, offset));
            if (o == _offset) return;
            _offset = o;
            Scrolled?.Invoke();
            Invalidate();
        }

        void Wheel(int delta) { ScrollTo(_offset - delta * Theme.S(70) / 120); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Wheel(e.Delta);
            var h = e as HandledMouseEventArgs; if (h != null) h.Handled = true;
            base.OnMouseWheel(e);
        }

        // wheel over any child (however deep) scrolls this
        protected override void OnControlAdded(ControlEventArgs e) { Hook(e.Control); base.OnControlAdded(e); }

        void Hook(Control c)
        {
            c.MouseWheel += ChildWheel;
            c.ControlAdded += ChildAdded;
            foreach (Control k in c.Controls) Hook(k);
        }

        void ChildAdded(object s, ControlEventArgs e) { Hook(e.Control); }

        void ChildWheel(object s, MouseEventArgs e)
        {
            var h = e as HandledMouseEventArgs;
            if (h != null) { if (h.Handled) return; h.Handled = true; }   // stop Windows passing it up as well
            Wheel(e.Delta);
        }

        RectangleF Thumb()
        {
            if (Max <= 0) return RectangleF.Empty;
            float th = Math.Max(Theme.F(30), Height * (float)Height / _content);
            float y = (Height - th) * _offset / Max;
            return new RectangleF(Width - BarWidth + Theme.F(2), y, BarWidth - Theme.F(4), th);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.X >= Width - BarWidth - Theme.S(2) && Max > 0)
            {
                var t = Thumb();
                if (t.Contains(e.Location)) { _drag = true; _dragY = e.Y; _dragOffset = _offset; Capture = true; }
                else ScrollTo(_offset + (e.Y < t.Y ? -Height : Height) * 9 / 10);   // page up / down
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_drag)
            {
                var t = Thumb();
                float track = Height - t.Height;
                if (track > 0) ScrollTo(_dragOffset + (int)((e.Y - _dragY) * Max / track));
            }
            bool hb = e.X >= Width - BarWidth - Theme.S(2);
            if (hb != _hoverBar) { _hoverBar = hb; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { _drag = false; Capture = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseLeave(EventArgs e) { _hoverBar = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            var t = Thumb();
            if (t.IsEmpty) return;
            Theme.Quality(g);
            Theme.FillRound(g, Theme.A(Theme.TextFaint, 30), new RectangleF(t.X, 0, t.Width, Height), t.Width / 2);
            Theme.FillRound(g, Theme.A(Theme.TextFaint, _drag ? 230 : _hoverBar ? 190 : 130), t, t.Width / 2);
        }
    }
}

namespace AllScope
{
    /// <summary>A dark rounded search field with a magnifier, a placeholder and a clear (x) button.</summary>
    internal sealed class SearchBox : Control
    {
        readonly TextBox _tb = new TextBox { BorderStyle = BorderStyle.None };
        public string Placeholder = "Search";
        public event EventHandler QueryChanged;
        bool _hoverX;

        public SearchBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(30);
            _tb.BackColor = Theme.Field; _tb.ForeColor = Theme.Text; _tb.Font = Theme.UiSmall;
            _tb.TextChanged += (s, e) => { Invalidate(); QueryChanged?.Invoke(this, EventArgs.Empty); };
            _tb.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { _tb.Text = ""; e.Handled = e.SuppressKeyPress = true; } };
            _tb.GotFocus += (s, e) => Invalidate(); _tb.LostFocus += (s, e) => Invalidate();
            Controls.Add(_tb);
            Cursor = Cursors.IBeam;
            // the grey hint text inside the box (Windows draws it; the box covers the painted one)
            _tb.HandleCreated += (s, e) => { try { SendMessage(_tb.Handle, 0x1501, (IntPtr)1, Placeholder); } catch { } };
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, string lp);

        public string Query { get { return _tb.Text.Trim(); } set { _tb.Text = value ?? ""; } }

        /// <summary>True when every word typed appears somewhere in the given texts (case doesn't matter).</summary>
        public bool Matches(params string[] texts)
        {
            string q = Query;
            if (q.Length == 0) return true;
            string all = string.Join(" ", texts.Where(t => t != null)).ToLowerInvariant();
            return q.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(w => all.Contains(w));
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int th = _tb.PreferredHeight;
            _tb.SetBounds(Theme.S(30), (Height - th) / 2, Math.Max(10, Width - Theme.S(30) - Theme.S(28)), th);
        }

        Rectangle XRect { get { return new Rectangle(Width - Theme.S(26), (Height - Theme.S(20)) / 2, Theme.S(20), Theme.S(20)); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (_tb.Text.Length > 0 && XRect.Contains(e.Location)) _tb.Text = "";
            _tb.Focus();
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = _tb.Text.Length > 0 && XRect.Contains(e.Location);
            if (h != _hoverX) { _hoverX = h; Cursor = h ? Cursors.Hand : Cursors.IBeam; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            Theme.Quality(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, Theme.Field, r, Theme.F(7));
            Theme.DrawRound(g, _tb.Focused ? Theme.A(Theme.Accent, 200) : Theme.Border, 1f, r, Theme.F(7));
            var pen = Theme.Pen(Theme.TextFaint, Math.Max(1.2f, Theme.F(1.5f)));
            float cx = Theme.F(14), cy = Height / 2f - Theme.F(1), rr = Theme.F(5);
            g.DrawEllipse(pen, cx - rr, cy - rr, rr * 2, rr * 2);
            g.DrawLine(pen, cx + rr * 0.7f, cy + rr * 0.7f, cx + rr * 1.6f, cy + rr * 1.6f);
            if (_tb.Text.Length == 0)
                g.DrawString(Placeholder, Theme.UiSmall, Theme.Brush(Theme.TextFaint), new RectangleF(Theme.F(30), 0, Width - Theme.F(34), Height), Theme.LeftMid);
            else
            {
                var x = XRect;
                var xp = Theme.Pen(_hoverX ? Theme.Text : Theme.TextDim, Math.Max(1.2f, Theme.F(1.5f)));
                float k = Theme.F(4.5f), mx = x.X + x.Width / 2f, my = x.Y + x.Height / 2f;
                g.DrawLine(xp, mx - k, my - k, mx + k, my + k); g.DrawLine(xp, mx - k, my + k, mx + k, my - k);
            }
        }
    }
}
