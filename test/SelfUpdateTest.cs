using System; using System.Collections.Generic; using System.IO; using System.IO.Compression; using System.Linq; using System.Text; using AllScope;
static class SelfUpdateTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }

  static string MakeZip(string path, Dictionary<string, byte[]> files) {
    if (File.Exists(path)) File.Delete(path);
    using (var fs = File.Create(path)) using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
      foreach (var f in files) { var e = z.CreateEntry(f.Key); using (var s = e.Open()) s.Write(f.Value, 0, f.Value.Length); }
    return path;
  }
  static byte[] B(string s) { return Encoding.UTF8.GetBytes(s); }

  static int Main() {
    // the release as GitHub's API describes it
    var json = "{\"tag_name\":\"v1.12.0\",\"html_url\":\"https://github.com/PavilionFlye/AllScope/releases/tag/v1.12.0\",\"body\":\"## [1.12.0]\\n\\nOne-click **updates**: AllScope can now update `itself`.\\nSecond line.\\n\\n### New\\n- stuff\",\"assets\":[" +
      "{\"name\":\"AllScope-FileWatch-addon-1.12.0.zip\",\"size\":20807,\"digest\":\"sha256:43617086707930fed1e5c140f3f5941983367c6ef5c463472f926b955b3dbebd\",\"browser_download_url\":\"https://github.com/PavilionFlye/AllScope/releases/download/v1.12.0/AllScope-FileWatch-addon-1.12.0.zip\"}," +
      "{\"name\":\"AllScope-1.12.0.zip\",\"size\":712781,\"digest\":\"sha256:9FAF6E2D2DD31BDF4B9ED5936DD6472C52386C3EAAFDEAF1A315D182BDDA4201\",\"browser_download_url\":\"https://github.com/PavilionFlye/AllScope/releases/download/v1.12.0/AllScope-1.12.0.zip\"}]}";
    var o = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
    var r = UpdateCheck.ParseRelease(o);
    Check(r.Version == new Version(1, 12, 0, 0) && r.Tag == "v1.12.0", "release version parsed");
    Check(r.ZipUrl == "https://github.com/PavilionFlye/AllScope/releases/download/v1.12.0/AllScope-1.12.0.zip", "the app zip is picked, not the add-on");
    Check(r.ZipSize == 712781 && r.Sha256 == "9faf6e2d2dd31bdf4b9ed5936dd6472c52386c3eaafdeaf1a315d182bdda4201", "size and checksum read (lower-cased)");
    Check(SelfUpdate.CanInstall(r), "release with a checksum can be installed");
    var noDigest = UpdateCheck.ParseRelease(new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json.Replace("\"digest\":\"sha256:9FAF6E2D2DD31BDF4B9ED5936DD6472C52386C3EAAFDEAF1A315D182BDDA4201\",", "")) as Dictionary<string, object>);
    Check(noDigest.ZipUrl != null && noDigest.Sha256 == null && !SelfUpdate.CanInstall(noDigest), "no checksum -> not installed automatically");
    Check(UpdateCheck.ParseRelease(new Dictionary<string, object> { { "tag_name", "v2.0.0" } }).ZipUrl == null, "release without assets -> no zip");

    Check(SelfUpdate.IsOurAsset("https://github.com/PavilionFlye/AllScope/releases/download/v1.12.0/AllScope-1.12.0.zip"), "our release link accepted");
    Check(!SelfUpdate.IsOurAsset("http://github.com/PavilionFlye/AllScope/releases/download/v1.12.0/AllScope-1.12.0.zip"), "plain http refused");
    Check(!SelfUpdate.IsOurAsset("https://github.com/someone/AllScope/releases/download/v1.12.0/AllScope-1.12.0.zip"), "another repository refused");
    Check(!SelfUpdate.IsOurAsset("https://github.com.evil.example/PavilionFlye/AllScope/releases/download/v1/x.zip"), "look-alike host refused");
    Check(!SelfUpdate.IsOurAsset("https://evil.example/?https://github.com/PavilionFlye/AllScope/releases/download/"), "link to another site refused");

    string sum = SelfUpdate.Summary(r.Notes);
    Check(sum == "One-click updates: AllScope can now update itself. Second line.", "what's new summary: " + sum);
    Check(SelfUpdate.Summary(new string('w', 30) + " " + string.Join(" ", Enumerable.Repeat("word", 200)), 100).Length <= 101, "summary is cut short");

    string work = Path.Combine(Path.GetTempPath(), "allscope-selfupdate-test-" + Guid.NewGuid().ToString("N").Substring(0, 6));
    Directory.CreateDirectory(work);
    try {
      // unpacking
      string zip = MakeZip(Path.Combine(work, "ok.zip"), new Dictionary<string, byte[]> { { "AllScope/AllScope.exe", B("new exe") }, { "AllScope/README.txt", B("new readme") }, { "AllScope/Fixes/01-eee-off.ps1", B("new fix") }, { "AllScope/Fixes/09-brand-new.ps1", B("added") }, { "Other/ignored.txt", B("x") } });
      string root = SelfUpdate.Extract(zip, Path.Combine(work, "t1"));
      Check(File.ReadAllText(Path.Combine(root, "AllScope.exe")) == "new exe" && File.Exists(Path.Combine(root, "Fixes", "09-brand-new.ps1")), "zip unpacked");
      Check(!File.Exists(Path.Combine(root, "ignored.txt")) && !Directory.Exists(Path.Combine(root, "Other")), "files outside the AllScope folder ignored");
      bool refused = false;
      try { SelfUpdate.Extract(MakeZip(Path.Combine(work, "slip.zip"), new Dictionary<string, byte[]> { { "AllScope/AllScope.exe", B("x") }, { "AllScope/../../evil.txt", B("x") } }), Path.Combine(work, "t2")); }
      catch (InvalidDataException) { refused = true; }
      Check(refused && !File.Exists(Path.Combine(work, "evil.txt")), "a path climbing out of the folder is refused");
      refused = false;
      try { SelfUpdate.Extract(MakeZip(Path.Combine(work, "noexe.zip"), new Dictionary<string, byte[]> { { "AllScope/README.txt", B("x") } }), Path.Combine(work, "t3")); }
      catch (InvalidDataException) { refused = true; }
      Check(refused, "a zip without AllScope.exe is refused");

      // checking the exe
      string real = Path.GetFullPath(Path.Combine("..", "..", "..", "build", "bin", "AllScope.exe"));
      if (File.Exists(real)) {
        string rr = Path.Combine(work, "real"); Directory.CreateDirectory(rr); File.Copy(real, Path.Combine(rr, "AllScope.exe"));
        var v = System.Reflection.AssemblyName.GetAssemblyName(real).Version;
        bool ok = true; try { SelfUpdate.CheckExe(rr, v); } catch { ok = false; }
        Check(ok, "the real AllScope.exe passes at its own version " + v);
        refused = false; try { SelfUpdate.CheckExe(rr, new Version(v.Major, v.Minor, v.Build + 1)); } catch (InvalidDataException) { refused = true; }
        Check(refused, "a version that doesn't match the release is refused");
      } else Console.WriteLine("  (skipped the real-exe checks: no build/bin/AllScope.exe)");
      refused = false; try { SelfUpdate.CheckExe(root, new Version(1, 12, 0)); } catch (InvalidDataException) { refused = true; }
      Check(refused, "something that isn't a .NET AllScope.exe is refused");

      // installing over an existing copy (whose exe has another name)
      string app = Path.Combine(work, "app"); Directory.CreateDirectory(Path.Combine(app, "Fixes"));
      File.WriteAllText(Path.Combine(app, "AllScope (1).exe"), "old exe");
      File.WriteAllText(Path.Combine(app, "README.txt"), "old readme");
      File.WriteAllText(Path.Combine(app, "Fixes", "01-eee-off.ps1"), "old fix");
      File.WriteAllText(Path.Combine(app, "notes-of-mine.txt"), "keep");
      int n = SelfUpdate.Install(root, app, "AllScope (1).exe");
      Check(n == 4, "4 files written");
      Check(File.ReadAllText(Path.Combine(app, "AllScope (1).exe")) == "new exe" && !File.Exists(Path.Combine(app, "AllScope.exe")), "the exe goes in under the running copy's name");
      Check(File.ReadAllText(Path.Combine(app, "README.txt")) == "new readme" && File.ReadAllText(Path.Combine(app, "Fixes", "01-eee-off.ps1")) == "new fix" && File.Exists(Path.Combine(app, "Fixes", "09-brand-new.ps1")), "other files replaced and added");
      Check(File.ReadAllText(Path.Combine(app, "AllScope (1).exe" + SelfUpdate.OldSuffix)) == "old exe", "the old exe is kept aside (renamed)");
      Check(File.ReadAllText(Path.Combine(app, "notes-of-mine.txt")) == "keep", "other files in the folder untouched");
      Check(SelfUpdate.CleanupOld(app) == 0 && !Directory.GetFiles(app, "*" + SelfUpdate.OldSuffix, SearchOption.AllDirectories).Any(), "the renamed old files are cleaned up");
      Check(File.Exists(Path.Combine(app, "notes-of-mine.txt")) && File.Exists(Path.Combine(app, "AllScope (1).exe")), "cleanup leaves everything else");

      // a failure partway puts everything back
      string app2 = Path.Combine(work, "app2"); Directory.CreateDirectory(app2);
      File.WriteAllText(Path.Combine(app2, "AllScope.exe"), "old exe");
      File.WriteAllText(Path.Combine(app2, "README.txt"), "old readme");
      File.WriteAllText(Path.Combine(app2, "Fixes"), "a file where the Fixes folder should go");   // makes creating Fixes\... fail
      bool threw = false;
      try { SelfUpdate.Install(root, app2, "AllScope.exe"); } catch (Exception) { threw = true; }
      Check(threw, "install fails when a file can't be written");
      Check(File.ReadAllText(Path.Combine(app2, "AllScope.exe")) == "old exe" && File.ReadAllText(Path.Combine(app2, "README.txt")) == "old readme", "and the old files are back");
      Check(!Directory.GetFiles(app2, "*" + SelfUpdate.OldSuffix).Any(), "with nothing left renamed");
    }
    finally { try { Directory.Delete(work, true); } catch { } }

    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
