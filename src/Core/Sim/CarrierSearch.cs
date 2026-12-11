using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.24.3: enemy carriers search only) An enemy carrier in a played battle holds no contact of ours
    // handed over by the mod (its deck AI strikes what its side has found): with its side holding none on our groups, a search pair
    // from its air wing is written airborne at the carrier at the start, flying to where its side believes we are and back
    // (Battles.AddCarrierSearches); what they find goes on the plot the carrier's deck AI strikes from. The pair is taken from the
    // wing (the carrier's wing lines are cut by it, MissionWriter) and counted as the deck's own aircraft afterwards (BattleSession.Wings).
    internal static class CarrierSearch
    {
        // The pair; how far out it flies at most, of its aircraft's range with the loadout (out and back is 70 % of it); the least it
        // flies out (a group believed on top of the carrier still gets a leg to search along).
        public const int PairSize = 2;
        public const double OutFraction = 0.35, LeastOutNm = 30, AltitudeFt = 20000;
        // ((Package L2) A radar helicopter searching flies low (its radar's horizon at 1,000 ft is some 40 nm on a ship).)
        public const double HeloAltitudeFt = 1000;

        // The aircraft of the carrier's wing that search, and with what loadout: what the wing has aboard (CarrierWings.Aboard), fixed-wing
        // only (a helicopter is too slow to be sent out and back); an AEW aircraft first, then a patrol or reconnaissance aircraft
        // (MPA, or a Recon loadout), else fighters (a loadout armed for air superiority); up to PairSize of the type with the most
        // aboard. Null: none able.
        public static (string Type, string Loadout, int Count)? Pick(IUnitCatalog catalog, ShipSpec spec, Hull hull) =>
            Pick(catalog, CarrierWings.Aboard(spec, hull));

        // (0.24.3) The same from what a deck holds now, by type (the battle's flight deck: BattleSession
        // launches a new pair from it).
        public static (string Type, string Loadout, int Count)? Pick(IUnitCatalog catalog, IEnumerable<(string Type, int Count)> wing)
        {
            (string Type, string Loadout, int Count, int Rank)? best = null;
            foreach (var (type, aboard) in wing.Where(g => g.Count > 0))
            {
                AircraftSpec aircraft = catalog.Aircraft(type);
                if (aircraft == null || aircraft.Loadouts.Count == 0)
                    continue;
                bool patrol = aircraft.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase));
                LoadoutSpec loadout;
                int rank;
                // ((Package L2, the second test: radarless Yak-38s searched while the Minsk held Ka-25Ts) A helicopter with a surface search
                // radar (RadarHelicopter: a Ka-25T's targeting role, a patrol role's: the Ka-25, Ka-27, SH-2) after the fixed-wing patrol and
                // reconnaissance aircraft, before the fighters (a Yak-38 has no radar to search with): slow, but it sees.)
                if (aircraft.Helicopter)
                {
                    if (!RadarHelicopter(aircraft))
                        continue;
                    rank = aircraft.Roles.Any(r => r.Equals("Targeting", StringComparison.OrdinalIgnoreCase)) ? 2 : 3;
                    loadout = aircraft.Loadouts.FirstOrDefault(l => AirRoles.Of(l.Name) == AirRole.Recon) ?? aircraft.Loadouts.First();
                }
                else
                {
                    loadout = aircraft.Loadouts.FirstOrDefault(l => l.Name.StartsWith("AEW", StringComparison.OrdinalIgnoreCase));
                    rank = 0;
                    if (loadout == null)
                    {
                        rank = 1;
                        loadout = aircraft.Loadouts.FirstOrDefault(l => AirRoles.Of(l.Name) == AirRole.Recon)
                                  ?? (patrol ? aircraft.Loadouts.FirstOrDefault(l => AirRoles.Of(l.Name) == AirRole.Asw) ?? aircraft.Loadouts.First() : null);
                    }
                    if (loadout == null)
                    {
                        rank = 4;
                        loadout = aircraft.Loadouts.FirstOrDefault(l => AirRoles.For(l, AirRole.AirSuperiority, catalog));
                    }
                }
                if (loadout == null)
                    continue;
                if (best == null || rank < best.Value.Rank || rank == best.Value.Rank && aboard > best.Value.Count)
                    best = (type, loadout.Name, aboard, rank);
            }
            if (best == null)
                return null;
            return (best.Value.Type, best.Value.Loadout, Math.Min(PairSize, best.Value.Count));
        }

        // ((Package L2) A helicopter with a surface search radar, by the game's roles: Targeting (the Ka-25Ts, which gives its ships' long-range
        // missiles their track) or MPA (the Ka-25, Ka-27, SH-2F, SH-3: its search radar); not a transport or an assault helicopter.)
        public static bool RadarHelicopter(AircraftSpec aircraft) =>
            aircraft != null && aircraft.Helicopter && aircraft.Roles.Any(r => r.Equals("Targeting", StringComparison.OrdinalIgnoreCase) || r.Equals("MPA", StringComparison.OrdinalIgnoreCase));

        // ((Package L2; the second test: with no intelligence on us its search flew at our true start, off by a little noise) Where a carrier's
        // side looks for us with no contact ever held: the other side's nearest base within `reachNm` of it (a known place: the campaign's
        // map), else the nearest point of a shipping lane within it (the sea lanes the other side sails), else `reachNm` out toward the other
        // side's nearest base anywhere, else the battle's point (the map's centre). Never where any of our units is.
        public static (GeoPoint At, string Why) BelievedWithoutIntel(CampaignState state, string otherSide, GeoPoint carrier, double reachNm, GeoPoint battlePoint)
        {
            List<(GeoPoint At, string Name)> bases = state.Definition.bases.Where(b => state.OwnerOf(b.id) == otherSide)
                .Select(b => (state.Position(b), b.name)).Where(b => GeoPoint.DistanceNm(carrier, b.Item1) >= LeastOutNm)
                .OrderBy(b => GeoPoint.DistanceNm(carrier, b.Item1)).ThenBy(b => b.name, StringComparer.Ordinal).ToList();
            if (bases.Count > 0 && GeoPoint.DistanceNm(carrier, bases[0].At) <= reachNm)
                return (bases[0].At, $"toward {bases[0].Name}, the enemy's nearest base");
            var lane = (state.Definition.traffic?.lanes ?? new List<ShippingLane>()).Where(l => !l.suspended)
                .SelectMany(l => l.points.Where(p => p != null && p.Length >= 2).Select(p => (At: new GeoPoint(p[0], p[1]), l.name)))
                .Where(p => GeoPoint.DistanceNm(carrier, p.At) >= LeastOutNm && GeoPoint.DistanceNm(carrier, p.At) <= reachNm)
                .OrderBy(p => GeoPoint.DistanceNm(carrier, p.At)).ThenBy(p => p.name, StringComparer.Ordinal).Select(p => ((GeoPoint, string)?)p).FirstOrDefault();
            if (lane is (GeoPoint at, string name))
                return (at, $"along {name ?? "a sea lane"}");
            if (bases.Count > 0)
                return (GeoPoint.Offset(carrier, GeoPoint.BearingDeg(carrier, bases[0].At), reachNm), $"toward {bases[0].Name}, the enemy's nearest base, {GeoPoint.DistanceNm(carrier, bases[0].At):0} nm off");
            return (battlePoint, "toward the battle's area");
        }

        // The pair's way: out from the carrier towards `believed`, as far as that is or OutFraction of the aircraft's range allows (at
        // least LeastOutNm), and back to the carrier's start.
        public static List<GeoPoint> Way(GeoPoint carrier, GeoPoint believed, double rangeNm, double fanDeg = 0)
        {
            double nm = GeoPoint.DistanceNm(carrier, believed), bearing = (nm < 0.1 ? 0 : GeoPoint.BearingDeg(carrier, believed)) + fanDeg;
            double out_ = Math.Max(LeastOutNm, Math.Min(nm, rangeNm * OutFraction));
            return new List<GeoPoint> { GeoPoint.Offset(carrier, bearing, out_), carrier };
        }

        // (0.24.3: enemy carriers keep searching; the carrier sent one pair and its Yak-38s stayed over the
        // group while our F-4s orbited 80 nm off) While its side holds no contact on our groups in the battle, a new pair from the
        // deck every EveryMinutes of battle time (BattleSession.WatchCarrierSearches), each on another bearing: the pair at the start
        // flies the believed bearing (FanDeg 0), the next 40 degrees to one side, the next 40 to the other, then 80 and so on.
        public const double EveryMinutes = 45, FanStepDeg = 40;

        // The bearing off the believed one of the `pair`th pair of the battle (0: the start's).
        public static double FanDeg(int pair) => pair <= 0 ? 0 : (pair + 1) / 2 * FanStepDeg * (pair % 2 == 1 ? 1 : -1);

        // Whether a new pair is due: its side holds no contact on our groups in the battle, and the last went out (or the battle began)
        // EveryMinutes ago or more.
        public static bool Due(double minutesSinceLast, bool contactHeld) => !contactHeld && minutesSinceLast >= EveryMinutes;

        // The aircraft of a carrier taken off its wing lines for its search pairs, by type (MissionWriter).
        public static Dictionary<string, int> TakenFrom(IEnumerable<WingSearch> searches, string carrierTag)
        {
            var taken = new Dictionary<string, int>();
            foreach (WingSearch search in searches ?? Enumerable.Empty<WingSearch>())
                if (search.CarrierTag == carrierTag)
                    taken[search.UnitIni] = (taken.TryGetValue(search.UnitIni, out int n) ? n : 0) + search.Count;
            return taken;
        }
    }
}
