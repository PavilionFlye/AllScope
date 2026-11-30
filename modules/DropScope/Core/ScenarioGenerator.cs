using System;
using System.Collections.Generic;
using System.Linq;

namespace DropScope.Core
{
    /// <summary>
    /// Generates realistic example sessions for known fault types. Used both by the built-in
    /// "Examples" menu (so you can see what each diagnosis looks like) and by the test suite
    /// that checks the engine names the right culprit.
    ///
    /// The model: four path segments (PC→node, node→router, router→ISP, ISP→internet), each with a
    /// per-tick extra delay and per-packet loss probability. A probe to a target crosses every segment
    /// up to that target, so faults propagate exactly as on a real network. On top of that each target
    /// has its own non-propagating noise (routers slow to answer pings, random single-destination blips).
    /// </summary>
    public static class ScenarioGenerator
    {
        public sealed class Scenario
        {
            public string Key = "";
            public string Title = "";
            public string Description = "";
            public Culprit? Expected;          // expected top culprit
            public Culprit[] AlsoExpected = new Culprit[0]; // must appear in the top 3
            public bool ExpectHealthy;
            public bool ExpectNotEnoughData;
            public bool AcceptHealthy;         // subtle problem: "healthy" is acceptable, a wrong culprit is not
            public bool ShowInMenu = true;
            public double Hours = 24;
        }

        public static readonly Scenario[] All =
        {
            new Scenario { Key = "healthy", Title = "Healthy network (baseline)", Description = "Normal home network: tiny Wi-Fi backhaul jitter, routers occasionally slow to answer pings, rare one-off blips.", ExpectHealthy = true },
            new Scenario { Key = "backhaul", Title = "Flaky mesh wireless backhaul", Description = "The node-to-router radio link spikes and drops packets in bursts, worse in the evening. PC cable, adapter and node are fine.", Expected = Culprit.Backhaul },
            new Scenario { Key = "cable", Title = "Bad Ethernet cable", Description = "Link drops every hour or so, sometimes coming back at 100 Mbps, with CRC errors in between.", Expected = Culprit.EthernetCable },
            new Scenario { Key = "nic", Title = "Network adapter / driver hangs (Intel I225-V)", Description = "Adapter stops passing traffic, then Windows resets it (NDIS 10400). EEE on, known-problem 2.5GbE chip.", Expected = Culprit.NicDriver },
            new Scenario { Key = "node", Title = "Mesh node your PC plugs into is unstable", Description = "The node itself stops forwarding for 5-40 s at a time and rebooted once. No adapter errors.", Expected = Culprit.FirstDevice },
            new Scenario { Key = "router", Title = "Main router rebooting", Description = "Router becomes unreachable for 1.5-3 minutes a few times a day (reboots/crashes).", Expected = Culprit.MainRouter, AlsoExpected = new[] { Culprit.Backhaul } },
            new Scenario { Key = "ispline", Title = "ISP line / ONT problem", Description = "Router is fine but the ISP's first hop and everything beyond drop out in bursts.", Expected = Culprit.IspLine },
            new Scenario { Key = "ispcongestion", Title = "ISP evening congestion", Description = "Everything up to the ISP's first hop is fine; latency and loss beyond it rise every evening.", Expected = Culprit.IspUpstream },
            new Scenario { Key = "bufferbloat", Title = "Bufferbloat (uploads saturating the line)", Description = "Large uploads/downloads from this PC make latency to the ISP and beyond shoot up.", Expected = Culprit.Bufferbloat },
            new Scenario { Key = "localsw", Title = "Software on the PC stalling the system", Description = "A background program pegs the CPU every 10 minutes; even the loopback ping stalls.", Expected = Culprit.LocalSoftware },
            new Scenario { Key = "periodic", Title = "Mesh doing periodic channel scans", Description = "Backhaul latency spikes on a fixed 2-minute schedule.", Expected = Culprit.Backhaul },
            new Scenario { Key = "dns", Title = "Flaky DNS server", Description = "Pages fail to load because DNS lookups to the router time out, while pings are fine.", Expected = Culprit.Dns },
            new Scenario { Key = "deprio", Title = "Noisy hops that aren't real problems", Description = "Router and ISP hop are slow to answer pings (ICMP deprioritization), but traffic through them is fine. Should come out healthy.", ExpectHealthy = true },
            new Scenario { Key = "combo", Title = "Two problems at once: backhaul + bufferbloat", Description = "Wireless backhaul bursts plus upload-driven latency.", Expected = null, AlsoExpected = new[] { Culprit.Backhaul, Culprit.Bufferbloat } },
            new Scenario { Key = "steadyloss", Title = "Steady random loss on the backhaul", Description = "3% random packet loss on the node-to-router link all day, no big bursts.", Expected = Culprit.Backhaul },
            new Scenario { Key = "nonode", Title = "Backhaul problem, mesh node IP not configured", Description = "Same as the backhaul case but without the node target; the tool can only say 'somewhere on the LAN'.", Expected = Culprit.LanPathUnknown, ShowInMenu = false },
            new Scenario { Key = "direct_cable", Title = "Bad cable, PC wired straight to router", Description = "Cable fault with no mesh in the path.", Expected = Culprit.EthernetCable, ShowInMenu = false },
            new Scenario { Key = "isp_silent", Title = "Backhaul problem, ISP hop ignores pings", Description = "ISP first hop never answers pings; the backhaul is flaky.", Expected = Culprit.Backhaul, ShowInMenu = false },
            new Scenario { Key = "isp_ratelimit", Title = "Backhaul problem with ping rate-limiting routers", Description = "ISP hop drops 30% and router 10% of pings to themselves all day (harmless) while the backhaul is flaky.", Expected = Culprit.Backhaul, ShowInMenu = false },
            new Scenario { Key = "quietnode", Title = "Mesh node stops answering pings", Description = "Part-way through, the mesh node stops answering pings (its address changed) while the router and internet keep working. The backhaul is flaky. The quiet node must not take the blame.", Expected = Culprit.Backhaul, ShowInMenu = false },
            new Scenario { Key = "sleep", Title = "Healthy PC that sleeps", Description = "PC sleeps three times; the link is down for a few seconds after each wake-up (normal).", ExpectHealthy = true, ShowInMenu = false },
            new Scenario { Key = "heavyuser", Title = "Healthy line, big downloads/uploads", Description = "Large transfers with a well-managed queue (no latency rise).", ExpectHealthy = true, ShowInMenu = false },
            new Scenario { Key = "mild_backhaul", Title = "Mild backhaul problem", Description = "A handful of short backhaul bursts in a day.", Expected = Culprit.Backhaul, AcceptHealthy = true, ShowInMenu = false },
            new Scenario { Key = "cable_backhaul", Title = "Bad cable AND flaky backhaul", Description = "Two independent faults.", AlsoExpected = new[] { Culprit.EthernetCable, Culprit.Backhaul }, ShowInMenu = false },
            new Scenario { Key = "wifi_pc", Title = "PC on Wi-Fi with a weak signal", Description = "PC connects over Wi-Fi; its own wireless link spikes and drops.", Expected = Culprit.PcWifi, ShowInMenu = false },
            new Scenario { Key = "lanload", Title = "Big game downloads filling the home network", Description = "Steam downloads at full speed make the PC-to-router path slow while they run; healthy otherwise. Not a hardware fault.", Expected = Culprit.Bufferbloat, ShowInMenu = false },
            new Scenario { Key = "short", Title = "Only 20 minutes of data", Description = "Too short to conclude anything.", ExpectNotEnoughData = true, ShowInMenu = false, Hours = 20.0 / 60 },
        };

        private static int StableHash(string k) { int h = 17; foreach (char c in k) h = unchecked(h * 31 + c); return h & 0x7FFF; }

        public static Scenario Find(string key) { return All.First(x => x.Key == key); }

        private sealed class Sim
        {
            public int N;
            public Random R;
            public double[] D0, D1, D2, D3, D4;     // extra delay: local stall, pc->node, node->router, router->isp, isp->internet
            public double[] P1, P2, P3, P4;         // per-packet loss probability per segment
            public byte[] Link;
            public float[] Speed;
            public int[] InErr;
            public float[] Rx, Tx, Cpu;
            public bool[] DnsSysFail;
            public bool[] Skip;
            public double StartHour = 8;
            public List<EventEntry> Events = new List<EventEntry>();
            public List<ProcSnapshot> Procs = new List<ProcSnapshot>();
            public double GwOwnSpike = 0.003, GwOwnLoss = 0.0005, IspOwnSpike = 0.03, IspOwnLoss = 0.003;
            public double Exp(double mean) { return -mean * Math.Log(1 - R.NextDouble()); }
            public double U(double a, double b) { return a + (b - a) * R.NextDouble(); }
            public int UI(int a, int b) { return R.Next(a, b + 1); }
            public double HourAt(int t) { return (StartHour + t / 3600.0) % 24.0; }
            public long Ms(SessionData s, int t) { return s.StartMs + t * 1000L; }
        }

        public static SessionData Generate(string key, int seed = 1, double? hoursOverride = null)
        {
            var sc = Find(key);
            double hours = hoursOverride ?? sc.Hours;
            var R = new Random(seed * 7919 + StableHash(key));
            int N = (int)(hours * 3600);
            var s = new SessionData
            {
                Name = "Example: " + sc.Title,
                IsExample = true,
                ExampleDescription = sc.Description,
                IntervalMs = 1000,
                TimeoutMs = 2000,
                UtcOffsetMinutes = -300,
                SystemDnsServer = "192.168.4.1",
            };
            // 08:00 local (UTC-5) on 2026-11-20
            s.StartMs = TimeUtil.ToMs(new DateTime(2026, 11, 20, 13, 0, 0, DateTimeKind.Utc));
            s.Topology = new Topology { Connection = ConnectionType.EthernetViaMesh, Backhaul = BackhaulType.Wireless, Isp = IspType.Fiber };
            s.Nic = new NicInfo
            {
                Id = "{6F1D0C2A-8E1B-4B7E-9A55-3C1D2E4F5A6B}", Name = "Ethernet", Description = "Intel(R) Ethernet Connection (7) I219-V",
                DriverProvider = "Intel", DriverVersion = "12.19.2.45", DriverDate = "2023-08-14", ServiceName = "e1dexpress",
                StartSpeedMbps = 1000, EeeEnabled = false, PowerSavingAllowed = false, Mac = "3C-7C-3F-11-22-33"
            };
            bool withNode = key != "nonode" && key != "direct_cable" && key != "wifi_pc";
            if (key == "direct_cable") s.Topology.Connection = ConnectionType.EthernetToRouter;
            if (key == "wifi_pc") { s.Topology.Connection = ConnectionType.WiFi; s.Nic.IsWireless = true; s.Nic.Description = "Intel(R) Wi-Fi 6 AX201 160MHz"; s.Nic.ServiceName = "Netwtw10"; }
            s.Targets.Add(new TargetInfo("lo", TargetRole.Loopback, "This PC (loopback)", "127.0.0.1"));
            if (withNode) s.Targets.Add(new TargetInfo("node", TargetRole.MeshNode, "Mesh node (office)", "192.168.4.23"));
            s.Targets.Add(new TargetInfo("gw", TargetRole.Gateway, "Main router", "192.168.4.1"));
            s.Targets.Add(new TargetInfo("isp1", TargetRole.IspHop, "ISP first hop", "203.0.113.1"));
            s.Targets.Add(new TargetInfo("cf", TargetRole.Internet, "Cloudflare", "1.1.1.1"));
            s.Targets.Add(new TargetInfo("goog", TargetRole.Internet, "Google DNS", "8.8.8.8"));
            s.Targets.Add(new TargetInfo("q9", TargetRole.Internet, "Quad9", "9.9.9.9"));

            var m = new Sim
            {
                N = N, R = R,
                D0 = new double[N], D1 = new double[N], D2 = new double[N], D3 = new double[N], D4 = new double[N],
                P1 = new double[N], P2 = new double[N], P3 = new double[N], P4 = new double[N],
                Link = Enumerable.Repeat(SysSample.LinkUp, N).ToArray(), Speed = Enumerable.Repeat(1000f, N).ToArray(),
                InErr = new int[N], Rx = new float[N], Tx = new float[N], Cpu = new float[N], DnsSysFail = new bool[N], Skip = new bool[N]
            };

            if (key == "nic") ConfigureProblemNic(s, m);
            BaselineLoad(m);
            BaselineEvents(s, m);

            switch (key)
            {
                case "healthy": break;
                case "backhaul": case "nonode": case "quietnode": Backhaul(m, 45 * 60, 12 * 60); break;
                case "cable": case "direct_cable": Cable(s, m); break;
                case "nic": Nic(s, m); break;
                case "node": Node(s, m); break;
                case "router": Router(m); break;
                case "ispline": IspLine(m); break;
                case "ispcongestion": IspCongestion(m); break;
                case "bufferbloat": Bufferbloat(m); break;
                case "localsw": LocalSoftware(s, m); break;
                case "periodic": Periodic(m); break;
                case "dns": Dns(s, m); break;
                case "deprio": m.GwOwnSpike = 0.03; m.GwOwnLoss = 0.01; m.IspOwnSpike = 0.12; m.IspOwnLoss = 0.02; break;
                case "combo": Backhaul(m, 60 * 60, 25 * 60); Bufferbloat(m); break;
                case "steadyloss": for (int t = 0; t < N; t++) m.P2[t] = Math.Max(m.P2[t], 0.03); break;
                case "isp_silent": m.IspOwnLoss = 1.0; Backhaul(m, 45 * 60, 12 * 60); break;
                case "isp_ratelimit": m.IspOwnLoss = 0.3; m.GwOwnLoss = 0.10; m.GwOwnSpike = 0.05; Backhaul(m, 45 * 60, 12 * 60); break;
                case "sleep": Sleep(s, m); break;
                case "heavyuser": HeavyUser(m); break;
                case "mild_backhaul": Backhaul(m, 4 * 3600, 3 * 3600); break;
                case "cable_backhaul": Cable(s, m); Backhaul(m, 60 * 60, 20 * 60); break;
                case "wifi_pc": Backhaul(m, 40 * 60, 20 * 60); break;
                case "lanload": LanLoad(m); break;
                case "short":
                    { int t = N / 2; for (int j = 0; j < 3; j++) { m.D2[t + j] = 80; } }
                    break;
            }

            Render(s, m);
            if (key == "quietnode")
            {
                int nk = s.Targets.FindIndex(t => t.Role == TargetRole.MeshNode);
                for (int i = s.TickCount * 3 / 5; i < s.TickCount; i++) s.Rtt[i][nk] = -1f;
            }
            return s;
        }

        // ------------------------------------------------------------------ baseline
        private static void BaselineLoad(Sim m)
        {
            int burst = 0; float brx = 0, btx = 0;
            int cpuBurst = 0; float cpuLevel = 0;
            for (int t = 0; t < m.N; t++)
            {
                if (burst <= 0 && m.R.NextDouble() < 0.008) { burst = m.UI(3, 15); brx = (float)m.U(5, 60); btx = (float)m.U(0.3, 2); }
                if (burst > 0) { m.Rx[t] = brx * (float)m.U(0.6, 1.2); m.Tx[t] = btx; burst--; }
                else { m.Rx[t] = (float)m.U(0.02, 0.4); m.Tx[t] = (float)m.U(0.01, 0.15); }
                if (cpuBurst <= 0 && m.R.NextDouble() < 0.004) { cpuBurst = m.UI(1, 5); cpuLevel = (float)m.U(35, 70); }
                if (cpuBurst > 0) { m.Cpu[t] = cpuLevel; cpuBurst--; } else m.Cpu[t] = (float)Math.Min(100, 3 + m.Exp(4));
            }
        }

        private static EventEntry Ev(SessionData s, long ms, string provider, int id, int level, string msg, string log = "System", bool historical = false)
        {
            double sp;
            var kind = EventClassifier.Classify(provider, id, msg, s.Nic.ServiceName, out sp);
            return new EventEntry { TimeMs = ms, Provider = provider, Id = id, Level = level, Message = msg, Log = log, Kind = kind, SpeedMbps = sp, Historical = historical };
        }

        private static string NicLinkDownMsg(SessionData s) { return s.Nic.Description + "\r\n Network link is disconnected."; }
        private static string NicLinkUpMsg(SessionData s, double mbps)
        {
            string sp = mbps >= 1000 ? (mbps / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "Gbps" : mbps + "Mbps";
            return s.Nic.Description + "\r\n Network link has been established at " + sp + " full duplex.";
        }

        private static void BaselineEvents(SessionData s, Sim m)
        {
            s.Events.Add(Ev(s, s.StartMs + 2000, "Microsoft-Windows-NetworkProfile", 10000, 4,
                "Network Connected\r\n Name: Home Mesh\r\n Desc: Network\r\n Type: Unmanaged\r\n State: Connected,IPV4 (Internet),IPV6 (No traffic)\r\n Category: Private",
                "Microsoft-Windows-NetworkProfile/Operational"));
            int wu = m.UI(1800, Math.Max(1801, m.N - 600));
            if (wu < m.N) s.Events.Add(Ev(s, m.Ms(s, wu), "Microsoft-Windows-WindowsUpdateClient", 44, 4, "Windows Update started downloading an update."));
            // 30 days of boots/shutdowns; the NIC logs link changes around them, which must NOT count as faults
            for (int d = 30; d >= 1; d--)
            {
                long bootMs = s.StartMs - d * 86400000L + (long)(m.U(-1.5, 1.5) * 3600000);
                long shutMs = bootMs + (long)(m.U(10, 15) * 3600000);
                if (shutMs >= s.StartMs - 3600000) shutMs = s.StartMs - 3600000;
                s.Events.Add(Ev(s, bootMs, "Microsoft-Windows-Kernel-General", 12, 4, "The operating system started at system time ‎2026‎-‎11‎-‎01T13:00:00.500000000Z.", historical: true));
                s.Events.Add(Ev(s, bootMs + 1000, "EventLog", 6005, 4, "The Event log service was started.", historical: true));
                s.Events.Add(Ev(s, bootMs + 9000, s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, s.Nic.StartSpeedMbps), historical: true));
                s.Events.Add(Ev(s, shutMs - 3000, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s), historical: true));
                s.Events.Add(Ev(s, shutMs, "EventLog", 6006, 4, "The Event log service was stopped.", historical: true));
                s.Events.Add(Ev(s, shutMs + 500, "Microsoft-Windows-Kernel-General", 13, 4, "The operating system is shutting down at system time ‎2026‎-‎11‎-‎01T23:59:00.000000000Z.", historical: true));
            }
            s.HistoryScanned = true;
        }

        // Random event times (Poisson process). With meanGapAt, the rate varies by time of day
        // (thinning method), so busy hours really get more events.
        private static IEnumerable<int> Schedule(Sim m, double meanGapSec, double minGap = 300, Func<int, double> meanGapAt = null)
        {
            Func<int, double> gapAt = meanGapAt ?? (t => meanGapSec);
            double minMean = double.MaxValue;
            for (int t = 0; t < m.N; t += 60) minMean = Math.Min(minMean, gapAt(t));
            double lambdaMax = 1.0 / Math.Max(1, minMean);
            double tt = 0;
            while (true)
            {
                tt += m.Exp(1.0 / lambdaMax);
                if (tt >= m.N) yield break;
                double accept = (1.0 / gapAt((int)tt)) / lambdaMax;
                if (m.R.NextDouble() > accept) continue;
                yield return (int)tt;
                tt += minGap;
            }
        }

        // ------------------------------------------------------------------ faults
        private static void Backhaul(Sim m, double dayGap, double eveningGap)
        {
            foreach (int t0 in Schedule(m, dayGap, 120, t => m.HourAt(t) >= 18 ? eveningGap : dayGap))
            {
                int len = m.UI(2, 45);
                double level = m.U(30, 250);
                double loss = m.U(0.05, 0.6);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++)
                {
                    level = Math.Max(25, Math.Min(500, level + m.U(-60, 60)));
                    m.D2[t] = level;
                    m.P2[t] = Math.Max(m.P2[t], loss * m.U(0.5, 1.3));
                }
            }
        }

        private static void Cable(SessionData s, Sim m)
        {
            float speed = 1000;
            foreach (int t0 in Schedule(m, 50 * 60, 600))
            {
                if (t0 + 20 >= m.N) break;
                int pre = m.UI(1, 3);
                for (int t = t0; t < t0 + pre; t++) { m.P1[t] = 0.6; m.InErr[t] += m.UI(5, 30); }
                int down = m.UI(2, 7);
                int ds = t0 + pre;
                for (int t = ds; t < ds + down; t++) m.Link[t] = SysSample.LinkDown;
                s.Events.Add(Ev(s, m.Ms(s, ds) + 200, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s)));
                speed = m.R.NextDouble() < 0.35 ? 100f : 1000f;
                s.Events.Add(Ev(s, m.Ms(s, ds + down) + 300, s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, speed)));
                s.Events.Add(Ev(s, m.Ms(s, ds) + 900, "Microsoft-Windows-NetworkProfile", 10001, 4, "Network Disconnected\r\n Name: Home Mesh\r\n Desc: Network\r\n Type: Unmanaged\r\n State: Disconnected\r\n Category: Private", "Microsoft-Windows-NetworkProfile/Operational"));
                for (int t = ds + down; t < m.N; t++) m.Speed[t] = speed;
            }
            for (int t = 0; t < m.N; t++)
                if (m.Link[t] == SysSample.LinkUp && m.R.NextDouble() < 0.004) { m.InErr[t] += m.UI(1, 4); m.P1[t] = Math.Max(m.P1[t], 0.35); }
            for (int i = 0; i < 9; i++)
            {
                long ms = s.StartMs - (long)(m.U(1, 29) * 86400000) + (long)(m.U(5, 9) * 3600000);
                s.Events.Add(Ev(s, ms, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s), historical: true));
                s.Events.Add(Ev(s, ms + 4000, s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, m.R.NextDouble() < 0.4 ? 100 : 1000), historical: true));
            }
        }

        private static void ConfigureProblemNic(SessionData s, Sim m)
        {
            s.Nic.Description = "Intel(R) Ethernet Controller (3) I225-V";
            s.Nic.ServiceName = "e2fnexpress";
            s.Nic.EeeEnabled = true;
            s.Nic.PowerSavingAllowed = true;
            s.Nic.StartSpeedMbps = 2500;
            s.Nic.DriverVersion = "1.0.2.14";
            for (int t = 0; t < m.N; t++) m.Speed[t] = 2500;
        }

        private static void Nic(SessionData s, Sim m)
        {
            int n = 0;
            foreach (int t0 in Schedule(m, 70 * 60, 900))
            {
                if (t0 + 30 >= m.N) break;
                int hang = m.UI(4, 15);
                for (int t = t0; t < t0 + hang; t++) m.P1[t] = 1.0;
                int rs = t0 + hang;
                s.Events.Add(Ev(s, m.Ms(s, rs), "Microsoft-Windows-NDIS", 10400, 3,
                    "The network interface \"" + s.Nic.Description + "\" has begun resetting.  There will be a momentary disruption in network connectivity while the hardware resets. Reason: The network driver detected that its hardware has stopped responding to commands. This network interface has reset " + (++n) + " time(s) since it was last initialized."));
                int down = m.UI(2, 4);
                bool vanish = m.R.NextDouble() < 0.25;
                for (int t = rs; t < rs + down; t++) m.Link[t] = vanish ? SysSample.AdapterMissing : SysSample.LinkDown;
                s.Events.Add(Ev(s, m.Ms(s, rs) + 400, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s)));
                s.Events.Add(Ev(s, m.Ms(s, rs + down) + 200, s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, 2500)));
            }
            for (int i = 0; i < 6; i++)
            {
                long ms = s.StartMs - (long)(m.U(1, 29) * 86400000) + (long)(m.U(5, 9) * 3600000);
                s.Events.Add(Ev(s, ms, "Microsoft-Windows-NDIS", 10400, 3,
                    "The network interface \"" + s.Nic.Description + "\" has begun resetting.  There will be a momentary disruption in network connectivity while the hardware resets. Reason: The network driver detected that its hardware has stopped responding to commands. This network interface has reset 1 time(s) since it was last initialized.", historical: true));
                s.Events.Add(Ev(s, ms + 500, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s), historical: true));
                s.Events.Add(Ev(s, ms + 3500, s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, 2500), historical: true));
            }
        }

        private static void Node(SessionData s, Sim m)
        {
            foreach (int t0 in Schedule(m, 75 * 60, 600))
            {
                int len = m.UI(5, 40);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) m.P1[t] = 1.0;
            }
            foreach (int t0 in Schedule(m, 90 * 60, 600))
            {
                int len = m.UI(2, 8);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) m.D1[t] = m.U(40, 250);
            }
            int rb = Math.Min(m.N - 200, (int)(5.2 * 3600));
            if (rb > 0)
            {
                for (int t = rb; t < rb + 95; t++) m.Link[t] = SysSample.LinkDown;
                s.Events.Add(Ev(s, m.Ms(s, rb) + 300, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s)));
                s.Events.Add(Ev(s, m.Ms(s, rb + 95) + 300, s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, 1000)));
                for (int t = rb + 95; t < rb + 140; t++) m.P2[t] = 1.0; // node still re-joining the mesh after boot
            }
        }

        private static void Router(Sim m)
        {
            int count = Math.Max(1, (int)Math.Round(m.N / 3600.0 / 8));
            for (int i = 0; i < count; i++)
            {
                int t0 = (int)((i + m.U(0.2, 0.8)) * m.N / count);
                int len = m.UI(90, 180);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) m.P2[t] = 1.0;
                for (int t = t0 + len; t < Math.Min(m.N, t0 + len + 20); t++) m.D3[t] = m.U(5, 40); // WAN re-establishing
            }
        }

        private static void IspLine(Sim m)
        {
            foreach (int t0 in Schedule(m, 50 * 60, 300))
            {
                int len = m.UI(3, 30);
                double loss = m.R.NextDouble() < 0.4 ? 1.0 : m.U(0.3, 0.9);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) { m.P3[t] = loss; m.D3[t] = m.U(20, 300); }
            }
        }

        private static void IspCongestion(Sim m)
        {
            foreach (int t0 in Schedule(m, 6 * 3600, 60, t => { double h = m.HourAt(t); return h >= 18.5 && h < 23 ? 300 : 6 * 3600; }))
            {
                int len = m.UI(5, 60);
                double level = m.U(30, 150);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) { level = Math.Max(25, level + m.U(-20, 20)); m.D4[t] = level; m.P4[t] = m.U(0, 0.15); }
            }
        }

        /// <summary>Downloads at full speed; the mesh node and everything past it get slow only while they run.</summary>
        private static void LanLoad(Sim m)
        {
            int n = Math.Max(2, (int)Math.Round(m.N / 3600.0 * 4 / 24));
            for (int i = 0; i < n; i++)
            {
                int t0 = (int)((i + m.U(0.1, 0.6)) * m.N / n);
                int len = m.UI(600, 1800);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++)
                {
                    m.Rx[t] = (float)m.U(700, 900);
                    m.D1[t] = Math.Max(m.D1[t], m.U(40, 160));
                    m.P1[t] = Math.Max(m.P1[t], 0.01);
                }
            }
        }

        private static void Bufferbloat(Sim m)
        {
            int uploads = Math.Max(1, (int)Math.Round(m.N / 3600.0 * 5 / 24));
            for (int i = 0; i < uploads; i++)
            {
                int t0 = (int)((i + m.U(0.1, 0.7)) * m.N / uploads);
                int len = m.UI(240, 1200);
                double lat = m.U(80, 250);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++)
                {
                    m.Tx[t] = (float)m.U(36, 40);
                    m.Rx[t] = Math.Max(m.Rx[t], (float)m.U(1, 3));
                    lat = Math.Max(60, Math.Min(450, lat + m.U(-40, 40)));
                    m.D3[t] = lat;
                    m.P3[t] = 0.02;
                }
            }
            int downloads = Math.Max(1, uploads / 2);
            for (int i = 0; i < downloads; i++)
            {
                int t0 = (int)((i + m.U(0.75, 0.95)) * m.N / downloads);
                int len = m.UI(120, 300);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) { m.Rx[t] = (float)m.U(500, 900); m.D3[t] = Math.Max(m.D3[t], m.U(30, 80)); }
            }
        }

        private static void LocalSoftware(SessionData s, Sim m)
        {
            int period = 600;
            for (int t0 = 437; t0 < m.N; t0 += period + m.UI(-3, 3))
            {
                int len = m.UI(2, 6);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) { m.D0[t] = m.U(40, 300); m.Cpu[t] = (float)m.U(95, 100); }
                var p = new ProcSnapshot { TimeMs = m.Ms(s, t0) + 1500, Reason = "Latency spike" };
                p.Top.Add(new KeyValuePair<string, float>("VendorUpdateService", (float)m.U(70, 92)));
                p.Top.Add(new KeyValuePair<string, float>("MsMpEng", (float)m.U(5, 25)));
                p.Top.Add(new KeyValuePair<string, float>("chrome", (float)m.U(1, 8)));
                s.Procs.Add(p);
            }
        }

        private static void Sleep(SessionData s, Sim m)
        {
            for (int i = 0; i < 3; i++)
            {
                int t0 = (int)((i + 0.4) * m.N / 3.2);
                int len = m.UI(3600, 7200);
                if (t0 + len + 20 >= m.N) continue;
                for (int t = t0; t < t0 + len; t++) m.Skip[t] = true;
                s.Events.Add(Ev(s, m.Ms(s, t0) - 2000, "Microsoft-Windows-Kernel-Power", 42, 4, "The system is entering sleep.\r\n\r\nSleep Reason: Application API"));
                s.Events.Add(Ev(s, m.Ms(s, t0) - 1500, s.Nic.ServiceName, 27, 3, NicLinkDownMsg(s)));
                s.Events.Add(Ev(s, m.Ms(s, t0 + len) + 500, "Microsoft-Windows-Kernel-Power", 107, 4, "The system has resumed from sleep."));
                int down = m.UI(4, 9);
                for (int t = t0 + len; t < t0 + len + down; t++) m.Link[t] = SysSample.LinkDown;
                s.Events.Add(Ev(s, m.Ms(s, t0 + len + down), s.Nic.ServiceName, 32, 4, NicLinkUpMsg(s, 1000)));
            }
        }

        private static void HeavyUser(Sim m)
        {
            for (int i = 0; i < 8; i++)
            {
                int t0 = (int)((i + m.U(0.1, 0.6)) * m.N / 8);
                int len = m.UI(300, 1500);
                bool up = m.R.NextDouble() < 0.5;
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) { if (up) m.Tx[t] = (float)m.U(36, 40); else m.Rx[t] = (float)m.U(600, 900); m.D3[t] = m.U(0, 4); }
            }
        }

        private static void Periodic(Sim m)
        {
            for (int t0 = 61; t0 < m.N; t0 += 120 + m.UI(-1, 1))
            {
                int len = m.UI(1, 3);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) { m.D2[t] = m.U(40, 150); m.P2[t] = 0.1; }
            }
        }

        private static void Dns(SessionData s, Sim m)
        {
            foreach (int t0 in Schedule(m, 40 * 60, 300))
            {
                int len = m.UI(10, 30);
                for (int t = t0; t < Math.Min(m.N, t0 + len); t++) m.DnsSysFail[t] = true;
                s.Events.Add(Ev(s, m.Ms(s, t0) + 3000, "Microsoft-Windows-DNS-Client", 1014, 3, "Name resolution for the name www.youtube.com timed out after none of the configured DNS servers responded."));
            }
        }

        // ------------------------------------------------------------------ render to measurements
        private static void Render(SessionData s, Sim m)
        {
            var R = m.R;
            int K = s.Targets.Count;
            double[] inetBase = { 9.0, 11.5, 14.0 };
            int inetIdx;
            for (int t = 0; t < m.N; t++)
            {
                if (m.Skip[t]) continue;
                var rtt = new float[K];
                bool linkOk = m.Link[t] == SysSample.LinkUp;
                // packet survives each segment independently (per probe)
                inetIdx = 0;
                double node = 0.4 + m.Exp(0.15);
                double gwWifi = 3.5 + m.Exp(1.2) + m.Exp(1.2) + (R.NextDouble() < 0.015 ? m.U(5, 18) : 0);
                double isp = 2.0 + m.Exp(0.4);
                for (int k = 0; k < K; k++)
                {
                    var role = s.Targets[k].Role;
                    if (role == TargetRole.Loopback)
                    {
                        rtt[k] = (float)Math.Round((R.NextDouble() < 0.02 ? 1 : 0) + m.D0[t]);
                        continue;
                    }
                    if (!linkOk) { rtt[k] = -1; continue; }
                    double v = m.D0[t] + node + m.D1[t];
                    bool lost = R.NextDouble() < m.P1[t];
                    if (role != TargetRole.MeshNode)
                    {
                        double seg2 = s.Topology.Connection == ConnectionType.EthernetToRouter ? 0.3 : gwWifi;
                        v += seg2 + m.D2[t];
                        lost |= R.NextDouble() < m.P2[t];
                    }
                    if (role == TargetRole.IspHop || role == TargetRole.Internet)
                    {
                        v += isp + m.D3[t];
                        lost |= R.NextDouble() < m.P3[t];
                    }
                    if (role == TargetRole.Internet)
                    {
                        v += inetBase[Math.Min(inetIdx, 2)] + m.Exp(0.8) + m.D4[t];
                        inetIdx++;
                        lost |= R.NextDouble() < m.P4[t];
                        if (R.NextDouble() < 0.0025) v += m.U(30, 150);
                        lost |= R.NextDouble() < 0.0008;
                    }
                    if (role == TargetRole.Gateway)
                    {
                        if (R.NextDouble() < m.GwOwnSpike) v += m.U(15, 60);
                        lost |= R.NextDouble() < m.GwOwnLoss;
                    }
                    if (role == TargetRole.IspHop)
                    {
                        if (R.NextDouble() < m.IspOwnSpike) v += m.U(10, 120);
                        lost |= R.NextDouble() < m.IspOwnLoss;
                    }
                    if (v > s.TimeoutMs) lost = true;
                    rtt[k] = lost ? -1f : (float)Math.Round(v);
                }
                var sys = new SysSample
                {
                    Link = m.Link[t],
                    LinkMbps = m.Link[t] == SysSample.LinkUp ? m.Speed[t] : 0,
                    RxMbps = linkOk ? m.Rx[t] : 0,
                    TxMbps = linkOk ? m.Tx[t] : 0,
                    InErrors = m.InErr[t],
                    Cpu = m.Cpu[t]
                };
                s.AddTick(s.StartMs + t * 1000L, rtt, sys);

                if (t % 5 == 2)
                {
                    // DNS query + answer are real packets crossing the same segments (router DNS forwards upstream on a cache miss)
                    Func<int, bool> through = upTo =>
                    {
                        if (!linkOk) return false;
                        for (int rep = 0; rep < 2; rep++) // query and reply
                        {
                            if (R.NextDouble() < m.P1[t]) return false;
                            if (upTo >= 2 && R.NextDouble() < m.P2[t]) return false;
                            if (upTo >= 3 && R.NextDouble() < m.P3[t]) return false;
                            if (upTo >= 4 && R.NextDouble() < m.P4[t]) return false;
                        }
                        return true;
                    };
                    bool miss = R.NextDouble() < 0.3;
                    double pathGw = node + m.D0[t] + m.D1[t] + gwWifi + m.D2[t];
                    float sysMs = (!through(miss ? 4 : 2) || m.DnsSysFail[t]) ? -1 : (float)Math.Round(pathGw + 1 + (miss ? isp + m.D3[t] + 12 + m.D4[t] : 0));
                    float pubMs = !through(4) ? -1 : (float)Math.Round(pathGw + isp + m.D3[t] + 10 + m.D4[t]);
                    if (sysMs > 2000) sysMs = -1; if (pubMs > 2000) pubMs = -1;
                    s.Dns.Add(new DnsSample { TimeMs = s.StartMs + t * 1000L + 300, SystemMs = sysMs, PublicMs = pubMs });
                }
            }
            foreach (var e in m.Events) s.Events.Add(e);
            foreach (var p in m.Procs) s.Procs.Add(p);
            s.Events.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        }
    }
}
