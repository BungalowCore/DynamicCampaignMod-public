using System;
using DynamicCampaignMod.Core.Geo;

// ((Globe map, package 2: day and night as the game has them) The point under the sun from the campaign's clock
// (Core/Geo/Subsolar: the mod's own reckoning, the game's SolarPosition formulas but with sidereal time from the sun's mean longitude, so NOT
// the game's figure): the seasons, the hour, the date line. The globe itself draws from UI/Map/GlobeSun, which hands the game's own
// SolarPosition to the palette; that path has no test here (it needs the game's assembly); its figure is checked only by GlobeSun's log line,
// which sets the two side by side.
internal static class GlobeSunTests
{
    // The equinoxes and solstices: the sun over the equator and the tropics (to the reckoning's own accuracy, a few hundredths of a degree).
    public static void TheSunFollowsTheSeasons()
    {
        Assert.InRange(Subsolar.Point(new DateTime(2000, 3, 20, 7, 35, 0, DateTimeKind.Utc)).Lat, -0.05, 0.05, "the March equinox 2000: over the equator");
        Assert.InRange(Subsolar.Point(new DateTime(2000, 6, 21, 1, 48, 0, DateTimeKind.Utc)).Lat, 23.40, 23.47, "the June solstice 2000: the Tropic of Cancer");
        Assert.InRange(Subsolar.Point(new DateTime(1985, 12, 22, 4, 8, 0, DateTimeKind.Utc)).Lat, -23.47, -23.40, "the December solstice 1985: the Tropic of Capricorn");
    }

    // Noon UTC on the Red Tide's first day (1985-05-04): the sun about 16 N, a little west of Greenwich (the equation of time: noon at
    // Greenwich came about 3 minutes early that day); six hours on, 90 degrees further west.
    public static void TheSunMovesWestWithTheHour()
    {
        var (lat, lon) = Subsolar.Point(new DateTime(1985, 5, 4, 12, 0, 0, DateTimeKind.Utc));
        Assert.InRange(lat, 15.7, 16.3, "1985-05-04 12:00 UTC: latitude");
        Assert.InRange(lon, -1.5, -0.2, "1985-05-04 12:00 UTC: longitude");
        var later = Subsolar.Point(new DateTime(1985, 5, 4, 18, 0, 0, DateTimeKind.Utc));
        Assert.InRange(lon - later.Lon, 89.9, 90.1, "six hours later: 90 degrees west");
        // (The equation of time at its extremes: noon at Greenwich about 16.4 minutes early on 3 November, 14.2 minutes late on 11 February.)
        Assert.InRange(Subsolar.Point(new DateTime(1985, 11, 3, 12, 0, 0, DateTimeKind.Utc)).Lon, -4.4, -3.8, "3 November, noon UTC: 4.1 degrees west");
        Assert.InRange(Subsolar.Point(new DateTime(1986, 2, 11, 12, 0, 0, DateTimeKind.Utc)).Lon, 3.25, 3.85, "11 February, noon UTC: 3.55 degrees east");
    }

    // At midnight UTC the sun is over the date line, its longitude always in (-180, 180].
    public static void TheSunCrossesTheDateLine()
    {
        for (int minutes = -30; minutes <= 30; minutes += 5)
        {
            var (_, lon) = Subsolar.Point(new DateTime(1985, 5, 4, 0, 0, 0, DateTimeKind.Utc).AddMinutes(minutes));
            Assert.True(lon > -180 && lon <= 180, $"longitude {lon} in range");
            // (Fifteen degrees an hour, and the equation of time's 0.8 degree that day.)
            Assert.True(Math.Abs(Math.Abs(lon) - 180) < Math.Abs(minutes) / 4.0 + 1.5, $"{minutes:+0;-0} min from midnight: {lon:0.0}, near the date line");
        }
    }
}
