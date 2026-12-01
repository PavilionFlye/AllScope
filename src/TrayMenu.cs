using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    // The tray icon's right-click menu. It's rebuilt each time it opens, so it always shows what's
    // going on right now and only offers what makes sense at that moment.
    internal sealed partial class MainForm
    {
        void FillTrayMenu()
        {
            var m = _trayMenu;
            m.SuspendLayout();
            m.Items.Clear();

            // what's going on, at a glance
            var head = new ToolStripMenuItem("AllScope " + UpdateCheck.Current.ToString(3)) { Enabled = false, Font = Theme.UiBold };
            m.Items.Add(head);
            foreach (var line in TrayStatusLines()) m.Items.Add(new ToolStripMenuItem(DarkMenus.MenuText(line)) { Enabled = false });
            if (_update != null)
            {
                string nv = _update.Version != null ? _update.Version.ToString(3) : _update.Tag;
                if (SelfUpdate.CanInstall(_update)) m.Items.Add(Item("Update to " + nv + " Now (restarts AllScope)…", (s, e) => { ShowFromTray(); InstallUpdate(); }));
                else m.Items.Add(Item("New Version " + nv + " Is Out: See What's New…", (s, e) => Shell(_update.Url)));
            }
            m.Items.Add(new ToolStripSeparator());

            var open = Item("Open AllScope", (s, e) => ShowFromTray());
            open.Font = Theme.UiBold;
            m.Items.Add(open);
            var go = Item("Go To", null);
            foreach (int id in _tabs.Order)
            {
                int tab = id;
                string name = TabStrip.NameOf(id);
                if (tab == TabStrip.Suggestions && _suggestions.Count > 0) name += "  (" + _suggestions.Count + ")";
                go.DropDownItems.Add(Item(name, (s, e) => { ShowFromTray(); ShowTab(tab); }));
            }
            DarkDropDown(go);
            m.Items.Add(go);
            m.Items.Add(new ToolStripSeparator());

            // network
            m.Items.Add(Item(_monitor.Paused ? "Resume Network Monitoring" : "Pause Network Monitoring", (s, e) => TogglePause()));
            var block = Item("Block an App's Internet", null);
            foreach (var av in TrayApps())
            {
                var app = av.App;
                var rule = _blocks.ForApp(app.Key);
                string label = app.Name + (rule != null ? "   (blocked: click to unblock)" : av.UpRate > 0 ? "   ↑ " + Theme.Rate(av.UpRate) : "");
                block.DropDownItems.Add(Item(label, (s, e) => { ShowFromTray(); if (rule != null) Unblock(rule); else BlockApp(app); }));
            }
            if (block.DropDownItems.Count == 0) block.Enabled = false;
            DarkDropDown(block);
            m.Items.Add(block);
            m.Items.Add(Item("Save a Picture of the Live Map", (s, e) => { ShowFromTray(); ShowTab(TabStrip.LiveMap); BeginInvoke((Action)TakeSnapshot); }));

            // connection
            m.Items.Add(new ToolStripSeparator());
            if (_connView.Monitoring)
            {
                m.Items.Add(Item("Mark a Connection Drop Now", (s, e) => _connView.MarkDrop()));
                m.Items.Add(Item("Stop Connection Monitoring", (s, e) => _connView.StopMonitoring()));
            }
            else m.Items.Add(Item("Start Connection Monitoring", (s, e) => { ShowFromTray(); ShowTab(TabStrip.Connection); _connView.StartMonitoring(); }));
            m.Items.Add(Item("Check Why a Game Download Is Slow…", (s, e) => { ShowFromTray(); ShowDetail(TabStrip.Connection); _connView.ShowExtraPage(); RunDownloadCheck(); }));

            // memory and heat
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Clean Up Memory…", (s, e) => { ShowFromTray(); ShowTab(TabStrip.Memory); _memView.ShowCleanup(); }));
            if (_heat != null)
                m.Items.Add(Item("My Fans Just Kicked Up (note what's busy)", (s, e) =>
                {
                    var mk = _heat.Mark();
                    var top = mk.Top(mk.CpuByApp, 1).Concat(mk.Top(mk.GpuByApp, 1)).OrderByDescending(k => k.Value).FirstOrDefault();
                    try { _tray.ShowBalloonTip(4000, "Noted", top.Key != null ? top.Key + " was the busiest. See Heat & Fans for the rest." : "Nothing was working hard just now.", ToolTipIcon.Info); } catch { }
                }));

            // sound (only once Equalizer APO is set up)
            if (_demo || EqApo.ConfigPath() != null)
            {
                m.Items.Add(new ToolStripSeparator());
                var fx = Item("Sound Effects", (s, e) => { _settings.EqOutOn = !_settings.EqOutOn; QueueAudioWrite(); RefreshAudioView(); }, _settings.EqOutOn);
                m.Items.Add(fx);
                var presets = Item("Sound Preset", null);
                foreach (var p in AllPresets())
                {
                    var pr = p;
                    presets.DropDownItems.Add(Item(p.Name, (s, e) => { if (!_settings.EqOutOn) _settings.EqOutOn = true; ApplyPreset(pr); }, _settings.EqPreset == p.Name));
                }
                DarkDropDown(presets);
                m.Items.Add(presets);
            }

            // settings and help
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Notify Me About New Trackers", (s, e) => { _settings.Notify = !_settings.Notify; ApplySettingsToUi(); _settings.Save(); }, _settings.Notify));
            m.Items.Add(Item("Settings…", (s, e) => { ShowFromTray(); ShowSettings(); }));
            m.Items.Add(Item("Check for Updates Now", (s, e) => { ShowFromTray(); CheckForUpdate(true); }));
            m.Items.Add(Item("Report a Problem…", (s, e) => { ShowFromTray(); ReportProblem(); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(Item("Exit AllScope", (s, e) => ExitApp()));
            m.ResumeLayout();
        }

        /// <summary>Two short lines for the top of the tray menu.</summary>
        List<string> TrayStatusLines()
        {
            var lines = new List<string>();
            var snap = _fullSnap;
            if (_monitor.Paused) lines.Add("Network monitoring is paused");
            else if (snap != null)
                lines.Add("Sent " + Theme.Bytes(snap.Sent) + "  ·  " + snap.TrackerCompanies + (snap.TrackerCompanies == 1 ? " tracker company" : " tracker companies") + "  ·  " + _blockedTotal + " blocked");
            var parts = new List<string>();
            string c = _connView != null ? _connView.ShortSummary() : null;
            if (!string.IsNullOrEmpty(c)) parts.Add("Connection: " + c);
            string mem = _memView != null ? _memView.ShortSummary() : null;
            if (!string.IsNullOrEmpty(mem)) parts.Add(mem);
            if (parts.Count > 0) lines.Add(string.Join("  ·  ", parts));
            return lines;
        }

        /// <summary>Apps worth offering a block for: running, using the internet, and not part of Windows.</summary>
        IEnumerable<AppView> TrayApps()
        {
            var snap = _fullSnap;
            if (snap == null) return Enumerable.Empty<AppView>();
            return snap.Apps
                .Where(a => a.App.Kind != AppKind.System && !Safety.IsProtectedPath(a.App.ExePath) && (!a.Closed || _blocks.ForApp(a.App.Key) != null))
                .OrderByDescending(a => a.UpRate).ThenByDescending(a => a.Sent)
                .Take(10);
        }

        void DarkDropDown(ToolStripMenuItem item)
        {
            try
            {
                var dd = item.DropDown as ToolStripDropDownMenu;
                if (dd == null) return;
                dd.Renderer = new DarkRenderer();
                dd.BackColor = Theme.PanelAlt;
                dd.ForeColor = Theme.Text;
                dd.ShowImageMargin = true;
            }
            catch { }
        }
    }
}
