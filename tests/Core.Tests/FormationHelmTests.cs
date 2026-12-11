using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI overhaul, package L1: the battle AI needs pathfinding to steer the formation) The battle's grid
// (Geo/BattleGrid), its router (Geo/GridRouter) and the helm every movement order goes through (BattleAI/FormationHelm), on a made-up
// seabed round 33N 129E: 100 m deep, with an island, a wall of land with a strait through it, a shoal 25 m deep.
internal static class FormationHelmTests
{
    private static readonly GeoPoint Centre = new GeoPoint(33, 129);
    // An island 3 nm round 20 nm east of the centre.
    private static readonly GeoPoint Island = GeoPoint.Offset(Centre, 90, 20);
    private const double IslandNm = 3;
    // A wall of land along 129.8E across the window, a strait 2 nm wide through it at 33.3N; a 25 m shoal 4 nm round 32.7N 128.6E.
    private const double WallLon = 129.8, StraitLat = 33.3, StraitNm = 2;
    private static readonly GeoPoint Shoal = new GeoPoint(32.7, 128.6);

    private static double Depth(GeoPoint p)
    {
        if (GeoPoint.DistanceNm(p, Island) <= IslandNm)
            return -20;
        if (Math.Abs(p.Lon - WallLon) * 60 * Math.Cos(p.Lat * Math.PI / 180) <= 1 && Math.Abs(p.Lat - StraitLat) * 60 > StraitNm / 2)
            return -10;
        if (GeoPoint.DistanceNm(p, Shoal) <= 4)
            return 25;
        return 100;
    }

    private static BattleGrid _grid;
    private static BattleGrid Grid => _grid ??= BattleGrid.Build(Centre, BattleGrid.LeastHalfNm, Depth);

    private static bool Clear(BattleGrid grid, GeoPoint from, List<GeoPoint> way, int need, double r)
    {
        GeoPoint a = from;
        foreach (GeoPoint b in way)
        {
            if (!GridRouter.Line(grid, a, b, GridRouter.Passable(grid, from, need, r)))
                return false;
            a = b;
        }
        return true;
    }

    // The grid round the centre: 200 x 200 nm on the DEM's pixels, each pixel's depth read once; the room by the island measured on the
    // pixels' true sizes, RoomCapNm far from anything; samples of the game's terrain over it make a new grid of the same window.
    public static void TheGridIsBuiltFromTheSeabedWithItsRoom()
    {
        BattleGrid g = Grid;
        Assert.True(g.Rows >= 400 && g.Rows <= 402 && g.Cols >= 470 && g.Cols <= 490, $"200 x 200 nm at a pixel: {g.Cols} x {g.Rows}");
        Assert.True(g.Covers(Centre, 90) && !g.Covers(GeoPoint.Offset(Centre, 0, 99), 5), "it covers 100 nm round its centre");
        Assert.True(g.DepthAt(Island) < 0 && g.RoomAt(Island, 20) == 0, "the island: land, no room");
        GeoPoint off = GeoPoint.Offset(Island, 270, IslandNm + 2);
        Assert.InRange(g.RoomAt(off, 20), 1.5, 2.6, "room 2 nm off the island's shore");
        Assert.True(g.RoomAt(GeoPoint.Offset(Centre, 225, 60), 20) == BattleGrid.RoomCapNm, "open sea: RoomCapNm");
        // (The shoal: room for a ship, none for a submarine.)
        Assert.True(g.RoomAt(Shoal, 20) == BattleGrid.RoomCapNm || g.RoomAt(Shoal, 20) > 3, "the shoal is deep enough for a ship");
        Assert.True(g.RoomAt(Shoal, 30) == 0, "not for a submarine");
        // (A sample of the game's terrain: an islet where the seabed had 100 m.)
        GeoPoint islet = GeoPoint.Offset(Centre, 0, 10);
        var samples = new Dictionary<long, float> { [BattleGrid.Key(Seabed.PixelX(islet.Lon), Seabed.PixelY(islet.Lat))] = -3 };
        BattleGrid sampled = g.Rebuild(samples, g.Version + 1);
        Assert.True(sampled.DepthAt(islet) == -3 && sampled.RoomAt(GeoPoint.Offset(islet, 90, 1), 20) < 1.5 && g.DepthAt(islet) == 100,
                    "a sample over it: a new grid, the old one as it was");
        Assert.True(sampled.Cols == g.Cols && sampled.X0 == g.X0 && sampled.Version == g.Version + 1, "the same window");
    }

    // A pixel is clear `r` round when no shallow pixel's centre is within `r`: 1.5 nm off the island, clear at 0.5 nm, not at 2.
    public static void ClearanceIsTheFormationsWidth()
    {
        GeoPoint near = GeoPoint.Offset(Island, 270, IslandNm + 1);
        Assert.True(Grid.RoomAt(near, 20) > 0.5 && Grid.RoomAt(near, 20) <= 2, $"clear at 0.5 nm, not at 2 (room {Grid.RoomAt(near, 20):0.00})");
        GeoPoint further = GeoPoint.Offset(near, 270, 1);
        Assert.True(GridRouter.Line(Grid, further, GeoPoint.Offset(further, 0, 3), 20, 0.5) && !GridRouter.Line(Grid, further, GeoPoint.Offset(near, 90, 0.9), 20, 0.5),
                    "a leg along the shore clear, one toward it not");
        Assert.True(FormationHelm.ROf(0) == FormationHelm.LoneNm && FormationHelm.ROf(2) == 2.25 && FormationHelm.ROf(9) == FormationHelm.MostNm,
                    "the room a formation needs: its widest station and a margin, 0.5 to 4 nm");
        Assert.True(FormationHelm.Widths(4).SequenceEqual(new[] { 4.0, 2, 0.5 }) && FormationHelm.Widths(0.8).SequenceEqual(new[] { 0.8, 0.5 })
                    && FormationHelm.Widths(0.5).SequenceEqual(new[] { 0.5 }), "tried at r, r/2, then 0.5 nm");
    }

    // A group going for a point beyond the island: round it on few waypoints, every leg clear at its width, hardly longer than straight.
    public static void AWayGoesRoundAnIslandOnFewPoints()
    {
        GeoPoint from = GeoPoint.Offset(Island, 270, 15), to = GeoPoint.Offset(Island, 90, 6);
        Assert.True(!GridRouter.Line(Grid, from, to, 20, 1.5), "(straight, it runs over the island)");
        HelmRoute route = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 1.5);
        Assert.True(route.Way != null && !route.Blocked && route.Nm == 1.5 && !route.Narrow, $"routed at its width ({route.Nm})");
        Assert.True(route.Way.Count >= 2 && route.Way.Count <= 4, $"few points: {route.Way.Count}");
        Assert.True(GeoPoint.DistanceNm(route.Way.Last(), to) < 0.01, "to its point");
        Assert.True(Clear(Grid, from, route.Way, 20, 1.5), "every leg clear 1.5 nm round");
        double length = NavGrid.LengthNm(new[] { from }.Concat(route.Way).ToList()), straight = GeoPoint.DistanceNm(from, to);
        Assert.True(length < straight * 1.15, $"pulled tight: {length:0.0} nm against {straight:0.0} straight");
    }

    // A wide formation through the strait (2 nm wide): no way at its width nor half of it, one at 0.5 nm: the route says so, and its
    // stations are drawn into a column astern of its leader for it.
    public static void NarrowWaterNarrowsTheFormation()
    {
        GeoPoint from = new GeoPoint(StraitLat, WallLon - 0.3), to = new GeoPoint(StraitLat, WallLon + 0.3);
        HelmRoute route = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 3);
        Assert.True(route.Way != null && route.Narrow && route.Nm == FormationHelm.LoneNm, $"through at 0.5 nm ({route.Nm}, {route.Way?.Count} points)");
        Assert.True(Clear(Grid, from, route.Way, 20, FormationHelm.LoneNm), "clear at 0.5 nm");
        var stations = new List<(double, double)> { (2, 1), (-2, 1), (0, 2.5), (0, -2) };
        List<(double Right, double Ahead)> drawn = FormationHelm.Narrowed(stations, route.Nm - FormationHelm.MarginNm, out bool column);
        Assert.True(column && drawn.All(s => s.Right == 0 && s.Ahead < 0), "four escorts in 0.25 nm: a column astern");
        Assert.True(drawn[2].Ahead == -FormationHelm.ColumnSpacingNm && drawn[3].Ahead == -4 * FormationHelm.ColumnSpacingNm, "in the order they were ahead");
        // (Room for 1.5 nm: drawn in, each in the same proportion.)
        List<(double Right, double Ahead)> shrunk = FormationHelm.Narrowed(stations, 1.25, out column);
        Assert.True(!column && Math.Abs(FormationHelm.RadiusNm(shrunk) - 1.25) < 1e-9 && Math.Abs(shrunk[0].Right / shrunk[0].Ahead - 2) < 1e-9, "drawn in alike");
        Assert.True(FormationHelm.Narrowed(stations, 3, out column).SequenceEqual(stations) && !column, "room enough: as they were");
        // (Looked along before it gets there: 8 nm short of the strait, its way through it has a mile's room at most; 30 nm short, the
        // next 10 nm are open.)
        GeoPoint inTheStrait = new GeoPoint(StraitLat, WallLon);
        Assert.InRange(FormationHelm.RoomAhead(Grid, GeoPoint.Offset(inTheStrait, 270, 8), new[] { inTheStrait, to }, 90, 20), 0, 1.1, "the strait ahead: little room");
        Assert.True(FormationHelm.RoomAhead(Grid, GeoPoint.Offset(inTheStrait, 270, 30), new[] { inTheStrait }, 90, 20) > 3, "30 nm short: open water for 10 nm");
        // (Back in open water, its own width ahead: given back.)
        GeoPoint open = GeoPoint.Offset(to, 90, 15), exit = new GeoPoint(StraitLat, WallLon + 2.5 / 60 / Math.Cos(StraitLat * Math.PI / 180));
        Assert.True(!FormationHelm.OpenAgain(Grid, exit, new[] { open }, 20, 3) && FormationHelm.OpenAgain(Grid, open, new[] { GeoPoint.Offset(open, 90, 20) }, 20, 3),
                    "still by the wall: not yet; out in the open: open again");
    }

    // The A*'s chain of pixels is pulled tight both ways: no point of the way could be dropped and the leg stay clear.
    public static void TheWayIsSmoothed()
    {
        GeoPoint from = GeoPoint.Offset(Island, 200, 12), to = GeoPoint.Offset(Island, 20, 12);
        HelmRoute route = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 1);
        List<GeoPoint> all = new[] { from }.Concat(route.Way).ToList();
        for (int i = 1; i < all.Count - 1; i++)
            Assert.True(!GridRouter.Line(Grid, all[i - 1], all[i + 1], GridRouter.Passable(Grid, from, 20, 1)), $"point {i} is needed");
    }

    // A leg searched once is kept: the same leg again is the cache's (no search), and quick, it is found with no search at all; a leg
    // never searched isn't (quick says so: null, a search off the main thread).
    public static void SearchedLegsAreCached()
    {
        var cache = new HelmCache();
        GeoPoint from = GeoPoint.Offset(Island, 270, 10), to = GeoPoint.Offset(Island, 90, 10);
        HelmRoute first = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 1, cache);
        Assert.True(first.Searches == 1 && cache.Count == 1, "searched once, kept");
        HelmRoute again = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 1, cache, quick: true);
        Assert.True(again != null && again.Searches == 0 && cache.Hits == 1 && again.Way.SequenceEqual(first.Way), "the same way, from the cache");
        Assert.True(FormationHelm.Plan(Grid, from, HelmGoal.To(GeoPoint.Offset(Island, 80, 10)), 1, cache, quick: true) == null, "a new leg: a search needed");
        Assert.True(FormationHelm.Plan(Grid, GeoPoint.Offset(Centre, 200, 30), HelmGoal.To(GeoPoint.Offset(Centre, 200, 40)), 1, cache, quick: true)?.Searches == 0,
                    "a clear leg: straight, no search");
        // (Deterministic: the same way again without the cache.)
        Assert.True(FormationHelm.Plan(Grid, from, HelmGoal.To(to), 1).Way.SequenceEqual(first.Way), "the same way every time");
    }

    // A turn toward the wall is looked along: blocked a mile on, nothing within 30 degrees of it clear (a defensive turn refused), a
    // course along the wall within 90 (a course order turned onto it).
    public static void ATurnIntoShallowsIsRefused()
    {
        GeoPoint at = new GeoPoint(33.6, WallLon - 2.2 / 60 / Math.Cos(33.6 * Math.PI / 180));
        double ahead = FormationHelm.AheadNm(18);
        Assert.True(ahead == 3, $"10 minutes at 18 kn ({ahead})");
        Assert.True(FormationHelm.BlockedNm(Grid, at, 90, ahead, 20, 0.5) is double nm && nm < 2, "east: the wall within 2 nm");
        Assert.True(FormationHelm.BlockedNm(Grid, at, 270, ahead, 20, 0.5) == null, "west: clear");
        Assert.True(FormationHelm.ClearCourse(Grid, at, 90, ahead, 20, 0.5, 30) == null, "within 30 degrees: none");
        Assert.True(FormationHelm.ClearCourse(Grid, at, 90, ahead, 20, 0.5, 90) is double course && Math.Abs(Math.Sin(course * Math.PI / 180)) < 0.5
                    && FormationHelm.BlockedNm(Grid, at, course, ahead, 20, 0.5) == null,
                    $"within 90: along the wall ({FormationHelm.ClearCourse(Grid, at, 90, ahead, 20, 0.5, 90)})");
        // (A station toward the wall drawn in short of it.)
        double reach = FormationHelm.RayNm(Grid, at, 90, 6, 20);
        Assert.InRange(reach, 0.5, 1.5, "a station toward the wall: drawn in short of it");
    }

    // A leader on its way when the game's terrain shows an islet on it: its next leg crosses shallows, and planned again from where it
    // is, the way goes round it.
    public static void ABlockedLeaderIsPlannedAgain()
    {
        GeoPoint from = GeoPoint.Offset(Centre, 180, 30), to = GeoPoint.Offset(from, 0, 20);
        HelmRoute first = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 1);
        Assert.True(first.Way.Count == 1 && FormationHelm.CrossesShallows(Grid, from, first.Way) < 0, "open sea: straight, nothing crossed");
        GeoPoint islet = GeoPoint.Offset(from, 0, 12);
        var samples = new Dictionary<long, float>();
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
                samples[BattleGrid.Key(Seabed.PixelX(islet.Lon) + dx, Seabed.PixelY(islet.Lat) + dy)] = -5;
        BattleGrid seen = Grid.Rebuild(samples, Grid.Version + 1);
        GeoPoint now = GeoPoint.Offset(from, 0, 4);
        List<GeoPoint> left = FormationHelm.Remaining(first.Way, now);
        Assert.True(left.Count == 1 && FormationHelm.CrossesShallows(seen, now, left) == 0, "its next leg crosses the islet");
        HelmRoute again = FormationHelm.Plan(seen, now, HelmGoal.Along(left, int.MaxValue), 1);
        Assert.True(again.Way != null && again.Way.Count >= 2 && Clear(seen, now, again.Way, 20, 1), $"round it ({again.Way?.Count} points)");
        // (Remaining: a way's points still ahead.)
        var way = new List<GeoPoint> { GeoPoint.Offset(from, 0, 5), GeoPoint.Offset(from, 0, 10), GeoPoint.Offset(from, 0, 15) };
        Assert.True(FormationHelm.Remaining(way, from).Count == 3 && FormationHelm.Remaining(way, GeoPoint.Offset(from, 0, 7)).Count == 2
                    && FormationHelm.Remaining(way, GeoPoint.Offset(from, 0, 14.9)).Count == 1, "the points still ahead");
    }

    // A submarine plans on its own grid (30 m): across the 25 m shoal a ship goes straight, a boat round it.
    public static void SubmarinesPlanOnTheirOwnDepth()
    {
        GeoPoint from = GeoPoint.Offset(Shoal, 270, 8), to = GeoPoint.Offset(Shoal, 90, 8);
        HelmRoute ship = FormationHelm.Plan(Grid, from, HelmGoal.To(to), 0.5);
        HelmRoute boat = FormationHelm.Plan(Grid, from, HelmGoal.To(to, submarine: true), 0.5);
        Assert.True(ship.Way.Count == 1 && boat.Way.Count >= 2 && Clear(Grid, from, boat.Way, 30, 0.5), $"the ship straight, the boat round ({boat.Way.Count} points)");
        Assert.True(FormationHelm.RayNm(Grid, from, 90, 8, 30) < 4.5 && FormationHelm.RayNm(Grid, from, 90, 8, 20) == 8, "a boat's station short of the shoal, a ship's not");
    }

    // A point in shallows is moved to the nearest clear water; a leg out of the window is routed to its edge and the rest kept; a loop
    // is routed leg by leg, the way to its hold straight.
    public static void PointsAreMovedLongLegsCutAndLoopsKept()
    {
        GeoPoint from = GeoPoint.Offset(Island, 270, 12);
        HelmRoute moved = FormationHelm.Plan(Grid, from, HelmGoal.To(GeoPoint.Offset(Island, 270, 2)), 1);
        Assert.True(moved.Moved && moved.Way != null && Grid.RoomAt(moved.Way.Last(), 20) > 1, "the island's middle: moved off it");
        GeoPoint far = GeoPoint.Offset(Centre, 0, 300), beyond = GeoPoint.Offset(Centre, 0, 400);
        HelmRoute cut = FormationHelm.Plan(Grid, Centre, HelmGoal.Along(new[] { far, beyond }, int.MaxValue), 1);
        Assert.True(cut.Way.Count == 3 && Grid.Covers(cut.Way[0], 1) && cut.Way[1].Equals(far) && cut.Way[2].Equals(beyond), "to the edge, then on as it was");
        var loop = new List<GeoPoint> { GeoPoint.Offset(Centre, 0, 10), GeoPoint.Offset(Centre, 90, 10), GeoPoint.Offset(Centre, 180, 10) };
        HelmGoal track = HelmGoal.Racetrack(GeoPoint.Offset(Centre, 270, 10), loop, 2);
        HelmRoute round = FormationHelm.Plan(Grid, GeoPoint.Offset(Centre, 270, 30), track, 1);
        Assert.True(round.Way.Count == 7 && round.Legs == 7, $"the approach and two laps of three ({round.Way.Count})");
    }

    // Every movement order of the battle AI's asks the helm: a way (commander's moves, withdrawals, returns, ships sent home,
    // submarines' hops, holds and returns), a course looked along (course orders, defensive turns), a station's reach (decoys, threat-axis
    // stations); the rest nothing.
    public static void EveryOrderKindGoesThroughTheHelm()
    {
        GeoPoint a = GeoPoint.Offset(Centre, 0, 5), b = GeoPoint.Offset(Centre, 0, 10), c = GeoPoint.Offset(Centre, 90, 10);
        HelmAsk move = FormationHelm.Of(new MoveOrder { To = b, Way = new List<GeoPoint> { a, b } });
        Assert.True(move.Kind == HelmKind.Way && move.Goal.DirectTo == 1 && !move.Goal.Submarine, "a move: straight to its point");
        Assert.True(FormationHelm.Of(new MoveOrder { To = b }).Goal.Way.Single().Equals(b), "a move not routed yet: its point");
        Assert.True(FormationHelm.Of(new WithdrawOrder { Way = new List<GeoPoint> { a, b } }).Goal.DirectTo == 1, "a withdrawal");
        var loop = new List<GeoPoint> { b, c };
        var back = new ReturnOrder { HoldsAt = a, Way = new[] { a }.Concat(Enumerable.Range(0, BattleRoutes.Laps).SelectMany(_ => loop)).ToList() };
        back.Loop.AddRange(loop);
        Assert.True(FormationHelm.Of(back).Goal.DirectTo == 0, "a return: straight to its hold, round its loop leg by leg");
        Assert.True(FormationHelm.Of(new DetachOrder { Way = new List<GeoPoint> { a } }).Kind == HelmKind.Way, "a ship sent home");
        var sub = new SubOrder { Moves = true, To = b, Way = new List<GeoPoint> { a, b } };
        Assert.True(FormationHelm.Of(sub).Goal.Submarine && FormationHelm.Of(sub).Goal.DirectTo == 1, "a boat's hop, on its own depth");
        var hold = new SubOrder { Moves = true, Hold = true, Way = new List<GeoPoint> { a, b, c } };
        Assert.True(FormationHelm.Of(hold).Goal.DirectTo == -1, "a boat's hold box: leg by leg");
        Assert.True(FormationHelm.Of(new CourseOrder { CourseDeg = 90 }).Kind == HelmKind.Course && FormationHelm.Of(new DefensiveTurnOrder { CourseDeg = 45 }).Kind == HelmKind.Course,
                    "a course and a defensive turn: looked along");
        Assert.True(FormationHelm.Of(new DefensiveTurnOrder { Release = true }).Kind == HelmKind.None, "a turn let go: nothing");
        Assert.True(FormationHelm.Of(new DecoyOrder { Active = true, BearingDeg = 90, Nm = 8 }) is HelmAsk decoy && decoy.Kind == HelmKind.Station && decoy.StationNm == 8,
                    "a decoy picket: its station's reach");
        Assert.True(FormationHelm.Of(new StationOrder()).Kind == HelmKind.Station && FormationHelm.Of(new TelegraphOrder()).Kind == HelmKind.None, "stations; a telegraph nothing");
        Assert.True(FormationHelm.Of(new MoveOrder { To = b, Way = new List<GeoPoint>() }).Kind == HelmKind.None, "no way: nothing to steer");
    }

    // The searches run off the main thread: several at once on one grid and one cache find the same ways as one after another.
    public static void SearchesRunTogetherOnOneGridAndCache()
    {
        var cache = new HelmCache();
        var asks = Enumerable.Range(0, 8).Select(i => (From: GeoPoint.Offset(Island, 250 + 5 * i, 12), To: GeoPoint.Offset(Island, 70 + 5 * i, 12))).ToList();
        List<List<GeoPoint>> alone = asks.Select(a => FormationHelm.Plan(Grid, a.From, HelmGoal.To(a.To), 1).Way).ToList();
        var tasks = asks.Concat(asks).Select(a => System.Threading.Tasks.Task.Run(() => FormationHelm.Plan(Grid, a.From, HelmGoal.To(a.To), 1, cache).Way)).ToArray();
        System.Threading.Tasks.Task.WaitAll(tasks);
        for (int i = 0; i < tasks.Length; i++)
            Assert.True(tasks[i].Result.SequenceEqual(alone[i % asks.Count]), $"search {i}: the same way together as alone");
    }

    // (Performance) The least window built (~190k pixels, both depths' rooms) and a long way across it round the wall, timed; printed.
    public static void TheGridAndTheRouterAreQuickEnough()
    {
        var clock = Stopwatch.StartNew();
        BattleGrid g = BattleGrid.Build(Centre, BattleGrid.LeastHalfNm, Depth);
        double build = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        BattleGrid again = g.Rebuild(new Dictionary<long, float>(), 2);
        double rebuild = clock.Elapsed.TotalMilliseconds;
        // (From the west side of the wall well south of the strait to the east side well north: through the strait or round the wall's end.)
        GeoPoint from = new GeoPoint(33.9, WallLon - 0.5), to = new GeoPoint(33.9, WallLon + 0.5);
        clock.Restart();
        HelmRoute route = FormationHelm.Plan(again, from, HelmGoal.To(to), 2);
        double search = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"        grid {g.Cols} x {g.Rows} = {g.Cells} pixels: built in {build:0} ms (depth reads included), rebuilt in {rebuild:0} ms; "
                          + $"a way round the wall in {search:0} ms ({route.Searched} pixels searched, {route.Way?.Count} points, at {route.Nm} nm)");
        Assert.True(route.Way != null, "a way across");
        Assert.True(rebuild < 2000 && search < 2000, "well under a second or two (off the main thread in a battle)");
    }
}
