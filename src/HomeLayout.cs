using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AllScope
{
    /// <summary>Where one Home card sits, in grid cells (12 columns wide, rows as tall as the window allows).</summary>
    internal sealed class HomeCell
    {
        public string Id;
        public int X, Y, W, H;
        public HomeCell(string id, int x, int y, int w, int h) { Id = id; X = x; Y = y; W = w; H = h; }
        public HomeCell Clone() { return new HomeCell(Id, X, Y, W, H); }
        public int Bottom { get { return Y + H; } }
        public bool Overlaps(HomeCell o) { return o != this && X < o.X + o.W && o.X < X + W && Y < o.Y + o.H && o.Y < Y + H; }
        public override string ToString() { return Id + ":" + X + "," + Y + "," + W + "," + H; }
    }

    /// <summary>
    /// The Home grid's rules, kept apart from drawing so they can be tested. Cards never overlap: a card that's moved or
    /// resized pushes the ones it lands on down, and then everything floats up to fill gaps (like a dashboard).
    /// </summary>
    internal static class HomeLayout
    {
        public const int Cols = 12;
        public static readonly string[] Ids = { "network", "connection", "memory", "heat", "disk", "drivers", "audio", "blocks", "suggestions", "apps" };

        /// <summary>The smallest a card can be (columns, rows).</summary>
        public static void MinOf(string id, out int w, out int h)
        {
            switch (id)
            {
                case "network": case "connection": case "memory": w = 3; h = 2; break;
                case "suggestions": case "apps": w = 3; h = 3; break;
                default: w = 2; h = 2; break;
            }
        }

        public static List<HomeCell> Default()
        {
            return new List<HomeCell>
            {
                new HomeCell("network", 0, 0, 4, 4), new HomeCell("connection", 4, 0, 4, 4), new HomeCell("memory", 8, 0, 4, 4),
                new HomeCell("heat", 0, 4, 3, 2), new HomeCell("disk", 3, 4, 3, 2), new HomeCell("drivers", 6, 4, 3, 2), new HomeCell("audio", 9, 4, 3, 2),
                new HomeCell("suggestions", 0, 6, 5, 6), new HomeCell("apps", 5, 6, 4, 6), new HomeCell("blocks", 9, 6, 3, 6),
            };
        }

        public static string Save(IEnumerable<HomeCell> cells) { return string.Join(";", cells.Select(c => c.ToString())); }

        /// <summary>Reads a saved layout. Unknown or broken entries are dropped; cards it doesn't mention go at the bottom.</summary>
        public static List<HomeCell> Parse(string s)
        {
            var list = new List<HomeCell>();
            if (!string.IsNullOrWhiteSpace(s))
                foreach (var part in s.Split(';'))
                {
                    int colon = part.IndexOf(':');
                    if (colon <= 0) continue;
                    string id = part.Substring(0, colon).Trim();
                    if (!Ids.Contains(id) || list.Any(c => c.Id == id)) continue;
                    var n = part.Substring(colon + 1).Split(',');
                    int x, y, w, h;
                    if (n.Length != 4 || !int.TryParse(n[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) || !int.TryParse(n[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y)
                        || !int.TryParse(n[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out w) || !int.TryParse(n[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out h)) continue;
                    list.Add(new HomeCell(id, x, y, w, h));
                }
            if (list.Count == 0) return Default();
            var def = Default();
            foreach (var d in def.Where(d => !list.Any(c => c.Id == d.Id)))
            {
                d.Y = list.Max(c => c.Bottom);
                list.Add(d);
            }
            Normalize(list);
            return list;
        }

        /// <summary>Keeps every card inside the grid and at least its minimum size, then removes overlaps.</summary>
        public static void Normalize(List<HomeCell> cells)
        {
            foreach (var c in cells) Clamp(c);
            Compact(cells, null);
        }

        static void Clamp(HomeCell c)
        {
            int mw, mh;
            MinOf(c.Id, out mw, out mh);
            c.W = Math.Max(mw, Math.Min(Cols, c.W));
            c.H = Math.Max(mh, Math.Min(40, c.H));
            c.X = Math.Max(0, Math.Min(Cols - c.W, c.X));
            c.Y = Math.Max(0, Math.Min(500, c.Y));
        }

        /// <summary>
        /// Puts <paramref name="moved"/> (already given its new place or size) into the layout: cards it lands on are
        /// pushed out of the way, then everything floats up. <paramref name="fromY"/> is where it was before, so moving
        /// a card down past another lets that one take its place.
        /// </summary>
        public static void Arrange(List<HomeCell> cells, HomeCell moved, int fromY)
        {
            Clamp(moved);
            bool down = moved.Y > fromY;
            foreach (var o in cells.Where(o => o != moved && o.Overlaps(moved)).OrderBy(o => o.Y).ToList())
            {
                // moving down onto a card: that card goes up above it if there's room
                if (down)
                {
                    int was = o.Y;
                    o.Y = moved.Y - o.H;
                    if (o.Y >= 0 && !cells.Any(x => x != o && x != moved && x.Overlaps(o))) continue;
                    o.Y = was;
                }
                PushDown(cells, o, moved.Bottom);
            }
            Compact(cells, moved);
        }

        /// <summary>
        /// Swaps two cards' places: <paramref name="moved"/> takes <paramref name="target"/>'s spot and size, and the
        /// target takes the spot and size <paramref name="moved"/> had (<paramref name="from"/>). Used when a card is
        /// dropped onto the middle of another, so rearranging never leaves gaps.
        /// </summary>
        public static void Swap(List<HomeCell> cells, HomeCell moved, HomeCell target, HomeCell from)
        {
            int tx = target.X, ty = target.Y, tw = target.W, th = target.H;
            target.X = from.X; target.Y = from.Y; target.W = from.W; target.H = from.H;
            moved.X = tx; moved.Y = ty; moved.W = tw; moved.H = th;
            Clamp(target); Clamp(moved);
            // a minimum size can make one of them bigger than the slot it got: push whatever's under it down
            foreach (var c in new[] { moved, target })
                foreach (var o in cells.Where(o => o != moved && o != target && o.Overlaps(c)).OrderBy(o => o.Y).ToList()) PushDown(cells, o, c.Bottom);
            if (moved.Overlaps(target)) PushDown(cells, target, moved.Bottom);
            Compact(cells, moved);
        }

        static void PushDown(List<HomeCell> cells, HomeCell c, int y)
        {
            if (c.Y >= y) return;
            c.Y = y;
            foreach (var o in cells.Where(o => o != c && o.Overlaps(c)).OrderBy(o => o.Y).ToList()) PushDown(cells, o, c.Bottom);
        }

        /// <summary>Floats every card up as far as it goes; <paramref name="first"/> wins ties.</summary>
        public static void Compact(List<HomeCell> cells, HomeCell first)
        {
            var done = new List<HomeCell>();
            foreach (var c in cells.OrderBy(c => c.Y).ThenBy(c => c == first ? 0 : 1).ThenBy(c => c.X).ToList())
            {
                while (c.Y > 0 && !done.Any(d => Overlap(d, c.X, c.Y - 1, c.W, c.H))) c.Y--;
                while (done.Any(d => Overlap(d, c.X, c.Y, c.W, c.H))) c.Y++;
                done.Add(c);
            }
        }

        static bool Overlap(HomeCell d, int x, int y, int w, int h) { return x < d.X + d.W && d.X < x + w && y < d.Y + d.H && d.Y < y + h; }

        public static bool AnyOverlap(List<HomeCell> cells)
        {
            for (int i = 0; i < cells.Count; i++) for (int j = i + 1; j < cells.Count; j++) if (cells[i].Overlaps(cells[j])) return true;
            return false;
        }
    }
}
