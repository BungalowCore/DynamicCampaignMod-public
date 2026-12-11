using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A battle's weather, in the mission file's terms: sea state 0-12, wind direction (8 points), cloud cover
    // (the game's clouds.ini sections) and special weather. (Rework C1) Made from the campaign's weather model
    // (WeatherModel.Battle: WeatherSample.ToBattle), or set by a test's preset (TestMenu, the benchmarks).
    internal sealed class BattleWeather
    {
        public static readonly string[] CloudCovers = { "Clear", "Scattered", "Scattered_1", "Scattered_2", "Broken", "Broken_2", "Broken_3", "Overcast" };

        public int SeaState;
        public string WindFrom;
        public int WindKnots;
        public string Clouds;
        public bool Rain, Snow, Fog, Thunderstorm, Typhoon;
        // (Rework C1) The tropical cyclone behind Typhoon, as the map names it ("Typhoon Kit", "Hurricane Agnes"); null: unnamed (a
        // test's preset) or no typhoon.
        public string Storm;

        // For the mission's Weather= key: none, or "Rain,Thunderstorm".
        public string Special => string.Join(",", new[] { Rain ? "Rain" : null, Snow ? "Snow" : null, Fog ? "Fog" : null, Thunderstorm ? "Thunderstorm" : null }.Where(s => s != null));

        // "Typhoon Kit: overcast, rain and thunderstorms · wind NE 65 kn, sea state 8"
        public string Describe()
        {
            string sky = Clouds switch
            {
                "Clear" => "clear",
                "Overcast" => "overcast",
                _ when Clouds != null && Clouds.StartsWith("Scattered") => "scattered cloud",
                _ => "broken cloud",
            };
            var parts = new List<string> { sky };
            if (Thunderstorm)
                parts.Add("thunderstorms");
            else if (Rain)
                parts.Add("rain");
            if (Snow)
                parts.Add("snow");
            if (Fog)
                parts.Add("fog");
            string weather = string.Join(", ", parts);
            return $"{(Typhoon ? (Storm ?? "Typhoon") + ": " : "")}{char.ToUpper(weather[0])}{weather.Substring(1)} · wind {WindFrom} {WindKnots} kn, sea state {SeaState}";
        }
    }

    // (Rework C1: battles and every existing caller get the weather from the new model at their point and time) The battles'
    // weather is the campaign's weather model there and then (Sim/Weather/WeatherModel: a moving field held to the theatre's climatology
    // with tracked storms, seeded per game). Before C1 it was drawn on its own per 5-degree square and half day from a rough East Asian
    // table, which the map never showed; the climatology is now WeatherClimate's, per theatre. Here: the light, the sea state rule and
    // the campaign seed's hash.
    internal static class Weather
    {
        // The weather of a battle or a briefing at a place and moment of the campaign (the game's model, WeatherModel.For).
        public static BattleWeather At(CampaignState state, GeoPoint p, DateTime utc) => WeatherModel.For(state).Battle(p, utc);

        // Local solar time and light at a place: "21:40 local, night".
        public static string Light(GeoPoint p, DateTime utc)
        {
            DateTime local = utc.AddHours(p.Lon / 15);
            string light = local.Hour >= 6 && local.Hour < 18 ? "day" : local.Hour == 5 || local.Hour == 18 ? "twilight" : "night";
            return $"{local:HH:mm} local, {light}";
        }

        // Night there (local solar time 19:00 to 05:00), as Light says.
        public static bool IsNight(GeoPoint p, DateTime utc)
        {
            int hour = utc.AddHours(p.Lon / 15).Hour;
            return hour < 5 || hour > 18;
        }

        // Douglas sea state for a wind (kn) blowing long enough.
        public static int SeaState(double knots) =>
            knots < 4 ? 1 : knots < 11 ? 2 : knots < 17 ? 3 : knots < 22 ? 4 : knots < 28 ? 5 : knots < 34 ? 6 : knots < 41 ? 7 : knots < 48 ? 8 : 9;

        // A campaign's own seed from its name (the weather of an older game, WeatherModel.SeedOf; the mod's other seeded rolls).
        public static int SeedOf(string name) => (name ?? "").Aggregate(17, (h, c) => unchecked(h * 31 + c));
    }
}
