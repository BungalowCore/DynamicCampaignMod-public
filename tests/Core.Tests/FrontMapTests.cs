using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;

// (Rework H4) The land war on the map and in the panels: the front line taken from the
// baked raster (edges exactly where the holders differ, pockets and landings included, the side on each chain's left), the counters' fog
// (the rear hidden, contact by type and rough size, recon), their aggregation by zoom, the fades (counters, the key cities' dots and names,
// the line), the tooltips, the FRONTS tab's rows and order, the fast-forward's two new stops (fired when ticked, kept in the options file)
// and the cells taken kept in the save.
internal static class FrontMapTests
{
    private const string Pacific = "east_asia_1985";

    // A pixel's place in the raster from a point of the line.
    private static (double X, double Y) Pixel(LandMap map, double lat, double lon) =>
        ((lon + 180) / LandMap.PixelDeg - map.Col0, (90 - lat) / LandMap.PixelDeg - map.Row0);

    private static int OwnerAtPixel(LandFronts fronts, double x, double y)
    {
        int v = fronts.Map.RasterValue((int)Math.Floor(y), (int)Math.Floor(x));
        return v == 0 ? -1 : fronts.Owner[v - 1];
    }

    public static void TheLineLiesExactlyWhereTheHoldersDiffer()
    {
        foreach (string folder in new[] { Pacific, "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
            LineOf(folder);
    }

    private static void LineOf(string folder)
    {
        CampaignState state = LandFrontTests.NewState(folder);
        LandFronts fronts = LandFrontTests.LandOf(state);
        LandMap map = fronts.Map;
        var timer = Stopwatch.StartNew();
        FrontLines raw = FrontLines.Build(map, fronts.Owner, fronts.ContactCells(), smoothing: 0);
        double coldMs = timer.Elapsed.TotalMilliseconds;
        FrontLines smooth = FrontLines.Build(map, fronts.Owner, fronts.ContactCells());
        // (Every pixel side between two cells of different holders, the whole raster brute force: as many as the line's.)
        int expected = 0;
        for (int r = 0; r < map.Rows; r++)
            for (int c = 0; c < map.Cols; c++)
            {
                int v = map.RasterValue(r, c);
                if (v == 0)
                    continue;
                foreach (int w in new[] { map.RasterValue(r, c + 1), map.RasterValue(r + 1, c) })
                    if (w != 0 && fronts.Owner[w - 1] != fronts.Owner[v - 1])
                        expected++;
            }
        Assert.True(expected > 0 && raw.Edges == expected && smooth.Edges == expected, $"{folder}: the line's {raw.Edges} pixel sides are the raster's {expected} between holders");
        Assert.True(raw.Pairs.All(p => fronts.Owner[p.A] != fronts.Owner[p.B] && map.Cells[p.A].Neighbours.Contains(map.Cells[p.B])),
                    "every pair it runs between: neighbours of different holders");
        // (Each chain's left side: the pixel just left of each of its straight steps, unsmoothed.)
        int checkedSteps = 0;
        foreach (FrontLines.Chain chain in raw.Chains)
        {
            Assert.True(chain.Left != chain.Right && chain.Pair.Length == chain.Segments, "two sides, a pair a segment");
            for (int s = 0; s < chain.Segments; s++)
            {
                int t = (s + 1) % chain.Lat.Length;
                var (x0, y0) = Pixel(map, chain.Lat[s], chain.Lon[s]);
                var (x1, y1) = Pixel(map, chain.Lat[t], chain.Lon[t]);
                double dx = x1 - x0, dy = y1 - y0, length = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(dx) > 1e-6 && Math.Abs(dy) > 1e-6)
                    continue;
                double mx = (x0 + x1) / 2 + 0.3 * dy / length, my = (y0 + y1) / 2 - 0.3 * dx / length;
                Assert.True(OwnerAtPixel(fronts, mx, my) == chain.Left, $"left of a step: {chain.Left}, found {OwnerAtPixel(fronts, mx, my)}");
                checkedSteps++;
            }
        }
        Assert.True(checkedSteps > 10,$"{folder}: {checkedSteps} steps checked");
        // (The pockets round the bases taken at the start (Pacific 1985's Okinawa, Taiwan, Chinhae, Luzon; Hold the Gap's): the line round
        // them, to the coast; a loop of its own inland, ALandingMakesALoopOfItsOwn.)
        List<LandCell> pockets = map.Cells.Where(c => c.BaseIds.Length > 0 && fronts.OwnerOf(c) != c.StartSide && fronts.Contact[c.Index]).ToList();
        Assert.True(pockets.All(p => raw.Chains.Any(ch => Enumerable.Range(0, ch.Lat.Length)
                        .Any(i => GeoPoint.DistanceNm(new GeoPoint(ch.Lat[i], ch.Lon[i]), p.Centre) < 60))),
                    $"{folder}: the line round every pocket on the line ({string.Join(", ", pockets.SelectMany(p => p.BaseIds))})");
        Assert.True(folder != Pacific || pockets.Count > 0, "Pacific 1985's pockets");
        // ((H TEST 1, K5) Smoothed as Civ 6's borders (the stairs simplified away, then rounded): every point near the raw line's points (the pixel sides' middles; counted in half-pixel boxes, so about a pixel and a half), so it still follows the
        // cells' boundary.)
        var rawAt = new HashSet<(int, int)>();
        foreach (FrontLines.Chain chain in raw.Chains)
            for (int i = 0; i < chain.Lat.Length; i++)
            {
                var (x, y) = Pixel(map, chain.Lat[i], chain.Lon[i]);
                rawAt.Add(((int)Math.Floor(x * 2), (int)Math.Floor(y * 2)));
            }
        int farOff = 0, smoothPoints = 0;
        foreach (FrontLines.Chain chain in smooth.Chains)
            for (int i = 0; i < chain.Lat.Length; i++, smoothPoints++)
            {
                var (x, y) = Pixel(map, chain.Lat[i], chain.Lon[i]);
                int hx = (int)Math.Floor(x * 2), hy = (int)Math.Floor(y * 2);
                bool near = false;
                for (int dx = -3; dx <= 3 && !near; dx++)
                    for (int dy = -3; dy <= 3 && !near; dy++)
                        near = rawAt.Contains((hx + dx, hy + dy));
                if (!near)
                    farOff++;
            }
        Assert.True(farOff == 0, $"{folder}: the smoothed line within a pixel and a half of the boundary ({farOff} of {smoothPoints} points off)");
        Assert.True(smooth.Chains.Count == raw.Chains.Count && smooth.Chains.All(c => c.Pair.Length == c.Segments), "the same chains, a pair a segment");
        FrontLines.PixelEdges edges = FrontLines.EdgesOf(map);
        Console.WriteLine($"    {folder}: the line built cold in {coldMs:0.0} ms ({edges.Scanned} pairs looked up, {edges.ScanMs:0.0} ms), again {smooth.BuildMs:0.0} ms smoothed: "
                          + $"{smooth.Chains.Count} chains, {smooth.Chains.Sum(c => c.Lat.Length)} points, {expected} pixel sides, {fronts.ContactCount} contact cells");
        Assert.True(coldMs < 300 && smooth.BuildMs < 100, $"in budget: cold {coldMs:0} ms, warm {smooth.BuildMs:0} ms");
    }

    // (H TEST 1, K5: a self-intersection test for the smoothing at narrow corridors) No smoothed line crosses
    // itself: the front's chains in each campaign at the start and Hold the Gap's after a week of fighting (ragged, with salients and
    // corridors a cell wide), and every country border; two segments that don't share a point never cross.
    public static void TheSmoothedLinesNeverCrossThemselves()
    {
        static bool Cross(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double D(double px, double py, double qx, double qy, double rx, double ry) => (qx - px) * (ry - py) - (qy - py) * (rx - px);
            double d1 = D(cx, cy, dx, dy, ax, ay), d2 = D(cx, cy, dx, dy, bx, by), d3 = D(ax, ay, bx, by, cx, cy), d4 = D(ax, ay, bx, by, dx, dy);
            return (d1 > 0 && d2 < 0 || d1 < 0 && d2 > 0) && (d3 > 0 && d4 < 0 || d3 < 0 && d4 > 0);
        }
        int Crossings(double[] lat, double[] lon, bool closed)
        {
            int n = lat.Length, segments = closed ? n : n - 1, found = 0;
            for (int s = 0; s < segments; s++)
                for (int t = s + 2; t < segments; t++)
                {
                    if (closed && s == 0 && t == segments - 1)
                        continue;
                    int s1 = (s + 1) % n, t1 = (t + 1) % n;
                    if (Cross(lon[s], lat[s], lon[s1], lat[s1], lon[t], lat[t], lon[t1], lat[t1]))
                        found++;
                }
            return found;
        }
        foreach (string folder in new[] { Pacific, "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandFronts fronts = LandFrontTests.LandOf(state);
            var checks = new List<(string What, FrontLines Lines)> { ("at the start", FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells())) };
            if (folder == "atlantic_1972_hold_the_gap")
            {
                LandCombatTests.Run(state, fronts, 7 * 24);
                checks.Add(("a week in", FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells())));
            }
            foreach (var (what, lines) in checks)
            {
                int crossings = lines.Chains.Sum(c => Crossings(c.Lat, c.Lon, c.Closed));
                Console.WriteLine($"    {folder} {what}: {lines.Chains.Count} chains, {lines.Chains.Sum(c => c.Lat.Length)} points, {crossings} self-crossings");
                Assert.True(crossings == 0, $"{folder} {what}: the front crosses itself {crossings} times");
            }
            int borderCrossings = LandBorders.Of(fronts.Map).All.Sum(l => Crossings(l.Lat, l.Lon, l.Closed));
            Assert.True(borderCrossings == 0, $"{folder}: the borders cross themselves {borderCrossings} times");
        }
    }

    // (Any landing on an enemy coast; pockets) A cell landed on deep in enemy ground: a loop of its own round it, between it and
    // its neighbours; given back, gone.
    public static void ALandingMakesALoopOfItsOwn()
    {
        CampaignState state = LandFrontTests.NewState(Pacific);
        LandFronts fronts = LandFrontTests.LandOf(state);
        string player = state.PlayerSideId;
        string enemy = state.Definition.sides.First(s => s.id != player).id;
        LandCell beach = fronts.Map.Cells.First(c => c.Coast && fronts.OwnerOf(c) == enemy && !fronts.Contact[c.Index]
                                                     && c.Neighbours.Length >= 3 && c.Neighbours.All(n => fronts.OwnerOf(n) == enemy && !fronts.Contact[n.Index]));
        int before = FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells()).Chains.Count;
        int version = fronts.OwnerVersion;
        fronts.SetOwner(beach, player);
        Assert.True(fronts.OwnerVersion > version, "the owners' version moves: the map draws the line again");
        FrontLines after = FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells());
        List<FrontLines.Chain> round = after.Chains.Where(c => c.Pair.All(p => after.Pairs[p].A == beach.Index || after.Pairs[p].B == beach.Index)).ToList();
        Assert.True(round.Count >= 1 && after.Chains.Count > before, $"a line of its own round the beachhead ({round.Count}, {before} -> {after.Chains.Count} chains)");
        Assert.True(round.All(c => c.MinLat - 0.3 <= beach.Centre.Lat && beach.Centre.Lat <= c.MaxLat + 0.3), "round it");
        fronts.SetOwner(beach, enemy);
        Assert.True(FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells()).Chains.Count == before, "given back: gone");
    }

    // (The line exact, units in contact by type and rough size, the rest by recon) Our divisions exact; the enemy's next to our
    // ground by contact; one deep in his ground hidden, seen once an aircraft of ours is over it; all exact with the fog of war off.
    public static void TheEnemyIsFoggedButForContactAndRecon()
    {
        CampaignState state = LandFrontTests.NewState(Pacific);
        LandFronts fronts = LandFrontTests.LandOf(state);
        string player = state.PlayerSideId;
        string enemy = state.Definition.sides.First(s => s.id != player).id;
        int me = fronts.SideIndex(player);
        state.Definition.fogOfWar = true;
        List<DivisionState> theirs = state.Fronts.Divisions.Where(d => d.SideId == enemy).ToList();
        Assert.True(theirs.Count >= 2, "enemy divisions");
        LandCell rear = fronts.Map.Cells.First(c => fronts.OwnerOf(c) == enemy && !fronts.Contact[c.Index] && !FrontCounters.InContact(fronts, c, me)
                                                   && fronts.Map.Cells.Where(o => fronts.OwnerOf(o) == player).All(o => GeoPoint.DistanceNm(o.Centre, c.Centre) > 100));
        LandCell line = fronts.Map.Cells.First(c => fronts.OwnerOf(c) == enemy && FrontCounters.InContact(fronts, c, me));
        theirs[0].CellId = rear.Id;
        theirs[1].CellId = line.Id;
        var none = new List<(GeoPoint, double)>();
        List<CounterUnit> seen = FrontCounters.Visible(state, fronts, player, none);
        Assert.True(seen.Where(u => u.Ours).Count() == state.Fronts.Divisions.Count(d => d.SideId == player) && seen.Where(u => u.Ours).All(u => u.Known == CounterKnowledge.Exact),
                    "every one of ours, exact");
        Assert.True(!seen.Any(u => u.Division == theirs[0]), "the rear one hidden");
        Assert.True(seen.First(u => u.Division == theirs[1]).Known == CounterKnowledge.Contact, "the one on the line: in contact");
        Assert.True(seen.Where(u => !u.Ours).All(u => u.Known == CounterKnowledge.Contact), "no enemy known but in contact");
        var aircraft = new List<(GeoPoint, double)> { (GeoPoint.Offset(rear.Centre, 90, 40), 50) };
        Assert.True(FrontCounters.Visible(state, fronts, player, aircraft).First(u => u.Division == theirs[0]).Known == CounterKnowledge.Spotted, "an aircraft 40 nm off it: spotted");
        var far = new List<(GeoPoint, double)> { (GeoPoint.Offset(rear.Centre, 90, 80), 50) };
        Assert.True(!FrontCounters.Visible(state, fronts, player, far).Any(u => u.Division == theirs[0]), "80 nm off, seeing 50: still hidden");
        // (The panel's words: no strength of theirs.)
        string words = FrontReadout.EnemyDivisions(FrontCounters.Visible(state, fronts, player, aircraft).Where(u => !u.Ours).ToList());
        Assert.True(words.Contains("in contact") && words.Contains("seen behind the line") && !words.Contains("%") && words.Contains("the rest unknown"), words);
        state.Definition.fogOfWar = false;
        Assert.True(FrontCounters.Visible(state, fronts, player, none).Count == state.Fronts.Divisions.Count(d => fronts.Map.Cell(d.CellId) != null)
                    && FrontCounters.Visible(state, fronts, player, none).All(u => u.Known == CounterKnowledge.Exact), "the fog off: all, exact");
        state.Definition.fogOfWar = true;
    }

    // (H TEST 1, K1: land fog follows the front: all land the player's side holds is clear; enemy-held land fogged
    // except a band about 1-2 cells deep behind the line and wherever the side's aircraft or ships currently see; consistent with the
    // counters' fog) FrontFog.Sight, the one rule for the map's land shade and the counters: ours Own; the enemy's two cells deep from our
    // ground Band, the third not; under a recce circle Recce; and the counters shown exactly on the cells it clears.
    public static void TheLandFogFollowsTheFront()
    {
        foreach (string folder in new[] { Pacific, "atlantic_1972_hold_the_gap" })
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandFronts fronts = LandFrontTests.LandOf(state);
            string player = state.PlayerSideId;
            int me = fronts.SideIndex(player);
            var timer = Stopwatch.StartNew();
            byte[] sight = FrontFog.Sight(fronts, player, new List<(GeoPoint, double)>());
            double ms = timer.Elapsed.TotalMilliseconds;
            // (The hops from our ground through the enemy's, brute force.)
            var hops = new Dictionary<int, int>();
            var queue = new Queue<int>();
            for (int i = 0; i < fronts.Map.Cells.Count; i++)
                if (fronts.Owner[i] == me)
                {
                    hops[i] = 0;
                    queue.Enqueue(i);
                }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                foreach (int x in fronts.Next[i])
                    if (!hops.ContainsKey(x))
                    {
                        hops[x] = hops[i] + 1;
                        queue.Enqueue(x);
                    }
            }
            int band = 0, fogged = 0;
            for (int i = 0; i < sight.Length; i++)
            {
                byte want = fronts.Owner[i] == me ? FrontFog.Own : hops.TryGetValue(i, out int h) && h <= FrontFog.BandCells ? FrontFog.Band : FrontFog.None;
                Assert.True(sight[i] == want, $"{folder}: cell {fronts.Map.Cells[i].Id} {sight[i]}, expected {want}");
                band += sight[i] == FrontFog.Band ? 1 : 0;
                fogged += sight[i] == FrontFog.None ? 1 : 0;
            }
            Console.WriteLine($"    {folder}: {band} enemy cells in the band, {fogged} fogged, {sight.Count(s => s == FrontFog.Own)} ours; sight in {ms:0.0} ms");
            Assert.True(band > 0 && fogged > band, $"{folder}: a band, the rest fogged");
            // (A recce circle deep in his ground clears the cells whose centre it sees.)
            LandCell deep = fronts.Map.Cells.First(c => sight[c.Index] == FrontFog.None);
            var recce = new List<(GeoPoint, double)> { (deep.Centre, 40) };
            byte[] seen = FrontFog.Sight(fronts, player, recce);
            Assert.True(seen[deep.Index] == FrontFog.Recce && fronts.Map.Cells.Where(c => seen[c.Index] == FrontFog.Recce).All(c => GeoPoint.DistanceNm(c.Centre, deep.Centre) <= 40),
                        $"{folder}: the recce's circle cleared, nothing beyond it");
            // (The counters: an enemy one shown exactly where its cell is clear.)
            state.Definition.fogOfWar = true;
            DivisionState theirs = state.Fronts.Divisions.First(d => d.SideId != player);
            foreach (LandCell at in new[] { deep, fronts.Map.Cells.First(c => sight[c.Index] == FrontFog.Band && hops[c.Index] == 2) })
            {
                theirs.CellId = at.Id;
                foreach (var r in new[] { new List<(GeoPoint, double)>(), recce })
                {
                    byte s = FrontFog.Sight(fronts, player, r)[at.Index];
                    CounterUnit unit = FrontCounters.Visible(state, fronts, player, r).FirstOrDefault(u => u.Division == theirs);
                    Assert.True((unit != null) == FrontFog.Clear(s), $"{folder}: the counter shown where the land is clear ({s}, {unit?.Known})");
                    Assert.True(unit == null || unit.Known == (s == FrontFog.Recce ? CounterKnowledge.Spotted : CounterKnowledge.Contact), "known as the fog says");
                }
            }
        }
    }

    // (H TEST 1: nothing is seen inside Switzerland or Mongolia) The fog's land grid (FrontFog.Shares,
    // FogLayer's 0.2° pixels, 3 x 3 samples): Switzerland and Mongolia are land of no cell (FreeLand: fogged but under our recce), a Rhine
    // pixel all cells, the sea neither; and how long it takes as the map opens, each campaign, with the game's heightmap.
    public static void TheFogsLandGridLeavesNeutralLandFogged()
    {
        foreach (string folder in new[] { Pacific, "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandMap map = LandFrontTests.LandOf(state).Map;
            GeoBounds b = state.Definition.bounds;
            Heightmap heights = Heightmap.Load(b, TestPaths.Heightmap);
            const double deg = 0.2;
            int width = (int)Math.Ceiling((b.lonMax - b.lonMin) / deg), height = (int)Math.Ceiling((b.latMax - b.latMin) / deg);
            var timer = Stopwatch.StartNew();
            var (cellOf, share, free) = FrontFog.Shares(map, b.latMin, b.lonMin, width, height, deg, 3, (lat, lon) => heights.At(lat, lon) < 0);
            double ms = timer.Elapsed.TotalMilliseconds;
            int I(double lat, double lon) => (int)((lat - b.latMin) / deg) * width + (int)((lon - b.lonMin) / deg);
            Console.WriteLine($"    {folder}: the fog's land grid {width} x {height} in {ms:0} ms (once, as the map opens)");
            if (folder == Pacific)
            {
                int mongolia = I(47.0, 103.0);
                Assert.True(share[mongolia] == 0 && free[mongolia] == 1, "Mongolia: land of no cell, fogged");
            }
            if (folder == "atlantic_1972_hold_the_gap")
            {
                int swiss = I(46.9, 7.6), rhine = I(50.5, 7.0), sea = I(45.5, -5.0);
                Assert.True(share[swiss] == 0 && free[swiss] == 1 && share[rhine] == 1 && cellOf[rhine] >= 0 && share[sea] == 0 && free[sea] == 0,
                            "Switzerland land of no cell; the Rhine cells; the sea neither");
            }
            Assert.True(ms < 1500, $"{folder}: in budget ({ms:0} ms)");
        }
    }

    // ((Globe map, package 2) The land tint for the globe's drape (Unity's Unlit/Transparent multiplies by the alpha itself): straight
    // pixels, the colour whole (ours or the enemy's exactly) wherever there is any opacity. ((Package 5) The flat map's premultiplied
    // picture it was compared with went with the flat map.)
    public static void TheLandTintIsStraightForTheGlobe()
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandFronts fronts = LandFrontTests.LandOf(state);
        FrontLines lines = FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells());
        var straight = new LandTint(fronts, state.PlayerSideId, lines);
        uint ours = LandTint.Ours.R | (uint)LandTint.Ours.G << 8 | (uint)LandTint.Ours.B << 16;
        uint theirs = LandTint.Theirs.R | (uint)LandTint.Theirs.G << 8 | (uint)LandTint.Theirs.B << 16;
        int tinted = 0;
        for (int i = 0; i < straight.Pixels.Length; i++)
        {
            uint s = straight.Pixels[i];
            if (s >> 24 == 0)
                continue;
            tinted++;
            uint rgb = s & 0x00FFFFFFu;
            Assert.True(rgb == ours || rgb == theirs, $"pixel {i}: straight colour {rgb:x6} is ours or the enemy's");
        }
        Assert.True(tinted > 1000, $"{tinted} tinted pixels");
    }

    // (H TEST 1, K3: a political-map tint by side, subtle, Civ 6 style, stronger near the edges (country borders and
    // the front) and fading inward, updated when cells change hands) LandTint over Hold the Gap: ours light blue, the enemy's light red,
    // the sea and neutral land none; at the base opacity deep inside, stronger by the front and a border; a cell handed over repaints only
    // what changed, quickly.
    public static void TheLandTintWashesEachSideAndGlowsAtItsEdges()
    {
        CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
        LandFronts fronts = LandFrontTests.LandOf(state);
        string player = state.PlayerSideId;
        FrontLines lines = FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells());
        var tint = new LandTint(fronts, player, lines);
        LandMap map = fronts.Map;
        uint At(double lat, double lon)
        {
            int x = (int)Math.Floor((lon - tint.West) / tint.PixelDeg), yn = (int)Math.Floor((tint.North - lat) / tint.PixelDeg);
            return tint.Pixels[(tint.Height - 1 - yn) * tint.Width + x];
        }
        double Alpha(uint c) => (c >> 24) / 255.0;
        bool Blue(uint c) => (c & 0xFF) < ((c >> 16) & 0xFF);
        // (Deep in our land: Lyon's France, far from the front and any border; deep in his: Moscow's; the sea: the Bay of Biscay; neutral: Bern.)
        uint ours = At(45.9, 4.4), theirs = At(55.0, 40.0), sea = At(45.5, -5.0), neutral = At(46.9, 7.6);
        Console.WriteLine($"    the tint: {tint.Width} x {tint.Height} pixels of {tint.PixelDeg:0.00}° ({tint.Bytes / 1048576.0:0.0} MB here, "
                          + $"{tint.Width * tint.Height * 4 / 1048576.0:0.0} MB on the GPU), built in {tint.BuildMs:0} ms");
        Assert.True(Blue(ours) && Math.Abs(Alpha(ours) - LandTint.BaseAlpha) < 0.01, $"our land light blue at the base wash ({ours:x8})");
        Assert.True(!Blue(theirs) && Math.Abs(Alpha(theirs) - LandTint.BaseAlpha) < 0.01, $"his light red ({theirs:x8})");
        Assert.True(sea == 0 && neutral == 0, $"the sea and neutral land untinted ({sea:x8}, {neutral:x8})");
        // (By the front: a point of the line, a pixel either side, each stronger than the base, in its own side's colour.)
        FrontLines.Chain chain = lines.Chains.OrderByDescending(c => c.Lat.Length).First();
        int mid = chain.Lat.Length / 2;
        double lat = chain.Lat[mid], lon = chain.Lon[mid];
        var near = new[] { (lat + 0.1, lon), (lat - 0.1, lon), (lat, lon + 0.15), (lat, lon - 0.15) }.Select(p => At(p.Item1, p.Item2)).Where(c => c != 0).ToList();
        Assert.True(near.Count >= 2 && near.All(c => Alpha(c) > LandTint.BaseAlpha + 0.03) && near.Any(Blue) && near.Any(c => !Blue(c)), "by the front: stronger, both colours");
        // (By the border between France and West Germany, near Strasbourg: stronger.)
        Assert.True(Alpha(At(48.3, 7.85)) > LandTint.BaseAlpha + 0.05 || Alpha(At(48.3, 7.65)) > LandTint.BaseAlpha + 0.05, "by a border: stronger");
        // (A cell handed over: only its pixels and those by the line repainted.)
        LandCell cell = map.Cells.First(c => fronts.OwnerOf(c) == player && fronts.Contact[c.Index] && c.Neighbours.Length >= 4);
        string enemy = state.Definition.sides.First(s => s.id != player).id;
        fronts.SetOwner(cell, enemy);
        FrontLines after = FrontLines.Build(map, fronts.Owner, fronts.ContactCells());
        bool changed = tint.Update(after);
        uint now = At(cell.Centre.Lat, cell.Centre.Lon);
        int repainted = tint.Repainted, rectangles = tint.Dirty.Count;
        long uploaded = tint.Dirty.Sum(r => 4L * r.W * r.H);
        // (Measured warm: the same change back and again, the repaint alone (the line is built for the map anyway).)
        double warm = 0;
        for (int k = 0; k < 20; k++)
        {
            fronts.SetOwner(cell, k % 2 == 0 ? player : enemy);
            FrontLines built = FrontLines.Build(map, fronts.Owner, fronts.ContactCells());
            var one = Stopwatch.StartNew();
            tint.Update(built);
            warm += one.Elapsed.TotalMilliseconds / 20;
        }
        Console.WriteLine($"    a cell handed over: {repainted} pixels repainted ({warm:0.00} ms warm), {rectangles} rectangle(s), {uploaded / 1024.0:0} KB to upload");
        Assert.True(changed && now != 0 && !Blue(now), "the cell now his colour");
        Assert.True(repainted < tint.Width * tint.Height / 200 && warm < 2 && uploaded < 256 * 1024, $"only what changed, quickly ({repainted} pixels, {warm:0.00} ms)");
        // (The local repaint is what a whole build gives: the same but where the simplified line moved a hair far off, within a shade.)
        var fresh = new LandTint(fronts, player, after);
        int differ = 0;
        double worst = 0;
        for (int i = 0; i < fresh.Pixels.Length; i++)
            if (fresh.Pixels[i] != tint.Pixels[i])
            {
                differ++;
                worst = Math.Max(worst, Math.Abs(Alpha(fresh.Pixels[i]) - Alpha(tint.Pixels[i])));
            }
        Console.WriteLine($"    against a whole build: {differ} pixels differ, by {worst:0.000} of opacity at most");
        Assert.True(differ < fresh.Pixels.Length / 1000 && worst <= 0.06, $"repainted locally as a whole build would paint it ({differ}, {worst:0.000})");
        Assert.True(tint.BuildMs < 2000 && tint.Bytes + 4L * tint.Width * tint.Height < 10 * 1048576, $"built in budget ({tint.BuildMs:0} ms), under 10 MB in all");
        // (The Pacific's.)
        foreach (string folder in new[] { Pacific, "pacific_1985_red_tide" })
        {
            CampaignState s = LandFrontTests.NewState(folder);
            LandFronts f = LandFrontTests.LandOf(s);
            var t = new LandTint(f, s.PlayerSideId, FrontLines.Build(f.Map, f.Owner, f.ContactCells()));
            Console.WriteLine($"    {folder}: {t.Width} x {t.Height} pixels of {t.PixelDeg:0.00}° ({t.Bytes / 1048576.0:0.0} MB here, {t.Width * t.Height * 4 / 1048576.0:0.0} MB on the GPU), built in {t.BuildMs:0} ms");
            Assert.True(t.Bytes + 4L * t.Width * t.Height < 10 * 1048576, $"{folder}: under 10 MB in all");
        }
    }

    private static CounterUnit Unit(string id, bool ours, double lat, double lon, string type = "infantry", bool brigade = false) => new CounterUnit
    {
        Division = new DivisionState { Id = id, Name = id, SideId = ours ? "blue" : "red", Type = type, Brigade = brigade, Strength = 80, Organisation = 50 },
        Ours = ours, Known = ours ? CounterKnowledge.Exact : CounterKnowledge.Contact, At = new GeoPoint(lat, lon), CellId = id,
    };

    // (The fog's cover worked out again only round the sensors that changed (Intel/FogCover, UI/Map/FogLayer) is, pixel
    // for pixel, a whole redraw's: sensors moving, coming, going and changing range, with and without the land war (the recce, the same
    // aircraft and ships, moving with them every step, the land's sight changing with it); a box on most steps, the whole picture when a
    // cell changed hands.)
    public static void TheFogsPartialRedrawIsAWholeOne()
    {
        const double deg = 0.2;
        var random = new Random(7);
        // (Without the land war: a home's land in one corner.)
        {
            const int w = 200, h = 150;
            const double south = 20, west = 120;
            var home = new float[w * h];
            for (int y = 0; y < 40; y++)
                for (int x = 0; x < 50; x++)
                    home[y * w + x] = 1;
            var sensors = new List<(GeoPoint, DynamicCampaignMod.Core.Intel.SensorProfile)>();
            for (int k = 0; k < 30; k++)
                sensors.Add(RandomSensor(random, south, west, w * deg, h * deg));
            var kept = new DynamicCampaignMod.Core.Intel.FogCover(south, west, w, h, deg, home);
            kept.Update(sensors, null, null, null);
            int partial = 0;
            for (int step = 0; step < 40; step++)
            {
                StirSensors(random, sensors, south, west, w * deg, h * deg, step);
                bool changed = kept.Update(sensors, null, null, null);
                partial += changed && !kept.Whole ? 1 : 0;
                var fresh = new DynamicCampaignMod.Core.Intel.FogCover(south, west, w, h, deg, home);
                fresh.Update(sensors, null, null, null);
                SameCover(kept, fresh, $"no land, step {step}");
            }
            Assert.True(partial >= 20, $"most steps a box, not the whole picture ({partial} of 40)");
            Assert.True(!kept.Update(sensors, null, null, null), "the same sensors: nothing worked out");
        }
        // (With the land war: a piece of the Pacific campaign's front.)
        {
            CampaignState state = LandFrontTests.NewState(Pacific);
            LandFronts fronts = LandFrontTests.LandOf(state);
            string player = state.PlayerSideId;
            GeoPoint at = fronts.Map.Cells[fronts.ContactCells()[0]].Centre;
            const int w = 120, h = 100;
            double south = at.Lat - h * deg / 2, west = at.Lon - w * deg / 2;
            var (cellOf, share, free) = FrontFog.Shares(fronts.Map, south, west, w, h, deg, 3, (lat, lon) => (int)(lat * 7 + lon * 3) % 5 == 0);
            var home = new float[w * h];
            for (int i = 0; i < home.Length; i += 3)
                home[i] = 1;
            var sensors = new List<(GeoPoint At, DynamicCampaignMod.Core.Intel.SensorProfile Profile)>();
            for (int k = 0; k < 20; k++)
                sensors.Add(RandomSensor(random, south, west, w * deg, h * deg));
            // (The recce is the same flights and task forces at sea as the sensors (Detection.RecceOf): here every sensor, where it is, seeing
            // the land 30 nm further than its air range; it moves with them every step.)
            var recce = new List<(GeoPoint At, double Nm)>();
            void Recce()
            {
                recce.Clear();
                foreach (var (position, profile) in sensors)
                    recce.Add((position, 30 + profile.AirNm));
            }
            Recce();
            DynamicCampaignMod.Core.Intel.FogCover Fresh()
            {
                var fresh = new DynamicCampaignMod.Core.Intel.FogCover(south, west, w, h, deg, home, cellOf, share, free);
                fresh.Update(sensors, fronts, player, recce);
                return fresh;
            }
            var kept = new DynamicCampaignMod.Core.Intel.FogCover(south, west, w, h, deg, home, cellOf, share, free);
            kept.Update(sensors, fronts, player, recce);
            int partial = 0, recceMoved = 0, sightChanged = 0;
            byte[] sight = FrontFog.Sight(fronts, player, recce);
            for (int step = 0; step < 30; step++)
            {
                var before = new List<(GeoPoint At, double Nm)>(recce);
                StirSensors(random, sensors, south, west, w * deg, h * deg, step);
                Recce();
                recceMoved += before.Count != recce.Count || before.Where((r, k) => r.At.Lat != recce[k].At.Lat || r.At.Lon != recce[k].At.Lon || r.Nm != recce[k].Nm).Any() ? 1 : 0;
                bool whole = false;
                if (step % 10 == 8)
                {
                    List<int> contact = fronts.ContactCells();
                    LandCell cell = fronts.Map.Cells[contact[step % contact.Count]];
                    fronts.SetOwner(cell, fronts.Sides.First(s => fronts.SideIndex(s) != fronts.Owner[cell.Index]));
                    whole = true;
                }
                kept.Update(sensors, fronts, player, recce);
                Assert.True(!whole || kept.Whole, $"land, step {step}: a holder changed, the whole picture");
                partial += kept.Whole ? 0 : 1;
                byte[] now = FrontFog.Sight(fronts, player, recce);
                sightChanged += !kept.Whole && sight.Where((s, c) => FrontFog.Clear(s) != FrontFog.Clear(now[c])).Any() ? 1 : 0;
                sight = now;
                SameCover(kept, Fresh(), $"land, step {step}");
            }
            Assert.True(recceMoved == 30, $"land: the recce moved on every step ({recceMoved} of 30)");
            Assert.True(partial >= 15, $"land: most steps a box, the recce moving with the sensors ({partial} of 30)");
            Assert.True(sightChanged >= 3, $"land: a cell's sight changed on some of the boxes' steps ({sightChanged})");
        }
    }

    private static (GeoPoint, DynamicCampaignMod.Core.Intel.SensorProfile) RandomSensor(Random random, double south, double west, double width, double height) =>
        (new GeoPoint(south + random.NextDouble() * height, west + random.NextDouble() * width),
         new DynamicCampaignMod.Core.Intel.SensorProfile(10 + random.Next(60), random.Next(4) == 0 ? 0 : 20 + random.Next(150), random.Next(3) == 0 ? 50 : 0));

    // A few sensors moved a little, one gone or one come, one's range changed.
    private static void StirSensors(Random random, List<(GeoPoint At, DynamicCampaignMod.Core.Intel.SensorProfile Profile)> sensors, double south, double west, double width,
                                    double height, int step)
    {
        for (int n = 0; n < 2; n++)
        {
            int k = random.Next(sensors.Count);
            sensors[k] = (new GeoPoint(sensors[k].At.Lat + (random.NextDouble() - 0.5) * 0.3, sensors[k].At.Lon + (random.NextDouble() - 0.5) * 0.3), sensors[k].Profile);
        }
        if (step % 5 == 1)
            sensors.RemoveAt(random.Next(sensors.Count));
        if (step % 5 == 3)
            sensors.Insert(random.Next(sensors.Count), RandomSensor(random, south, west, width, height));
        if (step % 7 == 2)
        {
            int k = random.Next(sensors.Count);
            var p = sensors[k].Profile;
            sensors[k] = (sensors[k].At, new DynamicCampaignMod.Core.Intel.SensorProfile(p.SurfaceNm + 15, p.AirNm, p.SubsurfaceNm));
        }
    }

    private static void SameCover(DynamicCampaignMod.Core.Intel.FogCover kept, DynamicCampaignMod.Core.Intel.FogCover fresh, string what)
    {
        for (int i = 0; i < kept.Cover.Length; i++)
            Assert.True(kept.Cover[i] == fresh.Cover[i], $"{what}: pixel {i % kept.Width}, {i / kept.Width} {kept.Cover[i]}, a whole redraw's {fresh.Cover[i]}");
    }

    // (The map refills its division counters only when FrontCounters.Signature changes: the same divisions, as known
    // and where they were, give the same number, a list made anew included; anything a counter shows changing gives another.)
    public static void TheCountersSignatureChangesOnlyWithWhatTheyShow()
    {
        List<CounterUnit> List() => new List<CounterUnit> { Unit("d1", true, 40, 20), Unit("d2", false, 40.5, 20.5, "armour"), Unit("d3", true, 41, 21, brigade: true) };
        long same = FrontCounters.Signature(List());
        Assert.True(FrontCounters.Signature(List()) == same, "a list made anew of the same divisions: the same signature");
        Assert.True(FrontCounters.Signature(new List<CounterUnit>()) != same, "none: another");
        foreach (var (what, change) in new (string, Action<List<CounterUnit>>)[]
                 {
                     ("a strength", l => l[0].Division.Strength = 79),
                     ("an organisation", l => l[0].Division.Organisation = 49),
                     ("a place", l => l[1].At = new GeoPoint(40.6, 20.5)),
                     ("how known", l => l[1].Known = CounterKnowledge.Spotted),
                     ("a type", l => l[1].Division.Type = "infantry"),
                     ("a size", l => l[2].Division.Brigade = false),
                     ("a division gone", l => l.RemoveAt(2)),
                     ("the order", l => l.Reverse()),
                 })
        {
            List<CounterUnit> units = List();
            change(units);
            Assert.True(FrontCounters.Signature(units) != same, $"{what} changed: another signature");
        }
    }

    // (Aggregated when zoomed out: one counter per stack, or per stretch of front with a count) Six of ours 0.3° apart
    // along a line and an enemy one among them: each its own zoomed in, a few at the opening view, one far out; the sides never together;
    // the same stacks within a zoom's half-step and while the map pans; echelons by total size.
    public static void CountersAggregateByZoom()
    {
        var units = Enumerable.Range(0, 6).Select(i => Unit($"land/{i + 1}", true, 37, 127 + 0.3 * i)).ToList();
        units.Add(Unit("land/99", false, 37, 127.6, "armour"));
        List<CounterStack> near = FrontCounters.Aggregate(units, 200);
        Assert.True(near.Count == 7 && near.All(s => s.Count == 1), $"zoomed in: each its own ({near.Count})");
        List<CounterStack> opening = FrontCounters.Aggregate(units, 22);
        Assert.True(opening.Count(s => s.Ours) is >= 1 and <= 3 && opening.Count(s => !s.Ours) == 1, $"the opening view: a few of ours, the enemy apart ({opening.Count(s => s.Ours)})");
        List<CounterStack> far = FrontCounters.Aggregate(units, 3);
        Assert.True(far.Count(s => s.Ours) == 1 && far.First(s => s.Ours).Count == 6 && far.Count(s => !s.Ours) == 1, "far out: one of ours, the enemy apart");
        Assert.True(far.First(s => s.Ours).Echelon == FrontCounters.Echelon.Army && Math.Abs(far.First(s => s.Ours).Strength - 80) < 1e-9, "six divisions: an army, their strength");
        Assert.True(far.First(s => !s.Ours).Strength < 0, "the enemy's strength never carried");
        Assert.True(FrontCounters.Aggregate(units, 22).Select(s => s.Key).SequenceEqual(FrontCounters.Aggregate(units, 23).Select(s => s.Key)), "the same within the zoom's half-step");
        Assert.True(FrontCounters.ZoomLevel(22) == FrontCounters.ZoomLevel(23) && FrontCounters.ZoomLevel(22) != FrontCounters.ZoomLevel(44), "zoom levels");
        // (Echelons.)
        var brigades = Enumerable.Range(0, 3).Select(i => Unit($"b{i}", true, 40, 140, brigade: true)).ToList();
        Assert.True(FrontCounters.Aggregate(brigades.Take(1), 200)[0].Echelon == FrontCounters.Echelon.Brigade, "a brigade: X");
        Assert.True(FrontCounters.Aggregate(brigades, 200).Single().Echelon == FrontCounters.Echelon.Division, "three brigades in a cell: XX");
        Assert.True(FrontCounters.Mark(FrontCounters.Echelon.Corps) == "XXX", "NATO's marks");
        // (The stack's type: the most by size.)
        var mixed = new List<CounterUnit> { Unit("m1", true, 40, 140, "armour"), Unit("m2", true, 40, 140, "armour"), Unit("m3", true, 40, 140, "infantry") };
        Assert.True(FrontCounters.Aggregate(mixed, 200).Single().Type == "armour", "the most of them");
        // (Cheap: 600 divisions along a front, each zoom.)
        var many = Enumerable.Range(0, 600).Select(i => Unit($"n{i}", i % 2 == 0, 35 + (i % 30) * 0.2, 125 + i / 30 * 0.25)).ToList();
        var timer = Stopwatch.StartNew();
        foreach (double ppd in new[] { 5.5, 11, 22, 44, 88, 176 })
            FrontCounters.Aggregate(many, ppd);
        Console.WriteLine($"    counters: 600 divisions aggregated at six zooms in {timer.Elapsed.TotalMilliseconds:0.0} ms");
        Assert.True(timer.Elapsed.TotalMilliseconds < 500, $"aggregation in budget ({timer.Elapsed.TotalMilliseconds:0} ms)");
    }

    // (The key cities as a faded dot, the name shown only when zoomed in; counters and dots fade far out as the base
    // names; the line thinner far out.)
    public static void TheFadesFollowTheZoom()
    {
        // ((H TEST 1, K6) Capitals' names appear only when the minor base names do, together with them; other cities one zoom step later;
        // the dots fade in just before their names; the same MapLabelFade thresholds as the bases.)
        string capital = KeyCityDefinition.Capital, major = KeyCityDefinition.Major;
        for (double ppd = 4; ppd < 30; ppd += 0.25)
            Assert.True(FrontCounters.CityNameOpacity(ppd, capital) == MapLabelFade.Opacity(ppd), $"a capital's name with the base names ({ppd})");
        Assert.True(FrontCounters.CityNameOpacity(2 * MapLabelFade.GonePpd, major) == 0 && FrontCounters.CityNameOpacity(2 * MapLabelFade.FullPpd, major) == 1
                    && FrontCounters.CityNameOpacity(MapLabelFade.FullPpd, major) == 0, "the others a zoom step later (32-48)");
        for (double ppd = 4; ppd < 60; ppd += 0.5)
            foreach (string tier in new[] { capital, major })
            {
                Assert.True(FrontCounters.CityNameOpacity(ppd, tier) <= MapLabelFade.Opacity(ppd), $"never before the base names ({ppd}, {tier})");
                Assert.True(FrontCounters.CityDotOpacity(ppd, tier) / FrontCounters.CityDotAlpha >= FrontCounters.CityNameOpacity(ppd, tier) - 1e-9, $"the dot ahead of its name ({ppd}, {tier})");
            }
        Assert.True(FrontCounters.CityDotOpacity(14, capital) > 0 && FrontCounters.CityNameOpacity(14, capital) == 0, "a capital's dot just before its name");
        double mid = FrontCounters.CityNameOpacity(40);
        Assert.True(mid > 0 && mid < 1 && Math.Abs(mid / MapLabelFade.Step - Math.Round(mid / MapLabelFade.Step)) < 1e-9, $"between, in steps ({mid})");
        Assert.True(Math.Abs(FrontCounters.CityDotOpacity(22, capital) - FrontCounters.CityDotAlpha) < 1e-9 && FrontCounters.CityDotAlpha < 1, "a capital's dot faded at the opening view");
        Assert.True(FrontCounters.CityDotOpacity(MapLabelFade.GonePpd / FrontCounters.DotLead, capital) == 0 && FrontCounters.CounterOpacity(MapLabelFade.GonePpd) == 0,
                    "far out: dots (just past the base names) and counters gone");
        Assert.True(FrontCounters.BorderOpacity(22) == FrontCounters.BorderAlpha && FrontCounters.BorderOpacity(FrontCounters.BorderGonePpd) == 0, "(K2) the borders whole at the opening view, gone far out");
        // ((Rework I1c: armies far, corps closer) The armies at the opening view and out, the corps
        // from two zoom steps in (90), the divisions three steps after them (512); a cross-fade at each change.)
        Assert.True(FrontCorps.ArmyOpacity(22) == 1 && FrontCorps.ArmyOpacity(5) == 1 && FrontCorps.CorpsOpacity(22) == 0 && FrontCounters.CounterOpacity(22) == 0
                    && FrontCorps.CorpsOpacity(90.5) == 1 && FrontCorps.CorpsOpacity(362) == 1 && FrontCorps.ArmyOpacity(90.5) == 0 && FrontCounters.CounterOpacity(362) == 0
                    && FrontCounters.CounterOpacity(512) == 1 && FrontCorps.CorpsOpacity(512) == 0
                    && Math.Abs(FrontCorps.ArmyOpacity(64) + FrontCorps.CorpsOpacity(64) - 1) < 1e-9 && FrontCorps.ArmyOpacity(64) is > 0 and < 1
                    && Math.Abs(FrontCounters.CounterOpacity(430) + FrontCorps.CorpsOpacity(430) - 1) < 1e-9 && FrontCounters.CounterOpacity(430) is > 0 and < 1,
                    "armies far, corps closer, divisions zoomed in, cross-faded");
        Assert.True(FrontCounters.LineWidth(22) == 1 && Math.Abs(FrontCounters.LineWidth(2) - FrontCounters.LineThinShare) < 1e-9 && FrontCounters.LineWidth(8) is > 0.6 and < 1,
                    "the line thinner far out, never gone");
        Assert.True(FrontCounters.Teeth(22) && !FrontCounters.Teeth(5.5), "teeth only from a zoom step out");
    }

    // A sim of Pacific 1985 with the fighting opened in Kyushu (Fukuoka taken from the player) and Sasebo's ground lost (threatened).
    private static CampaignSim Fighting(out string player, out string enemy)
    {
        CampaignSim sim = LandOutcomeTests.Fresh(Pacific).Sim;
        player = sim.State.PlayerSideId;
        string them = enemy = sim.State.Definition.sides.First(s => s.id != sim.State.PlayerSideId).id;
        sim.Fronts.HandOver(sim.Fronts.Map.Cells.First(c => c.Cities.Contains("Fukuoka")), them);
        sim.Fronts.HandOver(sim.Fronts.Map.Cells.First(c => c.BaseIds.Contains("sasebo")), them);
        return sim;
    }

    // (Per front: who holds how much of it; each side's supply and posture, and the lanes and ports feeding it; divisions in it (own
    // exact; enemy by fog); the last 24 h of changes; threatened bases with countdowns; the order: a threatened base of ours first.)
    public static void TheFrontsTabListsTheFrontsMostPressingFirst()
    {
        CampaignSim sim = Fighting(out string player, out _);
        FrontReadout.Fronts(sim, player, new List<(GeoPoint, double)>());
        var timer = Stopwatch.StartNew();
        List<(GeoPoint At, double Nm)> recce = sim.Detection.RecceOf(player);
        double recceMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        FrontReadout.FrontsView view = FrontReadout.Fronts(sim, player, recce);
        double tabMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        List<CounterUnit> units = FrontCounters.Visible(sim.State, sim.Fronts, player, sim.Detection.RecceOf(player));
        double fogMs = timer.Elapsed.TotalMilliseconds;
        Console.WriteLine($"    the Fronts tab worked out in {tabMs:0.0} ms (our reconnaissance's {recce.Count} sensors found in {recceMs:0.0} ms) ({view.Fighting.Count} fronts); the counters' fog in {fogMs:0.00} ms ({units.Count} of {sim.State.Fronts.Divisions.Count} divisions shown)");
        Assert.True(view.Fighting.Count >= 2, $"fronts fighting ({view.Fighting.Count}: {string.Join(", ", view.Fighting.Select(r => r.Name))})");
        FrontReadout.FrontRow first = view.Fighting[0];
        Assert.True(first.Threats.Count > 0 && first.Threats.Any(t => t.StartsWith("Sasebo") && t.Contains("falls")), $"Sasebo's front first, its countdown ({first.Name}: {string.Join("; ", first.Threats)})");
        Assert.True(first.Changes.Any(c => c.Contains("Fukuoka taken by the enemy")) || view.Fighting.Any(r => r.Changes.Any(c => c.Contains("Fukuoka taken by the enemy"))),
                    "the last 24 h: Fukuoka taken");
        foreach (FrontReadout.FrontRow row in view.Fighting)
        {
            Assert.True(row.Name.Length > 0 && row.OurSupply.Contains("%") && row.TheirSupply.Length > 0 && row.OurFeed.Length > 0 && row.OurDivisions.Length > 0
                        && row.TheirDivisions.Length > 0 && row.Changes.Count > 0 && row.Ours + row.Theirs > 0, $"{row.Name}: every part filled");
            // ((H4 fix) Under the fog the enemy's supply a word, his posture as seen, his ports by name, his sizes in bands.)
            Assert.True(!row.TheirDivisions.Contains("strength") && !row.TheirDivisions.Contains("-size"), $"{row.Name}: the enemy's strength never told, sizes in bands ({row.TheirDivisions})");
            Assert.True(!row.TheirSupply.Contains("%") && new[] { "good", "strained", "cut" }.Any(w => row.TheirSupply.StartsWith(w))
                        && (row.TheirSupply.EndsWith("attacking") || row.TheirSupply.EndsWith("no attack seen")), $"{row.Name}: the enemy's standing rough ({row.TheirSupply})");
            Assert.True(!row.TheirFeed.Contains("%"), $"{row.Name}: the enemy's ports by name only ({row.TheirFeed})");
        }
        // (The fog off: the enemy's as exact as ours.)
        sim.State.Definition.fogOfWar = false;
        FrontReadout.FrontsView open = FrontReadout.Fronts(sim, player, recce);
        sim.State.Definition.fogOfWar = true;
        Assert.True(open.Fighting.All(r => r.TheirSupply.Contains("%")), "the fog off: the enemy's supply exact");
        Assert.True(FrontReadout.SupplyWord(0.9) == "good" && FrontReadout.SupplyWord(0.5) == "strained" && FrontReadout.SupplyWord(0.1) == "cut", "supply words");
        Assert.True(FrontReadout.Band(1.0 / 3) == "brigade-sized" && FrontReadout.Band(1) == "division-sized" && FrontReadout.Band(1 + 1.0 / 3) == "division-sized"
                    && FrontReadout.Band(2) == "several divisions" && FrontReadout.Band(9) == "several divisions", "size bands");
        for (int i = 1; i < view.Fighting.Count; i++)
            Assert.True(FrontReadout.Order(view.Fighting[i - 1], view.Fighting[i]) <= 0, "in the panel's order");
        Assert.True(view.Note.Contains("threatened"), view.Note);
        // (The order alone.)
        var rows = new List<FrontReadout.FrontRow>
        {
            new FrontReadout.FrontRow { Name = "B", Contact = 50 },
            new FrontReadout.FrontRow { Name = "A", Contact = 50 },
            new FrontReadout.FrontRow { Name = "C", Contact = 90 },
            new FrontReadout.FrontRow { Name = "D", Contact = 1, SoonestThreat = new DateTime(1985, 6, 2) },
            new FrontReadout.FrontRow { Name = "E", Contact = 1, SoonestThreat = new DateTime(1985, 6, 1) },
        };
        rows.Sort(FrontReadout.Order);
        Assert.True(string.Concat(rows.Select(r => r.Name)) == "EDCAB", $"threatened (soonest first), then the most contact, then by name: {string.Concat(rows.Select(r => r.Name))}");
    }

    // (Hovering a counter: name, type, strength, organisation, supply %, and its current fight; the line: the front's name, both
    // sides' supply and posture, and recent changes; hidden enemy information stays hidden.)
    public static void TheTooltipsTellOursAndHideTheirs()
    {
        CampaignSim sim = Fighting(out string player, out string enemy);
        sim.State.Definition.fogOfWar = true;
        List<CounterUnit> seen = FrontCounters.Visible(sim.State, sim.Fronts, player, new List<(GeoPoint, double)>());
        CounterStack ours = FrontCounters.Aggregate(seen.Where(u => u.Ours).Take(1), 200).Single();
        var (head, body) = FrontReadout.CounterTip(sim, ours);
        Assert.True(head.Contains(ours.Units[0].Division.Name) && body.Contains("Strength") && body.Contains("organisation") && body.Contains("supply"), $"{head}\n{body}");
        CounterUnit contact = seen.FirstOrDefault(u => !u.Ours);
        Assert.True(contact != null, "an enemy division in contact");
        var (theirHead, theirBody) = FrontReadout.CounterTip(sim, FrontCounters.Aggregate(new[] { contact }, 200).Single());
        Assert.True(theirHead.StartsWith("Enemy") && !theirBody.Contains("%") && !theirHead.Contains(contact.Division.Name)
                    && (theirHead.EndsWith("-sized") || theirHead.EndsWith("several divisions")), $"{theirHead}\n{theirBody}");
        // ((H4 fix round) The enemy's mark a band, never his echelon: five divisions in contact are XX+, not XXXX.)
        var five = Enumerable.Range(0, 5).Select(i => new CounterUnit { Division = new DivisionState { Id = $"e{i}", Type = "armour", SideId = enemy }, Known = CounterKnowledge.Contact, At = contact.At, CellId = contact.CellId }).ToList();
        CounterStack massed = FrontCounters.Aggregate(five, 200).Single();
        Assert.True(FrontCounters.MarkOf(massed) == "XX+" && massed.Echelon == FrontCounters.Echelon.Army, $"a band mark ({FrontCounters.MarkOf(massed)})");
        Assert.True(FrontCounters.MarkOf(FrontCounters.Aggregate(seen.Where(u => u.Ours).Take(1), 200).Single()) is "X" or "XX", "ours: its echelon");
        var lineSide = FrontReadout.LineTip(sim, FrontLines.Build(sim.Fronts.Map, sim.Fronts.Owner, sim.Fronts.ContactCells()).Pairs[0].A,
            FrontLines.Build(sim.Fronts.Map, sim.Fronts.Owner, sim.Fronts.ContactCells()).Pairs[0].B);
        string enemyLine = lineSide.Body.Split('\n').First(l => l.StartsWith("The enemy's"));
        Assert.True(!enemyLine.Contains("%"), $"the line's tooltip: the enemy's supply a word ({enemyLine})");
        Assert.True(FrontReadout.OddsWord(2.5) == "overwhelming" && FrontReadout.OddsWord(1) == "even" && FrontReadout.OddsWord(0.3) == "hopeless"
                    && FrontReadout.OddsWord(double.PositiveInfinity) == "unopposed", "odds as words");
        FrontLines lines = FrontLines.Build(sim.Fronts.Map, sim.Fronts.Owner, sim.Fronts.ContactCells());
        var (a, b) = lines.Pairs[0];
        var (lineHead, lineBody) = FrontReadout.LineTip(sim, a, b);
        Assert.True(lineHead.Length > 0 && lineBody.Contains("Ours: supply") && lineBody.Contains("The enemy's: supply"), $"{lineHead}\n{lineBody}");
    }

    // (A fast-forward stop for a front moving or a key city falling, and for a base of ours threatened) Fired by the notices when
    // ticked, not when unticked; on by default, and an options file without them reads them on (Newtonsoft keeps the defaults, as ModOptions).
    public static void TheFrontStopsFireWhenTickedAndAreKept()
    {
        foreach (bool ticked in new[] { false, true })
        {
            CampaignSim sim = LandOutcomeTests.Fresh(Pacific).Sim;
            string player = sim.State.PlayerSideId, enemy = sim.State.Definition.sides.First(s => s.id != player).id;
            var stops = new FastForwardStops { ImportantBattle = false, Admiralty = false, Fronts = ticked, BaseThreatened = false };
            FastForward run = FastForward.Start(sim, stops, FastForwardTarget.Date, sim.State.Now.AddMinutes(5), 0, out string refused);
            Assert.True(run != null, $"started ({refused})");
            sim.Fronts.HandOver(sim.Fronts.Map.Cells.First(c => c.Cities.Contains("Fukuoka") && c.BaseIds.Length == 0), enemy);
            run.Run(0, null, 1);
            Assert.True(ticked ? run.Record.Stop == FastForwardStop.FrontMoved : run.Record.Stop != FastForwardStop.FrontMoved, $"a key city, ticked {ticked}: {run.Record.Stop} ({run.Record.StopText})");
            Assert.True(run.Record.Messages.Any(m => m.Stop == FastForwardStop.FrontMoved && m.Text.Contains("Fukuoka")), "kept for the report either way");

            CampaignSim again = LandOutcomeTests.Fresh(Pacific).Sim;
            var threatStops = new FastForwardStops { ImportantBattle = false, Admiralty = false, Fronts = false, BaseThreatened = ticked };
            FastForward watch = FastForward.Start(again, threatStops, FastForwardTarget.Date, again.State.Now.AddMinutes(5), 0, out refused);
            again.Fronts.HandOver(again.Fronts.Map.Cells.First(c => c.BaseIds.Contains("sasebo")), enemy);
            watch.Run(0, null, 1);
            Assert.True(ticked ? watch.Record.Stop == FastForwardStop.BaseThreatened : watch.Record.Stop != FastForwardStop.BaseThreatened,
                        $"our base threatened, ticked {ticked}: {watch.Record.Stop} ({watch.Record.StopText})");
        }
        // ((H4 fix) "One of our bases threatened" on by default, "a front moves" off.)
        var defaults = new FastForwardStops();
        Assert.True(!defaults.Fronts && defaults.BaseThreatened && !defaults.Stops(FastForwardStop.FrontMoved) && defaults.Stops(FastForwardStop.BaseThreatened),
                    "our base threatened on by default, a front moving off");
        Assert.True(!FastForwardStops.Always(FastForwardStop.FrontMoved) && !FastForwardStops.Always(FastForwardStop.BaseThreatened), "switches, not always");
        FastForwardStops old = JsonConvert.DeserializeObject<FastForwardStops>("{\"ImportantBattle\":true,\"Admiralty\":false}");
        Assert.True(!old.Fronts && old.BaseThreatened && !old.Admiralty, "an older file: the new stops at their defaults");
        FastForwardStops kept = JsonConvert.DeserializeObject<FastForwardStops>(JsonConvert.SerializeObject(new FastForwardStops { Fronts = true, BaseThreatened = false }));
        Assert.True(kept.Fronts && !kept.BaseThreatened, "changed: kept");
    }

    // (The FRONTS tab's "last 24 h": the cells taken counted, kept in the save, forgotten after FrontState.TallyHours.)
    public static void TheCellsTakenAreCountedAndSaved()
    {
        CampaignSim sim = Fighting(out string player, out string enemy);
        CampaignState state = sim.State;
        Assert.True(state.Fronts.CellsTaken(sim.Fronts.FrontOf(sim.Fronts.Map.Cells.First(c => c.Cities.Contains("Fukuoka"))), enemy, state.Now.AddHours(-24)) >= 1, "counted");
        CampaignDefinition definition = state.Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "fronts" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(loaded != null && loaded.Fronts.Tallies.Count == state.Fronts.Tallies.Count && loaded.Fronts.Tallies.Sum(t => t.Cells) == state.Fronts.Tallies.Sum(t => t.Cells),
                    $"saved ({refused})");
        state.Fronts.Tally(state.Now.AddHours(FrontState.TallyHours + 2), "x", player);
        Assert.True(state.Fronts.Tallies.All(t => t.FrontId == "x"), "the old ones forgotten");
    }

    // (The key cities on the map: every key city of the campaign but those a base marker already names, with its holder.)
    public static void TheKeyCitiesAreListedWithTheirHolders()
    {
        CampaignSim sim = Fighting(out string player, out string enemy);
        var cities = FrontReadout.KeyCities(sim);
        Assert.True(cities.Count > 5, $"{cities.Count} cities");
        Assert.True(cities.Any(c => c.Name == "Fukuoka" && c.Holder == enemy), "Fukuoka, the enemy's now");
        Assert.True(!cities.Any(c => sim.State.Definition.bases.Any(b => b.name == c.Name)), "none a base names already");
    }

    // ((H4 fix: ReachPixels fully validated) Every pixel side between two different cells of each of the three
    // land maps, the whole raster scanned: its two cells neighbours, and it inside the window SidesOf looks in for that pair, so the window
    // finds every side of every neighbouring pair there is.
    public static void TheWindowFindsEverySideOfEveryPair()
    {
        foreach (string folder in new[] { Pacific, "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            LandMap map = LandMap.For(LandFrontTests.Definition(folder));
            var windows = new Dictionary<long, (int R0, int R1, int C0, int C1)>();
            int sides = 0, outside = 0, notNeighbours = 0;
            string first = null;
            for (int r = 0; r < map.Rows; r++)
                for (int c = 0; c < map.Cols; c++)
                {
                    int v = map.RasterValue(r, c);
                    if (v == 0)
                        continue;
                    foreach (var (w, rr, cc) in new[] { (map.RasterValue(r, c + 1), r, c + 1), (map.RasterValue(r + 1, c), r + 1, c) })
                    {
                        if (w == 0 || w == v)
                            continue;
                        sides++;
                        long key = FrontLines.PairKey(v - 1, w - 1);
                        if (!windows.TryGetValue(key, out var window))
                        {
                            windows[key] = window = FrontLines.WindowOf(map, v - 1, w - 1);
                            if (!map.Cells[v - 1].Neighbours.Contains(map.Cells[w - 1]))
                                notNeighbours++;
                        }
                        // (Both pixels of the side inside: SidesOf reads the second one off its first.)
                        if (r < window.R0 || r > window.R1 || c < window.C0 || c > window.C1 || rr > window.R1 + 1 || cc > window.C1 + 1)
                        {
                            outside++;
                            first ??= $"{map.Cells[v - 1].Id} / {map.Cells[w - 1].Id} at row {r}, col {c}";
                        }
                    }
                }
            Console.WriteLine($"    {folder}: {sides} cell sides of {windows.Count} pairs checked, {outside} outside their window (reach {FrontLines.ReachPixels} px)");
            Assert.True(sides > 100000 && outside == 0 && notNeighbours == 0, $"{folder}: {outside} sides outside the window (first: {first}), {notNeighbours} pairs not neighbours");
        }
    }

    // ((H4 fix: capitals named from the opening zoom; (Rework I1c) far out the corps counters, which replaced the
    // per-stretch counters: CorpsTests.)
    public static void CapitalsNamedFromTheOpeningZoom()
    {
        // ((H TEST 1, K6) The others a zoom step after the capitals. (Everything a zoom step further in) A
        // capital whole from 24 px a degree, as the base names: at the opening view's 22, nearly.)
        Assert.True(FrontCounters.CityNameOpacity(24, KeyCityDefinition.Capital) == 1 && FrontCounters.CityNameOpacity(22, KeyCityDefinition.Capital) > 0.5
                    && FrontCounters.CityNameOpacity(24, KeyCityDefinition.Major) < 1
                    && FrontCounters.CityNameOpacity(MapLabelFade.GonePpd, KeyCityDefinition.Capital) == 0, "a capital named with the base names");
    }

    // ((H4 fix) A front stop on our own gain is green in the "While you were away" report, our loss amber.)
    public static void OurGainsAreGoodNews()
    {
        foreach (bool gain in new[] { false, true })
        {
            CampaignSim sim = LandOutcomeTests.Fresh(Pacific).Sim;
            string player = sim.State.PlayerSideId, enemy = sim.State.Definition.sides.First(s => s.id != player).id;
            var stops = new FastForwardStops { ImportantBattle = false, Admiralty = false, Fronts = true, BaseThreatened = false };
            FastForward run = FastForward.Start(sim, stops, FastForwardTarget.Date, sim.State.Now.AddMinutes(5), 0, out _);
            LandCell city = gain
                ? sim.Fronts.Map.Cells.First(c => c.Cities.Length > 0 && c.BaseIds.Length == 0 && sim.Fronts.OwnerOf(c) == enemy && sim.Fronts.StartOwnerOf(c) == enemy)
                : sim.Fronts.Map.Cells.First(c => c.Cities.Contains("Fukuoka") && c.BaseIds.Length == 0);
            sim.Fronts.HandOver(city, gain ? player : enemy);
            run.Run(0, null, 1);
            Assert.True(run.Record.Stop == FastForwardStop.FrontMoved && run.Record.StopGain == gain, $"{(gain ? "taken" : "lost")}: {run.Record.Stop}, gain {run.Record.StopGain} ({run.Record.StopText})");
            AwayReport report = AwayReport.Of(sim, run.Record);
            Assert.True(report.StopSeverity == (gain ? AwayReport.Severity.Good : AwayReport.Severity.Warning), $"{(gain ? "our gain" : "our loss")}: {report.StopSeverity}");
        }
    }
}
