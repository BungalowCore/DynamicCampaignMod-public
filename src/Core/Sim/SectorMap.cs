using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F3: borders baked like the land cells, no gaps between sectors, every
    // sector in a fleet) The player's side's sectors over the whole map: every 0.1° pixel of the campaign's bounds (sea and land) belongs to
    // exactly one sector, so any place, a task force at sea or a base inland, has its sector in O(1). The raster is baked data, like the land
    // cells (Sim/Fronts/LandMap): the offline tool (tools/SectorBake) fills it from the theatre's sea regions
    // (mod/dynamic_campaigns/sea_regions_*.json, their areas as polygons; each campaign's "fleets" give them to its fleets, which makes
    // CampaignDefinition.sectors) and the game's heightmap, and writes sectors.bin beside campaign.json, which this only loads. The bake
    // itself lives here (Bake: pure, the tests bake a made-up map with it), so the tool and the tests run the same code. (A region is a
    // sector here: the code says sector throughout.)
    //
    // (Rework F3) The game checks a bake against the heightmap it runs on too (HeightmapFile, set by Game/Session/CampaignSession;
    // HeightmapHashOf, the file's hash once per path and time).
    //
    // THE FILL, deterministic:
    // - a pixel is sea when two or more of its four heightmap pixels are below 0 (NavGrid's rule: the straits carved, Heightmap.Carve, stay
    //   open);
    // - a sea pixel inside a sector's area is that sector's (in two areas: the first listed sector's);
    // - every other sea pixel takes the sector nearest BY WATER (a Dijkstra over the sea pixels, 8 neighbours, distances in degrees of latitude,
    //   a longitude step shortened by the cosine): a bay belongs to the sea it opens on, never to the sea beyond a peninsula;
    // - then every land pixel (and a lake no sea reaches) the sector of the nearest pixel already filled, over everything: a base on the shore
    //   takes the sea it faces, an inland airfield its nearest coast's. An area's land is never taken from the area itself, so areas may cross
    //   land freely and only the sea they hold matters;
    // - a tie: the lower sector index (the first listed).
    // A pixel's byte is its sector's index + 1, with SeaBit when it is sea (the map draws borders only between sea pixels: a sector's land
    // fill would draw bits along the coasts). Each sector also keeps a label point (its sea pixel farthest from land and other sectors).
    // Both are hashed against their inputs (InputsHash: the bounds, the straits, the sectors' areas, the rules; the heightmap's own hash): the
    // tests fail when sectors.bin is out of date, the game logs it.
    internal sealed class SectorMap
    {
        public const string File = "sectors.bin";
        public const int FormatVersion = 1, RulesVersion = 1;
        // (A raster's byte: the index + 1 in the low 7 bits.)
        public const int MostSectors = 127;
        public const byte SeaBit = 0x80;
        // Two of the heightmap's pixels a side: about 6 nm, finer than any border needs, and the raster of a Pacific campaign 1.3 MB.
        public const double PixelDeg = 0.1;
        private const int WorldCols = 3600, WorldRows = 1800;
        // The map's lines: simplified within this (pixels), then rounded (as the land borders, LandBorders).
        public const double SimplifyPx = 0.75;
        public const int SmoothPasses = 3;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("DCMSECT1");

        public string CampaignHash, HeightmapHash, ToolHash, Note;
        public int Col0, Row0, Cols, Rows;
        // The sectors in campaign.json's order (a pixel's index + 1 into it), and each one's label point and sea pixels.
        public string[] SectorIds = Array.Empty<string>();
        public GeoPoint[] Labels = Array.Empty<GeoPoint>();
        public int[] SeaPixels = Array.Empty<int>();
        public byte[] Raster = Array.Empty<byte>();
        public long LoadMs;

        // ---- Lookups ----

        // The sector's index under a place (O(1): its pixel). A place off the window is its nearest edge pixel's: every place has a sector. A
        // longitude a turn off the campaign's count (-158 for 202) is found too.
        public int IndexAt(double lat, double lon)
        {
            if (Raster.Length == 0)
                return -1;
            int col = (int)Math.Floor((lon + 180) / PixelDeg) - Col0, row = (int)Math.Floor((90 - lat) / PixelDeg) - Row0;
            if (col < 0 && col + WorldCols < Cols)
                col += WorldCols;
            else if (col >= Cols && col - WorldCols >= 0)
                col -= WorldCols;
            col = Math.Max(0, Math.Min(Cols - 1, col));
            row = Math.Max(0, Math.Min(Rows - 1, row));
            return (Raster[row * Cols + col] & ~SeaBit) - 1;
        }

        public string SectorAt(double lat, double lon) => IndexAt(lat, lon) is int i && i >= 0 && i < SectorIds.Length ? SectorIds[i] : null;

        public string SectorAt(GeoPoint at) => SectorAt(at.Lat, at.Lon);

        public int Index(string sectorId) => Array.IndexOf(SectorIds, sectorId);

        // A pixel's byte (0 off the window).
        public byte At(int row, int col) => row < 0 || col < 0 || row >= Rows || col >= Cols ? (byte)0 : Raster[row * Cols + col];

        public static int SectorOf(byte value) => (value & ~SeaBit) - 1;

        public static bool IsSea(byte value) => (value & SeaBit) != 0;

        // A pixel's centre.
        public GeoPoint Centre(int row, int col) => new GeoPoint(90 - (Row0 + row + 0.5) * PixelDeg, (Col0 + col + 0.5) * PixelDeg - 180);

        public string Summary() =>
            $"sectors: {SectorIds.Length} over {Cols} x {Rows} pixels, loaded in {LoadMs} ms";

        // ---- Loading ----

        private static (string Folder, DateTime Written, SectorMap Map) _last;

        // The campaign's sectors, or null when its folder has none baked (Red Storm Rising, the tests' fixture). Throws InvalidDataException on
        // a damaged file.
        public static SectorMap For(CampaignDefinition definition)
        {
            string folder = definition?.FilePath != null ? Path.GetDirectoryName(definition.FilePath) : null;
            if (folder == null || !System.IO.File.Exists(Path.Combine(folder, File)))
                return null;
            DateTime written = System.IO.File.GetLastWriteTimeUtc(Path.Combine(folder, File));
            var last = _last;
            if (last.Map != null && last.Folder == folder && last.Written == written)
                return last.Map;
            SectorMap map = Load(folder);
            _last = (folder, written, map);
            return map;
        }

        public static SectorMap Load(string folder)
        {
            var timer = Stopwatch.StartNew();
            var map = new SectorMap();
            try
            {
                using (var reader = new BinaryReader(new BufferedStream(System.IO.File.OpenRead(Path.Combine(folder, File)), 1 << 16), Encoding.UTF8))
                    map.Read(reader);
            }
            catch (Exception e) when (e is EndOfStreamException || e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException
                                      || e is OutOfMemoryException || e is FormatException || e is DecoderFallbackException)
            {
                throw new InvalidDataException($"{File} is damaged ({e.GetType().Name}: {e.Message}): {LandMap.BakeAgain}.", e);
            }
            map.LoadMs = timer.ElapsedMilliseconds;
            return map;
        }

        private void Read(BinaryReader reader)
        {
            if (!reader.ReadBytes(Magic.Length).SequenceEqual(Magic))
                throw new InvalidDataException($"{File} is not a sector map file.");
            int version = reader.ReadInt32();
            if (version != FormatVersion)
                throw new InvalidDataException($"{File} is of format {version}, this mod reads {FormatVersion}: {LandMap.BakeAgain}.");
            CampaignHash = reader.ReadString();
            HeightmapHash = reader.ReadString();
            ToolHash = reader.ReadString();
            Note = reader.ReadString();
            Col0 = reader.ReadInt32();
            Row0 = reader.ReadInt32();
            Cols = reader.ReadInt32();
            Rows = reader.ReadInt32();
            int n = reader.ReadInt32();
            if (n < 0 || n > MostSectors || Cols <= 0 || Rows <= 0 || Cols > WorldCols * 2 || Rows > WorldRows)
                throw new InvalidDataException($"{File} is damaged: {LandMap.BakeAgain}.");
            SectorIds = new string[n];
            Labels = new GeoPoint[n];
            SeaPixels = new int[n];
            for (int i = 0; i < n; i++)
            {
                SectorIds[i] = reader.ReadString();
                Labels[i] = new GeoPoint(reader.ReadSingle(), reader.ReadSingle());
                SeaPixels[i] = reader.ReadInt32();
            }
            int size = Cols * Rows, at = 0;
            Raster = new byte[size];
            while (at < size)
            {
                int value = ReadVarint(reader), run = ReadVarint(reader);
                if (run <= 0 || at + run > size || value > 255 || SectorOf((byte)value) < 0 || SectorOf((byte)value) >= n)
                    throw new InvalidDataException($"{File} is damaged: {LandMap.BakeAgain}.");
                for (int k = 0; k < run; k++)
                    Raster[at + k] = (byte)value;
                at += run;
            }
        }

        // Writes sectors.bin into `folder`: the header, the sectors, then the raster in runs along each row (value, length: 7-bit varints).
        public void Write(string folder)
        {
            using var writer = new BinaryWriter(new BufferedStream(System.IO.File.Create(Path.Combine(folder, File)), 1 << 16), Encoding.UTF8);
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(CampaignHash ?? "");
            writer.Write(HeightmapHash ?? "");
            writer.Write(ToolHash ?? "");
            writer.Write(Note ?? "");
            writer.Write(Col0);
            writer.Write(Row0);
            writer.Write(Cols);
            writer.Write(Rows);
            writer.Write(SectorIds.Length);
            for (int i = 0; i < SectorIds.Length; i++)
            {
                writer.Write(SectorIds[i]);
                writer.Write((float)Labels[i].Lat);
                writer.Write((float)Labels[i].Lon);
                writer.Write(SeaPixels[i]);
            }
            for (int row = 0; row < Rows; row++)
            {
                int start = row * Cols, end = start + Cols;
                for (int i = start; i < end;)
                {
                    int value = Raster[i], run = 1;
                    while (i + run < end && Raster[i + run] == value)
                        run++;
                    WriteVarint(writer, value);
                    WriteVarint(writer, run);
                    i += run;
                }
            }
        }

        private static int ReadVarint(BinaryReader reader)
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
                    throw new InvalidDataException($"{File} is damaged: {LandMap.BakeAgain}.");
            }
        }

        private static void WriteVarint(BinaryWriter writer, int value)
        {
            uint v = (uint)value;
            while (v >= 0x80)
            {
                writer.Write((byte)(v | 0x80));
                v >>= 7;
            }
            writer.Write((byte)v);
        }

        // ---- What it was baked from ----

        // The hash of campaign.json's part of the bake: the bounds, the straits (carved into the heightmap: they open seas), each sector's id
        // and areas in order, the format, the rules and the pixel. The fleets aren't in it (a sector's fleet is read from campaign.json at
        // run time), nor names.
        public static string InputsHash(CampaignDefinition definition)
        {
            var text = new StringBuilder();
            string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
            text.Append("format ").Append(FormatVersion).Append(" rules ").Append(RulesVersion).Append(" pixel ").Append(N(PixelDeg)).Append('\n');
            text.Append("bounds ").Append(N(definition.bounds.latMin)).Append(' ').Append(N(definition.bounds.latMax)).Append(' ')
                .Append(N(definition.bounds.lonMin)).Append(' ').Append(N(definition.bounds.lonMax)).Append('\n');
            foreach (StraitDefinition strait in definition.straits ?? new List<StraitDefinition>())
                text.Append("strait ").Append(string.Join(" ", strait.points.Select(p => N(p[0]) + "," + N(p[1])))).Append('\n');
            foreach (SectorDefinition sector in definition.sectors ?? new List<SectorDefinition>())
            {
                text.Append("sector ").Append(sector.id).Append('\n');
                foreach (List<double[]> area in sector.areas)
                    text.Append("area ").Append(string.Join(" ", area.Select(p => N(p[0]) + "," + N(p[1])))).Append('\n');
            }
            return LandMap.Fnv(Encoding.UTF8.GetBytes(text.ToString()));
        }

        // ((Rework F3) The game's heightmap as the game runs (set by Game/Session/CampaignSession; null in the tests
        // and tools): CampaignSim compares a bake's HeightmapHash with it, so a game update that changes the terrain is logged as a stale bake.)
        public static string HeightmapFile;
        private static (string Path, DateTime Written, string Hash) _heightmapHash;

        // The heightmap file's hash (LandMap.FnvFile), once per path and write time; null when there is none or it can't be read.
        public static string HeightmapHashOf(string path)
        {
            try
            {
                if (path == null || !System.IO.File.Exists(path))
                    return null;
                DateTime written = System.IO.File.GetLastWriteTimeUtc(path);
                var last = _heightmapHash;
                if (last.Hash != null && last.Path == path && last.Written == written)
                    return last.Hash;
                string hash = LandMap.FnvFile(path);
                _heightmapHash = (path, written, hash);
                return hash;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        // (The bake's own code, this file: a change to it makes the bake stale.)
        public static string ToolHashOf(string sourceFile) => LandMap.Fnv(Encoding.UTF8.GetBytes(System.IO.File.ReadAllText(sourceFile).Replace("\r\n", "\n")));

        // ---- The bake ----

        // The campaign's sectors filled over its bounds from `heights` (the game's, its straits carved). Throws InvalidDataException for a
        // sector whose areas hold no sea (it would have none of its own).
        public static SectorMap Bake(CampaignDefinition definition, Heightmap heights)
        {
            var timer = Stopwatch.StartNew();
            GeoBounds b = definition.bounds;
            var map = new SectorMap
            {
                Col0 = (int)Math.Floor((b.lonMin + 180) / PixelDeg) - 1,
                Row0 = Math.Max(0, (int)Math.Floor((90 - b.latMax) / PixelDeg) - 1),
            };
            map.Cols = (int)Math.Ceiling((b.lonMax + 180) / PixelDeg) + 1 - map.Col0 + 1;
            map.Rows = Math.Min(WorldRows - 1, (int)Math.Ceiling((90 - b.latMin) / PixelDeg) + 1) - map.Row0 + 1;
            List<SectorDefinition> sectors = definition.sectors ?? new List<SectorDefinition>();
            int cols = map.Cols, rows = map.Rows, size = cols * rows, n = sectors.Count;
            map.SectorIds = sectors.Select(s => s.id).ToArray();
            map.CampaignHash = InputsHash(definition);

            // Sea: two of the four heightmap pixels under 0.
            var sea = new bool[size];
            const double q = Heightmap.PixelDeg / 2;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    GeoPoint at = map.Centre(r, c);
                    int wet = 0;
                    foreach (double dLat in new[] { -q, q })
                        foreach (double dLon in new[] { -q, q })
                            if (heights.At(at.Lat + dLat, at.Lon + dLon) < 0)
                                wet++;
                    sea[r * cols + c] = wet >= 2;
                }

            // The areas' sea, the first listed sector's where two overlap.
            var sector = new int[size];
            for (int i = 0; i < size; i++)
                sector[i] = -1;
            for (int s = 0; s < n; s++)
                foreach (List<double[]> area in sectors[s].areas)
                {
                    double latMin = area.Min(p => p[0]), latMax = area.Max(p => p[0]), lonMin = area.Min(p => p[1]), lonMax = area.Max(p => p[1]);
                    int r0 = Math.Max(0, (int)Math.Floor((90 - latMax) / PixelDeg) - map.Row0), r1 = Math.Min(rows - 1, (int)Math.Ceiling((90 - latMin) / PixelDeg) - map.Row0);
                    int c0 = Math.Max(0, (int)Math.Floor((lonMin + 180) / PixelDeg) - map.Col0), c1 = Math.Min(cols - 1, (int)Math.Ceiling((lonMax + 180) / PixelDeg) - map.Col0);
                    for (int r = r0; r <= r1; r++)
                        for (int c = c0; c <= c1; c++)
                        {
                            int i = r * cols + c;
                            if (sea[i] && sector[i] < 0 && Inside(area, map.Centre(r, c)))
                                sector[i] = s;
                        }
                }
            var seeded = new int[n];
            for (int i = 0; i < size; i++)
                if (sector[i] >= 0)
                    seeded[sector[i]]++;
            for (int s = 0; s < n; s++)
                if (seeded[s] == 0)
                    throw new InvalidDataException($"sector \"{sectors[s].id}\": its areas hold no sea (none of it the first listed sector's).");

            // The rest of the sea by water, then everything else from what is filled.
            Fill(map, sector, i => sea[i]);
            Fill(map, sector, i => true);

            map.Raster = new byte[size];
            map.SeaPixels = new int[n];
            for (int i = 0; i < size; i++)
            {
                map.Raster[i] = (byte)((sector[i] + 1) | (sea[i] ? SeaBit : 0));
                if (sea[i])
                    map.SeaPixels[sector[i]]++;
            }
            map.Labels = LabelPoints(map, sector, sea);
            map.LoadMs = timer.ElapsedMilliseconds;
            return map;
        }

        // Point in polygon (the even-odd rule, in degrees).
        internal static bool Inside(List<double[]> polygon, GeoPoint at)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                double yi = polygon[i][0], xi = polygon[i][1], yj = polygon[j][0], xj = polygon[j][1];
                if (yi > at.Lat != yj > at.Lat && at.Lon < (xj - xi) * (at.Lat - yi) / (yj - yi) + xi)
                    inside = !inside;
            }
            return inside;
        }

        // The pixels with no sector yet that `allowed` lets through take the nearest filled pixel's sector over the allowed ones (a Dijkstra
        // from every filled pixel, 8 neighbours; ties to the lower sector).
        private static void Fill(SectorMap map, int[] sector, Func<int, bool> allowed)
        {
            int cols = map.Cols, rows = map.Rows, size = cols * rows;
            var dist = new double[size];
            var heap = new MinHeap();
            for (int i = 0; i < size; i++)
            {
                dist[i] = sector[i] >= 0 ? 0 : double.MaxValue;
                if (sector[i] >= 0 && Borders(map, sector, i, allowed))
                    heap.Push(0, sector[i], i);
            }
            var cosOf = new double[rows];
            for (int r = 0; r < rows; r++)
                cosOf[r] = Math.Max(0.05, Math.Cos(map.Centre(r, 0).Lat * Math.PI / 180));
            while (heap.Count > 0)
            {
                var (d, s, i) = heap.Pop();
                if (d > dist[i] || sector[i] != s)
                    continue;
                int r = i / cols, c = i % cols;
                for (int dr = -1; dr <= 1; dr++)
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        if (dr == 0 && dc == 0)
                            continue;
                        int nr = r + dr, nc = c + dc;
                        if (nr < 0 || nc < 0 || nr >= rows || nc >= cols)
                            continue;
                        int j = nr * cols + nc;
                        if (!allowed(j) || dist[j] == 0)
                            continue;
                        double dx = dc * cosOf[r], step = Math.Sqrt(dx * dx + dr * dr), nd = d + step;
                        if (nd < dist[j] - 1e-9 || Math.Abs(nd - dist[j]) <= 1e-9 && s < sector[j])
                        {
                            dist[j] = nd;
                            sector[j] = s;
                            heap.Push(nd, s, j);
                        }
                    }
            }
        }

        // A filled pixel next to one the fill may still reach (only those start it: the rest are inside their sector).
        private static bool Borders(SectorMap map, int[] sector, int i, Func<int, bool> allowed)
        {
            int cols = map.Cols, r = i / cols, c = i % cols;
            for (int dr = -1; dr <= 1; dr++)
                for (int dc = -1; dc <= 1; dc++)
                {
                    int nr = r + dr, nc = c + dc;
                    if (nr < 0 || nc < 0 || nr >= map.Rows || nc >= cols)
                        continue;
                    int j = nr * cols + nc;
                    if (sector[j] < 0 && allowed(j))
                        return true;
                }
            return false;
        }

        // Each sector's label point: its sea pixel farthest from land and from the other sectors (a Dijkstra from them; ties to the lower
        // pixel), where its name is written.
        private static GeoPoint[] LabelPoints(SectorMap map, int[] sector, bool[] sea)
        {
            int cols = map.Cols, rows = map.Rows, size = cols * rows, n = map.SectorIds.Length;
            var dist = new double[size];
            var heap = new MinHeap();
            for (int i = 0; i < size; i++)
            {
                bool edge = !sea[i];
                int r = i / cols, c = i % cols;
                if (!edge)
                    for (int dr = -1; dr <= 1 && !edge; dr++)
                        for (int dc = -1; dc <= 1 && !edge; dc++)
                        {
                            int nr = r + dr, nc = c + dc;
                            edge = nr < 0 || nc < 0 || nr >= rows || nc >= cols || sector[nr * cols + nc] != sector[i];
                        }
                dist[i] = edge ? 0 : double.MaxValue;
                if (edge)
                    heap.Push(0, 0, i);
            }
            while (heap.Count > 0)
            {
                var (d, _, i) = heap.Pop();
                if (d > dist[i])
                    continue;
                int r = i / cols, c = i % cols;
                double cos = Math.Max(0.05, Math.Cos(map.Centre(r, 0).Lat * Math.PI / 180));
                for (int dr = -1; dr <= 1; dr++)
                    for (int dc = -1; dc <= 1; dc++)
                    {
                        int nr = r + dr, nc = c + dc;
                        if ((dr == 0 && dc == 0) || nr < 0 || nc < 0 || nr >= rows || nc >= cols)
                            continue;
                        int j = nr * cols + nc;
                        double dx = dc * cos, nd = d + Math.Sqrt(dx * dx + dr * dr);
                        if (nd < dist[j] - 1e-9)
                        {
                            dist[j] = nd;
                            heap.Push(nd, 0, j);
                        }
                    }
            }
            var best = new int[n];
            for (int s = 0; s < n; s++)
                best[s] = -1;
            for (int i = 0; i < size; i++)
                if (sea[i] && (best[sector[i]] < 0 || dist[i] > dist[best[sector[i]]] + 1e-9))
                    best[sector[i]] = i;
            return best.Select(i => i < 0 ? new GeoPoint(0, 0) : map.Centre(i / cols, i % cols)).ToArray();
        }

        // A binary min-heap of (distance, sector, pixel), ordered by all three: the fill is the same on every machine.
        private sealed class MinHeap
        {
            private readonly List<(double D, int S, int I)> _items = new List<(double, int, int)>();

            public int Count => _items.Count;

            private static bool Less((double D, int S, int I) a, (double D, int S, int I) b) =>
                a.D < b.D || a.D == b.D && (a.S < b.S || a.S == b.S && a.I < b.I);

            public void Push(double d, int s, int i)
            {
                _items.Add((d, s, i));
                int k = _items.Count - 1;
                while (k > 0)
                {
                    int parent = (k - 1) / 2;
                    if (!Less(_items[k], _items[parent]))
                        break;
                    (_items[k], _items[parent]) = (_items[parent], _items[k]);
                    k = parent;
                }
            }

            public (double D, int S, int I) Pop()
            {
                var top = _items[0];
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                int k = 0;
                while (true)
                {
                    int l = 2 * k + 1, r = l + 1, m = k;
                    if (l < _items.Count && Less(_items[l], _items[m]))
                        m = l;
                    if (r < _items.Count && Less(_items[r], _items[m]))
                        m = r;
                    if (m == k)
                        break;
                    (_items[k], _items[m]) = (_items[m], _items[k]);
                    k = m;
                }
                return top;
            }
        }

        // ---- The borders the map draws ----

        // The borders between sectors over the sea (pixel sides between two sea pixels of different sectors), chained, simplified and rounded
        // as the land borders (LandBorders), in degrees; A and B the two sectors' ids. Made once per map.
        public static LandBorders.Lines BordersOf(SectorMap map) => Cache.GetValue(map, BuildBorders);

        private static readonly ConditionalWeakTable<SectorMap, LandBorders.Lines> Cache = new ConditionalWeakTable<SectorMap, LandBorders.Lines>();

        private static LandBorders.Lines BuildBorders(SectorMap map)
        {
            var timer = Stopwatch.StartNew();
            int cols = map.Cols, rows = map.Rows;
            var sides = new List<(int Row, int Col, bool Vertical)>();
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    byte v = map.Raster[r * cols + c];
                    if (!IsSea(v))
                        continue;
                    if (c + 1 < cols && map.Raster[r * cols + c + 1] is byte right && IsSea(right) && SectorOf(right) != SectorOf(v))
                        sides.Add((r, c, true));
                    if (r + 1 < rows && map.Raster[(r + 1) * cols + c] is byte down && IsSea(down) && SectorOf(down) != SectorOf(v))
                        sides.Add((r, c, false));
                }
            var lines = new LandBorders.Lines();
            foreach (var (points, closed, first) in LandBorders.Chains(sides))
            {
                var xs = points.Select(p => (double)p.X).ToList();
                var ys = points.Select(p => (double)p.Y).ToList();
                List<int> kept = LandBorders.Simplify(xs, ys, closed, 2 * SimplifyPx);
                xs = kept.Select(k => xs[k] / 2.0).ToList();
                ys = kept.Select(k => ys[k] / 2.0).ToList();
                bool loop = closed && kept.Count >= 3;
                for (int pass = 0; pass < SmoothPasses; pass++)
                    FrontLines.Chaikin(xs, ys, null, loop);
                var (fr, fc, fv) = sides[first];
                int a = SectorOf(map.Raster[fr * cols + fc]), z = SectorOf(fv ? map.Raster[fr * cols + fc + 1] : map.Raster[(fr + 1) * cols + fc]);
                var line = new LandBorders.Line { Closed = loop, A = map.SectorIds[a], B = map.SectorIds[z], Lat = new double[xs.Count], Lon = new double[xs.Count] };
                line.MinLat = line.MinLon = double.MaxValue;
                line.MaxLat = line.MaxLon = double.MinValue;
                for (int k = 0; k < xs.Count; k++)
                {
                    double lon = (map.Col0 + xs[k]) * PixelDeg - 180, lat = 90 - (map.Row0 + ys[k]) * PixelDeg;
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
