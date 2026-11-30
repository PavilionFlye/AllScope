using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DropScope.Platform;

namespace DropScope.UI
{
    internal sealed class NodeFinderForm : Form
    {
        public string SelectedIp { get; private set; }
        private readonly NetDiscovery.AdapterChoice _ad;
        private readonly DataGridView _grid = new DataGridView();
        private readonly Label _status = new Label();
        private readonly CheckBox _sweep = new CheckBox();
        private readonly TextBox _manual = new TextBox();
        private Button _scan;

        public NodeFinderForm(NetDiscovery.AdapterChoice ad)
        {
            _ad = ad;
            Text = "Find the mesh node your PC plugs into";
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(760, 560);
            ShowIcon = false;
            var intro = new Label
            {
                Dock = DockStyle.Top, Height = 76, Padding = new Padding(10, 8, 10, 0),
                Text = "The node your PC's cable goes into is one wired hop away, so it answers faster than the main router (which sits behind the wireless backhaul). " +
                       "AllScope pings every device it can see and flags the most likely one, preferring devices made by the same company as your router. " +
                       "You can also look up the node's IP in your mesh app (device / node details) and type it below."
            };
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 4, 8, 0) };
            _scan = new Button { Text = "Scan my network", AutoSize = true };
            _scan.Click += async (s, e) => await Scan();
            _sweep.Text = "Wake up devices first (pings every address on your subnet once)"; _sweep.Checked = true; _sweep.AutoSize = true; _sweep.Padding = new Padding(10, 5, 0, 0);
            top.Controls.Add(_scan); top.Controls.Add(_sweep);
            _grid.Dock = DockStyle.Fill; _grid.ReadOnly = true; _grid.AllowUserToAddRows = false; _grid.RowHeadersVisible = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect; _grid.MultiSelect = false; _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.BackgroundColor = Color.White;
            foreach (var c in new[] { "IP address", "MAC address", "Same maker as router", "Response (median)", "Replies", "Note" }) _grid.Columns.Add(c.Replace(" ", ""), c);
            _grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) Accept(_grid.Rows[e.RowIndex].Cells[0].Value as string); };
            _grid.SelectionChanged += (s, e) => { if (_grid.CurrentRow != null) _manual.Text = _grid.CurrentRow.Cells[0].Value as string; };
            _status.Dock = DockStyle.Bottom; _status.Height = 26; _status.ForeColor = Theme.Muted; _status.Padding = new Padding(10, 5, 0, 0);
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 6, 8, 0) };
            var ok = new Button { Text = "Use this IP", Width = 110 };
            ok.Click += (s, e) => Accept(_manual.Text.Trim());
            var cancel = new Button { Text = "Cancel", Width = 90, DialogResult = DialogResult.Cancel };
            _manual.Width = 160;
            bottom.Controls.Add(ok); bottom.Controls.Add(_manual); bottom.Controls.Add(new Label { Text = "Mesh node IP:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }); bottom.Controls.Add(cancel);
            Controls.Add(_grid); Controls.Add(top); Controls.Add(intro); Controls.Add(_status); Controls.Add(bottom);
            AllScope.DarkUi.PrepareDialog(this);
            CancelButton = cancel;
            Shown += async (s, e) => await Scan();
        }

        private void Accept(string ip)
        {
            System.Net.IPAddress a;
            if (string.IsNullOrEmpty(ip) || !System.Net.IPAddress.TryParse(ip, out a)) { MessageBox.Show(this, "Enter or pick a valid IPv4 address."); return; }
            SelectedIp = ip;
            DialogResult = DialogResult.OK;
            Close();
        }

        private async System.Threading.Tasks.Task Scan()
        {
            _scan.Enabled = false;
            _grid.Rows.Clear();
            try
            {
                var list = await NetDiscovery.ScanLan(_ad, _sweep.Checked, msg => { try { BeginInvoke((Action)(() => _status.Text = msg)); } catch { } });
                foreach (var d in list)
                {
                    string note = d.IsGateway ? "main router (gateway)" : d.Likely ? "← most likely your node" : d.Replies == 0 ? "doesn't answer pings" : "";
                    int i = _grid.Rows.Add(d.Address.ToString(), d.Mac, d.SameVendorAsRouter ? "yes" : "", d.MedianMs >= 0 ? d.MedianMs + " ms" : "—", d.Replies + "/6", note);
                    if (d.Likely) { _grid.Rows[i].DefaultCellStyle.BackColor = Color.FromArgb(16, 52, 40); _grid.Rows[i].Selected = true; _manual.Text = d.Address.ToString(); }
                    if (d.IsGateway) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Muted;
                }
                var likely = list.FirstOrDefault(d => d.Likely);
                _status.Text = list.Count + " devices found." + (likely != null ? " Best guess: " + likely.Address + ". Confirm it in your mesh app if you can." : " No obvious node; check your mesh app for the node's IP.");
            }
            catch (Exception ex) { _status.Text = "Scan failed: " + ex.Message; }
            finally { _scan.Enabled = true; }
        }
    }
}
