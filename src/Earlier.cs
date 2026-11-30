using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AllScope
{
    /// <summary>One stretch of something episodic (a data spike, a big upload): when, how much, where to, what else was busy.</summary>
    internal sealed class EarlierEvent
    {
        public string Key = "", AppKey = "", AppName = "", Title = "", Reason = "", Stat = "", Servers = "", Others = "", BlockGroup = "", BlockCompany = "";
        public DateTime Start, LastActive;
        public bool Open;
        /// <summary>Which time this is for the same suggestion (1 = first).</summary>
        public int Times = 1;
    }

    /// <summary>
    /// Keeps episodic suggestions after they stop, so a data spike you didn't see live is still on record (with what was
    /// going on at the time) instead of sitting in Suggestions as a warning forever. Saved in earlier.txt, 14 days.
    /// </summary>
    internal sealed class EarlierLog
    {
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        public const int KeepDays = 14;
        /// <summary>A repeat within this many minutes of the last activity is the same stretch carrying on.</summary>
        public const int JoinMinutes = 20;
        readonly List<EarlierEvent> _items = new List<EarlierEvent>();
        bool _loaded, _dirty;
        public string FilePath = Path.Combine(AppPaths.DataDir, "earlier.txt");
        /// <summary>Clock, replaceable by tests.</summary>
        public Func<DateTime> Now = () => DateTime.Now;

        public IReadOnlyList<EarlierEvent> Items { get { Load(); return _items; } }

        public void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var p = line.Split('\t');
                    if (p.Length < 14) continue;
                    var e = new EarlierEvent
                    {
                        Key = U(p[0]), AppKey = U(p[1]), AppName = U(p[2]), Title = U(p[3]), Reason = U(p[4]), Stat = U(p[5]),
                        Servers = U(p[6]), Others = U(p[7]), BlockGroup = U(p[8]), BlockCompany = U(p[9]),
                        Start = new DateTime(long.Parse(p[10], IC)), LastActive = new DateTime(long.Parse(p[11], IC)),
                        Open = false,   // whatever was open when AllScope closed has stopped as far as we know
                        Times = int.Parse(p[13], IC),
                    };
                    if ((Now() - e.LastActive).TotalDays <= KeepDays) _items.Add(e);
                }
            }
            catch (Exception ex) { Log.Write("Earlier: couldn't read " + FilePath + ": " + ex.Message); }
        }

        public void Save()
        {
            if (!_dirty) return;
            _dirty = false;
            try
            {
                var sb = new StringBuilder();
                foreach (var e in _items)
                    sb.Append(string.Join("\t", E(e.Key), E(e.AppKey), E(e.AppName), E(e.Title), E(e.Reason), E(e.Stat), E(e.Servers), E(e.Others), E(e.BlockGroup), E(e.BlockCompany),
                        e.Start.Ticks.ToString(IC), e.LastActive.Ticks.ToString(IC), e.Open ? "1" : "0", e.Times.ToString(IC))).Append('\n');
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch (Exception ex) { Log.Write("Earlier: couldn't save: " + ex.Message); }
        }

        static string E(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", ""); }
        static string U(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { char c = s[++i]; sb.Append(c == 't' ? '\t' : c == 'n' ? '\n' : c); }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        /// <summary>The suggestion is happening now: start a stretch, or extend the one in progress.</summary>
        public EarlierEvent Seen(Suggestion s, string appKey, string appName, string servers, string others)
        {
            Load();
            var now = Now();
            var e = _items.LastOrDefault(x => x.Key == s.Key && x.Start != DateTime.MinValue && (x.Open || (now - x.LastActive).TotalMinutes <= JoinMinutes));
            if (e == null)
            {
                int before = _items.Where(x => x.Key == s.Key).Select(x => x.Times).DefaultIfEmpty(0).Max();
                e = new EarlierEvent { Key = s.Key, Start = now, Times = before + 1 };
                _items.Add(e);
            }
            e.Open = true;
            e.LastActive = now;
            e.AppKey = appKey ?? ""; e.AppName = appName ?? "";
            e.Title = s.Title ?? ""; e.Reason = s.Reason ?? ""; e.Stat = s.Stat ?? "";
            if (!string.IsNullOrEmpty(servers)) e.Servers = servers;
            if (!string.IsNullOrEmpty(others)) e.Others = others;
            e.BlockGroup = s.BlockGroup ?? ""; e.BlockCompany = s.BlockCompany ?? "";
            _dirty = true;
            return e;
        }

        /// <summary>Closes every stretch whose suggestion isn't happening any more.</summary>
        public void CloseAllExcept(ICollection<string> ongoingKeys)
        {
            Load();
            foreach (var e in _items)
                if (e.Open && !ongoingKeys.Contains(e.Key)) { e.Open = false; _dirty = true; }
            int drop = _items.RemoveAll(e => (Now() - e.LastActive).TotalDays > KeepDays);
            if (drop > 0) _dirty = true;
        }

        public List<EarlierEvent> Closed() { Load(); return _items.Where(e => !e.Open).OrderByDescending(e => e.LastActive).ToList(); }

        public List<EarlierEvent> Before(string key) { Load(); return _items.Where(e => e.Key == key && !e.Open).OrderByDescending(e => e.LastActive).ToList(); }

        public void Forget(EarlierEvent e) { Load(); if (_items.Remove(e)) _dirty = true; }

        public void Clear() { Load(); if (_items.Count > 0) { _items.Clear(); _dirty = true; } }

        // ------------------------------------------------------------------ wording

        /// <summary>"Mon 2:10 PM to 2:35 PM (25 min)".</summary>
        public static string When(EarlierEvent e)
        {
            var now = DateTime.Now;
            if (e.Start == DateTime.MinValue) return "earlier, before " + e.LastActive.ToString("ddd h:mm tt", IC);
            string day = e.Start.Date == now.Date ? "Today" : e.Start.Date == now.Date.AddDays(-1) ? "Yesterday" : e.Start.ToString("ddd MMM d", IC);
            double mins = Math.Max(1, (e.LastActive - e.Start).TotalMinutes);
            string end = e.LastActive.Date == e.Start.Date ? e.LastActive.ToString("h:mm tt", IC) : e.LastActive.ToString("ddd h:mm tt", IC);
            return day + " " + e.Start.ToString("h:mm tt", IC) + " to " + end + " (" + (mins < 90 ? Math.Round(mins) + " min" : (mins / 60).ToString("0.#", IC) + " h") + ")";
        }

        /// <summary>The live title, told in the past ("is uploading" → "was uploading").</summary>
        public static string PastTitle(string t)
        {
            return (t ?? "").Replace(" is uploading ", " was uploading ").Replace(" is sending ", " was sending ").Replace(" is still ", " was still ");
        }
    }
}
