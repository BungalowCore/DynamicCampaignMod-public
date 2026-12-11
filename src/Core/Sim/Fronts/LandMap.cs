using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework H1b: the front can move from Spain all the way to Moscow; in any
    // country that is part of the war the land is available) The whole map's land war ground: every belligerent country's land cut into
    // hex cells of about 25 km, neutral land closed to both. The cells are baked data, like the heightmap: the
    // offline tool tools/LandBake turns the Natural Earth borders (1:50m, adjusted to 1972/1985: mod/editor/world/countries.json), the
    // heightmap and campaign.json ("landNations", "landGridOrigin", the bases and key cities, the straits) into two files in the campaign's
    // folder, which this only loads:
    // - land_cells.bin, the cell table: each cell's hex, country, terrain, centre, neighbours, bases, key cities and the ports serving it;
    // - land_raster.bin, the cell under each 0.05° pixel of the heightmap's grid over the campaign's bounds (run-length coded): the O(1)
    //   lookup by place.
    // Both carry the hash of the inputs they were baked from (CampaignInputsHash, and the countries', heightmap's and borders' own): the
    // tests fail when a baked file is out of date, the game logs it. How to run the bake: docs/ARCHITECTURE.md, "Land map".
    // (H1b-1 only loads it: H1b-2 moves the fronts, the garrisons and the combat onto it; H1's FrontMap cells coexist until then.)

    // One cell of the land map: never changed by play (who holds it is the state's business, H1b-2), read from land_cells.bin.
    internal sealed class LandCell
    {
        // Its place in LandMap.Cells (the raster's value less one).
        public int Index;
        // Its hex on the campaign's grid (LandGrid), and its id, "q,r": the same inputs give the same ids, what saves keep. Stable per hex,
        // not per piece of land: a re-bake after a border or heightmap change may add or drop a cell or give a hex's land to
        // another, so a save must keep owners by id and accept ids it doesn't know or lacks (H1b-2). An island cut off in a hex whose
        // cell is another shore's (Fehmarn in Holstein's hex) is a cell of its own in that hex: Part 1, 2 ... ("q,r.1"), by its first pixel.
        public int Q, R, Part;
        public string Id;
        // Its country (landNations' name) and the side that country starts with (each country's cells start with the country's
        // side).
        public string Country, StartSide;
        // Where its land is: the mean of its land pixels' places (on land, unlike its hex's centre on a coast).
        public GeoPoint Centre;
        // As H1 (FrontMap) reads the ground: its land's mean height, its relief (highest less lowest), and the terrain from them.
        public FrontTerrain Terrain;
        public int MeanHeightM, ReliefM;
        // Its land pixels (0.05° each) in the raster.
        public int LandPixels;
        // Sea next to its land (a landing beach); a base or a key city in it.
        public bool Coast, Urban;
        // Its neighbours across land only (pixels touching: never across sea, a carved strait stays sea).
        public LandCell[] Neighbours = Array.Empty<LandCell>();
        // The bases in it (ids, by campaign.json's order) and its key cities (names).
        public string[] BaseIds = Array.Empty<string>(), Cities = Array.Empty<string>();
        // (A coast's) The ports (ports and naval bases, of any side: the holder now decides whose army they feed) within ServeNm along
        // its own coast, nearest first: what supplies it (H1b-2).
        public LandPort[] Ports = Array.Empty<LandPort>();

        public override string ToString() => $"{Id} {Country} {Terrain}{(Coast ? " coast" : "")}{(Urban ? " urban" : "")} {StartSide}";
    }

    internal readonly struct LandPort
    {
        public readonly string BaseId;
        public readonly double DistanceNm;

        public LandPort(string baseId, double distanceNm)
        {
            BaseId = baseId;
            DistanceNm = distanceNm;
        }

        public override string ToString() => $"{BaseId} {DistanceNm:0} nm";
    }

    // A country of the land map: its name and start side (a belligerent: a neutral has no cells and isn't listed), its cells' count.
    internal sealed class LandCountry
    {
        public string Name, Side;
        public int Cells;
    }

    // (Rework H1b) The campaign's one fixed hex grid: pointy-top hexes CellKm from centre to centre on a Lambert azimuthal equal-area
    // projection centred on campaign.json's "landGridOrigin" (every cell the same area, about 541 km², wherever it is; their shape
    // stretched by up to a third at 60° from the origin: the Pacific's Siberian edge, the Atlantic's US coast). Axial coordinates as H1's
    // (r grows northward, FrontMap.Directions). Longitudes as the campaign counts them (continuous past 180 in the Pacific).
    internal readonly struct LandGrid
    {
        public const double CellKm = 25, EarthKm = 6371.0088;
        private static readonly double Sqrt3 = Math.Sqrt(3);
        public readonly double OriginLat, OriginLon;
        private readonly double _sin0, _cos0, _size;

        public LandGrid(double originLat, double originLon)
        {
            OriginLat = originLat;
            OriginLon = originLon;
            _sin0 = Math.Sin(originLat * Math.PI / 180);
            _cos0 = Math.Cos(originLat * Math.PI / 180);
            // (A hex's size, centre to corner: CellKm between neighbours' centres is size × √3.)
            _size = CellKm / Sqrt3;
        }

        // The projection (km east and north of the origin).
        public (double X, double Y) ToXY(double lat, double lon)
        {
            double phi = lat * Math.PI / 180, dl = (lon - OriginLon) * Math.PI / 180;
            double sinP = Math.Sin(phi), cosP = Math.Cos(phi), cosL = Math.Cos(dl);
            double k = Math.Sqrt(2 / Math.Max(1e-12, 1 + _sin0 * sinP + _cos0 * cosP * cosL));
            return (EarthKm * k * cosP * Math.Sin(dl), EarthKm * k * (_cos0 * sinP - _sin0 * cosP * cosL));
        }

        public GeoPoint ToGeo(double x, double y)
        {
            double rho = Math.Sqrt(x * x + y * y);
            if (rho < 1e-9)
                return new GeoPoint(OriginLat, OriginLon);
            double c = 2 * Math.Asin(Math.Min(1, rho / (2 * EarthKm))), sinC = Math.Sin(c), cosC = Math.Cos(c);
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, cosC * _sin0 + y * sinC * _cos0 / rho))) * 180 / Math.PI;
            double lon = OriginLon + Math.Atan2(x * sinC, rho * _cos0 * cosC - y * _sin0 * sinC) * 180 / Math.PI;
            return new GeoPoint(lat, lon);
        }

        public (int Q, int R) HexAt(double lat, double lon)
        {
            var (x, y) = ToXY(lat, lon);
            double q = (Sqrt3 / 3 * x - y / 3) / _size, r = 2.0 / 3 * y / _size;
            // (Cube rounding: the nearest hex centre, as FrontMap's.)
            double s = -q - r;
            double rq = Math.Round(q), rr = Math.Round(r), rs = Math.Round(s);
            double dq = Math.Abs(rq - q), dr = Math.Abs(rr - r), ds = Math.Abs(rs - s);
            if (dq > dr && dq > ds)
                rq = -rr - rs;
            else if (dr > ds)
                rr = -rq - rs;
            return ((int)rq, (int)rr);
        }

        public GeoPoint Centre(int q, int r) => ToGeo(_size * Sqrt3 * (q + r / 2.0), _size * 1.5 * r);

        public static string IdOf(int q, int r, int part = 0) =>
            q.ToString(CultureInfo.InvariantCulture) + "," + r.ToString(CultureInfo.InvariantCulture) + (part > 0 ? "." + part.ToString(CultureInfo.InvariantCulture) : "");
    }

    internal sealed class LandMap
    {
        public const string TableFile = "land_cells.bin", RasterFile = "land_raster.bin";
        // The files' layout, and the bake's rules (LandBake): either changed, every campaign is baked again (the inputs' hash carries both).
        public const int FormatVersion = 1, RulesVersion = 1;
        // The raster's pixels: the heightmap's (Heightmap.PixelDeg), counted from 90N and 180W as its.
        public const double PixelDeg = Heightmap.PixelDeg;
        private const int WorldCols = 7200;
        // (E.g. 150 nm by land-adjacent coast.) How far along its coast a port serves a coastal cell.
        public const double ServeNm = 150;
        // (The bake's rules, LandBaker.cs, kept here so that the inputs' hash carries them: a rule changed makes every
        // bake stale.) A hex's least share of its country's land to be a cell; land off every border polygon given its neighbour's
        // country up to FillPixels away; a pixel off its hex's cell flooded to its country's nearest cell up to FloodPixels; a base or
        // city snapped to land up to SnapPixels; at most MostPorts ports a cell.
        public const double MinLandShare = 0.2;
        public const int FillPixels = 4, FloodPixels = 6, SnapPixels = 3, MostPorts = 8;
        // The bake's own sources, hashed into its ToolHash (ToolSources: the tests compare it).
        // (And the borders' chaining and simplifying, LandBorders.cs, from the tool's folder.)
        // ((Campaign editor on the globe) The bake moved into Core (LandBaker): its sources by their path from the repository.
        // The mod has no sources at run time, so a bake carries BakerHash, which LandMapTests pins to ToolHashOf(the repository): change a
        // source and the test gives the new value to put here, then bake the shipped campaigns again.)
        public static readonly string[] ToolSources = { "src/Core/Sim/Fronts/LandBaker.cs", "src/Core/Geo/Shapefile.cs", "src/Core/Sim/Fronts/LandBorders.cs" };
        public const string BakerHash = "9e451d0b203e30dc";
        // ((Campaign editor on the globe) What a player can do about a bake that is missing, damaged or stale: the editor's save
        // bakes again (EditorApi.Save; a campaign of the mod's own through its copy). The words live here, outside the bakes' hashed sources
        // (ToolSources, SectorMap.cs), so that changing them never makes every shipped bake stale.)
        public const string BakeAgain = "open the campaign in the Campaign Editor and save it, which bakes it again";
        private static readonly byte[] TableMagic = Encoding.ASCII.GetBytes("DCMLAND1"), RasterMagic = Encoding.ASCII.GetBytes("DCMLRAS1");

        // The hashes of what it was baked from: campaign.json's part (CampaignInputsHash), mod/editor/world/countries.json, the heightmap,
        // the Natural Earth borders (mod/editor/world), the bake's sources (ToolSources: BakerHash); and the bake's note.
        public string CampaignHash, CountriesHash, HeightmapHash, BordersHash, ToolHash, Note;
        public LandGrid Grid;
        // The raster's window: its first column and row on the world's 0.05° grid (the column may run past 7200 in the Pacific), its size.
        public int Col0, Row0, Cols, Rows;
        public readonly List<LandCountry> Countries = new List<LandCountry>();
        // By (R, Q): south to north, west to east; then the islands of a Part of their own (LandCell.Part).
        public readonly List<LandCell> Cells = new List<LandCell>();
        private readonly Dictionary<string, LandCell> _byId = new Dictionary<string, LandCell>();
        // The cell under each pixel (index + 1, 0 none): 16 bits while the cells fit, else 32.
        private ushort[] _raster16;
        private int[] _raster32;
        // How long loading took (ms) and about how much memory it holds (bytes): logged by the game, a test keeps them in budget.
        public long LoadMs, Bytes;
        // The countries' borders (LandBorders: land_borders.bin, baked with the cells; none when the file is missing or of
        // another bake, said in BordersNote: the map then draws none).
        public readonly List<LandBorder> Borders = new List<LandBorder>();
        public string BordersNote;

        public LandCell Cell(string id) => id != null && _byId.TryGetValue(id, out LandCell cell) ? cell : null;

        // ((1.0.1 portfield) Each base on a land cell and the cell that decides it: its own baked cell, but an airfield sharing a port
        // (CampaignDefinition.ColocatedPort) its port's, the two one place on the land war (FrontOutcomes, LandBattle's values).)
        public Dictionary<string, LandCell> BaseCells(CampaignDefinition definition)
        {
            var cells = new Dictionary<string, LandCell>();
            foreach (LandCell cell in Cells)
                foreach (string id in cell.BaseIds)
                    cells[id] = cell;
            foreach (BaseDefinition field in definition.bases.Where(b => b.kind == BaseKind.AirBase))
                if (definition.ColocatedPort(field) is BaseDefinition port && cells.TryGetValue(port.id, out LandCell portCell))
                    cells[field.id] = portCell;
            return cells;
        }

        public LandCountry Country(string name) => Countries.FirstOrDefault(c => c.Name == name);

        // The cell at a point (O(1): its pixel), or null (sea, neutral land, off the map). A longitude a turn off the campaign's count is
        // found too, as the heightmap's.
        public LandCell CellAt(double lat, double lon)
        {
            int value = ValueAt(lat, lon);
            return value > 0 ? Cells[value - 1] : null;
        }

        private int ValueAt(double lat, double lon)
        {
            int col = (int)Math.Floor((lon + 180) / PixelDeg) - Col0, row = (int)Math.Floor((90 - lat) / PixelDeg) - Row0;
            if (col < 0)
                col += WorldCols;
            else if (col >= Cols)
                col -= WorldCols;
            if (col < 0 || row < 0 || col >= Cols || row >= Rows)
                return 0;
            return _raster16 != null ? _raster16[row * Cols + col] : _raster32[row * Cols + col];
        }

        // (Rework H4: the front line drawn from the raster, FrontLines) The raster's value at a pixel of its window (the cell's index + 1, 0
        // none); 0 off the window.
        internal int RasterValue(int row, int col)
        {
            if (col < 0 || row < 0 || col >= Cols || row >= Rows)
                return 0;
            return _raster16 != null ? _raster16[row * Cols + col] : _raster32[row * Cols + col];
        }

        // The cell nearest a point within `nm` (the point's own first): a base on the shore, a landing just off the beach. Null if none.
        public LandCell NearestCell(double lat, double lon, double nm)
        {
            if (CellAt(lat, lon) is LandCell here)
                return here;
            int reach = (int)Math.Ceiling(nm / 60 / PixelDeg / Math.Max(0.1, Math.Cos(lat * Math.PI / 180)));
            LandCell best = null;
            double bestNm = nm;
            var at = new GeoPoint(lat, lon);
            int rowSpan = (int)Math.Ceiling(nm / 60 / PixelDeg);
            for (int dr = -rowSpan; dr <= rowSpan; dr++)
                for (int dc = -reach; dc <= reach; dc++)
                {
                    double plat = lat + dr * PixelDeg, plon = lon + dc * PixelDeg;
                    if (CellAt(plat, plon) is not LandCell cell)
                        continue;
                    double d = GeoPoint.DistanceNm(at, new GeoPoint(plat, plon));
                    if (best == null ? d <= bestNm : d < bestNm || d == bestNm && cell.Index < best.Index)
                    {
                        best = cell;
                        bestNm = d;
                    }
                }
            return best;
        }

        // The ports serving a coastal cell held by `holderOf` as `sideId` (nearest first): those of its own coast within ServeNm the side
        // holds now.
        public IEnumerable<LandPort> PortsServing(LandCell cell, string sideId, Func<string, string> holderOf) =>
            cell == null ? Enumerable.Empty<LandPort>() : cell.Ports.Where(p => holderOf(p.BaseId) == sideId);

        // A side's cells at the start.
        public IEnumerable<LandCell> CellsOf(string sideId) => Cells.Where(c => c.StartSide == sideId);

        public string Summary() =>
            $"land map: {Cells.Count} cells ({string.Join(", ", Countries.GroupBy(c => c.Side).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Sum(c => c.Cells)}"))}), "
            + $"loaded in {LoadMs} ms, about {Bytes / (1024 * 1024.0):0.0} MB";

        // ---- Loading ----

        // (One kept: the tests and a save loaded again share it; it never changes once loaded.)
        private static (string Folder, DateTime Written, LandMap Map) _last;

        // The campaign's land map, or null when its folder has no baked files (a campaign without land: the tests' fixture, Red Storm
        // Rising). Throws InvalidDataException on a damaged or mismatched file.
        public static LandMap For(CampaignDefinition definition)
        {
            string folder = definition?.FilePath != null ? Path.GetDirectoryName(definition.FilePath) : null;
            if (folder == null || !File.Exists(Path.Combine(folder, TableFile)) || !File.Exists(Path.Combine(folder, RasterFile)))
                return null;
            DateTime written = File.GetLastWriteTimeUtc(Path.Combine(folder, TableFile));
            var last = _last;
            if (last.Map != null && last.Folder == folder && last.Written == written)
                return last.Map;
            LandMap map = Load(folder);
            _last = (folder, written, map);
            return map;
        }

        public static LandMap Load(string folder)
        {
            var timer = Stopwatch.StartNew();
            var map = new LandMap();
            // (Whatever is wrong with a file (cut short, a count or an index out of range) is an InvalidDataException, which the
            // sim catches: the campaign starts without its land map, logged, rather than not at all.)
            string reading = TableFile;
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(Path.Combine(folder, TableFile)), Encoding.UTF8))
                    map.ReadTable(reader);
                reading = RasterFile;
                using (var reader = new BinaryReader(new BufferedStream(File.OpenRead(Path.Combine(folder, RasterFile)), 1 << 16), Encoding.UTF8))
                    map.ReadRaster(reader);
            }
            catch (Exception e) when (e is EndOfStreamException || e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException
                                      || e is OutOfMemoryException || e is FormatException || e is DecoderFallbackException)
            {
                throw new InvalidDataException($"{reading} is damaged ({e.GetType().Name}: {e.Message}): {BakeAgain}.", e);
            }
            // (The borders: optional (an older bake has none); a damaged or stale file only loses the borders, said.)
            string borders = Path.Combine(folder, LandBorders.File);
            if (!File.Exists(borders))
                map.BordersNote = $"no {LandBorders.File}: no country borders drawn ({BakeAgain})";
            else
                try
                {
                    LandBorders.Read(folder, map);
                }
                catch (Exception e) when (e is InvalidDataException || e is EndOfStreamException || e is IOException || e is DecoderFallbackException)
                {
                    map.Borders.Clear();
                    map.BordersNote = $"{LandBorders.File} not read ({e.Message}): no country borders drawn";
                }
            map.LoadMs = timer.ElapsedMilliseconds;
            map.Bytes = (map._raster16 != null ? 2L * map._raster16.Length : 4L * map._raster32.Length)
                        + map.Cells.Sum(c => 160L + 8L * c.Neighbours.Length + 40L * (c.BaseIds.Length + c.Cities.Length + c.Ports.Length) + 2L * c.Id.Length)
                        + map.Borders.Sum(b => 64L + 8L * b.X2.Length);
            return map;
        }

        private static void Expect(BinaryReader reader, byte[] magic, string file)
        {
            byte[] read = reader.ReadBytes(magic.Length);
            if (!read.SequenceEqual(magic))
                throw new InvalidDataException($"{file} is not a land map file.");
            int version = reader.ReadInt32();
            if (version != FormatVersion)
                throw new InvalidDataException($"{file} is of format {version}, this mod reads {FormatVersion}: {BakeAgain}.");
        }

        private void ReadTable(BinaryReader reader)
        {
            Expect(reader, TableMagic, TableFile);
            CampaignHash = reader.ReadString();
            CountriesHash = reader.ReadString();
            HeightmapHash = reader.ReadString();
            BordersHash = reader.ReadString();
            ToolHash = reader.ReadString();
            Note = reader.ReadString();
            Grid = new LandGrid(reader.ReadDouble(), reader.ReadDouble());
            Col0 = reader.ReadInt32();
            Row0 = reader.ReadInt32();
            Cols = reader.ReadInt32();
            Rows = reader.ReadInt32();
            if (Cols <= 0 || Rows <= 0 || Rows > 3600 || Cols > 2 * WorldCols)
                throw new InvalidDataException($"{TableFile} is damaged (a raster of {Cols} x {Rows}).");
            int countries = reader.ReadInt32();
            if (countries < 0 || countries > ushort.MaxValue)
                throw new InvalidDataException($"{TableFile} is damaged ({countries} countries).");
            for (int i = 0; i < countries; i++)
                Countries.Add(new LandCountry { Name = reader.ReadString(), Side = reader.ReadString() });
            int count = reader.ReadInt32();
            if (count < 0 || count > Cols * Rows)
                throw new InvalidDataException($"{TableFile} is damaged ({count} cells).");
            var neighbours = new int[count][];
            for (int i = 0; i < count; i++)
            {
                var cell = new LandCell { Index = i, Q = reader.ReadInt32(), R = reader.ReadInt32(), Part = reader.ReadByte() };
                cell.Id = LandGrid.IdOf(cell.Q, cell.R, cell.Part);
                int countryIndex = reader.ReadUInt16();
                if (countryIndex >= Countries.Count)
                    throw new InvalidDataException($"{TableFile} is damaged (cell {cell.Id}'s country {countryIndex} of {Countries.Count}).");
                LandCountry country = Countries[countryIndex];
                country.Cells++;
                cell.Country = country.Name;
                cell.StartSide = country.Side;
                cell.Terrain = (FrontTerrain)reader.ReadByte();
                byte flags = reader.ReadByte();
                cell.Coast = (flags & 1) != 0;
                cell.Urban = (flags & 2) != 0;
                cell.MeanHeightM = reader.ReadInt16();
                cell.ReliefM = reader.ReadInt16();
                cell.LandPixels = reader.ReadInt32();
                cell.Centre = new GeoPoint(reader.ReadSingle(), reader.ReadSingle());
                var next = neighbours[i] = new int[reader.ReadByte()];
                for (int k = 0; k < next.Length; k++)
                    next[k] = reader.ReadInt32();
                cell.BaseIds = ReadStrings(reader);
                cell.Cities = ReadStrings(reader);
                cell.Ports = new LandPort[reader.ReadByte()];
                for (int k = 0; k < cell.Ports.Length; k++)
                    cell.Ports[k] = new LandPort(reader.ReadString(), reader.ReadSingle());
                Cells.Add(cell);
                _byId[cell.Id] = cell;
            }
            for (int i = 0; i < count; i++)
            {
                if (neighbours[i].Any(n => n < 0 || n >= count || n == i))
                    throw new InvalidDataException($"{TableFile} is damaged (cell {Cells[i].Id}'s neighbours).");
                Cells[i].Neighbours = neighbours[i].Select(n => Cells[n]).ToArray();
            }
        }

        private static string[] ReadStrings(BinaryReader reader)
        {
            int n = reader.ReadByte();
            if (n == 0)
                return Array.Empty<string>();
            var list = new string[n];
            for (int i = 0; i < n; i++)
                list[i] = reader.ReadString();
            return list;
        }

        private void ReadRaster(BinaryReader reader)
        {
            Expect(reader, RasterMagic, RasterFile);
            if (reader.ReadString() != CampaignHash || reader.ReadInt32() != Col0 || reader.ReadInt32() != Row0 || reader.ReadInt32() != Cols || reader.ReadInt32() != Rows)
                throw new InvalidDataException($"{RasterFile} and {TableFile} are of different bakes: {BakeAgain}.");
            int size = Cols * Rows;
            bool small = Cells.Count < ushort.MaxValue;
            if (small)
                _raster16 = new ushort[size];
            else
                _raster32 = new int[size];
            // (Runs of one value along each row: value, then length, both 7-bit varints.)
            int at = 0;
            while (at < size)
            {
                int value = ReadVarint(reader), run = ReadVarint(reader);
                if (run <= 0 || at + run > size || value > Cells.Count)
                    throw new InvalidDataException($"{RasterFile} is damaged: {BakeAgain}.");
                if (value != 0)
                {
                    if (small)
                        for (int k = 0; k < run; k++)
                            _raster16[at + k] = (ushort)value;
                    else
                        for (int k = 0; k < run; k++)
                            _raster32[at + k] = value;
                }
                at += run;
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
            }
        }

        // ---- Baking (tools/LandBake writes through these: one layout, read and written here) ----

        // Writes the two files: the cells (their Index their place in `cells`), the raster (`raster[row * cols + col]` the cell's index + 1,
        // 0 none) over the window.
        public static void Write(string folder, LandMap map, int[] raster)
        {
            using (var writer = new BinaryWriter(File.Create(Path.Combine(folder, TableFile)), Encoding.UTF8))
            {
                writer.Write(TableMagic);
                writer.Write(FormatVersion);
                writer.Write(map.CampaignHash);
                writer.Write(map.CountriesHash);
                writer.Write(map.HeightmapHash);
                writer.Write(map.BordersHash);
                writer.Write(map.ToolHash ?? "");
                writer.Write(map.Note ?? "");
                writer.Write(map.Grid.OriginLat);
                writer.Write(map.Grid.OriginLon);
                writer.Write(map.Col0);
                writer.Write(map.Row0);
                writer.Write(map.Cols);
                writer.Write(map.Rows);
                writer.Write(map.Countries.Count);
                foreach (LandCountry country in map.Countries)
                {
                    writer.Write(country.Name);
                    writer.Write(country.Side);
                }
                writer.Write(map.Cells.Count);
                foreach (LandCell cell in map.Cells)
                {
                    writer.Write(cell.Q);
                    writer.Write(cell.R);
                    writer.Write((byte)cell.Part);
                    writer.Write((ushort)map.Countries.FindIndex(c => c.Name == cell.Country));
                    writer.Write((byte)cell.Terrain);
                    writer.Write((byte)((cell.Coast ? 1 : 0) | (cell.Urban ? 2 : 0)));
                    writer.Write((short)Math.Max(short.MinValue, Math.Min(short.MaxValue, cell.MeanHeightM)));
                    writer.Write((short)Math.Max(short.MinValue, Math.Min(short.MaxValue, cell.ReliefM)));
                    writer.Write(cell.LandPixels);
                    writer.Write((float)cell.Centre.Lat);
                    writer.Write((float)cell.Centre.Lon);
                    writer.Write((byte)cell.Neighbours.Length);
                    foreach (LandCell next in cell.Neighbours)
                        writer.Write(next.Index);
                    WriteStrings(writer, cell.BaseIds);
                    WriteStrings(writer, cell.Cities);
                    writer.Write((byte)cell.Ports.Length);
                    foreach (LandPort port in cell.Ports)
                    {
                        writer.Write(port.BaseId);
                        writer.Write((float)port.DistanceNm);
                    }
                }
            }
            using (var writer = new BinaryWriter(new BufferedStream(File.Create(Path.Combine(folder, RasterFile)), 1 << 16), Encoding.UTF8))
            {
                writer.Write(RasterMagic);
                writer.Write(FormatVersion);
                writer.Write(map.CampaignHash);
                writer.Write(map.Col0);
                writer.Write(map.Row0);
                writer.Write(map.Cols);
                writer.Write(map.Rows);
                for (int row = 0; row < map.Rows; row++)
                {
                    int start = row * map.Cols, end = start + map.Cols;
                    for (int i = start; i < end;)
                    {
                        int value = raster[i], run = 1;
                        while (i + run < end && raster[i + run] == value)
                            run++;
                        WriteVarint(writer, value);
                        WriteVarint(writer, run);
                        i += run;
                    }
                }
            }
            // (The countries' borders beside them.)
            LandBorders.Write(folder, map);
        }

        private static void WriteStrings(BinaryWriter writer, string[] list)
        {
            writer.Write((byte)list.Length);
            foreach (string s in list)
                writer.Write(s);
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

        // The hash of campaign.json's part of the bake: the bounds, the grid's origin, the straits (carved into the heightmap), whose each
        // country's land is, the bases' places and kinds (not their sides: who holds a port is play's business), the key cities' places,
        // and the format and the rules. The game checks it as it loads (an out-of-date bake logged), the tests too.
        public static string CampaignInputsHash(CampaignDefinition definition)
        {
            var text = new StringBuilder();
            string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
            text.Append("format ").Append(FormatVersion).Append(" rules ").Append(RulesVersion).Append('\n');
            // (The rules' numbers: a change to any makes the bake stale.)
            text.Append("cell ").Append(N(LandGrid.CellKm)).Append(" share ").Append(N(MinLandShare)).Append(" fill ").Append(FillPixels).Append(" flood ").Append(FloodPixels)
                .Append(" snap ").Append(SnapPixels).Append(" ports ").Append(MostPorts).Append(" serve ").Append(N(ServeNm)).Append(" terrain ")
                .Append(FrontMap.MountainMeanM).Append(' ').Append(FrontMap.MountainReliefM).Append(' ').Append(FrontMap.HillMeanM).Append(' ').Append(FrontMap.HillReliefM).Append('\n');
            text.Append("bounds ").Append(N(definition.bounds.latMin)).Append(' ').Append(N(definition.bounds.latMax)).Append(' ')
                .Append(N(definition.bounds.lonMin)).Append(' ').Append(N(definition.bounds.lonMax)).Append('\n');
            if (definition.landGridOrigin?.Length == 2)
                text.Append("origin ").Append(N(definition.landGridOrigin[0])).Append(' ').Append(N(definition.landGridOrigin[1])).Append('\n');
            // ((1.0.1 package 7) Only the straits that cut the land: a sea passage with a land link (StraitDefinition.landLink) leaves the cells as they are.)
            foreach (StraitDefinition strait in StraitDefinition.ForLand(definition.straits))
                text.Append("strait ").Append(string.Join(" ", strait.points.Select(p => N(p[0]) + "," + N(p[1])))).Append('\n');
            foreach (var land in (definition.landNations ?? new Dictionary<string, string>()).OrderBy(l => l.Key, StringComparer.Ordinal))
                text.Append("land ").Append(land.Key).Append('=').Append(land.Value).Append('\n');
            foreach (BaseDefinition b in definition.bases)
                text.Append("base ").Append(b.id).Append(' ').Append(b.kind).Append(' ').Append(N(b.lat)).Append(',').Append(N(b.lon)).Append('\n');
            foreach (KeyCityDefinition city in definition.AllKeyCities())
                text.Append("city ").Append(city.name).Append(' ').Append(N(city.lat)).Append(',').Append(N(city.lon)).Append('\n');
            return Fnv(Encoding.UTF8.GetBytes(text.ToString()));
        }

        // FNV-1a, 64 bits, as hex: a file's or a text's fingerprint (not a security hash: it only tells a stale bake).
        public static string Fnv(byte[] data) => Fnv(new[] { data });

        public static string Fnv(IEnumerable<byte[]> parts)
        {
            ulong hash = 14695981039346656037UL;
            foreach (byte[] data in parts)
                foreach (byte b in data)
                {
                    hash ^= b;
                    hash *= 1099511628211UL;
                }
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        public static string FnvFile(string path)
        {
            ulong hash = 14695981039346656037UL;
            var buffer = new byte[1 << 20];
            using (var file = File.OpenRead(path))
            {
                int n;
                while ((n = file.Read(buffer, 0, buffer.Length)) > 0)
                    for (int i = 0; i < n; i++)
                    {
                        hash ^= buffer[i];
                        hash *= 1099511628211UL;
                    }
            }
            return hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        // A text file's hash with its line ends as "\n" (a checkout on Windows doesn't make a bake stale).
        public static string FnvText(string path) => Fnv(Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\r\n", "\n")));

        // The bake's sources (ToolSources under `repoFolder`), as one hash.
        public static string ToolHashOf(string repoFolder) =>
            Fnv(ToolSources.Select(f => Encoding.UTF8.GetBytes(f + "\n" + File.ReadAllText(Path.Combine(repoFolder, f)).Replace("\r\n", "\n"))));

        // The baking tool's own: adds a cell (its Index set), and indexes it.
        internal void Add(LandCell cell)
        {
            cell.Index = Cells.Count;
            cell.Id = LandGrid.IdOf(cell.Q, cell.R, cell.Part);
            Cells.Add(cell);
            _byId[cell.Id] = cell;
        }
    }
}
