using System; using System.Collections.Generic; using System.Drawing; using System.IO; using System.Linq; using System.Net; using AllScope;
// The globe's two halves: the country lookup (DB-IP's CSV format) and the embedded world map.
// "GlobeTest.exe grid.png" also draws the globe from 12 directions into one picture, to eyeball the clipping.
static class GlobeTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static string L(GeoIp g, string ip) { return g.Lookup(IPAddress.Parse(ip)); }
  static int Main(string[] args) {
    string csv = string.Join("\n", new[] {
      "ip_start,ip_end,country",            // a header line is ignored
      "1.0.0.0,1.0.0.255,AU",
      "1.0.1.0,1.0.3.255,CN",
      "1.0.4.0,1.0.7.255,AU",
      "8.8.4.0,8.8.4.255,US",
      "8.8.5.0,8.8.8.255,US",              // joins the block before it
      "\"9.9.9.0\",\"9.9.9.255\",\"CH\"",   // quoted fields
      "10.0.0.0,10.255.255.255,ZZ",
      "203.0.113.0,203.0.113.255,ZZ",
      "2001:4860::,2001:4860:ffff:ffff:ffff:ffff:ffff:ffff,US",
      "2a00:1450::,2a00:1450:ffff:ffff:ffff:ffff:ffff:ffff,IE",
      "2a03:2880::,2a03:2880:ffff:ffff:ffff:ffff:ffff:ffff,IE",
      "garbage line",
    });
    var g = GeoIp.Parse(new StringReader(csv), new DateTime(2026, 11, 1));
    Check(L(g, "1.0.0.7") == "AU", "1.0.0.7 is in Australia");
    Check(L(g, "1.0.2.9") == "CN", "1.0.2.9 is in China");
    Check(L(g, "1.0.5.1") == "AU", "1.0.5.1 is back in Australia");
    Check(L(g, "8.8.8.8") == "US" && L(g, "8.8.4.4") == "US", "8.8.8.8 and 8.8.4.4 are in the US");
    Check(L(g, "8.8.9.1") == null, "an address between blocks has no country");
    Check(L(g, "9.9.9.9") == "CH", "quoted CSV fields work");
    Check(L(g, "203.0.113.5") == null, "ZZ means unknown");
    Check(L(g, "192.168.1.10") == null && L(g, "10.1.2.3") == null, "home/LAN addresses are never looked up");
    Check(L(g, "2001:4860:4860::8888") == "US", "IPv6 Google DNS is in the US");
    Check(L(g, "2a03:2880:f12f:83:face:b00c:0:25de") == "IE", "IPv6 Facebook is in Ireland");
    Check(L(g, "2c0f:fb50::1") == null, "an unlisted IPv6 address has no country");
    Check(g.Ranges4 == 5, "same-country neighbours merged (" + g.Ranges4 + " IPv4 blocks)");
    Check(L(g, "0.0.0.1") == null && L(g, "255.255.255.255") == null, "edges of the address space don't crash");

    ulong hi;
    Check(GeoIp.High64("2001:db8::1", out hi) && hi == 0x20010db800000000UL, "IPv6 '2001:db8::1' read by hand");
    Check(GeoIp.High64("2a03:2880:f12f:83:face:b00c:0:25de", out hi) && hi == 0x2a032880f12f0083UL, "full IPv6 address read by hand");
    Check(GeoIp.High64("2001:4860:ffff:ffff:ffff:ffff:ffff:ffff", out hi) && hi == 0x20014860ffffffffUL, "end of a block read by hand");
    Check(GeoIp.High64("::ffff:1.2.3.4", out hi) && hi == 0, "IPv4-mapped address read by hand");
    Check(GeoIp.High64("2c0f:f248::", out hi) && hi == 0x2c0ff24800000000UL, "trailing :: read by hand");
    Check(!GeoIp.High64("1.2.3.4", out hi) && !GeoIp.High64("2001::db8::1", out hi) && !GeoIp.High64("12345::", out hi), "bad IPv6 text is refused");
    string file = Path.Combine(Path.GetTempPath(), "allscope-geoip-test.dat");
    g.Save(file);
    var g2 = GeoIp.Load(file);
    File.Delete(file);
    Check(g2 != null && g2.Month == g.Month && L(g2, "1.0.2.9") == "CN" && L(g2, "2a00:1450:4001::1") == "IE", "saved list loads back the same");
    Check(GeoIpStore.UrlFor(new DateTime(2026, 3, 1)) == "https://download.db-ip.com/free/dbip-country-lite-2026-03.csv.gz", "monthly download address");

    Check(WorldMap.Loaded && WorldMap.Countries.Count > 200, "world map loaded (" + WorldMap.Countries.Count + " countries, " + WorldMap.Land.Count + " land shapes)");
    foreach (var cc in new[] { "US", "DE", "IE", "JP", "BR", "AU", "ZA", "SG", "HK", "LU", "XK" })
      Check(WorldMap.Countries.ContainsKey(cc), cc + " is on the map (" + WorldMap.NameOf(cc) + ")");
    Check(WorldMap.Countries["NO"].Lon > 4 && WorldMap.Countries["NO"].Lon < 25 && WorldMap.Countries["FR"].Lon > -5 && WorldMap.Countries["FR"].Lon < 8, "Norway and France sit in Europe, not their islands");
    double km = WorldMap.Km(WorldMap.Countries["GB"].Vec, WorldMap.Countries["US"].Vec);
    Check(km > 5500 && km < 8000, "UK to US is about " + Math.Round(km) + " km");
    Check(WorldMap.Countries.Values.All(s => Math.Abs(s.Lat) <= 90 && Math.Abs(s.Lon) <= 180), "every country's middle is a real place");

    if (args.Length > 0) {
      Theme.Init(96);
      int w = 360, h = 360;
      using (var bmp = new Bitmap(w * 4, h * 3))
      using (var gr = Graphics.FromImage(bmp)) {
        GeoIpStore.Use(g);
        var view = new GlobeView { Size = new Size(w, h), Demo = true };
        view.SetHome("US");
        var places = new List<GlobePlace> {
          new GlobePlace { Code = "DE", Sent = 900000, Recv = 3000000, Cat = Category.Analytics },
          new GlobePlace { Code = "JP", Sent = 20000, Recv = 50000, Cat = Category.Advertising },
          new GlobePlace { Code = "AU", Sent = 5000, Recv = 9000, Cat = Category.Telemetry },
          new GlobePlace { Code = "BR", Sent = 5000, Recv = 9000, Cat = Category.Gameplay },
          new GlobePlace { Code = "US", Sent = 5000000, Recv = 9000000, Cat = Category.Gameplay },
        };
        view.SetModel(places, 0, 0, 0);
        view.Advance(1);
        int i = 0;
        foreach (var lat in new[] { 60, 10, -50 })
          foreach (var lon in new[] { -100, 0, 90, 170 }) {
            view.LookAt(lon, lat);
            using (var shot = view.Snapshot()) gr.DrawImage(shot, (i % 4) * w, (i / 4) * h);
            gr.DrawString(lon + "," + lat, SystemFonts.DefaultFont, Brushes.White, (i % 4) * w + 4, (i / 4) * h + h - 16);
            i++;
          }
        bmp.Save(args[0]);
        Console.WriteLine("  wrote " + args[0]);
      }
    }
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
