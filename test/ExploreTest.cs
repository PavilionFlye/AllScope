using System; using System.Collections.Generic; using System.Drawing; using System.IO; using System.Linq; using System.Threading; using AllScope;
// Explore Drive: the folder tree adds up, deletes fix the totals, the map fills its box, and the safety notes hold.
static class ExploreTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }

  static DirNode Find(DirNode n, string name) { if (n.Name == name) return n; if (n.IsDir) foreach (var k in n.Kids) { var f = Find(k, name); if (f != null) return f; } return null; }

  static bool SumsHold(DirNode n) {
    if (!n.IsDir) return true;
    if (n.Kids.Sum(k => k.Size) != n.Size) return false;
    for (int i = 1; i < n.Kids.Count; i++) if (n.Kids[i].Size > n.Kids[i - 1].Size) return false;
    return n.Kids.All(SumsHold);
  }

  static int Main() {
    var r = DirScan.Demo();
    Check(SumsHold(r.Root), "every folder is the sum of what's in it, biggest first");
    Check(r.Root.Kids.Any(k => k.IsGroup && k.Kind == FileKind.Unlisted), "a whole drive shows the used space nobody can list");

    // delete: totals above it shrink
    var dl = Find(r.Root, "Downloads");
    long before = r.Root.Size, iso = Find(dl, "Win11_24H2_English_x64.iso").Size, kindBefore = r.KindBytes[(int)FileKind.Archives];
    DirScan.Remove(r, Find(dl, "Win11_24H2_English_x64.iso"));
    Check(r.Root.Size == before - iso && SumsHold(r.Root), "deleting a file takes it out of every folder above it");
    Check(r.KindBytes[(int)FileKind.Archives] == kindBefore - iso, "and out of its kind's total");

    // the map: boxes fill the space exactly, in proportion
    var sizes = new List<double> { 50, 25, 12, 8, 3, 2 };
    var rects = Treemap.Squarify(sizes, new RectangleF(0, 0, 400, 200));
    double area = rects.Sum(x => (double)x.Width * x.Height);
    Check(Math.Abs(area - 80000) < 1, "the map's boxes cover the whole area");
    Check(Math.Abs(rects[0].Width * rects[0].Height - 40000) < 1 && Math.Abs(rects[1].Width * rects[1].Height - 20000) < 1, "each box is in proportion to its size");
    Check(rects.All(x => x.Left >= -0.01 && x.Top >= -0.01 && x.Right <= 400.01 && x.Bottom <= 200.01), "no box spills outside");

    // kinds
    Check(FileKinds.Of("pakchunk0-Windows.pak") == FileKind.Games && FileKinds.Of("clip.MP4") == FileKind.Video && FileKinds.Of("README") == FileKind.Other, "file kinds by extension (any case)");

    // safety: never delete Windows, programs or system files from here
    Func<string, DirNode> path = p => {
      var parts = p.Split('\\'); var n = new DirNode { Name = parts[0] + "\\", Kids = new List<DirNode>() };
      for (int i = 1; i < parts.Length; i++) { var k = new DirNode { Name = parts[i], Parent = n, Kids = i < parts.Length - 1 ? new List<DirNode>() : null }; n.Kids.Add(k); n = k; }
      return n;
    };
    Check(!SpaceHints.CanDelete(path(@"C:\Windows\WinSxS\x.dll")), "can't delete inside Windows");
    Check(!SpaceHints.CanDelete(path(@"C:\pagefile.sys")) && !SpaceHints.CanDelete(path(@"C:\hiberfil.sys")), "can't delete the page or hibernation file");
    Check(!SpaceHints.CanDelete(path(@"C:\Program Files\Adobe\x.dll")), "programs: uninstall instead");
    Check(SpaceHints.CanDelete(path(@"C:\Users\P\Downloads\setup.exe")), "a download can go");
    Check(SpaceHints.CanDelete(path(@"C:\Users\P\AppData\Local\Temp\x.tmp")) && SpaceHints.For(path(@"C:\Users\P\AppData\Local\Temp\x.tmp")).Text.Contains("Temporary"), "temp files can go, and say so");
    Check(SpaceHints.For(path(@"C:\Program Files (x86)\Steam\steamapps\common\Elden Ring")).Text.Contains("Elden Ring"), "a Steam game is named, with how to uninstall it");

    // a real folder (Windows only: the scan reads the file system directly)
    if (Environment.OSVersion.Platform == PlatformID.Win32NT) {
      string dir = Path.Combine(Path.GetTempPath(), "allscope-explore-test");
      try { Directory.Delete(dir, true); } catch { }
      Directory.CreateDirectory(Path.Combine(dir, "big"));
      File.WriteAllBytes(Path.Combine(dir, "big", "movie.mp4"), new byte[3 << 20]);
      for (int i = 0; i < 5; i++) File.WriteAllBytes(Path.Combine(dir, "note" + i + ".txt"), new byte[1000]);
      var s = DirScan.Run(dir, null, CancellationToken.None);
      Check(s.Root.Size == (3 << 20) + 5000 && s.Files == 6, "a real folder: every byte and file counted");
      var big = s.Root.Kids.First(k => k.Name == "big");
      Check(big.IsDir && big.Kids.Single().Name == "movie.mp4" && big.Kind == FileKind.Video, "big files get their own entry and colour");
      Check(s.Root.Kids.Any(k => k.IsGroup && k.Files == 5 && k.Size == 5000), "small files are grouped");
      try { Directory.Delete(dir, true); } catch { }
    }

    Console.WriteLine(fails == 0 ? "ExploreTest: all passed" : "ExploreTest: " + fails + " failed");
    return fails == 0 ? 0 : 1;
  }
}
