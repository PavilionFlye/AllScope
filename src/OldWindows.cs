using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AllScope
{
    /// <summary>One line of the "what happens to the old Windows" preview.</summary>
    internal sealed class OldWinEntry
    {
        public string Path, Name, Note;
        public long Bytes;
        public bool Keep;            // moved to "Old Windows - kept" instead of deleted
        public bool Optional;        // the person can choose (false = shown only)
        public string Group;         // "delete", "keep", "untouched"
        public int Personal;         // files that look like yours (saves, documents, raw photos)
        public string PersonalKinds;
    }

    /// <summary>
    /// Looks through an old Windows install before it's removed: what gets deleted (with the biggest things inside),
    /// anything in there you might still want (game saves, Steam's per-account data, reusable game installs,
    /// documents), what's kept (Users) and what isn't touched at all (everything else on the drive).
    /// </summary>
    internal static class OldWindowsPlan
    {
        public static readonly string[] SystemFolders = { "Windows", "Program Files", "Program Files (x86)", "ProgramData" };
        public const string KeptFolder = "Old Windows - kept";

        // files that are more likely to be yours than a program's
        static readonly Dictionary<string, string> PersonalExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { ".sav", "saves" }, { ".save", "saves" }, { ".savegame", "saves" }, { ".sl2", "saves" }, { ".ess", "saves" }, { ".rvdata2", "saves" },
            { ".docx", "documents" }, { ".xlsx", "documents" }, { ".pptx", "documents" }, { ".odt", "documents" }, { ".ods", "documents" },
            { ".cr2", "raw photos" }, { ".cr3", "raw photos" }, { ".nef", "raw photos" }, { ".arw", "raw photos" }, { ".dng", "raw photos" }, { ".heic", "photos" },
            { ".mov", "videos" },
        };
        // program folders that never hold anything of yours: not worth listing their insides
        static readonly string[] Boring = { "Microsoft", "Windows", "Common Files", "Package Cache", "WindowsApps", "dotnet", "Microsoft.NET", "Reference Assemblies", "Internet Explorer", "Windows Defender", "Windows Mail", "Windows Media Player", "Windows NT", "Windows Photo Viewer", "Windows Portable Devices", "Windows Security", "WindowsPowerShell", "ModifiableWindowsApps", "Uninstall Information", "Microsoft Update Health Tools", "Packages", "regid.1991-06.com.microsoft", "ssh", "USOShared", "USOPrivate", "SoftwareDistribution", "Intel", "NVIDIA", "NVIDIA Corporation", "AMD", "Realtek" };

        public static List<OldWinEntry> Analyze(string root, CancellationToken ct, Action<string> progress)
        {
            var list = new List<OldWinEntry>();
            DateTime nw;
            foreach (var sys in SystemFolders)
            {
                string top = Path.Combine(root, sys);
                if (!Directory.Exists(top)) continue;
                progress?.Invoke("Looking through " + top + " …");
                var e = new OldWinEntry { Path = top, Name = sys, Group = "delete" };
                if (sys == "Windows")
                {
                    e.Bytes = DiskScan.FolderSize(top, ct, out nw);
                    e.Note = "Windows' own system files. Nothing of yours lives here.";
                    list.Add(e);
                    continue;
                }
                long total = 0;
                var children = new List<OldWinEntry>();
                foreach (var d in SafeDirs(top))
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(d);
                    var kinds = new Dictionary<string, int>();
                    long b = SizeAndPersonal(d, ct, kinds);
                    total += b;
                    var c = new OldWinEntry { Path = d, Name = sys + "\\" + name, Bytes = b, Group = "delete", Optional = true, Personal = kinds.Values.Sum(), PersonalKinds = Kinds(kinds) };
                    Classify(c, name, sys);
                    children.AddRange(Inner(c, d, sys, name, ct));
                    if (Boring.Contains(name, StringComparer.OrdinalIgnoreCase)) { c.Optional = false; c.Keep = false; c.Personal = 0; c.Note = c.Note ?? "Programs' shared files"; }
                    children.Add(c);
                }
                foreach (var f in SafeFiles(top)) try { total += new FileInfo(f).Length; } catch { }
                e.Bytes = total;
                e.Note = sys == "ProgramData" ? "Settings and data programs keep for everyone. A few games keep saves here." : "Installed programs. They'd need reinstalling on this Windows anyway.";
                list.Add(e);
                // the interesting ones: anything you might want, plus the biggest few
                var shown = children.Where(c => c.Optional && (c.Keep || c.Personal > 0 || c.Note != null)).ToList();
                shown.AddRange(children.Where(c => !shown.Contains(c) && c.Bytes > 0).OrderByDescending(c => c.Bytes).Take(6));
                list.AddRange(shown.OrderByDescending(c => c.Keep).ThenByDescending(c => c.Bytes));
            }
            // kept: Users
            string users = Path.Combine(root, "Users");
            if (Directory.Exists(users))
            {
                progress?.Invoke("Looking through " + users + " …");
                var u = new OldWinEntry { Path = users, Name = "Users", Group = "keep", Note = "Kept, renamed to \"Old Windows - your files\": desktop, documents, pictures, downloads, game saves, browser profiles." };
                list.Add(u);
                foreach (var p in SafeDirs(users))
                {
                    string n = Path.GetFileName(p);
                    if (n.Equals("Public", StringComparison.OrdinalIgnoreCase) || n.Equals("Default", StringComparison.OrdinalIgnoreCase) || n.Equals("All Users", StringComparison.OrdinalIgnoreCase) || n.Equals("Default User", StringComparison.OrdinalIgnoreCase)) continue;
                    long b = DiskScan.FolderSize(p, ct, out nw);
                    u.Bytes += b;
                    list.Add(new OldWinEntry { Path = p, Name = "Users\\" + n, Bytes = b, Group = "keep", Note = "Profile" + (nw > DateTime.MinValue ? ", last changed " + nw.ToString("MMM yyyy") : "") });
                }
            }
            // untouched: everything else at the top of the drive
            foreach (var d in SafeDirs(root))
            {
                string n = Path.GetFileName(d);
                if (SystemFolders.Contains(n, StringComparer.OrdinalIgnoreCase) || n.Equals("Users", StringComparison.OrdinalIgnoreCase) || n.StartsWith("$") || n.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || n.Equals("Recovery", StringComparison.OrdinalIgnoreCase) || n.Equals(KeptFolder, StringComparison.OrdinalIgnoreCase) || n.Equals("Old Windows - your files", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new OldWinEntry { Path = d, Name = n, Group = "untouched", Note = "Not part of Windows: left exactly as it is." });
            }
            return list;
        }

        /// <summary>Things inside a program folder worth calling out separately (Steam's per-account data, its games, other launchers' games, save folders).</summary>
        static IEnumerable<OldWinEntry> Inner(OldWinEntry parent, string dir, string sys, string name, CancellationToken ct)
        {
            var outp = new List<OldWinEntry>();
            if (name.Equals("Steam", StringComparison.OrdinalIgnoreCase))
            {
                string ud = Path.Combine(dir, "userdata");
                if (Directory.Exists(ud))
                {
                    DateTime nw; long b = DiskScan.FolderSize(ud, ct, out nw);
                    outp.Add(new OldWinEntry { Path = ud, Name = sys + "\\Steam\\userdata", Bytes = b, Group = "delete", Optional = true, Keep = true, Note = "Your Steam accounts' local saves, settings and screenshots (small). Kept by default." });
                }
                string common = Path.Combine(dir, "steamapps", "common");
                foreach (var g in SafeDirs(common))
                {
                    DateTime nw; long b = DiskScan.FolderSize(g, ct, out nw);
                    if (b < 50L << 20) continue;
                    outp.Add(new OldWinEntry { Path = g, Name = "Steam game: " + Path.GetFileName(g), Bytes = b, Group = "delete", Optional = true, Note = "Game files only (saves are in Steam Cloud, userdata or Users). Keep it to skip re-downloading: in Steam, Settings > Storage > add a drive, then move it in." });
                }
                parent.Note = "Steam itself" + (outp.Count > 0 ? " (its games and account data are listed separately)" : "");
            }
            else if (name.Equals("Epic Games", StringComparison.OrdinalIgnoreCase) || name.Equals("GOG Galaxy", StringComparison.OrdinalIgnoreCase) || name.Equals("EA Games", StringComparison.OrdinalIgnoreCase) || name.Equals("Rockstar Games", StringComparison.OrdinalIgnoreCase) || name.Equals("Riot Games", StringComparison.OrdinalIgnoreCase))
            {
                string games = name.Equals("GOG Galaxy", StringComparison.OrdinalIgnoreCase) ? Path.Combine(dir, "Games") : dir;
                foreach (var g in SafeDirs(games))
                {
                    string gn = Path.GetFileName(g);
                    if (gn.Equals("Launcher", StringComparison.OrdinalIgnoreCase) || gn.Equals("DirectXRedist", StringComparison.OrdinalIgnoreCase) || gn.Equals("Riot Client", StringComparison.OrdinalIgnoreCase) || gn.Equals("Redistributables", StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime nw; long b = DiskScan.FolderSize(g, ct, out nw);
                    if (b < 200L << 20) continue;
                    outp.Add(new OldWinEntry { Path = g, Name = name + " game: " + gn, Bytes = b, Group = "delete", Optional = true, Note = "Game files. Keep it to point the launcher at it instead of downloading again." });
                }
                if (outp.Count > 0) parent.Note = "Launcher and games (games listed separately)";
            }
            else if (name.Equals("Ubisoft", StringComparison.OrdinalIgnoreCase))
            {
                string saves = Path.Combine(dir, "Ubisoft Game Launcher", "savegames");
                if (Directory.Exists(saves)) { DateTime nw; outp.Add(new OldWinEntry { Path = saves, Name = sys + "\\Ubisoft\\…\\savegames", Bytes = DiskScan.FolderSize(saves, ct, out nw), Group = "delete", Optional = true, Keep = true, Note = "Ubisoft Connect's local game saves. Kept by default." }); }
            }
            return outp;
        }

        /// <summary>Kept items, minus any that sit inside another kept item (moving the outer one takes them along).</summary>
        public static List<OldWinEntry> EffectiveKeeps(List<OldWinEntry> plan)
        {
            var k = plan.Where(e => e.Group == "delete" && e.Optional && e.Keep).ToList();
            return k.Where(e => !k.Any(o => o != e && e.Path.StartsWith(o.Path.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
        }

        public static long Freed(List<OldWinEntry> plan)
        {
            long tops = plan.Where(e => e.Group == "delete" && !e.Optional && !e.Name.Contains("\\") && !e.Name.Contains(":")).Sum(e => e.Bytes);
            return Math.Max(0, tops - EffectiveKeeps(plan).Sum(e => e.Bytes));
        }

        /// <summary>Made-up old Windows for demo mode and screenshots.</summary>
        public static List<OldWinEntry> Demo(string root)
        {
            Func<string, string, long, string, bool, bool, OldWinEntry> D = (n, rel, gb, note, opt, keep) => new OldWinEntry { Name = n, Path = Path.Combine(root, rel), Bytes = gb, Note = note, Optional = opt, Keep = keep, Group = "delete" };
            const long G = 1L << 30, M = 1L << 20;
            var l = new List<OldWinEntry>
            {
                D("Windows", "Windows", 24 * G, "Windows' own system files. Nothing of yours lives here.", false, false),
                D("Program Files", "Program Files", 38 * G, "Installed programs. They'd need reinstalling on this Windows anyway.", false, false),
                D("Epic Games game: Fortnite", @"Program Files\Epic Games\Fortnite", 31 * G, "Game files. Keep it to point the launcher at it instead of downloading again.", true, false),
                D("Program Files\\Adobe", @"Program Files\Adobe", 4 * G, null, true, false),
                D("Program Files\\Common Files", @"Program Files\Common Files", 2 * G, "Programs' shared files", false, false),
                D("Program Files (x86)", "Program Files (x86)", 96 * G, "Installed programs. They'd need reinstalling on this Windows anyway.", false, false),
                D("Program Files (x86)\\Steam\\userdata", @"Program Files (x86)\Steam\userdata", 412 * M, "Your Steam accounts' local saves, settings and screenshots (small). Kept by default.", true, true),
                D("Steam game: Elden Ring", @"Program Files (x86)\Steam\steamapps\common\ELDEN RING", 49 * G, "Game files only (saves are in Steam Cloud, userdata or Users). Keep it to skip re-downloading: in Steam, Settings > Storage > add a drive, then move it in.", true, false),
                D("Steam game: Counter-Strike 2", @"Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive", 33 * G, "Game files only (saves are in Steam Cloud, userdata or Users). Keep it to skip re-downloading: in Steam, Settings > Storage > add a drive, then move it in.", true, false),
                D("Program Files (x86)\\Steam", @"Program Files (x86)\Steam", 1 * G, "Steam itself (its games and account data are listed separately)", true, false),
                D("ProgramData", "ProgramData", 6 * G, "Settings and data programs keep for everyone. A few games keep saves here.", false, false),
                D("ProgramData\\OldGameStudio", @"ProgramData\OldGameStudio", 88 * M, "Has 14 files that look like yours (14 saves). Kept by default.", true, true),
                D("ProgramData\\Package Cache", @"ProgramData\Package Cache", 3 * G, "Programs' shared files", false, false),
                new OldWinEntry { Name = "Users", Path = Path.Combine(root, "Users"), Bytes = 61 * G, Group = "keep", Note = "Kept, renamed to \"Old Windows - your files\": desktop, documents, pictures, downloads, game saves, browser profiles." },
                new OldWinEntry { Name = "Users\\Alex", Path = Path.Combine(root, @"Users\Alex"), Bytes = 61 * G, Group = "keep", Note = "Profile, last changed Mar 2025" },
                new OldWinEntry { Name = "SteamLibrary", Path = Path.Combine(root, "SteamLibrary"), Group = "untouched", Note = "Not part of Windows: left exactly as it is." },
                new OldWinEntry { Name = "Photos backup", Path = Path.Combine(root, "Photos backup"), Group = "untouched", Note = "Not part of Windows: left exactly as it is." },
            };
            return l;
        }

        static void Classify(OldWinEntry c, string name, string sys)
        {
            if (c.Personal >= 3)
            {
                c.Keep = true;
                c.Note = "Has " + c.Personal + " files that look like yours (" + c.PersonalKinds + "). Kept by default.";
            }
            else if (c.Personal > 0) c.Note = "Has " + c.Personal + " file" + (c.Personal == 1 ? "" : "s") + " that might be yours (" + c.PersonalKinds + ").";
            if (sys == "ProgramData" && name.IndexOf("save", StringComparison.OrdinalIgnoreCase) >= 0) { c.Keep = true; c.Note = c.Note ?? "Looks like game saves. Kept by default."; }
        }

        static long SizeAndPersonal(string root, CancellationToken ct, Dictionary<string, int> kinds)
        {
            long total = 0;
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
                        if ((e.Attributes & FileAttributes.Directory) != 0) { if ((e.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push((DirectoryInfo)e); continue; }
                        total += ((FileInfo)e).Length;
                        string k;
                        if (PersonalExt.TryGetValue(e.Extension, out k))
                            kinds[k] = (kinds.ContainsKey(k) ? kinds[k] : 0) + 1;
                    }
                    catch { }
                }
            }
            return total;
        }

        static string Kinds(Dictionary<string, int> k) { return string.Join(", ", k.OrderByDescending(x => x.Value).Select(x => x.Value + " " + x.Key)); }
        static IEnumerable<string> SafeDirs(string d) { try { return Directory.Exists(d) ? Directory.GetDirectories(d).Where(x => { try { return (File.GetAttributes(x) & FileAttributes.ReparsePoint) == 0; } catch { return false; } }).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray() : new string[0]; } catch { return new string[0]; } }
        static IEnumerable<string> SafeFiles(string d) { try { return Directory.GetFiles(d); } catch { return new string[0]; } }

        /// <summary>
        /// The PowerShell that does it: first moves every kept folder to "Old Windows - kept" (same drive, so it's
        /// instant), and only deletes a system folder if everything you kept from it really moved out.
        /// </summary>
        public static string Script(string root, List<OldWinEntry> plan, Func<string, string> q)
        {
            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            string kept = Path.Combine(root, KeptFolder);
            var keeps = EffectiveKeeps(plan);
            var failedTops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            sb.AppendLine("$blocked = @{}");
            foreach (var k in keeps)
            {
                string rel = k.Path.Substring(root.Length).TrimStart('\\', '/');
                string top = rel.Split('\\', '/')[0];
                string dest = Path.Combine(kept, rel);
                sb.AppendLine("$src = " + q(k.Path) + "; $dst = " + q(dest));
                sb.AppendLine("Write-Host ('Keeping ' + $src)");
                sb.AppendLine("New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null");
                sb.AppendLine("try { Move-Item -LiteralPath $src -Destination $dst -Force -ErrorAction Stop } catch { }");
                sb.AppendLine("if ((Test-Path -LiteralPath $src) -or -not (Test-Path -LiteralPath $dst)) { $blocked[" + q(top) + "] = $true; Write-Host ('  could not move it: ' + " + q(Path.Combine(root, top)) + " + ' will NOT be deleted') -ForegroundColor Yellow } else { Write-Host '  kept' -ForegroundColor Green }");
            }
            // each long step runs as its own process with a live "still working" line, so a big folder never looks frozen
            sb.AppendLine("function Step($label, $exe, $argLine, $count) {");
            sb.AppendLine("  $out = Join-Path $env:TEMP ('allscope-step-' + [guid]::NewGuid().ToString('N') + '.txt')");
            sb.AppendLine("  $sw = [Diagnostics.Stopwatch]::StartNew()");
            sb.AppendLine("  $p = Start-Process -FilePath $exe -ArgumentList $argLine -NoNewWindow -PassThru -RedirectStandardOutput $out");
            sb.AppendLine("  while (-not $p.HasExited) {");
            sb.AppendLine("    Start-Sleep -Seconds 3");
            sb.AppendLine("    $n = ''; if ($count -and (Test-Path $out)) { try { $n = ', ' + [Linq.Enumerable]::Count([IO.File]::ReadLines($out)).ToString('N0') + ' files' } catch { } }");
            sb.AppendLine("    Write-Host (\"`r  $label ... \" + [int][math]::Floor($sw.Elapsed.TotalMinutes) + ' min ' + $sw.Elapsed.Seconds + ' s' + $n + '      ') -NoNewline");
            sb.AppendLine("  }");
            sb.AppendLine("  Write-Host (\"`r  $label ... done in \" + [int][math]::Floor($sw.Elapsed.TotalMinutes) + ' min ' + $sw.Elapsed.Seconds + ' s                    ')");
            sb.AppendLine("  Remove-Item $out -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("}");
            sb.AppendLine("Write-Host 'Big folders take a while (an old Windows can be 100,000+ files: 10-30 min on an SSD, longer on a hard drive). The counters below show it is working.'");
            foreach (var top in SystemFolders)
            {
                string f = Path.Combine(root, top);
                if (!plan.Any(e => e.Group == "delete" && string.Equals(e.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
                sb.AppendLine("$f = " + q(f));
                sb.AppendLine("if ($blocked[" + q(top) + "]) { Write-Host ('Skipping ' + $f + ' (something you kept is still inside)') -ForegroundColor Yellow } else {");
                sb.AppendLine("  Write-Host ('Removing ' + $f + ' ...')");
                sb.AppendLine("  Step '1/3 taking ownership' 'takeown.exe' ('/F \"' + $f + '\" /R /A /D Y') $true");
                sb.AppendLine("  Step '2/3 unlocking' 'icacls.exe' ('\"' + $f + '\" /grant *S-1-5-32-544:(F) /T /C') $true");
                sb.AppendLine("  Step '3/3 deleting' 'cmd.exe' ('/c rd /s /q \"' + $f + '\"') $false");
                sb.AppendLine("  if (Test-Path -LiteralPath $f) { Write-Host ('  some files in ' + $f + ' could not be removed') -ForegroundColor Yellow } else { Write-Host '  done' -ForegroundColor Green }");
                sb.AppendLine("}");
            }
            string users = Path.Combine(root, "Users");
            sb.AppendLine("$u = " + q(users));
            sb.AppendLine("if (Test-Path -LiteralPath $u) { try { Rename-Item -LiteralPath $u -NewName 'Old Windows - your files' -ErrorAction Stop; Write-Host ('Your files are in ' + " + q(Path.Combine(root, "Old Windows - your files")) + ") -ForegroundColor Green } catch { Write-Host ('Your files are still in ' + $u) -ForegroundColor Green } }");
            if (keeps.Count > 0) sb.AppendLine("Write-Host ('What you chose to keep is in ' + " + q(kept) + ") -ForegroundColor Green");
            sb.AppendLine("Write-Host ''; Write-Host 'Finished. Press Scan again in AllScope to see the space you got back.' -ForegroundColor Green");
            return sb.ToString();
        }
    }

    /// <summary>The preview window: everything that will be deleted, kept and left alone, with Keep boxes.</summary>
    internal sealed class OldWindowsForm : Form
    {
        readonly List<OldWinEntry> _plan;
        readonly DarkButton _go;
        public bool Confirmed;

        public OldWindowsForm(string root, List<OldWinEntry> plan)
        {
            _plan = plan;
            Text = "AllScope – Remove the old Windows on " + root.TrimEnd('\\');
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Panel; ForeColor = Theme.Text;
            KeyPreview = true; KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            int pad = Theme.S(20);
            var head = new Panel { Dock = DockStyle.Top, Height = Theme.S(96), BackColor = Theme.Panel, Padding = new Padding(pad, pad, pad, 0) };
            head.Controls.Add(new Label { Text = "Tick Keep on anything you want to hang on to: it's moved to \"" + root.TrimEnd('\\') + "\\" + OldWindowsPlan.KeptFolder + "\" first, and its folder is only deleted if the move worked. Your Users folder is always kept. Nothing outside these four system folders is touched.", Dock = DockStyle.Fill, Font = Theme.UiSmall, ForeColor = Theme.TextDim });
            head.Controls.Add(new Label { Text = "What happens to the old Windows on " + root.TrimEnd('\\'), Dock = DockStyle.Top, Height = Theme.S(32), Font = Theme.Big, ForeColor = Theme.Text });
            var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Panel };
            var foot = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(64), BackColor = Theme.Panel };
            _go = new DarkButton("Remove", true) { Size = new Size(Theme.S(250), Theme.S(36)), AccentColor = Theme.Bad };
            var cancel = new DarkButton("Cancel") { Size = new Size(Theme.S(100), Theme.S(36)) };
            cancel.Click += (o, e) => Close();
            _go.Click += (o, e) =>
            {
                if (!DarkDialog.Confirm(this, "Remove it for good?", "Deletes " + Theme.Bytes(Freed()) + " of old Windows and programs. This can't be undone.", "Make sure you never start that Windows again (it won't work afterwards).", "Remove It", Theme.Bad)) return;
                Confirmed = true; Close();
            };
            foot.Controls.Add(_go); foot.Controls.Add(cancel);
            foot.Resize += (o, e) => { _go.Location = new Point(foot.Width - pad - _go.Width, Theme.S(14)); cancel.Location = new Point(_go.Left - Theme.S(10) - cancel.Width, Theme.S(14)); };

            int y = 0, w = Theme.S(820);
            Action<string, Color> section = (t, c) =>
            {
                y += Theme.S(10);
                list.Controls.Add(new Label { Text = t, Font = Theme.TinyBold, ForeColor = c, Location = new Point(pad, y), AutoSize = true });
                y += Theme.S(24);
            };
            foreach (var grp in new[] { "delete", "keep", "untouched" })
            {
                var rows = plan.Where(e => e.Group == grp).ToList();
                if (rows.Count == 0) continue;
                section(grp == "delete" ? "DELETED (unless you tick Keep)" : grp == "keep" ? "KEPT" : "NOT TOUCHED (everything else on the drive)", grp == "delete" ? Theme.Bad : grp == "keep" ? Theme.Good : Theme.TextDim);
                foreach (var e in rows)
                {
                    bool top = grp == "delete" && !e.Name.Contains("\\") && !e.Name.Contains(":");
                    int x = pad + (top || grp != "delete" ? 0 : Theme.S(24));
                    if (grp == "keep" && e.Name.Contains("\\")) x = pad + Theme.S(24);
                    if (e.Optional)
                    {
                        var cb = new CheckBox { Text = "Keep", Checked = e.Keep, AutoSize = true, Location = new Point(x, y + Theme.S(2)), ForeColor = Theme.Text, Font = Theme.UiSmall, BackColor = Theme.Panel };
                        var en = e;
                        cb.CheckedChanged += (o, ev) => { en.Keep = cb.Checked; UpdateGo(); };
                        list.Controls.Add(cb);
                        x += Theme.S(64);
                    }
                    list.Controls.Add(new Label { Text = e.Name, Font = top || grp != "delete" && !e.Name.Contains("\\") ? Theme.UiBold : Theme.Ui, ForeColor = Theme.Text, Location = new Point(x, y), AutoSize = true });
                    if (e.Bytes > 0) list.Controls.Add(new Label { Text = Theme.Bytes(e.Bytes), Font = Theme.UiSmallBold, ForeColor = Theme.TextDim, Location = new Point(pad + w - Theme.S(110), y), Size = new Size(Theme.S(110), Theme.S(20)), TextAlign = ContentAlignment.TopRight });
                    y += Theme.S(21);
                    if (!string.IsNullOrEmpty(e.Note))
                    {
                        var note = new Label { Text = e.Note, Font = Theme.UiSmall, ForeColor = e.Keep ? Theme.Good : Theme.TextDim, Location = new Point(x, y), Size = new Size(pad + w - x - Theme.S(120), Theme.S(18)) };
                        var sz = TextRenderer.MeasureText(e.Note, Theme.UiSmall, new Size(note.Width, 1000), TextFormatFlags.WordBreak);
                        note.Height = sz.Height + Theme.S(2);
                        list.Controls.Add(note);
                        y += note.Height;
                    }
                    y += Theme.S(8);
                }
            }
            list.Controls.Add(new Label { Location = new Point(0, y), Size = new Size(1, Theme.S(8)) });
            Controls.Add(list); Controls.Add(foot); Controls.Add(head);
            ClientSize = new Size(w + pad * 2 + SystemInformation.VerticalScrollBarWidth, Math.Min(Screen.FromPoint(Cursor.Position).WorkingArea.Height - Theme.S(80), y + Theme.S(96 + 64 + 30)));
            UpdateGo();
        }

        long Freed() { return OldWindowsPlan.Freed(_plan); }

        void UpdateGo() { _go.Text = "Remove (frees about " + Theme.Bytes(Freed()) + ")"; _go.Invalidate(); }
    }
}
