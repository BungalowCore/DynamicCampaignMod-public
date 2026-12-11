using System;
using System.Collections.Generic;
using System.IO;

namespace DynamicCampaignMod.Core.Geo
{
    // (0.23: ships ran aground on Kuroshima, an island of 1.5 km the campaign's heightmap misses) The
    // game's own detailed seabed in a window round a battle: its DEM, terrain/data/y<row>x<col>.lz4, tiles of 20° (2400 x 2400 signed
    // 16-bit metres, 1/120° a pixel, some half a mile), each an LZ4 block and a 4-byte footer, rows down from the tile's north edge.
    // A point's pixel is the game's (Utils.longLatToInDEMChunkPosition: counted from 1/120° south and 3/120° west of 90N 180W). The sea
    // is below 0. Where the game stamps its own changes on it (chunk_X_Y.dat, 24 pixels a side, the global pixel / 24), where a tile's
    // file is missing or unreadable, and outside the window: the campaign's heightmap instead (`fallback`, NavGrid.DepthM). Which folder
    // is the game adapter's business (GameFiles.TerrainFolder). Kuroshima at 33.14167N 129.575E: +12 m here, -37 to -60 m in lowres.raw.
    // ((A landing at Istanbul stood on the Asian shore, the garrison outside the city) FOR STANDING LAND UNITS ONLY
    // (LandHeightM, PortAssault.Place by Battles.HeightAround) the stamped chunks keep the DEM's own heights, in a small table beside the
    // window (`_land`), with the stamp file's few points laid over them: chunk_X_Y.dat is an ini text of the game's
    // (TerrainEditFiles.ReadV0Heights: [Modifications], PositionN = id, x, y, height; x and y 1 to 49 across the 0.2° chunk, half a pixel
    // apart, y down from its north edge; the height in the game's units, EditHeight.FromUnityHeight). A pixel takes the lowest of its own
    // height and its points' (one on a pixel's edge counts for both pixels): water where the game dug (the Bosporus), never land where the
    // DEM has none. DepthM, which the ships read, is as it was: the heightmap's in a stamped chunk.)
    internal sealed class Seabed
    {
        public const double PixelDeg = 1.0 / 120;
        public const int TilePixels = 2400, StampPixels = 24;
        // (The game's offsets, as floats.)
        public const double LatShiftDeg = 0.008333333767950535, LonShiftDeg = 0.025000001303851604;
        private const int WorldCols = 43200, WorldRows = 21600;
        // A window is HalfDeg either side of its centre: some 600 x 600 nm, the ways of a battle all but its farthest exits.
        public const double HalfDeg = 5;
        // Kept: no pixel here (the fallback's).
        private const short None = short.MinValue;

        private readonly short[] _heights;
        private readonly int _x0, _y0, _cols, _rows;
        private readonly Func<GeoPoint, double> _fallback;
        // (See the class) The ground for standing land units where the game stamps its DEM: the window's pixel (row * cols + col) to its
        // height in metres; null with no stamp in the window.
        private readonly Dictionary<int, short> _land;
        public readonly GeoPoint Centre;

        private Seabed(GeoPoint centre, short[] heights, int x0, int y0, int cols, int rows, Func<GeoPoint, double> fallback, Dictionary<int, short> land = null)
        {
            Centre = centre;
            _heights = heights;
            _x0 = x0;
            _y0 = y0;
            _cols = cols;
            _rows = rows;
            _fallback = fallback ?? (_ => 0);
            _land = land != null && land.Count > 0 ? land : null;
        }

        // The global pixel of a longitude (counted on past 180E for a theatre across the date line) and of a latitude.
        public static int PixelX(double lon) => (int)Math.Floor((lon + 180 - LonShiftDeg) * 120);
        public static int PixelY(double lat) => (int)Math.Floor((90 - lat - LatShiftDeg) * 120);
        public static GeoPoint PixelCentre(int x, int y) => new GeoPoint(90 - LatShiftDeg - (y + 0.5) / 120, (x + 0.5) / 120 + LonShiftDeg - 180);

        // Metres of water at `p` (below 0 on land).
        public double DepthM(GeoPoint p)
        {
            int col = PixelX(p.Lon) - _x0, row = PixelY(p.Lat) - _y0;
            if (col < 0)
                col += WorldCols;
            else if (col >= _cols)
                col -= WorldCols;
            if (col < 0 || row < 0 || col >= _cols || row >= _rows || _heights[row * _cols + col] == None)
                return _fallback(p);
            return -_heights[row * _cols + col];
        }

        // (See the class) The ground's height at `p` for a standing land unit (metres, below 0 the sea): in a chunk the game stamps, the
        // DEM's own with the stamp's points laid over it; anywhere else what DepthM has, turned round.
        public double LandHeightM(GeoPoint p) => _land != null && _land.TryGetValue(LandKey(p), out short h) ? h : -DepthM(p);

        // Is `p` in a chunk the game stamps, as DepthM counts them (the heightmap's depth there, its ground from the table)?
        public bool Stamped(GeoPoint p) => _land != null && LandKey(p) is int key && _land.ContainsKey(key) && _heights[key] == None;

        // A point's pixel in the window, as `_land` counts them; -1 outside it.
        private int LandKey(GeoPoint p)
        {
            int col = PixelX(p.Lon) - _x0, row = PixelY(p.Lat) - _y0;
            if (col < 0)
                col += WorldCols;
            else if (col >= _cols)
                col -= WorldCols;
            return col < 0 || row < 0 || col >= _cols || row >= _rows ? -1 : row * _cols + col;
        }

        // Is `p` within the window, HalfDeg - `marginDeg` of its centre?
        public bool Covers(GeoPoint p, double marginDeg) =>
            Math.Abs(p.Lat - Centre.Lat) <= HalfDeg - marginDeg && Math.Abs(p.Lon - Centre.Lon) <= HalfDeg - marginDeg;

        // The window round `centre` from the DEM in `folder`.
        public static Seabed Load(string folder, GeoPoint centre, Func<GeoPoint, double> fallback) =>
            Build(centre, fallback, (tx, ty) => Tile(folder, tx, ty), Stamps(folder));

        // A made-up window (for tests): `height` gives each pixel's elevation from its centre's latitude and longitude.
        public static Seabed Made(GeoPoint centre, Func<double, double, short> height, Func<GeoPoint, double> fallback)
        {
            var (x0, y0, cols, rows) = WindowOf(centre);
            var heights = new short[cols * rows];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    GeoPoint p = PixelCentre(x0 + c, y0 + r);
                    heights[r * cols + c] = height(p.Lat, p.Lon);
                }
            return new Seabed(centre, heights, x0, y0, cols, rows, fallback);
        }

        private static (int X0, int Y0, int Cols, int Rows) WindowOf(GeoPoint centre)
        {
            int x0 = PixelX(centre.Lon - HalfDeg), x1 = PixelX(centre.Lon + HalfDeg);
            int y0 = Math.Max(0, PixelY(centre.Lat + HalfDeg)), y1 = Math.Min(WorldRows - 1, PixelY(centre.Lat - HalfDeg));
            return (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }

        private static Seabed Build(GeoPoint centre, Func<GeoPoint, double> fallback, Func<int, int, byte[]> tile, Dictionary<long, string> stamps)
        {
            Dictionary<int, short> land = null;
            var (x0, y0, cols, rows) = WindowOf(centre);
            var heights = new short[cols * rows];
            for (int i = 0; i < heights.Length; i++)
                heights[i] = None;
            for (int y = y0; y < y0 + rows;)
            {
                int ty = y / TilePixels, yRun = Math.Min(y0 + rows - y, (ty + 1) * TilePixels - y);
                for (int x = x0; x < x0 + cols;)
                {
                    int wx = ((x % WorldCols) + WorldCols) % WorldCols, tx = wx / TilePixels;
                    int xRun = Math.Min(x0 + cols - x, (tx + 1) * TilePixels - wx);
                    if (tile(tx, ty) is byte[] data)
                        for (int r = 0; r < yRun; r++)
                            Buffer.BlockCopy(data, 2 * ((y + r - ty * TilePixels) * TilePixels + wx - tx * TilePixels), heights, 2 * ((y - y0 + r) * cols + x - x0), 2 * xRun);
                    x += xRun;
                }
                y += yRun;
            }
            // (The game's stamps on its DEM: for the ships the campaign's heightmap kept there; for standing land units, see the class, the
            // DEM's own heights kept beside it, the stamps' points laid over them below.)
            if (stamps != null)
            {
                land = new Dictionary<int, short>();
                var inWindow = new HashSet<long>();
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                    {
                        int wx = (((x0 + c) % WorldCols) + WorldCols) % WorldCols;
                        long key = StampKey(wx / StampPixels, (y0 + r) / StampPixels);
                        if (!stamps.ContainsKey(key))
                            continue;
                        int i = r * cols + c;
                        if (heights[i] != None)
                            land[i] = heights[i];
                        heights[i] = None;
                        inWindow.Add(key);
                    }
                // (A stamp's points are half a pixel apart from the chunk's west and north edges, which lie two pixels west of the block
                // counted above (the game's chunks start 1/120° east of 180W, its DEM's pixels 3/120°): the chunk east or south of one in
                // the window read too, its first points being this side of the line.)
                foreach (KeyValuePair<long, string> stamp in stamps)
                {
                    int sx = (int)(stamp.Key >> 32), sy = (int)(uint)stamp.Key;
                    if (!inWindow.Contains(stamp.Key) && !inWindow.Contains(StampKey(sx - 1, sy)) && !inWindow.Contains(StampKey(sx, sy - 1))
                        && !inWindow.Contains(StampKey(sx - 1, sy - 1)))
                        continue;
                    foreach (var (i, j, metres) in StampPoints(stamp.Value))
                    {
                        // Its place among the game's height points (48 a chunk): an odd one is a pixel's centre, an even one its edge.
                        int col = sx * 2 * StampPixels + i - 1, row = sy * 2 * StampPixels + j - 1;
                        short h = (short)Math.Max(short.MinValue + 1, Math.Min(short.MaxValue, Math.Floor(metres)));
                        for (int py = (row - 1) >> 1; py <= row >> 1; py++)
                            for (int px = (col - 5) >> 1; px <= (col - 4) >> 1; px++)
                            {
                                int c = px - x0, r = py - y0;
                                if (c < 0)
                                    c += WorldCols;
                                else if (c >= cols)
                                    c -= WorldCols;
                                if (c < 0 || r < 0 || c >= cols || r >= rows)
                                    continue;
                                int k = r * cols + c;
                                if (!land.TryGetValue(k, out short was))
                                {
                                    if (heights[k] == None)
                                        continue;
                                    was = heights[k];
                                }
                                land[k] = Math.Min(was, h);
                            }
                    }
                }
            }
            return new Seabed(centre, heights, x0, y0, cols, rows, fallback, land);
        }

        private static long StampKey(int x, int y) => ((long)x << 32) ^ (uint)y;

        // The chunks the game stamps (chunk_X_Y.dat in the folder), each with its file; null: none.
        private static Dictionary<long, string> Stamps(string folder)
        {
            if (!Directory.Exists(folder))
                return null;
            var stamps = new Dictionary<long, string>();
            foreach (string file in Directory.GetFiles(folder, "chunk_*.dat"))
            {
                string[] parts = Path.GetFileNameWithoutExtension(file).Split('_');
                if (parts.Length == 3 && int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int y))
                    stamps[StampKey(x, y)] = file;
            }
            return stamps.Count > 0 ? stamps : null;
        }

        // The game's height scale: its units to metres above 0, and below 0 stretched four times to 50 m down, twice beyond
        // (TerrainUtils.UnscaleDEMHeight, EditHeight.FromUnityHeight).
        private const double UnitsPerMetre = 0.014880937524139881, ShallowUnits = 0.7440468668937683;

        // A stamp's height in metres.
        public static double StampMetres(double units) =>
            (units >= 0 ? units : units > -ShallowUnits * 2 ? units / 4 : units / 2) / UnitsPerMetre;

        // A stamp file's height points (see the class): x and y (1 to 49) and metres; none from a file that can't be read.
        private static List<(int X, int Y, double Metres)> StampPoints(string file)
        {
            var points = new List<(int, int, double)>();
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return points;
            }
            bool heights = false;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.StartsWith("["))
                {
                    heights = line.Equals("[Modifications]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                int eq = line.IndexOf('=');
                if (!heights || eq < 0 || !line.StartsWith("Position", StringComparison.OrdinalIgnoreCase))
                    continue;
                string[] parts = line.Substring(eq + 1).Split(',');
                if (parts.Length >= 4
                    && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, invariant, out float x)
                    && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, invariant, out float y)
                    && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, invariant, out float units)
                    && (int)x >= 1 && (int)x <= 49 && (int)y >= 1 && (int)y <= 49)
                    points.Add(((int)x, (int)y, StampMetres(units)));
            }
            return points;
        }

        public static string TileName(int tx, int ty) => $"y{ty + 1}x{tx + 1:00}.lz4";

        // Tiles decoded lately, kept while memory allows (a window across a tile's edge, the next battle's in the same tile).
        private static readonly Dictionary<string, WeakReference<byte[]>> Tiles = new Dictionary<string, WeakReference<byte[]>>();

        // A tile's metres as the file has them (little-endian); null: no file, or not one the decoder reads.
        private static byte[] Tile(string folder, int tx, int ty)
        {
            string path = Path.Combine(folder, TileName(tx, ty));
            lock (Tiles)
                if (Tiles.TryGetValue(path, out WeakReference<byte[]> kept) && kept.TryGetTarget(out byte[] known))
                    return known;
            if (!File.Exists(path))
                return null;
            byte[] data;
            try
            {
                byte[] file = File.ReadAllBytes(path);
                data = Lz4Block(file, file.Length - 4, 2 * TilePixels * TilePixels);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                return null;
            }
            lock (Tiles)
                Tiles[path] = new WeakReference<byte[]>(data);
            return data;
        }

        // An LZ4 block (the format's sequences: a token, literals, a 2-byte offset back and a match), the first `length` bytes of
        // `source`, which must give `outLength` bytes. Throws InvalidDataException on anything else.
        public static byte[] Lz4Block(byte[] source, int length, int outLength)
        {
            var output = new byte[outLength];
            int si = 0, di = 0;
            if (length < 0 || length > source.Length)
                throw new InvalidDataException("LZ4 block longer than its file.");
            while (si < length)
            {
                int token = source[si++], literals = token >> 4;
                if (literals == 15)
                {
                    int b;
                    do
                    {
                        if (si >= length)
                            throw new InvalidDataException("LZ4 block cut short.");
                        b = source[si++];
                        literals += b;
                    } while (b == 255);
                }
                if (si + literals > length || di + literals > outLength)
                    throw new InvalidDataException("LZ4 literals out of bounds.");
                Buffer.BlockCopy(source, si, output, di, literals);
                si += literals;
                di += literals;
                if (si >= length)
                    break;
                if (si + 2 > length)
                    throw new InvalidDataException("LZ4 block cut short.");
                int offset = source[si] | (source[si + 1] << 8);
                si += 2;
                int match = token & 15;
                if (match == 15)
                {
                    int b;
                    do
                    {
                        if (si >= length)
                            throw new InvalidDataException("LZ4 block cut short.");
                        b = source[si++];
                        match += b;
                    } while (b == 255);
                }
                match += 4;
                if (offset == 0 || offset > di || di + match > outLength)
                    throw new InvalidDataException("LZ4 match out of bounds.");
                for (int k = 0; k < match; k++, di++)
                    output[di] = output[di - offset];
            }
            if (di != outLength)
                throw new InvalidDataException($"LZ4 block gave {di} bytes, not {outLength}.");
            return output;
        }
    }

    // (0.23) The seabed windows of a campaign (Seabed): the one round a battle's point, loaded once and kept while the battles that follow
    // are within ReuseDeg of its centre (Battles.Plan runs for the auto-resolve and the estimates too); the last Kept of them.
    internal sealed class SeabedFiles
    {
        public const double ReuseDeg = 2;
        private const int Kept = 2;
        private readonly Func<GeoPoint, Seabed> _load;
        private readonly List<Seabed> _windows = new List<Seabed>();

        // `fallback`: the campaign's heightmap's depth (NavGrid.DepthM).
        public SeabedFiles(string folder, Func<GeoPoint, double> fallback) => _load = centre => Seabed.Load(folder, centre, fallback);

        // Windows made by `load` (for tests: Seabed.Made).
        public SeabedFiles(Func<GeoPoint, Seabed> load) => _load = load;

        // Windows loaded, for the tests and the perf harness.
        public int Loads { get; private set; }

        // The last load's failure (the game's session logs it); null: none.
        public string Failure { get; private set; }

        // The window round `p`; null when it can't be read (the campaign's heightmap alone then).
        public Seabed Around(GeoPoint p)
        {
            lock (_windows)
            {
                foreach (Seabed known in _windows)
                    if (known.Covers(p, Seabed.HalfDeg - ReuseDeg))
                        return known;
                Seabed window;
                try
                {
                    window = _load(p);
                    Failure = null;
                }
                catch (Exception e)
                {
                    Failure = $"{e.GetType().Name}: {e.Message}";
                    return null;
                }
                Loads++;
                _windows.Insert(0, window);
                if (_windows.Count > Kept)
                    _windows.RemoveAt(_windows.Count - 1);
                return window;
            }
        }
    }
}
