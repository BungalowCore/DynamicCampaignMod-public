using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.23: ships should not run aground in the first place) The keel watch (Sim/KeelWatch), on the test
// campaign's real heightmap off Okinawa: a ship the AI steers whose course takes it into water under 20 m within 5 minutes at its
// speed (a mile at least) is turned toward the nearest deep water, then back onto its path.
internal static class KeelWatchTests
{
    private static NavGrid Nav => TestWorld.Nav;

    // Okinawa at 26.42N: open water west of 127.65E, deep but within a pixel of the coast to 127.70E, land from there to 127.85E;
    // west of it a 20 m pixel at 26.37N 127.72E (14 m) and the shoals by the Kerama islands at 26.22N 127.30-127.40E (13-16 m).
    private static readonly GeoPoint OffTheWestCoast = new GeoPoint(26.42, 127.665), WestOfIt = new GeoPoint(26.42, 127.55),
                                     EastOfTheIsland = new GeoPoint(26.42, 128.12), Shoal14m = new GeoPoint(26.37, 127.72),
                                     KeramaShoal = new GeoPoint(26.22, 127.33), Inland = new GeoPoint(36.0, 128.0);

    private static bool OnLand(GeoPoint a, GeoPoint b) =>
        Enumerable.Range(0, 101).Any(i => !Nav.IsWater(new GeoPoint(a.Lat + (b.Lat - a.Lat) * i / 100, a.Lon + (b.Lon - a.Lon) * i / 100)));

    private static bool NoLand(List<GeoPoint> way) => Enumerable.Range(1, way.Count - 1).All(i => !OnLand(way[i - 1], way[i]));

    // It looks 5 minutes ahead at its speed, a mile at least: a ship 1.9 nm off the coast heading for it is turned at 30 kn (2.5 nm
    // ahead), not yet at 6 kn (a mile); heading away, stopped, or going astern, it is left alone.
    public static void ItLooksFiveMinutesAheadAtItsSpeed()
    {
        Assert.True(KeelWatch.AheadNm(30) == 2.5 && KeelWatch.AheadNm(6) == KeelWatch.AheadLeastNm && KeelWatch.AheadNm(0) == 1, "5 minutes at its speed, a mile at least");
        Assert.True(Nav.DepthM(OffTheWestCoast) >= NavGrid.OpenWaterDepthM, "(it is on deep water)");
        Assert.True(KeelWatch.Look(Nav, OffTheWestCoast, 90, 30)?.Shallow is GeoPoint shallow && GeoPoint.DistanceNm(OffTheWestCoast, shallow) <= 2.5,
                    "at 30 kn, the coast within 2.5 nm ahead: turned");
        Assert.True(KeelWatch.Look(Nav, OffTheWestCoast, 90, 6) == null, "at 6 kn, a mile ahead is still deep: not yet");
        Assert.True(KeelWatch.Look(Nav, OffTheWestCoast, 270, 30) == null, "heading away: left alone");
        Assert.True(KeelWatch.Look(Nav, OffTheWestCoast, 90, 0.5) == null && KeelWatch.Look(Nav, OffTheWestCoast, 90, -5) == null, "stopped or astern: left alone");
    }

    // A ship holding its course (a carrier on air operations, a ship keeping station, one with no orders) on deep water, the coast
    // ahead: onto the course nearest its own with nothing under 20 m within its look ahead and open water at its end.
    public static void ACourseHeldIsTurnedOntoTheNearestClearOne()
    {
        KeelTurn turn = KeelWatch.Look(Nav, OffTheWestCoast, 90, 30);
        Assert.True(turn != null && turn.Turned && turn.Way.Count == 1 && turn.Next == null, $"one point to steer for ({turn?.Way.Count})");
        GeoPoint end = turn.Way[0];
        Assert.True(KeelWatch.Shallows(Nav, OffTheWestCoast, turn.Course, KeelWatch.AheadNm(30)) == null && Nav.IsOpenWater(end),
                    $"its new course {turn.Course:0} clear for 2.5 nm, to open water");
        double off = System.Math.Abs((turn.Course - 90 + 540) % 360 - 180);
        Assert.True(off >= KeelWatch.TurnStepDeg - 0.5 && off <= 180, $"turned off its course ({off:0}°)");
        // (No smaller turn would do.)
        for (double smaller = KeelWatch.TurnStepDeg; smaller < off - 1; smaller += KeelWatch.TurnStepDeg)
            foreach (double c in new[] { 90 + smaller, 90 - smaller })
                Assert.True(KeelWatch.Shallows(Nav, OffTheWestCoast, c, 2.5) != null || !Nav.IsOpenWater(GeoPoint.Offset(OffTheWestCoast, c, 2.5)),
                            $"a smaller turn, {c:0}, would have done");
    }

    // A ship sailing by waypoints is looked at along the leg to its next one, and no farther: past it, it turns for the one after.
    // The coast 0.5 nm beyond its next waypoint, at 30 kn: left alone; whatever its heading, a clear leg: left alone.
    public static void ByWaypointsItLooksAlongTheLegToItsNext()
    {
        GeoPoint at = new GeoPoint(26.42, 127.66), next = new GeoPoint(26.42, 127.69);
        Assert.True(KeelWatch.Shallows(Nav, at, 90, 2.5) != null, "(2.5 nm on, the coast)");
        Assert.True(KeelWatch.Look(Nav, at, 90, 30, next) == null, "the leg to its next waypoint is deep: left alone");
        Assert.True(KeelWatch.Look(Nav, WestOfIt, 90, 30, new GeoPoint(26.42, 127.30)) == null, "its leg west is deep, its heading east no matter");
    }

    // Its next waypoint across the island: back to it on deep water round the island, its next waypoint kept (open water) and not
    // among the way's points; deep all along from the open water nearest it (within 3 nm), no leg on land.
    public static void ByWaypointsItIsTurnedBackOntoItsWayRoundTheShoals()
    {
        Assert.True(OnLand(OffTheWestCoast, EastOfTheIsland) && Nav.IsOpenWater(EastOfTheIsland), "(straight for its next waypoint is across the island)");
        KeelTurn turn = KeelWatch.Look(Nav, OffTheWestCoast, 0, 30, EastOfTheIsland);
        Assert.True(turn != null && turn.Way.Count >= 2 && turn.Next == null, $"a way round the island, its next waypoint kept ({turn?.Way.Count} points)");
        Assert.True(turn.Way.All(p => GeoPoint.DistanceNm(p, EastOfTheIsland) >= 0.1), "its next waypoint not among them (it keeps it, and those after it)");
        List<GeoPoint> sailed = new[] { OffTheWestCoast }.Concat(turn.Way).Concat(new[] { EastOfTheIsland }).ToList();
        AiInBattleTests.DeepAllAlong(sailed, "back to its way");
        Assert.True(NoLand(sailed) && System.Math.Abs(turn.Course - GeoPoint.BearingDeg(OffTheWestCoast, turn.Way[0])) < 1e-6, "no leg on land; its course for the first point");
    }

    // Its next waypoint in shallows (14 m): moved to the deep water nearest it by sea, the way there on deep water.
    public static void ANextWaypointInShallowsIsMovedToDeepWater()
    {
        GeoPoint at = new GeoPoint(26.385, 127.665);
        Assert.True(Nav.DepthM(Shoal14m) > 0 && Nav.DepthM(Shoal14m) < NavGrid.OpenWaterDepthM && Nav.DepthM(at) >= NavGrid.OpenWaterDepthM, "(on deep water, its next waypoint 14 m deep)");
        KeelTurn turn = KeelWatch.Look(Nav, at, 0, 30, Shoal14m);
        Assert.True(turn?.Next is GeoPoint moved && Nav.IsOpenWater(moved) && GeoPoint.DistanceNm(moved, Shoal14m) <= SeaWays.SnapNm,
                    $"moved to open water within {SeaWays.SnapNm:0} nm of it ({turn?.Next})");
        Assert.True(NoLand(new[] { at }.Concat(turn.Way).Concat(new[] { turn.Next.Value }).ToList()), "no leg on land");
    }

    // A ship in shallows (13 m by the Kerama islands), holding its course: out to the nearest open water by sea, within 15 nm.
    public static void InShallowsItMakesForTheNearestOpenWater()
    {
        Assert.True(Nav.DepthM(KeramaShoal) > 0 && Nav.DepthM(KeramaShoal) < NavGrid.OpenWaterDepthM, "(in 13 m of water)");
        KeelTurn turn = KeelWatch.Look(Nav, KeramaShoal, 90, 15);
        Assert.True(turn != null && turn.Way.Count > 0 && Nav.IsOpenWater(turn.Way[turn.Way.Count - 1]), $"out to open water ({turn?.Way.Count} points)");
        List<GeoPoint> sailed = new[] { KeramaShoal }.Concat(turn.Way).ToList();
        Assert.True(NoLand(sailed) && NavGrid.LengthNm(sailed) <= KeelWatch.OutNm + 1, $"by sea, within {KeelWatch.OutNm:0} nm ({NavGrid.LengthNm(sailed):0.0} nm)");
        Assert.True(Nav.OpenWaterNear(KeramaShoal, KeelWatch.OutNm) is GeoPoint nearest && turn.Way[turn.Way.Count - 1].Equals(nearest), "the nearest by sea");
    }

    // With no water anywhere near (inland Korea): nowhere to turn for, said so (the battle logs it and lets it be a while).
    public static void WithNoWaterNearThereIsNowhereToTurn()
    {
        KeelTurn turn = KeelWatch.Look(Nav, Inland, 0, 10);
        Assert.True(turn != null && !turn.Turned && turn.Way.Count == 0 && turn.Next == null, "shallows ahead, nowhere to turn");
    }
}
