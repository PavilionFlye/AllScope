using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DropScope.Core;

static class Program
{
    static int failures = 0, passes = 0;
    static void Check(bool cond, string what)
    {
        if (cond) passes++;
        else { failures++; Console.WriteLine("  FAIL: " + what); }
    }

    static int Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "emit-fixes") { EmitFixes(args[1]); return 0; }
        int seeds = args.Length > 0 ? int.Parse(args[0]) : 5;
        string only = args.Length > 1 ? args[1] : null;
        if (only == null) { ClassifierTests(); SegmentTests(); }
        ScenarioTests(seeds, only);
        if (only == null) ExtraTests();
        if (only == null) ShortWindowSafety();
        if (only == null) IoAndReportTests();
        if (only == null) FixTests();
        if (args.Length > 1 && args[0] == "emit-fixes") { EmitFixes(args[1]); return 0; }
        if (args.Length > 2 && args[2] == "report") { var rr = Analyzer.Analyze(ScenarioGenerator.Generate(only ?? "backhaul", 1)); Console.WriteLine(ReportBuilder.ToPlainText(ReportBuilder.Build(rr), "DropScope report")); }
        Console.WriteLine();
        Console.WriteLine($"RESULT: {passes} passed, {failures} failed");
        return failures == 0 ? 0 : 1;
    }

    // Real-world Windows event text (as Windows renders it) -> expected category
    static void ClassifierTests()
    {
        Console.WriteLine("== Event log classifier ==");
        var cases = new (string prov, int id, string msg, string svc, EventKind kind, double speed)[]
        {
            ("e1dexpress", 27, "Intel(R) Ethernet Connection (7) I219-V\r\n Network link is disconnected.", "e1dexpress", EventKind.LinkDown, 0),
            ("e1dexpress", 32, "Intel(R) Ethernet Connection (7) I219-V\r\n Network link has been established at 1Gbps full duplex.", "e1dexpress", EventKind.LinkUp, 1000),
            ("e1dexpress", 32, "Intel(R) Ethernet Connection (7) I219-V\r\n Network link has been established at 100Mbps full duplex.", "", EventKind.LinkUp, 100),
            ("e2fnexpress", 27, "Intel(R) Ethernet Controller (3) I225-V\r\n Network link is disconnected.", "", EventKind.LinkDown, 0),
            ("e2fnexpress", 32, "Intel(R) Ethernet Controller (3) I225-V\r\n Network link has been established at 2.5Gbps full duplex.", "", EventKind.LinkUp, 2500),
            ("e1iexpress", 27, "", "e1iexpress", EventKind.LinkDown, 0),   // message DLL missing -> Intel id fallback
            ("rt640x", 27, "Realtek PCIe GbE Family Controller\r\n is disconnected from network.", "rt640x", EventKind.LinkDown, 0),
            ("rt640x", 32, "Realtek PCIe GbE Family Controller\r\n has established a link at 1000 Mbps full duplex.", "", EventKind.LinkUp, 1000),
            ("e1dexpress", 49, "Intel(R) Ethernet Connection I219-LM\r\n The network adapter is configured for auto-negotiation but the link partner is not. This may result in a duplex mismatch.", "", EventKind.DuplexOrNegotiationProblem, 0),
            ("Microsoft-Windows-NDIS", 10400, "The network interface \"Intel(R) Ethernet Controller (3) I225-V\" has begun resetting.  There will be a momentary disruption in network connectivity while the hardware resets. Reason: The network driver detected that its hardware has stopped responding to commands. This network interface has reset 3 time(s) since it was last initialized.", "", EventKind.NicReset, 0),
            ("Microsoft-Windows-NDIS", 10317, "Miniport Intel(R) Wi-Fi 6 AX201 160MHz, {5f1a...}, had event Fatal error: The miniport has detected an internal error", "", EventKind.NicError, 0),
            ("Tcpip", 4199, "The system detected an address conflict for IP address 192.168.4.37 with the system having network hardware address 00-11-22-33-44-55. Network operations on this system may be disrupted as a result.", "", EventKind.IpConflict, 0),
            ("Microsoft-Windows-Dhcp-Client", 1003, "Your computer was not able to renew its address from the network (from the DHCP Server) for the Network Card with network address 0x3C7C3F112233.  The following error occurred: \r\nThe semaphore timeout period has expired. . Your computer will continue to try and obtain an address on its own from the network address (DHCP) server.", "", EventKind.DhcpFailure, 0),
            ("Microsoft-Windows-DNS-Client", 1014, "Name resolution for the name www.youtube.com timed out after none of the configured DNS servers responded.", "", EventKind.DnsTimeout, 0),
            ("Microsoft-Windows-Kernel-Power", 42, "The system is entering sleep.\r\n\r\nSleep Reason: Application API", "", EventKind.Sleep, 0),
            ("Microsoft-Windows-Kernel-Power", 107, "The system has resumed from sleep.", "", EventKind.Resume, 0),
            ("Microsoft-Windows-Power-Troubleshooter", 1, "The system has returned from a low power state.\r\n\r\nSleep Time: 2026-11-20T03:12:44Z\r\nWake Time: 2026-11-20T11:02:10Z\r\n\r\nWake Source: Device -USB Composite Device", "", EventKind.Resume, 0),
            ("Microsoft-Windows-Kernel-Power", 41, "The system has rebooted without cleanly shutting down first. This error could be caused if the system stopped responding, crashed, or lost power unexpectedly.", "", EventKind.UnexpectedShutdown, 0),
            ("EventLog", 6006, "The Event log service was stopped.", "", EventKind.SystemShutdown, 0),
            ("EventLog", 6005, "The Event log service was started.", "", EventKind.SystemBoot, 0),
            ("Microsoft-Windows-WindowsUpdateClient", 44, "Windows Update started downloading an update.", "", EventKind.WindowsUpdateDownload, 0),
            ("Microsoft-Windows-NetworkProfile", 10001, "Network Disconnected\r\n Name: Home Mesh\r\n Desc: Network\r\n Type: Unmanaged\r\n State: Disconnected\r\n Category: Private", "", EventKind.NetworkDisconnected, 0),
            ("Microsoft-Windows-NetworkProfile", 10000, "Network Connected\r\n Name: Home Mesh\r\n Desc: Network\r\n Type: Unmanaged\r\n State: Connected,IPV4 (Internet)\r\n Category: Private", "", EventKind.NetworkConnected, 0),
            ("Microsoft-Windows-WLAN-AutoConfig", 8003, "WLAN AutoConfig service has successfully disconnected from a wireless network.", "", EventKind.WlanDisconnect, 0),
            ("Netwtw10", 5002, "Intel(R) Wi-Fi 6 AX201 160MHz : Has encountered an internal error and has failed.", "", EventKind.NicError, 0),
            ("Netwtw10", 6062, "Intel(R) Wi-Fi 6 AX201 160MHz : Lso was triggered", "", EventKind.Unknown, 0),
            ("Service Control Manager", 7036, "The Windows Update service entered the running state.", "", EventKind.Unknown, 0),
            ("Microsoft-Windows-Kernel-General", 1, "The system time has changed to 2026-11-20T13:00:00.000Z from 2026-11-20T13:00:05.000Z.", "", EventKind.TimeChange, 0),
        };
        foreach (var c in cases)
        {
            double sp;
            var k = EventClassifier.Classify(c.prov, c.id, c.msg, c.svc, out sp);
            Check(k == c.kind, $"{c.prov}/{c.id} -> {k}, expected {c.kind}");
            if (c.speed > 0) Check(Math.Abs(sp - c.speed) < 0.1, $"{c.prov}/{c.id} speed {sp} expected {c.speed}");
        }
        Check(EventClassifier.KnownNicIssue("Intel(R) Ethernet Controller (3) I225-V") != null, "I225 known issue");
        Check(EventClassifier.KnownNicIssue("Intel(R) Ethernet Connection (7) I219-V") == null, "I219 no known issue");
        Console.WriteLine($"  {cases.Length} event samples checked");
    }

    static void SegmentTests()
    {
        Console.WriteLine("== Path decomposition ==");
        // node, gw, isp, inet rates
        var seg = Analyzer.Segments(new double[] { 0, 0.6, 0.6, 0.62 });
        Check(seg[1] > 0.55 && seg[0] == 0 && seg[2] < 0.01, "burst starting at router -> gateway segment");
        seg = Analyzer.Segments(new double[] { 0, 0, 1.0, 0 });
        Check(seg.All(x => x < 0.01), "ISP hop alone (ICMP deprioritized) -> nothing propagates");
        seg = Analyzer.Segments(new double[] { 1, 1, 1, 1 });
        Check(seg[0] == 1, "outage at first hop -> PC segment");
        seg = Analyzer.Segments(new double[] { 0, double.NaN, 0.5, 0.5 });
        Check(seg[2] == 0.5 && double.IsNaN(seg[1]), "missing layer skipped");
    }

    static void ScenarioTests(int seeds, string only)
    {
        Console.WriteLine($"== Scenarios ({seeds} random seeds each) ==");
        foreach (var sc in ScenarioGenerator.All)
        {
            if (only != null && sc.Key != only) continue;
            var tops = new Dictionary<string, int>();
            var sw = Stopwatch.StartNew();
            for (int seed = 1; seed <= seeds; seed++)
            {
                var s = ScenarioGenerator.Generate(sc.Key, seed);
                var r = Analyzer.Analyze(s);
                string top = r.Healthy ? "HEALTHY" : (!r.EnoughData ? "NOT-ENOUGH" : r.Top?.Culprit.ToString() ?? "none");
                tops[top] = tops.TryGetValue(top, out var c) ? c + 1 : 1;
                string tag = $"[{sc.Key} seed {seed}]";
                if (sc.ExpectHealthy) Check(r.Healthy, $"{tag} expected healthy, got {Describe(r)}");
                else if (sc.AcceptHealthy && r.Healthy) Check(true, "");
                else if (sc.ExpectNotEnoughData) Check(!r.EnoughData, $"{tag} expected not-enough-data, got {Describe(r)}");
                else
                {
                    Check(!r.Healthy, $"{tag} expected a problem, got healthy ({r.WeightPerHour:0.0}/h)");
                    if (sc.Expected.HasValue) Check(r.Top != null && r.Top.Culprit == sc.Expected.Value, $"{tag} expected {sc.Expected}, got {Describe(r)}");
                    foreach (var a in sc.AlsoExpected)
                        Check(r.Culprits.Take(3).Any(x => x.Culprit == a), $"{tag} expected {a} in top 3, got {Describe(r)}");
                    Check(r.Confidence == "High" || r.Confidence == "Medium" || sc.Key == "node" || sc.Key == "router", $"{tag} confidence {r.Confidence} ({r.ConfidenceReason})");
                }
                if (seed == 1 && only != null) Dump(r);
            }
            var s1 = ScenarioGenerator.Generate(sc.Key, 1);
            var r1 = Analyzer.Analyze(s1);
            Console.WriteLine($"  {sc.Key,-14} -> {string.Join(", ", tops.Select(kv => kv.Key + " x" + kv.Value)),-32} | seed1: {Describe(r1)}  ({sw.ElapsedMilliseconds / seeds} ms/run)");
        }
    }

    static void ExtraTests()
    {
        Console.WriteLine("== Extra checks ==");
        // Historical link-downs right at shutdown/boot must not count as faults
        var h = Analyzer.Analyze(ScenarioGenerator.Generate("healthy", 3));
        Check(!h.HistoryEvents.ContainsKey(EventKind.LinkDown), "boot/shutdown link-downs filtered from history (got " + (h.HistoryEvents.ContainsKey(EventKind.LinkDown) ? h.HistoryEvents[EventKind.LinkDown] : 0) + ")");
        var c = Analyzer.Analyze(ScenarioGenerator.Generate("cable", 3));
        Check(c.HistoryEvents.ContainsKey(EventKind.LinkDown) && c.HistoryEvents[EventKind.LinkDown] >= 8, "cable history link-downs counted");
        Check(c.SpeedDownshifts > 0, "cable downshift detected");
        // Periodicity found for scheduled problems
        var p = Analyzer.Analyze(ScenarioGenerator.Generate("periodic", 2));
        var per = p.Periodic.FirstOrDefault(x => x.Layer == FaultLayer.GatewaySegment);
        Check(per != null && Math.Abs(per.PeriodSec - 120) < 6, "periodic backhaul ~120 s detected (" + (per?.PeriodSec.ToString("0") ?? "none") + ")");
        var l = Analyzer.Analyze(ScenarioGenerator.Generate("localsw", 2));
        var perL = l.Periodic.FirstOrDefault(x => x.Layer == FaultLayer.LocalStall);
        Check(perL != null && Math.Abs(perL.PeriodSec - 600) < 20, "local stall ~600 s detected (" + (perL?.PeriodSec.ToString("0") ?? "none") + ")");
        Check(l.ProcessesDuringIncidents.ContainsKey("VendorUpdateService"), "culprit process captured");
        // Non-propagating hops should not be flagged in a healthy run (but should be counted)
        var d = Analyzer.Analyze(ScenarioGenerator.Generate("deprio", 2));
        Check(d.IgnoredBlips.Values.Sum() > 100, "deprioritized blips counted as ignored (" + d.IgnoredBlips.Values.Sum() + ")");
        // Evening pattern
        var e = Analyzer.Analyze(ScenarioGenerator.Generate("ispcongestion", 2));
        Check(e.EveningPattern, "ISP congestion evening pattern");
        var b = Analyzer.Analyze(ScenarioGenerator.Generate("bufferbloat", 2));
        Check(b.BufferbloatLift > 3, "bufferbloat lift " + b.BufferbloatLift.ToString("0.0"));
        // A mesh node that stops answering pings (or changed address) while the router and internet work: not an outage,
        // and it must not take the blame for problems further out.
        foreach (var key in new[] { "ispline", "backhaul" })
        {
            var q = ScenarioGenerator.Generate(key, 2);
            int nk = q.Targets.FindIndex(t => t.Role == TargetRole.MeshNode);
            int a = q.TickCount / 3, z = q.TickCount; // from a third of the way through to the end
            for (int i = a; i < z; i++) q.Rtt[i][nk] = -1f;
            var rq = Analyzer.Analyze(q);
            var baseR = Analyzer.Analyze(ScenarioGenerator.Generate(key, 2));
            Check(rq.Stats[nk].SilentTicks > (z - a) * 0.7, key + ": quiet node stretch recognised (" + rq.Stats[nk].SilentTicks + " of " + (z - a) + " ticks)");
            Check(rq.Stats[nk].SilentAtEnd, key + ": quiet node flagged as quiet now");
            Check(rq.Stats[nk].LossPct < 5, key + ": quiet node isn't reported as lost (" + rq.Stats[nk].LossPct.ToString("0.0") + "%)");
            Check(rq.Top != null && baseR.Top != null && rq.Top.Culprit == baseR.Top.Culprit, key + ": same top suspect with a quiet node (" + rq.Top?.Culprit + " vs " + baseR.Top?.Culprit + ")");
            Check(!rq.Incidents.Any(x => x.Layer == FaultLayer.PcSegment && x.StartMs > q.TimeMs[a] + 60000), key + ": no incidents blamed on the quiet node");
            var silentMask = Analyzer.SilentMask(q, 0, q.TickCount);
            Check(silentMask[nk] != null && silentMask[q.Targets.FindIndex(t => t.Role == TargetRole.Internet)] == null, key + ": only the node is masked");
        }
        // Marker matching
        var sm = ScenarioGenerator.Generate("backhaul", 4);
        var rr0 = Analyzer.Analyze(sm);
        var inc = rr0.Incidents.First(x => x.Layer == FaultLayer.GatewaySegment);
        sm.Markers.Add(new Marker { TimeMs = inc.StartMs + 20000, Note = "game lagged" });
        sm.Markers.Add(new Marker { TimeMs = sm.StartMs + 3 * 3600 * 1000L + 1234, Note = "?" });
        var rr = Analyzer.Analyze(sm);
        Check(rr.MarkersTotal == 2 && rr.MarkersMatched >= 1, "markers matched " + rr.MarkersMatched + "/" + rr.MarkersTotal);
        // Time-window filtering
        var full = ScenarioGenerator.Generate("backhaul", 5);
        var part = Analyzer.Analyze(full, new AnalysisOptions { FromMs = full.StartMs, ToMs = full.StartMs + 6 * 3600 * 1000L });
        Check(Math.Abs(part.MonitoredSeconds - 6 * 3600) < 60, "window filter monitored " + part.MonitoredSeconds);
        // Adapter restart artifacts from old builds (counter reset read as a wrap) must not count as load or errors
        var art = ScenarioGenerator.Generate("backhaul", 6);
        var bad = art.Sys[5000]; bad.RxMbps = 34000; bad.InErrors = int.MaxValue; art.Sys[5000] = bad;
        var ra = Analyzer.Analyze(art);
        Check(ra.InErrors < 1000, "counter-reset artifact ignored for errors (" + ra.InErrors + ")");
        Check(ra.Top != null && ra.Top.Culprit == Culprit.Backhaul && !ra.Culprits.Any(c => c.Culprit == Culprit.EthernetCable && c.Share > 0.1), "artifact doesn't create a cable suspect");
        Check(Analyzer.Plausible(1885, 1000, 1000) == 0 && Analyzer.Plausible(500, 1000, 1000) == 500, "throughput plausibility");
        // Healthy run should not invent link problems
        Check(h.LinkFlaps == 0 && h.InErrors == 0, "healthy has no link problems");
    }

    // With less data the tool may be unsure, but it must never be confidently WRONG.
    static void ShortWindowSafety()
    {
        Console.WriteLine("== Short-window safety (2/4/8 h slices, 4 seeds) ==");
        int runs = 0, correct = 0, unsure = 0;
        foreach (var sc in ScenarioGenerator.All)
        {
            if (sc.ExpectNotEnoughData) continue;
            for (int seed = 11; seed <= 14; seed++)
            {
                var full = ScenarioGenerator.Generate(sc.Key, seed);
                foreach (double hrs in new[] { 2.0, 4.0, 8.0 })
                {
                    long from = full.StartMs + (long)((seed % 3) * 4 * 3600 * 1000L);
                    var r = Analyzer.Analyze(full, new AnalysisOptions { FromMs = from, ToMs = from + (long)(hrs * 3600 * 1000) });
                    runs++;
                    bool confident = !r.Healthy && r.EnoughData && (r.Confidence == "High" || r.Confidence == "Medium");
                    var expectedSet = new List<Culprit>();
                    if (sc.Expected.HasValue) expectedSet.Add(sc.Expected.Value);
                    expectedSet.AddRange(sc.AlsoExpected);
                    if (sc.ExpectHealthy)
                    {
                        Check(!confident, $"[{sc.Key} {hrs}h seed {seed}] healthy network got confident culprit {Describe(r)}");
                        if (!confident) correct++;
                        continue;
                    }
                    if (!confident) { unsure++; continue; }
                    bool ok = expectedSet.Contains(r.Top.Culprit) || (sc.Key == "router" && r.Top.Culprit == Culprit.Backhaul) || (sc.Key == "node" && r.Top.Culprit != Culprit.Backhaul && SameLan(r.Top.Culprit));
                    Check(ok, $"[{sc.Key} {hrs}h seed {seed}] confidently wrong: {Describe(r)}");
                    if (ok) correct++;
                }
            }
        }
        Console.WriteLine($"  {runs} slices: {correct} correct, {unsure} unsure/healthy (acceptable), {runs - correct - unsure} confidently wrong");
    }

    static void IoAndReportTests()
    {
        Console.WriteLine("== Save/load round trip + report ==");
        foreach (var key in new[] { "cable", "nic", "localsw", "dns" })
        {
            var s = ScenarioGenerator.Generate(key, 3, 6);
            s.Markers.Add(new Marker { TimeMs = s.StartMs + 3600_000, Note = "lag, \"quoted\", comma" });
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dropscope_rt_" + key);
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            SessionIO.SaveAll(s, dir);
            var l = SessionIO.Load(dir);
            Check(l.TickCount == s.TickCount, $"{key}: ticks {l.TickCount} vs {s.TickCount}");
            Check(l.Targets.Count == s.Targets.Count && l.Targets.Select(t => t.Role).SequenceEqual(s.Targets.Select(t => t.Role)), $"{key}: targets");
            Check(l.Events.Count == s.Events.Count, $"{key}: events {l.Events.Count} vs {s.Events.Count}");
            Check(l.Events.Zip(s.Events, (a, b) => a.Kind == b.Kind && a.Message == b.Message.Replace("\r\n", "\n").Replace("\r", "\n")).All(x => x), $"{key}: event content");
            Check(l.Markers.Count == 1 && l.Markers[0].Note == "lag, \"quoted\", comma", $"{key}: marker note '{(l.Markers.Count > 0 ? l.Markers[0].Note : "")}'");
            Check(l.Procs.Count == s.Procs.Count, $"{key}: procs");
            Check(l.Nic.Description == s.Nic.Description && l.Nic.EeeEnabled == s.Nic.EeeEnabled, $"{key}: nic");
            bool same = true;
            for (int i = 0; i < s.TickCount && same; i += 97)
                for (int k = 0; k < s.Targets.Count; k++)
                {
                    float a = s.Rtt[i][k], b = l.Rtt[i][k];
                    if (!(a == b || (float.IsNaN(a) && float.IsNaN(b)))) { same = false; break; }
                }
            Check(same, $"{key}: rtt values identical");
            var r1 = Analyzer.Analyze(s); var r2 = Analyzer.Analyze(l);
            Check(r1.Top?.Culprit == r2.Top?.Culprit && Math.Abs((r1.Top?.Share ?? 0) - (r2.Top?.Share ?? 0)) < 0.02, $"{key}: same diagnosis after reload ({r1.Top?.Culprit} vs {r2.Top?.Culprit})");
            var rep = ReportBuilder.ToPlainText(ReportBuilder.Build(r2), "t");
            Check(rep.Length > 500, $"{key}: report text");
        }
        // settings round trip
        var st = new AppSettings { IntervalMs = 500, Sensitivity = 1.5, AdapterId = "{abc}" };
        st.Topology.Backhaul = BackhaulType.MocaOrPowerline;
        st.Targets.Add(new TargetInfo("n1", TargetRole.MeshNode, "Node | office", "192.168.4.23"));
        string sp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dropscope_settings_test.ini");
        st.Save(sp);
        var st2 = AppSettings.Load(sp);
        Check(st2.IntervalMs == 500 && st2.Sensitivity == 1.5 && st2.Topology.Backhaul == BackhaulType.MocaOrPowerline && st2.Targets.Count == 1 && st2.Targets[0].Address == "192.168.4.23", "settings round trip");
    }

    static void EmitFixes(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        int n = 1;
        foreach (var f in Fixes.All.Where(x => x.Url == null))
        {
            string b = n.ToString("00") + "-" + f.Key.Replace('_', '-');
            System.IO.File.WriteAllText(System.IO.Path.Combine(dir, b + ".ps1"), string.Join("\r\n", Fixes.FileScript(f, false)) + "\r\n", new System.Text.UTF8Encoding(true));
            if (f.UndoBody != null) System.IO.File.WriteAllText(System.IO.Path.Combine(dir, b + "-undo.ps1"), string.Join("\r\n", Fixes.FileScript(f, true)) + "\r\n", new System.Text.UTF8Encoding(true));
            n++;
        }
        Console.WriteLine("wrote fixes to " + dir);
    }

    static void FixTests()
    {
        Console.WriteLine("== Fix scripts + change markers ==");
        foreach (var f in Fixes.All)
        {
            if (f.Url != null) continue;
            foreach (bool undo in new[] { false, true })
            {
                if (undo && f.UndoBody == null) continue;
                var app = Fixes.AppScript(f, undo, "{6F1D0C2A-8E1B-4B7E-9A55-3C1D2E4F5A6B}", "Intel(R) Ethernet Controller (3) I225-V");
                var file = Fixes.FileScript(f, undo);
                foreach (var lines in new[] { app, file })
                {
                    string cmd = Fixes.ToCommand(lines);
                    Check(cmd.IndexOf('"') < 0, f.Key + (undo ? " undo" : "") + ": no double quotes");
                    Check(!System.Text.RegularExpressions.Regex.IsMatch(cmd, @";\s*(else|elseif|catch|finally)\b"), f.Key + ": no statement split before else/catch");
                    foreach (var line in lines.Where(l => !l.TrimStart().StartsWith("#")))
                    {
                        int br = 0, pa = 0, sq = 0;
                        foreach (char ch in line) { if (ch == '\'') sq++; if (sq % 2 == 1) continue; if (ch == '{') br++; if (ch == '}') br--; if (ch == '(') pa++; if (ch == ')') pa--; }
                        Check(br == 0 && pa == 0 && sq % 2 == 0, f.Key + ": balanced line: " + line);
                    }
                }
                Check(Fixes.ToCommand(app).Contains("{6F1D0C2A-8E1B-4B7E-9A55-3C1D2E4F5A6B}"), f.Key + ": targets the selected adapter");
            }
        }
        Check(Fixes.ToCommand(Fixes.AppScript(Fixes.Find("pm_off"), false, "{x}", "d")).Contains("*IdleRestriction' -RegistryValue 1"), "power fix handles NetAdapter drivers");
        Check(Fixes.ToCommand(Fixes.AppScript(Fixes.Find("pm_off"), false, "{x}", "d")).Contains("HKLM:\\SYSTEM\\CurrentControlSet"), "registry path has single backslashes in PowerShell");
        var nicIdle = new NicInfo(); nicIdle.AdvancedSettings["*IdleRestriction"] = "0"; nicIdle.PowerSavingAllowed = true;
        Check(Fixes.Find("pm_off").State(nicIdle, "").Contains("Idle power down restriction"), "power fix state reads IdleRestriction");
        // recommendations follow the diagnosis
        var rn = Analyzer.Analyze(ScenarioGenerator.Generate("nic", 1));
        var rec = Fixes.RecommendedFor(rn).Select(x => x.Key).ToList();
        Check(rec.Contains("eee_off") && rec.Contains("pm_off") && rec.Contains("speed_1g") && rec.Contains("driver"), "NIC diagnosis suggests EEE/power/1G/driver (" + string.Join(",", rec) + ")");
        var rd = Analyzer.Analyze(ScenarioGenerator.Generate("dns", 1));
        Check(Fixes.RecommendedFor(rd).Any(x => x.Key == "dns_public"), "DNS diagnosis suggests DNS fixes");
        Check(Fixes.RecommendedFor(Analyzer.Analyze(ScenarioGenerator.Generate("healthy", 1))).Count == 0, "healthy suggests nothing");
        // applying a fix restarts the adapter: that link drop must not be blamed on hardware; before/after computed
        var s = ScenarioGenerator.Generate("backhaul", 2);
        long at = s.StartMs + 12 * 3600 * 1000L;
        s.Markers.Add(new Marker { TimeMs = at, Note = Fixes.MarkerPrefix + "Turn off Energy Efficient Ethernet / Green Ethernet" });
        int ti = s.TickAtOrBefore(at);
        for (int i = ti + 3; i < ti + 11; i++) { var x = s.Sys[i]; x.Link = SysSample.LinkDown; s.Sys[i] = x; var rr = s.Rtt[i]; for (int k = 1; k < rr.Length; k++) rr[k] = -1; }
        var r = Analyzer.Analyze(s);
        Check(r.LinkFlaps == 0 && !r.Incidents.Any(e => e.Layer == FaultLayer.LinkDown), "fix restart not counted as a link drop");
        Check(r.Changes.Count == 1 && r.Changes[0].BeforeSeconds > 11 * 3600 && r.Changes[0].AfterSeconds > 11 * 3600, "before/after windows computed");
        Check(r.MarkersTotal == 0, "change markers aren't counted as 'mark a drop'");
        var txt = ReportBuilder.ToPlainText(ReportBuilder.Build(r), "t");
        Check(txt.Contains("CHANGES YOU MADE") && txt.Contains("before:") && txt.Contains("after:"), "report shows before/after");
        // without the marker the same blip IS a link drop (control)
        s.Markers.Clear();
        Check(Analyzer.Analyze(s).LinkFlaps == 1, "control: unmarked restart is a link drop");
    }

    static bool SameLan(Culprit c) => c == Culprit.FirstDevice || c == Culprit.NicDriver || c == Culprit.EthernetCable;

    static string Describe(AnalysisResult r)
    {
        if (!r.EnoughData) return "not-enough-data";
        if (r.Healthy) return $"HEALTHY ({r.WeightPerHour:0.0}/h)";
        return string.Join(" > ", r.Culprits.Take(3).Select(c => $"{c.Culprit} {c.Share * 100:0}%")) + $" [{r.Confidence}, {r.Incidents.Count} inc, {r.WeightPerHour:0}/h]";
    }

    static void Dump(AnalysisResult r)
    {
        Console.WriteLine("    headline: " + r.Headline + " | " + r.Confidence + " | " + r.ConfidenceReason);
        foreach (var s in r.Segments) Console.WriteLine($"    seg {s.Layer,-15} ep={s.Episodes,4} bad={s.BadSeconds,7:0}s loss={s.LossSeconds,6:0}s w={s.EpisodeWeight,8:0.0} bg={s.BackgroundWeight,7:0.0} ({s.BackgroundLossPct:0.00}%) share={s.Share:P0}");
        foreach (var c in r.Culprits) { Console.WriteLine($"    {c.Culprit,-14} {c.Share:P0}"); foreach (var e in c.Evidence) Console.WriteLine("       - " + e); }
        foreach (var p in r.Periodic) Console.WriteLine($"    periodic {p.Layer} {p.PeriodSec:0}s {p.Fraction:P0}");
        Console.WriteLine($"    nonprop={r.NonPropagatingCount} bufferbloat share={r.BufferbloatShare:0.00} lift={r.BufferbloatLift:0.0} evening={r.EveningPattern} {r.EveningRatio:0.0}");
    }
}
