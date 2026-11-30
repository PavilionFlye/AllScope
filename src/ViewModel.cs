using System;
using System.Collections.Generic;
using System.Linq;

namespace AllScope
{
    /// <summary>One row in the destinations table: an app talking to one server name.</summary>
    internal sealed class DestView
    {
        public AppView App;
        public string Display;
        public Classification Class;
        public long Sent, Recv;
        public long LastSeen;
        public readonly List<Endpoint> Endpoints = new List<Endpoint>();
        public string Proto;
        public bool Blocked;
        public string Key { get { return App.App.Key + "\n" + Display; } }
        long _best = -1;

        public void Add(Endpoint ep, long s, long r)
        {
            Endpoints.Add(ep);
            Sent += s; Recv += r;
            if (ep.LastSeen > LastSeen) LastSeen = ep.LastSeen;
            if (s + r > _best) { _best = s + r; Class = ep.Class; }
        }
    }

    internal sealed class AppView
    {
        public AppGroup App;
        public long Sent, Recv;
        public readonly long[] SentByCat = new long[Categories.All.Length];
        public readonly Dictionary<string, DestView> Dests = new Dictionary<string, DestView>();
        public double Score;
        public string Grade = "-";
        public readonly List<KeyValuePair<string, Category>> Collectors = new List<KeyValuePair<string, Category>>(); // distinct companies that collect data
        public int TrackerCount;
        public double UpRate, DownRate;
        public bool IsGameLike;
        public bool InternetBlocked;
        /// <summary>Its program isn't running any more (shown in history).</summary>
        public bool Closed;
        public int BlockedTrackers;
        public int BlockedAttempts;
    }

    internal sealed class Snapshot
    {
        public readonly List<AppView> Apps = new List<AppView>();
        public readonly Dictionary<string, AppView> ByKey = new Dictionary<string, AppView>();
        public long Sent, Recv;
        public int TrackerCompanies;
        public int HiddenApps;
        /// <summary>Apps hidden because they've been closed.</summary>
        public int ClosedApps;
    }

    internal static class ViewModel
    {
        public static bool IsGameLike(AppGroup a, Settings s)
        {
            if (a.Kind == AppKind.Game || a.Kind == AppKind.Launcher || a.Kind == AppKind.AntiCheat) return true;
            return s.MarkedGames.Contains(a.Key);
        }

        /// <summary>
        /// Names (lower case, no ".exe") of the processes running right now, refreshed every few seconds by the
        /// window. Null = unknown (demo, or not read yet): then nothing is treated as closed.
        /// </summary>
        public static volatile HashSet<string> Running;
        /// <summary>An app whose window should keep showing even if it closes (the one you have selected).</summary>
        public static string KeepKey;
        /// <summary>Apps you ended with "End task", and when: they drop off right away (no one-minute wait, even if selected).</summary>
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> Ended = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();

        /// <summary>Closed = none of its programs are running and it hasn't sent anything for a minute.</summary>
        public static bool IsClosed(AppGroup app)
        {
            var run = Running;
            if (run == null) return false;
            DateTime ended;
            bool justEnded = Ended.TryGetValue(app.Key, out ended) && (DateTime.UtcNow - ended).TotalMinutes < 10 && app.LastSeen <= ended.Ticks + TimeSpan.TicksPerSecond * 3;
            if (!justEnded)
            {
                if (app.Key == KeepKey) return false;
                if (DateTime.UtcNow.Ticks - app.LastSeen < TimeSpan.TicksPerMinute) return false;
            }
            var exes = app.ExePaths();
            if (exes.Count == 0) return false;   // Windows itself and services: always "running"
            foreach (var p in exes)
            {
                string n;
                try { n = System.IO.Path.GetFileNameWithoutExtension(p).ToLowerInvariant(); } catch { continue; }
                if (run.Contains(n)) return false;
            }
            return true;
        }

        public static Snapshot Build(TrafficMonitor m, Settings settings, Dictionary<string, RateMeter> upRates, Dictionary<string, RateMeter> downRates)
        {
            var snap = new Snapshot();
            int ver = m.Names.Version;
            var trackerSet = new HashSet<string>();
            foreach (var app in m.Processes.Apps())
            {
                bool gameLike = IsGameLike(app, settings);
                var av = new AppView { App = app, IsGameLike = gameLike };
                foreach (var ep in app.Endpoints())
                {
                    if (ep.Class == null || ep.ClassStamp != ver)
                    {
                        ep.Class = Classifier.Classify(ep, app.Name);
                        ep.ClassStamp = ver;
                    }
                    if (ep.Class.Cat == Category.Local) continue;
                    long s = ep.Sent, r = ep.Recv;
                    if (s == 0 && r == 0) continue;
                    av.Sent += s; av.Recv += r;
                    av.SentByCat[(int)ep.Class.Cat] += s;
                    string disp = ep.Class.Cat == Category.Gameplay ? "game server (" + ep.Class.Company + ")" : ep.DisplayName;
                    DestView dv;
                    if (!av.Dests.TryGetValue(disp, out dv)) { dv = new DestView { App = av, Display = disp }; av.Dests[disp] = dv; }
                    dv.Add(ep, s, r);
                }
                if (av.Sent == 0 && av.Recv == 0) continue;
                bool closed = IsClosed(app);
                if (settings.AppState == 0 && closed) { snap.ClosedApps++; continue; }
                if (settings.AppState == 1 && !closed) continue;
                if (settings.AppKind == 0 && !gameLike) { snap.HiddenApps++; continue; }
                if (settings.AppKind == 1 && gameLike) { snap.HiddenApps++; continue; }
                av.Closed = closed;

                foreach (var dv in av.Dests.Values)
                {
                    var ports = new SortedSet<string>();
                    foreach (var ep in dv.Endpoints)
                        foreach (var k in ep.Ports()) ports.Add(((k & 0x10000) != 0 ? "UDP " : "TCP ") + (k & 0xFFFF));
                    dv.Proto = string.Join(", ", ports.Take(3)) + (ports.Count > 3 ? ", …" : "");
                }

                Grade(av);
                RateMeter rm;
                if (upRates.TryGetValue(app.Key, out rm)) av.UpRate = rm.PerSecond();
                if (downRates.TryGetValue(app.Key, out rm)) av.DownRate = rm.PerSecond();
                foreach (var c in av.Collectors) if (Categories.Get(c.Value).IsTracker) trackerSet.Add(c.Key);
                snap.Apps.Add(av);
                snap.ByKey[app.Key] = av;
                snap.Sent += av.Sent;
                snap.Recv += av.Recv;
            }
            snap.Apps.Sort((a, b) =>
            {
                int k = b.IsGameLike.CompareTo(a.IsGameLike);
                return k != 0 ? k : b.Sent.CompareTo(a.Sent);
            });
            snap.TrackerCompanies = trackerSet.Count;
            return snap;
        }

        /// <summary>Privacy grade from the number (and kind) of data-collecting companies the app talks to.</summary>
        static void Grade(AppView av)
        {
            var seen = new Dictionary<string, Classification>();
            foreach (var dv in av.Dests.Values)
            {
                foreach (var ep in dv.Endpoints)
                {
                    var c = ep.Class;
                    if (c == null || !c.Info.IsCollection) continue;
                    if (ep.Sent == 0) continue;
                    string key = c.GroupKey;
                    Classification prev;
                    if (!seen.TryGetValue(key, out prev) || (prev.IsGuess && !c.IsGuess)) seen[key] = c;
                }
            }
            double score = 0;
            int trackers = 0;
            foreach (var c in seen.Values.OrderBy(x => (int)x.Cat).ThenBy(x => x.Company))
            {
                double w = c.Info.Weight * (c.IsGuess ? 0.5 : 1.0);
                score += w;
                if (c.Info.IsTracker) trackers++;
                av.Collectors.Add(new KeyValuePair<string, Category>(c.Company, c.Cat));
            }
            av.Score = score;
            av.TrackerCount = trackers;
            av.Grade = score <= 0 ? "A" : score <= 1.5 ? "B" : score <= 3.5 ? "C" : score <= 6.5 ? "D" : "F";
        }
    }

    /// <summary>Bytes-per-second over a sliding one-second window.</summary>
    internal sealed class RateMeter
    {
        readonly long[] _buckets = new long[10];
        long _bucketIndex;

        static long NowBucket() { return DateTime.UtcNow.Ticks / (TimeSpan.TicksPerMillisecond * 100); }

        void Advance()
        {
            long now = NowBucket();
            if (now - _bucketIndex >= _buckets.Length) Array.Clear(_buckets, 0, _buckets.Length);
            else for (long b = _bucketIndex + 1; b <= now; b++) _buckets[b % _buckets.Length] = 0;
            _bucketIndex = now;
        }

        public void Add(long bytes)
        {
            Advance();
            _buckets[_bucketIndex % _buckets.Length] += bytes;
        }

        public double PerSecond()
        {
            Advance();
            long sum = 0;
            foreach (var b in _buckets) sum += b;
            return sum;
        }
    }
}
