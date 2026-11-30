using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DropScope.Core
{
    public enum LineStyle { Title, Subtitle, Heading, Text, Bullet, Step, Good, Warn, Bad, Muted, Bar, Mono }

    public sealed class ReportLine
    {
        public LineStyle Style;
        public string Text = "";
        public double Value;      // for Bar (0..1)
        public string Label = ""; // for Bar
        public ReportLine(LineStyle st, string text) { Style = st; Text = text; }
    }

    /// <summary>Builds the human-readable diagnosis (shown in the app and exported as text).</summary>
    public static class ReportBuilder
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public static List<ReportLine> Build(AnalysisResult r)
        {
            var L = new List<ReportLine>();
            var s = r.Session;
            var t = s.Topology;
            Action<LineStyle, string> add = (st, x) => L.Add(new ReportLine(st, x));
            Func<long, string> when = ms => s.ToLocal(ms).ToString("ddd MMM d, HH:mm:ss", IC);

            if (s.IsExample)
            {
                add(LineStyle.Muted, "EXAMPLE SCENARIO (simulated data): " + s.ExampleDescription);
                add(LineStyle.Text, "");
            }

            LineStyle headStyle = r.Healthy ? LineStyle.Good : (!r.EnoughData ? LineStyle.Warn : LineStyle.Title);
            add(headStyle, r.Headline);
            if (!r.Healthy || !r.EnoughData)
                add(LineStyle.Subtitle, "Confidence: " + r.Confidence + ". " + r.ConfidenceReason);
            else add(LineStyle.Subtitle, r.ConfidenceReason);

            double affected = r.Incidents.Sum(e => Math.Max(1, e.DurationSec));
            add(LineStyle.Muted, string.Format(IC, "Monitored {0} ({1} → {2}) · {3} incident(s) · {4:0.##}% of the time affected · {5} gap(s) (sleep/app closed)",
                TimeUtil.Duration(r.MonitoredSeconds), when(r.FromMs), when(r.ToMs), r.Incidents.Count, r.MonitoredSeconds > 0 ? 100 * affected / r.MonitoredSeconds : 0, r.Gaps));
            add(LineStyle.Text, "");

            // ---------------- suspects
            if (r.Culprits.Count > 0 && !(r.Healthy && r.Culprits.Sum(c => c.Score) < 5))
            {
                add(LineStyle.Heading, r.Healthy ? "Minor findings" : "Suspects (ranked): what it means and what to try");
                int rank = 0;
                foreach (var c in r.Culprits.Take(5))
                {
                    rank++;
                    L.Add(new ReportLine(LineStyle.Bar, c.Name) { Value = c.Share, Label = Math.Round(c.Share * 100).ToString(IC) + "%" });
                    // the top suspects get a plain explanation and their steps right here, not further down
                    bool detail = !r.Healthy && (rank == 1 || (rank == 2 && c.Share >= 0.2));
                    string meaning = detail ? Texts.Meaning(c.Culprit, t) : null;
                    if (meaning != null) add(LineStyle.Text, meaning);
                    foreach (var e in c.Evidence.Take(5)) add(LineStyle.Bullet, e);
                    if (detail && c.NextSteps.Count > 0)
                    {
                        add(LineStyle.Text, "Try, in this order:");
                        int n = 1;
                        foreach (var st in c.NextSteps) add(LineStyle.Step, (n++).ToString(IC) + ". " + st);
                    }
                    if (detail) add(LineStyle.Text, "");
                }
                if (!r.Healthy && r.Culprits.Count > 1 && r.Culprits[0].Share < 0.5)
                    add(LineStyle.Muted, "The percentages are how the evidence splits between suspects, not certainty. Under 50% means it can't fully tell them apart from your PC alone; the swap and A/B tests in the steps are what settle it.");
                var fx = Fixes.RecommendedFor(r);
                if (fx.Count > 0) add(LineStyle.Muted, "The Fixes tab can apply some of this for you (it shows the exact PowerShell first): " + string.Join("; ", fx.Select(f => f.Title)) + ".");
                add(LineStyle.Text, "");
            }
            if (r.Healthy)
            {
                add(LineStyle.Heading, "What to do next");
                add(LineStyle.Step, "1. Leave AllScope's connection monitoring running (it keeps going from the tray) until a bad day happens.");
                add(LineStyle.Step, "2. When you notice lag or a drop, click 'Mark a drop' so the tool can line your experience up with the data.");
                add(LineStyle.Step, "3. Re-run the diagnosis afterwards, or select just the bad period on the graph and diagnose that.");
                add(LineStyle.Text, "");
            }

            // ---------------- before / after changes
            if (r.Changes.Count > 0)
            {
                add(LineStyle.Heading, "Changes you made");
                foreach (var c in r.Changes)
                {
                    string head = when(c.TimeMs) + "  " + c.What;
                    if (c.AfterSeconds < 3600)
                    {
                        add(LineStyle.Text, head);
                        add(LineStyle.Muted, "    Need at least an hour of monitoring after the change to compare (have " + TimeUtil.Duration(c.AfterSeconds) + ").");
                        continue;
                    }
                    bool better = c.AfterPerHour < c.BeforePerHour * 0.5 && c.AfterLinkDrops * c.BeforeSeconds <= c.BeforeLinkDrops * c.AfterSeconds;
                    bool worse = c.AfterPerHour > c.BeforePerHour * 1.5 + 2;
                    add(better ? LineStyle.Good : worse ? LineStyle.Bad : LineStyle.Text, head + (better ? " (looks better)" : worse ? " (looks worse)" : " (no clear change yet)"));
                    add(LineStyle.Mono, string.Format(IC, "    before: {0,6:0.0} problem-sec/h, {1} incident(s), {2} link drop(s) in {3}", c.BeforePerHour, c.BeforeIncidents, c.BeforeLinkDrops, TimeUtil.Duration(c.BeforeSeconds)));
                    add(LineStyle.Mono, string.Format(IC, "    after:  {0,6:0.0} problem-sec/h, {1} incident(s), {2} link drop(s) in {3}", c.AfterPerHour, c.AfterIncidents, c.AfterLinkDrops, TimeUtil.Duration(c.AfterSeconds)));
                }
                add(LineStyle.Muted, "The adapter restart each change causes is ignored. Intermittent problems need many hours on both sides before a comparison means much; a calm evening can make anything look like a fix.");
                add(LineStyle.Text, "");
            }

            // ---------------- path breakdown
            add(LineStyle.Heading, "Where problems started (along the path)");
            foreach (var seg in r.Segments)
            {
                string detail = seg.Episodes + " incident(s), " + TimeUtil.Duration(seg.BadSeconds) + " affected" + (seg.LossSeconds > 0 ? ", " + TimeUtil.Duration(seg.LossSeconds) + " with packet loss" : "");
                if (seg.BackgroundWeight > 0) detail += ", steady loss ≈" + seg.BackgroundLossPct.ToString("0.0", IC) + "%";
                L.Add(new ReportLine(LineStyle.Bar, seg.Name + " — " + detail) { Value = seg.Share, Label = Math.Round(seg.Share * 100).ToString(IC) + "%" });
            }
            add(LineStyle.Muted, "How to read this: each incident is assigned to the first point on the path where trouble appears AND carries through to everything beyond it. A hop that's slow on its own but doesn't slow anything behind it is ignored.");
            add(LineStyle.Text, "");

            // ---------------- patterns
            var pats = new List<string>();
            foreach (var p in r.Periodic)
                pats.Add("Repeats about every " + TimeUtil.Duration(p.PeriodSec) + " (" + Math.Round(p.Fraction * 100) + "% of " + Texts.LayerName(p.Layer, t, r.HasNode, r.HasIsp) + " incidents fit). Regular timing points to something scheduled: software, a polling device, or mesh channel scans.");
            if (r.EveningPattern) pats.Add("ISP-side problems are " + r.EveningRatio.ToString("0.0", IC) + "× more frequent in the evening (6 pm–midnight), the classic congestion pattern.");
            if (r.BufferbloatShare > 0.3 && r.BufferbloatLift >= 2) pats.Add(Math.Round(r.BufferbloatShare * 100) + "% of ISP-side trouble happened while this PC was transferring heavily (" + r.BufferbloatLift.ToString("0.0", IC) + "× more than chance).");
            if (r.ProcessesDuringIncidents.Count > 0)
                pats.Add("Busy processes seen at incident starts: " + string.Join(", ", r.ProcessesDuringIncidents.OrderByDescending(x => x.Value).Take(5).Select(x => x.Key + " (" + x.Value + "×)")));
            string hourly = HourlySpark(r);
            if (hourly != null) pats.Add("Problems by hour of day (00→23): " + hourly);
            if (pats.Count > 0)
            {
                add(LineStyle.Heading, "Patterns");
                foreach (var p in pats) add(LineStyle.Bullet, p);
                add(LineStyle.Text, "");
            }

            // ---------------- windows logs
            add(LineStyle.Heading, "Windows event log");
            var se = r.SessionEvents.Where(kv => EventClassifier.IsNetworkFault(kv.Key)).OrderByDescending(kv => kv.Value).ToList();
            if (se.Count == 0) add(LineStyle.Good, "While monitoring: no network-related errors logged.");
            else add(LineStyle.Warn, "While monitoring: " + string.Join(", ", se.Select(kv => kv.Value + "× " + EventClassifier.Describe(kv.Key))));
            if (s.HistoryScanned || r.HistoryEvents.Count > 0)
            {
                var he = r.HistoryEvents.Where(kv => EventClassifier.IsNetworkFault(kv.Key)).OrderByDescending(kv => kv.Value).ToList();
                string days = r.HistoryDays > 0 ? r.HistoryDays + " days" : "30 days";
                if (he.Count == 0) add(LineStyle.Good, "Past " + days + " before monitoring: nothing network-related (link changes at boot/sleep/shutdown are ignored).");
                else add(LineStyle.Warn, "Past " + days + " before monitoring: " + string.Join(", ", he.Select(kv => kv.Value + "× " + EventClassifier.Describe(kv.Key))) + " (boot/sleep/shutdown-related link changes excluded).");
            }
            else add(LineStyle.Muted, "Past-30-day log scan not available for this session.");
            add(LineStyle.Text, "");

            // ---------------- adapter
            add(LineStyle.Heading, "Your network adapter");
            var nic = s.Nic;
            add(LineStyle.Text, (string.IsNullOrEmpty(nic.Description) ? "(unknown adapter)" : nic.Description) + (string.IsNullOrEmpty(nic.DriverVersion) ? "" : " · driver " + nic.DriverVersion + (string.IsNullOrEmpty(nic.DriverDate) ? "" : " (" + nic.DriverDate + ")")));
            if (r.SpeedsSeen.Count > 0)
            {
                string sp = string.Join(", ", r.SpeedsSeen.Select(x => x >= 1000 ? (x / 1000.0).ToString("0.#", IC) + " Gbps" : x.ToString("0", IC) + " Mbps"));
                add(r.SpeedsSeen.Count > 1 ? LineStyle.Bad : LineStyle.Good, "Link speed(s) seen: " + sp + (r.SpeedsSeen.Count > 1 ? " (speed changed; see suspects)" : " (stable)"));
            }
            add(r.LinkFlaps > 0 ? LineStyle.Bad : LineStyle.Good, "Link drops while monitoring: " + r.LinkFlaps + (r.AdapterMissingSeconds > 0 ? " · adapter vanished for " + TimeUtil.Duration(r.AdapterMissingSeconds) : ""));
            add(r.InErrors > 0 ? LineStyle.Warn : LineStyle.Good, "Receive errors: " + r.InErrors + " · discarded packets: " + r.Discards);
            if (nic.EeeEnabled.HasValue) add(nic.EeeEnabled.Value ? LineStyle.Warn : LineStyle.Good, "Energy Efficient Ethernet / Green Ethernet: " + (nic.EeeEnabled.Value ? "ON (consider turning off)" : "off"));
            if (nic.PowerSavingAllowed.HasValue) add(nic.PowerSavingAllowed.Value ? LineStyle.Warn : LineStyle.Good, (nic.AdvancedSettings.ContainsKey("*IdleRestriction") ? "Adapter may power down when idle (Idle power down restriction): " : "Windows may power down the adapter: ") + (nic.PowerSavingAllowed.Value ? "yes" : "no"));
            if (!nic.EeeEnabled.HasValue && nic.AdvancedSettings.ContainsKey("*IdleRestriction")) add(LineStyle.Muted, "This driver doesn't expose an Energy Efficient Ethernet setting.");
            if (!string.IsNullOrEmpty(r.NicKnownIssue)) add(LineStyle.Warn, "Known issue: " + r.NicKnownIssue);
            if (s.KnownSoftware.Count > 0) add(LineStyle.Warn, "Network-affecting software running: " + string.Join(", ", s.KnownSoftware));
            add(LineStyle.Text, "");

            // ---------------- worst incidents
            var worst = r.Incidents.OrderByDescending(e => e.Weight).Take(10).OrderBy(e => e.StartMs).ToList();
            if (worst.Count > 0)
            {
                add(LineStyle.Heading, "Worst incidents");
                foreach (var e in worst)
                {
                    string ex = e.LossTicks > 0 ? e.LossTicks + " s lost" : "+" + Math.Round(e.MaxExcessMs) + " ms";
                    string evs = e.NearbyEvents.Where(x => EventClassifier.IsNetworkFault(x.Kind)).Select(x => EventClassifier.Describe(x.Kind)).Distinct().FirstOrDefault();
                    add(LineStyle.Mono, string.Format(IC, "{0}  {1,7}  {2,-12}  {3}{4}{5}", when(e.StartMs), TimeUtil.Duration(Math.Max(1, e.DurationSec)), ex,
                        Texts.LayerName(e.Layer, t, r.HasNode, r.HasIsp), evs != null ? "  [log: " + evs + "]" : "", e.UserMarked ? "  [you marked this]" : ""));
                }
                add(LineStyle.Text, "");
            }

            // ---------------- for the ISP
            var top2 = r.Culprits.Take(2).Select(c => c.Culprit).ToList();
            if (!r.Healthy && (top2.Contains(Culprit.IspLine) || top2.Contains(Culprit.IspUpstream)))
            {
                add(LineStyle.Heading, "Summary you can give your ISP");
                var wan = r.Incidents.Where(e => e.Layer == FaultLayer.IspSegment || e.Layer == FaultLayer.Upstream).ToList();
                int ispIdx = s.TargetIndex(TargetRole.IspHop);
                add(LineStyle.Text, string.Format(IC, "Over {0} of continuous monitoring (1 probe/second), my own router stayed responsive while the path at/after your first hop{1} had {2} episodes of packet loss or latency spikes totalling {3}. Worst: {4}. Times (local): {5}.",
                    TimeUtil.Duration(r.MonitoredSeconds), ispIdx >= 0 ? " (" + s.Targets[ispIdx].Address + ")" : "", wan.Count, TimeUtil.Duration(wan.Sum(e => e.DurationSec)),
                    wan.Count > 0 ? (wan.Max(e => e.LossTicks) > 0 ? wan.Max(e => e.LossTicks) + " s of total loss" : "+" + Math.Round(wan.Max(e => e.MaxExcessMs)) + " ms") : "-",
                    string.Join("; ", wan.OrderByDescending(e => e.Weight).Take(6).OrderBy(e => e.StartMs).Select(e => when(e.StartMs)))));
                add(LineStyle.Text, "");
            }

            // ---------------- notes
            var notes = new List<string>(r.Notes);
            if (!r.HasNode && (t.Connection == ConnectionType.EthernetViaMesh || t.Connection == ConnectionType.EthernetViaSwitch))
                notes.Add("Tip: add the " + Texts.NodeWord(t) + "'s IP in Setup. Without it, problems on the PC side can't be told apart from problems on the backhaul/router.");
            if (!r.HasIsp) notes.Add("No ISP first-hop target is configured, so ISP line vs. ISP network can't be separated.");
            if (r.Gaps > 0) notes.Add(r.Gaps + " gap(s) in the data (PC asleep or AllScope closed) were skipped; link changes right after waking up are ignored.");
            if (notes.Count > 0)
            {
                add(LineStyle.Heading, "Notes");
                foreach (var n in notes) add(LineStyle.Bullet, n);
            }
            return L;
        }

        private static string HourlySpark(AnalysisResult r)
        {
            double max = r.HourlyRate.Max();
            int covered = r.HourlyMonitoredSec.Count(x => x > 600);
            if (max <= 0 || covered < 6) return null;
            const string bars = "▁▂▃▄▅▆▇█";
            var sb = new StringBuilder();
            for (int h = 0; h < 24; h++)
            {
                if (r.HourlyMonitoredSec[h] < 600) { sb.Append('·'); continue; }
                int i = (int)Math.Round(r.HourlyRate[h] / max * (bars.Length - 1));
                sb.Append(bars[Math.Max(0, Math.Min(bars.Length - 1, i))]);
            }
            return sb.ToString();
        }

        public static string ToPlainText(List<ReportLine> lines, string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine(title);
            sb.AppendLine(new string('=', Math.Min(80, title.Length)));
            sb.AppendLine();
            foreach (var l in lines)
            {
                switch (l.Style)
                {
                    case LineStyle.Heading: sb.AppendLine(); sb.AppendLine(l.Text.ToUpperInvariant()); sb.AppendLine(new string('-', Math.Min(80, l.Text.Length))); break;
                    case LineStyle.Bullet: sb.AppendLine("  • " + l.Text); break;
                    case LineStyle.Step: sb.AppendLine("  " + l.Text); break;
                    case LineStyle.Bar:
                        int n = (int)Math.Round(Math.Max(0, Math.Min(1, l.Value)) * 20);
                        sb.AppendLine(string.Format(IC, "  [{0}{1}] {2,4}  {3}", new string('#', n), new string('.', 20 - n), l.Label, l.Text));
                        break;
                    case LineStyle.Good: sb.AppendLine("  OK  " + l.Text); break;
                    case LineStyle.Warn: sb.AppendLine("  !   " + l.Text); break;
                    case LineStyle.Bad: sb.AppendLine("  !!  " + l.Text); break;
                    case LineStyle.Mono: sb.AppendLine("  " + l.Text); break;
                    default: sb.AppendLine(l.Text); break;
                }
            }
            return sb.ToString();
        }
    }
}
