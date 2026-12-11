using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// The campaign editor's data: for each campaign, tools/CampaignEditor/data/<campaign>.js holds its
// campaign.json as it stands, the game's coast as a Mercator picture and the baked country borders; data/index.js lists them. Plain scripts,
// so the page opens from disk with no server. The data folder is generated and not committed.
//
//   dotnet run --project tools/EditorExport -c Release -- [--heightmap <lowres.raw>] [campaign folder name or path ...]
//   dotnet run --project tools/EditorExport -c Release -- --world        data/world.js: the New campaign box's world map and countries
//   dotnet run --project tools/EditorExport -c Release -- --new <request.json>   a draft from the New campaign box (new-campaign.ps1 runs the rest)
//
// No campaign named: every campaign that isn't "comingSoon". Drafts live in tools/CampaignEditor/drafts, not in the mod, until they are implemented; index.js lists
// them too. The page's mercator() must stay the same formula as Mercator() here.
internal static class Program
{
    // The game's nation for a bake country, where their names differ. A country with neither is land only: its side's hexes, no nation of its own.
    private static readonly Dictionary<string, string> NationOfCountry = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["USSR"] = "Soviet", ["United States"] = "US", ["United Kingdom"] = "UK", ["East Germany"] = "DDR", ["West Germany"] = "Germany", ["Czechoslovakia"] = "Czech",
        ["New Zealand"] = "NewZealand", ["North Korea"] = "North_Korea", ["South Korea"] = "South_Korea", ["Taiwan"] = "RoC", ["Saudi Arabia"] = "Saudi",
        ["South Africa"] = "South_Africa", ["Yemen"] = "South_Yemen",
    };

    private class NewSide { public string name; public List<string> countries = new List<string>(); }
    private class NewRequest { public string folder, name, start, from; public GeoBounds bounds; public List<NewSide> sides = new List<NewSide>(); }

    // A draft's folder, from the box's request. "BAKE" on the last line when its land must be baked: an empty map always, a copy when the area changed.
    private static int MakeDraft(string repo, string requestFile, string units)
    {
        NewRequest request = Newtonsoft.Json.JsonConvert.DeserializeObject<NewRequest>(File.ReadAllText(requestFile));
        if (string.IsNullOrWhiteSpace(request.folder) || request.folder.Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-'))
            throw new InvalidDataException($"The folder name \"{request.folder}\" can only have letters, digits, '_' and '-'.");
        string drafts = Path.Combine(repo, "tools", "CampaignEditor", "drafts"), mod = Path.Combine(repo, "mod", "dynamic_campaigns"), folder = Path.Combine(drafts, request.folder);
        if (Directory.Exists(folder) || Directory.Exists(Path.Combine(mod, request.folder)))
            throw new InvalidDataException($"A campaign \"{request.folder}\" already exists.");
        DateTime start = DateTime.Parse(request.start, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        Directory.CreateDirectory(folder);
        string id = "bungalow." + request.folder, json = Path.Combine(folder, "campaign.json");
        bool bake = true;
        if (request.from != null)
        {
            string source = Directory.Exists(Path.Combine(mod, request.from)) ? Path.Combine(mod, request.from) : Path.Combine(drafts, request.from);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            string text = File.ReadAllText(json);
            CampaignDefinition original = CampaignDefinition.Load(Path.Combine(source, "campaign.json"));
            if (!string.IsNullOrWhiteSpace(original.seaRegions))
                File.Copy(original.SeaRegionsPath, Path.Combine(drafts, original.seaRegions.Trim()), true);
            string One(string input, string pattern, string value) => new System.Text.RegularExpressions.Regex(pattern).Replace(input, _ => value, 1);
            text = One(text, "\"id\"\\s*:\\s*\"[^\"]*\"", "\"id\": " + Quote(id));
            text = One(text, "\"name\"\\s*:\\s*\"[^\"]*\"", "\"name\": " + Quote(request.name));
            text = One(text, "\"start\"\\s*:\\s*\"[^\"]*\"", "\"start\": " + Quote(start.ToString("yyyy-MM-ddTHH:mm:ssZ")));
            GeoBounds was = original.bounds, now = request.bounds ?? was;
            bake = now.latMin != was.latMin || now.latMax != was.latMax || now.lonMin != was.lonMin || now.lonMax != was.lonMax;
            if (bake)
                text = One(text, "\"bounds\"\\s*:\\s*\\{[^}]*\\}", $"\"bounds\": {{ \"latMin\": {now.latMin:R}, \"latMax\": {now.latMax:R}, \"lonMin\": {now.lonMin:R}, \"lonMax\": {now.lonMax:R} }}");
            File.WriteAllText(json, text, new UTF8Encoding(false));
            // (Its ship names say their year, which must be the campaign's.)
            string hulls = Path.Combine(folder, CampaignDefinition.HullNamesFile);
            if (File.Exists(hulls))
                File.WriteAllText(hulls, One(File.ReadAllText(hulls), "\"year\"\\s*:\\s*\\d+", "\"year\": " + start.Year), new UTF8Encoding(false));
        }
        else
        {
            GeoBounds b = request.bounds ?? throw new InvalidDataException("An empty map needs an area.");
            if (request.sides.Count != 2 || request.sides.Any(s => string.IsNullOrWhiteSpace(s.name) || s.countries.Count == 0))
                throw new InvalidDataException("An empty map needs two sides, each with a name and a nation.");
            string[] ids = { "blue", "red" }, colours = { "#4A90E2", "#E24A4A" };
            var nations = new HashSet<string>(units.Split('"').Where(p => p.Length > 0));
            string NationOf(string country) { string n = NationOfCountry.TryGetValue(country, out string named) ? named : country; return nations.Contains(n) ? n : null; }
            var sides = request.sides.Select((s, i) => "    { \"id\": \"" + ids[i] + "\", \"name\": " + Quote(s.name) + ", \"nations\": ["
                                                       + string.Join(", ", s.countries.Select(NationOf).Where(n => n != null).Distinct().Select(Quote)) + "], \"color\": \"" + colours[i] + "\" }");
            var land = request.sides.SelectMany((s, i) => s.countries.Select(c => Quote(c) + ": \"" + ids[i] + "\""));
            var countries = request.sides.SelectMany(s => s.countries).Where(c => NationOf(c) != null).Select(c => "      " + Quote(c) + ": { \"nation\": " + Quote(NationOf(c)) + " }");
            double lat = (b.latMin + b.latMax) / 2, lon = (b.lonMin + b.lonMax) / 2;
            string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            File.WriteAllText(json, "{\n  \"id\": " + Quote(id) + ",\n  \"name\": " + Quote(request.name) + ",\n  \"description\": \"\",\n  \"start\": " + Quote(start.ToString("yyyy-MM-ddTHH:mm:ssZ"))
                + ",\n  \"bounds\": { \"latMin\": " + N(b.latMin) + ", \"latMax\": " + N(b.latMax) + ", \"lonMin\": " + N(b.lonMin) + ", \"lonMax\": " + N(b.lonMax) + " },\n  \"view\": { \"lat\": " + N(lat) + ", \"lon\": " + N(lon) + ", \"pixelsPerDegree\": 60.0 },\n\n  \"sides\": [\n"
                + string.Join(",\n", sides) + "\n  ],\n\n  \"bases\": [],\n  \"forces\": [],\n\n  \"divisionTemplates\": [\n" + string.Join(",\n", Starters(request.sides.SelectMany(s => s.countries).Select(NationOf).Where(n => n != null).Distinct())) + "\n  ],\n\n  \"landNations\": { " + string.Join(", ", land) + " },\n  \"landGridOrigin\": [" + N(lat) + ", " + N(lon) + "],\n\n  \"landWar\": {\n    \"pocketKm\": 50,\n    \"garrison\": 3,\n    \"countries\": {\n"
                + string.Join(",\n", countries) + "\n    },\n    \"rail\": { \"nodes\": [], \"links\": [] }\n  }\n}\n", new UTF8Encoding(false));
        }
        // (What the game would refuse is refused here, and leaves no folder in the way of the next try.)
        try { CampaignDefinition.Load(json); }
        catch (InvalidDataException)
        {
            Directory.Delete(folder, true);
            throw;
        }
        Console.WriteLine(folder);
        if (bake)
            Console.WriteLine("BAKE");
        return 0;
    }

    // Plain starting numbers for each nation's five kinds of division, for the designer to change: without a template of its nation and type the game refuses a unit.
    private static IEnumerable<string> Starters(IEnumerable<string> nations)
    {
        var kinds = new[] { ("infantry", 6, 10, 0.1, 60), ("mechanised", 9, 9, 0.4, 60), ("armour", 11, 7, 0.65, 60), ("marines", 7, 8, 0.2, 60), ("airborne", 7, 6, 0.1, 65) };
        return nations.SelectMany(n => kinds.Select(k => "    { \"nation\": " + Quote(n) + ", \"type\": \"" + k.Item1 + "\", \"attack\": " + k.Item2 + ", \"defence\": " + k.Item3
                                                         + ", \"armour\": " + k.Item4.ToString(CultureInfo.InvariantCulture) + ", \"organisation\": " + k.Item5 + " }"));
    }

    // The New campaign box's map: the whole world at a small scale, past the date line so a Pacific area can be drawn, and the countries a side can hold.
    private static void World(string heightmap, string output, string countriesFile)
    {
        var bounds = new GeoBounds { latMin = -70, latMax = 80, lonMin = -180, lonMax = 240 };
        const int scale = 4;
        Heightmap heights = Heightmap.Load(bounds, heightmap);
        string picture = Coast(bounds, heights, scale, out int width, out int height);
        var countries = File.Exists(countriesFile) ? File.ReadAllLines(countriesFile).Where(l => l.Length > 0) : Enumerable.Empty<string>();
        File.WriteAllText(Path.Combine(output, "world.js"), "window.DCM_WORLD={\"width\":" + width + ",\"height\":" + height + ",\"pixelsPerDegree\":" + scale + ",\"latMax\":" + bounds.latMax + ",\"latMin\":" + bounds.latMin + ",\"lonMin\":" + bounds.lonMin + ",\"lonMax\":" + bounds.lonMax
            + ",\"picture\":\"data:image/png;base64," + picture + "\",\"countries\":[" + string.Join(",", countries.Select(Quote)) + "]};\n", new UTF8Encoding(false));
        Console.WriteLine($"world: {width} x {height} px");
    }

    // The picture's pixels per degree of longitude: twice the heightmap's, with the coast interpolated between its points.
    private const int PixelsPerDegree = 40;
    private static readonly int Sea = Color.FromArgb(0x16, 0x2A, 0x3C).ToArgb(), Land = Color.FromArgb(0x3A, 0x44, 0x3E).ToArgb();

    private static string Meta(string key) => typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;
    private static double Mercator(double lat) => Math.Log(Math.Tan(Math.PI / 4 + lat * Math.PI / 360)) * 180 / Math.PI;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string repo = Path.GetFullPath(Meta("RepoDir"));
        string heightmap = Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original", "terrain", "data", "lowres.raw");
        var names = new List<string>();
        string request = null;
        bool world = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--heightmap")
                heightmap = args[++i];
            else if (args[i] == "--new")
                request = args[++i];
            else if (args[i] == "--world")
                world = true;
            else
                names.Add(args[i]);
        }
        if (!File.Exists(heightmap))
        {
            Console.Error.WriteLine($"no heightmap at {heightmap}: EditorExport [--heightmap <lowres.raw>] [campaign ...]");
            return 2;
        }
        string root = Path.Combine(repo, "mod", "dynamic_campaigns"), output = Path.Combine(repo, "tools", "CampaignEditor", "data");
        string drafts = Path.Combine(repo, "tools", "CampaignEditor", "drafts");
        Directory.CreateDirectory(output);
        string gameFiles = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(heightmap)));
        if (request != null)
            return MakeDraft(repo, request, string.Join("\"", GameNations(gameFiles)));
        if (world)
        {
            World(heightmap, output, Path.Combine(repo, "tools", "LandBake", "borders", "countries.txt"));
            return 0;
        }
        var folders = names.Count > 0 ? names.Select(n => Path.Combine(root, n)).ToList() : Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal).ToList();
        foreach (string folder in folders)
        {
            string id = Path.GetFileName(folder), json = Path.Combine(folder, "campaign.json");
            CampaignDefinition campaign = CampaignDefinition.Load(json);
            if (campaign.comingSoon)
                continue;
            Heightmap heights = Heightmap.Load(campaign.bounds, heightmap).Carve(campaign.straits);
            string coast = Coast(campaign.bounds, heights, PixelsPerDegree, out int width, out int height);
            string borders = Borders(folder, campaign);
            string cells = Cells(folder, campaign), sectors = Sectors(folder, campaign);
            var script = new StringBuilder();
            script.Append("window.DCM_LOADED({\"id\":\"").Append(id).Append("\",\n\"map\":{\"width\":").Append(width).Append(",\"height\":").Append(height)
                  .Append(",\"pixelsPerDegree\":").Append(PixelsPerDegree).Append(",\"coast\":\"data:image/png;base64,").Append(coast).Append("\"},\n\"borders\":")
                  .Append(borders).Append(",\n\"sectors\":").Append(sectors).Append(",\n\"cells\":").Append(cells).Append(",\n\"campaign\":").Append(File.ReadAllText(json)).Append("\n});\n");
            File.WriteAllText(Path.Combine(output, id + ".js"), script.ToString(), new UTF8Encoding(false));
            Console.WriteLine($"{id}: {width} x {height} px, {script.Length / 1024} KB");
        }
        // (The list holds every campaign with data, whichever were run: the mod's, then the drafts.)
        var index = new List<string>();
        foreach (string folder in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal).Concat(Directory.Exists(drafts) ? Directory.GetDirectories(drafts).OrderBy(d => d, StringComparer.Ordinal) : Enumerable.Empty<string>()))
        {
            string id = Path.GetFileName(folder), json = Path.Combine(folder, "campaign.json");
            if (!File.Exists(json) || !File.Exists(Path.Combine(output, id + ".js")))
                continue;
            CampaignDefinition campaign = CampaignDefinition.Load(json);
            bool draft = folder.StartsWith(drafts, StringComparison.OrdinalIgnoreCase);
            index.Add("{\"id\":" + Quote(id) + ",\"name\":" + Quote(campaign.name) + (draft ? ",\"draft\":true" : "") + "}");
        }
        File.WriteAllText(Path.Combine(output, "index.js"), "window.DCM_CAMPAIGNS=[" + string.Join(",", index) + "];\n", new UTF8Encoding(false));
        string units = Units(gameFiles);
        File.WriteAllText(Path.Combine(output, "units.js"), "window.DCM_UNITS=" + units + ";\n", new UTF8Encoding(false));
        return 0;
    }

    private static string Quote(string text) => Newtonsoft.Json.JsonConvert.ToString(text ?? "");

    // Every nation a vessel or aircraft of the game flies.
    private static IEnumerable<string> GameNations(string original)
    {
        var nations = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string folder in new[] { "vessels", "aircraft" })
            foreach (string file in Directory.GetFiles(Path.Combine(original, folder), "*.ini").Where(f => f.EndsWith("_variants.ini") || f.EndsWith("_squadrons.ini")))
                foreach (string line in File.ReadLines(file))
                {
                    string text = line.Split("//")[0].Trim();
                    if (text.StartsWith("Nation=", StringComparison.Ordinal))
                        nations.Add(text.Substring(7).Trim());
                }
        return nations;
    }

    // Every vessel and aircraft the game names (language_en), with its class, type, years in service and nations from its variants or squadrons.
    private static string Units(string original)
    {
        var rows = new List<string>();
        foreach (var (folder, names, kind) in new[] { ("vessels", "vessel_names.ini", "ship"), ("aircraft", "aircraft_names.ini", "air") })
        {
            string id = null, type = "", name = "";
            void Flush()
            {
                string file = Path.Combine(original, folder, id + ".ini");
                if (id == null || id.StartsWith("all_") || !File.Exists(file))
                    return;
                var from = new List<int>();
                var to = new List<int>();
                var nations = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string suffix in new[] { "_variants.ini", "_squadrons.ini" })
                {
                    string extra = Path.Combine(original, folder, id + suffix);
                    if (!File.Exists(extra))
                        continue;
                    foreach (string raw in File.ReadLines(extra))
                    {
                        string line = raw.Split("//")[0].Trim();
                        if (line.StartsWith("Nation=", StringComparison.Ordinal))
                            nations.Add(line.Substring(7).Trim());
                        else if (line.StartsWith("ServiceDate=", StringComparison.Ordinal))
                        {
                            string[] years = line.Substring(12).Split('|');
                            if (int.TryParse(years[0], out int a) && a > 0)
                                from.Add(a);
                            if (years.Length > 1 && int.TryParse(years[1], out int b) && b > 0)
                                to.Add(b);
                        }
                    }
                }
                rows.Add("{\"id\":" + Quote(id) + ",\"kind\":\"" + kind + "\",\"type\":" + Quote(type) + ",\"name\":" + Quote(name)
                         + ",\"from\":" + (from.Count > 0 ? from.Min() : 0) + ",\"to\":" + (to.Count > 0 ? to.Max() : 0)
                         + ",\"nations\":[" + string.Join(",", nations.Select(Quote)) + "]}");
            }
            foreach (string raw in File.ReadLines(Path.Combine(original, "language_en", names)))
            {
                string line = raw.Trim().TrimStart('﻿');
                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal) && !line.Contains("***") && !line.Contains("---"))
                {
                    Flush();
                    id = line.Substring(1, line.Length - 2); type = ""; name = "";
                }
                else if (line.StartsWith("Type=", StringComparison.Ordinal))
                    type = line.Substring(5).Split(',').Last().Trim();
                else if (line.StartsWith("Default=", StringComparison.Ordinal))
                    name = line.Substring(8).Split(',')[0].Trim();
            }
            Flush();
        }
        return "[\n" + string.Join(",\n", rows) + "\n]";
    }

    // The land cells for painting: their ids, centres, countries and start owners (the game's own rules, LandFronts), and a Mercator picture at half the coast's
    // scale whose pixels hold each cell's index + 1 in red, green and blue. Null when the campaign has no land map.
    private static string Cells(string folder, CampaignDefinition campaign)
    {
        if (!File.Exists(Path.Combine(folder, LandMap.TableFile)) || campaign.landWar == null)
            return "null";
        LandMap map = LandMap.Load(folder);
        var state = new DynamicCampaignMod.Core.State.CampaignState { Definition = campaign };
        state.Fronts.Started = true;
        var land = new LandFronts(state, map);
        var countries = map.Cells.Select(c => c.Country).Distinct().ToList();

        const int scale = PixelsPerDegree / 2;
        GeoBounds b = campaign.bounds;
        double top = Mercator(b.latMax);
        int w = (int)Math.Ceiling((b.lonMax - b.lonMin) * scale), h = (int)Math.Ceiling((top - Mercator(b.latMin)) * scale);
        var pixels = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            double my = top - (y + 0.5) / scale, lat = (2 * Math.Atan(Math.Exp(my * Math.PI / 180)) - Math.PI / 2) * 180 / Math.PI;
            for (int x = 0; x < w; x++)
                pixels[y * w + x] = unchecked((int)0xFF000000) | ((map.CellAt(lat, b.lonMin + (x + 0.5) / scale)?.Index + 1) ?? 0);
        }
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);

        var text = new StringBuilder("{\"width\":" + w + ",\"height\":" + h + ",\"pixelsPerDegree\":" + scale + ",\"picture\":\"data:image/png;base64," + Convert.ToBase64String(stream.ToArray()) + "\"");
        text.Append(",\"origin\":[" + map.Grid.OriginLat.ToString("R") + "," + map.Grid.OriginLon.ToString("R") + "]");
        text.Append(",\"q\":[").Append(string.Join(",", map.Cells.Select(c => c.Q))).Append("],\"r\":[").Append(string.Join(",", map.Cells.Select(c => c.R))).Append("]");
        text.Append(",\"neighbours\":[").Append(string.Join(",", map.Cells.Select(c => "[" + string.Join(",", c.Neighbours.Select(x => x.Index)) + "]"))).Append("]");
        text.Append(",\"countries\":[").Append(string.Join(",", countries.Select(Quote))).Append("]");
        text.Append(",\"ids\":[").Append(string.Join(",", map.Cells.Select(c => Quote(c.Id)))).Append("]");
        text.Append(",\"country\":[").Append(string.Join(",", map.Cells.Select(c => countries.IndexOf(c.Country)))).Append("]");
        text.Append(",\"owner\":[").Append(string.Join(",", map.Cells.Select(c => Quote(land.StartOwnerOf(c))))).Append("]");
        text.Append(",\"centres\":[").Append(string.Join(",", map.Cells.Select(c => c.Centre.Lat.ToString("0.##") + "," + b.Continuous(c.Centre.Lon).ToString("0.##")))).Append("]}");
        return text.ToString();
    }

    // The theatre as a Mercator picture, base64 PNG: top = latMax, left = lonMin, x = PixelsPerDegree per degree, y = the same per Mercator degree.
    private static string Coast(GeoBounds bounds, Heightmap heights, int scale, out int width, out int height)
    {
        double top = Mercator(bounds.latMax), bottom = Mercator(bounds.latMin);
        int w = width = (int)Math.Ceiling((bounds.lonMax - bounds.lonMin) * scale);
        int h = height = (int)Math.Ceiling((top - bottom) * scale);
        var pixels = new int[w * h];
        double Inverse(double y) => (2 * Math.Atan(Math.Exp(y * Math.PI / 180)) - Math.PI / 2) * 180 / Math.PI;
        System.Threading.Tasks.Parallel.For(0, h, y =>
        {
            double lat = Inverse(top - (y + 0.5) / scale);
            // (Between the heightmap's points: its cells' centres sit half a pixel in from their corners.)
            double rowF = (90 - lat) / Heightmap.PixelDeg - 0.5, rowBase = Math.Floor(rowF), fy = rowF - rowBase;
            double lat0 = 90 - (rowBase + 0.5) * Heightmap.PixelDeg, lat1 = lat0 - Heightmap.PixelDeg;
            for (int x = 0; x < w; x++)
            {
                double lon = bounds.lonMin + (x + 0.5) / scale;
                double colF = (lon + 180) / Heightmap.PixelDeg - 0.5, colBase = Math.Floor(colF), fx = colF - colBase;
                double lon0 = (colBase + 0.5) * Heightmap.PixelDeg - 180, lon1 = lon0 + Heightmap.PixelDeg;
                double Sign(double a, double b) => heights.At(a, b) > 0 ? 1 : 0;
                double top2 = Sign(lat0, lon0) * (1 - fx) + Sign(lat0, lon1) * fx, low2 = Sign(lat1, lon0) * (1 - fx) + Sign(lat1, lon1) * fx;
                pixels[y * w + x] = top2 * (1 - fy) + low2 * fy >= 0.5 ? Land : Sea;
            }
        });
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return Convert.ToBase64String(stream.ToArray());
    }

    // The sea sectors' borders as the map draws them (SectorMap.BordersOf) and their names at the bake's label places; null without sectors.bin.
    private static string Sectors(string folder, CampaignDefinition campaign)
    {
        if (!File.Exists(Path.Combine(folder, SectorMap.File)))
            return "null";
        SectorMap map = SectorMap.Load(folder);
        var lines = SectorMap.BordersOf(map).All.Select(l =>
            "[" + string.Join(",", l.Lat.Select((lat, i) => lat.ToString("0.###") + "," + campaign.bounds.Continuous(l.Lon[i]).ToString("0.###"))) + "]");
        var names = map.SectorIds.Select((id, i) => "{\"id\":" + Quote(id) + ",\"name\":" + Quote(campaign.sectors.FirstOrDefault(s => s.id == id)?.name ?? id)
                                                    + ",\"lat\":" + map.Labels[i].Lat.ToString("0.##") + ",\"lon\":" + campaign.bounds.Continuous(map.Labels[i].Lon).ToString("0.##") + "}");
        const int scale = PixelsPerDegree / 2;
        GeoBounds b = campaign.bounds;
        double top = Mercator(b.latMax);
        int w = (int)Math.Ceiling((b.lonMax - b.lonMin) * scale), h = (int)Math.Ceiling((top - Mercator(b.latMin)) * scale);
        var pixels = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            double my = top - (y + 0.5) / scale, lat = (2 * Math.Atan(Math.Exp(my * Math.PI / 180)) - Math.PI / 2) * 180 / Math.PI;
            for (int x = 0; x < w; x++)
                pixels[y * w + x] = unchecked((int)0xFF000000) | (map.IndexAt(lat, b.lonMin + (x + 0.5) / scale) + 1);
        }
        using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        bitmap.UnlockBits(data);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return "{\"lines\":[" + string.Join(",", lines) + "],\"names\":[" + string.Join(",", names) + "],\"pixelsPerDegree\":" + scale + ",\"picture\":\"data:image/png;base64," + Convert.ToBase64String(stream.ToArray()) + "\"}";
    }

    // The baked country borders as [[lat, lon, lat, lon, ...], ...]; none when the campaign has no land map.
    private static string Borders(string folder, CampaignDefinition campaign)
    {
        if (!File.Exists(Path.Combine(folder, LandMap.TableFile)))
            return "[]";
        LandMap map = LandMap.Load(folder);
        var lines = new List<string>();
        foreach (LandBorder border in map.Borders)
        {
            var points = new List<string>();
            for (int i = 0; i < border.X2.Length; i++)
            {
                double lon = campaign.bounds.Continuous((border.X2[i] / 2.0 + map.Col0) * LandMap.PixelDeg - 180);
                double lat = 90 - (border.Y2[i] / 2.0 + map.Row0) * LandMap.PixelDeg;
                points.Add(lat.ToString("0.###") + "," + lon.ToString("0.###"));
            }
            if (border.Closed && points.Count > 0)
                points.Add(points[0]);
            lines.Add("[" + string.Join(",", points) + "]");
        }
        return "[" + string.Join(",", lines) + "]";
    }
}
