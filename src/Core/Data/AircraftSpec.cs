using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    internal sealed class LoadoutSpec
    {
        public string Name;
        // Arming and refuelling before take-off, and maintenance after landing (unit ini, per loadout).
        public int ReadyUpMinutes = 30;
        public int CoolDownMinutes = 60;
        // Cruise range multiplier from drop tanks in this loadout.
        public double RangeFactor = 1;
        // What one aircraft takes from its base's stocks to fly it: weapons (ammunition ini, count; drop tanks
        // not included) and fuel (internal and tanks, kg).
        public Dictionary<string, int> Weapons = new Dictionary<string, int>();
        public double FuelKg;
        // ((1.0.1 loadouts, players: AIR OPS offered loadouts the battle's deck panel hides) The year it came into service (LoadoutDate_<name>
        // in [WeaponSystems]; 0 when the unit file gives none: always), as for a ship's (ShipLoadout.Year); the game's flight deck lists only
        // those of the mission's year or before.
        public int Year;

        public bool InService(int year) => Year <= year;
    }

    // Campaign-level performance of an aircraft type (read from its unit ini by the game adapter).
    internal sealed class AircraftSpec
    {
        public string IniName;
        public string DisplayName;
        public double CruiseKnots = 450;
        public double CruiseRangeNm = 1000;
        public double LoiterKnots = 300;
        public double LoiterRangeFactor = 0.6;
        public List<LoadoutSpec> Loadouts = new List<LoadoutSpec>();

        // ((1.0.1 loadouts) Its loadouts in service by `year` (LoadoutSpec.InService): every automatic choice (an alert line's, a
        // relief's, a front support's, the AI's) and what a field's battle magazine must cover go by these, as AIR OPS lists them.)
        public List<LoadoutSpec> LoadoutsIn(int year) => Loadouts.Where(l => l.InService(year)).ToList();
        // ((1.0.3) Its loadouts not in service by the catalogue's year, kept out of
        // Loadouts so that no path offers one (Data/WeaponDates.Offered: a 1972 P-3C's AntiShip, AntiShipHeavy and Recon, all with Harpoons):
        // known by name, so an older save's flight armed with one takes a period loadout (Sim/DatedWeapons.PeriodLoadout) and a battle's deck
        // refuses it (Game/Battle/LoadoutYears). They come back into Loadouts when the campaign's year reaches theirs (the catalogue reads its
        // aircraft again: UnitCatalog.SetWeaponsYear). (Not in the tests' unit snapshots, whose Loadouts are all the file's.)
        [Newtonsoft.Json.JsonIgnore]
        public List<LoadoutSpec> LaterLoadouts = new List<LoadoutSpec>();
        // ((1.0.1 package 6, the game master's aircraft) The type's first year in service as the game's task force builder takes it (the
        // earliest of its variants' ServiceEntryYear: Game/Units/UnitCatalog.ServiceYear); 0 when the game gives none (always in service). The
        // game master brings only types in service by the campaign's year (Rhythm.AirTypes). (Not in the tests' unit snapshots: 0 there.)
        [Newtonsoft.Json.JsonIgnore]
        public int Year;

        public bool InService(int year) => Year <= 0 || Year <= year;
        // The game's [AI] Role ("Fighter", "Bomber", "MPA", "ASW", ...) and UnitCostValue (few aircraft have one: 0).
        public List<string> Roles = new List<string>();
        public double CostValue;

        // Whether it has the game's [AI] Role `role` (any case). ((Perf: the campaign map must never chug) A plain loop: the
        // fog's sweep asks it of every flight and group, and a LINQ Any with its closure allocated each time.)
        public bool HasRole(string role) => HasRole(Roles, role);

        internal static bool HasRole(List<string> roles, string role)
        {
            for (int i = 0; i < roles.Count; i++)
                if (roles[i].Equals(role, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        // (0.23.1) The campaign's price and kill value of it (campaign.json "values"; 0: none, Scoring's formula).
        public double Value;
        // (0.23) A helicopter (the game's unit type Helicopter: a Ka-27, an SH-3), not a fixed-wing aircraft (CarrierWings.FliesJets).
        public bool Helicopter;
        // (0.25, audit F68) A VTOL (the game's [General] UnitType VTOL: the Yak-38, a Harrier) and its [Performance] VTOL_RangeMultiplier,
        // as the game's AircraftLoader reads it (0.8 when missing or above 0.99): its range after a vertical take-off from a deck (the game's
        // VTOLTakeOff: RangeInKm × it; Sim/CarrierAir.DeckRangeNm). 1 for any other.
        public bool Vtol;
        public double VtolRangeFactor = 1;
        // (0.23) A large aircraft (its [General] Size Large or VeryLarge: a Tu-16, a P-3, a transport), which the game's small
        // Soviet fighter field can't take (Sim/BattleFields.ModelOf).
        public bool Large;
        // ((0.25, Battle AI package K) An offensive jammer aboard: a [SensorSystemN] of Type ECM whose system the game
        // takes for Offensive or Universal (ECMParameters from its EcmRecord), not a defensive one only (the KA-3B has the EW role and
        // none). What a stand-off jammer must have, with the EW role.)
        public bool Jammer;
        // (0.25) Its squadrons as its _squadrons.ini gives them, "Default" then "Squadron1"... (the game's names for them), each with
        // its Nation ("" for none): the liveries a battle can give it (SquadronOf).
        public readonly List<(string Squadron, string Nation)> Squadrons = new List<(string, string)>();
        // (0.26, own ratings) Its radars, sonars (a helicopter's dipping sonar), ECM and MAD, for its ASW rating (Data/Ratings).
        public List<SensorFact> Sensors = new List<SensorFact>();
        // (0.26, auto-resolve step 7b) Its own chaff and flare dispenser (the game's one kind of round: its chaff has an IR signature as
        // well as a radar one, so it decoys IR seekers too): the rounds of its [WeaponSystemN] Type Chaff (a Tu-16P's 20 all_air_chaff_heavy)
        // and their [ECM] SpoofChance (0.6); 0 without one. Its jammers are among Sensors (Kind ECM: Type and JamChance).
        public int ChaffRounds;
        public double ChaffSpoof;
        // ((0.26, step 7b) Its radar cross-section (m², [SensorData] RCS: an A-6E 50), and the game's
        // JamToSignalBurnThroughRatio (sensors.ini [RCS], 30), for the burn-through range of the radars looking at it through an escort's
        // jamming (Countermeasures.BurnThroughNm).)
        public double RcsM2 = 10, BurnThroughRatio = 30;
        // ((Rework O1) What it sees with on the campaign map and how it is seen (Intel/SensorSuite: its radars, AEW ones
        // included, and its optics; its VisualIdentificationRange); null for a spec not read from the game's files (its SensorProfile table
        // stands in). Its RCS is RcsM2, as Sight.RcsM2.)
        public SightFacts Sight;

        // (0.25, Red Tide's allied air forces) The squadron an aircraft of `nation` flies as in a battle (its livery and serials): the
        // first of that nation's when the type's Default is another nation's (an RoC F-5E: "Squadron22"); null, the Default as
        // before, when the Default is that nation's (or has none) or the type has no squadron of it.
        public string SquadronOf(string nation)
        {
            string main = Squadrons.FirstOrDefault(s => s.Squadron == "Default").Nation;
            if (string.IsNullOrEmpty(nation) || string.IsNullOrEmpty(main) || main == nation)
                return null;
            return Squadrons.Where(s => s.Squadron != "Default" && s.Nation == nation).Select(s => s.Squadron).FirstOrDefault();
        }

        // Speed of sound at cruise altitude (~36,000 ft), to turn the ini's Mach numbers into knots.
        public const double KnotsPerMach = 573;

        // (0.24, players: a "hypersonic E-2C") A speed of a unit ini's [Performance] SpeedAndRange_* ("MachNumbers or knots"), in
        // knots: the game's rule (SimpleObjectParameters.GetAircraftTelegraphValuesInMach, AircraftLoader) is that a value above 10
        // is knots, else Mach. The E-2C's 256 was read as Mach 256, about 147,000 kn.
        public static double KnotsOf(double iniSpeed) => iniSpeed > 10 ? iniSpeed : iniSpeed * KnotsPerMach;

        // Fuel used per hour on station, in nm of cruise range. A full load lasts range * factor / loiter
        // speed hours on station, so the burn is range / that = loiter speed / factor.
        public double LoiterBurnNmPerHour => LoiterKnots / LoiterRangeFactor;

        public double RangeNm(LoadoutSpec loadout) => CruiseRangeNm * loadout.RangeFactor;

        // ((1.0.3) A name not in service yet is found among LaterLoadouts, not replaced by the first loadout: whoever arms it sees
        // its year and refuses it (AirOperations.Prepare, CarrierAir), rather than arming another in its place.)
        public LoadoutSpec Loadout(string name) => Loadouts.FirstOrDefault(l => l.Name == name) ?? LaterLoadouts.FirstOrDefault(l => l.Name == name) ?? Loadouts.First();
    }

    // A ship class's loadout: its name (Default, Early, Late, AntiShip, ...), the year it came into service
    // (LoadoutDate_<name>; 0 when the unit file gives none) and its full load.
    internal sealed class ShipLoadout
    {
        public string Name;
        public int Year;
        public Dictionary<string, int> Ammo = new Dictionary<string, int>();
    }

    // Stores and fuel of a ship type, and the named ships of its class.
    internal sealed class ShipSpec
    {
        public string IniName;
        // The game's type abbreviation (CV, DDG, FF, SSN, LHA, ...).
        public string TypeAbbr = "";
        // The game's [AI] Role: Carrier, CVS, Landing, ASW, AAW, ASuW, Merchant, ...
        public List<string> Roles = new List<string>();

        public bool HasRole(string role) => AircraftSpec.HasRole(Roles, role);
        // Full load: rounds of each ammunition aboard, in magazines and on launchers and mounts, in the loadout the
        // class sails with by default (DefaultLoadout: the latest in service by the campaign's year).
        public Dictionary<string, int> Ammo = new Dictionary<string, int>();
        public string DefaultLoadout = "Default";
        // The class's loadouts (the game's AvailableLoadouts), each with the year it came into service and its full
        // load; empty when the class has only one.
        public List<ShipLoadout> Loadouts = new List<ShipLoadout>();

        // The full load of a loadout (null or unknown: the default one).
        // (A plain loop: its lambda over `loadout` cost every call a closure, and a group's need of port asks it per ship.)
        public Dictionary<string, int> AmmoFor(string loadout)
        {
            if (loadout != null)
                foreach (ShipLoadout l in Loadouts)
                    if (l.Name == loadout)
                        return l.Ammo;
            return Ammo;
        }

        // (Custom weapons, CS-rules R1) Its pools per named loadout (by the loadout's name; a class of one loadout under DefaultLoadout), filled
        // by the catalogue; none: a class without pools (no custom weapons, priced and refitted as before R3).
        public Dictionary<string, List<StorePool>> Pools = new Dictionary<string, List<StorePool>>();
        // (Custom weapons, CS-rules R2) Points a round of each weapon the class may carry; a weapon not listed costs nothing. ((Custom weapons,
        // prices as the game's, P3-P5) The list of a loadout without its own in LoadoutRoundPrice: Data/StoreLayout.Price puts the default
        // loadout's here; the tests' catalogue sets it by hand.)
        public Dictionary<string, double> RoundPrice = new Dictionary<string, double>();
        // ((Custom weapons, prices as the game's, P3-P5) Points a round per named loadout (by the loadout's name, as Pools), made once per
        // catalogue load by Sim/Fits.LoadoutPrices: a class's price a round differs by loadout.)
        public Dictionary<string, Dictionary<string, double>> LoadoutRoundPrice = new Dictionary<string, Dictionary<string, double>>();
        // ((Custom weapons, prices as the game's, P1) A named loadout's price over the class's value (Value: the game's price of
        // its "Default" loadout), in points: the game's cost of it less its cost of "Default" (its _taskForceLoadoutCosts), her default loadout of the
        // year included. None listed: 0.)
        public Dictionary<string, int> LoadoutCost = new Dictionary<string, int>();
        // ((Custom weapons, prices as the game's, P6) The game's premium on a weapon at the campaign's year: 4 before its service entry, 2 before
        // full production. Only those above 1 are listed. It goes on the rounds beyond her standard total of the weapon only (Sim/Fits.Value).)
        public Dictionary<string, double> Premium = new Dictionary<string, double>();

        // (The tests' unit snapshots, written from these fields: left out while empty, so a snapshot made before custom weapons reads and writes back the same.)
        public bool ShouldSerializePools() => Pools.Count > 0;
        public bool ShouldSerializeRoundPrice() => RoundPrice.Count > 0;
        public bool ShouldSerializeLoadoutRoundPrice() => LoadoutRoundPrice.Count > 0;
        public bool ShouldSerializeLoadoutCost() => LoadoutCost.Count > 0;
        public bool ShouldSerializePremium() => Premium.Count > 0;

        // ((Custom weapons, prices as the game's) The key a loadout's pools and prices are kept under, as PoolsFor reads a loadout: its own name
        // for a named loadout of the class, else (null or unknown) the default one's.)
        public string LoadoutKey(string loadout)
        {
            if (loadout != null)
            {
                if (Pools.ContainsKey(loadout))
                    return loadout;
                foreach (ShipLoadout l in Loadouts)
                    if (l.Name == loadout)
                        return loadout;
            }
            return DefaultLoadout;
        }

        // ((Custom weapons, prices as the game's, P3-P5) A loadout's prices a round: its own list, else RoundPrice. (A plain lookup: asked by
        // every value of a fit.))
        public Dictionary<string, double> PricesFor(string loadout) =>
            LoadoutRoundPrice.Count > 0 && LoadoutRoundPrice.TryGetValue(LoadoutKey(loadout), out Dictionary<string, double> own) ? own : RoundPrice;

        // ((Custom weapons, prices as the game's, P1) A loadout's price over the class's value, the game's "Default" price (null:
        // her default loadout's; 0 for one not listed).)
        public int CostOver(string loadout) => LoadoutCost.Count > 0 && LoadoutCost.TryGetValue(LoadoutKey(loadout), out int over) ? over : 0;

        // (The same, over her default loadout's price: what another fit costs more or less than the one she sails in by default.)
        public int CostOverDefault(string loadout) => CostOver(loadout) - CostOver(DefaultLoadout);

        private static readonly List<StorePool> NoPools = new List<StorePool>();

        // The pools of a loadout as AmmoFor reads a loadout (null or unknown: the default one's); an empty list for a class without. (A plain
        // lookup: asked per ship by every full load of a ship with a fit.)
        public List<StorePool> PoolsFor(string loadout)
        {
            if (loadout != null && Pools.TryGetValue(loadout, out List<StorePool> own))
                return own;
            if (loadout != null)
                foreach (ShipLoadout l in Loadouts)
                    if (l.Name == loadout)
                        return NoPools;
            return Pools.TryGetValue(DefaultLoadout, out List<StorePool> main) ? main : NoPools;
        }
        // Bunkers (t) and how far they last at Ahead Standard (nm). Nuclear ships: no fuel, no limit.
        public double FuelT;
        public double EnduranceNm;
        // Ships of the class (in service at the campaign's date if any are): the game's variant (hull), its name
        // ("Enterprise CVN-65") and short name ("Enterprise").
        public List<(string Variant, string Name, string Short)> Hulls = new List<(string, string, string)>();
        // (Rework A4) Every named hull of the class's nation whatever the year, for our own name lists (Sim/HullNames): a name the
        // game has but dates out of the campaign's year (Eisenhower, 1987 by its dates, in 1985) still sails her own variant. (Not in
        // the tests' unit snapshots, written from these fields: a name of another year there is the class's Default, Renamed.)
        [Newtonsoft.Json.JsonIgnore]
        public List<(string Variant, string Name, string Short)> AllHulls = new List<(string, string, string)>();
        // ((1.0.5 fix, a game not in English) Hulls and AllHulls carry the game's ENGLISH names in every language (Game/UnitCatalog.Hulls:
        // the campaigns name ships in English). Here, by variant, the game's own name of a hull in the player's language where it differs
        // ("Китти-Хок CV-63"); empty in an English game. Only for a save made before the fix in such a game, which remembers the names it
        // gave and the names sunk in that language: the yards still take them as given (Shipyards.NameHull).
        [Newtonsoft.Json.JsonIgnore]
        public Dictionary<string, string> LocalHullNames = new Dictionary<string, string>();
        // A hull's own loadout (its variant's LoadoutVariant in the game's _variants.ini: Bunker Hill's VLS fit, a Charlie II
        // refitted), by variant (0.20); a hull named after one sails it once in service (Shipyards.HullLoadout).
        public Dictionary<string, string> VariantLoadouts = new Dictionary<string, string>();
        // Every variant of the class ("Default", "Variant3") with the nation whose flag it flies: merchants sail
        // under their side's flag.
        public List<(string Variant, string Nation)> Flags = new List<(string, string)>();
        // The aircraft it carries into battle, as the game gives them to it (a carrier's air wing, a destroyer's
        // helicopter): the class's [AirGroup], or a hull's own (CustomAirGroup in its variants). By aircraft type, how
        // many; empty without any. Played battles don't change them (a carrier starts each with its full air wing);
        // auto-resolve flies part of it (AutoResolve.AirWingShare).
        public List<(string Aircraft, int Count)> AirGroup = new List<(string, int)>();
        public Dictionary<string, List<(string Aircraft, int Count)>> HullAirGroups = new Dictionary<string, List<(string, int)>>();
        // A wing changed by the campaign (campaign.json "airWings": Data/AirWings): its lines in full, by variant ("" for the
        // class's [AirGroup]), for a played battle to give it (Game/Battle/MissionWriter); none when unchanged.
        public Dictionary<string, Dictionary<string, string>> AirWingLines;
        // One named ship's wing changed by the campaign (0.22: Midway's F-14s replaced with F-4s; campaign.json "airWings"
        // "<class> named <ship>"): its lines in full, and its aircraft, by the ship's name (Hull.Name).
        public Dictionary<string, Dictionary<string, string>> NamedAirWingLines = new Dictionary<string, Dictionary<string, string>>();
        public Dictionary<string, List<(string Aircraft, int Count)>> NamedAirGroups = new Dictionary<string, List<(string, int)>>();

        public Dictionary<string, string> AirWingLinesOf(string variant, string hullName = null) =>
            hullName != null && NamedAirWingLines.TryGetValue(hullName, out var named) ? named
            : AirWingLines == null ? null
            : variant != null && AirWingLines.TryGetValue(variant, out var lines) ? lines
            : AirWingLines.TryGetValue("Default", out var main) ? main
            : AirWingLines.TryGetValue("", out var group) ? group : null;

        // A hull's air group: the named ship's own (0.22), else its variant's own, else the class's Default variant's own (a
        // hull sailing as any of the class is written as Default when it leads), else the class's [AirGroup].
        public List<(string Aircraft, int Count)> AirGroupOf(string variant, string hullName = null) =>
            hullName != null && NamedAirGroups.TryGetValue(hullName, out var named) ? named
            : variant != null && HullAirGroups.TryGetValue(variant, out var group) ? group
            : HullAirGroups.TryGetValue("Default", out var main) ? main
            : AirGroup;

        // (0.22) Every wing's lines in full, changed by the campaign or not, by variant ("" the class's [AirGroup]): what a
        // carrier flies, for a played battle to give it with the aircraft it has left (Sim/CarrierWings.Lines). Looked up as
        // AirGroupOf.
        public Dictionary<string, Dictionary<string, string>> WingLines = new Dictionary<string, Dictionary<string, string>>();

        public Dictionary<string, string> WingLinesOf(string variant, string hullName = null) =>
            hullName != null && NamedAirWingLines.TryGetValue(hullName, out var named) ? named
            : variant != null && WingLines.TryGetValue(variant, out var lines) ? lines
            : WingLines.TryGetValue("Default", out var main) ? main
            : WingLines.TryGetValue("", out var group) ? group : null;

        // (0.22: ordnance drawn from the carrier's magazine) Its flight deck's magazine for its aircraft as the game's
        // flight deck holds it ([FlightDeck] FlightDeck_AmmoCapacity and its accountable categories; a variant's own if it has
        // one): null when it has none or an unlimited one (its aircraft then arm without counting).
        public DeckMagazine Deck;
        public Dictionary<string, DeckMagazine> HullDecks = new Dictionary<string, DeckMagazine>();

        public DeckMagazine DeckOf(string variant) => variant != null && HullDecks.TryGetValue(variant, out DeckMagazine own) ? own : Deck;

        // (0.23: allied aircraft can rearm during the battle as in the normal game) How many aircraft its
        // flight deck takes ([FlightDeck] AircraftCapacity, the game's own default 1; 0: no flight deck): an airbase's 48.
        public int AircraftCapacity;

        // (0.25, audit F68) Its flight deck's launch points for a VTOL, as the game's FlightDeck reads them ([LaunchPointN] AllowedType with
        // VTOL, of [FlightDeck] NumberOfLaunchPoints): a vertical one (VTOL but neither Plane nor STOL: the game's VTOLTakeOff, the type's
        // VTOL_RangeMultiplier on its range) takes only the loadouts of its VTOL_AllowedLoadouts (VtolVerticalLoadouts; none listed: any,
        // VtolVerticalAny); one for planes or STOL too (VtolRolling: STOLTakeOff, the full range) takes any. The Kiev: points 1 to 6 vertical
        // for AirToAir and Strike, point 7 rolling. Neither read (a test's catalogue, a deck with no VTOL point): as before 0.25.
        public bool VtolVertical, VtolVerticalAny, VtolRolling;
        public HashSet<string> VtolVerticalLoadouts = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

        // Its size and protection, for how much a hit costs it (AutoResolve.Capacity): displacement (t), the main
        // armour ([General] ArmorType: 0 none, 1 minor, 2 moderate, 3 heavy), and its missile defences: CIWS mounts
        // and an ECM suite or chaff.
        public double DisplacementT = 3000;
        public int Armor;
        // ((0.26, auto-resolve step 8) A unit ashore's [General] IsMobile (an SA-8, a ZSU-57, a tank): no installation-only weapon at it.)
        public bool IsMobile;
        public int Ciws;
        public bool Ecm;
        // (0.26, auto-resolve step 7b) Its chaff: the rounds of its chaff launchers in its default loadout ([WeaponSystemN] Type Chaff: its
        // magazine's counts, else the launcher's RoundsLoaded in weapons.ini: a Spruance's two Mk 36 SRBOC 70) and their best [ECM]
        // SpoofChance (all_ship_chaff_late 0.5); 0 without any. Not kept in stock: a ship comes into each battle with them full, as a played
        // battle gives them (UnitCatalog.LoadShip leaves countermeasures out of Ammo).
        public int ChaffRounds;
        public double ChaffSpoof;
        // ((0.26, auto-resolve 10c: decoys, Nixie on US ships, noisemakers on Soviet ones, values from the game
        // data) Its torpedo decoys, as the game loads them: NoisemakerRounds and NoisemakerSpoof, the rounds of its [WeaponSystemN] of Type
        // Noisemaker (its AssociatedMagazine's counts: a Perry's CSA Mk 2 ejector 20 ADC Mk 1) and their best [ECM] SpoofChance (ADC Mk 1 0.7;
        // wp_noisemaker's 0.7 too; the game's 0.3 for a round whose file gives none); TowedDecoySpoof, the best SpoofChance of its [DecoySystemN]
        // Countermeasure (the towed AN/SLQ-25 Nixie 0.85: Spruance, Ticonderoga, Knox, Perry, Garcia, Brooke ...). 0 without any.
        public int NoisemakerRounds;
        public double NoisemakerSpoof, TowedDecoySpoof;
        // The game's own rating of the unit ([AI]): what it is worth (UnitCostValue, which its battle AI uses to
        // pick targets) and its anti-air, anti-surface and anti-submarine capability (0-9), which Triassic's
        // prototype auto-resolve adds up. (0.26, own ratings) The game's capabilities are GameAaw/GameAsuw/GameAsw, read only by the
        // campaign map's submarine detection (Intel/Detection.AswRated, and Admiralty's route clearing through it); everything else
        // rates a unit with the mod's own (Data/Ratings, from Facts). HandAaw/HandAsuw/HandAsw are a hand-rated spec's own ratings (a test's
        // catalogue, Facts null): never read from the game's files.
        public double CostValue = 3000;
        // (0.23.1) The campaign's price and kill value of it (campaign.json "values"; 0: none, Scoring's formula).
        public double Value;
        public int GameAaw, GameAsuw, GameAsw;
        public int HandAaw, HandAsuw, HandAsw;
        // (0.26, own ratings) What its own ratings are computed from (Data/Ratings): its sensors, its weapon systems by loadout, its
        // BaseNoise; null for a spec not read from the game's files.
        public RatingFacts Facts;
        // ((Rework O1) What it sees with and how it is seen on the campaign map (Intel/SensorSuite): its radars and optics, its
        // RCS and VisualIdentificationRange; null for a spec not read from the game's files (its SensorProfile table stands in). A civilian
        // unit's too: a merchant's navigation radar is a convoy's eyes.)
        public SightFacts Sight;

        public bool Nuclear => double.IsPositiveInfinity(EnduranceNm);
        // No weapons aboard (merchants): nothing to rearm.
        public bool Unarmed => Ammo.Count == 0;
        // A merchant ship (the game's civilian "civ_ms_" units).
        public bool Merchant => IniName != null && IniName.StartsWith("civ_ms_");
    }

    // A flight deck's magazine when full (the game's FlightDeck): ammunition points (each weapon of no supply category costs
    // its [General] AmmoPoints), and rounds of each accountable category (a weapon's [General] SupplyCategory: Phoenix,
    // Harpoon, AirTorpedo, ...).
    internal sealed class DeckMagazine
    {
        public double Points;
        public Dictionary<string, int> Stores = new Dictionary<string, int>();
    }

    // What a weapon is, for grouping stocks.
    internal enum AmmoCategory
    {
        Missile,
        Torpedo,
        AntiSubmarine,
        Bomb,
        Rocket,
        Gun,
        Sonobuoy,
        Countermeasure,
        Other,
    }

    // A weapon as auto-resolve fights it, from its ammunition file: what it can be used against ([General] TargetType
    // and SecondaryTargetType: AAW, ASuW, ASW), how far (MaxLaunchRange nm, or a shell's MaxRange m), how fast
    // (MaxVelocity kn: fast missiles are harder to stop), how hard it hits ([WarheadData] Power), and for guns their
    // chance to stop a missile or a SAM's to hit (KillProbability). A torpedo without a launch range reaches as far as its
    // fuel at its slowest setting (SpeedSettingRanges); a warhead without Power has its kind's usual one (UsualPower).
    internal sealed class WeaponSpec
    {
        public string Key;
        public AmmoCategory Category = AmmoCategory.Other;
        // What it can be fired at (its TargetType or SecondaryTargetType): aircraft, ships (ASuW, less a weapon whose
        // CanNotAttackTypes has Vessel: a land-attack Tomahawk), submarines; targets ashore (ASuW with a
        // LandAttackCapability, or a gun, bomb or rocket). Primary: what it is made for (TargetType): a SAM with a secondary
        // anti-ship mode is fired at ships only when nothing better is left.
        public bool Aaw, Asuw, Asw, Land;
        public string Primary = "";
        public double RangeNm, SpeedKnots, Power;
        public double GunKill;
        // (0.23: B-52s with CALCMs died at 12 nm; strike at a distance where they can release their weapon) The
        // nearest it can be fired from ([Guidance] MinLaunchRange nm, 0 when none; a shell has none): the game's aircraft hold
        // their fire inside it. CALCM 40, Tomahawk C 20 (game 0.9.3; 40 before) as the anti-ship Tomahawk B, AS-4 and AS-6 100, Harpoon 3.5.
        public double MinRangeNm;
        // (Allied battle AI, package 2) A missile's seeker, for the allies' keep-clear rule
        // (BattleAI/KeepClear): how far from its aim it switches its seeker on ([Guidance] TerminalApproachDist nm as the game reads
        // it: Missile's terminal phase begins inside AmmunitionParameters._terminalApproachDist, a lofting round's too; no key: the
        // game's float.MaxValue, on from its launch, kept here as 10,000; a round its launcher guides on its way, MidCourseCorrection 1
        // or 3, within its seeker's range already) and how far the seeker sees (the larger of SeekerActiveRange and SeekerPassiveRange
        // nm; 0: none). Both as SeekerOf works them out. SS-N-19 30 and 35, AS-4 32 and 40, Harpoon 8 and 20, SS-N-3b 50 and 50 (game
        // 0.9.3). -1: not read (a hand-made spec, an ammunition without a file): the rule then holds.
        public double SeekerOnNm = -1, SeekerNm = -1;

        // (Allied battle AI, package 2) SeekerOnNm and SeekerNm from an ammunition file's [Guidance] figures, as
        // game 0.9.3 reads and flies them (AmmunitionParameters, Missile, BearingLaunchPrediction; Units/UnitCatalog passes the file's
        // values, tests/Core.Tests pins the result on the game's own files):
        // - `terminalApproachNm`: TerminalApproachDist (float.MaxValue without the key: on from its launch), capped at 10,000;
        // - the seeker's range: the larger of SeekerActiveRange and SeekerPassiveRange; a semi-active round's (GuidanceType 2) passive
        //   range is the smaller of TerminalApproachDist and MaxLaunchRange (`maxLaunchNm`, 40 without the key), as the game sets it
        //   whatever its file says (AmmunitionParameters: `_seekerPassiveRange = num12 * 27.559496f`): a Sea Skua's 13.5, not 20;
        // - a round its launcher guides on its way (MidCourseCorrection 1 radio command, 3 datalink) switches its seeker on within its
        //   seeker's range of the aim already (ShouldActivateMissileSeeker), a TV-homing one (GuidanceType 6) at once.
        public static (double OnNm, double SeekerNm) SeekerOf(double terminalApproachNm, double activeNm, double passiveNm, int midCourse, int guidance, double maxLaunchNm)
        {
            if (guidance == 2)
                passiveNm = System.Math.Min(terminalApproachNm, maxLaunchNm);
            double seeker = System.Math.Max(0, System.Math.Max(activeNm, passiveNm));
            double on = System.Math.Min(10000, System.Math.Max(0, terminalApproachNm));
            if (midCourse == 1 || midCourse == 3)
                on = guidance == 6 ? 10000 : System.Math.Max(on, seeker);
            return (on, seeker);
        }
        // Launched from aircraft ([General] AirLaunched), and flying a sea-skimming run ([Guidance] SeaSkimmingAlt): what sorts it
        // into its supply class (SupplyClasses.Of: an air-to-air from a surface-to-air missile, an anti-ship missile from
        // an air-to-ground one).
        public bool AirLaunched, SeaSkimming;
        // (0.25, Battle AI package J) An anti-radiation missile: its [Guidance] GuidanceType, LandAttackGuidanceType or
        // VesselAttackGuidanceType 4 (the game's AntiRadiationHoming, AmmunitionParameters.GetGuidanceTypeFromIniIndex; the game's own
        // AirStrike counts a SEAD weapon so, IsRelevantAttackWeapon): AGM-45 Shrike, AGM-88A HARM, AGM-78, AGM-122, AS-11 (Kh-58), AS-12.
        public bool AntiRadiation;
        // ((Package J) Its [General] LandAttackCapability as the game reads it (AmmunitionParameters._landAttack:
        // "All" is Installation and Mobile; ShoreTargetsOnly alone adds both): it may strike an installation (a field: the game's
        // AirStrike.IsRelevantAttackWeapon for a LandUnit not mobile), only near the shore (LandUnit.isNearShore, not known to the mod).)
        public bool LandInstallation, ShoreTargetsOnly;
        // ((0.26, auto-resolve step 8: TLAM-C never at mobile targets) Its LandAttackCapability names installations only (no
        // Mobile, no All; ShoreTargetsOnly alone counts as both, as the game reads it): never at a mobile unit ashore (ShipSpec.IsMobile).
        public bool LandInstallationOnly;
        public bool PrimaryAsuw => Primary == "ASuW";
        // (0.22) What it costs a carrier's magazine (Sim/CarrierWings, as the game's flight deck counts it): its [General]
        // SupplyCategory's round when it has one (accountable: Phoenix, Harpoon, AirTorpedo), else its AmmoPoints (0 when none).
        public double AmmoPoints;
        public string SupplyCategory;
        // (0.26, own ratings) For its rating (Data/Ratings): its [Guidance] GuidanceType (1 IR, 2 SARH, 3 ARH, 4 anti-radiation) and
        // MidCourseCorrection (3: datalink uplink); an ASROC-type weapon ([General] Type ASROC: rocket-thrown, its reach counts); a
        // sonobuoy's sonar ([OnBoardSystems] Sonar, its sensors.ini entry).
        public int GuidanceType, MidCourse;
        // ((0.26, auto-resolve 10c: torpedoes by guidance, and the game data's SeekerReliability x WarheadReliability)
        // A torpedo's [Guidance] VesselAttackGuidanceType (0 when none: its GuidanceType at ships too; a USET-80's 9, wake homing, a Mk 48's 8),
        // and the game's SeekerReliability and WarheadReliability (its default 1 when the file gives none: a straight-runner's seeker) and
        // WireCountermeasureBonus (off a decoy's spoof chance while on the wire; 0 none). A hand-made spec: 0, 1, 1, 0.
        public int VesselGuidanceType;
        public double SeekerReliability = 1, WarheadReliability = 1, WireAntiChaff;
        public bool Asroc;
        public SensorFact BuoySonar;
        // (0.26, auto-resolve step 6) Its [General] Mass (kg; 0 when none): a torpedo of WeaponExchange.HeavyweightKg (1,000) or more is a
        // heavyweight (Mk 48 1,565, 65-76 4,500, 53-65K 2,200, SET-65 1,740; not Mk 46 230 nor AT-2 980), which counts extra against ships.
        public double WeightKg;
        // (0.26, auto-resolve step 7b: countermeasures from the game data; read by Game/Units/RatingFactsReader.Weapon as the game's
        // AmmunitionParameters reads them) A missile's side of the defence:
        // - AntiChaff, AntiJam: [Guidance] AntiCountermeasuresBonus and AntiJammerBonus, taken off a decoy's SpoofChance and a jammer's
        //   JamChance (SeekerBase.CheckCountermeasureLock, ECM.tryToJamAttackingWeapon); the game's default when the file gives none is 1
        //   (immune), a hand-made spec's here 0;
        // - Evasion: [General] MissileEvasiveness (deg/s of terminal jink; CIWSDefenceBonus when it gives none, the game's default), which the
        //   game's own unit scorer takes off a CIWS's MissileInterceptChance in points (PointValueWeaponScorer.CiwsRollChance);
        // - SamDefence: [General] MissileDefenceBonus (as a share; the game divides one above 1 by 100): a SAM's chance times 1 - it
        //   (Utils.GetInterceptionChance);
        // - HomeOnJam: [Guidance] SecondaryPassiveRadarGuidanceType HomeOnJam or Full (it homes on a jammer: the game's scorer counts a
        //   jammer's chance against it at PointValueTuning.HomeOnJamJamMult);
        // - AltitudeFt: the height it comes in at, as the game's scorer takes it (ReferenceTargets.ProfileForMissile): [Guidance] TerminalAlt
        //   when above 0, else FinalFlightPhaseAlt, else SeaSkimmingAlt, else MaxLoftAlt (0: none read, no altitude effect);
        // - MinAttackFt, AltitudePenalty: a SAM's [Guidance] MinAttackAltitude (ft; 0 none) and its [WarheadData]
        //   InterceptOutOfAltitudePenalty (else ammunition/damage.ini's, else 0.4): the game's low-altitude factor on its chance;
        // - SpoofChance: a chaff round's [ECM] SpoofChance (0.3 the game's default);
        // - a pod's (a loadout's container: ALQ-119, Siren): Jam, its [SensorSystemN] ECM's best JamChance (Defensive or Universal), and
        //   ChaffRounds / ChaffSpoof, its chaff dispenser's magazine.
        // (SelfJam: a missile's own jammer, its [OnBoardSystems] ECM list's best JamChance (SS-N-12_ECM
        // 0.3, SS-N-19_ECM 0.4; 0.3 for a list whose systems give none: the game's scorer's OnboardJammerSamPkMult 0.7), which jams the SAMs
        // fired at it; 0 without one. MaxAttackKnots: a SAM's [Guidance] MaxAttackVelocity (0: none), the fastest target it engages;
        // SpeedPenalty: its InterceptSpeedPenaltyMultiplier (else ammunition/damage.ini's, 1.4), the game's speed term on its chance.)
        public double SelfJam, MaxAttackKnots, SpeedPenalty;
        // (TerminalKnots: its [Guidance] TerminalVelocity, its MaxVelocity without one (the game's _terminalVelocityInKnots):
        // the speed the defence meets it at, as the game's scorer takes it (ReferenceTargets.ProfileForMissile): AS-4 1,550 kn (max 2,400),
        // SS-N-22B 1,866. 0 for a spec not read: SpeedKnots then (DefenceKnots).)
        public double TerminalKnots;
        // (MaxAttackFt: a SAM's [Guidance] MaxAttackAltitude (ft; 0 none): above it the game's out-of-altitude cost.)
        public double MaxAttackFt;

        public double DefenceKnots => TerminalKnots > 0 ? TerminalKnots : SpeedKnots;
        public double AntiChaff, AntiJam, Evasion, SamDefence, AltitudeFt, MinAttackFt, AltitudePenalty, SpoofChance;
        public bool HomeOnJam;
        public double Jam, ChaffSpoof;
        public int ChaffRounds;

        // A warhead's Power when its file gives none.
        public static double UsualPower(AmmoCategory category) =>
            category == AmmoCategory.Torpedo ? 60 : category == AmmoCategory.Missile ? 25 : category == AmmoCategory.Bomb ? 25
            : category == AmmoCategory.AntiSubmarine ? 20 : category == AmmoCategory.Rocket ? 5 : 1;
        // Only guided weapons (missiles, torpedoes) are aimed; shells, bombs and rockets fall where they fall.
        public bool Missile => Category == AmmoCategory.Missile;
        // ((0.26, auto-resolve step 8) A weapon that attacks a submarine: TargetType ASW, not a sonobuoy (Category Sonobuoy, TargetType ASW
        // in its file too) nor a countermeasure. Before, the exchange fired a P-3's SSQ-41s as attacks, longest-ranged first, and they used up
        // its anti-submarine shots before its Mk 46s.)
        public bool AswWeapon => Asw && Category != AmmoCategory.Sonobuoy && Category != AmmoCategory.Countermeasure;
    }

    // What the simulation needs to know about unit types; implemented by the game adapter from the
    // game's unit files, and by a fixed table in the tests.
    internal interface IUnitCatalog
    {
        WeaponSpec Weapon(string ammo);
        AircraftSpec Aircraft(string unitIni);
        ShipSpec Ship(string unitIni);
        string DisplayName(string unitIni);
        double ShipSpeedKnots(string unitIni);
        bool IsSubmarine(string unitIni);
        string AmmoName(string ammo);
        AmmoCategory AmmoCategory(string ammo);
    }

    // ((1.0.1 rq-speed) The game's telegraph steps of a ship type, for a task force's step on the map (Logistics.SpeedOf): the game adapter
    // reads them from the unit's telegraph table; a catalog without it (the tests' fixed tables) sails every step at ShipSpeedKnots.)
    internal interface ITelegraphSteps
    {
        double ShipStepKnots(string unitIni, State.SpeedStep step);
    }
}
