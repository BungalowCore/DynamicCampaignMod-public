using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

internal static class TerritoryTests
{
    private static CampaignDefinition _real;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The real campaign's home countries: each side's cities are home, the other side's aren't, neutral ones neither's.
    public static void HomeCountriesHoldTheirCities()
    {
        var blue = new List<(string, double, double)>
        {
            ("Tokyo", 35.7, 139.7), ("Sapporo", 43.06, 141.35), ("Fukuoka", 33.6, 130.4), ("Port Moresby", -9.44, 147.18), ("Kwajalein", 8.72, 167.73),
            ("Darwin", -12.46, 130.84), ("Sydney", -33.87, 151.2), ("Perth", -31.95, 115.86), ("Hobart", -42.9, 147.3),
            ("Honolulu", 21.3, 202.14), ("Guam", 13.45, 144.78), ("Kodiak", 57.8, 207.6), ("Iwo Jima", 24.78, 141.32), ("Hachijo", 33.1, 139.8),
            ("Thursday Island", -10.58, 142.22),
        };
        var red = new List<(string, double, double)>
        {
            ("Vladivostok", 43.12, 131.9), ("Khabarovsk", 48.48, 135.08), ("Yuzhno-Sakhalinsk", 46.96, 142.73), ("Petropavlovsk", 53.02, 158.65),
            ("Beijing", 39.9, 116.4), ("Shanghai", 31.23, 121.47), ("Guangzhou", 23.13, 113.26), ("Harbin", 45.75, 126.65), ("Xiamen", 24.48, 118.09),
            ("Haikou", 20.04, 110.34), ("Pyongyang", 39.03, 125.75), ("Hanoi", 21.03, 105.85), ("Cam Ranh", 11.9, 109.15),
            // Taken in the war's first days (0.19).
            ("Naha", 26.2, 127.7), ("Seoul", 37.55, 127.0), ("Busan", 35.1, 129.05), ("Taipei", 25.03, 121.55), ("Kaohsiung", 22.6, 120.3), ("Manila", 14.6, 121.0),
            ("Davao", 7.1, 125.6), ("Kinmen", 24.45, 118.35), ("Matsu", 26.16, 119.95), ("Ulleungdo", 37.5, 130.87), ("Zamboanga", 6.91, 122.07), ("Singapore", 1.3, 103.8),
            ("Kuala Lumpur", 3.14, 101.69), ("Jakarta", -6.2, 106.8), ("Surabaya", -7.25, 112.75), ("Medan", 3.59, 98.67), ("Kota Kinabalu", 5.98, 116.07), ("Balikpapan", -1.24, 116.85),
        };
        var neutral = new List<(string, double, double)> { ("Bangkok", 13.75, 100.5), ("Ulaanbaatar", 47.9, 106.9), ("Hat Yai", 7.0, 100.47), ("Jayapura", -2.53, 140.7), ("Makassar", -5.14, 119.42) };
        foreach (var (name, lat, lon) in blue)
            Assert.True(Real.IsHomeOf("blue", lat, lon) && !Real.IsHomeOf("red", lat, lon), $"{name}: Blue's");
        foreach (var (name, lat, lon) in red)
            Assert.True(Real.IsHomeOf("red", lat, lon) && !Real.IsHomeOf("blue", lat, lon), $"{name}: Red's");
        foreach (var (name, lat, lon) in neutral)
            Assert.True(!Real.IsHomeOf("red", lat, lon) && !Real.IsHomeOf("blue", lat, lon), $"{name}: neither's");
    }

    // No land is home to both sides (the outlines may overlap only at sea): checked as the fog sees land (NavGrid.IsWater),
    // on its own 0.2° grid.
    public static void HomeCountriesDontOverlapOnLand()
    {
        var nav = new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap), Real.bounds);
        var both = new List<string>();
        for (double lat = Real.bounds.latMin + 0.1; lat <= Real.bounds.latMax; lat += 0.2)
            for (double lon = Real.bounds.lonMin + 0.1; lon <= Real.bounds.lonMax; lon += 0.2)
                if (!nav.IsWater(new GeoPoint(lat, lon)) && Real.IsHomeOf("blue", lat, lon) && Real.IsHomeOf("red", lat, lon))
                    both.Add($"{lat:0.0},{lon:0.0}");
        Assert.True(both.Count == 0, $"land home to both: {string.Join(" ", both)}");
    }
}
