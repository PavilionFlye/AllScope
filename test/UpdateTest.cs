using System; using AllScope;
static class UpdateTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static int Main() {
    Check(UpdateCheck.ParseTag("v1.9.0") == new Version(1, 9, 0, 0), "v1.9.0 parsed");
    Check(UpdateCheck.ParseTag("AllScope 2.0") == new Version(2, 0, 0, 0), "'AllScope 2.0' parsed");
    Check(UpdateCheck.ParseTag("latest") == null, "no number -> null");
    Check(UpdateCheck.IsNewer(new Version(1, 9, 0, 0), new Version(1, 8, 1, 0)), "1.9.0 is newer than 1.8.1");
    Check(!UpdateCheck.IsNewer(new Version(1, 8, 1, 0), new Version(1, 8, 1, 0)), "same version isn't newer");
    Check(!UpdateCheck.IsNewer(new Version(1, 8, 0, 0), new Version(1, 8, 1, 0)), "older isn't newer");
    Check(UpdateCheck.IsNewer(new Version(1, 10, 0, 0), new Version(1, 9, 3, 0)), "1.10 is newer than 1.9.3 (not text order)");
    Check(!UpdateCheck.IsNewer(null, new Version(1, 0)), "missing release -> not newer");
    string s = UpdateCheck.Scrub(@"at C:\Users\Kyle Smith\AppData\Local\AllScope\x.txt and c:\users\bob\Desktop");
    Check(!s.Contains("Kyle") && !s.Contains("bob") && s.Contains(@"C:\Users\…\AppData"), "user names removed from paths: " + s);
    string url = UpdateCheck.IssueUrl("Crash on Audio tab", "System.NullReferenceException at X");
    Check(url.StartsWith("https://github.com/PavilionFlye/AllScope/issues/new?title=Crash%20on%20Audio%20tab&body="), "issue link points at the repo with the title");
    Check(Uri.UnescapeDataString(url).Contains("AllScope " + UpdateCheck.Current) && Uri.UnescapeDataString(url).Contains("NullReferenceException"), "issue body has the version and the errors");
    Check(UpdateCheck.IssueUrl("t", new string('x', 20000)).Length < 20000, "very long logs are cut so the link still works");
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
