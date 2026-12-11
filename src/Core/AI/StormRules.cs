using System;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package W; the enemy also uses the weather: enemy fleets wait in port or hold short of a
    // typhoon, enemy carriers keep out of seas that close their decks, nothing is placed where it could not sail (no patrol craft at sea in sea
    // state 7 or more, nothing inside a typhoon's core, no carrier under a closed deck); and the enemy prefers to attack under fog or rain that is
    // already there and times peaks for just after a storm clears. Weather never lets the enemy appear closer to him than on a clear day. No
    // weather in path-finding.) The game master's reading of the weather, as pure rules on the model's samples (WeatherEffects.Sample: the
    // model's true future is its forecast), for the sides it runs only and only on the plan clock. Nothing here is saved: the weather
    // is the seed's and the hour's, so a reload reads the same. Its seats:
    // - the cast's sea test (Cast.SeaRefusal: Place), one more refusal;
    // - the gate (Commander.Paced: Leg), a send whose straight leg meets a typhoon (a carrier: a sea that closes her deck) before it arrives
    //   within the forecast waits for the next plan;
    // - its groups at sea (Commander.StormsAhead: Ahead), turned for home from a typhoon within TurnHomeHours, a carrier from a closing sea
    //   within DeckTurnHours;
    // - cover (Covered): the timed attack's contact minute inside its window and the choice among the wait points ahead of him;
    // - the peak (ClearsAt): one whose aim lies under a storm at its due time is put off once to AfterStormHours after it clears.
    // Submerged boats are never held by it (WeatherRules: they are not slowed either). The unseen test (Detection.WatchOf, Cast.ArriveClearNm)
    // never reads it: weather never lets an arrival come nearer than on a clear day.
    internal static class StormRules
    {
        // (Proposed: the leg's sample step, how far ahead a typhoon turns a group for home, a
        // carrier's closing deck, a peak's wait after the storm and its most.)
        public const double LegStepNm = 60, TurnHomeHours = 24, DeckTurnHours = 12, AheadStepHours = 3, AfterStormHours = 3, PeakMostLateHours = 48;
        // ("The storm" for a peak: sea state 7 or more (patrol craft in port, WeatherZones) or a typhoon.)
        public const int StormSeaState = WeatherZones.PatrolInPortSeaState;

        // ((Rework P8, package L: "time one plan round with the weather rules on and off") The long run's switch: false, no seat of package W
        // asks the weather (Cast's places, the commander's sends and turns home, the cover, the peak's put-off, the landing's way, the crossing's
        // hold). Always true in the game.
        internal static bool Enabled = true;

        // A storm over a peak's aim: sea state StormSeaState or more, or a typhoon.
        public static bool Storm(in WeatherSample s) => s.Typhoon || s.SeaState >= StormSeaState;

        // ("Fog or rain that is already there") Cover for an attack: fog, rain, heavy rain or a thunderstorm in the model.
        public static bool Covered(in WeatherSample s) => s.Fog || s.Rain || s.HeavyRain || s.Thunderstorm;

        // (W1) Why a group of that make could not be put at sea where the weather is `s` (null: it could): none for submarines (submerged), a
        // typhoon's core for anything else, a carrier where her deck is closed, patrol craft at sea state 7 or more.
        public static string Place(in WeatherSample s, bool submarines, bool carrier, bool patrolCraft)
        {
            if (submarines)
                return null;
            if (s.Typhoon)
                return $"inside {WeatherRules.ClosedBy(s)}";
            if (carrier && WeatherRules.DeckClosed(s))
                return $"her deck closed there ({WeatherRules.ClosedBy(s)})";
            if (patrolCraft && WeatherRules.PatrolCraftStayInPort(s))
                return $"sea state {s.SeaState}: too rough for patrol craft";
            return null;
        }

        // (W1) Why a surface group may not be put at sea at `at` for the weather coming over it (null: it may): sampled every
        // AheadStepHours for TurnHomeHours, a typhoon there, or for a carrier a closed deck within DeckTurnHours (the place's half of Ahead: a
        // group so placed would be turned for home at its commander's next plan).
        public static string PlaceAhead(Func<GeoPoint, DateTime, WeatherSample> sample, GeoPoint at, DateTime now, bool carrier)
        {
            if (sample == null)
                return null;
            for (double h = AheadStepHours; h <= TurnHomeHours + 1e-9; h += AheadStepHours)
            {
                WeatherSample s = sample(at, WeatherTimeline.HourOf(now.AddHours(h)));
                if (s.Typhoon)
                    return $"{WeatherRules.ClosedBy(s)} over it in {h:0} h";
                if (carrier && h <= DeckTurnHours + 1e-9 && WeatherRules.DeckClosed(s))
                    return $"her deck closing there in {h:0} h";
            }
            return null;
        }

        // (W2) Why a send from `from` to `to` at `mapKnots` (map nm an hour) waits (null: it goes): its straight leg, walked every LegStepNm with
        // the hour it gets there, meets a typhoon before it arrives, or for a carrier a sea that closes her deck; only within the forecast
        // (WeatherModel.ForecastHours). `storm`: where.
        public static string Leg(Func<GeoPoint, DateTime, WeatherSample> sample, GeoPoint from, GeoPoint to, double mapKnots, DateTime now, bool carrier, out GeoPoint storm)
        {
            storm = default;
            if (sample == null || !(mapKnots > 0))
                return null;
            double nm = GeoPoint.DistanceNm(from, to);
            int steps = Math.Max(1, (int)Math.Ceiling(nm / LegStepNm));
            for (int i = 0; i <= steps; i++)
            {
                double f = (double)i / steps, hours = nm * f / mapKnots;
                if (hours > WeatherModel.ForecastHours)
                    break;
                // (Straight lat/lon between the two, as Movement sails a leg and RouteWeather walks one.)
                var p = new GeoPoint(from.Lat + (to.Lat - from.Lat) * f, from.Lon + (to.Lon - from.Lon) * f);
                WeatherSample s = sample(p, WeatherTimeline.HourOf(now.AddHours(hours)));
                if (s.Typhoon)
                {
                    storm = p;
                    return $"{WeatherRules.ClosedBy(s)} on its way";
                }
                if (carrier && WeatherRules.DeckClosed(s))
                {
                    storm = p;
                    return $"a sea that closes her deck on its way ({WeatherRules.ClosedBy(s)})";
                }
            }
            return null;
        }

        // (W3) Why a group at sea turns for home now (null: it stays): a typhoon within TurnHomeHours on its course (RouteWeather of its route) or
        // over where it is (sampled every AheadStepHours: one on station has no course), or for a carrier her deck closing within DeckTurnHours.
        // `storm`: where.
        public static string Ahead(Func<GeoPoint, DateTime, WeatherSample> sample, TaskForce group, double mapKnots, DateTime now, bool carrier, out GeoPoint storm)
        {
            storm = default;
            if (sample == null || group == null)
                return null;
            if (group.Route.Count > 0 && mapKnots > 0)
            {
                RouteWeather route = RouteWeather.Of(sample, group.Position, group.Route, mapKnots, now, (int)Math.Ceiling(TurnHomeHours));
                if (route.Typhoons.Count > 0 && route.Typhoons[0].FromHours <= TurnHomeHours)
                {
                    storm = route.Typhoons[0].Points[0];
                    return $"{route.Typhoons[0].Storm} ahead in {Math.Round(route.Typhoons[0].FromHours):0} h";
                }
                if (carrier && route.DecksClosedAtHours is double closes && closes <= DeckTurnHours)
                {
                    storm = group.Position;
                    return $"her deck closing ahead in {Math.Round(closes):0} h";
                }
            }
            for (double h = 0; h <= TurnHomeHours + 1e-9; h += AheadStepHours)
            {
                WeatherSample s = sample(group.Position, WeatherTimeline.HourOf(now.AddHours(h)));
                if (s.Typhoon)
                {
                    storm = group.Position;
                    return $"{WeatherRules.ClosedBy(s)} over it in {h:0} h";
                }
                if (carrier && h <= DeckTurnHours + 1e-9 && WeatherRules.DeckClosed(s))
                {
                    storm = group.Position;
                    return $"her deck closing where she is in {h:0} h";
                }
            }
            return null;
        }

        // (W5) A peak due at `due` whose aim `at` lies under a storm then: the hour it may come instead, AfterStormHours after the first hour clear
        // of it, PeakMostLateHours late at most; null when there is no storm there at `due`.
        public static DateTime? ClearsAt(Func<GeoPoint, DateTime, WeatherSample> sample, GeoPoint at, DateTime due)
        {
            if (sample == null || !Storm(sample(at, WeatherTimeline.HourOf(due))))
                return null;
            DateTime most = due.AddHours(PeakMostLateHours);
            for (int h = 1; h <= PeakMostLateHours; h++)
            {
                DateTime t = WeatherTimeline.HourOf(due).AddHours(h);
                if (!Storm(sample(at, t)))
                {
                    DateTime after = t.AddHours(AfterStormHours);
                    return after < most ? after : most;
                }
            }
            return most;
        }
    }
}
