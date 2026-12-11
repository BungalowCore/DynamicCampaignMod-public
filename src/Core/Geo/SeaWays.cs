using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DynamicCampaignMod.Core.Geo
{
    // (0.23: ships should not run aground in the first place) Deep-water ways for the AI's ships in a battle:
    // its orders, scatter and retreat. NavGrid.FindPath keeps a ship off land only (a cell is sea with two water pixels of four, a
    // leg is over water at all); a way here keeps to open water all the way (NavGrid.IsOpenWater at `minDepthM`: a pixel and its
    // eight neighbours that deep), some 3 nm off any shallows, so it never threads a strait narrower than that.
    // - `to` is snapped to the nearest open water by sea within SnapNm (a base on land: from its water point when none is beside it).
    // - From a point not in open water, first the way out to the nearest open water by sea (NavGrid.FindPath to it).
    // - Then the straight leg when it is deep all the way (NavGrid.DeepLine); else a search over the heightmap's pixels in open
    //   water (A*, 8 neighbours, no corner cut), its pixels pulled tight with DeepLine from both ends (the shorter kept). At most
    //   MostPoints points: a way that needs more ends at its last one, held there.
    // - (0.23: groups starting in enclosed bays still get a way out) No such way, and
    //   either end in a bay's open water (Enclosed): the search again, a pixel that deep by itself (its neighbours shallower) doing
    //   within ChannelNm of an end in a bay: a bay's deep channel, narrower than open water's 3 nm off shallows (Tokyo Bay's Uraga
    //   channel). Beyond, and by an end in the open sea, open water as before.
    // - No deep way of `maxNm` or less in all (the way out included): a hold on the nearest open water by sea, the way out to it
    //   only (where it is, when that is open water, or when the routes' grid has no way out: NavGrid.FindPath). Never null. A
    //   caller that accepts a long detour passes a larger `maxNm` (round Taiwan's north end is some 260 nm).
    // Ways are kept by their exact ends, depth and reach, for the grid (it never changes; Battles.Plan runs for the auto-resolve
    // and the estimates too).
    internal static class SeaWays
    {
        public const double DefaultMaxNm = 150, SnapNm = 15, ChannelNm = 40;
        public const int MostPoints = 10;

        // The way from `from` to `to`: it starts with `from`.
        public static List<GeoPoint> Route(NavGrid nav, GeoPoint from, GeoPoint to, int minDepthM = NavGrid.OpenWaterDepthM, double maxNm = DefaultMaxNm) =>
            Route(nav, from, to, out _, minDepthM, maxNm);

        // (`held`: it doesn't reach `to`: a hold, or the way cut at MostPoints. The caller's own copy.)
        public static List<GeoPoint> Route(NavGrid nav, GeoPoint from, GeoPoint to, out bool held, int minDepthM = NavGrid.OpenWaterDepthM, double maxNm = DefaultMaxNm)
        {
            Kept kept = _kept.GetOrCreateValue(nav);
            var key = (from.Lat, from.Lon, to.Lat, to.Lon, minDepthM, maxNm);
            lock (kept)
            {
                kept.Routes++;
                if (kept.Ways.TryGetValue(key, out (List<GeoPoint> Way, bool Held) known))
                {
                    held = known.Held;
                    return new List<GeoPoint>(known.Way);
                }
            }
            List<GeoPoint> way = Find(nav, from, to, minDepthM, maxNm, out held, kept);
            lock (kept)
            {
                if (kept.Ways.Count >= KeptWays)
                    kept.Ways.Clear();
                kept.Ways[key] = (new List<GeoPoint>(way), held);
            }
            return way;
        }

        // (0.23: ships ran aground on Kuroshima, which the grid's 3 nm pixels miss) A way checked on the
        // game's own seabed (FineWater, at `need` metres): each point after the first not clear `clearNm` round moved to the nearest
        // that is within SnapNm, each leg not clear all the way taken round what blocks it (FineWater.Leg). Neither with `clearNm`:
        // tried with half of it, then with none (the pixel itself that deep); nor that, the point and its leg kept as they were. Its
        // first point kept; a new list.
        public static List<GeoPoint> Refine(List<GeoPoint> way, Func<GeoPoint, double> depth, int need, double clearNm) =>
            Refine(way, new FineWater(depth), need, clearNm);

        public static List<GeoPoint> Refine(List<GeoPoint> way, FineWater fine, int need, double clearNm)
        {
            if (way == null || way.Count == 0)
                return way == null ? null : new List<GeoPoint>();
            var refined = new List<GeoPoint> { way[0] };
            GeoPoint at = way[0];
            for (int i = 1; i < way.Count; i++)
            {
                bool done = false;
                foreach (double clear in new[] { clearNm, clearNm / 2, 0 }.Distinct())
                {
                    if (!(fine.ClearNear(way[i], need, clear, SnapNm) is GeoPoint to))
                        continue;
                    if (GeoPoint.DistanceNm(at, to) < 0.01)
                    {
                        done = true;
                        break;
                    }
                    if (fine.Leg(at, to, need, clear) is List<GeoPoint> leg)
                    {
                        refined.AddRange(leg);
                        at = to;
                        done = true;
                        break;
                    }
                }
                if (!done)
                {
                    refined.Add(way[i]);
                    at = way[i];
                }
            }
            return refined;
        }

        // Ways asked for and searches run on this grid, for the tests and the perf harness.
        public static (int Routes, int Searches) Counts(NavGrid nav)
        {
            Kept kept = _kept.GetOrCreateValue(nav);
            lock (kept)
                return (kept.Routes, kept.Searches);
        }

        private const int KeptWays = 4096;

        private sealed class Kept
        {
            public readonly Dictionary<(double, double, double, double, int, double), (List<GeoPoint> Way, bool Held)> Ways =
                new Dictionary<(double, double, double, double, int, double), (List<GeoPoint> Way, bool Held)>();
            public int Routes, Searches;
        }

        private static readonly ConditionalWeakTable<NavGrid, Kept> _kept = new ConditionalWeakTable<NavGrid, Kept>();

        private static List<GeoPoint> Find(NavGrid nav, GeoPoint from, GeoPoint to, int minDepthM, double maxNm, out bool held, Kept kept)
        {
            held = true;
            var way = new List<GeoPoint> { from };
            GeoPoint start = from;
            if (!nav.IsOpenWater(from, minDepthM))
            {
                // ((0.23) No way there by the routes' grid: held where it is, not a straight leg that may cross land.
                // OpenWaterNear may cross a diagonal between two land cells that the grid doesn't.)
                if (!(OpenWaterNear(nav, from, maxNm, minDepthM) is GeoPoint open) || !(nav.FindPath(from, open) is List<GeoPoint> outWay))
                    return way;
                way = outWay;
                start = open;
            }
            if (!(OpenWaterNear(nav, to, SnapNm, minDepthM) is GeoPoint goal)
                || !(Deep(nav, start, goal, minDepthM, maxNm - NavGrid.LengthNm(way), kept) is List<GeoPoint> deep))
                return way;
            way.AddRange(deep.Skip(1));
            held = way.Count > MostPoints;
            if (held)
                way.RemoveRange(MostPoints, way.Count - MostPoints);
            return way;
        }

        // The nearest open water to `p` by sea within `withinNm` (NavGrid.OpenWaterNear); for a point on land with no way to it from
        // beside it (a base: a dead-end pixel of water), from its water point (NavGrid.TrySnapToSea), within what is left.
        private static GeoPoint? OpenWaterNear(NavGrid nav, GeoPoint p, double withinNm, int minDepthM)
        {
            if (nav.OpenWaterNear(p, withinNm, minDepthM) is GeoPoint open)
                return open;
            if (nav.IsWater(p) || !nav.TrySnapToSea(p, out GeoPoint water))
                return null;
            double left = withinNm - GeoPoint.DistanceNm(p, water);
            return left > 0 ? nav.OpenWaterNear(water, left, minDepthM) : null;
        }

        // From `start` to `goal`, both in open water, deep all the way and no longer than `maxNm`; null when there is no such way.
        // With none in open water and either end in a bay (Enclosed), one by the bay's channel (ChannelNm).
        private static List<GeoPoint> Deep(NavGrid nav, GeoPoint start, GeoPoint goal, int minDepthM, double maxNm, Kept kept)
        {
            double straight = GeoPoint.DistanceNm(start, goal);
            if (straight > maxNm)
                return null;
            if (straight < 0.01)
                return new List<GeoPoint> { start };
            if (nav.DeepLine(start, goal, minDepthM))
                return new List<GeoPoint> { start, goal };
            bool Open(GeoPoint c) => nav.IsOpenWater(c, minDepthM);
            List<GeoPoint> way = Pulled(Search(nav, start, goal, Open, maxNm * GridSlack, kept), (a, b) => nav.DeepLine(a, b, minDepthM), maxNm);
            if (way != null)
                return way;
            // ((0.23: a way out of Tokyo Bay to the open sea hugged the coasts by its open-sea end too) The channel only
            // by an end in a bay.)
            bool startBay = Enclosed(nav, start, minDepthM), goalBay = Enclosed(nav, goal, minDepthM);
            if (!startBay && !goalBay)
                return null;
            bool Channel(GeoPoint c) => Open(c) || nav.DepthM(c) >= minDepthM
                                        && (startBay && GeoPoint.DistanceNm(c, start) <= ChannelNm || goalBay && GeoPoint.DistanceNm(c, goal) <= ChannelNm);
            return Pulled(Search(nav, start, goal, Channel, maxNm * GridSlack, kept), (a, b) => Channel(a) && Channel(b) && nav.LineOfSight(a, b, c => !Channel(c)), maxNm);
        }

        // A bay's open water: a basin of fewer than EnclosedPixels of the heightmap's pixels joined in open water round `p` (Tokyo
        // Bay's is a pixel or two; the inner Seto Inland Sea's a few dozen). Only then is its channel looked for: the open sea's ways
        // held for their length don't search twice.
        private const int EnclosedPixels = 400;

        private static bool Enclosed(NavGrid nav, GeoPoint p, int minDepthM)
        {
            const double d = Heightmap.PixelDeg;
            long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
            int x0 = (int)Math.Floor((p.Lon + 180) / d), y0 = (int)Math.Floor((90 - p.Lat) / d), open = 1;
            var seen = new HashSet<long> { Key(x0, y0) };
            var next = new Queue<(int X, int Y)>();
            next.Enqueue((x0, y0));
            while (next.Count > 0)
            {
                var (x, y) = next.Dequeue();
                // (Four ways round are enough: the search's diagonal steps need both pixels beside them open.)
                for (int k = 0; k < 4; k++)
                {
                    int nx = x + Dx[k], ny = y + Dy[k];
                    if (!seen.Add(Key(nx, ny)) || !nav.IsOpenWater(new GeoPoint(90 - (ny + 0.5) * d, (nx + 0.5) * d - 180), minDepthM))
                        continue;
                    if (++open >= EnclosedPixels)
                        return false;
                    next.Enqueue((nx, ny));
                }
            }
            return true;
        }

        // A search's pixel centres pulled tight with `inSight` from both ends, the shorter kept; null when none, or longer than `maxNm`.
        private static List<GeoPoint> Pulled(List<GeoPoint> chain, Func<GeoPoint, GeoPoint, bool> inSight, double maxNm)
        {
            if (chain == null)
                return null;
            List<GeoPoint> forward = NavGrid.Smooth(chain, inSight);
            chain.Reverse();
            List<GeoPoint> backward = NavGrid.Smooth(chain, inSight);
            backward.Reverse();
            List<GeoPoint> way = NavGrid.LengthNm(backward) < NavGrid.LengthNm(forward) ? backward : forward;
            return NavGrid.LengthNm(way) <= maxNm ? way : null;
        }

        // The search's pixel steps (8 directions) run up to 8 % longer than the way pulled tight, and a little more round corners
        // (no corner cut; its great-circle estimate against its steps' lat/lon lengths): it looks 10 % farther.
        private const double GridSlack = 1.1;

        private struct Node
        {
            public int X, Y, From;
            public float G;
            public bool Closed;
        }

        private static readonly int[] Dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dy = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // A* over the heightmap's pixels that `passable` takes by their centre (open water; or a bay's channel), counted as
        // NavGrid.OpenWaterNear counts them, rows down from the north, passing over any whose way there and on to `goal` in a
        // straight line is longer than `maxNm`: the pixel centres from `start`'s to `goal`'s, the two ends themselves in place of
        // theirs. Each pair in a row is passable all the way (a diagonal step only with both pixels beside it passable too). Null
        // when there is no such way.
        private static List<GeoPoint> Search(NavGrid nav, GeoPoint start, GeoPoint goal, Func<GeoPoint, bool> passable, double maxNm, Kept kept)
        {
            lock (kept)
                kept.Searches++;
            const double d = Heightmap.PixelDeg;
            long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
            GeoPoint Centre(int x, int y) => new GeoPoint(90 - (y + 0.5) * d, (x + 0.5) * d - 180);
            var looked = new Dictionary<long, bool>();
            bool Open(int x, int y)
            {
                long k = Key(x, y);
                if (!looked.TryGetValue(k, out bool deep))
                    looked[k] = deep = passable(Centre(x, y));
                return deep;
            }
            int gx = (int)Math.Floor((goal.Lon + 180) / d), gy = (int)Math.Floor((90 - goal.Lat) / d);
            var nodes = new List<Node> { new Node { X = (int)Math.Floor((start.Lon + 180) / d), Y = (int)Math.Floor((90 - start.Lat) / d), From = -1 } };
            var index = new Dictionary<long, int> { [Key(nodes[0].X, nodes[0].Y)] = 0 };
            var open = new NavGrid.MinHeap();
            open.Push(0, (float)GeoPoint.DistanceNm(start, goal));
            while (open.Count > 0)
            {
                int n = open.Pop();
                Node node = nodes[n];
                if (node.Closed)
                    continue;
                node.Closed = true;
                nodes[n] = node;
                if (node.X == gx && node.Y == gy)
                {
                    var chain = new List<GeoPoint>();
                    for (int i = n; i >= 0; i = nodes[i].From)
                        chain.Add(Centre(nodes[i].X, nodes[i].Y));
                    chain.Reverse();
                    chain[0] = start;
                    if (chain.Count == 1)
                        chain.Add(goal);
                    chain[chain.Count - 1] = goal;
                    return chain;
                }
                double cos = Math.Cos(Centre(node.X, node.Y).Lat * Math.PI / 180);
                for (int k = 0; k < 8; k++)
                {
                    int x = node.X + Dx[k], y = node.Y + Dy[k];
                    if (!Open(x, y) || (k >= 4 && (!Open(x, node.Y) || !Open(node.X, y))))
                        continue;
                    double dx = Dx[k] * cos;
                    float g = node.G + (float)(Math.Sqrt(dx * dx + Dy[k] * Dy[k]) * d * 60);
                    double h = GeoPoint.DistanceNm(Centre(x, y), goal);
                    if (g + h > maxNm)
                        continue;
                    if (index.TryGetValue(Key(x, y), out int m))
                    {
                        Node had = nodes[m];
                        if (had.Closed || had.G <= g)
                            continue;
                        had.G = g;
                        had.From = n;
                        nodes[m] = had;
                    }
                    else
                    {
                        m = nodes.Count;
                        nodes.Add(new Node { X = x, Y = y, G = g, From = n });
                        index[Key(x, y)] = m;
                    }
                    open.Push(m, (float)(g + h));
                }
            }
            return null;
        }
    }
}
