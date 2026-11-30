using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using MemScope.Core;
using MemScope.Platform;

namespace MemScope.UI
{
    internal static class Ui
    {
        public static readonly Font Body = AllScope.Theme.Font(9.5f);
        public static readonly Font Bold = AllScope.Theme.Font(9.5f, true);
        public static readonly Font Title = AllScope.Theme.Font(12f, true);
        public static readonly Font Small = AllScope.Theme.Font(8.5f);
        public static readonly Font Chip = AllScope.Theme.Font(7.5f, true);
        public static readonly Font Mono = new Font("Consolas", 9f * AllScope.Theme.TextScale);

        public static int TextHeight(string text, Font f, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, f, new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height + 2;
        }

        public static Label Wrap(Control parent, string text, Font f, Color c, int x, ref int y, int width, int gapAfter = 6)
        {
            var l = new Label { Text = text, Font = f, ForeColor = c, Location = new Point(x, y), Size = new Size(width, TextHeight(text, f, width)), AutoSize = false, BackColor = Color.Transparent };
            parent.Controls.Add(l);
            y += l.Height + gapAfter;
            return l;
        }

        public static Button Btn(string text, bool primary = false)
        {
            var b = new AllScope.DarkButton(text, primary) { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            return b;
        }
    }

    /// <summary>Shows exactly what an action will do and asks before doing it.</summary>
    internal sealed class ConfirmForm : Form
    {
        public static string Verb(ActionKind k)
        {
            switch (k)
            {
                case ActionKind.CloseApp: return "Close it";
                case ActionKind.EndProcess: return "End it";
                case ActionKind.RestartApp: return "Restart it";
                case ActionKind.TrimMemory: return "Trim it";
                case ActionKind.DisableStartup: return "Turn it off";
                case ActionKind.RestartService: return "Restart service";
                case ActionKind.WslShutdown: return "Shut down WSL";
                default: return "OK";
            }
        }

        public ConfirmForm(ActionPlan p)
        {
            Text = "AllScope";
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Bg; Font = Ui.Body;
            AutoScaleMode = AutoScaleMode.None;
            int W = AllScope.Theme.S(560), x = AllScope.Theme.S(20), w = W - 2 * x, y = AllScope.Theme.S(18);
            Ui.Wrap(this, p.Title, Ui.Title, Theme.Header, x, ref y, w, 10);
            if (!string.IsNullOrEmpty(p.What)) Ui.Wrap(this, p.What, Ui.Body, Theme.Text, x, ref y, w, 8);
            if (p.Targets.Count > 0)
            {
                var lines = p.Targets.OrderByDescending(t => t.Private).Take(14)
                    .Select(t => t.Name + ".exe   pid " + t.Pid + "   " + TimeUtil.Bytes(t.Private) + (t.HasWindow ? "   (has a window)" : "")).ToList();
                if (p.Targets.Count > 14) lines.Add("… and " + (p.Targets.Count - 14) + " more");
                var tb = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = Ui.Mono, Text = string.Join("\r\n", lines), Location = new Point(x, y), Size = new Size(w, Math.Min(14, lines.Count) * Ui.Mono.Height + AllScope.Theme.S(10)), BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                Controls.Add(tb); y += tb.Height + 10;
            }
            if (!string.IsNullOrEmpty(p.Caveat))
            {
                var box = new Panel { Location = new Point(x, y), BackColor = Theme.CaveatBg };
                int by = 8;
                Ui.Wrap(box, p.Caveat, Ui.Body, Theme.CaveatText, 10, ref by, w - 20, 0);
                box.Size = new Size(w, by + 8);
                Controls.Add(box); y += box.Height + 10;
            }
            if (!p.CanRun)
            {
                var box = new Panel { Location = new Point(x, y), BackColor = Theme.ErrorBg };
                int by = 8;
                Ui.Wrap(box, p.WhyNot, Ui.Bold, Theme.Bad, 10, ref by, w - 20, 0);
                box.Size = new Size(w, by + 8);
                Controls.Add(box); y += box.Height + 10;
            }
            var ok = Ui.Btn(p.NeedsAdmin ? "Continue (opens an admin PowerShell window)" : Verb(p.Kind), true);
            ok.DialogResult = DialogResult.OK; ok.Enabled = p.CanRun;
            var cancel = Ui.Btn(p.CanRun ? "Cancel" : "Close"); cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(ok); Controls.Add(cancel);
            y += 6;
            ok.PerformLayout(); cancel.PerformLayout();
            cancel.Location = new Point(W - x - cancel.PreferredSize.Width, y);
            ok.Location = new Point(cancel.Left - 8 - ok.PreferredSize.Width, y);
            ok.Visible = p.CanRun;
            AcceptButton = p.CanRun ? ok : cancel; CancelButton = cancel;
            ClientSize = new Size(W, y + Math.Max(ok.PreferredSize.Height, 30) + 16);
            AllScope.DarkUi.PrepareDialog(this);
        }
    }

    /// <summary>What happened, with an Undo button where one exists.</summary>
    internal sealed class ResultsForm : Form
    {
        public event Action Changed;

        public ResultsForm(List<KeyValuePair<string, ActionResult>> results)
        {
            Text = "AllScope";
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Bg; Font = Ui.Body;
            AutoScaleMode = AutoScaleMode.None;
            int W = AllScope.Theme.S(600), x = AllScope.Theme.S(20), w = W - 2 * x, y = AllScope.Theme.S(16);
            Ui.Wrap(this, results.Count == 1 ? "Done" : "Done: " + results.Count(r => r.Value.Ok) + " of " + results.Count + " worked", Ui.Title, Theme.Header, x, ref y, w, 8);
            var scroll = new Panel { Location = new Point(x, y), Width = w, AutoScroll = true };
            int sy = 0;
            foreach (var kv in results)
            {
                var r = kv.Value;
                Ui.Wrap(scroll, (r.Ok ? "✔  " : "✖  ") + kv.Key, Ui.Bold, r.Ok ? Theme.Good : Theme.Bad, 0, ref sy, w - 24, 2);
                var msg = Ui.Wrap(scroll, r.Message, Ui.Body, Theme.Text, 22, ref sy, w - 46, 4);
                if (r.Undo != null && !string.IsNullOrEmpty(r.UndoLabel))
                {
                    var b = Ui.Btn(r.UndoLabel); b.Location = new Point(22, sy); scroll.Controls.Add(b);
                    var res = r;
                    b.Click += (s, e) =>
                    {
                        var u = res.Undo();
                        if (u.AdminScript != null) MemoryView.RunAdmin(this, u.AdminTitle, u.AdminScript);
                        b.Enabled = false; b.Text = u.Ok ? "Undone" : "Undo failed";
                        if (!u.Ok) AllScope.DarkDialog.Info(this, "Couldn't undo it", u.Message);
                        Changed?.Invoke();
                    };
                    sy += Math.Max(b.PreferredSize.Height, 28) + 4;
                }
                sy += 8;
            }
            scroll.Height = Math.Min(sy, 420);
            Controls.Add(scroll);
            y += scroll.Height + 8;
            var ok = Ui.Btn("OK", true); ok.DialogResult = DialogResult.OK; Controls.Add(ok);
            ok.Location = new Point(W - x - ok.PreferredSize.Width, y);
            AcceptButton = ok; CancelButton = ok;
            ClientSize = new Size(W, y + Math.Max(ok.PreferredSize.Height, 30) + 14);
            AllScope.DarkUi.PrepareDialog(this);
        }
    }

    /// <summary>One checklist of suggested clean-ups. Nothing runs until you press the button; each line can be unticked.</summary>
    internal sealed class CleanupForm : Form
    {
        public readonly List<ActionPlan> Selected = new List<ActionPlan>();
        private readonly List<KeyValuePair<CheckBox, ActionPlan>> _rows = new List<KeyValuePair<CheckBox, ActionPlan>>();
        private readonly Label _sum;
        private readonly Button _go;

        public sealed class Proposal { public ActionPlan Plan; public bool Checked; public string Why = ""; }

        public static List<Proposal> Propose(MemAnalysis a)
        {
            var res = new List<Proposal>();
            if (a == null) return res;
            var s = a.Session;
            var done = new HashSet<string>();
            Func<string, AppGroup> G = name => a.Groups.FirstOrDefault(x => x.Group == name);
            foreach (var f in a.Findings.Where(f => f.Group != null).OrderBy(f => f.Sev))
            {
                var g = G(f.Group);
                if (g == null || g.IsSystem && g.Group != "explorer") continue;
                switch (f.Kind)
                {
                    case FindingKind.IdleBackground:
                        if (f.Actions.Contains(ActionKind.WslShutdown)) Add(res, done, MemActions.Plan(ActionKind.WslShutdown, g, f, s), true, f.Title);
                        else if (g.Running) Add(res, done, MemActions.Plan(ActionKind.CloseApp, g, f, s), true, f.Title);
                        if (g.Startup != null && g.Startup.Enabled) Add(res, done, MemActions.Plan(ActionKind.DisableStartup, g, f, s), true, "So it doesn't come back next time you sign in.");
                        break;
                    case FindingKind.MemoryLeak:
                    case FindingKind.HandleLeak:
                    case FindingKind.GdiLeak:
                        if (f.Actions.Contains(ActionKind.RestartService)) Add(res, done, MemActions.Plan(ActionKind.RestartService, g, f, s), false, f.Title);
                        else if (f.Actions.Contains(ActionKind.RestartApp)) Add(res, done, MemActions.Plan(ActionKind.RestartApp, g, f, s), false, f.Title);
                        break;
                    case FindingKind.Hog:
                        if (g.Running && f.Actions.Contains(ActionKind.CloseApp)) Add(res, done, MemActions.Plan(ActionKind.CloseApp, g, f, s), false, f.Title);
                        break;
                }
            }
            return res;
        }

        private static void Add(List<Proposal> res, HashSet<string> done, ActionPlan p, bool check, string why)
        {
            string key = p.Kind + "|" + (p.Group != null ? p.Group.Group : "");
            if (!done.Add(key)) return;
            if (p.Kind == ActionKind.RestartApp && done.Contains(ActionKind.CloseApp + "|" + p.Group.Group)) return;
            res.Add(new Proposal { Plan = p, Checked = check && (p.CanRun || p.WhyNot.StartsWith("This is an example")), Why = why });
        }

        public CleanupForm(List<Proposal> props, bool example)
        {
            Text = "AllScope – Clean up memory";
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Bg; Font = Ui.Body;
            AutoScaleMode = AutoScaleMode.None;
            int W = AllScope.Theme.S(680), x = AllScope.Theme.S(20), w = W - 2 * x, y = AllScope.Theme.S(16);
            Ui.Wrap(this, "Clean up", Ui.Title, Theme.Header, x, ref y, w, 4);
            Ui.Wrap(this, props.Count == 0 ? "Nothing to clean up right now: no idle background apps, leaks or oversized apps were found." :
                "Tick what you want AllScope to do. Pre-ticked items are apps you haven't used this session. Leaks and big apps you may be using are left unticked. Nothing happens until you press the button.",
                Ui.Body, Theme.Text, x, ref y, w, 10);
            if (example)
            {
                var box = new Panel { Location = new Point(x, y), BackColor = Theme.InfoBg };
                int by = 6; Ui.Wrap(box, "Example session: this shows what the list looks like. Nothing on your PC will be changed.", Ui.Bold, Theme.Accent, 10, ref by, w - 20, 0);
                box.Size = new Size(w, by + 6); Controls.Add(box); y += box.Height + 8;
            }
            var scroll = new Panel { Location = new Point(x, y), Width = w, AutoScroll = true, BackColor = Theme.Panel };
            int sy = 8;
            foreach (var pr in props)
            {
                var p = pr.Plan;
                var cb = new CheckBox { Text = p.Title + (p.Bytes > 0 ? "  ·  " + TimeUtil.Bytes(p.Bytes) : ""), Font = Ui.Bold, Checked = pr.Checked, Location = new Point(8, sy), AutoSize = true, Enabled = p.CanRun || example, BackColor = Color.Transparent };
                scroll.Controls.Add(cb); sy += Math.Max(cb.PreferredSize.Height, 22) + 1;
                string why = pr.Why.Trim();
                if (why.Length > 0 && ".!?".IndexOf(why[why.Length - 1]) < 0) why += ".";
                string txt = why + (p.What.Length > 0 ? " " + p.What : "");
                if (!p.CanRun && !example) txt = p.WhyNot;
                Ui.Wrap(scroll, txt, Ui.Small, Theme.Muted, 28, ref sy, w - 60, 2);
                if (p.Caveat.Length > 0 && p.CanRun) Ui.Wrap(scroll, p.Caveat, Ui.Small, Theme.CaveatText, 28, ref sy, w - 60, 2);
                sy += 10;
                _rows.Add(new KeyValuePair<CheckBox, ActionPlan>(cb, p));
                cb.CheckedChanged += (s, e) => Update();
            }
            scroll.Height = Math.Max(40, Math.Min(sy, 440));
            Controls.Add(scroll); y += scroll.Height + 10;
            _sum = new Label { Location = new Point(x, y), Size = new Size(w, 20), AutoSize = false, Font = Ui.Body, ForeColor = Theme.Text };
            Controls.Add(_sum);
            y += 26;
            var cancel = Ui.Btn("Cancel"); cancel.DialogResult = DialogResult.Cancel;
            _go = Ui.Btn("Do the ticked items", true); _go.DialogResult = DialogResult.OK;
            Controls.Add(cancel); Controls.Add(_go);
            cancel.Location = new Point(W - x - cancel.PreferredSize.Width, y);
            _go.Location = new Point(cancel.Left - 8 - _go.PreferredSize.Width, y);
            AcceptButton = _go; CancelButton = cancel;
            ClientSize = new Size(W, y + Math.Max(_go.PreferredSize.Height, 30) + 16);
            AllScope.DarkUi.PrepareDialog(this);
            _go.Click += (s, e) => { Selected.Clear(); Selected.AddRange(_rows.Where(r => r.Key.Checked).Select(r => r.Value)); };
            if (example) _go.Enabled = false;
            Update();
        }

        private new void Update()
        {
            var sel = _rows.Where(r => r.Key.Checked).Select(r => r.Value).ToList();
            long bytes = sel.Where(p => p.Kind != ActionKind.DisableStartup && p.Kind != ActionKind.TrimMemory).Sum(p => p.Bytes);
            bool admin = sel.Any(p => p.NeedsAdmin);
            _sum.Text = sel.Count == 0 ? "Nothing ticked." : sel.Count + " item(s) ticked" + (bytes > 0 ? ", about " + TimeUtil.Bytes(bytes) + " given back" : "") + (admin ? ". Some run in a visible administrator PowerShell window." : ".");
            if (_go != null) _go.Enabled = sel.Any(p => p.CanRun);
        }
    }
}
