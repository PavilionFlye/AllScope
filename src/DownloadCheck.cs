using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>What one download check measured (all speeds in megabits per second).</summary>
    internal sealed class DownloadFacts
    {
        public string Launcher;            // "Steam", "Epic Games" (null = nothing downloading)
        public double LauncherMbps, LinePeakMbps, PcTotalMbps;
        public double LinkMbps;            // what the network adapter negotiated
        public bool Wifi; public int WifiSignal = -1; public double WifiRxMbps;
        public string Adapter;
        public double DiskBusyPct = -1, DiskWriteMBps = -1; public string Disk;
        public double LauncherCpuCores = -1, CpuPct = -1; public int Cores = Environment.ProcessorCount;
        public List<KeyValuePair<string, double>> Others = new List<KeyValuePair<string, double>>();   // other apps downloading (Mbps)
        public bool Vpn; public string VpnName;
        public string LineError;
    }

    internal sealed class DownloadFinding
    {
        public string Title, Detail; public Color Color; public string[] Fixes = new string[0]; public int Weight;
    }

    /// <summary>Turns the measurements into "what's slowing it down", most likely first. Pure, for tests.</summary>
    internal static class DownloadVerdict
    {
        /// <summary>What to try when the launcher's download server is the slow part.</summary>
        public static string[] ServerFixes(string launcher)
        {
            const string evening = "Evenings are busiest: the same download is often much faster in the morning.";
            switch (launcher)
            {
                case "Steam": return new[] { "Steam > Settings > Downloads > Download region: pick a different nearby city (try 2-3), then restart the download.", "Same page: Clear Download Cache, and make sure \"Limit bandwidth\" is off and \"Throttle downloads while streaming\" isn't on.", evening };
                case "Battle.net": return new[] { "Battle.net > Settings > Downloads: set the Network Bandwidth limits (latest updates and future patch data) to 0, which means no limit.", "Pause the download, wait 10 seconds and resume it: Battle.net picks a new server. Restarting the Battle.net app does the same.", "Battle.net also downloads in the background for other games; pause those in the Downloads list.", evening };
                case "EA app": return new[] { "EA app > Settings > Download: turn off any download speed limit.", "Pause and resume the download, or restart the EA app, so it picks a different server.", evening };
                default: return new[] { "Epic Games Launcher > Settings: make sure \"Throttle downloads\" is off.", "Restart the launcher (it picks a different download server), or pause and resume the download.", evening };
            }
        }

        public static List<DownloadFinding> Judge(DownloadFacts f)
        {
            var r = new List<DownloadFinding>();
            string L = f.Launcher ?? "The launcher";
            double line = f.LinePeakMbps;
            string mb = Mbps(f.LauncherMbps) + " (" + (f.LauncherMbps / 8).ToString("0.0") + " MB/s, which is how " + L + " shows it)";
            if (f.Launcher == null || f.LauncherMbps < 0.5)
            {
                r.Add(new DownloadFinding { Title = "No game launcher download was running (Steam, Epic, Battle.net, EA)", Detail = "Start (or resume) the slow download, then press Check again while it runs.", Color = Theme.TextDim, Weight = 100 });
                if (line > 0) r.Add(new DownloadFinding { Title = "Your connection does " + Mbps(line) + " (" + (line / 8).ToString("0.0") + " MB/s)", Detail = "Measured just now from a fast public server.", Color = Theme.Good, Weight = 1 });
                return r;
            }
            // the PC's own link: a 100 Mbps link on a faster plan is the classic damaged-cable sign
            if (f.LinkMbps > 0 && !f.Wifi && f.LinkMbps <= 100 && (line <= 0 || line >= 0.8 * f.LinkMbps))
                r.Add(new DownloadFinding
                {
                    Title = "Your PC's network cable link is only " + Mbps(f.LinkMbps), Weight = 90, Color = Theme.Bad,
                    Detail = "The adapter (" + f.Adapter + ") negotiated " + Mbps(f.LinkMbps) + ". Gigabit needs all 8 wires of the cable; one bad wire or a worn plug drops it to 100 Mbps, which caps every download at about 11 MB/s.",
                    Fixes = new[] { "Try another Ethernet cable (Cat5e or better) and another port on the router/switch.", "Check the adapter's Speed & Duplex is \"Auto Negotiation\" (Device Manager > adapter > Advanced)." },
                });
            if (f.Wifi && (f.WifiSignal >= 0 && f.WifiSignal < 60 || f.WifiRxMbps > 0 && line > 0 && f.WifiRxMbps < line * 1.3))
                r.Add(new DownloadFinding
                {
                    Title = "Wi-Fi is the bottleneck" + (f.WifiSignal >= 0 ? " (signal " + f.WifiSignal + "%)" : ""), Weight = 80, Color = Theme.Warn,
                    Detail = "Your Wi-Fi link runs at " + (f.WifiRxMbps > 0 ? Mbps(f.WifiRxMbps) : "an unknown rate") + ", and real-world Wi-Fi throughput is roughly half of that.",
                    Fixes = new[] { "Use Ethernet for big downloads if you can.", "Move closer to the router or a mesh node, or use the 5 GHz / 6 GHz network." },
                });
            if (f.DiskBusyPct >= 85)
                r.Add(new DownloadFinding
                {
                    Title = "The drive " + L + " installs to is maxed out (" + f.DiskBusyPct.ToString("0") + "% busy)", Weight = 85, Color = Theme.Bad,
                    Detail = L + " can only download as fast as it can write and unpack onto " + (f.Disk ?? "the drive") + (f.DiskWriteMBps > 0 ? " (writing " + f.DiskWriteMBps.ToString("0") + " MB/s)" : "") + ". Steam's \"Disk usage\" line climbing above \"Network\" is the same thing. Hard drives and nearly full SSDs are the usual cause.",
                    Fixes = new[] { "Install big games to an SSD with free space (Steam: Settings > Storage, add a drive).", "Pause other heavy disk work while it downloads (a virus scan, another install, a video render).", "Free up space: SSDs slow down a lot when nearly full (Disk space tab)." },
                });
            if (f.LauncherCpuCores >= 0.9 || f.CpuPct >= 92)
                r.Add(new DownloadFinding
                {
                    Title = "Unpacking is using the CPU flat out", Weight = 70, Color = Theme.Warn,
                    Detail = L + " decompresses and checks every piece as it arrives" + (f.LauncherCpuCores >= 0 ? " (it was using " + (f.LauncherCpuCores * 100).ToString("0") + "% of a core" + (f.CpuPct >= 0 ? ", whole CPU " + f.CpuPct.ToString("0") + "%" : "") + ")" : "") + ". When the CPU can't keep up, the download waits for it.",
                    Fixes = new[] { "Close games and heavy apps while it downloads.", "Make sure Windows' power plan isn't on power saver." },
                });
            double others = f.Others.Sum(o => o.Value);
            if (others >= Math.Max(5, 0.2 * Math.Max(line, f.PcTotalMbps)))
                r.Add(new DownloadFinding
                {
                    Title = "Other apps are downloading at the same time (" + Mbps(others) + ")", Weight = 75, Color = Theme.Warn,
                    Detail = string.Join(", ", f.Others.OrderByDescending(o => o.Value).Take(4).Select(o => o.Key + " " + Mbps(o.Value))) + " share the line with " + L + ".",
                    Fixes = new[] { "Pause the other downloads (Windows Update, OneDrive, browsers, other launchers).", "Other devices at home streaming or downloading also share the line; this check only sees this PC." },
                });
            if (f.Vpn)
                r.Add(new DownloadFinding { Title = "A VPN is on (" + f.VpnName + ")", Weight = 60, Color = Theme.Warn, Detail = "Game downloads through a VPN go to whatever server is nearest the VPN exit, and the VPN adds its own limit.", Fixes = new[] { "Turn the VPN off (or exclude " + L + " from it) while downloading." } });

            if (line > 0)
            {
                double share = f.LauncherMbps / line;
                if (share >= 0.7)
                    r.Add(new DownloadFinding
                    {
                        Title = L + " is already using your whole connection", Weight = 50, Color = Theme.Good,
                        Detail = L + " gets " + mb + " and your connection tops out around " + Mbps(line) + ". Nothing on this PC is holding it back: the plan is the limit. Remember " + L + " shows megabytes: " + Mbps(line) + " is at most " + (line / 8).ToString("0.0") + " MB/s.",
                    });
                else if (!r.Any(x => x.Weight >= 70))
                    r.Add(new DownloadFinding
                    {
                        Title = L + "'s download server is the slow part", Weight = 65, Color = Theme.Warn,
                        Detail = L + " gets " + mb + " while your connection did " + Mbps(line) + " from another server just now. The PC, drive and network are fine, so it's the server " + L + " picked, or the route to it.",
                        Fixes = ServerFixes(f.Launcher),
                    });
            }
            else if (f.LineError != null)
                r.Add(new DownloadFinding { Title = "Couldn't measure your connection", Detail = f.LineError, Color = Theme.TextDim, Weight = 5 });
            return r.OrderByDescending(x => x.Weight).ToList();
        }

        public static string Mbps(double v) { return v >= 1000 ? (v / 1000).ToString("0.0#") + " Gbps" : v.ToString(v < 10 ? "0.0" : "0") + " Mbps"; }
    }

    /// <summary>Takes the measurements: launcher speed (from AllScope's own traffic counts), a line test, link, Wi-Fi, disk, CPU.</summary>
    internal static class DownloadProbe
    {
        public static readonly string[][] Launchers =
        {
            new[] { "Steam", "steam", "steamservice" },
            new[] { "Epic Games", "epicgameslauncher", "epicwebhelper" },
            new[] { "Battle.net", "battle.net", "agent" },
            new[] { "EA app", "eadesktop", "ealauncher" },
            new[] { "Ubisoft Connect", "upc", "uplay" },
        };

        /// <summary>Downloads from Cloudflare's speed-test server on 6 connections for ~8 s; returns the best whole-second rate seen on the adapter.</summary>
        public static double LineTest(Func<double> pcRxMbps, CancellationToken ct, out string error)
        {
            error = null;
            string lastErr = null;
            long total = 0;
            var sw = Stopwatch.StartNew();
            var tasks = new List<Task>();
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(9));
                for (int i = 0; i < 6; i++)
                    tasks.Add(Task.Run(() =>
                    {
                        var buf = new byte[256 * 1024];
                        while (!cts.IsCancellationRequested)
                        {
                            try
                            {
                                var req = (HttpWebRequest)WebRequest.Create("https://speed.cloudflare.com/__down?bytes=50000000");
                                req.Timeout = 8000; req.ReadWriteTimeout = 8000; req.UserAgent = "AllScope download check";
                                using (var resp = req.GetResponse())
                                using (var s = resp.GetResponseStream())
                                {
                                    int n;
                                    while (!cts.IsCancellationRequested && (n = s.Read(buf, 0, buf.Length)) > 0) Interlocked.Add(ref total, n);
                                }
                            }
                            catch (Exception ex) { if (!cts.IsCancellationRequested) { lastErr = ex.Message; Thread.Sleep(300); } }
                        }
                    }));
                double best = 0, last = 0; long prevBytes = 0; double prevT = 0;
                while (!cts.IsCancellationRequested)
                {
                    Thread.Sleep(1000);
                    double t = sw.Elapsed.TotalSeconds; long b = Interlocked.Read(ref total);
                    double own = (b - prevBytes) * 8 / 1e6 / Math.Max(0.2, t - prevT);
                    prevBytes = b; prevT = t;
                    double nic = pcRxMbps();   // everything arriving (the test plus anything else, e.g. the Steam download)
                    last = Math.Max(own, nic);
                    if (t > 2) best = Math.Max(best, last);   // skip the TCP ramp-up second
                }
                try { Task.WaitAll(tasks.ToArray(), 3000); } catch { }
                error = best > 0 ? null : lastErr;
                return best;
            }
        }

        /// <summary>The adapter carrying internet traffic: up, not loopback/tunnel, with a default gateway.</summary>
        public static NetworkInterface MainAdapter()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .OrderByDescending(n => { try { return n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)) ? 1 : 0; } catch { return 0; } })
                    .ThenByDescending(n => n.GetIPv4Statistics().BytesReceived).FirstOrDefault();
            }
            catch { return null; }
        }

        static readonly string[] VpnWords = { "wireguard", "openvpn", "tap-windows", "nordlynx", "proton", "mullvad", "expressvpn", "surfshark", "cisco anyconnect", "globalprotect", "pangp", "fortinet", "zscaler", "vpn" };

        public static string Vpn()
        {
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    string d = (n.Description + " " + n.Name).ToLowerInvariant();
                    if (VpnWords.Any(w => d.Contains(w))) return n.Description;
                }
            }
            catch { }
            return null;
        }

        /// <summary>"netsh wlan show interfaces": signal % and receive rate (Mbps). Locale-independent enough: numbers next to "%" and "(Mbps)".</summary>
        public static void Wifi(out int signal, out double rx)
        {
            signal = -1; rx = -1;
            try
            {
                string o; Shell.Run("netsh.exe", "wlan show interfaces", out o);
                var m = Regex.Match(o, @"\s(\d{1,3})%");
                if (m.Success) signal = int.Parse(m.Groups[1].Value);
                var r = Regex.Matches(o, @"\(Mbps\)\s*:\s*([\d.,]+)");
                if (r.Count > 0) double.TryParse(r[0].Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rx);
            }
            catch { }
        }

        public static DownloadFacts Demo()
        {
            return new DownloadFacts
            {
                Launcher = "Steam", LauncherMbps = 212, LinePeakMbps = 905, PcTotalMbps = 230, LinkMbps = 1000, Adapter = "Realtek Gaming 2.5GbE",
                DiskBusyPct = 97, DiskWriteMBps = 142, Disk = "D: (Samsung HDD)", LauncherCpuCores = 0.55, CpuPct = 31,
                Others = new List<KeyValuePair<string, double>> { new KeyValuePair<string, double>("OneDrive", 3.1) },
            };
        }
    }

    internal sealed class DownloadCheckView : Control
    {
        public readonly ButtonRow Bar = new ButtonRow { Dock = DockStyle.Top, Height = Theme.S(44) };
        public readonly FlatButton Run = new FlatButton("Check my download speed") { Glyph = "dot", On = true };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly ChangeList List = new ChangeList { Dock = DockStyle.Fill };

        public DownloadCheckView()
        {
            BackColor = Theme.Panel;
            Bar.AddLeft(Run); Bar.AddLeft(_status);
            Controls.Add(List); Controls.Add(Bar);
        }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    internal sealed partial class MainForm
    {
        DownloadCheckView _dlView;
        DownloadFacts _dlFacts;
        bool _dlRunning;
        string _dlStep;

        void BuildDownloadCheck()
        {
            _dlView = new DownloadCheckView { Dock = DockStyle.Fill };
            _connView.ExtraPage.Controls.Add(_dlView);
            _dlView.Run.Click += (s, e) => RunDownloadCheck();
            RefreshDownloadCheck();
        }

        AppView LauncherView(out string name)
        {
            name = null;
            AppView best = null;
            if (_fullSnap == null) return null;
            foreach (var av in _fullSnap.Apps)
            {
                var exes = av.App.ExePaths().Select(ExeName).ToList();
                foreach (var l in DownloadProbe.Launchers)
                    if (exes.Any(x => l.Skip(1).Contains(x)) && (best == null || av.DownRate > best.DownRate)) { best = av; name = l[0]; }
            }
            return best;
        }

        void RunDownloadCheck()
        {
            if (_dlRunning) return;
            if (_demo) { _dlFacts = DownloadProbe.Demo(); RefreshDownloadCheck(); return; }
            _dlRunning = true; _dlStep = "Watching the download for 10 seconds…"; RefreshDownloadCheck();
            var f = new DownloadFacts();
            var nic = DownloadProbe.MainAdapter();
            f.Adapter = nic?.Description; f.LinkMbps = nic != null ? nic.Speed / 1e6 : 0; f.Wifi = nic != null && nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
            Func<long> rxBytes = () => { try { return nic != null ? nic.GetIPv4Statistics().BytesReceived : 0; } catch { return 0; } };
            // phase 1 (UI timer, 10 s): the launcher's own speed from AllScope's traffic counts, other apps, CPU, disk
            var samples = new List<double>(); var otherSum = new Dictionary<string, double>();
            var cpu = new List<double>(); var disk = new List<double>(); var diskW = new List<double>();
            string launcher = null; int pid = -1; TimeSpan cpu0 = TimeSpan.Zero; var cpuClock = Stopwatch.StartNew();
            PerformanceCounter cTotal = null; var dIdle = new Dictionary<string, PerformanceCounter>(); var dWrite = new Dictionary<string, PerformanceCounter>();
            try
            {
                cTotal = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cTotal.NextValue();
                foreach (var inst in new PerformanceCounterCategory("LogicalDisk").GetInstanceNames().Where(i => i.Length == 2 && i[1] == ':'))
                { dIdle[inst] = new PerformanceCounter("LogicalDisk", "% Idle Time", inst); dIdle[inst].NextValue(); dWrite[inst] = new PerformanceCounter("LogicalDisk", "Disk Write Bytes/sec", inst); dWrite[inst].NextValue(); }
            }
            catch { }
            long rx0 = rxBytes(); var clk = Stopwatch.StartNew(); double pcPeak = 0; int ticks = 0;
            var lastDisk = new Dictionary<string, Tuple<double, double>>();
            var t = new System.Windows.Forms.Timer { Interval = 1000 };
            t.Tick += (s, e) =>
            {
                ticks++;
                string n; var lv = LauncherView(out n);
                if (lv != null) { launcher = n; samples.Add(lv.DownRate * 8 / 1e6); if (pid < 0) { var procs = _monitor.Processes.FindProcesses(lv.App); var steamPid = procs.Where(kv => DownloadProbe.Launchers.Any(l => l.Skip(1).Contains(ExeName(kv.Value)))).Select(kv => kv.Key).FirstOrDefault(); if (steamPid > 0) { pid = steamPid; try { using (var p = Process.GetProcessById(pid)) cpu0 = p.TotalProcessorTime; cpuClock.Restart(); } catch { pid = 0; } } } }
                if (_fullSnap != null) foreach (var av in _fullSnap.Apps) if (av != lv && av.DownRate * 8 / 1e6 > 0.5) { double c; otherSum.TryGetValue(av.App.Name, out c); otherSum[av.App.Name] = c + av.DownRate * 8 / 1e6; }
                long rx = rxBytes(); double sec = clk.Elapsed.TotalSeconds; if (sec > 0.3) { pcPeak = Math.Max(pcPeak, (rx - rx0) * 8 / 1e6 / sec); } rx0 = rx; clk.Restart();
                try { if (cTotal != null) cpu.Add(cTotal.NextValue()); foreach (var k in dIdle.Keys) lastDisk[k] = Tuple.Create(100 - Math.Max(0, Math.Min(100, (double)dIdle[k].NextValue())), dWrite[k].NextValue() / 1e6); } catch { }
                // the drive being written hardest is the one the launcher installs to
                if (lastDisk.Count > 0) { var top = lastDisk.OrderByDescending(kv => kv.Value.Item2).First(); if (top.Value.Item2 > 1) { disk.Add(top.Value.Item1); diskW.Add(top.Value.Item2); f.Disk = top.Key; } }
                _dlStep = "Watching the download… " + (10 - ticks) + " s"; RefreshDownloadCheck();
                if (ticks < 10) return;
                t.Stop(); t.Dispose();
                f.Launcher = launcher;
                f.LauncherMbps = samples.Count > 0 ? samples.OrderBy(x => x).Skip(samples.Count / 4).DefaultIfEmpty(0).Average() : 0;   // ignore the slowest quarter (gaps)
                f.PcTotalMbps = pcPeak;
                f.Others = otherSum.Select(kv => new KeyValuePair<string, double>(kv.Key, kv.Value / 10)).Where(kv => kv.Value > 0.5).ToList();
                f.CpuPct = cpu.Count > 0 ? cpu.Average() : -1;
                f.DiskBusyPct = disk.Count > 0 ? disk.Average() : -1; f.DiskWriteMBps = diskW.Count > 0 ? diskW.Average() : -1;
                if (pid > 0) try { using (var p = Process.GetProcessById(pid)) f.LauncherCpuCores = (p.TotalProcessorTime - cpu0).TotalSeconds / Math.Max(1, cpuClock.Elapsed.TotalSeconds); } catch { }
                try { cTotal?.Dispose(); foreach (var c in dIdle.Values.Concat(dWrite.Values)) c.Dispose(); } catch { }
                // phase 2 (background): Wi-Fi, VPN, line test
                _dlStep = "Testing your connection's top speed (about 10 s, downloads ~100-500 MB)…"; RefreshDownloadCheck();
                Task.Run(() =>
                {
                    if (f.Wifi) { int sig; double wrx; DownloadProbe.Wifi(out sig, out wrx); f.WifiSignal = sig; f.WifiRxMbps = wrx; }
                    f.VpnName = DownloadProbe.Vpn(); f.Vpn = f.VpnName != null;
                    long r0 = rxBytes(); var c2 = Stopwatch.StartNew();
                    Func<double> nicNow = () => { long r = rxBytes(); double sc = c2.Elapsed.TotalSeconds; double v = sc > 0.3 ? (r - r0) * 8 / 1e6 / sc : 0; r0 = r; c2.Restart(); return v; };
                    string err; f.LinePeakMbps = DownloadProbe.LineTest(nicNow, CancellationToken.None, out err); f.LineError = err;
                    BeginInvoke((Action)(() => { _dlFacts = f; _dlRunning = false; _dlStep = null; RefreshDownloadCheck(); }));
                });
            };
            t.Start();
        }

        void RefreshDownloadCheck()
        {
            if (_dlView == null) return;
            var items = new List<ChangeItem>();
            var f = _dlFacts;
            _dlView.Run.Enabled = !_dlRunning; _dlView.Run.Text = _dlRunning ? "Checking…" : f == null ? "Check my download speed" : "Check again"; _dlView.Run.Invalidate();
            if (f == null && !_dlRunning)
            {
                items.Add(ChangeItem.Header("WHY IS MY STEAM / EPIC DOWNLOAD SLOW?", "Start the slow download, then press Check. AllScope watches it for 10 seconds, then measures your connection's top speed, and tells you which part is holding it back: the game server, your drive, the CPU unpacking, Wi-Fi or the cable, or other downloads.", 0));
                items.Add(ChangeItem.Note("Speeds: launchers show megabytes per second (MB/s), internet plans are in megabits (Mbps). Divide by 8: a 500 Mbps plan tops out around 60 MB/s in Steam.", 0));
            }
            if (f != null)
            {
                var finds = DownloadVerdict.Judge(f);
                items.Add(ChangeItem.Header("WHAT'S HOLDING IT BACK", null, 0));
                foreach (var d in finds)
                {
                    items.Add(new ChangeItem { Dot = d.Color, Accent = d.Weight >= 70 ? d.Color : Color.Empty, Title = d.Title, Line2 = d.Detail });
                    foreach (var fx in d.Fixes) items.Add(ChangeItem.Note("→ " + fx, 0));
                }
                items.Add(ChangeItem.Header("MEASURED", null, 0));
                Func<double, string> M = DownloadVerdict.Mbps;
                if (f.Launcher != null) items.Add(new ChangeItem { Dot = Theme.Accent, Title = f.Launcher + " download", Right = M(f.LauncherMbps), Right2 = (f.LauncherMbps / 8).ToString("0.0") + " MB/s" });
                items.Add(new ChangeItem { Dot = f.LinePeakMbps > 0 ? Theme.Good : Theme.TextFaint, Title = "Connection top speed (Cloudflare test)", Line2 = f.LineError, Right = f.LinePeakMbps > 0 ? M(f.LinePeakMbps) : "—", Right2 = f.LinePeakMbps > 0 ? (f.LinePeakMbps / 8).ToString("0.0") + " MB/s" : null });
                items.Add(new ChangeItem { Dot = Theme.Accent, Title = (f.Wifi ? "Wi-Fi" : "Network cable") + " link", Line2 = f.Adapter, Right = f.LinkMbps > 0 ? M(f.LinkMbps) : "—", Right2 = f.Wifi && f.WifiSignal >= 0 ? "signal " + f.WifiSignal + "%" : null });
                if (f.DiskBusyPct >= 0) items.Add(new ChangeItem { Dot = f.DiskBusyPct >= 85 ? Theme.Bad : Theme.Good, Title = "Drive being written: " + f.Disk, Right = f.DiskBusyPct.ToString("0") + "% busy", Right2 = f.DiskWriteMBps >= 0 ? f.DiskWriteMBps.ToString("0") + " MB/s written" : null });
                if (f.CpuPct >= 0) items.Add(new ChangeItem { Dot = f.CpuPct >= 92 ? Theme.Warn : Theme.Good, Title = "CPU", Right = f.CpuPct.ToString("0") + "%", Right2 = f.LauncherCpuCores >= 0 ? (f.Launcher ?? "launcher") + ": " + (f.LauncherCpuCores * 100).ToString("0") + "% of a core" : null });
                if (f.Others.Count > 0) items.Add(new ChangeItem { Dot = Theme.Warn, Title = "Other apps downloading", Line2 = string.Join(", ", f.Others.OrderByDescending(o => o.Value).Take(5).Select(o => o.Key + " " + M(o.Value))) });
                items.Add(ChangeItem.Note("This sees this PC only. Other devices at home (a console updating, TVs streaming) share the line too. The \"Live graph\" page shows whether your ping jumps while a download runs (that's your line filling up).", 0));
            }
            _dlView.List.SetItems(items);
            _dlView.SetStatus(_dlStep ?? "", Theme.Accent);
        }
    }
}
