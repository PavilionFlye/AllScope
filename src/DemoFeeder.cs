using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;

namespace AllScope
{
    /// <summary>
    /// Fake traffic for previewing the UI without admin rights ("AllScope.exe --demo").
    /// Game names are made up; the destinations are real tracker domains so the classifier is exercised.
    /// </summary>
    internal sealed class DemoFeeder : IDisposable
    {
        sealed class Flow
        {
            public int Pid; public string Host; public string Ip; public string[] Aliases; public string Owner;
            public int Port; public bool Udp; public double Start; public double UpBps, DownBps; public double BurstEvery; public int BurstBytes;
            public bool Announced; public double NextBurst; public NetAddr Addr; public double NextRetry;
        }

        readonly TrafficMonitor _m;
        readonly List<Flow> _flows = new List<Flow>();
        readonly Dictionary<int, string> _paths = new Dictionary<int, string>();
        readonly Random _rng = new Random(7);
        Thread _thread;
        volatile bool _stop;
        readonly HashSet<int> _killed = new HashSet<int>();

        /// <summary>0 = allowed, 1 = blocked by hosts file (lookups return 0.0.0.0), 2 = blocked by firewall (silent).</summary>
        public Func<int, string, string, int> BlockState;

        public IEnumerable<int> Pids { get { lock (_killed) return new List<int>(_paths.Keys).FindAll(p => !_killed.Contains(p)); } }

        public void Kill(int pid) { lock (_killed) _killed.Add(pid); }

        public DemoFeeder(TrafficMonitor m)
        {
            _m = m;
            _m.Names.Offline = true;
            _paths[9101] = @"C:\Program Files (x86)\Steam\steamapps\common\Galaxy Raiders\Binaries\Win64\GalaxyRaiders-Win64-Shipping.exe";
            _paths[9102] = @"C:\Program Files (x86)\Steam\steamapps\common\Idle Farm Tycoon\IdleFarmTycoon.exe";
            _paths[9103] = @"D:\Epic Games\Pixel Kart Online\PixelKart.exe";
            _paths[9104] = @"C:\Program Files (x86)\Steam\steam.exe";
            _paths[9105] = @"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe";
            _paths[9106] = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            _paths[9107] = SelfPath;
            _m.Processes.PathOverride = pid => { string p; return _paths.TryGetValue(pid, out p) ? p : null; };

            // Galaxy Raiders: a free shooter
            F(9101, "api.galaxyraiders.net", "192.0.2.10", 443, false, 0, 400, 2500);
            F(9101, "datarouter.ol.epicgames.com", "192.0.2.21", 443, false, 2, 0, 300, 6, 24000);
            F(9101, null, "198.51.100.40", 7777, true, 4, 9000, 38000, 0, 0, null, "Amazon Technologies Inc.");
            F(9101, "api.gameanalytics.com", "192.0.2.33", 443, false, 9, 0, 80, 8, 6000);
            F(9101, "sessions.bugsnag.com", "192.0.2.34", 443, false, 30, 0, 50, 25, 3000);
            F(9101, "telemetry.galaxyraiders.net", "192.0.2.35", 443, false, 8, 0, 60, 2, 60000);
            // Idle Farm Tycoon: a mobile-style idle game, very chatty with ad tech
            F(9102, "config.uca.cloud.unity3d.com", "192.0.2.50", 443, false, 1, 0, 100, 12, 2000);
            F(9102, "cdp.cloud.unity3d.com", "192.0.2.51", 443, false, 3, 0, 60, 7, 9000);
            F(9102, "launches.appsflyersdk.com", "192.0.2.52", 443, false, 5, 0, 80, 20, 5000);
            F(9102, "graph.facebook.com", "192.0.2.53", 443, false, 7, 0, 120, 9, 7000);
            F(9102, "app-measurement.com", "192.0.2.54", 443, false, 8, 0, 90, 6, 4000);
            F(9102, "auction.unityads.unity3d.com", "192.0.2.55", 443, false, 11, 0, 6000, 5, 14000);
            F(9102, "ms.applovin.com", "192.0.2.56", 443, false, 16, 0, 4000, 7, 11000);
            F(9102, "outcome-ssp.supersonicads.com", "192.0.2.57", 443, false, 22, 0, 2000, 9, 8000);
            F(9102, "metrics.idlefarm.io", "192.0.2.58", 443, false, 18, 0, 50, 8, 4000, new[] { "idlefarm-track.adjust.com" });
            F(9102, "cdn.idlefarmgame.com", "192.0.2.59", 443, false, 0, 200, 60000, 0, 0, new[] { "d1abc.cloudfront.net" });
            // Pixel Kart Online: a free racer
            F(9103, "api.epicgames.dev", "192.0.2.70", 443, false, 0, 200, 2000);
            F(9103, "datarouter.ol.epicgames.com", "192.0.2.21", 443, false, 3, 0, 200, 9, 30000);
            F(9103, null, "198.51.100.23", 7777, true, 6, 6000, 24000, 0, 0, null, "i3D.net B.V.");
            F(9103, "o4501.ingest.sentry.io", "192.0.2.72", 443, false, 26, 0, 40, 30, 12000);
            F(9103, "client.vivox.com", "192.0.2.73", 443, false, 12, 900, 900);
            // Launchers / anti-cheat
            F(9104, "api.steampowered.com", "192.0.2.80", 443, false, 0, 150, 900);
            F(9104, "steamcommunity.com", "192.0.2.81", 443, false, 2, 100, 3000);
            F(9105, "client.easyanticheat.net", "192.0.2.90", 443, false, 5, 0, 300, 15, 6000);
            // Browser (only shown in "All apps")
            F(9106, "www.google.com", "192.0.2.100", 443, false, 1, 300, 5000);
            F(9106, "www.youtube.com", "192.0.2.101", 443, false, 3, 500, 90000);
            // AllScope itself (shown with what each connection is for)
            F(9107, "rdap.arin.net", "192.0.2.120", 443, false, 4, 0, 0, 20, 1500);
            F(9107, "api.github.com", "192.0.2.121", 443, false, 6, 0, 0, 60, 4000);
        }

        /// <summary>Where demo mode pretends AllScope.exe lives (its own connections are explained, not guessed).</summary>
        public const string SelfPath = @"C:\Users\Public\AllScope\AllScope.exe";

        void F(int pid, string host, string ip, int port, bool udp, double start, double up, double down, double burstEvery = 0, int burstBytes = 0, string[] aliases = null, string owner = null)
        {
            _flows.Add(new Flow { Pid = pid, Host = host, Ip = ip, Port = port, Udp = udp, Start = start, UpBps = up, DownBps = down, BurstEvery = burstEvery, BurstBytes = burstBytes, Aliases = aliases, Owner = owner, Addr = NetAddr.FromIP(IPAddress.Parse(ip)), NextBurst = start + 0.3 });
        }

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Demo" };
            _thread.Start();
        }

        void Run()
        {
            var local = NetAddr.FromIP(IPAddress.Parse("10.0.0.20"));
            var t0 = DateTime.UtcNow;
            while (!_stop)
            {
                double t = (DateTime.UtcNow - t0).TotalSeconds;
                foreach (var f in _flows)
                {
                    if (t < f.Start) continue;
                    bool dead;
                    lock (_killed) dead = _killed.Contains(f.Pid);
                    if (dead) continue;
                    var bs = BlockState;
                    int state = bs != null ? bs(f.Pid, f.Host, f.Ip) : 0;
                    if (state == 1)
                    {
                        // the game keeps retrying its tracker and gets 0.0.0.0 back
                        if (t >= f.NextRetry) { _m.OnSinkholed(f.Pid, f.Host); f.NextRetry = t + 2.5 + _rng.NextDouble() * 4; }
                        continue;
                    }
                    if (state == 2) continue;
                    if (!f.Announced)
                    {
                        f.Announced = true;
                        if (f.Host != null) _m.Names.OnDnsAnswer(f.Pid, f.Host, new List<NetAddr> { f.Addr }, new List<string>(f.Aliases ?? new string[0]));
                        if (f.Owner != null) _m.Names.SetOwner(f.Addr, f.Owner);
                    }
                    double jitter = 0.4 + _rng.NextDouble() * 1.2;
                    int up = (int)(f.UpBps * 0.05 * jitter);
                    int down = (int)(f.DownBps * 0.05 * jitter);
                    if (f.BurstEvery > 0 && t >= f.NextBurst)
                    {
                        up += (int)(f.BurstBytes * (0.5 + _rng.NextDouble()));
                        down += 600;
                        f.NextBurst = t + f.BurstEvery * (0.7 + _rng.NextDouble() * 0.6);
                    }
                    if (up > 0) _m.OnTraffic(f.Pid, f.Addr, f.Port, local, 50000, f.Udp, true, up);
                    if (down > 0) _m.OnTraffic(f.Pid, f.Addr, f.Port, local, 50000, f.Udp, false, down);
                }
                Thread.Sleep(50);
            }
        }

        public void Dispose() { _stop = true; }
    }
}
