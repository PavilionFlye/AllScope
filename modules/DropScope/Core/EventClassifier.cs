using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DropScope.Core
{
    /// <summary>
    /// Turns raw Windows event log entries into network-relevant categories.
    /// Works on provider name + event id + message text, so it can be unit-tested anywhere.
    /// </summary>
    public static class EventClassifier
    {
        // Event log provider names used by common wired / wireless NIC drivers (the driver's service name).
        private static readonly Regex NicProviderPattern = new Regex(
            @"^(e1[a-z]express|e1[a-z]\d+\w*|e2f\w*|e1000\w*|e1g\w*|e1q\w*|e1y\w*|ixgbe\w*|ixn\w*|i40e\w*|icea\w*|" +
            @"rt640x\w*|rt68\w*|rtcx\w*|rtux\w*|rtl\w*|rt\d\w*|r8\d\w*|" +
            @"netwtw\w*|netwlv\w*|netwns\w*|netwsw\w*|" +
            @"b57\w*|bcm\w*|bxvbd\w*|k57\w*|" +
            @"athw\w*|qcamain\w*|killer\w*|" +
            @"aqnic\w*|aqtion\w*|marvell\w*|mrvl\w*|yukon\w*|" +
            @"ax88\w*|asix\w*|usb8023\w*|cdc_ncm\w*|ue\w*lan\w*|" +
            @"mt7\w*|mtkwl\w*|rtwlan\w*|rtwlane\w*|vwifibus|nwifi)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SpeedPattern = new Regex(@"(\d+(?:\.\d+)?)\s*(G|M)\s*b(?:it)?(?:ps|/s)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Providers worth collecting from the System log (besides the NIC driver's own provider).</summary>
        public static readonly string[] InterestingProviders =
        {
            "Microsoft-Windows-NDIS", "Tcpip", "Microsoft-Windows-Tcpip", "Microsoft-Windows-Dhcp-Client", "Dhcp-Client",
            "Microsoft-Windows-DNS-Client", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-Power-Troubleshooter",
            "Microsoft-Windows-Kernel-General", "EventLog", "Microsoft-Windows-WindowsUpdateClient",
            "Microsoft-Windows-NetworkProfile", "Microsoft-Windows-WLAN-AutoConfig"
        };

        public static bool IsNicProvider(string provider, string nicServiceName)
        {
            if (string.IsNullOrEmpty(provider)) return false;
            if (!string.IsNullOrEmpty(nicServiceName) && string.Equals(provider, nicServiceName, StringComparison.OrdinalIgnoreCase)) return true;
            return NicProviderPattern.IsMatch(provider);
        }

        public static bool IsInteresting(string provider, string nicServiceName)
        {
            if (IsNicProvider(provider, nicServiceName)) return true;
            foreach (var p in InterestingProviders)
                if (string.Equals(p, provider, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static double ParseSpeedMbps(string message)
        {
            if (string.IsNullOrEmpty(message)) return 0;
            var m = SpeedPattern.Match(message);
            if (!m.Success) return 0;
            double v;
            if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0;
            return m.Groups[2].Value.Equals("G", StringComparison.OrdinalIgnoreCase) ? v * 1000.0 : v;
        }

        private static bool Has(string msg, string s) { return msg.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0; }

        public static EventKind Classify(string provider, int id, string message, string nicServiceName, out double speedMbps)
        {
            speedMbps = 0;
            string p = provider ?? "";
            string msg = message ?? "";

            if (p.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 42) return EventKind.Sleep;
                if (id == 107 || id == 506 || id == 507) return EventKind.Resume;
                if (id == 41) return EventKind.UnexpectedShutdown;
                if (id == 109) return EventKind.SystemShutdown;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-Power-Troubleshooter", StringComparison.OrdinalIgnoreCase))
                return id == 1 ? EventKind.Resume : EventKind.Unknown;
            if (p.Equals("Microsoft-Windows-Kernel-General", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 12) return EventKind.SystemBoot;
                if (id == 13) return EventKind.SystemShutdown;
                if (id == 1) return EventKind.TimeChange;
                return EventKind.Unknown;
            }
            if (p.Equals("EventLog", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 6005 || id == 6009) return EventKind.SystemBoot;
                if (id == 6006) return EventKind.SystemShutdown;
                if (id == 6008) return EventKind.UnexpectedShutdown;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-NDIS", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 10400 || Has(msg, "begun resetting")) return EventKind.NicReset;
                if (id == 10401 || Has(msg, "completed resetting")) return EventKind.Unknown; // completion of a reset already counted
                if (id == 10317 || id == 10318 || Has(msg, "fatal error") || Has(msg, "stopped responding")) return EventKind.NicError;
                if (Has(msg, "reset")) return EventKind.NicReset;
                return EventKind.Unknown;
            }
            if (p.Equals("Tcpip", StringComparison.OrdinalIgnoreCase) || p.Equals("Microsoft-Windows-Tcpip", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 4199 || id == 4198 || Has(msg, "address conflict")) return EventKind.IpConflict;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-Dhcp-Client", StringComparison.OrdinalIgnoreCase) || p.Equals("Dhcp-Client", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 1001 || id == 1002 || id == 1003 || Has(msg, "not able to renew") || Has(msg, "was not assigned an address") || Has(msg, "lease"))
                    return EventKind.DhcpFailure;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-DNS-Client", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 1014 || Has(msg, "timed out after none of the configured DNS servers responded")) return EventKind.DnsTimeout;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-WindowsUpdateClient", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 44) return EventKind.WindowsUpdateDownload;
                if (id == 43 || id == 19 || id == 20) return EventKind.WindowsUpdateInstall;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-NetworkProfile", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 10000) return EventKind.NetworkConnected;
                if (id == 10001) return EventKind.NetworkDisconnected;
                return EventKind.Unknown;
            }
            if (p.Equals("Microsoft-Windows-WLAN-AutoConfig", StringComparison.OrdinalIgnoreCase))
            {
                if (id == 8003 || id == 11004 || id == 11010) return EventKind.WlanDisconnect;
                if (id == 8001) return EventKind.WlanConnect;
                return EventKind.Unknown;
            }

            if (IsNicProvider(p, nicServiceName))
            {
                // Order matters: "disconnected" contains "connected".
                if (Has(msg, "duplex mismatch") || Has(msg, "link partner is not") || Has(msg, "auto-negotiation") && Has(msg, "not"))
                    return EventKind.DuplexOrNegotiationProblem;
                if (Has(msg, "downshift") || Has(msg, "down-shift") || Has(msg, "reduced speed") || Has(msg, "reduced link speed") || Has(msg, "smartspeed"))
                {
                    speedMbps = ParseSpeedMbps(msg);
                    return EventKind.DuplexOrNegotiationProblem;
                }
                if (Has(msg, "link is disconnected") || Has(msg, "link has been disconnected") || Has(msg, "link down") || Has(msg, "link is down") ||
                    Has(msg, "link lost") || Has(msg, "cable unplugged") || Has(msg, "media disconnect") || Has(msg, "disconnected"))
                    return EventKind.LinkDown;
                if (Has(msg, "link has been established") || Has(msg, "link is established") || Has(msg, "link up") || Has(msg, "link is up") ||
                    Has(msg, "established") || Has(msg, "link speed") || Has(msg, "media connect") || Has(msg, "connected at") || Has(msg, "connected to network"))
                {
                    speedMbps = ParseSpeedMbps(msg);
                    return EventKind.LinkUp;
                }
                if (Has(msg, "reset") || Has(msg, "hang") || Has(msg, "stopped responding") || Has(msg, "not responding") || Has(msg, "transmit timeout") || Has(msg, "tx hang"))
                    return EventKind.NicReset;
                if (Has(msg, "error") || Has(msg, "failed") || Has(msg, "failure"))
                    return EventKind.NicError;
                // Message text missing (driver message DLL not available): fall back to Intel's well-known ids.
                if (msg.Trim().Length == 0)
                {
                    if (id == 27) return EventKind.LinkDown;
                    if (id == 32) return EventKind.LinkUp;
                }
                return EventKind.Unknown;
            }
            return EventKind.Unknown;
        }

        public static string Describe(EventKind k)
        {
            switch (k)
            {
                case EventKind.LinkDown: return "Ethernet link went DOWN";
                case EventKind.LinkUp: return "Ethernet link came up";
                case EventKind.DuplexOrNegotiationProblem: return "Link speed/duplex negotiation problem";
                case EventKind.NicReset: return "Network adapter reset (driver detected a hang)";
                case EventKind.NicError: return "Network adapter driver error";
                case EventKind.DhcpFailure: return "DHCP address renewal failed";
                case EventKind.IpConflict: return "IP address conflict";
                case EventKind.DnsTimeout: return "DNS lookup timed out";
                case EventKind.Sleep: return "PC went to sleep";
                case EventKind.Resume: return "PC woke from sleep";
                case EventKind.SystemBoot: return "Windows started";
                case EventKind.SystemShutdown: return "Windows shut down";
                case EventKind.UnexpectedShutdown: return "Unexpected shutdown / crash";
                case EventKind.NetworkConnected: return "Windows: network connected";
                case EventKind.NetworkDisconnected: return "Windows: network disconnected";
                case EventKind.WlanDisconnect: return "Wi-Fi disconnected";
                case EventKind.WlanConnect: return "Wi-Fi connected";
                case EventKind.WindowsUpdateDownload: return "Windows Update downloading";
                case EventKind.WindowsUpdateInstall: return "Windows Update installing";
                case EventKind.TimeChange: return "System clock changed";
                default: return "Other";
            }
        }

        public static bool IsNetworkFault(EventKind k)
        {
            return k == EventKind.LinkDown || k == EventKind.NicReset || k == EventKind.NicError || k == EventKind.DuplexOrNegotiationProblem ||
                   k == EventKind.DhcpFailure || k == EventKind.IpConflict || k == EventKind.DnsTimeout || k == EventKind.WlanDisconnect ||
                   k == EventKind.NetworkDisconnected;
        }

        /// <summary>True if the event is within the window of a boot/shutdown/sleep/resume (link changes then are expected).</summary>
        public static bool NearPowerTransition(EventEntry e, List<EventEntry> all, long windowMs = 120000)
        {
            foreach (var o in all)
            {
                if (o.Kind != EventKind.Sleep && o.Kind != EventKind.Resume && o.Kind != EventKind.SystemBoot &&
                    o.Kind != EventKind.SystemShutdown && o.Kind != EventKind.UnexpectedShutdown) continue;
                if (Math.Abs(o.TimeMs - e.TimeMs) <= windowMs) return true;
            }
            return false;
        }

        /// <summary>Known adapter models / software with widely reported intermittent-drop problems.</summary>
        public static string KnownNicIssue(string description)
        {
            if (string.IsNullOrEmpty(description)) return null;
            string d = description;
            if (Has(d, "I225"))
                return "Intel I225-V/LM 2.5GbE controllers have widely reported random disconnects/latency spikes (worst on early hardware revisions). Fixes people use: latest Intel driver, Energy Efficient Ethernet OFF, or forcing 1 Gbps.";
            if (Has(d, "I226"))
                return "Intel I226-V 2.5GbE has reports of periodic disconnects, usually fixed by the latest Intel driver and turning Energy Efficient Ethernet OFF.";
            if (Has(d, "Killer"))
                return "Killer (Rivet Networks/Intel) adapters are known for latency problems caused by the Killer software's traffic shaping. The plain driver without Killer Intelligence Center/Control Center is the usual fix.";
            if (Has(d, "Realtek") && (Has(d, "2.5G") || Has(d, "8125")))
                return "Realtek RTL8125 2.5GbE adapters have reports of intermittent drops tied to Green Ethernet/EEE and older drivers.";
            return null;
        }

        public static readonly string[] KnownSoftwarePatterns =
        {
            "KillerNetworkService", "KillerAnalyticsService", "xTendUtilityService", "KillerControlCenter", "Killer Intelligence Center",
            "SmartByte", "RivetNetworks", "cFosSpeed", "GameFirst", "NetLimiter", "ExpressVPN", "NordVPN", "ProtonVPN", "Mullvad",
            "openvpn", "wireguard", "tailscaled", "PanGPS", "PanGPA", "ZSATunnel", "vpnagent", "WarpSvc", "Glasswire"
        };
    }
}
