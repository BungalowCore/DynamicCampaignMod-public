using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Civil air traffic over a battle, as the merchants below it: airliners along the airways between the region's
    // airports (campaign.json traffic.airways, by weight), a few straying off them, as many as the airways over the
    // area carry (AirlinersPerDensity of the mean density over AreaNm, at most MaxAirliners). Each flies along its
    // airway, either way, at a flight level of FlightLevelsFt, towards a point LegNm ahead (out of the battle for good,
    // unlimited fuel as the game's own airliners: it neither loiters nor turns back through it); it is from the airliner list
    // (traffic.airliners, repeats weighting it). Seeded by the contact, so the screen and the battle agree.
    // At war, at the front itself (bases of both sides within FrontNm, as they are held now) the airlines fly less: WartimeShare of
    // every airway's traffic is left. ((0.25.1 TEST 3) No airway is "suspended" any more: the flag is gone from the
    // campaigns and ignored here; every airway flies half its peacetime traffic at the front, all of it away from the front.) Where
    // the battle's area reaches an airway (within NearAirwayNm of its centre) at least MinNearAirways of an airliner is left, at the
    // front too (the region's short hops, an evacuation flight), the count rounded at random to keep that mean (the 0.16 rounding
    // made anything under half an airliner none). The ocean out of the airways' reach: none.
    internal sealed class AirTraffic
    {
        public const double AreaNm = 150, AirwayWidthNm = 30, LegNm = 900, FrontNm = 400, WartimeShare = 0.5;
        // (The floor where the battle's area reaches an airway: within AreaNm + AirwayWidthNm of its centre.)
        public const double NearAirwayNm = AreaNm + AirwayWidthNm, MinNearAirways = 0.4, NoTraffic = 0.02;
        private const int Samples = 400, MaxAirliners = 5;
        private const double OffAirway = 0.02, AirlinersPerDensity = 4;
        public static readonly double[] FlightLevelsFt = { 29000, 31000, 33000, 35000, 37000, 39000 };

        private readonly CampaignDefinition _definition;
        private readonly Func<GeoPoint, bool> _atTheFront;
        private readonly List<(GeoPoint A, GeoPoint B, double Weight, List<string> Airliners)> _segments;

        public AirTraffic(CampaignDefinition definition, Func<GeoPoint, bool> atTheFront = null)
        {
            _definition = definition;
            _atTheFront = atTheFront ?? (_ => false);
            _segments = definition.traffic.airways
                .SelectMany(way => way.points.Zip(way.points.Skip(1), (a, b) => (new GeoPoint(a[0], a[1]), new GeoPoint(b[0], b[1]), way.weight, way.airliners)))
                .ToList();
        }

        // The front: a point with bases of two sides (as held now) within FrontNm.
        public static Func<GeoPoint, bool> FrontOf(CampaignState state) => p =>
            state.Definition.bases.Where(b => state.OwnerOf(b.id) != null && GeoPoint.DistanceNm(state.Position(b), p) <= FrontNm)
                .Select(b => state.OwnerOf(b.id)).Distinct().Count() >= 2;

        // The traffic at p: at the front (`front`) WartimeShare of it.
        public double Density(GeoPoint p, bool front = false) =>
            (front ? WartimeShare : 1) * (OffAirway + _segments.Sum(s => s.Weight * Math.Exp(-Math.Pow(SegmentDistanceNm(p, s.A, s.B) / AirwayWidthNm, 2))));

        public List<NeutralUnit> Populate(GeoPoint center, Random rng, int firstGroup)
        {
            var units = new List<NeutralUnit>();
            List<string> types = _definition.traffic.airliners;
            if (types.Count == 0 || _segments.Count == 0)
                return units;
            bool front = _atTheFront(center);
            var sky = new List<(GeoPoint P, double D)>();
            for (int i = 0; i < Samples; i++)
            {
                GeoPoint p = GeoPoint.Offset(center, rng.NextDouble() * 360, AreaNm * Math.Sqrt(rng.NextDouble()));
                sky.Add((p, Density(p, front)));
            }
            // (The airways' traffic only: the off-airway share weighs where the strays are (Pick), not how many fly; the empty ocean
            // has none, the far ocean's traces of an airway out of reach none either.)
            double mean = (sky.Average(s => s.D) - OffAirway * (front ? WartimeShare : 1)) * AirlinersPerDensity;
            if (mean < NoTraffic)
                mean = 0;
            if (_segments.Any(s => SegmentDistanceNm(center, s.A, s.B) <= NearAirwayNm))
                mean = Math.Max(mean, MinNearAirways);
            // (Rounded at random, keeping the mean: half an airliner is one every other battle, not none.)
            double drawn = mean * (0.6 + 0.8 * rng.NextDouble());
            int count = Math.Max(0, Math.Min(MaxAirliners, (int)Math.Floor(drawn) + (rng.NextDouble() < drawn - Math.Floor(drawn) ? 1 : 0)));
            for (int i = 0; i < count; i++)
            {
                GeoPoint p = Pick(sky, rng);
                var (heading, airway) = AirwayHeading(p, rng);
                // The airway's own airlines if it has any (Aviaflot out of Vladivostok, Qantas-like to Sydney), else any.
                List<string> from = airway != null && airway.Count > 0 ? airway : types;
                units.Add(new NeutralUnit
                {
                    Kind = NeutralKind.Airliner,
                    UnitIni = Unit(from[rng.Next(from.Count)], out string airline),
                    Squadron = airline,
                    Position = p,
                    HeadingDeg = heading,
                    Waypoint = GeoPoint.Offset(p, heading, LegNm),
                    AltitudeFt = FlightLevelsFt[rng.Next(FlightLevelsFt.Length)],
                    Telegraph = 3,
                    GroupId = firstGroup + i,
                    Tag = $"airliner-{firstGroup + i}",
                });
            }
            return units;
        }

        // "civ_707/Squadron6": the unit file and its airline (none: Default).
        public static string Unit(string entry, out string squadron)
        {
            int slash = entry.IndexOf('/');
            squadron = slash > 0 ? entry.Substring(slash + 1).Trim() : null;
            return slash > 0 ? entry.Substring(0, slash).Trim() : entry.Trim();
        }

        private static GeoPoint Pick(List<(GeoPoint P, double D)> sky, Random rng)
        {
            double x = rng.NextDouble() * sky.Sum(s => s.D);
            foreach (var s in sky)
            {
                x -= s.D;
                if (x <= 0)
                    return s.P;
            }
            return sky[sky.Count - 1].P;
        }

        // Along the nearest airway (either way) and its airlines, if the point is on one; else any heading.
        private (double Heading, List<string> Airliners) AirwayHeading(GeoPoint p, Random rng)
        {
            var nearest = _segments.Select(s => (s.A, s.B, s.Airliners, D: SegmentDistanceNm(p, s.A, s.B))).OrderBy(s => s.D).First();
            if (nearest.D > 2 * AirwayWidthNm)
                return (rng.NextDouble() * 360, null);
            double along = GeoPoint.BearingDeg(nearest.A, nearest.B);
            return ((rng.NextDouble() < 0.5 ? along : along + 180) % 360, nearest.Airliners);
        }

        // Distance from p to the segment a-b, in nm, on a local flat projection (fine at airway scale).
        private static double SegmentDistanceNm(GeoPoint p, GeoPoint a, GeoPoint b)
        {
            double k = Math.Cos(p.Lat * Math.PI / 180) * 60;
            double ax = (a.Lon - p.Lon) * k, ay = (a.Lat - p.Lat) * 60, bx = (b.Lon - p.Lon) * k, by = (b.Lat - p.Lat) * 60;
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            double t = len2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, -(ax * dx + ay * dy) / len2));
            double x = ax + t * dx, y = ay + t * dy;
            return Math.Sqrt(x * x + y * y);
        }
    }
}
