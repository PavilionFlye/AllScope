using System; using System.IO; using System.Linq; using AllScope;
// "Earlier": episodic suggestions (data spikes, big uploads) leave the warnings when they stop and are kept with their details.
static class EarlierTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }

  static int Main() {
    string file = Path.Combine(Path.GetTempPath(), "allscope-earlier-test.txt");
    try { File.Delete(file); } catch { }
    var t = new DateTime(2026, 11, 30, 14, 0, 0);
    var log = new EarlierLog { FilePath = file, Now = () => t };
    var s = new Suggestion { Key = "volume|slack", Title = "Slack is uploading 4.6× more than usual", Reason = "Mostly cloud: AWS", Stat = "4.6× usual", BlockGroup = "aws", BlockCompany = "Amazon Web Services" };

    // happening: one open stretch, extended while it goes on
    log.Seen(s, "slack", "Slack", "files.slack.com  ↑ 182 MB", "Zoom ↑ 31 MB");
    t = t.AddMinutes(10);
    log.Seen(s, "slack", "Slack", null, null);
    Check(log.Items.Count == 1 && log.Items[0].Open, "one open stretch while it's happening");
    Check(log.Closed().Count == 0, "nothing in Earlier yet");

    // it stops
    t = t.AddMinutes(5);
    log.CloseAllExcept(new string[0]);
    var e = log.Closed().Single();
    Check(!e.Open && (e.LastActive - e.Start).TotalMinutes == 10, "closed when it stopped, start and end kept");
    Check(e.Servers.Contains("files.slack.com") && e.Others.Contains("Zoom") && e.BlockGroup == "aws", "where it went, what else was busy, and what to block are kept");
    Check(EarlierLog.PastTitle(e.Title) == "Slack was uploading 4.6× more than usual", "told in the past tense");

    // comes back within 20 minutes: the same stretch carries on
    t = t.AddMinutes(8);
    log.Seen(s, "slack", "Slack", null, null);
    Check(log.Items.Count == 1 && log.Items[0].Open, "a quick return continues the same stretch");
    t = t.AddMinutes(1);
    log.CloseAllExcept(new string[0]);

    // comes back much later: a second time
    t = t.AddHours(3);
    log.Seen(s, "slack", "Slack", null, null);
    Check(log.Items.Count == 2 && log.Items.Last().Times == 2, "a later return is the second time");
    Check(log.Before("volume|slack").Count == 1, "the earlier time is listed as before");
    log.CloseAllExcept(new string[0]);

    // saved and read back (tabs and line breaks in the text survive)
    log.Items[0].Servers = "a\tb\nc\\d";
    log.Seen(new Suggestion { Key = "x", Title = "x" }, null, null, null, null); log.CloseAllExcept(new string[0]);
    log.Save();
    var back = new EarlierLog { FilePath = file, Now = () => t };
    Check(back.Items.Count == 3, "saved and read back");
    Check(back.Items[0].Servers == "a\tb\nc\\d", "text with tabs and line breaks round-trips");
    Check(back.Items.All(x => !x.Open), "anything open when AllScope closed reads back as stopped");

    // old ones expire
    var later = new EarlierLog { FilePath = file, Now = () => t.AddDays(EarlierLog.KeepDays + 1) };
    Check(later.Items.Count == 0, "older than " + EarlierLog.KeepDays + " days is dropped");

    // forget
    back.Forget(back.Items[0]);
    Check(back.Items.Count == 2, "forget removes one");
    try { File.Delete(file); } catch { }

    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails == 0 ? 0 : 1;
  }
}
