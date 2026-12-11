using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C2) Contour lines on a grid by marching squares: the overlay's isobars (the model's pressure) and the effect zones' edges (a 0/1
    // field at 0.5). Values row-major (rows from the grid's south edge, columns from its west edge), NaN cells left out. The lines come back
    // joined (each a polyline through the cells it crosses, closed when it comes round to its start), in grid coordinates (fractional rows and
    // columns), so the caller places them (WeatherFrame: on the grid's latitudes and longitudes).
    internal static class Contours
    {
        public sealed class Line
        {
            public readonly List<(double Row, double Col)> Points = new List<(double, double)>();
            public bool Closed;
        }

        public static List<Line> Trace(double[] v, int rows, int cols, double level)
        {
            // Each cell's crossing edges joined by a segment (two at a saddle, decided by the cell's mean). An edge's id: 2 (r cols + c) for
            // the edge east from (r, c), + 1 for the edge north from it; its point is worked out once, the same from either cell.
            var segments = new List<(int A, int B)>();
            var points = new Dictionary<int, (double, double)>();
            var byEdge = new Dictionary<int, List<int>>();

            int H(int r, int c) => (r * cols + c) * 2;
            int V(int r, int c) => (r * cols + c) * 2 + 1;

            void Point(int edge, int r0, int c0, int r1, int c1)
            {
                if (points.ContainsKey(edge))
                    return;
                double a = v[r0 * cols + c0], b = v[r1 * cols + c1];
                double t = Math.Abs(b - a) < 1e-12 ? 0.5 : (level - a) / (b - a);
                t = Math.Max(0, Math.Min(1, t));
                points[edge] = (r0 + (r1 - r0) * t, c0 + (c1 - c0) * t);
            }

            void Segment(int a, int b)
            {
                int index = segments.Count;
                segments.Add((a, b));
                foreach (int e in new[] { a, b })
                {
                    if (!byEdge.TryGetValue(e, out List<int> list))
                        byEdge[e] = list = new List<int>(2);
                    list.Add(index);
                }
            }

            for (int r = 0; r + 1 < rows; r++)
            {
                for (int c = 0; c + 1 < cols; c++)
                {
                    double v00 = v[r * cols + c], v01 = v[r * cols + c + 1], v11 = v[(r + 1) * cols + c + 1], v10 = v[(r + 1) * cols + c];
                    if (double.IsNaN(v00) || double.IsNaN(v01) || double.IsNaN(v11) || double.IsNaN(v10))
                        continue;
                    int index = (v00 >= level ? 1 : 0) | (v01 >= level ? 2 : 0) | (v11 >= level ? 4 : 0) | (v10 >= level ? 8 : 0);
                    if (index == 0 || index == 15)
                        continue;
                    // The cell's edges: south (e0), east (e1), north (e2), west (e3).
                    int e0 = H(r, c), e1 = V(r, c + 1), e2 = H(r + 1, c), e3 = V(r, c);
                    bool x0 = (index & 1) != 0 != ((index & 2) != 0), x1 = (index & 2) != 0 != ((index & 4) != 0);
                    bool x2 = (index & 4) != 0 != ((index & 8) != 0), x3 = (index & 8) != 0 != ((index & 1) != 0);
                    if (x0)
                        Point(e0, r, c, r, c + 1);
                    if (x1)
                        Point(e1, r, c + 1, r + 1, c + 1);
                    if (x2)
                        Point(e2, r + 1, c, r + 1, c + 1);
                    if (x3)
                        Point(e3, r, c, r + 1, c);
                    if (index == 5 || index == 10)
                    {
                        bool centreHigh = (v00 + v01 + v11 + v10) / 4 >= level;
                        // (5: SW and NE high; 10: SE and NW high.) The corners on the centre's side stay joined across the cell.
                        if (index == 5 == centreHigh)
                        {
                            Segment(e0, e1);
                            Segment(e2, e3);
                        }
                        else
                        {
                            Segment(e3, e0);
                            Segment(e1, e2);
                        }
                        continue;
                    }
                    var crossed = new List<int>(2);
                    if (x0)
                        crossed.Add(e0);
                    if (x1)
                        crossed.Add(e1);
                    if (x2)
                        crossed.Add(e2);
                    if (x3)
                        crossed.Add(e3);
                    if (crossed.Count == 2)
                        Segment(crossed[0], crossed[1]);
                }
            }

            // Segments joined into lines through their shared edges: forward from a segment's second edge, then back from its first.
            var used = new bool[segments.Count];
            var lines = new List<Line>();
            int Next(int edge, int from)
            {
                if (!byEdge.TryGetValue(edge, out List<int> list))
                    return -1;
                foreach (int s in list)
                    if (s != from && !used[s])
                        return s;
                return -1;
            }
            for (int s0 = 0; s0 < segments.Count; s0++)
            {
                if (used[s0])
                    continue;
                used[s0] = true;
                var edges = new LinkedList<int>();
                edges.AddLast(segments[s0].A);
                edges.AddLast(segments[s0].B);
                int seg = s0, edge = segments[s0].B;
                bool closed = false;
                while (true)
                {
                    int next = Next(edge, seg);
                    if (next < 0)
                        break;
                    used[next] = true;
                    edge = segments[next].A == edge ? segments[next].B : segments[next].A;
                    seg = next;
                    if (edge == edges.First.Value)
                    {
                        closed = true;
                        break;
                    }
                    edges.AddLast(edge);
                }
                if (!closed)
                {
                    seg = s0;
                    edge = segments[s0].A;
                    while (true)
                    {
                        int next = Next(edge, seg);
                        if (next < 0)
                            break;
                        used[next] = true;
                        edge = segments[next].A == edge ? segments[next].B : segments[next].A;
                        seg = next;
                        edges.AddFirst(edge);
                    }
                }
                var line = new Line { Closed = closed };
                foreach (int e in edges)
                    line.Points.Add(points[e]);
                lines.Add(line);
            }
            return lines;
        }

        // (C2) A line with fewer points (Douglas-Peucker): every point dropped lies within `tolerance` degrees (on
        // the flat lat/lon map) of the line kept; the ends kept. The map's MapPolylines are re-projected on each pan and zoom.
        public static List<GeoPoint> Simplify(List<GeoPoint> points, double tolerance)
        {
            if (points.Count < 3 || tolerance <= 0)
                return points;
            var keep = new bool[points.Count];
            keep[0] = keep[points.Count - 1] = true;
            var spans = new Stack<(int, int)>();
            spans.Push((0, points.Count - 1));
            while (spans.Count > 0)
            {
                var (a, b) = spans.Pop();
                if (b - a < 2)
                    continue;
                GeoPoint p = points[a], q = points[b];
                double dx = q.Lon - p.Lon, dy = q.Lat - p.Lat, len2 = dx * dx + dy * dy;
                int worst = -1;
                double far = tolerance;
                for (int i = a + 1; i < b; i++)
                {
                    double ex = points[i].Lon - p.Lon, ey = points[i].Lat - p.Lat, d;
                    if (len2 < 1e-12)
                        d = Math.Sqrt(ex * ex + ey * ey);
                    else
                    {
                        double t = Math.Max(0, Math.Min(1, (ex * dx + ey * dy) / len2));
                        double fx = ex - t * dx, fy = ey - t * dy;
                        d = Math.Sqrt(fx * fx + fy * fy);
                    }
                    if (d > far)
                    {
                        far = d;
                        worst = i;
                    }
                }
                if (worst < 0)
                    continue;
                keep[worst] = true;
                spans.Push((a, worst));
                spans.Push((worst, b));
            }
            var kept = new List<GeoPoint>();
            for (int i = 0; i < points.Count; i++)
                if (keep[i])
                    kept.Add(points[i]);
            return kept;
        }

        // A line's length on the flat lat/lon map (degrees).
        public static double LengthDeg(IReadOnlyList<GeoPoint> points)
        {
            double sum = 0;
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].Lon - points[i - 1].Lon, dy = points[i].Lat - points[i - 1].Lat;
                sum += Math.Sqrt(dx * dx + dy * dy);
            }
            return sum;
        }

        // The levels every `interval` within a field's range: 1000, 1004, 1008 ... hPa.
        public static List<double> Levels(double min, double max, double interval)
        {
            var levels = new List<double>();
            if (double.IsNaN(min) || double.IsNaN(max) || interval <= 0)
                return levels;
            for (double l = Math.Ceiling(min / interval) * interval; l <= max; l += interval)
                levels.Add(l);
            return levels;
        }

        // A box blur (3 × 3, NaN left out) `passes` times: isobars drawn from a field without its smallest ripples.
        public static double[] Smooth(double[] v, int rows, int cols, int passes)
        {
            double[] a = (double[])v.Clone(), b = new double[v.Length];
            for (int p = 0; p < passes; p++)
            {
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        double sum = 0;
                        int n = 0;
                        for (int dr = -1; dr <= 1; dr++)
                        {
                            int rr = r + dr;
                            if (rr < 0 || rr >= rows)
                                continue;
                            for (int dc = -1; dc <= 1; dc++)
                            {
                                int cc = c + dc;
                                if (cc < 0 || cc >= cols)
                                    continue;
                                double x = a[rr * cols + cc];
                                if (double.IsNaN(x))
                                    continue;
                                sum += x;
                                n++;
                            }
                        }
                        b[r * cols + c] = double.IsNaN(a[r * cols + c]) || n == 0 ? double.NaN : sum / n;
                    }
                }
                (a, b) = (b, a);
            }
            return a;
        }

        // Highs and lows (Windy's H and L): the grid points that are the highest (lowest) within `radius` cells, by at least `prominence`
        // over (under) that square's mean. (C2: looking only at every `stride`-th point found about one centre in
        // sixteen, those lying on the lattice.) From every `stride`-th point the field is climbed (and descended) to the local extreme it
        // leads to, neighbour by neighbour; each extreme reached is tested once (the square round it), so an off-lattice centre is found.
        public static List<(int Row, int Col, bool High)> Extrema(double[] v, int rows, int cols, int radius, int stride, double prominence)
        {
            var found = new List<(int, int, bool)>();
            var tried = new HashSet<long>();
            stride = Math.Max(1, stride);
            for (int r = 0; r < rows; r += stride)
            {
                for (int c = 0; c < cols; c += stride)
                {
                    if (double.IsNaN(v[r * cols + c]))
                        continue;
                    foreach (bool high in new[] { true, false })
                    {
                        var (er, ec) = Climb(v, rows, cols, r, c, high);
                        if (!tried.Add(((long)(er * cols + ec) << 1) | (high ? 1L : 0L)))
                            continue;
                        if (er < radius || er >= rows - radius || ec < radius || ec >= cols - radius)
                            continue;
                        if (IsExtreme(v, cols, er, ec, radius, high, prominence))
                            found.Add((er, ec, high));
                    }
                }
            }
            return found;
        }

        // Steepest ascent (descent) over the eight neighbours from (r, c) to the point no neighbour beats.
        private static (int Row, int Col) Climb(double[] v, int rows, int cols, int r, int c, bool up)
        {
            for (int guard = rows * cols; guard > 0; guard--)
            {
                int br = r, bc = c;
                double best = v[r * cols + c];
                for (int dr = -1; dr <= 1; dr++)
                {
                    int rr = r + dr;
                    if (rr < 0 || rr >= rows)
                        continue;
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        int cc = c + dc;
                        if (cc < 0 || cc >= cols || dr == 0 && dc == 0)
                            continue;
                        double y = v[rr * cols + cc];
                        if (double.IsNaN(y))
                            continue;
                        if (up ? y > best : y < best)
                        {
                            best = y;
                            br = rr;
                            bc = cc;
                        }
                    }
                }
                if (br == r && bc == c)
                    break;
                r = br;
                c = bc;
            }
            return (r, c);
        }

        // The highest (lowest) of the square of `radius` cells round it, by `prominence` over (under) the square's mean.
        private static bool IsExtreme(double[] v, int cols, int r, int c, int radius, bool high, double prominence)
        {
            double x = v[r * cols + c], sum = 0;
            int n = 0;
            for (int rr = r - radius; rr <= r + radius; rr++)
            {
                for (int cc = c - radius; cc <= c + radius; cc++)
                {
                    double y = v[rr * cols + cc];
                    if (double.IsNaN(y))
                        continue;
                    if (high ? y > x : y < x)
                        return false;
                    sum += y;
                    n++;
                }
            }
            return n > 0 && (high ? x - sum / n : sum / n - x) >= prominence;
        }
    }

    // A rain or fog symbol of the overlay ("show on map: rain/fog symbols").
    internal enum WeatherSymbol
    {
        Rain,
        HeavyRain,
        Thunder,
        Snow,
        Fog,
    }

    // (Rework C2) One moment's overlay, worked out off the main thread (WeatherFrame.Build: the model is thread-safe, the result read-only once
    // built): the model's grid there and then, the colour image of the chosen layer over the theatre (RGBA, straight alpha for the globe's
    // drape, row 0 the south edge as Unity's textures; bilinear between the grid's points, a lat/lon box), the zones'
    // hatching laid over it, the isobars and highs and lows (the pressure, smoothed), the zones' edges, the rain and fog symbols on two
    // lattices (coarse and fine, the map picks by zoom), and the tracked storms at that moment.
    internal sealed class WeatherFrame
    {
        public const double IsobarHpa = 4;
        // (C2) Lines simplified to this (degrees: Douglas-Peucker), and highs and lows this near a tracked storm left
        // out (the storm's own symbol says it: no second L).
        public const double SimplifyDeg = 0.15, CentreStormNm = 150;
        private static readonly Rgba Dark = new Rgba(12, 16, 22);
        // The symbols' lattices (degrees): the coarse one zoomed out, the fine one (every other point added) zoomed in.
        public const double SymbolCoarseDeg = 4, SymbolFineDeg = 2;

        public sealed class Request
        {
            public WeatherModel Model;
            public GeoBounds Area;
            public double StepDeg = 0.5, CellDeg = 0.25;
            public DateTime Utc;
            public WeatherLayer Layer;
            public bool Zones;
            // The water at each pixel of the image (Width × Height, row 0 south), or null: everything sea.
            public bool[] Water;
            public int Width, Height;
            // A buffer of Width × Height × 4 bytes to draw the image into (the last frame's, once uploaded: no 0.8 MB a frame for the
            // collector), or null: a new one.
            public byte[] Pixels;
            // ((Globe map, package 4) No image at all (the globe with its weather drape switched off): the rest of the frame only.)
            public bool NoImage;
        }

        public sealed class Isobar
        {
            public double Hpa;
            public List<GeoPoint> Points;
            public bool Closed;
        }

        public WeatherLayer Layer;
        public bool Zones;
        public bool NoImage;
        public DateTime Utc;
        public WeatherGrid Grid;
        public int Width, Height;
        public double South, West, CellDeg;
        public byte[] Pixels;
        public readonly List<Isobar> Isobars = new List<Isobar>();
        public readonly List<(GeoPoint Point, bool High, double Hpa)> Centres = new List<(GeoPoint, bool, double)>();
        public readonly List<List<GeoPoint>> DecksEdges = new List<List<GeoPoint>>(), PatrolEdges = new List<List<GeoPoint>>(), FogEdges = new List<List<GeoPoint>>();
        public readonly List<(GeoPoint Point, WeatherSymbol Symbol, bool Coarse)> Symbols = new List<(GeoPoint, WeatherSymbol, bool)>();
        public IReadOnlyList<StormReport> Storms;
        // What it cost (ms): the model's grid, the image, the isobars and zones' edges, all of it (the log and the tests).
        public double GridMs, ImageMs, LinesMs, BuildMs;

        // The image's size over an area at `cellDeg` a pixel (as FogLayer: whole pixels, the box ending a little past the area).
        public static (int Width, int Height) SizeOf(GeoBounds area, double cellDeg) =>
            ((int)Math.Ceiling((area.lonMax - area.lonMin) / cellDeg), (int)Math.Ceiling((area.latMax - area.latMin) / cellDeg));

        // The water mask for an image (FogLayer's way: the terrain at each pixel's centre).
        public static bool[] WaterOf(GeoBounds area, double cellDeg, Func<GeoPoint, bool> isWater)
        {
            var (w, h) = SizeOf(area, cellDeg);
            var water = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                double lat = area.latMin + (y + 0.5) * cellDeg;
                for (int x = 0; x < w; x++)
                    water[y * w + x] = isWater(new GeoPoint(lat, area.lonMin + (x + 0.5) * cellDeg));
            }
            return water;
        }

        public static WeatherFrame Build(Request q)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            WeatherGrid grid = q.Model.Grid(q.Area, q.StepDeg, q.Utc);
            double gridMs = clock.Elapsed.TotalMilliseconds;
            var frame = new WeatherFrame
            {
                Layer = q.Layer, Zones = q.Zones, NoImage = q.NoImage, Utc = q.Utc, Grid = grid, Width = q.Width, Height = q.Height,
                South = q.Area.latMin, West = q.Area.lonMin, CellDeg = q.CellDeg,
            };
            int rows = grid.Rows, cols = grid.Cols, n = rows * cols;

            // The layer's colours at the grid's points (premultiplied, for filtering), and the zones as 0/1 fields.
            WeatherScale scale = WeatherRamps.Of(q.Layer);
            var pm = new float[n * 4];
            var decks = new double[n];
            var patrol = new double[n];
            var fog = new double[n];
            var pressure = new double[n];
            for (int i = 0; i < n; i++)
            {
                ref WeatherSample s = ref grid.Samples[i];
                Rgba c = WeatherRamps.ColourOf(q.Layer, s);
                float a = (float)(c.A / 255.0 * scale.Opacity);
                pm[i * 4] = c.R / 255f * a;
                pm[i * 4 + 1] = c.G / 255f * a;
                pm[i * 4 + 2] = c.B / 255f * a;
                pm[i * 4 + 3] = a;
                decks[i] = WeatherZones.DecksClosed(s) ? 1 : 0;
                // (Patrol craft in port wherever the sea state is 7+, decks closed or not: its edge round the whole of it, the decks' drawn
                // inside it, last.)
                patrol[i] = WeatherZones.PatrolInPort(s) ? 1 : 0;
                fog[i] = WeatherZones.FogCutsSearch(s) ? 1 : 0;
                pressure[i] = s.PressureHpa;
            }

            frame.GridMs = gridMs;
            frame.Pixels = q.NoImage ? q.Pixels : Image(q, grid, pm, decks, patrol, fog);
            frame.ImageMs = clock.Elapsed.TotalMilliseconds - gridMs;
            // (The isobars and the three zones' edges side by side: each fills its own list.)
            System.Threading.Tasks.Parallel.Invoke(
                () => Trace(frame, grid, pressure),
                () => { if (q.Zones) Edges(frame.DecksEdges, grid, decks); },
                () => { if (q.Zones) Edges(frame.PatrolEdges, grid, patrol); },
                () => { if (q.Zones) Edges(frame.FogEdges, grid, fog); });
            frame.LinesMs = clock.Elapsed.TotalMilliseconds - gridMs - frame.ImageMs;
            Lattice(frame, grid);
            // (Where the storms are at the moment shown, no forecast: a storm's track and forecast are always drawn from now's, to +72 h
            // at most; on a forecast moment its symbol sits on that track, and one born by then shows too.)
            frame.Storms = q.Model.Storms(q.Utc, 0);
            frame.Centres.RemoveAll(c => frame.Storms.Any(s => GeoPoint.DistanceNm(s.Now.Point, c.Point) < CentreStormNm));
            frame.BuildMs = clock.Elapsed.TotalMilliseconds;
            return frame;
        }

        // The image: each pixel bilinear between the four grid points round it; over land (Water false) the sea state shows nothing and the
        // other layers are fainter (the coast stays readable); the zones hatched over the sea (decks closed red stripes one way, patrol
        // craft amber the other, fog white dots).
        private static byte[] Image(Request q, WeatherGrid grid, float[] pm, double[] decks, double[] patrol, double[] fog)
        {
            int w = q.Width, h = q.Height, rows = grid.Rows, cols = grid.Cols;
            byte[] pixels = q.Pixels != null && q.Pixels.Length == w * h * 4 ? q.Pixels : new byte[w * h * 4];
            Rgba dc = WeatherZones.DecksColour, pc = WeatherZones.PatrolColour, fc = WeatherZones.FogColour;
            bool seaOnly = q.Layer == WeatherLayer.SeaState;
            System.Threading.Tasks.Parallel.For(0, h, y =>
            {
                double gr = (q.Area.latMin + (y + 0.5) * q.CellDeg - grid.LatMin) / grid.StepDeg;
                int r0 = Math.Max(0, Math.Min(rows - 2, (int)Math.Floor(gr)));
                double fr = Math.Max(0, Math.Min(1, gr - r0));
                for (int x = 0; x < w; x++)
                {
                    double gc = (q.Area.lonMin + (x + 0.5) * q.CellDeg - grid.LonMin) / grid.StepDeg;
                    int c0 = Math.Max(0, Math.Min(cols - 2, (int)Math.Floor(gc)));
                    double fcol = Math.Max(0, Math.Min(1, gc - c0));
                    int i00 = r0 * cols + c0, i01 = i00 + 1, i10 = i00 + cols, i11 = i10 + 1;
                    double w00 = (1 - fr) * (1 - fcol), w01 = (1 - fr) * fcol, w10 = fr * (1 - fcol), w11 = fr * fcol;
                    bool water = q.Water == null || q.Water[y * w + x];
                    double land = water ? 1 : seaOnly ? 0 : 0.6;
                    // ((Globe map, package 4) Straight pixels for the globe: the colour from the weather unmasked by the land (only
                    // the alpha written takes the land's share, below), so the land's clear pixels carry the weather's colour, not black, and the
                    // drape's bilinear filtering draws no dark rim along the coasts.)
                    double r = pm[i00 * 4] * w00 + pm[i01 * 4] * w01 + pm[i10 * 4] * w10 + pm[i11 * 4] * w11;
                    double g = pm[i00 * 4 + 1] * w00 + pm[i01 * 4 + 1] * w01 + pm[i10 * 4 + 1] * w10 + pm[i11 * 4 + 1] * w11;
                    double b = pm[i00 * 4 + 2] * w00 + pm[i01 * 4 + 2] * w01 + pm[i10 * 4 + 2] * w10 + pm[i11 * 4 + 2] * w11;
                    double a = pm[i00 * 4 + 3] * w00 + pm[i01 * 4 + 3] * w01 + pm[i10 * 4 + 3] * w10 + pm[i11 * 4 + 3] * w11;
                    if (q.Zones && water)
                    {
                        double Z(double[] f) => f[i00] * w00 + f[i01] * w01 + f[i10] * w10 + f[i11] * w11;
                        // (C2: red and amber stripes alone vanished in the wind layer's own reds and oranges.) Each
                        // stripe in the zone's colour with a dark one beside it, every 6 pixels; the fog's white dots each with a dark one
                        // beside it. A zone inside another takes the stronger's pattern alone (decks closed over patrol craft in port).
                        Rgba zone = default;
                        double za = 0;
                        int across = (x + y) % 6, back = ((x - y) % 6 + 6) % 6;
                        if (Z(decks) >= 0.5)
                        {
                            if (across < 2)
                                (zone, za) = (dc, 0.8);
                            else if (across == 2)
                                (zone, za) = (Dark, 0.6);
                        }
                        else if (Z(patrol) >= 0.5)
                        {
                            if (back < 2)
                                (zone, za) = (pc, 0.7);
                            else if (back == 2)
                                (zone, za) = (Dark, 0.55);
                        }
                        else if (Z(fog) >= 0.5 && y % 4 == 0 && x % 4 < 2)
                        {
                            (zone, za) = x % 4 == 0 ? (fc, 0.8) : (Dark, 0.5);
                        }
                        if (za > 0)
                        {
                            r = zone.R / 255.0 * za + r * (1 - za);
                            g = zone.G / 255.0 * za + g * (1 - za);
                            b = zone.B / 255.0 * za + b * (1 - za);
                            a = za + a * (1 - za);
                        }
                    }
                    Pixel(pixels, (y * w + x) * 4, r, g, b, a);
                    // (The land's share on the alpha alone; the zones are only over water.)
                    if (land < 1)
                        pixels[(y * w + x) * 4 + 3] = (byte)Math.Round(Math.Min(1, a * land) * 255);
                }
            });
            return pixels;
        }

        // ((Globe map, package 4) One pixel written straight (the globe's drape) from the premultiplied doubles: the colour divided
        // by the alpha BEFORE rounding (un-premultiplying the bytes afterwards would keep only a few levels of colour at a low alpha: 11 at
        // alpha 10); nothing seen (alpha 0) black. Tested in WeatherOverlayTests.)
        public static void Pixel(byte[] pixels, int p, double r, double g, double b, double a)
        {
            double k = a > 0 ? 1 / a : 0;
            (r, g, b) = (r * k, g * k, b * k);
            pixels[p] = (byte)Math.Round(Math.Min(1, r) * 255);
            pixels[p + 1] = (byte)Math.Round(Math.Min(1, g) * 255);
            pixels[p + 2] = (byte)Math.Round(Math.Min(1, b) * 255);
            pixels[p + 3] = (byte)Math.Round(Math.Min(1, a) * 255);
        }

        private static GeoPoint At(WeatherGrid grid, double row, double col) => new GeoPoint(grid.LatMin + row * grid.StepDeg, grid.LonMin + col * grid.StepDeg);

        // The isobars every IsobarHpa (from the pressure smoothed twice), and the highs and lows (within 4 degrees, 2 hPa over the mean).
        private static void Trace(WeatherFrame frame, WeatherGrid grid, double[] pressure)
        {
            double[] smooth = Contours.Smooth(pressure, grid.Rows, grid.Cols, 2);
            double min = smooth.Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Min(), max = smooth.Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Max();
            // (The levels side by side, kept in order.)
            List<double> levels = Contours.Levels(min, max, IsobarHpa);
            var byLevel = new List<Isobar>[levels.Count];
            System.Threading.Tasks.Parallel.For(0, levels.Count, k =>
            {
                byLevel[k] = new List<Isobar>();
                foreach (Contours.Line line in Contours.Trace(smooth, grid.Rows, grid.Cols, levels[k]))
                {
                    // (Specks of a few cells say nothing.)
                    if (line.Points.Count < 6)
                        continue;
                    byLevel[k].Add(new Isobar { Hpa = levels[k], Closed = line.Closed, Points = Contours.Simplify(line.Points.Select(p => At(grid, p.Row, p.Col)).ToList(), SimplifyDeg) });
                }
            });
            foreach (List<Isobar> list in byLevel)
                frame.Isobars.AddRange(list);
            int radius = Math.Max(2, (int)Math.Round(4 / grid.StepDeg));
            foreach (var (r, c, high) in Contours.Extrema(smooth, grid.Rows, grid.Cols, radius, Math.Max(1, radius / 2), 2))
                frame.Centres.Add((At(grid, r, c), high, Math.Round(smooth[r * grid.Cols + c])));
        }

        private static void Edges(List<List<GeoPoint>> into, WeatherGrid grid, double[] field)
        {
            foreach (Contours.Line line in Contours.Trace(field, grid.Rows, grid.Cols, 0.5))
            {
                var points = line.Points.Select(p => At(grid, p.Row, p.Col)).ToList();
                if (line.Closed && points.Count > 0)
                    points.Add(points[0]);
                points = Contours.Simplify(points, SimplifyDeg);
                if (points.Count >= 3)
                    into.Add(points);
            }
        }

        // The rain and fog symbols: at each lattice point (SymbolFineDeg apart, every other one in each direction also on the coarse
        // lattice) the grid point there, its worst weather first (thunder, snow, heavy rain, rain, fog), none where it is dry and clear.
        private static void Lattice(WeatherFrame frame, WeatherGrid grid)
        {
            int every = Math.Max(1, (int)Math.Round(SymbolFineDeg / grid.StepDeg));
            for (int r = every / 2, ri = 0; r < grid.Rows; r += every, ri++)
            {
                for (int c = every / 2, ci = 0; c < grid.Cols; c += every, ci++)
                {
                    WeatherSample s = grid.At(r, c);
                    WeatherSymbol? symbol = SymbolOf(s);
                    if (symbol == null)
                        continue;
                    frame.Symbols.Add((At(grid, r, c), symbol.Value, ri % 2 == 0 && ci % 2 == 0));
                }
            }
        }

        public static WeatherSymbol? SymbolOf(in WeatherSample s) =>
            s.Thunderstorm ? WeatherSymbol.Thunder : s.Snow ? WeatherSymbol.Snow : s.Rain && s.HeavyRain ? WeatherSymbol.HeavyRain
            : s.Rain ? WeatherSymbol.Rain : s.Fog ? WeatherSymbol.Fog : (WeatherSymbol?)null;

        // The wind at a point (kn east and north), bilinear between the grid's points (the particles' drift); nothing outside the grid.
        public (double U, double V, bool Inside) WindAt(double lat, double lon)
        {
            WeatherGrid g = Grid;
            double gr = (lat - g.LatMin) / g.StepDeg, gc = (lon - g.LonMin) / g.StepDeg;
            if (gr < 0 || gc < 0 || gr > g.Rows - 1 || gc > g.Cols - 1)
                return (0, 0, false);
            int r0 = Math.Min(g.Rows - 2, (int)gr), c0 = Math.Min(g.Cols - 2, (int)gc);
            double fr = gr - r0, fc = gc - c0;
            ref WeatherSample a = ref g.At(r0, c0);
            ref WeatherSample b = ref g.At(r0, c0 + 1);
            ref WeatherSample c = ref g.At(r0 + 1, c0);
            ref WeatherSample d = ref g.At(r0 + 1, c0 + 1);
            double u = (a.WindU * (1 - fc) + b.WindU * fc) * (1 - fr) + (c.WindU * (1 - fc) + d.WindU * fc) * fr;
            double v = (a.WindV * (1 - fc) + b.WindV * fc) * (1 - fr) + (c.WindV * (1 - fc) + d.WindV * fc) * fr;
            return (u, v, true);
        }
    }
}
