using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (Rework C1) The battles' weather before the weather model (Sim/Weather.At up to B3, verbatim): drawn on its own per 5-degree square
// and half day from an East Asian table. Kept only to measure what the model changes (WeatherModelTests.HeavyWeatherBeforeAndAfter).
internal static class WeatherLegacy
{
    private static readonly string[] Directions = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    public static BattleWeather At(GeoPoint p, DateTime utc, int seed)
    {
        int square = (int)Math.Floor(p.Lat / 5) * 1000 + (int)Math.Floor(p.Lon / 5);
        int halfDay = (int)(utc.Date - new DateTime(1970, 1, 1)).TotalDays * 2 + (utc.Hour >= 12 ? 1 : 0);
        var rng = new Random(unchecked(seed * 486187739 + square * 7919 + halfDay * 104729));

        int month = utc.Month;
        double lat = p.Lat, lon = p.Lon;
        bool south = lat < -10, equator = lat >= -10 && lat < 10, forties = lat < -38, trades = !south && !equator && lon > 175 && lat < 30;
        int season = south ? (month + 5) % 12 + 1 : month;
        bool winter = !equator && (season >= 11 || season <= 3), summer = !equator && season >= 6 && season <= 9;
        var w = new BattleWeather();

        double[] weights = forties
            ? new double[] { 4, 3, 3, 5, 8, 20, 35, 22 }
            : south
                ? new double[] { 4, 6, 20, 38, 15, 6, 5, 6 }
                : equator
                    ? new double[] { 13, 13, 12, 12, 12, 12, 13, 13 }
                    : trades
                        ? new double[] { 14, 42, 26, 8, 3, 2, 2, 3 }
                        : winter
                            ? new double[] { 25, 40, 10, 3, 2, 2, 3, 15 }
                            : summer && lat < 30
                                ? new double[] { 3, 3, 8, 15, 25, 35, 8, 3 }
                                : summer
                                    ? new double[] { 5, 8, 15, 22, 20, 18, 7, 5 }
                                    : new double[] { 13, 13, 12, 12, 12, 12, 13, 13 };
        w.WindFrom = Directions[Pick(weights, rng)];

        double mean = forties ? 22 : south ? 15 : equator ? 9 : trades ? 15 : winter ? (lat > 25 ? 20 : 15) : summer ? 12 : 13;
        double wind = Math.Max(2, mean + Normal(rng) * 7);

        w.Typhoon = south
            ? (month >= 11 || month <= 4) && lat >= -30 && rng.NextDouble() < 0.03
            : month >= 7 && month <= 10 && lat >= 10 && lat <= 35 && rng.NextDouble() < 0.04;
        double rain = equator ? 0.35
            : forties ? 0.35
            : south ? (summer ? 0.25 : 0.12)
            : summer && month <= 7 && lat >= 25 && lat <= 40 ? 0.4
            : summer && lat < 25 ? 0.3
            : winter && lat > 35 ? 0.3
            : winter ? 0.15
            : 0.2;
        double fog = summer && lat >= 38 && lon >= 130 ? 0.35
            : month >= 4 && month <= 7 && lat >= 33 && lat <= 40 && lon >= 119 && lon <= 127 ? 0.2
            : 0.02;

        if (w.Typhoon)
        {
            wind = 50 + rng.NextDouble() * 30;
            w.Rain = w.Thunderstorm = true;
        }
        else if (rng.NextDouble() < fog)
        {
            w.Fog = true;
            wind = Math.Min(wind, 4 + rng.NextDouble() * 6);
        }
        else if (rng.NextDouble() < rain)
        {
            bool snow = winter && lat > 38 && (month == 12 || month <= 2);
            w.Snow = snow;
            w.Rain = !snow;
            w.Thunderstorm = !snow && (summer || equator) && rng.NextDouble() < (lat < 25 ? 0.4 : 0.15);
            wind += 5;
        }
        w.WindKnots = (int)Math.Round(wind);
        w.SeaState = Weather.SeaState(w.WindKnots);
        if (w.Thunderstorm || w.Fog)
            w.Clouds = "Overcast";
        else if (w.Rain || w.Snow)
            w.Clouds = rng.NextDouble() < 0.6 ? "Overcast" : "Broken_3";
        else
        {
            double[] cover = winter && lat > 30
                ? new double[] { 10, 15, 10, 10, 15, 15, 10, 15 }
                : new double[] { 22, 22, 10, 10, 12, 10, 6, 8 };
            w.Clouds = BattleWeather.CloudCovers[Pick(cover, rng)];
        }
        return w;
    }

    private static int Pick(double[] weights, Random rng)
    {
        double x = rng.NextDouble() * weights.Sum();
        for (int i = 0; i < weights.Length; i++)
        {
            x -= weights[i];
            if (x <= 0)
                return i;
        }
        return weights.Length - 1;
    }

    private static double Normal(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
}
