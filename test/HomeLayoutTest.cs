using System; using System.Collections.Generic; using System.Linq; using AllScope;
static class HomeLayoutTest {
  static int fails;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) fails++; }
  static HomeCell C(List<HomeCell> l, string id) { return l.First(c => c.Id == id); }
  static bool Inside(List<HomeCell> l) { return l.All(c => c.X >= 0 && c.Y >= 0 && c.X + c.W <= HomeLayout.Cols); }

  static int Main() {
    var d = HomeLayout.Default();
    Check(d.Count == HomeLayout.Ids.Length && HomeLayout.Ids.All(id => d.Any(c => c.Id == id)), "default has every card once");
    Check(!HomeLayout.AnyOverlap(d) && Inside(d), "default: no overlaps, inside the grid");
    Check(d.Max(c => c.Bottom) == 12, "default is 12 rows (fills the window)");

    // save / load
    string saved = HomeLayout.Save(d);
    var back = HomeLayout.Parse(saved);
    Check(HomeLayout.Save(back) == saved, "save and load round-trips");
    Check(HomeLayout.Save(HomeLayout.Parse("")) == saved && HomeLayout.Save(HomeLayout.Parse("garbage;;x:1")) == saved, "empty or broken -> default");
    var partial = HomeLayout.Parse("memory:0,0,12,3;bogus:1,1,1,1;memory:5,5,2,2");
    Check(partial.Count == HomeLayout.Ids.Length && C(partial, "memory").W == 12 && C(partial, "memory").Y == 0, "unknown and duplicate ids dropped, the rest kept");
    Check(!HomeLayout.AnyOverlap(partial) && Inside(partial), "missing cards added below without overlaps");
    var wild = HomeLayout.Parse("network:-5,-3,40,1;apps:11,0,6,1");
    Check(Inside(wild) && !HomeLayout.AnyOverlap(wild), "out-of-range sizes clamped into the grid");
    int mw, mh; HomeLayout.MinOf("apps", out mw, out mh);
    Check(C(wild, "apps").W >= mw && C(wild, "apps").H >= mh, "minimum sizes enforced");

    // moving onto another card pushes it down; nothing overlaps
    var l = HomeLayout.Default();
    var blocks = C(l, "blocks"); int fromY = blocks.Y;
    blocks.X = 0; blocks.Y = 0;
    HomeLayout.Arrange(l, blocks, fromY);
    Check(!HomeLayout.AnyOverlap(l) && Inside(l), "move to the top: no overlaps");
    Check(C(l, "blocks").Y == 0 && C(l, "blocks").X == 0, "the moved card stays where it was dropped");
    Check(C(l, "network").Y >= C(l, "blocks").Bottom, "the card it landed on went below it");

    // swapping two same-size cards
    l = HomeLayout.Default();
    var from = C(l, "network").Clone();
    HomeLayout.Swap(l, C(l, "network"), C(l, "memory"), from);
    Check(C(l, "network").X == 8 && C(l, "network").Y == 0 && C(l, "memory").X == 0 && C(l, "memory").Y == 0, "swap: network and memory trade places");
    Check(!HomeLayout.AnyOverlap(l) && l.Max(c => c.Bottom) == 12, "swap leaves no gaps or overlaps");

    // swapping different sizes: each takes the other's slot
    l = HomeLayout.Default();
    from = C(l, "blocks").Clone();
    HomeLayout.Swap(l, C(l, "blocks"), C(l, "heat"), from);
    Check(C(l, "blocks").X == 0 && C(l, "blocks").W == 3 && C(l, "blocks").H == 2 && C(l, "heat").X == 9 && C(l, "heat").H == 6, "swap: slots trade sizes too");
    Check(!HomeLayout.AnyOverlap(l) && Inside(l), "different-size swap: no overlaps");

    // a slot smaller than the card's minimum: it grows and pushes, still no overlap
    l = HomeLayout.Default();
    from = C(l, "apps").Clone();
    HomeLayout.Swap(l, C(l, "apps"), C(l, "heat"), from);
    HomeLayout.MinOf("apps", out mw, out mh);
    Check(C(l, "apps").H >= mh && !HomeLayout.AnyOverlap(l), "swap into a too-small slot respects the minimum");

    // resizing: growing pushes the ones below down; shrinking lets them float up
    l = HomeLayout.Default();
    var mem = C(l, "memory"); mem.H = 8;
    HomeLayout.Arrange(l, mem, mem.Y);
    Check(!HomeLayout.AnyOverlap(l) && C(l, "audio").Y >= 8, "growing memory pushes audio down");
    mem.H = 3;
    HomeLayout.Arrange(l, mem, mem.Y);
    Check(!HomeLayout.AnyOverlap(l) && C(l, "audio").Y == 3, "shrinking it lets audio float back up");

    // moving down past another card: that one takes the free space above
    l = HomeLayout.Default();
    var net = C(l, "network"); fromY = net.Y;
    net.Y = 4; net.X = 0;   // onto heat
    HomeLayout.Arrange(l, net, fromY);
    Check(!HomeLayout.AnyOverlap(l), "moving down: no overlaps");
    Check(C(l, "heat").Y < C(l, "network").Y, "moving down onto a card lets it move up above");

    // compacting removes holes after hiding
    l = HomeLayout.Default();
    var vis = l.Where(c => c.Id != "heat" && c.Id != "disk" && c.Id != "drivers" && c.Id != "audio").ToList();
    HomeLayout.Compact(vis, null);
    Check(C(vis, "suggestions").Y == 4 && !HomeLayout.AnyOverlap(vis), "hiding a row lets the cards below float up");

    // random moves and resizes never overlap
    var rnd = new Random(7);
    l = HomeLayout.Default();
    for (int i = 0; i < 3000; i++) {
      var c = l[rnd.Next(l.Count)];
      int fy = c.Y;
      if (rnd.Next(3) == 0) { var t = l[rnd.Next(l.Count)]; if (t != c) { var f = c.Clone(); HomeLayout.Swap(l, c, t, f); } }
      else if (rnd.Next(2) == 0) { c.X = rnd.Next(-2, 14); c.Y = rnd.Next(-2, 20); HomeLayout.Arrange(l, c, fy); }
      else { c.W = rnd.Next(0, 14); c.H = rnd.Next(0, 12); HomeLayout.Arrange(l, c, fy); }
      if (HomeLayout.AnyOverlap(l) || !Inside(l)) { Check(false, "random step " + i + " left an overlap: " + HomeLayout.Save(l)); break; }
      if (i == 2999) Check(true, "3000 random moves, swaps and resizes: never an overlap, always inside the grid");
    }
    Check(HomeLayout.Save(HomeLayout.Parse(HomeLayout.Save(l))) == HomeLayout.Save(l), "a shuffled layout survives saving");

    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}
