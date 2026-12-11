using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // (0.23: ships ran aground on islands the campaign's heightmap misses) Water at the game's own detail:
    // a depth function (Seabed.DepthM round a battle; in a battle played, the game's terrain) read on the DEM's pixels (Seabed.PixelX,
    // PixelY: 1/120°, some half a mile), each pixel once. A pixel is clear `clearNm` round at `need` metres when it and every pixel whose
    // centre lies within `clearNm` of its own are that deep; a line is clear when every pixel it crosses (every StepNm) is.
    internal sealed class FineWater
    {
        public const double StepNm = 0.25, PixelNm = Seabed.PixelDeg * 60;
        // A detour round what blocks a leg is looked for DetourMarginNm round it (more for a long one), MostNodes pixels at most.
        public const double DetourMarginNm = 10;
        private const int MostNodes = 200000;

        private readonly Func<GeoPoint, double> _depth;
        private readonly Dictionary<long, float> _depths = new Dictionary<long, float>();
        private readonly Dictionary<(long, int, int), bool> _clear = new Dictionary<(long, int, int), bool>();

        public FineWater(Func<GeoPoint, double> depth) => _depth = depth;

        private static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

        public double DepthAt(GeoPoint p) => Depth(Seabed.PixelX(p.Lon), Seabed.PixelY(p.Lat));

        private double Depth(int x, int y)
        {
            long k = Key(x, y);
            if (!_depths.TryGetValue(k, out float d))
                _depths[k] = d = (float)_depth(Seabed.PixelCentre(x, y));
            return d;
        }

        // A pixel's width (east-west) in nm at its latitude.
        private static double WidthNm(int y) => PixelNm * Math.Max(0.05, Math.Cos(Seabed.PixelCentre(0, y).Lat * Math.PI / 180));

        public bool Clear(GeoPoint p, int need, double clearNm) => Clear(Seabed.PixelX(p.Lon), Seabed.PixelY(p.Lat), need, clearNm);

        private bool Clear(int x, int y, int need, double clearNm)
        {
            var key = (Key(x, y), need, (int)Math.Round(clearNm * 100));
            if (_clear.TryGetValue(key, out bool clear))
                return clear;
            clear = Depth(x, y) >= need;
            if (clear && clearNm > 0)
            {
                double w = WidthNm(y);
                int ry = (int)Math.Floor(clearNm / PixelNm), rx = (int)Math.Floor(clearNm / w);
                for (int dy = -ry; dy <= ry && clear; dy++)
                    for (int dx = -rx; dx <= rx; dx++)
                    {
                        double ex = dx * w, ey = dy * PixelNm;
                        if (ex * ex + ey * ey <= clearNm * clearNm && Depth(x + dx, y + dy) < need)
                        {
                            clear = false;
                            break;
                        }
                    }
            }
            _clear[key] = clear;
            return clear;
        }

        // How far from `p` the nearest pixel shallower than `need` lies (its centre), `maxNm` at most; 0 when `p`'s own is.
        public double RoomNm(GeoPoint p, int need, double maxNm)
        {
            int x = Seabed.PixelX(p.Lon), y = Seabed.PixelY(p.Lat);
            if (Depth(x, y) < need)
                return 0;
            if (Clear(x, y, need, maxNm))
                return maxNm;
            GeoPoint centre = Seabed.PixelCentre(x, y);
            double w = WidthNm(y), room = maxNm;
            int ry = (int)Math.Floor(maxNm / PixelNm) + 1, rx = (int)Math.Floor(maxNm / w) + 1;
            for (int dy = -ry; dy <= ry; dy++)
                for (int dx = -rx; dx <= rx; dx++)
                {
                    double ex = dx * w + (centre.Lon - p.Lon) * 60 * w / PixelNm, ey = dy * PixelNm + (p.Lat - centre.Lat) * 60;
                    double nm = Math.Sqrt(ex * ex + ey * ey);
                    if (nm < room && Depth(x + dx, y + dy) < need)
                        room = nm;
                }
            return room;
        }

        // Clear all the way from `a` to `b`: every StepNm, both ends too.
        public bool Line(GeoPoint a, GeoPoint b, int need, double clearNm) => Line(a, b, (x, y) => Clear(x, y, need, clearNm));

        private static bool Line(GeoPoint a, GeoPoint b, Func<int, int, bool> passable)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(GeoPoint.DistanceNm(a, b) / StepNm));
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                if (!passable(Seabed.PixelX(a.Lon + (b.Lon - a.Lon) * t), Seabed.PixelY(a.Lat + (b.Lat - a.Lat) * t)))
                    return false;
            }
            return true;
        }

        // The least room (RoomNm, `maxNm` at most) along the legs of `points` in turn, every StepNm (round to the first when `loop`).
        public double RoomAlong(IReadOnlyList<GeoPoint> points, int need, double maxNm, bool loop = false)
        {
            double room = maxNm;
            int legs = loop && points.Count > 2 ? points.Count : points.Count - 1;
            if (points.Count == 1)
                return RoomNm(points[0], need, maxNm);
            for (int i = 0; i < legs && room > 0; i++)
            {
                GeoPoint a = points[i], b = points[(i + 1) % points.Count];
                int steps = Math.Max(1, (int)Math.Ceiling(GeoPoint.DistanceNm(a, b) / StepNm));
                for (int s = 0; s <= steps && room > 0; s++)
                {
                    double t = (double)s / steps;
                    room = Math.Min(room, RoomNm(new GeoPoint(a.Lat + (b.Lat - a.Lat) * t, a.Lon + (b.Lon - a.Lon) * t), need, room));
                }
            }
            return room;
        }

        // The centre of the clear pixel nearest `p` within `maxNm` (p itself when its own pixel is clear); null: none.
        public GeoPoint? ClearNear(GeoPoint p, int need, double clearNm, double maxNm)
        {
            int x0 = Seabed.PixelX(p.Lon), y0 = Seabed.PixelY(p.Lat);
            if (Clear(x0, y0, need, clearNm))
                return p;
            double w = WidthNm(y0), best = double.MaxValue;
            GeoPoint? found = null;
            int most = (int)Math.Ceiling(maxNm / Math.Min(w, PixelNm));
            for (int ring = 1; ring <= most; ring++)
            {
                // (Nothing in this ring or beyond is nearer than the best found.)
                if (found != null && (ring - 1) * Math.Min(w, PixelNm) > best)
                    break;
                for (int dy = -ring; dy <= ring; dy++)
                    for (int dx = -ring; dx <= ring; dx++)
                    {
                        if (Math.Abs(dx) != ring && Math.Abs(dy) != ring)
                            continue;
                        GeoPoint c = Seabed.PixelCentre(x0 + dx, y0 + dy);
                        double nm = GeoPoint.DistanceNm(p, c);
                        if (nm < best && nm <= maxNm && Clear(x0 + dx, y0 + dy, need, clearNm))
                        {
                            best = nm;
                            found = c;
                        }
                    }
            }
            return found;
        }

        // A way from `from` to `to` (its pixel clear) clear all the way: the straight leg when it is, else round what blocks it (A* over
        // the pixels, 8 neighbours, no corner cut, within DetourMarginNm of the blocked stretch, a quarter of the leg more for a long
        // one, 20 nm more at most), pulled tight from both ends, the shorter kept. From a `from` that isn't clear itself, the pixels
        // within `clearNm` and a pixel of it may be only `need` deep (the way out). The points after `from`; null: none.
        public List<GeoPoint> Leg(GeoPoint from, GeoPoint to, int need, double clearNm)
        {
            bool startClear = Clear(from, need, clearNm);
            double outNm = clearNm + PixelNm;
            bool Passable(int x, int y) => Clear(x, y, need, clearNm)
                                           || !startClear && Depth(x, y) >= need && GeoPoint.DistanceNm(Seabed.PixelCentre(x, y), from) <= outNm;
            if (Line(from, to, Passable))
                return new List<GeoPoint> { to };
            // (The blocked stretch: from the last passable point before the first blocked one, to the first after the last.)
            double leg = GeoPoint.DistanceNm(from, to);
            int steps = Math.Max(1, (int)Math.Ceiling(leg / StepNm));
            GeoPoint At(int i) => new GeoPoint(from.Lat + (to.Lat - from.Lat) * i / steps, from.Lon + (to.Lon - from.Lon) * i / steps);
            int first = -1, last = -1;
            for (int i = 0; i <= steps; i++)
                if (!Passable(Seabed.PixelX(At(i).Lon), Seabed.PixelY(At(i).Lat)))
                {
                    if (first < 0)
                        first = i;
                    last = i;
                }
            GeoPoint a = At(Math.Max(0, first - 1)), b = At(Math.Min(steps, last + 1));
            if (first == 0)
                a = from;
            if (last == steps)
                return null;
            List<GeoPoint> chain = Search(a, b, Passable, DetourMarginNm + Math.Min(leg / 4, 2 * DetourMarginNm));
            if (chain == null)
                return null;
            if (first > 0)
                chain.Insert(0, from);
            if (last + 1 < steps)
                chain.Add(to);
            chain[0] = from;
            chain[chain.Count - 1] = to;
            bool InSight(GeoPoint p, GeoPoint q) => Line(p, q, Passable);
            List<GeoPoint> forward = NavGrid.Smooth(chain, InSight);
            chain.Reverse();
            List<GeoPoint> backward = NavGrid.Smooth(chain, InSight);
            backward.Reverse();
            List<GeoPoint> way = NavGrid.LengthNm(backward) < NavGrid.LengthNm(forward) ? backward : forward;
            way.RemoveAt(0);
            return way;
        }

        private struct Node
        {
            public int X, Y, From;
            public float G;
            public bool Closed;
        }

        private static readonly int[] Dx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dy = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // A* over the pixels `passable` takes, from `a`'s to `b`'s, within `marginNm` of the box round both: their centres, `a` and `b`
        // themselves at the ends; null: none.
        private static List<GeoPoint> Search(GeoPoint a, GeoPoint b, Func<int, int, bool> passable, double marginNm)
        {
            int ax = Seabed.PixelX(a.Lon), ay = Seabed.PixelY(a.Lat), bx = Seabed.PixelX(b.Lon), by = Seabed.PixelY(b.Lat);
            double w = WidthNm((ay + by) / 2);
            int mx = (int)Math.Ceiling(marginNm / w), my = (int)Math.Ceiling(marginNm / PixelNm);
            int xMin = Math.Min(ax, bx) - mx, xMax = Math.Max(ax, bx) + mx, yMin = Math.Min(ay, by) - my, yMax = Math.Max(ay, by) + my;
            double H(int x, int y)
            {
                double ex = (x - bx) * w, ey = (y - by) * PixelNm;
                return Math.Sqrt(ex * ex + ey * ey);
            }
            var nodes = new List<Node> { new Node { X = ax, Y = ay, From = -1 } };
            var index = new Dictionary<long, int> { [Key(ax, ay)] = 0 };
            var open = new NavGrid.MinHeap();
            open.Push(0, (float)H(ax, ay));
            bool Open(int x, int y) => x >= xMin && x <= xMax && y >= yMin && y <= yMax && (x == bx && y == by || passable(x, y));
            while (open.Count > 0 && nodes.Count < MostNodes)
            {
                int n = open.Pop();
                Node node = nodes[n];
                if (node.Closed)
                    continue;
                node.Closed = true;
                nodes[n] = node;
                if (node.X == bx && node.Y == by)
                {
                    var chain = new List<GeoPoint>();
                    for (int i = n; i >= 0; i = nodes[i].From)
                        chain.Add(Seabed.PixelCentre(nodes[i].X, nodes[i].Y));
                    chain.Reverse();
                    if (chain.Count == 1)
                        chain.Add(b);
                    chain[0] = a;
                    chain[chain.Count - 1] = b;
                    return chain;
                }
                for (int k = 0; k < 8; k++)
                {
                    int x = node.X + Dx[k], y = node.Y + Dy[k];
                    if (!Open(x, y) || (k >= 4 && (!Open(x, node.Y) || !Open(node.X, y))))
                        continue;
                    double ex = Dx[k] * w, ey = Dy[k] * PixelNm;
                    float g = node.G + (float)Math.Sqrt(ex * ex + ey * ey);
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
                    open.Push(m, (float)(g + H(x, y)));
                }
            }
            return null;
        }
    }
}
