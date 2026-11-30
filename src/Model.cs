using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Net;
using System.Text;
using System.Threading;

namespace AllScope
{
    internal enum AppKind { Game, Launcher, AntiCheat, App, System }

    internal enum Category { Advertising, Attribution, Analytics, Telemetry, Crash, AntiCheat, Services, Gameplay, Cloud, Unknown, Local }

    internal enum Confidence { Known, Cname, Guess, Reverse, Owner, Pattern, FirstParty, None, Self }

    internal sealed class CategoryInfo
    {
        public Category Id;
        public string Label;
        public string Tag;
        public string Short;
        public Color Color;
        public string Description;
        public bool IsTracker;      // ads / marketing / analytics
        public bool IsCollection;   // anything that is "data about you" (trackers + telemetry + crash)
        public double Weight;       // privacy score weight per distinct company
    }

    internal static class Categories
    {
        public static readonly CategoryInfo[] All =
        {
            new CategoryInfo { Id = Category.Advertising, Short = "Ads", Label = "Advertising", Tag = "ADS", Color = Color.FromArgb(255, 59, 92), IsTracker = true, IsCollection = true, Weight = 3,
                Description = "Ad networks, ad exchanges and data brokers. Their business is building profiles of people and selling ad space against them. This is the clearest sign your data is feeding the ad market." },
            new CategoryInfo { Id = Category.Attribution, Short = "Marketing", Label = "Marketing attribution", Tag = "MARKETING", Color = Color.FromArgb(255, 112, 67), IsTracker = true, IsCollection = true, Weight = 3,
                Description = "Marketing measurement services. They tie your installs, sessions and purchases to ad campaigns using device identifiers, and share results with ad networks." },
            new CategoryInfo { Id = Category.Analytics, Short = "Analytics", Label = "Analytics & tracking", Tag = "ANALYTICS", Color = Color.FromArgb(255, 166, 43), IsTracker = true, IsCollection = true, Weight = 2,
                Description = "Third-party analytics. Records what you do in the game (sessions, clicks, progression, purchases) plus device details. Usually for the developer, but the data sits with another company." },
            new CategoryInfo { Id = Category.Telemetry, Short = "Telemetry", Label = "Telemetry", Tag = "TELEMETRY", Color = Color.FromArgb(250, 215, 70), IsTracker = false, IsCollection = true, Weight = 1,
                Description = "First-party telemetry from the publisher, engine or OS: hardware specs, performance and usage events. Not an ad business, but it is data about you and your PC leaving your machine." },
            new CategoryInfo { Id = Category.Crash, Short = "Crash reports", Label = "Crash reporting", Tag = "CRASH", Color = Color.FromArgb(180, 124, 255), IsTracker = false, IsCollection = true, Weight = 0.5,
                Description = "Crash and error reporting. Usually harmless, but crash dumps can include system details and pieces of memory." },
            new CategoryInfo { Id = Category.AntiCheat, Short = "Anti-cheat", Label = "Anti-cheat / DRM", Tag = "ANTI-CHEAT", Color = Color.FromArgb(77, 163, 255), Weight = 0,
                Description = "Anti-cheat and copy protection. Reports details about your system and running programs to catch cheaters. Invasive by design, but not an ad business." },
            new CategoryInfo { Id = Category.Services, Short = "Services", Label = "Game & app services", Tag = "SERVICES", Color = Color.FromArgb(61, 220, 151), Weight = 0,
                Description = "Logins, matchmaking, stores, friends lists, chat, voice and updates. The stuff the game needs in order to work." },
            new CategoryInfo { Id = Category.Gameplay, Short = "Gameplay", Label = "Gameplay (likely)", Tag = "GAMEPLAY", Color = Color.FromArgb(46, 222, 214), Weight = 0,
                Description = "Unnamed UDP traffic to game servers or other players. This is almost always the actual multiplayer game." },
            new CategoryInfo { Id = Category.Cloud, Short = "Cloud / CDN", Label = "Cloud / CDN", Tag = "CLOUD", Color = Color.FromArgb(138, 150, 170), Weight = 0,
                Description = "Rented cloud or CDN servers (Amazon, Google, Akamai and so on). The real customer is hidden behind the hosting company; the hostname is the best clue." },
            new CategoryInfo { Id = Category.Unknown, Short = "Unrecognized", Label = "Unrecognized", Tag = "UNKNOWN", Color = Color.FromArgb(105, 116, 134), Weight = 0,
                Description = "AllScope couldn't match this server to a known company or purpose. Often it's the game's own backend." },
            new CategoryInfo { Id = Category.Local, Short = "Local", Label = "Local network", Tag = "LOCAL", Color = Color.FromArgb(70, 78, 92), Weight = 0,
                Description = "Your own network: router, LAN devices or VPN." },
        };

        public static CategoryInfo Get(Category c) { return All[(int)c]; }

        static Color[] _base;

        /// <summary>Category colours for the theme: the bright originals on dark themes, darker ones that stay readable on white.</summary>
        public static void Tint(bool light)
        {
            if (_base == null) _base = All.Select(c => c.Color).ToArray();
            for (int i = 0; i < All.Length; i++) All[i].Color = light ? Theme.Mix(_base[i], Color.Black, 0.32f) : _base[i];
        }

        /// <summary>What to tell people about a server: why AllScope itself went there, or what this kind of company does.</summary>
        public static string Explain(Classification c)
        {
            return c.Self && !string.IsNullOrEmpty(c.Note) ? c.Note : c.Info.Description;
        }

        public static string ConfidenceText(Confidence c)
        {
            switch (c)
            {
                case Confidence.Known: return "Known domain";
                case Confidence.Cname: return "Found behind a CNAME alias";
                case Confidence.Guess: return "Guessed from the hostname";
                case Confidence.Reverse: return "From reverse DNS";
                case Confidence.Owner: return "From the IP owner registry (RDAP)";
                case Confidence.Pattern: return "From the traffic pattern";
                case Confidence.FirstParty: return "Domain matches the app's name";
                case Confidence.Self: return "AllScope's own connection";
                default: return "";
            }
        }
    }

    internal sealed class Classification
    {
        public Category Cat;
        public string Company;
        public Confidence Conf;
        public string Note;
        public string Why;            // AllScope's own connections: what it was for, in two or three words
        public bool Self { get { return Conf == Confidence.Self; } }
        public CategoryInfo Info { get { return Categories.Get(Cat); } }
        public string GroupKey { get { return ((int)Cat).ToString() + "|" + Company; } }
        public bool IsGuess { get { return Conf == Confidence.Guess; } }
    }

    internal sealed class HostInfo
    {
        public readonly string Name;
        public readonly string[] Aliases;
        public HostInfo(string name, string[] aliases) { Name = name; Aliases = aliases ?? new string[0]; }
    }

    /// <summary>What we know about one remote IP address (shared by all apps).</summary>
    internal sealed class IpInfo
    {
        public readonly NetAddr Addr;
        public readonly IPAddress Address;
        public readonly string Text;
        public readonly bool IsLocal;
        public volatile HostInfo Dns;       // most recent DNS answer that returned this IP
        public volatile string Reverse;     // PTR name
        public volatile string Owner;       // RDAP organization
        public string Geo;                  // country code (UI thread), looked up with GeoFrom
        public GeoIp GeoFrom;
        public int Scheduled;

        public IpInfo(NetAddr a)
        {
            Addr = a;
            Address = a.ToIP();
            Text = Address.ToString();
            IsLocal = a.IsLocal;
        }
    }

    /// <summary>Traffic between one app (group of processes) and one remote IP.</summary>
    internal sealed class Endpoint
    {
        public readonly AppGroup App;
        public readonly IpInfo Ip;
        public volatile HostInfo PidHost;    // DNS answer seen for this app's own process (beats the global one on shared CDN IPs)
        public long Sent, Recv;
        public long PendingSent, PendingRecv;
        public int Queued;
        public readonly long FirstSeen;
        public long LastSeen;
        public volatile bool HasTcp, HasUdp;
        public int FirstPortKey;
        int _lastPortKey = -1;
        readonly List<int> _ports = new List<int>(4);

        // UI-thread only
        public Classification Class;
        public int ClassStamp = -1;

        public Endpoint(AppGroup app, IpInfo ip) : this(app, ip, DateTime.UtcNow.Ticks) { }

        public Endpoint(AppGroup app, IpInfo ip, long firstSeen)
        {
            App = app;
            Ip = ip;
            FirstSeen = LastSeen = firstSeen;
        }

        /// <summary>Picking up a saved session: the ports this connection used (as NotePort stores them).</summary>
        public void RestorePorts(IEnumerable<int> keys)
        {
            lock (_ports)
                foreach (int key in keys)
                {
                    if (_ports.Count == 0) FirstPortKey = key;
                    if (!_ports.Contains(key) && _ports.Count < 8) _ports.Add(key);
                    if ((key & 0x10000) != 0) HasUdp = true; else HasTcp = true;
                }
        }

        public HostInfo Host { get { return PidHost ?? Ip.Dns; } }

        public string DisplayName
        {
            get
            {
                var h = Host;
                if (h != null) return h.Name;
                return Ip.Text;
            }
        }

        public int FirstPort { get { return FirstPortKey & 0xFFFF; } }
        public bool FirstIsUdp { get { return (FirstPortKey & 0x10000) != 0; } }

        public void NotePort(bool udp, int port)
        {
            int key = (udp ? 0x10000 : 0) | port;
            if (key == _lastPortKey) return;
            _lastPortKey = key;
            if (udp) HasUdp = true; else HasTcp = true;
            lock (_ports)
            {
                if (_ports.Count == 0) FirstPortKey = key;
                if (!_ports.Contains(key) && _ports.Count < 8) _ports.Add(key);
            }
        }

        public List<int> Ports()
        {
            lock (_ports) return new List<int>(_ports);
        }
    }

    /// <summary>A game or app: every process that shares an install folder / executable.</summary>
    internal sealed class AppGroup
    {
        public readonly string Key;
        public readonly string Name;
        public readonly AppKind Kind;
        public readonly string ExePath;
        public readonly string Store;
        public long Sent, Recv;
        public readonly long FirstSeen;
        public long LastSeen;
        public int LastPid;

        readonly Dictionary<NetAddr, Endpoint> _eps = new Dictionary<NetAddr, Endpoint>();
        readonly List<Endpoint> _list = new List<Endpoint>();

        readonly HashSet<string> _exePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // UI-thread only
        public Bitmap Icon;
        public bool IconTried;

        public void AddExePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            lock (_exePaths) _exePaths.Add(path);
        }

        public List<string> ExePaths()
        {
            lock (_exePaths) return new List<string>(_exePaths);
        }

        public AppGroup(AppDescriptor d) : this(d, DateTime.UtcNow.Ticks) { }

        public AppGroup(AppDescriptor d, long firstSeen)
        {
            Key = d.Key; Name = d.Name; Kind = d.Kind; ExePath = d.ExePath; Store = d.Store;
            FirstSeen = LastSeen = firstSeen;
        }

        /// <summary>Picking up a saved session: puts back one server with its byte counts (no live pulses).</summary>
        public Endpoint Restore(IpInfo ip, long sent, long recv, long firstSeen, long lastSeen)
        {
            lock (_eps)
            {
                Endpoint ep;
                if (_eps.TryGetValue(ip.Addr, out ep)) return ep;
                ep = new Endpoint(this, ip, firstSeen) { Sent = sent, Recv = recv, LastSeen = lastSeen };
                _eps[ip.Addr] = ep;
                _list.Add(ep);
                return ep;
            }
        }

        public Endpoint TryGet(NetAddr a)
        {
            lock (_eps)
            {
                Endpoint ep;
                return _eps.TryGetValue(a, out ep) ? ep : null;
            }
        }

        public Endpoint GetOrAdd(NetAddr a, NameResolver names, int pid)
        {
            Endpoint ep;
            lock (_eps) { if (_eps.TryGetValue(a, out ep)) return ep; }
            var info = names.GetIp(a);
            var created = new Endpoint(this, info) { PidHost = names.GetPidHost(pid, a) };
            lock (_eps)
            {
                if (_eps.TryGetValue(a, out ep)) return ep;
                _eps[a] = created;
                _list.Add(created);
            }
            return created;
        }

        public Endpoint[] Endpoints()
        {
            lock (_eps) return _list.ToArray();
        }

        public void Reset()
        {
            lock (_eps) { _eps.Clear(); _list.Clear(); }
            Interlocked.Exchange(ref Sent, 0);
            Interlocked.Exchange(ref Recv, 0);
        }
    }

    internal sealed class AppDescriptor
    {
        public string Key;
        public string Name;
        public AppKind Kind;
        public string ExePath;
        public string Store;
    }
}
