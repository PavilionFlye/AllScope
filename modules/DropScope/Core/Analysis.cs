using System;
using System.Collections.Generic;
using System.Linq;

namespace DropScope.Core
{
    /// <summary>Where along the path a problem started.</summary>
    public enum FaultLayer
    {
        None,
        NonPropagating,  // one hop looked bad but traffic beyond it was fine (ICMP rate limiting etc.) - ignored
        Brief,           // 1-2 s blip with an inconsistent loss pattern (random packet loss) - left to the background statistics
        LocalStall,      // the PC itself stalled (loopback ping slow)
        LinkDown,        // the PC's adapter reported link down / disappeared
        PcSegment,       // PC -> first device (mesh node / switch)
        GatewaySegment,  // first device -> main router (backhaul) or PC -> router when no first device is monitored
        IspSegment,      // router -> ISP first hop
        Upstream,        // beyond ISP first hop (or beyond router when no ISP hop is monitored)
        DnsOnly          // DNS failing while pings are fine
    }

    public enum Culprit
    {
        LocalSoftware,
        NicDriver,
        EthernetCable,
        FirstDevice,
        Backhaul,
        MainRouter,
        LanPathUnknown,
        PcWifi,
        IspLine,
        IspUpstream,
        Bufferbloat,
        Dns
    }

    public sealed class AnalysisOptions
    {
        public double Sensitivity = 1.0;     // >1 = more sensitive (lower thresholds)
        public int MergeGapTicks = 3;
        public long FromMs = long.MinValue;
        public long ToMs = long.MaxValue;
        public double SpikeThresholdMs = 25; // excess over the target's normal latency that counts as a spike
    }

    public sealed class TargetStats
    {
        public TargetInfo Target;
        public int Sent, Lost, Spikes;
        /// <summary>Ticks left out because this hop had stopped answering pings while everything past it worked.</summary>
        public int SilentTicks;
        /// <summary>The last tick of the range was inside such a stretch (it's quiet right now).</summary>
        public bool SilentAtEnd;
        public double MedianMs, P95Ms, P99Ms, MaxMs, JitterMs, ThresholdMs;
        public double LossPct { get { return Sent > 0 ? 100.0 * Lost / Sent : 0; } }
    }

    public sealed class Episode
    {
        public int FirstTick, LastTick;
        public long StartMs, EndMs;
        public FaultLayer Layer;
        public int Ticks;
        public int LossTicks;           // ticks where the internet-facing targets were mostly lost
        public double Weight;
        public double MaxExcessMs;
        public int LongestOutageTicks;
        public double ThroughputMbps;
        public bool HighThroughput;
        public double MaxCpu;
        public bool HighCpu;
        public Dictionary<FaultLayer, double> Rates = new Dictionary<FaultLayer, double>();
        public List<EventEntry> NearbyEvents = new List<EventEntry>();
        public ProcSnapshot Procs;
        public bool UserMarked;

        public double DurationSec { get { return (EndMs - StartMs) / 1000.0; } }
    }

    public sealed class SegmentSummary
    {
        public FaultLayer Layer;
        public string Name = "";
        public int Episodes;
        public double BadSeconds;
        public double LossSeconds;
        public double EpisodeWeight;
        public double BackgroundWeight;
        public double BackgroundLossPct;
        public int BackgroundWindows;
        public double Share;
        public double TotalWeight { get { return EpisodeWeight + BackgroundWeight; } }
    }

    public sealed class CulpritResult
    {
        public Culprit Culprit;
        public string Name = "";
        public double Score;
        public double Share;
        public List<string> Evidence = new List<string>();
        public List<string> NextSteps = new List<string>();
    }

    public sealed class PeriodicityInfo
    {
        public FaultLayer Layer;
        public double PeriodSec;
        public double Fraction;
        public int Count;
    }

    public sealed class ChangeEffect
    {
        public long TimeMs;
        public string What = "";
        public double BeforeSeconds, AfterSeconds, BeforeWeight, AfterWeight;
        public int BeforeIncidents, AfterIncidents, BeforeLinkDrops, AfterLinkDrops;
        public double BeforePerHour { get { return BeforeSeconds > 0 ? BeforeWeight / (BeforeSeconds / 3600) : 0; } }
        public double AfterPerHour { get { return AfterSeconds > 0 ? AfterWeight / (AfterSeconds / 3600) : 0; } }
    }

    public sealed class AnalysisResult
    {
        public List<ChangeEffect> Changes = new List<ChangeEffect>();
        public SessionData Session;
        public bool EnoughData;
        public bool Healthy;
        public string Headline = "";
        public string Confidence = "";       // High / Medium / Low
        public string ConfidenceReason = "";
        public double MonitoredSeconds;
        public double GapSeconds;
        public int Gaps;
        public long FromMs, ToMs;
        public bool HasNode, HasIsp, HasInternet, HasLoopback;
        public List<TargetStats> Stats = new List<TargetStats>();
        public List<Episode> Episodes = new List<Episode>();     // all, including non-propagating
        public List<Episode> Incidents = new List<Episode>();    // propagating ones (real problems), by time
        public List<SegmentSummary> Segments = new List<SegmentSummary>();
        public List<CulpritResult> Culprits = new List<CulpritResult>();
        public List<PeriodicityInfo> Periodic = new List<PeriodicityInfo>();
        public double[] HourlyRate = new double[24];  // weight per monitored hour, by local hour of day
        public double[] HourlyMonitoredSec = new double[24];
        public bool EveningPattern;
        public double EveningRatio;
        public double BufferbloatLift;
        public double BufferbloatShare;
        public double HighThroughputMbps;
        public int NonPropagatingCount;
        public int BriefCount;
        public Dictionary<int, int> IgnoredBlips = new Dictionary<int, int>();   // per target: ticks it alone was slow/lost
        public int SettleTicks;
        public Dictionary<FaultLayer, int> BackgroundWindowsByLayer = new Dictionary<FaultLayer, int>();
        public Dictionary<int, int> NonPropagatingByTarget = new Dictionary<int, int>();
        public int DnsSystemFailures, DnsPublicFailures, DnsSamples, DnsOnlyFailures, DnsPublicOnlyFailures;
        public Dictionary<EventKind, int> SessionEvents = new Dictionary<EventKind, int>();
        public Dictionary<EventKind, int> HistoryEvents = new Dictionary<EventKind, int>();
        public int HistoryDays;
        public int LinkFlaps, SpeedDownshifts;
        public double LinkDownSeconds, AdapterMissingSeconds;
        public long InErrors, Discards, OutErrors;
        public double BaselineLinkMbps;
        public List<double> SpeedsSeen = new List<double>();
        public string NicKnownIssue;
        public int MarkersTotal, MarkersMatched;
        public List<string> Notes = new List<string>();
        public Dictionary<string, int> ProcessesDuringIncidents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public double TotalWeight;
        public double WeightPerHour;

        public CulpritResult Top { get { return Culprits.Count > 0 ? Culprits[0] : null; } }
    }

    public static class Analyzer
    {
        private const byte StNone = 0, StOk = 1, StSpike = 2, StLoss = 3;

        private sealed class Group
        {
            public FaultLayer Layer;
            public int[] Idx;
        }

        public static AnalysisResult Analyze(SessionData s, AnalysisOptions opt = null)
        {
            opt = opt ?? new AnalysisOptions();
            var r = new AnalysisResult { Session = s };
            int total = s.TickCount;
            int i0 = 0, i1 = total;
            while (i0 < total && s.TimeMs[i0] < opt.FromMs) i0++;
            while (i1 > i0 && s.TimeMs[i1 - 1] > opt.ToMs) i1--;
            int N = i1 - i0;
            int K = s.Targets.Count;
            double interval = Math.Max(100, s.IntervalMs) / 1000.0;
            r.FromMs = N > 0 ? s.TimeMs[i0] : s.StartMs;
            r.ToMs = N > 0 ? s.TimeMs[i1 - 1] : s.StartMs;

            // ---- monitored time & gaps (sleep, app closed)
            long gapLimit = s.IntervalMs * 5L;
            for (int i = i0; i < i1; i++)
            {
                double dt = interval;
                if (i + 1 < i1)
                {
                    long d = s.TimeMs[i + 1] - s.TimeMs[i];
                    if (d > gapLimit) { r.Gaps++; r.GapSeconds += d / 1000.0; dt = interval; }
                    else dt = d / 1000.0;
                }
                r.MonitoredSeconds += dt;
                int hour = s.ToLocal(s.TimeMs[i]).Hour;
                r.HourlyMonitoredSec[hour] += dt;
            }

            var events = s.EventsSnapshot();
            var markersAll = s.MarkersSnapshot();
            var settle = SettleMask(s, events, markersAll, i0, i1, gapLimit);
            for (int q = 0; q < settle.Length; q++) if (settle[q]) r.SettleTicks++;
            CollectEventEvidence(s, r, events);
            CollectNicEvidence(s, r, i0, i1, settle);

            if (N < 60 || K == 0)
            {
                r.EnoughData = false;
                r.Headline = "Not enough data yet";
                r.Confidence = "Low";
                r.ConfidenceReason = "Less than a minute of samples.";
                ComputeStatsOnly(s, r, i0, i1);
                return r;
            }

            // ---- hops that went quiet while everything past them kept working (ignored pings / moved address)
            var silent = SilentMask(s, i0, i1);

            // ---- per target baseline + thresholds
            var med = new double[K];
            var thr = new double[K];
            for (int k = 0; k < K; k++)
            {
                var vals = new List<float>(N);
                int sent = 0, lost = 0, quiet = 0;
                double jitSum = 0; int jitN = 0; float prev = float.NaN;
                for (int i = i0; i < i1; i++)
                {
                    float v = s.Rtt[i][k];
                    if (float.IsNaN(v)) continue;
                    if (silent[k] != null && silent[k][i - i0]) { quiet++; continue; }
                    sent++;
                    if (v < 0) { lost++; prev = float.NaN; continue; }
                    vals.Add(v);
                    if (!float.IsNaN(prev)) { jitSum += Math.Abs(v - prev); jitN++; }
                    prev = v;
                }
                vals.Sort();
                var ts = new TargetStats { Target = s.Targets[k], Sent = sent, Lost = lost, SilentTicks = quiet, SilentAtEnd = silent[k] != null && N > 0 && silent[k][N - 1] };
                if (vals.Count > 0)
                {
                    ts.MedianMs = Pct(vals, 0.5); ts.P95Ms = Pct(vals, 0.95); ts.P99Ms = Pct(vals, 0.99); ts.MaxMs = vals[vals.Count - 1];
                }
                ts.JitterMs = jitN > 0 ? jitSum / jitN : 0;
                med[k] = ts.MedianMs;
                double sens = Math.Max(0.25, opt.Sensitivity);
                if (s.Targets[k].Role == TargetRole.Loopback) thr[k] = 10.0 / sens;
                else thr[k] = Math.Max(opt.SpikeThresholdMs / sens, 0.75 * med[k]);
                ts.ThresholdMs = thr[k];
                r.Stats.Add(ts);
            }

            // ---- per tick states
            var st = new byte[K][];
            var ex = new float[K][];
            for (int k = 0; k < K; k++)
            {
                st[k] = new byte[N]; ex[k] = new float[N];
                int spikes = 0;
                for (int j = 0; j < N; j++)
                {
                    float v = s.Rtt[i0 + j][k];
                    if (silent[k] != null && silent[k][j]) v = float.NaN;
                    if (float.IsNaN(v)) { st[k][j] = StNone; ex[k][j] = float.NaN; }
                    else if (v < 0) { st[k][j] = StLoss; ex[k][j] = float.PositiveInfinity; }
                    else
                    {
                        float e = (float)(v - med[k]);
                        ex[k][j] = e;
                        if (e > thr[k]) { st[k][j] = StSpike; spikes++; } else st[k][j] = StOk;
                    }
                }
                r.Stats[k].Spikes = spikes;
            }

            // ---- groups along the path (targets that basically never answer are excluded: they'd look "down" constantly)
            var unresponsive = new bool[K];
            for (int k = 0; k < K; k++)
            {
                var ts = r.Stats[k];
                if (ts.SilentTicks > 0)
                    r.Notes.Add(s.Targets[k].Label + " (" + s.Targets[k].Address + ") stopped answering pings for " + TimeUtil.Duration(ts.SilentTicks * interval) +
                                (ts.SilentAtEnd ? " (and still isn't)" : "") + " while everything past it kept working. That isn't an outage: the device ignores pings, or its address changed. Those stretches are left out of the diagnosis.");
                if (ts.SilentTicks > 0 && ts.Sent < 60 && s.Targets[k].Role != TargetRole.Loopback) { unresponsive[k] = true; continue; }
                if (ts.Sent >= 60 && ts.LossPct >= 80 && s.Targets[k].Role != TargetRole.Loopback)
                {
                    unresponsive[k] = true;
                    r.Notes.Add(s.Targets[k].Label + " (" + s.Targets[k].Address + ") didn't answer " + ts.LossPct.ToString("0") + "% of pings, so it was left out of the diagnosis. Many devices, provider routers and game servers simply ignore pings. For a server, open Setup and save: AllScope offers the last hop on the way to it that does answer.");
                }
            }
            Func<TargetRole, int[]> idxOf = role => Enumerable.Range(0, K).Where(k => s.Targets[k].Role == role && s.Targets[k].Enabled && !unresponsive[k]).ToArray();
            int[] loop = idxOf(TargetRole.Loopback);
            var path = new List<Group>();
            int[] node = idxOf(TargetRole.MeshNode), gw = idxOf(TargetRole.Gateway), isp = idxOf(TargetRole.IspHop), inet = idxOf(TargetRole.Internet);
            if (node.Length > 0) path.Add(new Group { Layer = FaultLayer.PcSegment, Idx = node });
            if (gw.Length > 0) path.Add(new Group { Layer = FaultLayer.GatewaySegment, Idx = gw });
            if (isp.Length > 0) path.Add(new Group { Layer = FaultLayer.IspSegment, Idx = isp });
            if (inet.Length > 0) path.Add(new Group { Layer = FaultLayer.Upstream, Idx = inet });
            r.HasNode = node.Length > 0; r.HasIsp = isp.Length > 0; r.HasInternet = inet.Length > 0; r.HasLoopback = loop.Length > 0;
            if (path.Count == 0)
            {
                r.EnoughData = false; r.Headline = "No path targets configured"; r.Confidence = "Low";
                return r;
            }
            Group top = path[path.Count - 1];

            // ---- tick anomalies
            // A lower hop being slow/lost only counts when the internet-facing targets are affected at the same moment;
            // otherwise it is a router declining to answer pings (normal) and is just counted as an ignored blip.
            var linkBad = new bool[N];
            var anomaly = new bool[N];
            for (int j = 0; j < N; j++)
            {
                var sys = s.Sys[i0 + j];
                linkBad[j] = !settle[j] && (sys.Link == SysSample.LinkDown || sys.Link == SysSample.AdapterMissing);
                if (settle[j]) continue;
                bool a = linkBad[j];
                if (!a) foreach (int k in loop) if (st[k][j] >= StSpike) { a = true; break; }
                bool topAny = false;
                foreach (int k in top.Idx) if (st[k][j] >= StSpike) { topAny = true; break; }
                if (!a && top.Idx.Length >= 2 && MajorityBad(st, top.Idx, j)) a = true;
                if (!a && topAny)
                {
                    if (top.Idx.Length < 2) a = true;
                    else foreach (var g in path) { if (g == top) continue; foreach (int k in g.Idx) if (st[k][j] >= StSpike) { a = true; break; } if (a) break; }
                }
                if (!topAny && !linkBad[j])
                    foreach (var g in path) { if (g == top) continue; foreach (int k in g.Idx) if (st[k][j] >= StSpike) r.IgnoredBlips[k] = (r.IgnoredBlips.ContainsKey(k) ? r.IgnoredBlips[k] : 0) + 1; }
                anomaly[j] = a;
            }

            // ---- episodes
            var rxA = new float[N];
            var txA = new float[N];
            var cpu = new float[N];
            for (int j = 0; j < N; j++)
            {
                var sys = s.Sys[i0 + j];
                rxA[j] = Plausible(sys.RxMbps, sys.LinkMbps, s.Nic.StartSpeedMbps);
                txA[j] = Plausible(sys.TxMbps, sys.LinkMbps, s.Nic.StartSpeedMbps);
                cpu[j] = sys.Cpu;
            }
            // "High load" is judged separately for download and upload: uploads saturate far sooner on asymmetric lines.
            double hiRx = Math.Max(5.0, 0.4 * PctArr(rxA, 0.999));
            double hiTx = Math.Max(2.0, 0.4 * PctArr(txA, 0.999));
            r.HighThroughputMbps = Math.Min(hiRx, hiTx);
            int highTicks = 0; for (int j = 0; j < N; j++) if (rxA[j] >= hiRx || txA[j] >= hiTx) highTicks++;
            double pHigh = (double)highTicks / N;
            var load = new Load { Rx = rxA, Tx = txA, HiRx = hiRx, HiTx = hiTx };

            var procs = s.ProcsSnapshot();
            var markers = s.MarkersSnapshot();

            int jj = 0;
            while (jj < N)
            {
                if (!anomaly[jj]) { jj++; continue; }
                int a = jj, b = jj;
                int k2 = jj + 1;
                while (k2 < N)
                {
                    if (anomaly[k2]) { b = k2; k2++; continue; }
                    if (k2 - b > opt.MergeGapTicks) break;
                    if (s.TimeMs[i0 + k2] - s.TimeMs[i0 + k2 - 1] > gapLimit) break;
                    k2++;
                }
                var ep = BuildEpisode(s, r, i0, a, b, st, ex, loop, path, top, linkBad, load, cpu, procs, events);
                r.Episodes.Add(ep);
                jj = b + 1;
            }

            // ---- background (steady, random) loss / spikes not captured as bursts
            var inReal = new bool[N];
            foreach (var ep in r.Episodes)
                if (ep.Layer != FaultLayer.NonPropagating && ep.Layer != FaultLayer.Brief)
                    for (int j = ep.FirstTick; j <= ep.LastTick; j++) inReal[j] = true;
            var bgWeight = new Dictionary<FaultLayer, double>();
            var bgLossSum = new Dictionary<FaultLayer, double>();
            var bgWindows = new Dictionary<FaultLayer, int>();
            double bgTicksTotal = 0;
            const int W = 600;
            for (int w0 = 0; w0 < N; w0 += W)
            {
                int w1 = Math.Min(N, w0 + W);
                int remaining = 0;
                for (int j = w0; j < w1; j++) if (!inReal[j] && !linkBad[j] && !settle[j]) remaining++;
                if (remaining < 120) continue;
                bgTicksTotal += remaining;
                var lossR = new double[path.Count];
                var spikeR = new double[path.Count];
                for (int gi = 0; gi < path.Count; gi++)
                {
                    var lr = new List<double>(); var sr = new List<double>();
                    foreach (int k in path[gi].Idx)
                    {
                        int pr = 0, lo = 0, sp = 0;
                        for (int j = w0; j < w1; j++)
                        {
                            if (inReal[j] || linkBad[j] || settle[j]) continue;
                            byte x = st[k][j];
                            if (x == StNone) continue;
                            pr++; if (x == StLoss) lo++; else if (x == StSpike) sp++;
                        }
                        if (pr > 0) { lr.Add((double)lo / pr); sr.Add((double)sp / pr); }
                    }
                    lossR[gi] = lr.Count > 0 ? LowerMedian(lr) : double.NaN;
                    spikeR[gi] = sr.Count > 0 ? LowerMedian(sr) : double.NaN;
                }
                var segL = Segments(lossR);
                var segS = Segments(spikeR);
                for (int gi = 0; gi < path.Count; gi++)
                {
                    var layer = path[gi].Layer;
                    if (!bgLossSum.ContainsKey(layer)) bgLossSum[layer] = 0;
                    if (!double.IsNaN(segL[gi])) bgLossSum[layer] += segL[gi] * remaining;
                    double add = 0;
                    if (segL[gi] >= 0.01) add += segL[gi] * remaining * 3;
                    if (segS[gi] >= 0.03) add += segS[gi] * remaining;
                    if (add > 0)
                    {
                        bgWeight[layer] = (bgWeight.ContainsKey(layer) ? bgWeight[layer] : 0) + add;
                        bgWindows[layer] = (bgWindows.ContainsKey(layer) ? bgWindows[layer] : 0) + 1;
                    }
                }
            }

            // ---- DNS
            AnalyzeDns(s, r, i0, i1, st, path, linkBad);

            // ---- incidents & per-segment summaries
            foreach (var ep in r.Episodes)
            {
                if (ep.Layer == FaultLayer.Brief) { r.BriefCount++; continue; }
                if (ep.Layer == FaultLayer.NonPropagating)
                {
                    r.NonPropagatingCount++;
                    for (int gi = 0; gi < path.Count; gi++)
                        foreach (int k in path[gi].Idx)
                            for (int j = ep.FirstTick; j <= ep.LastTick; j++)
                                if (st[k][j] >= StSpike) { r.NonPropagatingByTarget[k] = (r.NonPropagatingByTarget.ContainsKey(k) ? r.NonPropagatingByTarget[k] : 0) + 1; break; }
                    continue;
                }
                r.Incidents.Add(ep);
            }
            r.Episodes.Sort((x, y) => x.StartMs.CompareTo(y.StartMs));
            r.Incidents = r.Incidents.Distinct().OrderBy(e => e.StartMs).ToList();

            foreach (var m in markers)
            {
                if (Fixes.IsChangeMarker(m) || Fixes.IsInfoMarker(m)) continue;
                if (m.TimeMs < r.FromMs - 60000 || m.TimeMs > r.ToMs + 60000) continue;
                r.MarkersTotal++;
                bool hit = false;
                foreach (var ep in r.Incidents)
                    if (m.TimeMs >= ep.StartMs - 90000 && m.TimeMs <= ep.EndMs + 90000) { ep.UserMarked = true; hit = true; }
                if (hit) r.MarkersMatched++;
            }

            var layersInOrder = new[] { FaultLayer.LocalStall, FaultLayer.LinkDown, FaultLayer.PcSegment, FaultLayer.GatewaySegment, FaultLayer.IspSegment, FaultLayer.Upstream, FaultLayer.DnsOnly };
            foreach (var L in layersInOrder)
            {
                var seg = new SegmentSummary { Layer = L, Name = Texts.LayerName(L, s.Topology, r.HasNode, r.HasIsp) };
                foreach (var ep in r.Incidents.Where(e => e.Layer == L))
                {
                    seg.Episodes++; seg.BadSeconds += Math.Max(interval, ep.DurationSec); seg.LossSeconds += ep.LossTicks * interval; seg.EpisodeWeight += ep.Weight;
                }
                if (bgWeight.ContainsKey(L)) { seg.BackgroundWeight = bgWeight[L]; seg.BackgroundWindows = bgWindows[L]; }
                if (bgLossSum.ContainsKey(L) && bgTicksTotal > 0) seg.BackgroundLossPct = 100.0 * bgLossSum[L] / bgTicksTotal;
                bool present = L == FaultLayer.LocalStall ? r.HasLoopback : L == FaultLayer.LinkDown ? true : L == FaultLayer.DnsOnly ? r.DnsSamples > 0 : path.Any(g => g.Layer == L);
                if (present || seg.TotalWeight > 0) r.Segments.Add(seg);
            }
            r.TotalWeight = r.Segments.Sum(x => x.TotalWeight);
            foreach (var seg in r.Segments) seg.Share = r.TotalWeight > 0 ? seg.TotalWeight / r.TotalWeight : 0;
            double hours = Math.Max(1.0 / 60, r.MonitoredSeconds / 3600.0);
            r.WeightPerHour = r.TotalWeight / hours;

            // ---- before/after for each change applied from DropScope
            foreach (var m in markers.Where(Fixes.IsChangeMarker).OrderBy(x => x.TimeMs))
            {
                if (m.TimeMs < r.FromMs || m.TimeMs > r.ToMs) continue;
                var ce = new ChangeEffect { TimeMs = m.TimeMs, What = m.Note.Substring(Fixes.MarkerPrefix.Length) };
                long afterFrom = m.TimeMs + 120000;
                for (int i = i0; i < i1; i++)
                {
                    long t = s.TimeMs[i];
                    if (t < m.TimeMs) ce.BeforeSeconds += interval; else if (t > afterFrom) ce.AfterSeconds += interval;
                }
                foreach (var ep in r.Incidents)
                {
                    if (ep.StartMs < m.TimeMs) { ce.BeforeIncidents++; ce.BeforeWeight += ep.Weight; if (ep.Layer == FaultLayer.LinkDown) ce.BeforeLinkDrops++; }
                    else if (ep.StartMs > afterFrom) { ce.AfterIncidents++; ce.AfterWeight += ep.Weight; if (ep.Layer == FaultLayer.LinkDown) ce.AfterLinkDrops++; }
                }
                r.Changes.Add(ce);
            }

            // ---- patterns
            ComputeHourly(s, r);
            ComputePeriodicity(r);
            // throughput correlation for ISP / upstream / backhaul problems
            var wanEps = r.Incidents.Where(e => e.Layer == FaultLayer.IspSegment || e.Layer == FaultLayer.Upstream).ToList();
            double wanW = wanEps.Sum(e => e.Weight);
            if (wanW > 0)
            {
                double hiW = wanEps.Where(e => e.HighThroughput).Sum(e => e.Weight);
                r.BufferbloatShare = hiW / wanW;
                r.BufferbloatLift = r.BufferbloatShare / Math.Max(pHigh, 0.002);
            }
            foreach (var ep in r.Incidents)
                if (ep.Procs != null)
                    foreach (var kv in ep.Procs.Top)
                        if (kv.Value >= 10) r.ProcessesDuringIncidents[kv.Key] = (r.ProcessesDuringIncidents.ContainsKey(kv.Key) ? r.ProcessesDuringIncidents[kv.Key] : 0) + 1;

            r.EnoughData = r.MonitoredSeconds >= 30 * 60;
            Scoring.Score(r);
            return r;
        }

        // Effective (propagating) rate decomposition. rates[i] for path layers in order; NaN = no data.
        // eff_i = min(rate_i .. rate_last): the part of a hop's badness that is also visible everywhere beyond it.
        // seg_i = eff_i - eff_(previous layer): what this segment adds.
        internal static double[] Segments(double[] rates)
        {
            int n = rates.Length;
            var eff = new double[n];
            double run = double.PositiveInfinity;
            for (int i = n - 1; i >= 0; i--)
            {
                if (double.IsNaN(rates[i])) { eff[i] = double.NaN; continue; }
                run = Math.Min(run, rates[i]);
                eff[i] = run;
            }
            var seg = new double[n];
            double prev = 0;
            for (int i = 0; i < n; i++)
            {
                if (double.IsNaN(eff[i])) { seg[i] = double.NaN; continue; }
                seg[i] = Math.Max(0, eff[i] - prev);
                prev = eff[i];
            }
            return seg;
        }

        private static Episode BuildEpisode(SessionData s, AnalysisResult r, int i0, int a, int b, byte[][] st, float[][] ex,
            int[] loop, List<Group> path, Group top, bool[] linkBad, Load load, float[] cpu, List<ProcSnapshot> procs, List<EventEntry> events)
        {
            var ep = new Episode { FirstTick = a, LastTick = b, Ticks = b - a + 1 };
            ep.StartMs = s.TimeMs[i0 + a];
            ep.EndMs = s.TimeMs[i0 + b] + s.IntervalMs;

            int linkTicks = 0, longestLink = 0, run = 0;
            for (int j = a; j <= b; j++)
            {
                if (linkBad[j]) { linkTicks++; run++; longestLink = Math.Max(longestLink, run); } else run = 0;
            }

            double loopRate = double.NaN;
            if (loop.Length > 0)
            {
                var lr = new List<double>();
                foreach (int k in loop) lr.Add(TargetRate(st[k], a, b));
                loopRate = LowerMedian(lr);
            }

            var rates = new double[path.Count];
            for (int gi = 0; gi < path.Count; gi++)
            {
                var lr = new List<double>();
                foreach (int k in path[gi].Idx) { double x = TargetRate(st[k], a, b); if (!double.IsNaN(x)) lr.Add(x); }
                rates[gi] = lr.Count > 0 ? LowerMedian(lr) : double.NaN;
                ep.Rates[path[gi].Layer] = rates[gi];
            }
            var seg = Segments(rates);

            // Weight = what the internet-facing traffic experienced during the episode.
            double w = 0; int lossTicks = 0; double maxEx = 0;
            for (int j = a; j <= b; j++)
            {
                int pr = 0, bad = 0, lo = 0;
                var exs = new List<float>();
                foreach (int k in top.Idx)
                {
                    byte x = st[k][j];
                    if (x == StNone) continue;
                    pr++; if (x >= StSpike) bad++; if (x == StLoss) lo++;
                    exs.Add(ex[k][j]);
                }
                if (pr == 0) { if (linkBad[j]) { w += 3; lossTicks++; } continue; }
                if (lo * 2 > pr || (pr <= 2 && lo == pr)) { w += 3; lossTicks++; }
                else if (bad * 2 > pr || (pr <= 2 && bad == pr)) w += 1;
                else if (bad > 0) w += 0.25;
                exs.Sort();
                float m = exs[(exs.Count - 1) / 2];
                if (!float.IsInfinity(m) && m > maxEx) maxEx = m;
            }
            ep.LossTicks = lossTicks;
            ep.MaxExcessMs = maxEx;

            if (linkTicks > 0)
            {
                ep.Layer = FaultLayer.LinkDown;
                ep.LongestOutageTicks = longestLink;
                w = Math.Max(w, linkTicks * 3.0);
            }
            else if (!double.IsNaN(loopRate) && loopRate >= 0.4)
            {
                ep.Layer = FaultLayer.LocalStall;
                ep.Rates[FaultLayer.LocalStall] = loopRate;
            }
            else
            {
                int best = -1; double bestSeg = 0;
                for (int gi = 0; gi < seg.Length; gi++)
                    if (!double.IsNaN(seg[gi]) && seg[gi] > bestSeg + 1e-9) { bestSeg = seg[gi]; best = gi; }
                // Badness at layers BELOW the winner that did not carry through means the pattern is
                // inconsistent with a single fault point (typical of random per-packet loss).
                double inconsistency = 0;
                if (best >= 0)
                    for (int gi = 0; gi < best; gi++)
                        if (!double.IsNaN(rates[gi])) inconsistency = Math.Max(inconsistency, rates[gi] - EffAt(rates, gi));
                bool brief = ep.Ticks <= 2;
                if (best < 0 || bestSeg < 0.25) ep.Layer = FaultLayer.NonPropagating;
                else if (inconsistency >= 0.5 * bestSeg) ep.Layer = brief ? FaultLayer.Brief : FaultLayer.NonPropagating;
                else if (brief && lossTicks > 0 && !AllLostAtSomeTick(st, path, best, a, b))
                    ep.Layer = FaultLayer.Brief; // a real 1-2 s outage drops every probe beyond the fault; scattered losses are random
                else
                {
                    ep.Layer = path[best].Layer;
                    // longest full outage of the faulty layer
                    int lr2 = 0, run2 = 0;
                    for (int j = a; j <= b; j++)
                    {
                        bool all = true, any = false;
                        foreach (int k in path[best].Idx) { if (st[k][j] == StNone) continue; any = true; if (st[k][j] != StLoss) { all = false; break; } }
                        if (any && all) { run2++; lr2 = Math.Max(lr2, run2); } else run2 = 0;
                    }
                    ep.LongestOutageTicks = lr2;
                }
            }
            ep.Weight = ep.Layer == FaultLayer.NonPropagating || ep.Layer == FaultLayer.Brief ? 0 : w;

            // context: throughput before/at start, CPU, events, process snapshot
            int t0 = Math.Max(0, a - 5), t1 = Math.Min(load.Rx.Length - 1, Math.Min(b, a + 10));
            double srx = 0, stx = 0; int tn = 0;
            for (int j = t0; j <= t1; j++) { srx += load.Rx[j]; stx += load.Tx[j]; tn++; }
            double mrx = tn > 0 ? srx / tn : 0, mtx = tn > 0 ? stx / tn : 0;
            ep.ThroughputMbps = mrx + mtx;
            ep.HighThroughput = mrx >= load.HiRx || mtx >= load.HiTx;
            double mc = 0;
            for (int j = Math.Max(0, a - 2); j <= b; j++) if (!float.IsNaN(cpu[j]) && cpu[j] > mc) mc = cpu[j];
            ep.MaxCpu = mc; ep.HighCpu = mc >= 85;

            foreach (var e in events)
            {
                if (e.Historical) continue;
                if (e.TimeMs >= ep.StartMs - 60000 && e.TimeMs <= ep.EndMs + 60000 && e.Kind != EventKind.Unknown) ep.NearbyEvents.Add(e);
            }
            foreach (var pz in procs)
                if (pz.TimeMs >= ep.StartMs - 5000 && pz.TimeMs <= ep.EndMs + 15000) { ep.Procs = pz; break; }
            return ep;
        }

        private static void AnalyzeDns(SessionData s, AnalysisResult r, int i0, int i1, byte[][] st, List<Group> path, bool[] linkBad)
        {
            if (s.Dns.Count == 0 || i1 <= i0) return;
            long from = s.TimeMs[i0], to = s.TimeMs[i1 - 1];
            var dnsOnlyTimes = new List<long>();
            for (int d = 0; d < s.Dns.Count; d++)
            {
                var ds = s.Dns[d];
                if (ds.TimeMs < from || ds.TimeMs > to) continue;
                bool sysProbed = !float.IsNaN(ds.SystemMs), pubProbed = !float.IsNaN(ds.PublicMs);
                if (!sysProbed && !pubProbed) continue;
                r.DnsSamples++;
                bool sysFail = sysProbed && ds.SystemMs < 0, pubFail = pubProbed && ds.PublicMs < 0;
                if (sysFail) r.DnsSystemFailures++;
                if (pubFail) r.DnsPublicFailures++;
                if (!sysFail) continue;
                // DNS-only means: the public resolver answered (when probed) and no packet loss anywhere on the
                // path around that moment. A query lost in a lossy burst is a network problem, not a DNS one.
                if (pubFail) continue;
                int ti = s.TickAtOrBefore(ds.TimeMs) - i0;
                bool networkBad = false;
                for (int j = Math.Max(0, ti - 3); j <= Math.Min(i1 - i0 - 1, ti + 3) && !networkBad; j++)
                {
                    if (j < 0) continue;
                    if (linkBad[j]) { networkBad = true; break; }
                    foreach (var g in path)
                        foreach (int k in g.Idx)
                            if (st[k][j] == StLoss && (g != path[path.Count - 1] || MajorityLost(st, g.Idx, j))) { networkBad = true; break; }
                }
                if (!networkBad) { r.DnsOnlyFailures++; dnsOnlyTimes.Add(ds.TimeMs); }
            }
            // Random packet loss hits both resolvers alike; only failures of YOUR resolver well beyond the
            // public resolver's failure count point at the DNS server itself.
            for (int d = 0; d < s.Dns.Count; d++)
            {
                var ds = s.Dns[d];
                if (ds.TimeMs < from || ds.TimeMs > to) continue;
                if (!float.IsNaN(ds.PublicMs) && ds.PublicMs < 0 && !float.IsNaN(ds.SystemMs) && ds.SystemMs >= 0) r.DnsPublicOnlyFailures++;
            }
            double excess = r.DnsOnlyFailures - 1.5 * r.DnsPublicOnlyFailures;
            if (r.DnsOnlyFailures < 3 || excess <= 0) return;
            double scale = excess / r.DnsOnlyFailures;
            // group DNS-only failures into episodes
            int idx = 0;
            while (idx < dnsOnlyTimes.Count)
            {
                int jdx = idx;
                while (jdx + 1 < dnsOnlyTimes.Count && dnsOnlyTimes[jdx + 1] - dnsOnlyTimes[jdx] <= 15000) jdx++;
                var ep = new Episode
                {
                    Layer = FaultLayer.DnsOnly,
                    StartMs = dnsOnlyTimes[idx],
                    EndMs = dnsOnlyTimes[jdx] + 2000,
                    Ticks = jdx - idx + 1,
                    Weight = (jdx - idx + 1) * 4.0 * scale,
                    FirstTick = Math.Max(0, s.TickAtOrBefore(dnsOnlyTimes[idx]) - i0),
                };
                ep.LastTick = Math.Max(ep.FirstTick, s.TickAtOrBefore(ep.EndMs) - i0);
                foreach (var e in s.EventsSnapshot())
                    if (!e.Historical && e.Kind == EventKind.DnsTimeout && e.TimeMs >= ep.StartMs - 30000 && e.TimeMs <= ep.EndMs + 30000) ep.NearbyEvents.Add(e);
                r.Episodes.Add(ep);
                idx = jdx + 1;
            }
        }

        private static void ComputeHourly(SessionData s, AnalysisResult r)
        {
            var w = new double[24];
            foreach (var ep in r.Incidents) w[s.ToLocal(ep.StartMs).Hour] += ep.Weight;
            for (int h = 0; h < 24; h++) r.HourlyRate[h] = r.HourlyMonitoredSec[h] > 0 ? w[h] / (r.HourlyMonitoredSec[h] / 3600.0) : 0;
        }

        /// <summary>Evening (18:00-23:59) vs rest-of-day rate for the given layers.</summary>
        internal static bool EveningConcentrated(AnalysisResult r, Func<Episode, bool> filter, out double ratio)
        {
            ratio = 0;
            double we = 0, wr = 0, se = 0, sr = 0;
            for (int h = 0; h < 24; h++) { if (h >= 18) se += r.HourlyMonitoredSec[h]; else sr += r.HourlyMonitoredSec[h]; }
            if (se < 1800 || sr < 3600) return false;
            foreach (var ep in r.Incidents.Where(filter))
            {
                int h = r.Session.ToLocal(ep.StartMs).Hour;
                if (h >= 18) we += ep.Weight; else wr += ep.Weight;
            }
            if (we + wr < 10) return false;
            double rateE = we / (se / 3600.0), rateR = (wr + 1) / (sr / 3600.0);
            ratio = rateE / rateR;
            return ratio >= 2.5 && we / (we + wr) >= 0.4;
        }

        private static void ComputePeriodicity(AnalysisResult r)
        {
            foreach (var layer in new[] { FaultLayer.LocalStall, FaultLayer.PcSegment, FaultLayer.GatewaySegment, FaultLayer.IspSegment, FaultLayer.Upstream })
            {
                var starts = r.Incidents.Where(e => e.Layer == layer).Select(e => e.StartMs / 1000.0).OrderBy(x => x).ToList();
                if (starts.Count < 6) continue;
                var iv = new List<double>();
                for (int i = 1; i < starts.Count; i++) iv.Add(starts[i] - starts[i - 1]);
                double bestP = 0; int bestCount = 0;
                foreach (var x in iv)
                {
                    if (x < 10) continue;
                    double tol = Math.Max(2.0, 0.05 * x);
                    int c = iv.Count(y => Math.Abs(y - x) <= tol);
                    if (c > bestCount) { bestCount = c; bestP = x; }
                }
                if (bestCount < 4) continue;
                double tolP = Math.Max(2.0, 0.05 * bestP);
                var cluster = iv.Where(y => Math.Abs(y - bestP) <= tolP).OrderBy(y => y).ToList();
                double P = cluster[cluster.Count / 2];
                int explained = 0;
                foreach (var y in iv)
                {
                    for (int m = 1; m <= 3; m++)
                        if (Math.Abs(y - m * P) <= Math.Max(2.0, 0.05 * m * P)) { explained++; break; }
                }
                double frac = (double)explained / iv.Count;
                if (frac >= 0.5)
                    r.Periodic.Add(new PeriodicityInfo { Layer = layer, PeriodSec = P, Fraction = frac, Count = starts.Count });
            }
        }

        private static void CollectEventEvidence(SessionData s, AnalysisResult r, List<EventEntry> events)
        {
            long startMs = s.StartMs;
            long minHist = long.MaxValue;
            foreach (var e in events)
            {
                if (e.Kind == EventKind.Unknown) continue;
                var dict = e.Historical ? r.HistoryEvents : r.SessionEvents;
                if (e.Historical)
                {
                    minHist = Math.Min(minHist, e.TimeMs);
                    if ((e.Kind == EventKind.LinkDown || e.Kind == EventKind.LinkUp || e.Kind == EventKind.NetworkDisconnected ||
                         e.Kind == EventKind.NicReset || e.Kind == EventKind.DhcpFailure || e.Kind == EventKind.WlanDisconnect) &&
                        EventClassifier.NearPowerTransition(e, events)) continue;
                }
                else
                {
                    if (e.TimeMs < s.StartMs - 5000) continue;
                    if ((e.Kind == EventKind.LinkDown || e.Kind == EventKind.LinkUp || e.Kind == EventKind.NetworkDisconnected || e.Kind == EventKind.WlanDisconnect) &&
                        EventClassifier.NearPowerTransition(e, events)) continue;
                }
                dict[e.Kind] = (dict.ContainsKey(e.Kind) ? dict[e.Kind] : 0) + 1;
            }
            if (minHist != long.MaxValue) r.HistoryDays = (int)Math.Max(1, Math.Round((startMs - minHist) / 86400000.0));
        }

        /// <summary>Ticks right after wake-up / app start / around sleep, when link changes are expected.</summary>
        private static bool[] SettleMask(SessionData s, List<EventEntry> events, List<Marker> markers, int i0, int i1, long gapLimit)
        {
            int N = Math.Max(0, i1 - i0);
            var settle = new bool[N];
            for (int j = 1; j < N; j++)
                if (s.TimeMs[i0 + j] - s.TimeMs[i0 + j - 1] > gapLimit)
                    for (int q = j; q < Math.Min(N, j + 60); q++) settle[q] = true;
            foreach (var e in events)
            {
                if (e.Historical) continue;
                if (e.Kind != EventKind.Sleep && e.Kind != EventKind.Resume && e.Kind != EventKind.SystemBoot && e.Kind != EventKind.SystemShutdown) continue;
                int c = s.TickAtOrBefore(e.TimeMs) - i0;
                for (int q = Math.Max(0, c - 30); q <= Math.Min(N - 1, c + 90); q++) if (q >= 0) settle[q] = true;
            }
            // a fix you applied from DropScope restarts the adapter: that blip is expected, not a fault
            foreach (var m in markers)
            {
                if (!Fixes.IsChangeMarker(m)) continue;
                int c = s.TickAtOrBefore(m.TimeMs) - i0;
                for (int q = Math.Max(0, c - 10); q <= Math.Min(N - 1, c + 120); q++) if (q >= 0) settle[q] = true;
            }
            for (int q = 0; q < Math.Min(N, 5); q++) settle[q] = true; // first seconds of a session
            return settle;
        }

        private static void CollectNicEvidence(SessionData s, AnalysisResult r, int i0, int i1, bool[] settle)
        {
            r.NicKnownIssue = EventClassifier.KnownNicIssue(s.Nic.Description);
            var speedCount = new Dictionary<double, int>();
            byte prevLink = SysSample.Unknown;
            double prevSpeed = 0;
            double interval = s.IntervalMs / 1000.0;
            for (int i = i0; i < i1; i++)
            {
                var x = s.Sys[i];
                if (settle[i - i0]) { if (x.Link != SysSample.Unknown) prevLink = x.Link; continue; }
                if (x.Link == SysSample.LinkUp && !float.IsNaN(x.LinkMbps) && x.LinkMbps > 0)
                {
                    double sp = Math.Round(x.LinkMbps);
                    speedCount[sp] = (speedCount.ContainsKey(sp) ? speedCount[sp] : 0) + 1;
                }
                if (x.Link == SysSample.LinkDown) r.LinkDownSeconds += interval;
                if (x.Link == SysSample.AdapterMissing) r.AdapterMissingSeconds += interval;
                if (prevLink == SysSample.LinkUp && (x.Link == SysSample.LinkDown || x.Link == SysSample.AdapterMissing)) r.LinkFlaps++;
                // per-second counts above a million are counter resets recorded by older builds, not real errors
                if (x.InErrors > 0 && x.InErrors < 1000000) r.InErrors += x.InErrors;
                if (x.InDiscards > 0 && x.InDiscards < 1000000) r.Discards += x.InDiscards;
                if (x.OutDiscards > 0 && x.OutDiscards < 1000000) r.Discards += x.OutDiscards;
                if (x.OutErrors > 0 && x.OutErrors < 1000000) r.OutErrors += x.OutErrors;
                if (x.Link != SysSample.Unknown) prevLink = x.Link;
            }
            if (speedCount.Count > 0)
            {
                r.BaselineLinkMbps = speedCount.OrderByDescending(kv => kv.Value).First().Key;
                double maxSp = speedCount.Keys.Max();
                if (s.Nic.StartSpeedMbps > maxSp) maxSp = s.Nic.StartSpeedMbps;
                r.SpeedsSeen = speedCount.Keys.OrderByDescending(x => x).ToList();
                // count transitions into a lower speed than the best seen
                prevSpeed = 0;
                for (int i = i0; i < i1; i++)
                {
                    var x = s.Sys[i];
                    if (x.Link != SysSample.LinkUp || float.IsNaN(x.LinkMbps) || x.LinkMbps <= 0) continue;
                    double sp = Math.Round(x.LinkMbps);
                    if (sp < maxSp && sp != prevSpeed) r.SpeedDownshifts++;
                    prevSpeed = sp;
                }
                if (r.BaselineLinkMbps < maxSp) r.BaselineLinkMbps = maxSp;
            }
        }

        /// <summary>Ticks in a row a hop must stay quiet (while hops past it answer) before it counts as "not answering" rather than lost.</summary>
        public const int SilentMinTicks = 30;

        /// <summary>Order along the path from the PC outwards; -1 for targets that aren't on it.</summary>
        public static int HopRank(TargetRole r)
        {
            switch (r)
            {
                case TargetRole.Loopback: return 0;
                case TargetRole.MeshNode: return 1;
                case TargetRole.Gateway: return 2;
                case TargetRole.IspHop: return 3;
                case TargetRole.Internet: return 4;
                default: return -1;
            }
        }

        /// <summary>
        /// For each target, which ticks of [i0, i1) fall in a long stretch where that inner hop (node, router, ISP hop) didn't
        /// answer while hops further out did. Traffic got through the device, so it was ignoring pings, or something else now
        /// has its address: not an outage. Null for a target with no such stretch.
        /// </summary>
        public static bool[][] SilentMask(SessionData s, int i0, int i1)
        {
            int K = s.Targets.Count;
            var res = new bool[K][];
            var rank = s.Targets.Select(t => HopRank(t.Role)).ToArray();
            for (int k = 0; k < K; k++)
            {
                if (rank[k] < 1 || rank[k] > 3) continue;
                int run0 = -1, n = 0, beyond = 0;
                for (int i = i0; i <= i1; i++)
                {
                    float v;
                    if (i < i1)
                    {
                        var row = s.Rtt[i];
                        if (k >= row.Length) continue;
                        v = row[k];
                        if (float.IsNaN(v)) continue;
                    }
                    else v = 0; // closes a stretch that runs to the end
                    if (v < 0)
                    {
                        if (run0 < 0) { run0 = i; n = 0; beyond = 0; }
                        n++;
                        var row = s.Rtt[i];
                        for (int q = 0; q < K && q < row.Length; q++)
                            if (rank[q] > rank[k] && !float.IsNaN(row[q]) && row[q] >= 0) { beyond++; break; }
                        continue;
                    }
                    if (run0 >= 0 && n >= SilentMinTicks && beyond * 2 >= n)
                    {
                        if (res[k] == null) res[k] = new bool[Math.Max(0, i1 - i0)];
                        for (int q = run0; q < i; q++) res[k][q - i0] = true;
                    }
                    run0 = -1;
                }
            }
            return res;
        }

        private static void ComputeStatsOnly(SessionData s, AnalysisResult r, int i0, int i1)
        {
            for (int k = 0; k < s.Targets.Count; k++)
            {
                var vals = new List<float>(); int sent = 0, lost = 0;
                for (int i = i0; i < i1; i++) { float v = s.Rtt[i][k]; if (float.IsNaN(v)) continue; sent++; if (v < 0) lost++; else vals.Add(v); }
                vals.Sort();
                var ts = new TargetStats { Target = s.Targets[k], Sent = sent, Lost = lost };
                if (vals.Count > 0) { ts.MedianMs = Pct(vals, 0.5); ts.P95Ms = Pct(vals, 0.95); ts.P99Ms = Pct(vals, 0.99); ts.MaxMs = vals[vals.Count - 1]; }
                r.Stats.Add(ts);
            }
        }

        private static double EffAt(double[] rates, int i)
        {
            double m = double.PositiveInfinity;
            for (int j = i; j < rates.Length; j++) if (!double.IsNaN(rates[j])) m = Math.Min(m, rates[j]);
            return double.IsInfinity(m) ? 0 : m;
        }

        private static bool AllLostAtSomeTick(byte[][] st, List<Group> path, int from, int a, int b)
        {
            for (int j = a; j <= b; j++)
            {
                bool all = true, any = false;
                for (int gi = from; gi < path.Count && all; gi++)
                    foreach (int k in path[gi].Idx)
                    {
                        if (st[k][j] == StNone) continue;
                        any = true;
                        if (st[k][j] != StLoss) { all = false; break; }
                    }
                if (any && all) return true;
            }
            return false;
        }

        /// <summary>Throughput sample, or 0 if missing or faster than the link could carry (counter reset artifact).</summary>
        internal static float Plausible(float mbps, float linkMbps, double nicMbps)
        {
            if (float.IsNaN(mbps) || mbps < 0) return 0;
            double link = linkMbps > 0 ? linkMbps : nicMbps > 0 ? nicMbps : 10000;
            return mbps > link * 1.25 ? 0 : mbps;
        }

        private sealed class Load
        {
            public float[] Rx, Tx;
            public double HiRx, HiTx;
        }

        private static double PctArr(float[] a, double p)
        {
            if (a.Length == 0) return 0;
            var c = (float[])a.Clone();
            Array.Sort(c);
            return c[Math.Min(c.Length - 1, (int)(p * (c.Length - 1)))];
        }

        private static bool MajorityLost(byte[][] st, int[] idx, int j)
        {
            int pr = 0, lo = 0;
            foreach (int k in idx) { byte x = st[k][j]; if (x == StNone) continue; pr++; if (x == StLoss) lo++; }
            return pr > 0 && lo * 2 > pr;
        }

        private static bool MajorityBad(byte[][] st, int[] idx, int j)
        {
            int pr = 0, bad = 0;
            foreach (int k in idx) { byte x = st[k][j]; if (x == StNone) continue; pr++; if (x >= StSpike) bad++; }
            if (pr == 0) return false;
            if (pr <= 2) return bad == pr;
            return bad * 2 > pr;
        }

        private static double TargetRate(byte[] st, int a, int b)
        {
            int pr = 0, bad = 0;
            for (int j = a; j <= b; j++) { byte x = st[j]; if (x == StNone) continue; pr++; if (x >= StSpike) bad++; }
            return pr > 0 ? (double)bad / pr : double.NaN;
        }

        internal static double LowerMedian(List<double> v)
        {
            if (v.Count == 0) return double.NaN;
            v.Sort();
            return v[(v.Count - 1) / 2];
        }

        private static double Pct(List<float> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            int i = (int)Math.Floor(p * (sorted.Count - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, i))];
        }
    }
}
