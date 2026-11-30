using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>A device seen on the home network.</summary>
    internal sealed class NetDevice
    {
        public string Ip, Mac, Name, Vendor;
        public DateTime FirstSeen, LastSeen;
        public double PingMs = -1;
        public bool IsGateway, IsThisPc, New;
        public bool RandomMac { get { return Mac != null && Mac.Length >= 2 && "26AEae".IndexOf(Mac[1]) >= 0; } }   // "locally administered": phones' private Wi-Fi addresses
        public string Label { get { return !string.IsNullOrEmpty(Name) ? Name : Vendor != null ? Vendor + " device" : RandomMac ? "Phone or laptop (private address)" : "Unknown device"; } }
        public string Line() { return Ip + "\t" + Mac + "\t" + (Name ?? "") + "\t" + (Vendor ?? "") + "\t" + FirstSeen.ToUniversalTime().Ticks + "\t" + LastSeen.ToUniversalTime().Ticks; }
        public static NetDevice Parse(string l)
        {
            var p = l.Split('\t'); long a, b;
            if (p.Length < 6 || !long.TryParse(p[4], out a) || !long.TryParse(p[5], out b)) return null;
            return new NetDevice { Ip = p[0], Mac = p[1], Name = p[2].Length > 0 ? p[2] : null, Vendor = p[3].Length > 0 ? p[3] : null, FirstSeen = new DateTime(a, DateTimeKind.Utc).ToLocalTime(), LastSeen = new DateTime(b, DateTimeKind.Utc).ToLocalTime() };
        }
    }

    /// <summary>
    /// Finds the devices on your network: a quick ping of every address on this PC's subnet fills Windows' neighbour
    /// (ARP) table, which gives each device's hardware address; the maker comes from the first half of that address,
    /// the name from your router's DNS where it has one. Known devices are remembered so new ones stand out.
    /// </summary>
    internal static class NetScan
    {
        // first 3 bytes of the hardware address -> maker, from the IEEE's public registry (downloaded once, kept)
        static Dictionary<string, string> _oui;
        static string OuiFile { get { return Path.Combine(AppPaths.DataDir, "oui.csv"); } }

        /// <summary>Loads the IEEE list, downloading it (about 3 MB) the first time or when it's over 90 days old.</summary>
        public static void LoadOui()
        {
            if (_oui != null) return;
            try
            {
                if (!File.Exists(OuiFile) || (DateTime.Now - File.GetLastWriteTime(OuiFile)).TotalDays > 90)
                    using (var wc = new WebClient()) { wc.Headers["User-Agent"] = "AllScope"; wc.DownloadFile("https://standards-oui.ieee.org/oui/oui.csv", OuiFile + ".tmp"); File.Copy(OuiFile + ".tmp", OuiFile, true); File.Delete(OuiFile + ".tmp"); }
            }
            catch { }
            try { if (File.Exists(OuiFile)) _oui = ParseOui(File.ReadAllText(OuiFile)); } catch { }
            if (_oui == null) _oui = new Dictionary<string, string>();
        }

        /// <summary>"Registry,Assignment,Organization Name,Organization Address" rows. Pure, for tests.</summary>
        public static Dictionary<string, string> ParseOui(string csv)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in csv.Split('\n'))
            {
                var m = Regex.Match(line, @"^MA-L,([0-9A-Fa-f]{6}),(""(?:[^""]|"""")*""|[^,]*)");
                if (!m.Success) continue;
                string name = m.Groups[2].Value.Trim();
                if (name.StartsWith("\"")) name = name.Substring(1, name.Length - 2).Replace("\"\"", "\"");
                d[m.Groups[1].Value] = Tidy(name);
            }
            return d;
        }

        /// <summary>"Samsung Electronics Co.,Ltd" -> "Samsung Electronics".</summary>
        internal static string Tidy(string n)
        {
            n = Regex.Replace(n, @"[,.]?\s*(Co\.?,?\s*Ltd\.?|Corporation|Corp\.?|Inc\.?|Ltd\.?|LLC|GmbH|Limited|S\.A\.|B\.V\.|AG|Technologies|Technology)\s*$", "", RegexOptions.IgnoreCase).Trim().TrimEnd(',', '.').Trim();
            n = Regex.Replace(n, @"[,.]?\s*(Co\.?,?\s*Ltd\.?|Corporation|Corp\.?|Inc\.?|Ltd\.?|LLC|GmbH|Limited)\s*$", "", RegexOptions.IgnoreCase).Trim().TrimEnd(',', '.').Trim();
            return n.Length > 0 ? n : null;
        }

        public static string Vendor(string mac)
        {
            if (string.IsNullOrEmpty(mac) || _oui == null) return null;
            string k = Regex.Replace(mac, "[^0-9A-Fa-f]", "");
            if (k.Length < 6) return null;
            string v; return _oui.TryGetValue(k.Substring(0, 6), out v) ? v : null;
        }

        /// <summary>"arp -a" lines: IP, then a hardware address. Pure, for tests.</summary>
        public static List<KeyValuePair<string, string>> ParseArp(string text)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (Match m in Regex.Matches(text ?? "", @"(\d{1,3}(?:\.\d{1,3}){3})\s+([0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})"))
            {
                string ip = m.Groups[1].Value, mac = m.Groups[2].Value.Replace(':', '-').ToLowerInvariant();
                if (mac == "ff-ff-ff-ff-ff-ff" || mac.StartsWith("01-00-5e") || mac.StartsWith("33-33") || ip.EndsWith(".255") || ip.StartsWith("224.") || ip.StartsWith("239.")) continue;
                if (!list.Any(x => x.Key == ip)) list.Add(new KeyValuePair<string, string>(ip, mac));
            }
            return list;
        }

        public static List<NetDevice> Scan(List<NetDevice> known, Action<string> progress)
        {
            var nic = DownloadProbe.MainAdapter();
            if (nic == null) throw new Exception("No network connection found.");
            var props = nic.GetIPProperties();
            var v4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (v4 == null) throw new Exception("This PC has no IPv4 address on " + nic.Description + ".");
            string gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString();
            byte[] ip = v4.Address.GetAddressBytes();
            int prefix = 24; try { prefix = v4.PrefixLength; } catch { }
            prefix = Math.Max(22, Math.Min(30, prefix));   // never sweep more than ~1000 addresses
            uint me = (uint)(ip[0] << 24 | ip[1] << 16 | ip[2] << 8 | ip[3]), mask = prefix == 0 ? 0 : 0xFFFFFFFF << (32 - prefix);
            uint net = me & mask, count = ~mask;
            progress?.Invoke("Saying hello to " + (count - 1) + " addresses…");
            var ouiTask = Task.Run(() => LoadOui());
            var pings = new Dictionary<string, double>();
            var tasks = new List<Task>();
            for (uint h = 1; h < count; h++)
            {
                uint a = net | h;
                var addr = new IPAddress(new[] { (byte)(a >> 24), (byte)(a >> 16), (byte)(a >> 8), (byte)a });
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        using (var p = new Ping())
                        {
                            var r = await p.SendPingAsync(addr, 700);
                            if (r.Status == IPStatus.Success) lock (pings) pings[addr.ToString()] = r.RoundtripTime;
                        }
                    }
                    catch { }
                }));
            }
            Task.WaitAll(tasks.ToArray(), 8000);
            progress?.Invoke("Reading the neighbour table…");
            string arp; Shell.Run("arp.exe", "-a -N " + v4.Address, out arp);
            var found = ParseArp(arp).Where(kv => InNet(kv.Key, net, mask)).ToList();
            string myMac = string.Join("-", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("x2")));
            if (!found.Any(kv => kv.Key == v4.Address.ToString())) found.Add(new KeyValuePair<string, string>(v4.Address.ToString(), myMac));
            progress?.Invoke("Looking up names and makers…");
            ouiTask.Wait(20000);
            var now = DateTime.Now;
            var list = new List<NetDevice>();
            Parallel.ForEach(found, new ParallelOptions { MaxDegreeOfParallelism = 16 }, kv =>
            {
                string name = null;
                try { var t = Dns.GetHostEntryAsync(kv.Key); if (t.Wait(1500)) name = t.Result.HostName; } catch { }
                if (name == kv.Key) name = null;
                if (name != null) name = Regex.Replace(name, @"\.(lan|local|home|localdomain|home\.arpa|router)$", "", RegexOptions.IgnoreCase);
                var old = known.FirstOrDefault(d => d.Mac == kv.Value) ?? known.FirstOrDefault(d => d.Ip == kv.Key && d.Mac == null);
                var dev = new NetDevice
                {
                    Ip = kv.Key, Mac = kv.Value, Name = name ?? old?.Name, Vendor = Vendor(kv.Value),
                    FirstSeen = old?.FirstSeen ?? now, LastSeen = now, New = old == null && known.Count > 0,
                    IsGateway = kv.Key == gw, IsThisPc = kv.Key == v4.Address.ToString(),
                };
                double ms; lock (pings) dev.PingMs = pings.TryGetValue(kv.Key, out ms) ? ms : -1;
                if (dev.IsThisPc) { dev.Name = Environment.MachineName; dev.New = false; }
                lock (list) list.Add(dev);
            });
            // devices seen before but not answering now stay in the list, greyed
            foreach (var k in known) if (!list.Any(d => d.Mac == k.Mac)) list.Add(k);
            return list.OrderByDescending(d => d.IsThisPc).ThenByDescending(d => d.IsGateway).ThenBy(d => IpKey(d.Ip)).ToList();
        }

        static bool InNet(string ip, uint net, uint mask)
        {
            IPAddress a; if (!IPAddress.TryParse(ip, out a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = a.GetAddressBytes(); uint v = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
            return (v & mask) == net && v != (net | ~mask);
        }

        public static long IpKey(string ip) { IPAddress a; if (!IPAddress.TryParse(ip ?? "", out a)) return long.MaxValue; var b = a.GetAddressBytes(); return b.Length == 4 ? ((long)b[0] << 24 | (long)b[1] << 16 | (long)b[2] << 8 | b[3]) : long.MaxValue; }

        public static List<NetDevice> Demo()
        {
            var n = DateTime.Now;
            return new List<NetDevice>
            {
                new NetDevice { Ip = "192.168.4.20", Mac = "d8-5e-d3-11-22-33", Name = "GAMING-PC", IsThisPc = true, PingMs = 0, FirstSeen = n.AddDays(-40), LastSeen = n },
                new NetDevice { Ip = "192.168.4.1", Mac = "f8-bb-bf-10-20-30", Name = "router", Vendor = "eero", IsGateway = true, PingMs = 2, FirstSeen = n.AddDays(-40), LastSeen = n },
                new NetDevice { Ip = "192.168.4.23", Mac = "f8-bb-bf-10-20-31", Name = "office-node", Vendor = "eero", PingMs = 1, FirstSeen = n.AddDays(-40), LastSeen = n },
                new NetDevice { Ip = "192.168.4.31", Mac = "7c-ed-8d-44-55-66", Name = "Xbox", Vendor = "Microsoft (Xbox)", PingMs = 3, FirstSeen = n.AddDays(-30), LastSeen = n },
                new NetDevice { Ip = "192.168.4.40", Mac = "a4-cf-12-aa-bb-cc", Vendor = "Espressif (smart plug/IoT)", PingMs = 14, FirstSeen = n.AddDays(-12), LastSeen = n },
                new NetDevice { Ip = "192.168.4.52", Mac = "b0-a7-37-01-02-03", Name = "Living-Room-Roku", Vendor = "Roku", PingMs = 5, FirstSeen = n.AddDays(-25), LastSeen = n },
                new NetDevice { Ip = "192.168.4.66", Mac = "2a-11-22-33-44-55", PingMs = 41, FirstSeen = n.AddMinutes(-20), LastSeen = n, New = true },
                new NetDevice { Ip = "192.168.4.70", Mac = "00-11-32-77-88-99", Name = "nas", Vendor = "Synology", PingMs = 1, FirstSeen = n.AddDays(-40), LastSeen = n.AddDays(-3) },
            };
        }
    }

    internal sealed class DevicesView : Control
    {
        public readonly ButtonRow Bar = new ButtonRow { Dock = DockStyle.Top, Height = Theme.S(44) };
        public readonly FlatButton Scan = new FlatButton("Scan the network") { Glyph = "dot", On = true };
        public readonly FlatButton Back = new FlatButton("Back to the map") { Glyph = "back" };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly ChangeList List = new ChangeList { Dock = DockStyle.Fill };

        public DevicesView()
        {
            BackColor = Theme.Panel;
            Bar.AddLeft(Back); Bar.AddLeft(Scan); Bar.AddLeft(_status);
            Controls.Add(List); Controls.Add(Bar);
        }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    internal sealed partial class MainForm
    {
        DevicesView _devView;
        FlatButton _centerBtn;
        List<NetDevice> _devices;
        NetDevice _devSel;
        bool _devScanning;
        string _devProgress;

        string DevFile { get { return Path.Combine(AppPaths.DataDir, "devices.txt"); } }

        void BuildDevices(Control host)
        {
            _devView = new DevicesView { Dock = DockStyle.Fill, Visible = false };
            host.Controls.Add(_devView);
            _devView.BringToFront();
            _devView.Back.Click += (s, e) => { if (_devSel != null) { _devSel = null; ShowDevices(true); } else ShowDevices(false); };
            _mapMode.SelectedChanged += (s, e) => { if (_devView.Visible) ShowDevices(false); };
            _devView.Scan.Click += (s, e) => ScanDevices();
            _devView.Back.BackColor = Theme.Panel;
            try { if (File.Exists(DevFile)) _devices = File.ReadAllLines(DevFile).Select(NetDevice.Parse).Where(d => d != null).ToList(); } catch { }
        }

        void CenterMenu()
        {
            var m = DarkMenus.New();
            var me = DarkMenus.Item("This PC (the map)", () => ShowDevices(false)); me.Checked = _devSel == null; m.Items.Add(me);
            if (_devices != null)
                foreach (var d in _devices.Where(x => !x.IsThisPc).Take(40))
                {
                    var dv = d;
                    var it = DarkMenus.Item(d.Label + "   " + d.Ip + (d.New ? "   NEW" : ""), () => { _devSel = dv; ShowDevices(true); });
                    it.Checked = _devSel == d; m.Items.Add(it);
                }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenus.Item(_devices == null ? "Find the devices on my network…" : "All devices / scan again…", () => { _devSel = null; ShowDevices(true); if (_devices == null) ScanDevices(); }));
            m.Show(_centerBtn, new Point(0, _centerBtn.Height + Theme.S(4)));
        }

        void ShowDevices(bool show)
        {
            if (!show) _devSel = null;
            _devView.Visible = show;
            if (show) _devView.BringToFront();
            _centerBtn.Text = "Center: " + (show ? (_devSel != null ? _devSel.Label : "Devices") : "This PC") + " ▾"; _centerBtn.On = show; _centerBtn.Invalidate(); _liveBar.Relayout();
            RefreshDevices();
        }

        void ScanDevices()
        {
            if (_devScanning) return;
            if (_demo) { _devices = NetScan.Demo(); RefreshDevices(); return; }
            _devScanning = true; _devProgress = "Scanning…"; RefreshDevices();
            var known = _devices ?? new List<NetDevice>();
            Task.Run(() =>
            {
                List<NetDevice> res = null; string err = null;
                try { res = NetScan.Scan(known, msg => { _devProgress = msg; try { BeginInvoke((Action)RefreshDevices); } catch { } }); } catch (Exception ex) { err = ex.Message; }
                BeginInvoke((Action)(() =>
                {
                    _devScanning = false; _devProgress = err;
                    if (res != null)
                    {
                        _devices = res;
                        try { File.WriteAllLines(DevFile, res.Select(d => d.Line())); } catch { }
                        if (_devSel != null) _devSel = res.FirstOrDefault(d => d.Mac == _devSel.Mac);
                    }
                    RefreshDevices();
                }));
            });
        }

        void RefreshDevices()
        {
            if (_devView == null || !_devView.Visible) return;
            var items = new List<ChangeItem>();
            var v = _devView;
            v.Back.Text = _devSel != null ? "All devices" : "Back to the map"; v.Back.Invalidate(); v.Bar.Relayout();
            v.Scan.Text = _devScanning ? "Scanning…" : _devices == null ? "Scan the network" : "Scan again"; v.Scan.Enabled = !_devScanning; v.Scan.Invalidate();
            if (_devSel != null)
            {
                var d = _devSel;
                items.Add(ChangeItem.Header(d.Label.ToUpperInvariant(), d.Ip + "  ·  " + (d.Mac ?? "") + (d.Vendor != null ? "  ·  made by " + d.Vendor : d.RandomMac ? "  ·  private (random) Wi-Fi address" : ""), 0));
                items.Add(new ChangeItem { Dot = d.LastSeen > DateTime.Now.AddMinutes(-10) ? Theme.Good : Theme.TextFaint, Title = d.LastSeen > DateTime.Now.AddMinutes(-10) ? "Online" + (d.PingMs >= 0 ? ", answers in " + d.PingMs.ToString("0") + " ms" : "") : "Not seen since " + d.LastSeen.ToString("MMM d HH:mm"), Line2 = "First seen " + d.FirstSeen.ToString("MMM d, yyyy") });
                // what this PC exchanges with it (the one part of its traffic this PC can see)
                var withPc = new List<string>();
                if (!_demo)
                    foreach (var app in _monitor.Processes.Apps())
                    {
                        long b = app.Endpoints().Where(ep => ep.Ip != null && ep.Ip.Text == d.Ip).Sum(ep => ep.Sent + ep.Recv);
                        if (b > 0) withPc.Add(app.Name + " ↔ " + Theme.Bytes(b));
                    }
                else if (d.Vendor == "Synology") withPc.Add("Explorer ↔ 1.2 GB");
                items.Add(new ChangeItem { Dot = Theme.Accent, Title = "Traffic between this PC and it", Line2 = withPc.Count > 0 ? string.Join("   ", withPc.Take(6)) : "None this session." });
                items.Add(ChangeItem.Header("WHAT IT TALKS TO ON THE INTERNET", null, 0));
                items.Add(ChangeItem.Note("A PC only sees its own traffic: on a home network every device talks to the router directly, so " + d.Label + "'s internet traffic never passes through this PC (that's by design, and the same for any app). To see what other devices talk to, the information has to come from the place all of it passes through:", 0));
                items.Add(new ChangeItem { Dot = Theme.Accent, Title = "Your router", Line2 = "Router and mesh apps (eero, Deco, Nest, ASUS, UniFi) often show usage per device. Check its app first." });
                items.Add(new ChangeItem { Dot = Theme.Accent, Title = "A private DNS server (Pi-hole or AdGuard Home)", Line2 = "Pi-hole or AdGuard Home (on a Raspberry Pi or NAS) logs which companies each device looks up, and blocks trackers house-wide." });
                items.Add(ChangeItem.Note("AllScope deliberately doesn't intercept other devices' traffic (\"ARP spoofing\"): it slows the whole network down, can break things, and security tools rightly treat it as an attack.", 0));
            }
            else
            {
                items.Add(ChangeItem.Header("DEVICES ON YOUR NETWORK" + (_devices != null ? "  ·  " + _devices.Count : ""), _devices == null ? "Press Scan: AllScope says hello to every address on your network and lists what answers, with its maker and name. Nothing is changed and nothing leaves your network." : "Pick one to see what AllScope knows about it. New devices (not seen in earlier scans) are marked.", 0));
                if (_devices != null)
                    foreach (var d in _devices)
                    {
                        var dv = d; bool online = d.LastSeen > DateTime.Now.AddMinutes(-10);
                        items.Add(new ChangeItem
                        {
                            Dot = d.New ? Theme.Warn : online ? Theme.Good : Theme.TextFaint, Accent = d.New ? Theme.Warn : Color.Empty, Faded = !online,
                            Title = d.Label + (d.IsThisPc ? "  (this PC)" : d.IsGateway ? "  (router)" : ""),
                            Line2 = d.Ip + "  ·  " + (d.Vendor ?? (d.RandomMac ? "private Wi-Fi address" : "maker unknown")) + (d.Name != null && d.Vendor != null ? "" : ""),
                            Line3 = d.Mac,
                            Right = d.New ? "NEW" : online ? (d.PingMs >= 0 ? d.PingMs.ToString("0") + " ms" : "online") : "last seen " + d.LastSeen.ToString("MMM d"), RightColor = d.New ? Theme.Warn : Color.Empty,
                            Right2 = "since " + d.FirstSeen.ToString("MMM d"),
                            Button = d.IsThisPc ? "Show the map" : "Details", Click = () => { if (dv.IsThisPc) ShowDevices(false); else { _devSel = dv; ShowDevices(true); } },
                        });
                    }
                if (_devices != null && _devices.Any(d => d.New)) items.Add(ChangeItem.Note("A NEW device is one this PC hasn't seen in an earlier scan: a guest's phone, a new gadget, or (rarely) someone on your Wi-Fi who shouldn't be. Check its maker; if you can't place it, change the Wi-Fi password.", 0));
            }
            v.List.SetItems(items);
            v.SetStatus(_devScanning ? _devProgress : _devProgress ?? (_devices != null ? _devices.Count(d => d.LastSeen > DateTime.Now.AddMinutes(-10)) + " online" : ""), _devScanning ? Theme.Accent : Theme.TextDim);
        }
    }
}
