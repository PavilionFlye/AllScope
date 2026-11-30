using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using AllScope;

static class CoreTests
{
    static int fails = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }

    static Endpoint Ep(string host, string ip, bool udp, int port, string owner = null, string rev = null, string[] aliases = null, string app = "Some Game")
    {
        var desc = new AppDescriptor { Key = "t:" + app, Name = app, Kind = AppKind.Game };
        var g = new AppGroup(desc);
        var info = new IpInfo(NetAddr.FromIP(IPAddress.Parse(ip)));
        if (host != null) info.Dns = new HostInfo(host, aliases);
        info.Owner = owner; info.Reverse = rev;
        var e = new Endpoint(g, info);
        e.NotePort(udp, port);
        return e;
    }

    static void C(string label, Endpoint e, Category expect, string companyContains = null, string app = "Some Game")
    {
        var c = Classifier.Classify(e, app);
        bool ok = c.Cat == expect && (companyContains == null || (c.Company ?? "").IndexOf(companyContains, StringComparison.OrdinalIgnoreCase) >= 0);
        Check(ok, label + " -> " + c.Cat + " / " + c.Company + " (" + c.Conf + ")");
    }

    static int Main()
    {
        Console.WriteLine("Interop sizes (x64):");
        Check(IntPtr.Size == 8, "64-bit process");
        Check(Marshal.SizeOf(typeof(EVENT_TRACE_LOGFILEW)) == 448, "EVENT_TRACE_LOGFILEW = " + Marshal.SizeOf(typeof(EVENT_TRACE_LOGFILEW)));
        Check(Marshal.SizeOf(typeof(EVENT_RECORD)) == 112, "EVENT_RECORD = " + Marshal.SizeOf(typeof(EVENT_RECORD)));
        Check(Marshal.OffsetOf(typeof(EVENT_RECORD), "UserData").ToInt32() == 96, "EVENT_RECORD.UserData @96");
        Check(Marshal.OffsetOf(typeof(EVENT_RECORD), "Id").ToInt32() == 40, "EVENT_RECORD.Id @40");
        Check(Marshal.OffsetOf(typeof(EVENT_RECORD), "UserDataLength").ToInt32() == 86, "EVENT_RECORD.UserDataLength @86");
        Check(Marshal.OffsetOf(typeof(EVENT_TRACE_LOGFILEW), "EventRecordCallback").ToInt32() == 424, "LOGFILE.EventRecordCallback @424");
        Check(Marshal.OffsetOf(typeof(EVENT_TRACE_LOGFILEW), "ProcessTraceMode").ToInt32() == 28, "LOGFILE.ProcessTraceMode @28");
        Check(Marshal.OffsetOf(typeof(EVENT_TRACE_LOGFILEW), "LogfileHeader").ToInt32() == 120, "LOGFILE.LogfileHeader @120");
        Check(Marshal.SizeOf(typeof(TRACE_LOGFILE_HEADER)) == 280, "TRACE_LOGFILE_HEADER = " + Marshal.SizeOf(typeof(TRACE_LOGFILE_HEADER)));
        Check(Marshal.SizeOf(typeof(PROPERTY_DATA_DESCRIPTOR)) == 16, "PROPERTY_DATA_DESCRIPTOR = 16");

        Console.WriteLine("NetAddr:");
        var a = NetAddr.FromIP(IPAddress.Parse("13.107.4.50"));
        Check(a.ToString() == "13.107.4.50", "v4 round trip " + a);
        Check(!a.IsLocal, "13.107.4.50 public");
        Check(NetAddr.FromIP(IPAddress.Parse("192.168.1.5")).IsLocal, "192.168.1.5 local");
        Check(NetAddr.FromIP(IPAddress.Parse("100.101.102.103")).IsLocal, "100.64/10 (Tailscale) local");
        Check(NetAddr.FromIP(IPAddress.Parse("172.20.1.1")).IsLocal, "172.20 local");
        Check(!NetAddr.FromIP(IPAddress.Parse("172.32.1.1")).IsLocal, "172.32 public");
        Check(NetAddr.FromIP(IPAddress.Parse("::1")).IsLocal, "::1 local");
        Check(NetAddr.FromIP(IPAddress.Parse("fe80::1")).IsLocal, "fe80:: local");
        Check(!NetAddr.FromIP(IPAddress.Parse("2606:4700::6810:84e5")).IsLocal, "2606:4700:: public");
        var mapped = NetAddr.FromIP(IPAddress.Parse("::ffff:8.8.8.8"));
        Check(!mapped.V6 && mapped.ToString() == "8.8.8.8", "v4-mapped -> " + mapped);
        Check(NetAddr.FromIP(IPAddress.Parse("2606:4700::6810:84e5")).ToString() == "2606:4700::6810:84e5", "v6 round trip");
        unsafe
        {
            byte[] raw = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff, 1, 2, 3, 4 };
            fixed (byte* p = raw) { var m = NetAddr.FromV6(p); Check(!m.V6 && m.ToString() == "1.2.3.4", "raw mapped v6 -> " + m); }
            byte[] v4 = { 52, 1, 2, 3 };
            fixed (byte* p = v4) { var m = NetAddr.FromV4(p); Check(m.ToString() == "52.1.2.3", "raw v4 -> " + m); Check(m.Equals(NetAddr.FromIP(IPAddress.Parse("52.1.2.3"))), "raw v4 equals parsed"); }
        }

        Console.WriteLine("DNS results parsing:");
        var addrs = new List<NetAddr>(); var aliases = new List<string>();
        DnsResults.Parse("type:  5 star-mini.c10r.facebook.com;::ffff:157.240.22.35;2a03:2880:f12f:83:face:b00c:0:25de;", addrs, aliases);
        Check(addrs.Count == 2 && addrs[0].ToString() == "157.240.22.35", "addresses " + string.Join(",", addrs));
        Check(aliases.Count == 1 && aliases[0] == "star-mini.c10r.facebook.com", "alias " + string.Join(",", aliases));

        Console.WriteLine("Classifier:");
        C("graph.facebook.com", Ep("graph.facebook.com", "157.240.1.1", false, 443), Category.Analytics, "Meta");
        C("launches.appsflyersdk.com", Ep("launches.appsflyersdk.com", "52.1.1.1", false, 443), Category.Attribution, "AppsFlyer");
        C("auction.unityads.unity3d.com", Ep("auction.unityads.unity3d.com", "34.1.1.1", false, 443), Category.Advertising, "Unity Ads");
        C("config.uca.cloud.unity3d.com", Ep("config.uca.cloud.unity3d.com", "34.1.1.2", false, 443), Category.Analytics, "Unity");
        C("perf-events.cloud.unity3d.com", Ep("perf-events.cloud.unity3d.com", "34.1.1.3", false, 443), Category.Telemetry);
        C("datarouter.ol.epicgames.com", Ep("datarouter.ol.epicgames.com", "3.1.1.1", false, 443), Category.Telemetry, "Epic");
        C("api.epicgames.dev", Ep("api.epicgames.dev", "3.1.1.2", false, 443), Category.Services, "Epic");
        C("o123.ingest.sentry.io", Ep("o123.ingest.sentry.io", "34.2.2.2", false, 443), Category.Crash, "Sentry");
        C("ads.doubleclick.net", Ep("securepubads.g.doubleclick.net", "142.250.1.1", false, 443), Category.Advertising, "Google Ads");
        C("CNAME cloaked tracker", Ep("metrics.mygame.com", "52.9.9.9", false, 443, null, null, new[] { "mygame.go.link.adjust.com" }), Category.Attribution, "Adjust");
        C("hostname guess", Ep("telemetry.somestudio.io", "52.9.9.8", false, 443), Category.Telemetry, "somestudio.io");
        C("first party", Ep("content.warframe.com", "52.9.9.7", false, 443, null, null, null, "Warframe"), Category.Services, "Warframe", "Warframe");
        C("CDN hostname", Ep("d1abc.cloudfront.net", "13.32.1.1", false, 443), Category.Cloud, "CloudFront");
        C("unnamed UDP gameplay", Ep(null, "198.51.100.4", true, 7777, "Amazon Technologies Inc."), Category.Gameplay, "Amazon");
        C("unnamed UDP to Valve relay", Ep(null, "155.133.1.1", true, 27015, "Valve Corporation"), Category.Gameplay, "Valve");
        C("unnamed TCP owner", Ep(null, "155.133.1.2", false, 443, "Valve Corporation"), Category.Services, "Valve");
        C("reverse DNS AWS", Ep(null, "3.3.3.3", false, 443, null, "ec2-3-3-3-3.compute-1.amazonaws.com"), Category.Cloud, "Amazon");
        C("owner short word aws", Ep(null, "3.3.3.4", false, 443, "AWS EC2 (us-east-1)"), Category.Cloud, "Amazon");
        C("owner i3D", Ep(null, "3.3.3.5", false, 443, "i3D.net B.V."), Category.Services, "i3D");
        C("local", Ep(null, "192.168.1.1", false, 53), Category.Local);
        C("unknown host", Ep("api.foo-bar.xyz", "1.2.3.4", false, 443, "Amazon.com, Inc."), Category.Unknown, "foo-bar.xyz");
        C("no info at all", Ep(null, "1.2.3.5", false, 443), Category.Unknown, "1.2.3.5");
        C("steam", Ep("api.steampowered.com", "23.1.1.1", false, 443), Category.Services, "Steam");
        C("EAC", Ep("client.easyanticheat.net", "23.1.1.2", false, 443), Category.AntiCheat);
        C("windows telemetry", Ep("v10.events.data.microsoft.com", "20.1.1.1", false, 443), Category.Telemetry, "Microsoft");
        C("trackmania not 'track'", Ep("prod.trackmania.nadeo.club", "20.1.1.2", false, 443), Category.Unknown);
        C("Discord via reverse DNS on Google Cloud", Ep(null, "35.213.11.21", false, 443, null, "21.11.213.35.bc.googleusercontent.com", null, "Discord"), Category.Services, "Discord (on Google Cloud)", "Discord");
        C("Discord attachments on Google storage", Ep("discord-attachments-uploads-prd.storage.googleapis.com", "142.250.1.9", false, 443, null, null, null, "Discord"), Category.Services, "Discord (on Google Cloud)", "Discord");
        C("Discord voice UDP", Ep(null, "35.213.11.22", true, 50003, "Google LLC", null, null, "Discord"), Category.Services, "Discord voice", "Discord");
        C("Discord via Cloudflare owner", Ep(null, "162.159.1.1", false, 443, "Cloudflare, Inc.", null, null, "Discord"), Category.Services, "Discord (on Cloudflare)", "Discord");
        C("other app on Google Cloud stays Cloud", Ep(null, "35.213.11.23", false, 443, null, "23.11.213.35.bc.googleusercontent.com", null, "Some Game"), Category.Cloud, "Google Cloud");
        C("game's own bucket on AWS", Ep("galaxyraiders-prod.s3.amazonaws.com", "52.1.1.9", false, 443, null, null, null, "Galaxy Raiders"), Category.Services, "Galaxy Raiders (on Amazon", "Galaxy Raiders");
        C("tracker still a tracker for Discord", Ep("app.adjust.com", "52.1.1.10", false, 443, null, null, null, "Discord"), Category.Attribution, "Adjust", "Discord");
        Check(Classifier.BaseDomain("a.b.example.co.uk") == "example.co.uk", "BaseDomain co.uk");
        Check(Classifier.BaseDomain("x.y.example.com") == "example.com", "BaseDomain com");

        Console.WriteLine("RDAP parsing:");
        string arin = "{\"objectClassName\":\"ip network\",\"handle\":\"NET-52-0-0-0-1\",\"startAddress\":\"52.0.0.0\",\"endAddress\":\"52.79.255.255\",\"name\":\"AT-88-Z\",\"entities\":[{\"handle\":\"AT-88-Z\",\"vcardArray\":[\"vcard\",[[\"version\",{},\"text\",\"4.0\"],[\"fn\",{},\"text\",\"Amazon Technologies Inc.\"],[\"kind\",{},\"text\",\"org\"]]],\"roles\":[\"registrant\"],\"entities\":[{\"handle\":\"ANO24-ARIN\",\"vcardArray\":[\"vcard\",[[\"fn\",{},\"text\",\"Amazon EC2 Network Operations\"]]],\"roles\":[\"noc\",\"abuse\"]}]}]}";
        IPAddress s, e;
        string own = Rdap.ParseOwner(arin, out s, out e);
        Check(own == "Amazon Technologies Inc." && s.ToString() == "52.0.0.0" && e.ToString() == "52.79.255.255", "ARIN-style -> " + own + " " + s + "-" + e);
        string ripe = "{\"handle\":\"185.25.180.0 - 185.25.183.255\",\"startAddress\":\"185.25.180.0\",\"endAddress\":\"185.25.183.255\",\"name\":\"VALVE-NET\",\"entities\":[{\"handle\":\"VC1234-RIPE\",\"roles\":[\"administrative\",\"technical\"],\"vcardArray\":[\"vcard\",[[\"fn\",{},\"text\",\"Valve Admin\"]]]},{\"handle\":\"ORG-VC14-RIPE\",\"roles\":[\"registrant\"],\"vcardArray\":[\"vcard\",[[\"version\",{},\"text\",\"4.0\"],[\"fn\",{},\"text\",\"Valve Corporation\"]]]}]}";
        own = Rdap.ParseOwner(ripe, out s, out e);
        Check(own == "Valve Corporation", "RIPE-style -> " + own);
        string bare = "{\"startAddress\":\"8.8.8.0\",\"endAddress\":\"8.8.8.255\",\"name\":\"GOGL\"}";
        own = Rdap.ParseOwner(bare, out s, out e);
        Check(own == "GOGL", "name fallback -> " + own);

        Console.WriteLine("Game detection:");
        var d1 = GameDetector.Describe(100, @"C:\Program Files (x86)\Steam\steamapps\common\Warframe\Warframe.x64.exe", null);
        Check(d1.Kind == AppKind.Game && d1.Name == "Warframe", "steam game -> " + d1.Name + " " + d1.Kind);
        var d1b = GameDetector.Describe(101, @"C:\Program Files (x86)\Steam\steamapps\common\Warframe\Tools\CrashHandler.exe", null);
        Check(d1b.Key == d1.Key, "crash handler grouped with its game");
        var d2 = GameDetector.Describe(102, @"C:\Program Files\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", null);
        Check(d2.Kind == AppKind.Launcher && d2.Name == "Epic Games Launcher", "epic launcher -> " + d2.Name);
        var d3 = GameDetector.Describe(103, @"C:\Program Files (x86)\Steam\steam.exe", null);
        Check(d3.Kind == AppKind.Launcher && d3.Name == "Steam", "steam.exe -> " + d3.Name);
        var d4 = GameDetector.Describe(104, @"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe", null);
        Check(d4.Kind == AppKind.AntiCheat, "EAC -> " + d4.Kind);
        var d5 = GameDetector.Describe(105, @"C:\Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe", null);
        Check(d5.Kind == AppKind.Game && d5.Name == "VALORANT", "valorant -> " + d5.Name);
        var d6 = GameDetector.Describe(106, @"C:\Riot Games\Riot Client\RiotClientServices.exe", null);
        Check(d6.Kind == AppKind.Launcher, "riot client -> " + d6.Name + " " + d6.Kind);
        var d7 = GameDetector.Describe(107, @"C:\Users\kyle\AppData\Local\Roblox\Versions\version-abc\RobloxPlayerBeta.exe", null);
        Check(d7.Kind == AppKind.Game && d7.Name == "Roblox", "roblox -> " + d7.Name);
        var d8 = GameDetector.Describe(4, null, null);
        Check(d8.Kind == AppKind.System, "pid 4 -> system");
        var d9 = GameDetector.Describe(108, @"C:\Windows\System32\svchost.exe", null);
        Check(d9.Kind == AppKind.App, "svchost -> app " + d9.Name);

        Console.WriteLine("AllScope's own connections:");
        var sx = Classifier.ExplainSelf("rdap.arin.net", "192.0.2.1", null);
        Check(sx.Self && sx.Why == "owner lookup" && sx.Note.Contains("Options") && sx.Company.StartsWith("AllScope"), "rdap.arin.net -> " + sx.Company);
        Check(Classifier.ExplainSelf("api.github.com", "192.0.2.2", null).Why == "update check", "api.github.com -> update check");
        Check(Classifier.ExplainSelf("release-assets.githubusercontent.com", "192.0.2.8", null).Why == "update check", "the update download -> update check");
        Check(Classifier.ExplainSelf("standards-oui.ieee.org", "192.0.2.3", null).Why == "device-maker list", "ieee -> device-maker list");
        Check(Classifier.ExplainSelf("speed.cloudflare.com", "192.0.2.4", null).Why == "speed test", "cloudflare speed test");
        Check(Classifier.ExplainSelf(null, "1.1.1.1", null).Why == "DNS timing", "1.1.1.1 -> DNS timing");
        Check(Classifier.ExplainSelf(null, "9.9.9.9", new List<int> { 0x10000 | 53 }).Why == "DNS timing", "any UDP 53 -> DNS timing");
        Check(Classifier.ExplainSelf("download.db-ip.com", "192.0.2.5", null).Why == "globe country list", "db-ip -> globe country list");
        var odd = Classifier.ExplainSelf("tracker.example.com", "192.0.2.6", null);
        Check(odd.Why == "unexpected" && odd.Note.Contains("Report a problem"), "anything else is flagged as unexpected");
        Check(Classifier.ExplainSelf("notgithub.com", "192.0.2.7", null).Why == "unexpected", "look-alike domains aren't trusted");

        Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
        return fails == 0 ? 0 : 1;
    }
}
