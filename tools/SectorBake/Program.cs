using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (Rework F3: borders baked like the land cells, and shown on a map before they're final) The sector bake: each
// campaign's sectors.bin (src/Core/Sim/SectorMap: the fill is there, shared with the tests) from campaign.json's "sectors" and the game's
// heightmap, and a preview of the borders.
//
//   dotnet run --project tools/SectorBake -c Release -- [--heightmap <lowres.raw>] [--png <folder>] [campaign folder name ...]
//
// No campaign named: every campaign under mod/dynamic_campaigns with "sectors". --png writes <campaign>_sectors.png into the folder: the
// sectors in their fleet's colour (land paler), the coast, the borders as the map draws them (between fleets thick), the sectors' names, the
// fleet bases and the other bases. Prints, per campaign: each sector's fleet, sea pixels and bases, the fleet bases' sectors, the file's size
// and a reload through SectorMap.Load.
internal static class Program
{
    private static string Meta(string key) => typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;

    private static int Main(string[] args)
    {
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        string repo = Path.GetFullPath(Meta("RepoDir"));
        string heightmap = Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original", "terrain", "data", "lowres.raw"), png = null;
        var names = new List<string>();
        string side = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--heightmap": heightmap = args[++i]; break;
                case "--png": png = args[++i]; break;
                // ((Rework F3b) Another side's fleets on the preview, from the sectors.bin already baked: nothing written but the picture.)
                case "--side": side = args[++i]; break;
                default: names.Add(args[i]); break;
            }
        }
        if (!File.Exists(heightmap))
        {
            Console.Error.WriteLine($"no heightmap at {heightmap}: SectorBake [--heightmap <lowres.raw>] [--png <folder>] [campaign ...]");
            return 2;
        }
        var total = Stopwatch.StartNew();
        string heightmapHash = LandMap.FnvFile(heightmap), toolHash = SectorMap.ToolHashOf(Path.Combine(repo, "src", "Core", "Sim", "SectorMap.cs"));
        string root = Path.Combine(repo, "mod", "dynamic_campaigns");
        var folders = names.Count > 0 ? names.Select(n => Path.Combine(root, n)).ToList() : Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal).ToList();
        foreach (string folder in folders)
        {
            CampaignDefinition campaign = CampaignDefinition.Load(Path.Combine(folder, "campaign.json"));
            if (campaign.comingSoon || campaign.sectors.Count == 0)
            {
                Console.WriteLine($"\n{Path.GetFileName(folder)}: no \"sectors\" (or coming soon): nothing baked.");
                continue;
            }
            if (side != null)
            {
                // (The side's fleets given the sectors in memory only; the baked map read, not baked again.)
                foreach (SectorDefinition sector in campaign.sectors)
                    sector.fleet = sector.FleetOf(side);
                campaign.CommandSideId = side;
                SectorMap baked = SectorMap.Load(folder);
                Report(campaign, baked);
                if (png != null)
                {
                    Directory.CreateDirectory(png);
                    Preview(campaign, baked, Path.Combine(png, $"{Path.GetFileName(folder)}_{side}_fleets.png"));
                }
                continue;
            }
            var timer = Stopwatch.StartNew();
            Console.WriteLine($"\n{Path.GetFileName(folder)} ({campaign.name})");
            Heightmap heights = Heightmap.Load(campaign.bounds, heightmap).Carve(campaign.straits);
            SectorMap map = SectorMap.Bake(campaign, heights);
            map.HeightmapHash = heightmapHash;
            map.ToolHash = toolHash;
            map.Note = $"SectorBake rules {SectorMap.RulesVersion}";
            map.Write(folder);
            Console.WriteLine($"  baked in {map.LoadMs} ms, written in {timer.ElapsedMilliseconds} ms: {SectorMap.File} {new FileInfo(Path.Combine(folder, SectorMap.File)).Length / 1024} KB, "
                              + $"{map.Cols} x {map.Rows} pixels");
            Report(campaign, map);
            Reload(folder, map);
            if (png != null)
            {
                Directory.CreateDirectory(png);
                Preview(campaign, map, Path.Combine(png, Path.GetFileName(folder) + "_sectors.png"));
            }
        }
        Console.WriteLine($"\nDone in {total.Elapsed.TotalSeconds:0.0} s.");
        return 0;
    }

    private static string PlayerSide(CampaignDefinition campaign) => campaign.sides.FirstOrDefault(s => s.Playable)?.id;
    // ((Rework F3b) The report and the preview show the command side's fleets (CampaignDefinition.CommandSideId): the enemy's fleets in
    // campaign.json only feed its supply chain; the bake itself reads no fleet.)

    private static void Report(CampaignDefinition campaign, SectorMap map)
    {
        string player = PlayerSide(campaign);
        var basesOf = campaign.bases.GroupBy(b => map.SectorAt(b.lat, b.lon)).ToDictionary(g => g.Key ?? "?", g => g.ToList());
        foreach (FleetDefinition fleet in campaign.FleetsOf(campaign.CommandSideId))
        {
            BaseDefinition home = campaign.bases.FirstOrDefault(b => b.id == fleet.@base);
            string homeSector = home != null ? map.SectorAt(home.lat, home.lon) : null;
            string homeFleet = campaign.sectors.FirstOrDefault(s => s.id == homeSector)?.fleet;
            Console.WriteLine($"  fleet {fleet.name} ({fleet.id}), base {home?.name ?? "none"} ({home?.side ?? "-"}) in {homeSector ?? "-"}"
                              + (homeFleet != fleet.id ? $" (OF ANOTHER FLEET: {homeFleet})" : ""));
            foreach (SectorDefinition sector in campaign.sectors.Where(s => s.fleet == fleet.id))
            {
                int i = map.Index(sector.id);
                List<BaseDefinition> here = basesOf.TryGetValue(sector.id, out var list) ? list : new List<BaseDefinition>();
                Console.WriteLine($"    {sector.name} ({sector.id}): {map.SeaPixels[i]} sea pixels, label {map.Labels[i].Lat:0.0},{map.Labels[i].Lon:0.0}; "
                                  + $"bases: {string.Join(", ", here.Select(b => b.id + (b.side == player ? "" : "*")))}");
            }
        }
        int zero = map.Raster.Count(v => SectorMap.SectorOf(v) < 0);
        Console.WriteLine($"  pixels without a sector: {zero} (must be 0); * = the other side's base at the start");
        if (zero > 0)
            throw new InvalidDataException("a pixel without a sector.");
    }

    // The file read back as the mod reads it: the same raster, labels and lookups.
    private static void Reload(string folder, SectorMap map)
    {
        SectorMap loaded = SectorMap.Load(folder);
        if (!loaded.Raster.SequenceEqual(map.Raster) || !loaded.SectorIds.SequenceEqual(map.SectorIds) || loaded.CampaignHash != map.CampaignHash
            || loaded.Cols != map.Cols || loaded.Rows != map.Rows || loaded.Col0 != map.Col0 || loaded.Row0 != map.Row0)
            throw new InvalidDataException("the file read back differs from the bake.");
        Console.WriteLine($"  read back in {loaded.LoadMs} ms: the same raster; {SectorMap.BordersOf(loaded).All.Count} border lines");
    }

    // ---- The preview ----

    private static readonly Color[] FleetColours =
    {
        Color.FromArgb(66, 133, 244), Color.FromArgb(234, 67, 53), Color.FromArgb(251, 188, 4), Color.FromArgb(52, 168, 83),
        Color.FromArgb(171, 71, 188), Color.FromArgb(0, 172, 193), Color.FromArgb(255, 112, 67),
    };

    private static void Preview(CampaignDefinition campaign, SectorMap map, string path)
    {
        // (Wide enough to read; the rows stretched by the middle latitude's secant, as a Mercator map near it: the Atlantic's north not
        // squashed. The legend in a band under the map.)
        double scale = Math.Max(1, 1800.0 / map.Cols), midLat = 90 - (map.Row0 + map.Rows / 2.0) * SectorMap.PixelDeg;
        double yScale = scale / Math.Max(0.4, Math.Cos(midLat * Math.PI / 180));
        const int band = 150;
        int w = (int)Math.Round(map.Cols * scale), mapH = (int)Math.Round(map.Rows * yScale), h = mapH + band;
        string player = campaign.CommandSideId ?? PlayerSide(campaign);
        var fleetIndex = campaign.FleetsOf(campaign.CommandSideId).Select((f, k) => (f.id, k)).ToDictionary(p => p.id, p => p.k);
        // (Many regions a fleet) Each region in its fleet's colour, lighter or darker: neighbours of one fleet never the same shade
        // (a greedy colouring over the regions that touch at sea).
        int n = map.SectorIds.Length;
        var touches = new HashSet<(int, int)>();
        for (int r = 0; r < map.Rows; r++)
            for (int c = 0; c < map.Cols; c++)
            {
                byte v = map.At(r, c);
                if (!SectorMap.IsSea(v))
                    continue;
                foreach (byte o in new[] { map.At(r, c + 1), map.At(r + 1, c) })
                    if (SectorMap.IsSea(o) && SectorMap.SectorOf(o) != SectorMap.SectorOf(v))
                        touches.Add((SectorMap.SectorOf(v), SectorMap.SectorOf(o)));
            }
        double[] shades = { 1.0, 0.68, 1.28, 0.84, 1.14, 0.56 };
        var shadeOf = new int[n];
        for (int s = 0; s < n; s++)
        {
            var taken = Enumerable.Range(0, s).Where(o => campaign.sectors[o].fleet == campaign.sectors[s].fleet && (touches.Contains((s, o)) || touches.Contains((o, s))))
                .Select(o => shadeOf[o]).ToHashSet();
            shadeOf[s] = Enumerable.Range(0, shades.Length).FirstOrDefault(k => !taken.Contains(k));
        }
        var colours = new Color[n];
        for (int s = 0; s < n; s++)
        {
            double f = shades[shadeOf[s]];
            Color b = FleetColours[fleetIndex[campaign.sectors[s].fleet] % FleetColours.Length];
            colours[s] = Color.FromArgb(Clamp(b.R * f), Clamp(b.G * f), Clamp(b.B * f));
        }
        using var raster = new Bitmap(map.Cols, map.Rows, PixelFormat.Format24bppRgb);
        BitmapData data = raster.LockBits(new Rectangle(0, 0, map.Cols, map.Rows), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        var bytes = new byte[data.Stride * map.Rows];
        for (int r = 0; r < map.Rows; r++)
            for (int c = 0; c < map.Cols; c++)
            {
                byte v = map.At(r, c);
                Color col = colours[SectorMap.SectorOf(v)];
                bool sea = SectorMap.IsSea(v);
                // (Land: pale, the sector's tint over grey; the coast dark.)
                bool coast = !sea && (Sea(map, r, c + 1) || Sea(map, r, c - 1) || Sea(map, r + 1, c) || Sea(map, r - 1, c));
                if (coast)
                    col = Color.FromArgb(40, 40, 40);
                else if (!sea)
                    col = Color.FromArgb(Clamp(200 + (col.R - 200) * 0.25), Clamp(200 + (col.G - 200) * 0.25), Clamp(195 + (col.B - 195) * 0.25));
                int o = r * data.Stride + c * 3;
                bytes[o] = col.B;
                bytes[o + 1] = col.G;
                bytes[o + 2] = col.R;
            }
        Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        raster.UnlockBits(data);

        using var image = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(image))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.Clear(Color.White);
            g.DrawImage(raster, new Rectangle(0, 0, w, mapH));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            PointF At(double lat, double lon) => new PointF((float)(((lon + 180) / SectorMap.PixelDeg - map.Col0) * scale), (float)(((90 - lat) / SectorMap.PixelDeg - map.Row0) * yScale));
            // The borders as the map draws them (SectorMap.BordersOf): between two fleets thick, else thin.
            var fleetOf = campaign.sectors.ToDictionary(s => s.id, s => s.fleet);
            using var thin = new Pen(Color.FromArgb(230, 255, 255, 255), 1.6f);
            using var thick = new Pen(Color.FromArgb(240, 0, 0, 0), 3.2f);
            foreach (LandBorders.Line line in SectorMap.BordersOf(map).All.OrderBy(l => fleetOf[l.A] != fleetOf[l.B]))
            {
                if (line.Lat.Length < 2)
                    continue;
                PointF[] points = line.Lat.Select((lat, k) => At(lat, line.Lon[k])).ToArray();
                Pen pen = fleetOf[line.A] != fleetOf[line.B] ? thick : thin;
                if (line.Closed)
                    g.DrawPolygon(pen, points);
                else
                    g.DrawLines(pen, points);
            }
            using var small = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var baseFont = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sectorFont = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            // The other bases: the player's side's dark blue, the other side's dark red (as at the start).
            foreach (BaseDefinition b in campaign.bases)
            {
                PointF p = At(b.lat, b.lon);
                using var brush = new SolidBrush(b.side == player ? Color.FromArgb(10, 30, 120) : Color.FromArgb(150, 10, 10));
                g.FillEllipse(brush, p.X - 2.5f, p.Y - 2.5f, 5, 5);
                Halo(g, b.name, small, brush.Color, p.X + 4, p.Y - 6);
            }
            // The fleet bases: a big square in the fleet's colour, named.
            foreach (FleetDefinition fleet in campaign.FleetsOf(campaign.CommandSideId))
            {
                BaseDefinition home = campaign.bases.FirstOrDefault(b => b.id == fleet.@base);
                if (home == null)
                    continue;
                PointF p = At(home.lat, home.lon);
                Color col = FleetColours[fleetIndex[fleet.id] % FleetColours.Length];
                using var brush = new SolidBrush(col);
                g.FillRectangle(Brushes.Black, p.X - 7, p.Y - 7, 14, 14);
                g.FillRectangle(brush, p.X - 5, p.Y - 5, 10, 10);
                Halo(g, $"{fleet.name} base: {home.name}", baseFont, Color.Black, p.X + 9, p.Y + 4);
            }
            // The sectors' names at their label points.
            // (Moved down, then up, a line at a time, off a name already written: small regions side by side.)
            var written = new List<RectangleF>();
            for (int s = 0; s < map.SectorIds.Length; s++)
            {
                PointF p = At(map.Labels[s].Lat, map.Labels[s].Lon);
                string text = campaign.sectors[s].name.ToUpperInvariant();
                SizeF size = g.MeasureString(text, sectorFont);
                float x = Math.Max(4, Math.Min(w - size.Width - 4, p.X - size.Width / 2)), y0 = Math.Max(4, Math.Min(mapH - size.Height - 4, p.Y - size.Height / 2));
                RectangleF box = new RectangleF(x, y0, size.Width, size.Height);
                for (int k = 1; k < 12 && written.Any(r => r.IntersectsWith(box)); k++)
                    box.Y = y0 + (k % 2 == 1 ? 1 : -1) * ((k + 1) / 2) * (size.Height - 2);
                written.Add(box);
                Halo(g, text, sectorFont, Color.Black, box.X, box.Y);
            }
            // The legend: each fleet's colour, name, base and sectors.
            using var legendFont = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var titleFont = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
            var rows = new List<(Color Colour, string Text)>();
            foreach (FleetDefinition fleet in campaign.FleetsOf(campaign.CommandSideId))
                rows.Add((FleetColours[fleetIndex[fleet.id] % FleetColours.Length],
                    $"{fleet.name} (base {campaign.bases.FirstOrDefault(b => b.id == fleet.@base)?.name ?? "none"}): "
                    + $"{campaign.sectors.Count(s => s.fleet == fleet.id)} sea regions"));
            string title = $"{campaign.name}: {campaign.SeaRegionSet?.name} sea regions ({n}, the same for both sides), {player} side's fleets (draft, for approval)";
            float top = mapH + 4;
            g.DrawString(title, titleFont, Brushes.Black, 14, top);
            for (int k = 0; k < rows.Count; k++)
            {
                using var brush = new SolidBrush(rows[k].Colour);
                g.FillRectangle(brush, 14, top + 28 + k * 19, 16, 14);
                g.DrawString(rows[k].Text, legendFont, Brushes.Black, 36, top + 26 + k * 19);
            }
            g.DrawString("Thick black: fleet borders. Thin white: region borders. Land pale (it takes its nearest sea's sector). Blue dots: own bases, red: the enemy's at the start.",
                legendFont, Brushes.Black, 14, top + 30 + rows.Count * 19);
        }
        image.Save(path, ImageFormat.Png);
        Console.WriteLine($"  preview: {path}");
    }

    private static bool Sea(SectorMap map, int r, int c) => r >= 0 && c >= 0 && r < map.Rows && c < map.Cols && SectorMap.IsSea(map.At(r, c));

    private static int Clamp(double v) => Math.Max(0, Math.Min(255, (int)Math.Round(v)));

    // Text with a white halo, readable over any colour.
    private static void Halo(Graphics g, string text, Font font, Color colour, float x, float y)
    {
        using var path = new GraphicsPath();
        path.AddString(text, font.FontFamily, (int)font.Style, font.Size, new PointF(x, y), StringFormat.GenericDefault);
        using var halo = new Pen(Color.FromArgb(220, 255, 255, 255), 3.5f) { LineJoin = LineJoin.Round };
        g.DrawPath(halo, path);
        using var brush = new SolidBrush(colour);
        g.FillPath(brush, path);
    }
}
