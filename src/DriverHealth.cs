using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading.Tasks;

namespace AllScope
{
    /// <summary>A device Windows says has a problem (the yellow warning in Device Manager).</summary>
    internal sealed class ProblemDevice { public string Name, Id, Class; public int Code; }

    /// <summary>A third-party driver package in Windows' driver store.</summary>
    internal sealed class DriverPackage
    {
        public string Inf, Original, Provider, Class, Version, Folder;
        public DateTime? Date;
        public long Bytes;
        public bool InUse;
    }

    /// <summary>One power-saving setting on a network adapter.</summary>
    internal sealed class AdapterPower
    {
        public string Adapter, Description, Keyword, Display, Value;
        public bool On { get { return AdapterHealth.IsOn(Keyword, Value); } }
    }

    internal static class DriverHealth
    {
        /// <summary>Device Manager's problem codes in plain words (the common ones).</summary>
        public static string CodeText(int code)
        {
            switch (code)
            {
                case 1: return "isn't set up correctly (code 1)";
                case 3: return "its driver may be damaged, or Windows is low on memory (code 3)";
                case 10: return "can't start (code 10): usually a wrong or broken driver";
                case 12: return "can't find free resources (code 12)";
                case 14: return "needs a restart to work (code 14)";
                case 18: return "needs its driver reinstalled (code 18)";
                case 19: return "its settings in the registry are damaged (code 19)";
                case 21: return "is being removed (code 21)";
                case 22: return "is turned off (code 22): enable it in Device Manager if you want it";
                case 24: return "isn't present or isn't working (code 24)";
                case 28: return "has no driver installed (code 28)";
                case 29: return "is turned off in the PC's BIOS/UEFI (code 29)";
                case 31: return "isn't working because Windows can't load its driver (code 31)";
                case 32: return "has its driver service turned off (code 32)";
                case 37: return "its driver failed to start (code 37)";
                case 38: return "its driver is still loaded from before (code 38): restart";
                case 39: return "its driver is missing or damaged (code 39)";
                case 41: return "its driver loaded but the device wasn't found (code 41)";
                case 43: return "stopped after reporting a problem (code 43): often a failing device, cable or port, or a bad driver";
                case 45: return "isn't connected right now (code 45)";
                case 47: return "was prepared for safe removal (code 47): unplug and plug it back in";
                case 48: return "is blocked because its driver has known problems (code 48)";
                case 52: return "has a driver Windows can't verify (code 52)";
                default: return "has a problem (code " + code + ")";
            }
        }

        public static List<ProblemDevice> Problems()
        {
            var list = new List<ProblemDevice>();
            using (var s = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, ConfigManagerErrorCode, PNPClass FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0"))
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        int code = Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0);
                        if (code == 0 || code == 45) continue;   // 45 = unplugged: normal
                        list.Add(new ProblemDevice { Name = o["Name"] as string ?? o["PNPDeviceID"] as string, Id = o["PNPDeviceID"] as string, Class = o["PNPClass"] as string, Code = code });
                    }
            return list;
        }

        /// <summary>
        /// Driver packages that are older copies of one that's in use (same .inf and maker, lower version, not in use).
        /// Those are what piles up with every graphics/chipset update; removing them can't affect a device. Pure.
        /// </summary>
        public static List<DriverPackage> Superseded(List<DriverPackage> all)
        {
            var old = new List<DriverPackage>();
            foreach (var g in all.Where(p => !string.IsNullOrEmpty(p.Original)).GroupBy(p => FileName(p.Original).ToLowerInvariant() + "|" + (p.Provider ?? "").ToLowerInvariant()))
            {
                var used = g.Where(p => p.InUse).ToList();
                if (used.Count == 0) continue;   // nothing uses any of them: could be a device that's just unplugged, leave it
                var newestUsed = used.Select(p => V(p.Version)).Max();
                old.AddRange(g.Where(p => !p.InUse && V(p.Version) < newestUsed));
            }
            return old.OrderByDescending(p => p.Bytes).ToList();
        }

        static string FileName(string path) { int i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')); return i >= 0 ? path.Substring(i + 1) : path; }

        static Version V(string s) { Version v; return Version.TryParse((s ?? "").Trim(), out v) ? v : new Version(0, 0); }

        /// <summary>Third-party driver packages (PowerShell's Get-WindowsDriver), with which are in use and their size.</summary>
        public static List<DriverPackage> Packages(out string error)
        {
            error = null;
            string json = PowerShell("Get-WindowsDriver -Online -ErrorAction Stop | Select-Object Driver, OriginalFileName, ProviderName, ClassName, Version, @{n='Date';e={$_.Date.ToString('yyyy-MM-dd')}} | ConvertTo-Json -Compress", 120000, out error);
            if (json == null) return null;
            var list = ParsePackages(json);
            var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT InfName FROM Win32_PnPSignedDriver"))
                    foreach (ManagementObject o in s.Get()) using (o) { var n = o["InfName"] as string; if (!string.IsNullOrEmpty(n)) inUse.Add(n); }
            }
            catch (Exception ex) { error = ex.Message; return null; }
            foreach (var p in list)
            {
                p.InUse = inUse.Contains(p.Inf);
                p.Folder = p.Original != null ? Path.GetDirectoryName(p.Original) : null;
                DateTime nw;
                if (p.Folder != null && Directory.Exists(p.Folder)) p.Bytes = DiskScan.FolderSize(p.Folder, System.Threading.CancellationToken.None, out nw);
            }
            return list;
        }

        /// <summary>ConvertTo-Json output (an array, or a single object when there's one). Pure.</summary>
        public static List<DriverPackage> ParsePackages(string json)
        {
            var list = new List<DriverPackage>();
            object o = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 1 << 26 }.DeserializeObject(json);
            var arr = o as object[] ?? (o != null ? new[] { o } : new object[0]);
            foreach (var x in arr)
            {
                var d = x as Dictionary<string, object>;
                if (d == null) continue;
                Func<string, string> S = k => d.ContainsKey(k) && d[k] != null ? d[k].ToString() : null;
                DateTime dt; string ds = S("Date");
                list.Add(new DriverPackage
                {
                    Inf = S("Driver"), Original = S("OriginalFileName"), Provider = S("ProviderName"), Class = S("ClassName"), Version = S("Version"),
                    Date = ds != null && DateTime.TryParseExact(ds, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt) ? dt : (DateTime?)null,
                });
            }
            return list;
        }

        /// <summary>Runs a short PowerShell command hidden and returns what it printed (null + error if it failed).</summary>
        internal static string PowerShell(string command, int timeoutMs, out string error)
        {
            error = null;
            try
            {
                string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(ps)) ps = "powershell.exe";
                string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes("[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + command));
                var psi = new ProcessStartInfo(ps, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync(); var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } error = "PowerShell took too long."; return null; }
                    string o = outTask.Result, e = errTask.Result;
                    if (p.ExitCode != 0 && string.IsNullOrWhiteSpace(o)) { error = string.IsNullOrWhiteSpace(e) ? "PowerShell failed (" + p.ExitCode + ")." : e.Trim().Split('\n')[0]; return null; }
                    return o.Trim();
                }
            }
            catch (Exception ex) { error = ex.Message; return null; }
        }

        public static List<ProblemDevice> DemoProblems()
        {
            return new List<ProblemDevice> { new ProblemDevice { Name = "USB Composite Device", Class = "USB", Code = 43, Id = @"USB\VID_1532&PID_0084\5&2A1B" } };
        }

        public static List<DriverPackage> DemoPackages()
        {
            var d = DateTime.Today;
            return new List<DriverPackage>
            {
                new DriverPackage { Inf = "oem41.inf", Original = @"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_a1\nv_dispi.inf", Provider = "NVIDIA", Class = "Display", Version = "32.0.15.6094", Date = d.AddDays(-30), InUse = true, Bytes = 1180L << 20 },
                new DriverPackage { Inf = "oem33.inf", Original = @"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_b2\nv_dispi.inf", Provider = "NVIDIA", Class = "Display", Version = "32.0.15.5612", Date = d.AddDays(-150), Bytes = 1150L << 20 },
                new DriverPackage { Inf = "oem27.inf", Original = @"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_c3\nv_dispi.inf", Provider = "NVIDIA", Class = "Display", Version = "31.0.15.3623", Date = d.AddDays(-400), Bytes = 1020L << 20 },
                new DriverPackage { Inf = "oem12.inf", Original = @"C:\Windows\System32\DriverStore\FileRepository\amdgpio2.inf_amd64_d4\amdgpio2.inf", Provider = "Advanced Micro Devices, Inc", Class = "System", Version = "2.2.0.130", Date = d.AddDays(-500), InUse = true, Bytes = 1L << 20 },
                new DriverPackage { Inf = "oem8.inf", Original = @"C:\Windows\System32\DriverStore\FileRepository\rt640x64.inf_amd64_e5\rt640x64.inf", Provider = "Realtek", Class = "Net", Version = "10.50.511.2021", Date = d.AddDays(-900), Bytes = 4L << 20 },
                new DriverPackage { Inf = "oem52.inf", Original = @"C:\Windows\System32\DriverStore\FileRepository\rt640x64.inf_amd64_f6\rt640x64.inf", Provider = "Realtek", Class = "Net", Version = "10.68.815.2023", Date = d.AddDays(-200), InUse = true, Bytes = 4L << 20 },
            };
        }
    }

    /// <summary>
    /// Network adapter power-saving: Energy Efficient Ethernet, "Green Ethernet" and Windows turning the adapter off to
    /// save power are a known cause of random drops and lag spikes, and do next to nothing for a desktop's power bill.
    /// </summary>
    internal static class AdapterHealth
    {
        // RegistryKeyword -> what it is, in plain words
        public static readonly Dictionary<string, string> Settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "*EEE", "Energy Efficient Ethernet" },
            { "EEELinkAdvertisement", "Energy Efficient Ethernet" },
            { "AdvancedEEE", "Advanced EEE" },
            { "EnableGreenEthernet", "Green Ethernet" },
            { "GigaLite", "Gigabit Lite" },
            { "PowerSavingMode", "Power Saving Mode" },
            { "ULPMode", "Ultra Low Power mode" },
            { "ReduceSpeedOnPowerDown", "Reduce speed on power down" },
            { "*SelectiveSuspend", "Selective suspend (USB adapter)" },
            { "AutoPowerSaveModeEnabled", "Auto power save" },
            { "AllowComputerToTurnOffDevice", "Windows may turn the adapter off to save power" },
        };

        /// <summary>Is this setting switched on? (0 / "Disabled" = off; anything else = on). Pure.</summary>
        public static bool IsOn(string keyword, string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            if (string.Equals(keyword, "AllowComputerToTurnOffDevice", StringComparison.OrdinalIgnoreCase)) return string.Equals(value, "Enabled", StringComparison.OrdinalIgnoreCase);
            return value.Trim() != "0" && !string.Equals(value, "Disabled", StringComparison.OrdinalIgnoreCase);
        }

        const string Read = @"
$keys = @('*EEE','EEELinkAdvertisement','AdvancedEEE','EnableGreenEthernet','GigaLite','PowerSavingMode','ULPMode','ReduceSpeedOnPowerDown','*SelectiveSuspend','AutoPowerSaveModeEnabled')
$out = @()
foreach ($a in (Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up')) {
  foreach ($p in (Get-NetAdapterAdvancedProperty -Name $a.Name -AllProperties -ErrorAction SilentlyContinue | Where-Object { $keys -contains $_.RegistryKeyword })) {
    $out += [pscustomobject]@{ Adapter = $a.Name; Description = $a.InterfaceDescription; Keyword = $p.RegistryKeyword; Display = $p.DisplayName; Value = ($p.RegistryValue -join ',') }
  }
  $pm = Get-NetAdapterPowerManagement -Name $a.Name -ErrorAction SilentlyContinue
  if ($pm -and $pm.AllowComputerToTurnOffDevice) { $out += [pscustomobject]@{ Adapter = $a.Name; Description = $a.InterfaceDescription; Keyword = 'AllowComputerToTurnOffDevice'; Display = ''; Value = [string]$pm.AllowComputerToTurnOffDevice } }
}
ConvertTo-Json -Compress -InputObject @($out)";

        public static List<AdapterPower> Load(out string error)
        {
            string json = DriverHealth.PowerShell(Read, 60000, out error);
            return json == null ? null : Parse(json);
        }

        public static List<AdapterPower> Parse(string json)
        {
            var list = new List<AdapterPower>();
            object o = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(string.IsNullOrWhiteSpace(json) ? "[]" : json);
            var arr = o as object[] ?? (o != null ? new[] { o } : new object[0]);
            foreach (var x in arr)
            {
                var d = x as Dictionary<string, object>;
                if (d == null) continue;
                Func<string, string> S = k => d.ContainsKey(k) && d[k] != null ? d[k].ToString() : null;
                var p = new AdapterPower { Adapter = S("Adapter"), Description = S("Description"), Keyword = S("Keyword"), Display = S("Display"), Value = S("Value") };
                string friendly; if (Settings.TryGetValue(p.Keyword ?? "", out friendly) && string.IsNullOrEmpty(p.Display)) p.Display = friendly;
                list.Add(p);
            }
            return list;
        }

        /// <summary>The PowerShell that switches the given settings off (or puts saved values back when undoing).</summary>
        public static string Script(IEnumerable<AdapterPower> settings, bool undo, Func<string, string> q)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            sb.AppendLine("Write-Host 'The network adapter restarts for a few seconds after each change; your connection drops briefly.' -ForegroundColor Yellow");
            foreach (var s in settings)
            {
                string val = undo ? s.Value : (s.Keyword == "AllowComputerToTurnOffDevice" ? "Disabled" : "0");
                sb.AppendLine("Write-Host (" + q(s.Adapter + ": " + (s.Display ?? s.Keyword) + " -> " + (undo ? "back to " + s.Value : "off")) + ")");
                if (s.Keyword == "AllowComputerToTurnOffDevice")
                    sb.AppendLine("try { $pm = Get-NetAdapterPowerManagement -Name " + q(s.Adapter) + " -ErrorAction Stop; $pm.AllowComputerToTurnOffDevice = " + q(val) + "; $pm | Set-NetAdapterPowerManagement -ErrorAction Stop; Write-Host '  done' -ForegroundColor Green } catch { Write-Host ('  ' + $_.Exception.Message) -ForegroundColor Yellow }");
                else
                    sb.AppendLine("try { Set-NetAdapterAdvancedProperty -Name " + q(s.Adapter) + " -AllProperties -RegistryKeyword " + q(s.Keyword) + " -RegistryValue " + q(val) + " -ErrorAction Stop; Write-Host '  done' -ForegroundColor Green } catch { Write-Host ('  ' + $_.Exception.Message) -ForegroundColor Yellow }");
            }
            sb.AppendLine("Write-Host ''; Write-Host 'Finished. Give the connection a few seconds to come back.' -ForegroundColor Green");
            return sb.ToString();
        }

        public static List<AdapterPower> Demo()
        {
            return new List<AdapterPower>
            {
                new AdapterPower { Adapter = "Ethernet", Description = "Intel(R) Ethernet Controller (3) I225-V", Keyword = "EEELinkAdvertisement", Display = "Energy-Efficient Ethernet", Value = "1" },
                new AdapterPower { Adapter = "Ethernet", Description = "Intel(R) Ethernet Controller (3) I225-V", Keyword = "ReduceSpeedOnPowerDown", Display = "Reduce Speed On Power Down", Value = "1" },
                new AdapterPower { Adapter = "Ethernet", Description = "Intel(R) Ethernet Controller (3) I225-V", Keyword = "AllowComputerToTurnOffDevice", Display = "Windows may turn the adapter off to save power", Value = "Enabled" },
            };
        }
    }

    /// <summary>System Restore points before AllScope changes drivers or system files.</summary>
    internal static class RestorePoint
    {
        /// <summary>Makes a restore point from inside AllScope (no window). Returns null on success, else why not.</summary>
        public static string TryCreate(string description)
        {
            string d = ("AllScope: " + description).Replace("'", "");
            if (d.Length > 60) d = d.Substring(0, 60);
            string err;
            string o = DriverHealth.PowerShell(@"
$srk = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
$srOld = (Get-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue).SystemRestorePointCreationFrequency
try { Set-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord -ErrorAction Stop; Checkpoint-Computer -Description '" + d + @"' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop; 'OK' }
catch { 'FAIL ' + $_.Exception.Message }
finally { if ($srOld -eq $null) { Remove-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue } else { Set-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -Value $srOld -Type DWord -ErrorAction SilentlyContinue } }", 180000, out err);
            if (o == null) return err ?? "PowerShell didn't run.";
            return o.Contains("OK") ? null : o.Replace("FAIL ", "").Trim();
        }

        /// <summary>
        /// PowerShell that makes a restore point (lifting Windows' one-a-day limit just for this one) and, if it can't,
        /// asks whether to carry on without one.
        /// </summary>
        public static string Script(string description)
        {
            string d = "AllScope: " + description;
            if (d.Length > 60) d = d.Substring(0, 60);
            return @"
Write-Host 'Making a System Restore point first, so you can roll this back...' -ForegroundColor Cyan
$srk = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
$srOld = (Get-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue).SystemRestorePointCreationFrequency
$srOk = $false
try {
  Set-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord -ErrorAction Stop
  Checkpoint-Computer -Description '" + d.Replace("'", "''") + @"' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
  $srOk = $true
  Write-Host '  restore point made (Start > ""Create a restore point"" > System Restore to use it)' -ForegroundColor Green
} catch {
  Write-Host ('  no restore point: ' + $_.Exception.Message) -ForegroundColor Yellow
} finally {
  if ($srOld -eq $null) { Remove-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue } else { Set-ItemProperty -Path $srk -Name SystemRestorePointCreationFrequency -Value $srOld -Type DWord -ErrorAction SilentlyContinue }
}
if (-not $srOk) {
  Write-Host '  System Restore may be off on this PC (Start > ""Create a restore point"" > Configure turns it on).' -ForegroundColor Yellow
  $ans = Read-Host '  Carry on without a restore point? (y/n)'
  if ($ans -notmatch '^(y|yes)$') { Write-Host 'Stopped. Nothing was changed.' -ForegroundColor Yellow; return }
}
";
        }
    }
}

namespace AllScope
{
    internal sealed partial class MainForm
    {
        List<ProblemDevice> _problems;
        List<DriverPackage> _packages;
        List<AdapterPower> _adapterPower;
        string _healthError;
        bool _healthLoading;

        /// <summary>Problem devices, old driver versions and adapter power-saving, read in the background (runs on the loader thread).</summary>
        void LoadDriverHealth()
        {
            if (_demo) return;
            _healthLoading = true;
            List<ProblemDevice> probs = null; List<DriverPackage> pk = null; List<AdapterPower> ap = null; string e1 = null, e2 = null, e3 = null;
            try { probs = DriverHealth.Problems(); } catch (Exception ex) { e1 = ex.Message; }
            try { ap = AdapterHealth.Load(out e3); } catch (Exception ex) { e3 = ex.Message; }
            try { pk = DriverHealth.Packages(out e2); } catch (Exception ex) { e2 = ex.Message; }
            try
            {
                BeginInvoke((Action)(() =>
                {
                    _healthLoading = false; _problems = probs; _packages = pk; _adapterPower = ap;
                    _healthError = e1 ?? e2 ?? e3;
                    RefreshDriversView();
                }));
            }
            catch { }
        }

        void AddDriverHealth(List<ChangeItem> items)
        {
            items.Add(ChangeItem.Header("DRIVER HEALTH", _healthLoading ? "Checking devices, old driver versions and network power-saving…" : "Devices with problems, old driver versions taking space, and network power-saving that can cause drops.", 0));
            // problem devices
            if (_problems != null)
            {
                if (_problems.Count == 0) items.Add(new ChangeItem { Dot = Theme.Good, Title = "No devices with problems", Line2 = "Nothing has a warning in Device Manager." });
                foreach (var p in _problems)
                {
                    var pd = p;
                    bool off = p.Code == 22;
                    items.Add(new ChangeItem
                    {
                        Dot = off ? Theme.TextFaint : Theme.Bad, Accent = off ? Color.Empty : Theme.Bad,
                        Title = p.Name, Line2 = "This device " + DriverHealth.CodeText(p.Code) + ".", Line3 = p.Id,
                        Button = "Device Manager", Click = () => Shell("devmgmt.msc"),
                        Button2 = "Look it up", Click2 = () => Shell("https://www.google.com/search?q=" + Uri.EscapeDataString("\"" + pd.Name + "\" code " + pd.Code)),
                    });
                }
            }
            // old driver versions
            if (_packages != null)
            {
                var old = DriverHealth.Superseded(_packages);
                long bytes = old.Sum(p => p.Bytes);
                if (old.Count == 0) items.Add(new ChangeItem { Dot = Theme.Good, Title = "No old driver versions piling up", Line2 = _packages.Count + " driver packages from hardware makers, none of them outdated copies." });
                else
                    items.Add(new ChangeItem
                    {
                        Dot = Theme.Warn, Title = old.Count + " old driver version" + (old.Count == 1 ? "" : "s") + " kept by Windows" + (bytes > 0 ? " (" + Theme.Bytes(bytes) + ")" : ""),
                        Line2 = "Windows keeps every previous version after an update (graphics drivers especially). These are older copies of drivers you're using now; nothing uses them. " + string.Join(", ", old.GroupBy(p => p.Provider ?? "?").Select(g => g.Key + " ×" + g.Count())),
                        Right = Theme.Bytes(bytes), Button = "Remove them…", ButtonColor = Theme.Warn, Click = () => RemoveOldDrivers(old),
                    });
            }
            // network adapter power-saving
            if (_adapterPower != null)
            {
                var on = _adapterPower.Where(a => a.On).ToList();
                if (on.Count == 0 && _adapterPower.Count > 0) items.Add(new ChangeItem { Dot = Theme.Good, Title = "Network power-saving is off", Line2 = "Your network adapter won't power down or slow itself to save energy." });
                foreach (var grp in on.GroupBy(a => a.Adapter))
                {
                    var list = grp.ToList();
                    items.Add(new ChangeItem
                    {
                        Dot = Theme.Warn, Title = "Power-saving is on for " + grp.Key + " (" + list[0].Description + ")",
                        Line2 = string.Join(", ", list.Select(a => a.Display)) + ". These save a watt or two but are a known cause of random drops and lag spikes, especially Energy Efficient Ethernet.",
                        Button = "Turn them off", ButtonColor = Theme.Warn, Click = () => SetAdapterPower(list, false),
                    });
                }
            }
            if (_settings.AdapterUndo.Count > 0)
                items.Add(new ChangeItem
                {
                    Dot = Theme.TextFaint, Title = "You turned off network power-saving", Line2 = string.Join(", ", _settings.AdapterUndo.Select(u => u.Split('|')).Where(p => p.Length >= 4).Select(p => p[0] + ": " + p[2])),
                    Button = "Put them back", Click = () => SetAdapterPower(_settings.AdapterUndo.Select(u => u.Split('|')).Where(p => p.Length >= 4).Select(p => new AdapterPower { Adapter = p[0], Keyword = p[1], Display = p[2], Value = p[3] }).ToList(), true),
                });
            if (_healthError != null && !_healthLoading) items.Add(ChangeItem.Note("Part of the health check didn't work: " + _healthError, 0));
        }

        void RemoveOldDrivers(List<DriverPackage> old)
        {
            string list = string.Join("\n", old.Take(10).Select(p => "  • " + (p.Provider ?? "?") + " " + (p.Class ?? "") + " " + p.Version + (p.Date.HasValue ? " (" + p.Date.Value.ToString("MMM yyyy") + ")" : "") + (p.Bytes > 0 ? ", " + Theme.Bytes(p.Bytes) : ""))) + (old.Count > 10 ? "\n  … and " + (old.Count - 10) + " more" : "");
            if (!DarkDialog.Confirm(this, "Remove " + old.Count + " old driver version" + (old.Count == 1 ? "" : "s") + "?", list + "\n\nWindows' own tool (pnputil) removes them from the driver store. It refuses anything a device is using, so the drivers you're running now aren't touched." + (_settings.RestorePoints ? " A System Restore point is made first." : ""), null, "Remove them", Theme.Warn)) return;
            if (DemoNote()) return;
            var sb = new StringBuilder();
            sb.AppendLine("$freed = 0");
            foreach (var p in old)
            {
                sb.AppendLine("Write-Host ('Removing ' + " + Q(p.Inf + "  " + (p.Provider ?? "") + " " + p.Version) + ")");
                sb.AppendLine("pnputil.exe /delete-driver " + p.Inf);
                sb.AppendLine("if ($LASTEXITCODE -eq 0) { $freed += " + p.Bytes + " }");
            }
            sb.AppendLine("Write-Host ''; Write-Host ('Done. Freed about ' + [math]::Round($freed / 1GB, 2) + ' GB.') -ForegroundColor Green");
            string err = RunChangeScript("Removing old driver versions", sb.ToString(), "before removing old drivers");
            if (!string.IsNullOrEmpty(err)) DarkDialog.Info(this, "Couldn't start PowerShell", err);
            _packages = null;
            var t = new System.Windows.Forms.Timer { Interval = 60000 };   // look again once it has had time to run
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); Task.Run(() => LoadDriverHealth()); };
            t.Start();
            RefreshDriversView();
        }

        void SetAdapterPower(List<AdapterPower> list, bool undo)
        {
            string what = string.Join("\n", list.Select(a => "  • " + a.Adapter + ": " + a.Display + (undo ? " (back to " + a.Value + ")" : "")));
            if (!DarkDialog.Confirm(this, undo ? "Put network power-saving back?" : "Turn off network power-saving?", what + "\n\nThe adapter restarts after each change, so your connection drops for a few seconds." + (undo ? "" : " You can put them back from here later."), null, undo ? "Put them back" : "Turn them off", Theme.Warn)) return;
            if (DemoNote()) return;
            string err = RunChangeScript(undo ? "Putting network power-saving back" : "Turning off network power-saving", AdapterHealth.Script(list, undo, Q), "before changing network adapter settings");
            if (err == "") return;   // cancelled the admin prompt
            if (!string.IsNullOrEmpty(err)) { DarkDialog.Info(this, "Couldn't start PowerShell", err); return; }
            if (undo) _settings.AdapterUndo.Clear();
            else foreach (var a in list) { string k = a.Adapter + "|" + a.Keyword + "|" + a.Display + "|" + a.Value; if (!_settings.AdapterUndo.Any(u => u.StartsWith(a.Adapter + "|" + a.Keyword + "|"))) _settings.AdapterUndo.Add(k); }
            _settings.Save();
            _adapterPower = null;
            var t = new System.Windows.Forms.Timer { Interval = 20000 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); Task.Run(() => LoadDriverHealth()); };
            t.Start();
            RefreshDriversView();
        }
    }
}
