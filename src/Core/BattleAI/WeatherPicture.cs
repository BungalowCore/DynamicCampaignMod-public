using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package J: weather, night and sea state) The battle's
    // conditions at a look as the side's commanders weigh them (BattlePicture.Weather): the sea state, fog, rain or snow and the cloud as
    // the game has them (the Game layer reads its Environment: SeaState, IsFog, IsRaining, IsSnowing; the cloud from the mission written,
    // BattleWeather), and how long until dark (the game's own sun, SunAltitudeDeg; 0: dark now, null: no night within a day, or not
    // known). Everyone in the
    // battle sees the same sky: no cheating in knowing it. The default is fair weather by day (sea state 3, clear): a picture built
    // without it (the tests before J, a read that failed) plans as before.
    internal sealed class WeatherPicture
    {
        public int SeaState = 3;
        public bool Fog, Rain, Snow;
        public string Clouds = "Clear";
        // Minutes until it is dark by the game's sky (0: dark now; null: no darkness within a day, or not known).
        public double? MinutesToDark;

        // How far a scout's eyes reach, as a share of a clear day's: fog 0.4, rain or snow 0.7, an overcast sky 0.85 (a search under
        // a low ceiling flies lower and sees less), else 1. What the air commander's searches go by (AirCommander.Scout: sorties more
        // often in poor visibility).
        public double VisualFactor => Fog ? 0.4 : Rain || Snow ? 0.7 : string.Equals(Clouds, "Overcast", StringComparison.OrdinalIgnoreCase) ? 0.85 : 1;

        // How well sonars hear, as a share of a calm sea's: 1 up to sea state 3, a tenth less each state above it, half at the worst
        // (the sea's own noise: a hunt holds its submarine for less long, AswCommander gives it up sooner).
        public double SonarFactor => SeaState <= 3 ? 1 : Math.Max(0.5, 1 - 0.1 * (SeaState - 3));

        // Fair: the default (nothing read).
        public bool Fair => SeaState <= 3 && !Fog && !Rain && !Snow;

        // "sea state 6, fog, overcast".
        public string Describe() =>
            $"sea state {SeaState}{(Fog ? ", fog" : "")}{(Rain ? ", rain" : "")}{(Snow ? ", snow" : "")}{(string.IsNullOrEmpty(Clouds) ? "" : $", {Clouds.ToLowerInvariant()}")}";

        // ((A fixed 19:00 was wrong at most latitudes and seasons) The game's darkness is
        // SensorUtils.IsTooDarkForVisualOnlySensors: DynamicSky.getSunlightIntensity() < 0.25, the sun light's intensity lerped across
        // environment.ini's sky bands by the sun's altitude (Twilight -12 to -6 deg: 0.001 to 0.25; Dawn -6 to 2: 0.25 to 0.5), so dark is
        // the sun below DarkSunAltitudeDeg (-6, civil twilight's end: the game's own ComputeCivilTwilightTimes uses the same). The sun's
        // altitude is the game's own model (DynamicSky.updateCelestials, Paul Schlyter's: the mission's date and time as UT, the battle's
        // latitude and longitude), ported here.
        public const double DarkSunAltitudeDeg = -6;
        // The search for nightfall: every StepMinutes for a day at most (none: no night within a day, the polar summer).
        public const double StepMinutes = 2, SearchMinutes = 24 * 60;

        // The sun's altitude (degrees) at `at` at `utc`, as the game's DynamicSky.updateCelestials reckons it.
        public static double SunAltitudeDeg(GeoPoint at, DateTime utc)
        {
            const double Rad = Math.PI / 180;
            int year = utc.Year, month = utc.Month, day = utc.Day;
            double hours = utc.TimeOfDay.TotalHours;
            double d = 367 * year - 7 * (year + (month + 9) / 12) / 4 + 275 * month / 9 + day - 730530 + hours / 24;
            double ecl = (23.4393 - 3.563E-07 * d) * Rad;
            double w = 282.9404 + 4.70935E-05 * d, e = 0.016709 - 1.151E-09 * d, m = (356.047 + 0.98560023 * d) * Rad;
            double ea = m + e * Math.Sin(m) * (1 + e * Math.Cos(m));
            double xv = Math.Cos(ea) - e, yv = Math.Sqrt(1 - e * e) * Math.Sin(ea);
            double v = Math.Atan2(yv, xv) / Rad, r = Math.Sqrt(xv * xv + yv * yv);
            double lon = (v + w) * Rad;
            double xe = r * Math.Cos(lon), ye = r * Math.Sin(lon) * Math.Cos(ecl), ze = r * Math.Sin(lon) * Math.Sin(ecl);
            double ra = Math.Atan2(ye, xe), decl = Math.Atan2(ze, Math.Sqrt(xe * xe + ye * ye));
            double ha = (v + w + 180 + 15 * hours + at.Lon) * Rad - ra;
            double x = Math.Cos(ha) * Math.Cos(decl), y = Math.Sin(ha) * Math.Cos(decl), z = Math.Sin(decl);
            double lat = at.Lat * Rad;
            double xh = x * Math.Sin(lat) - z * Math.Cos(lat), zh = x * Math.Cos(lat) + z * Math.Sin(lat);
            return Math.Atan2(zh, Math.Sqrt(xh * xh + y * y)) / Rad;
        }

        // Dark at `at` at `utc` as the game's sky makes it (the sun below DarkSunAltitudeDeg).
        public static bool DarkAt(GeoPoint at, DateTime utc) => SunAltitudeDeg(at, utc) < DarkSunAltitudeDeg;

        // The minutes from `utc` until it is dark at `at`: 0 when it is dark already (the polar night too); null with no darkness within a
        // day (the polar summer: no night to wait for).
        public static double? MinutesToDarkAt(GeoPoint at, DateTime utc)
        {
            if (DarkAt(at, utc))
                return 0;
            for (double t = StepMinutes; t <= SearchMinutes + 1e-9; t += StepMinutes)
                if (DarkAt(at, utc.AddMinutes(t)))
                    return t;
            return null;
        }

        // The weather of a battle: the mission's (`written`: its sea state, cloud and special weather), with the game's own reads over
        // it where it has them (`seaState`, `fog`, `rain`, `snow`; null: not read), and the time to dark at `at` at `utc`.
        public static WeatherPicture Of(BattleWeather written, int? seaState, bool? fog, bool? rain, bool? snow, GeoPoint at, DateTime utc)
        {
            var w = new WeatherPicture
            {
                SeaState = seaState ?? written?.SeaState ?? 3,
                Fog = fog ?? written?.Fog ?? false,
                Rain = rain ?? written?.Rain ?? false,
                Snow = snow ?? written?.Snow ?? false,
                Clouds = written?.Clouds ?? "Clear",
                MinutesToDark = MinutesToDarkAt(at, utc),
            };
            return w;
        }
    }

    // ((Package J) The night-attack doctrine: Soviet, PLAN and coastal submarines and missile boats prefer to attack in the dark.)
    internal static class Darkness
    {
        // Unseen as far as it can tell: no aircraft of the other side its table holds classified and live within UnseenAirNm of it (a
        // patrol aircraft overhead has seen it), nothing coming at it, not hit.
        public const double UnseenAirNm = 40;

        // The minutes to wait for darkness: the doctrine attacks at night, it is not dark (the game's own flag, picture.Night, read before
        // any commander plans; nor by the sun's altitude, MinutesToDark 0), and darkness falls within its NightWaitMinutes; null otherwise
        // (attack now: dark already, too long to wait, or no night to come, the polar summer).
        public static double? WaitFor(BattlePicture picture, Doctrine d) =>
            d.NightAttack && !picture.Night && picture.Weather.MinutesToDark is double dark && dark > 1e-9 && dark <= d.NightWaitMinutes + 1e-9 ? dark : (double?)null;

        public static bool Unseen(BattlePicture picture, IEnumerable<GeoPoint> at, bool attackedOrHit)
        {
            if (attackedOrHit)
                return false;
            List<GeoPoint> points = at.ToList();
            return !AirCommander.AirContacts(picture).Any(c => c.Classified && c.AgeMinutes <= 1e-9 && points.Any(p => GeoPoint.DistanceNm(p, c.Position) <= UnseenAirNm + 1e-9));
        }
    }
}
