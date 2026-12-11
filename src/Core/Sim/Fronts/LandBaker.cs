using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework H1b: baked data) One campaign's land bake: the countries' borders rasterised on the
    // heightmap's 0.05° pixels over the campaign's bounds, each pixel's country, the hexes of the campaign's grid (LandGrid) kept as cells,
    // their neighbours, terrain, bases, key cities and serving ports; written through LandMap.Write. The rules, in order:
    // 1. A pixel is land where the heightmap is at or above 0 m (the campaign's straits carved first, as NavGrid's: the Bosporus stays sea; only
    //    those that cut the land, LandHeights: a sea passage with a land link, the Kanmon, is not carved).
    //    Its country is the border polygon its centre falls in; land just outside every polygon (the 1:50m coast against the heightmap's)
    //    takes the country of the land next to it, up to FillPixels away.
    // 2. A hex is a cell when its most common country (by land pixels, every country counted, neutrals too) is a belligerent one and covers
    //    at least MinLandShare of the hex (as H1's FrontMap); and whatever its land, when a base or key city stands on a belligerent pixel in
    //    it (that pixel's country). Neutral land is never a cell (closed to both).
    // 3. Each belligerent pixel joins the cell of its own hex if that cell is of its country; else (a border or coast cutting the hex) the
    //    nearest cell of its own country by land, up to FloodPixels away; else none. So a cell cut by a border is one country's, and each
    //    country keeps its land up to the border. A hex across a strait or a bay keeps only its largest piece of land (side by side, not
    //    corner to corner), the other shore's land flooded likewise to that shore's cells: no cell spans water. An island the flood can't
    //    reach is a cell of its own (its hex's next Part) when it holds MinLandShare of the hex or a base or a key city; else no cell.
    // 4. Neighbours: cells whose pixels touch (side by side): never across sea.
    // 5. Terrain as FrontMap's (mean height and relief of its land pixels); coast: a pixel of it next to the sea.
    // 6. Bases and key cities: the cell at their place, or the nearest within SnapPixels (a base on the shore). Urban: either in it.
    // 7. Ports: each port or naval base in a cell serves the coastal cells within LandMap.ServeNm along its coast (from cell to neighbouring
    //    coastal cell, centre to centre), nearest first, at most MostPorts each.
    // 8. The countries' borders: every pixel side between two land pixels of different countries (rule 1's, neutrals too), chained
    //    and simplified (LandBorders), written to land_borders.bin.
    // ((Campaign editor on the globe) Out of tools/LandBake into Core, so that the game bakes a campaign its editor saved, with
    // no step left to a developer. The world data it reads (the Natural Earth countries and countries.json) ships in mod/editor/world;
    // BakeCampaign is the one entry, tools/LandBake and the editor's save both call it.)
    internal sealed class LandBaker
    {
        // The world data's files in its folder (mod/editor/world).
        public const string BordersFile = "ne_50m_admin_0_countries.shp", CountriesFile = "countries.json";

        // ((1.0.1 package 7: the rule in the bake's hashed sources) The heightmap the bake reads: the game's over the
        // campaign's bounds, the straits that cut the land carved (StraitDefinition.ForLand: not one with a land link, StraitDefinition.landLink).
        // Every caller of BakeCampaign passes this one (tools/LandBake, the editor's save and its new campaign).
        public static Heightmap LandHeights(CampaignDefinition campaign, string heightmap) =>
            Heightmap.Load(campaign.bounds, heightmap).Carve(StraitDefinition.ForLand(campaign.straits));

        // (One reading of the world data a folder, kept: 2.4 MB of shapes read in about half a second, the same for every bake. Read again
        // when a file of it is written since.)
        private sealed class World
        {
            public string Folder;
            public DateTime Written;
            public List<ShapeFeature> Features;
            public string CountriesFile, CountriesHash, BordersHash, Note;
        }

        private static readonly object WorldLock = new object();
        private static World _world;

        private static World WorldOf(string worldFolder)
        {
            string folder = Path.GetFullPath(worldFolder), shp = Path.Combine(folder, BordersFile), dbf = Path.ChangeExtension(shp, ".dbf");
            string countries = Path.Combine(folder, CountriesFile);
            foreach (string file in new[] { shp, dbf, countries })
                if (!File.Exists(file))
                    throw new FileNotFoundException($"the land bake's world data has no {Path.GetFileName(file)} (in {folder}).", file);
            DateTime written = new[] { shp, dbf, countries }.Select(File.GetLastWriteTimeUtc).Max();
            lock (WorldLock)
            {
                if (_world != null && string.Equals(_world.Folder, folder, StringComparison.OrdinalIgnoreCase) && _world.Written == written)
                    return _world;
                string versionFile = Path.ChangeExtension(shp, ".VERSION.txt");
                string version = File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : "?";
                _world = new World
                {
                    Folder = folder, Written = written, Features = Shapefile.Read(shp), CountriesFile = countries,
                    CountriesHash = LandMap.FnvText(countries), BordersHash = LandMap.Fnv(new[] { File.ReadAllBytes(shp), File.ReadAllBytes(dbf) }),
                    Note = $"LandBake rules {LandMap.RulesVersion}, Natural Earth 1:50m admin-0 {version}",
                };
                return _world;
            }
        }

        // The hashes a bake from this world data carries (countries.json's, the borders'): what a baked file is compared with to tell it
        // is stale.
        public static (string Countries, string Borders) WorldHashes(string worldFolder)
        {
            World world = WorldOf(worldFolder);
            return (world.CountriesHash, world.BordersHash);
        }

        // The country names a campaign's "landNations" may give (countries.json's, then every other Natural Earth ADMIN name).
        public static List<string> CountryNamesOf(string worldFolder)
        {
            World world = WorldOf(worldFolder);
            return new LandBaker(world.Features, world.CountriesFile).CountryNames.ToList();
        }

        // THE entry: the campaign's land baked from its definition, the heightmap (its straits carved: the caller's, as NavGrid's), the
        // heightmap file's hash and the world data, and written into `folder` (land_cells.bin, land_raster.bin, land_borders.bin) unless
        // it is null. Throws InvalidDataException when the campaign can't be baked ("landNations" naming no country); then nothing is
        // written. Returns the bake, for a report.
        public static LandBaker BakeCampaign(CampaignDefinition campaign, Heightmap heights, string heightmapHash, string worldFolder, string folder)
        {
            World world = WorldOf(worldFolder);
            var bake = new LandBaker(world.Features, world.CountriesFile);
            bake.Bake(campaign, heights, world.CountriesHash, heightmapHash, world.BordersHash, world.Note);
            // ((Campaign editor on the globe) The bake's code as a constant pinned by a test to its sources: the mod has no sources to hash
            // at run time.)
            bake.Map.ToolHash = LandMap.BakerHash;
            if (folder != null)
                LandMap.Write(folder, bake.Map, bake.Raster);
            return bake;
        }

        // (The rules' numbers live in LandMap, so that the inputs' hash carries them.)
        public const double MinLandShare = LandMap.MinLandShare;
        public const int FillPixels = LandMap.FillPixels, FloodPixels = LandMap.FloodPixels, SnapPixels = LandMap.SnapPixels, MostPorts = LandMap.MostPorts;
        private const double Px = LandMap.PixelDeg;
        private const int WorldCols = 7200;

        // A country of the bake (countries.json, or a Natural Earth country of its own).
        private sealed class Country
        {
            public int Index;
            public string Name;
            public HashSet<string> Codes = new HashSet<string>();
            public TerritoryDefinition Inside;
            public double DropNorthOf = double.NaN;
            // The campaign's side, null for a neutral.
            public string Side;
        }

        private readonly List<ShapeFeature> _features;
        private readonly List<Country> _countries = new List<Country> { null };
        // Natural Earth code -> the countries made of it (more than one: an "inside" split).
        private readonly Dictionary<string, List<Country>> _byCode = new Dictionary<string, List<Country>>();
        public readonly List<string> Log = new List<string>();

        public LandBaker(List<ShapeFeature> features, string countriesJson)
        {
            _features = features;
            var json = JObject.Parse(File.ReadAllText(countriesJson));
            foreach (JObject entry in json["countries"])
            {
                var country = new Country { Index = _countries.Count, Name = (string)entry["name"] };
                foreach (string code in entry["codes"])
                    country.Codes.Add(code);
                if (entry["inside"] is JArray inside)
                    country.Inside = new TerritoryDefinition { name = country.Name, polygon = inside.Select(p => new[] { (double)p[0], (double)p[1] }).ToList() };
                if (entry["dropPartsNorthOf"] != null)
                    country.DropNorthOf = (double)entry["dropPartsNorthOf"];
                Add(country);
            }
            // (Every other Natural Earth country, its own.)
            foreach (ShapeFeature f in features)
                if (f["ADM0_A3"] is string code && !_byCode.ContainsKey(code))
                {
                    var country = new Country { Index = _countries.Count, Name = f["ADMIN"] };
                    country.Codes.Add(code);
                    Add(country);
                }
            if (_countries.Skip(1).GroupBy(c => c.Name).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, Country> twice)
                throw new InvalidDataException($"countries.json: \"{twice.Key}\" is a country twice.");
            if (_countries.Count >= short.MaxValue)
                throw new InvalidDataException("too many countries.");
        }

        private void Add(Country country)
        {
            _countries.Add(country);
            foreach (string code in country.Codes)
            {
                if (!_byCode.TryGetValue(code, out List<Country> list))
                    _byCode[code] = list = new List<Country>();
                list.Add(country);
            }
        }

        public IEnumerable<string> CountryNames => _countries.Skip(1).Select(c => c.Name);

        // (The bake's result, for its report and the preview.)
        public LandMap Map;
        public int[] Raster;
        public short[] CountryOf;
        public short[] Heights;
        public CampaignDefinition Campaign;

        public void Bake(CampaignDefinition campaign, Heightmap heights, string countriesHash, string heightmapHash, string bordersHash, string note)
        {
            var timer = Stopwatch.StartNew();
            Campaign = campaign;
            foreach (Country c in _countries.Skip(1))
                c.Side = campaign.LandSideOf(c.Name);
            foreach (string unknown in campaign.landNations.Keys.Where(k => _countries.Skip(1).All(c => c.Name != k)))
                throw new InvalidDataException($"{campaign.FilePath}: \"landNations\" names \"{unknown}\", which is no country of the bake "
                                               + "(mod/editor/world/countries.json, or a Natural Earth ADMIN name).");
            GeoBounds b = campaign.bounds;
            int col0 = (int)Math.Floor((b.lonMin + 180) / Px), col1 = (int)Math.Ceiling((b.lonMax + 180) / Px);
            int row0 = (int)Math.Floor((90 - b.latMax) / Px), row1 = (int)Math.Ceiling((90 - b.latMin) / Px);
            int cols = col1 - col0, rows = row1 - row0, size = cols * rows;
            double Lat(int row) => 90 - (row0 + row + 0.5) * Px;
            double Lon(int col) => (col0 + col + 0.5) * Px - 180;

            // 1. The heights and the countries.
            var height = new short[size];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    height[r * cols + c] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, heights.At(Lat(r), Lon(c))));
            var country = new short[size];
            Rasterise(country, col0, row0, cols, rows);
            // (Land outside every polygon: its neighbour's country, a pixel further each pass.)
            for (int pass = 0; pass < FillPixels; pass++)
            {
                var filled = new List<(int, short)>();
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                    {
                        int i = r * cols + c;
                        if (country[i] != 0 || height[i] < 0)
                            continue;
                        short got = 0;
                        if (c > 0 && country[i - 1] != 0) got = country[i - 1];
                        else if (c + 1 < cols && country[i + 1] != 0) got = country[i + 1];
                        else if (r > 0 && country[i - cols] != 0) got = country[i - cols];
                        else if (r + 1 < rows && country[i + cols] != 0) got = country[i + cols];
                        if (got != 0)
                            filled.Add((i, got));
                    }
                foreach (var (i, got) in filled)
                    country[i] = got;
            }
            // (Sea is no one's: the 1:50m polygons reach past the heightmap's coast.)
            for (int i = 0; i < size; i++)
                if (height[i] < 0)
                    country[i] = 0;
            Log.Add($"  rasterised {cols}x{rows} pixels in {timer.ElapsedMilliseconds} ms");

            // 2. The hexes.
            var grid = new LandGrid(campaign.landGridOrigin[0], campaign.landGridOrigin[1]);
            var hexOf = new int[size];
            var hexes = new List<(int Q, int R)>();
            var hexIndex = new Dictionary<(int, int), int>();
            var total = new List<int>();
            var counts = new Dictionary<int, Dictionary<short, int>>();
            for (int r = 0; r < rows; r++)
            {
                double lat = Lat(r);
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c;
                    var hex = grid.HexAt(lat, Lon(c));
                    if (!hexIndex.TryGetValue(hex, out int h))
                    {
                        hexIndex[hex] = h = hexes.Count;
                        hexes.Add(hex);
                        total.Add(0);
                    }
                    hexOf[i] = h;
                    total[h]++;
                    if (country[i] == 0)
                        continue;
                    if (!counts.TryGetValue(h, out var byCountry))
                        counts[h] = byCountry = new Dictionary<short, int>();
                    byCountry[country[i]] = byCountry.TryGetValue(country[i], out int had) ? had + 1 : 1;
                }
            }
            bool Belligerent(short c) => c > 0 && _countries[c].Side != null;
            var hexCountry = new Dictionary<int, short>();
            foreach (var (h, byCountry) in counts)
            {
                var best = byCountry.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First();
                if (Belligerent(best.Key) && best.Value >= MinLandShare * total[h])
                    hexCountry[h] = best.Key;
            }
            // (A base's or a key city's hex: kept whatever its land, as the country of the belligerent pixel it stands on.)
            var places = campaign.bases.Select(x => (Name: x.id, x.lat, x.lon)).Concat(campaign.AllKeyCities().Select(x => (Name: x.name, x.lat, x.lon))).ToList();
            int forced = 0;
            var placePixels = new HashSet<int>();
            foreach (var place in places)
            {
                int i = Snap(place.lat, place.lon, p => country[p] != 0);
                if (i >= 0 && Belligerent(country[i]))
                    placePixels.Add(i);
                if (i >= 0 && Belligerent(country[i]) && !hexCountry.ContainsKey(hexOf[i]))
                {
                    hexCountry[hexOf[i]] = country[i];
                    forced++;
                }
            }

            // The cells, south to north, west to east (their index only: their ids are their hexes).
            var map = new LandMap
            {
                Grid = grid, Col0 = col0, Row0 = row0, Cols = cols, Rows = rows, CampaignHash = LandMap.CampaignInputsHash(campaign),
                CountriesHash = countriesHash, HeightmapHash = heightmapHash, BordersHash = bordersHash, Note = note,
            };
            foreach (Country c in _countries.Skip(1).Where(c => c.Side != null).OrderBy(c => c.Name, StringComparer.Ordinal))
                map.Countries.Add(new LandCountry { Name = c.Name, Side = c.Side });
            var cellOfHex = new Dictionary<int, LandCell>();
            foreach (int h in hexCountry.Keys.OrderBy(h => hexes[h].R).ThenBy(h => hexes[h].Q))
            {
                var cell = new LandCell { Q = hexes[h].Q, R = hexes[h].R, Country = _countries[hexCountry[h]].Name, StartSide = _countries[hexCountry[h]].Side };
                map.Add(cell);
                cellOfHex[h] = cell;
            }

            // 3. The pixels: their own hex's cell, else flooded from their country's cells by land.
            var raster = new int[size];
            var queue = new Queue<int>();
            var depth = new byte[size];
            for (int i = 0; i < size; i++)
                if (Belligerent(country[i]) && hexCountry.TryGetValue(hexOf[i], out short owner) && owner == country[i])
                    raster[i] = cellOfHex[hexOf[i]].Index + 1;
            // (A cell's land in one piece: a hex across a strait (the Bosporus, Messina) or a bay keeps its largest piece of land; the other
            // shore's goes to the cells on that shore, by the flood below. So no cell links two shores.)
            var piece = new int[size];
            var pieceSize = new List<int> { 0 };
            var bestPiece = new int[map.Cells.Count + 1];
            for (int start = 0; start < size; start++)
            {
                if (raster[start] == 0 || piece[start] != 0)
                    continue;
                int id = pieceSize.Count, count = 0, v = raster[start];
                var stack = new Stack<int>();
                stack.Push(start);
                piece[start] = id;
                while (stack.Count > 0)
                {
                    int i = stack.Pop();
                    count++;
                    int r = i / cols, c = i % cols;
                    foreach (int j in new[] { c > 0 ? i - 1 : -1, c + 1 < cols ? i + 1 : -1, r > 0 ? i - cols : -1, r + 1 < rows ? i + cols : -1 })
                        if (j >= 0 && piece[j] == 0 && raster[j] == v)
                        {
                            piece[j] = id;
                            stack.Push(j);
                        }
                }
                pieceSize.Add(count);
                if (bestPiece[v] == 0 || count > pieceSize[bestPiece[v]])
                    bestPiece[v] = id;
            }
            int split = 0;
            for (int i = 0; i < size; i++)
            {
                if (raster[i] == 0)
                    continue;
                if (piece[i] != bestPiece[raster[i]])
                {
                    raster[i] = 0;
                    split++;
                }
                else
                    queue.Enqueue(i);
            }
            Log.Add($"  {split} pixels off their cell's main piece of land, flooded to the cells of their shore");
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                if (depth[i] >= FloodPixels)
                    continue;
                int r = i / cols, c = i % cols;
                foreach (int j in new[] { c > 0 ? i - 1 : -1, c + 1 < cols ? i + 1 : -1, r > 0 ? i - cols : -1, r + 1 < rows ? i + cols : -1 })
                    if (j >= 0 && raster[j] == 0 && country[j] == country[i] && Belligerent(country[j]))
                    {
                        raster[j] = raster[i];
                        depth[j] = (byte)(depth[i] + 1);
                        queue.Enqueue(j);
                    }
            }

            // (Islands cut off: belligerent land its hex's cell left out (another shore's) and the flood didn't reach, a cell of its own when it
            // holds MinLandShare of its hex's pixels or a base or a key city: Fehmarn, Jeju's neighbours. Its hex's next Part, by its first pixel.)
            var nextPart = new Dictionary<int, int>();
            var seen = new bool[size];
            int islands = 0;
            for (int start = 0; start < size; start++)
            {
                if (raster[start] != 0 || seen[start] || !Belligerent(country[start]))
                    continue;
                var members = new List<int> { start };
                seen[start] = true;
                for (int k = 0; k < members.Count; k++)
                {
                    int i = members[k], r = i / cols, c = i % cols;
                    foreach (int j in new[] { c > 0 ? i - 1 : -1, c + 1 < cols ? i + 1 : -1, r > 0 ? i - cols : -1, r + 1 < rows ? i + cols : -1 })
                        if (j >= 0 && !seen[j] && raster[j] == 0 && country[j] == country[start])
                        {
                            seen[j] = true;
                            members.Add(j);
                        }
                }
                int h = members.GroupBy(i => hexOf[i]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
                if (members.Count < MinLandShare * total[h] && !members.Any(placePixels.Contains))
                    continue;
                int part = nextPart.TryGetValue(h, out int had) ? had : cellOfHex.ContainsKey(h) ? 1 : 0;
                nextPart[h] = part + 1;
                var island = new LandCell { Q = hexes[h].Q, R = hexes[h].R, Part = part, Country = _countries[country[start]].Name, StartSide = _countries[country[start]].Side };
                map.Add(island);
                foreach (int i in members)
                    raster[i] = island.Index + 1;
                islands++;
            }
            Log.Add($"  {islands} islands cut off in another shore's hex made cells of their own");

            // 4-5. Neighbours, terrain, coast, centre.
            int n = map.Cells.Count;
            var links = new HashSet<long>();
            var landPixels = new int[n];
            var heightSum = new long[n];
            var highest = Enumerable.Repeat(int.MinValue, n).ToArray();
            var lowest = Enumerable.Repeat(int.MaxValue, n).ToArray();
            var latSum = new double[n];
            var lonSum = new double[n];
            var coast = new bool[n];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    int i = r * cols + c, v = raster[i];
                    if (v == 0)
                        continue;
                    int k = v - 1;
                    landPixels[k]++;
                    heightSum[k] += height[i];
                    highest[k] = Math.Max(highest[k], height[i]);
                    lowest[k] = Math.Min(lowest[k], height[i]);
                    latSum[k] += Lat(r);
                    lonSum[k] += Lon(c);
                    if (c + 1 < cols && raster[i + 1] != 0 && raster[i + 1] != v)
                        links.Add(Pair(v - 1, raster[i + 1] - 1));
                    if (r + 1 < rows && raster[i + cols] != 0 && raster[i + cols] != v)
                        links.Add(Pair(v - 1, raster[i + cols] - 1));
                    if (c > 0 && height[i - 1] < 0 || c + 1 < cols && height[i + 1] < 0 || r > 0 && height[i - cols] < 0 || r + 1 < rows && height[i + cols] < 0)
                        coast[k] = true;
                }
            var neighbours = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
            foreach (long link in links)
            {
                int a = (int)(link >> 32), z = (int)(link & 0xFFFFFFFF);
                neighbours[a].Add(z);
                neighbours[z].Add(a);
            }
            foreach (LandCell cell in map.Cells)
            {
                int k = cell.Index;
                cell.LandPixels = landPixels[k];
                cell.MeanHeightM = landPixels[k] > 0 ? (int)Math.Round((double)heightSum[k] / landPixels[k]) : 0;
                cell.ReliefM = landPixels[k] > 0 ? highest[k] - lowest[k] : 0;
                cell.Terrain = cell.MeanHeightM >= FrontMap.MountainMeanM || cell.ReliefM >= FrontMap.MountainReliefM ? FrontTerrain.Mountains
                    : cell.MeanHeightM >= FrontMap.HillMeanM || cell.ReliefM >= FrontMap.HillReliefM ? FrontTerrain.Hills : FrontTerrain.Plains;
                cell.Coast = coast[k];
                cell.Centre = landPixels[k] > 0 ? new GeoPoint(latSum[k] / landPixels[k], lonSum[k] / landPixels[k]) : grid.Centre(cell.Q, cell.R);
                cell.Neighbours = neighbours[k].OrderBy(x => x).Select(x => map.Cells[x]).ToArray();
            }

            // 6. Bases and key cities.
            LandCell CellOfPlace(double lat, double lon)
            {
                int i = Snap(lat, lon, p => raster[p] != 0);
                return i >= 0 ? map.Cells[raster[i] - 1] : null;
            }
            var basesIn = new Dictionary<LandCell, List<string>>();
            var citiesIn = new Dictionary<LandCell, List<string>>();
            foreach (BaseDefinition x in campaign.bases)
                if (CellOfPlace(x.lat, x.lon) is LandCell cell)
                    (basesIn.TryGetValue(cell, out var list) ? list : basesIn[cell] = new List<string>()).Add(x.id);
            foreach (KeyCityDefinition x in campaign.AllKeyCities())
                if (CellOfPlace(x.lat, x.lon) is LandCell cell)
                    (citiesIn.TryGetValue(cell, out var list) ? list : citiesIn[cell] = new List<string>()).Add(x.name);
            foreach (LandCell cell in map.Cells)
            {
                cell.BaseIds = basesIn.TryGetValue(cell, out var ids) ? ids.ToArray() : Array.Empty<string>();
                cell.Cities = citiesIn.TryGetValue(cell, out var names) ? names.ToArray() : Array.Empty<string>();
                cell.Urban = cell.BaseIds.Length > 0 || cell.Cities.Length > 0;
            }

            // 7. Ports along the coast.
            var served = new Dictionary<LandCell, List<LandPort>>();
            foreach (BaseDefinition port in campaign.bases.Where(x => x.kind != BaseKind.AirBase))
            {
                if (CellOfPlace(port.lat, port.lon) is not LandCell from)
                    continue;
                var best = new Dictionary<LandCell, double> { [from] = 0 };
                var open = new SortedSet<(double D, int I)> { (0, from.Index) };
                while (open.Count > 0)
                {
                    var (d, i) = open.Min;
                    open.Remove(open.Min);
                    LandCell cell = map.Cells[i];
                    if (d > best[cell])
                        continue;
                    foreach (LandCell next in cell.Neighbours.Where(x => x.Coast))
                    {
                        double to = d + GeoPoint.DistanceNm(cell.Centre, next.Centre);
                        if (to > LandMap.ServeNm || best.TryGetValue(next, out double was) && was <= to)
                            continue;
                        if (best.TryGetValue(next, out was))
                            open.Remove((was, next.Index));
                        best[next] = to;
                        open.Add((to, next.Index));
                    }
                }
                foreach (var (cell, d) in best)
                    (served.TryGetValue(cell, out var list) ? list : served[cell] = new List<LandPort>()).Add(new LandPort(port.id, Math.Round(d, 1)));
            }
            foreach (LandCell cell in map.Cells)
                cell.Ports = served.TryGetValue(cell, out var list)
                    ? list.OrderBy(p => p.DistanceNm).ThenBy(p => p.BaseId, StringComparer.Ordinal).Take(MostPorts).ToArray()
                    : Array.Empty<LandPort>();

            // 8. The countries' borders (Core/Sim/Fronts/LandBorders): every pixel side between two land pixels of
            // different countries, neutrals included, chained, simplified, kept with their two countries.
            var borderTimer = Stopwatch.StartNew();
            var sides = new List<(int Row, int Col, bool Vertical)>();
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    short here = country[r * cols + c];
                    if (here == 0)
                        continue;
                    if (c + 1 < cols && country[r * cols + c + 1] != 0 && country[r * cols + c + 1] != here)
                        sides.Add((r, c, true));
                    if (r + 1 < rows && country[(r + 1) * cols + c] != 0 && country[(r + 1) * cols + c] != here)
                        sides.Add((r, c, false));
                }
            int borderPoints = 0;
            foreach (var (points, closed, first) in LandBorders.Chains(sides))
            {
                var xs = points.Select(p => (double)p.X).ToList();
                var ys = points.Select(p => (double)p.Y).ToList();
                List<int> kept = LandBorders.Simplify(xs, ys, closed, 2 * LandBorders.SimplifyPx);
                var (fr, fc, fv) = sides[first];
                short a = country[fr * cols + fc], z = fv ? country[fr * cols + fc + 1] : country[(fr + 1) * cols + fc];
                map.Borders.Add(new LandBorder
                {
                    X2 = kept.Select(k => points[k].X).ToArray(), Y2 = kept.Select(k => points[k].Y).ToArray(), Closed = closed && kept.Count >= 3,
                    A = CountryName(a), B = CountryName(z),
                });
                borderPoints += kept.Count;
            }
            Log.Add($"  {map.Borders.Count} country borders, {borderPoints} points ({sides.Count} pixel sides) in {borderTimer.ElapsedMilliseconds} ms");

            Map = map;
            Raster = raster;
            CountryOf = country;
            Heights = height;
            Log.Add($"  {map.Cells.Count} cells ({forced} kept for a base or a city), {links.Count} borders, baked in {timer.ElapsedMilliseconds} ms");

            // The nearest pixel to a place (its own first) within SnapPixels for which `wanted` holds, or -1.
            int Snap(double lat, double lon, Func<int, bool> wanted)
            {
                int c0 = (int)Math.Floor((lon + 180) / Px) - col0, r0 = (int)Math.Floor((90 - lat) / Px) - row0;
                int found = -1;
                double bestD = double.MaxValue;
                for (int dr = -SnapPixels; dr <= SnapPixels; dr++)
                    for (int dc = -SnapPixels; dc <= SnapPixels; dc++)
                    {
                        int r = r0 + dr, c = c0 + dc;
                        if (r < 0 || c < 0 || r >= rows || c >= cols || !wanted(r * cols + c))
                            continue;
                        double d = GeoPoint.DistanceNm(new GeoPoint(lat, lon), new GeoPoint(Lat(r), Lon(c)));
                        if (d < bestD - 1e-9)
                        {
                            bestD = d;
                            found = r * cols + c;
                        }
                    }
                return found;
            }
        }

        private static long Pair(int a, int b) => a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;

        // The country under each pixel's centre (0 none), by an even-odd scanline fill of each Natural Earth country's rings, shifted a turn
        // where the window runs past 180 (the Pacific's continuous longitudes).
        private void Rasterise(short[] country, int col0, int row0, int cols, int rows)
        {
            foreach (ShapeFeature f in _features)
            {
                if (f["ADM0_A3"] is not string code || !_byCode.TryGetValue(code, out List<Country> made))
                    continue;
                foreach (int turn in new[] { -1, 0, 1 })
                {
                    double shift = turn * WorldCols - col0;
                    var rings = f.Rings
                        .Where(ring => !made.All(c => !double.IsNaN(c.DropNorthOf) && ring.Min(p => p[1]) > c.DropNorthOf))
                        .Select(ring => ring.Select(p => (X: (p[0] + 180) / Px + shift, Y: (90 - p[1]) / Px - row0)).ToArray())
                        .Where(ring => ring.Max(p => p.X) >= 0 && ring.Min(p => p.X) <= cols && ring.Max(p => p.Y) >= 0 && ring.Min(p => p.Y) <= rows)
                        .ToList();
                    if (rings.Count == 0)
                        continue;
                    int top = Math.Max(0, (int)Math.Floor(rings.Min(ring => ring.Min(p => p.Y)))), bottom = Math.Min(rows - 1, (int)Math.Ceiling(rings.Max(ring => ring.Max(p => p.Y))));
                    var crossings = new List<double>[bottom - top + 1];
                    foreach (var ring in rings)
                        for (int k = 0; k < ring.Length; k++)
                        {
                            var a = ring[k];
                            var z = ring[(k + 1) % ring.Length];
                            if (a.Y == z.Y)
                                continue;
                            double y0 = Math.Min(a.Y, z.Y), y1 = Math.Max(a.Y, z.Y);
                            for (int row = Math.Max(top, (int)Math.Ceiling(y0 - 0.5)); row <= bottom && row + 0.5 < y1; row++)
                            {
                                double y = row + 0.5;
                                if (y < y0)
                                    continue;
                                double x = a.X + (z.X - a.X) * (y - a.Y) / (z.Y - a.Y);
                                (crossings[row - top] ??= new List<double>()).Add(x);
                            }
                        }
                    for (int row = top; row <= bottom; row++)
                    {
                        List<double> xs = crossings[row - top];
                        if (xs == null)
                            continue;
                        xs.Sort();
                        double lat = 90 - (row0 + row + 0.5) * Px;
                        for (int k = 0; k + 1 < xs.Count; k += 2)
                        {
                            int from = Math.Max(0, (int)Math.Ceiling(xs[k] - 0.5)), to = Math.Min(cols - 1, (int)Math.Ceiling(xs[k + 1] - 0.5) - 1);
                            for (int col = from; col <= to; col++)
                            {
                                double lon = (col0 + col + 0.5) * Px - 180;
                                country[row * cols + col] = (short)Of(made, lat, lon).Index;
                            }
                        }
                    }
                }
            }
        }

        // The country a Natural Earth code's pixel belongs to: the first whose "inside" holds it, else the one without.
        private static Country Of(List<Country> made, double lat, double lon)
        {
            if (made.Count == 1)
                return made[0];
            foreach (Country c in made)
                if (c.Inside != null && c.Inside.Contains(lat, lon))
                    return c;
            return made.First(c => c.Inside == null);
        }

        public string CountryName(short index) => index > 0 ? _countries[index].Name : null;

        public string SideOfCountry(short index) => index > 0 ? _countries[index].Side : null;
    }
}
