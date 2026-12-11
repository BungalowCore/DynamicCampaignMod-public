using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;

namespace DynamicCampaignMod.Core.Sim
{
    // (Thin borders between countries, period-correct for 1972/1985 (two Germanys, the USSR,
    // Czechoslovakia, Yugoslavia), as tools/LandBake defines them; subtle, under the front line, faded when zoomed far out.) The countries'
    // borders as the map draws them (UI/Map/FrontRaster), baked per campaign by tools/LandBake into land_borders.bin beside the cells.
    //
    // WHY FROM THE BAKE'S COUNTRY RASTER, not Natural Earth's own polylines: the bake already gives every 0.05° land pixel its 1972/1985
    // country (countries.json: the inner German border cut from DEU, the USSR's republics and Yugoslavia's joined, neutrals too), and the
    // cells are made from those same pixels. A border taken from them is that period's, needs no second table of which modern borders to
    // drop or add, and lies exactly where the cells of two countries meet: where the front runs along a border (the inner German border, the
    // Bosporus' shores) the line and the border are one line, never two a few km apart. Natural Earth's 1:50m vertices are finer, but the
    // map's cells and front are this raster's, so its borders should be too. The pixel staircase is taken out as the front line's is
    // (simplified, then rounded).
    //
    // A BORDER is a pixel side between two land pixels of different countries (neutral land counted, the sea not): chained through the
    // pixels' corners (an end where three countries meet or the border meets the sea; a loop round an enclave), through the sides' middles,
    // simplified (Douglas-Peucker, SimplifyPx) and stored in half-pixel units (integers: the file is small); smoothed when loaded (Chaikin,
    // SmoothPasses, as FrontLines). Each keeps its two countries (a neutral's by its Natural Earth name).
    internal sealed class LandBorder
    {
        // Its points in half-pixels of the raster's window (x = 2 x column, y = 2 x row, a pixel's corner at even values).
        public int[] X2, Y2;
        public bool Closed;
        // The countries on its two sides (null when unknown).
        public string A, B;
    }

    internal static class LandBorders
    {
        public const string File = "land_borders.bin";
        // The simplification's tolerance (raster pixels), and the rounding's passes.
        public const double SimplifyPx = 0.75;
        public const int SmoothPasses = 3;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("DCMLBRD1");

        // --- Chaining pixel sides (the bake's, and the tests') ---------------------------------------------------------------------------

        // The polylines through `sides` (each a pixel side: (row, col, vertical), vertical between (r, c) and (r, c + 1), horizontal between
        // (r, c) and (r + 1, c)), in half-pixels: open ones from a corner where other than two sides meet to the next, through the sides'
        // middles; loops of the sides' middles. Each with the index of its first side. In a stable order.
        public static List<(List<(int X, int Y)> Points, bool Closed, int First)> Chains(IList<(int Row, int Col, bool Vertical)> sides)
        {
            var chains = new List<(List<(int, int)>, bool, int)>();
            var ends = new (long A, long B)[sides.Count];
            var at = new Dictionary<long, List<int>>();
            long Corner(int col, int row) => (long)row << 32 | (uint)col;
            for (int e = 0; e < sides.Count; e++)
            {
                var (row, col, vertical) = sides[e];
                ends[e] = vertical ? (Corner(col + 1, row), Corner(col + 1, row + 1)) : (Corner(col, row + 1), Corner(col + 1, row + 1));
                foreach (long corner in new[] { ends[e].A, ends[e].B })
                {
                    if (!at.TryGetValue(corner, out List<int> list))
                        at[corner] = list = new List<int>(2);
                    list.Add(e);
                }
            }
            var used = new bool[sides.Count];
            (int X, int Y) Middle(int e) => sides[e].Vertical ? (2 * sides[e].Col + 2, 2 * sides[e].Row + 1) : (2 * sides[e].Col + 1, 2 * sides[e].Row + 2);
            (int X, int Y) Point(long corner) => (2 * (int)(corner & 0xFFFFFFFF), 2 * (int)(corner >> 32));
            void Walk(long corner, int edge, bool loop)
            {
                var points = new List<(int, int)>();
                long start = corner;
                int first = edge;
                if (!loop)
                    points.Add(Point(corner));
                while (true)
                {
                    used[edge] = true;
                    long next = ends[edge].A == corner ? ends[edge].B : ends[edge].A;
                    points.Add(Middle(edge));
                    corner = next;
                    if (loop && corner == start)
                        break;
                    List<int> here = at[corner];
                    int onward = here.Count == 2 ? (here[0] == edge ? here[1] : here[0]) : -1;
                    if (onward < 0 || used[onward])
                    {
                        points.Add(Point(corner));
                        break;
                    }
                    edge = onward;
                }
                if (points.Count >= 2)
                    chains.Add((points, loop, first));
            }
            var starts = new List<(long Corner, int Edge)>();
            foreach (var entry in at)
                if (entry.Value.Count != 2)
                    foreach (int e in entry.Value)
                        starts.Add((entry.Key, e));
            starts.Sort((x, y) => x.Corner != y.Corner ? x.Corner.CompareTo(y.Corner) : x.Edge.CompareTo(y.Edge));
            foreach (var (corner, edge) in starts)
                if (!used[edge])
                    Walk(corner, edge, false);
            for (int e = 0; e < sides.Count; e++)
                if (!used[e])
                    Walk(ends[e].A, e, true);
            return chains;
        }

        // Douglas-Peucker: the points kept (indices, in order) within `tolerance` of the polyline; an open one keeps its two ends, a loop its
        // first point and the one farthest from it.
        public static List<int> Simplify(IList<double> xs, IList<double> ys, bool closed, double tolerance)
        {
            int n = xs.Count;
            var keep = new bool[n];
            if (n <= 2)
                return Enumerable.Range(0, n).ToList();
            void Run(int a, int b)
            {
                // (Iterative: a long border is thousands of points.)
                var stack = new Stack<(int, int)>();
                stack.Push((a, b));
                while (stack.Count > 0)
                {
                    var (i, j) = stack.Pop();
                    if (j <= i + 1)
                        continue;
                    double dx = xs[j % n] - xs[i], dy = ys[j % n] - ys[i], length = Math.Sqrt(dx * dx + dy * dy);
                    int far = -1;
                    double worst = tolerance;
                    for (int k = i + 1; k < j; k++)
                    {
                        double d = length < 1e-12 ? Math.Sqrt((xs[k] - xs[i]) * (xs[k] - xs[i]) + (ys[k] - ys[i]) * (ys[k] - ys[i]))
                            : Math.Abs(dy * (xs[k] - xs[i]) - dx * (ys[k] - ys[i])) / length;
                        if (d > worst)
                            (worst, far) = (d, k);
                    }
                    if (far < 0)
                        continue;
                    keep[far] = true;
                    stack.Push((i, far));
                    stack.Push((far, j));
                }
            }
            keep[0] = true;
            if (!closed)
            {
                keep[n - 1] = true;
                Run(0, n - 1);
            }
            else
            {
                int far = 0;
                double best = -1;
                for (int k = 1; k < n; k++)
                {
                    double d = (xs[k] - xs[0]) * (xs[k] - xs[0]) + (ys[k] - ys[0]) * (ys[k] - ys[0]);
                    if (d > best)
                        (best, far) = (d, k);
                }
                keep[far] = true;
                Run(0, far);
                // (Back round to the first point: index n stands for 0.)
                Run(far, n);
            }
            var kept = new List<int>();
            for (int k = 0; k < n; k++)
                if (keep[k])
                    kept.Add(k);
            return kept;
        }

        // --- The file ------------------------------------------------------------------------------------------------------------------

        // Written by tools/LandBake beside land_cells.bin: its campaign hash (the same bake), the countries named, then each border: its two
        // countries (index + 1, 0 unknown), closed, its points as varint deltas (zig-zag) in half-pixels.
        public static void Write(string folder, LandMap map)
        {
            var names = map.Borders.SelectMany(b => new[] { b.A, b.B }).Where(n => n != null).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
            var index = names.Select((n, k) => (n, k)).ToDictionary(p => p.n, p => p.k + 1);
            using var writer = new BinaryWriter(new BufferedStream(System.IO.File.Create(Path.Combine(folder, File)), 1 << 16), Encoding.UTF8);
            writer.Write(Magic);
            writer.Write(LandMap.FormatVersion);
            writer.Write(map.CampaignHash);
            writer.Write(map.ToolHash ?? "");
            writer.Write(names.Count);
            foreach (string name in names)
                writer.Write(name);
            writer.Write(map.Borders.Count);
            foreach (LandBorder border in map.Borders)
            {
                Varint(writer, border.A != null ? index[border.A] : 0);
                Varint(writer, border.B != null ? index[border.B] : 0);
                writer.Write(border.Closed);
                Varint(writer, border.X2.Length);
                int x = 0, y = 0;
                for (int k = 0; k < border.X2.Length; k++)
                {
                    Varint(writer, Zig(border.X2[k] - x));
                    Varint(writer, Zig(border.Y2[k] - y));
                    (x, y) = (border.X2[k], border.Y2[k]);
                }
            }
        }

        // Reads the borders into `map` (its campaign hash and tool hash checked against the cells'); a file of another bake or damaged:
        // InvalidDataException.
        public static void Read(string folder, LandMap map)
        {
            using var reader = new BinaryReader(new BufferedStream(System.IO.File.OpenRead(Path.Combine(folder, File)), 1 << 16), Encoding.UTF8);
            if (!reader.ReadBytes(Magic.Length).SequenceEqual(Magic) || reader.ReadInt32() != LandMap.FormatVersion)
                throw new InvalidDataException($"{File} is not a land borders file of this format: {LandMap.BakeAgain}.");
            string campaign = reader.ReadString(), tool = reader.ReadString();
            if (campaign != map.CampaignHash || tool != (map.ToolHash ?? ""))
                throw new InvalidDataException($"{File} and {LandMap.TableFile} are of different bakes: {LandMap.BakeAgain}.");
            int count = reader.ReadInt32();
            if (count < 0 || count > ushort.MaxValue)
                throw new InvalidDataException($"{File} is damaged ({count} countries).");
            var names = new string[count + 1];
            for (int k = 1; k <= count; k++)
                names[k] = reader.ReadString();
            int borders = reader.ReadInt32();
            if (borders < 0 || borders > 1 << 22)
                throw new InvalidDataException($"{File} is damaged ({borders} borders).");
            int maxX = 2 * map.Cols + 2, maxY = 2 * map.Rows + 2;
            for (int b = 0; b < borders; b++)
            {
                int a = Varint(reader), z = Varint(reader);
                bool closed = reader.ReadBoolean();
                int n = Varint(reader);
                if (a > count || z > count || n < 2 || n > 1 << 24)
                    throw new InvalidDataException($"{File} is damaged (border {b}).");
                var border = new LandBorder { A = names[a], B = names[z], Closed = closed, X2 = new int[n], Y2 = new int[n] };
                int x = 0, y = 0;
                for (int k = 0; k < n; k++)
                {
                    x += Unzig(Varint(reader));
                    y += Unzig(Varint(reader));
                    if (x < 0 || y < 0 || x > maxX || y > maxY)
                        throw new InvalidDataException($"{File} is damaged (border {b} off the raster).");
                    border.X2[k] = x;
                    border.Y2[k] = y;
                }
                map.Borders.Add(border);
            }
        }

        private static int Zig(int v) => (v << 1) ^ (v >> 31);

        private static int Unzig(int v) => (int)((uint)v >> 1) ^ -(v & 1);

        private static void Varint(BinaryWriter writer, int value)
        {
            uint v = (uint)value;
            while (v >= 0x80)
            {
                writer.Write((byte)(v | 0x80));
                v >>= 7;
            }
            writer.Write((byte)v);
        }

        private static int Varint(BinaryReader reader)
        {
            int value = 0, shift = 0;
            while (true)
            {
                byte b = reader.ReadByte();
                value |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return value;
                shift += 7;
                if (shift > 28)
                    throw new InvalidDataException($"{File} is damaged (a number too long).");
            }
        }

        // --- The lines the map draws ---------------------------------------------------------------------------------------------------

        // A border as drawn: its points in degrees (the campaign's longitudes, continuous as the raster's), rounded (SmoothPasses), with its
        // box.
        internal sealed class Line
        {
            public double[] Lat, Lon;
            public bool Closed;
            public double MinLat, MaxLat, MinLon, MaxLon;
            public string A, B;
        }

        internal sealed class Lines
        {
            public readonly List<Line> All = new List<Line>();
            public int Points;
            public double BuildMs;
        }

        private static readonly ConditionalWeakTable<LandMap, Lines> Cache = new ConditionalWeakTable<LandMap, Lines>();

        // The map's borders as drawn, rounded once per land map (FrontRaster's bakes only pick and project them).
        public static Lines Of(LandMap map) => Cache.GetValue(map, Build);

        private static Lines Build(LandMap map)
        {
            var timer = Stopwatch.StartNew();
            var lines = new Lines();
            var xs = new List<double>();
            var ys = new List<double>();
            foreach (LandBorder border in map.Borders)
            {
                xs.Clear();
                ys.Clear();
                for (int k = 0; k < border.X2.Length; k++)
                {
                    xs.Add(border.X2[k] / 2.0);
                    ys.Add(border.Y2[k] / 2.0);
                }
                for (int pass = 0; pass < SmoothPasses; pass++)
                    FrontLines.Chaikin(xs, ys, null, border.Closed);
                var line = new Line { Closed = border.Closed, A = border.A, B = border.B, Lat = new double[xs.Count], Lon = new double[xs.Count] };
                line.MinLat = line.MinLon = double.MaxValue;
                line.MaxLat = line.MaxLon = double.MinValue;
                for (int k = 0; k < xs.Count; k++)
                {
                    double lon = (map.Col0 + xs[k]) * LandMap.PixelDeg - 180, lat = 90 - (map.Row0 + ys[k]) * LandMap.PixelDeg;
                    line.Lat[k] = lat;
                    line.Lon[k] = lon;
                    (line.MinLat, line.MaxLat) = (Math.Min(line.MinLat, lat), Math.Max(line.MaxLat, lat));
                    (line.MinLon, line.MaxLon) = (Math.Min(line.MinLon, lon), Math.Max(line.MaxLon, lon));
                }
                lines.Points += xs.Count;
                lines.All.Add(line);
            }
            lines.BuildMs = timer.Elapsed.TotalMilliseconds;
            return lines;
        }
    }
}
