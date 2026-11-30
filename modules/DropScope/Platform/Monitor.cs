using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using DropScope.Core;

namespace DropScope.Platform
{
    /// <summary>
    /// Records one probe round per interval: ping every target in parallel, sample the adapter (link, speed,
    /// throughput, error counters) and CPU, probe DNS every 5th round, poll the Windows event logs every 30 s,
    /// and grab the busiest processes when a problem starts. Everything goes to memory and to CSV files.
    /// </summary>
    public sealed class ProbeMonitor : IDisposable
    {
        public SessionData Session { get; private set; }
        public string Folder { get; private set; }
        public bool Running { get; private set; }
        public event Action Ticked;
        public event Action<string> StatusChanged;
        public string LiveStatus { get; private set; }
        public long LastProblemMs { get; private set; }

        private readonly AppSettings _cfg;
        private readonly string _nicId;
        private SessionWriter _writer;
        private Thread _loop;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private IPAddress[] _addrs;
        private IPAddress _dnsSys, _dnsPub = IPAddress.Parse("1.1.1.1");
        private readonly byte[] _payload = new byte[32];
        private readonly ConcurrentDictionary<long, Round> _pending = new ConcurrentDictionary<long, Round>();
        private readonly ConcurrentDictionary<long, long> _started = new ConcurrentDictionary<long, long>();
        private long _nextWrite;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Timer _eventTimer;
        private DateTime _lastEventQueryUtc;
        private readonly HashSet<string> _seenEvents = new HashSet<string>();
        private int _eventPollBusy;
        private CancellationTokenSource _cts = new CancellationTokenSource();

        // adapter counters
        private bool _havePrev;
        private long _pRx, _pTx, _pInErr, _pInDisc, _pOutErr, _pOutDisc;
        private double _pAt;

        // live detection (only used to decide when to snapshot processes)
        private Queue<float>[] _recent;
        private float[] _liveMedian;
        private long _lastProcSnap;
        private int _roundsSinceMedian;

        // quiet hops: an inner hop that stops answering while hops past it still do (ignoring pings, or its address changed)
        private int[] _lostRun, _okRun, _rank;
        private bool[] _silent;
        private long[] _silentSince, _lastArp, _lastSeek;
        private string[] _quietWhy;
        private int _seeking;
        private long _lastSweep;
        /// <summary>A hop went quiet (true) or started answering again (false). Raised on the probe thread.</summary>
        public event Action<int, bool> SilenceChanged;
        /// <summary>A hop was found at a new address by its hardware address (index, old IP, new IP). Raised on a worker thread.</summary>
        public event Action<int, string, string> TargetMoved;
        /// <summary>A hop's hardware address was learned or changed (index, MAC). Raised on a worker thread.</summary>
        public event Action<int, string> MacLearned;

        private sealed class Round
        {
            public long Seq, TimeMs;
            public SysSample Sys;
            public float[] Rtt;
            public bool HasDns;
            public float DnsSys = float.NaN, DnsPub = float.NaN;
        }

        public ProbeMonitor(AppSettings cfg, string nicId)
        {
            _cfg = cfg;
            _nicId = nicId;
            LiveStatus = "Starting...";
        }

        public long IssuedRounds { get { return Interlocked.Read(ref _issued); } }

        /// <summary>
        /// Whether a saved session can be carried on: recorded recently, with the same adapter and the same targets
        /// in the same order (the samples file has one column per target). Gaps while AllScope was closed are fine:
        /// the analysis already treats them like sleep.
        /// </summary>
        public static bool CanContinue(SessionData s, AppSettings cfg, string nicId, double maxGapHours, double maxAgeDays, out string why)
        {
            why = null;
            if (s == null || s.TickCount == 0) { why = "nothing recorded"; return false; }
            long now = TimeUtil.NowMs();
            if (now - s.TimeMs[s.TickCount - 1] > maxGapHours * 3600000) { why = "last recorded too long ago"; return false; }
            if (now - s.StartMs > maxAgeDays * 86400000) { why = "session is getting long"; return false; }
            if (!string.IsNullOrEmpty(nicId) && !string.IsNullOrEmpty(s.Nic.Id) && !string.Equals(s.Nic.Id, nicId, StringComparison.OrdinalIgnoreCase)) { why = "different network adapter"; return false; }
            var want = cfg.Targets.Where(t => t.Enabled).ToList();
            if (want.Count != s.Targets.Count) { why = "targets changed"; return false; }
            for (int i = 0; i < want.Count; i++)
                if (want[i].Id != s.Targets[i].Id || !string.Equals(want[i].Address, s.Targets[i].Address, StringComparison.OrdinalIgnoreCase)) { why = "targets changed"; return false; }
            if (s.IntervalMs != cfg.IntervalMs) { why = "interval changed"; return false; }
            return true;
        }

        public void Start(string appVersion) { Start(appVersion, null); }

        /// <summary>Starts recording; with <paramref name="resume"/>, carries on that session (same folder, files appended).</summary>
        public void Start(string appVersion, SessionData resume)
        {
            // Probes for unreachable targets wait out their timeout; make sure the pool never makes new rounds queue behind them.
            int w, io;
            ThreadPool.GetMinThreads(out w, out io);
            ThreadPool.SetMinThreads(Math.Max(w, 64), Math.Max(io, 64));
            var ni = NetDiscovery.FindById(_nicId);
            if (ni == null) throw new InvalidOperationException("The selected network adapter was not found. Open Setup and pick the adapter again.");
            var now = DateTime.Now;
            var s = resume ?? new SessionData
            {
                Name = "Session " + now.ToString("yyyy-MM-dd HH:mm"),
                AppVersion = appVersion,
                StartMs = TimeUtil.NowMs(),
                UtcOffsetMinutes = (int)Math.Round(TimeZoneInfo.Local.GetUtcOffset(now).TotalMinutes),
                IntervalMs = _cfg.IntervalMs,
                TimeoutMs = _cfg.TimeoutMs,
                Topology = _cfg.Topology.Clone(),
                Nic = NetDiscovery.ReadNicInfo(ni),
                SystemDnsServer = NetDiscovery.FirstDnsServer(ni),
                Targets = _cfg.Targets.Where(t => t.Enabled).Select(t => new TargetInfo(t.Id, t.Role, t.Label, t.Address) { Mac = t.Mac ?? "" }).ToList()
            };
            if (resume == null) s.KnownSoftware = NetDiscovery.DetectKnownSoftware();
            else
            {
                s.AppVersion = appVersion;
                // don't write events it already has again
                lock (_seenEvents)
                    foreach (var e in s.EventsSnapshot())
                        _seenEvents.Add(e.TimeMs + "|" + e.Provider + "|" + e.Id + "|" + (e.Message.Length > 40 ? e.Message.Substring(0, 40) : e.Message));
            }
            Session = s;
            _addrs = s.Targets.Select(t => NetDiscovery.Resolve(t.Address)).ToArray();
            IPAddress dns;
            _dnsSys = IPAddress.TryParse(s.SystemDnsServer, out dns) ? dns : null;
            _recent = s.Targets.Select(_ => new Queue<float>()).ToArray();
            _liveMedian = new float[s.Targets.Count];
            int K0 = s.Targets.Count;
            _lostRun = new int[K0]; _okRun = new int[K0]; _silent = new bool[K0]; _silentSince = new long[K0];
            _lastArp = new long[K0]; _lastSeek = new long[K0]; _quietWhy = new string[K0];
            _rank = s.Targets.Select(t => Analyzer.HopRank(t.Role)).ToArray();

            string root = _cfg.EffectiveDataFolder;
            Folder = resume != null ? resume.FolderPath : Path.Combine(root, SessionIO.NewFolderName(now));
            s.FolderPath = Folder;
            _writer = new SessionWriter(s, Folder);
            _lastEventQueryUtc = DateTime.UtcNow.AddMinutes(-2);
            if (resume != null && s.TickCount > 0)
            {
                // also pick up what Windows logged while AllScope was closed (adapter resets, sleep...)
                var last = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(s.TimeMs[s.TickCount - 1]).AddMinutes(-1);
                if (last < _lastEventQueryUtc && DateTime.UtcNow - last < TimeSpan.FromHours(13)) _lastEventQueryUtc = last;
            }

            Running = true;
            _loop = new Thread(Loop) { IsBackground = true, Name = "DropScope probe loop", Priority = ThreadPriority.AboveNormal };
            _loop.Start();
            if (!IsMono)
            {
                _eventTimer = new Timer(_ => PollEvents(false), null, 15000, 30000);
                if (!s.HistoryScanned) Task.Run(() => HistoryScan());
            }
            SetStatus("Monitoring " + s.Targets.Count + " targets every " + (s.IntervalMs / 1000.0).ToString("0.##") + " s");
        }

        public void Stop()
        {
            if (!Running) return;
            Running = false;
            _cts.Cancel();
            _stop.Set();
            try { _loop?.Join(_cfg.TimeoutMs + 3000); } catch { }
            try { _eventTimer?.Dispose(); } catch { }
            if (!IsMono) { try { PollEvents(true); } catch { } }
            try { _writer?.Dispose(); } catch { }
            SetStatus("Stopped");
        }

        public void Dispose() { Stop(); }

        public void MarkDrop(string note)
        {
            var m = new Marker { TimeMs = TimeUtil.NowMs(), Note = note ?? "" };
            lock (Session.Sync) Session.Markers.Add(m);
            try { _writer?.WriteMarker(m); } catch { }
            Task.Run(() => SnapshotProcs("You marked a drop"));
        }

        private static readonly bool IsMono = Type.GetType("Mono.Runtime") != null; // event logs only exist on Windows

        /// <summary>Records that you changed something (a fix), so the adapter restart isn't counted and before/after can be compared.</summary>
        public void MarkChange(string what)
        {
            var m = new Marker { TimeMs = TimeUtil.NowMs(), Note = Fixes.MarkerPrefix + (what ?? "") };
            lock (Session.Sync) Session.Markers.Add(m);
            try { _writer?.WriteMarker(m); } catch { }
        }

        private void SetStatus(string s) { LiveStatus = s; StatusChanged?.Invoke(s); }

        // ------------------------------------------------------------------ probe loop
        private void Loop()
        {
            long interval = Math.Max(250, Session.IntervalMs);
            long nextDue = _clock.ElapsedMilliseconds;
            long seq = 0;
            while (!_stop.WaitOne(0))
            {
                long now = _clock.ElapsedMilliseconds;
                if (now < nextDue)
                {
                    _stop.WaitOne((int)Math.Max(1, Math.Min(nextDue - now, 200)));
                    Flush(false);
                    continue;
                }
                if (now - nextDue > 5 * interval) nextDue = now; // woke from sleep or stalled: resync, leave a gap
                nextDue += interval;
                try
                {
                    var sys = SampleSystem();
                    StartRound(seq++, TimeUtil.NowMs(), sys);
                }
                catch (Exception ex) { SetStatus("Probe error: " + ex.Message); }
                Flush(false);
            }
            // let in-flight probes finish
            var until = _clock.ElapsedMilliseconds + Session.TimeoutMs + 1500;
            while (_clock.ElapsedMilliseconds < until && !_started.IsEmpty) { Thread.Sleep(50); Flush(true); }
            Flush(true);
        }

        private void StartRound(long seq, long timeMs, SysSample sys)
        {
            int K = Session.Targets.Count;
            var r = new Round { Seq = seq, TimeMs = timeMs, Sys = sys, Rtt = new float[K] };
            _started[seq] = _clock.ElapsedMilliseconds;
            Interlocked.Exchange(ref _issued, seq + 1);
            var tasks = new List<Task>(K + 2);
            for (int k = 0; k < K; k++)
            {
                int kk = k;
                var addr = _addrs[k];
                // Task.Run: never let a ping implementation block the timing loop
                tasks.Add(Task.Run(() => PingAsync(addr)).ContinueWith(t => r.Rtt[kk] = t.IsFaulted ? -1f : t.Result, TaskContinuationOptions.ExecuteSynchronously));
            }
            if (seq % 5 == 2)
            {
                r.HasDns = true;
                int to = Session.TimeoutMs;
                if (_dnsSys != null) tasks.Add(Task.Run(() => DnsProbe.QueryAsync(_dnsSys, to)).ContinueWith(t => r.DnsSys = t.IsFaulted ? -1f : t.Result, TaskContinuationOptions.ExecuteSynchronously));
                tasks.Add(Task.Run(() => DnsProbe.QueryAsync(_dnsPub, to)).ContinueWith(t => r.DnsPub = t.IsFaulted ? -1f : t.Result, TaskContinuationOptions.ExecuteSynchronously));
            }
            Task.WhenAll(tasks).ContinueWith(_ => { _pending[seq] = r; long x; _started.TryRemove(seq, out x); });
        }

        private async Task<float> PingAsync(IPAddress a)
        {
            if (a == null) return float.NaN;
            try
            {
                using (var p = new Ping())
                {
                    var rep = await p.SendPingAsync(a, Session.TimeoutMs, _payload).ConfigureAwait(false);
                    return rep.Status == IPStatus.Success ? rep.RoundtripTime : -1f;
                }
            }
            catch { return -1f; }
        }

        private long _issued;

        private void Flush(bool final)
        {
            bool any = false;
            while (_nextWrite < Interlocked.Read(ref _issued))
            {
                Round r;
                if (_pending.TryRemove(_nextWrite, out r)) { Commit(r); _nextWrite++; any = true; continue; }
                long st;
                if (_started.TryGetValue(_nextWrite, out st))
                {
                    // still in flight; give up on it only if it is far overdue (should never happen: pings time out)
                    if (_clock.ElapsedMilliseconds - st > Session.TimeoutMs + 8000) { _started.TryRemove(_nextWrite, out st); _nextWrite++; continue; }
                    break;
                }
                // finished between the two checks above
                if (_pending.TryRemove(_nextWrite, out r)) { Commit(r); _nextWrite++; any = true; continue; }
                _nextWrite++; // was abandoned
            }
            if (any) { try { Ticked?.Invoke(); } catch { } }
        }

        private void Commit(Round r)
        {
            Session.AddTick(r.TimeMs, r.Rtt, r.Sys);
            try { _writer.WriteTick(r.TimeMs, r.Rtt, r.Sys); } catch { }
            if (r.HasDns)
            {
                var d = new DnsSample { TimeMs = r.TimeMs, SystemMs = r.DnsSys, PublicMs = r.DnsPub };
                Session.Dns.Add(d);
                try { _writer.WriteDns(d); } catch { }
            }
            LiveDetect(r);
        }

        // ------------------------------------------------------------------ adapter + CPU sample
        private SysSample SampleSystem()
        {
            var x = SysSample.Empty();
            x.Cpu = NativeMethods.CpuPercent();
            NetworkInterface ni = null;
            try { ni = NetDiscovery.FindById(_nicId); } catch { }
            if (ni == null) { x.Link = SysSample.AdapterMissing; x.LinkMbps = 0; _havePrev = false; return x; }
            x.Link = ni.OperationalStatus == OperationalStatus.Up ? SysSample.LinkUp : SysSample.LinkDown;
            long speed = 0;
            try { speed = ni.Speed; } catch { }
            x.LinkMbps = x.Link == SysSample.LinkUp && speed > 0 && speed < 1000000000000L ? (float)(speed / 1e6) : 0;
            long rx, tx, ie, idc, oe, od;
            try
            {
                var st = ni.GetIPStatistics();
                rx = st.BytesReceived; tx = st.BytesSent; ie = st.IncomingPacketsWithErrors; idc = st.IncomingPacketsDiscarded; oe = st.OutgoingPacketsWithErrors; od = st.OutgoingPacketsDiscarded;
            }
            catch
            {
                try
                {
                    var st = ni.GetIPv4Statistics();
                    rx = st.BytesReceived; tx = st.BytesSent; ie = st.IncomingPacketsWithErrors; idc = st.IncomingPacketsDiscarded; oe = st.OutgoingPacketsWithErrors; od = st.OutgoingPacketsDiscarded;
                }
                catch { _havePrev = false; return x; }
            }
            double at = _clock.Elapsed.TotalSeconds;
            bool up = x.Link == SysSample.LinkUp;
            if (_havePrev && up)
            {
                double dt = Math.Max(0.05, at - _pAt);
                double cap = (x.LinkMbps > 0 ? x.LinkMbps : 10000) * 1.25; // can't exceed the link speed
                double rxm = ByteDelta(rx, _pRx) * 8 / 1e6 / dt, txm = ByteDelta(tx, _pTx) * 8 / 1e6 / dt;
                x.RxMbps = rxm > cap ? float.NaN : (float)rxm;
                x.TxMbps = txm > cap ? float.NaN : (float)txm;
                x.InErrors = (int)Math.Min(1000000, CountDelta(ie, _pInErr));
                x.InDiscards = (int)Math.Min(1000000, CountDelta(idc, _pInDisc));
                x.OutErrors = (int)Math.Min(1000000, CountDelta(oe, _pOutErr));
                x.OutDiscards = (int)Math.Min(1000000, CountDelta(od, _pOutDisc));
            }
            _pRx = rx; _pTx = tx; _pInErr = ie; _pInDisc = idc; _pOutErr = oe; _pOutDisc = od; _pAt = at;
            _havePrev = up; // first sample after the link returns only re-baselines the counters
            return x;
        }

        // Byte counters: a decrease is a 32-bit wrap only if the old value was near 4 GiB; otherwise the adapter
        // restarted and its counters went back to zero (driver reset / settings change) - count nothing for that second.
        private static long ByteDelta(long cur, long prev)
        {
            long d = cur - prev;
            if (d >= 0) return d;
            if (prev >= 3000000000L && prev <= uint.MaxValue && cur < 1000000000L) return d + (1L << 32);
            return 0;
        }

        // Error/discard counters never realistically wrap: any decrease is a reset.
        private static long CountDelta(long cur, long prev) { long d = cur - prev; return d < 0 ? 0 : d; }

        // ------------------------------------------------------------------ live problem detection (for process snapshots)
        private void LiveDetect(Round r)
        {
            var targets = Session.Targets;
            int K = targets.Count;
            for (int k = 0; k < K; k++)
            {
                float v = r.Rtt[k];
                if (v >= 0 && !float.IsNaN(v))
                {
                    var q = _recent[k];
                    q.Enqueue(v);
                    if (q.Count > 120) q.Dequeue();
                }
            }
            TrackQuietHops(r);
            if (++_roundsSinceMedian >= 10)
            {
                _roundsSinceMedian = 0;
                for (int k = 0; k < K; k++)
                {
                    var arr = _recent[k].ToArray();
                    if (arr.Length == 0) continue;
                    Array.Sort(arr);
                    _liveMedian[k] = arr[arr.Length / 2];
                }
            }
            int inetBad = 0, inetN = 0;
            bool loopBad = false, gwBad = false, link = r.Sys.Link == SysSample.LinkDown || r.Sys.Link == SysSample.AdapterMissing;
            for (int k = 0; k < K; k++)
            {
                float v = r.Rtt[k];
                if (float.IsNaN(v)) continue;
                bool bad = v < 0 || v - _liveMedian[k] > (targets[k].Role == TargetRole.Loopback ? 10 : 30);
                switch (targets[k].Role)
                {
                    case TargetRole.Loopback: loopBad |= bad; break;
                    case TargetRole.Gateway: gwBad |= bad; break;
                    case TargetRole.Internet: inetN++; if (bad) inetBad++; break;
                }
            }
            bool problem = link || loopBad || (inetN > 0 && inetBad * 2 > inetN);
            if (problem)
            {
                LastProblemMs = r.TimeMs;
                string what = link ? "PC link down" : loopBad ? "PC stalled" : gwBad ? "router path slow/lost" : "internet slow/lost";
                LiveStatus = "Problem now: " + what;
                long nowMs = TimeUtil.NowMs();
                if (nowMs - _lastProcSnap > 20000)
                {
                    _lastProcSnap = nowMs;
                    Task.Run(() => SnapshotProcs("Problem detected: " + what));
                }
            }
            else if (TimeUtil.NowMs() - LastProblemMs > 10000) LiveStatus = "OK";
        }

        // ------------------------------------------------------------------ quiet hops and moved nodes
        /// <summary>Whether target <paramref name="k"/> has stopped answering pings while the hops past it still work.</summary>
        public bool IsSilent(int k) { return _silent != null && k >= 0 && k < _silent.Length && _silent[k]; }
        public long SilentSinceMs(int k) { return IsSilent(k) ? _silentSince[k] : 0; }
        /// <summary>What AllScope found out about a quiet hop ("searching", "ignores pings", "not found"...), or null.</summary>
        public string QuietWhy(int k) { return _quietWhy != null && k >= 0 && k < _quietWhy.Length ? _quietWhy[k] : null; }

        private void TrackQuietHops(Round r)
        {
            int K = Session.Targets.Count;
            for (int k = 0; k < K; k++)
            {
                if (_rank[k] < 1 || _rank[k] > 3) continue;
                float v = r.Rtt[k];
                if (float.IsNaN(v)) continue;
                if (v >= 0)
                {
                    _lostRun[k] = 0;
                    if (++_okRun[k] >= 3 && _silent[k]) { _silent[k] = false; _quietWhy[k] = null; Raise(k, false); }
                    // remember its hardware address (cheap; every 10 minutes), so it can be found again if the IP changes
                    if (!IsMono && r.TimeMs - _lastArp[k] > 600000) { _lastArp[k] = r.TimeMs; int kk = k; Task.Run(() => LearnMac(kk)); }
                    continue;
                }
                _okRun[k] = 0;
                bool beyond = false;
                for (int q = 0; q < K; q++) if (_rank[q] > _rank[k] && !float.IsNaN(r.Rtt[q]) && r.Rtt[q] >= 0) { beyond = true; break; }
                if (!beyond) continue; // everything past it is down too: a real outage, not a quiet hop
                if (++_lostRun[k] == Analyzer.SilentMinTicks && !_silent[k])
                {
                    _silent[k] = true;
                    _silentSince[k] = r.TimeMs - (Analyzer.SilentMinTicks - 1) * (long)Session.IntervalMs;
                    _quietWhy[k] = null;
                    Raise(k, true);
                }
                if (_silent[k] && !IsMono && r.TimeMs - _lastSeek[k] > 90000 && Interlocked.CompareExchange(ref _seeking, 1, 0) == 0)
                {
                    _lastSeek[k] = r.TimeMs;
                    int kk = k;
                    Task.Run(async () => { try { await Seek(kk); } catch { } finally { Interlocked.Exchange(ref _seeking, 0); } });
                }
            }
        }

        private void Raise(int k, bool quiet) { try { SilenceChanged?.Invoke(k, quiet); } catch { } }

        private int IfIndex()
        {
            try { var ni = NetDiscovery.FindById(_nicId); return ni?.GetIPProperties().GetIPv4Properties().Index ?? -1; } catch { return -1; }
        }

        private void LearnMac(int k)
        {
            try
            {
                var a = _addrs[k];
                if (a == null) return;
                var e = NativeMethods.ArpTable().FirstOrDefault(x => x.Address.Equals(a));
                if (e == null || string.IsNullOrEmpty(e.Mac) || e.Mac == "00-00-00-00-00-00") return;
                var t = Session.Targets[k];
                if (string.Equals(t.Mac, e.Mac, StringComparison.OrdinalIgnoreCase)) return;
                t.Mac = e.Mac;
                try { MacLearned?.Invoke(k, e.Mac); } catch { }
            }
            catch { }
        }

        /// <summary>
        /// A quiet hop: is it still at its address (it just ignores pings), or has its hardware address turned up somewhere else
        /// (the mesh system gave it a new IP)? Checks the neighbor table first, then wakes the subnet (at most every 10 minutes).
        /// </summary>
        private async Task Seek(int k)
        {
            var t = Session.Targets[k];
            var cur = _addrs[k];
            string mac = t.Mac ?? "";
            int ifIdx = IfIndex();
            Func<List<NativeMethods.ArpEntry>> arp = () => NativeMethods.ArpTable().Where(e => (ifIdx < 0 || e.IfIndex == ifIdx) && NetDiscovery.IsPrivate(e.Address)).ToList();
            var table = arp();
            var here = cur == null ? null : table.FirstOrDefault(e => e.Address.Equals(cur));
            if (mac.Length == 0)
            {
                _quietWhy[k] = here != null ? "answers on the network but ignores pings" : "nothing answers at that address any more";
                return;
            }
            if (here != null && string.Equals(here.Mac, mac, StringComparison.OrdinalIgnoreCase)) { _quietWhy[k] = "still there, but ignoring pings"; return; }
            var moved = table.FirstOrDefault(e => string.Equals(e.Mac, mac, StringComparison.OrdinalIgnoreCase) && (cur == null || !e.Address.Equals(cur)));
            if (moved == null && TimeUtil.NowMs() - _lastSweep > 600000)
            {
                _lastSweep = TimeUtil.NowMs();
                _quietWhy[k] = "looking for it on your network…";
                IPAddress local = null;
                try
                {
                    var ni = NetDiscovery.FindById(_nicId);
                    local = ni?.GetIPProperties().UnicastAddresses.Select(u => u.Address).FirstOrDefault(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                }
                catch { }
                if (local != null)
                {
                    var b = local.GetAddressBytes();
                    var sem = new SemaphoreSlim(32);
                    var tasks = new List<Task>();
                    for (int i = 1; i < 255; i++)
                    {
                        var ip = new IPAddress(new byte[] { b[0], b[1], b[2], (byte)i });
                        if (ip.Equals(local)) continue;
                        await sem.WaitAsync().ConfigureAwait(false);
                        tasks.Add(Task.Run(async () => { try { using (var p = new Ping()) await p.SendPingAsync(ip, 400).ConfigureAwait(false); } catch { } finally { sem.Release(); } }));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    table = arp();
                    moved = table.FirstOrDefault(e => string.Equals(e.Mac, mac, StringComparison.OrdinalIgnoreCase) && (cur == null || !e.Address.Equals(cur)));
                }
            }
            if (moved == null)
            {
                _quietWhy[k] = here != null ? "another device now has that address, and yours wasn't found" : "not found on your network right now";
                return;
            }
            string old = t.Address;
            Retarget(k, moved.Address, "AllScope found " + t.Label + " at its new address " + moved.Address + " (was " + old + ")");
            try { TargetMoved?.Invoke(k, old, moved.Address.ToString()); } catch { }
        }

        /// <summary>Points target <paramref name="k"/> at a new address from now on (the earlier samples keep their meaning: same device).</summary>
        public void Retarget(int k, IPAddress addr, string note)
        {
            if (addr == null || k < 0 || k >= Session.Targets.Count) return;
            var t = Session.Targets[k];
            _addrs[k] = addr;
            t.Address = addr.ToString();
            _lostRun[k] = 0; _okRun[k] = 0; _lastArp[k] = 0;
            if (_silent[k]) { _silent[k] = false; Raise(k, false); }
            _quietWhy[k] = null;
            if (!string.IsNullOrEmpty(note))
            {
                var m = new Marker { TimeMs = TimeUtil.NowMs(), Note = Fixes.InfoPrefix + note };
                lock (Session.Sync) Session.Markers.Add(m);
                try { _writer?.WriteMarker(m); } catch { }
            }
            try { SessionIO.WriteIni(Session, Path.Combine(Folder, "session.ini")); } catch { }
        }

        private void SnapshotProcs(string reason)
        {
            try
            {
                var snap = ProcessSampler.Capture(reason);
                snap.TimeMs -= 1000; // describes the second before capture finished
                lock (Session.Sync) Session.Procs.Add(snap);
                _writer?.WriteProc(snap);
            }
            catch { }
        }

        // ------------------------------------------------------------------ Windows event logs
        private void PollEvents(bool final)
        {
            if (Interlocked.Exchange(ref _eventPollBusy, 1) == 1) return;
            try
            {
                var to = DateTime.UtcNow;
                var list = EventLogCollector.Read(_lastEventQueryUtc.AddSeconds(-10), to, Session.Nic.ServiceName, false);
                _lastEventQueryUtc = to;
                AddEvents(list);
            }
            catch { }
            finally { Interlocked.Exchange(ref _eventPollBusy, 0); }
        }

        private void HistoryScan()
        {
            try
            {
                SetStatus("Scanning the last 30 days of Windows event logs...");
                var startUtc = DateTime.UtcNow.AddMinutes(-2);
                var list = EventLogCollector.Read(startUtc.AddDays(-30), startUtc, Session.Nic.ServiceName, true, () => _cts.IsCancellationRequested);
                AddEvents(list);
                Session.HistoryScanned = true;
                try { SessionIO.WriteIni(Session, Path.Combine(Folder, "session.ini")); } catch { }
                SetStatus("Monitoring (" + list.Count(e => e.Kind != EventKind.Unknown) + " relevant log entries found in the last 30 days)");
            }
            catch (Exception ex) { SetStatus("Event log history scan failed: " + ex.Message); }
        }

        private void AddEvents(List<EventEntry> list)
        {
            foreach (var e in list)
            {
                string key = e.TimeMs + "|" + e.Provider + "|" + e.Id + "|" + (e.Message.Length > 40 ? e.Message.Substring(0, 40) : e.Message);
                lock (_seenEvents) { if (!_seenEvents.Add(key)) continue; }
                lock (Session.Sync) Session.Events.Add(e);
                try { _writer?.WriteEvent(e); } catch { }
            }
            lock (Session.Sync) Session.Events.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
        }
    }
}
