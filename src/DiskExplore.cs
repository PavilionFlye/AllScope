using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AllScope
{
    /// <summary>What kind of thing a file is, for the colours in Explore Drive.</summary>
    internal enum FileKind { Video, Music, Pictures, Games, Archives, Programs, Documents, Code, System, Other, Small, Unlisted }

    internal static class FileKinds
    {
        public static readonly FileKind[] Shown = { FileKind.Games, FileKind.Video, FileKind.Programs, FileKind.Archives, FileKind.Pictures, FileKind.Music, FileKind.Documents, FileKind.Code, FileKind.System, FileKind.Other, FileKind.Small, FileKind.Unlisted };

        public static string Name(FileKind k)
        {
            switch (k)
            {
                case FileKind.Games: return "Game data";
                case FileKind.Video: return "Videos";
                case FileKind.Music: return "Music and audio";
                case FileKind.Pictures: return "Pictures";
                case FileKind.Archives: return "Zips, disk images and installers";
                case FileKind.Programs: return "Programs";
                case FileKind.Documents: return "Documents";
                case FileKind.Code: return "Code and dev tools";
                case FileKind.System: return "Windows and system files";
                case FileKind.Small: return "Small files (under 1 MB)";
                case FileKind.Unlisted: return "Used space nobody can list";
                default: return "Other files";
            }
        }

        public static Color Color(FileKind k)
        {
            switch (k)
            {
                case FileKind.Games: return System.Drawing.Color.FromArgb(214, 92, 92);
                case FileKind.Video: return System.Drawing.Color.FromArgb(224, 150, 64);
                case FileKind.Music: return System.Drawing.Color.FromArgb(214, 196, 80);
                case FileKind.Pictures: return System.Drawing.Color.FromArgb(120, 190, 96);
                case FileKind.Archives: return System.Drawing.Color.FromArgb(70, 170, 160);
                case FileKind.Programs: return System.Drawing.Color.FromArgb(84, 140, 220);
                case FileKind.Documents: return System.Drawing.Color.FromArgb(150, 120, 220);
                case FileKind.Code: return System.Drawing.Color.FromArgb(200, 110, 190);
                case FileKind.System: return System.Drawing.Color.FromArgb(128, 136, 150);
                case FileKind.Small: return System.Drawing.Color.FromArgb(92, 98, 108);
                case FileKind.Unlisted: return System.Drawing.Color.FromArgb(60, 64, 72);
                default: return System.Drawing.Color.FromArgb(170, 160, 140);
            }
        }

        static readonly Dictionary<string, FileKind> ByExt = Build();

        static Dictionary<string, FileKind> Build()
        {
            var d = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
            Action<FileKind, string> add = (k, list) => { foreach (var e in list.Split(' ')) d[e] = k; };
            add(FileKind.Video, "mp4 mkv avi mov wmv webm flv m4v mpg mpeg ts m2ts mts vob 3gp");
            add(FileKind.Music, "mp3 flac wav ogg m4a aac wma opus aiff alac mid midi wem bnk fsb");
            add(FileKind.Pictures, "jpg jpeg png gif bmp tif tiff webp heic heif raw cr2 cr3 nef arw dng psd svg ico tga dds exr hdr");
            add(FileKind.Games, "pak vpk ucas utoc uasset umap bundle assets resource ress forge bin2 big wad bsa ba2 esm esp arc dat2 rpf pck gcf ncf blob sbsar xnb bk2 bik usm cpk acb awb sdfdata pkg nsp xci iso2 wbfs rvz gcz chd 3ds cia");
            add(FileKind.Archives, "zip rar 7z gz tgz bz2 xz zst tar cab iso img vhd vhdx vmdk qcow2 dmg msi msix msixbundle appx appxbundle esd wim");
            add(FileKind.Programs, "exe dll sys ocx drv cpl scr mui winmd node pyd so");
            add(FileKind.Documents, "pdf doc docx xls xlsx ppt pptx odt ods odp rtf txt md csv epub mobi one pst ost msg eml");
            add(FileKind.Code, "cs cpp c h hpp js ts jsx tsx py java kt go rs rb php json xml yml yaml lock pdb obj lib a o class jar whl nupkg map wasm ipynb sqlite db mdb ldf mdf");
            add(FileKind.System, "log etl evtx tmp dmp cache cab_ edb jrs chk mum cat manifest");
            return d;
        }

        public static FileKind Of(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot < 0 || dot == name.Length - 1) return FileKind.Other;
            FileKind k;
            return ByExt.TryGetValue(name.Substring(dot + 1), out k) ? k : FileKind.Other;
        }
    }

    /// <summary>A folder or a file in Explore Drive. Small files in a folder are kept as one "smaller files" entry.</summary>
    internal sealed class DirNode
    {
        public string Name;
        public DirNode Parent;
        public List<DirNode> Kids;          // null for a file or a group
        public long Size;
        public long Files;                  // files inside (1 for a file)
        public DateTime Modified;           // newest change inside
        public FileKind Kind;               // for a file; for a folder, the kind of most of it
        public bool IsGroup;                // "smaller files" or "used space nobody can list"
        public bool Denied;                 // Windows wouldn't let even an administrator look inside
        public RectangleF Box;              // where the treemap drew it (empty when too small)

        public bool IsDir { get { return Kids != null; } }

        public string FullPath
        {
            get
            {
                if (IsGroup) return Parent != null ? Parent.FullPath : Name;
                if (Parent == null) return Name;
                string p = Parent.FullPath;
                return p.EndsWith("\\") ? p + Name : p + "\\" + Name;
            }
        }

        public int Depth { get { int d = 0; for (var n = Parent; n != null; n = n.Parent) d++; return d; } }

        public bool IsUnder(DirNode a) { for (var n = this; n != null; n = n.Parent) if (n == a) return true; return false; }
    }

    /// <summary>Measures every folder and file on a drive (or in a folder), like WinDirStat.</summary>
    internal static class DirScan
    {
        public const long FileNodeMin = 1L << 20;   // files at least this big get their own entry

        public sealed class Result
        {
            public DirNode Root;
            public long[] KindBytes = new long[Enum.GetValues(typeof(FileKind)).Length];
            public long Files, Folders, Denied, CloudBytes;
            public TimeSpan Took;
            public DriveSummary Drive;
        }

        public sealed class Progress { public long Files, Bytes, Folders; public string Path; }

        public static Result Run(string root, Action<Progress> progress, CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            root = root.Length == 2 && root[1] == ':' ? root + "\\" : root;
            var res = new Result { Root = new DirNode { Name = root.TrimEnd('\\') + (root.Length <= 3 ? "\\" : ""), Kids = new List<DirNode>() } };
            var st = new State { Res = res, Ct = ct, Report = progress };
            using (var timer = new Timer(_ => st.Tick(), null, 150, 150))
            {
                Walk(st, res.Root, root, 0);
            }
            ct.ThrowIfCancellationRequested();
            foreach (var kb in st.KindParts) for (int i = 0; i < kb.Length; i++) res.KindBytes[i] += kb[i];
            Finish(res.Root);
            // a whole drive: what's in use but couldn't be listed (System Restore, the file system's own records, locked folders)
            if (root.Length <= 3)
                try
                {
                    var di = new DriveInfo(root);
                    res.Drive = new DriveSummary { Root = di.RootDirectory.FullName, Label = di.VolumeLabel, Total = di.TotalSize, Free = di.TotalFreeSpace };
                    long rest = (di.TotalSize - di.TotalFreeSpace) - res.Root.Size;
                    if (rest > Math.Max(64L << 20, (di.TotalSize - di.TotalFreeSpace) / 200))
                    {
                        var u = new DirNode { Name = "Used space nobody can list", Parent = res.Root, Size = rest, Kind = FileKind.Unlisted, IsGroup = true };
                        res.Root.Kids.Add(u);
                        res.Root.Size += rest;
                        res.KindBytes[(int)FileKind.Unlisted] += rest;
                        res.Root.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
                    }
                }
                catch { }
            res.Took = sw.Elapsed;
            return res;
        }

        sealed class State
        {
            public Result Res;
            public CancellationToken Ct;
            public Action<Progress> Report;
            public long Files, Bytes, Folders, Denied, Cloud;
            public volatile string Path;
            public readonly List<long[]> KindParts = new List<long[]>();
            readonly ThreadLocal<long[]> _kinds;
            public State() { _kinds = new ThreadLocal<long[]>(() => { var a = new long[Enum.GetValues(typeof(FileKind)).Length]; lock (KindParts) KindParts.Add(a); return a; }); }
            public long[] Kinds { get { return _kinds.Value; } }
            public void Tick()
            {
                var r = Report;
                if (r == null) return;
                try { r(new Progress { Files = Interlocked.Read(ref Files), Bytes = Interlocked.Read(ref Bytes), Folders = Interlocked.Read(ref Folders), Path = Path }); } catch { }
            }
        }

        static void Walk(State st, DirNode dir, string path, int depth)
        {
            if (st.Ct.IsCancellationRequested) return;
            st.Path = path;
            Interlocked.Increment(ref st.Folders);
            var subdirs = new List<KeyValuePair<DirNode, string>>();
            long smallBytes = 0, smallCount = 0;
            DateTime newest = DateTime.MinValue;
            var kinds = st.Kinds;
            string pattern = (path.StartsWith(@"\\?\") ? path : @"\\?\" + path).TrimEnd('\\') + "\\*";
            Native.WIN32_FIND_DATAW fd;
            IntPtr h = Native.FindFirstFileExW(pattern, 1 /* FindExInfoBasic */, out fd, 0, IntPtr.Zero, 2 /* LARGE_FETCH */);
            if (h == Native.Invalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5) { dir.Denied = true; Interlocked.Increment(ref st.Denied); }
                return;
            }
            try
            {
                do
                {
                    string name = fd.cFileName;
                    if (name == "." || name == "..") continue;
                    var attr = (FileAttributes)fd.dwFileAttributes;
                    DateTime mod = DateTime.MinValue;
                    try { mod = DateTime.FromFileTimeUtc(((long)fd.ftLastWriteTimeHigh << 32) | fd.ftLastWriteTimeLow).ToLocalTime(); } catch { }
                    if ((attr & FileAttributes.Directory) != 0)
                    {
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;   // junctions and links point at folders counted elsewhere
                        var sub = new DirNode { Name = name, Parent = dir, Kids = new List<DirNode>(), Modified = mod };
                        dir.Kids.Add(sub);
                        subdirs.Add(new KeyValuePair<DirNode, string>(sub, path.TrimEnd('\\') + "\\" + name));
                        continue;
                    }
                    long size = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                    // OneDrive and other cloud files that aren't downloaded take no space here
                    if (((int)attr & (0x400000 /* RECALL_ON_DATA_ACCESS */ | 0x40000 /* RECALL_ON_OPEN */ | 0x1000 /* OFFLINE */)) != 0) { Interlocked.Add(ref st.Cloud, size); size = 0; }
                    Interlocked.Increment(ref st.Files);
                    Interlocked.Add(ref st.Bytes, size);
                    if (mod > newest) newest = mod;
                    if (size >= FileNodeMin)
                    {
                        var k = FileKinds.Of(name);
                        kinds[(int)k] += size;
                        dir.Kids.Add(new DirNode { Name = name, Parent = dir, Size = size, Files = 1, Modified = mod, Kind = k });
                    }
                    else { smallBytes += size; smallCount++; kinds[(int)FileKind.Small] += size; }
                } while (!st.Ct.IsCancellationRequested && Native.FindNextFileW(h, out fd));
            }
            finally { Native.FindClose(h); }
            if (smallCount > 0)
                dir.Kids.Add(new DirNode { Name = smallCount + (smallCount == 1 ? " smaller file" : " smaller files"), Parent = dir, Size = smallBytes, Files = smallCount, Modified = newest, Kind = FileKind.Small, IsGroup = true });
            if (newest > dir.Modified) dir.Modified = newest;

            if (depth < 2 && subdirs.Count > 1)
                Parallel.ForEach(subdirs, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = st.Ct }, s => Walk(st, s.Key, s.Value, depth + 1));
            else
                foreach (var s in subdirs) Walk(st, s.Key, s.Value, depth + 1);
            if (depth == 0) { st.Res.Files = st.Files; st.Res.Folders = st.Folders; st.Res.Denied = st.Denied; st.Res.CloudBytes = st.Cloud; }
        }

        /// <summary>Adds up sizes from the bottom, sorts biggest first and works out each folder's main kind.</summary>
        public static void Finish(DirNode root)
        {
            var stack = new Stack<KeyValuePair<DirNode, bool>>();
            stack.Push(new KeyValuePair<DirNode, bool>(root, false));
            while (stack.Count > 0)
            {
                var e = stack.Pop();
                var n = e.Key;
                if (!n.IsDir) continue;
                if (!e.Value)
                {
                    stack.Push(new KeyValuePair<DirNode, bool>(n, true));
                    foreach (var k in n.Kids) if (k.IsDir) stack.Push(new KeyValuePair<DirNode, bool>(k, false));
                    continue;
                }
                Recount(n);
            }
        }

        static void Recount(DirNode n)
        {
            long size = 0, files = 0;
            DateTime mod = n.Modified;
            foreach (var k in n.Kids) { size += k.Size; files += k.Files; if (k.Modified > mod) mod = k.Modified; }
            n.Size = size; n.Files = files; n.Modified = mod;
            n.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
            var big = n.Kids.Count > 0 ? n.Kids[0] : null;
            n.Kind = big == null ? FileKind.Small : big.Kind;
        }

        /// <summary>After a delete: takes the entry out and fixes the sizes above it.</summary>
        public static void Remove(Result r, DirNode n)
        {
            var p = n.Parent;
            if (p == null) return;
            p.Kids.Remove(n);
            Subtract(r, n);
            for (var a = p; a != null; a = a.Parent) Recount(a);
        }

        static void Subtract(Result r, DirNode n)
        {
            if (n.IsDir) { foreach (var k in n.Kids) Subtract(r, k); return; }
            int i = (int)n.Kind;
            if (i >= 0 && i < r.KindBytes.Length) r.KindBytes[i] = Math.Max(0, r.KindBytes[i] - n.Size);
        }

        static class Native
        {
            public static readonly IntPtr Invalid = new IntPtr(-1);

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct WIN32_FIND_DATAW
            {
                public uint dwFileAttributes;
                public uint ftCreationTimeLow, ftCreationTimeHigh;
                public uint ftLastAccessTimeLow, ftLastAccessTimeHigh;
                public uint ftLastWriteTimeLow, ftLastWriteTimeHigh;
                public uint nFileSizeHigh, nFileSizeLow;
                public uint dwReserved0, dwReserved1;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr FindFirstFileExW(string lpFileName, int fInfoLevelId, out WIN32_FIND_DATAW lpFindFileData, int fSearchOp, IntPtr lpSearchFilter, int dwAdditionalFlags);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATAW lpFindFileData);
            [DllImport("kernel32.dll")]
            public static extern bool FindClose(IntPtr hFindFile);
        }

        /// <summary>A made-up drive for demo mode and screenshots.</summary>
        public static Result Demo()
        {
            var rnd = new Random(7);
            var root = new DirNode { Name = "C:\\", Kids = new List<DirNode>() };
            var res = new Result { Root = root, Files = 412873, Folders = 98211, Took = TimeSpan.FromSeconds(41) };
            Func<DirNode, string, DirNode> dir = (p, n) => { var d = new DirNode { Name = n, Parent = p, Kids = new List<DirNode>(), Modified = DateTime.Now.AddDays(-rnd.Next(1, 400)) }; p.Kids.Add(d); return d; };
            Action<DirNode, string, double> file = (p, n, gb) =>
            {
                var k = FileKinds.Of(n);
                long b = (long)(gb * (1L << 30));
                p.Kids.Add(new DirNode { Name = n, Parent = p, Size = b, Files = 1, Kind = k, Modified = DateTime.Now.AddDays(-rnd.Next(1, 700)) });
                res.KindBytes[(int)k] += b;
            };
            Action<DirNode, int, double> small = (p, n, gb) =>
            {
                long b = (long)(gb * (1L << 30));
                p.Kids.Add(new DirNode { Name = n + " smaller files", Parent = p, Size = b, Files = n, Kind = FileKind.Small, IsGroup = true });
                res.KindBytes[(int)FileKind.Small] += b;
            };
            Action<DirNode, string, int, double, double> spread = (p, ext, count, minGb, maxGb) =>
            {
                for (int i = 0; i < count; i++) file(p, (ext == "pak" ? "pakchunk" + i + "-Windows" : ext == "mp4" ? "Clip " + (2024 + i % 3) + "-" + (i + 1).ToString("00") : "data" + i) + "." + ext, minGb + rnd.NextDouble() * (maxGb - minGb));
            };
            var users = dir(root, "Users"); var me = dir(users, "Player");
            var appdata = dir(me, "AppData"); var local = dir(appdata, "Local");
            var temp = dir(local, "Temp"); spread(temp, "tmp", 14, 0.05, 0.6); small(temp, 18422, 2.1);
            var nv = dir(local, "NVIDIA"); var dx = dir(nv, "DXCache"); small(dx, 3311, 1.4); spread(dx, "bin", 4, 0.1, 0.3);
            var dl = dir(me, "Downloads"); spread(dl, "zip", 9, 0.2, 3.5); spread(dl, "exe", 12, 0.05, 0.9); file(dl, "Win11_24H2_English_x64.iso", 5.8); small(dl, 640, 0.4);
            var vids = dir(me, "Videos"); var cap = dir(vids, "Captures"); spread(cap, "mp4", 16, 0.4, 4.2);
            var pics = dir(me, "Pictures"); spread(pics, "png", 30, 0.002, 0.02); small(pics, 5120, 3.2);
            var docs = dir(me, "Documents"); spread(docs, "pdf", 6, 0.002, 0.05); small(docs, 2200, 1.1);
            var pf = dir(root, "Program Files (x86)"); var steam = dir(pf, "Steam"); var sa = dir(steam, "steamapps"); var common = dir(sa, "common");
            foreach (var g in new[] { new { N = "Call of Duty HQ", Gb = 160.0 }, new { N = "Baldurs Gate 3", Gb = 128.0 }, new { N = "Cyberpunk 2077", Gb = 70.0 }, new { N = "Elden Ring", Gb = 48.0 }, new { N = "Rocket League", Gb = 26.0 }, new { N = "Counter-Strike 2", Gb = 33.0 } })
            { var gd = dir(common, g.N); spread(gd, "pak", 10 + rnd.Next(8), g.Gb / 30, g.Gb / 10); small(gd, 900 + rnd.Next(4000), g.Gb * 0.04); spread(gd, "dll", 6, 0.01, 0.12); }
            var pf64 = dir(root, "Program Files"); foreach (var app in new[] { "Adobe", "NVIDIA Corporation", "Microsoft Office", "Docker" }) { var a = dir(pf64, app); spread(a, "dll", 14, 0.02, 0.4); small(a, 3000, 1.3); }
            var win = dir(root, "Windows"); var sxs = dir(win, "WinSxS"); spread(sxs, "dll", 40, 0.01, 0.15); small(sxs, 61000, 7.9);
            var sys32 = dir(win, "System32"); spread(sys32, "dll", 30, 0.01, 0.12); small(sys32, 18000, 3.6);
            var swd = dir(win, "SoftwareDistribution"); var swdl = dir(swd, "Download"); spread(swdl, "cab", 5, 0.2, 1.1);
            var inst = dir(win, "Installer"); spread(inst, "msi", 22, 0.02, 0.4);
            file(root, "hiberfil.sys", 12.7); file(root, "pagefile.sys", 16.0); file(root, "swapfile.sys", 0.25);
            var rb = dir(root, "$Recycle.Bin"); spread(rb, "zip", 3, 0.3, 1.2);
            var dev = dir(me, "source"); var proj = dir(dev, "game-site"); var nm = dir(proj, "node_modules"); small(nm, 48000, 1.9); spread(nm, "node", 6, 0.01, 0.08);
            Finish(root);
            long used = root.Size + (long)(27.6 * (1L << 30));
            var u = new DirNode { Name = "Used space nobody can list", Parent = root, Size = Math.Max(0, used - root.Size), Kind = FileKind.Unlisted, IsGroup = true };
            if (u.Size > 0) { root.Kids.Add(u); root.Size += u.Size; res.KindBytes[(int)FileKind.Unlisted] += u.Size; root.Kids.Sort((a, b) => b.Size.CompareTo(a.Size)); }
            res.Drive = new DriveSummary { Root = "C:\\", Label = "Windows", Total = (long)(930.9 * (1L << 30)), Free = (long)(930.9 * (1L << 30)) - used, IsSystem = true };
            return res;
        }
    }

    /// <summary>Plain-words notes on well-known space users, and what's safe to do about them.</summary>
    internal static class SpaceHints
    {
        public sealed class Hint { public string Text; public bool NoDelete; public string Action; public string ActionTarget; }

        static string Win
        {
            get
            {
                string w = null;
                try { w = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'); } catch { }
                return string.IsNullOrEmpty(w) ? @"C:\Windows" : w;
            }
        }

        public static Hint For(DirNode n)
        {
            if (n == null) return null;
            string p = n.FullPath, name = n.Name, lower = p.ToLowerInvariant();
            string win = Win.ToLowerInvariant();
            bool rootFile = n.Parent != null && n.Parent.Parent == null && !n.IsDir;
            if (n.Parent == null) return new Hint { NoDelete = true, Text = n.Name.Length <= 3 ? "The whole drive. The biggest things are at the top of the list and fill the most of the map; click one to see what it is and whether it's safe to remove." : "The whole folder. The biggest things are at the top." };
            if (n.Kind == FileKind.Unlisted && n.IsGroup)
                return new Hint { NoDelete = true, Text = "Space that's in use, but no program can list it: mostly System Restore points, Windows' own file records and folders locked by Windows. To shrink restore points: System Protection, Configure, lower Max Usage.", Action = "Open System Protection", ActionTarget = "SystemPropertiesProtection.exe" };
            if (rootFile && name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase))
                return new Hint { NoDelete = true, Text = "Hibernation file: Windows saves your memory here for Hibernate and Fast Startup. Turning hibernation off (powercfg /h off in an administrator terminal) removes it; you lose Hibernate and Fast Startup." };
            if (rootFile && (name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase) || name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase)))
                return new Hint { NoDelete = true, Text = "Windows' virtual memory. Leave it: Windows grows and shrinks it as needed, and programs crash without it." };
            if (lower.StartsWith(win + "\\winsxs"))
                return new Hint { NoDelete = true, Text = "Windows' component store, which updates and repairs come from. Much of its size is counted twice (it shares files with System32). Never delete from it by hand; Disk Cleanup's \"Windows Update Cleanup\" shrinks it safely.", Action = "Open Disk Cleanup", ActionTarget = "cleanmgr.exe" };
            if (lower.StartsWith(win + "\\softwaredistribution\\download"))
                return new Hint { Text = "Windows Update downloads. Safe to clear when no update is installing; Windows downloads again whatever it still needs." };
            if (lower.StartsWith(win + "\\installer"))
                return new Hint { NoDelete = true, Text = "Copies of installers that Windows needs to update, repair or uninstall programs. Deleting from here breaks uninstalling; uninstall the programs instead." };
            if (lower == win + "\\temp" || lower.StartsWith(win + "\\temp\\") || lower.Contains("\\appdata\\local\\temp"))
                return new Hint { Text = "Temporary files. Safe to empty; anything in use is skipped. The Suggestions list can do it for you." };
            if (lower.StartsWith(win)) return new Hint { NoDelete = true, Text = "Part of Windows. Deleting from here can stop Windows from starting; use Disk Cleanup or the Suggestions list instead.", Action = "Open Disk Cleanup", ActionTarget = "cleanmgr.exe" };
            if (lower.Contains("\\$recycle.bin")) return new Hint { NoDelete = true, Text = "The Recycle Bin. Empty it to get this space back.", Action = "Empty the Recycle Bin", ActionTarget = "recycle" };
            if (lower.Contains("\\system volume information")) return new Hint { NoDelete = true, Text = "System Restore points and other copies Windows keeps. Shrink them in System Protection (Configure, Max Usage).", Action = "Open System Protection", ActionTarget = "SystemPropertiesProtection.exe" };
            int sc = lower.IndexOf("\\steamapps\\common\\");
            if (sc >= 0)
            {
                string game = p.Substring(sc + 18).Split('\\')[0];
                return new Hint { Text = "The Steam game \"" + game + "\". Uninstall it in Steam (right-click it, Manage, Uninstall) so Steam knows it's gone; deleting the folder leaves Steam thinking it's installed.", Action = "Open Steam", ActionTarget = "steam://open/games" };
            }
            if (lower.Contains("\\steamapps\\shadercache") || lower.Contains("\\nvidia\\dxcache") || lower.Contains("\\nvidia\\glcache") || lower.Contains("\\d3dscache") || lower.Contains("\\amd\\dxcache"))
                return new Hint { Text = "Shader cache: graphics drivers and games rebuild it as you play (the first minutes of a game may stutter). Safe to delete." };
            if (lower.Contains("\\node_modules") || lower.EndsWith("\\.gradle") || lower.Contains("\\.gradle\\caches") || lower.Contains("\\.nuget\\packages") || lower.Contains("\\pip\\cache") || lower.Contains("\\.cache\\"))
                return new Hint { Text = "A developer download cache. Safe to delete; it's downloaded again the next time a project needs it." };
            if (lower.EndsWith(".vhdx") && (lower.Contains("docker") || lower.Contains("wsl") || lower.Contains("\\packages\\")))
                return new Hint { NoDelete = true, Text = "A virtual disk used by WSL or Docker. Remove it from that program (unregister the distro, or prune Docker) rather than deleting it here." };
            if (lower.Contains("\\program files")) return new Hint { NoDelete = true, Text = "Installed programs. Uninstall them from Windows Settings (Apps, Installed apps) instead of deleting folders, so they're removed properly.", Action = "Open Installed Apps", ActionTarget = "ms-settings:appsfeatures" };
            if (lower.Contains("\\programdata\\package cache")) return new Hint { NoDelete = true, Text = "Installers kept so programs can be repaired or uninstalled. Deleting them can break uninstalling." };
            if (lower.EndsWith("\\downloads") || lower.Contains("\\downloads\\")) return new Hint { Text = "Your Downloads folder. Installers and zips you've already used are usually safe to delete." };
            if (lower.Contains("\\appdata\\")) return new Hint { Text = "Program settings and data for your account. Some of it is caches that are safe to delete, but some is saves and settings: if you're not sure what a folder is, look it up first." };
            if (n.Parent == null || (n.Parent != null && n.Parent.Parent == null && (name.Equals("Users", StringComparison.OrdinalIgnoreCase) || name.Equals("ProgramData", StringComparison.OrdinalIgnoreCase))))
                return new Hint { NoDelete = true, Text = n.Parent == null ? "The whole drive." : "A main Windows folder. Look inside it for what's big." };
            if (n.Parent != null && n.Parent.Parent != null && n.Parent.Parent.Parent == null && n.Parent.Name.Equals("Users", StringComparison.OrdinalIgnoreCase))
                return new Hint { NoDelete = true, Text = "Everything for the account \"" + name + "\". Look inside it for what's big." };
            return null;
        }

        /// <summary>Whether AllScope lets you delete it from Explore Drive (never Windows, programs or the drive's main folders).</summary>
        public static bool CanDelete(DirNode n)
        {
            if (n == null || n.IsGroup || n.Parent == null) return false;
            var h = For(n);
            return h == null || !h.NoDelete;
        }
    }
}
