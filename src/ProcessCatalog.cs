using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AllScope
{
    /// <summary>Maps process IDs to apps/games, grouping every process in a game's install folder together.</summary>
    internal sealed class ProcessCatalog : IDisposable
    {
        sealed class ProcInfo { public AppGroup App; public long Created; }

        readonly ConcurrentDictionary<int, ProcInfo> _pids = new ConcurrentDictionary<int, ProcInfo>();
        readonly ConcurrentDictionary<string, AppGroup> _apps = new ConcurrentDictionary<string, AppGroup>();
        readonly Timer _sweep;

        /// <summary>Demo mode: supplies fake executable paths instead of asking Windows.</summary>
        public Func<int, string> PathOverride;

        public ProcessCatalog()
        {
            _sweep = new Timer(_ => Sweep(), null, 5000, 5000);
        }

        public AppGroup GetApp(int pid)
        {
            ProcInfo pi;
            if (_pids.TryGetValue(pid, out pi)) return pi.App;
            return Resolve(pid);
        }

        public AppGroup TryGetApp(int pid)
        {
            ProcInfo pi;
            return _pids.TryGetValue(pid, out pi) ? pi.App : null;
        }

        public List<AppGroup> Apps() { return new List<AppGroup>(_apps.Values); }

        /// <summary>Picking up a saved session: the app comes back (not running) and joins up with its processes when they start.</summary>
        public AppGroup Restore(AppDescriptor d, long firstSeen)
        {
            return _apps.GetOrAdd(d.Key, k => new AppGroup(d, firstSeen));
        }

        public void ResetAll()
        {
            foreach (var a in _apps.Values) a.Reset();
        }

        AppGroup Resolve(int pid)
        {
            string path = null, name = null;
            long created = 0;
            if (PathOverride != null) path = PathOverride(pid);
            else if (pid > 4)
            {
                path = QueryPath(pid, out created);
                if (path == null) name = QueryName(pid);
            }
            var desc = GameDetector.Describe(pid, path, name);
            var app = _apps.GetOrAdd(desc.Key, k => new AppGroup(desc));
            app.LastPid = pid;
            app.AddExePath(path);
            _pids[pid] = new ProcInfo { App = app, Created = created };
            return app;
        }

        static string QueryPath(int pid, out long created)
        {
            created = 0;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                long exit, k, u;
                Native.GetProcessTimes(h, out created, out exit, out k, out u);
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Native.CloseHandle(h); }
        }

        static string QueryName(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return null; }
        }

        /// <summary>Forgets PIDs of processes that exited so a reused PID gets looked up again.</summary>
        void Sweep()
        {
            if (PathOverride != null) return;
            try
            {
                foreach (var kv in _pids)
                {
                    int pid = kv.Key;
                    if (pid <= 4) continue;
                    IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    if (h == IntPtr.Zero)
                    {
                        if (Marshal.GetLastWin32Error() == 87) { ProcInfo dummy; _pids.TryRemove(pid, out dummy); }
                        continue;
                    }
                    try
                    {
                        long created, exit, k, u;
                        if (Native.GetProcessTimes(h, out created, out exit, out k, out u) && kv.Value.Created != 0 && created != kv.Value.Created)
                        {
                            ProcInfo dummy;
                            _pids.TryRemove(pid, out dummy);
                        }
                    }
                    finally { Native.CloseHandle(h); }
                }
            }
            catch (Exception ex) { Log.Write("PID sweep: " + ex.Message); }
        }

        /// <summary>Demo mode hooks (no real processes are touched).</summary>
        public Func<IEnumerable<int>> DemoPids;
        public Action<int> DemoKill;

        /// <summary>Every running process that belongs to this app (same exe, or same game folder), with its path.</summary>
        public List<KeyValuePair<int, string>> FindProcesses(AppGroup app)
        {
            var found = new List<KeyValuePair<int, string>>();
            if (PathOverride != null)
            {
                if (DemoPids != null)
                    foreach (int pid in DemoPids())
                    {
                        string p = PathOverride(pid);
                        if (p != null && GameDetector.Describe(pid, p, null, false).Key == app.Key) found.Add(new KeyValuePair<int, string>(pid, p));
                    }
                return found;
            }
            int self;
            using (var me = Process.GetCurrentProcess()) self = me.Id;
            foreach (var proc in Process.GetProcesses())
            {
                int pid = proc.Id;
                proc.Dispose();
                if (pid <= 4 || pid == self) continue;
                long created;
                string path = QueryPath(pid, out created);
                if (path == null) continue;
                if (GameDetector.Describe(pid, path, null, false).Key != app.Key) continue;
                found.Add(new KeyValuePair<int, string>(pid, path));
                app.AddExePath(path);
            }
            return found;
        }

        /// <summary>Force-closes the given processes. Returns how many were ended; failures are listed in <paramref name="failed"/>.</summary>
        public int Kill(List<KeyValuePair<int, string>> procs, List<string> failed)
        {
            int killed = 0;
            foreach (var kv in procs)
            {
                if (Safety.IsProtectedPath(kv.Value)) { failed.Add(Short(kv.Value) + " (Windows component)"); continue; }
                if (PathOverride != null)
                {
                    if (DemoKill != null) DemoKill(kv.Key);
                    killed++;
                    continue;
                }
                try
                {
                    using (var p = Process.GetProcessById(kv.Key))
                    {
                        // make sure the PID still belongs to the same program before killing it
                        long created;
                        string now = QueryPath(kv.Key, out created);
                        if (now == null || !string.Equals(now, kv.Value, StringComparison.OrdinalIgnoreCase)) continue;
                        p.Kill();
                        killed++;
                    }
                }
                catch (ArgumentException) { }   // already gone
                catch (Exception ex) { failed.Add(Short(kv.Value) + " (" + ex.Message + ")"); }
            }
            return killed;
        }

        static string Short(string path)
        {
            int i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return i >= 0 ? path.Substring(i + 1) : path;
        }

        public void Dispose() { _sweep.Dispose(); }
    }

    internal static class GameDetector
    {
        sealed class Known { public string Name; public AppKind Kind; }

        static readonly Dictionary<string, Known> Exes = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);

        // folder markers: the path segment right after the marker is the game's name
        static readonly string[][] Libraries =
        {
            new[] { @"\steamapps\common\", "Steam" },
            new[] { @"\epic games\", "Epic" },
            new[] { @"\gog galaxy\games\", "GOG" },
            new[] { @"\gog games\", "GOG" },
            new[] { @"\riot games\", "Riot" },
            new[] { @"\xboxgames\", "Xbox" },
            new[] { @"\ubisoft game launcher\games\", "Ubisoft" },
            new[] { @"\ea games\", "EA" },
            new[] { @"\origin games\", "EA" },
            new[] { @"\amazon games\library\", "Amazon" },
            new[] { @"\itch\apps\", "itch.io" },
            new[] { @"\battle.net\games\", "Battle.net" },
        };

        static void K(AppKind kind, string name, params string[] exes)
        {
            var k = new Known { Name = name, Kind = kind };
            foreach (var e in exes) Exes[e] = k;
        }

        static GameDetector()
        {
            K(AppKind.Launcher, "Steam", "steam.exe", "steamwebhelper.exe", "steamservice.exe", "gameoverlayui.exe", "gameoverlayui64.exe", "steamerrorreporter.exe");
            K(AppKind.Launcher, "Epic Games Launcher", "epicgameslauncher.exe", "epicwebhelper.exe", "epiconlineservicesuserhelper.exe", "epiconlineserviceshost.exe");
            K(AppKind.Launcher, "Battle.net", "battle.net.exe", "battle.net helper.exe", "agent.exe");
            K(AppKind.Launcher, "EA app", "eadesktop.exe", "eabackgroundservice.exe", "ealauncher.exe", "eaconnect_microsoft.exe", "origin.exe", "originwebhelperservice.exe", "eacefsubprocess.exe");
            K(AppKind.Launcher, "Ubisoft Connect", "upc.exe", "ubisoftconnect.exe", "uplaywebcore.exe", "ubisoftgamelauncher.exe", "ubisoftgamelauncher64.exe");
            K(AppKind.Launcher, "GOG Galaxy", "galaxyclient.exe", "galaxyclient helper.exe", "galaxycommunication.exe");
            K(AppKind.Launcher, "Riot Client", "riotclientservices.exe", "riotclientux.exe", "riotclientuxrender.exe", "riot client.exe", "riotclientcrashhandler.exe");
            K(AppKind.Launcher, "Amazon Games", "amazongames.exe", "amazon games ui.exe");
            K(AppKind.Launcher, "Xbox app", "xboxpcapp.exe", "gamingservices.exe", "gamingservicesnet.exe", "xboxappservices.exe");
            K(AppKind.Launcher, "Overwolf", "overwolf.exe", "overwolfbrowser.exe", "overwolfhelper.exe", "overwolfhelper64.exe");
            K(AppKind.Launcher, "Rockstar Games Launcher", "launcher.exe", "socialclubhelper.exe", "rockstarservice.exe");
            K(AppKind.AntiCheat, "Easy Anti-Cheat", "easyanticheat.exe", "easyanticheat_eos.exe", "easyanticheat_eos_setup.exe", "easyanticheat_setup.exe");
            K(AppKind.AntiCheat, "BattlEye", "beservice.exe", "beservice_x64.exe");
            K(AppKind.AntiCheat, "Riot Vanguard", "vgc.exe", "vgtray.exe");
            K(AppKind.AntiCheat, "FACEIT", "faceit.exe", "faceitservice.exe", "faceitclient.exe");
            K(AppKind.AntiCheat, "nProtect GameGuard", "gamemon.des", "gamemon64.des", "gameguard.des");
            K(AppKind.Game, "Roblox", "robloxplayerbeta.exe", "robloxplayerlauncher.exe");
            K(AppKind.Game, "Minecraft", "minecraft.windows.exe");
            K(AppKind.Game, "Overwatch 2", "overwatch.exe");
            K(AppKind.Game, "Hearthstone", "hearthstone.exe");
            K(AppKind.Game, "World of Warcraft", "wow.exe", "wowclassic.exe");
            K(AppKind.Game, "Diablo IV", "diablo iv.exe");
            K(AppKind.Game, "Call of Duty", "cod.exe", "codhq.exe", "modernwarfare.exe");
            K(AppKind.Game, "Fortnite", "fortniteclient-win64-shipping.exe", "fortnitelauncher.exe");
            K(AppKind.Game, "VALORANT", "valorant-win64-shipping.exe", "valorant.exe");
            K(AppKind.Game, "League of Legends", "league of legends.exe", "leagueclient.exe", "leagueclientux.exe", "leagueclientuxrender.exe");
            K(AppKind.Game, "Apex Legends", "r5apex.exe", "r5apex_dx12.exe");
            K(AppKind.Game, "Counter-Strike 2", "cs2.exe");
            K(AppKind.Game, "Dota 2", "dota2.exe");
            K(AppKind.Game, "Rocket League", "rocketleague.exe");
            K(AppKind.Game, "Genshin Impact", "genshinimpact.exe", "yuanshen.exe");
            K(AppKind.Game, "Honkai: Star Rail", "starrail.exe");
            K(AppKind.Game, "Zenless Zone Zero", "zenlesszonezero.exe");
            K(AppKind.Game, "Warframe", "warframe.x64.exe", "warframe.exe");
            K(AppKind.Game, "Destiny 2", "destiny2.exe");
            K(AppKind.Game, "Path of Exile", "pathofexile_x64.exe", "pathofexile.exe", "pathofexilesteam.exe", "pathofexile_x64steam.exe");
            K(AppKind.Game, "PUBG: Battlegrounds", "tslgame.exe");
            K(AppKind.Game, "Marvel Rivals", "marvel-win64-shipping.exe");
            K(AppKind.Game, "Grand Theft Auto V", "gta5.exe", "gta5_enhanced.exe");
            K(AppKind.Game, "Team Fortress 2", "tf_win64.exe", "tf.exe");
        }

        static string FileName(string path)
        {
            int i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return i >= 0 ? path.Substring(i + 1) : path;
        }

        public static AppDescriptor Describe(int pid, string path, string fallbackName, bool withName = true)
        {
            if (pid == 0 || pid == 4)
                return new AppDescriptor { Key = "sys", Name = "Windows (System)", Kind = AppKind.System };

            if (string.IsNullOrEmpty(path))
            {
                string n = string.IsNullOrEmpty(fallbackName) ? "Process " + pid : fallbackName;
                Known kn;
                if (Exes.TryGetValue(n + ".exe", out kn))
                    return new AppDescriptor { Key = "known:" + kn.Name.ToLowerInvariant(), Name = kn.Name, Kind = kn.Kind };
                return new AppDescriptor { Key = "name:" + n.ToLowerInvariant(), Name = n, Kind = AppKind.App };
            }

            string lower = path.ToLowerInvariant();
            string exe = FileName(lower);

            // Game library folders
            foreach (var lib in Libraries)
            {
                int i = lower.IndexOf(lib[0], StringComparison.Ordinal);
                if (i < 0) continue;
                int start = i + lib[0].Length;
                int end = lower.IndexOf('\\', start);
                if (end <= start) continue;
                string folder = path.Substring(start, end - start);
                string f = folder.ToLowerInvariant();
                AppKind kind = AppKind.Game;
                string name = folder;
                if (lib[1] == "Epic" && (f == "launcher" || f == "epic online services" || f == "directxredist")) { kind = AppKind.Launcher; name = f == "launcher" ? "Epic Games Launcher" : "Epic Online Services"; }
                else if (lib[1] == "Riot" && f == "riot client") { kind = AppKind.Launcher; name = "Riot Client"; }
                else if (lib[1] == "Riot" && f.Contains("vanguard")) { kind = AppKind.AntiCheat; name = "Riot Vanguard"; }
                return new AppDescriptor { Key = "lib:" + lib[1].ToLowerInvariant() + ":" + f, Name = name, Kind = kind, ExePath = path, Store = lib[1] };
            }

            if (lower.Contains(@"\.minecraft\") && (exe == "javaw.exe" || exe == "java.exe"))
                return new AppDescriptor { Key = "known:minecraft-java", Name = "Minecraft (Java)", Kind = AppKind.Game, ExePath = path };

            Known k;
            if (Exes.TryGetValue(exe, out k))
            {
                // "agent.exe" / "launcher.exe" are too generic unless they sit in the right folder
                bool ok = true;
                if (exe == "agent.exe") ok = lower.Contains(@"\battle.net\");
                if (exe == "launcher.exe") ok = lower.Contains(@"\rockstar games\");
                if (ok) return new AppDescriptor { Key = "known:" + k.Name.ToLowerInvariant(), Name = k.Name, Kind = k.Kind, ExePath = path };
            }

            if (lower.Contains(@"\battle.net\"))
                return new AppDescriptor { Key = "known:battle.net", Name = "Battle.net", Kind = AppKind.Launcher, ExePath = path };

            if (!withName) return new AppDescriptor { Key = "exe:" + lower, Name = null, Kind = AppKind.App, ExePath = path };
            string friendly = null;
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(path);
                friendly = !string.IsNullOrWhiteSpace(fvi.FileDescription) ? fvi.FileDescription : fvi.ProductName;
            }
            catch { }
            if (string.IsNullOrWhiteSpace(friendly))
            {
                friendly = FileName(path);
                int dot = friendly.LastIndexOf('.');
                if (dot > 0) friendly = friendly.Substring(0, dot);
            }
            friendly = friendly.Trim();
            if (friendly.Length > 40) friendly = friendly.Substring(0, 39) + "…";
            return new AppDescriptor { Key = "exe:" + lower, Name = friendly, Kind = AppKind.App, ExePath = path };
        }
    }
}
