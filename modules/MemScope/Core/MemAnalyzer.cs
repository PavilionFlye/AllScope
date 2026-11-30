using System;
using System.Collections.Generic;
using System.Linq;

namespace MemScope.Core
{
    public enum FindingKind { MemoryLeak, HandleLeak, GdiLeak, DriverLeak, Pressure, SystemCreep, Hog, IdleBackground, KernelHigh, NoPressure, CacheNormal, UsageGrowth }
    public enum Severity { High = 0, Medium = 1, Low = 2, Info = 3 }
    public enum ActionKind { CloseApp, EndProcess, RestartApp, TrimMemory, DisableStartup, RestartService, OpenLocation, FindDriver, OpenDeviceManager, WslShutdown, BrowserTaskManager }

    public sealed class AppGroup
    {
        public string Group = "";
        public string Display = "";
        public AppCategory Category;
        public List<ProcInstance> Instances = new List<ProcInstance>();
        public string Path = "";
        public string Services = "";
        public bool Running;
        public int NowCount;
        public long NowPrivate, NowWs, PeakPrivate, AvgPrivate;
        public int NowHandles, NowGdi;
        public double AvgCpu = double.NaN;
        public int ForegroundSamples;
        public long LastForegroundMs;
        public bool EverWindow;
        public double TrackedSec;
        public double SlopeMBh, Rho;
        public StartupItem Startup;
        public List<KeyValuePair<long, long>> Series = new List<KeyValuePair<long, long>>(); // time -> private (sum of tracked instances)
        public List<Finding> Findings = new List<Finding>();
        public bool IsSystem { get { return Category == AppCategory.System || Category == AppCategory.Security; } }
    }

    public sealed class Finding
    {
        public FindingKind Kind;
        public Severity Sev;
        public string Title = "";
        public string Detail = "";
        public string Group;
        public ProcInstance Instance;
        public string Tag;
        public double Bytes;          // memory involved (for ranking / "could free")
        public double RateMBh;
        public List<ActionKind> Actions = new List<ActionKind>();
    }

    public sealed class PoolTagTrend
    {
        public string Tag = "";
        public bool Nonpaged;
        public long Now, First;
        public double SlopeMBh, Rho;
        public string Drivers = "";
    }

    public sealed class MemAnalysis
    {
        public MemSession Session;
        public long FromMs, ToMs;
        public double Seconds;
        public bool EnoughForTrends;
        public SysMem Latest;
        public List<AppGroup> Groups = new List<AppGroup>();
        public List<Finding> Findings = new List<Finding>();
        public List<PoolTagTrend> PoolTags = new List<PoolTagTrend>();
        public double MinAvailPct = 100, MaxCommitPct, PressureSeconds, PagingSeconds;
        /// <summary>Time with lots of "pages read from disk" while RAM was fine: programs loading files, not the page file.</summary>
        public double LoadReadSeconds;
        public float PeakHardFaults;
        public long WorstPressureMs;
        public double CommitSlopeMBh, CommitRho, NonpagedSlopeMBh, PagedSlopeMBh, PrivateSumSlopeMBh;
        public long CommitGrowth;
        public double ReclaimableBytes;
        public string Headline = "";
        public bool HasPoolTags;
    }

    public static class MemAnalyzer
    {
        private const double MB = 1 << 20;

        public static MemAnalysis Analyze(MemSession s, long fromMs = long.MinValue, long toMs = long.MaxValue)
        {
            var a = new MemAnalysis { Session = s };
            int ns = s.Sys.Count;
            var sys = new List<SysMem>(ns);
            for (int i = 0; i < ns; i++) { var x = s.Sys[i]; if (x.TimeMs >= fromMs && x.TimeMs <= toMs) sys.Add(x); }
            if (sys.Count == 0) { a.Headline = "No data yet"; return a; }
            a.FromMs = sys[0].TimeMs; a.ToMs = sys[sys.Count - 1].TimeMs;
            a.Seconds = (a.ToMs - a.FromMs) / 1000.0 + s.IntervalMs / 1000.0;
            a.Latest = sys[sys.Count - 1];
            a.EnoughForTrends = a.Seconds >= 90 * 60;
            double interval = s.IntervalMs / 1000.0;

            // ---------------------------------------------------------------- per instance series
            var instances = s.InstancesSnapshot();
            var series = new Dictionary<int, List<ProcSample>>();
            int nsamp = s.Samples.Count;
            for (int i = 0; i < nsamp; i++)
            {
                var p = s.Samples[i];
                if (p.TimeMs < a.FromMs || p.TimeMs > a.ToMs) continue;
                List<ProcSample> l;
                if (!series.TryGetValue(p.Inst, out l)) series[p.Inst] = l = new List<ProcSample>();
                l.Add(p);
            }
            long lastT = a.ToMs;

            // ---------------------------------------------------------------- groups
            var groups = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
            var startup = s.StartupSnapshot();
            foreach (var inst in instances)
            {
                List<ProcSample> l;
                if (!series.TryGetValue(inst.Index, out l) || l.Count == 0) continue;
                AppGroup g;
                if (!groups.TryGetValue(inst.Group, out g))
                {
                    g = new AppGroup { Group = inst.Group, Display = inst.DisplayName, Category = KnownApps.Category(inst.Name, inst.Path), Path = inst.Path };
                    groups[inst.Group] = g;
                }
                g.Instances.Add(inst);
                if (string.IsNullOrEmpty(g.Path)) g.Path = inst.Path;
                if (string.Equals(inst.Name, inst.Group, StringComparison.OrdinalIgnoreCase)) { g.Display = inst.DisplayName; if (!string.IsNullOrEmpty(inst.Path)) g.Path = inst.Path; }
                if (!string.IsNullOrEmpty(inst.Services) && g.Services.IndexOf(inst.Services, StringComparison.OrdinalIgnoreCase) < 0) g.Services = (g.Services.Length > 0 ? g.Services + ", " : "") + inst.Services;
                var last = l[l.Count - 1];
                if (last.TimeMs >= lastT - s.IntervalMs / 2)
                {
                    g.Running = true; g.NowCount++; g.NowPrivate += last.Private; g.NowWs += last.WorkingSet; g.NowHandles += last.Handles; if (last.Gdi > 0) g.NowGdi += last.Gdi;
                }
                foreach (var p in l)
                {
                    if (p.Foreground) { g.ForegroundSamples++; if (p.TimeMs > g.LastForegroundMs) g.LastForegroundMs = p.TimeMs; }
                    if (p.HasWindow) g.EverWindow = true;
                }
            }
            // group private totals over time + cpu
            foreach (var g in groups.Values)
            {
                var sum = new SortedDictionary<long, long>();
                double cpuSum = 0; int cpuN = 0;
                foreach (var inst in g.Instances)
                    foreach (var p in series[inst.Index])
                    {
                        long v; sum.TryGetValue(p.TimeMs, out v); sum[p.TimeMs] = v + p.Private;
                        if (!float.IsNaN(p.Cpu)) { cpuSum += p.Cpu; cpuN++; }
                    }
                g.Series = sum.ToList();
                if (g.Series.Count > 0)
                {
                    g.PeakPrivate = g.Series.Max(x => x.Value);
                    g.AvgPrivate = (long)g.Series.Average(x => (double)x.Value);
                    g.TrackedSec = (g.Series[g.Series.Count - 1].Key - g.Series[0].Key) / 1000.0 + interval;
                }
                if (cpuN > 0) g.AvgCpu = cpuSum / Math.Max(1, g.Series.Count);
                g.Startup = MatchStartup(startup, g);
            }
            a.Groups = groups.Values.OrderByDescending(g => g.NowPrivate).ToList();

            // times each app was in front (any of its processes), for telling 'grew while used' from 'grew on its own'
            var fgTimesByGroup = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in a.Groups)
            {
                var set = new HashSet<long>();
                foreach (var inst in g.Instances) foreach (var p in series[inst.Index]) if (p.Foreground) set.Add(p.TimeMs);
                fgTimesByGroup[g.Group] = set.OrderBy(x => x).ToList();
            }

            // ---------------------------------------------------------------- per-instance leak tests
            var leakGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inst in instances)
            {
                List<ProcSample> l;
                if (!series.TryGetValue(inst.Index, out l) || l.Count < 20) continue;
                var g = groups[inst.Group];
                // A process that has since been closed or restarted gave its memory back: its old
                // growth is history, not a problem (that's what makes "Close it" / "Restart it" clear the finding).
                if (l[l.Count - 1].TimeMs < lastT - s.IntervalMs / 2) continue;
                double span = (l[l.Count - 1].TimeMs - l[0].TimeMs) / 1000.0;
                if (span < 90 * 60) continue; // shorter than that, a warming-up cache and a leak look the same

                // memory
                var tr = l.Max(p => p.Private) - l.Min(p => p.Private) < 90 * MB ? new TrendResult() :
                         Trend(l.Select(p => new KeyValuePair<long, double>(p.TimeMs, p.Private)).ToList());
                if (tr.NotLevelling && (tr.Growth >= 150 * MB && tr.SlopeMBh >= 40 && tr.Rho >= (span >= 4 * 3600 ? 0.85 : 0.9) ||
                                        tr.Growth >= 100 * MB && tr.SlopeMBh >= 15 && tr.Rho >= 0.95 && span >= 6 * 3600))
                {
                    double fgShare = UsageShare(l, fgTimesByGroup[g.Group]);
                    bool usage = fgShare >= 0.7 && (g.Category == AppCategory.Browser || g.Category == AppCategory.Game || g.Category == AppCategory.Dev || g.Category == AppCategory.Unknown && g.ForegroundSamples > 0);
                    var f = new Finding
                    {
                        Group = g.Group, Instance = inst, Bytes = l[l.Count - 1].Private, RateMBh = tr.SlopeMBh,
                    };
                    if (usage)
                    {
                        f.Kind = FindingKind.UsageGrowth; f.Sev = Severity.Info;
                        f.Title = g.Display + " grew while you were using it";
                        f.Detail = "+" + TimeUtil.Bytes(tr.Growth) + " over " + TimeUtil.Duration(span) + ", mostly while it was the app in front. That's normal use (tabs, levels, projects), not a leak.";
                    }
                    else
                    {
                        f.Kind = FindingKind.MemoryLeak;
                        double hoursToExhaust = HoursToExhaust(a.Latest, tr.SlopeMBh);
                        f.Sev = tr.SlopeMBh >= 150 || l[l.Count - 1].Private >= 2L << 30 || hoursToExhaust < 24 ? Severity.High : tr.SlopeMBh >= 40 ? Severity.Medium : Severity.Low;
                        f.Title = (string.IsNullOrEmpty(inst.Services) ? g.Display : g.Display + " (" + inst.Services + ")") + " looks like it's leaking memory";
                        f.Detail = "Grew steadily from " + TimeUtil.Bytes(tr.First) + " to " + TimeUtil.Bytes(tr.Last) + " in " + TimeUtil.Duration(span) +
                                   " (about " + Math.Round(tr.SlopeMBh) + " MB/hour) and is still climbing" + (fgShare < 0.3 ? ", even while you weren't using it" : "") + ". " +
                                   (hoursToExhaust < 72 ? "At this rate it would use up your remaining memory in about " + TimeUtil.Duration(hoursToExhaust * 3600) + ". " : "") +
                                   (g.Category == AppCategory.Browser
                                       ? "In a browser this is almost always one tab or extension: press Shift+Esc in the browser to find which one keeps climbing and close it. Restarting the browser also gives the memory back."
                                       : !string.IsNullOrEmpty(inst.Services)
                                           ? "Restarting the service gives the memory back; if it keeps happening, update or uninstall the software that installed it."
                                           : "Restarting it gives the memory back; if it comes back, update or replace the app.");
                        AddProcActions(f, g, inst);
                        leakGroups.Add(g.Group);
                    }
                    a.Findings.Add(f); g.Findings.Add(f);
                }

                // handles
                var th = l[l.Count - 1].Handles - l[0].Handles < 1500 && l.Max(p => p.Handles) - l[0].Handles < 1500 ? new TrendResult() :
                         Trend(l.Select(p => new KeyValuePair<long, double>(p.TimeMs, p.Handles)).ToList());
                if (th.Growth >= 3000 && th.SlopePerHour >= 500 && th.Rho >= 0.9 && th.NotLevelling)
                {
                    var f = new Finding
                    {
                        Kind = FindingKind.HandleLeak, Group = g.Group, Instance = inst, RateMBh = 0,
                        Sev = th.Last >= 50000 ? Severity.High : Severity.Medium,
                        Title = g.Display + " is leaking handles",
                        Detail = "Open handles went from " + Math.Round(th.First) + " to " + Math.Round(th.Last) + " (+" + Math.Round(th.SlopePerHour) + "/hour) without levelling off. Leaked handles pin kernel memory and eventually make the app (or Windows) misbehave. Restarting it clears them."
                    };
                    AddProcActions(f, g, inst);
                    a.Findings.Add(f); g.Findings.Add(f);
                }

                // GDI objects (hard limit 10,000 per process)
                var gl = l.Where(p => p.Gdi >= 0).ToList();
                if (gl.Count >= 20)
                {
                    var tg = Trend(gl.Select(p => new KeyValuePair<long, double>(p.TimeMs, p.Gdi)).ToList());
                    bool nearLimit = tg.Last >= 8000;
                    bool growing = tg.Growth >= 1000 && tg.SlopePerHour >= 200 && tg.Rho >= 0.9 && tg.NotLevelling;
                    if (nearLimit || growing)
                    {
                        var f = new Finding
                        {
                            Kind = FindingKind.GdiLeak, Group = g.Group, Instance = inst,
                            Sev = nearLimit ? Severity.High : Severity.Medium,
                            Title = g.Display + (nearLimit ? " is close to the GDI object limit" : " is leaking GDI objects"),
                            Detail = "GDI objects: " + Math.Round(tg.First) + " → " + Math.Round(tg.Last) + (growing ? " (+" + Math.Round(tg.SlopePerHour) + "/hour)" : "") +
                                     ". Windows allows 10,000 per process; near the limit the app stops drawing (blank/black windows, menus not opening) or crashes. Restarting it resets the count."
                        };
                        AddProcActions(f, g, inst);
                        a.Findings.Add(f); g.Findings.Add(f);
                    }
                }
            }

            // ---------------------------------------------------------------- group-level growth (apps whose processes come and go, e.g. browsers)
            foreach (var g in a.Groups)
            {
                if (leakGroups.Contains(g.Group) || g.Series.Count < 20 || g.TrackedSec < 2 * 3600 || g.IsSystem || !g.Running) continue;
                // Gave most of it back recently (closed, restarted, tabs closed): not climbing any more.
                if (g.PeakPrivate > 0 && g.NowPrivate < g.PeakPrivate * 0.6) continue;
                var tr = Trend(g.Series.Select(x => new KeyValuePair<long, double>(x.Key, x.Value)).ToList());
                g.SlopeMBh = tr.SlopeMBh; g.Rho = tr.Rho;
                if (tr.Growth >= 400 * MB && tr.SlopeMBh >= 60 && tr.Rho >= 0.85 && tr.NotLevelling)
                {
                    bool usedWhileGrowing = g.ForegroundSamples > 0 && ForegroundGroupShare(g, fgTimesByGroup[g.Group]) >= 0.5;
                    if (g.Findings.Any(f => f.Kind == FindingKind.UsageGrowth)) continue;
                    var f = new Finding
                    {
                        Group = g.Group, Bytes = g.NowPrivate, RateMBh = tr.SlopeMBh,
                        Kind = usedWhileGrowing ? FindingKind.UsageGrowth : FindingKind.MemoryLeak,
                        Sev = usedWhileGrowing ? Severity.Info : (tr.SlopeMBh >= 150 ? Severity.High : Severity.Medium),
                        Title = usedWhileGrowing ? g.Display + " grew while you were using it" : g.Display + " keeps growing overall",
                        Detail = (usedWhileGrowing ? "Total memory across its processes grew " : "Total memory across all its processes climbed ") + TimeUtil.Bytes(tr.Growth) +
                                 " over " + TimeUtil.Duration(g.TrackedSec) + " (≈" + Math.Round(tr.SlopeMBh) + " MB/hour)" +
                                 (usedWhileGrowing ? " while you were using it. Likely normal use." : " without levelling off. Restart it; for browsers, its own Task Manager (Shift+Esc) shows which tab or extension is responsible.")
                    };
                    if (!usedWhileGrowing) { AddProcActions(f, g, null); leakGroups.Add(g.Group); }
                    a.Findings.Add(f); g.Findings.Add(f);
                }
            }

            // ---------------------------------------------------------------- hogs + idle background apps
            long totalPhys = s.TotalPhys > 0 ? s.TotalPhys : a.Latest.TotalPhys;
            foreach (var g in a.Groups)
            {
                if (g.IsSystem || !g.Running) continue;
                long typical = KnownApps.TypicalBytes(g.Category);
                bool hog = typical > 0 && g.NowPrivate >= Math.Max(3 * typical, typical + (long)(500 * MB));
                if (hog && !leakGroups.Contains(g.Group))
                {
                    var f = new Finding
                    {
                        Kind = FindingKind.Hog, Group = g.Group, Bytes = g.NowPrivate, Sev = g.NowPrivate >= 2L << 30 ? Severity.Medium : Severity.Low,
                        Title = g.Display + " uses far more memory than it should",
                        Detail = TimeUtil.Bytes(g.NowPrivate) + " across " + g.NowCount + " process(es); apps like this normally use around " + TimeUtil.Bytes(typical) + ". " + (KnownApps.Advice(g.Category, g.Group) ?? "")
                    };
                    AddProcActions(f, g, null);
                    a.Findings.Add(f); g.Findings.Add(f);
                }
                bool idle = g.ForegroundSamples == 0 && g.TrackedSec >= 3600 && KnownApps.BackgroundCandidate(g.Category) && g.NowPrivate >= 100 * MB &&
                            (double.IsNaN(g.AvgCpu) || g.AvgCpu < 2) && g.Category != AppCategory.Game;
                if (g.Category == AppCategory.Browser && g.ForegroundSamples == 0 && g.TrackedSec >= 3600 && g.NowPrivate >= 150 * MB) idle = true;
                if (idle && hog) a.ReclaimableBytes += g.NowPrivate;
                if (idle && !hog && !leakGroups.Contains(g.Group))
                {
                    var f = new Finding
                    {
                        Kind = FindingKind.IdleBackground, Group = g.Group, Bytes = g.NowPrivate,
                        Sev = g.NowPrivate >= 500 * MB ? Severity.Medium : Severity.Low,
                        Title = g.Display + ": " + TimeUtil.Bytes(g.NowPrivate) + ", not used in " + TimeUtil.Duration(g.TrackedSec),
                        Detail = "Running in the background the whole time without you opening it" + (g.Startup != null ? "; it starts with Windows (" + g.Startup.Source + ")" : "") + ". " +
                                 (KnownApps.Advice(g.Category, g.Group) ?? "If you don't need it running, close it" + (g.Startup != null ? " and stop it starting with Windows." : "."))
                    };
                    // idle app: no point restarting it; close it, keep it from starting, or trim it
                    if (g.Category == AppCategory.VirtualMachine && g.Group.Contains("vmmem")) f.Actions.Add(ActionKind.WslShutdown);
                    else f.Actions.Add(ActionKind.CloseApp);
                    if (g.Startup != null && g.Startup.Enabled) f.Actions.Add(ActionKind.DisableStartup);
                    if (g.NowWs >= 100 * MB) f.Actions.Add(ActionKind.TrimMemory);
                    if (!string.IsNullOrEmpty(g.Path)) f.Actions.Add(ActionKind.OpenLocation);
                    a.Findings.Add(f); g.Findings.Add(f);
                    a.ReclaimableBytes += g.NowPrivate;
                }
            }

            // ---------------------------------------------------------------- memory pressure / paging (stutter)
            SysMem worst = sys[0];
            foreach (var x in sys)
            {
                a.MinAvailPct = Math.Min(a.MinAvailPct, x.AvailPct);
                a.MaxCommitPct = Math.Max(a.MaxCommitPct, x.CommitPct);
                bool pressure = x.AvailPct < 10 || x.AvailPhys < (long)(1.0 * (1 << 30)) || x.CommitPct > 90;
                if (pressure)
                {
                    a.PressureSeconds += interval;
                    if (x.HardFaultsPerSec >= 300) a.PagingSeconds += interval;
                    if (x.AvailPct < worst.AvailPct || worst.AvailPct >= 10 && x.CommitPct > worst.CommitPct) worst = x;
                }
                else if (x.HardFaultsPerSec >= 300) a.LoadReadSeconds += interval;
                if (!float.IsNaN(x.HardFaultsPerSec)) a.PeakHardFaults = Math.Max(a.PeakHardFaults, x.HardFaultsPerSec);
            }
            if (a.PressureSeconds >= 60)
            {
                a.WorstPressureMs = worst.TimeMs;
                var top = TopConsumersAt(s, instances, series, worst.TimeMs, 4);
                var f = new Finding
                {
                    Kind = FindingKind.Pressure,
                    Sev = a.PressureSeconds >= 600 || a.PagingSeconds >= 60 ? Severity.High : Severity.Medium,
                    Bytes = totalPhys,
                    Title = "Your PC ran short of memory (" + TimeUtil.Duration(a.PressureSeconds) + ")",
                    Detail = "Available memory dropped to " + a.MinAvailPct.ToString("0") + "% and committed memory peaked at " + a.MaxCommitPct.ToString("0") + "% of the limit" +
                             (a.PagingSeconds > 0 ? "; Windows was reading from the page file during " + TimeUtil.Duration(a.PagingSeconds) + " of that, which causes stutters" : "") +
                             ". Worst at " + s.ToLocal(worst.TimeMs).ToString("ddd HH:mm") + ", when the biggest users were: " + string.Join(", ", top.Select(t => t.Key + " " + TimeUtil.Bytes(t.Value))) +
                             ". Close background apps before heavy games/work" + (totalPhys <= (16L << 30) ? ", or consider more RAM (you have " + TimeUtil.Bytes(totalPhys) + ")." : ".")
                };
                a.Findings.Add(f);
            }
            else if (sys.Count >= 20)
            {
                a.Findings.Add(new Finding
                {
                    Kind = FindingKind.NoPressure, Sev = Severity.Info,
                    Title = "Never ran short of memory",
                    Detail = "Lowest available memory was " + a.MinAvailPct.ToString("0") + "% and committed memory peaked at " + a.MaxCommitPct.ToString("0") + "% of the limit. Stutters in this period weren't caused by running out of RAM; look at CPU/GPU, storage or the network instead." +
                             (a.LoadReadSeconds > 0 ? " The spikes in \"reads from disk\" (up to " + Math.Round(a.PeakHardFaults) + "/s) happened with plenty of free RAM, so they were programs loading files (games streaming levels, updates, virus scans), not the page file. Nothing to fix." : "")
                });
            }

            // ---------------------------------------------------------------- RAM creeping up over time (system-wide)
            if (a.Seconds >= 3 * 3600)
            {
                // Memory NOT tied to apps you actively used (Windows, drivers, background apps). Games and browser tabs
                // swing up and down with use; leaks hide underneath and show up as this part creeping upward.
                var usedPriv = new Dictionary<long, long>();
                foreach (var g in a.Groups)
                {
                    if (g.ForegroundSamples == 0) continue;
                    foreach (var kv in g.Series) { long v; usedPriv.TryGetValue(kv.Key, out v); usedPriv[kv.Key] = v + kv.Value; }
                }
                var background = sys.Select(x => { long u; usedPriv.TryGetValue(x.TimeMs, out u); var y = x; y.CommitUsed = x.CommitUsed - u; return y; }).ToList();
                var tc = Trend(Floors(background, a.Seconds >= 6 * 3600 ? 3600000L : 1200000L));
                var tnp = Trend(sys.Select(x => new KeyValuePair<long, double>(x.TimeMs, x.PoolNonpaged)).ToList());
                var tpp = Trend(sys.Select(x => new KeyValuePair<long, double>(x.TimeMs, x.PoolPaged)).ToList());
                a.CommitSlopeMBh = tc.SlopeMBh; a.CommitRho = tc.Rho; a.CommitGrowth = (long)tc.Growth;
                a.NonpagedSlopeMBh = tnp.SlopeMBh; a.PagedSlopeMBh = tpp.SlopeMBh;
                var leakRate = a.Findings.Where(f => f.Kind == FindingKind.MemoryLeak).Sum(f => f.RateMBh);
                if (tc.Growth >= 0.9 * (1L << 30) && tc.SlopeMBh >= 40 && tc.Rho >= 0.8 && tc.NotLevelling)
                {
                    var parts = new List<string>();
                    if (leakRate > 0) parts.Add("leaking apps ≈" + Math.Round(leakRate) + " MB/h");
                    double pool = Math.Max(0, tnp.SlopeMBh) + Math.Max(0, tpp.SlopeMBh);
                    if (pool >= 10) parts.Add("kernel/driver memory ≈" + Math.Round(pool) + " MB/h");
                    double rest = tc.SlopeMBh - leakRate - pool;
                    if (rest >= 20) parts.Add("other/normal use ≈" + Math.Round(rest) + " MB/h");
                    a.Findings.Add(new Finding
                    {
                        Kind = FindingKind.SystemCreep, Sev = tc.SlopeMBh >= 150 ? Severity.High : Severity.Medium, RateMBh = tc.SlopeMBh, Bytes = tc.Growth,
                        Title = "Memory use keeps creeping up (+" + TimeUtil.Bytes(tc.Growth) + " in " + TimeUtil.Duration(a.Seconds) + ")",
                        Detail = "Memory used by Windows, drivers and background apps (not counting apps you were using) rose about " + Math.Round(tc.SlopeMBh) + " MB/hour without coming back down" + (parts.Count > 0 ? ": " + string.Join(", ", parts) + "." : ".") +
                                 " This is what makes a PC need a reboot every few days; fix the items listed as leaks."
                    });
                }
                // driver memory without tag detail
                if (tnp.Growth >= 150 * MB && tnp.SlopeMBh >= 20 && tnp.Rho >= 0.9 && tnp.NotLevelling && s.Pool.Count == 0)
                {
                    a.Findings.Add(new Finding
                    {
                        Kind = FindingKind.DriverLeak, Sev = tnp.SlopeMBh >= 50 ? Severity.High : Severity.Medium, RateMBh = tnp.SlopeMBh, Bytes = a.Latest.PoolNonpaged,
                        Title = "A driver appears to be leaking kernel memory",
                        Detail = "Non-paged pool (memory only drivers use) grew " + TimeUtil.Bytes(tnp.Growth) + " at about " + Math.Round(tnp.SlopeMBh) + " MB/hour. Windows didn't give AllScope per-driver memory (pool tags) this time, so it can't say which driver is responsible; see Drivers & kernel.",
                        Actions = new List<ActionKind> { ActionKind.OpenDeviceManager }
                    });
                }
            }

            // ---------------------------------------------------------------- pool tags (which driver)
            AnalyzePool(s, a);

            // kernel memory absolute sanity
            if (a.Latest.PoolNonpaged >= 2L << 30 && !a.Findings.Any(f => f.Kind == FindingKind.DriverLeak))
                a.Findings.Add(new Finding
                {
                    Kind = FindingKind.KernelHigh, Sev = Severity.Medium, Bytes = a.Latest.PoolNonpaged,
                    Title = "Drivers are using an unusually large amount of memory",
                    Detail = "Non-paged pool is " + TimeUtil.Bytes(a.Latest.PoolNonpaged) + " (a few hundred MB is normal). A driver may have leaked earlier; check the Drivers & kernel tab and update network, RGB/peripheral and anti-cheat drivers.",
                    Actions = new List<ActionKind> { ActionKind.OpenDeviceManager }
                });

            // cache explanation (Task Manager makes this look scary)
            var L = a.Latest;
            if (L.Standby > 0 && L.TotalPhys > 0 && L.Standby >= 0.25 * L.TotalPhys && L.AvailPct >= 15)
                a.Findings.Add(new Finding
                {
                    Kind = FindingKind.CacheNormal, Sev = Severity.Info, Bytes = L.Standby,
                    Title = TimeUtil.Bytes(L.Standby) + " of your RAM is cache, and that's good",
                    Detail = "Windows keeps recently used files in spare RAM ('standby') and hands it back instantly when a program needs it, so it counts as available. Clearing it (what most 'RAM cleaner' apps do) just makes things load slower afterwards, so AllScope doesn't."
                });

            a.Findings = a.Findings.OrderBy(f => f.Sev).ThenByDescending(f => f.Bytes).ToList();
            a.Headline = Headline(a);
            return a;
        }

        // ------------------------------------------------------------------ pool tags
        private static void AnalyzePool(MemSession s, MemAnalysis a)
        {
            int n = s.Pool.Count;
            if (n == 0) return;
            a.HasPoolTags = true;
            var byTag = new Dictionary<string, List<PoolSample>>();
            for (int i = 0; i < n; i++)
            {
                var p = s.Pool[i];
                if (p.TimeMs < a.FromMs - 600000 || p.TimeMs > a.ToMs + 600000) continue;
                List<PoolSample> l;
                if (!byTag.TryGetValue(p.Tag, out l)) byTag[p.Tag] = l = new List<PoolSample>();
                l.Add(p);
            }
            foreach (var kv in byTag)
            {
                var l = kv.Value;
                foreach (bool np in new[] { true, false })
                {
                    var pts = l.Select(p => new KeyValuePair<long, double>(p.TimeMs, np ? p.Nonpaged : p.Paged)).ToList();
                    long now = (long)pts[pts.Count - 1].Value;
                    if (now < 20 * MB && pts.Max(x => x.Value) < 20 * MB) continue;
                    var t = pts.Count >= 6 ? Trend(pts) : new TrendResult { First = pts[0].Value, Last = now };
                    string drv;
                    lock (s.Sync) s.PoolTagDrivers.TryGetValue(kv.Key, out drv);
                    var tt = new PoolTagTrend { Tag = kv.Key, Nonpaged = np, Now = now, First = (long)t.First, SlopeMBh = t.SlopeMBh, Rho = t.Rho, Drivers = drv ?? "" };
                    a.PoolTags.Add(tt);
                    double span = (pts[pts.Count - 1].Key - pts[0].Key) / 3600000.0;
                    if (pts.Count >= 6 && span >= 1 && t.Growth >= 100 * MB && t.SlopeMBh >= 20 && t.Rho >= 0.9 && t.NotLevelling)
                    {
                        a.Findings.Add(new Finding
                        {
                            Kind = FindingKind.DriverLeak, Tag = kv.Key, Sev = t.SlopeMBh >= 50 ? Severity.High : Severity.Medium, RateMBh = t.SlopeMBh, Bytes = now,
                            Title = "Driver memory leak: pool tag '" + kv.Key + "'" + (string.IsNullOrEmpty(drv) ? "" : " (" + drv + ")"),
                            Detail = (np ? "Non-paged" : "Paged") + " kernel memory with tag '" + kv.Key + "' grew from " + TimeUtil.Bytes(t.First) + " to " + TimeUtil.Bytes(now) +
                                     " (≈" + Math.Round(t.SlopeMBh) + " MB/hour) and never came back down. " +
                                     (string.IsNullOrEmpty(drv) ? "Use 'Find driver' on the Drivers & kernel tab to see which driver file owns this tag. " : "That tag belongs to " + drv + ". ") +
                                     "Update (or roll back) that driver; only a reboot frees memory a driver leaked.",
                            Actions = new List<ActionKind> { ActionKind.FindDriver, ActionKind.OpenDeviceManager }
                        });
                    }
                }
            }
            a.PoolTags = a.PoolTags.OrderByDescending(p => p.SlopeMBh >= 20 ? 1 : 0).ThenByDescending(p => p.Now).ToList();
        }

        // ------------------------------------------------------------------ helpers
        private static void AddProcActions(Finding f, AppGroup g, ProcInstance inst)
        {
            bool svc = !string.IsNullOrEmpty(inst != null ? inst.Services : g.Services);
            if (svc) f.Actions.Add(ActionKind.RestartService);
            else if (g.Category == AppCategory.VirtualMachine && (g.Group.Contains("vmmem"))) f.Actions.Add(ActionKind.WslShutdown);
            else if (g.Group == "explorer") f.Actions.Add(ActionKind.RestartApp);
            else if (!g.IsSystem)
            {
                f.Actions.Add(ActionKind.RestartApp);
                f.Actions.Add(ActionKind.CloseApp);
                if (g.Startup != null && g.Startup.Enabled) f.Actions.Add(ActionKind.DisableStartup);
            }
            if (g.Category == AppCategory.Browser) f.Actions.Add(ActionKind.BrowserTaskManager);
            if (!string.IsNullOrEmpty(g.Path)) f.Actions.Add(ActionKind.OpenLocation);
        }

        private static StartupItem MatchStartup(List<StartupItem> items, AppGroup g)
        {
            foreach (var it in items)
            {
                if (!string.IsNullOrEmpty(it.ExePath) && !string.IsNullOrEmpty(g.Path) && string.Equals(it.ExePath, g.Path, StringComparison.OrdinalIgnoreCase)) return it;
                string exe = WinFileNoExt(it.ExePath);
                if (exe.Length > 0 && string.Equals(KnownApps.Family(exe), g.Group, StringComparison.OrdinalIgnoreCase)) return it;
            }
            // launcher-style entries (e.g. Discord's Update.exe starts app-x.y\Discord.exe): same app folder
            foreach (var it in items)
            {
                string dir = WinDir(it.ExePath);
                if (dir.Split('\\').Length >= 4 && !string.IsNullOrEmpty(g.Path) && g.Path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return it;
            }
            return null;
        }

        // Windows paths parsed by hand so results are the same whatever OS runs the analysis
        private static string WinDir(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            int i = p.LastIndexOfAny(new[] { '\\', '/' });
            return i > 0 ? p.Substring(0, i) : "";
        }

        private static string WinFileNoExt(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            string f = p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1);
            int dot = f.LastIndexOf('.');
            return dot > 0 ? f.Substring(0, dot) : f;
        }

        private static double HoursToExhaust(SysMem latest, double slopeMBh)
        {
            if (slopeMBh <= 0 || latest.CommitLimit <= 0) return double.PositiveInfinity;
            double free = Math.Max(0, latest.CommitLimit - latest.CommitUsed) / MB;
            return free / slopeMBh;
        }

        /// <summary>Share of an instance's growth that happened while its app was in front (or within 10 minutes after).</summary>
        private static double UsageShare(List<ProcSample> l, List<long> fgList)
        {
            Func<long, bool> near = t => { int i = fgList.BinarySearch(t); if (i >= 0) return true; i = ~i; return i > 0 && t - fgList[i - 1] <= 600000; };
            double fg = 0, all = 0;
            for (int i = 1; i < l.Count; i++)
            {
                double d = l[i].Private - l[i - 1].Private;
                if (d <= 0) continue;
                all += d;
                if (near(l[i].TimeMs)) fg += d;
            }
            return all > 0 ? fg / all : 0;
        }

        private static double ForegroundGroupShare(AppGroup g, List<long> fgList)
        {
            Func<long, bool> near = t => { int i = fgList.BinarySearch(t); if (i >= 0) return true; i = ~i; return i > 0 && t - fgList[i - 1] <= 600000; };
            double fg = 0, all = 0;
            for (int i = 1; i < g.Series.Count; i++)
            {
                double d = g.Series[i].Value - g.Series[i - 1].Value;
                if (d <= 0) continue;
                all += d;
                if (near(g.Series[i].Key)) fg += d;
            }
            return all > 0 ? fg / all : 0;
        }

        private static List<KeyValuePair<string, long>> TopConsumersAt(MemSession s, List<ProcInstance> insts, Dictionary<int, List<ProcSample>> series, long t, int n)
        {
            var sum = new Dictionary<string, long>();
            var names = new Dictionary<string, string>();
            foreach (var inst in insts)
            {
                List<ProcSample> l;
                if (!series.TryGetValue(inst.Index, out l)) continue;
                int lo = 0, hi = l.Count - 1, best = -1;
                while (lo <= hi) { int mid = (lo + hi) / 2; if (l[mid].TimeMs <= t) { best = mid; lo = mid + 1; } else hi = mid - 1; }
                if (best < 0 || t - l[best].TimeMs > s.IntervalMs * 2) continue;
                long v; sum.TryGetValue(inst.Group, out v); sum[inst.Group] = v + l[best].WorkingSet;
                names[inst.Group] = inst.DisplayName;
            }
            return sum.OrderByDescending(kv => kv.Value).Take(n).Select(kv => new KeyValuePair<string, long>(names[kv.Key], kv.Value)).ToList();
        }

        private static string Headline(MemAnalysis a)
        {
            var real = a.Findings.Where(f => f.Kind == FindingKind.MemoryLeak || f.Kind == FindingKind.HandleLeak || f.Kind == FindingKind.GdiLeak || f.Kind == FindingKind.DriverLeak || f.Kind == FindingKind.Pressure || f.Kind == FindingKind.Hog || f.Kind == FindingKind.KernelHigh).ToList();
            if (!a.EnoughForTrends && real.Count == 0)
                return "Watching... leak detection needs at least 90 minutes of tracking (" + TimeUtil.Duration(a.Seconds) + " so far)";
            if (real.Count == 0)
                return a.ReclaimableBytes >= 200 * MB ? "No leaks or memory shortages. " + TimeUtil.Bytes(a.ReclaimableBytes) + " is held by background apps you never used" : "No leaks, hogs or memory shortages found";
            var top = real[0];
            return real.Count == 1 ? top.Title : top.Title + " (+" + (real.Count - 1) + " more finding" + (real.Count > 2 ? "s" : "") + ")";
        }

        private static List<KeyValuePair<long, double>> Floors(List<SysMem> sys, long bin)
        {
            var res = new List<KeyValuePair<long, double>>();
            long start = sys[0].TimeMs;
            int i = 0;
            while (i < sys.Count)
            {
                long b0 = start + (sys[i].TimeMs - start) / bin * bin;
                var vals = new List<double>();
                while (i < sys.Count && sys[i].TimeMs < b0 + bin) { vals.Add(sys[i].CommitUsed); i++; }
                vals.Sort();
                if (vals.Count >= 3) res.Add(new KeyValuePair<long, double>(b0 + bin / 2, vals[(int)(vals.Count * 0.1)]));
            }
            return res;
        }

        // ------------------------------------------------------------------ robust trend
        public sealed class TrendResult
        {
            public double SlopeMBh, TailSlopeMBh, HeadSlopeMBh, SlopePerHour, TailSlopePerHour, HeadSlopePerHour, Rho, First, Last;
            /// <summary>Still growing at the end, and not slowing down the way a cache warming up does.</summary>
            public bool NotLevelling { get { return TailSlopePerHour >= 0.4 * SlopePerHour && TailSlopePerHour >= 0.5 * HeadSlopePerHour; } }
            public double Growth { get { return Last - First; } }
        }

        /// <summary>Theil-Sen slope (robust to spikes), Spearman rank correlation (steadiness), start/end levels, and the slope of the last third (still growing?).</summary>
        public static TrendResult Trend(List<KeyValuePair<long, double>> pts)
        {
            var r = new TrendResult();
            if (pts.Count < 2) { if (pts.Count == 1) r.First = r.Last = pts[0].Value; return r; }
            var d = Downsample(pts, 160);
            int n = d.Count;
            int k = Math.Max(1, n / 10);
            r.First = Median(d.Take(k).Select(x => x.Value).ToList());
            r.Last = Median(d.Skip(n - k).Select(x => x.Value).ToList());
            double perHour = TheilSen(d) * 3600000.0;
            r.SlopePerHour = perHour; r.SlopeMBh = perHour / MB;
            var tail = d.Skip((int)(n * 0.65)).ToList();
            double tailPerHour = tail.Count >= 4 ? TheilSen(tail) * 3600000.0 : perHour;
            r.TailSlopePerHour = tailPerHour; r.TailSlopeMBh = tailPerHour / MB;
            var head = d.Take((int)Math.Ceiling(n * 0.35)).ToList();
            double headPerHour = head.Count >= 4 ? TheilSen(head) * 3600000.0 : perHour;
            r.HeadSlopePerHour = headPerHour; r.HeadSlopeMBh = headPerHour / MB;
            r.Rho = Spearman(d);
            return r;
        }

        private static List<KeyValuePair<long, double>> Downsample(List<KeyValuePair<long, double>> pts, int max)
        {
            if (pts.Count <= max) return pts;
            var res = new List<KeyValuePair<long, double>>(max);
            double step = (double)pts.Count / max;
            for (int b = 0; b < max; b++)
            {
                int s0 = (int)(b * step), s1 = Math.Min(pts.Count, (int)((b + 1) * step));
                if (s1 <= s0) continue;
                var vals = new List<double>(s1 - s0);
                long tsum = 0;
                for (int i = s0; i < s1; i++) { vals.Add(pts[i].Value); tsum += pts[i].Key - pts[s0].Key; }
                res.Add(new KeyValuePair<long, double>(pts[s0].Key + tsum / (s1 - s0), Median(vals)));
            }
            return res;
        }

        private static double TheilSen(List<KeyValuePair<long, double>> d)
        {
            var slopes = new List<double>(d.Count * d.Count / 2);
            for (int i = 0; i < d.Count; i++)
                for (int j = i + 1; j < d.Count; j++)
                {
                    long dt = d[j].Key - d[i].Key;
                    if (dt > 0) slopes.Add((d[j].Value - d[i].Value) / dt);
                }
            return slopes.Count > 0 ? Median(slopes) : 0;
        }

        private static double Spearman(List<KeyValuePair<long, double>> d)
        {
            int n = d.Count;
            if (n < 3) return 0;
            var rv = Ranks(d.Select(x => x.Value).ToList());
            var rt = Ranks(d.Select(x => (double)x.Key).ToList());
            double mv = rv.Average(), mt = rt.Average(), num = 0, dv = 0, dtt = 0;
            for (int i = 0; i < n; i++) { num += (rv[i] - mv) * (rt[i] - mt); dv += (rv[i] - mv) * (rv[i] - mv); dtt += (rt[i] - mt) * (rt[i] - mt); }
            return dv > 0 && dtt > 0 ? num / Math.Sqrt(dv * dtt) : 0;
        }

        private static double[] Ranks(List<double> v)
        {
            var idx = Enumerable.Range(0, v.Count).OrderBy(i => v[i]).ToArray();
            var r = new double[v.Count];
            int p = 0;
            while (p < idx.Length)
            {
                int q = p;
                while (q + 1 < idx.Length && v[idx[q + 1]] == v[idx[p]]) q++;
                double rank = (p + q) / 2.0;
                for (int i = p; i <= q; i++) r[idx[i]] = rank;
                p = q + 1;
            }
            return r;
        }

        private static double Median(List<double> v)
        {
            if (v.Count == 0) return 0;
            v.Sort();
            int m = v.Count / 2;
            return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2;
        }
    }
}
