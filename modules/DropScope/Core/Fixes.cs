using System;
using System.Collections.Generic;
using System.Linq;

namespace DropScope.Core
{
    /// <summary>
    /// PC-side remediations. Each is plain, readable PowerShell using documented in-box cmdlets, shown to the user
    /// before it runs, executed in a visible window (never hidden/encoded), with an Undo where it makes sense.
    /// Script lines are complete statements so they can run joined with "; " or be saved as a .ps1.
    /// Only single quotes are used inside scripts so they pass safely on a command line.
    /// </summary>
    public sealed class FixDef
    {
        public string Key = "";
        public string Title = "";
        public string What = "";        // what it changes
        public string Why = "";         // when it helps
        public bool NeedsAdmin = true;
        public bool RestartsAdapter;    // connection blips for a few seconds
        public string[] Body = new string[0];
        public string UndoTitle;
        public string[] UndoBody;
        public string Url;              // for non-script "fixes" (open a page)
        public bool KeepOpen;           // shows something to read: the PowerShell window stays open
        public Culprit[] HelpsWith = new Culprit[0];
        public Func<NicInfo, string, string> State = (n, dns) => "";
    }

    public static class Fixes
    {
        public const string MarkerPrefix = "[change] ";
        private const string Done = "Write-Host ''; Write-Host 'Done. You can close this window.' -ForegroundColor Green";
        private const string EeePattern = "Energy|EEE|Green|Power Saving|Ultra Low Power";

        public static readonly FixDef[] All =
        {
            new FixDef
            {
                Key = "eee_off", Title = "Turn off Energy Efficient Ethernet / Green Ethernet",
                What = "Sets every power-saving Ethernet option on this adapter (Energy Efficient Ethernet, Green Ethernet, Advanced EEE, Ultra Low Power, Power Saving Mode) to Off/Disabled, then restarts the adapter once.",
                Why = "EEE lets the link nap between packets. Many adapters (Intel I225/I226, Realtek 2.5G) and some switches/mesh nodes handle the wake-up badly, which causes brief drops and latency spikes.",
                RestartsAdapter = true, HelpsWith = new[] { Culprit.NicDriver, Culprit.EthernetCable, Culprit.FirstDevice },
                Body = new[]
                {
                    "$props = Get-NetAdapterAdvancedProperty -Name $a.Name | Where-Object { $_.DisplayName -match '" + EeePattern + "' }",
                    "if (-not $props) { Write-Host 'This adapter has no power-saving Ethernet settings to change.' }",
                    "foreach ($p in $props) { $v = $p.ValidDisplayValues | Where-Object { $_ -match '^(Off|Disabled)$' } | Select-Object -First 1; if ($v) { Set-NetAdapterAdvancedProperty -Name $a.Name -DisplayName $p.DisplayName -DisplayValue $v -NoRestart; Write-Host ('{0}: {1} -> {2}' -f $p.DisplayName, $p.DisplayValue, $v) } }",
                    "Write-Host 'Restarting the adapter (connection drops for a few seconds)...'; Restart-NetAdapter -Name $a.Name",
                },
                UndoTitle = "Turn them back on",
                UndoBody = new[]
                {
                    "$props = Get-NetAdapterAdvancedProperty -Name $a.Name | Where-Object { $_.DisplayName -match '" + EeePattern + "' }",
                    "foreach ($p in $props) { $v = $p.ValidDisplayValues | Where-Object { $_ -match '^(On|Enabled)$' } | Select-Object -First 1; if ($v) { Set-NetAdapterAdvancedProperty -Name $a.Name -DisplayName $p.DisplayName -DisplayValue $v -NoRestart; Write-Host ('{0}: {1} -> {2}' -f $p.DisplayName, $p.DisplayValue, $v) } }",
                    "Restart-NetAdapter -Name $a.Name",
                },
                State = (n, dns) => n.EeeAvailable == false ? "This adapter doesn't have it (nothing to change)" : n.EeeEnabled == true ? "Currently: ON" : n.EeeEnabled == false ? "Currently: off (already done)" : "Currently: unknown",
            },
            new FixDef
            {
                Key = "pm_off", Title = "Stop Windows from powering down the adapter",
                What = "Windows 11 'NetAdapter' drivers (e.g. Intel I225 2.x): sets 'Idle power down restriction' to Enabled, so the adapter only powers down when you're away. Classic drivers: unticks 'Allow the computer to turn off this device to save power'.",
                Why = "When Windows idles the adapter, waking it can drop the link or add delay; a common contributor to intermittent drops on desktops.",
                RestartsAdapter = true, HelpsWith = new[] { Culprit.NicDriver, Culprit.PcWifi },
                Body = new[]
                {
                    "$ir = Get-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*IdleRestriction' -ErrorAction SilentlyContinue",
                    "if ($ir) { Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*IdleRestriction' -RegistryValue 1; Write-Host ('Idle power down restriction: {0} -> on (only powers down when you are away)' -f $ir.DisplayValue) } else { try { Set-NetAdapterPowerManagement -Name $a.Name -AllowComputerToTurnOffDevice Disabled -ErrorAction Stop; Write-Host 'Windows will no longer power down this adapter.' } catch { $k = Get-ChildItem 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e972-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue | Where-Object { (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).NetCfgInstanceId -eq $a.InterfaceGuid }; if ($k) { Set-ItemProperty -Path $k.PSPath -Name 'PnPCapabilities' -Value 24 -Type DWord; Restart-NetAdapter -Name $a.Name; Write-Host 'Power management turned off (PnPCapabilities = 24).' } else { Write-Host ('Could not change it: ' + $_) -ForegroundColor Red } } }",
                },
                UndoTitle = "Allow it again",
                UndoBody = new[]
                {
                    "$ir = Get-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*IdleRestriction' -ErrorAction SilentlyContinue",
                    "if ($ir) { Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*IdleRestriction' -RegistryValue 0; Write-Host 'Idle power down restriction: back to Disabled (default)' } else { try { Set-NetAdapterPowerManagement -Name $a.Name -AllowComputerToTurnOffDevice Enabled -ErrorAction Stop; Write-Host 'Windows may power down this adapter again.' } catch { $k = Get-ChildItem 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e972-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue | Where-Object { (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).NetCfgInstanceId -eq $a.InterfaceGuid }; if ($k) { Remove-ItemProperty -Path $k.PSPath -Name 'PnPCapabilities' -ErrorAction SilentlyContinue; Restart-NetAdapter -Name $a.Name; Write-Host 'Restored the default.' } else { Write-Host ('Could not change it: ' + $_) -ForegroundColor Red } } }",
                },
                State = (n, dns) =>
                {
                    string ir;
                    if (n.AdvancedSettings.TryGetValue("*IdleRestriction", out ir))
                        return ir == "0" ? "Currently: Idle power down restriction is Disabled (it may power down when idle)" : "Currently: restricted (already done)";
                    return n.PowerSavingAllowed == true ? "Currently: Windows MAY power it down" : n.PowerSavingAllowed == false ? "Currently: off (already done)" : "Currently: unknown";
                },
            },
            new FixDef
            {
                Key = "speed_1g", Title = "Force 1 Gbps Full Duplex",
                What = "Sets Speed & Duplex from Auto Negotiation to 1.0 Gbps Full Duplex (standard setting *SpeedDuplex = 6), then the adapter restarts.",
                Why = "Workaround for 2.5GbE controllers (Intel I225/I226, Realtek 8125) that drop while renegotiating. If your mesh node's port is 1 Gbps anyway, you lose nothing. Undo if it doesn't help.",
                RestartsAdapter = true, HelpsWith = new[] { Culprit.NicDriver },
                Body = new[]
                {
                    "$p = Get-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*SpeedDuplex' -ErrorAction SilentlyContinue",
                    "if (-not $p) { Write-Host 'This adapter has no Speed & Duplex setting.' -ForegroundColor Yellow } elseif ($p.ValidRegistryValues -notcontains '6') { Write-Host 'This adapter does not offer 1 Gbps Full Duplex.' -ForegroundColor Yellow } else { Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue 6; Write-Host ('Speed & Duplex: {0} -> 1 Gbps Full Duplex' -f $p.DisplayValue) }",
                },
                UndoTitle = "Back to Auto Negotiation",
                UndoBody = new[]
                {
                    "Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue 0; Write-Host 'Speed & Duplex: Auto Negotiation'",
                },
                State = (n, dns) => string.IsNullOrEmpty(n.SpeedDuplexSetting) ? "Currently: unknown" : "Currently: " + n.SpeedDuplexSetting,
            },
            new FixDef
            {
                Key = "restart_nic", Title = "Restart the network adapter",
                What = "Disables and re-enables this adapter (like unplugging and replugging it in Device Manager).",
                Why = "Quick way to un-stick an adapter that's stopped passing traffic. A stopgap, not a fix: if it's needed often, the adapter/driver is the problem.",
                RestartsAdapter = true, // a stopgap, so never suggested automatically
                Body = new[] { "Restart-NetAdapter -Name $a.Name; Write-Host 'Adapter restarted.'" },
            },
            new FixDef
            {
                Key = "dns_flush", Title = "Flush the DNS cache",
                What = "Clears Windows' cached DNS answers (same as ipconfig /flushdns).",
                Why = "Helps when a site fails to load after a DNS hiccup. Harmless.",
                HelpsWith = new[] { Culprit.Dns },
                Body = new[] { "Clear-DnsClientCache; Write-Host 'DNS cache cleared.'" },
            },
            new FixDef
            {
                Key = "dns_public", Title = "Use Cloudflare + Google DNS on this PC",
                What = "Sets this adapter's DNS servers to 1.1.1.1 and 8.8.8.8 (instead of the router), then flushes the DNS cache.",
                Why = "Use when the Connection tab shows DNS failing while the connection itself is fine. Only affects this PC.",
                HelpsWith = new[] { Culprit.Dns },
                Body = new[] { "Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ServerAddresses ('1.1.1.1','8.8.8.8'); Clear-DnsClientCache; Write-Host 'DNS servers set to 1.1.1.1 and 8.8.8.8.'" },
                UndoTitle = "Back to automatic (router) DNS",
                UndoBody = new[] { "Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ResetServerAddresses; Clear-DnsClientCache; Write-Host 'DNS servers reset to automatic.'" },
                State = (n, dns) => string.IsNullOrEmpty(dns) ? "Currently: unknown" : "Currently: " + dns,
            },
            new FixDef
            {
                Key = "show", Title = "Show all current adapter settings (read-only)",
                What = "Lists every advanced setting, the power-management settings and the driver version. Changes nothing; doesn't need admin.",
                Why = "Handy to check what a driver update reset, or to compare with a forum guide.",
                NeedsAdmin = false, KeepOpen = true,
                Body = new[]
                {
                    "$a | Format-List Name, InterfaceDescription, DriverVersionString, DriverDate, DriverProvider, LinkSpeed, MediaConnectionState",
                    "Get-NetAdapterAdvancedProperty -Name $a.Name | Sort-Object DisplayName | Format-Table DisplayName, DisplayValue, RegistryKeyword -AutoSize",
                    "try { Get-NetAdapterPowerManagement -Name $a.Name -ErrorAction Stop | Format-List } catch { Write-Host 'Classic power-management settings do not apply to this driver type (Windows 11 NetAdapter driver). Its equivalent is Idle power down restriction in the list above.' -ForegroundColor Yellow }",
                },
            },
            new FixDef
            {
                Key = "driver", Title = "Get the latest adapter driver",
                What = "Opens the chipset vendor's driver page in your browser. Nothing is downloaded automatically.",
                Why = "Driver updates fix many adapter hangs/resets. After installing, re-run the EEE and power fixes (driver installs reset them).",
                NeedsAdmin = false, HelpsWith = new[] { Culprit.NicDriver },
                Url = "https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html",
            },
        };

        public static FixDef Find(string key) { return All.First(f => f.Key == key); }

        /// <summary>Header used inside DropScope: the adapter is selected by its interface GUID (survives renames).</summary>
        public static string[] AppHeader(string adapterGuid, string adapterDesc)
        {
            string g = (adapterGuid ?? "").Replace("'", "");
            string d = (adapterDesc ?? "").Replace("'", "").Replace("\"", "");
            return new[]
            {
                "# AllScope (Connection tab) - adapter: " + d,
                "$a = Get-NetAdapter -IncludeHidden | Where-Object { $_.InterfaceGuid -eq '" + g + "' } | Select-Object -First 1",
                "if (-not $a) { throw 'Adapter not found. Open AllScope > Connection > Setup and pick it again.' }",
                "Write-Host ('Adapter: {0} ({1})' -f $a.Name, $a.InterfaceDescription); Write-Host ''",
            };
        }

        /// <summary>Header for standalone .ps1 files: checks for admin and asks which adapter.</summary>
        public static string[] FileHeader(FixDef f)
        {
            var h = new List<string>
            {
                "# AllScope connection fix: " + f.Title,
                "# " + f.What,
                "# Usage: open PowerShell" + (f.NeedsAdmin ? " as Administrator" : "") + ", then:  powershell -NoProfile -File .\\<this file>.ps1  [-Adapter 'Ethernet']",
                "param([string]$Adapter)",
            };
            if (f.NeedsAdmin)
                h.Add("if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Write-Host 'Please run this from an elevated (Administrator) PowerShell.' -ForegroundColor Yellow; return }");
            h.Add("if ($Adapter) { $a = Get-NetAdapter -Name $Adapter -ErrorAction SilentlyContinue } else { $list = @(Get-NetAdapter -Physical | Sort-Object Name); for ($i = 0; $i -lt $list.Count; $i++) { Write-Host ('[{0}] {1} - {2} ({3})' -f $i, $list[$i].Name, $list[$i].InterfaceDescription, $list[$i].LinkSpeed) }; $pick = Read-Host 'Number of the adapter'; $a = $list[[int]$pick] }");
            h.Add("if (-not $a) { Write-Host 'Adapter not found.' -ForegroundColor Red; return }");
            return h.ToArray();
        }

        public static string[] AppScript(FixDef f, bool undo, string adapterGuid, string adapterDesc)
        {
            var body = undo ? f.UndoBody : f.Body;
            return AppHeader(adapterGuid, adapterDesc).Concat(body).Concat(new[] { Done }).ToArray();
        }

        public static string[] FileScript(FixDef f, bool undo)
        {
            var body = undo ? f.UndoBody : f.Body;
            return FileHeader(f).Concat(body).Concat(new[] { Done }).ToArray();
        }

        /// <summary>One line for powershell -Command (comment lines dropped).</summary>
        public static string ToCommand(string[] lines)
        {
            return string.Join("; ", lines.Where(l => !l.TrimStart().StartsWith("#")));
        }

        /// <summary>Notes AllScope adds itself (e.g. "found the node at a new address"): shown on the graph, never counted as a drop you marked.</summary>
        public const string InfoPrefix = "[info] ";
        public static bool IsInfoMarker(Marker m) { return m != null && m.Note != null && m.Note.StartsWith(InfoPrefix, StringComparison.Ordinal); }

        public static bool IsChangeMarker(Marker m) { return m != null && m.Note != null && m.Note.StartsWith(MarkerPrefix, StringComparison.Ordinal); }

        public static List<FixDef> RecommendedFor(AnalysisResult r)
        {
            var list = new List<FixDef>();
            if (r == null || r.Healthy || r.Culprits.Count == 0) return list;
            foreach (var c in r.Culprits.Take(2))
                foreach (var f in All)
                    if (f.HelpsWith.Contains(c.Culprit) && !list.Contains(f))
                    {
                        if (f.Key == "speed_1g" && !Texts.Is25G(r.Session.Nic.Description)) continue;
                        if (f.Key == "eee_off" && (r.Session.Nic.EeeEnabled != true || r.Session.Nic.EeeAvailable == false)) continue;   // only when it's known to be on
                        if (f.Key == "pm_off" && r.Session.Nic.PowerSavingAllowed == false) continue;
                        list.Add(f);
                    }
            return list;
        }
    }
}
