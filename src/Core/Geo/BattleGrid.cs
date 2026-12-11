using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // (0.25, Battle AI overhaul, package L1: the battle AI needs pathfinding to steer the formation) One battle's water
    // for its helm (BattleAI/FormationHelm): a window round the battle's centre, HalfNm each way (LeastHalfNm to MostHalfNm, sized to
    // where the battle's ships are), on the game's DEM pixels (Seabed.PixelX, PixelY: 1/120°, half a mile north-south, some 0.42 nm east-
    // west at 33N), each pixel's depth read once from a depth function (Seabed.DepthM round the battle, the campaign's heightmap beyond),
    // then overwritten by `samples`: the game's own terrain read near the units in a battle played (Game/Battle/BattleSession.Helm:
    // WaterAt, a slice a frame), so that the router and the keel watch see the same water. For each of Needs (a ship's 20 m, a
    // submarine's 30 m) the room at each pixel: how far its centre is from the nearest pixel shallower than that (0 in one; RoomCapNm at
    // most), a near-exact Euclidean distance transform on the pixels' true sizes (two passes carrying the nearest shallow pixel's offset:
    // 8SSEDT). A pixel is clear `r` round when its room is more than `r` (FineWater.Clear's meaning: no shallow pixel centre within r).
    // Immutable once built: built off the main thread, read from any (a new window, or new samples, is a new grid: Rebuild, Slide).
    // Memory: ~190k pixels at the least size (400 x 480 at 33N): 2 bytes of depth and 4 of room per need each, some 2 MB.
    internal sealed class BattleGrid
    {
        public const double LeastHalfNm = 100, MostHalfNm = 120, RoomCapNm = 6, MarginNm = 40;
        public static readonly int[] Needs = { NavGrid.OpenWaterDepthM, NavGrid.SubmarineDepthM };
        private const int WorldCols = 43200;

        public readonly int X0, Y0, Cols, Rows, Version;
        public readonly GeoPoint Centre;
        public readonly double HalfNm;
        // The depths read (the base, shared by the grids rebuilt from it) and with the samples over them.
        private readonly short[] _base, _depth;
        private readonly float[][] _room;
        private readonly double[] _width;

        private BattleGrid(GeoPoint centre, double halfNm, int x0, int y0, int cols, int rows, short[] baseDepth, IReadOnlyDictionary<long, float> samples, int version)
        {
            Centre = centre;
            HalfNm = halfNm;
            X0 = x0;
            Y0 = y0;
            Cols = cols;
            Rows = rows;
            Version = version;
            _base = baseDepth;
            _width = new double[rows];
            for (int r = 0; r < rows; r++)
                _width[r] = WidthNm(y0 + r);
            _depth = (short[])baseDepth.Clone();
            if (samples != null)
                foreach (var sample in samples)
                {
                    int x = (int)(sample.Key >> 32), y = (int)(uint)sample.Key;
                    if (Local(x, y, out int c, out int r))
                        _depth[r * cols + c] = Clamp(sample.Value);
                }
            _room = new float[Needs.Length][];
            for (int n = 0; n < Needs.Length; n++)
                _room[n] = Transform(Needs[n]);
        }

        public static long Key(int x, int y) => ((long)x << 32) ^ (uint)y;

        private static short Clamp(double metres) => (short)Math.Max(-30000, Math.Min(30000, Math.Round(metres)));

        // A pixel row's east-west width in nm.
        private static double WidthNm(int y) => FineWater.PixelNm * Math.Max(0.05, Math.Cos(Seabed.PixelCentre(0, y).Lat * Math.PI / 180));

        // The window HalfNm round `centre`, its depths from `depth` (any thread: it must be safe to call from one), `samples` over them.
        public static BattleGrid Build(GeoPoint centre, double halfNm, Func<GeoPoint, double> depth, IReadOnlyDictionary<long, float> samples = null, int version = 1)
        {
            double halfDeg = halfNm / 60;
            int y0 = Seabed.PixelY(centre.Lat + halfDeg), y1 = Seabed.PixelY(centre.Lat - halfDeg);
            double lonHalf = halfDeg / Math.Max(0.05, Math.Cos(centre.Lat * Math.PI / 180));
            int x0 = Seabed.PixelX(centre.Lon - lonHalf), x1 = Seabed.PixelX(centre.Lon + lonHalf);
            int cols = x1 - x0 + 1, rows = y1 - y0 + 1;
            var baseDepth = new short[cols * rows];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    baseDepth[r * cols + c] = Clamp(depth(Seabed.PixelCentre(x0 + c, y0 + r)));
            return new BattleGrid(centre, halfNm, x0, y0, cols, rows, baseDepth, samples, version);
        }

        // The same window with `samples` over its base (new samples come in; the base isn't read again).
        public BattleGrid Rebuild(IReadOnlyDictionary<long, float> samples, int version) =>
            new BattleGrid(Centre, HalfNm, X0, Y0, Cols, Rows, _base, samples, version);

        // The window's size for ships at `points`: their spread and MarginNm round it, LeastHalfNm to MostHalfNm; centred on their middle.
        public static (GeoPoint Centre, double HalfNm) WindowFor(IReadOnlyList<GeoPoint> points)
        {
            if (points.Count == 0)
                throw new ArgumentException("no points", nameof(points));
            double latMin = double.MaxValue, latMax = double.MinValue, lonMin = double.MaxValue, lonMax = double.MinValue;
            double lon0 = points[0].Lon;
            foreach (GeoPoint p in points)
            {
                double lon = lon0 + GeoPoint.Lon180(p.Lon - lon0);
                latMin = Math.Min(latMin, p.Lat);
                latMax = Math.Max(latMax, p.Lat);
                lonMin = Math.Min(lonMin, lon);
                lonMax = Math.Max(lonMax, lon);
            }
            var centre = new GeoPoint((latMin + latMax) / 2, GeoPoint.Lon180((lonMin + lonMax) / 2));
            double spread = Math.Max((latMax - latMin) * 60, (lonMax - lonMin) * 60 * Math.Cos(centre.Lat * Math.PI / 180)) / 2;
            return (centre, Math.Max(LeastHalfNm, Math.Min(MostHalfNm, spread + MarginNm)));
        }

        public int Cells => Cols * Rows;

        // A global pixel's place in the window (counted on past 180E as Seabed does).
        public bool Local(int x, int y, out int col, out int row)
        {
            col = x - X0;
            row = y - Y0;
            if (col < 0)
                col += WorldCols;
            else if (col >= Cols)
                col -= WorldCols;
            return col >= 0 && row >= 0 && col < Cols && row < Rows;
        }

        public bool Local(GeoPoint p, out int col, out int row) => Local(Seabed.PixelX(p.Lon), Seabed.PixelY(p.Lat), out col, out row);

        public GeoPoint CentreOf(int col, int row) => Seabed.PixelCentre(X0 + col, Y0 + row);

        public double CellWidthNm(int row) => _width[row];

        // The narrowest pixel's width (the window's poleward row): what the router's heuristic counts on.
        public double LeastWidthNm => Math.Min(_width[0], _width[Rows - 1]);

        // Is `p` in the window, `marginNm` inside its edges at least?
        public bool Covers(GeoPoint p, double marginNm)
        {
            if (!Local(p, out int col, out int row))
                return false;
            double w = _width[row];
            return row * FineWater.PixelNm >= marginNm && (Rows - 1 - row) * FineWater.PixelNm >= marginNm && col * w >= marginNm && (Cols - 1 - col) * w >= marginNm;
        }

        // Metres of water at `p` (below 0: land); NaN outside the window.
        public double DepthAt(GeoPoint p) => Local(p, out int c, out int r) ? _depth[r * Cols + c] : double.NaN;

        public int Depth(int col, int row) => _depth[row * Cols + col];

        public static int NeedIndex(int need)
        {
            int n = Array.IndexOf(Needs, need);
            if (n < 0)
                throw new ArgumentException($"no room kept for {need} m", nameof(need));
            return n;
        }

        // The room at a pixel for water `need` deep (nm, RoomCapNm at most).
        public float Room(int col, int row, int needIndex) => _room[needIndex][row * Cols + col];

        // The room at `p`; outside the window, RoomCapNm (not known here: the keel watch and the campaign's ways look there).
        public double RoomAt(GeoPoint p, int need) => Local(p, out int c, out int r) ? _room[NeedIndex(need)][r * Cols + c] : RoomCapNm;

        // The (near-exact) distance transform for `need`: each pixel's nearest shallow pixel by its offset, propagated forward then back.
        private float[] Transform(int need)
        {
            int n = Cols * Rows;
            const short Far = short.MaxValue;
            var dx = new short[n];
            var dy = new short[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                bool shallow = _depth[i] < need;
                any |= shallow;
                dx[i] = dy[i] = shallow ? (short)0 : Far;
            }
            var room = new float[n];
            if (!any)
            {
                for (int i = 0; i < n; i++)
                    room[i] = (float)RoomCapNm;
                return room;
            }
            double h = FineWater.PixelNm;
            double cap2 = (RoomCapNm + 1) * (RoomCapNm + 1);
            double Dist2(int row, int ox, int oy)
            {
                if (ox == Far)
                    return double.MaxValue;
                double ex = ox * _width[row], ey = oy * h;
                return ex * ex + ey * ey;
            }
            // (One neighbour's nearest, offered to `i`: its offset plus the step to it.)
            void Offer(int i, int row, int j, int stepX, int stepY)
            {
                if (dx[j] == Far)
                    return;
                int ox = dx[j] + stepX, oy = dy[j] + stepY;
                if (Math.Abs(ox) > 4000 || Math.Abs(oy) > 4000)
                    return;
                double d = Dist2(row, ox, oy);
                if (d < cap2 && d < Dist2(row, dx[i], dy[i]))
                {
                    dx[i] = (short)ox;
                    dy[i] = (short)oy;
                }
            }
            for (int r = 0; r < Rows; r++)
            {
                for (int c = 0; c < Cols; c++)
                {
                    int i = r * Cols + c;
                    if (c > 0)
                        Offer(i, r, i - 1, 1, 0);
                    if (r > 0)
                    {
                        Offer(i, r, i - Cols, 0, 1);
                        if (c > 0)
                            Offer(i, r, i - Cols - 1, 1, 1);
                        if (c < Cols - 1)
                            Offer(i, r, i - Cols + 1, -1, 1);
                    }
                }
                for (int c = Cols - 2; c >= 0; c--)
                    Offer(r * Cols + c, r, r * Cols + c + 1, -1, 0);
            }
            for (int r = Rows - 1; r >= 0; r--)
            {
                for (int c = Cols - 1; c >= 0; c--)
                {
                    int i = r * Cols + c;
                    if (c < Cols - 1)
                        Offer(i, r, i + 1, -1, 0);
                    if (r < Rows - 1)
                    {
                        Offer(i, r, i + Cols, 0, -1);
                        if (c < Cols - 1)
                            Offer(i, r, i + Cols + 1, -1, -1);
                        if (c > 0)
                            Offer(i, r, i + Cols - 1, 1, -1);
                    }
                }
                for (int c = 1; c < Cols; c++)
                    Offer(r * Cols + c, r, r * Cols + c - 1, 1, 0);
            }
            for (int i = 0; i < n; i++)
            {
                double d2 = Dist2(i / Cols, dx[i], dy[i]);
                room[i] = d2 == double.MaxValue ? (float)RoomCapNm : (float)Math.Min(RoomCapNm, Math.Sqrt(d2));
            }
            return room;
        }
    }
}
