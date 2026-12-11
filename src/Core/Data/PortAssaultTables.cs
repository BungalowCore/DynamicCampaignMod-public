using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // (Rework I4: a battalion is a vehicle mix by nation, a US
    // Marine battalion 2 AAV7, an M60, an HMMWV TOW, an M109 every 2 battalions; a fixed garrison by port size) The battle ashore
    // at a port's data, the mod's own (the game has no infantry models: every battalion is vehicles):
    // - A BATTALION MIX (BattalionMix): about four vehicles of the game's land units, and one support vehicle (artillery, rockets) for every
    //   SupportEvery battalions of a force (a force of 5 battalions has 2). Twelve mixes: the US Marines, the US Army, Japan's JGSDF, the ROK
    //   Marines, the ROC Marines, the Royal Marines, a generic NATO battalion, a Soviet motor rifle battalion, Soviet naval infantry, the PLA,
    //   the KPA and a generic Warsaw Pact battalion. Only land units the game has, of which the nations that field them have a variant where
    //   the game gives one (the variants' nations, `*_variants.ini`: a PT-76 flies North Korea's flag as Variant8); a unit with none of that
    //   nation stands as its side's first nation's, else as its Default (Sim/Battles.DefenceVariant, as every base's defences).
    // - WHO FIELDS WHICH (LandingMixOf, GarrisonMixOf): a landing's battalions by the landing group's nation (the US land Marines, the Soviet
    //   Union naval infantry), a garrison's by its holder's nation at the port (the US Army, a Soviet motor rifle battalion); a nation in
    //   neither list by its side: NATO generic for one whose side's first nation is a NATO one, Warsaw Pact generic otherwise.
    // - THE YEAR (Substitutes): a vehicle the campaign's year has not seen yet (the mod's dates, as Atlantic 1972's land units: AtlanticTests)
    //   stands in as an older one: an AAV7 before 1973 an M113, an HMMWV TOW before 1985 an M113, a T-72 before 1973 a T-55, a GDF before 1973
    //   an M42.
    // - A GARRISON BY PORT SIZE (GarrisonBattalions; minor, major, depot, whatever the land war has there): a minor port (a
    //   Port, an island's airfield) MinorBattalions, a major one (a NavalBase) MajorBattalions, a depot DepotBattalions, of its holder's mix,
    //   with its support. With the base's coastal batteries and SAM sites (Sim/Invasions.AssaultDefenders) these are the defenders a capture
    //   needs destroyed. (A few land targets, not many: it is a naval game in the end; the biggest battle, a depot's 15
    //   battalions landed against 5 and its batteries, about 100 vehicles, the scale the I-3 test mission was written to try.)
    // - THE GROUND RATING (GroundRating): what a vehicle is worth in the auto-resolve's ground exchange (Sim/PortAssault), by its role: a main
    //   battle tank 3, a light tank, an anti-tank vehicle, artillery or rockets 2, an infantry carrier or an anti-aircraft gun 1; a base's
    //   batteries and SAM sites (not in any mix) RatingOther.
    // Checked as the campaign loads (Problems, CampaignDefinition.Validate: a mix without vehicles, a nation mapped to no mix, a unit without
    // a role); against the game's units once its catalogue is read (Problems(units): every unit one the game has, with a variant of the
    // mix's nations where the game gives one; logged by the game's session, and tested on the unit snapshot, PortAssaultTests).
    internal enum GroundRole
    {
        Tank,
        LightTank,
        Carrier,
        AntiTank,
        Artillery,
        Rockets,
        AntiAir,
    }

    internal sealed class BattalionMix
    {
        public string Id, Name;
        // The nation whose variants its vehicles take first (its flag): a landing's or garrison's own nation is used where it has one.
        public string Flag;
        public (string Unit, int Count)[] Vehicles;
        // One for every SupportEvery battalions of a force; null: none.
        public string Support;

        // Its vehicles one by one, in the table's order (a battalion's own, Sim/PortAssault).
        public IEnumerable<string> Each() => Vehicles.SelectMany(v => Enumerable.Repeat(v.Unit, v.Count));

        public int Size => Vehicles.Sum(v => v.Count);
    }

    internal static class PortAssaultTables
    {
        public const int SupportEvery = 2;
        public const int MinorBattalions = 2, MajorBattalions = 3, DepotBattalions = 5;
        public const double RatingOther = 0.5;

        public static readonly Dictionary<GroundRole, double> Ratings = new Dictionary<GroundRole, double>
        {
            [GroundRole.Tank] = 3, [GroundRole.LightTank] = 2, [GroundRole.AntiTank] = 2, [GroundRole.Artillery] = 2, [GroundRole.Rockets] = 2,
            [GroundRole.Carrier] = 1, [GroundRole.AntiAir] = 1,
        };

        // Every vehicle a mix has, its role.
        public static readonly Dictionary<string, GroundRole> Roles = new Dictionary<string, GroundRole>(StringComparer.Ordinal)
        {
            ["usa_apc_aav7"] = GroundRole.Carrier,
            ["usa_apc_m113"] = GroundRole.Carrier,
            ["usa_mbt_m60"] = GroundRole.Tank,
            ["usa_car_hmmwv_tow"] = GroundRole.AntiTank,
            ["usa_spa_m109a2"] = GroundRole.Artillery,
            ["usa_spa_m110a1"] = GroundRole.Artillery,
            ["usa_aaa_vulcan"] = GroundRole.AntiAir,
            ["usa_aaa_m42"] = GroundRole.AntiAir,
            ["nato_aaa_gdf"] = GroundRole.AntiAir,
            ["jsdf_apc_type73"] = GroundRole.Carrier,
            ["jsdf_mbt_type74"] = GroundRole.Tank,
            ["wp_lt_pt-76"] = GroundRole.LightTank,
            ["wp_mbt_t-55"] = GroundRole.Tank,
            ["wp_mbt_t-72a"] = GroundRole.Tank,
            ["wp_zsu-57"] = GroundRole.AntiAir,
            ["wp_mlrs_bm-21"] = GroundRole.Rockets,
            ["wp_spa_2s3"] = GroundRole.Artillery,
            ["pla_apc_type63"] = GroundRole.Carrier,
            ["pla_lt_type_63"] = GroundRole.LightTank,
            ["pla_spaag_type63"] = GroundRole.AntiAir,
        };

        private static BattalionMix Mix(string id, string name, string flag, string support, params (string, int)[] vehicles) =>
            new BattalionMix { Id = id, Name = name, Flag = flag, Support = support, Vehicles = vehicles };

        // (The US Marines and the Soviet naval infantry as specified; the rest drafted from the period's establishments, as near as the
        // game's vehicles go: a PT-76 stands for the Soviet BMPs and BTRs, which the game hasn't.)
        public static readonly Dictionary<string, BattalionMix> Mixes = new[]
        {
            Mix("USMC", "US Marine battalion", "US", "usa_spa_m109a2", ("usa_apc_aav7", 2), ("usa_mbt_m60", 1), ("usa_car_hmmwv_tow", 1)),
            Mix("US", "US Army battalion", "US", "usa_spa_m109a2", ("usa_apc_m113", 2), ("usa_mbt_m60", 1), ("usa_aaa_vulcan", 1)),
            Mix("Japan", "JGSDF battalion", "Japan", "usa_spa_m110a1", ("jsdf_apc_type73", 2), ("jsdf_mbt_type74", 1), ("nato_aaa_gdf", 1)),
            Mix("ROK", "ROK Marine battalion", "South_Korea", "usa_spa_m110a1", ("usa_apc_aav7", 2), ("usa_apc_m113", 1), ("usa_mbt_m60", 1)),
            Mix("ROC", "ROC Marine battalion", "RoC", "usa_spa_m109a2", ("usa_apc_m113", 2), ("usa_mbt_m60", 1), ("usa_aaa_m42", 1)),
            Mix("UK", "Royal Marines commando", "UK", "usa_spa_m110a1", ("usa_apc_m113", 2), ("usa_mbt_m60", 1), ("nato_aaa_gdf", 1)),
            Mix("NATO", "NATO battalion", "Germany", "usa_spa_m110a1", ("usa_apc_m113", 2), ("usa_mbt_m60", 1), ("usa_aaa_m42", 1)),
            Mix("Soviet", "Soviet motor rifle battalion", "Soviet", "wp_spa_2s3", ("wp_lt_pt-76", 2), ("wp_mbt_t-72a", 1), ("wp_zsu-57", 1)),
            Mix("SovietNavalInfantry", "Soviet naval infantry battalion", "Soviet", "wp_mlrs_bm-21", ("wp_lt_pt-76", 2), ("wp_mbt_t-55", 1), ("wp_zsu-57", 1)),
            Mix("China", "PLA battalion", "China", "wp_mlrs_bm-21", ("pla_apc_type63", 2), ("pla_lt_type_63", 1), ("pla_spaag_type63", 1)),
            Mix("NorthKorea", "KPA battalion", "North_Korea", "wp_mlrs_bm-21", ("wp_lt_pt-76", 2), ("wp_mbt_t-55", 1), ("wp_zsu-57", 1)),
            Mix("WarsawPact", "Warsaw Pact battalion", "Poland", "wp_mlrs_bm-21", ("wp_mbt_t-55", 2), ("wp_lt_pt-76", 1), ("wp_zsu-57", 1)),
        }.ToDictionary(m => m.Id, StringComparer.Ordinal);

        // The garrison's mix by its nation (the campaigns' nations; Generic for the rest, by side).
        public static readonly Dictionary<string, string> Garrison = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["US"] = "US", ["Japan"] = "Japan", ["South_Korea"] = "ROK", ["RoC"] = "ROC", ["UK"] = "UK",
            ["Soviet"] = "Soviet", ["China"] = "China", ["North_Korea"] = "NorthKorea",
            ["Australia"] = "NATO", ["Canada"] = "NATO", ["Norway"] = "NATO", ["Denmark"] = "NATO", ["Germany"] = "NATO", ["Netherlands"] = "NATO",
            ["France"] = "NATO", ["Portugal"] = "NATO", ["Italy"] = "NATO", ["Greece"] = "NATO", ["Turkey"] = "NATO", ["Iceland"] = "US",
            ["Philippines"] = "NATO", ["Singapore"] = "NATO", ["Malaysia"] = "NATO", ["Indonesia"] = "NATO", ["Thailand"] = "NATO",
            ["DDR"] = "WarsawPact", ["Poland"] = "WarsawPact", ["Bulgaria"] = "WarsawPact", ["Romania"] = "WarsawPact", ["Czech"] = "WarsawPact",
            ["Hungary"] = "WarsawPact", ["Egypt"] = "WarsawPact", ["Syria"] = "WarsawPact", ["Vietnam"] = "WarsawPact",
        };

        // A landing's mix by the landing group's nation where its amphibious troops differ from its garrisons'; the garrison's otherwise.
        public static readonly Dictionary<string, string> Landing = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["US"] = "USMC", ["Soviet"] = "SovietNavalInfantry",
        };

        // A vehicle the campaign's year hasn't seen yet and the older one standing in for it.
        public static readonly (string Unit, int FirstYear, string StandIn)[] Substitutes =
        {
            ("usa_apc_aav7", 1973, "usa_apc_m113"),
            ("usa_car_hmmwv_tow", 1985, "usa_apc_m113"),
            ("wp_mbt_t-72a", 1973, "wp_mbt_t-55"),
            ("nato_aaa_gdf", 1973, "usa_aaa_m42"),
        };

        // The nations whose side is the West's for the generic mixes (a nation in neither list: its side's first nation's mix, Generic).
        private static readonly HashSet<string> Western = new HashSet<string>(StringComparer.Ordinal) { "US", "UK", "Japan", "Germany", "France" };

        // A garrison's mix: its nation's, else (an unknown nation) its side's first nation's, else NATO's for a western side, else Warsaw Pact's.
        public static BattalionMix GarrisonMixOf(string nation, IReadOnlyList<string> sideNations = null) => Mixes[MixId(Garrison, nation, sideNations)];

        // A landing's mix: its nation's amphibious troops (Landing), else its garrison's mix.
        public static BattalionMix LandingMixOf(string nation, IReadOnlyList<string> sideNations = null) =>
            nation != null && Landing.TryGetValue(nation, out string id) ? Mixes[id] : GarrisonMixOf(nation, sideNations);

        private static string MixId(Dictionary<string, string> table, string nation, IReadOnlyList<string> sideNations)
        {
            if (nation != null && table.TryGetValue(nation, out string id))
                return id;
            foreach (string other in sideNations ?? Array.Empty<string>())
                if (other != null && table.TryGetValue(other, out id))
                    return id;
            return sideNations?.Any(Western.Contains) == true || nation == null ? "NATO" : "WarsawPact";
        }

        // A unit as the campaign's year fields it (a stand-in for one not yet in service; itself otherwise).
        public static string InYear(string unit, int year)
        {
            foreach (var (later, first, standIn) in Substitutes)
                if (later == unit && year < first)
                    return standIn;
            return unit;
        }

        // A port's garrison by its size, in battalions: a depot working for its holder's side DepotBattalions, a naval base
        // MajorBattalions, any other (a port, an island's airfield) MinorBattalions.
        public static int GarrisonBattalions(BaseKind kind, bool depot) =>
            depot ? DepotBattalions : kind == BaseKind.NavalBase ? MajorBattalions : MinorBattalions;

        // A force of `battalions` of a mix in the campaign's `year`: each battalion's vehicles (the support ones with the first of each pair:
        // battalion 0 has the first, battalion 2 the second ...), and its support vehicles, one every SupportEvery battalions.
        public static List<List<string>> Force(BattalionMix mix, int battalions, int year)
        {
            var force = new List<List<string>>();
            for (int i = 0; i < battalions; i++)
            {
                List<string> units = mix.Each().Select(u => InYear(u, year)).ToList();
                if (mix.Support != null && i % SupportEvery == 0 && i + SupportEvery <= battalions)
                    units.Add(InYear(mix.Support, year));
                force.Add(units);
            }
            return force;
        }

        // A land unit's ground rating (the auto-resolve's ground exchange): its role's, RatingOther for one with none (a base's batteries,
        // SAM sites, its other troops) by its kind where it shows (a tank 3, guns and rockets 2, carriers and anti-aircraft guns 1).
        public static double GroundRating(string unitIni)
        {
            if (unitIni != null && Roles.TryGetValue(unitIni, out GroundRole role))
                return Ratings[role];
            string u = (unitIni ?? "").ToLowerInvariant();
            if (u.Contains("_mbt_"))
                return Ratings[GroundRole.Tank];
            if (u.Contains("_lt_") || u.Contains("_spa_") || u.Contains("mlrs"))
                return Ratings[GroundRole.Artillery];
            if (u.Contains("_apc_") || u.Contains("_ifv_") || u.Contains("_aaa_") || u.Contains("zsu") || u.Contains("spaag"))
                return Ratings[GroundRole.Carrier];
            return RatingOther;
        }

        // What is wrong with the tables themselves (none: empty): a mix without vehicles or with a unit of no role, a table naming no mix.
        public static List<string> Problems()
        {
            var problems = new List<string>();
            foreach (BattalionMix mix in Mixes.Values)
            {
                if (mix.Vehicles == null || mix.Vehicles.Length == 0 || mix.Vehicles.Any(v => v.Count <= 0 || string.IsNullOrWhiteSpace(v.Unit)))
                    problems.Add($"battalion mix \"{mix.Id}\" needs vehicles, each at least one");
                foreach (string unit in mix.Each().Concat(mix.Support != null ? new[] { mix.Support } : Array.Empty<string>()).Distinct())
                    if (!Roles.ContainsKey(unit))
                        problems.Add($"battalion mix \"{mix.Id}\": {unit} has no ground role");
            }
            foreach (var entry in Garrison.Concat(Landing))
                if (!Mixes.ContainsKey(entry.Value))
                    problems.Add($"{entry.Key} names the battalion mix \"{entry.Value}\", which isn't one");
            foreach (var (unit, first, standIn) in Substitutes)
                if (!Roles.ContainsKey(standIn) || first < 1900)
                    problems.Add($"{unit}'s stand-in {standIn} has no ground role");
            if (MinorBattalions <= 0 || MajorBattalions < MinorBattalions || DepotBattalions < MajorBattalions)
                problems.Add("garrisons by port size must grow from minor to major to depot");
            return problems;
        }

        // What is wrong against the game's units (`flags`: a unit's variants' nations; null: the game hasn't it): every vehicle of a mix one
        // the game has, and of a mix's own flag where any of the mix's vehicles has a variant of that nation (the flag is then the mix's).
        public static List<string> Problems(Func<string, IReadOnlyCollection<string>> flags)
        {
            var problems = new List<string>();
            foreach (BattalionMix mix in Mixes.Values)
                foreach (string unit in mix.Each().Concat(mix.Support != null ? new[] { mix.Support } : Array.Empty<string>()).Distinct())
                {
                    IReadOnlyCollection<string> nations = flags(unit);
                    if (nations == null || nations.Count == 0)
                        problems.Add($"battalion mix \"{mix.Id}\": {unit} isn't one of the game's land units");
                }
            foreach (var (_, _, standIn) in Substitutes)
                if (flags(standIn) is not IReadOnlyCollection<string> nations || nations.Count == 0)
                    problems.Add($"the stand-in {standIn} isn't one of the game's land units");
            return problems;
        }
    }
}
