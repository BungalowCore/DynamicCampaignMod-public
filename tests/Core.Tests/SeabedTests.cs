using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.23: ships ran aground on Kuroshima, an island of 1.5 km the campaign's 3 nm heightmap misses; a full fix) The game's own seabed round a battle (Geo/Seabed: its DEM,
// 1/120°), the AI's ways, holds and stations checked on it (SeaWays.Refine, BattleOrders.Plot), and the keel watch looking at it.
internal static class SeabedTests
{
    private static NavGrid Nav => TestWorld.Nav;

    // The room Frunze Group's way keeps (BattleOrders.ClearOf): its escorts' 2 nm stations and a margin.
    private const double Room = 2 + BattleOrders.StationMarginNm;

    // Islets of `radiusNm` round each point, 10 m high, on a sea 3000 m deep.
    private static Func<double, double, short> Islets(params (GeoPoint At, double RadiusNm)[] islets) => (lat, lon) =>
        islets.Any(i => Flat(new GeoPoint(lat, lon), i.At) <= i.RadiusNm) ? (short)10 : (short)-3000;

    private static double Flat(GeoPoint a, GeoPoint b)
    {
        double dy = (a.Lat - b.Lat) * 60, dx = (a.Lon - b.Lon) * 60 * Math.Cos(a.Lat * Math.PI / 180);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static SeabedFiles MadeSeabed(params (GeoPoint At, double RadiusNm)[] islets) =>
        new SeabedFiles(centre => Seabed.Made(centre, Islets(islets), p => Nav.DepthM(p)));

    // The nearest a way's legs come to `p` (every 0.05 nm).
    private static double Nearest(List<GeoPoint> way, GeoPoint p, bool loop = false)
    {
        double nearest = double.MaxValue;
        int legs = loop && way.Count > 2 ? way.Count : way.Count - 1;
        for (int i = 0; i < legs; i++)
        {
            GeoPoint a = way[i], b = way[(i + 1) % way.Count];
            int steps = Math.Max(1, (int)Math.Ceiling(GeoPoint.DistanceNm(a, b) / 0.05));
            for (int s = 0; s <= steps; s++)
                nearest = Math.Min(nearest, Flat(new GeoPoint(a.Lat + (b.Lat - a.Lat) * s / steps, a.Lon + (b.Lon - a.Lon) * s / steps), p));
        }
        return way.Count == 1 ? Flat(way[0], p) : nearest;
    }

    // An LZ4 block as the game's tiles have them: literals, then a match copied from 2 bytes back (overlapping), then the last
    // literals; one whose match reaches back before the start, or that gives too few bytes, is refused.
    public static void AnLz4BlockIsDecodedAndABadOneRefused()
    {
        byte[] block = { 0x22, (byte)'A', (byte)'B', 2, 0, 0x10, (byte)'C' };
        string text = new string(Seabed.Lz4Block(block, block.Length, 9).Select(b => (char)b).ToArray());
        Assert.True(text == "ABABABABC", $"AB, 6 more from 2 back, then C ({text})");
        bool Refused(byte[] bad, int length)
        {
            try { Seabed.Lz4Block(bad, bad.Length, length); }
            catch (InvalidDataException) { return true; }
            return false;
        }
        Assert.True(Refused(new byte[] { 0x22, (byte)'A', (byte)'B', 5, 0, 0x10, (byte)'C' }, 9), "a match from before the start: refused");
        Assert.True(Refused(block, 12), "too few bytes: refused");
        Assert.True(Refused(new byte[] { 0xF0 }, 20), "cut short: refused");
    }

    // A naive LZ4 encoder (matches from 2 bytes back only: a tile's repeated metres).
    private static byte[] Lz4(byte[] data)
    {
        var o = new List<byte>(data.Length / 64);
        void Length(int n)
        {
            for (; n >= 255; n -= 255)
                o.Add(255);
            o.Add((byte)n);
        }
        int literal = 0, i = 0;
        while (i < data.Length)
        {
            int run = 0;
            if (i >= 2)
                while (i + run < data.Length && data[i + run] == data[i + run - 2])
                    run++;
            if (run < 4)
            {
                i++;
                continue;
            }
            int count = i - literal, match = run - 4;
            o.Add((byte)((Math.Min(count, 15) << 4) | Math.Min(match, 15)));
            if (count >= 15)
                Length(count - 15);
            o.AddRange(new ArraySegment<byte>(data, literal, count));
            o.Add(2);
            o.Add(0);
            if (match >= 15)
                Length(match - 15);
            i += run;
            literal = i;
        }
        int last = data.Length - literal;
        o.Add((byte)(Math.Min(last, 15) << 4));
        if (last >= 15)
            Length(last - 15);
        o.AddRange(new ArraySegment<byte>(data, literal, last));
        return o.ToArray();
    }

    // A tile file of the game's (y3x16.lz4: 30-50N, 120-140E), its block and footer, made here: 100 m deep with a 3-pixel islet
    // 20 m high at 33.1N 129.1E, read at the game's pixels (Seabed.PixelX, PixelY). Where the game stamps a chunk (chunk_X_Y.dat),
    // and in a tile with no file (south of 30N), the campaign's heightmap's depth (the fallback) instead.
    public static void ATileIsReadAtTheGamesPixelsItsStampsAndMissingTilesLeftToTheHeightmap()
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-seabed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            const int n = Seabed.TilePixels;
            var tile = new byte[2 * n * n];
            for (int k = 0; k < n * n; k++)
            {
                tile[2 * k] = 0x9C;
                tile[2 * k + 1] = 0xFF;
            }
            var islet = new GeoPoint(33.1, 129.1);
            int ix = Seabed.PixelX(islet.Lon) - 15 * n, iy = Seabed.PixelY(islet.Lat) - 2 * n;
            for (int y = iy - 1; y <= iy + 1; y++)
                for (int x = ix - 1; x <= ix + 1; x++)
                {
                    tile[2 * (y * n + x)] = 20;
                    tile[2 * (y * n + x) + 1] = 0;
                }
            File.WriteAllBytes(Path.Combine(folder, Seabed.TileName(15, 2)), Lz4(tile).Concat(new byte[4]).ToArray());
            var stamped = new GeoPoint(32.5, 128.5);
            File.WriteAllText(Path.Combine(folder, $"chunk_{Seabed.PixelX(stamped.Lon) / Seabed.StampPixels}_{Seabed.PixelY(stamped.Lat) / Seabed.StampPixels}.dat"), "[Modifications]\nNumberOfMods=0\n");

            Seabed seabed = Seabed.Load(folder, new GeoPoint(32, 129), _ => 7);
            Assert.True(seabed.DepthM(new GeoPoint(33.5, 129.5)) == 100, $"the tile's sea, 100 m ({seabed.DepthM(new GeoPoint(33.5, 129.5))})");
            Assert.True(seabed.DepthM(islet) == -20 && seabed.DepthM(Seabed.PixelCentre(Seabed.PixelX(islet.Lon) + 1, Seabed.PixelY(islet.Lat) - 1)) == -20,
                        $"the islet, 20 m high ({seabed.DepthM(islet)})");
            Assert.True(seabed.DepthM(Seabed.PixelCentre(Seabed.PixelX(islet.Lon) + 2, Seabed.PixelY(islet.Lat))) == 100, "a pixel beyond it: sea");
            Assert.True(seabed.DepthM(stamped) == 7, $"a chunk the game stamps: the heightmap's ({seabed.DepthM(stamped)})");
            Assert.True(seabed.DepthM(new GeoPoint(29.5, 129)) == 7, "a tile with no file: the heightmap's");
            Assert.True(seabed.DepthM(new GeoPoint(25, 129)) == 7, "outside the window: the heightmap's");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // ((Istanbul) A chunk the game stamps keeps its ground for standing land units (LandHeightM): a tile made here, 30 m
    // high all over, a stamp file with three height points in the game's units (TerrainEditFiles.ReadV0Heights): one at a pixel's centre dug
    // 8 m under water, one on the edge between two pixels dug too (both pixels water), one raised to 60 m (never above the DEM's own: the
    // lowest counts). Every other pixel of the chunk its DEM's 30 m; the ships' depth (DepthM) there the heightmap's as before; outside the
    // chunk both the DEM's.
    public static void AStampedChunkKeepsItsGroundForLandUnits()
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-seabed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            const int n = Seabed.TilePixels;
            var tile = new byte[2 * n * n];
            for (int k = 0; k < n * n; k++)
                tile[2 * k] = 30;
            File.WriteAllBytes(Path.Combine(folder, Seabed.TileName(15, 2)), Lz4(tile).Concat(new byte[4]).ToArray());
            var inChunk = new GeoPoint(32.5, 128.5);
            int sx = Seabed.PixelX(inChunk.Lon) / Seabed.StampPixels, sy = Seabed.PixelY(inChunk.Lat) / Seabed.StampPixels;
            // (Point x 24, y 24: the centre of the chunk's pixel 9, 11. Point x 31, y 30: the edge between its pixels 12 and 13 of row 14.
            // -0.4761 of the game's units: 8 m under water. 0.8929: 60 m.)
            File.WriteAllText(Path.Combine(folder, $"chunk_{sx}_{sy}.dat"),
                              "[Modifications]\nNumberOfMods=3\nPosition1=1151,24,24,-0.4761\nPosition2=1470,31,30,-0.4761\nPosition3=500,40,40,0.8929\n[VegetationMask]\nNumberOfEntries=0\n");
            Assert.True(Math.Abs(Seabed.StampMetres(-0.4761) + 8) < 0.01 && Math.Abs(Seabed.StampMetres(0.8929) - 60) < 0.01 && Math.Abs(Seabed.StampMetres(-2.9762) + 100) < 0.01,
                        $"the game's units: {Seabed.StampMetres(-0.4761):0.00}, {Seabed.StampMetres(0.8929):0.00}, {Seabed.StampMetres(-2.9762):0.00} m");

            Seabed seabed = Seabed.Load(folder, new GeoPoint(32, 129), _ => 7);
            GeoPoint Pixel(int x, int y) => Seabed.PixelCentre(sx * Seabed.StampPixels + x, sy * Seabed.StampPixels + y);
            Assert.True(seabed.Stamped(inChunk) && seabed.DepthM(inChunk) == 7, $"the ships' depth in the chunk: the heightmap's ({seabed.DepthM(inChunk)})");
            Assert.True(seabed.LandHeightM(inChunk) == 30 && seabed.LandHeightM(Pixel(0, 0)) == 30 && seabed.LandHeightM(Pixel(23, 23)) == 30,
                        $"the ground in the chunk: the DEM's 30 m ({seabed.LandHeightM(inChunk)})");
            Assert.True(seabed.LandHeightM(Pixel(9, 11)) == -8, $"a point dug at a pixel's centre: water ({seabed.LandHeightM(Pixel(9, 11))})");
            Assert.True(seabed.LandHeightM(Pixel(8, 11)) == 30 && seabed.LandHeightM(Pixel(10, 11)) == 30 && seabed.LandHeightM(Pixel(9, 10)) == 30 && seabed.LandHeightM(Pixel(9, 12)) == 30,
                        "the pixels beside it: the DEM's");
            Assert.True(seabed.LandHeightM(Pixel(12, 14)) == -8 && seabed.LandHeightM(Pixel(13, 14)) == -8 && seabed.LandHeightM(Pixel(11, 14)) == 30 && seabed.LandHeightM(Pixel(14, 14)) == 30,
                        $"a point dug on an edge: both its pixels water ({seabed.LandHeightM(Pixel(12, 14))}, {seabed.LandHeightM(Pixel(13, 14))})");
            Assert.True(seabed.LandHeightM(Pixel(17, 19)) == 30, $"a point raised: the DEM's still ({seabed.LandHeightM(Pixel(17, 19))})");
            var outside = new GeoPoint(33.5, 129.5);
            Assert.True(!seabed.Stamped(outside) && seabed.DepthM(outside) == -30 && seabed.LandHeightM(outside) == 30, "outside the chunk: the DEM's for both");
            Assert.True(seabed.LandHeightM(new GeoPoint(25, 129)) == -7, "outside the window: the heightmap's, turned round");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // The game's own files: Kuroshima off Hirado (33.14167N 129.575E), 12 m high, where the campaign's heightmap has 20 m of water
    // or more; read in a second or so, and kept for the battles near it.
    public static void TheGamesSeabedHasKuroshimaTheHeightmapMisses()
    {
        string folder = Path.GetDirectoryName(TestPaths.Heightmap);
        var kuroshima = new GeoPoint(33.14167, 129.575);
        Assert.True(Nav.DepthM(kuroshima) >= NavGrid.OpenWaterDepthM, $"(the campaign's heightmap: {Nav.DepthM(kuroshima)} m of water)");
        var files = new SeabedFiles(folder, p => Nav.DepthM(p));
        var timer = Stopwatch.StartNew();
        Seabed seabed = files.Around(new GeoPoint(33.1, 129.5));
        double seconds = timer.Elapsed.TotalSeconds;
        Assert.True(seabed.DepthM(kuroshima) == -12, $"Kuroshima 12 m high in the game's DEM ({-seabed.DepthM(kuroshima)} m)");
        Assert.True(seconds < 3, $"read in {seconds:0.00} s");
        Assert.True(files.Around(new GeoPoint(34, 130)) == seabed && files.Loads == 1, "a battle within 2° of it: the same window");
        Console.WriteLine($"    (the seabed window read in {seconds:0.00} s)");
    }

    // A straight leg across an islet the campaign's grid has as open water: taken round it, clear by the room asked (2.25 nm, less
    // the half a mile of a pixel) all along, from the same start to the same end. A point on the islet: moved off it.
    public static void RefineTakesALegRoundAnIsletTheGridMisses()
    {
        GeoPoint a = AiInBattleTests.FarOut, b = GeoPoint.Offset(a, 90, 40), middle = GeoPoint.Offset(a, 90, 20);
        List<GeoPoint> way = SeaWays.Route(Nav, a, b);
        Assert.True(way.Count == 2 && Nearest(way, middle) < 0.1, "(the grid's way: straight across the islet)");
        Seabed seabed = Seabed.Made(a, Islets((middle, 0.8)), p => Nav.DepthM(p));
        List<GeoPoint> refined = SeaWays.Refine(way, seabed.DepthM, NavGrid.OpenWaterDepthM, 2.25);
        Assert.True(refined.Count >= 3 && refined[0].Equals(a) && refined[refined.Count - 1].Equals(b), $"round it, start and end kept ({refined.Count} points)");
        Assert.True(Nearest(refined, middle) >= 0.8 + 2.25 - 0.5, $"clear of it all along ({Nearest(refined, middle):0.00} nm from its middle)");
        Assert.True(NavGrid.LengthNm(refined) < 45, $"not far round ({NavGrid.LengthNm(refined):0.0} nm for 40)");

        List<GeoPoint> onIt = SeaWays.Refine(new List<GeoPoint> { a, middle }, seabed.DepthM, NavGrid.OpenWaterDepthM, 2.25);
        Assert.True(Flat(onIt[onIt.Count - 1], middle) >= 0.8 + 2.25 - 0.5 && Flat(onIt[onIt.Count - 1], middle) < 4.5,
                    $"its end off the islet, near it ({Flat(onIt[onIt.Count - 1], middle):0.0} nm)");
    }

    // (Plot) Frunze Group sent after DESRON 15, 60 nm off, an islet on the straight way between: its way round it, clear by its
    // formation's room; without the game's seabed it sails across. An islet where DESRON 15 starts: its way ends off it and its search
    // box keeps clear of it.
    public static void AnAttackSailsRoundAnIsletAndSearchesClearOfIt()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        AiInBattleTests.Tasked(sim, frunze, new InterceptTask { TargetId = desron.Id });
        GeoPoint middle = GeoPoint.Offset(AiInBattleTests.FarOut, 90, 30);
        BattleUnit Plotted()
        {
            BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
            return AiInBattleTests.LeaderOf(plan, frunze);
        }
        BattleUnit leader = Plotted();
        Assert.True(Nearest(new[] { leader.Position }.Concat(leader.Path).ToList(), middle) < 0.5, "(on the campaign's heightmap alone: across the islet)");

        sim.Battles.Seabed = MadeSeabed((middle, 0.8));
        leader = Plotted();
        List<GeoPoint> way = new[] { leader.Position }.Concat(leader.Path).ToList();
        Assert.True(Nearest(way, middle) >= 0.8 + Room - 0.5, $"round the islet ({Nearest(way, middle):0.00} nm off its middle)");
        Assert.True(GeoPoint.DistanceNm(way[way.Count - 1], desron.Position) < 3, "still for where DESRON 15 starts");

        sim.Battles.Seabed = MadeSeabed((desron.Position, 0.8));
        leader = Plotted();
        way = new[] { leader.Position }.Concat(leader.Path).ToList();
        GeoPoint end = way[way.Count - 1];
        Assert.True(Flat(end, desron.Position) >= 0.8 + 1 && Nearest(way, desron.Position) >= 0.8 + 0.5, $"its way ends off the islet ({Flat(end, desron.Position):0.0} nm)");
        // (No 8, 6 or 4 nm box round there keeps the room: a racetrack that does.)
        Assert.True(leader.Loop?.Count >= 2 && Nearest(leader.Loop, desron.Position, loop: true) >= 0.8 + Room - 0.5
                    && Nearest(new List<GeoPoint> { end, leader.Loop[0] }, desron.Position) >= 0.8 + Room - 0.5,
                    $"its loop clear of it ({leader.Loop?.Count} points, {Nearest(leader.Loop, desron.Position, loop: true):0.0} nm)");
    }

    // (Plot) Frunze Group on station, its racetrack across our bearing straight over an islet 4 nm north of it: turned or narrowed
    // clear of it by its formation's room; without the game's seabed, across it.
    public static void AHoldingRacetrackKeepsOffAnIslet()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        AiInBattleTests.Tasked(sim, frunze, new StationTask { Point = frunze.Position });
        GeoPoint islet = GeoPoint.Offset(frunze.Position, 0, 4);
        BattleUnit Plotted() => AiInBattleTests.LeaderOf(sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron)), frunze);
        BattleUnit leader = Plotted();
        Assert.True(leader.Loop?.Count == 2 && Nearest(leader.Loop, islet) < 0.5, "(on the campaign's heightmap alone: its racetrack across the islet)");

        sim.Battles.Seabed = MadeSeabed((islet, 0.6));
        leader = Plotted();
        Assert.True(leader.Loop?.Count == 2 && Nearest(leader.Loop, islet) >= 0.6 + Room - 0.5,
                    $"its racetrack clear of the islet ({Nearest(leader.Loop, islet):0.00} nm off it)");
    }

    // (Plot) Frunze Group holding 1.3 nm from an islet: no racetrack keeps its 2 nm stations off it, so its three escorts are drawn in,
    // each the same, to the room left (less a quarter mile), half a mile at least; on the campaign's heightmap alone, 2 nm.
    public static void StationsAreDrawnInNearAnIslet()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        AiInBattleTests.Tasked(sim, frunze, new StationTask { Point = frunze.Position });
        GeoPoint islet = GeoPoint.Offset(frunze.Position, 90, 1.3);
        List<double> Stations()
        {
            BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
            return plan.Units.Where(u => u.TaskForce == frunze && u.ShipIndex > 0 && u.Station.HasValue)
                .Select(u => Math.Sqrt(u.Station.Value.Right * u.Station.Value.Right + u.Station.Value.Ahead * u.Station.Value.Ahead)).ToList();
        }
        List<double> wide = Stations();
        Assert.True(wide.Count == 3 && wide.All(d => Math.Abs(d - 2) < 0.02), $"(its escorts 2 nm out: {string.Join(", ", wide.Select(d => d.ToString("0.00")))})");

        sim.Battles.Seabed = MadeSeabed((islet, 0.3));
        List<double> near = Stations();
        // (Its racetrack runs through where it starts; the islet's nearest pixel of the game's seabed within half a mile of its middle.)
        Assert.True(near.Count == 3 && near.All(d => d >= BattleOrders.StationLeastNm - 0.01 && d < 1.3 + 0.5 - BattleOrders.StationMarginNm)
                    && near.Max() - near.Min() < 0.02,
                    $"drawn in, each the same ({string.Join(", ", near.Select(d => d.ToString("0.00")))} nm)");
    }

    // The keel watch on the game's seabed: an islet 1.5 nm ahead of a ship at 30 kn (2.5 nm ahead looked at), which the campaign's
    // heightmap has as open ocean: turned onto a course clear of it; looking at the heightmap, left alone.
    public static void TheKeelWatchTurnsOnTheFineDepth()
    {
        GeoPoint at = AiInBattleTests.FarOut, islet = GeoPoint.Offset(at, 90, 1.5);
        Seabed seabed = Seabed.Made(at, Islets((islet, 0.3)), p => Nav.DepthM(p));
        Assert.True(KeelWatch.Look(Nav, at, 90, 30) == null, "(on the campaign's heightmap: nothing ahead)");
        KeelTurn turn = KeelWatch.Look(Nav, seabed.DepthM, at, 90, 30);
        Assert.True(turn != null && turn.Turned && GeoPoint.DistanceNm(at, turn.Shallow) <= 1.5, $"the islet ahead: turned ({turn?.Shallow})");
        Assert.True(KeelWatch.Shallows(seabed.DepthM, at, turn.Course, KeelWatch.AheadNm(30)) == null, $"onto a course clear of it ({turn.Course:0})");

        // Sailing by waypoints for one beyond the islet: back to it round the islet.
        GeoPoint next = GeoPoint.Offset(at, 90, 6);
        turn = KeelWatch.Look(Nav, seabed.DepthM, at, 0, 30, next);
        Assert.True(turn != null && turn.Way.Count >= 1 && turn.Next == null, $"round the islet for its next waypoint ({turn?.Way.Count} points)");
        Assert.True(Nearest(new[] { at }.Concat(turn.Way).Concat(new[] { next }).ToList(), islet) >= 0.3 + 0.2, $"clear of it ({Nearest(new[] { at }.Concat(turn.Way).Concat(new[] { next }).ToList(), islet):0.00} nm)");
    }

    // The game's own seabed off Sasebo (battle_526: the landing's hold loop ran across Kuroshima): a landing met 120 nm north sails
    // in to its hold 5-10 nm off, its way, its racetrack and the leg onto it on water 20 m deep all along on the game's DEM, and its
    // ships' stations within the room that leaves.
    public static void TheSaseboLandingHoldsClearOfKuroshima()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        sim.Battles.Seabed = new SeabedFiles(Path.GetDirectoryName(TestPaths.Heightmap), p => Nav.DepthM(p));
        GeoPoint sasebo = sim.State.Position(sim.State.Base("sasebo"));
        TaskForce ours = AiInBattleTests.AtSea(sim, "Escort Flotilla 2", new GeoPoint(34.41, 129.76));
        TaskForce landing = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", new GeoPoint(35.16, 129.76));
        AiInBattleTests.Tasked(sim, landing, new InvasionTask { BaseId = "sasebo" });
        var timer = Stopwatch.StartNew();
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, ours, landing), AiInBattleTests.Deploy(ours));
        double seconds = timer.Elapsed.TotalSeconds;
        BattleUnit leader = AiInBattleTests.LeaderOf(plan, landing);
        Seabed seabed = sim.Battles.Seabed.Around(plan.Engagement.Point);
        var water = new FineWater(seabed.DepthM);
        List<GeoPoint> way = new[] { leader.Position }.Concat(leader.Path).ToList();
        GeoPoint hold = way[way.Count - 1];
        Assert.True(leader.Intent == BattleIntent.Land && leader.Loop?.Count == 2 && GeoPoint.DistanceNm(hold, sasebo) <= BattleOrders.LandFarNm + 3,
                    $"(it lands, holding {GeoPoint.DistanceNm(hold, sasebo):0.0} nm off Sasebo on a racetrack: {leader.Loop?.Count} points)");
        for (int i = 1; i < way.Count; i++)
            Assert.True(water.Line(way[i - 1], way[i], NavGrid.OpenWaterDepthM, 0), $"its way in, leg {i}, on 20 m of water");
        Assert.True(water.Line(leader.Loop[0], leader.Loop[1], NavGrid.OpenWaterDepthM, 0) && water.Line(hold, leader.Loop[0], NavGrid.OpenWaterDepthM, 0),
                    "its racetrack and the leg onto it on 20 m of water");
        double room = Math.Min(water.RoomAlong(way, NavGrid.OpenWaterDepthM, 3), water.RoomAlong(leader.Loop, NavGrid.OpenWaterDepthM, 3, loop: true));
        foreach (BattleUnit ship in plan.Units.Where(u => u.TaskForce == landing && u != leader && u.Station.HasValue))
        {
            double station = Math.Sqrt(ship.Station.Value.Right * ship.Station.Value.Right + ship.Station.Value.Ahead * ship.Station.Value.Ahead);
            Assert.True(station <= Math.Max(BattleOrders.StationLeastNm, room - BattleOrders.StationMarginNm) + 0.01, $"a station {station:0.00} nm out, in {room:0.00} nm of room");
        }
        Assert.True(seconds < 5, $"planned in {seconds:0.00} s");
        Console.WriteLine($"    (planned in {seconds:0.00} s, {room:0.00} nm of room, hold {hold})");
    }
}
