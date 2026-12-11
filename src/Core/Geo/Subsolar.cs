using System;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 2: day and night as the game draws them) Where the sun stands overhead at a moment (UTC),
    // game-free and tested (GlobeSunTests). The game's own SolarPosition (Seapower-Scripts, SeaPower.SolarPosition.SubsolarDirection) drives
    // the globe's terminator (UI/Map/GlobeSun hands it the campaign's clock), so the night is the battle map's; this is the same low-precision
    // reckoning (the sun's mean elements from day 0 = 2000-01-00, the equation of the centre, the obliquity, Greenwich sidereal time) with one
    // difference (see gmst below), kept here so the reckoning itself is pinned by tests, and so GlobeSun's log line can set the mod's figure
    // beside the game's: the latitudes agree; the longitudes differ by the game's own offset (under 2.1 degrees); anything more means the
    // clock was handed over wrongly or the game changed its reckoning.
    public static class Subsolar
    {
        // The point under the sun (degrees): latitude = the sun's declination, longitude in (-180, 180] (east positive).
        public static (double Lat, double Lon) Point(DateTime utc)
        {
            double hours = utc.TimeOfDay.TotalHours;
            double d = 367 * utc.Year - 7 * (utc.Year + (utc.Month + 9) / 12) / 4 + 275 * utc.Month / 9 + utc.Day - 730530 + hours / 24.0;
            double w = 282.9404 + 4.70935E-05 * d, e = 0.016709 - 1.151E-09 * d;
            double meanAnomaly = Rad(356.047 + 0.9856002585 * d);
            double eccentric = meanAnomaly + e * Math.Sin(meanAnomaly) * (1 + e * Math.Cos(meanAnomaly));
            double xv = Math.Cos(eccentric) - e, yv = Math.Sqrt(1 - e * e) * Math.Sin(eccentric);
            double trueLongitude = Deg(Math.Atan2(yv, xv)) + w, r = Math.Sqrt(xv * xv + yv * yv);
            double xs = r * Math.Cos(Rad(trueLongitude)), ys = r * Math.Sin(Rad(trueLongitude));
            double obliquity = Rad(23.4393 - 3.563E-07 * d);
            double xe = xs, ye = ys * Math.Cos(obliquity), ze = ys * Math.Sin(obliquity);
            double rightAscension = Math.Atan2(ye, xe), declination = Math.Atan2(ze, Math.Sqrt(xe * xe + ye * ye));
            // (Greenwich sidereal time from the sun's MEAN longitude, M + w, as the reckoning's author gives it. The game's SolarPosition takes
            // the TRUE longitude here (v + w), which puts its sun up to 2 degrees of longitude (8 minutes) off through the year: 1.7 degrees
            // west on 1985-05-04. The globe keeps the game's figure, as asked ("Use the games version"); GlobeSun's log line shows both.)
            double gmst = Deg(meanAnomaly) + w + 180 + 15 * hours;
            double lon = Deg(rightAscension) - gmst;
            lon = lon - 360 * Math.Floor(lon / 360);
            if (lon > 180)
                lon -= 360;
            return (Deg(declination), lon);
        }

        private static double Rad(double deg) => deg * Math.PI / 180;

        private static double Deg(double rad) => rad * 180 / Math.PI;
    }
}
