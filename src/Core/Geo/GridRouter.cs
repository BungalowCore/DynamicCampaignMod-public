using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // (0.25, Battle AI overhaul, package L1) Ways on a battle's grid (BattleGrid) for a formation `r` nm round its leader: octile A* over
    // its pixels (8 neighbours, no corner cut, each step its true length, the straight-line distance as the heuristic), a pixel open when
    // its room for the water needed is more than `r`; from a start that isn't (a group already in narrow water), the pixels within `r` and
    // a pixel of it that are deep enough too (the way out, as FineWater.Leg). The chain of pixels is cut to its turns, then pulled tight
    // from both ends by line of sight on the same pixels (NavGrid.Smooth), the shorter kept: a few waypoints. Pure and deterministic; any
    // thread (each search lent its own arrays: Rent, Return).
    internal static class GridRouter
    {
        public const double StepNm = 0.25;
        // The most pixels one search looks at (the least window has some 190k).
        public const int MostNodes = 400000;

        // A pixel `r` clear for water `need` deep; from a `from` that isn't, those it can get out by.
        public static Func<int, int, bool> Passable(BattleGrid grid, GeoPoint from, int need, double r)
        {
            int n = BattleGrid.NeedIndex(need);
            bool startClear = grid.Local(from, out int c0, out int r0) && grid.Room(c0, r0, n) > r;
            double outNm = r + FineWater.PixelNm;
            return (c, row) => grid.Room(c, row, n) > r
                               || !startClear && grid.Depth(c, row) >= need && GeoPoint.DistanceNm(grid.CentreOf(c, row), from) <= outNm;
        }

        // Clear all the way from `a` to `b` (every StepNm, both ends) by `passable`; a point outside the window is `outside`.
        public static bool Line(BattleGrid grid, GeoPoint a, GeoPoint b, Func<int, int, bool> passable, bool outside = false)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(GeoPoint.DistanceNm(a, b) / StepNm));
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                var p = new GeoPoint(a.Lat + (b.Lat - a.Lat) * t, a.Lon + GeoPoint.Lon180(b.Lon - a.Lon) * t);
                if (!grid.Local(p, out int c, out int r) ? !outside : !passable(c, r))
                    return false;
            }
            return true;
        }

        public static bool Line(BattleGrid grid, GeoPoint a, GeoPoint b, int need, double r) => Line(grid, a, b, Passable(grid, a, need, r));

        // The centre of the pixel nearest `p` within `maxNm` whose room is more than `r` (p itself when its own is); null: none.
        public static GeoPoint? ClearNear(BattleGrid grid, GeoPoint p, int need, double clearNm, double maxNm)
        {
            if (!grid.Local(p, out int c0, out int r0))
                return null;
            int n = BattleGrid.NeedIndex(need);
            if (grid.Room(c0, r0, n) > clearNm)
                return p;
            double w = grid.CellWidthNm(r0), best = double.MaxValue, cell = Math.Min(w, FineWater.PixelNm);
            GeoPoint? found = null;
            int most = (int)Math.Ceiling(maxNm / cell);
            for (int ring = 1; ring <= most; ring++)
            {
                if (found != null && (ring - 1) * cell > best)
                    break;
                for (int dr = -ring; dr <= ring; dr++)
                    for (int dc = -ring; dc <= ring; dc++)
                    {
                        if (Math.Abs(dc) != ring && Math.Abs(dr) != ring)
                            continue;
                        int c = c0 + dc, r = r0 + dr;
                        if (c < 0 || r < 0 || c >= grid.Cols || r >= grid.Rows || grid.Room(c, r, n) <= clearNm)
                            continue;
                        GeoPoint centre = grid.CentreOf(c, r);
                        double nm = GeoPoint.DistanceNm(p, centre);
                        if (nm < best && nm <= maxNm)
                        {
                            best = nm;
                            found = centre;
                        }
                    }
            }
            return found;
        }

        // A search's arrays (a grid's pixels each), stamped rather than cleared; lent out one search at a time from a small pool (one lock),
        // MostPooled kept, all let go by Release (a battle over): never one per pool thread for the life of the game.
        private sealed class Buffers
        {
            public float[] Cost;
            public int[] From, Seen, Closed;
            public int Stamp;
            public readonly NavGrid.MinHeap Open = new NavGrid.MinHeap();
        }

        private const int MostPooled = 2;
        private static readonly Stack<Buffers> Pool = new Stack<Buffers>();

        private static Buffers Rent(int cells)
        {
            Buffers b = null;
            lock (Pool)
                if (Pool.Count > 0)
                    b = Pool.Pop();
            if (b == null || b.Cost.Length < cells)
                b = new Buffers { Cost = new float[cells], From = new int[cells], Seen = new int[cells], Closed = new int[cells] };
            return b;
        }

        private static void Return(Buffers b)
        {
            b.Open.Clear();
            lock (Pool)
                if (Pool.Count < MostPooled)
                    Pool.Push(b);
        }

        // The pool emptied (the battle's searches are over).
        public static void Release()
        {
            lock (Pool)
                Pool.Clear();
        }

        private static readonly int[] Dc = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dr = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // The way from `from` to `to` (both in the window; `to`'s pixel taken as open) for `passable`: the points after `from`, `to` last;
        // null: none (or past MostNodes). `searched`: the pixels looked at.
        public static List<GeoPoint> Path(BattleGrid grid, GeoPoint from, GeoPoint to, Func<int, int, bool> passable, out int searched)
        {
            searched = 0;
            if (!grid.Local(from, out int ac, out int ar) || !grid.Local(to, out int bc, out int br))
                return null;
            if (ac == bc && ar == br)
                return new List<GeoPoint> { to };
            int cols = grid.Cols;
            Buffers b = Rent(grid.Cells);
            List<int> cellsBack;
            try
            {
                cellsBack = Search(grid, ac, ar, bc, br, passable, b, out searched);
            }
            finally
            {
                Return(b);
            }
            if (cellsBack == null)
                return null;
            // (The chain cut to its turns: a run of steps the same way is one leg.)
            var chain = new List<GeoPoint> { from };
            for (int k = 1; k < cellsBack.Count - 1; k++)
            {
                int p = cellsBack[k - 1], q = cellsBack[k], s = cellsBack[k + 1];
                if (q - p != s - q)
                    chain.Add(grid.CentreOf(q % cols, q / cols));
            }
            chain.Add(to);
            bool InSight(GeoPoint p, GeoPoint q) => Line(grid, p, q, passable);
            List<GeoPoint> forward = NavGrid.Smooth(chain, InSight);
            chain.Reverse();
            List<GeoPoint> backward = NavGrid.Smooth(chain, InSight);
            backward.Reverse();
            List<GeoPoint> way = NavGrid.LengthNm(backward) < NavGrid.LengthNm(forward) ? backward : forward;
            way.RemoveAt(0);
            return way;
        }

        // The A* from pixel (ac, ar) to (bc, br) on `b`'s arrays: the pixels of the way, its start first; null: none.
        private static List<int> Search(BattleGrid grid, int ac, int ar, int bc, int br, Func<int, int, bool> passable, Buffers b, out int searched)
        {
            searched = 0;
            int cols = grid.Cols;
            if (++b.Stamp == int.MaxValue)
            {
                Array.Clear(b.Seen, 0, b.Seen.Length);
                Array.Clear(b.Closed, 0, b.Closed.Length);
                b.Stamp = 1;
            }
            int stamp = b.Stamp;
            float[] cost = b.Cost;
            int[] back = b.From, seen = b.Seen, closed = b.Closed;
            NavGrid.MinHeap open = b.Open;
            open.Clear();
            double h = FineWater.PixelNm, wLeast = grid.LeastWidthNm;
            float H(int c, int r)
            {
                double ex = (c - bc) * wLeast, ey = (r - br) * h;
                return (float)Math.Sqrt(ex * ex + ey * ey);
            }
            int start = ar * cols + ac, goal = br * cols + bc;
            bool Open(int c, int r) => c >= 0 && r >= 0 && c < cols && r < grid.Rows && (r * cols + c == goal || passable(c, r));
            cost[start] = 0;
            back[start] = -1;
            seen[start] = stamp;
            open.Push(start, H(ac, ar));
            bool reached = false;
            while (open.Count > 0 && searched < MostNodes)
            {
                int i = open.Pop();
                if (closed[i] == stamp)
                    continue;
                closed[i] = stamp;
                searched++;
                if (i == goal)
                {
                    reached = true;
                    break;
                }
                int c = i % cols, r = i / cols;
                double w = grid.CellWidthNm(r);
                for (int k = 0; k < 8; k++)
                {
                    int nc = c + Dc[k], nr = r + Dr[k];
                    if (!Open(nc, nr) || (k >= 4 && (!Open(nc, r) || !Open(c, nr))))
                        continue;
                    int j = nr * cols + nc;
                    if (closed[j] == stamp)
                        continue;
                    double ex = Dc[k] * w, ey = Dr[k] * h;
                    float g = cost[i] + (float)Math.Sqrt(ex * ex + ey * ey);
                    if (seen[j] == stamp && cost[j] <= g)
                        continue;
                    seen[j] = stamp;
                    cost[j] = g;
                    back[j] = i;
                    open.Push(j, g + H(nc, nr));
                }
            }
            open.Clear();
            if (!reached)
                return null;
            var cellsBack = new List<int>();
            for (int i = goal; i >= 0; i = back[i])
                cellsBack.Add(i);
            cellsBack.Reverse();
            return cellsBack;
        }
    }
}
