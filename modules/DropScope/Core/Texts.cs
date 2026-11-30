using System;
using System.Collections.Generic;

namespace DropScope.Core
{
    /// <summary>Plain-English names and advice, adjusted to the user's network layout.</summary>
    public static class Texts
    {
        public static string NodeWord(Topology t)
        {
            switch (t.Connection)
            {
                case ConnectionType.EthernetViaSwitch: return "switch";
                case ConnectionType.EthernetViaMesh: return "mesh node";
                default: return "first device";
            }
        }

        public static string BackhaulWord(Topology t)
        {
            switch (t.Backhaul)
            {
                case BackhaulType.Wireless: return "wireless backhaul";
                case BackhaulType.WiredEthernet: return "wired backhaul";
                case BackhaulType.MocaOrPowerline: return "MoCA/powerline backhaul";
                default: return t.Connection == ConnectionType.EthernetViaSwitch ? "switch-to-router cable" : "backhaul";
            }
        }

        public static string IspLineWord(Topology t)
        {
            switch (t.Isp)
            {
                case IspType.Fiber: return "ONT / fiber line / ISP access";
                case IspType.Cable: return "cable modem / coax / ISP node";
                case IspType.Dsl: return "DSL modem / phone line";
                case IspType.FixedWireless: return "5G / fixed-wireless receiver and tower";
                case IspType.Satellite: return "satellite dish / link";
                default: return "modem / line / ISP access";
            }
        }

        public static string LayerName(FaultLayer L, Topology t, bool hasNode, bool hasIsp)
        {
            bool wifi = t.Connection == ConnectionType.WiFi;
            switch (L)
            {
                case FaultLayer.LocalStall: return "This PC itself (system / driver stall)";
                case FaultLayer.LinkDown: return wifi ? "PC's Wi-Fi link dropped" : "PC's Ethernet link dropped";
                case FaultLayer.PcSegment: return "PC → " + NodeWord(t) + " (adapter, cable, " + NodeWord(t) + ")";
                case FaultLayer.GatewaySegment:
                    if (wifi) return "PC Wi-Fi → router";
                    if (hasNode) return Cap(NodeWord(t)) + " → main router (" + BackhaulWord(t) + " / router)";
                    if (t.Connection == ConnectionType.EthernetToRouter) return "PC → router (adapter, cable, router)";
                    return "PC → main router (anything on your LAN; add the " + NodeWord(t) + " IP to split this)";
                case FaultLayer.IspSegment: return "Router → ISP first hop (router WAN, " + IspLineWord(t) + ")";
                case FaultLayer.Upstream: return hasIsp ? "Beyond the ISP's first hop (ISP network / internet)" : "Beyond your router (ISP line + ISP network)";
                case FaultLayer.DnsOnly: return "DNS lookups only (connection itself was fine)";
                case FaultLayer.NonPropagating: return "One-hop blips that didn't affect traffic (ignored)";
                default: return "None";
            }
        }

        public static string CulpritName(Culprit c, Topology t)
        {
            switch (c)
            {
                case Culprit.LocalSoftware: return "Something on this PC (software, driver or power setting stalling the system)";
                case Culprit.NicDriver: return "This PC's network adapter or its driver";
                case Culprit.EthernetCable: return "The Ethernet cable (or the port it plugs into)";
                case Culprit.FirstDevice:
                    return t.Connection == ConnectionType.EthernetViaSwitch ? "The switch / wall jack between your PC and the router" : "The mesh node your PC plugs into";
                case Culprit.Backhaul:
                    switch (t.Backhaul)
                    {
                        case BackhaulType.Wireless: return "The mesh wireless backhaul (node ↔ main router radio link)";
                        case BackhaulType.WiredEthernet: return "The wired backhaul (cable/ports between the mesh node and router)";
                        case BackhaulType.MocaOrPowerline: return "The MoCA/powerline backhaul link";
                        default: return "The link between the " + NodeWord(t) + " and the router";
                    }
                case Culprit.MainRouter: return "The main router";
                case Culprit.LanPathUnknown: return "Something between your PC and the main router (add the " + NodeWord(t) + " IP to pinpoint it)";
                case Culprit.PcWifi: return "This PC's Wi-Fi connection (signal / interference)";
                case Culprit.IspLine: return "Your ISP line (" + IspLineWord(t) + ")";
                case Culprit.IspUpstream: return "Your ISP's network (congestion / routing beyond your line)";
                case Culprit.Bufferbloat: return "Bandwidth saturation / bufferbloat (your connection's queue filling up)";
                case Culprit.Dns: return "Your DNS server (name lookups failing while the connection works)";
                default: return c.ToString();
            }
        }

        public static string ShortCulpritName(Culprit c, Topology t)
        {
            switch (c)
            {
                case Culprit.LocalSoftware: return "This PC (software/driver)";
                case Culprit.NicDriver: return "Network adapter / driver";
                case Culprit.EthernetCable: return "Ethernet cable / port";
                case Culprit.FirstDevice: return t.Connection == ConnectionType.EthernetViaSwitch ? "Switch / wall jack" : "Your mesh node";
                case Culprit.Backhaul: return t.Backhaul == BackhaulType.Wireless ? "Mesh wireless backhaul" : "Backhaul link";
                case Culprit.MainRouter: return "Main router";
                case Culprit.LanPathUnknown: return "LAN path (unsplit)";
                case Culprit.PcWifi: return "PC Wi-Fi";
                case Culprit.IspLine: return "ISP line / ONT";
                case Culprit.IspUpstream: return "ISP network";
                case Culprit.Bufferbloat: return "Bufferbloat";
                case Culprit.Dns: return "DNS";
                default: return c.ToString();
            }
        }

        public static List<string> Steps(Culprit c, Topology t, AnalysisResult r)
        {
            var s = new List<string>();
            string node = NodeWord(t);
            switch (c)
            {
                case Culprit.EthernetCable:
                    s.Add("Swap the cable between the PC and the " + node + " for a known-good Cat5e/Cat6 cable (don't reuse a flat or very long cable for the test).");
                    s.Add("Try a different port on the " + node + ". If the problem follows the port, it's the port, not the cable.");
                    s.Add("Check Settings > Network > Ethernet: link speed should hold at 1 Gbps (or 2.5 Gbps). Dropping to 100 Mbps is the classic sign of a damaged pair or bad crimp.");
                    s.Add("Keep AllScope's connection monitoring running for a day after the swap and compare: link drops and receive errors should go to zero.");
                    break;
                case Culprit.NicDriver:
                    s.Add("Install the latest driver straight from the chipset vendor (Intel/Realtek), not Windows Update or an old motherboard CD.");
                    if (r == null || (r.Session.Nic.EeeAvailable != false && r.Session.Nic.EeeEnabled != false))
                        s.Add("Device Manager > your adapter > Advanced: set Energy Efficient Ethernet / Green Ethernet / Advanced EEE to Disabled.");
                    s.Add("Device Manager > Power Management: untick \"Allow the computer to turn off this device to save power\".");
                    if (r != null && Is25G(r.Session.Nic.Description))
                        s.Add("If drops continue, set Speed & Duplex to 1.0 Gbps Full Duplex as a test (works around many 2.5GbE controller bugs).");
                    s.Add("Definitive A/B test: a cheap USB 3.0 gigabit adapter on the same cable. If the problem disappears, it's the onboard adapter/driver.");
                    break;
                case Culprit.FirstDevice:
                    if (t.Connection == ConnectionType.EthernetViaMesh && t.Backhaul == BackhaulType.Wireless)
                    {
                        s.Add("Open the mesh app and look at this node: its backhaul signal to the router (or to the node it connects through) and, if the app shows it, its uptime or event log. A 'fair'/'weak' backhaul, or the node re-joining at the times in AllScope's incident list, confirms it's the radio link.");
                        s.Add("Restart the node, and update the mesh firmware in the app. Make sure the node isn't hot, boxed in or on a loose power strip.");
                        s.Add("Swap test: trade this node with another unit in the house for a day. If the drops follow the unit to its new spot, the unit is faulty (replace it). If they stay at your desk, it's the backhaul at this spot.");
                        s.Add("Give it a stronger backhaul: move the node closer to the router, or to a spot with fewer floors/walls in the way (it may connect through another node; a big gap between nodes weakens every hop). If the app allows, avoid DFS channels and turn off automatic channel optimisation.");
                        s.Add("Most reliable fix: a wired backhaul. An Ethernet run, MoCA adapters over the coax already in the walls, or powerline as a last resort. A wired node stops having radio dropouts altogether.");
                        s.Add("Rule out this PC once: run a laptop on the same node with AllScope at the same time, or use a second network adapter in this PC for a day. If the other one drops at the same moments, it's the node, not the PC.");
                    }
                    else
                    {
                        s.Add("Plug the PC into a different port on the " + node + " and restart the " + node + ".");
                        s.Add("Update the " + (t.Connection == ConnectionType.EthernetViaMesh ? "mesh system's firmware in its app" : node + "'s firmware if it has any") + ", and check its power supply (no loose power strip).");
                        s.Add("A/B test: plug a laptop into another port on the same " + node + " and run AllScope there at the same time. If both see drops together, it's the " + node + ", not your PC.");
                        s.Add("Swap this " + node + " for another one (or move the PC's cable to a different " + node + ") and see whether the problem follows the hardware.");
                    }
                    break;
                case Culprit.Backhaul:
                    if (t.Backhaul == BackhaulType.Wireless)
                    {
                        s.Add("In the mesh app, check this node's backhaul/connection quality to the main router. Weak or 'fair' links spike under interference.");
                        s.Add("Move the node closer to the main router (or reduce walls/floors between them), ideally with line of sight; even 2–3 m can matter.");
                        s.Add("Avoid DFS channels / auto-channel hopping for the backhaul if your system allows it (radar-detection channel changes cause multi-second stalls).");
                        s.Add("Best fix: wired backhaul — an Ethernet run, MoCA (coax) or as a last resort powerline between node and router.");
                        s.Add("Proof test: run a long cable from the PC straight to the main router for a few hours. If spikes vanish, the backhaul is confirmed.");
                    }
                    else
                    {
                        s.Add("Check/replace the cable or adapter pair carrying the backhaul; for powerline/MoCA, plug adapters directly into wall outlets (no power strips).");
                        s.Add("Check the backhaul link speed in the mesh app; renegotiation to 100 Mbps points to the cable.");
                    }
                    if (r != null && r.Periodic.Exists(p => p.Layer == FaultLayer.GatewaySegment))
                        s.Add("The spikes repeat on a schedule, which points to the mesh doing periodic channel scans/optimization. Look for 'auto channel optimization' or similar in the app and turn it off or schedule it overnight.");
                    break;
                case Culprit.MainRouter:
                    s.Add("Check the router's uptime/logs in its app or admin page. An uptime shorter than you expect means it's rebooting or crashing.");
                    s.Add("Update the router firmware; make sure it has ventilation and a stable power supply (try a different outlet, no power strip).");
                    s.Add("If it's your own router behind the ISP's equipment, check for double NAT and remove unnecessary features (traffic analyzers, parental filters) that load the CPU.");
                    break;
                case Culprit.LanPathUnknown:
                    s.Add("Open Setup and add the IP of the " + node + " your PC plugs into (use 'Find my mesh node'). That splits PC-side problems from backhaul/router problems.");
                    s.Add("Then keep monitoring through another bad period.");
                    break;
                case Culprit.PcWifi:
                    s.Add("Use Ethernet if possible; otherwise move closer to the router / node or change the Wi-Fi channel.");
                    s.Add("Update the Wi-Fi driver from the chipset vendor and disable Wi-Fi power saving.");
                    break;
                case Culprit.IspLine:
                    if (t.Isp == IspType.Fiber)
                    {
                        s.Add("Check the ONT's lights during a bad period (a red/off PON or LOS light means the fiber signal is dropping). Check for sharp bends or pinches in the fiber patch cable.");
                        s.Add("Power-cycle the ONT and router, and reseat the Ethernet cable between them (try another cable/port on the router's WAN side).");
                    }
                    else if (t.Isp == IspType.Cable)
                    {
                        s.Add("Open the modem's status page (usually http://192.168.100.1) and check the event log for T3/T4 timeouts and signal levels.");
                        s.Add("Remove coax splitters, tighten coax connectors, and power-cycle the modem.");
                    }
                    else
                    {
                        s.Add("Power-cycle the modem and router, and check the line/signal stats in the modem's status page.");
                    }
                    s.Add("Contact your ISP with AllScope's incident list (Connection > More > Export incidents) (times + 'router fine, ISP first hop dropping'). That's the evidence support needs to open a line ticket instead of telling you to reboot.");
                    break;
                case Culprit.IspUpstream:
                    s.Add("This is past your equipment. Report it to your ISP with the incident times (especially if it's mostly in the evening — that's network congestion).");
                    s.Add("If it's tied to one game/service only, it may be that service's route; check whether only one of the internet targets is affected.");
                    break;
                case Culprit.Bufferbloat:
                    s.Add("Turn on SQM / Smart Queue Management / Adaptive QoS on the router (set it to ~90% of your real speeds). This is the standard fix for latency spikes under load.");
                    s.Add("Run a bufferbloat test (e.g. Waveform's) to confirm: big latency increases under download/upload load.");
                    s.Add("Check what was uploading/downloading during the incidents (cloud backups, game updates, OneDrive/Steam, Windows Update) and schedule or rate-limit it.");
                    s.Add("Steam: Settings > Downloads > \"Limit bandwidth to\" about 80-90% of your connection, or tick \"Only auto-update games between\" a night-time window, so downloads never fill the line while you play.");
                    break;
                case Culprit.LocalSoftware:
                    s.Add("Check the processes AllScope captured during incidents (Diagnosis tab). Updaters, antivirus scans and RGB/'gaming' network utilities are common offenders.");
                    s.Add("Run LatencyMon to look for drivers with high DPC/ISR latency (often network, audio or GPU drivers).");
                    s.Add("Set the power plan to Balanced/High performance and disable USB/PCIe power saving to test.");
                    s.Add("Remove network 'optimizer' software (Killer Control Center, SmartByte, cFosSpeed, etc.) if installed.");
                    break;
                case Culprit.Dns:
                    s.Add("Change DNS (on the router or this PC) to 1.1.1.1 / 8.8.8.8 or another reliable resolver, then compare.");
                    s.Add("If the DNS server is the router itself, a router firmware update or reboot often fixes a flaky DNS proxy.");
                    break;
            }
            return s;
        }

        /// <summary>"1 incident", "140 incidents".</summary>
        public static string Count(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }

        /// <summary>How often something happened, in the unit that reads best ("about 12 a day", "3 an hour").</summary>
        public static string Rate(int n, double seconds)
        {
            if (seconds <= 0) return "";
            double perHour = n / (seconds / 3600.0);
            if (perHour >= 1) return Math.Round(perHour) + " an hour";
            return Math.Max(1, Math.Round(perHour * 24)) + " a day";
        }

        /// <summary>One or two plain sentences on what a suspect means for you.</summary>
        public static string Meaning(Culprit c, Topology t)
        {
            string node = NodeWord(t);
            bool meshWireless = t.Connection == ConnectionType.EthernetViaMesh && t.Backhaul == BackhaulType.Wireless;
            switch (c)
            {
                case Culprit.FirstDevice:
                    if (meshWireless)
                        return "Your PC's own connection was fine. The mesh node it plugs into kept going silent for a few seconds at a time, taking everything past it down too. On a node with wireless backhaul, that's usually the node losing and re-joining its radio link to the main router, or the node itself freezing (firmware, heat, power). The steps below tell those apart.";
                    if (t.Connection == ConnectionType.EthernetViaMesh)
                        return "Your PC's own connection was fine. The mesh node it plugs into kept going silent for a moment, taking everything past it down too. That points at the node itself: its firmware, its power supply, or the port your cable is in.";
                    return "Your PC's own connection was fine. The " + node + " between it and the router kept going silent for a moment, taking everything past it down too.";
                case Culprit.NicDriver: return "The network adapter in this PC, or its driver, briefly stopped passing traffic. Everything else on your network was probably fine at those moments.";
                case Culprit.EthernetCable: return "The cable (or a port it plugs into) is corrupting or dropping the signal, which shows up as link drops, speed changes or receive errors.";
                case Culprit.Backhaul: return t.Backhaul == BackhaulType.Wireless ? "The " + node + " answered, but its radio link to the main router kept faltering, so anything past the node stalled." : "The " + node + " answered, but the link between it and the main router kept faltering.";
                case Culprit.MainRouter: return "Everything up to the main router was fine, but the router itself stopped answering for moments, taking the internet with it.";
                case Culprit.LanPathUnknown: return "Something between your PC and the main router is dropping out. Adding the " + node + "'s address in Setup splits this into PC, " + node + " and backhaul so it can say which.";
                case Culprit.PcWifi: return "This PC's Wi-Fi connection is the weak link: signal, interference or Wi-Fi power saving.";
                case Culprit.IspLine: return "Your router was fine, but the line to your ISP kept dropping. That's on the ISP's side of your router: the " + IspLineWord(t) + ".";
                case Culprit.IspUpstream: return "Your own equipment and line were fine; the trouble starts further into your ISP's network or the internet.";
                case Culprit.Bufferbloat: return "Nothing is broken: the connection's queue fills up when something uses all the bandwidth, and everything else waits behind it.";
                case Culprit.LocalSoftware: return "This PC itself froze its network processing for moments (a driver, power setting or busy software), so every ping stalled at once, even to itself.";
                case Culprit.Dns: return "The connection itself was fine, but looking up names (turning a site's name into an address) kept failing, which feels like the internet being down.";
                default: return null;
            }
        }

        public static bool Is25G(string d)
        {
            if (string.IsNullOrEmpty(d)) return false;
            foreach (var k in new[] { "2.5", "I225", "I226", "8125", "AQC" })
                if (d.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static string Cap(string x) { return string.IsNullOrEmpty(x) ? x : char.ToUpperInvariant(x[0]) + x.Substring(1); }
    }
}
