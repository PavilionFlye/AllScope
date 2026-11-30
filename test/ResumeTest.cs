using System; using System.Collections.Generic; using System.IO; using System.Linq; using AllScope; using DropScope.Core; using DropScope.Platform;
// "Pick up where it left off": the pieces that get saved and read back, and carrying on a Connection session.
static class ResumeTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static T RoundTrip<T>(Action<BinaryWriter> write, Func<BinaryReader, T> read) {
    var ms = new MemoryStream(); var w = new BinaryWriter(ms); write(w); w.Flush(); ms.Position = 0; return read(new BinaryReader(ms));
  }
  static int Main() {
    // per-app activity (suggestions) survives a save and load, including the last-hour slots
    var a = new AppActivity();
    a.Add(Category.Analytics, 5000, 100); a.Add(Category.Gameplay, 20000, 90000);
    a.SavedMinutes = 0.5; a.SavedSent = 1000;
    var b = RoundTrip(w => a.Write(w), AppActivity.Read);
    Check(b.Sent == a.Sent && b.Recv == a.Recv && b.ActiveMinutes == a.ActiveMinutes && b.SavedSent == 1000 && b.SavedMinutes == 0.5, "app activity totals come back");
    Check(b.CatSent[(int)Category.Analytics] == 5000 && b.SentLastMinutes(5) == 25000 && b.ActiveWithin(2), "categories and the last-hour slots come back");

    // the learned history "as it was at start" can be put back, so a restart doesn't move the goalposts
    var bl = new Baselines { InMemoryOnly = true };
    bl.Seed("game", "Game", 100, new Dictionary<Category, double> { { Category.Gameplay, 1000 } });
    var saved = bl.AtStart();
    var bl2 = new Baselines { InMemoryOnly = true };
    bl2.SetAtStart(saved);
    Check(bl2.History("game") != null && bl2.History("game").Minutes == 100 && bl2.History("game").Sent == 100000, "history at start is restored");

    // heat samples and busy stretches
    var hs = new HeatSample { When = DateTime.Now, Cpu = 55.5, Gpu = 12, Temp = 61, Fans = { new KeyValuePair<string, double>("CPU fan", 1200) }, TopCpu = { new KeyValuePair<string, double>("game", 40) } };
    var hs2 = RoundTrip(w => hs.Write(w), HeatSample.Read);
    Check(hs2.When == hs.When && hs2.Cpu == 55.5 && double.IsNaN(hs2.GpuTemp) && hs2.Fans.Count == 1 && hs2.TopCpu[0].Key == "game", "heat sample comes back (and unknown temperatures stay unknown)");
    var lm = new LoudMoment { Start = DateTime.Now.AddMinutes(-3), End = DateTime.Now, PeakCpu = 90, Marked = true, Samples = 12 };
    lm.CpuByApp["game"] = 400;
    var lm2 = RoundTrip(w => lm.Write(w), LoudMoment.Read);
    Check(lm2.Marked && lm2.PeakCpu == 90 && lm2.CpuByApp["game"] == 400 && !lm2.Open, "busy stretch comes back (closed)");

    // Connection: when a saved session can be carried on
    var cfg = new AppSettings();
    cfg.Targets = new List<TargetInfo> { new TargetInfo("gw", TargetRole.Gateway, "Router", "192.168.1.1"), new TargetInfo("pub", TargetRole.Loopback, "This PC", "127.0.0.1") };
    Func<long, SessionData> make = lastMs => {
      var s = new SessionData { StartMs = lastMs - 600000, IntervalMs = cfg.IntervalMs, Targets = cfg.Targets.Select(t => new TargetInfo(t.Id, t.Role, t.Label, t.Address)).ToList() };
      s.Nic.Id = "{nic}";
      s.AddTick(lastMs, new float[] { 1, 12 }, new SysSample());
      return s;
    };
    string why;
    long now = TimeUtil.NowMs();
    Check(ProbeMonitor.CanContinue(make(now - 60000), cfg, "{nic}", 12, 7, out why), "a session from a minute ago carries on");
    Check(!ProbeMonitor.CanContinue(make(now - 13 * 3600000L), cfg, "{nic}", 12, 7, out why) && why.Contains("long ago"), "one from 13 hours ago doesn't (" + why + ")");
    Check(!ProbeMonitor.CanContinue(make(now - 60000), cfg, "{other}", 12, 7, out why), "a different adapter starts a new session");
    var moved = make(now - 60000); moved.Targets[1].Address = "8.8.8.8";
    Check(!ProbeMonitor.CanContinue(moved, cfg, "{nic}", 12, 7, out why) && why == "targets changed", "changed targets start a new session");
    var old = make(now - 60000); old.StartMs = now - 8L * 86400000;
    Check(!ProbeMonitor.CanContinue(old, cfg, "{nic}", 12, 7, out why), "a week-long session is closed off");

    // carrying on appends to the same files: both runs' samples load back as one session
    string dir = Path.Combine(Path.GetTempPath(), "allscope-resume-test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
    var s1 = make(now - 120000); s1.FolderPath = dir;
    using (var w1 = new SessionWriter(s1, dir)) { w1.WriteTick(now - 120000, new float[] { 1, 12 }, new SysSample { Link = 1 }); w1.WriteMarker(new Marker { TimeMs = now - 119000, Note = "first run" }); }
    var back = SessionIO.Load(dir);
    using (var w2 = new SessionWriter(back, dir)) { w2.WriteTick(now - 1000, new float[] { 2, 14 }, new SysSample { Link = 1 }); }
    var both = SessionIO.Load(dir);
    Check(both.TickCount == 2 && both.TimeMs[0] == now - 120000 && both.TimeMs[1] == now - 1000, "carried-on session has the ticks from both runs (" + both.TickCount + ")");
    Check(both.MarkersSnapshot().Count == 1 && File.ReadAllLines(Path.Combine(dir, "samples.csv")).Count(l => l.StartsWith("time_ms")) == 1, "nothing duplicated, one header");
    try { Directory.Delete(dir, true); } catch { }

    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
