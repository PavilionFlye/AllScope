using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MemScope.Core;

static class Program
{
    static int fails = 0, passes = 0;
    static void Check(bool c, string what) { if (c) passes++; else { fails++; Console.WriteLine("  FAIL: " + what); } }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "floors") { Probe.Floors(args[1]); return 0; }
        if (args.Length > 0 && args[0] == "groups")
        {
            var a = MemAnalyzer.Analyze(MemScenarios.Generate(args[1], 1));
            foreach (var g in a.Groups) Console.WriteLine(g.Group + " | " + g.Path + " | startup=" + (g.Startup == null ? "-" : g.Startup.Name));
            return 0;
        }
        int seeds = args.Length > 0 ? int.Parse(args[0]) : 4;
        string only = args.Length > 1 ? args[1] : null;
        TrendTests();
        ClosedAppTest();
        foreach (var sc in MemScenarios.All)
        {
            if (only != null && sc.Key != only) continue;
            var sw = Stopwatch.StartNew();
            string summary = "";
            for (int seed = 1; seed <= seeds; seed++)
            {
                var s = MemScenarios.Generate(sc.Key, seed);
                var a = MemAnalyzer.Analyze(s);
                string tag = "[" + sc.Key + " seed " + seed + "]";
                foreach (var k in sc.MustHave) Check(a.Findings.Any(f => f.Kind == k), tag + " must have " + k + " | " + Describe(a));
                foreach (var k in sc.MustNotHave) Check(!a.Findings.Any(f => f.Kind == k), tag + " must NOT have " + k + " | " + Describe(a));
                foreach (var g in sc.MustFlagGroups) Check(a.Findings.Any(f => f.Group == g && f.Sev <= Severity.Low), tag + " must flag " + g + " | " + Describe(a));
                foreach (var g in sc.MustNotLeakGroups) Check(!a.Findings.Any(f => f.Group == g && (f.Kind == FindingKind.MemoryLeak || f.Kind == FindingKind.HandleLeak)), tag + " must not call " + g + " a leak | " + Describe(a));
                if (seed == 1) summary = Describe(a);
                if (seed == 1 && only != null) Dump(a);
            }
            Console.WriteLine($"  {sc.Key,-13} {sw.ElapsedMilliseconds / seeds,5} ms/run | {summary}");
        }
        if (only == null) SliceTests();
        if (only == null) IoTests();
        if (args.Length > 2 && args[2] == "report") Console.WriteLine(MemReport.ToPlainText(MemReport.Build(MemAnalyzer.Analyze(MemScenarios.Generate(only, 1))), "MemScope report"));
        Console.WriteLine($"RESULT: {passes} passed, {fails} failed");
        return fails == 0 ? 0 : 1;
    }

    static void TrendTests()
    {
        var lin = Enumerable.Range(0, 400).Select(i => new KeyValuePair<long, double>(i * 15000L, 100e6 + i * 15000L / 3600000.0 * 100 * (1 << 20))).ToList();
        var t = MemAnalyzer.Trend(lin);
        Check(Math.Abs(t.SlopeMBh - 100) < 2 && t.Rho > 0.99, "linear 100 MB/h trend: " + t.SlopeMBh.ToString("0.0"));
        var plat = Enumerable.Range(0, 400).Select(i => new KeyValuePair<long, double>(i * 15000L, 1e9 * (1 - Math.Exp(-i / 60.0)))).ToList();
        var tp = MemAnalyzer.Trend(plat);
        Check(tp.TailSlopeMBh < 0.2 * Math.Max(1, tp.SlopeMBh), "plateau: tail slope small (" + tp.TailSlopeMBh.ToString("0.0") + " vs " + tp.SlopeMBh.ToString("0.0") + ")");
        var spiky = lin.Select((p, i) => new KeyValuePair<long, double>(p.Key, p.Value + (i % 37 == 0 ? 2e9 : 0))).ToList();
        Check(Math.Abs(MemAnalyzer.Trend(spiky).SlopeMBh - 100) < 5, "robust to spikes");
    }

    /// <summary>A leaking app that has since been closed (or restarted) must drop off the list.</summary>
    static void ClosedAppTest()
    {
        var s = MemScenarios.Generate("app_leak", 1);
        Check(MemAnalyzer.Analyze(s).Findings.Any(f => f.Kind == FindingKind.MemoryLeak && f.Group == "syncagent"), "closed app: leak found while it runs");
        var leaky = new HashSet<int>(s.Instances.Where(i => i.Group == "syncagent").Select(i => i.Index));
        long end = s.Sys[s.Sys.Count - 1].TimeMs, cut = end - 30 * 60000;
        var c = new MemSession { StartMs = s.StartMs, IntervalMs = s.IntervalMs, TotalPhys = s.TotalPhys, Name = "closed" };
        for (int i = 0; i < s.Sys.Count; i++) c.Sys.Add(s.Sys[i]);
        foreach (var inst in s.Instances) c.Instances.Add(inst);
        foreach (var st in s.Startup) c.Startup.Add(st);
        for (int i = 0; i < s.Samples.Count; i++) { var p = s.Samples[i]; if (!(leaky.Contains(p.Inst) && p.TimeMs > cut)) c.Samples.Add(p); }
        var a = MemAnalyzer.Analyze(c);
        Check(!a.Findings.Any(f => (f.Kind == FindingKind.MemoryLeak || f.Kind == FindingKind.HandleLeak || f.Kind == FindingKind.GdiLeak) && f.Group == "syncagent"), "closed app: leak gone after it was closed | " + Describe(a));
    }

    static void SliceTests()
    {
        int runs = 0, falseLeaks = 0, missed = 0;
        foreach (var key in new[] { "healthy", "cache", "idle_hogs", "pressure", "app_leak", "driver_leak" })
            for (int seed = 21; seed <= 24; seed++)
            {
                var s = MemScenarios.Generate(key, seed);
                foreach (double hrs in new[] { 1.0, 2.0, 4.0, 8.0 })
                    foreach (double off in new[] { 0.0, 6.0, 11.0, 15.0 })
                    {
                        long from = s.StartMs + (long)(off * 3600000), to = from + (long)(hrs * 3600000);
                        var a = MemAnalyzer.Analyze(s, from, to);
                        runs++;
                        bool leakish = a.Findings.Any(f => (f.Kind == FindingKind.MemoryLeak || f.Kind == FindingKind.HandleLeak || f.Kind == FindingKind.GdiLeak || f.Kind == FindingKind.SystemCreep || f.Kind == FindingKind.DriverLeak)
                                                          && !(key == "app_leak" && (f.Group == "syncagent" || f.Kind == FindingKind.SystemCreep)) && !(key == "driver_leak" && (f.Kind == FindingKind.DriverLeak || f.Kind == FindingKind.SystemCreep)));
                        if (leakish) { falseLeaks++; Check(false, $"[slice {key} {hrs}h@+{off}h seed {seed}] false leak: {Describe(a)}"); }
                        if (key == "app_leak" && hrs >= 2 && !a.Findings.Any(f => f.Kind == FindingKind.MemoryLeak && f.Group == "syncagent")) { missed++; Check(false, $"[slice app_leak {hrs}h@+{off}h seed {seed}] missed the leak"); }
                        if (key == "driver_leak" && hrs >= 4 && !a.Findings.Any(f => f.Kind == FindingKind.DriverLeak)) { missed++; Check(false, $"[slice driver_leak {hrs}h@+{off}h seed {seed}] missed the driver leak"); }
                    }
            }
        Console.WriteLine($"  slices: {runs} windows, {falseLeaks} false leak calls, {missed} missed leaks (app leak >=2h, driver leak >=4h)");
        passes += runs - falseLeaks - missed;
    }

    static void IoTests()
    {
        foreach (var key in new[] { "app_leak", "driver_leak", "idle_hogs" })
        {
            var s = MemScenarios.Generate(key, 3, 8);
            s.Actions.Add(new ActionMark { TimeMs = s.StartMs + 3600000, What = "Closed \"Steam\", test" });
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "memscope_rt_" + key);
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            MemIO.SaveAll(s, dir);
            var l = MemIO.Load(dir);
            Check(l.Sys.Count == s.Sys.Count && l.Samples.Count == s.Samples.Count && l.Instances.Count == s.Instances.Count && l.Pool.Count == s.Pool.Count, key + ": counts round trip");
            Check(l.Startup.Count == s.Startup.Count && l.Actions.Count == 1 && l.Actions[0].What == "Closed \"Steam\", test", key + ": startup/actions round trip");
            var a1 = MemAnalyzer.Analyze(s); var a2 = MemAnalyzer.Analyze(l);
            Check(string.Join(",", a1.Findings.Select(f => f.Kind + f.Group)) == string.Join(",", a2.Findings.Select(f => f.Kind + f.Group)), key + ": same findings after reload");
            Check(MemReport.ToPlainText(MemReport.Build(a2), "t").Length > 800, key + ": report");
        }
    }

    static string Describe(MemAnalysis a)
    {
        return string.Join("; ", a.Findings.Where(f => f.Sev <= Severity.Low).Take(6).Select(f => f.Kind + ":" + (f.Group ?? f.Tag ?? "") + "(" + f.Sev + ")")) + (a.Findings.Any(f => f.Sev == Severity.Info) ? " +info:" + string.Join(",", a.Findings.Where(f => f.Sev == Severity.Info).Select(f => f.Kind + (f.Group != null ? ":" + f.Group : ""))) : "");
    }

    static void Dump(MemAnalysis a)
    {
        Console.WriteLine("    " + a.Headline);
        foreach (var f in a.Findings) Console.WriteLine($"    [{f.Sev}] {f.Kind} {f.Group} {f.Tag} :: {f.Title} :: {f.Detail}");
        foreach (var g in a.Groups.Take(14)) Console.WriteLine($"    grp {g.Group,-20} now={TimeUtil.Bytes(g.NowPrivate),8} fg={g.ForegroundSamples,5} slope={g.SlopeMBh,6:0} rho={g.Rho:0.00} cat={g.Category} startup={(g.Startup != null)}");
        Console.WriteLine($"    minAvail={a.MinAvailPct:0}% maxCommit={a.MaxCommitPct:0}% pressure={a.PressureSeconds}s paging={a.PagingSeconds}s commitSlope={a.CommitSlopeMBh:0}");
    }
}
static class Probe
{
    public static void Floors(string key)
    {
        var s = MemScenarios.Generate(key, 1);
        long start = s.Sys[0].TimeMs;
        for (int h = 0; h < 24; h++)
        {
            var vals = new List<double>(); var np = new List<double>();
            for (int i = 0; i < s.Sys.Count; i++) { var x = s.Sys[i]; if ((x.TimeMs - start) / 3600000 == h) { vals.Add(x.CommitUsed / 1048576.0); np.Add(x.PoolNonpaged / 1048576.0); } }
            vals.Sort();
            Console.WriteLine($"h{h + 8,2} floor={vals[(int)(vals.Count * 0.1)],8:0} np={np.Average(),6:0}");
        }
    }
}
