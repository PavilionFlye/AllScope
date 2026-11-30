using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using MemScope.Core;
using MemScope.Platform;

namespace MemScope.UI
{
    internal abstract class CardBase : Panel
    {
        protected Color Stripe = Theme.Accent;
        protected CardBase() { BackColor = Theme.Card; DoubleBuffered = true; }
        public abstract void Relayout();
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            AllScope.Theme.Quality(g);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            AllScope.Theme.FillRound(g, BackColor, r, AllScope.Theme.F(8));
            AllScope.Theme.DrawRound(g, Theme.Border, 1f, r, AllScope.Theme.F(8));
            g.FillRectangle(AllScope.Theme.Brush(Stripe), 0, AllScope.Theme.F(8), AllScope.Theme.F(3), Height - AllScope.Theme.F(16));
        }
    }

    internal sealed class InfoCard : CardBase
    {
        private readonly Label _t, _d;
        public InfoCard(string title, string detail, Color c)
        {
            Stripe = c;
            _t = new Label { Text = title, Font = Ui.Bold, ForeColor = Theme.Header, AutoSize = false };
            _d = new Label { Text = detail, Font = Ui.Body, ForeColor = Theme.Text, AutoSize = false };
            Controls.Add(_t); Controls.Add(_d);
        }
        public override void Relayout()
        {
            int x = 16, w = Width - 32, y = 10;
            _t.SetBounds(x, y, w, Ui.TextHeight(_t.Text, _t.Font, w)); y = _t.Bottom + 4;
            _d.SetBounds(x, y, w, Ui.TextHeight(_d.Text, _d.Font, w)); y = _d.Bottom + 10;
            Height = y;
        }
    }

    /// <summary>One finding: what it is, why, and buttons for the fixes (each one asks before doing anything).</summary>
    internal sealed class FindingCard : CardBase
    {
        public event Action<ActionKind, Finding, AppGroup> ActionClicked;
        private readonly Label _chip, _title, _detail;
        private readonly List<Button> _buttons = new List<Button>();

        public static string Label(ActionKind k)
        {
            switch (k)
            {
                case ActionKind.CloseApp: return "Close it";
                case ActionKind.EndProcess: return "End it";
                case ActionKind.RestartApp: return "Restart it";
                case ActionKind.TrimMemory: return "Trim memory";
                case ActionKind.DisableStartup: return "Don't start with Windows";
                case ActionKind.RestartService: return "Restart the service";
                case ActionKind.OpenLocation: return "Open file location";
                case ActionKind.FindDriver: return "Find the driver";
                case ActionKind.OpenDeviceManager: return "Device Manager";
                case ActionKind.WslShutdown: return "Shut down WSL";
                case ActionKind.BrowserTaskManager: return "Which tab is it?";
                default: return k.ToString();
            }
        }

        private static readonly Font TitleFont = AllScope.Theme.Font(10.5f, true);
        private Finding _f; private AppGroup _g; private int _index;

        /// <summary>Same finding in a newer analysis: act on the newer objects.</summary>
        /// <summary>Points the card at the latest analysis of the same finding; true if its text changed (needs a relayout).</summary>
        public bool Rebind(List<Finding> fs, List<AppGroup> groups)
        {
            if (_index >= fs.Count) return false;
            _f = fs[_index]; _g = groups.FirstOrDefault(x => x.Group == _f.Group);
            bool changed = _title.Text != _f.Title || _detail.Text != _f.Detail;
            if (changed) { _title.Text = _f.Title; _detail.Text = _f.Detail; }
            return changed;
        }

        public FindingCard(Finding f, AppGroup g, int index)
        {
            _f = f; _g = g; _index = index;
            Stripe = Theme.Sev(f.Sev);
            _chip = new Label { Text = Theme.SevName(f.Sev), Font = Ui.Chip, ForeColor = Theme.Sev(f.Sev), AutoSize = true, BackColor = Color.Transparent };
            _title = new Label { Text = f.Title, Font = TitleFont, ForeColor = Theme.Header, AutoSize = false };
            _detail = new Label { Text = f.Detail, Font = Ui.Body, ForeColor = Theme.Text, AutoSize = false };
            Controls.Add(_chip); Controls.Add(_title); Controls.Add(_detail);
            if (f.Sev == Severity.Info) BackColor = Theme.Panel;
            bool first = true;
            foreach (var k in f.Actions.Distinct())
            {
                var b = Ui.Btn(Label(k), first && MemActions.NeedsConfirm(k));
                if (MemActions.NeedsConfirm(k)) first = false;
                var kk = k;
                b.Click += (s, e) => ActionClicked?.Invoke(kk, _f, _g);
                _buttons.Add(b); Controls.Add(b);
            }
        }

        public override void Relayout()
        {
            int x = 16, w = Width - 32, y = 10;
            _chip.Location = new Point(x, y); y += _chip.PreferredHeight + 2;
            _title.SetBounds(x, y, w, Ui.TextHeight(_title.Text, _title.Font, w)); y = _title.Bottom + 3;
            _detail.SetBounds(x, y, w, Ui.TextHeight(_detail.Text, _detail.Font, w)); y = _detail.Bottom + 8;
            int bx = x;
            foreach (var b in _buttons)
            {
                var sz = b.PreferredSize; sz.Height = Math.Max(sz.Height, 28);
                if (bx + sz.Width > x + w && bx > x) { bx = x; y += sz.Height + 6; }
                b.SetBounds(bx, y, sz.Width, sz.Height);
                bx += sz.Width + 8;
            }
            if (_buttons.Count > 0) y += _buttons.Max(b => b.Height) + 10; else y += 2;
            Height = y;
        }
    }

    /// <summary>The four numbers at the top of the Overview tab.</summary>
    internal sealed class Tiles : Control
    {
        private MemSession _s; private MemAnalysis _a; private MemMonitor _m;
        private readonly Font _cap = AllScope.Theme.Font(8.25f), _big = AllScope.Theme.Font(17f, true), _sub = AllScope.Theme.Font(8.25f);

        public Tiles()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }

        public void Set(MemSession s, MemAnalysis a, MemMonitor m) { _s = s; _a = a; _m = m; Invalidate(); }

        /// <summary>Which tile was clicked (0 RAM, 1 committed, 2 reads from disk, 3 could free).</summary>
        public event Action<int> TileClicked;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int pad = AllScope.Theme.S(10), w = (Width - pad * 3) / 4;
            int i = Math.Min(3, e.X / Math.Max(1, w + pad));
            TileClicked?.Invoke(i);
            base.OnMouseClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int pad = AllScope.Theme.S(10), w = (Width - pad * 3) / 4;
            Cursor = e.X / Math.Max(1, w + pad) == 2 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void Dispose(bool disposing) { if (disposing) { _cap.Dispose(); _big.Dispose(); _sub.Dispose(); } base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            bool has = _s != null && _s.Sys.Count > 0;
            var x = has ? _s.Sys[_s.Sys.Count - 1] : default(SysMem);
            var tiles = new List<Tuple<string, string, string, Color>>();
            if (!has)
            {
                tiles.Add(Tuple.Create("RAM IN USE", "–", "waiting for the first sample", Theme.Muted));
                tiles.Add(Tuple.Create("COMMITTED", "–", "", Theme.Muted));
                tiles.Add(Tuple.Create("READS FROM DISK", "–", "", Theme.Muted));
                tiles.Add(Tuple.Create("COULD FREE", "–", "", Theme.Muted));
            }
            else
            {
                double pct = x.TotalPhys > 0 ? 100.0 * x.InUse / x.TotalPhys : 0;
                tiles.Add(Tuple.Create("RAM IN USE", Math.Round(pct) + "%", TimeUtil.Bytes(x.InUse) + " of " + TimeUtil.Bytes(x.TotalPhys) + " · " + TimeUtil.Bytes(x.AvailPhys) + " available", pct >= 90 ? Theme.Bad : pct >= 80 ? Theme.Warn : Theme.Text));
                tiles.Add(Tuple.Create("COMMITTED", TimeUtil.Bytes(x.CommitUsed), x.CommitLimit > 0 ? Math.Round(x.CommitPct) + "% of the " + TimeUtil.Bytes(x.CommitLimit) + " limit (RAM + page file)" : "", x.CommitPct >= 90 ? Theme.Bad : x.CommitPct >= 80 ? Theme.Warn : Theme.Text));
                float hf = float.IsNaN(x.HardFaultsPerSec) ? -1 : x.HardFaultsPerSec;
                // "Pages read from disk" counts the page file AND programs loading files. Only with RAM short is it the page file.
                bool short_ = x.AvailPct < 10 || x.CommitPct > 90;
                tiles.Add(Tuple.Create("READS FROM DISK", hf < 0 ? "?" : Math.Round(hf) + "/s",
                    hf < 0 ? "" : hf >= 300 && short_ ? "RAM is short: from the page file (stutter)" : hf >= 50 && short_ ? "some paging: RAM is getting short" : hf >= 50 ? "programs loading files; RAM is fine · click" : "fine · click to see what reads",
                    hf >= 300 && short_ ? Theme.Bad : hf >= 50 && short_ ? Theme.Warn : Theme.Good));
                double free = _a != null ? _a.ReclaimableBytes : 0;
                tiles.Add(Tuple.Create("COULD FREE", _a == null ? "…" : free >= 50L << 20 ? "≈" + TimeUtil.Bytes(free) : "nothing much", _a == null ? "analyzing" : free >= 50L << 20 ? "from idle apps and leaks (see Clean up)" : "no idle apps or leaks found", free >= 1L << 30 ? Theme.Accent : Theme.Text));
            }
            AllScope.Theme.Quality(g);
            int n = tiles.Count, pad = AllScope.Theme.S(10), w = (Width - pad * (n - 1)) / n;
            for (int i = 0; i < n; i++)
            {
                var r = new Rectangle(i * (w + pad), 0, w - 1, Height - 1);
                AllScope.Theme.FillRound(g, Theme.Card, r, AllScope.Theme.F(8));
                AllScope.Theme.DrawRound(g, Theme.Border, 1f, r, AllScope.Theme.F(8));
                g.FillRectangle(AllScope.Theme.Brush(AllScope.Theme.A(tiles[i].Item4 == Theme.Text ? Theme.Accent : tiles[i].Item4, 200)), r.X, r.Y + AllScope.Theme.F(10), AllScope.Theme.F(3), r.Height - AllScope.Theme.F(20));
                int sx = r.X + AllScope.Theme.S(14);
                TextRenderer.DrawText(g, tiles[i].Item1, AllScope.Theme.TinyBold, new Point(sx, r.Y + AllScope.Theme.S(9)), AllScope.Theme.TextFaint);
                TextRenderer.DrawText(g, tiles[i].Item2, AllScope.Theme.Stat, new Point(sx - AllScope.Theme.S(2), r.Y + AllScope.Theme.S(24)), tiles[i].Item4);
                TextRenderer.DrawText(g, tiles[i].Item3, AllScope.Theme.UiSmall, new Rectangle(sx, r.Y + AllScope.Theme.S(52), r.Width - AllScope.Theme.S(20), AllScope.Theme.S(18)), Theme.Muted, TextFormatFlags.EndEllipsis);
            }
        }
    }
}
