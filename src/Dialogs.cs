using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Dark confirm / info dialog matching the rest of the app.</summary>
    internal sealed class DarkDialog : Form
    {
        bool _ok;

        DarkDialog(string title, string body, string warning, string okText, Color okColor, string cancelText)
        {
            Text = "AllScope";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            KeyPreview = true;

            int w = Theme.S(520), pad = Theme.S(24), inner = w - pad * 2;
            int y = pad;
            var t = Wrapped(title, Theme.Big, Theme.Text, Theme.Panel, pad, y, inner);
            Controls.Add(t);
            y += t.Height + Theme.S(10);

            var b = Wrapped(body, Theme.Ui, Theme.TextDim, Theme.Panel, pad, y, inner);
            Controls.Add(b);
            y += b.Height + Theme.S(14);

            if (!string.IsNullOrEmpty(warning))
            {
                var wp = new Panel { Location = new Point(pad, y), BackColor = Theme.Mix(Theme.Panel, Theme.Warn, 0.12f) };
                var wl = Wrapped(warning, Theme.Ui, Theme.Mix(Theme.Warn, Theme.Text, 0.25f), wp.BackColor, Theme.S(14), Theme.S(10), inner - Theme.S(26));
                wp.Controls.Add(wl);
                int wh = wl.Height + Theme.S(20);
                wp.Size = new Size(inner, wh);
                wp.Paint += (s, e) => e.Graphics.FillRectangle(Theme.Brush(Theme.Warn), 0, 0, Theme.S(3), wp.Height);
                Controls.Add(wp);
                y += wh + Theme.S(16);
            }

            y += Theme.S(4);
            int bh = Theme.S(34);
            var ok = new FlatButton(okText) { On = true, OnColor = okColor, BackColor = Theme.Panel };
            int okW = Math.Max(Theme.S(96), ok.PreferredWidth());
            ok.SetBounds(w - pad - okW, y, okW, bh);
            ok.Click += (s, e) => { _ok = true; Close(); };
            Controls.Add(ok);
            if (cancelText != null)
            {
                var cancel = new FlatButton(cancelText) { BackColor = Theme.Panel };
                int cw = Math.Max(Theme.S(90), cancel.PreferredWidth());
                cancel.SetBounds(ok.Left - Theme.S(10) - cw, y, cw, bh);
                cancel.Click += (s, e) => Close();
                Controls.Add(cancel);
            }
            ClientSize = new Size(w, y + bh + pad);
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) Close();
                if (e.KeyCode == Keys.Enter) { _ok = true; Close(); }
            };
        }

        /// <summary>A label sized to its word-wrapped text (measured explicitly so it wraps the same everywhere).</summary>
        static Label Wrapped(string text, Font font, Color fore, Color back, int x, int y, int width)
        {
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;
            var sz = TextRenderer.MeasureText(text ?? "", font, new Size(width - Theme.S(4), int.MaxValue), flags);
            return new Label
            {
                Text = text, Font = font, ForeColor = fore, BackColor = back, AutoSize = false, UseMnemonic = false,
                Location = new Point(x, y), Size = new Size(width, sz.Height + Theme.S(4))
            };
        }

        public static bool Confirm(IWin32Window owner, string title, string body, string warning, string okText, Color okColor)
        {
            return Confirm(owner, title, body, warning, okText, okColor, "Cancel");
        }

        public static bool Confirm(IWin32Window owner, string title, string body, string warning, string okText, Color okColor, string cancelText)
        {
            using (var d = new DarkDialog(title, body, warning, okText, okColor, cancelText))
            {
                d.ShowDialog(owner);
                return d._ok;
            }
        }

        public static void Info(IWin32Window owner, string title, string body)
        {
            using (var d = new DarkDialog(title, body, null, "OK", Theme.Accent, null)) d.ShowDialog(owner);
        }
    }

    /// <summary>Lists everything AllScope has blocked, with undo.</summary>
    internal sealed class BlocksForm : Form
    {
        sealed class BlockList : RowListControl
        {
            public List<BlockRule> Rules = new List<BlockRule>();

            public BlockList()
            {
                RowHeight = Theme.S(58);
                EmptyText = "Nothing is blocked. Right-click a game or a server to block it.";
            }

            protected override void DrawRow(Graphics g, int index, Rectangle r, bool selected, bool hover)
            {
                var rule = Rules[index];
                if (selected) g.FillRectangle(Theme.Brush(Theme.PanelAlt), r);
                else if (hover) g.FillRectangle(Theme.Brush(Theme.PanelHover), r);
                if (selected) g.FillRectangle(Theme.Brush(Theme.Accent), r.X, r.Y + Theme.S(8), Theme.S(3), r.Height - Theme.S(16));
                g.DrawLine(Theme.Pen(Theme.A(Theme.Border, 160), 1), r.X + Theme.S(12), r.Bottom - 1, r.Right - Theme.S(12), r.Bottom - 1);
                var col = rule.Scope == BlockScope.WholeApp ? Theme.Bad : Categories.Get(rule.Cat).Color;
                float x = r.X + Theme.F(16);
                g.FillEllipse(Theme.Brush(col), x, r.Y + Theme.F(14), Theme.F(8), Theme.F(8));
                x += Theme.F(18);
                string title = rule.Scope == BlockScope.WholeApp ? rule.Label + ": internet access" : rule.Label + (rule.Scope == BlockScope.AppOnly ? "  (for " + rule.AppName + ")" : "");
                g.DrawString(title, Theme.UiBold, Theme.Brush(Theme.Text), new RectangleF(x, r.Y + Theme.F(7), r.Width - x - Theme.F(150), Theme.F(20)), Theme.Left);
                g.DrawString(rule.Describe(), Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(x, r.Y + Theme.F(27), r.Width - x - Theme.F(16), Theme.F(16)), Theme.Left);
                string detail = rule.Hosts.Count > 0 ? string.Join(", ", rule.Hosts.Take(3)) + (rule.Hosts.Count > 3 ? " …" : "")
                              : rule.Ips.Count > 0 ? string.Join(", ", rule.Ips.Take(3)) + (rule.Ips.Count > 3 ? " …" : "")
                              : string.Join(", ", rule.Programs.Select(p => p.Substring(Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/')) + 1)).Take(3));
                g.DrawString(detail, Theme.MonoSmall, Theme.Brush(Theme.TextFaint), new RectangleF(x, r.Y + Theme.F(42), r.Width - x - Theme.F(16), Theme.F(14)), Theme.Left);
                string right = (rule.Attempts > 0 ? rule.Attempts + " blocked  ·  " : "") + rule.Created.ToString("MMM d, HH:mm");
                g.DrawString(right, Theme.UiSmall, Theme.Brush(rule.Attempts > 0 ? Theme.Good : Theme.TextFaint), new RectangleF(r.Right - Theme.F(160), r.Y + Theme.F(9), Theme.F(146), Theme.F(16)), Theme.Right);
            }
        }

        readonly BlockManager _blocks;
        readonly BlockList _list = new BlockList();
        readonly Func<BlockRule, string> _unblock;
        readonly FlatButton _unblockBtn, _allBtn;

        public BlocksForm(BlockManager blocks, Func<BlockRule, string> unblock)
        {
            _blocks = blocks;
            _unblock = unblock;
            Text = "AllScope: blocks";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel;
            ForeColor = Theme.Text;
            ClientSize = new Size(Theme.S(680), Theme.S(480));
            MinimumSize = new Size(Theme.S(520), Theme.S(320));

            var head = new Label
            {
                Text = "Blocks stay in place even when AllScope isn't running. Hostname blocks live in the Windows hosts file; app and address blocks are Windows Firewall rules named \"AllScope block …\".",
                Dock = DockStyle.Top, Height = Theme.S(58), Padding = new Padding(Theme.S(18), Theme.S(14), Theme.S(18), 0),
                ForeColor = Theme.TextDim, Font = Theme.UiSmall, BackColor = Theme.Panel
            };
            var bar = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(58), BackColor = Theme.Panel };
            _unblockBtn = new FlatButton("Unblock selected") { BackColor = Theme.Panel, On = true, OnColor = Theme.Good };
            _allBtn = new FlatButton("Remove all blocks") { BackColor = Theme.Panel };
            var close = new FlatButton("Close") { BackColor = Theme.Panel };
            bar.Controls.Add(_unblockBtn);
            bar.Controls.Add(_allBtn);
            bar.Controls.Add(close);
            bar.Resize += (s, e) =>
            {
                int h = Theme.S(34), y = (bar.Height - h) / 2, pad = Theme.S(18);
                int cw = Math.Max(Theme.S(80), close.PreferredWidth());
                close.SetBounds(bar.Width - pad - cw, y, cw, h);
                int uw = _unblockBtn.PreferredWidth();
                _unblockBtn.SetBounds(close.Left - Theme.S(10) - uw, y, uw, h);
                int aw = _allBtn.PreferredWidth();
                _allBtn.SetBounds(pad, y, aw, h);
            };
            _list.Dock = DockStyle.Fill;
            Controls.Add(_list);
            Controls.Add(bar);
            Controls.Add(head);

            close.Click += (s, e) => Close();
            _unblockBtn.Click += (s, e) => UnblockSelected();
            _allBtn.Click += (s, e) => UnblockAll();
            _list.RowDoubleClicked += (s, i) => UnblockSelected();
            Reload();
        }

        void Reload()
        {
            _list.Rules = _blocks.Rules().OrderByDescending(r => r.Created).ToList();
            _list.Count = _list.Rules.Count;
            if (_list.Count > 0 && _list.SelectedIndex < 0) _list.SetSelectedSilently(0);
            _unblockBtn.Enabled = _allBtn.Enabled = _list.Count > 0;
            _list.Invalidate();
        }

        void UnblockSelected()
        {
            int i = _list.SelectedIndex;
            if (i < 0 || i >= _list.Rules.Count) return;
            string err = _unblock(_list.Rules[i]);
            if (err != null) DarkDialog.Info(this, "Couldn't remove that block", err);
            Reload();
        }

        void UnblockAll()
        {
            var all = _blocks.Rules();
            if (all.Count == 0) return;
            if (!DarkDialog.Confirm(this, "Remove all " + all.Count + " blocks?", "Every hosts-file entry and firewall rule AllScope added will be removed.", null, "Remove all", Theme.Warn)) return;
            var errors = new List<string>();
            foreach (var r in all) { string e = _unblock(r); if (e != null) errors.Add(r.Label + ": " + e); }
            if (errors.Count > 0) DarkDialog.Info(this, "Some blocks couldn't be removed", string.Join("\n", errors));
            Reload();
        }
    }
}
