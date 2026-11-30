using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MemScope.Core
{
    /// <summary>
    /// Session folder (plain CSV): session.ini, system.csv, processes.csv (one row per process instance),
    /// samples.csv (per-process measurements), pool.csv (driver pool tags), startup.csv, actions.csv.
    /// </summary>
    public sealed class MemWriter : IDisposable
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        private readonly object _lock = new object();
        private StreamWriter _sys, _procs, _samples, _pool, _actions;
        private readonly HashSet<int> _written = new HashSet<int>();
        private DateTime _lastFlush = DateTime.UtcNow;
        public string Folder { get; private set; }

        public MemWriter(MemSession s, string folder)
        {
            Folder = folder;
            Directory.CreateDirectory(folder);
            MemIO.WriteIni(s, Path.Combine(folder, "session.ini"));
            _sys = Open("system.csv", "time_ms,total,avail,commit,commit_limit,cache,standby,modified,free,pool_paged,pool_nonpaged,compressed,hard_faults_s,pagefile_pct,processes,handles,fg_pid,idle_s");
            _procs = Open("processes.csv", "index,name,pid,create_ms,path,description,company,services,session");
            _samples = Open("samples.csv", "index,time_ms,private,working_set,handles,gdi,user,cpu,flags");
            _pool = Open("pool.csv", "time_ms,tag,paged,nonpaged");
            _actions = Open("actions.csv", "time_ms,what");
        }

        private StreamWriter Open(string name, string header)
        {
            string p = Path.Combine(Folder, name);
            bool exists = File.Exists(p);
            var w = new StreamWriter(new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
            if (!exists) w.WriteLine(header);
            return w;
        }

        public void WriteSys(SysMem x)
        {
            string line = string.Join(",", x.TimeMs, x.TotalPhys, x.AvailPhys, x.CommitUsed, x.CommitLimit, x.Cache, x.Standby, x.Modified, x.Free, x.PoolPaged, x.PoolNonpaged, x.Compressed,
                x.HardFaultsPerSec.ToString("0.#", IC), x.PagefileUsePct.ToString("0.#", IC), x.Processes, x.Handles, x.ForegroundPid, x.UserIdleSec);
            lock (_lock) { _sys.WriteLine(line); MaybeFlush(); }
        }

        public void WriteSample(ProcInstance p, ProcSample x)
        {
            lock (_lock)
            {
                if (_written.Add(p.Index))
                    _procs.WriteLine(string.Join(",", p.Index, Q(p.Name), p.Pid, p.CreateMs, Q(p.Path), Q(p.Description), Q(p.Company), Q(p.Services), p.SessionId));
                _samples.WriteLine(string.Join(",", x.Inst, x.TimeMs, x.Private, x.WorkingSet, x.Handles, x.Gdi, x.User, float.IsNaN(x.Cpu) ? "" : x.Cpu.ToString("0.##", IC), x.Flags));
            }
        }

        /// <summary>When continuing a saved session: these instances are already in processes.csv.</summary>
        public void MarkWritten(IEnumerable<int> indexes) { lock (_lock) foreach (var i in indexes) _written.Add(i); }

        public void WritePool(PoolSample p) { lock (_lock) _pool.WriteLine(string.Join(",", p.TimeMs, Q(p.Tag), p.Paged, p.Nonpaged)); }
        public void WriteAction(ActionMark m) { lock (_lock) { _actions.WriteLine(m.TimeMs + "," + Q(m.What)); _actions.Flush(); } }

        public void WriteStartup(List<StartupItem> items)
        {
            lock (_lock)
            {
                var sb = new StringBuilder("name,command,exe,source,approved_key,enabled,needs_admin\r\n");
                foreach (var i in items) sb.Append(string.Join(",", Q(i.Name), Q(i.Command), Q(i.ExePath), Q(i.Source), Q(i.ApprovedKey), i.Enabled ? 1 : 0, i.NeedsAdmin ? 1 : 0)).Append("\r\n");
                try { File.WriteAllText(Path.Combine(Folder, "startup.csv"), sb.ToString(), new UTF8Encoding(false)); } catch { }
            }
        }

        private void MaybeFlush()
        {
            if ((DateTime.UtcNow - _lastFlush).TotalSeconds < 20) return;
            _sys.Flush(); _procs.Flush(); _samples.Flush(); _pool.Flush(); _lastFlush = DateTime.UtcNow;
        }

        public void Dispose()
        {
            lock (_lock) foreach (var w in new[] { _sys, _procs, _samples, _pool, _actions }) { try { w?.Flush(); w?.Dispose(); } catch { } }
        }

        internal static string Q(string s) { return "\"" + (s ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\"", "\"\"") + "\""; }
    }

    public static class MemIO
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        public static string DefaultRoot()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs)) docs = Path.GetTempPath();
            return Path.Combine(docs, "MemScope", "Sessions");
        }

        public static void WriteIni(MemSession s, string path)
        {
            var sb = new StringBuilder();
            Action<string, string> kv = (k, v) => sb.Append(k).Append('=').Append((v ?? "").Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
            kv("format", "1"); kv("name", s.Name); kv("start_ms", s.StartMs.ToString(IC)); kv("utc_offset_min", s.UtcOffsetMinutes.ToString(IC));
            kv("interval_ms", s.IntervalMs.ToString(IC)); kv("total_phys", s.TotalPhys.ToString(IC)); kv("machine", s.Machine);
            foreach (var t in s.PoolTagDrivers) kv("pooltag." + t.Key, t.Value);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static MemSession Load(string folder)
        {
            string ini = Path.Combine(folder, "session.ini");
            if (!File.Exists(ini)) throw new FileNotFoundException("Not a MemScope session folder (session.ini missing).", ini);
            var s = new MemSession { FolderPath = folder };
            foreach (var line in Lines(ini))
            {
                int eq = line.IndexOf('='); if (eq <= 0) continue;
                string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                long l; int i;
                if (k == "name") s.Name = v;
                else if (k == "start_ms" && long.TryParse(v, NumberStyles.Integer, IC, out l)) s.StartMs = l;
                else if (k == "utc_offset_min" && int.TryParse(v, NumberStyles.Integer, IC, out i)) s.UtcOffsetMinutes = i;
                else if (k == "interval_ms" && int.TryParse(v, NumberStyles.Integer, IC, out i)) s.IntervalMs = i;
                else if (k == "total_phys" && long.TryParse(v, NumberStyles.Integer, IC, out l)) s.TotalPhys = l;
                else if (k == "machine") s.Machine = v;
                else if (k.StartsWith("pooltag.", StringComparison.Ordinal)) s.PoolTagDrivers[k.Substring(8)] = v;
            }
            foreach (var p in Rows(Path.Combine(folder, "system.csv")))
            {
                if (p.Count < 18) continue;
                s.Sys.Add(new SysMem
                {
                    TimeMs = L(p[0]), TotalPhys = L(p[1]), AvailPhys = L(p[2]), CommitUsed = L(p[3]), CommitLimit = L(p[4]), Cache = L(p[5]), Standby = L(p[6]), Modified = L(p[7]),
                    Free = L(p[8]), PoolPaged = L(p[9]), PoolNonpaged = L(p[10]), Compressed = L(p[11]), HardFaultsPerSec = F(p[12]), PagefileUsePct = F(p[13]),
                    Processes = (int)L(p[14]), Handles = (int)L(p[15]), ForegroundPid = (int)L(p[16]), UserIdleSec = (int)L(p[17])
                });
            }
            var map = new Dictionary<int, int>();
            foreach (var p in Rows(Path.Combine(folder, "processes.csv")))
            {
                if (p.Count < 9) continue;
                var src = p;
                var inst = s.GetOrAdd(p[1], (int)L(p[2]), L(p[3]), () => new ProcInstance { Path = src[4], Description = src[5], Company = src[6], Services = src[7], SessionId = (int)L(src[8]) });
                map[(int)L(p[0])] = inst.Index;
            }
            foreach (var p in Rows(Path.Combine(folder, "samples.csv")))
            {
                if (p.Count < 9) continue;
                int idx; if (!map.TryGetValue((int)L(p[0]), out idx)) continue;
                var x = new ProcSample { Inst = idx, TimeMs = L(p[1]), Private = L(p[2]), WorkingSet = L(p[3]), Handles = (int)L(p[4]), Gdi = (int)L(p[5]), User = (int)L(p[6]), Cpu = p[7].Length == 0 ? float.NaN : F(p[7]), Flags = (byte)L(p[8]) };
                s.Samples.Add(x);
                var inst = s.Instances[idx];
                if (inst.FirstMs == 0 || x.TimeMs < inst.FirstMs) inst.FirstMs = x.TimeMs;
                if (x.TimeMs > inst.LastMs) inst.LastMs = x.TimeMs;
            }
            foreach (var p in Rows(Path.Combine(folder, "pool.csv")))
                if (p.Count >= 4) s.Pool.Add(new PoolSample { TimeMs = L(p[0]), Tag = p[1], Paged = L(p[2]), Nonpaged = L(p[3]) });
            foreach (var p in Rows(Path.Combine(folder, "startup.csv")))
                if (p.Count >= 7) s.Startup.Add(new StartupItem { Name = p[0], Command = p[1], ExePath = p[2], Source = p[3], ApprovedKey = p[4], Enabled = p[5] == "1", NeedsAdmin = p[6] == "1" });
            foreach (var p in Rows(Path.Combine(folder, "actions.csv")))
                if (p.Count >= 2) s.Actions.Add(new ActionMark { TimeMs = L(p[0]), What = p[1] });
            if (string.IsNullOrEmpty(s.Name)) s.Name = Path.GetFileName(folder.TrimEnd('\\', '/'));
            if (s.TotalPhys == 0 && s.Sys.Count > 0) s.TotalPhys = s.Sys[0].TotalPhys;
            return s;
        }

        public static void SaveAll(MemSession s, string folder)
        {
            using (var w = new MemWriter(s, folder))
            {
                for (int i = 0; i < s.Sys.Count; i++) w.WriteSys(s.Sys[i]);
                var insts = s.InstancesSnapshot();
                for (int i = 0; i < s.Samples.Count; i++) { var x = s.Samples[i]; w.WriteSample(insts[x.Inst], x); }
                for (int i = 0; i < s.Pool.Count; i++) w.WritePool(s.Pool[i]);
                w.WriteStartup(s.StartupSnapshot());
                foreach (var m in s.ActionsSnapshot()) w.WriteAction(m);
            }
        }

        private static long L(string x) { long v; return long.TryParse(x, NumberStyles.Integer, IC, out v) ? v : 0; }
        private static float F(string x) { float v; return float.TryParse(x, NumberStyles.Float, IC, out v) ? v : float.NaN; }

        private static IEnumerable<string> Lines(string path)
        {
            if (!File.Exists(path)) yield break;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                string line;
                while ((line = sr.ReadLine()) != null) yield return line;
            }
        }

        private static IEnumerable<List<string>> Rows(string path)
        {
            bool first = true;
            foreach (var line in Lines(path))
            {
                if (first) { first = false; continue; }
                yield return Split(line);
            }
        }

        public static List<string> Split(string line)
        {
            var res = new List<string>(); var sb = new StringBuilder(); bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(c); }
                else if (c == '"') q = true;
                else if (c == ',') { res.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            res.Add(sb.ToString());
            return res;
        }
    }
}
