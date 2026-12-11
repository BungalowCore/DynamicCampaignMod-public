using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C3: when the player orders a group to sail and its route enters a typhoon within the 72 h forecast window (storm
    // positions along the forecast vs the group's ETA along the route), warn with a message and draw that route segment RED; and the order
    // panel shows the WEATHER ALONG THE ROUTE. The order is not blocked.) The weather a group will meet on its course: the route walked from
    // where the group is at its map speed now (Movement.MapKnots, the weather's cap at its place included: the ETAs the panels show), a
    // sample every SampleNm of map, each at the hour the group gets there (WeatherTimeline.HourOf, as the rules and the overlay read the
    // model), up to the forecast's reach (WeatherModel.ForecastHours, 72 h; the forecast is the model's true future, so
    // sampling the model there is reading the storms' forecast tracks against the group's ETA). Kept: the stretches
    // inside a typhoon (the model's Typhoon flag: where decks and fields close and ships are capped), the worst sea state and when, the first
    // fog and when, and whether the course runs on past the forecast. Pure: tested with a pinned sample function. The ETAs along it are at
    // the group's speed now: the caps further on aren't folded in (the panels' ETAs are Movement.HoursToRoutePoints', the same).
    internal sealed class RouteWeather
    {
        // Every SampleNm of map along the course (a typhoon's 41 kn core is some 100-250 nm across: never stepped over); at most MaxSamples.
        public const double SampleNm = 20;
        public const int MaxSamples = 600;

        internal sealed class Stretch
        {
            // The points of the course inside the typhoon, in order (the red line), the hours ahead it enters and leaves, the storm.
            public readonly List<GeoPoint> Points = new List<GeoPoint>();
            public double FromHours, ToHours;
            public string Storm;
            public int WorstSeaState;
        }

        public readonly List<Stretch> Typhoons = new List<Stretch>();
        public int WorstSeaState = -1;
        public double WorstAtHours;
        public double? FogAtHours;
        public double? DecksClosedAtHours;
        // The course runs on past the forecast (its weather after ForecastHours not known yet).
        public bool PastForecast;
        // Hours of course looked at.
        public double Hours;

        public bool Any => WorstSeaState >= 0;

        // The course of `mover` (from its position along its route) at `mapKnots` (map nm per hour; 0: nothing), `now` the campaign's clock,
        // `sample` the weather at a point and hour (WeatherEffects.SampleAt: the model's).
        public static RouteWeather Of(Func<GeoPoint, DateTime, WeatherSample> sample, GeoPoint from, IReadOnlyList<RoutePoint> route, double mapKnots, DateTime now,
                                      int forecastHours = WeatherModel.ForecastHours)
        {
            var result = new RouteWeather();
            if (sample == null || route == null || route.Count == 0 || !(mapKnots > 0))
                return result;
            double horizon = Math.Max(0, Math.Min(WeatherModel.ForecastHours, forecastHours));
            DateTime hour0 = WeatherTimeline.HourOf(now);
            double nm = 0;
            GeoPoint previous = from;
            Stretch open = null;
            int samples = 0;
            void Look(GeoPoint p, double atNm)
            {
                double hours = atNm / mapKnots;
                if (hours > horizon)
                {
                    result.PastForecast = true;
                    return;
                }
                samples++;
                result.Hours = hours;
                WeatherSample s = sample(p, WeatherTimeline.HourOf(now.AddHours(hours)));
                if (s.SeaState > result.WorstSeaState)
                {
                    result.WorstSeaState = s.SeaState;
                    result.WorstAtHours = hours;
                }
                if (s.Fog && result.FogAtHours == null)
                    result.FogAtHours = hours;
                if (WeatherRules.DeckClosed(s) && result.DecksClosedAtHours == null)
                    result.DecksClosedAtHours = hours;
                if (s.Typhoon)
                {
                    if (open == null)
                    {
                        open = new Stretch { FromHours = hours, Storm = string.IsNullOrEmpty(s.StormLabel) ? "a typhoon" : s.StormLabel };
                        result.Typhoons.Add(open);
                    }
                    open.Points.Add(p);
                    open.ToHours = hours;
                    open.WorstSeaState = Math.Max(open.WorstSeaState, s.SeaState);
                }
                else if (open != null)
                {
                    // (The red line runs on to the first sample out of it, so a stretch of one sample is a segment too.)
                    open.Points.Add(p);
                    open = null;
                }
            }
            Look(from, 0);
            foreach (RoutePoint rp in route)
            {
                if (result.PastForecast || samples >= MaxSamples)
                    break;
                double leg = GeoPoint.DistanceNm(previous, rp.Point);
                int steps = Math.Max(1, (int)Math.Ceiling(leg / SampleNm));
                for (int i = 1; i <= steps && !result.PastForecast && samples < MaxSamples; i++)
                {
                    double f = (double)i / steps;
                    // (Straight lat/lon between the route's points, as Movement.Advance sails them.)
                    var p = new GeoPoint(previous.Lat + (rp.Point.Lat - previous.Lat) * f, previous.Lon + (rp.Point.Lon - previous.Lon) * f);
                    Look(p, nm + leg * f);
                }
                nm += leg;
                previous = rp.Point;
            }
            return result;
        }

        private static readonly CultureInfo En = CultureInfo.InvariantCulture;

        private static string Ahead(double hours) => $"+{Math.Round(hours).ToString("0", En)} h";

        // The order panel's line: "Typhoon Kit +18 h to +26 h · worst sea state 9 at +20 h · fog from +40 h", "fair: worst sea state 4",
        // "+72 h forecast" said when the course runs on past it; null with no course.
        public string Line()
        {
            if (!Any)
                return null;
            var parts = new List<string>();
            foreach (Stretch t in Typhoons)
                parts.Add(Math.Round(t.ToHours) > Math.Round(t.FromHours) ? $"{t.Storm} {Ahead(t.FromHours)} to {Ahead(t.ToHours)}" : $"{t.Storm} at {Ahead(t.FromHours)}");
            bool rough = WorstSeaState >= WeatherRules.SonarSeaState;
            if (Typhoons.Count == 0 && DecksClosedAtHours is double decks)
                parts.Add($"decks closed from {Ahead(decks)}");
            parts.Add(rough || Typhoons.Count > 0
                ? $"worst sea state {WorstSeaState} at {Ahead(WorstAtHours)}"
                : $"fair, worst sea state {WorstSeaState}");
            if (FogAtHours is double fog)
                parts.Add(fog < 0.5 ? "fog now" : $"fog from {Ahead(fog)}");
            string line = string.Join(" · ", parts);
            return PastForecast ? line + $" (forecast to +{WeatherModel.ForecastHours} h)" : line;
        }

        // The warning told when the course is ordered (a Notice): null when it meets no typhoon. "TF 77's course runs into Typhoon Kit in
        // about 18 h (6 Jun 01:00Z), for about 8 h: sea state up to 9, decks closed, ships slowed. That stretch of its course is drawn red;
        // the order stands." ("decks closed" only for a group with a carrier, `carriers`.)
        public string Warning(string group, DateTime now, bool carriers = false)
        {
            if (Typhoons.Count == 0)
                return null;
            Stretch t = Typhoons[0];
            double through = Math.Max(0, t.ToHours - t.FromHours);
            string when = t.FromHours < 0.5 ? "now" : $"in about {Math.Round(t.FromHours).ToString("0", En)} h ({TimeText.At(now.AddHours(t.FromHours), now)})";
            string more = Typhoons.Count > 1 ? $" It meets {Typhoons.Count - 1} more typhoon stretch{(Typhoons.Count > 2 ? "es" : "")} later on." : "";
            return $"{group}'s course runs into {t.Storm} {when}"
                   + (through >= 1 ? $", for about {Math.Round(through).ToString("0", En)} h" : "")
                   + $": sea state up to {t.WorstSeaState}, {(carriers ? "decks closed, " : "")}ships slowed. That stretch of its course is drawn red; the order stands.{more}";
        }
    }
}
