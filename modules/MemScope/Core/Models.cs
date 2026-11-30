using System;
using System.Collections.Generic;
using System.Threading;

namespace MemScope.Core
{
    /// <summary>System-wide memory state at one moment. Byte values; -1 = unknown.</summary>
    public struct SysMem
    {
        public long TimeMs;
        public long TotalPhys, AvailPhys;           // "Available" = free + standby (cache that can be reused instantly)
        public long CommitUsed, CommitLimit;        // committed virtual memory vs RAM + page file
        public long Cache;                          // system file cache
        public long Standby, Modified, Free;        // physical page lists (PDH); -1 if unknown
        public long PoolPaged, PoolNonpaged;        // kernel memory (drivers)
        public long Compressed;                     // Memory Compression store (working set)
        public float HardFaultsPerSec;              // pages read from disk per second (paging → stutter)
        public float PagefileUsePct;
        public int Processes, Handles;
        public int ForegroundPid;
        public int UserIdleSec;                     // seconds since last keyboard/mouse input

        public long InUse { get { return TotalPhys - AvailPhys; } }
        public double AvailPct { get { return TotalPhys > 0 ? 100.0 * AvailPhys / TotalPhys : 0; } }
        public double CommitPct { get { return CommitLimit > 0 ? 100.0 * CommitUsed / CommitLimit : 0; } }
    }

    /// <summary>One process instance (a pid with its start time) seen during the session.</summary>
    public sealed class ProcInstance
    {
        public int Index;
        public string Key = "";          // name|pid|createMs
        public int Pid;
        public long CreateMs;
        public string Name = "";         // e.g. chrome (no .exe)
        public string Path = "";
        public string Description = "";  // file description, e.g. "Google Chrome"
        public string Company = "";
        public string Services = "";     // service names hosted (svchost etc.)
        public int SessionId;
        public long FirstMs, LastMs;
        public string Group { get { return KnownApps.Family(Name); } }
        public string DisplayName { get { return string.IsNullOrEmpty(Description) ? Name : Description; } }
    }

    public struct ProcSample
    {
        public int Inst;
        public long TimeMs;
        public long Private;      // private committed bytes (what a leak grows)
        public long WorkingSet;   // physical RAM currently used
        public int Handles;
        public int Gdi, User;     // GDI/USER objects (-1 unknown)
        public float Cpu;         // % of total CPU, NaN unknown
        public byte Flags;        // 1 = owns the foreground window (and user active), 2 = has a visible window
        public bool Foreground { get { return (Flags & 1) != 0; } }
        public bool HasWindow { get { return (Flags & 2) != 0; } }
    }

    public struct PoolSample
    {
        public long TimeMs;
        public string Tag;
        public long Paged, Nonpaged;
    }

    public sealed class StartupItem
    {
        public string Name = "";
        public string Command = "";
        public string ExePath = "";
        public string Source = "";       // HKCU Run, HKLM Run, HKLM Run (32-bit), Startup folder (user), Startup folder (all users)
        public string ApprovedKey = "";  // StartupApproved key used by Task Manager for enable/disable
        public bool Enabled = true;
        public bool NeedsAdmin;
    }

    public sealed class ActionMark
    {
        public long TimeMs;
        public string What = "";
    }

    public sealed class ChunkedList<T>
    {
        private const int ChunkBits = 12;
        private const int ChunkSize = 1 << ChunkBits;
        private T[][] _chunks = new T[16][];
        private int _count;
        public int Count { get { return Volatile.Read(ref _count); } }
        public T this[int index] { get { return _chunks[index >> ChunkBits][index & (ChunkSize - 1)]; } }
        public void Add(T item)
        {
            int c = _count, ci = c >> ChunkBits;
            if (ci >= _chunks.Length) { var b = new T[_chunks.Length * 2][]; Array.Copy(_chunks, b, _chunks.Length); _chunks = b; }
            if (_chunks[ci] == null) _chunks[ci] = new T[ChunkSize];
            _chunks[ci][c & (ChunkSize - 1)] = item;
            Volatile.Write(ref _count, c + 1);
        }
    }

    public sealed class MemSession
    {
        public string Name = "";
        public string FolderPath = "";
        public bool IsExample;
        public string ExampleDescription = "";
        public long StartMs;
        public int UtcOffsetMinutes;
        public int IntervalMs = 15000;
        public long TotalPhys;
        public string Machine = "";

        public readonly ChunkedList<SysMem> Sys = new ChunkedList<SysMem>();
        public readonly ChunkedList<ProcSample> Samples = new ChunkedList<ProcSample>();
        public readonly ChunkedList<PoolSample> Pool = new ChunkedList<PoolSample>();
        public readonly object Sync = new object();
        public readonly List<ProcInstance> Instances = new List<ProcInstance>();
        public readonly Dictionary<string, ProcInstance> ByKey = new Dictionary<string, ProcInstance>();
        public readonly List<StartupItem> Startup = new List<StartupItem>();
        public readonly List<ActionMark> Actions = new List<ActionMark>();
        public readonly Dictionary<string, string> PoolTagDrivers = new Dictionary<string, string>(); // tag -> "driver.sys, other.sys"

        public ProcInstance GetOrAdd(string name, int pid, long createMs, Func<ProcInstance> make)
        {
            string key = name + "|" + pid + "|" + createMs;
            lock (Sync)
            {
                ProcInstance p;
                if (ByKey.TryGetValue(key, out p)) return p;
                p = make();
                p.Key = key; p.Name = name; p.Pid = pid; p.CreateMs = createMs; p.Index = Instances.Count;
                Instances.Add(p);
                ByKey[key] = p;
                return p;
            }
        }

        public List<ProcInstance> InstancesSnapshot() { lock (Sync) return new List<ProcInstance>(Instances); }
        public List<StartupItem> StartupSnapshot() { lock (Sync) return new List<StartupItem>(Startup); }
        public List<ActionMark> ActionsSnapshot() { lock (Sync) return new List<ActionMark>(Actions); }

        public DateTime ToLocal(long ms) { return new DateTime(1970, 1, 1).AddMilliseconds(ms).AddMinutes(UtcOffsetMinutes); }
    }

    public static class TimeUtil
    {
        public static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        public static long ToMs(DateTime utc) { return (long)(utc.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        public static string Duration(double seconds)
        {
            if (seconds < 90) return Math.Round(seconds) + " s";
            if (seconds < 5400) return Math.Round(seconds / 60.0) + " min";
            if (seconds < 172800) return Math.Round(seconds / 3600.0, 1) + " h";
            return Math.Round(seconds / 86400.0, 1) + " days";
        }
        public static string Bytes(double b)
        {
            if (b < 0) return "?";
            if (b >= 1L << 30) return (b / (1L << 30)).ToString(b >= 10L << 30 ? "0" : "0.0") + " GB";
            if (b >= 1L << 20) return (b / (1L << 20)).ToString("0") + " MB";
            return (b / 1024).ToString("0") + " KB";
        }
    }
}
