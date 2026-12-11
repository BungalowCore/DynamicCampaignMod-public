using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Geo
{
    // Sea routing over the campaign area: a 0.1 degree grid (2 x 2 heightmap pixels per cell, navigable
    // when at least two are below sea level, so narrow straits stay open), A* with 8 neighbours and no
    // corner cutting, then the path is pulled tight with line-of-sight checks against the heightmap
    // itself. Cells with any land in them cost more, so routes keep off islands unless a strait needs it.
    internal sealed class NavGrid
    {
        public const double CellDeg = 0.1;

        // How far from a base or clicked point to look for navigable water.
        private const double MaxSnapDeg = 1.0;

        // Step cost multiplier for a cell that is part land.
        private const float MixedCellCost = 3;

        public readonly int Cols, Rows;
        private readonly GeoBounds _bounds;
        private readonly Heightmap _heightmap;
        private readonly bool[] _sea;
        private readonly bool[] _clear;

        public NavGrid(Heightmap heightmap, GeoBounds bounds)
        {
            _bounds = bounds;
            _heightmap = heightmap;
            Cols = (int)Math.Ceiling((bounds.lonMax - bounds.lonMin) / CellDeg);
            Rows = (int)Math.Ceiling((bounds.latMax - bounds.latMin) / CellDeg);
            _sea = new bool[Cols * Rows];
            _clear = new bool[Cols * Rows];

            double half = Heightmap.PixelDeg / 2;
            for (int r = 0; r < Rows; r++)
            {
                double lat = bounds.latMin + r * CellDeg;
                for (int c = 0; c < Cols; c++)
                {
                    double lon = bounds.lonMin + c * CellDeg;
                    int sea = 0;
                    for (int i = 0; i < 2; i++)
                        for (int j = 0; j < 2; j++)
                            if (heightmap.At(lat + half + i * Heightmap.PixelDeg, lon + half + j * Heightmap.PixelDeg) < 0)
                                sea++;
                    _sea[r * Cols + c] = sea >= 2;
                    _clear[r * Cols + c] = sea == 4;
                }
            }
        }

        // ((Rework H1) The heightmap it was made from: the land fronts' cells are cut from it, Sim/Fronts/FrontMap.)
        public Heightmap Heights => _heightmap;

        // ((Rework O2) The sensors' land mask over the theatre (LandMask), made once a map: by CampaignSim as the campaign loads
        // (never in the first sweep, on the map's clock); on first use only for a grid made elsewhere (a test's, a tool's).)
        public LandMask Land => _landMask ??= new LandMask(_heightmap, _bounds);
        private LandMask _landMask;

        public bool IsSea(int col, int row) =>
            col >= 0 && row >= 0 && col < Cols && row < Rows && _sea[row * Cols + col];

        public bool IsSeaAt(GeoPoint p) => IsSea(ColOf(p.Lon), RowOf(p.Lat));

        private int ColOf(double lon) => (int)Math.Floor((lon - _bounds.lonMin) / CellDeg);
        private int RowOf(double lat) => (int)Math.Floor((lat - _bounds.latMin) / CellDeg);

        private GeoPoint CellCenter(int col, int row) =>
            new GeoPoint(_bounds.latMin + (row + 0.5) * CellDeg, _bounds.lonMin + (col + 0.5) * CellDeg);

        // A point of the cell on water, where ships are snapped to: its centre if the cell is all water, else the
        // centre of one of its water pixels (a mixed cell's centre is a pixel corner, which may touch land).
        private GeoPoint WaterPoint(int col, int row)
        {
            GeoPoint centre = CellCenter(col, row);
            if (_clear[row * Cols + col])
                return centre;
            const double q = Heightmap.PixelDeg / 2;
            foreach (var (dLat, dLon) in new[] { (q, q), (q, -q), (-q, q), (-q, -q) })
            {
                var p = new GeoPoint(centre.Lat + dLat, centre.Lon + dLon);
                if (_heightmap.At(p.Lat, p.Lon) < 0)
                    return p;
            }
            return centre;
        }

        // Snapping first looks this far for a cell that is all water, before settling for a mixed one.
        private const int ClearSnapRings = 3;

        // Auto-routed points this close to either end of a route are dropped (they only add a kink).
        private const double EndpointMarginNm = 2;

        // Is the point itself on water, at the heightmap's resolution?
        public bool IsWater(GeoPoint p) => _heightmap.At(p.Lat, p.Lon) < 0;

        // Can a ship be here: water under it, in a navigable cell.
        public bool IsNavigable(GeoPoint p) => IsSeaAt(p) && IsWater(p);

        // Depth of the sea in metres (0 on land).
        public int DepthM(GeoPoint p) => Math.Max(0, -_heightmap.At(p.Lat, p.Lon));

        // (0.22: land units on land when the battle starts) Solid land: the heightmap's cell at the point and, `around`,
        // its eight neighbours too, all at `minM` metres or more (a cell is 0.05°, some 3 nm: a coastal cell may be sea in the
        // game's finer terrain, one inland of it isn't).
        public bool IsSolidLand(GeoPoint p, int minM, bool around = true)
        {
            double d = Heightmap.PixelDeg;
            for (int i = around ? -1 : 0; i <= (around ? 1 : 0); i++)
                for (int j = around ? -1 : 0; j <= (around ? 1 : 0); j++)
                    if (_heightmap.At(p.Lat + i * d, p.Lon + j * d) < minM)
                        return false;
            return true;
        }

        // (0.22: at the start of a port battle the ships in port never spawn on land) Open water, where a
        // ship can start a battle afloat whatever the game's finer terrain does near a coast: the heightmap's cell at the point and
        // its eight neighbours all at least `minDepthM` metres deep (a cell is 0.05°, some 3 nm: one that is sea here may hold a
        // shoal, a harbour's quays or a headland in the game's own terrain; its neighbours deep too, the coast is a cell away at
        // least). OpenWaterDepthM for ships, SubmarineDepthM for submarines (periscope depth and a keel under them), and
        // ShallowWaterDepthM where no deeper water is near (an enclosed bay: still no land in or beside the cell).
        public const int OpenWaterDepthM = 20, SubmarineDepthM = 30, ShallowWaterDepthM = 5;

        public bool IsOpenWater(GeoPoint p, int minDepthM = OpenWaterDepthM)
        {
            double d = Heightmap.PixelDeg;
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                    if (_heightmap.At(p.Lat + i * d, p.Lon + j * d) > -minDepthM)
                        return false;
            return true;
        }

        // The nearest open water to `from` (IsOpenWater at `minDepthM`) by sea, not in a straight line: the heightmap's cells
        // searched outwards through water only (Dijkstra, 8 neighbours; a diagonal between two land cells too: an estuary's or a
        // bay's channel is often only that at 0.05°, as the Yangtze's below Shanghai, and the routes' grid lets it through), out
        // to `maxNm` of sailing; `from`
        // itself when it is open water. In the first open cell reached, the point of it nearest to `from` that `free` takes (its
        // centre and eight points a third of a cell round it: a cell holds several ships apart); null when there is none.
        public GeoPoint? OpenWaterNear(GeoPoint from, double maxNm, int minDepthM = OpenWaterDepthM, Func<GeoPoint, bool> free = null) =>
            OpenWaterNear(from, maxNm, out _, minDepthM, free);

        // (`seaNm`: how far it is by sea, the cells sailed through and the last bit to the point.)
        public GeoPoint? OpenWaterNear(GeoPoint from, double maxNm, out double seaNm, int minDepthM = OpenWaterDepthM, Func<GeoPoint, bool> free = null)
        {
            seaNm = 0;
            if (IsOpenWater(from, minDepthM) && (free == null || free(from)))
                return from;
            const double d = Heightmap.PixelDeg;
            long Key(int x, int y) => ((long)x << 32) ^ (uint)y;
            GeoPoint Centre(int x, int y) => new GeoPoint(90 - (y + 0.5) * d, (x + 0.5) * d - 180);
            bool Water(int x, int y)
            {
                GeoPoint c = Centre(x, y);
                return _heightmap.At(c.Lat, c.Lon) < 0;
            }
            int x0 = (int)Math.Floor((from.Lon + 180) / d), y0 = (int)Math.Floor((90 - from.Lat) / d);
            var best = new Dictionary<long, double> { [Key(x0, y0)] = 0 };
            var done = new HashSet<long>();
            var open = new SortedSet<(double Nm, int X, int Y)> { (0, x0, y0) };
            while (open.Count > 0)
            {
                var (nm, x, y) = open.Min;
                open.Remove(open.Min);
                if (!done.Add(Key(x, y)))
                    continue;
                GeoPoint centre = Centre(x, y);
                if (IsOpenWater(centre, minDepthM))
                {
                    var spots = new List<GeoPoint>(9) { centre };
                    for (int i = -1; i <= 1; i++)
                        for (int j = -1; j <= 1; j++)
                            if (i != 0 || j != 0)
                                spots.Add(new GeoPoint(centre.Lat + i * d / 3, centre.Lon + j * d / 3));
                    foreach (GeoPoint spot in spots.OrderBy(s => GeoPoint.DistanceNm(s, from)))
                        if (free == null || free(spot))
                        {
                            seaNm = nm + GeoPoint.DistanceNm(nm == 0 ? from : centre, spot);
                            return spot;
                        }
                }
                double cos = Math.Cos(centre.Lat * Math.PI / 180);
                for (int k = 0; k < 8; k++)
                {
                    // (Rows count down from the north here: Dr's sign doesn't matter, the steps go both ways.)
                    int nx = x + Dc[k], ny = y + Dr[k];
                    if (done.Contains(Key(nx, ny)) || !Water(nx, ny))
                        continue;
                    double dx = Dc[k] * cos, dy = Dr[k];
                    double next = nm + Math.Sqrt(dx * dx + dy * dy) * d * 60;
                    if (next > maxNm || (best.TryGetValue(Key(nx, ny), out double had) && had <= next))
                        continue;
                    best[Key(nx, ny)] = next;
                    open.Add((next, nx, ny));
                }
            }
            return null;
        }

        private float[] _coastCells;

        // Distance to the nearest land, in nm, at the grid's resolution (a 0.1 degree cell, about 6 nm).
        // Worked out once for the whole grid (chamfer distance transform) on first use.
        public double CoastDistanceNm(GeoPoint p)
        {
            _coastCells ??= CoastDistances();
            int c = Math.Max(0, Math.Min(Cols - 1, ColOf(p.Lon))), r = Math.Max(0, Math.Min(Rows - 1, RowOf(p.Lat)));
            double cellNm = CellDeg * 60 * (1 + Math.Cos(p.Lat * Math.PI / 180)) / 2;
            return _coastCells[r * Cols + c] * cellNm;
        }

        private float[] CoastDistances()
        {
            const float Straight = 1f, Diagonal = 1.4142f;
            var d = new float[Cols * Rows];
            for (int i = 0; i < d.Length; i++)
                d[i] = _sea[i] ? float.MaxValue / 4 : 0;
            void Relax(int r, int c, int dr, int dc, float w)
            {
                int rr = r + dr, cc = c + dc;
                if (rr >= 0 && cc >= 0 && rr < Rows && cc < Cols && d[rr * Cols + cc] + w < d[r * Cols + c])
                    d[r * Cols + c] = d[rr * Cols + cc] + w;
            }
            for (int r = 0; r < Rows; r++)
                for (int c = 0; c < Cols; c++)
                {
                    Relax(r, c, -1, 0, Straight);
                    Relax(r, c, 0, -1, Straight);
                    Relax(r, c, -1, -1, Diagonal);
                    Relax(r, c, -1, 1, Diagonal);
                }
            for (int r = Rows - 1; r >= 0; r--)
                for (int c = Cols - 1; c >= 0; c--)
                {
                    Relax(r, c, 1, 0, Straight);
                    Relax(r, c, 0, 1, Straight);
                    Relax(r, c, 1, 1, Diagonal);
                    Relax(r, c, 1, -1, Diagonal);
                }
            return d;
        }

        // Nearest navigable cell, searching outwards in square rings; all-water cells are preferred
        // nearby, so a snapped point doesn't land on a coastal pixel.
        public bool TryNearestSea(GeoPoint p, out int col, out int row)
        {
            if (TryNearest(p, ClearSnapRings, clearOnly: true, out col, out row))
                return true;
            return TryNearest(p, (int)Math.Ceiling(MaxSnapDeg / CellDeg), clearOnly: false, out col, out row);
        }

        private bool TryNearest(GeoPoint p, int maxRing, bool clearOnly, out int col, out int row)
        {
            int c0 = ColOf(p.Lon), r0 = RowOf(p.Lat);
            for (int ring = 0; ring <= maxRing; ring++)
            {
                double best = double.MaxValue;
                col = row = -1;
                for (int dr = -ring; dr <= ring; dr++)
                {
                    for (int dc = -ring; dc <= ring; dc++)
                    {
                        int c = c0 + dc, r = r0 + dr;
                        if (Math.Max(Math.Abs(dr), Math.Abs(dc)) != ring || !IsSea(c, r) || (clearOnly && !_clear[r * Cols + c]))
                            continue;
                        double d = GeoPoint.DistanceNm(p, CellCenter(c, r));
                        if (d < best)
                        {
                            best = d;
                            col = c;
                            row = r;
                        }
                    }
                }
                if (col >= 0)
                    return true;
            }
            col = row = -1;
            return false;
        }

        // The point itself if it's on water, else a point on water in the nearest navigable cell (WaterPoint).
        public bool TrySnapToSea(GeoPoint p, out GeoPoint sea)
        {
            sea = p;
            if (IsSeaAt(p) && IsWater(p))
                return true;
            if (!TryNearestSea(p, out int col, out int row))
                return false;
            sea = WaterPoint(col, row);
            return true;
        }

        // (0.24.2: missions were given in the middle of land) Where a guess at a ship's place goes (an intelligence report's
        // area, a rough fix): the point if a ship could be there, else the nearest point at sea (TrySnapToSea), else the point.
        public GeoPoint AtSea(GeoPoint p) => IsNavigable(p) ? p : TrySnapToSea(p, out GeoPoint sea) ? sea : p;

        // Steps a dead reckoning takes, in nm.
        private const double ReckonStepNm = 2;

        // (0.24.2) A track run on from a fix (`nm` along `courseDeg`), stopped at the coast: a contact last seen heading for the
        // shore is believed off it, not inland (a group on course 325 off Chinhae was put 50 nm into Korea). From a fix at sea
        // (AtSea first), the last point of the run a ship could be at.
        public GeoPoint Reckon(GeoPoint from, double courseDeg, double nm)
        {
            GeoPoint at = AtSea(from);
            if (!IsNavigable(at))
                return GeoPoint.Offset(from, courseDeg, nm);
            for (double run = 0; run < nm;)
            {
                double step = Math.Min(ReckonStepNm, nm - run);
                GeoPoint next = GeoPoint.Offset(at, courseDeg, step);
                if (!IsNavigable(next))
                    break;
                at = next;
                run += step;
            }
            return at;
        }

        // Routes searched for (and refused), by their exact ends (0.22): convoys sail between the same
        // egress points and ports again and again, the AI works out its lanes and approaches between the same ports after
        // every load (the grid is kept for the session: CampaignSession.NavFor), and a route refused is refused again without
        // looking. The grid never changes, so neither does a route. Only what took a search, or was refused, is kept: a
        // straight leg in plain sight costs next to nothing to find again, and one-off ends (a moving group's) would only
        // push the searched routes out. Cleared when full.
        private const int CachedRoutes = 4096;
        private readonly Dictionary<(double, double, double, double), List<GeoPoint>> _routes = new Dictionary<(double, double, double, double), List<GeoPoint>>();

        // Sea route from one point to another (either may be a port on land); the result starts with
        // `from` and ends with `to`. Null if there is none. (The caller's own copy.)
        public List<GeoPoint> FindPath(GeoPoint from, GeoPoint to)
        {
            Routes++;
            var key = (from.Lat, from.Lon, to.Lat, to.Lon);
            lock (_routes)
            {
                if (_routes.TryGetValue(key, out List<GeoPoint> known))
                    return known == null ? null : new List<GeoPoint>(known);
            }
            List<GeoPoint> path = Route(from, to, out bool keep);
            if (keep)
            {
                lock (_routes)
                {
                    if (_routes.Count >= CachedRoutes)
                        _routes.Clear();
                    _routes[key] = path == null ? null : new List<GeoPoint>(path);
                }
            }
            return path;
        }

        // Whether a ship could sail from one point to the other at all: both ends, snapped as FindPath snaps them, in one sea
        // basin. No search (0.22: the AI's boxes keep only the points their group can reach; a group sent to a point in
        // another basin searched for its way every step).
        public bool SameSea(GeoPoint a, GeoPoint b)
        {
            if (!TryNearestSea(a, out int ac, out int ar) || !TryNearestSea(b, out int bc, out int br))
                return false;
            _basin ??= Basins();
            return _basin[ar * Cols + ac] == _basin[br * Cols + bc];
        }

        // A straight leg between two points on water, over water all the way (no route needed between them).
        public bool ClearWay(GeoPoint a, GeoPoint b) => IsWater(a) && IsWater(b) && SameSea(a, b) && LineOfSight(a, b);

        // (F11) A straight leg on the map (straight in latitude and longitude: the legs the routes are checked on and the map
        // draws) with water under both ends and every heightmap pixel between: the lanes' curves and joins are held to it (LaneNetwork).
        public bool OverWater(GeoPoint a, GeoPoint b) => IsWater(a) && IsWater(b) && LineOfSight(a, b);

        // (`keep`: a route that took a search, or none at all: worth keeping.)
        private List<GeoPoint> Route(GeoPoint from, GeoPoint to, out bool keep)
        {
            keep = true;
            if (!TryNearestSea(from, out int sc, out int sr) || !TryNearestSea(to, out int gc, out int gr))
                return null;
            _basin ??= Basins();
            if (_basin[sr * Cols + sc] != _basin[gr * Cols + gc])
                return null;
            // Both ends on water and in plain sight of each other: the straight leg, which is what the search and the pulling
            // tight would come to (the pulling's first try from `from` is `to`, and nothing is shorter), without the search
            // (0.22: most courses plotted again, an escort's, a follower's, an interception's at sea, are short and clear).
            if (IsWater(from) && IsWater(to) && LineOfSight(from, to))
            {
                keep = false;
                return new List<GeoPoint> { from, to };
            }
            List<int> cells = AStar(sr * Cols + sc, gr * Cols + gc);
            if (cells == null)
                return null;

            // The chain to pull tight runs from the real end points when they're on water, so the route
            // doesn't detour through the centres of the cells they happen to be in.
            bool fromWater = IsWater(from), toWater = IsWater(to);
            var chain = new List<GeoPoint>(cells.Count + 2);
            for (int i = 0; i < cells.Count; i++)
            {
                if ((i == 0 && fromWater) || (i == cells.Count - 1 && toWater))
                    continue;
                chain.Add(CellCenter(cells[i] % Cols, cells[i] / Cols));
            }
            if (fromWater)
                chain.Insert(0, from);
            if (toWater)
                chain.Add(to);
            if (chain.Count == 0)
                chain.Add(from);

            // Greedy string pulling depends on the end it starts from (leaving a port behind an island it
            // can dogleg); pull from both ends and keep the shorter.
            List<GeoPoint> forward = Smooth(chain);
            chain.Reverse();
            List<GeoPoint> backward = Smooth(chain);
            backward.Reverse();
            List<GeoPoint> pulled = LengthNm(backward) < LengthNm(forward) ? backward : forward;

            var path = new List<GeoPoint>();
            if (!fromWater)
                path.Add(from);
            path.AddRange(pulled);
            if (!toWater)
                path.Add(to);

            // Drop auto points hugging either end.
            for (int i = path.Count - 2; i >= 1; i--)
            {
                if (GeoPoint.DistanceNm(path[i], path[0]) < EndpointMarginNm || GeoPoint.DistanceNm(path[i], path[path.Count - 1]) < EndpointMarginNm)
                    path.RemoveAt(i);
            }
            return path;
        }

        public static double LengthNm(List<GeoPoint> path)
        {
            double total = 0;
            for (int i = 1; i < path.Count; i++)
                total += GeoPoint.DistanceNm(path[i - 1], path[i]);
            return total;
        }

        // Routes asked for (FindPath) and searches run (A*), counted for the tests and the perf harness (0.22).
        public int Routes, Searches;

        private static readonly int[] Dc = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] Dr = { 0, 0, 1, -1, 1, -1, 1, -1 };

        // The search's working arrays, made once for the grid and reused by every search (0.22: each search made and filled
        // 12 MB of them, and the game's garbage collector stalled the frame for it, the AI planning several at once).
        // _mark tells which search a cell's g and cameFrom belong to: 2 × the search's number while it is open, + 1 once
        // closed; anything older reads as never reached, so nothing is cleared between searches.
        private float[] _g;
        private int[] _cameFrom;
        private int[] _mark;
        private int _search;
        private readonly MinHeap _open = new MinHeap();
        private readonly object _searching = new object();

        // Each sea cell's basin (cells joined by sea, as the search moves: a diagonal step needs both cells beside it at
        // sea, so diagonals join nothing the four sides don't), worked out once: a search between two basins is known to
        // fail at once, without flooding the whole ocean first (0.22). 0 on land.
        private int[] _basin;

        public int BasinOf(GeoPoint p)
        {
            _basin ??= Basins();
            int c = ColOf(p.Lon), r = RowOf(p.Lat);
            return c < 0 || r < 0 || c >= Cols || r >= Rows ? 0 : _basin[r * Cols + c];
        }

        private int[] Basins()
        {
            var basin = new int[Cols * Rows];
            var queue = new Queue<int>();
            int next = 0;
            for (int seed = 0; seed < basin.Length; seed++)
            {
                if (!_sea[seed] || basin[seed] != 0)
                    continue;
                basin[seed] = ++next;
                queue.Enqueue(seed);
                while (queue.Count > 0)
                {
                    int cell = queue.Dequeue(), col = cell % Cols, row = cell / Cols;
                    for (int k = 0; k < 4; k++)
                    {
                        int nc = col + Dc[k], nr = row + Dr[k];
                        if (!IsSea(nc, nr) || basin[nr * Cols + nc] != 0)
                            continue;
                        basin[nr * Cols + nc] = next;
                        queue.Enqueue(nr * Cols + nc);
                    }
                }
            }
            return basin;
        }

        private List<int> AStar(int start, int goal)
        {
            _basin ??= Basins();
            if (_basin[start] != _basin[goal])
                return null;
            // (One search at a time: the arrays are the grid's.)
            lock (_searching)
            {
                Searches++;
                int n = Cols * Rows;
                if (_g == null)
                {
                    _g = new float[n];
                    _cameFrom = new int[n];
                    _mark = new int[n];
                }
                if (_search >= int.MaxValue / 2 - 1)
                {
                    Array.Clear(_mark, 0, n);
                    _search = 0;
                }
                _search++;
                int open = 2 * _search, closed = open + 1;
                float G(int cell) => _mark[cell] >= open ? _g[cell] : float.MaxValue;

                int goalCol = goal % Cols, goalRow = goal / Cols;
                _open.Clear();
                _g[start] = 0;
                _cameFrom[start] = -1;
                _mark[start] = open;
                _open.Push(start, Heuristic(start % Cols, start / Cols, goalCol, goalRow));

                while (_open.Count > 0)
                {
                    int current = _open.Pop();
                    if (current == goal)
                        return Reconstruct(_cameFrom, goal);
                    if (_mark[current] == closed)
                        continue;
                    _mark[current] = closed;

                    int col = current % Cols, row = current / Cols;
                    double cos = Math.Cos(CellCenter(col, row).Lat * Math.PI / 180);
                    for (int k = 0; k < 8; k++)
                    {
                        int nc = col + Dc[k], nr = row + Dr[k];
                        if (!IsSea(nc, nr))
                            continue;
                        // Diagonal steps must not clip a land corner.
                        if (k >= 4 && (!IsSea(col + Dc[k], row) || !IsSea(col, row + Dr[k])))
                            continue;
                        int next = nr * Cols + nc;
                        if (_mark[next] == closed)
                            continue;
                        double dx = Dc[k] * cos, dy = Dr[k];
                        float step = (float)(Math.Sqrt(dx * dx + dy * dy) * CellDeg * 60);
                        float cost = _g[current] + (_clear[next] ? step : step * MixedCellCost);
                        if (cost < G(next))
                        {
                            _g[next] = cost;
                            _cameFrom[next] = current;
                            _mark[next] = open;
                            _open.Push(next, cost + Heuristic(nc, nr, goalCol, goalRow));
                        }
                    }
                }
                return null;
            }
        }

        // The great-circle distance to the goal, weighted by HeuristicShare. The flat bound at the theatre's
        // highest latitude this replaced made the search flood half an ocean near the equator (0.75 s from Pearl
        // Harbor round Australia to Stirling).
        private float Heuristic(int col, int row, int goalCol, int goalRow) =>
            (float)(GeoPoint.DistanceNm(CellCenter(col, row), CellCenter(goalCol, goalRow)) * HeuristicShare);

        // Weighted A*: 20 % over the great circle, since grid paths (8 directions) run up to 8 % longer than it and
        // an exact bound still searched a wide band. Routes are then pulled tight anyway: over every naval base
        // pair they came out 0.1 % longer on average (5.6 % at worst, on a short one); the longest takes 0.15 s.
        private const double HeuristicShare = 1.2;

        private static List<int> Reconstruct(int[] cameFrom, int goal)
        {
            var cells = new List<int>();
            for (int c = goal; c >= 0; c = cameFrom[c])
                cells.Add(c);
            cells.Reverse();
            return cells;
        }

        // String pulling: from each kept point, jump to the farthest point still in plain sight over water.
        private List<GeoPoint> Smooth(List<GeoPoint> points) => Smooth(points, _inSight ??= LineOfSight);

        // (0.23) The same with what counts as in sight given (SeaWays: deep water all the way, DeepLine).
        public static List<GeoPoint> Smooth(List<GeoPoint> points, Func<GeoPoint, GeoPoint, bool> inSight)
        {
            if (points.Count <= 2)
                return new List<GeoPoint>(points);
            var result = new List<GeoPoint> { points[0] };
            int i = 0;
            while (i < points.Count - 1)
            {
                int j = points.Count - 1;
                while (j > i + 1 && !inSight(points[i], points[j]))
                    j--;
                result.Add(points[j]);
                i = j;
            }
            return result;
        }

        private Func<GeoPoint, GeoPoint, bool> _inSight;
        private Func<GeoPoint, bool> _land;

        // (0.23, SeaWays) Deep water all the way: both ends and every heightmap pixel the leg touches open water at `minDepthM`
        // (IsOpenWater: the pixel and its eight neighbours that deep, so the leg keeps a pixel, some 3 nm, off anything shallower).
        public bool DeepLine(GeoPoint a, GeoPoint b, int minDepthM = OpenWaterDepthM) =>
            IsOpenWater(a, minDepthM) && IsOpenWater(b, minDepthM) && LineOfSight(a, b, centre => !IsOpenWater(centre, minDepthM));

        // Clear water all the way: every heightmap pixel the segment touches is below sea level. The pixels are
        // walked one by one, not sampled, so a leg can't clip the corner of a land pixel between samples. Route
        // points are cell centres, which sit on pixel corners, so legs often run exactly through corners or along
        // edges: the pixels on both sides count then. The pixels at the leg's two ends don't (a port, or a cell
        // centre).
        private bool LineOfSight(GeoPoint a, GeoPoint b) => LineOfSight(a, b, _land ??= c => _heightmap.At(c.Lat, c.Lon) >= 0);

        // (0.23) The same walk with what blocks a pixel given, from its centre (DeepLine: too shallow).
        public bool LineOfSight(GeoPoint a, GeoPoint b, Func<GeoPoint, bool> blocked)
        {
            const double pixel = Heightmap.PixelDeg, tie = 1e-9;
            double x0 = a.Lon / pixel, y0 = a.Lat / pixel, x1 = b.Lon / pixel, y1 = b.Lat / pixel;
            int x = (int)Math.Floor(x0), y = (int)Math.Floor(y0), xEnd = (int)Math.Floor(x1), yEnd = (int)Math.Floor(y1);
            int stepX = Math.Sign(x1 - x0), stepY = Math.Sign(y1 - y0);
            double dx = Math.Abs(x1 - x0), dy = Math.Abs(y1 - y0);
            // Where along the segment (0..1) it next crosses a pixel's vertical and horizontal edge.
            double nextX = stepX == 0 ? double.MaxValue : (stepX > 0 ? x + 1 - x0 : x0 - x) / dx;
            double nextY = stepY == 0 ? double.MaxValue : (stepY > 0 ? y + 1 - y0 : y0 - y) / dy;
            double alongX = stepX == 0 ? double.MaxValue : 1 / dx, alongY = stepY == 0 ? double.MaxValue : 1 / dy;
            // Along a pixel edge (a row or column boundary), the pixels on both sides of it are touched: rows
            // edgeRow - 1 and edgeRow (columns likewise), whichever side rounding put the leg on.
            bool onRow = stepY == 0 && Math.Abs(y0 - Math.Round(y0)) < tie, onColumn = stepX == 0 && Math.Abs(x0 - Math.Round(x0)) < tie;
            int edgeRow = (int)Math.Round(y0), edgeColumn = (int)Math.Round(x0);
            bool Land(int px, int py) => blocked(new GeoPoint((py + 0.5) * pixel, (px + 0.5) * pixel));
            bool Blocked(int px, int py) =>
                (px != xEnd || py != yEnd)
                && (onRow ? Land(px, edgeRow - 1) || Land(px, edgeRow)
                    : onColumn ? Land(edgeColumn - 1, py) || Land(edgeColumn, py)
                    : Land(px, py));

            int left = Math.Abs(xEnd - x) + Math.Abs(yEnd - y);
            while ((x != xEnd || y != yEnd) && left-- > 0)
            {
                if (x != xEnd && y != yEnd && Math.Abs(nextX - nextY) < tie)
                {
                    // Exactly through a pixel corner: inside the leg, the two pixels beside it are touched too.
                    if (nextX > tie && nextX < 1 - tie && (Blocked(x + stepX, y) || Blocked(x, y + stepY)))
                        return false;
                    x += stepX;
                    y += stepY;
                    nextX += alongX;
                    nextY += alongY;
                    left--;
                }
                // Once one axis has reached the end pixel, only the other steps (no drift past it on rounding).
                else if (y == yEnd || (x != xEnd && nextX < nextY))
                {
                    x += stepX;
                    nextX += alongX;
                }
                else
                {
                    y += stepY;
                    nextY += alongY;
                }
                if (Blocked(x, y))
                    return false;
            }
            return true;
        }

        // Binary min-heap of (priority, cell). Stale entries are skipped by the closed check. (SeaWays' search too.)
        internal sealed class MinHeap
        {
            private readonly List<(float Priority, int Cell)> _items = new List<(float, int)>();

            public int Count => _items.Count;

            public void Clear() => _items.Clear();

            public void Push(int cell, float priority)
            {
                _items.Add((priority, cell));
                int i = _items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (_items[parent].Priority <= _items[i].Priority)
                        break;
                    (_items[parent], _items[i]) = (_items[i], _items[parent]);
                    i = parent;
                }
            }

            public int Pop()
            {
                int top = _items[0].Cell;
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1, r = l + 1, smallest = i;
                    if (l < _items.Count && _items[l].Priority < _items[smallest].Priority)
                        smallest = l;
                    if (r < _items.Count && _items[r].Priority < _items[smallest].Priority)
                        smallest = r;
                    if (smallest == i)
                        break;
                    (_items[smallest], _items[i]) = (_items[i], _items[smallest]);
                    i = smallest;
                }
                return top;
            }
        }
    }
}
