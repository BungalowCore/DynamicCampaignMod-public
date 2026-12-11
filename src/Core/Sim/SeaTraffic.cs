using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Neutral shipping and marine life for a battle area, as dense as the place is busy:
    // - merchants: along the shipping lanes (campaign.json traffic.lanes, by weight), a little along coasts,
    //   hardly any in open ocean; they sail along the lane;
    // - fishing boats: over the continental shelf and near coasts, few beyond; sometimes in twos and threes;
    //   the boats of the nearest coast's nation (sampans off China, trawlers off the Soviet coast);
    // - whales: a few, rather in deep water.
    // Counts come from the mean density over the area (sampled), placements from the density itself.
    // (0.23: neutrals started on islands off Hirado and sailed across Goto) On deep water, checked on
    // the game's own seabed round the battle when given (`depth`: Seabed.DepthM; else the campaign's heightmap): each starts in open
    // water (NavGrid.IsOpenWater) clear NeedM deep ClearNm round on that seabed (OpenAt); a merchant's lane leg, and each leg a
    // fishing boat, a whale or a spy ship wanders, deep all the way on both (Sails). A wanderer's legs are drawn here (Wander), as
    // the game's random turns were but each checked; one with nowhere to go stays where it is (stopped).
    internal sealed class SeaTraffic
    {
        public const int NeedM = NavGrid.OpenWaterDepthM;
        public const double ClearNm = BattleOrders.LoneClearNm;
        // A wanderer's legs: WanderLegs of WanderLegMinNm-WanderLegMaxNm, each turning up to WanderTurnDeg either way (the game's
        // random turns as the neutrals had them); a leg that isn't clear drawn again, WanderTries times at most, the later half of them
        // any way round.
        public const int WanderLegs = 6, WanderTries = 8;
        public const double WanderTurnDeg = 60, WanderLegMinNm = 2, WanderLegMaxNm = 5;
        // Radius of the battle area that gets traffic.
        public const double AreaNm = 90;
        private const int Samples = 600;
        // Ocean routes spread wide; straits squeeze them (the lane points follow the straits).
        private const double LaneWidthNm = 18;
        // Merchants off every lane (open ocean), per unit of area.
        private const double OpenOceanMerchants = 0.08;
        private const double MerchantsPerDensity = 22, FishingPerDensity = 16, WhalesPerDensity = 5;
        private const int MaxMerchants = 18, MaxFishing = 10, MaxWhales = 3;
        // Merchants head for a point this far along their lane.
        private const double MerchantLegNm = 40;

        private readonly CampaignDefinition _definition;
        private readonly NavGrid _nav;
        private readonly List<(GeoPoint A, GeoPoint B, double Weight)> _segments;

        public SeaTraffic(CampaignDefinition definition, NavGrid nav)
        {
            _definition = definition;
            _nav = nav;
            _segments = definition.traffic.lanes
                .SelectMany(lane => lane.points.Zip(lane.points.Skip(1), (a, b) => (new GeoPoint(a[0], a[1]), new GeoPoint(b[0], b[1]), lane.weight)))
                .ToList();
        }

        // --- Density (per unit area, relative) ----------------------------------------------------------

        public double MerchantDensity(GeoPoint p)
        {
            double lanes = _segments.Sum(s => s.Weight * Gauss(SegmentDistanceNm(p, s.A, s.B), LaneWidthNm));
            return OpenOceanMerchants + lanes + 0.4 * Math.Exp(-_nav.CoastDistanceNm(p) / 15);
        }

        public double FishingDensity(GeoPoint p)
        {
            int depth = _nav.DepthM(p);
            double grounds = depth < 200 ? 1 : depth < 1000 ? 0.35 : 0.08;
            return grounds * (0.3 + Math.Exp(-_nav.CoastDistanceNm(p) / 30));
        }

        public double WhaleDensity(GeoPoint p)
        {
            int depth = _nav.DepthM(p);
            return 0.15 + (depth > 1000 ? 0.25 : depth > 200 ? 0.15 : 0);
        }

        // --- Population -----------------------------------------------------------------------------

        // `depth`: the game's seabed round the battle (null: the campaign's heightmap alone).
        public List<NeutralUnit> Populate(GeoPoint center, Random rng, Func<GeoPoint, double> depth = null)
        {
            FineWater fine = Water(_nav, depth);
            var sea = new List<(GeoPoint P, double M, double F, double W)>();
            for (int i = 0; i < Samples; i++)
            {
                GeoPoint p = GeoPoint.Offset(center, rng.NextDouble() * 360, AreaNm * Math.Sqrt(rng.NextDouble()));
                if (OpenAt(_nav, fine, p) && _nav.CoastDistanceNm(p) > 0)
                    sea.Add((p, MerchantDensity(p), FishingDensity(p), WhaleDensity(p)));
            }
            var units = new List<NeutralUnit>();
            if (sea.Count == 0)
                return units;

            TrafficDefinition types = _definition.traffic;
            int group = 1;
            // Means over the whole area: land samples count as nothing.
            int merchants = Count(sea.Sum(s => s.M) / Samples * MerchantsPerDensity, MaxMerchants, rng);
            for (int i = 0; i < merchants && types.merchants.Count > 0; i++)
            {
                GeoPoint p = Pick(sea, s => s.M, rng);
                double heading = LaneHeading(p, rng) ?? rng.NextDouble() * 360;
                var merchant = new NeutralUnit
                {
                    Kind = NeutralKind.Merchant,
                    UnitIni = types.merchants[rng.Next(types.merchants.Count)],
                    Position = p,
                    HeadingDeg = heading,
                    Waypoint = Ahead(fine, p, heading),
                    Telegraph = 3,
                    GroupId = group++,
                };
                // (No clear leg on along its lane: it wanders.)
                if (merchant.Waypoint is GeoPoint to)
                    merchant.HeadingDeg = GeoPoint.BearingDeg(p, to);
                else
                    Wanders(merchant, fine, rng);
                units.Add(merchant);
            }

            int fishing = Count(sea.Sum(s => s.F) / Samples * FishingPerDensity, MaxFishing, rng);
            while (fishing > 0)
            {
                GeoPoint p = Pick(sea, s => s.F, rng);
                List<string> boats = FishingTypes(p);
                if (boats.Count == 0)
                    break;
                string type = boats[rng.Next(boats.Count)];
                int together = Math.Min(fishing, rng.NextDouble() < 0.35 ? 2 + rng.Next(2) : 1);
                double heading = rng.NextDouble() * 360;
                var taken = new HashSet<double>();
                for (int k = 0; k < together; k++)
                {
                    GeoPoint q = k == 0 ? p : GeoPoint.Offset(p, rng.NextDouble() * 360, 0.3 + rng.NextDouble());
                    if (!OpenAt(_nav, fine, q))
                        q = p;
                    var boat = new NeutralUnit { Kind = NeutralKind.Fishing, UnitIni = type, Position = q, HeadingDeg = heading, Wander = true, Telegraph = 1, GroupId = group };
                    if (k > 0)
                        boat.StationEastNm = Station(fine, p, k - 1, taken);
                    // (The first leads the boats fishing with it, which keep with it: its legs alone.)
                    if (k == 0)
                    {
                        Wanders(boat, fine, rng);
                        heading = boat.HeadingDeg;
                    }
                    units.Add(boat);
                }
                group++;
                fishing -= together;
            }

            int whales = Count(sea.Sum(s => s.W) / Samples * WhalesPerDensity, MaxWhales, rng);
            for (int i = 0; i < whales && types.marineLife.Count > 0; i++)
            {
                var whale = new NeutralUnit
                {
                    Kind = NeutralKind.MarineLife,
                    UnitIni = types.marineLife[rng.Next(types.marineLife.Count)],
                    Position = Pick(sea, s => s.W, rng),
                    HeadingDeg = rng.NextDouble() * 360,
                    Wander = true,
                    Telegraph = 1,
                    GroupId = group++,
                };
                Wanders(whale, fine, rng);
                units.Add(whale);
            }
            return units;
        }

        // ((1.0.1 fishing) A fishing boat's station abeam of its group's first, alternately east and west, FishingStationNm further out each
        // pair: `k` counts the boats after the first (the mission writer puts them there at the start: Game/Battle/MissionWriter).)
        public const double FishingStationNm = 0.2;
        public static double FishingStationEastNm(int k) => (k % 2 == 0 ? 1 : -1) * FishingStationNm * (k / 2 + 1);
        private const int FishingStationTries = 6;

        // ((1.0.1 fishing: a station on shallows put the boat aground) Boat `k`'s station on the first at `leader`, on open water as
        // any start (OpenAt): its own, else the next of the order no boat of the group has (the other side first), FishingStationTries in all;
        // none open, 0 (on the first's spot, as before the stations).
        private double Station(FineWater fine, GeoPoint leader, int k, HashSet<double> taken)
        {
            foreach (int j in new[] { k }.Concat(Enumerable.Range(0, FishingStationTries).Where(j => j != k)))
            {
                double east = FishingStationEastNm(j);
                if (!taken.Contains(east) && OpenAt(_nav, fine, GeoPoint.Offset(leader, east > 0 ? 90 : 270, Math.Abs(east))))
                {
                    taken.Add(east);
                    return east;
                }
            }
            return 0;
        }

        // (0.23) The water a battle's neutrals are checked on: the game's seabed given, else the campaign's heightmap.
        public static FineWater Water(NavGrid nav, Func<GeoPoint, double> depth) => new FineWater(depth ?? (p => nav.DepthM(p)));

        // (0.23) Where a neutral may start: open water on the campaign's grid, and NeedM deep ClearNm round on the finer water.
        public static bool OpenAt(NavGrid nav, FineWater fine, GeoPoint p) => nav.IsOpenWater(p, NeedM) && fine.Clear(p, NeedM, ClearNm);

        // (0.23) A leg a neutral may sail: deep all the way on the campaign's grid (NavGrid.DeepLine) and on the finer water.
        public static bool Sails(NavGrid nav, FineWater fine, GeoPoint a, GeoPoint b) => nav.DeepLine(a, b, NeedM) && fine.Line(a, b, NeedM, ClearNm);

        // (0.23) A wanderer's legs from `from` on `heading`: `legs` of `minNm`-`maxNm`, each turning up to `turnDeg` either way from the
        // last, each that Sails (WanderTries draws, the later half any way round); the points after `from`, fewer when none is clear.
        public static List<GeoPoint> Wander(NavGrid nav, FineWater fine, GeoPoint from, double heading, int legs, double turnDeg, double minNm, double maxNm, Random rng)
        {
            var way = new List<GeoPoint>();
            GeoPoint at = from;
            double course = heading;
            for (int i = 0; i < legs; i++)
            {
                GeoPoint? next = null;
                for (int t = 0; t < WanderTries && next == null; t++)
                {
                    double turned = course + (2 * rng.NextDouble() - 1) * (t < WanderTries / 2 ? turnDeg : 180);
                    GeoPoint q = GeoPoint.Offset(at, turned, minNm + rng.NextDouble() * (maxNm - minNm));
                    if (Sails(nav, fine, at, q))
                    {
                        next = q;
                        course = turned;
                    }
                }
                if (next == null)
                    break;
                way.Add(next.Value);
                at = next.Value;
            }
            return way;
        }

        // Its legs (Wander) as its Way, headed for the first; none: it stays where it is.
        private void Wanders(NeutralUnit unit, FineWater fine, Random rng)
        {
            unit.Wander = true;
            unit.Way = Wander(_nav, fine, unit.Position, unit.HeadingDeg, WanderLegs, WanderTurnDeg, WanderLegMinNm, WanderLegMaxNm, rng);
            if (unit.Way.Count > 0)
                unit.HeadingDeg = GeoPoint.BearingDeg(unit.Position, unit.Way[0]);
            else
                unit.Telegraph = 0;
        }

        // (0.23) A neutral vessel's battle tag (a merchant's, a fishing boat's: the k-th of the battle's), apart from the campaign
        // units' ("dcm<contact>-<n>", Battles.Plan) and the spy ship's (SpyShips.TagOf): the battle watches it (Game/Battle/BattleSession).
        public static string TagOf(Engagement engagement, int k) => $"dcm{engagement.Id}-n{k}";

        // Around the mean, give or take 30 %.
        private static int Count(double mean, int max, Random rng) =>
            Math.Max(0, Math.Min(max, (int)Math.Round(mean * (0.7 + 0.6 * rng.NextDouble()))));

        private static GeoPoint Pick(List<(GeoPoint P, double M, double F, double W)> sea, Func<(GeoPoint P, double M, double F, double W), double> weight, Random rng)
        {
            double total = sea.Sum(weight), x = rng.NextDouble() * total;
            foreach (var s in sea)
            {
                x -= weight(s);
                if (x <= 0)
                    return s.P;
            }
            return sea[sea.Count - 1].P;
        }

        // Along the nearest lane (either way), if the point is on one.
        private double? LaneHeading(GeoPoint p, Random rng)
        {
            var nearest = _segments.Select(s => (s.A, s.B, D: SegmentDistanceNm(p, s.A, s.B))).OrderBy(s => s.D).FirstOrDefault();
            if (_segments.Count == 0 || nearest.D > 2 * LaneWidthNm)
                return null;
            double along = GeoPoint.BearingDeg(nearest.A, nearest.B);
            return (rng.NextDouble() < 0.5 ? along : along + 180) % 360;
        }

        // A point ahead on the heading (turning up to 90 degrees to find one), MerchantLegNm on, else half or a quarter of it, (0.23)
        // the leg there deep all the way (Sails: no lane across an island); or none.
        private GeoPoint? Ahead(FineWater fine, GeoPoint p, double heading)
        {
            foreach (double nm in new[] { MerchantLegNm, MerchantLegNm / 2, MerchantLegNm / 4 })
                foreach (double turn in new double[] { 0, 20, -20, 45, -45, 90, -90 })
                {
                    GeoPoint q = GeoPoint.Offset(p, heading + turn, nm);
                    if (Sails(_nav, fine, p, q))
                        return q;
                }
            return null;
        }

        // Fishing boats of the nation whose base is nearest (the coast's fishermen), else the default list.
        private List<string> FishingTypes(GeoPoint p)
        {
            var fishing = _definition.traffic.fishing;
            string nation = _definition.bases.OrderBy(b => GeoPoint.DistanceNm(p, new GeoPoint(b.lat, b.lon))).FirstOrDefault()?.nation;
            if (nation != null && fishing.TryGetValue(nation, out List<string> boats) && boats.Count > 0)
                return boats;
            return fishing.TryGetValue("default", out boats) ? boats : new List<string>();
        }

        private static double Gauss(double d, double width) => Math.Exp(-(d / width) * (d / width));

        // (0.22 R4) How far a point is from the nearest shipping lane (nm; none: infinity: Sim/SpyShips).
        public double LaneDistanceNm(GeoPoint p) => _segments.Count == 0 ? double.PositiveInfinity : _segments.Min(s => SegmentDistanceNm(p, s.A, s.B));

        // Distance from p to the segment a-b, in nm, on a local flat projection (fine at lane scale).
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
