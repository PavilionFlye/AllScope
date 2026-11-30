using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MemScope.Core;

namespace MemScope.Platform
{
    /// <summary>
    /// Samples system memory and per-process memory every 15 s, kernel pool tags every 5 min.
    /// Read-only: it only queries (no process memory is read, nothing is injected).
    /// </summary>
    public sealed class MemMonitor : IDisposable
    {
        public const long TrackPrivate = 20L << 20, TrackWs = 50L << 20;
        public const int TrackHandles = 3000, TrackGdi = 1500;
        public const long PoolRecordMin = 4L << 20;

        public MemSession Session { get; private set; }
        public MemWriter Writer { get; private set; }
        public bool Running { get; private set; }
        public bool PoolTagsAvailable { get; private set; }
        public event Action Sampled;

        private Timer _timer;
        private int _busy;
        private long _ticks;
        private readonly Dictionary<int, Known> _known = new Dictionary<int, Known>();
        private readonly HashSet<string> _poolRecorded = new HashSet<string>();
        private readonly Dictionary<string, Tuple<string, string>> _verCache = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<int, List<string>> _services = new Dictionary<int, List<string>>();
        private DateTime _servicesAt = DateTime.MinValue;
        private IntPtr _pdh = IntPtr.Zero;
        private IntPtr _cStandbyCore, _cStandbyNormal, _cStandbyReserve, _cModified, _cFree, _cPagesIn, _cPagefile;
        private long _lastSampleMs;
        private readonly int _cpus = Math.Max(1, Environment.ProcessorCount);
        private volatile bool _driverScanRunning;
        private readonly int _selfPid = Process.GetCurrentProcess().Id;

        private sealed class Known
        {
            public string Name;
            public long CreateMs;
            public bool Tracked;
            public long LastCpu100ns = -1;
            public ProcInstance Inst;
        }

        public static bool IsMono { get { return Type.GetType("Mono.Runtime") != null; } }

        public MemMonitor(MemSession session, string folder)
        {
            Session = session;
            Writer = new MemWriter(session, folder);
            Writer.MarkWritten(session.InstancesSnapshot().Select(i => i.Index));
            Session.FolderPath = folder;
        }

        public static MemSession NewSession()
        {
            var s = new MemSession
            {
                StartMs = TimeUtil.NowMs(),
                UtcOffsetMinutes = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes,
                IntervalMs = 15000,
                Machine = Environment.MachineName
            };
            s.Name = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            MemNative.PERFORMANCE_INFORMATION pi;
            if (!IsMono && MemNative.GetPerformanceInfo(out pi, System.Runtime.InteropServices.Marshal.SizeOf(typeof(MemNative.PERFORMANCE_INFORMATION))))
                s.TotalPhys = (long)pi.PhysicalTotal.ToUInt64() * (long)pi.PageSize.ToUInt64();
            return s;
        }

        public void Start()
        {
            if (Running) return;
            Running = true;
            if (!IsMono) OpenPdh();
            RefreshStartup();
            _timer = new Timer(_ => Tick(), null, 500, Session.IntervalMs);
        }

        public void Stop()
        {
            Running = false;
            var t = _timer; _timer = null;
            if (t != null) { using (var done = new ManualResetEvent(false)) { t.Dispose(done); done.WaitOne(5000); } }
            if (_pdh != IntPtr.Zero) { MemNative.PdhCloseQuery(_pdh); _pdh = IntPtr.Zero; }
        }

        public void Dispose() { Stop(); Writer?.Dispose(); }

        /// <summary>Takes a sample right away (used by AllScope's Refresh), then carries on every 15 s.</summary>
        public void SampleNow()
        {
            try { _timer?.Change(0, Session.IntervalMs); } catch (ObjectDisposedException) { }
        }

        public void MarkAction(string what)
        {
            var m = new ActionMark { TimeMs = TimeUtil.NowMs(), What = what };
            lock (Session.Sync) Session.Actions.Add(m);
            try { Writer.WriteAction(m); } catch { }
        }

        public void RefreshStartup()
        {
            var items = StartupScanner.Scan();
            lock (Session.Sync) { Session.Startup.Clear(); Session.Startup.AddRange(items); }
            try { Writer.WriteStartup(items); } catch { }
        }

        // ------------------------------------------------------------------ sampling
        private void OpenPdh()
        {
            try
            {
                if (MemNative.PdhOpenQuery(null, IntPtr.Zero, out _pdh) != 0) { _pdh = IntPtr.Zero; return; }
                Func<string, IntPtr> add = path => { IntPtr c; return MemNative.PdhAddEnglishCounter(_pdh, path, IntPtr.Zero, out c) == 0 ? c : IntPtr.Zero; };
                _cStandbyCore = add(@"\Memory\Standby Cache Core Bytes");
                _cStandbyNormal = add(@"\Memory\Standby Cache Normal Priority Bytes");
                _cStandbyReserve = add(@"\Memory\Standby Cache Reserve Bytes");
                _cModified = add(@"\Memory\Modified Page List Bytes");
                _cFree = add(@"\Memory\Free & Zero Page List Bytes");
                _cPagesIn = add(@"\Memory\Pages Input/sec");
                _cPagefile = add(@"\Paging File(_Total)\% Usage");
                MemNative.PdhCollectQueryData(_pdh);
            }
            catch { _pdh = IntPtr.Zero; }
        }

        private double Pdh(IntPtr c)
        {
            if (c == IntPtr.Zero) return -1;
            MemNative.PDH_FMT_COUNTERVALUE v;
            if (MemNative.PdhGetFormattedCounterValue(c, MemNative.PDH_FMT_DOUBLE, IntPtr.Zero, out v) != 0) return -1;
            return v.doubleValue;
        }

        private void Tick()
        {
            if (!Running || Interlocked.Exchange(ref _busy, 1) == 1) return;
            try
            {
                if (IsMono) return;
                long now = TimeUtil.NowMs();
                double dtSec = _lastSampleMs > 0 ? (now - _lastSampleMs) / 1000.0 : 0;
                _lastSampleMs = now;
                _ticks++;

                var sys = SampleSystem(now);
                SampleProcesses(now, dtSec, ref sys);
                Session.Sys.Add(sys);
                Writer.WriteSys(sys);

                if (_ticks == 1 || _ticks % 20 == 0) SamplePool(now);       // every 5 min
                if (_ticks % 240 == 0) RefreshStartup();                    // hourly
            }
            catch { }
            finally { Interlocked.Exchange(ref _busy, 0); }
            try { Sampled?.Invoke(); } catch { }
        }

        private SysMem SampleSystem(long now)
        {
            var x = new SysMem { TimeMs = now, Standby = -1, Modified = -1, Free = -1, Compressed = -1, HardFaultsPerSec = float.NaN, PagefileUsePct = float.NaN };
            MemNative.PERFORMANCE_INFORMATION pi;
            if (MemNative.GetPerformanceInfo(out pi, System.Runtime.InteropServices.Marshal.SizeOf(typeof(MemNative.PERFORMANCE_INFORMATION))))
            {
                long pg = (long)pi.PageSize.ToUInt64();
                x.TotalPhys = (long)pi.PhysicalTotal.ToUInt64() * pg;
                x.AvailPhys = (long)pi.PhysicalAvailable.ToUInt64() * pg;
                x.CommitUsed = (long)pi.CommitTotal.ToUInt64() * pg;
                x.CommitLimit = (long)pi.CommitLimit.ToUInt64() * pg;
                x.Cache = (long)pi.SystemCache.ToUInt64() * pg;
                x.PoolPaged = (long)pi.KernelPaged.ToUInt64() * pg;
                x.PoolNonpaged = (long)pi.KernelNonpaged.ToUInt64() * pg;
                x.Handles = (int)pi.HandleCount;
                x.Processes = (int)pi.ProcessCount;
            }
            if (_pdh != IntPtr.Zero && MemNative.PdhCollectQueryData(_pdh) == 0)
            {
                double a = Pdh(_cStandbyCore), b = Pdh(_cStandbyNormal), c = Pdh(_cStandbyReserve);
                if (a >= 0 && b >= 0 && c >= 0) x.Standby = (long)(a + b + c);
                double m = Pdh(_cModified); if (m >= 0) x.Modified = (long)m;
                double f = Pdh(_cFree); if (f >= 0) x.Free = (long)f;
                double pin = Pdh(_cPagesIn); if (pin >= 0) x.HardFaultsPerSec = (float)pin;
                double pf = Pdh(_cPagefile); if (pf >= 0) x.PagefileUsePct = (float)pf;
            }
            x.UserIdleSec = MemNative.UserIdleSeconds();
            return x;
        }

        private void SampleProcesses(long now, double dtSec, ref SysMem sys)
        {
            Process[] procs;
            try { procs = Process.GetProcesses(); } catch { return; }
            var names = new Dictionary<int, string>();
            foreach (var p in procs) { try { names[p.Id] = p.ProcessName; } catch { } }

            int fg = MemNative.ForegroundAppPid(pid => { string n; return names.TryGetValue(pid, out n) ? n : ""; });
            bool active = sys.UserIdleSec < 300;
            sys.ForegroundPid = fg;
            HashSet<int> windows;
            try { windows = MemNative.VisibleWindowPids(); } catch { windows = new HashSet<int>(); }

            var seen = new HashSet<int>();
            bool servicesFresh = false;
            foreach (var p in procs)
            {
                try
                {
                    int pid = p.Id;
                    if (pid == 0 || pid == 4 || pid == _selfPid) continue;   // MemScope doesn't judge itself
                    string name = p.ProcessName;
                    seen.Add(pid);
                    if (name == "Memory Compression") { try { sys.Compressed = p.WorkingSet64; } catch { } continue; }

                    long priv = 0, ws = 0; int handles = 0;
                    try { priv = p.PrivateMemorySize64; ws = p.WorkingSet64; handles = p.HandleCount; } catch { }

                    Known k;
                    if (!_known.TryGetValue(pid, out k) || k.Name != name) { k = new Known { Name = name, CreateMs = -1 }; _known[pid] = k; }

                    int gdi = -1, user = -1; float cpu = float.NaN; string path = null;
                    IntPtr h = MemNative.OpenProcess(MemNative.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    if (h != IntPtr.Zero)
                    {
                        try
                        {
                            long cr, ex, kt, ut;
                            if (MemNative.GetProcessTimes(h, out cr, out ex, out kt, out ut))
                            {
                                if (k.CreateMs < 0 && cr > 0) k.CreateMs = TimeUtil.ToMs(DateTime.FromFileTimeUtc(cr));
                                long total = kt + ut;
                                if (k.LastCpu100ns >= 0 && dtSec > 1) cpu = (float)(100.0 * (total - k.LastCpu100ns) / 1e7 / dtSec / _cpus);
                                k.LastCpu100ns = total;
                            }
                            gdi = (int)MemNative.GetGuiResources(h, 0);
                            user = (int)MemNative.GetGuiResources(h, 1);
                            if (k.Inst == null && (k.Tracked || priv >= TrackPrivate || ws >= TrackWs || handles >= TrackHandles || gdi >= TrackGdi))
                            {
                                var sb = new System.Text.StringBuilder(1024); int len = sb.Capacity;
                                if (MemNative.QueryFullProcessImageName(h, 0, sb, ref len)) path = sb.ToString();
                            }
                        }
                        finally { MemNative.CloseHandle(h); }
                    }
                    if (k.CreateMs < 0)
                    {
                        // protected process (can't be opened): reuse what a continued session already knows, else "first seen"
                        var prev = Session.InstancesSnapshot().LastOrDefault(i => i.Pid == pid && i.Name == name);
                        k.CreateMs = prev != null ? prev.CreateMs : now;
                    }

                    if (!k.Tracked && (priv >= TrackPrivate || ws >= TrackWs || handles >= TrackHandles || gdi >= TrackGdi)) k.Tracked = true;
                    if (!k.Tracked) continue;

                    if (k.Inst == null)
                    {
                        if (!servicesFresh && (name.Equals("svchost", StringComparison.OrdinalIgnoreCase) || !_services.ContainsKey(pid)) && (DateTime.UtcNow - _servicesAt).TotalSeconds > 20)
                        {
                            _services = MemNative.ServicesByPid(); _servicesAt = DateTime.UtcNow; servicesFresh = true;
                        }
                        int session = 0; try { session = p.SessionId; } catch { }
                        string pth = path ?? "";
                        List<string> svc;
                        string svcs = _services.TryGetValue(pid, out svc) ? string.Join(", ", svc) : "";
                        var ver = Version(pth);
                        k.Inst = Session.GetOrAdd(name, pid, k.CreateMs, () => new ProcInstance { Path = pth, Description = ver.Item1, Company = ver.Item2, Services = svcs, SessionId = session, FirstMs = now });
                    }
                    k.Inst.LastMs = now;
                    byte flags = 0;
                    if (pid == fg && active) flags |= 1;
                    if (windows.Contains(pid)) flags |= 2;
                    var smp = new ProcSample { Inst = k.Inst.Index, TimeMs = now, Private = priv, WorkingSet = ws, Handles = handles, Gdi = gdi, User = user, Cpu = cpu, Flags = flags };
                    Session.Samples.Add(smp);
                    Writer.WriteSample(k.Inst, smp);
                }
                catch { }
                finally { p.Dispose(); }
            }
            foreach (var gone in _known.Keys.Where(pid => !seen.Contains(pid)).ToList()) _known.Remove(gone);
        }

        private Tuple<string, string> Version(string path)
        {
            if (string.IsNullOrEmpty(path)) return Tuple.Create("", "");
            Tuple<string, string> v;
            if (_verCache.TryGetValue(path, out v)) return v;
            try
            {
                var fi = FileVersionInfo.GetVersionInfo(path);
                v = Tuple.Create((fi.FileDescription ?? "").Trim(), (fi.CompanyName ?? "").Trim());
            }
            catch { v = Tuple.Create("", ""); }
            _verCache[path] = v;
            return v;
        }

        private void SamplePool(long now)
        {
            var tags = MemNative.PoolTags();
            if (tags == null) { PoolTagsAvailable = false; return; }
            PoolTagsAvailable = true;
            foreach (var t in tags)
            {
                string tag = t.Item1;
                long total = t.Item2 + t.Item3;
                if (total < PoolRecordMin && !_poolRecorded.Contains(tag)) continue;
                _poolRecorded.Add(tag);
                var ps = new PoolSample { TimeMs = now, Tag = tag, Paged = t.Item2, Nonpaged = t.Item3 };
                Session.Pool.Add(ps);
                Writer.WritePool(ps);
            }
        }

        // ------------------------------------------------------------------ pool tag -> driver lookup
        /// <summary>Looks up which driver files contain these pool tags (the same idea as "findstr /m /l TAG *.sys"). Runs in the background.</summary>
        public void ResolveDriversAsync(IEnumerable<string> tags, Action done)
        {
            var want = tags.Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();
            lock (Session.Sync) want = want.Where(t => !Session.PoolTagDrivers.ContainsKey(t)).ToList();
            if (want.Count == 0 || _driverScanRunning) { done?.Invoke(); return; }
            _driverScanRunning = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var found = DriverLookup.FindDrivers(want);
                    lock (Session.Sync) foreach (var kv in found) Session.PoolTagDrivers[kv.Key] = kv.Value;
                    try { MemIO.WriteIni(Session, Path.Combine(Session.FolderPath, "session.ini")); } catch { }
                }
                catch { }
                finally { _driverScanRunning = false; done?.Invoke(); }
            });
        }
    }

    public static class DriverLookup
    {
        /// <summary>tag -> "file.sys (Description, Company); ..." or "Windows (built-in)" / "not found in drivers folder".</summary>
        public static Dictionary<string, string> FindDrivers(List<string> tags)
        {
            var res = new Dictionary<string, string>();
            var hits = tags.ToDictionary(t => t, t => new List<string>());
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "drivers");
            var pats = tags.Select(t => System.Text.Encoding.ASCII.GetBytes(t.PadRight(4).Substring(0, 4))).ToList();
            string[] files;
            try { files = Directory.GetFiles(dir, "*.sys"); } catch { files = new string[0]; }
            foreach (var f in files)
            {
                byte[] data;
                try { var fi = new FileInfo(f); if (fi.Length > 64L << 20) continue; data = File.ReadAllBytes(f); } catch { continue; }
                for (int i = 0; i < tags.Count; i++)
                    if (Contains(data, pats[i])) hits[tags[i]].Add(f);
            }
            foreach (var t in tags)
            {
                var l = hits[t];
                if (l.Count == 0) { res[t] = "not found in the drivers folder (may be Windows itself or a driver stored elsewhere)"; continue; }
                var parts = new List<string>();
                foreach (var f in l.Take(4))
                {
                    string desc = "";
                    try { var v = FileVersionInfo.GetVersionInfo(f); desc = string.Join(", ", new[] { v.FileDescription, v.CompanyName }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim())); } catch { }
                    parts.Add(Path.GetFileName(f) + (desc.Length > 0 ? " (" + desc + ")" : ""));
                }
                if (l.Count > 4) parts.Add("+" + (l.Count - 4) + " more");
                res[t] = string.Join("; ", parts);
            }
            return res;
        }

        private static bool Contains(byte[] data, byte[] pat)
        {
            byte b0 = pat[0];
            for (int i = 0; i <= data.Length - 4; i++)
                if (data[i] == b0 && data[i + 1] == pat[1] && data[i + 2] == pat[2] && data[i + 3] == pat[3]) return true;
            return false;
        }
    }
}
