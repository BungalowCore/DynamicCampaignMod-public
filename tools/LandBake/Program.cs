using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (Rework H1b) The land bake: each campaign's land_cells.bin and land_raster.bin (src/Core/Sim/Fronts/LandMap) from the Natural
// Earth 1:50m admin-0 borders, countries.json, the game's heightmap and the campaign's campaign.json. ((Campaign editor on the globe)
// The bake itself is Core's now (LandBaker.BakeCampaign, which the editor's save calls too), and its world data ships with the
// mod in mod/editor/world: this is its caller and its report.)
//
//   dotnet run --project tools/LandBake -c Release -- [--world <folder>] [--out <folder>] [--heightmap <lowres.raw>]
//       [--png <folder>] [--list] [campaign folder name ...]
//
// No campaign named: every campaign under mod/dynamic_campaigns with "landNations". --world is the world data's folder (mod/editor/world
// unless given). --out writes each campaign's files into <folder>/<campaign> instead of the campaign's own folder (to compare a bake with
// the shipped one). --png writes a preview of each campaign's cells; --list prints the bake's country names (what "landNations" may name).
// The heightmap is the game's (SeaPowerDir in the csproj) unless given. Prints, per campaign: the cells per country and side, the bases and
// key cities on neutral or the other side's land, the files' sizes, and a reload through LandMap.Load with its time.
internal static class Program
{
    private static string Meta(string key) => typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;

    private static int Main(string[] args)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        string repo = Path.GetFullPath(Meta("RepoDir"));
        string world = Path.Combine(repo, "mod", "editor", "world"), output = null;
        string heightmap = Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original", "terrain", "data", "lowres.raw"), png = null;
        bool list = false;
        var names = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--world": world = args[++i]; break;
                case "--out": output = args[++i]; break;
                case "--heightmap": heightmap = args[++i]; break;
                case "--png": png = args[++i]; break;
                case "--list": list = true; break;
                default: names.Add(args[i]); break;
            }
        }
        if (!File.Exists(Path.Combine(world, LandBaker.BordersFile)) || !File.Exists(heightmap))
        {
            Console.Error.WriteLine("usage: LandBake [--world <folder with ne_50m_admin_0_countries.shp/.dbf and countries.json>] [--out <folder>] "
                                    + "[--heightmap <lowres.raw>] [--png <folder>] [--list] [campaign ...]");
            return 2;
        }
        var total = Stopwatch.StartNew();
        if (list)
        {
            foreach (string name in LandBaker.CountryNamesOf(world).OrderBy(n => n, StringComparer.Ordinal))
                Console.WriteLine(name);
            return 0;
        }
        string heightmapHash = LandMap.FnvFile(heightmap);
        var (countriesHash, bordersHash) = LandBaker.WorldHashes(world);
        Console.WriteLine($"world data read from {world}; countries {countriesHash}, heightmap {heightmapHash}, borders {bordersHash}, bake code {LandMap.BakerHash}");

        string root = Path.Combine(repo, "mod", "dynamic_campaigns");
        var folders = names.Count > 0 ? names.Select(n => Path.Combine(root, n)).ToList() : Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal).ToList();
        foreach (string folder in folders)
        {
            CampaignDefinition campaign = CampaignDefinition.Load(Path.Combine(folder, "campaign.json"));
            if (campaign.comingSoon || campaign.landNations.Count == 0)
            {
                Console.WriteLine($"\n{Path.GetFileName(folder)}: no \"landNations\" (or coming soon): nothing baked.");
                continue;
            }
            var timer = Stopwatch.StartNew();
            Console.WriteLine($"\n{Path.GetFileName(folder)} ({campaign.name})");
            // ((1.0.1 package 7) The straits that cut the land only: LandBaker.LandHeights.)
            Heightmap heights = LandBaker.LandHeights(campaign, heightmap);
            string into = output != null ? Path.Combine(output, Path.GetFileName(folder)) : folder;
            Directory.CreateDirectory(into);
            LandBaker bake = LandBaker.BakeCampaign(campaign, heights, heightmapHash, world, into);
            foreach (string line in bake.Log)
                Console.WriteLine(line);
            Console.WriteLine($"  baked and written in {timer.ElapsedMilliseconds} ms: {LandMap.TableFile} {new FileInfo(Path.Combine(into, LandMap.TableFile)).Length / 1024} KB, "
                              + $"{LandMap.RasterFile} {new FileInfo(Path.Combine(into, LandMap.RasterFile)).Length / 1024} KB, "
                              + $"{LandBorders.File} {new FileInfo(Path.Combine(into, LandBorders.File)).Length / 1024} KB");
            Report(bake);
            Reload(into, bake);
            if (png != null)
            {
                Directory.CreateDirectory(png);
                Preview(bake, Path.Combine(png, Path.GetFileName(folder) + "_land.png"));
            }
        }
        Console.WriteLine($"\nDone in {total.Elapsed.TotalSeconds:0.0} s.");
        return 0;
    }

    private static void Report(LandBaker bake)
    {
        LandMap map = bake.Map;
        foreach (var side in map.Cells.GroupBy(c => c.StartSide).OrderBy(g => g.Key))
            Console.WriteLine($"  {side.Key}: {side.Count()} cells: "
                              + string.Join(", ", side.GroupBy(c => c.Country).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
        Console.WriteLine($"  coast {map.Cells.Count(c => c.Coast)}, urban {map.Cells.Count(c => c.Urban)}, served by a port {map.Cells.Count(c => c.Ports.Length > 0)}, "
                          + $"terrain {string.Join(" ", map.Cells.GroupBy(c => c.Terrain).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}, "
                          + $"no neighbour {map.Cells.Count(c => c.Neighbours.Length == 0)}, "
                          + $"cells touching the other side at the start {map.Cells.Count(c => c.Neighbours.Any(x => x.StartSide != c.StartSide))}");
        var cellOfBase = map.Cells.SelectMany(c => c.BaseIds.Select(id => (id, c))).ToDictionary(p => p.id, p => p.c);
        var off = new List<string>();
        foreach (BaseDefinition b in bake.Campaign.bases)
        {
            if (cellOfBase.TryGetValue(b.id, out LandCell cell))
            {
                if (cell.StartSide != b.side)
                    off.Add($"{b.id} ({b.side}) on {cell.Country} ({cell.StartSide})");
                continue;
            }
            off.Add($"{b.id} ({b.side}) on {Under(bake, b.lat, b.lon)}");
        }
        Console.WriteLine($"  bases on neutral or the other side's land ({off.Count}): {string.Join("; ", off)}");
        var cities = bake.Campaign.AllKeyCities().Where(c => !map.Cells.Any(x => x.Cities.Contains(c.name))).Select(c => $"{c.name} on {Under(bake, c.lat, c.lon)}").ToList();
        Console.WriteLine($"  key cities in no cell ({cities.Count}): {string.Join("; ", cities)}");
    }

    // What lies under a place that is no cell: a neutral country, land of no country, or the sea.
    private static string Under(LandBaker bake, double lat, double lon)
    {
        LandMap map = bake.Map;
        int best = -1;
        double bestD = double.MaxValue;
        int c0 = (int)Math.Floor((lon + 180) / LandMap.PixelDeg) - map.Col0, r0 = (int)Math.Floor((90 - lat) / LandMap.PixelDeg) - map.Row0;
        for (int dr = -LandBaker.SnapPixels; dr <= LandBaker.SnapPixels; dr++)
            for (int dc = -LandBaker.SnapPixels; dc <= LandBaker.SnapPixels; dc++)
            {
                int r = r0 + dr, c = c0 + dc;
                if (r < 0 || c < 0 || r >= map.Rows || c >= map.Cols || bake.CountryOf[r * map.Cols + c] == 0)
                    continue;
                double d = dr * dr + dc * dc;
                if (d < bestD)
                {
                    bestD = d;
                    best = r * map.Cols + c;
                }
            }
        if (best < 0)
            return "no land (sea, an islet)";
        short country = bake.CountryOf[best];
        return $"{bake.CountryName(country)} ({bake.SideOfCountry(country) ?? "neutral"})";
    }

    // The files read back as the mod reads them: the same cells, the same pixel lookups, and the time.
    private static void Reload(string folder, LandBaker bake)
    {
        var timer = Stopwatch.StartNew();
        LandMap loaded = LandMap.Load(folder);
        long ms = timer.ElapsedMilliseconds;
        LandMap map = bake.Map;
        if (loaded.Cells.Count != map.Cells.Count || loaded.Cells.Zip(map.Cells).Any(p => p.First.Id != p.Second.Id || p.First.Neighbours.Length != p.Second.Neighbours.Length))
            throw new InvalidDataException("the files read back differ from the bake.");
        // ((H TEST 1, K2) The borders too.)
        if (loaded.Borders.Count != map.Borders.Count || loaded.Borders.Zip(map.Borders).Any(p => !p.First.X2.SequenceEqual(p.Second.X2) || !p.First.Y2.SequenceEqual(p.Second.Y2)
                                                                                                     || p.First.A != p.Second.A || p.First.B != p.Second.B))
            throw new InvalidDataException($"the borders read back differ from the bake ({loaded.BordersNote}).");
        var rng = new Random(1);
        for (int k = 0; k < 20000; k++)
        {
            int r = rng.Next(map.Rows), c = rng.Next(map.Cols);
            double lat = 90 - (map.Row0 + r + 0.5) * LandMap.PixelDeg, lon = (map.Col0 + c + 0.5) * LandMap.PixelDeg - 180;
            int want = bake.Raster[r * map.Cols + c];
            if ((loaded.CellAt(lat, lon)?.Index ?? -1) != want - 1)
                throw new InvalidDataException($"the raster read back differs at {lat}, {lon}.");
        }
        Console.WriteLine($"  read back in {ms} ms, about {loaded.Bytes / 1048576.0:0.0} MB: same cells, same lookups");
    }

    // A picture of the cells: sea dark, closed (neutral) land grey, each side's cells in its colour, a cell's shade by its hex, borders
    // between cells darker, between countries black.
    private static void Preview(LandBaker bake, string path)
    {
        LandMap map = bake.Map;
        int w = map.Cols, h = map.Rows;
        var rgb = new byte[w * h * 3];
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                int i = r * w + c, v = bake.Raster[i];
                (int R, int G, int B) col;
                if (bake.Heights[i] < 0)
                    col = (20, 30, 60);
                else if (v == 0)
                    col = bake.CountryOf[i] == 0 ? (90, 90, 80) : (130, 130, 120);
                else
                {
                    LandCell cell = map.Cells[v - 1];
                    int shade = ((cell.Q * 7 + cell.R * 13) % 5 + 5) % 5 * 12;
                    col = cell.StartSide == "blue" ? (60 + shade, 110 + shade, 200) : cell.StartSide == "red" ? (200, 70 + shade, 60 + shade) : (100, 180, 100);
                    bool edge = c + 1 < w && bake.Raster[i + 1] != v || r + 1 < h && bake.Raster[i + w] != v;
                    bool border = c + 1 < w && bake.Raster[i + 1] > 0 && map.Cells[bake.Raster[i + 1] - 1].Country != cell.Country
                                  || r + 1 < h && bake.Raster[i + w] > 0 && map.Cells[bake.Raster[i + w] - 1].Country != cell.Country;
                    if (border)
                        col = (0, 0, 0);
                    else if (edge)
                        col = (col.R * 3 / 4, col.G * 3 / 4, col.B * 3 / 4);
                }
                rgb[i * 3] = (byte)col.R;
                rgb[i * 3 + 1] = (byte)col.G;
                rgb[i * 3 + 2] = (byte)col.B;
            }
        foreach (BaseDefinition b in bake.Campaign.bases)
            Dot(rgb, w, h, map, b.lat, b.lon, b.side == "blue" ? (255, 255, 0) : (255, 0, 255));
        foreach (KeyCityDefinition city in bake.Campaign.AllKeyCities())
            Dot(rgb, w, h, map, city.lat, city.lon, (255, 255, 255));
        WritePng(path, w, h, rgb);
        Console.WriteLine($"  preview: {path}");
    }

    private static void Dot(byte[] rgb, int w, int h, LandMap map, double lat, double lon, (int R, int G, int B) col)
    {
        int c0 = (int)Math.Floor((lon + 180) / LandMap.PixelDeg) - map.Col0, r0 = (int)Math.Floor((90 - lat) / LandMap.PixelDeg) - map.Row0;
        for (int dr = -1; dr <= 1; dr++)
            for (int dc = -1; dc <= 1; dc++)
            {
                int r = r0 + dr, c = c0 + dc;
                if (r < 0 || c < 0 || r >= h || c >= w)
                    continue;
                int i = (r * w + c) * 3;
                rgb[i] = (byte)col.R;
                rgb[i + 1] = (byte)col.G;
                rgb[i + 2] = (byte)col.B;
            }
    }

    private static void WritePng(string path, int w, int h, byte[] rgb)
    {
        using var raw = new MemoryStream();
        for (int y = 0; y < h; y++)
        {
            raw.WriteByte(0);
            raw.Write(rgb, y * w * 3, w * 3);
        }
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            raw.WriteTo(z);
        using var file = File.Create(path);
        file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBE(header, 0, w);
        WriteBE(header, 4, h);
        header[8] = 8;
        header[9] = 2;
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", compressed.ToArray());
        Chunk(file, "IEND", Array.Empty<byte>());
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBE(len, 0, data.Length);
        s.Write(len);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = new byte[4];
        WriteBE(crc, 0, (int)Crc(typeBytes.Concat(data).ToArray()));
        s.Write(crc);
    }

    private static void WriteBE(byte[] b, int offset, int v)
    {
        b[offset] = (byte)(v >> 24);
        b[offset + 1] = (byte)(v >> 16);
        b[offset + 2] = (byte)(v >> 8);
        b[offset + 3] = (byte)v;
    }

    private static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFF;
    }
}
