using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace AllScope
{
    // "Pick up where it left off": what AllScope has learned this session is saved every couple of minutes and
    // when it closes, and read back when it starts again (after an update, a restart or a crash) if it was
    // closed less than ResumeHours ago. The Connection tab carries on its own recording the same way, and the
    // Memory tab carries on its session when Windows hasn't restarted since.
    //
    // Saved: every app and server with its byte counts and names, what's already been announced (so trackers
    // aren't "new" again), stopped attempts, the live feed, the per-app activity the suggestions use, the
    // network history the Connection incidents look up, and the heat history and busy stretches.
    // Anything not seen for a day is dropped, so it never grows without end.
    internal sealed partial class MainForm
    {
        public const double ResumeHours = 12;
        const double ResumeKeepHours = 24;
        const int ResumeMagic = 0x53525341;   // "ASRS"
        const int ResumeVersion = 1;
        string ResumeFile { get { return Path.Combine(AppPaths.DataDir, _demo ? "resume-demo.dat" : "resume.dat"); } }
        /// <summary>Demo mode only saves and picks up with --demo-resume (for testing this), in its own file.</summary>
        bool ResumeAllowed { get { return _settings.ResumeData && (!_demo || Program.Arg("--demo-resume") != null); } }

        static readonly object ResumeLock = new object();
        double _lastResumeSave;
        long _chainStartTicks = DateTime.UtcNow.Ticks;   // when this run of picking-up-where-it-left-off began
        string _resumeNote;

        // ------------------------------------------------------------------ saving

        /// <summary>Saves now. <paramref name="wait"/>: write the file before returning (when closing).</summary>
        void SaveSession(bool wait)
        {
            if (!ResumeAllowed) return;
            byte[] data;
            try { data = SerializeSession(); }
            catch (Exception ex) { Log.Write("Resume save: " + ex.Message); return; }
            string file = ResumeFile;
            Action write = () =>
            {
                lock (ResumeLock)
                {
                    try
                    {
                        string tmp = file + ".tmp";
                        using (var fs = File.Create(tmp))
                        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
                            gz.Write(data, 0, data.Length);
                        if (File.Exists(file)) File.Delete(file);
                        File.Move(tmp, file);
                    }
                    catch (Exception ex) { Log.Write("Resume write: " + ex.Message); }
                }
            };
            if (wait) write(); else ThreadPool.QueueUserWorkItem(_ => write());
        }

        static void Str(BinaryWriter w, string s) { w.Write(s != null); if (s != null) w.Write(s); }
        static string Str(BinaryReader r) { return r.ReadBoolean() ? r.ReadString() : null; }

        byte[] SerializeSession()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms, Encoding.UTF8);
            w.Write(ResumeMagic); w.Write(ResumeVersion);
            w.Write(DateTime.UtcNow.Ticks);
            w.Write(_chainStartTicks);
            w.Write(UpdateCheck.Current.ToString());
            long cutoff = DateTime.UtcNow.AddHours(-ResumeKeepHours).Ticks;

            // apps and servers
            var apps = _monitor.Processes.Apps();
            var keep = new List<KeyValuePair<AppGroup, Endpoint[]>>();
            foreach (var a in apps)
            {
                var eps = a.Endpoints().Where(e => e.Ip != null && (e.Sent > 0 || e.Recv > 0) && e.LastSeen >= cutoff).ToArray();
                if (eps.Length > 0) keep.Add(new KeyValuePair<AppGroup, Endpoint[]>(a, eps));
            }
            w.Write(keep.Count);
            foreach (var kv in keep)
            {
                var a = kv.Key;
                Str(w, a.Key); Str(w, a.Name); w.Write((int)a.Kind); Str(w, a.ExePath); Str(w, a.Store);
                var paths = a.ExePaths();
                w.Write(paths.Count); foreach (var p in paths) w.Write(p);
                w.Write(a.FirstSeen); w.Write(a.LastSeen);
                w.Write(kv.Value.Length);
                foreach (var e in kv.Value)
                {
                    var ad = e.Ip.Addr;
                    w.Write(ad.V6); w.Write(ad.Hi); w.Write(ad.Lo);
                    w.Write(Interlocked.Read(ref e.Sent)); w.Write(Interlocked.Read(ref e.Recv));
                    w.Write(e.FirstSeen); w.Write(e.LastSeen);
                    var ports = e.Ports();
                    w.Write(ports.Count); foreach (var p in ports) w.Write(p);
                    var h = e.Host;
                    Str(w, h != null ? h.Name : null);
                    var al = h != null ? h.Aliases : new string[0];
                    w.Write(al.Length); foreach (var x in al) w.Write(x ?? "");
                    Str(w, e.Ip.Reverse); Str(w, e.Ip.Owner);
                }
            }

            // already announced (so nothing is "new" twice)
            w.Write(_announced.Count); foreach (var s in _announced) w.Write(s);
            w.Write(_trackersAnnounced.Count); foreach (var s in _trackersAnnounced) w.Write(s);

            // stopped attempts
            w.Write(_blockedTotal);
            w.Write(_attemptsByApp.Count); foreach (var kv in _attemptsByApp) { w.Write(kv.Key); w.Write(kv.Value); }
            var rows = _attemptLog.Where(kv => kv.Value.Last.ToUniversalTime().Ticks >= cutoff).ToList();
            w.Write(rows.Count);
            foreach (var kv in rows)
            {
                var r = kv.Value;
                w.Write(kv.Key); Str(w, r.App); Str(w, r.Host); Str(w, r.Rule); w.Write((int)r.Cat); w.Write(r.Count); w.Write(r.First.ToBinary()); w.Write(r.Last.ToBinary());
            }

            // per-app activity (what the suggestions compare) and the history they compare it with
            w.Write(_activity.Count);
            foreach (var kv in _activity) { w.Write(kv.Key); kv.Value.Write(w); }
            var atStart = _baselines.AtStart();
            w.Write(atStart.Count);
            foreach (var b in atStart)
            {
                Str(w, b.Key); Str(w, b.Name); w.Write(b.Minutes); w.Write(b.Sent); w.Write(b.Recv);
                w.Write(b.Cat.Length); foreach (var c in b.Cat) w.Write(c);
            }

            // network history in 5-second steps, for the Connection tab's "which apps were busy then"
            long oldSlot = (UnixMs - (long)(26 * 3600000.0)) / NetBucketMs;
            var buckets = _netHist.Where(b => b.Slot >= oldSlot).ToList();
            w.Write(buckets.Count);
            foreach (var b in buckets)
            {
                w.Write(b.Slot); w.Write(b.Apps.Count);
                foreach (var kv in b.Apps) { w.Write(kv.Key); w.Write(kv.Value[0]); w.Write(kv.Value[1]); }
            }
            w.Write(_netNames.Count); foreach (var kv in _netNames) { w.Write(kv.Key); w.Write(kv.Value ?? ""); }

            // the live feed (newest 150)
            var feed = _feed.Items.Where(f => f.Time >= DateTime.Now.AddHours(-ResumeKeepHours)).Take(150).ToList();
            w.Write(feed.Count);
            foreach (var f in feed)
            {
                w.Write(f.Time.ToBinary()); Str(w, f.App); Str(w, f.Dest); Str(w, f.Company); w.Write((int)f.Cat);
                w.Write(f.IsTracker); w.Write(f.IsInfo); w.Write(f.IsBlocked); Str(w, f.Text); Str(w, f.GroupKey); w.Write(f.Self);
            }

            // heat: the last two hours of samples and the busy stretches of the last day
            List<HeatSample> hist; List<LoudMoment> moments;
            if (_heat != null)
                lock (_heat.Sync) { hist = _heat.History.ToList(); moments = _heat.Moments.Where(m => !m.Open && m.End.ToUniversalTime().Ticks >= cutoff).ToList(); }
            else { hist = new List<HeatSample>(); moments = new List<LoudMoment>(); }
            w.Write(hist.Count);
            foreach (var h in hist) h.Write(w);
            w.Write(moments.Count);
            foreach (var m in moments) m.Write(w);

            w.Flush();
            return ms.ToArray();
        }

        // ------------------------------------------------------------------ picking up

        /// <summary>At start-up, before monitoring begins. Fills <see cref="_resumeNote"/> with what came back.</summary>
        void RestoreSession()
        {
            if (!ResumeAllowed) return;
            byte[] data;
            try
            {
                if (!File.Exists(ResumeFile)) return;
                using (var fs = File.OpenRead(ResumeFile))
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                using (var ms = new MemoryStream()) { gz.CopyTo(ms); data = ms.ToArray(); }
            }
            catch (Exception ex) { Log.Write("Resume read: " + ex.Message); return; }
            try { Restore(data); }
            catch (Exception ex)
            {
                // a damaged or older file: start fresh rather than half-restored
                Log.Write("Resume: couldn't pick up the last session: " + ex.Message);
                _monitor.Reset();
            }
        }

        void Restore(byte[] data)
        {
            var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            if (r.ReadInt32() != ResumeMagic || r.ReadInt32() != ResumeVersion) return;
            var saved = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            long chainStart = r.ReadInt64();
            r.ReadString();   // version that saved it
            var age = DateTime.UtcNow - saved;
            if (age.TotalHours > ResumeHours || age.TotalMinutes < -5) { Log.Write("Resume: last session is " + Math.Round(age.TotalHours, 1) + " h old, starting fresh"); return; }
            long cutoff = DateTime.UtcNow.AddHours(-ResumeKeepHours).Ticks;
            // the suggestions' "this session" restarts once a day, so it stays comparable with the learned history
            bool keepActivity = DateTime.UtcNow.Ticks - chainStart < TimeSpan.TicksPerHour * (long)ResumeKeepHours;

            int apps = 0, servers = 0;
            int na = r.ReadInt32();
            for (int i = 0; i < na; i++)
            {
                var d = new AppDescriptor { Key = Str(r), Name = Str(r), Kind = (AppKind)r.ReadInt32(), ExePath = Str(r), Store = Str(r) };
                var paths = new List<string>();
                int np = r.ReadInt32(); for (int k = 0; k < np; k++) paths.Add(r.ReadString());
                long first = r.ReadInt64(), last = r.ReadInt64();
                int ne = r.ReadInt32();
                AppGroup app = d.Key != null ? _monitor.Processes.Restore(d, first) : null;
                if (app != null) { foreach (var p in paths) app.AddExePath(p); if (last > app.LastSeen) app.LastSeen = last; }
                bool any = false;
                for (int k = 0; k < ne; k++)
                {
                    bool v6 = r.ReadBoolean(); ulong hi = r.ReadUInt64(), lo = r.ReadUInt64();
                    long sent = r.ReadInt64(), recv = r.ReadInt64(), efirst = r.ReadInt64(), elast = r.ReadInt64();
                    int nport = r.ReadInt32(); var ports = new List<int>(); for (int q = 0; q < nport; q++) ports.Add(r.ReadInt32());
                    string host = Str(r);
                    int nal = r.ReadInt32(); var aliases = new string[nal]; for (int q = 0; q < nal; q++) aliases[q] = r.ReadString();
                    string rev = Str(r), owner = Str(r);
                    if (app == null || elast < cutoff) continue;
                    var addr = new NetAddr(hi, lo, v6);
                    var ip = _monitor.Names.Restore(addr, host, aliases, rev, owner);
                    var ep = app.Restore(ip, sent, recv, efirst, elast);
                    if (host != null) ep.PidHost = new HostInfo(host, aliases);
                    ep.RestorePorts(ports);
                    Interlocked.Add(ref app.Sent, sent);
                    Interlocked.Add(ref app.Recv, recv);
                    servers++; any = true;
                }
                if (any) apps++;
            }

            int n = r.ReadInt32(); for (int i = 0; i < n; i++) _announced.Add(r.ReadString());
            n = r.ReadInt32(); for (int i = 0; i < n; i++) _trackersAnnounced.Add(r.ReadString());

            _blockedTotal = r.ReadInt64();
            n = r.ReadInt32(); for (int i = 0; i < n; i++) { string k = r.ReadString(); _attemptsByApp[k] = r.ReadInt32(); }
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string k = r.ReadString();
                var row = new AttemptRow { App = Str(r), Host = Str(r), Rule = Str(r), Cat = (Category)r.ReadInt32(), Count = r.ReadInt32(), First = DateTime.FromBinary(r.ReadInt64()), Last = DateTime.FromBinary(r.ReadInt64()) };
                _attemptLog[k] = row;
            }

            n = r.ReadInt32();
            var acts = new Dictionary<string, AppActivity>();
            for (int i = 0; i < n; i++) { string k = r.ReadString(); acts[k] = AppActivity.Read(r); }
            n = r.ReadInt32();
            var atStart = new List<AppBaseline>();
            for (int i = 0; i < n; i++)
            {
                var b = new AppBaseline { Key = Str(r), Name = Str(r), Minutes = r.ReadDouble(), Sent = r.ReadInt64(), Recv = r.ReadInt64() };
                int nc = r.ReadInt32(); for (int c = 0; c < nc; c++) { long v = r.ReadInt64(); if (c < b.Cat.Length) b.Cat[c] = v; }
                atStart.Add(b);
            }
            if (keepActivity)
            {
                foreach (var kv in acts) _activity[kv.Key] = kv.Value;
                _baselines.SetAtStart(atStart);   // compare with the history as it was before this run began, like nothing restarted
                _chainStartTicks = chainStart;
            }

            n = r.ReadInt32();
            long oldSlot = (UnixMs - (long)(26 * 3600000.0)) / NetBucketMs;
            for (int i = 0; i < n; i++)
            {
                var b = new NetBucket { Slot = r.ReadInt64() };
                int nb = r.ReadInt32();
                for (int k = 0; k < nb; k++) { string key = r.ReadString(); b.Apps[key] = new[] { r.ReadInt64(), r.ReadInt64() }; }
                if (b.Slot >= oldSlot) _netHist.Enqueue(b);
            }
            n = r.ReadInt32(); for (int i = 0; i < n; i++) { string k = r.ReadString(); _netNames[k] = r.ReadString(); }

            n = r.ReadInt32();
            var feed = new List<FeedItem>();
            for (int i = 0; i < n; i++)
            {
                var f = new FeedItem { Time = DateTime.FromBinary(r.ReadInt64()), App = Str(r), Dest = Str(r), Company = Str(r), Cat = (Category)r.ReadInt32(), IsTracker = r.ReadBoolean(), IsInfo = r.ReadBoolean(), IsBlocked = r.ReadBoolean(), Text = Str(r), GroupKey = Str(r), Self = r.ReadBoolean() };
                feed.Add(f);
            }
            for (int i = feed.Count - 1; i >= 0; i--) _feed.Add(feed[i]);   // oldest first; the feed puts new ones on top

            n = r.ReadInt32();
            var hist = new List<HeatSample>();
            for (int i = 0; i < n; i++) hist.Add(HeatSample.Read(r));
            n = r.ReadInt32();
            var moments = new List<LoudMoment>();
            for (int i = 0; i < n; i++) moments.Add(LoudMoment.Read(r));
            if (_heat != null)
                lock (_heat.Sync)
                {
                    var since = DateTime.Now.AddHours(-2);
                    _heat.History.InsertRange(0, hist.Where(h => h.When >= since && (_heat.History.Count == 0 || h.When < _heat.History[0].When)));
                    _heat.Moments.InsertRange(0, moments.Where(m => m.End.ToUniversalTime().Ticks >= cutoff));
                }

            string ago = age.TotalMinutes < 1 ? "moments ago" : age.TotalMinutes < 90 ? Math.Round(age.TotalMinutes) + " min ago" : Math.Round(age.TotalHours, 1) + " hours ago";
            _resumeNote = "Picked up where it left off (closed " + ago + "): " + apps + (apps == 1 ? " app, " : " apps, ") + servers + (servers == 1 ? " server." : " servers.");
            Log.Write(_resumeNote);
        }

        /// <summary>"Reset all stats" also forgets the saved session.</summary>
        void ForgetSavedSession()
        {
            _chainStartTicks = DateTime.UtcNow.Ticks;
            lock (ResumeLock) try { if (File.Exists(ResumeFile)) File.Delete(ResumeFile); } catch { }
        }
    }
}
