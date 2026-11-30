using System;
using System.Collections.Generic;
using System.Threading;

namespace DropScope.Core
{
    /// <summary>What a monitored address represents in the path from this PC to the internet.</summary>
    public enum TargetRole
    {
        Loopback,   // 127.0.0.1 - tests this PC's own network stack / system stalls
        MeshNode,   // first device the PC's cable plugs into (mesh node, switch)
        Gateway,    // main router (default gateway)
        LanDevice,  // optional comparison device on the LAN (informational only)
        IspHop,     // first router(s) inside the ISP network (from traceroute)
        Internet,   // well-known public targets (Cloudflare, Google, Quad9...)
        Service     // an app/game service you care about (Steam, Discord, Zoom...): shown, but not used to place faults
    }

    public enum ConnectionType { EthernetViaMesh, EthernetToRouter, EthernetViaSwitch, WiFi }
    public enum BackhaulType { Wireless, WiredEthernet, MocaOrPowerline, None }
    public enum IspType { Fiber, Cable, Dsl, FixedWireless, Satellite, Other }

    public sealed class Topology
    {
        public ConnectionType Connection = ConnectionType.EthernetViaMesh;
        public BackhaulType Backhaul = BackhaulType.Wireless;
        public IspType Isp = IspType.Fiber;

        public Topology Clone() { return (Topology)MemberwiseClone(); }

        public string FirstDeviceName
        {
            get
            {
                switch (Connection)
                {
                    case ConnectionType.EthernetViaSwitch: return "switch / wall jack";
                    case ConnectionType.EthernetViaMesh: return "mesh node";
                    default: return "first device";
                }
            }
        }
    }

    /// <summary>Common services offered (unticked) in Setup, so you can watch the ones you use.</summary>
    public static class CommonServices
    {
        public static readonly KeyValuePair<string, string>[] All =
        {
            new KeyValuePair<string, string>("Steam", "store.steampowered.com"),
            new KeyValuePair<string, string>("Discord", "discord.com"),
            new KeyValuePair<string, string>("Zoom", "zoom.us"),
            new KeyValuePair<string, string>("Microsoft Teams", "teams.microsoft.com"),
            new KeyValuePair<string, string>("Xbox network", "xbox.com"),
            new KeyValuePair<string, string>("PlayStation Network", "playstation.com"),
            new KeyValuePair<string, string>("Epic Games", "epicgames.com"),
            new KeyValuePair<string, string>("Riot Games", "riotgames.com"),
            new KeyValuePair<string, string>("Battle.net", "battle.net"),
            new KeyValuePair<string, string>("EA", "ea.com"),
            new KeyValuePair<string, string>("Twitch", "twitch.tv"),
            new KeyValuePair<string, string>("YouTube", "youtube.com"),
            new KeyValuePair<string, string>("Netflix", "netflix.com"),
            new KeyValuePair<string, string>("Spotify", "spotify.com"),
        };
    }

    public sealed class TargetInfo
    {
        public string Id = "";
        public string Label = "";
        public string Address = "";
        public TargetRole Role;
        public bool Enabled = true;
        /// <summary>Hardware (MAC) address, learned from the neighbor table when the device answers. Lets AllScope find it again if its IP changes.</summary>
        public string Mac = "";

        public TargetInfo() { }
        public TargetInfo(string id, TargetRole role, string label, string address)
        { Id = id; Role = role; Label = label; Address = address; }

        public override string ToString() { return Label + " (" + Address + ")"; }
    }

    /// <summary>Static facts about the PC's network adapter, captured at session start.</summary>
    public sealed class NicInfo
    {
        public string Id = "";              // Windows interface GUID
        public string Name = "";            // e.g. "Ethernet"
        public string Description = "";     // e.g. "Intel(R) Ethernet Controller I225-V"
        public string Mac = "";
        public string DriverProvider = "";
        public string DriverVersion = "";
        public string DriverDate = "";
        public string ServiceName = "";     // driver service = Windows event log provider name (e.g. e2fnexpress)
        public double StartSpeedMbps;
        public bool IsWireless;
        public bool? EeeEnabled;            // Energy Efficient Ethernet / Green Ethernet
        public bool? EeeAvailable;          // false: this adapter's driver has no such setting at all (nothing to turn off)
        public bool? PowerSavingAllowed;    // "Allow the computer to turn off this device to save power"
        public string SpeedDuplexSetting = "";
        public Dictionary<string, string> AdvancedSettings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>One per tick (normally one per second): state of the PC's adapter and load.</summary>
    public struct SysSample
    {
        public const byte LinkDown = 0, LinkUp = 1, AdapterMissing = 2, Unknown = 255;
        public byte Link;
        public float LinkMbps;
        public float RxMbps;
        public float TxMbps;
        public int InErrors;     // delta since previous tick
        public int InDiscards;
        public int OutErrors;
        public int OutDiscards;
        public float Cpu;        // 0..100, NaN if unknown

        public static SysSample Empty()
        {
            return new SysSample { Link = Unknown, LinkMbps = float.NaN, RxMbps = float.NaN, TxMbps = float.NaN, Cpu = float.NaN };
        }
    }

    public struct DnsSample
    {
        public long TimeMs;
        public float SystemMs;   // configured DNS server; -1 failure; NaN not probed
        public float PublicMs;   // 1.1.1.1 for comparison; -1 failure; NaN not probed
    }

    public enum EventKind
    {
        Unknown,
        LinkDown,
        LinkUp,
        DuplexOrNegotiationProblem,
        NicReset,
        NicError,
        DhcpFailure,
        IpConflict,
        DnsTimeout,
        Sleep,
        Resume,
        SystemBoot,
        SystemShutdown,
        UnexpectedShutdown,
        NetworkConnected,
        NetworkDisconnected,
        WlanDisconnect,
        WlanConnect,
        WindowsUpdateDownload,
        WindowsUpdateInstall,
        TimeChange
    }

    public sealed class EventEntry
    {
        public long TimeMs;
        public bool Historical;      // happened before monitoring started (from the past-30-day scan)
        public string Log = "";
        public string Provider = "";
        public int Id;
        public int Level;            // 1 critical, 2 error, 3 warning, 4 info
        public EventKind Kind;
        public double SpeedMbps;     // parsed from link-up messages, 0 if none
        public string Message = "";

        public string LevelText
        {
            get
            {
                switch (Level) { case 1: return "Critical"; case 2: return "Error"; case 3: return "Warning"; default: return "Info"; }
            }
        }
    }

    public sealed class ProcSnapshot
    {
        public long TimeMs;
        public string Reason = "";
        public List<KeyValuePair<string, float>> Top = new List<KeyValuePair<string, float>>();
    }

    public sealed class Marker
    {
        public long TimeMs;
        public string Note = "";
    }

    /// <summary>
    /// Append-only list safe for one writer thread and many reader threads.
    /// Chunks are never reallocated, so readers can index anything below Count without locks.
    /// </summary>
    public sealed class ChunkedList<T>
    {
        private const int ChunkBits = 12;
        private const int ChunkSize = 1 << ChunkBits;
        private T[][] _chunks = new T[16][];
        private int _count;

        public int Count { get { return Volatile.Read(ref _count); } }

        public T this[int index]
        {
            get { return _chunks[index >> ChunkBits][index & (ChunkSize - 1)]; }
            set { _chunks[index >> ChunkBits][index & (ChunkSize - 1)] = value; }
        }

        public void Add(T item)
        {
            int c = _count;
            int ci = c >> ChunkBits;
            if (ci >= _chunks.Length)
            {
                var bigger = new T[_chunks.Length * 2][];
                Array.Copy(_chunks, bigger, _chunks.Length);
                _chunks = bigger; // old chunk arrays are shared, so concurrent readers stay valid
            }
            if (_chunks[ci] == null) _chunks[ci] = new T[ChunkSize];
            _chunks[ci][c & (ChunkSize - 1)] = item;
            Volatile.Write(ref _count, c + 1);
        }
    }

    /// <summary>Everything recorded in one monitoring session (or generated for an example scenario).</summary>
    public sealed class SessionData
    {
        public string Name = "";
        public string FolderPath = "";
        public bool IsExample;
        public string ExampleDescription = "";
        public string AppVersion = "";
        public long StartMs;               // unix ms UTC
        public int UtcOffsetMinutes;       // local time offset at session start
        public int IntervalMs = 1000;
        public int TimeoutMs = 2000;
        public Topology Topology = new Topology();
        public NicInfo Nic = new NicInfo();
        public string SystemDnsServer = "";
        public List<TargetInfo> Targets = new List<TargetInfo>();
        public List<string> KnownSoftware = new List<string>();

        // Per tick
        public readonly ChunkedList<long> TimeMs = new ChunkedList<long>();
        public readonly ChunkedList<float[]> Rtt = new ChunkedList<float[]>();   // per target: ms, -1 loss, NaN not probed
        public readonly ChunkedList<SysSample> Sys = new ChunkedList<SysSample>();

        public readonly ChunkedList<DnsSample> Dns = new ChunkedList<DnsSample>();

        // Small, lock-protected collections
        public readonly object Sync = new object();
        public readonly List<EventEntry> Events = new List<EventEntry>();
        public readonly List<ProcSnapshot> Procs = new List<ProcSnapshot>();
        public readonly List<Marker> Markers = new List<Marker>();
        public bool HistoryScanned;

        public int TickCount { get { return Math.Min(TimeMs.Count, Math.Min(Rtt.Count, Sys.Count)); } }

        public void AddTick(long timeMs, float[] rtt, SysSample sys)
        {
            // Order matters for lock-free readers: TickCount is the min of the three counts.
            Rtt.Add(rtt);
            Sys.Add(sys);
            TimeMs.Add(timeMs);
        }

        public List<EventEntry> EventsSnapshot() { lock (Sync) return new List<EventEntry>(Events); }
        public List<ProcSnapshot> ProcsSnapshot() { lock (Sync) return new List<ProcSnapshot>(Procs); }
        public List<Marker> MarkersSnapshot() { lock (Sync) return new List<Marker>(Markers); }

        public int TargetIndex(TargetRole role)
        {
            for (int i = 0; i < Targets.Count; i++) if (Targets[i].Role == role) return i;
            return -1;
        }

        public DateTime ToLocal(long ms)
        {
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Unspecified).AddMilliseconds(ms).AddMinutes(UtcOffsetMinutes);
        }

        /// <summary>Index of the last tick at or before the given time (binary search).</summary>
        public int TickAtOrBefore(long ms)
        {
            int n = TickCount;
            if (n == 0) return -1;
            int lo = 0, hi = n - 1;
            if (TimeMs[0] > ms) return -1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) >> 1;
                if (TimeMs[mid] <= ms) lo = mid; else hi = mid - 1;
            }
            return lo;
        }
    }

    public static class TimeUtil
    {
        public static long NowMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        public static long ToMs(DateTime utc) { return (long)(utc.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        public static string Duration(double seconds)
        {
            if (seconds < 90) return Math.Round(seconds) + " s";
            if (seconds < 5400) return Math.Round(seconds / 60.0, 1) + " min";
            if (seconds < 172800) return Math.Round(seconds / 3600.0, 1) + " h";
            return Math.Round(seconds / 86400.0, 1) + " days";
        }
    }
}
