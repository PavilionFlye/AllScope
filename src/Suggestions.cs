using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;

namespace AllScope
{
    internal enum Severity { High, Medium, Low, Learning, Normal, Earlier }

    internal sealed class SuggestedAction
    {
        public string Label;
        public string Glyph;
        public bool Primary;
        public Color Color = Theme.Accent;
        public Action Run;
    }

    internal sealed class Suggestion
    {
        public string Key;
        public Severity Sev;
        public string Title, Reason, Detail;
        public AppView App;
        /// <summary>"CONNECTION" or "MEMORY" for suggestions from those tabs (null for network ones).</summary>
        public string Area;
        /// <summary>What it's about when it isn't a network app (a hop, an app's memory...).</summary>
        public string Subject;
        public string NormalTitle = "Is this normal?";
        public string NormalText;
        public string Stat;
        public long SortBytes;
        public readonly List<DestView> Servers = new List<DestView>();
        public readonly List<string> AlsoSeenIn = new List<string>();
        public readonly List<SuggestedAction> Actions = new List<SuggestedAction>();
        /// <summary>Something that happens for a while and stops (a data spike, a big upload), as opposed to a standing fact (an app has trackers).</summary>
        public bool Episodic;
        /// <summary>For episodic ones: still happening in the last 15 minutes. When it stops it moves to "Earlier" instead of staying a warning.</summary>
        public bool Ongoing = true;
        /// <summary>Server group to offer blocking for, and who runs it (episodic ones, so the choice survives in "Earlier").</summary>
        public string BlockGroup, BlockCompany;

        public static Color ColorOf(Severity s)
        {
            var c = BaseColor(s);
            return Theme.IsLight && s != Severity.High && s != Severity.Medium && s != Severity.Normal ? Theme.Mix(c, Color.Black, 0.3f) : c;
        }

        static Color BaseColor(Severity s)
        {
            switch (s)
            {
                case Severity.High: return Theme.Bad;
                case Severity.Medium: return Theme.Warn;
                case Severity.Low: return Color.FromArgb(77, 163, 255);
                case Severity.Learning: return Color.FromArgb(167, 139, 250);
                case Severity.Earlier: return Theme.TextDim;
                default: return Theme.Good;
            }
        }

        public static string TagOf(Severity s)
        {
            switch (s)
            {
                case Severity.High: return "HIGH";
                case Severity.Medium: return "MEDIUM";
                case Severity.Low: return "LOW";
                case Severity.Learning: return "LEARNING";
                case Severity.Earlier: return "EARLIER";
                default: return "LOOKS NORMAL";
            }
        }
    }

    /// <summary>What the suggestion buttons can do (implemented by the main window).</summary>
    internal interface IRemedies
    {
        void BlockGroups(AppView av, List<string> groupKeys, string what);
        void BlockForApp(string groupKey, AppGroup app);
        void BlockApp(AppGroup app);
        void EndTask(AppGroup app);
        void ShowOnMap(string appKey);
        void LookUp(string host);
        void ShowBlocks();
    }

    /// <summary>Traffic seen this session for one app, by minute and by category.</summary>
    internal sealed class AppActivity
    {
        public double ActiveMinutes;
        public long Sent, Recv;
        public readonly long[] CatSent = new long[Categories.All.Length];
        public double SavedMinutes;
        public long SavedSent, SavedRecv;
        public readonly long[] SavedCat = new long[Categories.All.Length];
        long _minute = -1;
        readonly long[] _slotMinute = new long[60];
        readonly long[] _slotSent = new long[60];

        static long NowMinute { get { return DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute; } }

        public void Add(Category cat, long sent, long recv)
        {
            if (sent + recv <= 0) return;
            long m = NowMinute;
            if (m != _minute) { _minute = m; ActiveMinutes += 1; }
            Sent += sent;
            Recv += recv;
            CatSent[(int)cat] += sent;
            int slot = (int)(m % 60);
            if (_slotMinute[slot] != m) { _slotMinute[slot] = m; _slotSent[slot] = 0; }
            _slotSent[slot] += sent;
        }

        public long SentLastMinutes(int n)
        {
            long m = NowMinute, sum = 0;
            for (int i = 0; i < 60; i++) if (_slotMinute[i] > m - n && _slotMinute[i] <= m) sum += _slotSent[i];
            return sum;
        }

        public bool ActiveWithin(int minutes) { return _minute >= 0 && NowMinute - _minute < minutes; }

        // picking up a saved session (Resume.cs)
        public void Write(BinaryWriter w)
        {
            w.Write(ActiveMinutes); w.Write(Sent); w.Write(Recv);
            w.Write(SavedMinutes); w.Write(SavedSent); w.Write(SavedRecv);
            w.Write(CatSent.Length); for (int i = 0; i < CatSent.Length; i++) { w.Write(CatSent[i]); w.Write(SavedCat[i]); }
            w.Write(_minute);
            for (int i = 0; i < 60; i++) { w.Write(_slotMinute[i]); w.Write(_slotSent[i]); }
        }

        public static AppActivity Read(BinaryReader r)
        {
            var a = new AppActivity { ActiveMinutes = r.ReadDouble(), Sent = r.ReadInt64(), Recv = r.ReadInt64(), SavedMinutes = r.ReadDouble(), SavedSent = r.ReadInt64(), SavedRecv = r.ReadInt64() };
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) { long c = r.ReadInt64(), sc = r.ReadInt64(); if (i < a.CatSent.Length) { a.CatSent[i] = c; a.SavedCat[i] = sc; } }
            a._minute = r.ReadInt64();
            for (int i = 0; i < 60; i++) { a._slotMinute[i] = r.ReadInt64(); a._slotSent[i] = r.ReadInt64(); }
            return a;
        }
    }

    internal sealed class AppBaseline
    {
        public string Key, Name;
        public double Minutes;
        public long Sent, Recv;
        public long[] Cat = new long[Categories.All.Length];
        public double SentPerMin { get { return Minutes > 0 ? Sent / Minutes : 0; } }
        public double CatPerMin(int c) { return Minutes > 0 ? Cat[c] / Minutes : 0; }
    }

    /// <summary>
    /// What each app normally sends, learned across sessions (only totals per app and category are kept).
    /// Comparisons use the history as it was when AllScope started, so the current session can't hide its own spike.
    /// </summary>
    internal sealed class Baselines
    {
        readonly Dictionary<string, AppBaseline> _atStart = new Dictionary<string, AppBaseline>();
        readonly Dictionary<string, AppBaseline> _running = new Dictionary<string, AppBaseline>();
        public bool InMemoryOnly;
        public const double MinHistoryMinutes = 20;

        static string FilePath { get { return Path.Combine(AppPaths.DataDir, "baselines.txt"); } }

        public AppBaseline History(string key)
        {
            AppBaseline b;
            return _atStart.TryGetValue(key, out b) ? b : null;
        }

        public void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length < 7 || p[0] != "v1") continue;
                    var b = new AppBaseline { Key = p[1], Name = p[2] };
                    double.TryParse(p[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out b.Minutes);
                    long.TryParse(p[4], out b.Sent);
                    long.TryParse(p[5], out b.Recv);
                    var cats = p[6].Split(',');
                    for (int i = 0; i < Math.Min(cats.Length, b.Cat.Length); i++) long.TryParse(cats[i], out b.Cat[i]);
                    _atStart[b.Key] = b;
                    _running[b.Key] = Clone(b);
                }
            }
            catch (Exception ex) { Log.Write("Baselines load: " + ex.Message); }
        }

        static AppBaseline Clone(AppBaseline b)
        {
            return new AppBaseline { Key = b.Key, Name = b.Name, Minutes = b.Minutes, Sent = b.Sent, Recv = b.Recv, Cat = (long[])b.Cat.Clone() };
        }

        /// <summary>Demo mode: pretend we've seen these apps before (bytes per minute by category).</summary>
        public void Seed(string key, string name, double minutes, Dictionary<Category, double> perMinute)
        {
            var b = new AppBaseline { Key = key, Name = name, Minutes = minutes };
            foreach (var kv in perMinute) { long v = (long)(kv.Value * minutes); b.Cat[(int)kv.Key] = v; b.Sent += v; }
            _atStart[key] = b;
        }

        /// <summary>Adds what happened since the last merge to the stored history, then saves.</summary>
        public void Merge(Dictionary<string, AppActivity> acts, Func<string, string> nameOf)
        {
            if (InMemoryOnly) return;
            foreach (var kv in acts)
            {
                var a = kv.Value;
                double dm = a.ActiveMinutes - a.SavedMinutes;
                long ds = a.Sent - a.SavedSent, dr = a.Recv - a.SavedRecv;
                if (dm <= 0 && ds <= 0) continue;
                AppBaseline b;
                if (!_running.TryGetValue(kv.Key, out b)) { b = new AppBaseline { Key = kv.Key }; _running[kv.Key] = b; }
                b.Name = nameOf(kv.Key) ?? b.Name ?? kv.Key;
                b.Minutes += Math.Max(0, dm);
                b.Sent += Math.Max(0, ds);
                b.Recv += Math.Max(0, dr);
                for (int c = 0; c < b.Cat.Length; c++) { b.Cat[c] += Math.Max(0, a.CatSent[c] - a.SavedCat[c]); a.SavedCat[c] = a.CatSent[c]; }
                a.SavedMinutes = a.ActiveMinutes; a.SavedSent = a.Sent; a.SavedRecv = a.Recv;
            }
            try
            {
                var lines = _running.Values.Select(b => string.Join("\t", new[]
                {
                    "v1", b.Key.Replace("\t", " "), (b.Name ?? "").Replace("\t", " "),
                    b.Minutes.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    b.Sent.ToString(), b.Recv.ToString(), string.Join(",", b.Cat)
                }));
                File.WriteAllLines(FilePath, lines, new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Write("Baselines save: " + ex.Message); }
        }

        /// <summary>The history as it was when AllScope started (saved with the session, so a restart doesn't move it).</summary>
        public List<AppBaseline> AtStart() { return _atStart.Values.Select(Clone).ToList(); }

        public void SetAtStart(List<AppBaseline> list)
        {
            _atStart.Clear();
            foreach (var b in list) if (b.Key != null) _atStart[b.Key] = Clone(b);
        }

        public void Clear()
        {
            _atStart.Clear();
            _running.Clear();
            try { if (!InMemoryOnly && File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }
    }

    /// <summary>Turns what AllScope has seen into a short list of things worth a look.</summary>
    internal static class SuggestionEngine
    {
        const long KB = 1024, MB = 1024 * 1024;
        static readonly int[] CollectionCats = { (int)Category.Advertising, (int)Category.Attribution, (int)Category.Analytics, (int)Category.Telemetry, (int)Category.Crash, (int)Category.Unknown, (int)Category.Cloud };
        static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "vivaldi.exe", "iexplore.exe", "arc.exe", "msedgewebview2.exe" };

        static string ExeName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int i = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return i >= 0 ? path.Substring(i + 1) : path;
        }

        static string Names(IEnumerable<DestView> dests, int max)
        {
            var names = dests.Select(d => d.Class.Company).Distinct().ToList();
            return string.Join(", ", names.Take(max)) + (names.Count > max ? " +" + (names.Count - max) : "");
        }

        static string PerHour(long bytes, double minutes)
        {
            if (minutes < 1) minutes = 1;
            return Theme.Bytes(bytes / minutes * 60) + " per hour of activity";
        }

        static string Duration(double minutes)
        {
            if (minutes < 90) return (int)Math.Round(minutes) + " minutes";
            return (minutes / 60).ToString("0.#") + " hours";
        }

        public static List<Suggestion> Build(Snapshot full, Dictionary<string, AppActivity> acts, Baselines baselines, Settings settings, IRemedies r, int minSessionMinutes)
        {
            var list = new List<Suggestion>();
            bool gameOnline = full.Apps.Any(a => a.App.Kind == AppKind.Game && ActivityOf(acts, a.App.Key) != null && ActivityOf(acts, a.App.Key).ActiveWithin(10));

            foreach (var av in full.Apps)
            {
                var app = av.App;
                if (app.Kind == AppKind.System || Safety.IsProtectedPath(app.ExePath)) continue;
                // its internet is already cut off by a rule: nothing left to suggest about its traffic
                if (av.InternetBlocked) continue;
                bool browser = Browsers.Contains(ExeName(app.ExePath));
                var act = ActivityOf(acts, app.Key);
                var hist = baselines.History(app.Key);
                double minutes = act != null ? Math.Max(1, act.ActiveMinutes) : 1;
                var dests = av.Dests.Values.ToList();

                // ---- trackers ----
                if (!browser)
                {
                    var trackers = dests.Where(d => d.Class.Info.IsTracker && !d.Class.IsGuess && !d.Blocked).ToList();
                    if (trackers.Count > 0)
                    {
                        var groups = trackers.Select(d => d.Class.GroupKey).Distinct().ToList();
                        bool ads = trackers.Any(d => d.Class.Cat == Category.Advertising || d.Class.Cat == Category.Attribution);
                        long sent = trackers.Sum(d => d.Sent);
                        double perHour = sent / minutes * 60;
                        var s = new Suggestion
                        {
                            Key = "trackers|" + app.Key, App = av, Sev = ads ? Severity.High : Severity.Medium, SortBytes = sent,
                            Title = app.Name + " sends data to " + groups.Count + (groups.Count == 1 ? " tracking company" : " tracking companies"),
                            Reason = string.Join("  ·  ", trackers.GroupBy(d => d.Class.Cat).OrderBy(g => (int)g.Key).Select(g => Categories.Get(g.Key).Short + ": " + Names(g, 3))),
                            Detail = "These companies collect data about how you play and the device you play on. Ad networks and marketing trackers exist to build advertising profiles, so this is the data most likely to be shared or sold. Blocking them rarely affects gameplay, although a few free games stop giving ad rewards or won't start until their ads load.",
                            NormalTitle = "How much is it sending?",
                            NormalText = "↑ " + Theme.Bytes(sent) + " to trackers this session (" + PerHour(sent, minutes) + "). " +
                                         (perHour < 512 * KB ? "That's typical for analytics and ad SDKs: small, frequent reports."
                                          : perHour < 5 * MB ? "That's on the heavy side for tracking data."
                                          : "That's a lot for tracking data. Typical SDKs send well under 1 MB an hour."),
                            Stat = "↑ " + Theme.Bytes(sent),
                        };
                        s.Servers.AddRange(trackers.OrderByDescending(d => d.Sent));
                        AddAlsoSeen(s, full, av, groups);
                        var g2 = groups;
                        s.Actions.Add(new SuggestedAction { Label = "Block " + groups.Count + (groups.Count == 1 ? " Tracker" : " Trackers"), Glyph = "shield", Primary = true, Color = Theme.Bad, Run = () => r.BlockGroups(av, g2, "trackers") });
                        s.Actions.Add(new SuggestedAction { Label = "Show on Map", Glyph = "dot", Run = () => r.ShowOnMap(app.Key) });
                        list.Add(s);
                    }
                }

                // ---- blocked trackers doing their job ----
                if (av.BlockedTrackers > 0)
                {
                    list.Add(new Suggestion
                    {
                        Key = "blocked|" + app.Key, App = av, Sev = Severity.Normal, SortBytes = av.BlockedAttempts,
                        Title = app.Name + "'s blocked trackers are being stopped",
                        Reason = av.BlockedAttempts + " requests stopped this session",
                        Detail = "Blocked lookups come back empty, so the data never leaves your PC. An app that keeps retrying is normal and doesn't hurt anything.",
                        NormalText = "Nothing to do here.",
                        Stat = av.BlockedAttempts + " stopped",
                        Actions = { new SuggestedAction { Label = "Blocks & Changes", Glyph = "block", Run = r.ShowBlocks } },
                    });
                }

                // ---- data use compared with this app's own history ----
                if (act != null && act.ActiveMinutes >= minSessionMinutes && act.Sent > 0)
                {
                    double rate = act.Sent / minutes;
                    if (hist != null && hist.Minutes >= Baselines.MinHistoryMinutes)
                    {
                        // Data-collection traffic (trackers, telemetry, crash, unknown, cloud) is judged on its own,
                        // because gameplay traffic legitimately swings from match to match.
                        double collNow = 0, collBase = 0;
                        foreach (int c in CollectionCats) { collNow += act.CatSent[c] / minutes; collBase += hist.CatPerMin(c); }
                        long collSent = CollectionCats.Sum(c => act.CatSent[c]);
                        double baseRate = Math.Max(hist.SentPerMin, 4 * KB);
                        double ratio = rate / baseRate;
                        double collRatio = collNow / Math.Max(collBase, 4 * KB);
                        string numbers = "Everything: ↑ " + Theme.Bytes(rate) + "/min now vs about " + Theme.Bytes(hist.SentPerMin) + "/min usually (" + ratio.ToString("0.0") + "×).\n" +
                                         "Tracking, telemetry and other non-game data: ↑ " + Theme.Bytes(collNow) + "/min now vs about " + Theme.Bytes(collBase) + "/min usually (" + collRatio.ToString("0.0") + "×).\n" +
                                         "Based on " + Duration(act.ActiveMinutes) + " of activity this session and " + Duration(hist.Minutes) + " before.";
                        bool collSpike = collRatio >= 3 && collSent >= 1 * MB;
                        bool totalSpike = ratio >= 3 && act.Sent >= 2 * MB;
                        if (collSpike || totalSpike)
                        {
                            int growCat = 0;
                            double best = double.MinValue;
                            for (int c = 0; c < act.CatSent.Length; c++)
                            {
                                if (collSpike && !CollectionCats.Contains(c)) continue;
                                double d = act.CatSent[c] / minutes - hist.CatPerMin(c);
                                if (d > best) { best = d; growCat = c; }
                            }
                            var cat = (Category)growCat;
                            var top = dests.Where(d => d.Class.Cat == cat).OrderByDescending(d => d.Sent).ToList();
                            if (top.Count == 0) top = dests.OrderByDescending(d => d.Sent).ToList();
                            // already handled: everything it was sending the extra data to is blocked now
                            bool handled = top.Count > 0 && top.Take(3).All(d => d.Blocked);
                            double shown = collSpike ? collRatio : ratio;
                            var s = new Suggestion
                            {
                                Key = "volume|" + app.Key, App = av, Sev = shown >= 6 ? Severity.High : Severity.Medium, SortBytes = collSpike ? collSent : act.Sent,
                                Title = collSpike
                                    ? app.Name + " is sending " + shown.ToString("0.0") + "× more " + Categories.Get(cat).Short.ToLowerInvariant() + " data than usual"
                                    : app.Name + " is uploading " + shown.ToString("0.0") + "× more than usual",
                                Reason = "Mostly " + Categories.Get(cat).Label.ToLowerInvariant() + (top.Count > 0 ? ": " + Names(top, 2) : ""),
                                Detail = "AllScope compares this session with everything it has seen from " + app.Name + " before. A jump can be harmless (a new mode, an update, uploading a clip or crash report), but it's worth checking where the extra data is going.",
                                NormalTitle = "Is this normal? Not for this app.",
                                NormalText = numbers,
                                Stat = shown.ToString("0.0") + "× usual",
                            };
                            s.Servers.AddRange(top.Take(8));
                            long recent = act.SentLastMinutes(15);
                            s.Episodic = true;
                            s.Ongoing = recent >= 512 * KB && recent / 15.0 >= 2 * baseRate;
                            var first = top.FirstOrDefault();
                            if (first != null && first.Class.Cat != Category.Services && first.Class.Cat != Category.Gameplay) { s.BlockGroup = first.Class.GroupKey; s.BlockCompany = first.Class.Company; }
                            if (first != null && !first.Blocked && first.Class.Cat != Category.Services && first.Class.Cat != Category.Gameplay)
                            {
                                string gk = first.Class.GroupKey;
                                s.Actions.Add(new SuggestedAction { Label = "Block " + first.Class.Company + " for This App", Glyph = "block", Primary = true, Color = Theme.Bad, Run = () => r.BlockForApp(gk, app) });
                            }
                            s.Actions.Add(new SuggestedAction { Label = "Show on Map", Glyph = "dot", Run = () => r.ShowOnMap(app.Key) });
                            s.Actions.Add(new SuggestedAction { Label = "Block Internet", Glyph = "block", Run = () => r.BlockApp(app) });
                            s.Actions.Add(new SuggestedAction { Label = "End Task", Glyph = "x", Run = () => r.EndTask(app) });
                            if (!handled) list.Add(s);
                        }
                        else
                        {
                            double worst = Math.Max(ratio, collRatio);
                            bool bitHigh = worst >= 2;
                            list.Add(new Suggestion
                            {
                                Key = "volume|" + app.Key, App = av, Sev = bitHigh ? Severity.Low : Severity.Normal, SortBytes = act.Sent,
                                Title = bitHigh ? app.Name + " is sending a bit more than usual" : app.Name + "'s data use looks normal",
                                Reason = ratio.ToString("0.0") + "× its usual upload  ·  " + collRatio.ToString("0.0") + "× its usual non-game data",
                                Detail = bitHigh ? "Higher than its usual range, but not by enough to worry about yet." : "Within its usual range compared with earlier sessions.",
                                NormalText = numbers,
                                Stat = worst.ToString("0.0") + "× usual",
                                Actions = { new SuggestedAction { Label = "Show on Map", Glyph = "dot", Run = () => r.ShowOnMap(app.Key) } },
                            });
                        }
                    }
                    else if (av.IsGameLike)
                    {
                        double have = (hist != null ? hist.Minutes : 0) + act.ActiveMinutes;
                        list.Add(new Suggestion
                        {
                            Key = "learning|" + app.Key, App = av, Sev = Severity.Learning, SortBytes = act.Sent,
                            Title = "Learning what's normal for " + app.Name,
                            Reason = (int)Math.Min(have, Baselines.MinHistoryMinutes) + " of " + (int)Baselines.MinHistoryMinutes + " active minutes recorded",
                            Detail = "AllScope remembers how much each app usually sends (just totals per kind of server, nothing else). Once it has about " + (int)Baselines.MinHistoryMinutes + " minutes of activity from earlier sessions, it will tell you when " + app.Name + " sends more than usual.",
                            NormalText = "This session so far: ↑ " + Theme.Bytes(act.Sent) + " over " + Duration(act.ActiveMinutes) + " of activity (" + Theme.Bytes(rate) + "/min).",
                            Stat = "↑ " + Theme.Bytes(act.Sent),
                        });
                    }
                }

                // ---- big one-way uploads to specific places ----
                long recent15 = act != null ? act.SentLastMinutes(15) : 0;
                var bigTracker = dests.Where(d => !d.Blocked && d.Class.Info.IsTracker && d.Sent >= 1 * MB).ToList();
                if (bigTracker.Count > 0)
                    list.Add(UploadSuggestion("bigtracker|" + app.Key, av, Severity.High, bigTracker,
                        app.Name + " uploaded " + Theme.Bytes(bigTracker.Sum(d => d.Sent)) + " to " + Names(bigTracker, 2),
                        "Tracking SDKs normally send small reports. More than a megabyte to an ad or analytics company is unusual and worth blocking.", r, app, recent15));
                var heavyTelemetry = dests.Where(d => !d.Blocked && d.Class.Cat == Category.Telemetry && d.Sent >= 5 * MB).ToList();
                if (heavyTelemetry.Count > 0)
                    list.Add(UploadSuggestion("heavytelemetry|" + app.Key, av, Severity.Medium, heavyTelemetry,
                        "Heavy telemetry from " + app.Name + ": " + Theme.Bytes(heavyTelemetry.Sum(d => d.Sent)),
                        "Telemetry is usually a few hundred KB to a few MB per session. This is more than that, often from detailed performance or crash data.", r, app, recent15));
                var oneWay = dests.Where(d => !d.Blocked && (d.Class.Cat == Category.Unknown || d.Class.Cat == Category.Cloud) && d.Sent >= 5 * MB && d.Sent > 3 * d.Recv).ToList();
                if (oneWay.Count > 0)
                    list.Add(UploadSuggestion("oneway|" + app.Key, av, Severity.Medium, oneWay,
                        app.Name + " sent " + Theme.Bytes(oneWay.Sum(d => d.Sent)) + " one way to " + (oneWay.Count == 1 ? oneWay[0].Display : oneWay.Count + " servers"),
                        "It's sending far more than it receives to a server AllScope can't identify. That's normal for uploading clips, screenshots, crash dumps or cloud saves, so check whether you did any of that.", r, app, recent15));

                // ---- uploading in the background ----
                if (act != null && (app.Kind == AppKind.Launcher || app.Kind == AppKind.AntiCheat) && !gameOnline && act.SentLastMinutes(10) >= 2 * MB)
                {
                    long last = act.SentLastMinutes(10);
                    list.Add(new Suggestion
                    {
                        Key = "background|" + app.Key, App = av, Sev = Severity.Medium, SortBytes = last,
                        Episodic = true,
                        Title = app.Name + " is uploading while no game is running",
                        Reason = "↑ " + Theme.Bytes(last) + " in the last 10 minutes",
                        Detail = "No game has been online for 10 minutes, but " + app.Name + " is still sending data. Launchers do sync cloud saves and screenshots, but a big steady upload with nothing running is worth a look.",
                        NormalText = "Sent in the last 10 minutes: " + Theme.Bytes(last) + ".",
                        Stat = "↑ " + Theme.Bytes(last),
                        Actions =
                        {
                            new SuggestedAction { Label = "Show on Map", Glyph = "dot", Primary = true, Run = () => r.ShowOnMap(app.Key) },
                            new SuggestedAction { Label = "Block Internet", Glyph = "block", Run = () => r.BlockApp(app) },
                            new SuggestedAction { Label = "End Task", Glyph = "x", Run = () => r.EndTask(app) },
                        },
                    });
                }

                // ---- telemetry (optional to block) ----
                if (!browser)
                {
                    var telemetry = dests.Where(d => d.Class.Cat == Category.Telemetry && !d.Blocked && d.Sent > 0).ToList();
                    if (telemetry.Count > 0)
                    {
                        var groups = telemetry.Select(d => d.Class.GroupKey).Distinct().ToList();
                        long sent = telemetry.Sum(d => d.Sent);
                        var s = new Suggestion
                        {
                            Key = "telemetry|" + app.Key, App = av, Sev = Severity.Low, SortBytes = sent,
                            Title = app.Name + " sends telemetry to " + Names(telemetry, 2),
                            Reason = "↑ " + Theme.Bytes(sent) + " of usage and diagnostics data",
                            Detail = "Diagnostics and usage data for the developer, engine or platform. It isn't an ad business, but it's still data about you and your PC. Blocking it is usually safe; if a launcher or online mode complains afterwards, unblock it.",
                            NormalTitle = "How much is it sending?",
                            NormalText = "↑ " + Theme.Bytes(sent) + " this session (" + PerHour(sent, minutes) + "). " + (sent / minutes * 60 < 2 * MB ? "A normal amount for telemetry." : "More than most games send."),
                            Stat = "↑ " + Theme.Bytes(sent),
                        };
                        s.Servers.AddRange(telemetry.OrderByDescending(d => d.Sent));
                        var g2 = groups;
                        s.Actions.Add(new SuggestedAction { Label = "Block Telemetry", Glyph = "shield", Primary = true, Color = Theme.Warn, Run = () => r.BlockGroups(av, g2, "telemetry") });
                        s.Actions.Add(new SuggestedAction { Label = "Show on Map", Glyph = "dot", Run = () => r.ShowOnMap(app.Key) });
                        list.Add(s);
                    }
                }

                // ---- servers AllScope couldn't identify ----
                var unknown = dests.Where(d => d.Class.Cat == Category.Unknown && !d.Blocked && d.Sent >= 50 * KB).OrderByDescending(d => d.Sent).ToList();
                if (unknown.Count > 0 && !browser)
                {
                    var s = new Suggestion
                    {
                        Key = "unknown|" + app.Key, App = av, Sev = Severity.Low, SortBytes = unknown.Sum(d => d.Sent),
                        Title = unknown.Count == 1 ? app.Name + " talks to an unrecognized server" : app.Name + " talks to " + unknown.Count + " unrecognized servers",
                        Reason = string.Join(", ", unknown.Take(3).Select(d => d.Display)),
                        Detail = "Usually this is the game's own backend under a different name, but AllScope couldn't confirm who runs it. Look it up to see what the company is.",
                        NormalText = "↑ " + Theme.Bytes(unknown.Sum(d => d.Sent)) + " sent, ↓ " + Theme.Bytes(unknown.Sum(d => d.Recv)) + " received.",
                        Stat = "↑ " + Theme.Bytes(unknown.Sum(d => d.Sent)),
                    };
                    s.Servers.AddRange(unknown);
                    string host = unknown[0].Display;
                    s.Actions.Add(new SuggestedAction { Label = "Look Up " + Classifier.BaseDomain(host), Glyph = "dot", Primary = true, Run = () => r.LookUp(host) });
                    string gk = unknown[0].Class.GroupKey;
                    s.Actions.Add(new SuggestedAction { Label = "Block It for This App", Glyph = "block", Run = () => r.BlockForApp(gk, app) });
                    list.Add(s);
                }

                // ---- cloud servers: explain when that's expected ----
                string hostingNote = KnownHosting.NoteFor(app.Name);
                var ownCloud = dests.Where(d => d.Class.Cat == Category.Services && (d.Class.Company ?? "").StartsWith(app.Name + " (on ", StringComparison.Ordinal)).ToList();
                if (hostingNote != null && ownCloud.Count > 0)
                {
                    var s = new Suggestion
                    {
                        Key = "hosting|" + app.Key, App = av, Sev = Severity.Normal, SortBytes = ownCloud.Sum(d => d.Sent + d.Recv),
                        Title = app.Name + " uses " + string.Join(" and ", ownCloud.Select(d => d.Class.Company.Substring(app.Name.Length + 5).TrimEnd(')')).Distinct()) + ". That's expected",
                        Reason = "These are " + app.Name + "'s own servers",
                        Detail = hostingNote + " Blocking these would break " + app.Name + ".",
                        NormalText = "↑ " + Theme.Bytes(ownCloud.Sum(d => d.Sent)) + " sent, ↓ " + Theme.Bytes(ownCloud.Sum(d => d.Recv)) + " received. Nothing to do here.",
                        Stat = "expected",
                    };
                    s.Servers.AddRange(ownCloud.OrderByDescending(d => d.Sent + d.Recv));
                    list.Add(s);
                }
                var cloud = dests.Where(d => d.Class.Cat == Category.Cloud && !d.Blocked).ToList();
                if (cloud.Count > 0)
                {
                    long cs = cloud.Sum(d => d.Sent), cr = cloud.Sum(d => d.Recv);
                    bool downloading = cr >= cs;
                    var s = new Suggestion
                    {
                        Key = "cloud|" + app.Key, App = av, Sev = downloading || cs < 1 * MB ? Severity.Normal : Severity.Low, SortBytes = cs + cr,
                        Title = app.Name + " uses rented cloud servers (" + Names(cloud, 2) + ")",
                        Reason = downloading ? "Mostly downloading, typical for content and updates" : "Mostly uploading: check the hostnames",
                        Detail = "Cloud and CDN companies rent servers to everyone, so the real customer is hidden. When an app mostly downloads from them, it's almost always the app's own content: updates, images, voice relays or game data. " +
                                 (downloading ? "Blocking them would likely break things." : "Uploads to cloud servers are usually the app's own backend (saves, clips, stats); the hostnames are the best clue to who's behind it."),
                        NormalText = "↑ " + Theme.Bytes(cs) + " sent, ↓ " + Theme.Bytes(cr) + " received." + (downloading ? " That's a normal pattern." : ""),
                        Stat = downloading ? "normal" : "↑ " + Theme.Bytes(cs),
                    };
                    s.Servers.AddRange(cloud.OrderByDescending(d => d.Sent + d.Recv));
                    list.Add(s);
                }
            }

            list.RemoveAll(s => settings.Dismissed.Contains(s.Key));
            list.Sort((a, b) =>
            {
                int c = ((int)a.Sev).CompareTo((int)b.Sev);
                return c != 0 ? c : b.SortBytes.CompareTo(a.SortBytes);
            });
            return list;
        }

        static AppActivity ActivityOf(Dictionary<string, AppActivity> acts, string key)
        {
            AppActivity a;
            return acts.TryGetValue(key, out a) ? a : null;
        }

        static void AddAlsoSeen(Suggestion s, Snapshot full, AppView self, List<string> groups)
        {
            var set = new HashSet<string>(groups);
            foreach (var other in full.Apps)
                if (other != self && other.Dests.Values.Any(d => set.Contains(d.Class.GroupKey)))
                    s.AlsoSeenIn.Add(other.App.Name);
        }

        static Suggestion UploadSuggestion(string key, AppView av, Severity sev, List<DestView> dests, string title, string detail, IRemedies r, AppGroup app, long recentSent)
        {
            long sent = dests.Sum(d => d.Sent), recv = dests.Sum(d => d.Recv);
            var s = new Suggestion
            {
                Key = key, App = av, Sev = sev, SortBytes = sent, Title = title,
                Reason = string.Join(", ", dests.Take(3).Select(d => d.Display)),
                Detail = detail,
                NormalText = "↑ " + Theme.Bytes(sent) + " sent vs ↓ " + Theme.Bytes(recv) + " received" + (recv > 0 ? " (" + (sent / (double)Math.Max(1, recv)).ToString("0.#") + " to 1)" : "") + ".",
                Stat = "↑ " + Theme.Bytes(sent),
            };
            s.Servers.AddRange(dests.OrderByDescending(d => d.Sent));
            var first = dests.OrderByDescending(d => d.Sent).First();
            string gk = first.Class.GroupKey;
            s.Episodic = true;
            s.Ongoing = recentSent >= 256 * KB;
            if (first.Class.Cat != Category.Gameplay) { s.BlockGroup = gk; s.BlockCompany = first.Class.Company; }
            s.Actions.Add(new SuggestedAction { Label = "Block " + first.Class.Company + " for This App", Glyph = "block", Primary = true, Color = Theme.Bad, Run = () => r.BlockForApp(gk, app) });
            if (first.Class.Cat != Category.Gameplay && first.Display.Contains("."))
            {
                string host = first.Display;
                s.Actions.Add(new SuggestedAction { Label = "Look It Up", Glyph = "dot", Run = () => r.LookUp(host) });
            }
            s.Actions.Add(new SuggestedAction { Label = "Show on Map", Glyph = "dot", Run = () => r.ShowOnMap(app.Key) });
            return s;
        }
    }
}
