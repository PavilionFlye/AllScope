using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace AllScope
{
    // What the Settings window shows. Every switch takes effect straight away (there's no OK button to forget).
    internal sealed partial class MainForm
    {
        public const int SettingsGeneral = 0, SettingsMap = 1, SettingsConnection = 2, SettingsSafety = 3, SettingsUpdates = 4, SettingsData = 5;

        void ShowSettings(int section = 0)
        {
            using (var f = new SettingsForm(SettingsModel(), section))
            {
                string q = _demo ? Program.Arg("--settings-search") : null;
                if (!string.IsNullOrEmpty(q)) f.Shown += (s, e) => f.Search(q);
                f.ShowDialog(this);
            }
        }

        /// <summary>The window to put a dialog over: Settings when it's open, else the main window.</summary>
        IWin32Window Over() { var a = Form.ActiveForm; return a != null && a.Visible && !a.IsDisposed ? (IWin32Window)a : this; }

        List<SettingSection> SettingsModel()
        {
            var list = new List<SettingSection>();
            Action save = () => { ApplySettingsToUi(); _settings.Save(); };

            var general = new SettingSection { Name = "General" };
            general.Rows.Add(new SettingRow
            {
                Title = "Keep Watching in the Tray When I Close the Window",
                Desc = "Closing the window leaves AllScope running next to the clock (right-click its icon for shortcuts). Turn this off to quit when you close the window.",
                Get = () => _settings.CloseToTray, Set = v => { _settings.CloseToTray = v; save(); },
            });
            general.Rows.Add(new SettingRow
            {
                Title = "Start AllScope When I Sign In",
                Desc = "Starts in the tray a few seconds after you sign in to Windows, so the connection and memory recordings don't have gaps. Windows only lets a program that needs administrator rights start by itself through Task Scheduler, so this adds a task there named AllScope (turning it off removes it).",
                Get = () => StartupTask.IsOn,
                Set = v =>
                {
                    if (_demo) return;
                    Cursor = Cursors.WaitCursor;
                    string err = StartupTask.Set(v);
                    Cursor = Cursors.Default;
                    if (err != null) DarkDialog.Info(Over(), v ? "Couldn't set AllScope to start when you sign in" : "Couldn't stop AllScope starting when you sign in", err);
                },
            });
            general.Rows.Add(new SettingRow
            {
                Title = "Notify Me About New Trackers When Minimized",
                Desc = "A Windows notification when an app starts talking to a tracking company it hasn't used before.",
                Get = () => _settings.Notify, Set = v => { _settings.Notify = v; save(); },
            });
            general.Rows.Add(new SettingRow
            {
                Title = "Pick Up Where It Left Off After a Restart or Update",
                Desc = "Keeps what AllScope has learned (apps, servers, trackers already seen, the feed, the Connection recording, heat history) when it's closed for less than " + ResumeHours + " hours. It's saved in AllScope's data folder on this PC.",
                Get = () => _settings.ResumeData,
                Set = v => { _settings.ResumeData = v; if (!v) ForgetSavedSession(); else SaveSession(false); save(); },
            });
            general.Rows.Add(new SettingRow
            {
                Title = "Basic Mode",
                Desc = "A simpler AllScope: Home shows how things are in plain words (internet, privacy, memory, temperature, storage) and the few suggestions that matter, and the Drivers and Audio tabs and the more technical numbers are left out. Switch back to Advanced any time (also at the top of Home).",
                Get = () => _settings.BasicMode, Set = v => SetBasicMode(v),
            });
            general.Rows.Add(new SettingRow { Title = "Appearance", Desc = "Theme, accent colour, text size and font.", Status = () => "Now: " + _settings.ThemeName + " theme" + (string.IsNullOrEmpty(_settings.Accent) || _settings.Accent == "Theme default" ? "" : ", " + _settings.Accent.ToLowerInvariant() + " accent") + ", " + _settings.TextSize.ToLowerInvariant() + " text" }
                .Button("Change…", () => ShowAppearance(), true));
            general.Rows.Add(new SettingRow { Title = "First-Time Setup", Desc = "The quick walk-through from the first start: Basic or Advanced, how this PC connects (router, mesh node), fan speeds, and starting at sign-in." }
                .Button("Run It Again…", () => ShowSetupWizard(), true));
            list.Add(general);

            var map = new SettingSection { Name = "Live Network Map" };
            var active = new SettingRow
            {
                Title = "\"Active Only\" Looks Back",
                Desc = "With Active Only on (the button above the map and globe), a server shows while it has moved data within this long. Short is good for watching what's happening this second; longer keeps bursty apps from flickering in and out. You can also right-click the button to change it.",
            };
            foreach (int sec in ActiveChoices) { int ss = sec; active.Choice(ActiveLabel(sec), () => _settings.ActiveSeconds == ss, () => SetActiveSeconds(ss)); }
            map.Rows.Add(active);
            map.Rows.Add(new SettingRow
            {
                Title = "Show Incoming Data on the Radar",
                Desc = "Dots flying back from servers to your apps, as well as out to them.",
                Get = () => _settings.ShowIncoming, Set = v => { _settings.ShowIncoming = v; save(); },
            });
            map.Rows.Add(new SettingRow
            {
                Title = "Show Apps After They Close",
                Desc = "Keep apps on the map and in the list after they exit, so you can look back at what they did.",
                Get = () => _settings.KeepClosedApps, Set = v => SetAppFilter(_settings.AppKind, v ? 2 : 0),
            });
            map.Rows.Add(new SettingRow
            {
                Title = "Look Up Who Owns Unnamed Servers",
                Desc = "Asks the public internet registries (RDAP) which company owns an address that has no name. Only that server's address is sent. Without it, unnamed servers just show their address.",
                Get = () => _settings.OwnerLookups, Set = v => { _settings.OwnerLookups = v; _monitor.Names.OwnerLookups = v; save(); },
            });
            map.Rows.Add(new SettingRow
            {
                Title = "Globe: Country List",
                Desc = "DB-IP's free list of which country each internet address belongs to (a few megabytes). Lookups happen on this PC.",
                Status = () =>
                {
                    var db = GeoIpStore.Current;
                    if (GeoIpStore.Busy) return GeoIpStore.Status ?? "Getting it ready…";
                    if (db != null) return "Downloaded: " + db.Month.ToString("MMMM yyyy", CultureInfo.InvariantCulture) + " edition. It refreshes itself about once a month.";
                    return GeoIpStore.HaveFile ? "Downloaded (loads when the globe opens)." : "Not downloaded. The globe asks before getting it.";
                },
            }.Button(GeoIpStore.Current != null ? "Update Now" : "Download Now", () => { _settings.GeoIpOk = true; _settings.Save(); GeoIpStore.Ensure(true, true); _globe.UpdateCard(); }));
            map.Rows.Add(new SettingRow
            {
                Title = "Globe: Your Home Country",
                Desc = "Where the arcs start. Right-click any country on the globe to make it home.",
                Status = () => "Now: " + WorldMap.NameOf(HomeCountry()) + (_settings.GlobeHome != null ? " (you picked it)" : " (from Windows' region setting)"),
            }.Button("Use Windows' Region", () => { _settings.GlobeHome = null; _settings.Save(); _globe.SetHome(HomeCountry()); }));
            list.Add(map);

            var conn = new SettingSection { Name = "Connection", Blurb = "The Connection tab pings each device between this PC and the internet, so when your connection drops it can tell which link failed." };
            conn.Rows.Add(new SettingRow
            {
                Title = "Start Connection Monitoring When AllScope Starts",
                Desc = "Turned on for you the first time you start monitoring.",
                Get = () => _connView.AutoStart, Set = v => _connView.AutoStart = v,
            });
            conn.Rows.Add(new SettingRow { Title = "What Gets Pinged", Desc = "The devices on the way out (your router, your ISP's first hop, a couple of internet servers) and how often." }
                .Button("Open Setup…", () => { ShowTab(TabStrip.Connection); BeginInvoke((Action)(() => _connView.OpenSetup())); }, true));
            conn.Rows.Add(new SettingRow { Title = "Recordings", Desc = "Every monitoring session is saved as plain CSV files you can open in Excel or send to your ISP." }
                .Button("Open the Folder", () => SafeStart("explorer.exe", "\"" + _connView.DataFolder + "\"")));
            list.Add(conn);

            var safety = new SettingSection { Name = "Blocks & Safety", Blurb = "Everything AllScope blocks or changes is listed in Blocks & Changes with an Undo. Here's where it lives in Windows." };
            safety.Rows.Add(new SettingRow
            {
                Title = "Make a System Restore Point First",
                Desc = "Before AllScope changes drivers or Windows files (driver updates, removing old drivers, network adapter settings, old Windows cleanup). Needs System Restore turned on for C:.",
                Get = () => _settings.RestorePoints, Set = v => { _settings.RestorePoints = v; save(); },
            });
            safety.Rows.Add(new SettingRow
            {
                Title = "Windows Firewall Rules",
                Desc = "Blocking an app's internet, or a server that has no name, adds an outbound Windows Firewall rule named \"AllScope block …\" in the group \"AllScope\". In Windows Defender Firewall with Advanced Security they're under Outbound Rules (sort by Group).",
            }.Button("Show AllScope's Rules", ShowFirewallRules).Button("Open Windows Firewall", () => SafeStart("mmc.exe", "wf.msc")));
            safety.Rows.Add(new SettingRow
            {
                Title = "Hosts File",
                Desc = "Blocking a server by its name adds two lines to Windows' hosts file (" + HostsFile.PathName + "), between AllScope's own markers. Nothing else in the file is touched.",
            }.Button("Show AllScope's Lines", ShowHostsLines).Button("Open the Folder", () => SafeStart("explorer.exe", "/select,\"" + HostsFile.PathName + "\"")));
            safety.Rows.Add(new SettingRow { Title = "Blocks & Changes", Desc = "Everything AllScope has blocked or changed on this PC, each with an Undo." }
                .Button("Open", () => ShowTab(TabStrip.Blocks), true));
            list.Add(safety);

            var updates = new SettingSection { Name = "Updates & Help" };
            updates.Rows.Add(new SettingRow
            {
                Title = "Tell Me When a New Version Is Out",
                Desc = "Checks GitHub about once a day. Only the latest version number is fetched; nothing about you is sent. Updating is always your call: \"Update Now\" downloads the new version, checks it against GitHub's checksum, swaps it in and restarts.",
                Get = () => _settings.UpdateChecks, Set = v => { _settings.UpdateChecks = v; save(); },
            });
            var version = new SettingRow
            {
                Title = "Version",
                Status = () => "You have AllScope " + UpdateCheck.Current.ToString(3) + (_update != null ? ". " + (_update.Version != null ? _update.Version.ToString(3) : _update.Tag) + " is out." : "."),
            };
            if (_update != null && SelfUpdate.CanInstall(_update)) version.Button("Update to " + _update.Version.ToString(3) + " Now", InstallUpdate, true);
            else version.Button("Check Now", () => CheckForUpdate(true), true);
            updates.Rows.Add(version.Button("What's New", () => Shell(_update != null ? _update.Url : UpdateCheck.RepoUrl + "/releases")));
            updates.Rows.Add(new SettingRow { Title = "Something Not Working?", Desc = "Report a problem opens a GitHub issue with your version and recent errors filled in (your user name taken out). You see it all before anything is sent." }
                .Button("Report a Problem…", ReportProblem, true).Button("AllScope on GitHub", () => Shell(UpdateCheck.RepoUrl)).Button("About AllScope", ShowAbout, true));
            list.Add(updates);

            var data = new SettingSection { Name = "Your Data", Blurb = "AllScope keeps everything on this PC. Nothing here is uploaded anywhere." };
            data.Rows.Add(new SettingRow { Title = "AllScope's Data Folder", Desc = "Settings, blocks, what's normal for each app, the saved session and the logs." }
                .Button("Open", () => SafeStart("explorer.exe", "\"" + AppPaths.DataDir + "\"")));
            data.Rows.Add(new SettingRow { Title = "Hidden Suggestions", Desc = "Suggestions you dismissed with \"Hide\"." , Status = () => _settings.Dismissed.Count > 0 ? _settings.Dismissed.Count + " hidden" : "None hidden" }
                .Button("Show Them Again", () => { _settings.Dismissed.Clear(); _settings.Save(); BuildSuggestions(); RefreshSuggestionsView(); }));
            data.Rows.Add(new SettingRow { Title = "What's Normal for Each App", Desc = "How much each app usually sends, learned over time, so unusual spikes stand out in Suggestions. Forgetting it starts the learning over." }
                .Button("Forget It…", ForgetNormal));
            data.Rows.Add(new SettingRow { Title = "All Stats", Desc = "Clears this session's apps, servers and totals, and the saved session it would pick up from." }
                .Button("Reset…", () => { if (DarkDialog.Confirm(Over(), "Reset all stats?", "Clears every app, server and total AllScope has counted so far. Blocks, settings and what's normal for each app stay.", null, "Reset", Theme.Warn)) ResetStats(); }));
            list.Add(data);
            return list;
        }

        void ForgetNormal()
        {
            if (!DarkDialog.Confirm(Over(), "Forget learned data use?", "AllScope will forget how much each app usually sends and start learning again.", null, "Forget", Theme.Warn)) return;
            _baselines.Clear();
            foreach (var a in _activity.Values) { a.SavedMinutes = a.ActiveMinutes; a.SavedSent = a.Sent; a.SavedRecv = a.Recv; Array.Copy(a.CatSent, a.SavedCat, a.CatSent.Length); }
            BuildSuggestions();
        }

        void ShowFirewallRules()
        {
            List<string> rules;
            string error = null;
            try { rules = _demo ? new List<string> { "AllScope block 3\r\n    Outbound · Block\r\n    Program: C:\\Games\\GalaxyRaiders\\GalaxyRaiders.exe\r\n    Addresses: any\r\n    Added by AllScope: GalaxyRaiders (whole app). Remove it from AllScope (Blocks and changes tab).\r\n" } : Firewall.Describe(); }
            catch (Exception ex) { rules = new List<string>(); error = ex.Message; }
            string intro = error != null ? "Couldn't read the firewall's rules: " + error
                : rules.Count == 0 ? "AllScope hasn't added any Windows Firewall rules (it only adds them when you block an app's internet or a server without a name)."
                : rules.Count + (rules.Count == 1 ? " rule" : " rules") + ", read straight from Windows Firewall just now. Remove them from Blocks & Changes; if you delete one in Windows Firewall instead, AllScope notices and drops its block.";
            using (var f = new TextForm("AllScope's Windows Firewall rules", intro, string.Join("\r\n", rules))) f.ShowDialog(Over());
        }

        void ShowHostsLines()
        {
            List<string> lines;
            string error = null;
            try { lines = _demo ? new List<string> { "0.0.0.0 ads.example-adnetwork.com", ":: ads.example-adnetwork.com" } : HostsFile.OurLines(File.ReadAllText(HostsFile.PathName)); }
            catch (Exception ex) { lines = new List<string>(); error = ex.Message; }
            string intro = error != null ? "Couldn't read the hosts file: " + error
                : lines.Count == 0 ? "There are no AllScope lines in the hosts file right now."
                : "These lines in " + HostsFile.PathName + " point blocked names at nowhere (0.0.0.0 and ::). AllScope keeps them between its own markers and leaves the rest of the file alone.";
            using (var f = new TextForm("AllScope's lines in the hosts file", intro, string.Join("\r\n", lines))) f.ShowDialog(Over());
        }
    }
}
