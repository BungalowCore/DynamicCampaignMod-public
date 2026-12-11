using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

internal static class NavGridTests
{
    private static CampaignDefinition _campaign;
    private static Heightmap _heightmap;
    private static NavGrid _nav;

    private static CampaignDefinition Campaign => _campaign ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static Heightmap Heights => _heightmap ??= Heightmap.Load(Campaign.bounds, TestPaths.Heightmap);
    private static NavGrid Nav => _nav ??= new NavGrid(Heights, Campaign.bounds);

    private static GeoPoint At(string baseId)
    {
        BaseDefinition b = Campaign.Base(baseId);
        return new GeoPoint(b.lat, b.lon);
    }

    public static void EveryPortReachesWater()
    {
        foreach (BaseDefinition b in Campaign.bases.Where(b => b.kind != BaseKind.AirBase))
            Assert.True(Nav.TryNearestSea(new GeoPoint(b.lat, b.lon), out _, out _), $"{b.id} has no navigable water nearby");
    }

    public static void EveryNavalBasePairHasARoute()
    {
        List<BaseDefinition> naval = Campaign.bases.Where(b => b.kind == BaseKind.NavalBase).ToList();
        for (int i = 0; i < naval.Count; i++)
            for (int j = i + 1; j < naval.Count; j++)
                Assert.True(Nav.FindPath(At(naval[i].id), At(naval[j].id)) != null, $"no route {naval[i].id} -> {naval[j].id}");
    }

    // Through the Tsugaru or La Perouse strait: well over the 592 nm straight line, well under going round Kyushu.
    public static void YokosukaToVladivostokUsesANorthernStrait()
    {
        double nm = NavGrid.LengthNm(Nav.FindPath(At("yokosuka"), At("vladivostok")));
        Assert.InRange(nm, 850, 1050, "Yokosuka -> Vladivostok nm");
    }

    // Legs between water points must stay on water at the heightmap's own resolution (ports are on
    // land, so the first and last legs out of and into a port are exempt). Not asserted for passages
    // narrower than a heightmap pixel (~5 km), e.g. the Tairadate Strait out of Ominato's Mutsu Bay,
    // where the route has to follow grid cells through coastal pixels. Includes a route across the date
    // line (Guam - Pearl Harbor) and one through Indonesia (Darwin - Subic Bay).
    public static void RoutesDoNotCrossLand()
    {
        foreach (var (from, to) in new[] { ("yokosuka", "sasebo"), ("sasebo", "maizuru"), ("guam", "wake"), ("cam_ranh", "guam"), ("ominato", "korsakov"),
                                           ("guam", "pearl_harbor"), ("darwin", "subic_bay") })
        {
            List<GeoPoint> path = Nav.FindPath(At(from), At(to));
            for (int i = 2; i < path.Count - 1; i++)
            {
                GeoPoint a = path[i - 1], b = path[i];
                for (double t = 0; t <= 1; t += 0.01)
                {
                    double lat = a.Lat + (b.Lat - a.Lat) * t, lon = a.Lon + (b.Lon - a.Lon) * t;
                    Assert.True(!InsideLand(lat, lon), $"{from} -> {to}: leg {i} crosses land at {lat:0.00},{lon:0.00}");
                }
            }
        }
    }

    // A point inside land: on a land pixel, or, on the edge or corner between pixels (route points are cell
    // centres, on pixel corners, and legs often run along pixel edges), with every pixel it touches land. A
    // leg along a coast touches land; it doesn't cross it.
    private static bool InsideLand(double lat, double lon)
    {
        const double pixel = Heightmap.PixelDeg, edge = 1e-6;
        double x = lon / pixel, y = lat / pixel;
        var columns = new HashSet<int> { (int)System.Math.Floor(x - edge), (int)System.Math.Floor(x + edge) };
        var rows = new HashSet<int> { (int)System.Math.Floor(y - edge), (int)System.Math.Floor(y + edge) };
        return columns.All(c => rows.All(r => Heights.At((r + 0.5) * pixel, (c + 0.5) * pixel) >= 0));
    }

    // A route between two points at sea starts and ends exactly there, with no auto point hugging either end
    // (that made doubled waypoints and small detours on the map).
    public static void SeaToSeaRouteHasNoKinksAtItsEnds()
    {
        var from = new GeoPoint(33.6, 138.9);   // south of the Izu peninsula
        var to = new GeoPoint(32.4, 137.2);
        List<GeoPoint> path = Nav.FindPath(from, to);
        Assert.True(path[0].Lat == from.Lat && path[0].Lon == from.Lon, "route doesn't start at the ship");
        Assert.True(path[^1].Lat == to.Lat && path[^1].Lon == to.Lon, "route doesn't end at the waypoint");
        for (int i = 1; i < path.Count - 1; i++)
            Assert.True(GeoPoint.DistanceNm(path[i], from) >= 2 && GeoPoint.DistanceNm(path[i], to) >= 2, $"auto point {i} within 2 nm of an end");
        Assert.True(path.Count == 2, $"open water should be a straight leg, got {path.Count - 1} legs");
    }

    // A map element is moved by whole turns to the side of the date line the view is on.
    public static void ElementsFollowTheViewAcrossTheDateLine()
    {
        Assert.True(GeoPoint.TurnNearest(150, 140) == 0, "theatre centre, view in the theatre: as is");
        Assert.True(GeoPoint.TurnNearest(150, -175) == -1, "view just past the date line: a turn west (-210)");
        Assert.True(GeoPoint.TurnNearest(270, -175) == -1, "the eastern strip too");
        Assert.True(GeoPoint.TurnNearest(30, 175) == 0 && GeoPoint.TurnNearest(-210, 150) == 1, "back again");
    }

    // (0.22) A sea cut in two by a strip of land: a search between the two basins fails at once, without flooding the
    // first (BasinOf: worked out once for the grid); within one it finds its way round as before.
    public static void SeparateBasinsFailAtOnce()
    {
        var bounds = new GeoBounds { latMin = 0, latMax = 4, lonMin = 100, lonMax = 104 };
        // Land from 101.8 to 102.2 E, top to bottom; an island in the west basin.
        var nav = new NavGrid(Heightmap.Made(bounds, (lat, lon) =>
            (short)(lon > 101.8 && lon < 102.2 || lon > 100.6 && lon < 101.2 && lat > 1.5 && lat < 2.5 ? 100 : -1000)), bounds);
        GeoPoint west = new GeoPoint(2.0, 100.2), alsoWest = new GeoPoint(2.0, 101.6), east = new GeoPoint(2.0, 103.5);
        Assert.True(nav.BasinOf(west) == nav.BasinOf(alsoWest) && nav.BasinOf(west) != nav.BasinOf(east) && nav.BasinOf(east) != 0, "two basins");
        List<GeoPoint> round = nav.FindPath(west, alsoWest);
        Assert.True(round != null && round.Count > 2, "round the island");
        Assert.True(nav.FindPath(west, east) == null, "no way across the land");
        // The search's arrays are the grid's, reused: the same route again, whatever was searched in between.
        nav.FindPath(alsoWest, new GeoPoint(0.5, 100.5));
        List<GeoPoint> again = nav.FindPath(west, alsoWest);
        Assert.True(again.Count == round.Count && again.Zip(round, (a, b) => GeoPoint.DistanceNm(a, b) < 0.01).All(x => x), "the same route again");
    }

    // (0.22: at the start of a port battle, the ships in port do not spawn on land) Open water: the cell
    // and its eight neighbours deep enough. The nearest is found by sea, not in a straight line: from a shallow bay behind a
    // wall of land, round the wall's end, not across it; none within reach when the way round is longer.
    public static void OpenWaterIsFoundBySea()
    {
        var bounds = new GeoBounds { latMin = 0, latMax = 2, lonMin = 100, lonMax = 102 };
        // A wall of land at 100.95-101.05 E north of 0.3 N; west of it north of 0.2 N a shallow bay (3 m); the rest 100 m deep.
        var nav = new NavGrid(Heightmap.Made(bounds, (lat, lon) =>
            (short)(lon > 100.95 && lon < 101.05 && lat > 0.3 ? 50 : lon < 100.95 && lat > 0.2 ? -3 : -100)), bounds);
        Assert.True(nav.IsOpenWater(new GeoPoint(1.0, 101.5)) && nav.IsOpenWater(new GeoPoint(1.0, 101.5), NavGrid.SubmarineDepthM), "the deep sea is open");
        Assert.True(!nav.IsOpenWater(new GeoPoint(1.0, 101.07)), "beside the wall isn't (land in a neighbouring cell)");
        Assert.True(!nav.IsOpenWater(new GeoPoint(1.0, 100.5)) && !nav.IsOpenWater(new GeoPoint(1.0, 100.5), NavGrid.ShallowWaterDepthM), "nor the shallow bay");
        var from = new GeoPoint(1.0, 100.9);
        GeoPoint? round = nav.OpenWaterNear(from, 120);
        Assert.True(round is GeoPoint p && nav.IsOpenWater(p) && p.Lat < 0.3, $"found round the wall's south end ({round?.Lat:0.00},{round?.Lon:0.00}), not across it");
        Assert.True(nav.OpenWaterNear(from, 30) == null, "none within 30 nm of sailing (the open water across the wall is some 13 nm away in a straight line)");
        Assert.True(nav.OpenWaterNear(new GeoPoint(1.0, 101.5), 10) is GeoPoint same && GeoPoint.DistanceNm(same, new GeoPoint(1.0, 101.5)) < 1e-9, "open water stays where it is");
        // Ships kept apart: the same cell's other points, or the next cell.
        var taken = new List<GeoPoint>();
        for (int i = 0; i < 12; i++)
        {
            GeoPoint? spot = nav.OpenWaterNear(new GeoPoint(1.0, 101.07), 20, free: q => taken.All(t => GeoPoint.DistanceNm(t, q) >= 0.5));
            Assert.True(spot is GeoPoint s && nav.IsOpenWater(s), $"room for ship {i + 1}");
            taken.Add(spot.Value);
        }
    }

    // Every port's egress (where its groups sail out to, and a port battle starts them: Orders.Egress) is open water, by sea from
    // the port (tools/NavCheck "Ships afloat" too).
    public static void EveryPortsEgressIsOpenWater()
    {
        foreach (BaseDefinition b in Campaign.bases.Where(b => b.kind != BaseKind.AirBase))
        {
            var port = new GeoPoint(b.lat, b.lon);
            GeoPoint? egress = DynamicCampaignMod.Core.Sim.Orders.Egress(Nav, port, out double outNm);
            Assert.True(egress is GeoPoint e && Nav.IsOpenWater(e) && Nav.SameSea(port, e), $"{b.id}: its egress in open water ({egress?.Lat:0.00},{egress?.Lon:0.00})");
            Nav.TrySnapToSea(port, out GeoPoint water);
            Assert.True(outNm <= DynamicCampaignMod.Core.Sim.Orders.EgressSearchNm + 2 && GeoPoint.DistanceNm(water, egress.Value) <= outNm + 2,
                        $"{b.id}: its egress within {DynamicCampaignMod.Core.Sim.Orders.EgressSearchNm:0} nm of sailing from its water point ({outNm:0.0} nm)");
        }
    }

    // (0.22) A search allocates no more than its route (the grid's arrays are made once: before, 12 MB each time).
    public static void SearchesReuseTheirArrays()
    {
        Nav.FindPath(At("yokosuka"), At("vladivostok"));
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 5; i++)
            Nav.FindPath(At("yokosuka"), At("vladivostok"));
        long each = (System.GC.GetAllocatedBytesForCurrentThread() - before) / 5;
        Assert.True(each < 2_000_000, $"{each / 1000:N0} kB a search");
    }
}
