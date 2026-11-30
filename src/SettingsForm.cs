using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>An on/off switch.</summary>
    internal sealed class ToggleSwitch : Control
    {
        bool _on;
        public bool On { get { return _on; } set { if (_on != value) { _on = value; Invalidate(); } } }
        public event EventHandler Toggled;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(Theme.S(44), Theme.S(24));
            Cursor = Cursors.Hand;
            TabStop = true;
            BackColor = Color.Transparent;
        }

        void Flip() { On = !On; var h = Toggled; if (h != null) h(this, EventArgs.Empty); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Flip(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { Flip(); e.Handled = true; } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Quality(g);
            var r = new RectangleF(1, 1, Width - 2, Height - 2);
            Theme.FillRound(g, _on ? Theme.Accent : Theme.Field, r, r.Height / 2);
            Theme.DrawRound(g, Focused ? Theme.Accent : Theme.A(Theme.Text, 50), 1f, r, r.Height / 2);
            float d = r.Height - Theme.F(6);
            float x = _on ? r.Right - d - Theme.F(3) : r.X + Theme.F(3);
            g.FillEllipse(Theme.Brush(_on ? Color.White : Theme.TextDim), x, r.Y + Theme.F(3), d, d);
        }
    }

    internal sealed class SettingButton
    {
        public string Text;
        public Action Click;
        public bool CloseFirst;   // closes Settings before running (for things that open a tab or another window)
        public Func<bool> IsOn;   // shown as the selected choice (a row of options)
    }

    internal sealed class SettingRow
    {
        public string Title, Desc;
        public Func<bool> Get;          // a switch when set
        public Action<bool> Set;
        public Func<string> Status;     // an extra line that can change (what's downloaded, the current version...)
        public readonly List<SettingButton> Buttons = new List<SettingButton>();

        public SettingRow Button(string text, Action click, bool closeFirst = false)
        {
            Buttons.Add(new SettingButton { Text = text, Click = click, CloseFirst = closeFirst });
            return this;
        }

        /// <summary>One of a row of choices; the one where <paramref name="isOn"/> is true shows as picked.</summary>
        public SettingRow Choice(string text, Func<bool> isOn, Action pick)
        {
            Buttons.Add(new SettingButton { Text = text, Click = pick, IsOn = isOn });
            return this;
        }
    }

    internal sealed class SettingSection
    {
        public string Name, Blurb;
        public readonly List<SettingRow> Rows = new List<SettingRow>();
    }

    /// <summary>The Settings window: sections on the left, switches and buttons with a plain explanation of each on the right.</summary>
    internal sealed class SettingsForm : Form
    {
        readonly List<SettingSection> _sections;
        readonly Panel _page = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        readonly NavList _nav;
        int _current;
        readonly TextBox _search = new TextBox();
        readonly Label _searchHint = new Label();
        string Query { get { return (_search.Text ?? "").Trim(); } }

        public SettingsForm(List<SettingSection> sections, int start)
        {
            _sections = sections;
            Text = "AllScope settings";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.S(940), Theme.S(640));
            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Escape) return;
                if (Query.Length > 0) { _search.Text = ""; e.Handled = true; e.SuppressKeyPress = true; return; }   // first Esc clears the search
                Close();
            };

            _nav = new NavList(sections.Select(x => x.Name).ToList()) { Dock = DockStyle.Left, Width = Theme.S(220) };
            _nav.Picked += i => { if (Query.Length > 0) _search.Text = ""; ShowSection(i); };
            KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; } };

            // search across every section
            var bar = new Panel { Dock = DockStyle.Top, Height = Theme.S(56), BackColor = Theme.PanelAlt };
            var field = new Panel { BackColor = Theme.Field, Height = Theme.S(34), Location = new Point(Theme.S(16), Theme.S(11)), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            field.Width = ClientSize.Width - Theme.S(32);
            field.Paint += (s, e) =>
            {
                var g = e.Graphics; Theme.Quality(g);
                float cx = Theme.F(16), cy = field.Height / 2f, r = Theme.F(5);
                var pen = Theme.Pen(Theme.TextDim, Math.Max(1.3f, Theme.F(1.5f)));
                g.DrawEllipse(pen, cx - r, cy - r - Theme.F(1), r * 2, r * 2);
                g.DrawLine(pen, cx + r * 0.7f, cy + r * 0.7f - Theme.F(1), cx + r * 1.6f, cy + r * 1.6f - Theme.F(1));
                g.DrawRectangle(Theme.Pen(_search.Focused ? Theme.Accent : Theme.Border, 1), 0, 0, field.Width - 1, field.Height - 1);
            };
            _search.BorderStyle = BorderStyle.None; _search.BackColor = Theme.Field; _search.ForeColor = Theme.Text; _search.Font = Theme.Ui;
            _search.Location = new Point(Theme.S(32), (field.Height - _search.PreferredHeight) / 2 + Theme.S(1));
            _search.Width = field.Width - Theme.S(44); _search.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            _searchHint.Text = "Search settings  (Ctrl+F)"; _searchHint.UseMnemonic = false; _searchHint.AutoSize = true; _searchHint.Font = Theme.Ui; _searchHint.ForeColor = Theme.TextFaint; _searchHint.BackColor = Theme.Field;
            _searchHint.Location = new Point(_search.Left, _search.Top); _searchHint.Cursor = Cursors.IBeam;
            _searchHint.Click += (s, e) => _search.Focus();
            _search.TextChanged += (s, e) => { _searchHint.Visible = _search.Text.Length == 0; if (Query.Length > 0) ShowSearch(); else ShowSection(_current); };
            _search.GotFocus += (s, e) => field.Invalidate();
            _search.LostFocus += (s, e) => field.Invalidate();
            field.Controls.Add(_searchHint); field.Controls.Add(_search);
            _searchHint.BringToFront();
            bar.Controls.Add(field);
            _page.BackColor = Theme.Panel;
            _page.Padding = new Padding(Theme.S(28), Theme.S(18), Theme.S(18), Theme.S(18));
            Controls.Add(_page);
            Controls.Add(_nav);
            Controls.Add(bar);
            DarkUi.DarkScrollbars(this);
            ShowSection(Math.Max(0, Math.Min(sections.Count - 1, start)));
        }

        public void Search(string q) { _search.Text = q; _search.Focus(); _search.SelectionStart = q.Length; }

        public void Refresh2() { if (Query.Length > 0) ShowSearch(); else ShowSection(_current); }

        void ShowSection(int index)
        {
            _current = index;
            _nav.Selected = index;
            var sec = _sections[index];
            Render(index, sec.Name, sec.Blurb, sec.Rows.Select(r => Tuple.Create((string)null, r)).ToList());
        }

        /// <summary>Every row, in any section, that has all the words typed (title, explanation, buttons, section name).</summary>
        void ShowSearch()
        {
            var words = Query.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var hits = new List<Tuple<string, SettingRow>>();
            foreach (var sec in _sections)
                foreach (var row in sec.Rows)
                {
                    string st = null;
                    try { st = row.Status != null ? row.Status() : null; } catch { }
                    string hay = (sec.Name + " " + row.Title + " " + row.Desc + " " + st + " " + string.Join(" ", row.Buttons.Select(b => b.Text))).ToLowerInvariant();
                    if (words.All(w => hay.Contains(w))) hits.Add(Tuple.Create(sec.Name, row));
                }
            _nav.Selected = -1;
            Render(-1 - Query.GetHashCode(), hits.Count == 0 ? "Nothing matches \u201c" + Query + "\u201d" : hits.Count + (hits.Count == 1 ? " setting matches" : " settings match") + " \u201c" + Query + "\u201d",
                hits.Count == 0 ? "Try a shorter word, like \"tray\", \"update\", \"block\" or \"font\"." : null, hits);
        }

        void Render(int tag, string heading, string blurbText, List<Tuple<string, SettingRow>> rows)
        {
            int keepScroll = _page.VerticalScroll.Value;
            bool same = _page.Tag is int && (int)_page.Tag == tag;
            _page.Tag = tag;
            _page.SuspendLayout();
            foreach (Control c in _page.Controls.Cast<Control>().ToList()) c.Dispose();
            _page.Controls.Clear();

            int pad = Theme.S(28), width = ClientSize.Width - _nav.Width - pad - Theme.S(36);
            int y = Theme.S(18);
            var title = new Label { Text = heading, UseMnemonic = false, Font = Theme.Big, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, y), BackColor = Color.Transparent };
            _page.Controls.Add(title);
            y += Theme.S(34);
            if (!string.IsNullOrEmpty(blurbText))
            {
                var blurb = MakeText(blurbText, Theme.UiSmall, Theme.TextDim, width);
                blurb.Location = new Point(pad, y);
                _page.Controls.Add(blurb);
                y += blurb.Height + Theme.S(18);
            }

            foreach (var hit in rows)
            {
                var row = hit.Item2;
                if (hit.Item1 != null)
                {
                    var where = new Label { Text = hit.Item1.ToUpperInvariant(), UseMnemonic = false, Font = Theme.TinyBold, ForeColor = Theme.Accent, AutoSize = true, Location = new Point(pad, y), BackColor = Color.Transparent };
                    _page.Controls.Add(where);
                    y += where.Height + Theme.S(2);
                }
                // right-hand side: a switch, or the buttons
                int rightW = 0;
                ToggleSwitch sw = null;
                var buttons = new List<FlatButton>();
                if (row.Get != null)
                {
                    sw = new ToggleSwitch { On = row.Get() };
                    rightW = sw.Width;
                    var r = row;
                    sw.Toggled += (s, e) => { r.Set(((ToggleSwitch)s).On); BeginInvoke((Action)Refresh2); };
                }
                foreach (var b in row.Buttons)
                {
                    var fb = new FlatButton(b.Text) { BackColor = Theme.Panel, Height = Theme.S(30) };
                    if (b.IsOn != null) { try { fb.On = b.IsOn(); } catch { } }
                    fb.Width = fb.PreferredWidth() + Theme.S(8);
                    var bb = b;
                    fb.Click += (s, e) =>
                    {
                        if (bb.CloseFirst) { Close(); bb.Click(); return; }
                        bb.Click();
                        if (!IsDisposed) Refresh2();
                    };
                    buttons.Add(fb);
                }
                int btnRowW = buttons.Sum(b => b.Width + Theme.S(8));
                bool buttonsBelow = btnRowW > width * 0.42;   // lots of buttons: put them under the text
                if (!buttonsBelow) rightW = Math.Max(rightW, btnRowW);
                int textW = width - rightW - Theme.S(20);

                int top = y;
                var t = new Label { Text = row.Title, UseMnemonic = false, Font = Theme.UiBold, ForeColor = Theme.Text, AutoSize = true, Location = new Point(pad, y), BackColor = Color.Transparent };
                _page.Controls.Add(t);
                y += t.Height + Theme.S(2);
                if (!string.IsNullOrEmpty(row.Desc))
                {
                    var d = MakeText(row.Desc, Theme.UiSmall, Theme.TextDim, textW);
                    d.Location = new Point(pad, y);
                    _page.Controls.Add(d);
                    y += d.Height;
                }
                if (row.Status != null)
                {
                    string st = null;
                    try { st = row.Status(); } catch { }
                    if (!string.IsNullOrEmpty(st))
                    {
                        var d = MakeText(st, Theme.UiSmall, Theme.Accent, textW);
                        d.Location = new Point(pad, y + Theme.S(2));
                        _page.Controls.Add(d);
                        y += d.Height + Theme.S(2);
                    }
                }
                int right = pad + width;
                if (sw != null) { sw.Location = new Point(right - sw.Width, top + Theme.S(2)); _page.Controls.Add(sw); }
                if (buttons.Count > 0)
                {
                    if (buttonsBelow)
                    {
                        int bx = pad; y += Theme.S(8);
                        foreach (var b in buttons) { b.Location = new Point(bx, y); _page.Controls.Add(b); bx += b.Width + Theme.S(8); }
                        y += buttons[0].Height;
                    }
                    else
                    {
                        int bx = right;
                        for (int i = buttons.Count - 1; i >= 0; i--) { bx -= buttons[i].Width; buttons[i].Location = new Point(bx, top); _page.Controls.Add(buttons[i]); bx -= Theme.S(8); }
                        y = Math.Max(y, top + buttons[0].Height);
                    }
                }
                y += Theme.S(14);
                var line = new Panel { BackColor = Theme.Border, Location = new Point(pad, y), Size = new Size(width, 1) };
                _page.Controls.Add(line);
                y += Theme.S(14);
            }
            var spacer = new Panel { Location = new Point(pad, y), Size = new Size(1, Theme.S(10)), BackColor = Color.Transparent };
            _page.Controls.Add(spacer);
            _page.ResumeLayout(true);
            if (same) { try { _page.VerticalScroll.Value = Math.Min(keepScroll, _page.VerticalScroll.Maximum); _page.PerformLayout(); } catch { } }
            else _page.AutoScrollPosition = Point.Empty;
        }

        static Label MakeText(string text, Font font, Color color, int width)
        {
            var l = new Label { Text = text, UseMnemonic = false, Font = font, ForeColor = color, AutoSize = false, BackColor = Color.Transparent };
            var sz = TextRenderer.MeasureText(text, font, new Size(Math.Max(60, width), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            l.Size = new Size(Math.Max(60, width), sz.Height + Theme.S(2));
            return l;
        }

        /// <summary>The section list on the left.</summary>
        sealed class NavList : Control
        {
            readonly List<string> _items;
            int _hover = -1, _sel;
            public event Action<int> Picked;
            public int Selected { get { return _sel; } set { _sel = value; Invalidate(); } }

            public NavList(List<string> items)
            {
                _items = items;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Theme.PanelAlt;
                Cursor = Cursors.Hand;
            }

            int RowH { get { return Theme.S(38); } }
            int Top0 { get { return Theme.S(58); } }
            int At(Point p) { int i = (p.Y - Top0) / RowH; return p.Y >= Top0 && i >= 0 && i < _items.Count ? i : -1; }

            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = At(e.Location); if (h != _hover) { _hover = h; Invalidate(); } }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); int i = At(e.Location); if (i >= 0) { var h = Picked; if (h != null) h(i); } }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Theme.Quality(g);
                g.Clear(BackColor);
                g.DrawString("SETTINGS", Theme.TinyBold, Theme.Brush(Theme.TextDim), Theme.F(20), Theme.F(26));
                for (int i = 0; i < _items.Count; i++)
                {
                    var r = new RectangleF(Theme.F(10), Top0 + i * RowH + Theme.F(2), Width - Theme.F(20), RowH - Theme.F(4));
                    if (i == _sel) Theme.FillRound(g, Theme.A(Theme.Accent, 46), r, Theme.F(7));
                    else if (i == _hover) Theme.FillRound(g, Theme.A(Theme.Text, 14), r, Theme.F(7));
                    if (i == _sel) g.FillRectangle(Theme.Brush(Theme.Accent), r.X, r.Y + Theme.F(8), Theme.F(3), r.Height - Theme.F(16));
                    g.DrawString(_items[i], i == _sel ? Theme.UiBold : Theme.Ui, Theme.Brush(i == _sel ? Theme.Text : Theme.TextDim), new RectangleF(r.X + Theme.F(14), r.Y, r.Width - Theme.F(14), r.Height), Theme.LeftMid);
                }
                g.DrawLine(Theme.Pen(Theme.Border, 1), Width - 1, 0, Width - 1, Height);
            }
        }
    }

    /// <summary>A read-only text window (firewall rules, hosts lines) with Copy.</summary>
    internal sealed class TextForm : Form
    {
        public TextForm(string title, string intro, string body)
        {
            Text = title;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.S(760), Theme.S(560));
            MinimumSize = new Size(Theme.S(420), Theme.S(300));
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            var top = new Label { Text = intro, UseMnemonic = false, Font = Theme.UiSmall, ForeColor = Theme.TextDim, Dock = DockStyle.Top, Padding = new Padding(Theme.S(16), Theme.S(12), Theme.S(16), Theme.S(6)), BackColor = Theme.Panel };
            top.Height = TextRenderer.MeasureText(intro, Theme.UiSmall, new Size(ClientSize.Width - Theme.S(32), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Theme.S(22);
            var text = new TextBox
            {
                Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Both, WordWrap = false,
                BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Mono, Text = body, Dock = DockStyle.Fill, TabStop = false,
            };
            var hostText = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.S(16), 0, Theme.S(16), 0), BackColor = Theme.Panel };
            hostText.Controls.Add(text);
            var bar = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(54), BackColor = Theme.Panel };
            var close = new FlatButton("Close") { Size = new Size(Theme.S(100), Theme.S(32)), BackColor = Theme.Panel, On = true, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            var copy = new FlatButton("Copy") { Size = new Size(Theme.S(100), Theme.S(32)), BackColor = Theme.Panel, Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
            close.Location = new Point(bar.Width - close.Width - Theme.S(16), Theme.S(11));
            copy.Location = new Point(close.Left - copy.Width - Theme.S(8), Theme.S(11));
            close.Click += (s, e) => Close();
            copy.Click += (s, e) => { try { Clipboard.SetText(body); copy.Text = "Copied"; } catch { } };
            bar.Controls.Add(close); bar.Controls.Add(copy);
            Controls.Add(hostText); Controls.Add(bar); Controls.Add(top);
            Shown += (s, e) => { text.SelectionStart = 0; text.SelectionLength = 0; close.Focus(); };
            DarkUi.DarkScrollbars(this);
        }
    }
}
