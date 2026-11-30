using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AllScope
{
    /// <summary>Maps remote IPs to names: live DNS answers (ETW), the Windows DNS cache, reverse DNS and RDAP owner lookups.</summary>
    internal sealed class NameResolver : IDisposable
    {
        readonly ConcurrentDictionary<NetAddr, IpInfo> _ips = new ConcurrentDictionary<NetAddr, IpInfo>();
        readonly ConcurrentDictionary<PidAddr, HostInfo> _pidHosts = new ConcurrentDictionary<PidAddr, HostInfo>();
        readonly BlockingCollection<Pending> _reverseQ = new BlockingCollection<Pending>();
        readonly BlockingCollection<IpInfo> _ownerQ = new BlockingCollection<IpInfo>();
        readonly OwnerCache _owners = new OwnerCache();
        readonly Thread _revThread, _ownThread;
        volatile bool _stop;
        DateTime _lastRdap = DateTime.MinValue;

        public int Version;                 // bumped whenever any name/owner changes
        public volatile bool OwnerLookups = true;
        public volatile bool Offline;       // demo mode: no network lookups
        public Action<int, NetAddr, HostInfo> HostLearned;

        sealed class Pending { public IpInfo Info; public long Due; }

        public NameResolver()
        {
            _revThread = new Thread(ReverseLoop) { IsBackground = true, Name = "ReverseDNS" };
            _ownThread = new Thread(OwnerLoop) { IsBackground = true, Name = "RDAP" };
            _revThread.Start();
            _ownThread.Start();
        }

        public void Bump() { Interlocked.Increment(ref Version); }

        /// <summary>Called from the traffic path: returns the shared IpInfo and schedules name lookups once.</summary>
        public IpInfo GetIp(NetAddr a)
        {
            var info = _ips.GetOrAdd(a, x => new IpInfo(x));
            if (!info.IsLocal && Interlocked.CompareExchange(ref info.Scheduled, 1, 0) == 0)
                _reverseQ.Add(new Pending { Info = info, Due = DateTime.UtcNow.AddSeconds(2).Ticks });
            return info;
        }

        public HostInfo GetPidHost(int pid, NetAddr a)
        {
            HostInfo h;
            return _pidHosts.TryGetValue(new PidAddr(pid, a), out h) ? h : null;
        }

        public void OnDnsAnswer(int pid, string queryName, List<NetAddr> addrs, List<string> aliases)
        {
            if (string.IsNullOrEmpty(queryName) || addrs.Count == 0) return;
            var hi = new HostInfo(queryName.Trim().TrimEnd('.').ToLowerInvariant(), aliases.ToArray());
            if (_pidHosts.Count > 50000) _pidHosts.Clear();
            foreach (var a in addrs)
            {
                var info = _ips.GetOrAdd(a, x => new IpInfo(x));
                info.Dns = hi;
                if (pid > 0) _pidHosts[new PidAddr(pid, a)] = hi;
                var cb = HostLearned;
                if (cb != null) cb(pid, a, hi);
            }
            Bump();
        }

        /// <summary>Fills in names for IPs looked up before AllScope started (doesn't override live answers).</summary>
        public void Seed(NetAddr a, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            var info = _ips.GetOrAdd(a, x => new IpInfo(x));
            if (info.Dns == null)
            {
                info.Dns = new HostInfo(name.Trim().TrimEnd('.').ToLowerInvariant(), null);
                Bump();
            }
        }

        /// <summary>Picking up a saved session: what was already known about an address, so it isn't looked up again.</summary>
        public IpInfo Restore(NetAddr a, string dns, string[] aliases, string reverse, string owner)
        {
            var info = _ips.GetOrAdd(a, x => new IpInfo(x));
            if (info.Dns == null && !string.IsNullOrEmpty(dns)) info.Dns = new HostInfo(dns, aliases);
            if (info.Reverse == null && reverse != null) info.Reverse = reverse;
            if (info.Owner == null && owner != null) info.Owner = owner;
            // a name or owner is already known: no reverse lookup needed (an unnamed one still gets its normal lookups)
            if (info.Dns != null || info.Owner != null || info.Reverse != null) Interlocked.CompareExchange(ref info.Scheduled, 1, 0);
            return info;
        }

        public void SetOwner(NetAddr a, string owner)
        {
            var info = _ips.GetOrAdd(a, x => new IpInfo(x));
            info.Owner = owner;
            Bump();
        }

        /// <summary>Reads the Windows DNS client cache (Get-DnsClientCache) through WMI.</summary>
        public void SeedFromWindowsDnsCache()
        {
            if (Offline) return;
            try
            {
                int n = 0;
                using (var searcher = new System.Management.ManagementObjectSearcher(@"root\StandardCimv2", "SELECT Entry, Data, Type FROM MSFT_DNSClientCache"))
                using (var results = searcher.Get())
                {
                    foreach (System.Management.ManagementBaseObject mo in results)
                    {
                        try
                        {
                            int type = Convert.ToInt32(mo["Type"]);
                            if (type != 1 && type != 28) continue;
                            string entry = mo["Entry"] as string;
                            string data = mo["Data"] as string;
                            IPAddress ip;
                            if (entry != null && data != null && IPAddress.TryParse(data, out ip))
                            {
                                Seed(NetAddr.FromIP(ip), entry);
                                n++;
                            }
                        }
                        catch { }
                        finally { mo.Dispose(); }
                    }
                }
                Log.Write("DNS cache seed: " + n + " records");
            }
            catch (Exception ex) { Log.Write("DNS cache seed failed: " + ex.Message); }
        }

        void ReverseLoop()
        {
            try
            {
                foreach (var p in _reverseQ.GetConsumingEnumerable())
                {
                    if (_stop) return;
                    long waitMs = (p.Due - DateTime.UtcNow.Ticks) / TimeSpan.TicksPerMillisecond;
                    if (waitMs > 0) Thread.Sleep((int)Math.Min(waitMs, 5000));
                    var info = p.Info;
                    if (info.Dns == null && !Offline)
                    {
                        string rev = ReverseLookup(info.Address);
                        if (rev != null) { info.Reverse = rev.ToLowerInvariant(); Bump(); }
                    }
                    _ownerQ.Add(info);
                }
            }
            catch (Exception ex) { if (!_stop) Log.Write("Reverse loop: " + ex.Message); }
        }

        static string ReverseLookup(IPAddress ip)
        {
            try
            {
                var t = Task.Run(() => Dns.GetHostEntry(ip));
                if (!t.Wait(3000)) return null;
                var he = t.Result;
                if (he == null || string.IsNullOrEmpty(he.HostName)) return null;
                IPAddress dummy;
                if (IPAddress.TryParse(he.HostName, out dummy)) return null;
                return he.HostName.TrimEnd('.');
            }
            catch { return null; }
        }

        void OwnerLoop()
        {
            try
            {
                foreach (var info in _ownerQ.GetConsumingEnumerable())
                {
                    if (_stop) return;
                    if (info.Owner != null) continue;
                    string owner = _owners.Find(info.Addr);
                    if (owner == null && OwnerLookups && !Offline)
                    {
                        var since = DateTime.UtcNow - _lastRdap;
                        if (since.TotalMilliseconds < 1100) Thread.Sleep(1100 - (int)since.TotalMilliseconds);
                        owner = Rdap.Lookup(info.Address, _owners);
                        _lastRdap = DateTime.UtcNow;
                    }
                    if (owner != null) { info.Owner = owner; Bump(); }
                }
            }
            catch (Exception ex) { if (!_stop) Log.Write("Owner loop: " + ex.Message); }
        }

        public void Dispose()
        {
            _stop = true;
            try { _reverseQ.CompleteAdding(); _ownerQ.CompleteAdding(); } catch { }
        }
    }

    /// <summary>Parses the QueryResults string of DNS-Client event 3008, e.g. "type:  5 edge.example.net;::ffff:1.2.3.4;".</summary>
    internal static class DnsResults
    {
        public static void Parse(string results, List<NetAddr> addrs, List<string> aliases)
        {
            bool sink;
            Parse(results, addrs, aliases, out sink);
        }

        /// <summary><paramref name="sinkholed"/> is true when the answer was 0.0.0.0 / :: (what a hosts-file block returns).</summary>
        public static void Parse(string results, List<NetAddr> addrs, List<string> aliases, out bool sinkholed)
        {
            sinkholed = false;
            if (string.IsNullOrEmpty(results)) return;
            foreach (var raw in results.Split(';'))
            {
                string tok = raw.Trim();
                if (tok.Length == 0) continue;
                if (tok.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = tok.Substring(5).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && parts[0] == "5")
                    {
                        string alias = parts[parts.Length - 1].TrimEnd('.').ToLowerInvariant();
                        if (alias.Length > 0 && !aliases.Contains(alias)) aliases.Add(alias);
                    }
                    continue;
                }
                IPAddress ip;
                if (IPAddress.TryParse(tok, out ip))
                {
                    var a = NetAddr.FromIP(ip);
                    if (a.IsEmpty || (a.V6 && a.Hi == 0 && a.Lo == 0)) sinkholed = true;
                    else if (!addrs.Contains(a)) addrs.Add(a);
                }
            }
        }
    }

    /// <summary>Who owns an IP range, from the regional internet registries (RDAP). Cached on disk.</summary>
    internal sealed class OwnerCache
    {
        sealed class Range { public byte[] Start, End; public string Owner; public int Specificity; }

        readonly List<Range> _ranges = new List<Range>();
        readonly object _gate = new object();
        readonly string _file;

        public OwnerCache()
        {
            _file = Path.Combine(AppPaths.DataDir, "ip-owners.cache");
            try
            {
                if (File.Exists(_file))
                    foreach (var line in File.ReadAllLines(_file, Encoding.UTF8))
                    {
                        var p = line.Split('\t');
                        IPAddress s, e;
                        if (p.Length == 3 && IPAddress.TryParse(p[0], out s) && IPAddress.TryParse(p[1], out e)) AddRange(s, e, p[2]);
                    }
            }
            catch { }
        }

        static int Cmp(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) { if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1; }
            return 0;
        }

        bool AddRange(IPAddress s, IPAddress e, string owner)
        {
            var sb = NetAddr.FromIP(s).GetBytes();
            var eb = NetAddr.FromIP(e).GetBytes();
            if (sb.Length != eb.Length || string.IsNullOrWhiteSpace(owner)) return false;
            int spec = 0;
            while (spec < sb.Length && sb[spec] == eb[spec]) spec++;
            lock (_gate)
            {
                foreach (var r in _ranges) if (Cmp(r.Start, sb) == 0 && Cmp(r.End, eb) == 0) return false;
                _ranges.Add(new Range { Start = sb, End = eb, Owner = owner, Specificity = spec });
            }
            return true;
        }

        public void Add(IPAddress s, IPAddress e, string owner)
        {
            if (!AddRange(s, e, owner)) return;
            try { File.AppendAllText(_file, s + "\t" + e + "\t" + owner.Replace('\t', ' ') + Environment.NewLine, Encoding.UTF8); } catch { }
        }

        public string Find(NetAddr a)
        {
            var b = a.GetBytes();
            Range best = null;
            lock (_gate)
            {
                foreach (var r in _ranges)
                {
                    if (r.Start.Length != b.Length) continue;
                    if (Cmp(r.Start, b) <= 0 && Cmp(b, r.End) <= 0 && (best == null || r.Specificity > best.Specificity)) best = r;
                }
            }
            return best != null ? best.Owner : null;
        }
    }

    internal static class Rdap
    {
        public static string Lookup(IPAddress ip, OwnerCache cache)
        {
            try
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
                var req = (HttpWebRequest)WebRequest.Create("https://rdap.org/ip/" + ip);
                req.Accept = "application/rdap+json, application/json";
                req.UserAgent = "AllScope/1.0";
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                req.AllowAutoRedirect = true;
                string json;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    json = sr.ReadToEnd();
                IPAddress s, e;
                string owner = ParseOwner(json, out s, out e);
                if (owner == null) return null;
                if (s != null && e != null) cache.Add(s, e, owner); else cache.Add(ip, ip, owner);
                return owner;
            }
            catch (Exception ex)
            {
                Log.Write("RDAP " + ip + ": " + ex.GetBaseException().Message);
                return null;
            }
        }

        public static string ParseOwner(string json, out IPAddress start, out IPAddress end)
        {
            start = end = null;
            var root = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) return null;
            IPAddress s, e;
            if (IPAddress.TryParse(Str(root, "startAddress"), out s) && IPAddress.TryParse(Str(root, "endAddress"), out e)) { start = s; end = e; }
            string fn = FindEntityName(root, "registrant", 0) ?? FindEntityName(root, null, 0) ?? Str(root, "name");
            return Clean(fn);
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object o;
            return d.TryGetValue(key, out o) ? o as string : null;
        }

        static bool HasRole(IList roles, params string[] wanted)
        {
            if (roles == null) return false;
            foreach (var r in roles)
            {
                var s = r as string;
                if (s == null) continue;
                foreach (var w in wanted) if (string.Equals(s, w, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static string FindEntityName(Dictionary<string, object> node, string role, int depth)
        {
            if (depth > 4) return null;
            object o;
            var ents = node.TryGetValue("entities", out o) ? o as IList : null;
            if (ents == null) return null;
            foreach (var x in ents)
            {
                var ent = x as Dictionary<string, object>;
                if (ent == null) continue;
                object ro;
                var roles = ent.TryGetValue("roles", out ro) ? ro as IList : null;
                bool match = role == null
                    ? !HasRole(roles, "abuse", "technical", "administrative", "noc", "billing", "routing")
                    : HasRole(roles, role);
                if (match)
                {
                    string fn = VcardFn(ent);
                    if (!string.IsNullOrWhiteSpace(fn)) return fn;
                }
            }
            foreach (var x in ents)
            {
                var ent = x as Dictionary<string, object>;
                if (ent == null) continue;
                var r = FindEntityName(ent, role, depth + 1);
                if (r != null) return r;
            }
            return null;
        }

        static string VcardFn(Dictionary<string, object> ent)
        {
            object o;
            var vc = ent.TryGetValue("vcardArray", out o) ? o as IList : null;
            if (vc == null || vc.Count < 2) return null;
            var props = vc[1] as IList;
            if (props == null) return null;
            foreach (var p in props)
            {
                var arr = p as IList;
                if (arr != null && arr.Count >= 4 && "fn".Equals(arr[0] as string)) return arr[3] as string;
            }
            return null;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var sb = new StringBuilder();
            bool space = false;
            foreach (char c in s.Trim())
            {
                if (char.IsWhiteSpace(c)) { if (!space) sb.Append(' '); space = true; }
                else { sb.Append(c); space = false; }
            }
            string r = sb.ToString();
            return r.Length > 48 ? r.Substring(0, 47) + "…" : r;
        }
    }
}
