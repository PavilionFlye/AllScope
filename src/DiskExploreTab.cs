using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AllScope
{
    // Disk Space > Explore Drive: wiring between the tab's buttons, the scan and the explorer.
    internal sealed partial class MainForm
    {
        DirScan.Result _explore;
        CancellationTokenSource _exploreCts;
        string _exploreStatus;

        void BuildExplore()
        {
            var v = _diskView;
            v.Mode.Selected = _settings.DiskExplore ? 1 : 0;
            v.Mode.SelectedChanged += (s, e) => SetDiskMode(v.Mode.Selected == 1);
            v.Explorer.DeleteAsked += ExploreDelete;
            v.Explorer.ActionAsked += ExploreAction;
            if (_demo && Program.Arg("--explore") != null) { _settings.DiskExplore = true; v.Mode.Selected = 1; _explore = DirScan.Demo(); }
            ApplyDiskMode();
            if (_explore != null) v.Explorer.SetResult(_explore);
            if (_demo && _explore != null && Program.Arg("--explore-zoom") != null)
            {
                // screenshots: zoom into Steam's games and pick the biggest
                DirNode common = _explore.Root;
                foreach (var part in new[] { "Program Files (x86)", "Steam", "steamapps", "common" }) common = common.Kids.First(k => k.Name == part);
                v.Explorer.Zoom(common);
                var game = common.Kids[0];
                v.Explorer.List.Select(game, false);
            }
        }

        void SetDiskMode(bool explore)
        {
            if (_settings.DiskExplore == explore) return;
            _settings.DiskExplore = explore;
            _settings.Save();
            ApplyDiskMode();
            if (explore) UpdateExploreButtons(); else RefreshDiskView();
        }

        void ApplyDiskMode()
        {
            var v = _diskView;
            bool ex = _settings.DiskExplore;
            v.SuspendLayout();
            v.Explorer.Visible = ex;
            v.List.Visible = v.Drives.Visible = !ex;
            v.MinSize.Visible = v.Days.Visible = v.Search.Visible = !ex;
            v.ResumeLayout();
            if (ex) v.Explorer.BringToFront();
            v.SetSubtitle(ex ? "Everything on the drive, biggest first, and a map of what fills it" : "Big games and programs you haven't used in a while, and other space you can get back");
            UpdateDiskButtons();
        }

        string ExploreRoot
        {
            get
            {
                string r = _settings.DiskExploreRoot;
                if (!string.IsNullOrEmpty(r)) return r;
                try { return Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\'); } catch { return "C:"; }
            }
        }

        static string RootLabel(string r) { return r.Length <= 3 ? "Drive " + r.TrimEnd('\\') : Path.GetFileName(r.TrimEnd('\\')); }

        void UpdateExploreButtons()
        {
            var v = _diskView;
            v.Scan.Text = _exploreCts != null ? "Stop" : _explore == null ? "Scan " + ExploreRoot.TrimEnd('\\') : "Scan Again";
            v.DriveBtn.Text = RootLabel(ExploreRoot);
            v.DriveBtn.On = true;
            if (_exploreCts != null) v.SetStatus(_exploreStatus ?? "Starting…", Theme.Accent);
            else if (_explore != null)
            {
                var r = _explore;
                string t = r.Files.ToString("N0") + " files in " + r.Folders.ToString("N0") + " folders, " + Theme.Bytes(r.Root.Size) + " · took " + (r.Took.TotalSeconds < 90 ? (int)Math.Max(1, r.Took.TotalSeconds) + " s" : (int)r.Took.TotalMinutes + " min");
                if (r.CloudBytes > (64L << 20)) t += " · " + Theme.Bytes(r.CloudBytes) + " of cloud files not on this PC";
                v.SetStatus(t, Theme.TextDim);
            }
            else v.SetStatus("", Theme.TextDim);
            v.Bar.Relayout();
        }

        void ExploreDriveMenu()
        {
            var m = DarkMenus.New();
            var head = DarkMenus.Item("Look through…", null); head.Enabled = false; m.Items.Add(head);
            var drives = FixedDrives();
            if (_demo && drives.Count == 0) drives.Add(new DriveSummary { Root = "C:\\", Label = "Windows", Total = 1L << 40, Free = 120L << 30, IsSystem = true });
            foreach (var d in drives)
            {
                string key = d.Root.TrimEnd('\\').ToUpperInvariant();
                var it = DarkMenus.Item("   " + key + "  " + (string.IsNullOrEmpty(d.Label) ? "" : d.Label + "  ") + "·  " + Theme.Bytes(d.Free) + " free of " + Theme.Bytes(d.Total) + (d.IsSystem ? "  (Windows)" : ""), () => PickExploreRoot(key));
                it.Checked = string.Equals(ExploreRoot.TrimEnd('\\'), key, StringComparison.OrdinalIgnoreCase);
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(DarkMenus.Item("   A Folder…", () =>
            {
                using (var d = new FolderBrowserDialog { Description = "Pick a folder to look through", ShowNewFolderButton = false })
                {
                    if (ExploreRoot.Length > 3) d.SelectedPath = ExploreRoot;
                    if (d.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(d.SelectedPath)) PickExploreRoot(d.SelectedPath);
                }
            }));
            m.Show(_diskView.DriveBtn, new Point(0, _diskView.DriveBtn.Height + Theme.S(4)));
        }

        void PickExploreRoot(string root)
        {
            if (string.Equals(root, ExploreRoot, StringComparison.OrdinalIgnoreCase) && _explore != null) return;
            _settings.DiskExploreRoot = root;
            _settings.Save();
            if (_exploreCts != null) _exploreCts.Cancel();
            _explore = null;
            _diskView.Explorer.SetResult(null);
            _diskView.Explorer.SetEmptyText("Press Scan to look through " + RootLabel(root) + ".");
            UpdateExploreButtons();   // scanning is always the user's call
        }

        void StartExploreScan()
        {
            if (_demo) { _explore = DirScan.Demo(); _diskView.Explorer.SetResult(_explore); UpdateExploreButtons(); return; }
            string root = ExploreRoot;
            if (!Directory.Exists(root.Length == 2 ? root + "\\" : root)) { DarkDialog.Info(this, "Can't find " + root, "It may have been unplugged, renamed or removed. Pick another drive or folder."); return; }
            _exploreCts = new CancellationTokenSource();
            var ct = _exploreCts.Token;
            _exploreStatus = "Starting…";
            _diskView.Explorer.SetEmptyText("Looking through " + RootLabel(root) + "… The biggest drives take a minute or two.");
            UpdateExploreButtons();
            Task.Run(() =>
            {
                DirScan.Result r = null;
                string err = null;
                try
                {
                    r = DirScan.Run(root, p =>
                    {
                        _exploreStatus = "Looking through " + root.TrimEnd('\\') + " · " + p.Files.ToString("N0") + " files, " + Theme.Bytes(p.Bytes);
                        try { BeginInvoke((Action)(() => { if (_exploreCts != null) _diskView.SetStatus(_exploreStatus, Theme.Accent); })); } catch { }
                    }, ct);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { err = ex.Message; Log.Write("Explore scan: " + ex); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _exploreCts = null;
                        if (r != null) { _explore = r; _diskView.Explorer.SetResult(r); }
                        else _diskView.Explorer.SetEmptyText(err != null ? "Couldn't look through " + root + ": " + err : "Stopped. Press Scan to look again.");
                        UpdateExploreButtons();
                    }));
                }
                catch { }
            });
        }

        void ExploreAction(string target)
        {
            if (DemoNote()) return;
            try
            {
                if (target == "recycle")
                {
                    if (!DarkDialog.Confirm(this, "Empty the Recycle Bin?", "Everything in it is deleted for good, on every drive.", null, "Empty It", Theme.Bad)) return;
                    DiskScan.SHEmptyRecycleBin(Handle, null, 0x1 | 0x4);
                    DarkDialog.Info(this, "Recycle Bin emptied", "Press Scan Again to see the space you got back.");
                    return;
                }
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var psi = new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true };
                    using (System.Diagnostics.Process.Start(psi)) { }
                    return;
                }
                UserShell.Open(target);
            }
            catch (Exception ex) { DarkDialog.Info(this, "Couldn't open it", ex.Message); }
        }

        void ExploreDelete(DirNode n)
        {
            if (n == null || !SpaceHints.CanDelete(n)) return;
            if (DemoNote()) return;
            string path = n.FullPath;
            var hint = SpaceHints.For(n);
            string body = "Moves " + (n.IsDir ? "the folder and everything in it (" + n.Files.ToString("N0") + " files, " : "it (") + Theme.Bytes(n.Size) + ") to the Recycle Bin. You can put it back from there until you empty the bin; the space comes back when you empty it.\n\n" + path;
            if (hint != null) body += "\n\n" + hint.Text;
            if (!DarkDialog.Confirm(this, "Delete \"" + n.Name + "\"?", body, null, "Move to the Recycle Bin", Theme.Bad)) return;
            int code;
            try { code = Recycle(path); }
            catch (Exception ex) { DarkDialog.Info(this, "Couldn't delete it", ex.Message); return; }
            bool gone = n.IsDir ? !Directory.Exists(path) : !File.Exists(path);
            if (!gone)
            {
                DarkDialog.Info(this, "It's still there", code == 0 ? "Windows stopped partway: something is probably using it. Close the program that has it open and try again." : "Windows couldn't delete it (code " + code + "). A program may have it open, or it needs a permission AllScope doesn't have.");
                return;
            }
            DirScan.Remove(_explore, n);
            _diskView.Explorer.List.Select(n.Parent, false);
            _diskView.Explorer.Changed();
            UpdateExploreButtons();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

        /// <summary>Sends a file or folder to the Recycle Bin (Windows asks if it's too big for the bin).</summary>
        int Recycle(string path)
        {
            const uint FO_DELETE = 3;
            const ushort FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMATION = 0x10, FOF_WANTNUKEWARNING = 0x4000;
            var op = new SHFILEOPSTRUCT { hwnd = Handle, wFunc = FO_DELETE, pFrom = path + "\0\0", fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING };
            return SHFileOperation(ref op);
        }
    }
}
