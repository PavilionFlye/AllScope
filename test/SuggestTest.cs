using System; using System.Collections.Generic; using System.Linq; using System.Threading; using AllScope;
class NoRemedies : IRemedies {
  public void BlockGroups(AppView av, List<string> g, string w) {} public void BlockForApp(string g, AppGroup a) {} public void BlockApp(AppGroup a) {}
  public void EndTask(AppGroup a) {} public void ShowOnMap(string k) {} public void LookUp(string h) {} public void ShowBlocks() {}
}
static class SuggestTest {
  static int Main() {
    Theme.Init(96);
    var m = new TrafficMonitor(); var demo = new DemoFeeder(m); demo.Start();
    var acts = new Dictionary<string, AppActivity>();
    var bl = new Baselines { InMemoryOnly = true };
    bl.Seed("lib:steam:galaxy raiders", "Galaxy Raiders", 340, new Dictionary<Category, double> { { Category.Gameplay, 520 * 1024 }, { Category.Services, 25 * 1024 }, { Category.Telemetry, 30 * 1024 }, { Category.Analytics, 6 * 1024 } });
    bl.Seed("lib:epic:pixel kart online", "Pixel Kart Online", 600, new Dictionary<Category, double> { { Category.Gameplay, 360 * 1024 }, { Category.Telemetry, 200 * 1024 }, { Category.Services, 70 * 1024 }, { Category.Crash, 2 * 1024 } });
    var deltas = new List<Delta>();
    var end = DateTime.UtcNow.AddSeconds(35);
    var settings = new Settings { GamesOnly = false };
    var up = new Dictionary<string, RateMeter>(); var down = new Dictionary<string, RateMeter>();
    while (DateTime.UtcNow < end) {
      Thread.Sleep(100); deltas.Clear(); m.Drain(deltas);
      foreach (var d in deltas) { var ep = d.Ep; if (ep.Ip.IsLocal) continue; if (ep.Class == null || ep.ClassStamp != m.Names.Version) { ep.Class = Classifier.Classify(ep, ep.App.Name); ep.ClassStamp = m.Names.Version; }
        AppActivity a; if (!acts.TryGetValue(ep.App.Key, out a)) { a = new AppActivity(); acts[ep.App.Key] = a; } a.Add(ep.Class.Cat, d.Sent, d.Recv); }
    }
    var snap = ViewModel.Build(m, settings, up, down);
    var list = SuggestionEngine.Build(snap, acts, bl, settings, new NoRemedies(), 1);
    foreach (var s in list) Console.WriteLine(Suggestion.TagOf(s.Sev).PadRight(13) + (s.App != null ? s.App.App.Name : "").PadRight(18) + s.Title + "   [" + s.Stat + "]  actions: " + string.Join(" / ", s.Actions.Select(x => x.Label)));
    var vol = list.FirstOrDefault(s => s.Key == "volume|lib:steam:galaxy raiders");
    if (vol != null) Console.WriteLine("\n--- Galaxy Raiders normal-text ---\n" + vol.NormalText);
    demo.Dispose(); m.Dispose(); return 0;
  }
}
