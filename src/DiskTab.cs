using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>Bars for each drive: how full it is.</summary>
    internal sealed class DriveStrip : Control
    {
        List<DriveSummary> _drives = new List<DriveSummary>();
        readonly List<KeyValuePair<RectangleF, string>> _hits = new List<KeyValuePair<RectangleF, string>>();
        /// <summary>The drive picked by clicking its bar (null = all); clicking it again shows all.</summary>
        public string Selected;
        public event Action SelectedChanged;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            foreach (var h in _hits)
                if (h.Key.Contains(e.Location)) { Selected = Selected == h.Value ? null : h.Value; SelectedChanged?.Invoke(); Invalidate(); break; }
            base.OnMouseClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e) { Cursor = _hits.Any(h => h.Key.Contains(e.Location)) ? Cursors.Hand : Cursors.Default; base.OnMouseMove(e); }
        public DriveStrip()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel; Height = Theme.S(64);
        }
        public void Set(List<DriveSummary> d) { _drives = d ?? new List<DriveSummary>(); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            Theme.Quality(g);
            if (_drives.Count == 0) return;
            float gap = Theme.F(12), w = Math.Min(Theme.F(360), (Width - Theme.F(8) - gap * (_drives.Count - 1)) / _drives.Count);
            float x = Theme.F(4);
            _hits.Clear();
            foreach (var d in _drives)
            {
                var r = new RectangleF(x, Theme.F(6), w, Height - Theme.F(12));
                string key = d.Root.TrimEnd('\\');
                _hits.Add(new KeyValuePair<RectangleF, string>(r, key));
                bool sel = Selected == key;
                Theme.FillRound(g, sel ? Theme.Mix(Theme.PanelAlt, Theme.Accent, 0.14f) : Theme.PanelAlt, r, Theme.F(8));
                if (sel) Theme.DrawRound(g, Theme.A(Theme.Accent, 200), 1f, r, Theme.F(8));
                double used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
                string title = d.Root.TrimEnd('\\') + "  " + (string.IsNullOrEmpty(d.Label) ? (d.IsSystem ? "Windows" : "Local disk") : d.Label) + (d.IsSystem ? "  ·  this Windows" : "");
                g.DrawString(title, Theme.UiSmallBold, Theme.Brush(Theme.Text), new RectangleF(r.X + Theme.F(12), r.Y + Theme.F(6), r.Width - Theme.F(24), Theme.F(18)), Theme.Left);
                string free = Theme.Bytes(d.Free) + " free of " + Theme.Bytes(d.Total);
                g.DrawString(free, Theme.UiSmall, Theme.Brush(Theme.TextDim), new RectangleF(r.X + Theme.F(12), r.Y + Theme.F(6), r.Width - Theme.F(24), Theme.F(18)), Theme.Right);
                var bar = new RectangleF(r.X + Theme.F(12), r.Bottom - Theme.F(16), r.Width - Theme.F(24), Theme.F(7));
                Theme.FillRound(g, Theme.Field, bar, bar.Height / 2);
                var fill = new RectangleF(bar.X, bar.Y, (float)(bar.Width * Math.Min(1, used)), bar.Height);
                if (fill.Width > 2) Theme.FillRound(g, used > 0.9 ? Theme.Bad : used > 0.75 ? Theme.Warn : Theme.Accent, fill, bar.Height / 2);
                x += w + gap;
            }
        }
    }

    /// <summary>The Disk space tab: big things you haven't used in a while, other Windows installs, leftovers.</summary>
    internal sealed class DiskView : Control
    {
        readonly Card _card = new Card("DISK SPACE");
        public readonly ButtonRow Bar = new ButtonRow();
        public readonly FlatButton Scan = new FlatButton("Scan") { Glyph = "dot", On = true };
        public readonly FlatButton MinSize = new FlatButton("Bigger than 1 GB") { Glyph = "filter" };
        public readonly FlatButton Days = new FlatButton("Not Used for 90 Days") { Glyph = "filter" };
        public readonly FlatButton DriveBtn = new FlatButton("All Drives") { Glyph = "filter" };
        public readonly SearchBox Search = new SearchBox { Placeholder = "Search games, programs, folders…", Width = Theme.S(260) };
        readonly Label _status = new Label { AutoSize = true, ForeColor = Theme.TextDim, BackColor = Color.Transparent };
        public readonly DriveStrip Drives = new DriveStrip { Dock = DockStyle.Top };
        public readonly ChangeList List = new ChangeList { Dock = DockStyle.Fill };
        public readonly PillTabs Mode = new PillTabs(new[] { "Suggestions", "Explore Drive" });
        public readonly DiskExplorer Explorer = new DiskExplorer { Dock = DockStyle.Fill, Visible = false };

        public DiskView()
        {
            BackColor = Theme.Bg;
            _card.Dock = DockStyle.Fill;
            _card.SetSubtitle("Big games and programs you haven't used in a while, and other space you can get back");
            Bar.Dock = DockStyle.Top;
            Mode.Height = Theme.S(30);
            Bar.AddLeft(Mode); Bar.AddLeft(Scan); Bar.AddLeft(MinSize); Bar.AddLeft(Days); Bar.AddLeft(DriveBtn); Bar.AddLeft(_status);
            Bar.AddRight(Search);
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(Theme.S(10), Theme.S(2), Theme.S(6), Theme.S(4)) };
            body.Controls.Add(List);
            body.Controls.Add(Drives);
            body.Controls.Add(Explorer);
            _card.Controls.Add(body);
            _card.Controls.Add(Bar);
            Controls.Add(_card);
        }

        public void SetSubtitle(string t) { _card.SetSubtitle(t); }

        public void SetStatus(string t, Color c) { if (_status.Text != t) { _status.Text = t; Bar.Relayout(); } _status.ForeColor = c; }
    }

    internal sealed partial class MainForm
    {
        DiskView _diskView;
        DiskScan.Result _disk;
        CancellationTokenSource _diskCts;
        bool _diskShowRecent;
        string _diskProgress;

        void BuildDiskTab()
        {
            _diskView = new DiskView { Dock = DockStyle.Fill, Visible = false };
            _diskView.Scan.Click += (s, e) => { if (_settings.DiskExplore) { if (_exploreCts != null) _exploreCts.Cancel(); else StartExploreScan(); } else if (_diskCts != null) _diskCts.Cancel(); else StartDiskScan(); };
            BuildExplore();
            _diskView.Search.QueryChanged += (s, e) => RefreshDiskView();
            _diskView.Drives.SelectedChanged += () => PickDiskDrive(_diskView.Drives.Selected ?? "");
            _diskView.DriveBtn.Click += (s, e) => { if (_settings.DiskExplore) ExploreDriveMenu(); else DriveMenu(); };
            if (!string.IsNullOrEmpty(_settings.DiskDrive)) _diskView.Drives.Selected = _settings.DiskDrive;
            _diskView.MinSize.Click += (s, e) => PickMenu(_diskView.MinSize, new[] { 250, 500, 1024, 2048, 5120, 10240, 20480, 51200 }, v => SizeLabel(v), _settings.DiskMinMB,
                v => { _settings.DiskMinMB = v; _settings.Save(); RefreshDiskView(); });
            _diskView.Days.Click += (s, e) => PickMenu(_diskView.Days, new[] { 0, 30, 60, 90, 180, 365, 730 }, v => v == 0 ? "Any time (show everything)" : DaysLabel(v), _settings.DiskDays,
                v => { _settings.DiskDays = v; _settings.Save(); RefreshDiskView(); });
            UpdateDiskButtons();
        }

        /// <summary>The fixed drives on this PC, read straight from Windows (no scan needed).</summary>
        static List<DriveSummary> FixedDrives()
        {
            var list = new List<DriveSummary>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                        string sys = null; try { sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); } catch { }
                        list.Add(new DriveSummary { Root = d.RootDirectory.FullName, Label = d.VolumeLabel, Total = d.TotalSize, Free = d.AvailableFreeSpace, IsSystem = string.Equals(d.RootDirectory.FullName, sys, StringComparison.OrdinalIgnoreCase) });
                    }
                    catch { }
            }
            catch { }
            return list;
        }

        /// <summary>Which drive to scan and show. Picking one that the last scan didn't cover scans it.</summary>
        void DriveMenu()
        {
            var m = DarkMenus.New();
            var drives = _disk != null && _disk.Scope == null ? _disk.Drives : FixedDrives();
            if (_demo && drives.Count == 0 && _disk != null) drives = _disk.Drives;
            var head = DarkMenus.Item("Scan and show…", null); head.Enabled = false; m.Items.Add(head);
            var all = DarkMenus.Item("   All Drives" + (drives.Count > 1 ? "  (slower: measures every drive)" : ""), () => PickDiskDrive(""));
            all.Checked = string.IsNullOrEmpty(_settings.DiskDrive); m.Items.Add(all);
            foreach (var d in drives)
            {
                string key = d.Root.TrimEnd('\\').ToUpperInvariant();
                var it = DarkMenus.Item("   Only " + key + "  " + (string.IsNullOrEmpty(d.Label) ? "" : d.Label + "  ") + "·  " + Theme.Bytes(d.Free) + " free" + (d.IsSystem ? "  (Windows)" : ""), () => PickDiskDrive(key));
                it.Checked = string.Equals(_settings.DiskDrive, key, StringComparison.OrdinalIgnoreCase); m.Items.Add(it);
            }
            m.Show(_diskView.DriveBtn, new Point(0, _diskView.DriveBtn.Height + Theme.S(4)));
        }

        void PickDiskDrive(string key)
        {
            _settings.DiskDrive = key ?? "";
            _settings.Save();
            _diskView.Drives.Selected = string.IsNullOrEmpty(key) ? null : key;
            _diskView.Drives.Invalidate();
            // just remembers the choice; the next Scan uses it (scanning is always the user's call)
            RefreshDiskView();
        }

        static string SizeLabel(int mb) { return mb >= 1024 ? (mb / 1024.0).ToString("0.#") + " GB" : mb + " MB"; }
        static string DaysLabel(int d) { return d % 365 == 0 ? (d / 365) + (d == 365 ? " year" : " years") : d + " days"; }

        void UpdateDiskButtons()
        {
            if (_settings.DiskExplore) { UpdateExploreButtons(); return; }
            _diskView.MinSize.Text = "Bigger than " + SizeLabel(_settings.DiskMinMB);
            _diskView.Days.Text = _settings.DiskDays == 0 ? "Used Any Time" : "Not Used for " + DaysLabel(_settings.DiskDays);
            _diskView.Scan.Text = _diskCts != null ? "Stop" : _disk == null ? "Scan" : "Scan Again";
            _diskView.DriveBtn.Text = string.IsNullOrEmpty(_settings.DiskDrive) ? "All Drives" : "Only " + _settings.DiskDrive;
            _diskView.DriveBtn.On = !string.IsNullOrEmpty(_settings.DiskDrive);
            _diskView.Bar.Relayout();
        }

        void PickMenu(Control anchor, int[] values, Func<int, string> label, int current, Action<int> pick)
        {
            var m = DarkMenus.New();
            foreach (var v in values)
            {
                int val = v;
                var it = DarkMenus.Item(label(v), () => { pick(val); UpdateDiskButtons(); });
                it.Checked = v == current;
                m.Items.Add(it);
            }
            m.Show(anchor, new Point(0, anchor.Height + Theme.S(4)));
        }

        void StartDiskScan()
        {
            if (_demo) { _disk = DiskScan.Demo(); RefreshDiskView(); return; }
            _diskCts = new CancellationTokenSource();
            var ct = _diskCts.Token;
            UpdateDiskButtons();
            _diskProgress = "Starting…";
            RefreshDiskView();
            Task.Run(() =>
            {
                string only = _settings.DiskDrive;
                var r = DiskScan.Run(msg => { _diskProgress = msg; try { BeginInvoke((Action)RefreshDiskStatus); } catch { } }, ct, string.IsNullOrEmpty(only) ? null : new[] { only });
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _diskCts = null;
                        if (r.Error == null || _disk == null) _disk = r;
                        UpdateDiskButtons();
                        RefreshDiskView();
                    }));
                }
                catch { }
            });
        }

        void RefreshDiskStatus()
        {
            if (_diskCts != null) _diskView.SetStatus(_diskProgress ?? "Scanning…", Theme.Accent);
        }

        bool IsUnused(SpaceItem it)
        {
            if (_settings.DiskDays == 0) return true;
            if (it.LastUsed.HasValue) return it.DaysUnused >= _settings.DiskDays;
            // no record of it running: Windows only remembers the last ~1,000 programs, so that usually means "a long time"
            return !it.Installed.HasValue || (DateTime.Now - it.Installed.Value).TotalDays >= _settings.DiskDays;
        }

        string UsedText(SpaceItem it)
        {
            if (!it.LastUsed.HasValue) return it.Note ?? "no record of it running";
            int d = it.DaysUnused;
            string when = d <= 0 ? "today" : d == 1 ? "yesterday" : d < 60 ? d + " days ago" : d < 730 ? (d / 30) + " months ago" : (d / 365) + " years ago";
            switch (it.LastUsedHow)
            {
                case "Steam: last played": return "last played " + when;
                case "Windows: last started": return "last started " + when;
                case "files last changed": return "files last changed " + when;
                case "last time that Windows was running": return "last running " + when;
                default: return (it.LastUsedHow ?? "last used") + " " + when;
            }
        }

        void RefreshDiskView()
        {
            UpdateDiskButtons();
            if (_settings.DiskExplore) return;   // Explore Drive keeps its own status; the suggestions refresh when switched back
            var items = new List<ChangeItem>();
            var view = _diskView;
            if (_disk == null)
            {
                view.Drives.Set(null);
                string which = string.IsNullOrEmpty(_settings.DiskDrive) ? "all your drives" : _settings.DiskDrive;
                items.Add(ChangeItem.Note(_diskCts != null ? "Scanning " + which + "… this can take a minute or two the first time." : "Press Scan to look for big games and programs you haven't used in a while, other copies of Windows, and leftovers on " + which + ". To scan just one drive (much faster), pick it with the drive button next to Scan. Nothing is changed until you press a button.", 0));
                view.List.SetItems(items);
                if (_diskCts != null) RefreshDiskStatus(); else view.SetStatus("Not scanned yet", Theme.TextDim);
                return;
            }
            view.Drives.Set(_disk.Drives);
            long minBytes = (long)_settings.DiskMinMB << 20;
            string drv = view.Drives.Selected;
            Func<SpaceItem, bool> match = i => view.Search.Matches(i.Name, i.Path, i.Source, i.Publisher, i.Note) && (drv == null || string.Equals(i.Drive, drv, StringComparison.OrdinalIgnoreCase));
            if (_diskCts == null && !string.IsNullOrEmpty(_settings.DiskDrive) && !_disk.Covers(_settings.DiskDrive))
                items.Add(ChangeItem.Note("The last scan didn't look at " + _settings.DiskDrive + ". Press Scan to scan it.", 0));

            // ---- other Windows installs
            var os = _disk.Items.Where(i => i.Kind == "os" && match(i)).ToList();
            if (os.Count > 0)
            {
                items.Add(ChangeItem.Header("OTHER WINDOWS INSTALLS  ·  " + Theme.Bytes(os.Sum(i => i.Bytes)), "A whole Windows on another drive that isn't the one running now. If you don't boot into it, it's just taking space.", 0));
                foreach (var it in os) items.Add(DiskRow(it, Theme.Warn));
            }

            // ---- unused and big
            var big = _disk.Items.Where(i => (i.Kind == "steam" || i.Kind == "epic" || i.Kind == "program" || i.Kind == "folder") && i.Bytes >= minBytes && match(i)).ToList();
            var unused = big.Where(IsUnused).OrderByDescending(i => i.Bytes).ToList();
            var recent = big.Where(i => !IsUnused(i)).OrderByDescending(i => i.Bytes).ToList();
            string head = (_settings.DiskDays == 0 ? "EVERYTHING" : "NOT USED FOR " + DaysLabel(_settings.DiskDays).ToUpperInvariant()) + "  ·  BIGGER THAN " + SizeLabel(_settings.DiskMinMB).ToUpperInvariant()
                + "  ·  " + unused.Count + (unused.Count == 1 ? " ITEM, " : " ITEMS, ") + Theme.Bytes(unused.Sum(i => i.Bytes));
            items.Add(ChangeItem.Header(head, "Biggest first. Uninstall what you don't want, or move it to another drive to keep it.", 0));
            if (unused.Count == 0) items.Add(ChangeItem.Note("Nothing matches. Try a smaller size or fewer days with the buttons above.", 0));
            foreach (var it in unused) items.Add(DiskRow(it, Color.Empty));

            if (recent.Count > 0)
            {
                items.Add(new ChangeItem
                {
                    IsHeader = true, Title = "USED RECENTLY  ·  " + recent.Count + "  ·  " + Theme.Bytes(recent.Sum(i => i.Bytes)), Line2 = "Over the size limit but used in the last " + DaysLabel(Math.Max(1, _settings.DiskDays)) + ".",
                    Button = _diskShowRecent ? "Hide" : "Show", Click = () => { _diskShowRecent = !_diskShowRecent; RefreshDiskView(); }
                });
                if (_diskShowRecent) foreach (var it in recent) items.Add(DiskRow(it, Color.Empty));
            }

            // ---- Windows' own leftovers (never your files)
            var winx = _disk.Items.Where(i => (i.Kind == "wu" || i.Kind == "do" || i.Kind == "dumps" || i.Kind == "winsxs") && match(i)).OrderByDescending(i => i.Bytes).ToList();
            if (winx.Count > 0)
            {
                items.Add(new ChangeItem
                {
                    IsHeader = true, Title = "WINDOWS CLEANUP  ·  " + Theme.Bytes(winx.Sum(i => i.Bytes)) + (winx.Any(i => i.Kind == "winsxs") ? " + old update files" : ""),
                    Line2 = "Files Windows no longer needs. Your documents, pictures, games and settings aren't touched.",
                    Button = "Clean All of These", ButtonColor = Theme.Accent, Click = () => DiskWindowsCleanup(winx),
                });
                foreach (var it in winx) items.Add(DiskRow(it, Color.Empty));
            }

            // ---- leftovers
            var extras = _disk.Items.Where(i => (i.Kind == "extra" || i.Kind == "recycle" || i.Kind == "temp" || i.Kind == "downloads") && match(i)).OrderByDescending(i => i.Bytes).ToList();
            if (extras.Count > 0)
            {
                items.Add(ChangeItem.Header("OTHER SPACE YOU CAN GET BACK  ·  " + Theme.Bytes(extras.Sum(i => i.Bytes)), null, 0));
                foreach (var it in extras) items.Add(DiskRow(it, Color.Empty));
            }
            if (!_disk.PrefetchAvailable)
                items.Add(ChangeItem.Note("Windows' record of when programs last ran (Prefetch) isn't available, so \"last used\" comes from Steam or file dates only.", 0));
            view.List.SetItems(items);

            long savings = unused.Sum(i => i.Bytes) + os.Sum(i => i.Bytes) + extras.Sum(i => i.Bytes) + winx.Sum(i => i.Bytes);
            if (_diskCts != null) RefreshDiskStatus();
            else view.SetStatus("Scanned " + _disk.When.ToString("HH:mm") + "  ·  up to " + Theme.Bytes(savings) + " you could free" + (_disk.Error != null ? "  ·  " + _disk.Error : ""), savings > 0 ? Theme.Good : Theme.TextDim);
        }

        ChangeItem DiskRow(SpaceItem it, Color accent)
        {
            var row = new ChangeItem
            {
                Title = it.Name,
                Line2 = it.Source + (string.IsNullOrEmpty(it.Publisher) ? "" : " · " + it.Publisher) + "  ·  " + (it.Kind == "extra" || it.Kind == "recycle" || it.Kind == "temp" || it.Kind == "downloads" ? (it.Note ?? UsedText(it)) : UsedText(it)),
                Line3 = it.Kind == "os" ? it.Note : it.Path,
                Right = it.Kind == "winsxs" && it.Bytes == 0 ? "a few GB" : Theme.Bytes(it.Bytes), RightColor = it.Bytes >= 50L << 30 ? Theme.Warn : Theme.Text,
                Right2 = it.Kind == "wu" || it.Kind == "do" || it.Kind == "winsxs" || it.Kind == "recycle" || it.Kind == "temp" ? null : it.LastUsed.HasValue ? (it.DaysUnused <= 0 ? "today" : it.DaysUnused + " days") : "no record",
                Accent = accent,
                Dot = it.Kind == "steam" ? Color.FromArgb(102, 192, 244) : it.Kind == "epic" ? Color.FromArgb(200, 200, 200) : it.Kind == "os" ? Theme.Warn : it.Kind == "folder" ? Color.FromArgb(234, 179, 8) : Theme.Accent,
            };
            var item = it;
            switch (it.Kind)
            {
                case "steam":
                case "epic":
                case "program":
                    row.Button = "Uninstall…"; row.ButtonColor = Theme.Bad; row.Click = () => DiskUninstall(item);
                    row.Button2 = "Move…"; row.Click2 = () => DiskMove(item);
                    if (it.Path != null) { row.Button3 = "Open"; row.Click3 = () => OpenPath(item.Path); }
                    break;
                case "folder":
                    row.Button = "Move…"; row.Click = () => DiskMove(item);
                    row.Button2 = "Open"; row.Click2 = () => OpenPath(item.Path);
                    break;
                case "os":
                    row.Button = "Remove Windows, Keep My Files…"; row.ButtonColor = Theme.Bad; row.Click = () => DiskRemoveOs(item);
                    row.Button2 = "Open"; row.Click2 = () => OpenPath(item.Path);
                    break;
                case "extra":
                    row.Button = "Open Storage Settings"; row.Click = () => Shell("ms-settings:storagesense");
                    break;
                case "recycle":
                    row.Button = "Empty…"; row.ButtonColor = Theme.Bad; row.Click = () => DiskEmptyBin(item);
                    break;
                case "temp":
                    row.Button = "Clean"; row.ButtonColor = Theme.Accent; row.Click = () => DiskCleanTemp(item);
                    row.Button2 = "Open"; row.Click2 = () => OpenPath(item.Path);
                    break;
                case "downloads":
                    row.Button = "Open"; row.Click = () => OpenPath(item.Path);
                    break;
                case "wu":
                case "do":
                case "dumps":
                case "winsxs":
                    row.Button = "Clean"; row.ButtonColor = Theme.Accent; row.Click = () => DiskWindowsCleanup(new List<SpaceItem> { item });
                    break;
            }
            return row;
        }

        static void Shell(string what) { try { using (Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })) { } } catch { } }
        static void OpenPath(string p) { if (p == null) return; try { using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + p + "\"") { UseShellExecute = true })) { } } catch { } }

        bool DemoNote()
        {
            if (!_demo) return false;
            DarkDialog.Info(this, "Demo mode", "This is made-up data, so nothing on your PC is changed.");
            return true;
        }

        /// <summary>Runs a PowerShell script in its own (admin) window, so you can see exactly what it does.</summary>
        string RunVisibleScript(string title, string script, bool admin)
        {
            string full = ScriptWindow.Start + "\r\n$Host.UI.RawUI.WindowTitle = 'AllScope: " + title.Replace("'", "") + "'\r\nWrite-Host 'AllScope: " + title.Replace("'", "''") + "' -ForegroundColor Cyan\r\n" + script + "\r\n" + ScriptWindow.End.TrimStart(';', ' ');
            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
            string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(ps)) ps = "powershell.exe";
            var psi = new ProcessStartInfo(ps, "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + enc) { UseShellExecute = true };
            if (admin) psi.Verb = "runas";
            try { using (Process.Start(psi)) { } return null; }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return ""; }
            catch (Exception ex) { return ex.Message; }
        }

        static string Q(string s) { return "'" + (s ?? "").Replace("'", "''") + "'"; }

        /// <summary>RunVisibleScript for changes to drivers or Windows: makes a System Restore point first (Options can turn that off).</summary>
        string RunChangeScript(string title, string script, string restoreWhat)
        {
            return RunVisibleScript(title, (_settings.RestorePoints && !string.IsNullOrEmpty(restoreWhat) ? RestorePoint.Script(restoreWhat) : "") + script, true);
        }

        void DiskUninstall(SpaceItem it)
        {
            if (DemoNote()) return;
            if (it.Kind == "steam")
            {
                if (!DarkDialog.Confirm(this, "Uninstall " + it.Name + "?", "Steam asks you to confirm, then removes the game (" + Theme.Bytes(it.Bytes) + "). Your saves in Steam Cloud stay; you can reinstall it any time from your library.", null, "Open Steam to Uninstall", Theme.Bad)) return;
                Shell("steam://uninstall/" + it.SteamAppId);
                return;
            }
            if (it.Kind == "epic")
            {
                DarkDialog.Info(this, "Uninstall " + it.Name, "Epic doesn't let other apps uninstall its games. In the Epic Games Launcher: Library > the game's three dots (…) > Manage > Uninstall.\n\nThe launcher opens now.");
                Shell("com.epicgames.launcher://store/library");
                return;
            }
            if (!DarkDialog.Confirm(this, "Uninstall " + it.Name + "?", "Starts the program's own uninstaller (the same as Settings > Apps > Uninstall). It may ask you to confirm.", null, "Uninstall", Theme.Bad)) return;
            try
            {
                string u = it.Uninstall.Trim();
                var m = System.Text.RegularExpressions.Regex.Match(u, @"(?i)msiexec(\.exe)?\s+/[IX]\s*(\{[0-9A-F\-]+\})");
                if (m.Success) { using (Process.Start(new ProcessStartInfo("msiexec.exe", "/x " + m.Groups[2].Value) { UseShellExecute = true })) { } }
                else
                {
                    string exe, args;
                    if (u.StartsWith("\"")) { int q = u.IndexOf('"', 1); exe = u.Substring(1, q - 1); args = u.Substring(q + 1).Trim(); }
                    else
                    {
                        int k = u.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                        exe = k > 0 ? u.Substring(0, k + 4) : u; args = k > 0 ? u.Substring(k + 4).Trim() : "";
                    }
                    using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true })) { }
                }
                DarkDialog.Info(this, "Uninstaller started", "When it's done, press Scan again to update the list.");
            }
            catch (Exception ex) { DarkDialog.Info(this, "Couldn't start the uninstaller", ex.Message + "\n\nYou can also uninstall it from Settings > Apps > Installed apps."); }
        }

        void DiskMove(SpaceItem it)
        {
            if (it.Kind == "steam")
            {
                DarkDialog.Info(this, "Move " + it.Name, "Let Steam move it, so it keeps working and updating: Steam > Settings > Storage, pick the game, then Move (…) to a library on another drive (add a drive there first if you need to).\n\nSteam opens now.");
                if (!_demo) Shell("steam://open/settings");
                return;
            }
            if (it.Kind == "epic")
            {
                DarkDialog.Info(this, "Move " + it.Name, "In the Epic Games Launcher: Library > the game's three dots (…) > Manage > Move, then choose the other drive.");
                if (!_demo) Shell("com.epicgames.launcher://store/library");
                return;
            }
            if (DemoNote()) return;
            string src = it.Path.TrimEnd('\\');
            string dest;
            using (var d = new FolderBrowserDialog { Description = "Move " + it.Name + " (" + Theme.Bytes(it.Bytes) + ") into which folder? Pick a folder on another drive.", ShowNewFolderButton = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                dest = Path.Combine(d.SelectedPath, Path.GetFileName(src));
            }
            if (string.Equals(Path.GetPathRoot(dest), Path.GetPathRoot(src), StringComparison.OrdinalIgnoreCase)) { DarkDialog.Info(this, "Same drive", "Pick a folder on a different drive; moving within the same drive doesn't free any space."); return; }
            if (Directory.Exists(dest) || File.Exists(dest)) { DarkDialog.Info(this, "Already there", dest + " already exists. Pick another folder."); return; }
            try { var di = new DriveInfo(Path.GetPathRoot(dest)); if (di.AvailableFreeSpace < it.Bytes + (1L << 30)) { DarkDialog.Info(this, "Not enough space", Path.GetPathRoot(dest) + " has " + Theme.Bytes(di.AvailableFreeSpace) + " free; this needs " + Theme.Bytes(it.Bytes) + "."); return; } } catch { }
            bool program = it.Kind == "program";
            string body = program
                ? "Close " + it.Name + " first. AllScope moves the folder to\n" + dest + "\nand leaves a link (a \"junction\") at the old place, so Windows and the program still find it there. Shortcuts, updates and uninstalling keep working.\n\nA PowerShell window shows the copy; don't close it until it says done."
                : "Moves the folder to\n" + dest + "\n\nA PowerShell window shows the copy; don't close it until it says done.";
            if (!DarkDialog.Confirm(this, "Move " + Path.GetFileName(src) + " (" + Theme.Bytes(it.Bytes) + ")?", body, null, "Move It", Theme.Accent)) return;
            var sb = new StringBuilder();
            sb.AppendLine("$src = " + Q(src) + "; $dst = " + Q(dest));
            sb.AppendLine("robocopy $src $dst /E /MOVE /COPY:DAT /DCOPY:DAT /R:1 /W:1 /NFL /NDL /NP");
            sb.AppendLine("$rc = $LASTEXITCODE");
            sb.AppendLine("if ($rc -ge 8 -or (Test-Path -LiteralPath $src)) { Write-Host ''; Write-Host 'Some files could not be moved (is it still running?). Nothing was deleted that was not copied first. Close it and run Move again.' -ForegroundColor Red; return }");
            if (program) sb.AppendLine("cmd /c mklink /J \"$src\" \"$dst\" | Out-Null; if (Test-Path -LiteralPath $src) { Write-Host 'Done. It now lives on the other drive, linked from the old place.' -ForegroundColor Green } else { Write-Host 'Moved, but the link could not be made: start it from the new folder.' -ForegroundColor Yellow }");
            else sb.AppendLine("Write-Host 'Done.' -ForegroundColor Green");
            string err = RunVisibleScript("Moving " + Path.GetFileName(src), sb.ToString(), true);
            if (!string.IsNullOrEmpty(err)) DarkDialog.Info(this, "Couldn't start PowerShell", err);
        }

        void DiskRemoveOs(SpaceItem it)
        {
            string root = it.Path;
            string sysRoot = @"C:\";
            try { sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)); } catch { }
            if (!_demo && string.Equals(root, sysRoot, StringComparison.OrdinalIgnoreCase)) { DarkDialog.Info(this, "That's this Windows", "AllScope won't remove the Windows that's running."); return; }
            if (_demo) { ShowOldWindowsPlan(root, OldWindowsPlan.Demo(root)); return; }
            // look through it first (a minute or so on a big install), then show exactly what happens
            _diskView.SetStatus("Looking through the old Windows on " + root.TrimEnd('\\') + " …", Theme.Accent);
            var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(5));
            System.Threading.Tasks.Task.Run(() =>
            {
                List<OldWinEntry> plan = null; string err = null;
                try { plan = OldWindowsPlan.Analyze(root, cts.Token, msg => BeginInvoke((Action)(() => _diskView.SetStatus(msg, Theme.Accent)))); }
                catch (Exception ex) { err = ex is OperationCanceledException ? "It took too long to look through." : ex.Message; }
                BeginInvoke((Action)(() =>
                {
                    RefreshDiskView();
                    if (plan == null) { DarkDialog.Info(this, "Couldn't look through it", err); return; }
                    ShowOldWindowsPlan(root, plan);
                }));
            });
        }

        void ShowOldWindowsPlan(string root, List<OldWinEntry> plan)
        {
            using (var f = new OldWindowsForm(root, plan))
            {
                f.ShowDialog(this);
                if (!f.Confirmed) return;
            }
            if (DemoNote()) return;
            string err = RunVisibleScript("Removing the old Windows on " + root.TrimEnd('\\'), OldWindowsPlan.Script(root, plan, Q), true);
            if (!string.IsNullOrEmpty(err)) DarkDialog.Info(this, "Couldn't start PowerShell", err);
        }

        /// <summary>Windows' own leftovers, cleaned the way Windows' Disk Cleanup does it, in one admin window.</summary>
        void DiskWindowsCleanup(List<SpaceItem> what)
        {
            if (DemoNote()) return;
            string list = string.Join("\n", what.Select(i => "  • " + i.Name + (i.Bytes > 0 ? " (" + Theme.Bytes(i.Bytes) + ")" : "")));
            bool sxs = what.Any(i => i.Kind == "winsxs");
            if (!DarkDialog.Confirm(this, "Clean up Windows' leftovers?", list + "\n\nNone of these are your files." + (sxs ? " Cleaning old update files takes a few minutes; leave the window open until it finishes." : ""), null, "Clean Up", Theme.Accent)) return;
            var sb = new StringBuilder();
            foreach (var it in what)
            {
                switch (it.Kind)
                {
                    case "wu":
                        sb.AppendLine("Write-Host 'Clearing Windows Update downloads...'");
                        sb.AppendLine("Stop-Service wuauserv, bits -Force -ErrorAction SilentlyContinue");
                        sb.AppendLine("Remove-Item -Path (Join-Path $env:windir 'SoftwareDistribution\\Download\\*') -Recurse -Force -ErrorAction SilentlyContinue");
                        sb.AppendLine("Start-Service wuauserv, bits -ErrorAction SilentlyContinue");
                        break;
                    case "do":
                        sb.AppendLine("Write-Host 'Clearing the Delivery Optimization cache...'");
                        sb.AppendLine("try { Delete-DeliveryOptimizationCache -Force -ErrorAction Stop } catch { Stop-Service dosvc -Force -ErrorAction SilentlyContinue; Remove-Item -Path " + Q(it.Path + "\\*") + " -Recurse -Force -ErrorAction SilentlyContinue; Start-Service dosvc -ErrorAction SilentlyContinue }");
                        break;
                    case "dumps":
                        sb.AppendLine("Write-Host 'Removing crash dumps and error reports...'");
                        if (it.Path.EndsWith(".DMP", StringComparison.OrdinalIgnoreCase)) sb.AppendLine("Remove-Item -LiteralPath " + Q(it.Path) + " -Force -ErrorAction SilentlyContinue");
                        else foreach (var sub in new[] { "ReportArchive", "ReportQueue", "Temp" }) sb.AppendLine("Remove-Item -Path " + Q(Path.Combine(it.Path, sub) + "\\*") + " -Recurse -Force -ErrorAction SilentlyContinue");
                        break;
                    case "winsxs":
                        sb.AppendLine("Write-Host 'Removing old Windows update files (Windows cleanup, takes a few minutes)...'");
                        sb.AppendLine("Dism.exe /Online /Cleanup-Image /StartComponentCleanup");
                        break;
                }
            }
            sb.AppendLine("Write-Host ''; Write-Host 'Done. Press Scan again in AllScope to see the space you got back.' -ForegroundColor Green");
            string err = RunChangeScript("Cleaning up Windows' leftovers", sb.ToString(), "before cleaning up Windows files");
            if (!string.IsNullOrEmpty(err)) DarkDialog.Info(this, "Couldn't start PowerShell", err);
        }

        void DiskEmptyBin(SpaceItem it)
        {
            if (DemoNote()) return;
            if (!DarkDialog.Confirm(this, "Empty the Recycle Bin?", "Frees " + Theme.Bytes(it.Bytes) + ". The deleted files are gone for good.", null, "Empty It", Theme.Bad)) return;
            DiskScan.SHEmptyRecycleBin(Handle, null, 0x1 | 0x4);
            _disk.Items.Remove(it);
            RefreshDiskView();
        }

        void DiskCleanTemp(SpaceItem it)
        {
            if (DemoNote()) return;
            string tmp = it.Path;
            Task.Run(() =>
            {
                long freed = 0;
                var cutoff = DateTime.Now.AddDays(-7);
                foreach (var f in SafeFiles(tmp))
                {
                    try { var fi = new FileInfo(f); if (fi.LastWriteTime < cutoff) { long l = fi.Length; fi.Delete(); freed += l; } } catch { }
                }
                try { foreach (var d in Directory.GetDirectories(tmp)) try { if (Directory.GetLastWriteTime(d) < cutoff && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { } } catch { }
                try { BeginInvoke((Action)(() => { it.Bytes = Math.Max(0, it.Bytes - freed); RefreshDiskView(); DarkDialog.Info(this, "Temporary files cleaned", "Freed " + Theme.Bytes(freed) + ". Files in use or newer than a week were left."); })); } catch { }
            });
        }

        static IEnumerable<string> SafeFiles(string root)
        {
            var stack = new Stack<string>(); stack.Push(root);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                string[] fs = null, ds = null;
                try { fs = Directory.GetFiles(d); } catch { }
                if (fs != null) foreach (var f in fs) yield return f;
                try { ds = Directory.GetDirectories(d); } catch { }
                if (ds != null) foreach (var s in ds) { try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) == 0) stack.Push(s); } catch { } }
            }
        }
    }
}
