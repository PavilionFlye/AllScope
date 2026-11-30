using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace AllScope
{
    /// <summary>One thing taking up space: a game, a program, a big folder, another Windows, the recycle bin...</summary>
    internal sealed class SpaceItem
    {
        public string Kind = "";       // "steam", "epic", "program", "folder", "os", "extra"
        public string Name = "";
        public string Path;            // folder on disk (null for e.g. the recycle bin)
        public long Bytes;
        public DateTime? LastUsed;     // null = unknown
        public string LastUsedHow;     // "Steam: last played", "Windows: last run", "files last changed"
        public string Source;          // "Steam", "Epic Games", "Installed program", "Folder", "Windows"
        public string SteamAppId, EpicApp, Uninstall, Publisher;
        public DateTime? Installed;
        public string Note;

        public string Drive { get { try { return Path != null ? System.IO.Path.GetPathRoot(Path).TrimEnd('\\') : ""; } catch { return ""; } } }
        public int DaysUnused { get { return LastUsed.HasValue ? (int)(DateTime.Now - LastUsed.Value).TotalDays : -1; } }
    }

    internal sealed class DriveSummary
    {
        public string Root, Label, Format;
        public long Total, Free;
        public bool IsSystem;
    }

    /// <summary>
    /// Finds what's using disk space and when it was last used: Steam and Epic games (their own records), installed
    /// programs (Windows' uninstall list, last-run times from Windows' Prefetch), big top-level folders on other
    /// drives, other copies of Windows, and the usual leftovers. Read-only: it never changes anything.
    /// </summary>
    internal static class DiskScan
    {
        public sealed class Result
        {
            public readonly List<SpaceItem> Items = new List<SpaceItem>();
            public readonly List<DriveSummary> Drives = new List<DriveSummary>();
            public DateTime When = DateTime.Now;
            public string Error;
            public bool PrefetchAvailable;
            /// <summary>The drives that were scanned ("C:"), or null for all of them.</summary>
            public HashSet<string> Scope;
            public bool Covers(string drive) { return Scope == null || drive == null || Scope.Contains(drive); }
        }

        [ThreadStatic] static HashSet<string> _scope;
        /// <summary>Whether a path is on one of the drives being scanned.</summary>
        static bool InScope(string path)
        {
            if (_scope == null || string.IsNullOrEmpty(path)) return true;
            try { return _scope.Contains(System.IO.Path.GetPathRoot(path).TrimEnd('\\').ToUpperInvariant()); } catch { return true; }
        }

        static readonly string SysRoot = SystemRoot();

        static string SystemRoot()
        {
            try { string w = Environment.GetFolderPath(Environment.SpecialFolder.Windows); if (!string.IsNullOrEmpty(w)) return System.IO.Path.GetPathRoot(w); } catch { }
            return @"C:\";
        }

        public static Result Run(Action<string> progress, CancellationToken ct) { return Run(progress, ct, null); }

        /// <summary>Scans the drives in <paramref name="drives"/> ("C:", "D:"), or every fixed drive when it's null or empty.</summary>
        public static Result Run(Action<string> progress, CancellationToken ct, ICollection<string> drives)
        {
            var r = new Result();
            _scope = drives != null && drives.Count > 0 ? new HashSet<string>(drives.Select(d => d.TrimEnd('\\').ToUpperInvariant())) : null;
            r.Scope = _scope;
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                        r.Drives.Add(new DriveSummary { Root = d.RootDirectory.FullName, Label = d.VolumeLabel, Format = d.DriveFormat, Total = d.TotalSize, Free = d.AvailableFreeSpace, IsSystem = string.Equals(d.RootDirectory.FullName, SysRoot, StringComparison.OrdinalIgnoreCase) });
                    }
                    catch { }
                }

                progress("Reading when programs last ran…");
                var prefetch = ReadPrefetch();
                r.PrefetchAvailable = prefetch.Count > 0;
                var claimed = new List<string>();   // folders already listed (so the folder scan doesn't repeat them)

                progress("Looking for Steam games…");
                foreach (var it in SteamGames(prefetch, ct)) { r.Items.Add(it); claimed.Add(it.Path); }
                progress("Looking for Epic games…");
                foreach (var it in EpicGames(prefetch, ct)) { r.Items.Add(it); claimed.Add(it.Path); }
                progress("Reading installed programs…");
                foreach (var it in Programs(prefetch, claimed, progress, ct)) { r.Items.Add(it); if (it.Path != null) claimed.Add(it.Path); }

                progress("Looking for other Windows installs…");
                var scanDrives = r.Drives.Where(d => InScope(d.Root)).ToList();
                foreach (var it in OtherWindows(scanDrives, progress, ct)) { r.Items.Add(it); claimed.Add(it.Path); }
                progress("Checking big folders on your other drives…");
                foreach (var it in BigFolders(scanDrives, claimed, prefetch, progress, ct)) r.Items.Add(it);
                progress("Checking the usual leftovers…");
                foreach (var it in Extras(ct)) r.Items.Add(it);
                progress("Checking Windows' own leftovers…");
                foreach (var it in WindowsLeftovers(ct)) r.Items.Add(it);
            }
            catch (OperationCanceledException) { r.Error = "Stopped."; }
            catch (Exception ex) { r.Error = ex.Message; Log.Write("Disk scan: " + ex); }
            finally { _scope = null; }
            return r;
        }

        // ------------------------------------------------------------------ last used

        /// <summary>exe name (upper case) → last time Windows saw it start (from C:\Windows\Prefetch).</summary>
        static Dictionary<string, DateTime> ReadPrefetch()
        {
            var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.pf"))
                {
                    int dash = f.Name.LastIndexOf('-');
                    if (dash <= 0) continue;
                    string exe = f.Name.Substring(0, dash);
                    DateTime t = f.LastWriteTime, old;
                    if (!map.TryGetValue(exe, out old) || t > old) map[exe] = t;
                }
            }
            catch { }
            return map;
        }

        /// <summary>Latest Prefetch time of any .exe in the folder (a few levels deep: games keep theirs in Binaries\Win64).</summary>
        static DateTime? LastRun(string folder, Dictionary<string, DateTime> prefetch, string extraExe = null)
        {
            if (prefetch.Count == 0 || string.IsNullOrEmpty(folder)) return null;
            DateTime? best = null;
            Action<string> consider = name =>
            {
                DateTime t;
                if (name != null && prefetch.TryGetValue(name, out t) && (best == null || t > best)) best = t;
            };
            if (extraExe != null) consider(System.IO.Path.GetFileName(extraExe));
            int seen = 0;
            foreach (var f in Files(folder, "*.exe", 4))
            {
                consider(System.IO.Path.GetFileName(f));
                if (++seen > 400) break;
            }
            return best;
        }

        static IEnumerable<string> Files(string root, string pattern, int depth)
        {
            var stack = new Stack<KeyValuePair<string, int>>();
            stack.Push(new KeyValuePair<string, int>(root, 0));
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                string[] files = null, dirs = null;
                try { files = Directory.GetFiles(cur.Key, pattern); } catch { }
                if (files != null) foreach (var f in files) yield return f;
                if (cur.Value >= depth) continue;
                try { dirs = Directory.GetDirectories(cur.Key); } catch { }
                if (dirs != null) foreach (var d in dirs) if (!IsLink(d)) stack.Push(new KeyValuePair<string, int>(d, cur.Value + 1));
            }
        }

        static bool IsLink(string dir) { try { return (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; } catch { return true; } }

        /// <summary>Total size of a folder (not following links) and the newest file time in it.</summary>
        public static long FolderSize(string root, CancellationToken ct, out DateTime newest)
        {
            long total = 0; newest = DateTime.MinValue;
            var stack = new Stack<DirectoryInfo>();
            try { stack.Push(new DirectoryInfo(root)); } catch { return 0; }
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var d = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = d.GetFileSystemInfos(); } catch { continue; }
                foreach (var e in entries)
                {
                    try
                    {
                        if ((e.Attributes & FileAttributes.Directory) != 0)
                        {
                            if ((e.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push((DirectoryInfo)e);
                            continue;
                        }
                        var fi = (FileInfo)e;
                        total += fi.Length;
                        if (fi.LastWriteTime > newest && fi.LastWriteTime < DateTime.Now.AddDays(1)) newest = fi.LastWriteTime;
                    }
                    catch { }
                }
            }
            return total;
        }

        // ------------------------------------------------------------------ Steam

        static string Vdf(string text, string key)
        {
            var m = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Replace("\\\\", "\\") : null;
        }

        public static List<string> SteamLibraries()
        {
            var libs = new List<string>();
            string steam = null;
            try { steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string; } catch { }
            if (steam == null) try { steam = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string; } catch { }
            if (steam == null) return libs;
            steam = steam.Replace('/', '\\');
            libs.Add(steam);
            try
            {
                string vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    {
                        string p = m.Groups[1].Value.Replace("\\\\", "\\");
                        if (!libs.Any(x => string.Equals(x.TrimEnd('\\'), p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) libs.Add(p);
                    }
            }
            catch { }
            return libs;
        }

        static IEnumerable<SpaceItem> SteamGames(Dictionary<string, DateTime> prefetch, CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            foreach (var lib in SteamLibraries())
            {
                string apps = System.IO.Path.Combine(lib, "steamapps");
                string[] manifests;
                try { manifests = Directory.GetFiles(apps, "appmanifest_*.acf"); } catch { continue; }
                foreach (var mf in manifests)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string t = File.ReadAllText(mf);
                        string name = Vdf(t, "name"), dir = Vdf(t, "installdir"), id = Vdf(t, "appid");
                        if (name == null || dir == null) continue;
                        if (id == "228980") continue;   // Steamworks Common Redistributables
                        long size; long.TryParse(Vdf(t, "SizeOnDisk") ?? "0", out size);
                        long played; long.TryParse(Vdf(t, "LastPlayed") ?? "0", out played);
                        string folder = System.IO.Path.Combine(apps, "common", dir);
                        if (!InScope(folder)) continue;
                        var it = new SpaceItem { Kind = "steam", Source = "Steam", Name = name, Path = folder, Bytes = size, SteamAppId = id };
                        if (played > 0) { it.LastUsed = DateTimeOffset.FromUnixTimeSeconds(played).LocalDateTime; it.LastUsedHow = "Steam: last played"; }
                        else
                        {
                            var lr = LastRun(folder, prefetch);
                            if (lr.HasValue) { it.LastUsed = lr; it.LastUsedHow = "Windows: last started"; }
                            else it.Note = "Steam has no record of it being played";
                        }
                        try { it.Installed = File.GetCreationTime(mf); } catch { }
                        if (size == 0 && Directory.Exists(folder)) { DateTime nw; it.Bytes = FolderSize(folder, ct, out nw); }
                        list.Add(it);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }
            return list;
        }

        // ------------------------------------------------------------------ Epic

        static string Json(string text, string key)
        {
            var m = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(\"((?:[^\"\\\\]|\\\\.)*)\"|(-?\\d+))");
            if (!m.Success) return null;
            return m.Groups[2].Success && m.Groups[1].Value.StartsWith("\"") ? Regex.Unescape(m.Groups[2].Value) : m.Groups[3].Value;
        }

        static IEnumerable<SpaceItem> EpicGames(Dictionary<string, DateTime> prefetch, CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            string[] files;
            try { files = Directory.GetFiles(dir, "*.item"); } catch { return list; }
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    string t = File.ReadAllText(f);
                    string name = Json(t, "DisplayName"), loc = Json(t, "InstallLocation"), app = Json(t, "AppName"), exe = Json(t, "LaunchExecutable");
                    if (name == null || loc == null) continue;
                    if (!InScope(loc)) continue;
                    long size; long.TryParse(Json(t, "InstallSize") ?? "0", out size);
                    var it = new SpaceItem { Kind = "epic", Source = "Epic Games", Name = name, Path = loc, Bytes = size, EpicApp = app };
                    var lr = LastRun(loc, prefetch, exe);
                    if (lr.HasValue) { it.LastUsed = lr; it.LastUsedHow = "Windows: last started"; }
                    try { it.Installed = File.GetCreationTime(f); } catch { }
                    list.Add(it);
                }
                catch { }
            }
            return list;
        }

        // ------------------------------------------------------------------ installed programs

        static IEnumerable<SpaceItem> Programs(Dictionary<string, DateTime> prefetch, List<string> claimed, Action<string> progress, CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var roots = new[]
            {
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64),
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32),
                Tuple.Create(RegistryHive.CurrentUser, RegistryView.Registry64),
            };
            foreach (var rt in roots)
            {
                RegistryKey baseKey = null, un = null;
                try
                {
                    baseKey = RegistryKey.OpenBaseKey(rt.Item1, rt.Item2);
                    un = baseKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (un == null) continue;
                    foreach (var sub in un.GetSubKeyNames())
                    {
                        ct.ThrowIfCancellationRequested();
                        using (var k = un.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            string name = k.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            if (Convert.ToInt32(k.GetValue("SystemComponent") ?? 0) == 1) continue;
                            if (k.GetValue("ParentKeyName") != null || (k.GetValue("ReleaseType") as string ?? "").Contains("Update")) continue;
                            if (sub.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase)) continue;   // listed from Steam already
                            string loc = (k.GetValue("InstallLocation") as string ?? "").Trim().Trim('"');
                            string unst = k.GetValue("UninstallString") as string;
                            if (string.IsNullOrEmpty(unst)) continue;
                            if (!seen.Add(name + "|" + loc)) continue;
                            if (loc.Length > 0 && claimed.Any(c => c != null && loc.TrimEnd('\\').Equals(c.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))) continue;
                            var it = new SpaceItem { Kind = "program", Source = "Installed program", Name = name, Uninstall = unst, Publisher = k.GetValue("Publisher") as string };
                            long kb = 0;
                            try { kb = Convert.ToInt64(k.GetValue("EstimatedSize") ?? 0); } catch { }
                            it.Bytes = kb * 1024;
                            if (loc.Length > 3 && Directory.Exists(loc) && !IsSystemFolder(loc)) it.Path = loc;
                            string date = k.GetValue("InstallDate") as string;
                            DateTime idt;
                            if (date != null && DateTime.TryParseExact(date, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out idt)) it.Installed = idt;
                            string icon = (k.GetValue("DisplayIcon") as string ?? "").Split(',')[0].Trim('"');
                            var lr = LastRun(it.Path, prefetch, icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? icon : null);
                            if (lr == null && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                DateTime t;
                                if (prefetch.TryGetValue(System.IO.Path.GetFileName(icon), out t)) lr = t;
                            }
                            if (lr.HasValue) { it.LastUsed = lr; it.LastUsedHow = "Windows: last started"; }
                            list.Add(it);
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                finally { if (un != null) un.Dispose(); if (baseKey != null) baseKey.Dispose(); }
            }
            list.RemoveAll(i => i.Path != null && !InScope(i.Path));
            // Measure the folders the uninstall list gives a location for (its own size is often missing or stale).
            int n = 0, total = list.Count(i => i.Path != null);
            foreach (var it in list.Where(i => i.Path != null))
            {
                ct.ThrowIfCancellationRequested();
                progress("Measuring programs… " + (++n) + " of " + total);
                DateTime nw;
                long b = FolderSize(it.Path, ct, out nw);
                if (b > 0) it.Bytes = b;
            }
            return list;
        }

        static bool IsSystemFolder(string p)
        {
            string t = p.TrimEnd('\\');
            foreach (var sf in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile })
            {
                string s = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(s) && string.Equals(s.TrimEnd('\\'), t, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return t.Length <= 3;
        }

        // ------------------------------------------------------------------ other Windows installs

        static readonly string[] OsFolders = { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users" };

        static IEnumerable<SpaceItem> OtherWindows(List<DriveSummary> drives, Action<string> progress, CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            foreach (var d in drives)
            {
                if (d.IsSystem) continue;
                string win = System.IO.Path.Combine(d.Root, "Windows");
                if (!File.Exists(System.IO.Path.Combine(win, @"System32\ntoskrnl.exe"))) continue;
                progress("Measuring the Windows install on " + d.Root.TrimEnd('\\') + "…");
                var it = new SpaceItem { Kind = "os", Source = "Windows", Name = "Another copy of Windows on " + d.Root.TrimEnd('\\'), Path = d.Root };
                var parts = new List<string>();
                foreach (var f in OsFolders)
                {
                    string p = System.IO.Path.Combine(d.Root, f);
                    if (!Directory.Exists(p)) continue;
                    DateTime nw;
                    long b = FolderSize(p, ct, out nw);
                    it.Bytes += b;
                    parts.Add(f + " " + Theme.Bytes(b));
                }
                // When that Windows last ran: its registry hive is written whenever it's in use.
                try
                {
                    var hive = new FileInfo(System.IO.Path.Combine(win, @"System32\config\SOFTWARE"));
                    if (hive.Exists) { it.LastUsed = hive.LastWriteTime; it.LastUsedHow = "last time that Windows was running"; }
                }
                catch { }
                string ver = null;
                try { var fv = FileVersionInfo.GetVersionInfo(System.IO.Path.Combine(win, @"System32\ntoskrnl.exe")); ver = fv.ProductVersion; } catch { }
                it.Note = (ver != null ? "Windows " + ver + ". " : "") + string.Join(" · ", parts);
                list.Add(it);
            }
            // Windows.old on the system drive (left by an upgrade or reinstall)
            string old = System.IO.Path.Combine(SysRoot, "Windows.old");
            if (InScope(old) && Directory.Exists(old))
            {
                DateTime nw;
                long b = FolderSize(old, ct, out nw);
                list.Add(new SpaceItem { Kind = "extra", Source = "Windows", Name = "Windows.old (the previous Windows, kept after an upgrade)", Path = old, Bytes = b, LastUsed = Directory.GetLastWriteTime(old), LastUsedHow = "created", Note = "Safe to remove once you're happy with the current Windows: Settings > System > Storage > Temporary files > Previous Windows installation(s)." });
            }
            return list;
        }

        // ------------------------------------------------------------------ big folders on other drives

        static readonly HashSet<string> SkipTop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "System Volume Information", "Recovery", "$WinREAgent", "Config.Msi", "PerfLogs", "MSOCache", "$SysReset", "$Windows.~BT", "$Windows.~WS", "Documents and Settings" };

        static IEnumerable<SpaceItem> BigFolders(List<DriveSummary> drives, List<string> claimed, Dictionary<string, DateTime> prefetch, Action<string> progress, CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            foreach (var d in drives)
            {
                if (d.IsSystem) continue;
                bool hasOs = File.Exists(System.IO.Path.Combine(d.Root, @"Windows\System32\ntoskrnl.exe"));
                string[] tops;
                try { tops = Directory.GetDirectories(d.Root); } catch { continue; }
                foreach (var top in tops)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = System.IO.Path.GetFileName(top);
                    if (SkipTop.Contains(name) || IsLink(top)) continue;
                    if (hasOs && OsFolders.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;   // counted with that Windows
                    // a Steam library or a folder holding listed games: measure only what isn't listed already
                    if (claimed.Any(c => c != null && (c.TrimEnd('\\').Equals(top, StringComparison.OrdinalIgnoreCase) || c.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase)))) continue;
                    progress("Measuring " + top + "…");
                    DateTime newest;
                    long b = FolderSize(top, ct, out newest);
                    if (b < 200L << 20) continue;
                    var it = new SpaceItem { Kind = "folder", Source = "Folder", Name = top, Path = top, Bytes = b };
                    var lr = LastRun(top, prefetch);
                    if (lr.HasValue) { it.LastUsed = lr; it.LastUsedHow = "Windows: a program in it last started"; }
                    else if (newest > DateTime.MinValue) { it.LastUsed = newest; it.LastUsedHow = "files last changed"; }
                    list.Add(it);
                }
            }
            return list;
        }

        // ------------------------------------------------------------------ leftovers

        static IEnumerable<SpaceItem> Extras(CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            try
            {
                var info = new SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(SHQUERYRBINFO)) };
                if (SHQueryRecycleBin(null, ref info) == 0 && info.i64Size > 0)
                    list.Add(new SpaceItem { Kind = "recycle", Source = "Windows", Name = "Recycle Bin (" + info.i64NumItems.ToString("N0") + " items, all drives)", Bytes = info.i64Size, Note = "Files you deleted. Emptying it frees the space for good." });
            }
            catch { }
            try
            {
                string tmp = System.IO.Path.GetTempPath();
                DateTime nw;
                long b = InScope(tmp) ? FolderSize(tmp, ct, out nw) : 0;
                if (b > 100L << 20) list.Add(new SpaceItem { Kind = "temp", Source = "Windows", Name = "Temporary files (" + tmp.TrimEnd('\\') + ")", Path = tmp, Bytes = b, Note = "Installers and apps leave files here. Cleaning removes ones older than a week that aren't in use." });
            }
            catch { }
            try
            {
                string dl = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                if (InScope(dl) && Directory.Exists(dl))
                {
                    DateTime nw;
                    long b = FolderSize(dl, ct, out nw);
                    if (b > 500L << 20) list.Add(new SpaceItem { Kind = "downloads", Source = "Folder", Name = "Downloads folder", Path = dl, Bytes = b, LastUsed = nw > DateTime.MinValue ? nw : (DateTime?)null, LastUsedHow = "newest file", Note = "Old installers and zips pile up here. Sort by size in Explorer and delete what you don't need." });
                }
            }
            catch { }
            return list;
        }

        /// <summary>Windows files it doesn't need any more (none of them are your files).</summary>
        static IEnumerable<SpaceItem> WindowsLeftovers(CancellationToken ct)
        {
            var list = new List<SpaceItem>();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(win) || !InScope(win)) return list;
            Action<string, string, string, string, long> add = (kind, name, path, note, min) =>
            {
                try
                {
                    if (!Directory.Exists(path)) return;
                    DateTime nw;
                    long b = FolderSize(path, ct, out nw);
                    if (b >= min) list.Add(new SpaceItem { Kind = kind, Source = "Windows", Name = name, Path = path, Bytes = b, Note = note });
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            };
            add("wu", "Windows Update downloads", System.IO.Path.Combine(win, @"SoftwareDistribution\Download"), "Update files that are already installed. Windows downloads them again if it ever needs to.", 200L << 20);
            add("do", "Delivery Optimization cache", System.IO.Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), "Copies of updates kept to share with other PCs. Safe to clear.", 200L << 20);
            add("dumps", "Crash dumps and error reports", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER"), "Reports from programs that crashed. Only useful to someone debugging them.", 100L << 20);
            try
            {
                string mem = System.IO.Path.Combine(win, "MEMORY.DMP");
                if (File.Exists(mem)) list.Add(new SpaceItem { Kind = "dumps", Source = "Windows", Name = "Blue-screen memory dump (MEMORY.DMP)", Path = mem, Bytes = new FileInfo(mem).Length, LastUsed = File.GetLastWriteTime(mem), LastUsedHow = "written", Note = "Saved after a blue screen. Only useful for diagnosing that crash." });
            }
            catch { }
            // the component store: old versions of Windows files kept after updates (only DISM can measure and clean it properly)
            list.Add(new SpaceItem { Kind = "winsxs", Source = "Windows", Name = "Old Windows update files (component store)", Path = System.IO.Path.Combine(win, "WinSxS"), Bytes = 0, Note = "Old versions of system files left after updates. Windows' own cleanup (DISM) removes the ones that are no longer needed; usually a few GB." });
            return list;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4)]
        struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, int dwFlags);

        // ------------------------------------------------------------------ demo

        public static Result Demo()
        {
            var r = new Result { PrefetchAvailable = true };
            r.Drives.Add(new DriveSummary { Root = @"C:\", Label = "Windows", Format = "NTFS", Total = 1000L << 30, Free = 212L << 30, IsSystem = true });
            r.Drives.Add(new DriveSummary { Root = @"D:\", Label = "Games", Format = "NTFS", Total = 2000L << 30, Free = 380L << 30 });
            r.Drives.Add(new DriveSummary { Root = @"E:\", Label = "Old SSD", Format = "NTFS", Total = 500L << 30, Free = 301L << 30 });
            Func<int, DateTime> ago = d => DateTime.Now.AddDays(-d).AddHours(-3);
            r.Items.Add(new SpaceItem { Kind = "os", Source = "Windows", Name = @"Another copy of Windows on E:", Path = @"E:\", Bytes = 61L << 30, LastUsed = ago(412), LastUsedHow = "last time that Windows was running", Note = "Windows 10.0.19045. Windows 24.8 GB · Program Files 14.1 GB · Program Files (x86) 6.3 GB · ProgramData 3.9 GB · Users 12.0 GB" });
            r.Items.Add(new SpaceItem { Kind = "steam", Source = "Steam", Name = "Galaxy Raiders", Path = @"D:\SteamLibrary\steamapps\common\Galaxy Raiders", Bytes = 118L << 30, LastUsed = ago(203), LastUsedHow = "Steam: last played", SteamAppId = "1" });
            r.Items.Add(new SpaceItem { Kind = "steam", Source = "Steam", Name = "Pixel Kart Online", Path = @"D:\SteamLibrary\steamapps\common\Pixel Kart", Bytes = 23L << 30, LastUsed = ago(2), LastUsedHow = "Steam: last played", SteamAppId = "2" });
            r.Items.Add(new SpaceItem { Kind = "steam", Source = "Steam", Name = "Dungeon Tactics Remastered", Path = @"D:\SteamLibrary\steamapps\common\Dungeon Tactics", Bytes = 41L << 30, Note = "Steam has no record of it being played", Installed = ago(540) });
            r.Items.Add(new SpaceItem { Kind = "epic", Source = "Epic Games", Name = "Skyfall Racing", Path = @"D:\Epic Games\SkyfallRacing", Bytes = 72L << 30, LastUsed = ago(318), LastUsedHow = "Windows: last started", EpicApp = "demo" });
            r.Items.Add(new SpaceItem { Kind = "program", Source = "Installed program", Name = "Contoso Video Studio 2021", Path = @"C:\Program Files\Contoso\Video Studio", Bytes = 9L << 30, LastUsed = ago(266), LastUsedHow = "Windows: last started", Uninstall = "demo", Publisher = "Contoso" });
            r.Items.Add(new SpaceItem { Kind = "program", Source = "Installed program", Name = "Fabrikam 3D Modeler", Path = @"C:\Program Files\Fabrikam\Modeler", Bytes = 3400L << 20, Uninstall = "demo", Publisher = "Fabrikam", Installed = ago(700) });
            r.Items.Add(new SpaceItem { Kind = "program", Source = "Installed program", Name = "Discord", Path = @"C:\Users\You\AppData\Local\Discord", Bytes = 900L << 20, LastUsed = ago(0), LastUsedHow = "Windows: last started", Uninstall = "demo" });
            r.Items.Add(new SpaceItem { Kind = "folder", Source = "Folder", Name = @"D:\Old Backups", Path = @"D:\Old Backups", Bytes = 186L << 30, LastUsed = ago(690), LastUsedHow = "files last changed" });
            r.Items.Add(new SpaceItem { Kind = "folder", Source = "Folder", Name = @"D:\Emulation", Path = @"D:\Emulation", Bytes = 254L << 30, LastUsed = ago(6), LastUsedHow = "Windows: a program in it last started" });
            r.Items.Add(new SpaceItem { Kind = "extra", Source = "Windows", Name = "Windows.old (the previous Windows, kept after an upgrade)", Path = @"C:\Windows.old", Bytes = 27L << 30, LastUsed = ago(95), LastUsedHow = "created", Note = "Safe to remove once you're happy with the current Windows: Settings > System > Storage > Temporary files > Previous Windows installation(s)." });
            r.Items.Add(new SpaceItem { Kind = "wu", Source = "Windows", Name = "Windows Update downloads", Path = @"C:\Windows\SoftwareDistribution\Download", Bytes = 6200L << 20, Note = "Update files that are already installed. Windows downloads them again if it ever needs to." });
            r.Items.Add(new SpaceItem { Kind = "do", Source = "Windows", Name = "Delivery Optimization cache", Path = @"C:\Windows\...\DeliveryOptimization\Cache", Bytes = 2900L << 20, Note = "Copies of updates kept to share with other PCs. Safe to clear." });
            r.Items.Add(new SpaceItem { Kind = "winsxs", Source = "Windows", Name = "Old Windows update files (component store)", Path = @"C:\Windows\WinSxS", Note = "Old versions of system files left after updates. Windows' own cleanup (DISM) removes the ones that are no longer needed; usually a few GB." });
            r.Items.Add(new SpaceItem { Kind = "recycle", Source = "Windows", Name = "Recycle Bin (1,204 items, all drives)", Bytes = 14L << 30, Note = "Files you deleted. Emptying it frees the space for good." });
            r.Items.Add(new SpaceItem { Kind = "downloads", Source = "Folder", Name = "Downloads folder", Path = @"C:\Users\You\Downloads", Bytes = 38L << 30, LastUsed = ago(1), LastUsedHow = "newest file", Note = "Old installers and zips pile up here. Sort by size in Explorer and delete what you don't need." });
            return r;
        }
    }
}
