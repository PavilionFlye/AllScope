using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    internal sealed class DriverInfo
    {
        public string Device, Class, Version, Provider, Maker, Inf, HardwareId;
        public DateTime? Date;
        public bool Inbox;   // came with Windows (Microsoft's own generic driver)
        public int AgeDays { get { return Date.HasValue ? (int)(DateTime.Now - Date.Value).TotalDays : -1; } }
    }

    internal sealed class DriverUpdate
    {
        public string Title, Class, Model, HardwareId, Provider, Id;
        public DateTime? Date;
        public bool Installed;
        public string Result;
        public long Bytes;

        /// <summary>Is this update for that device? (Windows Update gives the hardware ID it's for; the device has its own.)</summary>
        public bool Fits(DriverInfo d)
        {
            if (!string.IsNullOrEmpty(HardwareId) && !string.IsNullOrEmpty(d.HardwareId))
            {
                string a = HardwareId.ToUpperInvariant(), b = d.HardwareId.ToUpperInvariant();
                if (a == b || b.StartsWith(a) || a.StartsWith(b)) return true;
            }
            return !string.IsNullOrEmpty(Model) && string.Equals(Model.Trim(), d.Device, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Installed drivers (from Windows' device list) and the driver updates Windows Update has for this PC.</summary>
    internal static class DriverScan
    {
        public static List<DriverInfo> Installed()
        {
            var list = new List<DriverInfo>();
            using (var s = new ManagementObjectSearcher("SELECT DeviceName, DeviceClass, DriverVersion, DriverDate, DriverProviderName, Manufacturer, InfName, HardWareID FROM Win32_PnPSignedDriver"))
            foreach (ManagementObject o in s.Get())
            {
                using (o)
                {
                    string name = o["DeviceName"] as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var d = new DriverInfo
                    {
                        Device = name.Trim(), Class = (o["DeviceClass"] as string ?? "").ToUpperInvariant(), Version = o["DriverVersion"] as string,
                        Provider = o["DriverProviderName"] as string, Maker = o["Manufacturer"] as string, Inf = o["InfName"] as string, HardwareId = o["HardWareID"] as string,
                    };
                    string dt = o["DriverDate"] as string;
                    if (dt != null) try { var t = ManagementDateTimeConverter.ToDateTime(dt); if (t.Year >= 2000) d.Date = t; } catch { }
                    d.Inbox = string.Equals(d.Provider, "Microsoft", StringComparison.OrdinalIgnoreCase) || (d.Inf != null && !d.Inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase));
                    list.Add(d);
                }
            }
            return list;
        }

        /// <summary>Asks Windows Update which driver updates it has for this PC (takes 10-60 s, needs internet).</summary>
        public static List<DriverUpdate> WindowsUpdate()
        {
            var res = new List<DriverUpdate>();
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (t == null) throw new InvalidOperationException("Windows Update isn't available.");
            object session = Activator.CreateInstance(t);
            try
            {
                object searcher = Call(session, "CreateUpdateSearcher");
                Set(searcher, "Online", true);
                object result = Call(searcher, "Search", "IsInstalled=0 and Type='Driver' and IsHidden=0");
                object updates = Get(result, "Updates");
                int n = (int)Get(updates, "Count");
                for (int i = 0; i < n; i++)
                {
                    object u = Get(updates, "Item", i);
                    res.Add(Describe(u));
                }
            }
            finally { try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(session); } catch { } }
            return res;
        }

        static DriverUpdate Describe(object u)
        {
            var du = new DriverUpdate { Title = Get(u, "Title") as string };
            try { du.Id = Get(Get(u, "Identity"), "UpdateID") as string; } catch { }
            try { du.Class = Get(u, "DriverClass") as string; du.Model = Get(u, "DriverModel") as string; du.HardwareId = Get(u, "DriverHardwareID") as string; du.Provider = Get(u, "DriverProvider") as string; var d = Get(u, "DriverVerDate"); if (d is DateTime) du.Date = (DateTime)d; } catch { }
            try { du.Bytes = Convert.ToInt64(Get(u, "MaxDownloadSize")); } catch { }
            return du;
        }

        /// <summary>
        /// Downloads and installs the given driver updates through Windows Update (the same as installing them from
        /// Settings > Optional updates). Runs on an STA thread. Returns true if Windows wants a restart.
        /// </summary>
        public static bool Install(List<DriverUpdate> wanted, Action<string> progress)
        {
            var t = Type.GetTypeFromProgID("Microsoft.Update.Session");
            object session = Activator.CreateInstance(t);
            try
            {
                Set(session, "ClientApplicationID", "AllScope");
                progress("Finding the updates in Windows Update…");
                object searcher = Call(session, "CreateUpdateSearcher");
                Set(searcher, "Online", true);
                object found = Get(Call(searcher, "Search", "IsInstalled=0 and Type='Driver' and IsHidden=0"), "Updates");
                object coll = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl"));
                var ids = new HashSet<string>(wanted.Select(w => w.Id).Where(x => x != null));
                int n = (int)Get(found, "Count");
                var picked = new List<KeyValuePair<object, DriverUpdate>>();
                for (int i = 0; i < n; i++)
                {
                    object u = Get(found, "Item", i);
                    string id = null; try { id = Get(Get(u, "Identity"), "UpdateID") as string; } catch { }
                    if (id == null || !ids.Contains(id)) continue;
                    try { if (!(bool)Get(u, "EulaAccepted")) Call(u, "AcceptEula"); } catch { }
                    Call(coll, "Add", u);
                    picked.Add(new KeyValuePair<object, DriverUpdate>(u, wanted.First(w => w.Id == id)));
                }
                if (picked.Count == 0) throw new InvalidOperationException("Windows Update doesn't offer that update any more (it may already be installed).");
                progress("Downloading " + picked.Count + (picked.Count == 1 ? " driver…" : " drivers…"));
                object dl = Call(session, "CreateUpdateDownloader");
                Set(dl, "Updates", coll);
                Call(dl, "Download");
                progress("Installing " + picked.Count + (picked.Count == 1 ? " driver… (the device may flicker or disconnect for a moment)" : " drivers… (devices may flicker or disconnect for a moment)"));
                object inst = Call(session, "CreateUpdateInstaller");
                Set(inst, "Updates", coll);
                object result = Call(inst, "Install");
                bool reboot = false;
                try { reboot = (bool)Get(result, "RebootRequired"); } catch { }
                for (int i = 0; i < picked.Count; i++)
                {
                    int code = 0;
                    try { code = (int)Get(Call(result, "GetUpdateResult", i), "ResultCode"); } catch { }
                    // 2 = succeeded, 3 = succeeded with errors, 4 = failed, 5 = aborted
                    picked[i].Value.Installed = code == 2 || code == 3;
                    picked[i].Value.Result = code == 2 ? "installed" : code == 3 ? "installed (with warnings)" : code == 4 ? "failed" : code == 5 ? "stopped" : "unknown";
                }
                return reboot;
            }
            finally { try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(session); } catch { } }
        }

        static object Call(object o, string m, params object[] a) { return o.GetType().InvokeMember(m, BindingFlags.InvokeMethod, null, o, a); }
        static object Get(object o, string p, params object[] a) { return o.GetType().InvokeMember(p, BindingFlags.GetProperty, null, o, a); }
        static void Set(object o, string p, object v) { o.GetType().InvokeMember(p, BindingFlags.SetProperty, null, o, new[] { v }); }

        /// <summary>Who built the PC (Dell, Lenovo, HP… or the motherboard maker for a home-built one).</summary>
        public static string PcMaker()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Manufacturer FROM Win32_ComputerSystem"))
                foreach (ManagementObject o in s.Get()) using (o) return (o["Manufacturer"] as string ?? "").Trim();
            }
            catch { }
            return null;
        }

        public static string Board()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                foreach (ManagementObject o in s.Get()) using (o) return ((o["Manufacturer"] as string ?? "") + " " + (o["Product"] as string ?? "")).Trim();
            }
            catch { }
            return null;
        }

        public static List<DriverInfo> Demo()
        {
            Func<int, DateTime> ago = d => DateTime.Now.AddDays(-d);
            return new List<DriverInfo>
            {
                new DriverInfo { Device = "Demo GeForce GPU", Class = "DISPLAY", Version = "32.0.15.6094", Provider = "NVIDIA", Date = ago(260), Inf = "oem12.inf" },
                new DriverInfo { Device = "Realtek Gaming 2.5GbE Family Controller", Class = "NET", Version = "10.62.824.2022", Provider = "Realtek", Date = ago(890), Inf = "oem7.inf" },
                new DriverInfo { Device = "Intel(R) Wi-Fi 6E AX210 160MHz", Class = "NET", Version = "22.200.0.6", Provider = "Intel", Date = ago(470), Inf = "oem33.inf" },
                new DriverInfo { Device = "Realtek USB Audio", Class = "MEDIA", Version = "6.3.9600.2355", Provider = "Realtek Semiconductor Corp.", Date = ago(1460), Inf = "oem20.inf" },
                new DriverInfo { Device = "AMD SMBus", Class = "SYSTEM", Version = "5.12.0.38", Provider = "Advanced Micro Devices, Inc", Date = ago(1700), Inf = "oem4.inf" },
                new DriverInfo { Device = "Bluetooth Adapter", Class = "BLUETOOTH", Version = "22.200.0.2", Provider = "Intel Corporation", Date = ago(500), Inf = "oem40.inf" },
                new DriverInfo { Device = "Contoso RGB Controller", Class = "HIDCLASS", Version = "1.0.3.0", Provider = "Contoso", Date = ago(2200), Inf = "oem51.inf" },
                new DriverInfo { Device = "Samsung SSD 980 PRO", Class = "DISKDRIVE", Version = "10.0.22621.1", Provider = "Microsoft", Date = ago(900), Inbox = true },
                new DriverInfo { Device = "High Definition Audio Controller", Class = "MEDIA", Version = "10.0.22621.1", Provider = "Microsoft", Date = ago(900), Inbox = true },
            };
        }
    }

    internal sealed class DriversView : Control
    {
        readonly Card _card = new Card("DRIVERS");
        public readonly ButtonRow Bar = new ButtonRow();
        public readonly FlatButton CheckWu = new FlatButton("Check Windows Update for Driver Updates") { Glyph = "dot", On = true };
        public readonly FlatButton ShowAll = new FlatButton("Show Windows' Own Drivers") { Glyph = "filter" };
        public readonly FlatButton DevMgr = new FlatButton("Device Manager") { Glyph = "doc" };
        public readonly SearchBox Search = new SearchBox { Placeholder = "Search drivers…", Width = Theme.S(240) };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly ChangeList List = new ChangeList { Dock = DockStyle.Fill };

        public DriversView()
        {
            BackColor = Theme.Bg;
            _card.Dock = DockStyle.Fill;
            _card.SetSubtitle("Which drivers you have, how old they are, and where to get newer ones");
            Bar.Dock = DockStyle.Top;
            Bar.AddLeft(CheckWu); Bar.AddLeft(ShowAll); Bar.AddLeft(_status);
            Bar.AddRight(Search); Bar.AddRight(DevMgr);
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.S(10), Theme.S(2), Theme.S(6), Theme.S(4)) };
            body.Controls.Add(List);
            _card.Controls.Add(body);
            _card.Controls.Add(Bar);
            Controls.Add(_card);
        }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    internal sealed partial class MainForm
    {
        DriversView _drvView;
        List<DriverInfo> _drivers;
        List<DriverUpdate> _drvUpdates;
        string _drvError, _wuError, _board, _pcMaker;
        bool _drvLoading, _wuChecking, _drvShowInbox, _drvInstalling;
        string _drvProgress;
        Action _afterWu;
        DateTime _wuWhen;

        void BuildDriversTab()
        {
            _drvView = new DriversView { Dock = DockStyle.Fill, Visible = false };
            _drvView.Search.QueryChanged += (s, e) => RefreshDriversView();
            _drvView.ShowAll.Click += (s, e) => { _drvShowInbox = !_drvShowInbox; _drvView.ShowAll.On = _drvShowInbox; _drvView.ShowAll.Invalidate(); RefreshDriversView(); };
            _drvView.DevMgr.Click += (s, e) => Shell("devmgmt.msc");
            _drvView.CheckWu.Click += (s, e) => CheckDriverUpdates();
        }

        void LoadDrivers()
        {
            if (_drivers != null || _drvLoading) return;
            if (_demo) { _drivers = DriverScan.Demo(); _board = "Contoso B650 GAMING"; _pcMaker = "Contoso"; _problems = DriverHealth.DemoProblems(); _packages = DriverHealth.DemoPackages(); _adapterPower = AdapterHealth.Demo(); RefreshDriversView(); return; }
            _drvLoading = true;
            RefreshDriversView();
            Task.Run(() =>
            {
                List<DriverInfo> d = null; string err = null, board = null;
                string maker = null;
                try { d = DriverScan.Installed(); board = DriverScan.Board(); maker = DriverScan.PcMaker(); } catch (Exception ex) { err = ex.Message; }
                LoadDriverHealth();
                try { BeginInvoke((Action)(() => { _drvLoading = false; _drivers = d ?? new List<DriverInfo>(); _drvError = err; _board = board; _pcMaker = maker; RefreshDriversView(); })); } catch { }
            });
        }

        void CheckDriverUpdates()
        {
            if (_wuChecking) return;
            if (_demo)
            {
                _drvUpdates = new List<DriverUpdate> { new DriverUpdate { Id = "d1", Title = "Realtek Semiconductor Corp. - Net - 10.68.815.2023", Class = "Net", Model = "Realtek Gaming 2.5GbE Family Controller", Bytes = 3L << 20, Date = DateTime.Now.AddDays(-120) }, new DriverUpdate { Id = "d2", Title = "Intel - Bluetooth - 23.60.5.10", Class = "Bluetooth", Model = "Bluetooth Adapter", Bytes = 9L << 20, Date = DateTime.Now.AddDays(-60) } };
                _wuWhen = DateTime.Now; RefreshDriversView();
                var next = _afterWu; _afterWu = null; next?.Invoke();
                return;
            }
            _wuChecking = true; _wuError = null;
            _drvView.CheckWu.Enabled = false;
            RefreshDriversView();
            var th = new System.Threading.Thread(() =>
            {
                List<DriverUpdate> u = null; string err = null;
                try { u = DriverScan.WindowsUpdate(); } catch (Exception ex) { err = (ex.InnerException ?? ex).Message; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _wuChecking = false; _drvView.CheckWu.Enabled = true; _drvUpdates = u; _wuError = err; _wuWhen = DateTime.Now; RefreshDriversView();
                        var next = _afterWu; _afterWu = null; next?.Invoke();
                    }));
                }
                catch { }
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);   // Windows Update's COM objects want STA
            th.IsBackground = true;
            th.Start();
        }

        /// <summary>"Find newer": Windows Update first (it can download and install it); otherwise the maker's own way.</summary>
        void FindNewer(DriverInfo d)
        {
            if (_drvUpdates == null)
            {
                _afterWu = () => FindNewer(d);
                if (!_wuChecking) CheckDriverUpdates();
                return;
            }
            var match = _drvUpdates.FirstOrDefault(u => !u.Installed && u.Fits(d));
            if (match != null) { InstallDrivers(new List<DriverUpdate> { match }); return; }
            string p = ((d.Provider ?? "") + " " + d.Device).ToLowerInvariant();
            string body, ok;
            if (d.Class == "DISPLAY" && p.Contains("nvidia")) { body = "Windows Update has nothing newer for your NVIDIA card. NVIDIA's own app finds, downloads and installs new graphics drivers (usually a few weeks ahead of Windows Update).\n\nOpen the NVIDIA App download page?"; ok = "Open NVIDIA App page"; }
            else if (d.Class == "DISPLAY" && (p.Contains("amd") || p.Contains("radeon") || p.Contains("advanced micro"))) { body = "Windows Update has nothing newer for your Radeon card. AMD Software: Adrenalin Edition finds, downloads and installs new graphics drivers.\n\nOpen AMD's driver page?"; ok = "Open AMD's page"; }
            else if (p.Contains("intel")) { body = "Windows Update has nothing newer for this Intel device. Intel Driver & Support Assistant scans your PC and installs Intel's newest drivers.\n\nOpen Intel's page?"; ok = "Open Intel's page"; }
            else { body = "Windows Update has nothing newer for " + d.Device + ", so this is the newest driver Microsoft has for it. Its maker may have a newer one on their site.\n\nSearch the maker's site?"; ok = "Search for it"; }
            if (DarkDialog.Confirm(this, "No newer driver from Windows Update", body, null, ok, Theme.Accent))
                Shell(d.Class == "DISPLAY" && p.Contains("nvidia") ? "https://www.nvidia.com/en-us/software/nvidia-app/" : VendorPage(d, _board));
        }

        void InstallDrivers(List<DriverUpdate> list)
        {
            list = list.Where(u => !u.Installed).ToList();
            if (list.Count == 0 || _drvInstalling) return;
            string names = string.Join("\n", list.Take(8).Select(u => "  • " + u.Title)) + (list.Count > 8 ? "\n  … and " + (list.Count - 8) + " more" : "");
            if (!DarkDialog.Confirm(this, "Install " + (list.Count == 1 ? "this driver" : list.Count + " drivers") + " from Windows Update?", names + "\n\nWindows Update downloads and installs " + (list.Count == 1 ? "it" : "them") + " (the same as Settings > Optional updates). The device may flicker or drop out for a moment, and Windows may ask for a restart.", null, "Download and Install", Theme.Good)) return;
            if (_demo) { foreach (var u in list) { u.Installed = true; u.Result = "installed"; } RefreshDriversView(); DarkDialog.Info(this, "Demo mode", "Made-up data: nothing was installed."); return; }
            _drvInstalling = true; _drvProgress = "Starting…";
            RefreshDriversView();
            var th = new System.Threading.Thread(() =>
            {
                bool reboot = false; string err = null;
                if (_settings.RestorePoints)
                {
                    _drvProgress = "Making a System Restore point first…"; try { BeginInvoke((Action)RefreshDriversView); } catch { }
                    string rp = RestorePoint.TryCreate("before driver updates");
                    _drvProgress = rp == null ? "Restore point made. Starting…" : "No restore point (" + rp + "). Starting…";
                    try { BeginInvoke((Action)RefreshDriversView); } catch { }
                }
                try { reboot = DriverScan.Install(list, m => { _drvProgress = m; try { BeginInvoke((Action)RefreshDriversView); } catch { } }); }
                catch (Exception ex) { err = (ex.InnerException ?? ex).Message; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _drvInstalling = false; _drivers = null; LoadDrivers();
                        RefreshDriversView();
                        int ok = list.Count(u => u.Installed);
                        if (err != null) DarkDialog.Info(this, "Couldn't install", err);
                        else DarkDialog.Info(this, ok == list.Count ? "Drivers installed" : "Some drivers didn't install",
                            string.Join("\n", list.Select(u => u.Title + ": " + (u.Result ?? "?"))) + (reboot ? "\n\nRestart your PC to finish." : ""));
                    }));
                }
                catch { }
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        static readonly Dictionary<string, string> ClassNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "DISPLAY", "Graphics" }, { "NET", "Network" }, { "MEDIA", "Sound" }, { "AUDIOENDPOINT", "Sound" }, { "SYSTEM", "Chipset / system" }, { "BLUETOOTH", "Bluetooth" },
            { "HIDCLASS", "Input devices" }, { "USB", "USB" }, { "DISKDRIVE", "Storage" }, { "SCSIADAPTER", "Storage" }, { "HDC", "Storage" }, { "MONITOR", "Monitors" },
            { "CAMERA", "Cameras" }, { "IMAGE", "Cameras" }, { "PRINTER", "Printers" }, { "MOUSE", "Mouse" }, { "KEYBOARD", "Keyboard" }, { "BIOMETRIC", "Biometric" }, { "SOFTWARECOMPONENT", "Software components" },
        };

        static string VendorPage(DriverInfo d, string board)
        {
            string p = ((d.Provider ?? "") + " " + (d.Device ?? "")).ToLowerInvariant();
            if (d.Class == "DISPLAY")
            {
                if (p.Contains("nvidia")) return "https://www.nvidia.com/en-us/drivers/";
                if (p.Contains("amd") || p.Contains("advanced micro") || p.Contains("radeon")) return "https://www.amd.com/en/support/download/drivers.html";
                if (p.Contains("intel")) return "https://www.intel.com/content/www/us/en/support/detect.html";
            }
            if (p.Contains("intel")) return "https://www.intel.com/content/www/us/en/support/detect.html";
            if (p.Contains("realtek") && d.Class == "NET") return "https://www.realtek.com/Download/List?cate_id=584";
            if (d.Class == "SYSTEM" && (p.Contains("amd") || p.Contains("advanced micro"))) return "https://www.amd.com/en/support/download/drivers.html";
            if (!string.IsNullOrEmpty(board) && (d.Class == "SYSTEM" || d.Class == "MEDIA" || d.Class == "NET"))
                return "https://www.google.com/search?q=" + Uri.EscapeDataString(board + " drivers support");
            return "https://www.google.com/search?q=" + Uri.EscapeDataString(d.Device + " " + (d.Provider ?? "") + " driver download");
        }

        // ------------------------------------------------------------------ makers' own updaters

        /// <summary>
        /// Windows Update doesn't carry every maker's newest drivers. Most makers have their own updater; where it can
        /// run unattended from the command line (Dell, Lenovo) AllScope runs it for you, otherwise it installs or opens it.
        /// </summary>
        void AddVendorUpdaters(List<ChangeItem> items)
        {
            var mine = _drivers.Where(d => !d.Inbox).ToList();
            Func<string[], bool> has = keys => mine.Any(d => keys.Any(k => ((d.Provider ?? "") + " " + (d.Maker ?? "") + " " + d.Device).IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0));
            string maker = (_pcMaker ?? "").ToLowerInvariant();
            var rows = new List<ChangeItem>();
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (maker.Contains("dell") || maker.Contains("alienware"))
            {
                string cli = new[] { Path.Combine(pf, @"Dell\CommandUpdate\dcu-cli.exe"), Path.Combine(pf86, @"Dell\CommandUpdate\dcu-cli.exe") }.FirstOrDefault(File.Exists);
                rows.Add(new ChangeItem
                {
                    Dot = Theme.Good, Title = "Dell Command | Update", Line2 = "Dell's own updater: BIOS, chipset, audio, network and more for this " + _pcMaker + ". Runs unattended: AllScope starts it and it installs everything it finds (no restart until you choose).",
                    Right = cli != null ? "installed" : "not installed", Button = cli != null ? "Update Everything" : "Install and Update", ButtonColor = Theme.Good,
                    Click = () => RunVendorUpdate("Dell Command | Update", cli == null ? "Dell.CommandUpdate" : null, "$c = @((Join-Path $env:ProgramFiles 'Dell\\CommandUpdate\\dcu-cli.exe'), (Join-Path ${env:ProgramFiles(x86)} 'Dell\\CommandUpdate\\dcu-cli.exe')) | Where-Object { Test-Path $_ } | Select-Object -First 1\nif (-not $c) { Write-Host 'Dell Command Update is not installed.' -ForegroundColor Yellow; return }\n& $c /scan\n& $c /applyUpdates -reboot=disable\nWrite-Host 'Dell Command Update finished. Restart when it suits you if it says a restart is needed.' -ForegroundColor Green"),
                });
            }
            if (maker.Contains("lenovo"))
            {
                rows.Add(new ChangeItem
                {
                    Dot = Theme.Good, Title = "Lenovo System Update", Line2 = "Lenovo's own updater: BIOS, drivers and Lenovo software. Runs unattended: AllScope starts it and it installs what it finds (no restart).",
                    Button = "Install and Update", ButtonColor = Theme.Good,
                    Click = () => RunVendorUpdate("Lenovo System Update", File.Exists(Path.Combine(pf86, @"Lenovo\System Update\tvsu.exe")) ? null : "Lenovo.SystemUpdate", "$t = Join-Path ${env:ProgramFiles(x86)} 'Lenovo\\System Update\\tvsu.exe'\nif (-not (Test-Path $t)) { Write-Host 'Lenovo System Update is not installed.' -ForegroundColor Yellow; return }\nStart-Process -FilePath $t -ArgumentList '/CM -search A -action INSTALL -includerebootpackages 1,3,4 -noicon -noreboot -nolicense' -Wait\nWrite-Host 'Lenovo System Update finished.' -ForegroundColor Green"),
                });
            }
            if (maker.Contains("hp") || maker.Contains("hewlett"))
                rows.Add(new ChangeItem { Dot = Theme.Accent, Title = "HP Support Assistant", Line2 = "HP's own updater for BIOS and drivers. Opens HP's page to get it; it installs updates with a click.", Button = "Open HP's Page", Click = () => Shell("https://support.hp.com/us-en/help/hp-support-assistant") });
            if (mine.Any(d => d.Class == "DISPLAY") && has(new[] { "nvidia" }))
            {
                string app = FindNvidiaApp();
                rows.Add(new ChangeItem
                {
                    Dot = Theme.Good, Title = "NVIDIA app (graphics driver)", Line2 = "New GeForce drivers reach the NVIDIA app weeks before Windows Update. It downloads and installs them; switch on automatic driver downloads in its settings.",
                    Right = app != null ? "installed" : "not installed", Button = app != null ? "Open It" : "Get the NVIDIA App", ButtonColor = Theme.Good,
                    Click = () => { if (app != null) Shell(app); else Shell("https://www.nvidia.com/en-us/software/nvidia-app/"); },
                });
            }
            if (has(new[] { "advanced micro", "amd ", "radeon" }))
                rows.Add(new ChangeItem { Dot = Theme.Accent, Title = "AMD Software (graphics and chipset)", Line2 = "AMD's auto-detect tool finds your Radeon and Ryzen chipset drivers and installs them.", Button = "Open AMD's Page", Click = () => Shell("https://www.amd.com/en/support/download/drivers.html") });
            if (has(new[] { "intel" }))
                rows.Add(new ChangeItem
                {
                    Dot = Theme.Good, Title = "Intel Driver & Support Assistant", Line2 = "Intel's own updater for Wi-Fi, Bluetooth, network, graphics and chipset drivers. AllScope installs it (winget) and opens its page; it lists Intel's newest drivers with Download/Install buttons.",
                    Button = "Install and Open", ButtonColor = Theme.Good,
                    Click = () => RunVendorUpdate("Intel Driver & Support Assistant", "Intel.IntelDriverAndSupportAssistant", "Start-Process 'https://www.intel.com/content/www/us/en/support/intel-driver-support-assistant.html'\nWrite-Host 'Intel DSA opened in your browser: it scans and shows Intel driver updates there.' -ForegroundColor Green"),
                });
            if (!string.IsNullOrEmpty(_board) && !(maker.Contains("dell") || maker.Contains("lenovo") || maker.Contains("hp") || maker.Contains("hewlett")))
                rows.Add(new ChangeItem { Dot = Theme.Accent, Title = "Motherboard: " + _board, Line2 = "Chipset, audio and network drivers for a home-built PC come from the board's support page (ASUS, MSI, Gigabyte and ASRock also have their own apps). Windows Update above covers most of them too.", Button = "Open Its Support Page", Click = () => Shell(BoardPage(_board)) });
            if (rows.Count == 0) return;
            items.Add(ChangeItem.Header("MAKERS' OWN UPDATERS", "Windows Update doesn't always have the newest drivers. These are the official tools from the companies that made your hardware: AllScope runs them for you where they allow it.", 0));
            items.AddRange(rows);
        }

        static string FindNvidiaApp()
        {
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVIDIA app");
                if (!Directory.Exists(root)) return null;
                return Directory.GetFiles(root, "NVIDIA app.exe", SearchOption.AllDirectories).FirstOrDefault();
            }
            catch { return null; }
        }

        static string BoardPage(string board)
        {
            string b = board.ToLowerInvariant(), model = board;
            foreach (var m in new[] { "ASUSTeK COMPUTER INC.", "Micro-Star International Co., Ltd.", "Gigabyte Technology Co., Ltd.", "ASRock" }) model = model.Replace(m, "").Trim();
            if (b.Contains("asus")) return "https://www.asus.com/support/searchresult/?searchType=support&searchKey=" + Uri.EscapeDataString(model);
            if (b.Contains("micro-star") || b.Contains("msi")) return "https://www.msi.com/search/" + Uri.EscapeDataString(model);
            if (b.Contains("gigabyte")) return "https://www.gigabyte.com/Search?kw=" + Uri.EscapeDataString(model);
            return "https://www.google.com/search?q=" + Uri.EscapeDataString(board + " support drivers");
        }

        /// <summary>Installs the maker's tool with winget if needed (asks first), then runs its update script, in one visible admin window.</summary>
        void RunVendorUpdate(string name, string wingetId, string script)
        {
            if (_demo) { DarkDialog.Info(this, "Demo mode", "Made-up data: nothing is installed."); return; }
            string body = (wingetId != null ? "AllScope installs " + name + " with winget (Windows' own package manager, from the maker), then " : "AllScope ") + "starts it in a window so you can watch. It's the maker's official tool.";
            if (!DarkDialog.Confirm(this, name, body, null, wingetId != null ? "Install and Run" : "Run It", Theme.Good)) return;
            var sb = new StringBuilder();
            if (wingetId != null)
            {
                sb.AppendLine("if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { Write-Host 'winget is missing: install \"App Installer\" from the Microsoft Store, then try again.' -ForegroundColor Yellow; return }");
                sb.AppendLine("Write-Host 'Installing " + name.Replace("'", "''") + " ...'");
                sb.AppendLine("winget install --id " + wingetId + " -e --accept-source-agreements --accept-package-agreements --silent");
            }
            sb.AppendLine(script);
            string err = RunChangeScript(name, sb.ToString(), "before " + name + " updates");
            if (!string.IsNullOrEmpty(err)) DarkDialog.Info(this, "Couldn't start PowerShell", err);
        }

        void RefreshDriversView()
        {
            var items = new List<ChangeItem>();
            var v = _drvView;
            // ---- Windows Update
            items.Add(new ChangeItem
            {
                IsHeader = true, Title = "WINDOWS UPDATE" + (_drvUpdates != null ? "  ·  " + _drvUpdates.Count + (_drvUpdates.Count == 1 ? " DRIVER UPDATE" : " DRIVER UPDATES") : ""),
                Line2 = _wuChecking ? "Asking Windows Update… (can take a minute)" : _wuError != null ? "Couldn't check: " + _wuError : _drvUpdates == null ? "Press \"Check Windows Update for Driver Updates\" to see what Windows has for your hardware." : "Checked " + _wuWhen.ToString("HH:mm") + ". Install them here (AllScope has Windows Update download and install them).",
                Button = _drvUpdates != null && _drvUpdates.Any(u => !u.Installed) && !_drvInstalling ? (_drvUpdates.Count(u => !u.Installed) > 1 ? "Install All" : "Install") : null, ButtonColor = Theme.Good,
                Click = () => InstallDrivers(_drvUpdates),
            });
            if (_drvInstalling) items.Add(ChangeItem.Note("Windows Update: " + (_drvProgress ?? "working…") + "  Keep AllScope open until it's done.", 0));
            if (_drvUpdates != null)
                foreach (var u in _drvUpdates.Where(x => v.Search.Matches(x.Title, x.Class, x.Model)))
                {
                    var upd = u;
                    items.Add(new ChangeItem
                    {
                        Dot = Theme.Good, Title = u.Title, Line2 = (u.Class ?? "Driver") + (u.Model != null ? " · for " + u.Model : "") + (u.Bytes > 0 ? " · " + Theme.Bytes(u.Bytes) : ""),
                        Right = u.Date.HasValue ? u.Date.Value.ToString("MMM yyyy") : null, Right2 = u.Installed ? u.Result : "newer driver available", RightColor = Theme.Good, Faded = u.Installed,
                        Button = u.Installed || _drvInstalling ? null : "Install", ButtonColor = Theme.Good, Click = () => InstallDrivers(new List<DriverUpdate> { upd }),
                    });
                }

            if (_drivers != null) { AddDriverHealth(items); AddVendorUpdaters(items); }

            if (_drivers == null)
            {
                items.Add(ChangeItem.Note(_drvLoading ? "Reading your drivers…" : _drvError ?? "Reading your drivers…", 0));
                v.List.SetItems(items);
                v.SetStatus(_drvLoading ? "Reading drivers…" : "", Theme.TextDim);
                return;
            }
            var shown = _drivers.Where(d => (_drvShowInbox || !d.Inbox) && v.Search.Matches(d.Device, d.Provider, d.Class, d.Version, d.Inf, ClassNames.ContainsKey(d.Class) ? ClassNames[d.Class] : null))
                .GroupBy(d => d.Device + "|" + d.Version).Select(gr => gr.First()).ToList();
            // the ones people actually update first
            string[] order = { "DISPLAY", "NET", "MEDIA", "SYSTEM", "BLUETOOTH", "HIDCLASS", "USB", "DISKDRIVE", "SCSIADAPTER" };
            foreach (var grp in shown.GroupBy(d => ClassNames.ContainsKey(d.Class) ? ClassNames[d.Class] : (d.Class.Length > 0 ? char.ToUpper(d.Class[0]) + d.Class.Substring(1).ToLowerInvariant() : "Other"))
                .OrderBy(gr => { int i = Array.FindIndex(order, o => gr.Any(d => d.Class == o)); return i < 0 ? 99 : i; }).ThenBy(gr => gr.Key))
            {
                items.Add(ChangeItem.Header(grp.Key.ToUpperInvariant() + "  ·  " + grp.Count(), null, 0));
                foreach (var d in grp.OrderByDescending(x => x.AgeDays))
                {
                    var drv = d;
                    int age = d.AgeDays;
                    bool old = age > 3 * 365, oldish = age > 2 * 365;
                    var upd = _drvUpdates != null ? _drvUpdates.FirstOrDefault(u => !u.Installed && u.Fits(d)) : null;
                    items.Add(new ChangeItem
                    {
                        Dot = old ? Theme.Warn : oldish ? Color.FromArgb(234, 179, 8) : Theme.Good,
                        Title = d.Device,
                        Line2 = (d.Provider ?? "Unknown maker") + "  ·  version " + (d.Version ?? "?") + (d.Inbox ? "  ·  came with Windows" : "") + (upd != null ? "  ·  NEWER DRIVER AVAILABLE" : ""),
                        Line3 = d.Inf,
                        Right = d.Date.HasValue ? d.Date.Value.ToString("MMM yyyy") : "date unknown",
                        Right2 = age < 0 ? null : age < 60 ? "recent" : age < 730 ? (age / 30) + " months old" : (age / 365) + " years old",
                        RightColor = old ? Theme.Warn : Color.Empty,
                        Button = _drvInstalling ? null : upd != null ? "Install Update" : d.Inbox && _drvUpdates != null ? null : _wuChecking && _afterWu != null ? "Checking…" : "Find Newer",
                        ButtonColor = upd != null ? Theme.Good : Color.Empty,
                        Click = () => { if (upd != null) InstallDrivers(new List<DriverUpdate> { upd }); else FindNewer(drv); },
                    });
                }
            }
            int hidden = _drivers.Count(d => d.Inbox);
            if (!_drvShowInbox && hidden > 0) items.Add(ChangeItem.Note(hidden + " drivers that came with Windows are hidden (Windows Update keeps those current). \"Show Windows' Own Drivers\" lists them.", 0));
            items.Add(ChangeItem.Note("A driver's age is a hint, not a problem by itself: many devices simply never get updates. Graphics drivers are the ones worth keeping current for games." + (_board != null ? " Motherboard: " + _board + "." : ""), 0));
            v.List.SetItems(items);
            int vendor = _drivers.Count(d => !d.Inbox), oldN = _drivers.Count(d => !d.Inbox && d.AgeDays > 3 * 365);
            var gpu = _drivers.FirstOrDefault(d => d.Class == "DISPLAY" && !d.Inbox);
            v.SetStatus(vendor + " device drivers" + (oldN > 0 ? "  ·  " + oldN + " over 3 years old" : "") + (gpu != null ? "  ·  graphics driver from " + (gpu.Date.HasValue ? gpu.Date.Value.ToString("MMM yyyy") : "?") : ""), oldN > 0 ? Theme.Warn : Theme.TextDim);
            _tabs.SetTag(TabStrip.Drivers, _drvUpdates != null && _drvUpdates.Count > 0 ? _drvUpdates.Count.ToString() : null, Theme.Good, Color.Empty);
        }
    }
}
