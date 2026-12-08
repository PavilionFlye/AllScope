using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using DropScope.Core;
using Microsoft.Win32;

namespace DropScope.Platform
{
    /// <summary>Finds the active adapter, gateway, DNS server, ISP hops and LAN devices (Windows).</summary>
    public static class NetDiscovery
    {
        public sealed class AdapterChoice
        {
            public NetworkInterface Nic;
            public string Id { get { return Nic.Id; } }
            public bool IsDefaultRoute;
            public IPAddress Gateway;
            public IPAddress LocalIp;
            public override string ToString()
            {
                string sp = Nic.Speed > 0 ? (Nic.Speed >= 1000000000 ? (Nic.Speed / 1e9).ToString("0.#") + " Gbps" : (Nic.Speed / 1e6).ToString("0") + " Mbps") : "";
                return Nic.Name + " - " + Nic.Description + (sp.Length > 0 ? " (" + sp + ")" : "") + (IsDefaultRoute ? "  [internet]" : "");
            }
        }

        public static List<AdapterChoice> Adapters()
        {
            var list = new List<AdapterChoice>();
            int best = NativeMethods.BestInterfaceIndex(IPAddress.Parse("1.1.1.1"));
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties p;
                try { p = ni.GetIPProperties(); } catch { continue; }
                var ip4 = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ip4 == null) continue;
                int idx = -1;
                try { idx = p.GetIPv4Properties().Index; } catch { }
                var gw = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                list.Add(new AdapterChoice { Nic = ni, Gateway = gw, LocalIp = ip4.Address, IsDefaultRoute = idx == best && best >= 0 });
            }
            return list.OrderByDescending(a => a.IsDefaultRoute).ThenByDescending(a => a.Gateway != null)
                       .ThenByDescending(a => a.Nic.OperationalStatus == OperationalStatus.Up).ToList();
        }

        public static NetworkInterface FindById(string id)
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) if (ni.Id == id) return ni;
            return null;
        }

        public static string FirstDnsServer(NetworkInterface ni)
        {
            try
            {
                var d = ni.GetIPProperties().DnsAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                return d != null ? d.ToString() : "";
            }
            catch { return ""; }
        }

        public static IPAddress Gateway(NetworkInterface ni)
        {
            try
            {
                return ni.GetIPProperties().GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- adapter facts from the registry
        private const string NetClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        private static readonly string[] EeeKeys = { "*EEE", "EEE", "EEELinkAdvertisement", "EnableEEE", "AdvancedEEE", "EnableGreenEthernet", "GreenEthernet", "*GreenEthernet", "EEEPlus", "GigaLite", "PowerSavingMode" };
        private static readonly string[] InterestingAdv = { "*SpeedDuplex", "*FlowControl", "*InterruptModeration", "*JumboPacket", "*LsoV2IPv4", "*WakeOnMagicPacket", "EnablePME", "ULPMode", "AutoPowerSaveModeEnabled", "*SelectiveSuspend", "WaitAutoNegComplete", "LinkNegotiationProcess" };

        public static NicInfo ReadNicInfo(NetworkInterface ni)
        {
            var info = new NicInfo
            {
                Id = ni.Id,
                Name = ni.Name,
                Description = ni.Description,
                IsWireless = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                StartSpeedMbps = ni.Speed > 0 && ni.Speed < 1e12 ? ni.Speed / 1e6 : 0
            };
            try { info.Mac = BitConverter.ToString(ni.GetPhysicalAddress().GetAddressBytes()); } catch { }
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(NetClass))
                {
                    if (cls == null) return info;
                    foreach (var sub in cls.GetSubKeyNames())
                    {
                        if (sub.Length != 4) continue;
                        RegistryKey k = null;
                        try { k = cls.OpenSubKey(sub); } catch { continue; }
                        if (k == null) continue;
                        using (k)
                        {
                            if (!string.Equals(k.GetValue("NetCfgInstanceId") as string, ni.Id, StringComparison.OrdinalIgnoreCase)) continue;
                            info.DriverProvider = k.GetValue("ProviderName") as string ?? "";
                            info.DriverVersion = k.GetValue("DriverVersion") as string ?? "";
                            info.DriverDate = k.GetValue("DriverDate") as string ?? "";
                            string desc = k.GetValue("DriverDesc") as string;
                            if (!string.IsNullOrEmpty(desc)) info.Description = desc;
                            try { using (var ndi = k.OpenSubKey("Ndi")) info.ServiceName = ndi?.GetValue("Service") as string ?? ""; } catch { }
                            bool anyEee = false, eeeOn = false;
                            foreach (var name in EeeKeys)
                            {
                                var v = k.GetValue(name);
                                if (v == null)
                                {
                                    // a setting the driver offers but nobody has changed yet only exists as Ndi\Params\<name>, with its default
                                    try { using (var p = k.OpenSubKey("Ndi\\Params\\" + name)) if (p != null) v = p.GetValue("default"); } catch { }
                                }
                                if (v == null) continue;
                                string sv = Convert.ToString(v);
                                info.AdvancedSettings[name] = sv;
                                anyEee = true;
                                int iv;
                                if (int.TryParse(sv, out iv) && iv != 0) eeeOn = true;
                            }
                            if (anyEee) info.EeeEnabled = eeeOn;
                            info.EeeAvailable = anyEee;
                            foreach (var name in InterestingAdv)
                            {
                                var v = k.GetValue(name);
                                if (v != null) info.AdvancedSettings[name] = Convert.ToString(v);
                            }
                            if (info.AdvancedSettings.ContainsKey("*SpeedDuplex")) info.SpeedDuplexSetting = SpeedDuplexText(info.AdvancedSettings["*SpeedDuplex"]);
                            // Windows 11 NetAdapterCx drivers (e.g. Intel I225 2.x) use *IdleRestriction instead of PnPCapabilities:
                            // 0 = no restriction (may idle power down), 1 = only idle when the user isn't present.
                            var idle = k.GetValue("*IdleRestriction");
                            if (idle != null)
                            {
                                string iv = Convert.ToString(idle);
                                info.AdvancedSettings["*IdleRestriction"] = iv;
                                info.PowerSavingAllowed = iv == "0";
                                break;
                            }
                            var pnp = k.GetValue("PnPCapabilities");
                            if (pnp != null)
                            {
                                int pv = Convert.ToInt32(pnp);
                                info.PowerSavingAllowed = (pv & 0x10) == 0 && (pv & 0x08) == 0 ? true : false;
                                info.AdvancedSettings["PnPCapabilities"] = pv.ToString();
                            }
                            else if (!info.IsWireless) info.PowerSavingAllowed = true; // Windows default: allowed
                            break;
                        }
                    }
                }
            }
            catch { /* registry not readable: leave unknown */ }
            return info;
        }

        private static string SpeedDuplexText(string v)
        {
            switch (v)
            {
                case "0": return "Auto negotiation";
                case "1": return "10 Mbps half";
                case "2": return "10 Mbps full";
                case "3": return "100 Mbps half";
                case "4": return "100 Mbps full";
                case "5": return "1 Gbps half";
                case "6": return "1 Gbps full";
                case "7": return "10 Gbps full";
                case "8": return "20 Gbps full";
                case "9": return "40 Gbps full";
                case "10": return "100 Gbps full";
                default: return "setting " + v;
            }
        }

        // ---------------------------------------------------------------- traceroute
        public sealed class Hop
        {
            public int Ttl;
            public IPAddress Address;
            public long RttMs = -1;
            public override string ToString() { return Ttl + ": " + (Address != null ? Address.ToString() : "*") + (RttMs >= 0 ? " (" + RttMs + " ms)" : ""); }
        }

        public static List<Hop> Traceroute(IPAddress dest, int maxHops = 12, int timeoutMs = 1000)
        {
            var hops = new List<Hop>();
            var buf = new byte[32];
            for (int ttl = 1; ttl <= maxHops; ttl++)
            {
                var hop = new Hop { Ttl = ttl };
                for (int attempt = 0; attempt < 3 && hop.Address == null; attempt++)
                {
                    try
                    {
                        using (var p = new Ping())
                        {
                            var sw = Stopwatch.StartNew();
                            var reply = p.Send(dest, timeoutMs, buf, new PingOptions(ttl, true));
                            if (reply != null && (reply.Status == IPStatus.TtlExpired || reply.Status == IPStatus.Success) && reply.Address != null && !reply.Address.Equals(IPAddress.Any))
                            {
                                hop.Address = reply.Address;
                                hop.RttMs = sw.ElapsedMilliseconds;
                                if (reply.Status == IPStatus.Success) { hops.Add(hop); return hops; }
                            }
                        }
                    }
                    catch { }
                }
                hops.Add(hop);
            }
            return hops;
        }

        /// <summary>
        /// Whether <paramref name="dest"/> answers pings (a few tries). Some game servers, Riot's included, never do.
        /// </summary>
        public static async Task<bool> AnswersPings(IPAddress dest, int tries = 3, int timeoutMs = 1000)
        {
            for (int i = 0; i < tries; i++)
            {
                try
                {
                    using (var p = new Ping())
                    {
                        var r = await p.SendPingAsync(dest, timeoutMs, new byte[32]).ConfigureAwait(false);
                        if (r.Status == IPStatus.Success) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// The route to <paramref name="dest"/>, every hop probed at once (so it takes a second or two, not one second per
        /// silent hop). Hops that didn't answer have a null Address.
        /// </summary>
        public static async Task<List<Hop>> QuickRoute(IPAddress dest, int maxHops = 24, int timeoutMs = 1200)
        {
            var hops = Enumerable.Range(1, maxHops).Select(t => new Hop { Ttl = t }).ToList();
            for (int round = 0; round < 2; round++)
            {
                var tasks = hops.Where(h => h.Address == null).Select(async h =>
                {
                    try
                    {
                        using (var p = new Ping())
                        {
                            var sw = Stopwatch.StartNew();
                            var r = await p.SendPingAsync(dest, timeoutMs, new byte[32], new PingOptions(h.Ttl, true)).ConfigureAwait(false);
                            if ((r.Status == IPStatus.TtlExpired || r.Status == IPStatus.Success) && r.Address != null && !r.Address.Equals(IPAddress.Any))
                            { h.Address = r.Address; h.RttMs = r.Status == IPStatus.Success ? r.RoundtripTime : sw.ElapsedMilliseconds; }
                        }
                    }
                    catch { }
                }).ToList();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            int reached = hops.FindIndex(h => dest.Equals(h.Address));
            if (reached >= 0) hops.RemoveRange(reached + 1, hops.Count - reached - 1);
            return hops;
        }

        /// <summary>
        /// For a server that ignores pings: the last hop on the way to it that answers, if it's out on the internet
        /// (not this network or the provider's first hops) and close behind the silent stretch. Null if there's no good one.
        /// </summary>
        public static Hop StandIn(List<Hop> route)
        {
            if (route == null) return null;
            var last = route.LastOrDefault(h => h.Address != null && !IsPrivate(h.Address) && !IsCgnat(h.Address));
            if (last == null) return null;
            int answered = route.Count(h => h.Address != null && !IsPrivate(h.Address) && !IsCgnat(h.Address));
            return answered >= 3 ? last : null;   // at least a few public hops: it's well past your provider
        }

        public static bool IsPrivate(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }

        public static bool IsCgnat(IPAddress a)
        {
            if (a == null) return false;
            var b = a.GetAddressBytes();
            return b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        /// <summary>Default targets: loopback, gateway, the first 1-2 responsive hops after the gateway, three public anycast resolvers.</summary>
        public static List<TargetInfo> SuggestTargets(IPAddress gateway, List<Hop> hops, string existingNodeIp)
        {
            var list = new List<TargetInfo>();
            list.Add(new TargetInfo("lo", TargetRole.Loopback, "This PC (loopback)", "127.0.0.1"));
            if (!string.IsNullOrWhiteSpace(existingNodeIp)) list.Add(new TargetInfo("node", TargetRole.MeshNode, "Mesh node", existingNodeIp.Trim()));
            if (gateway != null) list.Add(new TargetInfo("gw", TargetRole.Gateway, "Main router", gateway.ToString()));
            int added = 0;
            bool pastGateway = gateway == null;
            foreach (var h in hops ?? new List<Hop>())
            {
                if (h.Address == null) continue;
                if (!pastGateway)
                {
                    if (h.Address.Equals(gateway)) { pastGateway = true; continue; }
                    if (IsPrivate(h.Address) && h.Ttl == 1) { pastGateway = true; continue; }
                }
                if (h.Address.Equals(gateway)) continue;
                string label = added == 0 ? "ISP first hop" : "ISP 2nd hop";
                if (IsPrivate(h.Address)) label = added == 0 ? "Upstream router (private IP - double NAT or ISP gear)" : "ISP hop (private IP)";
                else if (IsCgnat(h.Address)) label = added == 0 ? "ISP first hop (CGNAT)" : "ISP 2nd hop (CGNAT)";
                list.Add(new TargetInfo("isp" + (added + 1), TargetRole.IspHop, label, h.Address.ToString()));
                if (++added >= 2) break;
            }
            list.Add(new TargetInfo("cf", TargetRole.Internet, "Cloudflare", "1.1.1.1"));
            list.Add(new TargetInfo("goog", TargetRole.Internet, "Google DNS", "8.8.8.8"));
            list.Add(new TargetInfo("q9", TargetRole.Internet, "Quad9", "9.9.9.9"));
            return list;
        }

        // ---------------------------------------------------------------- LAN devices (mesh node finder)
        public sealed class LanDevice
        {
            public IPAddress Address;
            public string Mac = "";
            public bool SameVendorAsRouter;
            public bool IsGateway;
            public double MedianMs = -1;
            public int Replies;
            public bool Likely;
        }

        /// <summary>Pings every address in the adapter's /24 once (fills the ARP table), then reads the ARP table.</summary>
        public static async Task<List<LanDevice>> ScanLan(AdapterChoice ad, bool sweep, Action<string> progress)
        {
            var gw = ad.Gateway;
            if (sweep && ad.LocalIp != null)
            {
                var b = ad.LocalIp.GetAddressBytes();
                progress?.Invoke("Waking up devices on " + b[0] + "." + b[1] + "." + b[2] + ".0/24 ...");
                var tasks = new List<Task>();
                var sem = new System.Threading.SemaphoreSlim(48);
                for (int i = 1; i < 255; i++)
                {
                    var ip = new IPAddress(new byte[] { b[0], b[1], b[2], (byte)i });
                    await sem.WaitAsync();
                    tasks.Add(Task.Run(async () =>
                    {
                        try { using (var p = new Ping()) await p.SendPingAsync(ip, 400); } catch { }
                        finally { sem.Release(); }
                    }));
                }
                await Task.WhenAll(tasks);
            }
            progress?.Invoke("Reading the neighbor (ARP) table ...");
            int ifIndex = -1;
            try { ifIndex = ad.Nic.GetIPProperties().GetIPv4Properties().Index; } catch { }
            var arp = NativeMethods.ArpTable().Where(e => (ifIndex < 0 || e.IfIndex == ifIndex) && IsPrivate(e.Address)).ToList();
            var gwEntry = arp.FirstOrDefault(e => gw != null && e.Address.Equals(gw));
            string gwOui = gwEntry != null && gwEntry.Mac.Length >= 8 ? gwEntry.Mac.Substring(0, 8) : null;
            var devs = new List<LanDevice>();
            foreach (var e in arp)
            {
                var last = e.Address.GetAddressBytes()[3];
                if (last == 255 || last == 0 || e.Mac == "FF-FF-FF-FF-FF-FF" || e.Mac.StartsWith("01-00-5E")) continue;
                if (ad.LocalIp != null && e.Address.Equals(ad.LocalIp)) continue;
                devs.Add(new LanDevice
                {
                    Address = e.Address, Mac = e.Mac, IsGateway = gw != null && e.Address.Equals(gw),
                    SameVendorAsRouter = gwOui != null && e.Mac.StartsWith(gwOui, StringComparison.OrdinalIgnoreCase)
                });
            }
            progress?.Invoke("Measuring response time of " + devs.Count + " devices ...");
            await Task.WhenAll(devs.Select(async d =>
            {
                var rtts = new List<long>();
                for (int i = 0; i < 6; i++)
                {
                    try
                    {
                        using (var p = new Ping())
                        {
                            var rep = await p.SendPingAsync(d.Address, 800);
                            if (rep.Status == IPStatus.Success) rtts.Add(rep.RoundtripTime);
                        }
                    }
                    catch { }
                    await Task.Delay(150);
                }
                d.Replies = rtts.Count;
                if (rtts.Count > 0) { rtts.Sort(); d.MedianMs = rtts[rtts.Count / 2]; }
            }));
            // The node your PC is cabled into is one wired hop away: faster than the router (which is behind the backhaul).
            var gwDev = devs.FirstOrDefault(d => d.IsGateway);
            double gwMs = gwDev != null && gwDev.MedianMs >= 0 ? gwDev.MedianMs : double.MaxValue;
            var cands = devs.Where(d => !d.IsGateway && d.Replies >= 3 && d.MedianMs >= 0 && d.MedianMs < gwMs).ToList();
            var pick = cands.OrderByDescending(d => d.SameVendorAsRouter).ThenBy(d => d.MedianMs).FirstOrDefault();
            if (pick != null && (pick.SameVendorAsRouter || pick.MedianMs <= 1)) pick.Likely = true;
            return devs.OrderByDescending(d => d.Likely).ThenByDescending(d => d.SameVendorAsRouter).ThenBy(d => d.MedianMs < 0 ? 9999 : d.MedianMs).ToList();
        }

        public static List<string> DetectKnownSoftware()
        {
            var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string n;
                    try { n = p.ProcessName; } catch { continue; } finally { p.Dispose(); }
                    foreach (var pat in EventClassifier.KnownSoftwarePatterns)
                        if (n.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) { found.Add(n); break; }
                }
            }
            catch { }
            return found.ToList();
        }

        public static IPAddress Resolve(string hostOrIp)
        {
            IPAddress a;
            if (IPAddress.TryParse(hostOrIp, out a)) return a;
            try { return Dns.GetHostAddresses(hostOrIp).FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork); }
            catch { return null; }
        }
    }
}
