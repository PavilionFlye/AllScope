using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using DropScope.Core;
using DropScope.Platform;
using LS = AllScope;

namespace DropScope.UI
{
    internal sealed class SetupForm : Form
    {
        public AppSettings Result { get; private set; }
        private readonly AppSettings _src;
        private readonly ComboBox _conn = new ComboBox(), _back = new ComboBox(), _isp = new ComboBox(), _adapter = new ComboBox(), _sens = new ComboBox();
        private readonly Label _nicInfo = new Label();
        private readonly DataGridView _grid = new DataGridView();
        private readonly Label _status = new Label();
        private readonly NumericUpDown _interval = new NumericUpDown(), _timeout = new NumericUpDown();
        private readonly TextBox _folder = new TextBox();
        private readonly CheckBox _tray = new CheckBox(), _resume = new CheckBox();
        private List<NetDiscovery.AdapterChoice> _adapters = new List<NetDiscovery.AdapterChoice>();
        private Button _auto, _find;

        private static readonly string[] ConnNames = { "Ethernet → mesh node → main router", "Ethernet straight into the router", "Ethernet → switch / wall jack → router", "Wi-Fi" };
        private static readonly string[] BackNames = { "Wireless (mesh radio link)", "Wired Ethernet", "MoCA (coax) or powerline", "None / not a mesh" };
        private static readonly string[] IspNames = { "Fiber (ONT)", "Cable (coax modem)", "DSL", "5G / fixed wireless", "Satellite", "Other" };
        private static readonly string[] RoleNames = { "This PC (loopback)", "Mesh node / first hop", "Main router (gateway)", "Other LAN device (info only)", "ISP hop", "Internet server", "App / game service (info only)" };
        private readonly CheckedListBox _services = new CheckedListBox();

        public SetupForm(AppSettings cfg)
        {
            _src = cfg;
            Text = "AllScope – connection monitoring setup";
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(820, 760);
            ShowIcon = false;
            Build();
            AllScope.DarkUi.PrepareDialog(this);
            Load += (s, e) => Init();
        }

        private void Build()
        {
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(920, 846);
            var R = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            // --- your network (top)
            // Containers get their design-time size BEFORE children are placed, so anchors are computed correctly.
            var pNet = new Panel { Dock = DockStyle.Top, Size = new Size(920, 98), Padding = new Padding(10, 8, 10, 0) };
            var g1 = new GroupBox { Text = "Your network", Size = new Size(900, 90), Location = new Point(10, 8) };
            Prep(_conn, ConnNames); Prep(_back, BackNames); Prep(_isp, IspNames);
            Place(g1, L("This PC connects:"), 12, 27, 135); Place(g1, _conn, 150, 23, 300);
            Place(g1, L("Mesh backhaul:"), 470, 27, 110); Place(g1, _back, 585, 23, 300);
            Place(g1, L("Internet service:"), 12, 59, 135); Place(g1, _isp, 150, 55, 300);
            pNet.Controls.Add(g1); g1.Dock = DockStyle.Fill;

            // --- adapter (top)
            var pNic = new Panel { Dock = DockStyle.Top, Size = new Size(920, 104), Padding = new Padding(10, 6, 10, 0) };
            var g2 = new GroupBox { Text = "Network adapter to watch", Size = new Size(900, 98), Location = new Point(10, 6) };
            _adapter.DropDownStyle = ComboBoxStyle.DropDownList;
            Place(g2, _adapter, 12, 23, 876); _adapter.Anchor = R;
            _adapter.SelectedIndexChanged += (s, e) => ShowNic();
            _nicInfo.AutoSize = false; _nicInfo.ForeColor = Theme.Muted;
            Place(g2, _nicInfo, 12, 52, 876, 42); _nicInfo.Anchor = R;
            pNic.Controls.Add(g2); g2.Dock = DockStyle.Fill;

            // --- targets (fill)
            var pTargets = new Panel { Dock = DockStyle.Fill, Size = new Size(920, 346), Padding = new Padding(10, 6, 10, 0) };
            var g3 = new GroupBox { Text = "What to monitor (in path order, from your PC outward)", Size = new Size(900, 340), Location = new Point(10, 6), Padding = new Padding(8, 6, 8, 6) };
            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false; _grid.RowHeadersVisible = false; _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.BackgroundColor = Color.White; _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; _grid.MultiSelect = false;
            _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "On", HeaderText = "On", FillWeight = 25 });
            var roleCol = new DataGridViewComboBoxColumn { Name = "Role", HeaderText = "What it is", FillWeight = 120, FlatStyle = FlatStyle.Flat };
            roleCol.Items.AddRange(RoleNames);
            _grid.Columns.Add(roleCol);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Label", HeaderText = "Label", FillWeight = 120 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Address", HeaderText = "IP address / host", FillWeight = 100 });
            _grid.EditMode = DataGridViewEditMode.EditOnEnter;
            var tb = new Panel { Size = new Size(884, 84) };
            _auto = new Button { Text = "Auto-Detect Router && ISP Hops" };
            _auto.Click += async (s, e) => await AutoDetect();
            _find = new Button { Text = "Find My Mesh Node..." };
            _find.Click += (s, e) => FindNode();
            var add = new Button { Text = "Add Row" };
            add.Click += (s, e) => { int i = _grid.Rows.Add(true, RoleNames[(int)TargetRole.LanDevice], "Device", ""); _grid.CurrentCell = _grid.Rows[i].Cells[3]; };
            var del = new Button { Text = "Remove Row" };
            del.Click += (s, e) => { if (_grid.CurrentRow != null) _grid.Rows.Remove(_grid.CurrentRow); };
            var up = new Button { Text = "▲" }; up.Click += (s, e) => MoveRow(-1);
            var dn = new Button { Text = "▼" }; dn.Click += (s, e) => MoveRow(1);
            Place(tb, _auto, 0, 6, 210, 28); Place(tb, _find, 216, 6, 160, 28); Place(tb, add, 382, 6, 90, 28); Place(tb, del, 478, 6, 100, 28);
            Place(tb, up, 584, 6, 34, 28); Place(tb, dn, 622, 6, 34, 28);
            _status.AutoSize = false; _status.ForeColor = Theme.Muted;
            _status.Text = "The mesh node your PC plugs into is the most important one to add: it separates PC-side problems (adapter, cable, node) from backhaul/router problems.";
            Place(tb, _status, 0, 40, 876, 42); _status.Anchor = R;
            g3.Controls.Add(_grid); g3.Controls.Add(tb); tb.Dock = DockStyle.Bottom;
            pTargets.Controls.Add(g3); g3.Dock = DockStyle.Fill;

            // --- options (bottom)
            var pOpt = new Panel { Dock = DockStyle.Bottom, Size = new Size(920, 124), Padding = new Padding(10, 6, 10, 0) };
            var g4 = new GroupBox { Text = "Options", Size = new Size(900, 118), Location = new Point(10, 6) };
            _interval.Minimum = 250; _interval.Maximum = 10000; _interval.Increment = 250;
            _timeout.Minimum = 250; _timeout.Maximum = 5000; _timeout.Increment = 250;
            Prep(_sens, new[] { "Low (only big problems)", "Normal", "High (smaller spikes count)" });
            Place(g4, L("Ping every (ms):"), 12, 26, 110); Place(g4, _interval, 125, 22, 80);
            Place(g4, L("Timeout (ms):"), 230, 26, 95); Place(g4, _timeout, 328, 22, 80);
            Place(g4, L("Sensitivity:"), 435, 26, 80); Place(g4, _sens, 518, 22, 250);
            Place(g4, L("Save data in:"), 12, 58, 110); Place(g4, _folder, 125, 55, 660); _folder.Anchor = R;
            var browse = new Button { Text = "Browse..." };
            browse.Click += (s, e) => { using (var d = new FolderBrowserDialog { SelectedPath = _folder.Text }) if (d.ShowDialog(this) == DialogResult.OK) _folder.Text = d.SelectedPath; };
            Place(g4, browse, 792, 53, 96, 27); browse.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tray.Text = "Minimizing keeps monitoring in the system tray"; _tray.AutoSize = true;
            _resume.Text = "Start connection monitoring automatically when AllScope opens"; _resume.AutoSize = true;
            Place(g4, _tray, 12, 88, 380); Place(g4, _resume, 12, 88, 520);
            _tray.Visible = false;   // AllScope's own tray setting covers this
            pOpt.Controls.Add(g4); g4.Dock = DockStyle.Fill;

            // --- common services (bottom, above the options): unticked until you pick the ones you use
            var pSvc = new Panel { Dock = DockStyle.Bottom, Size = new Size(920, 126), Padding = new Padding(10, 6, 10, 0) };
            var g5 = new GroupBox { Text = "Also watch these services (optional: tick the ones you use)", Size = new Size(900, 120), Location = new Point(10, 6), Padding = new Padding(8, 4, 8, 6) };
            _services.CheckOnClick = true; _services.MultiColumn = true; _services.ColumnWidth = 175; _services.BorderStyle = BorderStyle.None;
            _services.IntegralHeight = false;
            foreach (var kv in CommonServices.All) _services.Items.Add(kv.Key, false);
            var svcNote = new Label { AutoSize = false, Dock = DockStyle.Bottom, Height = 20, ForeColor = Theme.Muted,
                Text = "Shown on the graph and table so you can see if that service drops. They don't change the diagnosis; ones that ignore pings are left out." };
            _services.Dock = DockStyle.Fill;
            g5.Controls.Add(_services); g5.Controls.Add(svcNote);
            pSvc.Controls.Add(g5); g5.Dock = DockStyle.Fill;

            // --- buttons (bottom)
            var pBtn = new Panel { Dock = DockStyle.Bottom, Size = new Size(920, 48) };
            var ok = new Button { Text = "Save", Anchor = AnchorStyles.Top | AnchorStyles.Right };
            ok.Click += (s, e) => { if (Collect()) { DialogResult = DialogResult.OK; Close(); } };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Place(pBtn, cancel, 700, 10, 100, 28); Place(pBtn, ok, 808, 10, 100, 28);
            AcceptButton = ok; CancelButton = cancel;

            // dock order: fill first, then bottoms (inner→outer), then tops (inner→outer)
            Controls.Add(pTargets);
            Controls.Add(pSvc);
            Controls.Add(pOpt);
            Controls.Add(pBtn);
            Controls.Add(pNic);
            Controls.Add(pNet);
        }

        private static void Place(Control parent, Control c, int x, int y, int w, int h = -1)
        {
            c.Location = new Point(x, y);
            if (h > 0) c.Size = new Size(w, h); else c.Width = w;
            parent.Controls.Add(c);
        }

        private static Label L(string t) { return new Label { Text = t, AutoSize = false, Height = 20 }; }
        private static void Prep(ComboBox c, string[] items) { c.DropDownStyle = ComboBoxStyle.DropDownList; c.Items.AddRange(items); }

        private void Init()
        {
            _conn.SelectedIndex = (int)_src.Topology.Connection;
            _back.SelectedIndex = (int)_src.Topology.Backhaul;
            _isp.SelectedIndex = Math.Min(IspNames.Length - 1, (int)_src.Topology.Isp);
            _interval.Value = Math.Max(250, Math.Min(10000, _src.IntervalMs));
            _timeout.Value = Math.Max(250, Math.Min(5000, _src.TimeoutMs));
            _sens.SelectedIndex = _src.Sensitivity < 0.85 ? 0 : _src.Sensitivity > 1.2 ? 2 : 1;
            _folder.Text = _src.EffectiveDataFolder;
            _tray.Checked = _src.MinimizeToTray;
            _resume.Checked = _src.ResumeMonitoringOnLaunch;
            try { _adapters = NetDiscovery.Adapters(); } catch (Exception ex) { _status.Text = "Couldn't list adapters: " + ex.Message; }
            foreach (var a in _adapters) _adapter.Items.Add(a.ToString());
            int sel = _adapters.FindIndex(a => a.Id == _src.AdapterId);
            if (sel < 0) sel = _adapters.FindIndex(a => a.IsDefaultRoute);
            if (sel < 0 && _adapters.Count > 0) sel = 0;
            if (sel >= 0) _adapter.SelectedIndex = sel;
            foreach (var t in _src.Targets)
            {
                // the common services live in their own checklist, not the grid
                int ci = t.Role == TargetRole.Service ? Array.FindIndex(CommonServices.All, kv => string.Equals(kv.Value, t.Address, StringComparison.OrdinalIgnoreCase)) : -1;
                if (ci >= 0) { _services.SetItemChecked(ci, t.Enabled); continue; }
                AddRow(t);
            }
            if (_src.Targets.Count == 0) BeginInvoke((Action)(async () => await AutoDetect()));
        }

        private void AddRow(TargetInfo t)
        {
            _grid.Rows.Add(t.Enabled, RoleNames[(int)t.Role], t.Label, t.Address);
        }

        private void MoveRow(int d)
        {
            var r = _grid.CurrentRow;
            if (r == null) return;
            int i = r.Index, j = i + d;
            if (j < 0 || j >= _grid.Rows.Count) return;
            _grid.Rows.RemoveAt(i);
            _grid.Rows.Insert(j, r);
            _grid.CurrentCell = _grid.Rows[j].Cells[2];
        }

        private NetDiscovery.AdapterChoice SelectedAdapter { get { return _adapter.SelectedIndex >= 0 && _adapter.SelectedIndex < _adapters.Count ? _adapters[_adapter.SelectedIndex] : null; } }

        private void ShowNic()
        {
            var a = SelectedAdapter;
            if (a == null) { _nicInfo.Text = ""; return; }
            try
            {
                var n = NetDiscovery.ReadNicInfo(a.Nic);
                var parts = new List<string>();
                parts.Add(n.Description);
                if (!string.IsNullOrEmpty(n.DriverVersion)) parts.Add("driver " + n.DriverVersion + (string.IsNullOrEmpty(n.DriverDate) ? "" : " (" + n.DriverDate + ")"));
                if (n.StartSpeedMbps > 0) parts.Add("link " + (n.StartSpeedMbps >= 1000 ? (n.StartSpeedMbps / 1000).ToString("0.#") + " Gbps" : n.StartSpeedMbps.ToString("0") + " Mbps"));
                if (n.EeeEnabled.HasValue) parts.Add("Energy Efficient Ethernet " + (n.EeeEnabled.Value ? "ON" : "off"));
                if (n.PowerSavingAllowed.HasValue) parts.Add("power saving " + (n.PowerSavingAllowed.Value ? "allowed" : "disabled"));
                if (!string.IsNullOrEmpty(n.ServiceName)) parts.Add("log source " + n.ServiceName);
                parts.Add("IP " + a.LocalIp + (a.Gateway != null ? ", gateway " + a.Gateway : ", no gateway"));
                string known = EventClassifier.KnownNicIssue(n.Description);
                _nicInfo.Text = string.Join(" · ", parts) + (known != null ? "\nNote: " + known : "");
                _nicInfo.ForeColor = known != null ? Theme.Warn : Theme.Muted;
                if (n.IsWireless && _conn.SelectedIndex != (int)ConnectionType.WiFi) _status.Text = "This adapter is Wi-Fi. If the PC really connects over Wi-Fi, set 'This PC connects' to Wi-Fi.";
            }
            catch (Exception ex) { _nicInfo.Text = ex.Message; }
        }

        private async Task AutoDetect()
        {
            var a = SelectedAdapter;
            if (a == null) { _status.Text = "Pick an adapter first."; return; }
            _auto.Enabled = false;
            _status.Text = "Tracing the route to the internet (takes up to ~20 s)...";
            try
            {
                string nodeIp = null;
                foreach (DataGridViewRow r in _grid.Rows)
                    if ((r.Cells[1].Value as string) == RoleNames[(int)TargetRole.MeshNode]) nodeIp = r.Cells[3].Value as string;
                var gw = a.Gateway;
                var hops = await Task.Run(() => NetDiscovery.Traceroute(IPAddress.Parse("1.1.1.1"), 10, 1000));
                var list = NetDiscovery.SuggestTargets(gw, hops, nodeIp);
                _grid.Rows.Clear();
                foreach (var t in list) AddRow(t);
                int isp = list.Count(t => t.Role == TargetRole.IspHop);
                string route = string.Join("  →  ", hops.Where(h => h.Address != null).Take(5).Select(h => h.Address.ToString()));
                _status.Text = "Route: " + (route.Length > 0 ? route : "(no replies)") + ".  Found " + (gw != null ? "router " + gw : "no router") + " and " + isp + " ISP hop(s)." +
                               (nodeIp == null && _conn.SelectedIndex == (int)ConnectionType.EthernetViaMesh ? "  Next: click 'Find my mesh node...'." : "");
                _status.ForeColor = Theme.Text;
            }
            catch (Exception ex) { _status.Text = "Auto-detect failed: " + ex.Message; }
            finally { _auto.Enabled = true; }
        }

        private void FindNode()
        {
            var a = SelectedAdapter;
            if (a == null) { _status.Text = "Pick an adapter first."; return; }
            using (var f = new NodeFinderForm(a))
            {
                if (f.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(f.SelectedIp)) return;
                DataGridViewRow existing = null;
                foreach (DataGridViewRow r in _grid.Rows)
                    if ((r.Cells[1].Value as string) == RoleNames[(int)TargetRole.MeshNode]) existing = r;
                if (existing != null) { existing.Cells[3].Value = f.SelectedIp; existing.Cells[0].Value = true; }
                else
                {
                    int pos = 0;
                    for (int i = 0; i < _grid.Rows.Count; i++) if ((_grid.Rows[i].Cells[1].Value as string) == RoleNames[(int)TargetRole.Loopback]) pos = i + 1;
                    _grid.Rows.Insert(pos, true, RoleNames[(int)TargetRole.MeshNode], "Mesh node (my PC's)", f.SelectedIp);
                }
                _status.Text = "Mesh node set to " + f.SelectedIp + ".";
            }
        }

        /// <summary>Waits for <paramref name="t"/> with the window disabled, keeping it painted.</summary>
        private T Wait<T>(Task<T> t, string what)
        {
            string title = Text;
            Enabled = false; UseWaitCursor = true; Text = what;
            try { while (!t.IsCompleted) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } }
            finally { Enabled = true; UseWaitCursor = false; Text = title; }
            return t.Result;
        }

        /// <summary>
        /// Internet servers and game services that never answer pings (Riot's game servers, for one) would show as lost the
        /// whole time. Offers the last hop on the way to them that does answer, which has nearly the same ping. False keeps
        /// the user in this window.
        /// </summary>
        private bool CheckSilentServers(List<TargetInfo> targets)
        {
            var check = targets.Where(t => t.Enabled && (t.Role == TargetRole.Internet || t.Role == TargetRole.Service))
                .Select(t => new { T = t, Ip = NetDiscovery.Resolve(t.Address) })
                .Where(x => x.Ip != null && x.Ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !NetDiscovery.IsPrivate(x.Ip))
                .ToList();
            if (check.Count == 0) return true;
            var answers = Wait(Task.WhenAll(check.Select(x => NetDiscovery.AnswersPings(x.Ip))), "AllScope – checking that the servers answer pings…");
            for (int i = 0; i < check.Count; i++)
            {
                if (answers[i]) continue;
                var t = check[i].T;
                string name = t.Label.Length > 0 && t.Label != t.Address ? t.Label + " (" + t.Address + ")" : t.Address;
                var route = Wait(NetDiscovery.QuickRoute(check[i].Ip), "AllScope – looking at the route to " + t.Address + "…");
                var hop = NetDiscovery.StandIn(route);
                if (hop != null)
                {
                    string ms = hop.RttMs >= 0 ? " (" + hop.RttMs + " ms right now)" : "";
                    if (LS.DarkDialog.Confirm(this, name + " doesn't answer pings",
                        "Some servers ignore pings on purpose (Riot's game servers do), so AllScope would show it as lost the whole time, even while the game plays fine.\n\n" +
                        "The last stop on the way to it that does answer is " + hop.Address + ms + ". It's on the same route, just before the server, so its ping is within a few milliseconds of the server's, and it drops when the route to the server drops.",
                        null, "Ping That Instead", LS.Theme.Good, "Keep " + t.Address))
                    {
                        string was = t.Address;
                        t.Address = hop.Address.ToString();
                        t.Label = (t.Label.Length > 0 && t.Label != was ? t.Label : was) + " (last hop before it)";
                        t.Mac = "";
                    }
                }
                else if (!LS.DarkDialog.Confirm(this, name + " doesn't answer pings",
                    "It ignores pings, and nothing further along the route answers either, so AllScope would show it as lost the whole time. Some servers do that on purpose.\n\nKeep it anyway, or go back and pick another address?",
                    null, "Keep It", LS.Theme.Warn, "Go Back"))
                    return false;
            }
            return true;
        }

        private bool Collect()
        {
            _grid.EndEdit();
            var a = SelectedAdapter;
            if (a == null) { MessageBox.Show(this, "Pick the network adapter to watch."); return false; }
            var targets = new List<TargetInfo>();
            var ids = new HashSet<string>();
            foreach (DataGridViewRow r in _grid.Rows)
            {
                string addr = (r.Cells[3].Value as string ?? "").Trim();
                if (addr.Length == 0) continue;
                int ri = Array.IndexOf(RoleNames, r.Cells[1].Value as string);
                var role = ri >= 0 ? (TargetRole)ri : TargetRole.Internet;
                string label = (r.Cells[2].Value as string ?? "").Trim();
                if (label.Length == 0) label = addr;
                string id = role.ToString().ToLowerInvariant().Substring(0, Math.Min(4, role.ToString().Length)) + targets.Count;
                while (!ids.Add(id)) id += "x";
                bool on = r.Cells[0].Value is bool ? (bool)r.Cells[0].Value : true;
                var was = _src.Targets.FirstOrDefault(t => t.Role == role && string.Equals(t.Address, addr, StringComparison.OrdinalIgnoreCase));
                targets.Add(new TargetInfo(id, role, label, addr) { Enabled = on, Mac = was?.Mac ?? "" });
            }
            for (int i = 0; i < CommonServices.All.Length; i++)
            {
                if (!_services.GetItemChecked(i)) continue;
                var kv = CommonServices.All[i];
                if (targets.Any(t => string.Equals(t.Address, kv.Value, StringComparison.OrdinalIgnoreCase))) continue;
                string id = "svc" + targets.Count;
                while (!ids.Add(id)) id += "x";
                targets.Add(new TargetInfo(id, TargetRole.Service, kv.Key, kv.Value));
            }
            if (!targets.Any(t => t.Enabled && (t.Role == TargetRole.Gateway || t.Role == TargetRole.Internet)))
            {
                MessageBox.Show(this, "Add at least the router (gateway) or one internet server.", "AllScope"); return false;
            }
            var bad = targets.Where(t => t.Enabled && NetDiscovery.Resolve(t.Address) == null).Select(t => t.Address).ToList();
            if (bad.Count > 0 && MessageBox.Show(this, "These addresses don't resolve right now:\n" + string.Join("\n", bad) + "\n\nSave anyway?", "AllScope", MessageBoxButtons.YesNo) != DialogResult.Yes) return false;
            if (!CheckSilentServers(targets)) return false;
            // keep path order: loopback, node, gateway, lan, isp, internet
            targets = targets.OrderBy(t => t.Role == TargetRole.LanDevice ? 2.5 : (double)(int)t.Role).ToList();
            var res = new AppSettings
            {
                Topology = new Topology { Connection = (ConnectionType)_conn.SelectedIndex, Backhaul = (BackhaulType)_back.SelectedIndex, Isp = (IspType)_isp.SelectedIndex },
                Targets = targets,
                IntervalMs = (int)_interval.Value,
                TimeoutMs = (int)_timeout.Value,
                Sensitivity = _sens.SelectedIndex == 0 ? 0.7 : _sens.SelectedIndex == 2 ? 1.4 : 1.0,
                AdapterId = a.Id,
                DataFolder = _folder.Text.Trim() == SessionIO.DefaultRoot() ? "" : _folder.Text.Trim(),
                SetupDone = true,
                MinimizeToTray = _tray.Checked,
                ResumeMonitoringOnLaunch = _resume.Checked,
                LastSessionFolder = _src.LastSessionFolder
            };
            if (res.Topology.Connection == ConnectionType.EthernetViaMesh && !targets.Any(t => t.Role == TargetRole.MeshNode && t.Enabled))
            {
                if (MessageBox.Show(this, "No mesh node is set. Without it, AllScope can't tell a bad cable/adapter/node apart from a backhaul or router problem.\n\nSave anyway?", "AllScope", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            }
            Result = res;
            return true;
        }
    }
}
