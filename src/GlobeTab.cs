using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace AllScope
{
    // The Globe view on the Live Network Map: where each server physically sits, by country.
    internal sealed partial class MainForm
    {
        readonly GlobeView _globe = new GlobeView { Dock = DockStyle.Fill, Visible = false };

        void BuildGlobe()
        {
            _globe.Demo = _demo;
            _globe.ShowInbound = _settings.ShowIncoming;
            _globe.SetHome(HomeCountry());
            _globe.HomeChanged += code =>
            {
                _settings.GlobeHome = code;
                _settings.Save();
                _globe.SetHome(code);
                RefreshViews();
            };
            _globe.AppPicked += key => ShowOnMap(key);
            _globe.DownloadRequested += () =>
            {
                _settings.GeoIpOk = true;
                _settings.Save();
                GeoIpStore.Ensure(true, true);
                _globe.UpdateCard();
            };
            GeoIp shown = null;
            GeoIpStore.Changed += () =>
            {
                try
                {
                    if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() =>
                    {
                        _globe.UpdateCard();
                        // re-place everything once a (new) list is ready; progress updates only redraw the card
                        if (GeoIpStore.Current != shown) { shown = GeoIpStore.Current; if (_globe.Visible) RefreshViews(); }
                    }));
                }
                catch { }
            };
            if (_demo && Program.Arg("--nogeo") == null) GeoIpStore.Use(DemoGeo());
            // if the globe has been used before, read its country list in the background shortly after start,
            // so it's ready the moment the globe is opened
            if (!_demo && GeoIpStore.HaveFile)
            {
                var t = new Timer { Interval = 8000 };
                t.Tick += (s, e) => { t.Stop(); t.Dispose(); GeoIpStore.Ensure(false); };
                t.Start();
            }
        }

        void ShowGlobe()
        {
            // load the saved country list; fetch or refresh it only once the user has said yes
            if (!_demo) GeoIpStore.Ensure(_settings.GeoIpOk);
            _globe.UpdateCard();
            if (_snap != null) RefreshViews();
        }

        /// <summary>The country the globe starts from: the one the user picked, else Windows' region setting.</summary>
        string HomeCountry()
        {
            string code = Program.Arg("--home") ?? _settings.GlobeHome;
            if (code == null)
                try { code = RegionInfo.CurrentRegion.TwoLetterISORegionName; } catch { }
            return code != null && code.Length == 2 ? code.ToUpperInvariant() : "US";
        }

        /// <summary>Country of a server's address (cached on the address until the list changes).</summary>
        static string CountryOf(IpInfo ip)
        {
            var db = GeoIpStore.Current;
            if (ip == null || db == null) return null;
            if (ip.GeoFrom != db) { ip.Geo = db.Lookup(ip.Addr); ip.GeoFrom = db; }
            return ip.Geo;
        }

        void UpdateGlobe(IEnumerable<AppView> scope, double up, double down)
        {
            _globe.Title = _radar.Title;
            _globe.Live = _radar.Live;
            _globe.Status = _radar.Status;
            _globe.EmptyMessage = _radar.EmptyMessage;
            var places = new Dictionary<string, GlobePlace>();
            var cats = new Dictionary<string, long[]>();
            var companies = new Dictionary<string, Dictionary<string, long>>();
            var apps = new Dictionary<string, Dictionary<string, long>>();
            long unknown = 0;
            var names = new Dictionary<string, string>();
            bool activeOnly = _settings.ActiveOnly;
            long activeSince = DateTime.UtcNow.Ticks - ActiveWindowTicks;
            if (activeOnly) _globe.EmptyMessage = "Nothing is moving data right now (Active only is on)";
            foreach (var av in scope)
                foreach (var dv in av.Dests.Values)
                    foreach (var ep in dv.Endpoints)
                    {
                        long b = ep.Sent + ep.Recv;
                        if (b <= 0 || ep.Ip == null || ep.Ip.IsLocal) continue;
                        if (activeOnly && ep.LastSeen < activeSince) continue;
                        string cc = CountryOf(ep.Ip);
                        if (cc == null) { unknown += b; continue; }
                        GlobePlace p;
                        if (!places.TryGetValue(cc, out p))
                        {
                            places[cc] = p = new GlobePlace { Code = cc };
                            cats[cc] = new long[Categories.All.Length];
                            companies[cc] = new Dictionary<string, long>();
                            apps[cc] = new Dictionary<string, long>();
                        }
                        p.Sent += ep.Sent; p.Recv += ep.Recv;
                        var cl = ep.Class ?? dv.Class;
                        if (cl != null)
                        {
                            cats[cc][(int)cl.Cat] += b;
                            if (Categories.Get(cl.Cat).IsTracker) p.Trackers = true;
                            long c;
                            companies[cc].TryGetValue(cl.Company ?? "Unknown", out c);
                            companies[cc][cl.Company ?? "Unknown"] = c + b;
                        }
                        long ab; apps[cc].TryGetValue(av.App.Key, out ab); apps[cc][av.App.Key] = ab + b;
                        names[av.App.Key] = av.App.Name;
                    }
            foreach (var p in places.Values)
            {
                var cs = cats[p.Code];
                int best = 0;
                for (int i = 1; i < cs.Length; i++) if (cs[i] > cs[best]) best = i;
                p.Cat = Categories.All[best].Id;
                p.Companies = companies[p.Code].OrderByDescending(kv => kv.Value).ToList();
                p.Apps = apps[p.Code].Count;
                p.AppList = apps[p.Code].OrderByDescending(kv => kv.Value).Select(kv => Tuple.Create(kv.Key, names[kv.Key], kv.Value)).ToList();
            }
            _globe.SetModel(places.Values.ToList(), unknown, up, down);
        }

        /// <summary>Demo mode: the made-up servers spread over a handful of real countries.</summary>
        static GeoIp DemoGeo()
        {
            var rows = new[]
            {
                "192.0.2.10,US", "192.0.2.21,US", "198.51.100.40,DE", "192.0.2.33,IE", "192.0.2.34,US", "192.0.2.35,SG",
                "192.0.2.50,US", "192.0.2.51,FI", "192.0.2.52,IL", "192.0.2.53,IE", "192.0.2.54,US", "192.0.2.55,US",
                "192.0.2.56,US", "192.0.2.57,IL", "192.0.2.58,DE", "192.0.2.59,NL", "192.0.2.70,US", "198.51.100.23,NL",
                "192.0.2.72,US", "192.0.2.73,CA", "192.0.2.80,US", "192.0.2.81,US", "192.0.2.90,FI", "192.0.2.100,US", "192.0.2.101,JP"
            };
            var csv = string.Join("\n", rows.Select(r => r.Split(','))
                .OrderBy(f => BitConverter.ToUInt32(System.Net.IPAddress.Parse(f[0]).GetAddressBytes().Reverse().ToArray(), 0))
                .Select(f => f[0] + "," + f[0] + "," + f[1]));
            return GeoIp.Parse(new StringReader(csv), DateTime.UtcNow);
        }
    }
}
