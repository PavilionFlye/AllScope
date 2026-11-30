using System;
using System.Collections.Generic;
using System.Linq;

namespace MemScope.Core
{
    /// <summary>
    /// Simulated days of memory data for each situation MemScope must tell apart. Used by the Examples menu and the test suite.
    /// A typical gaming/work PC: Windows processes, Chrome (tabs come and go with use), Discord, Steam, an RGB utility,
    /// VS Code, a game in the evening. The user is active 09-12, 13-18, 19-23:30.
    /// </summary>
    public static class MemScenarios
    {
        public sealed class Scenario
        {
            public string Key = "", Title = "", Description = "";
            public FindingKind[] MustHave = new FindingKind[0];
            public string[] MustFlagGroups = new string[0];      // groups that must get a MemoryLeak/Handle/Gdi/Hog/Idle finding (see MustHave)
            public string[] MustNotLeakGroups = new string[0];    // groups that must NOT be called leaks
            public FindingKind[] MustNotHave = new FindingKind[0];
            public bool ShowInMenu = true;
            public double Hours = 24;
            public long RamGB = 32;
        }

        public static readonly Scenario[] All =
        {
            new Scenario { Key = "healthy", Title = "Healthy PC (baseline)", Description = "Normal day: browser use, a game in the evening, launchers idling in the background.",
                MustHave = new[] { FindingKind.NoPressure, FindingKind.IdleBackground }, MustNotHave = new[] { FindingKind.MemoryLeak, FindingKind.HandleLeak, FindingKind.GdiLeak, FindingKind.DriverLeak, FindingKind.Pressure, FindingKind.SystemCreep },
                MustNotLeakGroups = new[] { "chrome", "eldenring", "code" } },
            new Scenario { Key = "app_leak", Title = "An app leaking memory", Description = "A background sync tool grows ~110 MB/hour all day and never gives it back.",
                MustHave = new[] { FindingKind.MemoryLeak, FindingKind.SystemCreep }, MustFlagGroups = new[] { "syncagent" }, MustNotLeakGroups = new[] { "chrome", "eldenring" } },
            new Scenario { Key = "cache", Title = "App that caches (not a leak)", Description = "A photo indexer grows quickly to 1.4 GB, then levels off. Looks scary in Task Manager, but isn't a leak.",
                MustNotLeakGroups = new[] { "photoindexer", "chrome" }, MustNotHave = new[] { FindingKind.MemoryLeak } },
            new Scenario { Key = "browser_leak", Title = "Browser tab leaking while idle", Description = "One Chrome tab keeps growing all evening while you're in a game.",
                MustHave = new[] { FindingKind.MemoryLeak }, MustFlagGroups = new[] { "chrome" } },
            new Scenario { Key = "handle_leak", Title = "Handle leak", Description = "An audio helper's open handles climb steadily; its memory looks fine.",
                MustHave = new[] { FindingKind.HandleLeak }, MustFlagGroups = new[] { "audiohelper" } },
            new Scenario { Key = "gdi_leak", Title = "GDI leak (blank windows/menus)", Description = "A tray widget's GDI objects approach the 10,000 limit.",
                MustHave = new[] { FindingKind.GdiLeak }, MustFlagGroups = new[] { "traywidget" } },
            new Scenario { Key = "driver_leak", Title = "Driver leaking kernel memory", Description = "A network driver's pool memory grows 60 MB/hour; only a reboot frees it. (The classic 'RAM fills up over days'.)",
                MustHave = new[] { FindingKind.DriverLeak, FindingKind.SystemCreep }, MustNotHave = new[] { FindingKind.MemoryLeak } },
            new Scenario { Key = "pressure", Title = "Running out of RAM (stutter)", Description = "16 GB PC: game + browser + background apps fill memory in the evening and Windows starts paging.",
                MustHave = new[] { FindingKind.Pressure }, MustNotHave = new[] { FindingKind.NoPressure }, RamGB = 16 },
            new Scenario { Key = "idle_hogs", Title = "Background apps you never use", Description = "Several launchers and RGB tools idle all day; Razer Synapse uses 3x what it should.",
                MustHave = new[] { FindingKind.IdleBackground, FindingKind.Hog }, MustFlagGroups = new[] { "epicgameslauncher", "razer synapse 3" } },
            new Scenario { Key = "service_leak", Title = "Windows service leaking", Description = "A service hosted in svchost grows ~90 MB/hour; restarting the service fixes it.",
                MustHave = new[] { FindingKind.MemoryLeak }, MustFlagGroups = new[] { "svchost" } },
            new Scenario { Key = "short", Title = "Only 20 minutes tracked", Description = "Too short for trends.", ShowInMenu = false, Hours = 20.0 / 60,
                MustNotHave = new[] { FindingKind.MemoryLeak, FindingKind.HandleLeak, FindingKind.SystemCreep, FindingKind.IdleBackground } },
        };

        public static Scenario Find(string key) { return All.First(s => s.Key == key); }

        private sealed class Proc
        {
            public string Name, Desc, Company = "", Path = "", Services = "";
            public int Pid;
            public long CreateMs;
            public Func<int, double> PrivateMB;           // tick -> MB, NaN = not running
            public Func<int, double> WsFactor = t => 0.8;
            public Func<int, int> Handles = t => 400;
            public Func<int, int> Gdi = t => 60;
            public Func<int, bool> Foreground = t => false;
            public bool Window;
            public double Cpu = 0.2;
        }

        public static MemSession Generate(string key, int seed = 1, double? hours = null)
        {
            var sc = Find(key);
            double H = hours ?? sc.Hours;
            var R = new Random(seed * 7919 + StableHash(key));
            int interval = 15000;
            int N = (int)(H * 3600 * 1000 / interval);
            var s = new MemSession
            {
                Name = "Example: " + sc.Title, IsExample = true, ExampleDescription = sc.Description, IntervalMs = interval, UtcOffsetMinutes = -300,
                TotalPhys = sc.RamGB << 30, Machine = "Simulated " + sc.RamGB + " GB PC",
            };
            s.StartMs = TimeUtil.ToMs(new DateTime(2026, 11, 20, 13, 0, 0, DateTimeKind.Utc)); // 08:00 local
            Func<int, double> hourAt = t => (8 + t * interval / 3600000.0) % 24;
            Func<int, bool> active = t => { double h = hourAt(t); return h >= 9 && h < 12 || h >= 13 && h < 18 || h >= 19 && h < 23.5; };
            Func<int, bool> gaming = t => { double h = hourAt(t); return h >= 19.5 && h < 22.5 && (H >= 12); };
            // which app is in front (only when the user is active)
            var front = new string[N];
            string cur = "chrome";
            for (int t = 0; t < N; t++)
            {
                if (!active(t)) { front[t] = null; continue; }
                if (gaming(t)) { front[t] = R.NextDouble() < 0.97 ? "eldenring" : "discord"; continue; }
                if (t % 20 == 0) { double r = R.NextDouble(); cur = r < 0.62 ? "chrome" : r < 0.85 ? "code" : r < 0.93 ? "explorer" : "discord"; }
                front[t] = cur;
            }
            int pid = 4000;
            var procs = new List<Proc>();
            Func<double, double, Func<int, double>> flat = (mb, jit) => t => mb * (1 + jit * (R.NextDouble() - 0.5));
            Action<Proc> add = p => { p.Pid = pid += 4 + R.Next(0, 40); if (p.CreateMs == 0) p.CreateMs = s.StartMs - 3600000L * 3; procs.Add(p); };

            // ---- Windows
            add(new Proc { Name = "dwm", Desc = "Desktop Window Manager", PrivateMB = flat(160, 0.1), Gdi = t => 900, Handles = t => 1800 });
            add(new Proc { Name = "explorer", Desc = "Windows Explorer", PrivateMB = flat(180, 0.08), Window = true, Foreground = t => front[t] == "explorer", Gdi = t => 1400, Handles = t => 3800 });
            add(new Proc { Name = "MsMpEng", Desc = "Antimalware Service Executable", PrivateMB = flat(320, 0.15), Handles = t => 1500 });
            add(new Proc { Name = "SearchHost", Desc = "Search", PrivateMB = flat(120, 0.1) });
            add(new Proc { Name = "svchost", Desc = "Host Process for Windows Services", Services = "Winmgmt", PrivateMB = flat(45, 0.1) });
            add(new Proc { Name = "svchost", Desc = "Host Process for Windows Services", Services = "BITS, wuauserv", PrivateMB = flat(70, 0.2) });
            add(new Proc { Name = "svchost", Desc = "Host Process for Windows Services", Services = "Dnscache", PrivateMB = flat(30, 0.1) });
            add(new Proc { Name = "Memory Compression", Desc = "Memory Compression", PrivateMB = t => 0.0 });
            // ---- browser: main + gpu + renderers that come and go with use
            add(new Proc { Name = "chrome", Desc = "Google Chrome", Company = "Google LLC", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe", PrivateMB = flat(280, 0.1), Window = true, Foreground = t => front[t] == "chrome", Gdi = t => 700 });
            add(new Proc { Name = "chrome", Desc = "Google Chrome", Company = "Google LLC", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe", PrivateMB = flat(330, 0.15) });
            // renderer instances: each tab lives for a while; more tabs while browsing
            for (int t = 0; t < N; t += 1)
            {
                bool browsing = front[t] == "chrome";
                if (browsing && R.NextDouble() < 0.02 || t == 0 && R.NextDouble() < 1)
                {
                    int start = t;
                    int life = (int)(R.Next(40, 1600) * (H >= 12 ? 1 : 0.2));
                    double size = R.Next(60, 380);
                    double grow = R.NextDouble() * 0.15; // MB per tick while browsing
                    var rp = new Proc { Name = "chrome", Desc = "Google Chrome", Company = "Google LLC", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe", CreateMs = s.StartMs + (long)start * interval };
                    double accum = 0;
                    rp.PrivateMB = tt => { if (tt < start || tt > start + life) return double.NaN; if (front[tt] == "chrome") accum += grow; return size + accum * 0 + Math.Min(accum, 200) + R.Next(-5, 5); };
                    add(rp);
                }
            }
            // ---- background apps
            add(new Proc { Name = "Discord", Desc = "Discord", Company = "Discord Inc.", Path = @"C:\Users\kyle\AppData\Local\Discord\app-1.0.9180\Discord.exe", PrivateMB = flat(240, 0.08), Window = true, Foreground = t => front[t] == "discord" });
            add(new Proc { Name = "Discord", Desc = "Discord", Company = "Discord Inc.", Path = @"C:\Users\kyle\AppData\Local\Discord\app-1.0.9180\Discord.exe", PrivateMB = flat(160, 0.1) });
            add(new Proc { Name = "steam", Desc = "Steam", Company = "Valve Corporation", Path = @"C:\Program Files (x86)\Steam\steam.exe", PrivateMB = flat(110, 0.05) });
            for (int i = 0; i < 3; i++) add(new Proc { Name = "steamwebhelper", Desc = "Steam Client WebHelper", Company = "Valve Corporation", Path = @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe", PrivateMB = flat(70 + i * 25, 0.1) });
            add(new Proc { Name = "iCUE", Desc = "iCUE", Company = "Corsair", Path = @"C:\Program Files\Corsair\Corsair iCUE5 Software\iCUE.exe", PrivateMB = flat(170, 0.05) });
            add(new Proc { Name = "Code", Desc = "Visual Studio Code", Company = "Microsoft Corporation", Path = @"C:\Users\kyle\AppData\Local\Programs\Microsoft VS Code\Code.exe", PrivateMB = flat(520, 0.1), Window = true, Foreground = t => front[t] == "code" });
            // ---- evening game
            int gameStart = FirstTick(gaming, N);
            if (H >= 12)
                add(new Proc
                {
                    Name = "eldenring", Desc = "ELDEN RING", Path = @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe", Window = true,
                    PrivateMB = t => gaming(t) ? Math.Min(7800, 2500 + (t - gameStart) * 18.0) + R.Next(-80, 80) : double.NaN,
                    Foreground = t => front[t] == "eldenring", Cpu = 25
                });

            s.Startup.Add(new StartupItem { Name = "Discord", Command = "\"C:\\Users\\kyle\\AppData\\Local\\Discord\\Update.exe\" --processStart Discord.exe", ExePath = @"C:\Users\kyle\AppData\Local\Discord\Update.exe", Source = "HKCU Run" });
            s.Startup.Add(new StartupItem { Name = "Steam", Command = "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", ExePath = @"C:\Program Files (x86)\Steam\steam.exe", Source = "HKCU Run" });
            s.Startup.Add(new StartupItem { Name = "Corsair iCUE5 Software", Command = "\"C:\\Program Files\\Corsair\\Corsair iCUE5 Software\\iCUE.exe\" --autorun", ExePath = @"C:\Program Files\Corsair\Corsair iCUE5 Software\iCUE.exe", Source = "HKLM Run", NeedsAdmin = true });

            double poolLeakMBh = 0;
            switch (key)
            {
                case "app_leak":
                    add(new Proc { Name = "SyncAgent", Desc = "Contoso SyncAgent", Company = "Contoso", Path = @"C:\Program Files\Contoso\SyncAgent\SyncAgent.exe",
                        PrivateMB = t => 180 + t * interval / 3600000.0 * 110 + R.Next(-15, 15) });
                    s.Startup.Add(new StartupItem { Name = "SyncAgent", Command = "\"C:\\Program Files\\Contoso\\SyncAgent\\SyncAgent.exe\" /tray", ExePath = @"C:\Program Files\Contoso\SyncAgent\SyncAgent.exe", Source = "HKCU Run" });
                    break;
                case "cache":
                    add(new Proc { Name = "PhotoIndexer", Desc = "Photo Indexer", Company = "Fabrikam", Path = @"C:\Program Files\Fabrikam\PhotoIndexer.exe",
                        PrivateMB = t => { double h = t * interval / 3600000.0; return 80 + 1350 * (1 - Math.Exp(-h / 0.45)) + R.Next(-25, 25); } });
                    break;
                case "browser_leak":
                    {
                        int start = (int)((18.6 - 8) * 3600 * 1000 / interval);
                        add(new Proc { Name = "chrome", Desc = "Google Chrome", Company = "Google LLC", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe", CreateMs = s.StartMs + (long)start * interval,
                            PrivateMB = t => t < start ? double.NaN : 140 + (t - start) * interval / 3600000.0 * 160 + R.Next(-10, 10) });
                        break;
                    }
                case "handle_leak":
                    add(new Proc { Name = "AudioHelper", Desc = "Audio Helper", Company = "Northwind Audio", Path = @"C:\Program Files\Northwind\AudioHelper.exe",
                        PrivateMB = flat(45, 0.1), Handles = t => 900 + (int)(t * interval / 3600000.0 * 2400) + R.Next(-30, 30) });
                    break;
                case "gdi_leak":
                    add(new Proc { Name = "TrayWidget", Desc = "Tray Widget", Company = "Litware", Path = @"C:\Program Files\Litware\TrayWidget.exe",
                        PrivateMB = flat(60, 0.1), Window = true, Gdi = t => Math.Min(9990, 400 + (int)(t * interval / 3600000.0 * 400) + R.Next(-10, 10)) });
                    break;
                case "driver_leak":
                    poolLeakMBh = 60;
                    s.PoolTagDrivers["Rtk!"] = "rt640x64.sys (Realtek PCIe GbE)";
                    break;
                case "pressure":
                    // extra background weight on a 16 GB machine; game + many tabs in the evening
                    add(new Proc { Name = "msedge", Desc = "Microsoft Edge", Company = "Microsoft Corporation", Path = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", PrivateMB = flat(900, 0.05) });
                    add(new Proc { Name = "chrome", Desc = "Google Chrome", Company = "Google LLC", Path = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                        PrivateMB = t => hourAt(t) >= 18 ? 3600 + R.Next(-50, 50) : 900 + R.Next(-50, 50) });
                    break;
                case "idle_hogs":
                    add(new Proc { Name = "EpicGamesLauncher", Desc = "Epic Games Launcher", Company = "Epic Games", Path = @"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", PrivateMB = flat(380, 0.05) });
                    add(new Proc { Name = "EpicWebHelper", Desc = "Epic Web Helper", Company = "Epic Games", Path = @"C:\Program Files (x86)\Epic Games\Launcher\Engine\Binaries\Win64\EpicWebHelper.exe", PrivateMB = flat(210, 0.05) });
                    add(new Proc { Name = "Razer Synapse 3", Desc = "Razer Synapse 3", Company = "Razer Inc.", Path = @"C:\Program Files (x86)\Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe", PrivateMB = flat(860, 0.03) });
                    add(new Proc { Name = "EADesktop", Desc = "EA app", Company = "Electronic Arts", Path = @"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe", PrivateMB = flat(330, 0.05) });
                    s.Startup.Add(new StartupItem { Name = "EpicGamesLauncher", Command = "\"C:\\Program Files (x86)\\Epic Games\\Launcher\\Portal\\Binaries\\Win64\\EpicGamesLauncher.exe\" -silent", ExePath = @"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", Source = "HKCU Run" });
                    s.Startup.Add(new StartupItem { Name = "Razer Synapse", Command = "\"C:\\Program Files (x86)\\Razer\\Synapse3\\WPFUI\\Framework\\Razer Synapse 3 Host\\Razer Synapse 3.exe\"", ExePath = @"C:\Program Files (x86)\Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe", Source = "HKLM Run", NeedsAdmin = true });
                    break;
                case "service_leak":
                    add(new Proc { Name = "svchost", Desc = "Host Process for Windows Services", Services = "VendorTelemetrySvc", PrivateMB = t => 60 + t * interval / 3600000.0 * 90 + R.Next(-8, 8) });
                    break;
            }

            // ---- render
            var inst = new Dictionary<Proc, ProcInstance>();
            long baseKernel = 1200L << 20;
            var poolTags = new[] { "File", "Ntfx", "MmSt", "Thre", "NDnd", "Rtk!", "FMfn", "CM31", "Even", "Vi54" };
            var poolBase = new Dictionary<string, double> { { "File", 90 }, { "Ntfx", 70 }, { "MmSt", 160 }, { "Thre", 40 }, { "NDnd", 30 }, { "Rtk!", 18 }, { "FMfn", 55 }, { "CM31", 120 }, { "Even", 22 }, { "Vi54", 35 } };
            for (int t = 0; t < N; t++)
            {
                long time = s.StartMs + (long)t * interval;
                long sumPriv = 0, sumWs = 0; int nproc = 0, handles = 0;
                int fgPid = 0;
                foreach (var p in procs)
                {
                    double mb = p.PrivateMB(t);
                    if (double.IsNaN(mb)) continue;
                    long priv = (long)(Math.Max(0, mb) * (1 << 20));
                    long ws = (long)(priv * p.WsFactor(t));
                    if (p.Name == "Memory Compression") { ws = (long)(sc.Key == "pressure" && hourAt(t) >= 19 ? 1.8 * (1L << 30) : 0.2 * (1L << 30)); priv = 0; }
                    sumPriv += priv; sumWs += ws; nproc++; handles += p.Handles(t);
                    bool fg = p.Foreground(t) && front[t] != null;
                    if (fg) fgPid = p.Pid;
                    if (priv < (20L << 20) && ws < (20L << 20)) continue;
                    ProcInstance pi;
                    if (!inst.TryGetValue(p, out pi))
                    {
                        var pp = p;
                        pi = s.GetOrAdd(p.Name, p.Pid, p.CreateMs, () => new ProcInstance { Path = pp.Path, Description = pp.Desc, Company = pp.Company, Services = pp.Services, SessionId = pp.Services.Length > 0 ? 0 : 1 });
                        inst[p] = pi;
                        pi.FirstMs = time;
                    }
                    pi.LastMs = time;
                    s.Samples.Add(new ProcSample
                    {
                        Inst = pi.Index, TimeMs = time, Private = priv, WorkingSet = ws, Handles = p.Handles(t), Gdi = p.Window || p.Gdi(t) > 100 ? p.Gdi(t) : 0, User = 0,
                        Cpu = (float)(p.Cpu * (0.5 + R.NextDouble())), Flags = (byte)((fg ? 1 : 0) | (p.Window ? 2 : 0))
                    });
                }
                double poolLeak = poolLeakMBh * t * interval / 3600000.0;
                long nonpaged = (long)((420 + poolLeak + R.Next(-10, 10)) * (1 << 20));
                long paged = (long)((900 + R.Next(-20, 20)) * (1 << 20));
                long total = s.TotalPhys;
                long inUse = sumWs + nonpaged + baseKernel + (long)(0.4 * paged);
                long avail = Math.Max(total / 100, total - inUse);
                long standby = (long)(avail * (sc.Key == "pressure" && hourAt(t) >= 19 ? 0.3 : 0.75));
                bool lowMem = avail < total / 10;
                s.Sys.Add(new SysMem
                {
                    TimeMs = time, TotalPhys = total, AvailPhys = avail, CommitUsed = sumPriv + nonpaged + paged + (2L << 30), CommitLimit = total + (sc.Key == "pressure" ? 4L << 30 : 8L << 30),
                    Cache = standby / 2, Standby = standby, Modified = 200L << 20, Free = avail - standby, PoolPaged = paged, PoolNonpaged = nonpaged,
                    Compressed = sc.Key == "pressure" && hourAt(t) >= 19 ? (long)(1.8 * (1L << 30)) : 200L << 20,
                    HardFaultsPerSec = lowMem ? R.Next(300, 2500) : (gaming(t) && R.NextDouble() < 0.05 ? R.Next(200, 900) : R.Next(0, 40)),
                    PagefileUsePct = lowMem ? 35 : 6, Processes = 260 + nproc, Handles = 120000 + handles, ForegroundPid = fgPid, UserIdleSec = front[t] == null ? 900 : 5
                });
                if (t % 20 == 0)
                {
                    foreach (var tag in poolTags)
                    {
                        double mb = poolBase[tag] * (1 + 0.04 * (R.NextDouble() - 0.5));
                        if (tag == "Rtk!") mb += poolLeak;
                        s.Pool.Add(new PoolSample { TimeMs = time, Tag = tag, Nonpaged = tag == "File" || tag == "CM31" ? 0 : (long)(mb * (1 << 20)), Paged = tag == "File" || tag == "CM31" ? (long)(mb * (1 << 20)) : 0 });
                    }
                }
            }
            return s;
        }

        private static int FirstTick(Func<int, bool> f, int n) { for (int t = 0; t < n; t++) if (f(t)) return t; return 0; }
        private static int StableHash(string k) { int h = 17; foreach (char c in k) h = unchecked(h * 31 + c); return h & 0x7FFF; }
    }
}
