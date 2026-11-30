using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AllScope
{
    /// <summary>
    /// Changes AllScope made outside of blocking (blocks have their own store): startup entries it turned off
    /// and Connection fixes it ran. Kept so the Blocks &amp; changes tab can list them and undo them later,
    /// even after a restart.
    /// </summary>
    internal sealed class ChangeEntry
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        public string Kind = "";          // "startup" or "fix"
        public string Title = "";
        public string Detail = "";
        public DateTime When = DateTime.Now;
        public DateTime? UndoneAt;
        // startup entries
        public string StartupName = "", StartupSource = "", ApprovedKey = "";
        public bool NeedsAdmin;
        // connection fixes
        public string FixKey = "";
        public bool HasUndo;

        static string C(string s) { return (s ?? "").Replace("\t", " ").Replace("\r", " ").Replace("\n", " "); }

        public string Serialize()
        {
            return string.Join("\t", new[] { "v1", Id, Kind, C(Title), C(Detail), When.ToString("o"), UndoneAt.HasValue ? UndoneAt.Value.ToString("o") : "",
                C(StartupName), C(StartupSource), C(ApprovedKey), NeedsAdmin ? "1" : "0", C(FixKey), HasUndo ? "1" : "0" });
        }

        public static ChangeEntry Parse(string line)
        {
            var p = line.Split('\t');
            if (p.Length < 13 || p[0] != "v1") return null;
            var e = new ChangeEntry { Id = p[1], Kind = p[2], Title = p[3], Detail = p[4], StartupName = p[7], StartupSource = p[8], ApprovedKey = p[9], NeedsAdmin = p[10] == "1", FixKey = p[11], HasUndo = p[12] == "1" };
            DateTime t;
            if (DateTime.TryParse(p[5], null, System.Globalization.DateTimeStyles.RoundtripKind, out t)) e.When = t;
            if (p[6].Length > 0 && DateTime.TryParse(p[6], null, System.Globalization.DateTimeStyles.RoundtripKind, out t)) e.UndoneAt = t;
            return e;
        }
    }

    internal sealed class ChangeLog
    {
        readonly List<ChangeEntry> _items = new List<ChangeEntry>();
        readonly object _lock = new object();
        public int Version { get; private set; }
        /// <summary>Demo mode: keep everything in memory, never touch the file.</summary>
        public bool Simulate;

        static string FilePath { get { return Path.Combine(AppPaths.DataDir, "changes.txt"); } }

        public void Load()
        {
            if (Simulate) return;
            try
            {
                if (!File.Exists(FilePath)) return;
                lock (_lock)
                {
                    _items.Clear();
                    foreach (var l in File.ReadAllLines(FilePath, Encoding.UTF8)) { var e = ChangeEntry.Parse(l); if (e != null) _items.Add(e); }
                    Version++;
                }
            }
            catch (Exception ex) { Log.Write("Change log load: " + ex.Message); }
        }

        void Save()
        {
            if (Simulate) return;
            try
            {
                List<string> lines;
                lock (_lock)
                {
                    // keep it tidy: everything still in effect, plus the last 50 things that were undone
                    var undone = _items.Where(e => e.UndoneAt.HasValue).OrderByDescending(e => e.UndoneAt).Skip(50).ToList();
                    foreach (var u in undone) _items.Remove(u);
                    lines = _items.Select(e => e.Serialize()).ToList();
                }
                File.WriteAllLines(FilePath, lines, Encoding.UTF8);
            }
            catch (Exception ex) { Log.Write("Change log save: " + ex.Message); }
        }

        public List<ChangeEntry> Items() { lock (_lock) return _items.ToList(); }

        public void Add(ChangeEntry e)
        {
            lock (_lock) { _items.Add(e); Version++; }
            Save();
        }

        public void MarkUndone(ChangeEntry e)
        {
            lock (_lock) { e.UndoneAt = DateTime.Now; Version++; }
            Save();
        }

        public void Remove(ChangeEntry e)
        {
            lock (_lock) { _items.Remove(e); Version++; }
            Save();
        }

        /// <summary>A startup entry was switched off or on by AllScope.</summary>
        public void StartupChanged(string name, string source, string approvedKey, bool needsAdmin, bool enabled)
        {
            ChangeEntry open;
            lock (_lock) open = _items.LastOrDefault(e => e.Kind == "startup" && !e.UndoneAt.HasValue && string.Equals(e.ApprovedKey, approvedKey, StringComparison.OrdinalIgnoreCase) && string.Equals(e.StartupName, name, StringComparison.OrdinalIgnoreCase));
            if (enabled) { if (open != null) MarkUndone(open); return; }
            if (open != null) return;
            Add(new ChangeEntry
            {
                Kind = "startup", Title = name + " no longer starts with Windows", Detail = "Startup entry turned off (" + source + "). Same switch as Task Manager > Startup apps.",
                StartupName = name, StartupSource = source, ApprovedKey = approvedKey, NeedsAdmin = needsAdmin, HasUndo = true
            });
        }

        /// <summary>A Connection fix (or its undo) was run.</summary>
        public void FixRan(string key, string title, string what, bool hasUndo, bool undo)
        {
            ChangeEntry open;
            lock (_lock) open = _items.LastOrDefault(e => e.Kind == "fix" && e.FixKey == key && !e.UndoneAt.HasValue);
            if (undo) { if (open != null) MarkUndone(open); return; }
            if (open != null) { lock (_lock) { open.When = DateTime.Now; Version++; } Save(); return; }
            Add(new ChangeEntry { Kind = "fix", Title = title, Detail = what, FixKey = key, HasUndo = hasUndo });
        }
    }
}
