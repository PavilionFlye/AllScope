using System; using System.Collections.Generic; using System.Linq; using AllScope;
static class BlockTests {
  static int fails = 0;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static int Main() {
    Console.WriteLine("Firewall command building:");
    var everywhere = new BlockRule { Id = "abc", Scope = BlockScope.Everywhere, Label = "Tracker \"X\"", Ips = new List<string> { "198.51.100.4", "2001:db8::5" } };
    var c1 = Firewall.AddCommands(everywhere);
    Check(c1.Count == 1 && c1[0].Contains("remoteip=198.51.100.4,2001:db8::5") && !c1[0].Contains("program=") && c1[0].Contains("dir=out action=block"), "everywhere/IPs -> " + c1[0]);
    Check(!c1[0].Contains("\"X\""), "quotes in labels are neutralised");
    Check(Firewall.AddCommands(new BlockRule { Scope = BlockScope.Everywhere }).Count == 0, "no IPs + no programs -> NO command (would block whole PC)");
    var appOnly = new BlockRule { Id = "def", Scope = BlockScope.AppOnly, Label = "AppLovin", AppName = "Game", Ips = new List<string> { "203.0.113.9" }, Programs = new List<string> { @"C:\Games\A\a.exe", @"C:\Games\A\b.exe" } };
    var c2 = Firewall.AddCommands(appOnly);
    Check(c2.Count == 2 && c2.All(c => c.Contains("remoteip=203.0.113.9") && c.Contains("name=\"AllScope block def\"")) && c2[0].Contains(@"program=""C:\Games\A\a.exe""") && c2[1].Contains(@"program=""C:\Games\A\b.exe"""), "app-only -> one rule per program, same name");
    var whole = new BlockRule { Id = "ghi", Scope = BlockScope.WholeApp, Label = "Quest", Programs = new List<string> { @"C:\Program Files\Oculus\Support\oculus-runtime\OVRServer_x64.exe" } };
    var c3 = Firewall.AddCommands(whole);
    Check(c3.Count == 1 && c3[0].Contains("program=") && !c3[0].Contains("remoteip"), "whole app -> program only");

    Console.WriteLine("Firewall COM rule specs:");
    var s2 = Firewall.Specs(appOnly);
    Check(s2.Count == 2 && s2.All(x => x.Name == "AllScope block def" && x.RemoteAddresses == "203.0.113.9") && s2[0].Program == @"C:\Games\A\a.exe", "app-only -> one COM rule per program");
    var s1 = Firewall.Specs(everywhere);
    Check(s1.Count == 1 && s1[0].Program == null && s1[0].RemoteAddresses == "198.51.100.4,2001:db8::5" && !s1[0].Description.Contains("\""), "everywhere -> IP-only rule, no program, quotes cleaned");
    var s3 = Firewall.Specs(whole);
    Check(s3.Count == 1 && s3[0].RemoteAddresses == null && s3[0].Program != null, "whole app -> program only, any address");
    Check(Firewall.Specs(new BlockRule { Scope = BlockScope.Everywhere }).Count == 0, "empty -> no COM rule");
    var many = new BlockRule { Id = "m", Scope = BlockScope.Everywhere, Ips = Enumerable.Range(0, 600).Select(i => "198.51." + (i / 250) + "." + (i % 250 + 1)).ToList() };
    Check(Firewall.Specs(many)[0].RemoteAddresses.Split(',').Length == Firewall.MaxIps, "IP list capped at " + Firewall.MaxIps);
    Check(Firewall.DeleteRule("Some other rule") == null, "delete ignores rules that aren't AllScope's");

    Console.WriteLine("Safety guards:");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.Everywhere }) != null, "empty rule refused");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.AppOnly, Programs = new List<string> { @"C:\x.exe" } }) != null, "app-only without IPs refused (would become whole-app block)");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.WholeApp }) != null, "whole-app without program refused");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.Everywhere, Hosts = new List<string> { "v10.events.data.microsoft.com" } }) != null, "Microsoft host in hosts file refused");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.Everywhere, Ips = new List<string> { "192.168.1.1" } }) != null, "private IP refused");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.Everywhere, Hosts = new List<string> { "graph.facebook.com" } }) == null, "normal tracker host allowed");
    Check(BlockManager.Validate(new BlockRule { Scope = BlockScope.Everywhere, Hosts = new List<string> { "a.com" }, Programs = new List<string> { @"C:\a.exe" } }) != null, "everywhere rule can't carry programs");
    Check(Safety.IsProtectedPath(null), "null path is protected");
    Check(Safety.IsMicrosoftHost("settings-win.data.microsoft.com") && !Safety.IsMicrosoftHost("graph.facebook.com") && !Safety.IsMicrosoftHost("notmicrosoft.com"), "Microsoft host detection");

    Console.WriteLine("Hosts file editing:");
    string orig = "# Copyright (c) Microsoft\r\n127.0.0.1 mything.local\r\n";
    string a = HostsFile.Rewrite(orig, new[] { "graph.facebook.com", "launches.appsflyersdk.com" });
    Check(a.StartsWith(orig.TrimEnd()) && a.Contains("0.0.0.0 graph.facebook.com") && a.Contains(":: graph.facebook.com") && a.Contains("0.0.0.0 launches.appsflyersdk.com"), "adds marked section, keeps existing lines");
    string b = HostsFile.Rewrite(a, new[] { "launches.appsflyersdk.com" });
    Check(!b.Contains("graph.facebook.com") && b.Contains("launches.appsflyersdk.com") && b.Contains("mything.local"), "rewrite replaces only our section");
    string cc = HostsFile.Rewrite(b, new string[0]);
    Check(cc.Replace("\r\n", "\n").TrimEnd() == orig.Replace("\r\n", "\n").TrimEnd() && !cc.Contains("AllScope"), "empty set removes section, original restored");
    Check(HostsFile.Rewrite(a, new[] { "graph.facebook.com", "launches.appsflyersdk.com" }) == a, "idempotent");
    var ours = HostsFile.OurLines(a);
    Check(ours.Count == 4 && ours.Contains("0.0.0.0 graph.facebook.com") && ours.Contains(":: launches.appsflyersdk.com") && !ours.Any(l => l.Contains("localhost")), "OurLines lists only AllScope's section");
    Check(HostsFile.OurLines(orig).Count == 0 && HostsFile.OurLines(null).Count == 0, "OurLines empty without a section");
    Check(!HostsFile.Rewrite(orig, new[] { "bad host;rm", "x" }).Contains("bad"), "invalid hostnames skipped");
    string legacy = orig + "\r\n# >>> LeakScope blocks (managed by LeakScope - change them in the app)\r\n0.0.0.0 graph.facebook.com\r\n:: graph.facebook.com\r\n# <<< LeakScope blocks\r\n";
    string mig = HostsFile.Rewrite(legacy, new[] { "graph.facebook.com" });
    Check(!mig.Contains("LeakScope") && mig.Contains("# >>> AllScope blocks") && mig.Split(new[] { "0.0.0.0 graph.facebook.com" }, StringSplitOptions.None).Length == 2 && mig.Contains("mything.local"), "LeakScope 1.x section replaced by AllScope's, nothing duplicated");

    Console.WriteLine("Persistence:");
    appOnly.Hosts = new List<string>(); appOnly.GroupKey = "0|AppLovin"; appOnly.AppKey = "lib:steam:game"; appOnly.AutoExtend = true; appOnly.Cat = Category.Advertising;
    var back = BlockRule.Parse(appOnly.Serialize());
    Check(back != null && back.Id == "def" && back.Scope == BlockScope.AppOnly && back.Programs.Count == 2 && back.Ips[0] == "203.0.113.9" && back.AutoExtend && back.Cat == Category.Advertising && back.GroupKey == "0|AppLovin", "rule round-trips");
    Check(BlockRule.Parse("garbage") == null, "bad line ignored");

    Console.WriteLine("Sinkhole detection:");
    var addrs = new List<NetAddr>(); var al = new List<string>(); bool sink;
    DnsResults.Parse("0.0.0.0;::;", addrs, al, out sink);
    Check(sink && addrs.Count == 0, "0.0.0.0 / :: answer flagged as blocked");
    addrs.Clear(); DnsResults.Parse("::ffff:157.240.1.1;", addrs, al, out sink);
    Check(!sink && addrs.Count == 1, "normal answer not flagged");

    var ext = HostsFile.ExternalBlocks("127.0.0.1 localhost\r\n0.0.0.0 ads.example.com tracker.example.net # list\r\n:: metrics.example.org\r\n192.168.1.5 nas.home\r\n# 0.0.0.0 commented.example.com\r\n# >>> AllScope blocks (managed by AllScope - change them in the app)\r\n0.0.0.0 ours.example.com\r\n# <<< AllScope blocks\r\n");
    Check(ext.Contains("ads.example.com") && ext.Contains("tracker.example.net") && ext.Contains("METRICS.example.org"), "external hosts-file blocks are read");
    Check(!ext.Contains("localhost") && !ext.Contains("nas.home") && !ext.Contains("commented.example.com") && !ext.Contains("ours.example.com"), "localhost, real mappings, comments and our own section are not external blocks");
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
