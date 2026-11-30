using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AllScope
{
    internal enum BlockScope { Everywhere, AppOnly, WholeApp }

    /// <summary>One thing AllScope blocked. Persisted so it can be shown and undone later.</summary>
    internal sealed class BlockRule
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        public BlockScope Scope;
        public string Label;            // company or app name
        public Category Cat;
        public string AppKey, AppName;  // AppOnly / WholeApp
        public string GroupKey;         // Everywhere / AppOnly
        public List<string> Hosts = new List<string>();     // hosts-file entries (Everywhere only)
        public List<string> Ips = new List<string>();       // firewall remote addresses
        public List<string> Programs = new List<string>();  // firewall program paths
        public bool AutoExtend;         // keep adding newly seen hosts/IPs of the same tracker
        public DateTime Created = DateTime.Now;
        public int Attempts;            // blocked lookups seen this session (not persisted)

        public string RuleName { get { return "AllScope block " + Id; } }
        public bool UsesFirewall { get { return Ips.Count > 0 || Programs.Count > 0; } }

        public string Describe()
        {
            switch (Scope)
            {
                case BlockScope.WholeApp: return "All internet access for " + AppName + " (Windows Firewall)";
                case BlockScope.AppOnly: return "Only for " + AppName + " (Windows Firewall, " + Ips.Count + (Ips.Count == 1 ? " address)" : " addresses)");
                default:
                    var parts = new List<string>();
                    if (Hosts.Count > 0) parts.Add(Hosts.Count + (Hosts.Count == 1 ? " hostname" : " hostnames") + " in the hosts file");
                    if (Ips.Count > 0) parts.Add(Ips.Count + (Ips.Count == 1 ? " address" : " addresses") + " in Windows Firewall");
                    return "Every app on this PC (" + string.Join(", ", parts) + ")";
            }
        }

        static string J(List<string> l) { return string.Join("|", l.Select(x => x.Replace("|", "").Replace("\t", " "))); }
        static List<string> S(string s) { return string.IsNullOrEmpty(s) ? new List<string>() : s.Split('|').Where(x => x.Length > 0).ToList(); }
        static string C(string s) { return (s ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " "); }

        public string Serialize()
        {
            return string.Join("\t", new[] { "v1", Id, Scope.ToString(), C(Label), ((int)Cat).ToString(), C(AppKey), C(AppName), C(GroupKey), J(Hosts), J(Ips), J(Programs), AutoExtend ? "1" : "0", Created.ToString("o") });
        }

        public static BlockRule Parse(string line)
        {
            var p = line.Split('\t');
            if (p.Length < 13 || p[0] != "v1") return null;
            BlockScope scope;
            if (!Enum.TryParse(p[2], out scope)) return null;
            int cat;
            int.TryParse(p[4], out cat);
            DateTime created;
            DateTime.TryParse(p[12], null, System.Globalization.DateTimeStyles.RoundtripKind, out created);
            return new BlockRule
            {
                Id = p[1], Scope = scope, Label = p[3], Cat = (Category)Math.Max(0, Math.Min(cat, (int)Category.Local)),
                AppKey = p[5], AppName = p[6], GroupKey = p[7], Hosts = S(p[8]), Ips = S(p[9]), Programs = S(p[10]),
                // server blocks always keep up with new addresses (before 1.14 only tracker-type ones did, so a block on a
                // big provider like Google let every new address through)
                AutoExtend = p[11] == "1" || scope != BlockScope.WholeApp, Created = created == default(DateTime) ? DateTime.Now : created
            };
        }
    }

    /// <summary>
    /// Applies and removes blocks. Hostnames go into a clearly marked section of the Windows hosts file;
    /// apps and unnamed servers get outbound Windows Firewall rules named "AllScope block ...".
    /// Everything is recorded so it can be undone from the app.
    /// </summary>
    internal sealed class BlockManager
    {
        readonly List<BlockRule> _rules = new List<BlockRule>();
        readonly object _gate = new object();
        public bool Simulate;   // demo mode: record only, never touch the system

        static string FilePath { get { return Path.Combine(AppPaths.DataDir, "blocks.txt"); } }

        public void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var r = BlockRule.Parse(line);
                    if (r != null) lock (_gate) _rules.Add(r);
                }
            }
            catch (Exception ex) { Log.Write("Blocks load: " + ex.Message); }
        }

        void Save()
        {
            if (Simulate) return;
            try
            {
                List<string> lines;
                lock (_gate) lines = _rules.Select(r => r.Serialize()).ToList();
                File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Write("Blocks save: " + ex.Message); }
        }

        public List<BlockRule> Rules() { lock (_gate) return new List<BlockRule>(_rules); }

        public BlockRule ForApp(string appKey)
        {
            lock (_gate) return _rules.FirstOrDefault(r => r.Scope == BlockScope.WholeApp && r.AppKey == appKey);
        }

        public BlockRule ForGroup(string groupKey, string appKey)
        {
            lock (_gate)
                return _rules.FirstOrDefault(r => r.Scope == BlockScope.Everywhere && r.GroupKey == groupKey)
                    ?? (appKey == null ? null : _rules.FirstOrDefault(r => r.Scope == BlockScope.AppOnly && r.GroupKey == groupKey && r.AppKey == appKey));
        }

        public BlockRule ForHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return null;
            lock (_gate) return _rules.FirstOrDefault(r => r.Hosts.Contains(host, StringComparer.OrdinalIgnoreCase));
        }

        public bool IsDestBlocked(string appKey, string groupKey, string host)
        {
            return ForGroup(groupKey, appKey) != null || ForHost(host) != null || ForApp(appKey) != null;
        }

        HashSet<string> AllHosts(BlockRule except)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_gate) foreach (var r in _rules) if (r != except) foreach (var h in r.Hosts) set.Add(h);
            return set;
        }

        /// <summary>Applies a new block. Returns an error message, or null on success.</summary>
        public string Add(BlockRule r)
        {
            string guard = Validate(r);
            if (guard != null) return guard;
            if (!Simulate)
            {
                if (r.Hosts.Count > 0)
                {
                    var all = AllHosts(null);
                    foreach (var h in r.Hosts) all.Add(h);
                    string err = HostsFile.Write(all);
                    if (err != null) return err;
                }
                if (r.UsesFirewall)
                {
                    string err = Firewall.AddRule(r);
                    if (err != null)
                    {
                        if (r.Hosts.Count > 0) HostsFile.Write(AllHosts(null));   // roll back the hosts part
                        return err;
                    }
                }
            }
            lock (_gate) _rules.Add(r);
            Save();
            Log.Write("Blocked: " + r.Label + " / " + r.Describe());
            return null;
        }

        public string Remove(BlockRule r)
        {
            string err = null;
            if (!Simulate)
            {
                if (r.UsesFirewall) err = Firewall.DeleteRule(r.RuleName);
                if (r.Hosts.Count > 0)
                {
                    string e2 = HostsFile.Write(AllHosts(r));
                    if (err == null) err = e2;
                }
            }
            if (err == null)
            {
                lock (_gate) _rules.Remove(r);
                Save();
                Log.Write("Unblocked: " + r.Label);
            }
            return err;
        }

        /// <summary>Adds hosts/IPs that the same tracker started using after it was blocked.</summary>
        public string Extend(BlockRule r, List<string> newHosts, List<string> newIps)
        {
            if (newHosts.Count == 0 && newIps.Count == 0) return null;
            if (!Simulate)
            {
                if (newHosts.Count > 0)
                {
                    var all = AllHosts(null);
                    foreach (var h in newHosts) all.Add(h);
                    string err = HostsFile.Write(all);
                    if (err != null) return err;
                }
                if (newIps.Count > 0)
                {
                    var ips = r.Ips.Union(newIps).Take(Firewall.MaxIps).ToList();
                    string err = r.UsesFirewall ? Firewall.UpdateIps(r, ips) : null;
                    if (!r.UsesFirewall)
                    {
                        var tmp = new BlockRule { Id = r.Id, Label = r.Label, Ips = ips, Programs = r.Programs };
                        err = Firewall.AddRule(tmp);
                    }
                    if (err != null) return err;
                }
            }
            lock (_gate)
            {
                foreach (var h in newHosts) if (!r.Hosts.Contains(h, StringComparer.OrdinalIgnoreCase)) r.Hosts.Add(h);
                foreach (var ip in newIps) if (!r.Ips.Contains(ip) && r.Ips.Count < Firewall.MaxIps) r.Ips.Add(ip);
            }
            Save();
            return null;
        }

        /// <summary>Hard safety checks: never write a rule that blocks the whole PC or Windows itself.</summary>
        public static string Validate(BlockRule r)
        {
            if (r.Hosts.Count == 0 && r.Ips.Count == 0 && r.Programs.Count == 0) return "There's nothing to block yet.";
            if (r.Scope == BlockScope.AppOnly && (r.Programs.Count == 0 || r.Ips.Count == 0)) return "AllScope doesn't know enough about this app's connections to block just this server for it.";
            if (r.Scope == BlockScope.WholeApp && r.Programs.Count == 0) return "AllScope couldn't find this app's program file.";
            if (r.Scope == BlockScope.Everywhere && r.Programs.Count > 0) return "Internal error: everywhere-blocks can't name programs.";
            foreach (var p in r.Programs) if (Safety.IsProtectedPath(p)) return "AllScope won't block Windows system programs. That could break your internet or Windows itself.";
            foreach (var h in r.Hosts) if (Safety.IsMicrosoftHost(h)) return "Windows itself relies on Microsoft's servers, and Windows Security undoes hosts-file blocks of them. Block it for the one app instead.";
            foreach (var ip in r.Ips)
            {
                IPAddress a;
                if (!IPAddress.TryParse(ip, out a) || NetAddr.FromIP(a).IsLocal) return "Refusing to block a local/private address (" + ip + ").";
            }
            return null;
        }
    }

    internal static class Safety
    {
        static readonly string[] MicrosoftSuffixes =
        {
            "microsoft.com", "windows.com", "windowsupdate.com", "msn.com", "live.com", "bing.com", "office.com", "office.net",
            "microsoftonline.com", "msftconnecttest.com", "msftncsi.com", "skype.com", "xboxlive.com", "azure.com", "windows.net", "msedge.net"
        };

        public static bool IsMicrosoftHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.ToLowerInvariant().TrimEnd('.');
            foreach (var s in MicrosoftSuffixes) if (h == s || h.EndsWith("." + s, StringComparison.Ordinal)) return true;
            return false;
        }

        public static bool IsProtectedPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            try
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(win) && path.StartsWith(win.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                string self = Process.GetCurrentProcess().MainModule.FileName;
                if (string.Equals(path, self, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
            return false;
        }

        /// <summary>Categories a game usually needs. Blocking them gets an extra warning.</summary>
        public static bool NeededToWork(Category c)
        {
            return c == Category.Services || c == Category.Gameplay || c == Category.AntiCheat || c == Category.Cloud;
        }
    }

    /// <summary>Manages a marked AllScope section in %SystemRoot%\System32\drivers\etc\hosts.</summary>
    internal static class HostsFile
    {
        const string Begin = "# >>> AllScope blocks (managed by AllScope - change them in the app)";
        const string End = "# <<< AllScope blocks";
        const string LegacyBegin = "# >>> LeakScope blocks", LegacyEnd = "# <<< LeakScope blocks";

        public static string PathName { get { return Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts"); } }

        /// <summary>AllScope's own section of a hosts file, as it is (for showing it). Pure, for tests.</summary>
        public static List<string> OurLines(string text)
        {
            var list = new List<string>();
            bool inside = false;
            foreach (var l in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                if (l.StartsWith(Begin.Substring(0, 20), StringComparison.Ordinal)) { inside = true; continue; }
                if (inside && l.StartsWith(End, StringComparison.Ordinal)) break;
                if (inside && l.Trim().Length > 0) list.Add(l.Trim());
            }
            return list;
        }

        /// <summary>Pure function so it can be tested: replaces the AllScope section with entries for the given hosts.</summary>
        public static string Rewrite(string existing, IEnumerable<string> hosts)
        {
            var lines = (existing ?? "").Replace("\r\n", "\n").Split('\n').ToList();
            var kept = new List<string>();
            bool inside = false;
            foreach (var l in lines)
            {
                // our section, or the one LeakScope 1.x wrote (its blocks are carried over in blocks.txt)
                if (l.StartsWith(Begin.Substring(0, 20), StringComparison.Ordinal) || l.StartsWith(LegacyBegin, StringComparison.Ordinal)) { inside = true; continue; }
                if (inside && (l.StartsWith(End, StringComparison.Ordinal) || l.StartsWith(LegacyEnd, StringComparison.Ordinal))) { inside = false; continue; }
                if (!inside) kept.Add(l);
            }
            while (kept.Count > 0 && kept[kept.Count - 1].Trim().Length == 0) kept.RemoveAt(kept.Count - 1);
            var list = hosts.Where(IsValidHost).Select(h => h.ToLowerInvariant()).Distinct().OrderBy(h => h).ToList();
            if (list.Count > 0)
            {
                kept.Add("");
                kept.Add(Begin);
                foreach (var h in list) { kept.Add("0.0.0.0 " + h); kept.Add(":: " + h); }
                kept.Add(End);
            }
            return string.Join("\r\n", kept) + "\r\n";
        }

        /// <summary>
        /// Hosts blocked in the hosts file by something other than AllScope (another blocker, a hand-made list):
        /// mapped to 0.0.0.0, 127.0.0.1 or ::, outside AllScope's own section. Pure, for tests.
        /// </summary>
        public static HashSet<string> ExternalBlocks(string text)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool inside = false;
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string l = raw.Trim();
                if (l.StartsWith(Begin.Substring(0, 20), StringComparison.Ordinal) || l.StartsWith(LegacyBegin, StringComparison.Ordinal)) { inside = true; continue; }
                if (inside) { if (l.StartsWith(End, StringComparison.Ordinal) || l.StartsWith(LegacyEnd, StringComparison.Ordinal)) inside = false; continue; }
                int hash = l.IndexOf('#'); if (hash >= 0) l = l.Substring(0, hash);
                var p = l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 2) continue;
                if (p[0] != "0.0.0.0" && p[0] != "127.0.0.1" && p[0] != "::" && p[0] != "::1") continue;
                for (int i = 1; i < p.Length; i++) if (IsValidHost(p[i]) && !p[i].Equals("localhost", StringComparison.OrdinalIgnoreCase)) set.Add(p[i]);
            }
            return set;
        }

        static HashSet<string> _ext = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static DateTime _extStamp, _extChecked;
        /// <summary>ExternalBlocks of the real hosts file, re-read when it changes (checked at most every 10 s).</summary>
        public static HashSet<string> External()
        {
            if ((DateTime.UtcNow - _extChecked).TotalSeconds < 10) return _ext;
            _extChecked = DateTime.UtcNow;
            try
            {
                var t = File.GetLastWriteTimeUtc(PathName);
                if (t != _extStamp) { _extStamp = t; _ext = ExternalBlocks(File.ReadAllText(PathName)); }
            }
            catch { }
            return _ext;
        }

        public static bool IsValidHost(string h)
        {
            if (string.IsNullOrEmpty(h) || h.Length > 253 || !h.Contains(".")) return false;
            foreach (char c in h) if (!(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_')) return false;
            return true;
        }

        public static string Write(IEnumerable<string> hosts)
        {
            string path = PathName;
            try
            {
                string existing = File.Exists(path) ? File.ReadAllText(path) : "";
                string updated = Rewrite(existing, hosts);
                if (updated == existing) return null;
                var attrs = File.Exists(path) ? File.GetAttributes(path) : FileAttributes.Normal;
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
                File.WriteAllText(path, updated, new UTF8Encoding(false));
                if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs);
                FlushDns();
                return null;
            }
            catch (Exception ex)
            {
                Log.Write("Hosts write: " + ex);
                return "Couldn't edit the Windows hosts file (" + ex.Message + "). Your antivirus may be protecting it.";
            }
        }

        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        static extern bool DnsFlushResolverCache();

        public static void FlushDns()
        {
            try { if (DnsFlushResolverCache()) return; } catch { }
            try { Shell.Run(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns"); } catch { }
        }
    }

    internal static class Shell
    {
        public static int Run(string exe, string args, out string output)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                p.WaitForExit(20000);
                output = (o + " " + e).Trim();
                return p.HasExited ? p.ExitCode : -1;
            }
        }

        public static int Run(string exe, string args) { string o; return Run(exe, args, out o); }
    }

    /// <summary>One Windows Firewall rule to create. Pure data so the rule set can be tested without Windows.</summary>
    internal sealed class FwRuleSpec
    {
        public string Name, Program, RemoteAddresses, Description;
    }

    /// <summary>
    /// Outbound Windows Firewall rules (visible in "Windows Defender Firewall with Advanced Security").
    /// Uses the firewall's own COM API (HNetCfg.FwPolicy2), the same one the Windows Firewall control panel uses,
    /// so no console programs are started. netsh is kept only as a fallback if the COM API isn't available.
    /// </summary>
    internal static class Firewall
    {
        public const int MaxIps = 400;
        const int DirOut = 2, ActionBlock = 0, ProtoAny = 256, ProfilesAll = 0x7FFFFFFF;
        static string Netsh { get { return Path.Combine(Environment.SystemDirectory, "netsh.exe"); } }

        static string Clean(string s) { return (s ?? "").Replace("\"", "'"); }

        /// <summary>The rules for a block: one per program (or a single program-less rule for IP-only blocks). Pure.</summary>
        public static List<FwRuleSpec> Specs(BlockRule r)
        {
            var list = new List<FwRuleSpec>();
            if (r.Ips.Count == 0 && r.Programs.Count == 0) return list;   // would block the whole PC: never
            var progs = r.Programs.Count > 0 ? r.Programs : new List<string> { null };
            string ips = r.Ips.Count > 0 ? string.Join(",", r.Ips.Take(MaxIps)) : null;
            foreach (var prog in progs)
                list.Add(new FwRuleSpec
                {
                    Name = r.RuleName,
                    Program = prog,
                    RemoteAddresses = ips,
                    Description = "Added by AllScope: " + Clean(r.Label) + ". Remove it from AllScope (Blocks and changes tab)."
                });
            return list;
        }

        /// <summary>netsh arguments for the same rules (fallback path). Pure so it can be tested.</summary>
        public static List<string> AddCommands(BlockRule r)
        {
            var cmds = new List<string>();
            foreach (var sp in Specs(r))
            {
                var sb = new StringBuilder();
                sb.Append("advfirewall firewall add rule name=\"").Append(sp.Name).Append("\" dir=out action=block enable=yes profile=any");
                if (sp.Program != null) sb.Append(" program=\"").Append(Clean(sp.Program)).Append("\"");
                if (sp.RemoteAddresses != null) sb.Append(" remoteip=").Append(sp.RemoteAddresses);
                sb.Append(" description=\"").Append(sp.Description).Append("\"");
                cmds.Add(sb.ToString());
            }
            return cmds;
        }

        // ---- COM (primary) ----

        /// <summary>
        /// AllScope's rules as Windows Firewall has them right now (read back from the firewall itself, so it's what
        /// is really in force): one line per rule. Only rules named "AllScope block ..." or in the AllScope group.
        /// </summary>
        public static List<string> Describe()
        {
            var lines = new List<string>();
            object policy = null, rules = null;
            try
            {
                policy = NewCom("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                foreach (object rule in (System.Collections.IEnumerable)rules)
                {
                    try
                    {
                        string name = Get(rule, "Name") as string ?? "";
                        string group = Get(rule, "Grouping") as string ?? "";
                        if (!name.StartsWith("AllScope block ", StringComparison.Ordinal) && !name.StartsWith("LeakScope block ", StringComparison.Ordinal) && group != "AllScope") continue;
                        bool on = Convert.ToBoolean(Get(rule, "Enabled"));
                        string app = Get(rule, "ApplicationName") as string;
                        string ips = Get(rule, "RemoteAddresses") as string;
                        string desc = Get(rule, "Description") as string;
                        var sb = new StringBuilder();
                        sb.Append(name).Append(on ? "" : "   (turned off)").Append("\r\n");
                        sb.Append("    Outbound · Block").Append("\r\n");
                        sb.Append("    Program: ").Append(string.IsNullOrEmpty(app) ? "any" : app).Append("\r\n");
                        string ipText = string.IsNullOrEmpty(ips) || ips == "*" ? "any" : ips.Length > 300 ? ips.Substring(0, 300) + "… (" + ips.Split(',').Length + " addresses)" : ips;
                        sb.Append("    Addresses: ").Append(ipText).Append("\r\n");
                        if (!string.IsNullOrEmpty(desc)) sb.Append("    ").Append(desc).Append("\r\n");
                        lines.Add(sb.ToString());
                    }
                    finally { Release(rule); }
                }
            }
            finally { Release(rules); Release(policy); }
            return lines;
        }

        static object Get(object o, string prop) { return o.GetType().InvokeMember(prop, BindingFlags.GetProperty, null, o, null); }
        static void Set(object o, string prop, object v) { o.GetType().InvokeMember(prop, BindingFlags.SetProperty, null, o, new[] { v }); }
        static object Call(object o, string method, params object[] args) { return o.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, o, args); }

        static object NewCom(string progId)
        {
            var t = Type.GetTypeFromProgID(progId);
            if (t == null) throw new NotSupportedException(progId + " isn't available");
            return Activator.CreateInstance(t);
        }

        static bool ComAvailable()
        {
            object p = null;
            try { p = NewCom("HNetCfg.FwPolicy2"); return true; }
            catch { return false; }
            finally { Release(p); }
        }

        static void Release(object o) { try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { } }

        static bool ComExists(object rules, string name)
        {
            object rule = null;
            try { rule = Call(rules, "Item", name); return rule != null; }
            catch { return false; }   // Item throws when there's no rule with that name
            finally { Release(rule); }
        }

        static void ComAdd(FwRuleSpec sp)
        {
            object policy = null, rules = null, rule = null;
            try
            {
                policy = NewCom("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                rule = NewCom("HNetCfg.FWRule");
                Set(rule, "Name", sp.Name);
                Set(rule, "Description", sp.Description);
                Set(rule, "Grouping", "AllScope");
                Set(rule, "Direction", DirOut);
                Set(rule, "Action", ActionBlock);
                Set(rule, "Protocol", ProtoAny);
                Set(rule, "Profiles", ProfilesAll);
                if (sp.Program != null) Set(rule, "ApplicationName", sp.Program);
                if (sp.RemoteAddresses != null) Set(rule, "RemoteAddresses", sp.RemoteAddresses);
                Set(rule, "Enabled", true);
                Call(rules, "Add", rule);
            }
            finally { Release(rule); Release(rules); Release(policy); }
        }

        /// <summary>Removes every rule with this name (older versions created one rule per program under the same name).</summary>
        static void ComDelete(string name)
        {
            object policy = null, rules = null;
            try
            {
                policy = NewCom("HNetCfg.FwPolicy2");
                rules = Get(policy, "Rules");
                for (int i = 0; i < 64 && ComExists(rules, name); i++) Call(rules, "Remove", name);
            }
            finally { Release(rules); Release(policy); }
        }

        static string Reason(Exception ex)
        {
            var e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            if (e is UnauthorizedAccessException) return "Windows said access is denied (AllScope needs to run as administrator).";
            return e.Message;
        }

        // ---- public API ----

        public static string AddRule(BlockRule r)
        {
            var specs = Specs(r);
            if (specs.Count == 0) return "Nothing to block.";
            if (!ComAvailable())
            {
                Log.Write("Firewall COM API unavailable; using netsh");
                return AddRuleNetsh(r);
            }
            try
            {
                foreach (var sp in specs) ComAdd(sp);
                return null;
            }
            catch (Exception ex)
            {
                Log.Write("Firewall COM add failed: " + ex);
                try { ComDelete(r.RuleName); } catch { }   // don't leave half a rule set behind
                return "Windows Firewall refused the rule: " + Reason(ex);
            }
        }

        public static string DeleteRule(string name)
        {
            if (string.IsNullOrEmpty(name) || !name.StartsWith("AllScope block ", StringComparison.Ordinal)) return null;   // only ever our own rules
            string legacy = "LeakScope block " + name.Substring("AllScope block ".Length);   // same block, made by LeakScope 1.x
            try { ComDelete(name); ComDelete(legacy); return null; }
            catch (Exception ex)
            {
                Log.Write("Firewall COM delete failed, trying netsh: " + ex.Message);
                string output;
                int rc = Shell.Run(Netsh, "advfirewall firewall delete rule name=\"" + name + "\"", out output);
                Shell.Run(Netsh, "advfirewall firewall delete rule name=\"" + legacy + "\"", out output);
                if (rc != 0) Log.Write("netsh delete failed (" + rc + "): " + output);
                return null;   // a rule that no longer exists (deleted by hand) shouldn't stop the unblock
            }
        }

        /// <summary>Replaces the rule's remote addresses (rebuilds the rule set so every per-program rule gets them).</summary>
        public static string UpdateIps(BlockRule r, List<string> ips)
        {
            var tmp = new BlockRule { Id = r.Id, Label = r.Label, Ips = ips, Programs = r.Programs, Hosts = new List<string>() };
            DeleteRule(r.RuleName);
            return AddRule(tmp);
        }

        static string AddRuleNetsh(BlockRule r)
        {
            foreach (var c in AddCommands(r))
            {
                string output;
                int rc = Shell.Run(Netsh, c, out output);
                if (rc != 0)
                {
                    Log.Write("netsh add failed (" + rc + "): " + output + "  args: " + c);
                    DeleteRule(r.RuleName);
                    return "Windows Firewall refused the rule: " + output;
                }
            }
            return null;
        }

        /// <summary>True/false when known; null when it can't be determined. Third-party firewalls often switch Windows Firewall off.</summary>
        public static bool? IsOn()
        {
            object policy = null;
            try
            {
                policy = NewCom("HNetCfg.FwPolicy2");
                int profiles = Convert.ToInt32(Get(policy, "CurrentProfileTypes"));
                foreach (int p in new[] { 1, 2, 4 })
                {
                    if ((profiles & p) == 0) continue;
                    bool on = Convert.ToBoolean(policy.GetType().InvokeMember("FirewallEnabled", BindingFlags.GetProperty, null, policy, new object[] { p }));
                    if (!on) return false;
                }
                return true;
            }
            catch { return null; }
            finally { Release(policy); }
        }
    }

    /// <summary>Closes existing IPv4 TCP connections (like TCPView's "Close connection") so new blocks take effect immediately.</summary>
    internal static class TcpReset
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MIB_TCPROW { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort; }

        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll")]
        static extern uint SetTcpEntry(ref MIB_TCPROW row);

        const int AF_INET = 2, TCP_TABLE_OWNER_PID_ALL = 5;
        const uint MIB_TCP_STATE_LISTEN = 2, MIB_TCP_STATE_DELETE_TCB = 12;

        /// <summary>Closes connections to any of <paramref name="remotes"/> and/or owned by any of <paramref name="pids"/>. At least one filter is required.</summary>
        public static int Close(ICollection<NetAddr> remotes, ICollection<int> pids)
        {
            bool byRemote = remotes != null && remotes.Count > 0, byPid = pids != null && pids.Count > 0;
            if (!byRemote && !byPid) return 0;   // never "close everything"
            int closed = 0;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
                if (size <= 0) return 0;
                size += 4096;
                buf = Marshal.AllocHGlobal(size);
                if (GetExtendedTcpTable(buf, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0) return 0;
                int n = Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = buf + 4 + i * 24;
                    uint state = (uint)Marshal.ReadInt32(row, 0);
                    if (state == MIB_TCP_STATE_LISTEN) continue;
                    uint remote = (uint)Marshal.ReadInt32(row, 12);
                    int pid = Marshal.ReadInt32(row, 20);
                    var ra = new NetAddr(0, remote, false);
                    if (byRemote && !remotes.Contains(ra)) continue;
                    if (byPid && !pids.Contains(pid)) continue;
                    var r = new MIB_TCPROW
                    {
                        State = MIB_TCP_STATE_DELETE_TCB,
                        LocalAddr = (uint)Marshal.ReadInt32(row, 4),
                        LocalPort = (uint)Marshal.ReadInt32(row, 8),
                        RemoteAddr = remote,
                        RemotePort = (uint)Marshal.ReadInt32(row, 16),
                    };
                    if (SetTcpEntry(ref r) == 0) closed++;
                }
            }
            catch (Exception ex) { Log.Write("TCP reset: " + ex.Message); }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
            return closed;
        }
    }
}
