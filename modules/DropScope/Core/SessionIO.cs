using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DropScope.Core
{
    /// <summary>
    /// Session folder layout (plain CSV so you can open it in Excel too):
    ///   session.ini   - setup: targets, adapter facts, topology
    ///   samples.csv   - one row per second: link state, speed, throughput, errors, CPU, then RTT per target (-1 = lost)
    ///   dns.csv       - DNS probe results
    ///   events.csv    - relevant Windows event log entries (live + past 30 days)
    ///   procs.csv     - busiest processes captured at the start of incidents
    ///   markers.csv   - your "Mark a drop" presses
    /// </summary>
    public sealed class SessionWriter : IDisposable
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        private readonly object _lock = new object();
        private StreamWriter _samples, _dns, _events, _procs, _markers;
        public string Folder { get; private set; }
        private DateTime _lastFlush = DateTime.UtcNow;

        public SessionWriter(SessionData s, string folder)
        {
            Folder = folder;
            Directory.CreateDirectory(folder);
            SessionIO.WriteIni(s, Path.Combine(folder, "session.ini"));
            _samples = Open("samples.csv", "time_ms,link,link_mbps,rx_mbps,tx_mbps,in_err,in_disc,out_err,out_disc,cpu," + string.Join(",", s.Targets.Select(t => "rtt_" + t.Id)));
            _dns = Open("dns.csv", "time_ms,system_ms,public_ms");
            _events = Open("events.csv", "time_ms,historical,log,provider,id,level,kind,speed_mbps,message");
            _procs = Open("procs.csv", "time_ms,reason,top");
            _markers = Open("markers.csv", "time_ms,note");
        }

        private StreamWriter Open(string name, string header)
        {
            string p = Path.Combine(Folder, name);
            bool exists = File.Exists(p);
            var w = new StreamWriter(new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
            if (!exists) w.WriteLine(header);
            return w;
        }

        public void WriteTick(long timeMs, float[] rtt, SysSample x)
        {
            var sb = new StringBuilder(128);
            sb.Append(timeMs).Append(',').Append(x.Link == SysSample.Unknown ? "" : x.Link.ToString(IC)).Append(',');
            F(sb, x.LinkMbps); sb.Append(','); F(sb, x.RxMbps); sb.Append(','); F(sb, x.TxMbps); sb.Append(',');
            sb.Append(x.InErrors).Append(',').Append(x.InDiscards).Append(',').Append(x.OutErrors).Append(',').Append(x.OutDiscards).Append(',');
            F(sb, x.Cpu);
            foreach (var v in rtt) { sb.Append(','); F(sb, v); }
            lock (_lock) { _samples.WriteLine(sb.ToString()); MaybeFlush(); }
        }

        public void WriteDns(DnsSample d)
        {
            var sb = new StringBuilder();
            sb.Append(d.TimeMs).Append(','); F(sb, d.SystemMs); sb.Append(','); F(sb, d.PublicMs);
            lock (_lock) _dns.WriteLine(sb.ToString());
        }

        public void WriteEvent(EventEntry e)
        {
            string line = string.Join(",", e.TimeMs.ToString(IC), e.Historical ? "1" : "0", Q(e.Log), Q(e.Provider), e.Id.ToString(IC), e.Level.ToString(IC),
                e.Kind.ToString(), e.SpeedMbps.ToString("0.#", IC), Q(e.Message));
            lock (_lock) _events.WriteLine(line);
        }

        public void WriteProc(ProcSnapshot p)
        {
            string top = string.Join(";", p.Top.Select(kv => kv.Key.Replace(";", "_").Replace(":", "_") + ":" + kv.Value.ToString("0.#", IC)));
            lock (_lock) { _procs.WriteLine(p.TimeMs.ToString(IC) + "," + Q(p.Reason) + "," + Q(top)); _procs.Flush(); }
        }

        public void WriteMarker(Marker m)
        {
            lock (_lock) { _markers.WriteLine(m.TimeMs.ToString(IC) + "," + Q(m.Note)); _markers.Flush(); }
        }

        public void Flush()
        {
            lock (_lock) { _samples.Flush(); _dns.Flush(); _events.Flush(); _procs.Flush(); _markers.Flush(); _lastFlush = DateTime.UtcNow; }
        }

        private void MaybeFlush()
        {
            if ((DateTime.UtcNow - _lastFlush).TotalSeconds >= 5) { _samples.Flush(); _dns.Flush(); _events.Flush(); _lastFlush = DateTime.UtcNow; }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                foreach (var w in new[] { _samples, _dns, _events, _procs, _markers }) { try { w?.Flush(); w?.Dispose(); } catch { } }
                _samples = _dns = _events = _procs = _markers = null;
            }
        }

        private static void F(StringBuilder sb, float v)
        {
            if (float.IsNaN(v)) return;
            sb.Append(v.ToString(v == Math.Floor(v) ? "0" : "0.##", IC));
        }

        internal static string Q(string s)
        {
            s = (s ?? "").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }

    public static class SessionIO
    {
        private static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        public const string FormatVersion = "1";

        public static string DefaultRoot()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(docs)) docs = Path.GetTempPath();
            return Path.Combine(docs, "DropScope", "Sessions");
        }

        public static string NewFolderName(DateTime local) { return local.ToString("yyyy-MM-dd_HHmmss", IC); }

        public static void WriteIni(SessionData s, string path)
        {
            var sb = new StringBuilder();
            Action<string, string> kv = (k, v) => sb.Append(k).Append('=').Append((v ?? "").Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
            kv("format", FormatVersion);
            kv("app_version", s.AppVersion);
            kv("name", s.Name);
            kv("start_ms", s.StartMs.ToString(IC));
            kv("utc_offset_min", s.UtcOffsetMinutes.ToString(IC));
            kv("interval_ms", s.IntervalMs.ToString(IC));
            kv("timeout_ms", s.TimeoutMs.ToString(IC));
            kv("connection", s.Topology.Connection.ToString());
            kv("backhaul", s.Topology.Backhaul.ToString());
            kv("isp", s.Topology.Isp.ToString());
            kv("dns_server", s.SystemDnsServer);
            kv("history_scanned", s.HistoryScanned ? "1" : "0");
            kv("known_software", string.Join(";", s.KnownSoftware));
            var n = s.Nic;
            kv("nic.id", n.Id); kv("nic.name", n.Name); kv("nic.description", n.Description); kv("nic.mac", n.Mac);
            kv("nic.driver_provider", n.DriverProvider); kv("nic.driver_version", n.DriverVersion); kv("nic.driver_date", n.DriverDate);
            kv("nic.service", n.ServiceName); kv("nic.start_speed", n.StartSpeedMbps.ToString("0.#", IC)); kv("nic.wireless", n.IsWireless ? "1" : "0");
            kv("nic.eee", n.EeeEnabled.HasValue ? (n.EeeEnabled.Value ? "1" : "0") : "");
            kv("nic.eeeavail", n.EeeAvailable.HasValue ? (n.EeeAvailable.Value ? "1" : "0") : "");
            kv("nic.pm", n.PowerSavingAllowed.HasValue ? (n.PowerSavingAllowed.Value ? "1" : "0") : "");
            kv("nic.speed_duplex", n.SpeedDuplexSetting);
            foreach (var a in n.AdvancedSettings) kv("nic.adv." + a.Key, a.Value);
            for (int i = 0; i < s.Targets.Count; i++)
            {
                var t = s.Targets[i];
                kv("target." + i, string.Join("|", t.Id, t.Role.ToString(), t.Label.Replace("|", "/"), t.Address, t.Enabled ? "1" : "0", t.Mac ?? ""));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static SessionData Load(string folder)
        {
            var s = new SessionData { FolderPath = folder };
            string ini = Path.Combine(folder, "session.ini");
            if (!File.Exists(ini)) throw new FileNotFoundException("Not a DropScope session folder (session.ini missing).", ini);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var targets = new SortedDictionary<int, TargetInfo>();
            foreach (var raw in ReadLinesShared(ini))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim(), v = raw.Substring(eq + 1);
                if (k.StartsWith("target.", StringComparison.OrdinalIgnoreCase))
                {
                    int idx; if (!int.TryParse(k.Substring(7), NumberStyles.Integer, IC, out idx)) continue;
                    var p = v.Split('|');
                    if (p.Length < 4) continue;
                    TargetRole role; Enum.TryParse(p[1], out role);
                    targets[idx] = new TargetInfo(p[0], role, p[2], p[3]) { Enabled = p.Length < 5 || p[4] != "0", Mac = p.Length > 5 ? p[5] : "" };
                }
                else if (k.StartsWith("nic.adv.", StringComparison.OrdinalIgnoreCase)) s.Nic.AdvancedSettings[k.Substring(8)] = v;
                else map[k] = v;
            }
            Func<string, string> g = key => map.ContainsKey(key) ? map[key] : "";
            s.AppVersion = g("app_version");
            s.Name = g("name");
            long l; int i32; double d;
            if (long.TryParse(g("start_ms"), NumberStyles.Integer, IC, out l)) s.StartMs = l;
            if (int.TryParse(g("utc_offset_min"), NumberStyles.Integer, IC, out i32)) s.UtcOffsetMinutes = i32;
            if (int.TryParse(g("interval_ms"), NumberStyles.Integer, IC, out i32)) s.IntervalMs = i32;
            if (int.TryParse(g("timeout_ms"), NumberStyles.Integer, IC, out i32)) s.TimeoutMs = i32;
            ConnectionType ct; if (Enum.TryParse(g("connection"), out ct)) s.Topology.Connection = ct;
            BackhaulType bt; if (Enum.TryParse(g("backhaul"), out bt)) s.Topology.Backhaul = bt;
            IspType it; if (Enum.TryParse(g("isp"), out it)) s.Topology.Isp = it;
            s.SystemDnsServer = g("dns_server");
            s.HistoryScanned = g("history_scanned") == "1";
            s.KnownSoftware = g("known_software").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var n = s.Nic;
            n.Id = g("nic.id"); n.Name = g("nic.name"); n.Description = g("nic.description"); n.Mac = g("nic.mac");
            n.DriverProvider = g("nic.driver_provider"); n.DriverVersion = g("nic.driver_version"); n.DriverDate = g("nic.driver_date");
            n.ServiceName = g("nic.service");
            if (double.TryParse(g("nic.start_speed"), NumberStyles.Float, IC, out d)) n.StartSpeedMbps = d;
            n.IsWireless = g("nic.wireless") == "1";
            n.EeeEnabled = g("nic.eee") == "" ? (bool?)null : g("nic.eee") == "1";
            n.EeeAvailable = g("nic.eeeavail") == "" ? (bool?)null : g("nic.eeeavail") == "1";
            n.PowerSavingAllowed = g("nic.pm") == "" ? (bool?)null : g("nic.pm") == "1";
            n.SpeedDuplexSetting = g("nic.speed_duplex");
            s.Targets = targets.Values.ToList();
            if (string.IsNullOrEmpty(s.Name)) s.Name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            LoadSamples(s, Path.Combine(folder, "samples.csv"));
            LoadDns(s, Path.Combine(folder, "dns.csv"));
            LoadEvents(s, Path.Combine(folder, "events.csv"));
            LoadProcs(s, Path.Combine(folder, "procs.csv"));
            LoadMarkers(s, Path.Combine(folder, "markers.csv"));
            if (s.StartMs == 0 && s.TickCount > 0) s.StartMs = s.TimeMs[0];
            return s;
        }

        private static IEnumerable<string> ReadLinesShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                string line;
                while ((line = sr.ReadLine()) != null) yield return line;
            }
        }

        private static float PF(string x)
        {
            if (string.IsNullOrEmpty(x)) return float.NaN;
            float f; return float.TryParse(x, NumberStyles.Float, IC, out f) ? f : float.NaN;
        }

        private static int PI(string x) { int v; return int.TryParse(x, NumberStyles.Integer, IC, out v) ? v : 0; }

        private static void LoadSamples(SessionData s, string path)
        {
            if (!File.Exists(path)) return;
            int[] map = null; // csv column -> target index
            int K = s.Targets.Count;
            long lastT = long.MinValue;
            foreach (var line in ReadLinesShared(path))
            {
                if (map == null)
                {
                    var hdr = line.Split(',');
                    map = new int[hdr.Length];
                    for (int c = 0; c < hdr.Length; c++)
                    {
                        map[c] = -1;
                        if (hdr[c].StartsWith("rtt_", StringComparison.Ordinal))
                        {
                            string id = hdr[c].Substring(4);
                            map[c] = s.Targets.FindIndex(t => t.Id == id);
                        }
                    }
                    continue;
                }
                var p = line.Split(',');
                if (p.Length < 10) continue; // partial last line
                long t;
                if (!long.TryParse(p[0], NumberStyles.Integer, IC, out t) || t <= lastT) continue;
                var x = new SysSample
                {
                    Link = p[1].Length == 0 ? SysSample.Unknown : (byte)PI(p[1]),
                    LinkMbps = PF(p[2]), RxMbps = PF(p[3]), TxMbps = PF(p[4]),
                    InErrors = PI(p[5]), InDiscards = PI(p[6]), OutErrors = PI(p[7]), OutDiscards = PI(p[8]), Cpu = PF(p[9])
                };
                var rtt = new float[K];
                for (int k = 0; k < K; k++) rtt[k] = float.NaN;
                for (int c = 10; c < p.Length && c < map.Length; c++) if (map[c] >= 0) rtt[map[c]] = PF(p[c]);
                s.AddTick(t, rtt, x);
                lastT = t;
            }
        }

        private static void LoadDns(SessionData s, string path)
        {
            if (!File.Exists(path)) return;
            bool first = true;
            foreach (var line in ReadLinesShared(path))
            {
                if (first) { first = false; continue; }
                var p = line.Split(',');
                if (p.Length < 3) continue;
                long t; if (!long.TryParse(p[0], NumberStyles.Integer, IC, out t)) continue;
                s.Dns.Add(new DnsSample { TimeMs = t, SystemMs = PF(p[1]), PublicMs = PF(p[2]) });
            }
        }

        private static void LoadEvents(SessionData s, string path)
        {
            if (!File.Exists(path)) return;
            bool first = true;
            foreach (var line in ReadLinesShared(path))
            {
                if (first) { first = false; continue; }
                var p = SplitCsv(line);
                if (p.Count < 9) continue;
                long t; if (!long.TryParse(p[0], NumberStyles.Integer, IC, out t)) continue;
                EventKind k; Enum.TryParse(p[6], out k);
                double sp; double.TryParse(p[7], NumberStyles.Float, IC, out sp);
                s.Events.Add(new EventEntry
                {
                    TimeMs = t, Historical = p[1] == "1", Log = p[2], Provider = p[3], Id = PI(p[4]), Level = PI(p[5]), Kind = k, SpeedMbps = sp,
                    Message = p[8].Replace("\\n", "\n")
                });
            }
            s.Events.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        }

        private static void LoadProcs(SessionData s, string path)
        {
            if (!File.Exists(path)) return;
            bool first = true;
            foreach (var line in ReadLinesShared(path))
            {
                if (first) { first = false; continue; }
                var p = SplitCsv(line);
                if (p.Count < 3) continue;
                long t; if (!long.TryParse(p[0], NumberStyles.Integer, IC, out t)) continue;
                var ps = new ProcSnapshot { TimeMs = t, Reason = p[1] };
                foreach (var item in p[2].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int c = item.LastIndexOf(':');
                    if (c <= 0) continue;
                    ps.Top.Add(new KeyValuePair<string, float>(item.Substring(0, c), PF(item.Substring(c + 1))));
                }
                s.Procs.Add(ps);
            }
        }

        private static void LoadMarkers(SessionData s, string path)
        {
            if (!File.Exists(path)) return;
            bool first = true;
            foreach (var line in ReadLinesShared(path))
            {
                if (first) { first = false; continue; }
                var p = SplitCsv(line);
                if (p.Count < 1) continue;
                long t; if (!long.TryParse(p[0], NumberStyles.Integer, IC, out t)) continue;
                s.Markers.Add(new Marker { TimeMs = t, Note = p.Count > 1 ? p[1] : "" });
            }
        }

        public static List<string> SplitCsv(string line)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (q)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else q = false;
                    }
                    else sb.Append(c);
                }
                else if (c == '"') q = true;
                else if (c == ',') { res.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            res.Add(sb.ToString());
            return res;
        }

        /// <summary>Writes a full in-memory session (e.g. an example) to a folder.</summary>
        public static void SaveAll(SessionData s, string folder)
        {
            using (var w = new SessionWriter(s, folder))
            {
                int n = s.TickCount;
                for (int i = 0; i < n; i++) w.WriteTick(s.TimeMs[i], s.Rtt[i], s.Sys[i]);
                for (int i = 0; i < s.Dns.Count; i++) w.WriteDns(s.Dns[i]);
                foreach (var e in s.EventsSnapshot()) w.WriteEvent(e);
                foreach (var p in s.ProcsSnapshot()) w.WriteProc(p);
                foreach (var m in s.MarkersSnapshot()) w.WriteMarker(m);
            }
        }
    }
}
