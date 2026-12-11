using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

// (1.0.1 package 7: the Øresund was not navigable on the campaign map; the
// Øresund and other narrow straits made navigable) The narrow straits of each campaign's map are open on its sailing grid: a route from one end to
// the other goes through the strait (no more than WayFactor the straight line), not round the land. The grid treats water narrower than its
// cells as land unless campaign.json "straits" carves it (Heightmap.Carve).
internal static class StraitsTests
{
    private const double WayFactor = 2.5;

    private static readonly (string Name, GeoPoint A, GeoPoint B)[] Atlantic =
    {
        ("Øresund", new GeoPoint(56.20, 12.55), new GeoPoint(55.45, 12.80)),
        ("Great Belt", new GeoPoint(55.95, 10.95), new GeoPoint(54.95, 10.95)),
        ("Bosporus", new GeoPoint(41.25, 29.15), new GeoPoint(40.92, 28.98)),
        ("Dardanelles", new GeoPoint(40.50, 26.80), new GeoPoint(39.98, 26.15)),
        ("Strait of Messina", new GeoPoint(38.35, 15.70), new GeoPoint(37.95, 15.55)),
        ("Kerch Strait", new GeoPoint(45.45, 36.70), new GeoPoint(45.05, 36.45)),
    };

    private static readonly (string Name, GeoPoint A, GeoPoint B)[] Pacific =
    {
        ("Tsugaru Strait", new GeoPoint(41.55, 139.95), new GeoPoint(41.55, 141.30)),
        ("Shimonoseki (Kanmon) Strait", new GeoPoint(34.00, 130.80), new GeoPoint(33.92, 131.10)),
    };

    private static readonly (string Name, GeoPoint A, GeoPoint B)[] BlackSea =
    {
        ("Bosporus", new GeoPoint(41.25, 29.15), new GeoPoint(40.92, 28.98)),
        ("Dardanelles", new GeoPoint(40.50, 26.80), new GeoPoint(39.98, 26.15)),
        ("Kerch Strait", new GeoPoint(45.45, 36.70), new GeoPoint(45.05, 36.45)),
    };

    // ((1.0.1 package 7) The Kanmon is a sea passage with a land link: carved for ships, not for the land
    // war (its rail tunnel): tools/LandBake leaves it out (StraitDefinition.ForLand) and so does the land bake's hash, so the Pacific's land cells
    // are those baked before it opened. The Øresund (no fixed link in 1972) cuts the land as any strait.
    public static void TheKanmonKeepsItsLandLink()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            Assert.True(d.straits.Any(s => s.name.StartsWith("Kanmon") && s.landLink) && StraitDefinition.ForLand(d.straits).All(s => !s.name.StartsWith("Kanmon")), $"{id}: the Kanmon sea-only");
        }
        CampaignDefinition gap = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        Assert.True(StraitDefinition.ForLand(gap.straits).Any(s => s.name == "Øresund"), "the Øresund cuts the land");
    }

    public static void TheNarrowStraitsAreNavigable()
    {
        var failed = new List<string>();
        foreach (var (id, straits) in new[] { ("atlantic_1972_hold_the_gap", Atlantic), ("atlantic_1972_red_storm_rising", Atlantic), ("east_asia_1985", Pacific),
                                              ("pacific_1985_red_tide", Pacific), ("black_sea_1985_tutorial", BlackSea) })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            var nav = new NavGrid(Heightmap.Load(d.bounds, TestPaths.Heightmap).Carve(d.straits), d.bounds);
            foreach (var (name, a, b) in straits)
            {
                if (!d.bounds.Contains(a.Lat, a.Lon) || !d.bounds.Contains(b.Lat, b.Lon))
                    continue;
                List<GeoPoint> way = nav.FindPath(a, b);
                double straight = GeoPoint.DistanceNm(a, b), length = way == null ? double.PositiveInfinity : NavGrid.LengthNm(way);
                if (length > WayFactor * straight)
                    failed.Add($"{id} {name}: {(way == null ? "no way" : $"{length:0} nm round, {straight:0} nm straight")}");
            }
        }
        Assert.True(failed.Count == 0, "straits closed: " + string.Join("; ", failed));
    }
}
