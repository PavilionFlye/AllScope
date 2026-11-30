using System; using System.IO; using System.Linq; using System.Threading; using AllScope;
static class OldWinTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static void W(string root, string rel, int bytes) { var p = Path.Combine(root, rel.Replace('\\', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[bytes]); }
  static int Main() {
    // on Linux the "\\" in names becomes "/" in paths; the plan logic only compares names, so use the real separator
    string root = Path.Combine(Path.GetTempPath(), "oldwin-" + Guid.NewGuid().ToString("N")) + Path.DirectorySeparatorChar;
    char S = Path.DirectorySeparatorChar;
    W(root, "Windows/System32/kernel32.dll", 5000);
    W(root, "Program Files (x86)/Steam/steam.exe", 1000);
    W(root, "Program Files (x86)/Steam/userdata/123/remote/save1.dat", 300);
    W(root, "Program Files (x86)/Steam/steamapps/common/BigGame/data.pak", 60 << 20);
    W(root, "Program Files/Tool/tool.exe", 2000);
    W(root, "Program Files/Tool/manual.pdf", 2000);
    W(root, "ProgramData/OldStudio/slot1.sav", 10); W(root, "ProgramData/OldStudio/slot2.sav", 10); W(root, "ProgramData/OldStudio/slot3.sav", 10);
    W(root, "ProgramData/Microsoft/x.bin", 10);
    W(root, "Users/Alex/Documents/a.docx", 100);
    W(root, "Games/Other/game.exe", 100);
    var plan = OldWindowsPlan.Analyze(root, CancellationToken.None, null);
    Func<string, OldWinEntry> F = n => plan.FirstOrDefault(e => e.Name.Replace('\\', S) == n.Replace('/', S));
    Check(F("Windows") != null && F("Windows").Group == "delete" && !F("Windows").Optional, "Windows folder is deleted, not optional");
    Check(F("Program Files (x86)/Steam/userdata") != null && F("Program Files (x86)/Steam/userdata").Keep, "Steam userdata found and kept by default");
    var game = plan.FirstOrDefault(e => e.Name == "Steam game: BigGame");
    Check(game != null && !game.Keep && game.Optional && game.Bytes >= 60 << 20, "Steam game listed, optional, not kept by default");
    Check(F("ProgramData/OldStudio") != null && F("ProgramData/OldStudio").Keep && F("ProgramData/OldStudio").Personal == 3, "folder with 3 save files kept by default");
    var tool = F("Program Files/Tool");
    Check(tool == null || !tool.Keep, "a program with a PDF manual isn't kept");
    var ms = F("ProgramData/Microsoft");
    Check(ms == null || !ms.Optional, "Microsoft folder isn't offered");
    Check(plan.Any(e => e.Group == "keep" && e.Name == "Users") && plan.Any(e => e.Group == "keep" && e.Name.Replace('\\', S) == "Users" + S + "Alex"), "Users + profile listed as kept");
    Check(plan.Any(e => e.Group == "untouched" && e.Name == "Games"), "other root folders listed as untouched");
    Check(!plan.Any(e => e.Group == "untouched" && OldWindowsPlan.SystemFolders.Contains(e.Name)), "system folders never 'untouched'");
    // nested keep: keeping Steam itself makes userdata redundant
    var steam = F("Program Files (x86)/Steam");
    if (steam != null) { steam.Keep = true; var eff = OldWindowsPlan.EffectiveKeeps(plan); Check(eff.Contains(steam) && !eff.Contains(F("Program Files (x86)/Steam/userdata")), "nested keep collapses into the outer one"); steam.Keep = false; }
    else Check(false, "Steam folder listed");
    long total = plan.Where(e => e.Group == "delete" && !e.Optional && !e.Name.Contains("\\") && !e.Name.Contains(":")).Sum(e => e.Bytes);
    Check(OldWindowsPlan.Freed(plan) == total - F("Program Files (x86)/Steam/userdata").Bytes - F("ProgramData/OldStudio").Bytes, "freed = system folders minus kept items");
    string script = OldWindowsPlan.Script(root, plan, s => "'" + s.Replace("'", "''") + "'");
    if (Environment.GetEnvironmentVariable("DUMP") != null) Console.WriteLine(script);
    int mv = script.IndexOf("Move-Item"), rm = script.IndexOf("Remove-Item");
    Check(mv > 0 && rm > mv, "kept folders are moved before anything is removed");
    Check(script.Contains("$blocked['Program Files (x86)']") && script.Contains("$blocked['ProgramData']"), "a failed move blocks deleting its system folder");
    Check(!script.Contains("Remove-Item -LiteralPath '" + root + "Users"), "Users is never removed");
    Check(!script.Contains("Games"), "untouched folders aren't in the script");
    Directory.Delete(root, true);
    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
