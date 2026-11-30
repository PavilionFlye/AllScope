using System; using System.Collections.Generic; using System.Linq; using AllScope;
static class DownloadTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static string Top(DownloadFacts f) { return DownloadVerdict.Judge(f).First().Title; }
  static int Main() {
    Check(Top(new DownloadFacts { Launcher = null, LinePeakMbps = 500 }).StartsWith("No game launcher download"), "nothing downloading -> asks to start one");
    Check(DownloadVerdict.ServerFixes("Battle.net")[0].StartsWith("Battle.net"), "Battle.net gets its own server tips");
    Check(Top(new DownloadFacts { Launcher = "Steam", LauncherMbps = 90, LinePeakMbps = 95, LinkMbps = 100 }).Contains("cable link is only 100"), "100 Mbps link on Ethernet -> cable");
    Check(!DownloadVerdict.Judge(new DownloadFacts { Launcher = "Steam", LauncherMbps = 80, LinePeakMbps = 90, LinkMbps = 100 }).Any(d => d.Title.Contains("cable")) == false, "100 Mbps link still flagged when line ~= link");
    Check(!DownloadVerdict.Judge(new DownloadFacts { Launcher = "Steam", LauncherMbps = 40, LinePeakMbps = 50, LinkMbps = 100, Wifi = false }).Any(d => d.Title.Contains("cable")), "100 Mbps link on a 50 Mbps plan is fine");
    Check(Top(new DownloadFacts { Launcher = "Steam", LauncherMbps = 200, LinePeakMbps = 900, LinkMbps = 1000, DiskBusyPct = 98 }).Contains("maxed out"), "busy disk -> disk");
    Check(Top(new DownloadFacts { Launcher = "Steam", LauncherMbps = 150, LinePeakMbps = 900, LinkMbps = 1000, DiskBusyPct = 30, CpuPct = 20, LauncherCpuCores = 0.3 }).Contains("server is the slow part"), "everything fine but slow -> server/region");
    var srv = DownloadVerdict.Judge(new DownloadFacts { Launcher = "Steam", LauncherMbps = 150, LinePeakMbps = 900, LinkMbps = 1000 }).First();
    Check(srv.Fixes.Any(x => x.Contains("Download region")), "Steam server fix mentions download region");
    Check(Top(new DownloadFacts { Launcher = "Epic Games", LauncherMbps = 850, LinePeakMbps = 900, LinkMbps = 1000 }).Contains("whole connection"), "launcher ~ line -> plan is the limit");
    Check(DownloadVerdict.Judge(new DownloadFacts { Launcher = "Steam", LauncherMbps = 100, LinePeakMbps = 500, LinkMbps = 1000, Others = new List<KeyValuePair<string,double>> { new KeyValuePair<string,double>("OneDrive", 200) } }).Any(d => d.Title.Contains("Other apps")), "big competing download flagged");
    Check(DownloadVerdict.Judge(new DownloadFacts { Launcher = "Steam", LauncherMbps = 100, LinePeakMbps = 500, LinkMbps = 300, Wifi = true, WifiSignal = 40, WifiRxMbps = 300 }).Any(d => d.Title.StartsWith("Wi-Fi")), "weak Wi-Fi flagged");
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
