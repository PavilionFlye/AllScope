using System;
using System.Collections.Generic;
using System.Linq;

namespace DropScope.Core
{
    /// <summary>
    /// Converts per-segment problem weight + supporting evidence into ranked suspects.
    /// Weight comes from WHERE problems started (measured); evidence decides between
    /// suspects that share the same segment (e.g. cable vs adapter vs mesh node).
    /// </summary>
    internal static class Scoring
    {
        private sealed class Acc
        {
            public readonly Dictionary<Culprit, double> Score = new Dictionary<Culprit, double>();
            public readonly Dictionary<Culprit, List<string>> Ev = new Dictionary<Culprit, List<string>>();
            public void Add(Culprit c, double w) { if (w <= 0) return; Score[c] = (Score.ContainsKey(c) ? Score[c] : 0) + w; }
            public void Evidence(Culprit c, string text) { if (!Ev.ContainsKey(c)) Ev[c] = new List<string>(); if (!Ev[c].Contains(text)) Ev[c].Add(text); }
            public void Split(double w, params KeyValuePair<Culprit, double>[] parts)
            {
                double tot = parts.Sum(p => p.Value);
                if (tot <= 0 || w <= 0) return;
                foreach (var p in parts) Add(p.Key, w * p.Value / tot);
            }
        }

        private static KeyValuePair<Culprit, double> P(Culprit c, double v) { return new KeyValuePair<Culprit, double>(c, v); }

        public static void Score(AnalysisResult r)
        {
            var s = r.Session;
            var t = s.Topology;
            string node = Texts.NodeWord(t);
            double interval = s.IntervalMs / 1000.0;
            bool wifi = t.Connection == ConnectionType.WiFi || s.Nic.IsWireless;
            bool hasFirstDevice = t.Connection == ConnectionType.EthernetViaMesh || t.Connection == ConnectionType.EthernetViaSwitch || r.HasNode;
            Func<FaultLayer, SegmentSummary> seg = L => r.Segments.FirstOrDefault(x => x.Layer == L) ?? new SegmentSummary { Layer = L };
            Func<EventKind, int> SE = k => r.SessionEvents.ContainsKey(k) ? r.SessionEvents[k] : 0;
            Func<EventKind, int> HE = k => r.HistoryEvents.ContainsKey(k) ? r.HistoryEvents[k] : 0;
            Func<FaultLayer, List<Episode>> eps = L => r.Incidents.Where(e => e.Layer == L).ToList();
            var acc = new Acc();

            // ------------------------------------------------------------------ evidence features
            int resets = SE(EventKind.NicReset) + SE(EventKind.NicError);
            int histResets = HE(EventKind.NicReset) + HE(EventKind.NicError);
            int histLinkDowns = HE(EventKind.LinkDown);
            int duplex = SE(EventKind.DuplexOrNegotiationProblem) + HE(EventKind.DuplexOrNegotiationProblem);
            bool missing = r.AdapterMissingSeconds > 0;
            var evs = s.EventsSnapshot();
            double maxEventSpeed = evs.Where(e => e.Kind == EventKind.LinkUp && e.SpeedMbps > 0).Select(e => e.SpeedMbps).DefaultIfEmpty(0).Max();
            int lowSpeedEvents = maxEventSpeed > 0 ? evs.Count(e => e.Kind == EventKind.LinkUp && e.SpeedMbps > 0 && e.SpeedMbps < maxEventSpeed) : 0;
            bool speedDrop = r.SpeedDownshifts > 0 || lowSpeedEvents > 0;
            bool eee = s.Nic.EeeEnabled == true;
            bool pm = s.Nic.PowerSavingAllowed == true;
            var linkEps = eps(FaultLayer.LinkDown);
            bool longLinkDown = linkEps.Any(e => e.LongestOutageTicks * interval >= 30);
            double wLocal = seg(FaultLayer.LocalStall).TotalWeight, wLink = seg(FaultLayer.LinkDown).TotalWeight, wPc = seg(FaultLayer.PcSegment).TotalWeight;
            double wGw = seg(FaultLayer.GatewaySegment).TotalWeight, wIsp = seg(FaultLayer.IspSegment).TotalWeight, wUp = seg(FaultLayer.Upstream).TotalWeight, wDns = seg(FaultLayer.DnsOnly).TotalWeight;

            double cableEv = 1, nicEv = 1, devEv = 1;
            if (speedDrop) { cableEv += 2; acc.Evidence(Culprit.EthernetCable, "The link renegotiated to a lower speed (" + string.Join(", ", r.SpeedsSeen.Select(x => x >= 1000 ? (x / 1000.0) + " Gbps" : x + " Mbps")) + (lowSpeedEvents > 0 ? "; driver logged " + lowSpeedEvents + " lower-speed link-ups" : "") + "). This is the classic sign of a damaged wire pair or bad connector."); }
            if (r.InErrors >= 20) { cableEv += 2; acc.Evidence(Culprit.EthernetCable, r.InErrors + " receive errors (CRC/framing) counted by the adapter. Corrupted frames usually come from cable or port damage."); }
            else if (r.InErrors > 0) { cableEv += 1; acc.Evidence(Culprit.EthernetCable, r.InErrors + " receive errors counted by the adapter."); }
            if (r.LinkFlaps > 0 && resets == 0 && !missing) { cableEv += 1; }
            if (histLinkDowns >= 3 && histResets == 0) { cableEv += 0.5; acc.Evidence(Culprit.EthernetCable, "Windows logged " + histLinkDowns + " Ethernet link-down events in the past " + Math.Max(1, r.HistoryDays) + " days (excluding sleep/shutdown)."); }
            if (duplex > 0) { cableEv += 1.5; acc.Evidence(Culprit.EthernetCable, "The driver reported " + duplex + " speed/duplex negotiation problem(s)."); }

            if (resets > 0) { nicEv += 3; acc.Evidence(Culprit.NicDriver, resets + " adapter reset/error event(s) while monitoring (e.g. NDIS 10400: \"hardware stopped responding\"). The driver itself detected a hang."); }
            if (missing) { nicEv += 2; acc.Evidence(Culprit.NicDriver, "The adapter disappeared from Windows for " + TimeUtil.Duration(r.AdapterMissingSeconds) + " (driver crash/re-initialization)."); }
            if (histResets > 0) { nicEv += 1; acc.Evidence(Culprit.NicDriver, "Windows logged " + histResets + " adapter reset/error events in the past " + Math.Max(1, r.HistoryDays) + " days."); }
            if (!string.IsNullOrEmpty(r.NicKnownIssue)) { nicEv += 1; acc.Evidence(Culprit.NicDriver, "Known issue for this adapter (" + s.Nic.Description + "): " + r.NicKnownIssue); }
            if (eee) { nicEv += 0.5; acc.Evidence(Culprit.NicDriver, "Energy Efficient Ethernet / Green Ethernet is ON for this adapter, a frequent cause of brief link drops and wake-up delays."); }
            if (pm) { nicEv += 0.25; acc.Evidence(Culprit.NicDriver, s.Nic.AdvancedSettings.ContainsKey("*IdleRestriction") ? "The adapter may power itself down when idle ('Idle power down restriction' is Disabled)." : "Windows is allowed to power down this adapter to save power."); }

            int pcEpisodes = eps(FaultLayer.PcSegment).Count;
            if (longLinkDown) { devEv += 2; acc.Evidence(Culprit.FirstDevice, "The link was down for 30+ seconds at once, which looks like the " + node + " rebooting or losing power rather than a cable glitch."); }
            if (pcEpisodes > 0 && r.LinkFlaps == 0 && resets == 0 && r.InErrors == 0 && !missing)
            {
                devEv += 1;
                acc.Evidence(Culprit.FirstDevice, "Your PC's own link stayed up the whole time, with no adapter errors or resets logged, while the " + node + " stopped answering.");
            }
            if (pcEpisodes > 0 && (resets > 0 || missing || !string.IsNullOrEmpty(r.NicKnownIssue)))
                acc.Evidence(Culprit.NicDriver, "The " + node + " (first hop) stopped answering " + Texts.Count(pcEpisodes, "time", "times") + " while the link still showed as connected. With the adapter evidence above, that points at the adapter rather than the " + node + ".");

            // ------------------------------------------------------------------ your own transfer filling the link
            // Delay inside the home network that only shows up while this PC is downloading/uploading flat out (a Steam
            // download, a backup) is the link's queue filling with your own data, not a broken adapter, cable or node.
            // Unless the hardware left real evidence (resets, errors, link drops), give those incidents to saturation.
            bool hardEvidence = resets > 0 || missing || r.InErrors > 0 || r.LinkFlaps > 0 || speedDrop;
            if (!hardEvidence)
            {
                foreach (var L in new[] { FaultLayer.PcSegment, FaultLayer.GatewaySegment })
                {
                    var le = eps(L);
                    double all = le.Sum(e => e.Weight);
                    if (all <= 0) continue;
                    var busy = le.Where(e => e.HighThroughput && e.LongestOutageTicks * interval < 30).ToList();
                    double share = busy.Sum(e => e.Weight) / all;
                    if (share <= 0) continue;
                    double total = L == FaultLayer.PcSegment ? wPc : wGw;
                    double moved = total * share * 0.9;
                    acc.Add(Culprit.Bufferbloat, moved);
                    if (L == FaultLayer.PcSegment) wPc -= moved; else wGw -= moved;
                    acc.Evidence(Culprit.Bufferbloat, Texts.Count(busy.Count, "incident", "incidents") + " " + (L == FaultLayer.PcSegment ? "between this PC and the " + node : "between the " + node + " and the router") +
                        " happened only while this PC was moving data flat out (over " + Math.Round(r.HighThroughputMbps) + " Mbps: a game download, update or backup). The link was full of your own transfer; nothing is broken. It clears when the transfer ends.");
                }
            }

            // ------------------------------------------------------------------ PC link-down pool
            if (wLink > 0)
            {
                if (wifi) { acc.Add(Culprit.PcWifi, wLink); acc.Evidence(Culprit.PcWifi, "Wi-Fi link dropped " + Texts.Count(r.LinkFlaps, "time", "times") + "."); }
                else
                {
                    Culprit devC = hasFirstDevice ? Culprit.FirstDevice : Culprit.MainRouter;
                    acc.Split(wLink, P(Culprit.EthernetCable, 0.40 * cableEv), P(Culprit.NicDriver, 0.35 * nicEv), P(devC, 0.25 * devEv));
                    string txt = "The PC's Ethernet link went down " + Texts.Count(Math.Max(r.LinkFlaps, linkEps.Count), "time", "times") + " (" + TimeUtil.Duration(r.LinkDownSeconds + r.AdapterMissingSeconds) + " total).";
                    acc.Evidence(Culprit.EthernetCable, txt); acc.Evidence(Culprit.NicDriver, txt);
                }
            }

            // ------------------------------------------------------------------ PC -> first device pool
            if (wPc > 0)
            {
                acc.Split(wPc, P(Culprit.EthernetCable, 0.15 * cableEv), P(Culprit.NicDriver, 0.40 * nicEv), P(Culprit.FirstDevice, 0.45 * devEv));
                var pe = eps(FaultLayer.PcSegment);
                if (pe.Count > 0)
                {
                    double tot = pe.Sum(e => e.DurationSec), avg = tot / pe.Count;
                    string rate = r.MonitoredSeconds >= 6 * 3600 ? ", about " + Texts.Rate(pe.Count, r.MonitoredSeconds) : "";
                    acc.Evidence(Culprit.FirstDevice, Texts.Count(pe.Count, "short outage", "short outages") + " began at the " + node + " (" + TimeUtil.Duration(tot) + " in all, " + (avg < 10 ? "a few seconds" : "about " + TimeUtil.Duration(avg)) + " each" + rate + "): it went silent, and everything past it went down at the same moment.");
                }
                if (seg(FaultLayer.PcSegment).BackgroundWeight > 0)
                    acc.Evidence(Culprit.EthernetCable, "Steady background packet loss of about " + seg(FaultLayer.PcSegment).BackgroundLossPct.ToString("0.0") + "% already at the " + node + " (first hop).");
            }

            // ------------------------------------------------------------------ first device -> router (backhaul) pool
            if (wGw > 0)
            {
                var ge = eps(FaultLayer.GatewaySegment);
                double longW = ge.Where(e => e.LongestOutageTicks * interval >= 60).Sum(e => e.Weight);
                int longN = ge.Count(e => e.LongestOutageTicks * interval >= 60);
                double restW = wGw - longW;
                bool periodicGw = r.Periodic.Any(p => p.Layer == FaultLayer.GatewaySegment);
                double eveRatio;
                bool eveningGw = Analyzer.EveningConcentrated(r, e => e.Layer == FaultLayer.GatewaySegment, out eveRatio);
                double gwHiShare = ge.Count > 0 && ge.Sum(e => e.Weight) > 0 ? ge.Where(e => e.HighThroughput).Sum(e => e.Weight) / ge.Sum(e => e.Weight) : 0;
                string desc = ge.Count + " incident(s) (" + TimeUtil.Duration(ge.Sum(e => e.DurationSec)) + ", worst extra delay " + Math.Round(ge.Select(e => e.MaxExcessMs).DefaultIfEmpty(0).Max()) + " ms, " + ge.Sum(e => e.LossTicks) + " s of packet loss)";

                if (wifi)
                {
                    acc.Split(wGw, P(Culprit.PcWifi, 0.8), P(Culprit.MainRouter, 0.2));
                    acc.Evidence(Culprit.PcWifi, "The router and everything beyond it degraded together: " + desc + ".");
                }
                else if (r.HasNode)
                {
                    double bp = t.Backhaul == BackhaulType.Wireless || t.Backhaul == BackhaulType.MocaOrPowerline ? 0.75 : 0.45;
                    double bEv = 1 + (periodicGw ? 0.5 : 0) + (eveningGw ? 0.5 : 0) + (gwHiShare > 0.5 ? 0.5 : 0);
                    acc.Split(restW, P(Culprit.Backhaul, bp * bEv), P(Culprit.MainRouter, 1 - bp));
                    acc.Split(longW, P(Culprit.MainRouter, 0.7), P(Culprit.Backhaul, 0.3));
                    acc.Evidence(Culprit.Backhaul, "The " + node + " kept answering normally while the main router and everything beyond it spiked/dropped: " + desc + ". That isolates the link between them.");
                    if (periodicGw) acc.Evidence(Culprit.Backhaul, "These repeat about every " + Math.Round(r.Periodic.First(p => p.Layer == FaultLayer.GatewaySegment).PeriodSec) + " s, the signature of a scheduled channel scan/optimization or a polling device.");
                    if (eveningGw) acc.Evidence(Culprit.Backhaul, "They're about " + eveRatio.ToString("0.0") + "× more frequent in the evening, which fits Wi-Fi interference from neighbors' busy hours.");
                    if (gwHiShare > 0.5) acc.Evidence(Culprit.Backhaul, "Most of them happened while this PC was moving a lot of data, so the backhaul looks overloaded at those times.");
                    if (longN > 0)
                    {
                        acc.Evidence(Culprit.MainRouter, longN + " long outage(s) of 60+ seconds where the main router was unreachable but the " + node + " was fine, typical of a router reboot/crash (or the node losing the router completely).");
                    }
                    if (restW > 0) acc.Evidence(Culprit.MainRouter, "The router itself could also be the problem; this can't be fully split from the backhaul without a wired test (see steps).");
                    if (seg(FaultLayer.GatewaySegment).BackgroundWeight > 0)
                        acc.Evidence(Culprit.Backhaul, "Steady background packet loss of about " + seg(FaultLayer.GatewaySegment).BackgroundLossPct.ToString("0.0") + "% that starts at the main router (the " + node + " is clean).");
                }
                else if (t.Connection == ConnectionType.EthernetToRouter)
                {
                    acc.Split(wGw, P(Culprit.EthernetCable, 0.25 * cableEv), P(Culprit.NicDriver, 0.30 * nicEv), P(Culprit.MainRouter, 0.45));
                    acc.Evidence(Culprit.MainRouter, "The router and everything beyond it degraded together: " + desc + ".");
                }
                else
                {
                    acc.Add(Culprit.LanPathUnknown, wGw);
                    acc.Evidence(Culprit.LanPathUnknown, "The main router and everything beyond it degraded together: " + desc + ". Without a " + node + " target there's no way to tell whether the adapter, cable, " + node + ", " + Texts.BackhaulWord(t) + " or router is at fault.");
                    if (t.Backhaul == BackhaulType.Wireless && r.LinkFlaps == 0 && resets == 0 && r.InErrors == 0)
                        acc.Evidence(Culprit.LanPathUnknown, "No adapter/cable errors were seen, so the " + Texts.BackhaulWord(t) + " or router is the more likely part.");
                }
            }

            // ------------------------------------------------------------------ WAN side pools
            double bbFactor = r.BufferbloatLift >= 2.0 && r.BufferbloatShare >= 0.3 ? r.BufferbloatShare : 0.15 * r.BufferbloatShare;
            if (bbFactor > 0.05)
            {
                acc.Evidence(Culprit.Bufferbloat, Math.Round(r.BufferbloatShare * 100) + "% of the ISP-side problem time happened while this PC was moving more than " + Math.Round(r.HighThroughputMbps) + " Mbps, " + r.BufferbloatLift.ToString("0.0") + "× more often than chance. Latency rising under load is bufferbloat.");
            }
            if (wIsp > 0)
            {
                var ie = eps(FaultLayer.IspSegment);
                double epW = seg(FaultLayer.IspSegment).EpisodeWeight, bgW = seg(FaultLayer.IspSegment).BackgroundWeight;
                acc.Add(Culprit.Bufferbloat, epW * bbFactor);
                double rest = epW * (1 - bbFactor) + bgW;
                acc.Split(rest, P(Culprit.IspLine, 0.8), P(Culprit.MainRouter, 0.2));
                if (ie.Count > 0)
                    acc.Evidence(Culprit.IspLine, Texts.Count(ie.Count, "incident", "incidents") + " (" + TimeUtil.Duration(ie.Sum(e => e.DurationSec)) + ", " + ie.Sum(e => e.LossTicks) + " s of packet loss) where your router answered fine but the ISP's first hop and everything beyond failed together.");
                if (bgW > 0) acc.Evidence(Culprit.IspLine, "Steady background packet loss of about " + seg(FaultLayer.IspSegment).BackgroundLossPct.ToString("0.0") + "% starting at the ISP's first hop.");
                acc.Evidence(Culprit.MainRouter, "Part of the ISP-side problem time could also be the router's WAN port/cable to the " + (t.Isp == IspType.Fiber ? "ONT" : "modem") + ".");
            }
            if (wUp > 0)
            {
                var ue = eps(FaultLayer.Upstream);
                double epW = seg(FaultLayer.Upstream).EpisodeWeight, bgW = seg(FaultLayer.Upstream).BackgroundWeight;
                acc.Add(Culprit.Bufferbloat, epW * bbFactor);
                double rest = epW * (1 - bbFactor) + bgW;
                double eveRatio;
                bool evening = Analyzer.EveningConcentrated(r, e => e.Layer == FaultLayer.Upstream || e.Layer == FaultLayer.IspSegment, out eveRatio);
                r.EveningPattern = r.EveningPattern || evening; if (evening) r.EveningRatio = eveRatio;
                if (r.HasIsp) acc.Add(Culprit.IspUpstream, rest);
                else acc.Split(rest, P(Culprit.IspLine, 0.5), P(Culprit.IspUpstream, 0.5));
                if (ue.Count > 0)
                    acc.Evidence(Culprit.IspUpstream, Texts.Count(ue.Count, "incident", "incidents") + " (" + TimeUtil.Duration(ue.Sum(e => e.DurationSec)) + ") where " + (r.HasIsp ? "the ISP's first hop was fine but" : "your router was fine but") + " all internet targets degraded together.");
                if (evening) acc.Evidence(Culprit.IspUpstream, "Concentrated in the evening (about " + eveRatio.ToString("0.0") + "× the daytime rate), the pattern of an oversubscribed ISP network at peak hours.");
                if (!r.HasIsp) acc.Evidence(Culprit.IspLine, "No ISP-hop target is configured, so ISP line vs. ISP network can't be separated.");
            }

            // ------------------------------------------------------------------ local + DNS
            if (wLocal > 0)
            {
                acc.Add(Culprit.LocalSoftware, wLocal);
                var le = eps(FaultLayer.LocalStall);
                acc.Evidence(Culprit.LocalSoftware, "The loopback ping (127.0.0.1, which never leaves the PC) stalled " + Texts.Count(le.Count, "time", "times") + ", and everything else stalled with it. The PC itself froze network processing.");
                int hc = le.Count(e => e.HighCpu);
                if (hc > 0) acc.Evidence(Culprit.LocalSoftware, "CPU was at 85%+ during " + hc + " of them.");
                var pr = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in le) if (e.Procs != null) foreach (var kv in e.Procs.Top.Take(3)) if (kv.Value >= 10) pr[kv.Key] = (pr.ContainsKey(kv.Key) ? pr[kv.Key] : 0) + 1;
                if (pr.Count > 0) acc.Evidence(Culprit.LocalSoftware, "Busiest processes during those stalls: " + string.Join(", ", pr.OrderByDescending(x => x.Value).Take(4).Select(x => x.Key + " (" + x.Value + "×)")) + ".");
                var per = r.Periodic.FirstOrDefault(p => p.Layer == FaultLayer.LocalStall);
                if (per != null) acc.Evidence(Culprit.LocalSoftware, "They repeat about every " + Math.Round(per.PeriodSec) + " s, which points to a scheduled task or a polling program.");
            }
            if (s.KnownSoftware.Count > 0 && (wLocal > 0 || wPc > 0))
                acc.Evidence(Culprit.LocalSoftware, "Network-related software running: " + string.Join(", ", s.KnownSoftware) + ".");
            if (wDns > 0)
            {
                acc.Add(Culprit.Dns, wDns);
                acc.Evidence(Culprit.Dns, r.DnsOnlyFailures + " DNS lookups to your DNS server" + (string.IsNullOrEmpty(s.SystemDnsServer) ? "" : " (" + s.SystemDnsServer + ")") + " failed while pings were fine; the public resolver failed " + Texts.Count(r.DnsPublicFailures, "time", "times") + " in the same period.");
                if (SE(EventKind.DnsTimeout) > 0) acc.Evidence(Culprit.Dns, "Windows logged " + SE(EventKind.DnsTimeout) + " DNS timeout event(s) (DNS-Client 1014).");
            }

            // ------------------------------------------------------------------ assemble
            double totalScore = acc.Score.Values.Sum();
            foreach (var kv in acc.Score.OrderByDescending(x => x.Value))
            {
                double share = totalScore > 0 ? kv.Value / totalScore : 0;
                if (share < 0.03) continue;
                var cr = new CulpritResult { Culprit = kv.Key, Score = kv.Value, Share = share, Name = Texts.CulpritName(kv.Key, t) };
                if (acc.Ev.ContainsKey(kv.Key)) cr.Evidence.AddRange(acc.Ev[kv.Key]);
                cr.NextSteps = Texts.Steps(kv.Key, t, r);
                r.Culprits.Add(cr);
            }

            // ------------------------------------------------------------------ verdict + confidence
            bool linkTrouble = r.LinkFlaps > 0 || resets > 0 || missing;
            double hours = r.MonitoredSeconds / 3600.0;
            r.Healthy = r.WeightPerHour < 8 && !linkTrouble;
            var topC = r.Top;
            if (!r.EnoughData)
            {
                r.Confidence = "Low";
                r.ConfidenceReason = "Only " + TimeUtil.Duration(r.MonitoredSeconds) + " monitored so far. Leave it running through a bad period (ideally a full day or more).";
                r.Headline = topC == null || r.Healthy ? "Collecting data. Nothing significant yet." : "Early lead: " + topC.Name;
                return;
            }
            if (topC == null) r.Healthy = true;
            if (r.Healthy)
            {
                r.Headline = "No significant connection problems in this window";
                r.Confidence = "Healthy";
                r.ConfidenceReason = "About " + r.WeightPerHour.ToString("0.0") + " problem-seconds per hour (normal internet noise is under ~8). If you had drops today, keep it running until one happens, then press 'Mark a drop'.";
                AddIgnoredNote(r);
                return;
            }
            r.Headline = "Most likely culprit: " + topC.Name;
            int topIncidents = CountIncidentsFor(r, topC.Culprit);
            if (topC.Share >= 0.6 && topIncidents >= 5) { r.Confidence = "High"; }
            else if (topC.Share >= 0.4 && topIncidents >= 3) { r.Confidence = "Medium"; }
            else r.Confidence = "Low";
            r.ConfidenceReason = Math.Round(topC.Share * 100) + "% of the weighted problem time points here, across " + topIncidents + " incident(s)/bad stretches in " + TimeUtil.Duration(r.MonitoredSeconds) + ".";
            if (r.Culprits.Count > 1)
            {
                var second = r.Culprits[1];
                bool samePool = SamePool(topC.Culprit, second.Culprit);
                if (samePool && second.Share > 0 && topC.Share / second.Share < 1.5)
                {
                    if (r.Confidence == "High") r.Confidence = "Medium";
                    r.ConfidenceReason += " \"" + Texts.ShortCulpritName(topC.Culprit, t) + "\" and \"" + Texts.ShortCulpritName(second.Culprit, t) + "\" sit on the same stretch of the path; the swap test in the steps below will settle it.";
                }
            }
            if (r.MarkersTotal > 0 && r.MarkersMatched < r.MarkersTotal)
                r.Notes.Add((r.MarkersTotal - r.MarkersMatched) + " of your " + r.MarkersTotal + " 'Mark a drop' presses had no matching network problem within 90 s. Those moments may have been app/server-side, or on a different device.");
            AddIgnoredNote(r);
        }

        private static void AddIgnoredNote(AnalysisResult r)
        {
            var worst = r.IgnoredBlips.OrderByDescending(kv => kv.Value).Take(2).ToList();
            if (worst.Count == 0 || worst[0].Value < 5) return;
            var parts = worst.Select(kv => r.Session.Targets[kv.Key].Label + " " + kv.Value + "×");
            r.Notes.Add("Ignored: " + string.Join(", ", parts) + " slow/lost replies where only that hop was affected and traffic beyond it was fine. Routers often answer pings at low priority; that's normal, not a fault.");
            if (r.BriefCount > 0)
                r.Notes.Add(r.BriefCount + " one-to-two-second blips with scattered packet loss were counted in the steady-loss statistics instead of as incidents.");
        }

        private static bool SamePool(Culprit a, Culprit b)
        {
            var lan = new[] { Culprit.EthernetCable, Culprit.NicDriver, Culprit.FirstDevice };
            var gw = new[] { Culprit.Backhaul, Culprit.MainRouter };
            var wan = new[] { Culprit.IspLine, Culprit.IspUpstream, Culprit.Bufferbloat };
            Func<Culprit[], bool> both = arr => arr.Contains(a) && arr.Contains(b);
            return both(lan) || both(gw) || both(wan);
        }

        internal static int CountIncidentsFor(AnalysisResult r, Culprit c)
        {
            // incidents + 10-minute windows with significant steady loss both count as independent observations
            Func<FaultLayer, int> n = L => r.Incidents.Count(e => e.Layer == L) + r.Segments.Where(x => x.Layer == L).Sum(x => x.BackgroundWindows);
            switch (c)
            {
                case Culprit.EthernetCable:
                case Culprit.NicDriver:
                case Culprit.FirstDevice: return n(FaultLayer.LinkDown) + n(FaultLayer.PcSegment) + (r.HasNode ? 0 : n(FaultLayer.GatewaySegment));
                case Culprit.Backhaul:
                case Culprit.LanPathUnknown:
                case Culprit.PcWifi: return n(FaultLayer.GatewaySegment) + (c == Culprit.PcWifi ? n(FaultLayer.LinkDown) : 0);
                case Culprit.MainRouter: return n(FaultLayer.GatewaySegment) + n(FaultLayer.IspSegment);
                case Culprit.IspLine: return n(FaultLayer.IspSegment) + (r.HasIsp ? 0 : n(FaultLayer.Upstream));
                case Culprit.IspUpstream: return n(FaultLayer.Upstream);
                case Culprit.Bufferbloat: return r.Incidents.Count(e => (e.Layer == FaultLayer.IspSegment || e.Layer == FaultLayer.Upstream || e.Layer == FaultLayer.PcSegment || e.Layer == FaultLayer.GatewaySegment) && e.HighThroughput);
                case Culprit.LocalSoftware: return n(FaultLayer.LocalStall);
                case Culprit.Dns: return n(FaultLayer.DnsOnly);
            }
            return 0;
        }
    }
}
