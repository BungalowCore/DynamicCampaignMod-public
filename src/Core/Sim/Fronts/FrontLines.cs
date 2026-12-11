using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework H4: the map draws the front line and division counters only, no grid) The front line
    // as the map draws it (UI/Map/FrontLayer): every boundary between the two sides' land, pockets and landings included, taken from the
    // baked raster (LandMap), never from the hexes: the line follows the land's real shape, coasts and borders, as a period map's would.
    //
    // THE EDGES (SidesOf): the pixel sides between two neighbouring cells (LandCell.Neighbours are the cells whose pixels touch side by
    //   side), found in a small window of the raster round the two as the pair first lies on the line, kept for the map's life (a pair
    //   is a few hundred pixels' look; FrontMapTests measure it and check it against the whole raster).
    // THE LINE (Build, each time a cell changes hands: LandFronts.OwnerVersion): the sides of the pairs of contact cells held by different
    //   sides (LandFronts.ContactCells: only those can differ) are chained through the pixels' corners into polylines (an end where the
    //   line meets the sea, neutral land or a crossing of two lines; a loop round a pocket or a landing), each running through the middles
    //   of its pixel sides (45° steps instead of the pixels' stairs), then smoothed (Chaikin, Smoothing passes), in the campaign's
    //   longitudes (continuous across the date line, as the raster's). Each segment keeps the pair of cells it lies between (the tooltip's
    //   front, the attack across it), each chain the side on its left as drawn on the map (north up): the line's two tints.
    // Cheap: a few hundred contact cells make a few thousand points; the globe hands them to the game's line renderer (UI/Map/GlobeFront).
    internal sealed class FrontLines
    {
        // Chaikin's passes: three, after the stairs are simplified away (SimplifyPx, in raster pixels), round the hex sides'
        // corners into soft curves at every zoom (each pass doubles the points).
        public const int Smoothing = 3;
        public const double SimplifyPx = 0.75;

        // A polyline of the front: its points (degrees; longitudes continuous), each segment's pair of cells (Pairs' index), the sides on
        // its left and right (LandFronts' side indices) as drawn with north up, closed (a loop: its last point joins its first).
        public sealed class Chain
        {
            public double[] Lat, Lon;
            public int[] Pair;
            public byte Left, Right;
            public bool Closed;
            public double MinLat, MaxLat, MinLon, MaxLon;
            public int Segments => Closed ? Lat.Length : Lat.Length - 1;
        }

        public readonly List<Chain> Chains = new List<Chain>();
        // The pairs of cells (indices) the line runs between, each once.
        public readonly List<(int A, int B)> Pairs = new List<(int, int)>();
        // How many pixel sides make the line, and how long the build took (ms).
        public int Edges;
        public double BuildMs;

        // --- The pixel sides between cells, once per land map --------------------------------------------------------------------------

        // The pixel sides between two cells, by the pair (codes: row << 33 | col << 1 | vertical), found as a pair is first needed and kept
        // for the map's life. ((The first try scanned the whole raster once: 2.3 s for Pacific 1985's 5 million pixels, a hitch as the map
        // opened; a pair's window is a few hundred pixels.)
        internal sealed class PixelEdges
        {
            public readonly Dictionary<long, long[]> ByPair = new Dictionary<long, long[]>();
            public double ScanMs;
            public int Scanned;
        }

        // How far (pixels) a cell's land may reach from its centre: a hex 25 km across (up to 9 pixels wide at 60°N, stretched by a third
        // there) and the bake's FloodPixels beyond it; a margin on top. FrontMapTests checks every side is found against the whole raster.
        public const int ReachPixels = 18;

        private static readonly ConditionalWeakTable<LandMap, PixelEdges> Cache = new ConditionalWeakTable<LandMap, PixelEdges>();

        internal static long PairKey(int a, int b) => a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;

        // (A vertical side lies between pixel (r, c) and (r, c + 1); a horizontal one between (r, c) and (r + 1, c).)
        internal static long Code(int row, int col, bool vertical) => (long)row << 33 | (long)col << 1 | (vertical ? 1L : 0L);

        internal static PixelEdges EdgesOf(LandMap map) => Cache.GetValue(map, _ => new PixelEdges());

        // The sides between cells `a` and `b` (indices), from a window round both (ReachPixels), in raster order.
        internal static long[] SidesOf(LandMap map, int a, int b)
        {
            PixelEdges edges = EdgesOf(map);
            long key = PairKey(a, b);
            if (edges.ByPair.TryGetValue(key, out long[] known))
                return known;
            var timer = Stopwatch.StartNew();
            var (r0, r1, c0, c1) = WindowOf(map, a, b);
            int va = a + 1, vb = b + 1;
            var codes = new List<long>();
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    int v = map.RasterValue(r, c);
                    if (v != va && v != vb)
                        continue;
                    int other = v == va ? vb : va;
                    if (map.RasterValue(r, c + 1) == other)
                        codes.Add(Code(r, c, true));
                    if (map.RasterValue(r + 1, c) == other)
                        codes.Add(Code(r, c, false));
                }
            long[] found = codes.ToArray();
            edges.ByPair[key] = found;
            edges.ScanMs += timer.Elapsed.TotalMilliseconds;
            edges.Scanned++;
            return found;
        }

        // The raster window SidesOf looks in for a pair: both centres' pixels and ReachPixels round them (rows, then columns, inclusive).
        // (H4) FrontMapTests.TheWindowFindsEverySideOfEveryPair checks every side of every pair of the three maps in it.
        internal static (int R0, int R1, int C0, int C1) WindowOf(LandMap map, int a, int b)
        {
            var (ca, ra) = PixelOf(map, map.Cells[a].Centre);
            var (cb, rb) = PixelOf(map, map.Cells[b].Centre);
            return (Math.Max(0, Math.Min(ra, rb) - ReachPixels), Math.Min(map.Rows - 1, Math.Max(ra, rb) + ReachPixels),
                    Math.Max(0, Math.Min(ca, cb) - ReachPixels), Math.Min(map.Cols - 1, Math.Max(ca, cb) + ReachPixels));
        }

        private static (int Col, int Row) PixelOf(LandMap map, Geo.GeoPoint at)
        {
            int col = (int)Math.Floor((at.Lon + 180) / LandMap.PixelDeg) - map.Col0, row = (int)Math.Floor((90 - at.Lat) / LandMap.PixelDeg) - map.Row0;
            // (A longitude a turn off the window's count, as LandMap.ValueAt.)
            if (col < 0)
                col += 7200;
            else if (col >= map.Cols)
                col -= 7200;
            return (col, row);
        }

        // --- The line ----------------------------------------------------------------------------------------------------------------

        // The line now: between every two neighbouring cells of `contact` whose holders (`owner`, LandFronts.None none) differ.
        public static FrontLines Build(LandMap map, byte[] owner, IEnumerable<int> contact, int smoothing = Smoothing)
        {
            var timer = Stopwatch.StartNew();
            var lines = new FrontLines();
            // (The pairs, each once, in order: the same line for the same holders.)
            var pairs = new SortedSet<long>();
            foreach (int i in contact)
            {
                if (owner[i] == LandFronts.None)
                    continue;
                foreach (LandCell x in map.Cells[i].Neighbours)
                    if (owner[x.Index] != owner[i] && owner[x.Index] != LandFronts.None)
                        pairs.Add(PairKey(i, x.Index));
            }
            // The sides: their two ends (pixel corners, col | row << 32) and their pair.
            var ends = new List<(long A, long B)>();
            var edgeCode = new List<long>();
            var edgePair = new List<int>();
            foreach (long key in pairs)
            {
                int a = (int)(key >> 32), b = (int)(key & 0xFFFFFFFF);
                long[] sides = SidesOf(map, a, b);
                if (sides.Length == 0)
                    continue;
                int pair = lines.Pairs.Count;
                lines.Pairs.Add((a, b));
                foreach (long code in sides)
                {
                    var (row, col, vertical) = Decode(code);
                    ends.Add(vertical ? (Corner(col + 1, row), Corner(col + 1, row + 1)) : (Corner(col, row + 1), Corner(col + 1, row + 1)));
                    edgeCode.Add(code);
                    edgePair.Add(pair);
                }
            }
            lines.Edges = ends.Count;
            // Each corner's sides (at most four).
            var at = new Dictionary<long, List<int>>();
            for (int e = 0; e < ends.Count; e++)
            {
                foreach (long corner in new[] { ends[e].A, ends[e].B })
                {
                    if (!at.TryGetValue(corner, out List<int> list))
                        at[corner] = list = new List<int>(2);
                    list.Add(e);
                }
            }
            var used = new bool[ends.Count];
            // (Open chains first, from their ends: a corner with other than two sides; then the loops.)
            var starts = new List<(long Corner, int Edge)>();
            foreach (var entry in at)
                if (entry.Value.Count != 2)
                    foreach (int e in entry.Value)
                        starts.Add((entry.Key, e));
            starts.Sort((x, y) => x.Corner != y.Corner ? x.Corner.CompareTo(y.Corner) : x.Edge.CompareTo(y.Edge));
            foreach (var (corner, edge) in starts)
                if (!used[edge])
                    Walk(lines, map, owner, at, ends, edgeCode, edgePair, used, corner, edge, false, smoothing);
            for (int e = 0; e < ends.Count; e++)
                if (!used[e])
                    Walk(lines, map, owner, at, ends, edgeCode, edgePair, used, ends[e].A, e, true, smoothing);
            lines.BuildMs = timer.Elapsed.TotalMilliseconds;
            return lines;
        }

        internal static (int Row, int Col, bool Vertical) Decode(long code) => ((int)(code >> 33), (int)((code >> 1) & 0xFFFFFFFF), (code & 1) != 0);

        private static long Corner(int col, int row) => (long)row << 32 | (uint)col;

        private static (int Col, int Row) CornerOf(long corner) => ((int)(corner & 0xFFFFFFFF), (int)(corner >> 32));

        // A chain walked from `corner` along `edge` until it ends (a corner with other than two sides) or comes round (a loop).
        private static void Walk(FrontLines lines, LandMap map, byte[] owner, Dictionary<long, List<int>> at, List<(long A, long B)> ends,
                                 List<long> edgeCode, List<int> edgePair, bool[] used, long corner, int edge, bool loop, int smoothing)
        {
            // Points and, per segment, its pair: open, [the start corner, each side's middle, the end corner] (a segment fewer than points);
            // a loop, the sides' middles only (as many segments as points, the last back to the first).
            var xs = new List<double>();
            var ys = new List<double>();
            var pairOf = new List<int>();
            long start = corner;
            byte left = LandFronts.None, right = LandFronts.None;
            bool closed = false;
            int firstEdge = edge;
            if (!loop)
            {
                var (c0, r0) = CornerOf(corner);
                xs.Add(c0);
                ys.Add(r0);
            }
            while (true)
            {
                used[edge] = true;
                long next = ends[edge].A == corner ? ends[edge].B : ends[edge].A;
                var (row, col, vertical) = Decode(edgeCode[edge]);
                if (left == LandFronts.None)
                {
                    // (The sides on the left and right of the way walked, x right and y down as the map draws north up: left of (dx, dy)
                    // is (dy, -dx). Along a chain between two sides it never changes: the line goes round one side's pixels.)
                    var (ac, ar) = CornerOf(corner);
                    var (bc, br) = CornerOf(next);
                    int first = map.RasterValue(row, col) - 1;
                    int second = (vertical ? map.RasterValue(row, col + 1) : map.RasterValue(row + 1, col)) - 1;
                    bool leftIsFirst = vertical ? br - ar < 0 : bc - ac > 0;
                    (left, right) = (owner[leftIsFirst ? first : second], owner[leftIsFirst ? second : first]);
                }
                // (The middle of the side: a point, the segment to it this side's.)
                if (xs.Count > 0)
                    pairOf.Add(edgePair[edge]);
                xs.Add(vertical ? col + 1 : col + 0.5);
                ys.Add(vertical ? row + 0.5 : row + 1);
                corner = next;
                if (loop && corner == start)
                {
                    closed = true;
                    pairOf.Add(edgePair[firstEdge]);
                    break;
                }
                List<int> sides = at[corner];
                int onward = sides.Count == 2 ? (sides[0] == edge ? sides[1] : sides[0]) : -1;
                if (onward < 0 || used[onward])
                {
                    // (An end: the corner where it meets the sea, neutral land or another line.)
                    var (cc, cr) = CornerOf(corner);
                    xs.Add(cc);
                    ys.Add(cr);
                    pairOf.Add(edgePair[edge]);
                    break;
                }
                edge = onward;
            }
            if (xs.Count < 2 || left == LandFronts.None || closed && xs.Count < 3)
                return;
            // ((Smooth, rounded curves following the cell boundary, like Civ 6's hex borders.) Smoothed: the
            // pixels' stairs taken out first (Douglas-Peucker within SimplifyPx: a hex's side becomes one straight run), then rounded.)
            if (smoothing > 0)
                Simplify(xs, ys, pairOf, closed);
            for (int pass = 0; pass < smoothing; pass++)
                Chaikin(xs, ys, pairOf, closed);
            var chain = new Chain { Left = left, Right = right, Closed = closed, Lat = new double[xs.Count], Lon = new double[xs.Count], Pair = pairOf.ToArray() };
            chain.MinLat = chain.MinLon = double.MaxValue;
            chain.MaxLat = chain.MaxLon = double.MinValue;
            for (int i = 0; i < xs.Count; i++)
            {
                double lon = (map.Col0 + xs[i]) * LandMap.PixelDeg - 180, lat = 90 - (map.Row0 + ys[i]) * LandMap.PixelDeg;
                chain.Lat[i] = lat;
                chain.Lon[i] = lon;
                (chain.MinLat, chain.MaxLat) = (Math.Min(chain.MinLat, lat), Math.Max(chain.MaxLat, lat));
                (chain.MinLon, chain.MaxLon) = (Math.Min(chain.MinLon, lon), Math.Max(chain.MaxLon, lon));
            }
            lines.Chains.Add(chain);
        }

        // The chain's points within SimplifyPx of it kept (LandBorders.Simplify, Douglas-Peucker; the ends, a loop's first
        // point), each new segment the pair of the old segment at its middle.
        internal static void Simplify(List<double> xs, List<double> ys, List<int> pairs, bool closed)
        {
            int n = xs.Count;
            List<int> kept = LandBorders.Simplify(xs, ys, closed, SimplifyPx);
            if (kept.Count == n || kept.Count < (closed ? 3 : 2))
                return;
            var nx = new List<double>(kept.Count);
            var ny = new List<double>(kept.Count);
            var np = new List<int>(kept.Count);
            for (int k = 0; k < kept.Count; k++)
            {
                nx.Add(xs[kept[k]]);
                ny.Add(ys[kept[k]]);
                int to = k + 1 < kept.Count ? kept[k + 1] : closed ? n : -1;
                if (to >= 0)
                    np.Add(pairs[((kept[k] + to - 1) / 2) % pairs.Count]);
            }
            xs.Clear();
            xs.AddRange(nx);
            ys.Clear();
            ys.AddRange(ny);
            pairs.Clear();
            pairs.AddRange(np);
        }

        // One pass of Chaikin's corner cutting: each segment's quarter and three-quarter points (an open chain keeps its two ends); each new
        // segment keeps the pair of the old one it lies on (the one joining two old segments, the first's). `pairs` null for a
        // line without them (the borders).
        internal static void Chaikin(List<double> xs, List<double> ys, List<int> pairs, bool closed)
        {
            if (pairs == null)
            {
                pairs = new List<int>();
                for (int s = 0, count = closed ? xs.Count : xs.Count - 1; s < count; s++)
                    pairs.Add(0);
            }
            int n = xs.Count, segments = closed ? n : n - 1;
            if (segments < 2)
                return;
            var nx = new List<double>(2 * n + 2);
            var ny = new List<double>(2 * n + 2);
            var np = new List<int>(2 * n + 2);
            if (!closed)
            {
                nx.Add(xs[0]);
                ny.Add(ys[0]);
            }
            for (int s = 0; s < segments; s++)
            {
                int a = s, b = (s + 1) % n;
                // (The segment to its quarter point: the one before it, or the start's; then the quarter to the three-quarter point.)
                nx.Add(0.75 * xs[a] + 0.25 * xs[b]);
                ny.Add(0.75 * ys[a] + 0.25 * ys[b]);
                if (!closed || s > 0)
                    np.Add(pairs[s]);
                nx.Add(0.25 * xs[a] + 0.75 * xs[b]);
                ny.Add(0.25 * ys[a] + 0.75 * ys[b]);
                np.Add(pairs[s]);
            }
            if (!closed)
            {
                nx.Add(xs[n - 1]);
                ny.Add(ys[n - 1]);
                np.Add(pairs[segments - 1]);
            }
            else
                np.Add(pairs[0]);
            xs.Clear();
            xs.AddRange(nx);
            ys.Clear();
            ys.AddRange(ny);
            pairs.Clear();
            pairs.AddRange(np);
        }

        // --- The attacks (the line's teeth) --------------------------------------------------------------------------------------------

        // (H4: teeth or a hatch on the attacker's side) Who attacks across each pair of cells now (DivisionState.Attacking): its
        // side's index, by PairKey; both sides attacking the same pair, the one with more divisions at it (ties: none drawn).
        public static Dictionary<long, byte> Attacks(LandFronts fronts, FrontState state)
        {
            var counts = new Dictionary<long, (int A, int B, byte SideA, byte SideB)>();
            var attacks = new Dictionary<long, byte>();
            if (!fronts.On)
                return attacks;
            foreach (DivisionState d in state.Divisions)
            {
                if (d.Attacking == null || fronts.Map.Cell(d.CellId) is not LandCell from || fronts.Map.Cell(d.Attacking) is not LandCell to)
                    continue;
                byte side = (byte)fronts.SideIndex(d.SideId);
                long key = PairKey(from.Index, to.Index);
                counts.TryGetValue(key, out var c);
                if (c.A == 0 || c.SideA == side)
                    c = (c.A + 1, c.B, side, c.SideB);
                else
                    c = (c.A, c.B + 1, c.SideA, side);
                counts[key] = c;
            }
            foreach (var entry in counts)
            {
                var c = entry.Value;
                if (c.B == 0 || c.A > c.B)
                    attacks[entry.Key] = c.SideA;
                else if (c.B > c.A)
                    attacks[entry.Key] = c.SideB;
            }
            return attacks;
        }
    }
}
