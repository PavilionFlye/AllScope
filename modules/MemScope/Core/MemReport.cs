using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MemScope.Core
{
    public enum LineStyle { Title, Subtitle, Heading, Text, Bullet, Step, Good, Warn, Bad, Muted, Mono }

    public sealed class ReportLine
    {
        public LineStyle Style;
        public string Text;
        public ReportLine(LineStyle s, string t) { Style = s; Text = t; }
    }

    public static class MemReport
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public static string ActionName(ActionKind k)
        {
            switch (k)
            {
                case ActionKind.CloseApp: return "Close it";
                case ActionKind.EndProcess: return "End process";
                case ActionKind.RestartApp: return "Restart it";
                case ActionKind.TrimMemory: return "Trim its memory";
                case ActionKind.DisableStartup: return "Stop it starting with Windows";
                case ActionKind.RestartService: return "Restart the service";
                case ActionKind.OpenLocation: return "Open file location";
                case ActionKind.FindDriver: return "Find the driver";
                case ActionKind.OpenDeviceManager: return "Open Device Manager";
                case ActionKind.WslShutdown: return "Shut down WSL";
                case ActionKind.BrowserTaskManager: return "Use the browser's Task Manager (Shift+Esc)";
                default: return k.ToString();
            }
        }

        public static List<ReportLine> Build(MemAnalysis a)
        {
            var L = new List<ReportLine>();
            Action<LineStyle, string> add = (st, t) => L.Add(new ReportLine(st, t));
            var s = a.Session;
            var x = a.Latest;
            if (s.IsExample) { add(LineStyle.Muted, "EXAMPLE (simulated data): " + s.ExampleDescription); add(LineStyle.Text, ""); }
            bool problems = a.Findings.Any(f => f.Sev <= Severity.Medium && f.Kind != FindingKind.IdleBackground);
            add(problems ? LineStyle.Title : LineStyle.Good, a.Headline);
            add(LineStyle.Muted, string.Format(IC, "Tracked {0} · {1} RAM · now {2} in use, {3} available ({4} of it cache) · committed {5} of {6}",
                TimeUtil.Duration(a.Seconds), TimeUtil.Bytes(x.TotalPhys), TimeUtil.Bytes(x.InUse), TimeUtil.Bytes(x.AvailPhys),
                x.Standby >= 0 ? TimeUtil.Bytes(x.Standby) : "?", TimeUtil.Bytes(x.CommitUsed), TimeUtil.Bytes(x.CommitLimit)));
            add(LineStyle.Text, "");

            var attention = a.Findings.Where(f => f.Sev <= Severity.Low).ToList();
            if (attention.Count > 0)
            {
                add(LineStyle.Heading, "Needs attention");
                foreach (var f in attention)
                {
                    add(f.Sev == Severity.High ? LineStyle.Bad : f.Sev == Severity.Medium ? LineStyle.Warn : LineStyle.Text, SevLabel(f.Sev) + f.Title);
                    add(LineStyle.Bullet, f.Detail);
                    var acts = f.Actions.Where(k => k != ActionKind.OpenLocation).Select(ActionName).ToList();
                    if (acts.Count > 0) add(LineStyle.Muted, "      Fix (Apps tab): " + string.Join(" · ", acts));
                }
                if (a.ReclaimableBytes >= 100 * (1 << 20))
                    add(LineStyle.Muted, "Closing the background apps you never used would free about " + TimeUtil.Bytes(a.ReclaimableBytes) + ".");
                add(LineStyle.Text, "");
            }

            var info = a.Findings.Where(f => f.Sev == Severity.Info).ToList();
            if (info.Count > 0)
            {
                add(LineStyle.Heading, "Good to know");
                foreach (var f in info) { add(LineStyle.Good, f.Title); add(LineStyle.Bullet, f.Detail); }
                add(LineStyle.Text, "");
            }

            add(LineStyle.Heading, "Memory right now");
            add(LineStyle.Mono, string.Format(IC, "In use        {0,9}   ({1:0}% of {2})", TimeUtil.Bytes(x.InUse), 100.0 * x.InUse / Math.Max(1, x.TotalPhys), TimeUtil.Bytes(x.TotalPhys)));
            add(LineStyle.Mono, string.Format(IC, "Available     {0,9}   free {1} + cache {2} (cache is given back instantly)", TimeUtil.Bytes(x.AvailPhys), x.Free >= 0 ? TimeUtil.Bytes(x.Free) : "?", x.Standby >= 0 ? TimeUtil.Bytes(x.Standby) : "?"));
            add(LineStyle.Mono, string.Format(IC, "Committed     {0,9}   of {1} limit (RAM + page file) = {2:0}%", TimeUtil.Bytes(x.CommitUsed), TimeUtil.Bytes(x.CommitLimit), x.CommitPct));
            add(LineStyle.Mono, string.Format(IC, "Compressed    {0,9}   (Windows squeezes rarely used memory instead of paging it out)", x.Compressed > 0 ? TimeUtil.Bytes(x.Compressed) : "?"));
            add(LineStyle.Mono, string.Format(IC, "Drivers       {0,9}   non-paged {1}, paged {2}", TimeUtil.Bytes(x.PoolNonpaged + x.PoolPaged), TimeUtil.Bytes(x.PoolNonpaged), TimeUtil.Bytes(x.PoolPaged)));
            add(LineStyle.Mono, string.Format(IC, "Lowest available during tracking: {0:0}% · peak commit {1:0}%", a.MinAvailPct, a.MaxCommitPct));
            add(LineStyle.Text, "");

            add(LineStyle.Heading, "Biggest apps");
            foreach (var g in a.Groups.Where(g => g.Running).Take(10))
            {
                string used = g.ForegroundSamples > 0 ? "used " + Ago(a.ToMs - g.LastForegroundMs) : "not used while tracked";
                add(LineStyle.Mono, string.Format(IC, "{0,-30} {1,9}  {2,3} proc  {3}{4}", Trunc(g.Display, 30), TimeUtil.Bytes(g.NowPrivate), g.NowCount, used, g.Findings.Any(f => f.Sev <= Severity.Medium) ? "  ◄" : ""));
            }
            add(LineStyle.Muted, "Sizes are private memory (what an app has claimed for itself), which is what leaks grow. Task Manager's default column shows something slightly different.");
            add(LineStyle.Text, "");

            if (a.HasPoolTags && a.PoolTags.Count > 0)
            {
                add(LineStyle.Heading, "Driver memory (pool tags)");
                foreach (var p in a.PoolTags.Take(6))
                    add(LineStyle.Mono, string.Format(IC, "'{0}' {1,-9} {2,9}  {3,6:+0;-0;0} MB/h  {4}", p.Tag, p.Nonpaged ? "nonpaged" : "paged", TimeUtil.Bytes(p.Now), p.SlopeMBh, p.Drivers));
                add(LineStyle.Text, "");
            }

            add(LineStyle.Heading, "Notes");
            add(LineStyle.Bullet, "Leak detection needs time: an app is only called leaking after 90+ minutes of steady growth that isn't levelling off. Leave tracking running for a day (it can sit in the tray) for the most reliable results.");
            add(LineStyle.Bullet, "Growth while you're actively using an app (opening tabs, loading a game level) is treated as normal use, not a leak.");
            add(LineStyle.Bullet, "AllScope never wipes the standby cache or trims everything at once like 'RAM cleaner' tools; that only makes the next launch slower. It only trims memory of idle apps you choose.");
            return L;
        }

        private static string SevLabel(Severity s) { return s == Severity.High ? "HIGH · " : s == Severity.Medium ? "MEDIUM · " : "LOW · "; }
        private static string Trunc(string s, int n) { return s.Length <= n ? s : s.Substring(0, n - 1) + "…"; }
        public static string Ago(long ms) { return ms < 120000 ? "just now" : TimeUtil.Duration(ms / 1000.0) + " ago"; }

        public static string ToPlainText(List<ReportLine> lines, string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine(title).AppendLine(new string('=', Math.Min(78, title.Length))).AppendLine();
            foreach (var l in lines)
            {
                switch (l.Style)
                {
                    case LineStyle.Heading: sb.AppendLine().AppendLine(l.Text.ToUpperInvariant()).AppendLine(new string('-', Math.Min(78, l.Text.Length))); break;
                    case LineStyle.Bullet: sb.AppendLine("    " + l.Text); break;
                    case LineStyle.Good: sb.AppendLine("  OK  " + l.Text); break;
                    case LineStyle.Warn: sb.AppendLine("  !   " + l.Text); break;
                    case LineStyle.Bad: sb.AppendLine("  !!  " + l.Text); break;
                    default: sb.AppendLine(l.Text); break;
                }
            }
            return sb.ToString();
        }
    }
}
