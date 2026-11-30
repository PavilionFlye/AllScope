using System; using System.Collections.Generic; using System.IO; using System.Threading; using AllScope;
static class ReportTest {
  static int Main() {
    Theme.Init(96);
    var m = new TrafficMonitor(); var demo = new DemoFeeder(m); demo.Start();
    Thread.Sleep(26000);
    var s = new Settings(); var up = new Dictionary<string, RateMeter>(); var down = new Dictionary<string, RateMeter>();
    var snap = ViewModel.Build(m, s, up, down);
    foreach (var av in snap.Apps) if (av.App.Name == "Idle Farm Tycoon") Console.WriteLine(Report.TextSummary(av, TimeSpan.FromMinutes(42)));
    Console.WriteLine(Report.TextSummaryAll(snap, TimeSpan.FromMinutes(42)));
    File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "report.html"), Report.Html(snap, TimeSpan.FromMinutes(42), true));
    demo.Dispose(); m.Dispose(); return 0;
  }
}
