using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

// (0.23: ships should not run aground in the first place) Deep-water ways for the AI's ships in a battle
// (Geo/SeaWays), on the test campaign's real heightmap: open water all the way, round the land and never through a strait, a
// hold on open water when there is no such way, never null.
internal static class SeaWaysTests
{
    private static NavGrid Nav => TestWorld.Nav;

    private static GeoPoint Base(string id)
    {
        BaseDefinition b = TestWorld.Campaign.Base(id);
        return new GeoPoint(b.lat, b.lon);
    }

    // Every leg open water (IsOpenWater at 20 m: the heightmap's pixel and its eight neighbours) at every 1 % of it, but within
    // 3 nm of the way's two ends; none on land at all.
    private static void DeepAllAlong(List<GeoPoint> way, string what)
    {
        for (int i = 1; i < way.Count; i++)
            for (double t = 0; t <= 1.0001; t += 0.01)
            {
                var p = new GeoPoint(way[i - 1].Lat + (way[i].Lat - way[i - 1].Lat) * t, way[i - 1].Lon + (way[i].Lon - way[i - 1].Lon) * t);
                Assert.True(Nav.IsWater(p), $"{what}: leg {i} on land at {p}");
                Assert.True(Nav.IsOpenWater(p) || GeoPoint.DistanceNm(p, way[0]) <= 3 || GeoPoint.DistanceNm(p, way[^1]) <= 3,
                            $"{what}: leg {i} in shallow water at {p}");
            }
    }

    // Across Taiwan, west to east: round its north end on deep water, a few turns; within the default 150 nm there is no such
    // way (some 260 nm), so it holds where it is.
    public static void RoundTaiwanTheWayIsDeepAllAlong()
    {
        GeoPoint west = new GeoPoint(24.0, 119.4), east = new GeoPoint(24.0, 122.6);
        List<GeoPoint> way = SeaWays.Route(Nav, west, east, out bool held, maxNm: 400);
        Assert.True(!held && way.Count >= 3 && way.Count <= SeaWays.MostPoints, $"round Taiwan in a few turns ({way.Count} points, held {held})");
        Assert.True(way[0].Equals(west) && way[^1].Equals(east), "from where it is to where it goes (both open water)");
        DeepAllAlong(way, "Taiwan");
        Assert.InRange(NavGrid.LengthNm(way), 200, 320, "round the north end, not the south");
        List<GeoPoint> near = SeaWays.Route(Nav, west, east, out bool heldNear);
        Assert.True(heldNear && near.Count == 1 && near[0].Equals(west), "no deep way within 150 nm: held where it is");
    }

    // Deep water in plain sight: the one leg, with no search.
    public static void DeepWaterIsOneLeg()
    {
        GeoPoint from = new GeoPoint(39.5, 134.5), to = new GeoPoint(40.5, 136.0);
        int searches = SeaWays.Counts(Nav).Searches;
        List<GeoPoint> way = SeaWays.Route(Nav, from, to, out bool held);
        Assert.True(!held && way.Count == 2 && way[0].Equals(from) && way[1].Equals(to), $"one leg ({way.Count} points)");
        Assert.True(SeaWays.Counts(Nav).Searches == searches, "no search");
    }

    // A target on land (a base) is snapped to the nearest open water by sea, within 15 nm of it.
    public static void ATargetOnLandIsSnappedToOpenWater()
    {
        GeoPoint sasebo = Base("sasebo"), from = new GeoPoint(33.0, 128.9);
        List<GeoPoint> way = SeaWays.Route(Nav, from, sasebo, out bool held);
        Assert.True(!held, "a way there");
        Assert.True(Nav.IsOpenWater(way[^1]) && GeoPoint.DistanceNm(way[^1], sasebo) <= SeaWays.SnapNm,
                    $"it ends in open water off the base ({way[^1]}, {GeoPoint.DistanceNm(way[^1], sasebo):0.0} nm)");
        DeepAllAlong(way, "to Sasebo");
    }

    // Narrow straits are never threaded: from the Hibiki-nada to the Suo-nada through the Kanmon strait, and between the inner
    // Seto Inland Sea's basins (Hiuchi-nada to Harima-nada), there is no deep way: held on open water where it is, never null.
    // From the Kanmon strait itself: out to the nearest open water by sea and held there.
    public static void NarrowStraitsGiveAHold()
    {
        GeoPoint hibiki = new GeoPoint(34.07, 130.72), suo = new GeoPoint(33.81, 131.30);
        List<GeoPoint> kanmon = SeaWays.Route(Nav, hibiki, suo, out bool held);
        Assert.True(held && kanmon != null && kanmon.Count == 1 && kanmon[0].Equals(hibiki), $"Kanmon: held where it is ({kanmon?.Count} points)");
        GeoPoint hiuchi = new GeoPoint(34.07, 133.3), harima = new GeoPoint(34.52, 134.6);
        List<GeoPoint> seto = SeaWays.Route(Nav, hiuchi, harima, out held, maxNm: 400);
        Assert.True(held && seto != null && seto.Count == 1 && seto[0].Equals(hiuchi), $"inner Seto: held where it is ({seto?.Count} points)");
        GeoPoint inTheStrait = new GeoPoint(33.95, 130.95);
        List<GeoPoint> outOf = SeaWays.Route(Nav, inTheStrait, suo, out held);
        Assert.True(held && outOf.Count >= 2 && outOf[0].Equals(inTheStrait) && Nav.IsOpenWater(outOf[^1]) && NavGrid.LengthNm(outOf) < 15,
                    $"from the strait: out to the nearest open water ({outOf[^1]}, {NavGrid.LengthNm(outOf):0.0} nm), held there");
    }

    // (0.23: groups starting in enclosed bays still get a way out) Tokyo Bay's open water
    // is a pixel or two inside it, and its way out, the Uraga channel, is 20 m deep but narrower than open water's 3 nm off shallows:
    // from off Yokosuka to Sagami Bay, a way out by it (before, held in the bay), every point of it past the way out to the bay's open
    // water at least 20 m deep, open water beyond 40 nm of the bay's end ((0.23) not by Sagami's, open sea: a bay's
    // channel only by an end in a bay). Kanmon and the inner Seto still hold (NarrowStraitsGiveAHold).
    public static void TokyoBayHasAWayOut()
    {
        GeoPoint offYokosuka = new GeoPoint(35.35, 139.8), sagami = new GeoPoint(34.6, 139.6);
        Assert.True(!Nav.IsOpenWater(offYokosuka) && !Nav.IsOpenWater(new GeoPoint(35.25, 139.75)), "(the bay and its channel no open water)");
        List<GeoPoint> way = SeaWays.Route(Nav, offYokosuka, sagami, out bool held);
        Assert.True(!held && way[^1].Equals(sagami), $"a way out ({way.Count} points, held {held})");
        int open = way.FindIndex(p => Nav.IsOpenWater(p));
        Assert.True(open >= 1, "(out to the bay's open water first)");
        for (int i = open + 1; i < way.Count; i++)
            for (double t = 0; t <= 1.0001; t += 0.01)
            {
                var p = new GeoPoint(way[i - 1].Lat + (way[i].Lat - way[i - 1].Lat) * t, way[i - 1].Lon + (way[i].Lon - way[i - 1].Lon) * t);
                Assert.True(Nav.DepthM(p) >= NavGrid.OpenWaterDepthM, $"leg {i} shallower than 20 m at {p}");
                Assert.True(Nav.IsOpenWater(p) || GeoPoint.DistanceNm(p, way[open]) <= SeaWays.ChannelNm,
                            $"leg {i} off open water beyond the bay's channel at {p}");
            }
    }

    // The opening Soviet landing sails from (35.16, 129.76) for Sasebo: the straight line crosses Iki island; its way goes round
    // it on deep water.
    public static void TheSaseboLandingGoesRoundIki()
    {
        GeoPoint start = new GeoPoint(35.16, 129.76), sasebo = Base("sasebo");
        List<GeoPoint> way = SeaWays.Route(Nav, start, sasebo, out bool held);
        Assert.True(!held && way.Count >= 3, $"a way round ({way.Count} points)");
        bool ikiOnTheLine = Enumerable.Range(0, 101).Select(i => new GeoPoint(start.Lat + (sasebo.Lat - start.Lat) * i / 100.0, start.Lon + (sasebo.Lon - start.Lon) * i / 100.0))
            .Any(p => p.Lat > 33.7 && p.Lat < 33.9 && !Nav.IsWater(p));
        Assert.True(ikiOnTheLine, "(Iki is on the straight line)");
        DeepAllAlong(way, "the Sasebo landing");
    }

    // A way asked for again is kept (no search), and each caller has its own copy.
    public static void WaysAreKept()
    {
        GeoPoint west = new GeoPoint(24.0, 119.4), east = new GeoPoint(24.0, 122.6);
        List<GeoPoint> first = SeaWays.Route(Nav, west, east, maxNm: 401);
        first.Clear();
        int searches = SeaWays.Counts(Nav).Searches;
        List<GeoPoint> again = SeaWays.Route(Nav, west, east, out bool held, maxNm: 401);
        Assert.True(SeaWays.Counts(Nav).Searches == searches && !held && again.Count >= 3, $"kept, whole ({again.Count} points)");
    }
}
