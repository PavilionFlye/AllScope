using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace AllScope
{
    /// <summary>One sensitive file or folder, and the programs that are supposed to read it.</summary>
    internal sealed class WatchTarget
    {
        public string Key;          // stable id, e.g. "chrome:Default:Login Data"
        public string App;          // "Chrome", "Discord", "Steam"...
        public string What;         // "saved passwords", "login token"...
        public string Path;
        public bool Folder;
        public string[] Expected;   // exe names (lower case, no .exe) allowed to read it
        public bool Exists { get { return Folder ? Directory.Exists(Path) : File.Exists(Path); } }
    }

    /// <summary>A read of a watched file by a program that isn't expected to read it.</summary>
    internal sealed class WatchAlert
    {
        public DateTime When, Last;
        public string Exe, TargetKey, App, What, File;
        public int Pid, Count = 1;
        public string Line() { return When.ToUniversalTime().Ticks + "\t" + Last.ToUniversalTime().Ticks + "\t" + Count + "\t" + Pid + "\t" + Exe + "\t" + TargetKey + "\t" + App + "\t" + What + "\t" + File; }
        public static WatchAlert Parse(string l)
        {
            var p = l.Split('\t');
            if (p.Length < 9) return null;
            long a, b; int c, pid;
            if (!long.TryParse(p[0], out a) || !long.TryParse(p[1], out b) || !int.TryParse(p[2], out c)) return null;
            int.TryParse(p[3], out pid);
            return new WatchAlert { When = new DateTime(a, DateTimeKind.Utc).ToLocalTime(), Last = new DateTime(b, DateTimeKind.Utc).ToLocalTime(), Count = c, Pid = pid, Exe = p[4], TargetKey = p[5], App = p[6], What = p[7], File = p[8] };
        }
    }

    /// <summary>
    /// Watches the handful of files that info-stealing malware goes for (browser passwords, cookies and their
    /// encryption key, Discord/Telegram/Steam logins, crypto wallets, SSH keys) and tells you when a program that
    /// has no business there reads them.
    ///
    /// How: Windows' own file auditing. AllScope turns on "audit file system: success" and adds an audit entry
    /// (read data, everyone) to just these files. Windows then writes event 4663 to the Security log for each read,
    /// with the program that did it. AllScope reads those events: no driver, no hooks, almost no CPU, and reads that
    /// happen while AllScope is closed are still caught next time it starts (while the log still has them).
    /// Turning it off removes every audit entry AllScope added and puts the audit policy back the way it was.
    /// </summary>
    internal static class FileWatch
    {
        public const string AuditGuid = "{0CCE921D-69AE-11D9-BED3-505054503030}";   // "File System" audit subcategory
        static readonly SecurityIdentifier Everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

        /// <summary>Security and system programs that read everything (scanners, indexing, backup): never an alert.</summary>
        public static readonly HashSet<string> AlwaysOk = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msmpeng", "mpdefendercoreservice", "nissrv", "mssense", "securityhealthservice", "smartscreen", "mpcmdrun",
            "csfalconservice", "csfalconcontainer", "sentinelagent", "cyserver", "cbdefense", "repmgr",
            "avp", "ekrn", "bdservicehost", "vsserv", "avastsvc", "avgsvc", "mbamservice", "mcshield", "sophoshealth", "savservice", "wrsa",
            "searchindexer", "searchprotocolhost", "searchfilterhost", "lsass", "system", "registry", "vssvc", "svchost-backup",
            "allscope",
        };

        internal static string Exe(string path)
        {
            string n = path ?? "";
            int i = Math.Max(n.LastIndexOf('\\'), n.LastIndexOf('/'));
            if (i >= 0) n = n.Substring(i + 1);
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n.Trim().ToLowerInvariant();
        }

        // ------------------------------------------------------------------ what to watch

        public static List<WatchTarget> Targets()
        {
            string roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Targets(roam, local, home, SteamDir());
        }

        /// <summary>Pure (paths in, targets out) so it can be tested with a fake profile.</summary>
        public static List<WatchTarget> Targets(string roam, string local, string home, string steam)
        {
            var t = new List<WatchTarget>();
            Action<string, string, string, bool, string[], string> add = (key, app, what, folder, exp, path) =>
            {
                var w = new WatchTarget { Key = key, App = app, What = what, Folder = folder, Expected = exp, Path = path };
                if (w.Exists) t.Add(w);
            };
            // Chromium browsers: the profile's passwords, cookies and autofill, plus "Local State" (holds the key that decrypts them)
            var chromium = new[]
            {
                new[] { "Chrome", System.IO.Path.Combine(local, @"Google\Chrome\User Data"), "chrome" },
                new[] { "Edge", System.IO.Path.Combine(local, @"Microsoft\Edge\User Data"), "msedge" },
                new[] { "Brave", System.IO.Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), "brave" },
                new[] { "Vivaldi", System.IO.Path.Combine(local, @"Vivaldi\User Data"), "vivaldi" },
                new[] { "Opera", System.IO.Path.Combine(roam, @"Opera Software\Opera Stable"), "opera" },
                new[] { "Opera GX", System.IO.Path.Combine(roam, @"Opera Software\Opera GX Stable"), "opera" },
            };
            foreach (var b in chromium)
            {
                if (!Directory.Exists(b[1])) continue;
                var exp = new[] { b[2], "elevation_service", b[2] + "_proxy" };
                add(b[0].ToLowerInvariant() + ":key", b[0], "password/cookie encryption key", false, exp, System.IO.Path.Combine(b[1], "Local State"));
                var profiles = new List<string>();
                if (b[0].StartsWith("Opera")) profiles.Add(b[1]);
                else
                    try { profiles.AddRange(Directory.GetDirectories(b[1]).Where(d => { var n = System.IO.Path.GetFileName(d); return n == "Default" || n.StartsWith("Profile ", StringComparison.Ordinal); })); } catch { }
                foreach (var p in profiles)
                {
                    string pn = System.IO.Path.GetFileName(p);
                    add(b[0].ToLowerInvariant() + ":" + pn + ":pw", b[0], "saved passwords" + (profiles.Count > 1 ? " (" + pn + ")" : ""), false, exp, System.IO.Path.Combine(p, "Login Data"));
                    string ck = System.IO.Path.Combine(p, @"Network\Cookies");
                    if (!File.Exists(ck)) ck = System.IO.Path.Combine(p, "Cookies");
                    add(b[0].ToLowerInvariant() + ":" + pn + ":ck", b[0], "cookies (logged-in sessions)" + (profiles.Count > 1 ? " (" + pn + ")" : ""), false, exp, ck);
                    add(b[0].ToLowerInvariant() + ":" + pn + ":wd", b[0], "autofill and saved cards" + (profiles.Count > 1 ? " (" + pn + ")" : ""), false, exp, System.IO.Path.Combine(p, "Web Data"));
                    add(b[0].ToLowerInvariant() + ":" + pn + ":mm", b[0], "MetaMask wallet" + (profiles.Count > 1 ? " (" + pn + ")" : ""), true, exp, System.IO.Path.Combine(p, @"Local Extension Settings\nkbihfbeogaeaoehlefnkodbefgpgknn"));
                }
            }
            // Firefox
            string ff = System.IO.Path.Combine(roam, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ff))
                foreach (var p in SafeDirs(ff))
                {
                    string pn = System.IO.Path.GetFileName(p);
                    var exp = new[] { "firefox", "plugin-container" };
                    add("firefox:" + pn + ":pw", "Firefox", "saved passwords", false, exp, System.IO.Path.Combine(p, "logins.json"));
                    add("firefox:" + pn + ":key", "Firefox", "password encryption key", false, exp, System.IO.Path.Combine(p, "key4.db"));
                    add("firefox:" + pn + ":ck", "Firefox", "cookies (logged-in sessions)", false, exp, System.IO.Path.Combine(p, "cookies.sqlite"));
                }
            // chat apps
            foreach (var d in new[] { "discord", "discordptb", "discordcanary" })
                add(d + ":token", "Discord", "login token", true, new[] { "discord", "discordptb", "discordcanary" }, System.IO.Path.Combine(roam, d, @"Local Storage\leveldb"));
            add("telegram:tdata", "Telegram", "logged-in session", true, new[] { "telegram", "updater" }, System.IO.Path.Combine(roam, @"Telegram Desktop\tdata"));
            // Steam
            if (steam != null)
            {
                var exp = new[] { "steam", "steamwebhelper", "steamservice", "gameoverlayui" };
                add("steam:users", "Steam", "remembered logins", false, exp, System.IO.Path.Combine(steam, @"config\loginusers.vdf"));
                add("steam:config", "Steam", "login tokens", false, exp, System.IO.Path.Combine(steam, @"config\config.vdf"));
            }
            // crypto wallets
            add("exodus", "Exodus", "crypto wallet", true, new[] { "exodus" }, System.IO.Path.Combine(roam, @"Exodus\exodus.wallet"));
            add("electrum", "Electrum", "crypto wallet", true, new[] { "electrum" }, System.IO.Path.Combine(roam, @"Electrum\wallets"));
            add("ethereum", "Ethereum", "wallet keys", true, new[] { "geth" }, System.IO.Path.Combine(roam, @"Ethereum\keystore"));
            add("atomic", "Atomic Wallet", "crypto wallet", true, new[] { "atomic wallet" }, System.IO.Path.Combine(roam, @"atomic\Local Storage\leveldb"));
            add("bitcoin", "Bitcoin Core", "crypto wallet", true, new[] { "bitcoin-qt", "bitcoind" }, System.IO.Path.Combine(roam, @"Bitcoin\wallets"));
            // developer and admin logins
            add("ssh", "SSH", "private keys", true, new[] { "ssh", "ssh-agent", "ssh-add", "git", "git-remote-https", "scp", "sftp", "code", "putty", "pageant", "winscp", "wsl", "wslhost" }, System.IO.Path.Combine(home, ".ssh"));
            add("filezilla:sites", "FileZilla", "saved server passwords", false, new[] { "filezilla" }, System.IO.Path.Combine(roam, @"FileZilla\sitemanager.xml"));
            add("filezilla:recent", "FileZilla", "recent server logins", false, new[] { "filezilla" }, System.IO.Path.Combine(roam, @"FileZilla\recentservers.xml"));
            return t;
        }

        static IEnumerable<string> SafeDirs(string d) { try { return Directory.GetDirectories(d); } catch { return new string[0]; } }

        static string SteamDir()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    var p = k?.GetValue("SteamPath") as string;
                    if (!string.IsNullOrEmpty(p)) return p.Replace('/', '\\');
                }
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ deciding

        /// <summary>Which target a path in an event belongs to (exact file, or anything inside a watched folder).</summary>
        public static WatchTarget Match(List<WatchTarget> targets, string objectName)
        {
            string p = Normalize(objectName);
            if (p == null) return null;
            foreach (var t in targets)
            {
                string tp = Normalize(t.Path);
                if (tp == null) continue;
                if (t.Folder ? p.Equals(tp, StringComparison.OrdinalIgnoreCase) || p.StartsWith(tp.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) : p.Equals(tp, StringComparison.OrdinalIgnoreCase)) return t;
                // Chrome swaps "Local State" via a temp file next to it: count those too
                if (!t.Folder && p.StartsWith(tp + "~", StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        /// <summary>Drive-letter path with backslashes; "\Device\HarddiskVolumeN\..." is reduced to the part after the volume.</summary>
        internal static string Normalize(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            p = p.Replace('/', '\\').Trim();
            if (p.StartsWith(@"\??\")) p = p.Substring(4);
            var m = Regex.Match(p, @"^\\Device\\HarddiskVolume\d+(\\.*)$", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            if (p.Length >= 2 && p[1] == ':') return p.Substring(2);   // compare without the drive letter (events and paths can disagree)
            return p;
        }

        /// <summary>Should this read raise an alert? trusted = "targetKey|exe" pairs the person allowed.</summary>
        public static bool Unexpected(WatchTarget t, string processPath, ICollection<string> trusted)
        {
            string exe = Exe(processPath);
            if (exe.Length == 0) return false;
            if (AlwaysOk.Contains(exe)) return false;
            if (t.Expected.Contains(exe, StringComparer.OrdinalIgnoreCase)) return false;
            string family = t.Key.Split(':')[0];
            if (trusted.Contains(t.Key + "|" + exe) || trusted.Contains(family + ":*|" + exe) || trusted.Contains("*|" + exe)) return false;
            // Windows' own programs in System32 (except the script hosts malware hides behind)
            string pp = (processPath ?? "").ToLowerInvariant();
            if ((pp.Contains(@"\windows\system32\") || pp.Contains(@"\windows\syswow64\")) && !new[] { "powershell", "pwsh", "cmd", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "certutil", "curl", "bitsadmin", "conhost" }.Contains(exe)) return false;
            return true;
        }

        // ------------------------------------------------------------------ turning it on and off (Windows only)

        /// <summary>Current "File System" audit setting: "No Auditing", "Success", "Failure", "Success and Failure", or null if unreadable.</summary>
        public static string AuditPolicy()
        {
            string o;
            if (AllScope.Shell.Run("auditpol.exe", "/get /subcategory:" + AuditGuid + " /r", out o) != 0) return null;
            return ParseAuditCsv(o);
        }

        internal static string ParseAuditCsv(string csv)
        {
            // Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting
            foreach (var l in (csv ?? "").Split('\n'))
            {
                if (l.IndexOf(AuditGuid, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var p = l.Trim().Split(',');
                if (p.Length >= 5) return p[4].Trim();
            }
            return null;
        }

        /// <summary>Turns on success auditing for file reads (leaving failure auditing as it was).</summary>
        public static string EnablePolicy(string previous)
        {
            bool failure = previous != null && previous.IndexOf("Failure", StringComparison.OrdinalIgnoreCase) >= 0;
            string o;
            int rc = AllScope.Shell.Run("auditpol.exe", "/set /subcategory:" + AuditGuid + " /success:enable" + (failure ? " /failure:enable" : ""), out o);
            return rc == 0 ? null : "auditpol: " + o.Trim();
        }

        public static void RestorePolicy(string previous)
        {
            if (previous == null) return;
            bool s = previous.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0, f = previous.IndexOf("Failure", StringComparison.OrdinalIgnoreCase) >= 0;
            AllScope.Shell.Run("auditpol.exe", "/set /subcategory:" + AuditGuid + " /success:" + (s ? "enable" : "disable") + " /failure:" + (f ? "enable" : "disable"));
        }

        static FileSystemAuditRule Rule(bool folder)
        {
            return folder
                ? new FileSystemAuditRule(Everyone, FileSystemRights.ReadData, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AuditFlags.Success)
                : new FileSystemAuditRule(Everyone, FileSystemRights.ReadData, AuditFlags.Success);
        }

        /// <summary>Adds the audit entry if it isn't there. Returns true if it's in place.</summary>
        public static bool Arm(WatchTarget t, out string error)
        {
            error = null;
            try
            {
                if (t.Folder)
                {
                    var sec = Directory.GetAccessControl(t.Path, AccessControlSections.Audit);
                    if (Has(sec.GetAuditRules(true, false, typeof(SecurityIdentifier)))) return true;
                    sec.AddAuditRule(Rule(true));
                    Directory.SetAccessControl(t.Path, sec);
                }
                else
                {
                    var sec = File.GetAccessControl(t.Path, AccessControlSections.Audit);
                    if (Has(sec.GetAuditRules(true, false, typeof(SecurityIdentifier)))) return true;
                    sec.AddAuditRule(Rule(false));
                    File.SetAccessControl(t.Path, sec);
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        public static void Disarm(string path, bool folder)
        {
            try
            {
                if (folder && Directory.Exists(path))
                {
                    var sec = Directory.GetAccessControl(path, AccessControlSections.Audit);
                    sec.RemoveAuditRuleSpecific(Rule(true));
                    Directory.SetAccessControl(path, sec);
                }
                else if (!folder && File.Exists(path))
                {
                    var sec = File.GetAccessControl(path, AccessControlSections.Audit);
                    sec.RemoveAuditRuleSpecific(Rule(false));
                    File.SetAccessControl(path, sec);
                }
            }
            catch { }
        }

        static bool Has(AuthorizationRuleCollection rules)
        {
            foreach (FileSystemAuditRule r in rules)
                if (r.IdentityReference.Equals(Everyone) && (r.FileSystemRights & FileSystemRights.ReadData) != 0 && (r.AuditFlags & AuditFlags.Success) != 0) return true;
            return false;
        }

        // ------------------------------------------------------------------ demo

        public static List<WatchTarget> DemoTargets()
        {
            return new List<WatchTarget>
                {
                    new WatchTarget { Key = "chrome:key", App = "Chrome", What = "password/cookie encryption key", Path = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Local State", Expected = new[] { "chrome" } },
                    new WatchTarget { Key = "chrome:Default:pw", App = "Chrome", What = "saved passwords", Path = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Login Data", Expected = new[] { "chrome" } },
                    new WatchTarget { Key = "chrome:Default:ck", App = "Chrome", What = "cookies (logged-in sessions)", Path = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Network\Cookies", Expected = new[] { "chrome" } },
                    new WatchTarget { Key = "chrome:Default:wd", App = "Chrome", What = "autofill and saved cards", Path = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Web Data", Expected = new[] { "chrome" } },
                    new WatchTarget { Key = "firefox:x:pw", App = "Firefox", What = "saved passwords", Path = @"C:\Users\Alex\AppData\Roaming\Mozilla\Firefox\Profiles\x.default\logins.json", Expected = new[] { "firefox" } },
                    new WatchTarget { Key = "discord:token", App = "Discord", What = "login token", Folder = true, Path = @"C:\Users\Alex\AppData\Roaming\discord\Local Storage\leveldb", Expected = new[] { "discord" } },
                    new WatchTarget { Key = "steam:users", App = "Steam", What = "remembered logins", Path = @"C:\Program Files (x86)\Steam\config\loginusers.vdf", Expected = new[] { "steam" } },
                    new WatchTarget { Key = "ssh", App = "SSH", What = "private keys", Folder = true, Path = @"C:\Users\Alex\.ssh", Expected = new[] { "ssh" } },
                };
        }
    }

    /// <summary>Reads event 4663 from the Security log: what happened since a time, then live. Windows only.</summary>
    internal sealed class SecurityLogListener : IDisposable
    {
        System.Diagnostics.Eventing.Reader.EventLogWatcher _w;
        Action<DateTime, string, string, int> _on;

        public static SecurityLogListener Start(long sinceUtcTicks, Action<DateTime, string, string, int> on, Action<string> error)
        {
            var l = new SecurityLogListener { _on = on };
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var since = new DateTime(Math.Max(sinceUtcTicks, DateTime.UtcNow.AddDays(-7).Ticks), DateTimeKind.Utc);
                    var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("Security", System.Diagnostics.Eventing.Reader.PathType.LogName,
                        "*[System[(EventID=4663) and TimeCreated[@SystemTime>='" + since.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "']]]");
                    using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                        for (var ev = r.ReadEvent(); ev != null; ev = r.ReadEvent()) using (ev) l.Handle(ev);
                }
                catch (Exception ex) { error("Couldn't read the Security log: " + ex.Message); }
            });
            l._w = new System.Diagnostics.Eventing.Reader.EventLogWatcher(new System.Diagnostics.Eventing.Reader.EventLogQuery("Security", System.Diagnostics.Eventing.Reader.PathType.LogName, "*[System[(EventID=4663)]]"));
            l._w.EventRecordWritten += (s, e) => { if (e.EventRecord != null) using (e.EventRecord) l.Handle(e.EventRecord); };
            l._w.Enabled = true;
            return l;
        }

        /// <summary>Event 4663: [6] object name, [10] process id, [11] process path.</summary>
        void Handle(System.Diagnostics.Eventing.Reader.EventRecord ev)
        {
            try
            {
                var p = ev.Properties;
                if (p.Count < 12) return;
                string obj = p[6].Value as string, proc = p[11].Value as string;
                int pid = 0;
                try { var pv = p[10].Value; pid = pv is long ? (int)(long)pv : pv is ulong ? (int)(ulong)pv : pv is int ? (int)pv : Convert.ToInt32(pv.ToString().Replace("0x", ""), 16); } catch { }
                _on(ev.TimeCreated ?? DateTime.Now, obj, proc, pid);
            }
            catch { }
        }

        public void Dispose() { try { if (_w != null) { _w.Enabled = false; _w.Dispose(); } } catch { } _w = null; }
    }
}
