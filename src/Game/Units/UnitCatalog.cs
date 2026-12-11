using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using SeaPower;

namespace DynamicCampaignMod.Game.Units
{
    // Unit facts for the simulation, from the game's unit files and parsed unit parameters, for the
    // campaign's year (loadouts and date-based weapons in service then).
    //
    // Aircraft, from the unit ini: [Performance] SpeedAndRange_Cruise=<mach or knots>,<range>,
    // SpeedAndRange_Loiter=<mach or knots>,<range multiplier>, MaxFuel=<kg>, RangeUnits (Km or nm);
    // [WeaponSystems] AvailableLoadouts=...; per loadout the hardpoint systems' [WeaponSystemN<Loadout>]
    // sections with ReadyUpTime/CoolDownTime in minutes (missing on some aircraft) and Station<i>=<ammo> or
    // <ammo>|<rack> (<rack>Positions in [WeaponSystemN] gives how many; containers hold several; fuel tanks:
    // ammunition ini Type=Fueltank, Fuel=<kg>). Some aircraft (Tu-95RT) have no loadouts.
    //
    // Ships: stores from ShipStores; fuel and endurance by type (the game has no ship fuel), none for nuclear
    // propulsion ([PropulsionSystemN] Type=Nuclear); named hulls from the unit's variants in service.
    internal sealed partial class UnitCatalog : IUnitCatalog, ITelegraphSteps, Battle.MissionWriter.IShipStores, Core.Sim.IDatedWeapons, IWeaponYears
    {
        // Drop tank fuel is worth a bit less than internal fuel (drag).
        private const double TankFuelEfficiency = 0.85;
        // Ships transit at Ahead Standard (telegraph 3, index 4 in the table that starts at reverse).
        private const int AheadStandard = 4;
        private const double DefaultShipKnots = 16;

        private readonly int _year;
        private readonly Dictionary<string, AircraftSpec> _aircraft = new Dictionary<string, AircraftSpec>();
        private readonly Dictionary<string, ShipSpec> _ships = new Dictionary<string, ShipSpec>();
        private readonly Dictionary<string, ShipStores> _stores = new Dictionary<string, ShipStores>();
        private readonly Dictionary<string, (string Name, AmmoCategory Category)> _ammo = new Dictionary<string, (string, AmmoCategory)>();

        public UnitCatalog(int year, Dictionary<string, Dictionary<string, string>> airWings = null, Dictionary<string, double> values = null,
                           Dictionary<string, string> loadouts = null, Dictionary<string, Dictionary<string, int>> loadoutDates = null)
        {
            _loadoutDates = loadoutDates ?? new Dictionary<string, Dictionary<string, int>>();
            _year = year;
            _weaponsYear = year;
            _airWings = airWings ?? new Dictionary<string, Dictionary<string, string>>();
            _values = values ?? new Dictionary<string, double>();
            _loadouts = loadouts ?? new Dictionary<string, string>();
        }

        // ((Game 0.9 port) Ship classes' loadouts as the campaign names them (campaign.json "loadouts"): what a
        // class sails with where no loadout is asked for, in place of the one of the year. Applied in StoresIn, the one place the
        // year's is chosen, so the class's full load, its DefaultLoadout, its ratings, pools and prices, and the missions written all
        // follow. One the class hasn't got: told once, and the year's as before.
        private readonly Dictionary<string, string> _loadouts;
        // (1.0.1 package 7) Aircraft loadouts' years as the campaign sets them (campaign.json "loadoutDates", Core/Data/LoadoutDates).
        private readonly Dictionary<string, Dictionary<string, int>> _loadoutDates;
        public Dictionary<string, Dictionary<string, int>> LoadoutDateOverrides => _loadoutDates;

        private string StartLoadout(string unitIni, IniHandler ini)
        {
            if (!_loadouts.TryGetValue(unitIni, out string named))
                return null;
            List<string> has = ShipStores.LoadoutsOf(ini).Select(l => l.Name).ToList();
            string loadout = WeaponLoad.StartLoadout(_loadouts, unitIni, has);
            if (loadout == null)
                WarnOnce("loadout:" + unitIni, $"campaign.json \"loadouts\": {unitIni} has no loadout \"{named}\" (it has: {(has.Count > 0 ? string.Join(", ", has) : "Default")}); it sails with the one of {_year}.");
            return loadout;
        }

        // (0.23.1) Units' prices and kill values as the campaign gives them (campaign.json "values": the spec's Value).
        private readonly Dictionary<string, double> _values;

        private double ValueOf(string unitIni) => _values.TryGetValue(unitIni, out double value) ? value : 0;

        // Ship classes' air wings as the campaign changes them (campaign.json "airWings").
        private readonly Dictionary<string, Dictionary<string, string>> _airWings;

        // (0.22) The wing it flies, as changed by the campaign or cut down to the aircraft it has left, and its magazine when
        // not full (Core/Sim/CarrierWings). (0.23) `whole`: its lines while whole too; PartialStrikes: a CVS with fixed-wing aircraft.
        // (0.25) `ready`: a carrier's armed flights ready on her deck, aboard in her lines and their load on top of her magazine.
        public IReadOnlyDictionary<string, string> AirWing(string unitIni, Core.State.Hull hull, bool whole = false, IReadOnlyCollection<Core.State.ParkedReady> ready = null) =>
            Core.Sim.CarrierWings.Lines(Ship(unitIni), hull, whole, ready);

        // (0.25, package I) Any other ship's aircraft as the game loads them for `variant` (Core/Sim/CarrierWings.ShipLines).
        public IReadOnlyDictionary<string, string> ShipAirGroup(string unitIni, Core.State.Hull hull, string variant) =>
            Core.Sim.CarrierWings.ShipLines(Ship(unitIni), hull, variant);

        public bool PartialStrikes(string unitIni, Core.State.Hull hull) => Core.Sim.CarrierWings.FliesJets(this, Ship(unitIni), hull);

        public IEnumerable<(string Key, string Value)> FlightDeck(string unitIni, Core.State.Hull hull, IReadOnlyCollection<Core.State.ParkedReady> ready = null) =>
            Core.Sim.CarrierWings.DeckKeys(Ship(unitIni), hull, ready == null ? null : Core.Sim.CarrierWings.ReadyLoad(this, ready));

        // The game's units by ini name (the first of its folders that has it, as a search of its list finds it), made once a
        // session from its unit data (0.22: every look-up searched the whole list: per ship, every sensor sweep, AI round and
        // map symbol). Forget makes it again (a new session; the game reloads its data with mods).
        private static Dictionary<string, (string Folder, SimpleObjectParameters Parameters)> _units;
        private static object _unitsOf;

        public static (string Folder, SimpleObjectParameters Parameters) Find(string unitIni)
        {
            UnitMetadataProvider provider = Singleton<UnitMetadataProvider>.Instance;
            provider.EnsureStart();
            if (_units == null || !ReferenceEquals(_unitsOf, provider.UnitData))
            {
                _units = new Dictionary<string, (string, SimpleObjectParameters)>();
                foreach (var entry in provider.UnitData)
                {
                    if (!_units.ContainsKey(entry.Key.Item2))
                        _units[entry.Key.Item2] = (entry.Key.Item1, entry.Value.Item2);
                }
                _unitsOf = provider.UnitData;
            }
            return unitIni != null && _units.TryGetValue(unitIni, out var found) ? found : (null, null);
        }

        public static void Forget()
        {
            _units = null;
            _unitsOf = null;
            Warned.Clear();
            // ((0.26, own ratings) Its sensors.ini and weapons.ini read again too.)
            RatingFactsReader.Forget();
        }

        // Whether the game has this unit (0.22: one it no longer has, after an update or with a mod gone, was written into
        // battles anyway: MissionWriter leaves it out; CampaignSession refuses a campaign or save that needs one).
        public bool Known(string unitIni) => Find(unitIni).Parameters != null;

        // The units of `unitInis` the game doesn't have.
        public static List<string> Unknown(IEnumerable<string> unitInis) =>
            unitInis.Where(u => !string.IsNullOrEmpty(u)).Distinct().Where(u => Find(u).Parameters == null).OrderBy(u => u).ToList();

        // Each warning once a session (0.22: some were logged on every call; 0.23: ShipStores' too).
        private static readonly HashSet<string> Warned = new HashSet<string>();

        internal static void WarnOnce(string key, string text)
        {
            if (Warned.Add(key))
                Plugin.Log.LogWarning(text);
        }

        // (Rework O1: fall back to the older SensorProfile values for that unit, and log once per class) A class whose files
        // give no search radar nor eyes (Core/Intel/SensorSuite.Usable): the campaign map sees with its flat table for it. A MISSING line, as
        // GameFacts' for what the mod looks for and doesn't find.
        private static void WarnSight(string unitIni, SightFacts sight)
        {
            if (!Core.Intel.SensorSuite.Usable(sight))
                WarnOnce("sight:" + unitIni, $"MISSING sensors of {unitIni} (no search radar nor visual sensor read): the campaign map uses its flat SensorProfile ranges.");
        }

        public string DisplayName(string unitIni) => Find(unitIni).Parameters?.DefaultName ?? unitIni;

        // The unit ini's Type=<abbreviation>,<full name> (CG, Guided Missile Cruiser) and Default=<name>,<class>.
        public static (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            SimpleObjectParameters parameters = Find(unitIni).Parameters;
            return parameters == null ? ("", "", unitIni) : (parameters._typeAbbr, parameters._typeFullName, parameters.ClassName);
        }

        // ((Rework M1g-1: the game's task force builder's "Class (year)" and its unit details) The class's first year in service (the
        // earliest of its variants', as the builder's ClassNameWithServiceYear takes it; 0 when the game gives none) and its description (the
        // unit file's own, its line breaks as written; empty when none).
        public static int ServiceYear(string unitIni)
        {
            try
            {
                var variants = Find(unitIni).Parameters?._variants;
                return variants == null ? 0 : variants.Values.Select(v => v.ServiceEntryYear).Where(y => y > 0).DefaultIfEmpty(0).Min();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        public static string Description(string unitIni)
        {
            string text = Find(unitIni).Parameters?._defaultDescription;
            return string.IsNullOrWhiteSpace(text) ? "" : text.Replace("\\r", "").Replace("\\n", "\n").Trim();
        }

        // ((Rework M1f-2: the recognition cards' speed) The class's top speed: the highest of its telegraph table (flank), 0 when the
        // game has none for it.
        public static double FlankKnots(string unitIni)
        {
            float[] telegraph = Find(unitIni).Parameters?._telegraphValuesInKnots;
            return telegraph == null || telegraph.Length == 0 ? 0 : telegraph.Max();
        }

        // Ahead Standard, from the game's telegraph table (reverse, stop, slow, half, standard, full, flank):
        // TelegraphVelocities in the unit ini, else 3/5 of MaxForwardVelocity. Submarines: submerged.
        public double ShipSpeedKnots(string unitIni)
        {
            float[] telegraph = Find(unitIni).Parameters?._telegraphValuesInKnots;
            if (telegraph == null || telegraph.Length <= AheadStandard || telegraph[AheadStandard] <= 0)
            {
                WarnOnce("speed:" + unitIni, $"No telegraph speeds for {unitIni}; using {DefaultShipKnots} kn.");
                return DefaultShipKnots;
            }
            return telegraph[AheadStandard];
        }

        // ((1.0.1 rq-speed) A task force's step on the map: Ahead Half, Standard or Full of the same table (indices 3 to 5; no Flank on the
        // map since 1.0.1); a step the table lacks sails at Ahead Standard.)
        private const int AheadHalf = 3, AheadFull = 5;

        public double ShipStepKnots(string unitIni, Core.State.SpeedStep step)
        {
            double standard = ShipSpeedKnots(unitIni);
            int index = step switch { Core.State.SpeedStep.Half => AheadHalf, Core.State.SpeedStep.Full => AheadFull, _ => AheadStandard };
            float[] telegraph = Find(unitIni).Parameters?._telegraphValuesInKnots;
            return index == AheadStandard || telegraph == null || telegraph.Length <= index || telegraph[index] <= 0 ? standard : telegraph[index];
        }

        public bool IsSubmarine(string unitIni) => Find(unitIni).Parameters?._objectType == ObjectBase.ObjectType.Submarine;

        // --- Ships ------------------------------------------------------------------------------------

        public ShipSpec Ship(string unitIni)
        {
            if (!_ships.TryGetValue(unitIni, out ShipSpec spec))
            {
                spec = LoadShip(unitIni);
                spec.Value = ValueOf(unitIni);
                // ((Custom weapons, CS-rules R1, R2) Its pools and prices a round: after its Value, which its prices are made from.)
                AddPools(spec, unitIni);
                _ships[unitIni] = spec;
            }
            return spec;
        }

        // Where the ship type keeps its ammunition (for the battle writer), in a loadout (null: the one of the year), its date-based
        // weapons named for the weapons' year.
        public ShipStores Stores(string unitIni, string loadout = null) => StoresIn(unitIni, loadout, _weaponsYear);

        // (0.25, audit F31) Its date-based weapons named for `weaponsYear` (the loadout still the one of the campaign's year).
        private ShipStores StoresIn(string unitIni, string loadout, int weaponsYear)
        {
            string key = unitIni + "|" + loadout + "|" + weaponsYear;
            if (!_stores.TryGetValue(key, out ShipStores stores))
            {
                IniHandler ini = OpenShip(unitIni);
                // ((Game 0.9 port) No loadout asked for: the one the campaign names for the class, else (null) the one of the year.)
                stores = ini == null ? new ShipStores() : ShipStores.Read(ini, _year, loadout ?? StartLoadout(unitIni, ini), weaponsYear);
                _stores[key] = stores;
            }
            return stores;
        }

        // --- Date-based weapons (0.25, audit F31) -----------------------------------------------------------
        // The game names a unit's DateBased_ weapons for the battle's date (Utils.ResolveDateBasedAmmo, the mission's year); the
        // campaign's full loads and loadouts name them for _weaponsYear, which follows the campaign's year (Core/Sim/DatedWeapons,
        // which moves the ships' stocks with it). The loadout a class sails with and the hulls in service stay those of _year.
        private int _weaponsYear;

        public int WeaponsYear => _weaponsYear;

        public void SetWeaponsYear(int year)
        {
            if (year == _weaponsYear)
                return;
            Plugin.Log.LogInfo($"Date-based weapons named for {year} (were for {_weaponsYear}).");
            _weaponsYear = year;
            // (Made again on demand: their full loads and loadouts name the weapons. The stores are kept by year.)
            _ships.Clear();
            _aircraft.Clear();
        }

        public List<(string From, string To, int Count)> Changes(string unitIni, string loadout, int fromYear, int toYear)
        {
            ShipStores before = StoresIn(unitIni, loadout, fromYear), after = StoresIn(unitIni, loadout, toYear);
            return before.Slots.Select(s => (s.Ammo, after.Slots.FirstOrDefault(a => a.WeaponSystemSection == s.WeaponSystemSection && a.Place == s.Place
                                                                                  && a.Magazine == s.Magazine && a.Index == s.Index)?.Ammo, s.Count)).ToList();
        }

        private static IniHandler OpenShip(string unitIni)
        {
            var (folder, _) = Find(unitIni);
            return Utils.openIniFile("/" + (folder ?? "vessels"), "/" + unitIni + ".ini", logErrors: false);
        }

        public string Loadout(string unitIni, string loadout) => Stores(unitIni, loadout).Loadout;

        // Magazine counts (Ammunition<i>_Count, no name: by index, so a weapon of another date can't be added),
        // mount rounds (InternalAmmoCount, with LoadedAmmunitions on a mount without a magazine) and launcher rounds
        // (LoadedAmmunitions=<ammo>,<n>) below full (Core/Data/StoreLayout.Depleted).
        // ((Custom weapons, CS-rules R10) A ship with a fit written pool by pool from what is aboard (StoreLayout.FitKeys: magazine counts by
        // index, the weapons she adds by name, launchers loaded section by section); any other unit as before, byte for byte, without asking for
        // her class's spec (a coastal battery has none).)
        public IEnumerable<(string WeaponSystem, string Key, string Value)> Depleted(string unitIni, string loadout, IReadOnlyDictionary<string, int> aboard, ShipFit fit)
        {
            ShipStores stores = Stores(unitIni, loadout);
            if (fit == null)
                return StoreLayout.Depleted(stores.Slots, aboard);
            List<StorePool> pools = Ship(unitIni).PoolsFor(loadout);
            return StoreLayout.ByPools(pools, fit) ? StoreLayout.FitKeys(stores.Slots, pools, fit, aboard) : StoreLayout.Depleted(stores.Slots, aboard);
        }

        private ShipSpec LoadShip(string unitIni)
        {
            var spec = new ShipSpec { IniName = unitIni };
            // Countermeasures (chaff, decoys, noisemakers) aren't kept in stock.
            Dictionary<string, int> Load(ShipStores stores) => stores.FullLoad()
                .Where(e => AmmoCategory(e.Key) != Core.Data.AmmoCategory.Countermeasure).ToDictionary(e => e.Key, e => e.Value);
            foreach (var entry in Load(Stores(unitIni)))
                spec.Ammo[entry.Key] = entry.Value;
            spec.DefaultLoadout = Stores(unitIni).Loadout ?? "Default";
            // Warships' other loadouts (merchants' are cargoes).
            IniHandler shipIni = unitIni.StartsWith("civ_") ? null : OpenShip(unitIni);
            List<(string Name, int Year)> loadouts = shipIni == null ? new List<(string, int)>() : ShipStores.LoadoutsOf(shipIni);
            if (loadouts.Count > 1)
            {
                foreach (var (name, year) in loadouts)
                    spec.Loadouts.Add(new ShipLoadout { Name = name, Year = year, Ammo = Load(Stores(unitIni, name)) });
            }

            var (folder, parameters) = Find(unitIni);
            // ((1.0.5 fix, a game not in English) Its type by its English line: the code the rules are written for (ShipSpec.TypeAbbr), and
            // the code and the words the nuclear test and FuelByType below read (EnglishType).
            var (typeCode, typeName) = EnglishType(folder, unitIni, parameters);
            spec.TypeAbbr = typeCode;
            IniHandler ini = Utils.openIniFile("/" + (folder ?? "vessels"), "/" + unitIni + ".ini", logErrors: false);
            if (ini != null)
            {
                spec.CostValue = ini.readValue("AI", "UnitCostValue", 3000f, performLogging: false);
                // ((0.26, own ratings) The game's capabilities: only the campaign map's submarine detection reads them, Detection.AswRated.)
                spec.GameAaw = ini.readValue("AI", "AAW_Capability", 0, performLogging: false);
                spec.GameAsuw = ini.readValue("AI", "ASuW_Capability", 0, performLogging: false);
                spec.GameAsw = ini.readValue("AI", "ASW_Capability", 0, performLogging: false);
                spec.Roles.AddRange(ini.readValue("AI", "Role", "", performLogging: false).Split(',').Select(r => r.Trim()).Where(r => r.Length > 0));
                // Size, armour and missile defences, for auto-resolve.
                spec.DisplacementT = Math.Max(10, ini.readValue("Physics", "Displacement", 3000f, performLogging: false));
                string armor = ini.readValue("General", "ArmorType", "None", performLogging: false).Trim().ToLowerInvariant();
                spec.Armor = armor.StartsWith("heavy") ? 3 : armor.StartsWith("moderate") ? 2 : armor.StartsWith("minor") ? 1 : 0;
                spec.IsMobile = ini.readValue("General", "IsMobile", "", performLogging: false).Trim().StartsWith("True", StringComparison.OrdinalIgnoreCase);
                int sensors = ini.readValue("SensorSystems", "NumberOfSensorSystems", 0, performLogging: false);
                for (int i = 1; i <= Math.Max(sensors, 30) && !spec.Ecm; i++)
                    spec.Ecm = ini.readValue($"SensorSystem{i}", "Type", "", performLogging: false).Trim().Equals("ECM", StringComparison.OrdinalIgnoreCase);
                int weapons = ini.readValue("WeaponSystems", "NumberOfWeaponSystems", 0, performLogging: false);
                for (int i = 1; i <= Math.Max(weapons, 30); i++)
                {
                    string type = ini.readValue($"WeaponSystem{i}", "Type", "", performLogging: false).Trim();
                    if (type.Equals("CIWS", StringComparison.OrdinalIgnoreCase))
                        spec.Ciws++;
                    else if (type.Equals("Chaff", StringComparison.OrdinalIgnoreCase))
                        spec.Ecm = true;
                }
                // ((0.26, auto-resolve step 7b) Its chaff rounds and their spoof chance, as the game loads its chaff launchers.)
                (spec.ChaffRounds, spec.ChaffSpoof) = RatingFactsReader.Chaff(ini, _weaponsYear);
                // ((0.26, auto-resolve 10c) Its torpedo decoys: noisemakers and a towed Nixie.)
                (spec.NoisemakerRounds, spec.NoisemakerSpoof) = RatingFactsReader.Noisemakers(ini, _weaponsYear);
                spec.TowedDecoySpoof = RatingFactsReader.TowedDecoy(ini);
            }
            bool nuclear = Nuclear(ini, typeCode);
            var (fuel, endurance) = nuclear ? (0, double.PositiveInfinity) : FuelByType(typeCode, typeName);
            spec.FuelT = fuel;
            spec.EnduranceNm = endurance;
            spec.Hulls.AddRange(Hulls(parameters));
            spec.AllHulls.AddRange(Hulls(parameters, anyYear: true));
            // ((1.0.5 fix, a game not in English) And the game's own name of each, where it is another (ShipSpec.LocalHullNames).
            foreach (var hull in spec.AllHulls)
                if (parameters?._variants != null && parameters._variants.TryGetValue(hull.Variant, out VariantInfo own) && !string.IsNullOrWhiteSpace(own.ObjectName) && own.ObjectName.Trim() != hull.Name)
                    spec.LocalHullNames[hull.Variant] = own.ObjectName.Trim();
            if (parameters?._variants != null)
                spec.Flags.AddRange(parameters._variants.Where(v => !string.IsNullOrEmpty(v.Value.Nation)).Select(v => (v.Key, v.Value.Nation)));
            // Its aircraft, as the game's flight deck reads them (FlightDeck: a variant with CustomAirGroup=True lists its
            // own, else the class's [AirGroup]); as the campaign changed them, if it did (campaign.json "airWings", 0.19.1).
            _airWings.TryGetValue(unitIni, out Dictionary<string, string> changes);
            var wings = new Dictionary<string, Dictionary<string, string>>();
            if (ini != null)
                wings[""] = AirGroupLines(ini, "AirGroup");
            IniHandler variants = parameters?._variants == null ? null
                : Utils.openIniFile("/" + (folder ?? "vessels"), "/" + unitIni + "_variants.ini", logErrors: false);
            if (variants != null)
                foreach (string variant in parameters._variants.Keys)
                {
                    if (variants.readValue(variant, "CustomAirGroup", false, performLogging: false))
                        wings[variant] = AirGroupLines(variants, variant);
                    // (A hull's own loadout, 0.20: game 0.8.3 sails a mission's ship in it only when the mission names none.)
                    string own = variants.readValue(variant, "LoadoutVariant", "", performLogging: false)?.Trim();
                    if (!string.IsNullOrEmpty(own) && own != "Default")
                        spec.VariantLoadouts[variant] = own;
                }
            if (changes != null)
            {
                foreach (string key in wings.Keys.ToList())
                    wings[key] = AirWings.Apply(wings[key], changes);
                spec.AirWingLines = wings;
            }
            // (0.22: every wing's lines, for a carrier short of aircraft to fly what it has left: Core/Sim/CarrierWings.Lines.)
            spec.WingLines = wings;
            // Its flight deck's magazine (0.22: ordnance drawn from the carrier's magazine), as the game's flight deck reads
            // it (FlightDeck.LoadFlightDeckAirgroupAndAmmo: a variant's own FlightDeck_AmmoCapacity, else the class's [FlightDeck]).
            if (ini != null)
                spec.Deck = Deck(ini, "FlightDeck");
            // (0.23) How many aircraft its flight deck takes, as FlightDeck.LoadFromInI reads it (an airbase's parked aircraft are
            // as many at most: Core/Sim/BattleFields.Parked).
            if (ini != null && ini.doesSectionExist("FlightDeck"))
            {
                spec.AircraftCapacity = ini.readValue("FlightDeck", "AircraftCapacity", 1, performLogging: false);
                VtolLaunchPoints(ini, spec);
            }
            if (variants != null)
                foreach (string variant in parameters._variants.Keys)
                    if (variants.doesSectionExist(variant) && Deck(variants, variant) is DeckMagazine own)
                        spec.HullDecks[variant] = own;
            foreach (var wing in wings)
            {
                if (wing.Key == "")
                    spec.AirGroup = AirWings.Counts(wing.Value);
                else
                    spec.HullAirGroups[wing.Key] = AirWings.Counts(wing.Value);
            }
            // (0.26, own ratings) What its own ratings are computed from (Core/Data/Ratings), in each of its loadouts; a civilian unit's
            // none (it rates nothing).
            spec.Facts = unitIni.StartsWith("civ_") ? new RatingFacts()
                : RatingFactsReader.Ship(ini, spec.Loadouts.Select(l => l.Name).Concat(new[] { spec.DefaultLoadout }), _weaponsYear);
            // ((Rework O1) What it sees with on the campaign map and how it is seen, a civilian unit's too (a merchant's
            // navigation radar and bridge); with no search radar nor eyes it keeps its flat SensorProfile ranges, said once a class.)
            spec.Sight = RatingFactsReader.Sight(ini);
            WarnSight(unitIni, spec.Sight);
            // One named ship's own (0.22, "<class> named <ship>": Midway's F-4s).
            foreach (var named in AirWings.Named(unitIni, wings, _airWings))
            {
                spec.NamedAirWingLines[named.Key] = named.Value;
                spec.NamedAirGroups[named.Key] = AirWings.Counts(named.Value);
            }
            return spec;
        }

        // (0.25, audit F68) A flight deck's launch points for a VTOL (ShipSpec.VtolVertical, VtolRolling), as the game's FlightDeck reads
        // them: [LaunchPointN] AllowedType (a list) and VTOL_AllowedLoadouts (a list; FlightDeckAircraftSupportPoint: none listed, any), N
        // from 1 to [FlightDeck] NumberOfLaunchPoints. A point for VTOL and Plane or STOL launches it rolling (LaunchTask: STOLTakeOff),
        // one for VTOL alone vertically (VTOLTakeOff).
        private static void VtolLaunchPoints(IniHandler ini, ShipSpec spec)
        {
            string[] List(string section, string key) => ini.readValue(section, key, "", performLogging: false)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            int points = ini.readValue("FlightDeck", "NumberOfLaunchPoints", 0, performLogging: false);
            for (int i = 1; i <= points; i++)
            {
                string section = "LaunchPoint" + i;
                string[] types = List(section, "AllowedType");
                bool Allows(string type) => types.Any(t => t.Equals(type, StringComparison.OrdinalIgnoreCase));
                if (!Allows("VTOL"))
                    continue;
                if (Allows("Plane") || Allows("STOL"))
                {
                    spec.VtolRolling = true;
                    continue;
                }
                spec.VtolVertical = true;
                string[] loadouts = List(section, "VTOL_AllowedLoadouts");
                if (loadouts.Length == 0)
                    spec.VtolVerticalAny = true;
                foreach (string loadout in loadouts)
                    spec.VtolVerticalLoadouts.Add(loadout);
            }
        }

        // A flight deck's magazine when full, from a section's FlightDeck_AmmoCapacity=<now>/<full> (ammunition points; "Unlimited"
        // or none: null) and FlightDeck_AccountableAmmunitionCategory_<i>=<category>,<now>/<full>, as FlightDeck.LoadFlightDeckMagazine
        // reads them (the full figure after the slash, else the one before).
        private static DeckMagazine Deck(IniHandler ini, string section)
        {
            try
            {
                if (!ini.doesSectionExist(section) || !ini.doesKeyExist(section, "FlightDeck_AmmoCapacity"))
                    return null;
                double Full(string value)
                {
                    string[] parts = (value ?? "").Split('/');
                    string text = (parts.Length > 1 ? parts[1] : parts[0]).Trim();
                    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n
                        : parts.Length > 1 && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? n : -1;
                }
                double points = Full(ini.readValue(section, "FlightDeck_AmmoCapacity", "", performLogging: false));
                if (points <= 0)
                    return null;
                var deck = new DeckMagazine { Points = points };
                int categories = ini.readValue(section, "FlightDeck_NumberOfAccountableAmmunitionCategories", 0, performLogging: false);
                for (int i = 1; i <= categories; i++)
                {
                    string[] entry = ini.readValue(section, $"FlightDeck_AccountableAmmunitionCategory_{i}", "", performLogging: false).Split(',');
                    if (entry.Length < 2 || entry[0].Trim().Length == 0)
                        continue;
                    int full = (int)Math.Round(Full(entry[1]));
                    if (full > 0 && !deck.Stores.ContainsKey(entry[0].Trim()))
                        deck.Stores[entry[0].Trim()] = full;
                }
                return deck;
            }
            catch (Exception e)
            {
                WarnOnce("deck:" + section, $"Flight deck magazine of [{section}] not read: {e.Message}");
                return null;
            }
        }

        // An air group's lines, "usn_f-14a=Squadron6,11|Squadron9,10": by aircraft, its squadrons and counts (Data/AirWings
        // counts them). Other keys of the section (a variant's name, flag, flight deck stores), commented lines and empty
        // squadrons are left out.
        private static Dictionary<string, string> AirGroupLines(IniHandler ini, string section)
        {
            var group = new Dictionary<string, string>();
            // (A ship with no aircraft has no such section: the game's IniHandler throws for a section it hasn't.)
            List<string> keys;
            try
            {
                keys = ini.GetAllKeysOfSection(section);
            }
            catch (KeyNotFoundException)
            {
                keys = null;
            }
            foreach (string key in keys ?? new List<string>())
            {
                string aircraft = key.Trim();
                if (aircraft.StartsWith("#") || !aircraft.Contains("_"))
                    continue;
                string line = ini.readValue(section, key, "", performLogging: false).Trim();
                if (AirWings.Count(line) > 0)
                    group[aircraft] = line;
            }
            return group;
        }

        // Named ships of the class: its variants ("Variant3") of the class's nation with their names
        // ("Enterprise CVN-65", short "Enterprise"); those in service in the campaign's year if any are (a unit
        // file may describe a fit of other years). `anyYear` (rework A4, ShipSpec.AllHulls): all of them, whatever their years.
        private IEnumerable<(string Variant, string Name, string Short)> Hulls(SimpleObjectParameters parameters, bool anyYear = false)
        {
            if (parameters?._variants == null)
                return Enumerable.Empty<(string, string, string)>();
            string nation = parameters._variants.TryGetValue("Default", out VariantInfo main) ? main.Nation : "";
            var named = parameters._variants
                .Where(v => v.Key != "Default" && !string.IsNullOrWhiteSpace(v.Value.ObjectName))
                .Where(v => string.IsNullOrEmpty(v.Value.Nation) || string.IsNullOrEmpty(nation) || v.Value.Nation == nation)
                .OrderBy(v => v.Value.Index)
                .ToList();
            bool InService(VariantInfo v) => (v.ServiceEntryYear <= 0 || v.ServiceEntryYear <= _year) && (v.ServiceExitYear <= 0 || v.ServiceExitYear >= _year);
            if (!anyYear && named.Any(v => InService(v.Value)))
                named = named.Where(v => InService(v.Value)).ToList();
            // ((1.0.5 fix, a game not in English) Their ENGLISH names, whatever the game's language (EnglishLine): a hull's name is how the
            // campaign finds it ("usn_cv_kitty_hawk named Constellation CV-64" in campaign.json, the hull_names.json lists, the names given
            // and sunk in a save), and the game's own name of it in Russian is "Констеллейшн CV-64": nothing matched, the ship sailed as her
            // class's Default hull, without her own air group, loadout and hull number. Read as the game reads the line
            // (SimpleObjectParameters: "<name>,<short>", the short name the name itself when there is none).)
            (string Name, string Short) NameOf(KeyValuePair<string, VariantInfo> v)
            {
                string[] english = EnglishLine(parameters._objectIniFolder, parameters._objectIniName, v.Key)?.Split(',');
                return english == null ? (v.Value.ObjectName, v.Value.ShortName) : (english[0], english.Length > 1 ? english[1] : english[0]);
            }
            var names = new HashSet<string>();
            return named.Select(v => (v.Key, Of: NameOf(v))).Where(v => !string.IsNullOrWhiteSpace(v.Of.Name) && names.Add(v.Of.Name))
                .Select(v => (v.Key, v.Of.Name.Trim(), string.IsNullOrWhiteSpace(v.Of.Short) ? v.Of.Name.Trim() : v.Of.Short.Trim()))
                .ToList();
        }

        // A nuclear-powered ship: [MainPowerSystem] Type=Nuclear (some units also say it on a propulsion system), or its type code CVN, CGN,
        // DLGN, SSN, SSBN, SSGN ... ((Campaign editor 1.1, P2a) One rule for LoadShip and the editor's facts, UnitCatalog.Editor.)
        private static bool Nuclear(IniHandler ini, string typeAbbr)
        {
            bool nuclear = false;
            if (ini != null)
            {
                nuclear = ini.readValue("MainPowerSystem", "Type", "", performLogging: false).Trim().Equals("Nuclear", StringComparison.OrdinalIgnoreCase);
                int propulsion = ini.readValue("PropulsionSystems", "NumberOfPropulsionSystems", 0, performLogging: false);
                for (int i = 1; i <= propulsion && !nuclear; i++)
                    nuclear = ini.readValue($"PropulsionSystem{i}", "Type", "", performLogging: false).Trim().Equals("Nuclear", StringComparison.OrdinalIgnoreCase);
            }
            string abbreviation = (typeAbbr ?? "").ToUpperInvariant();
            return nuclear || abbreviation.EndsWith("N") && (abbreviation.StartsWith("CV") || abbreviation.StartsWith("CG") || abbreviation.StartsWith("DLG") || abbreviation.StartsWith("SS"))
                   || abbreviation == "SSBN" || abbreviation == "SSGN";
        }

        // ((1.0.5 fix, a game not in English) A unit's line in the game's ENGLISH names file, for what the mod decides or identifies by it.
        // The game fills a unit's type and its hulls' names from the PLAYER'S language (SimpleObjectParameters.InitializeSimpleParameters:
        // language_<current>/<names file>, English only where that file lacks the unit): Ticonderoga's "CG,Missile Cruiser" is
        // "РКР,Ракетный крейсер" in Russian and "CG,Lenkwaffenkreuzer" in German. The mod's rules are written for the English codes and
        // words (UnitCategories.OfShip, FuelByType, BattlePictures.SmallCraftTypes) and its data names ships in English, so in another
        // language ships fell out of their categories (a Russian game had 1 carrier class of 11, no submarine, no warship for a sea lane),
        // took the default fuel and range, and named ships lost their hulls. The game's own AI reads the English line for the same reason
        // (AI.IsRetreatAfterWeaponsExpendedBoat). The file is the one the game has already merged and keeps (a dictionary look-up).
        // Null in an English game (the game's own values ARE the English ones: nothing changes there), and where the English file has no
        // such line (a modded unit with a translated names file only): the caller keeps the game's value, as before.)
        private static string EnglishLine(string folder, string unitIni, string key)
        {
            if (unitIni == null || Singleton<LanguageResourceHandler>.Instance.Language == "en")
                return null;
            string file = folder == "vessels" ? "vessel_names" : folder == "land_units" ? "land_units_names" : folder == "biologic" ? "biologic_names"
                : folder == "aircraft" ? "aircraft_names" : null;
            if (file == null)
                return null;
            string line = LocalizationLoader.OpenVirtualLocalizationFile("language_en", file, file)?.readValue(unitIni, key, "", performLogging: false);
            return string.IsNullOrWhiteSpace(line) || line.StartsWith("MISSING", StringComparison.OrdinalIgnoreCase) ? null : line;
        }

        // Its type's code and name in English ("CG", "Missile Cruiser"), split as the game splits the line (the name the code itself when
        // the line has no comma); the game's own, localised pair where there is no English line. For RULES; a label shows TypeOf's.
        private static (string Abbreviation, string Type) EnglishType(string folder, string unitIni, SimpleObjectParameters parameters)
        {
            string[] english = EnglishLine(folder, unitIni, "Type")?.Split(',');
            return english == null ? (parameters?._typeAbbr ?? "", parameters?._typeFullName ?? "") : (english[0], english.Length > 1 ? english[1] : english[0]);
        }

        // Bunkers (t) and range at Ahead Standard (nm) of conventionally powered ships, by type.
        private static (double FuelT, double EnduranceNm) FuelByType(string abbreviation, string type)
        {
            string a = abbreviation.ToUpperInvariant(), t = type.ToLowerInvariant();
            bool Is(params string[] words) => words.Any(w => t.Contains(w));
            if (a.StartsWith("SS") || Is("submarine"))
                return (300, 8000);
            if (a.StartsWith("A") && (Is("oiler", "replenishment", "tanker", "ammunition", "supply", "store")))
                return (10000, 10000);
            if (a.StartsWith("CV") || Is("aircraft carrier"))
                return (7500, 8000);
            if (Is("helicopter carrier", "aviation cruiser", "amphibious", "landing", "dock", "command ship"))
                return (2000, 8000);
            if (a.StartsWith("C") || Is("cruiser"))
                return (1500, 6000);
            if (a.StartsWith("DD") || Is("destroyer"))
                return (1000, 5000);
            if (a.StartsWith("FF") || a.StartsWith("DE") || Is("frigate", "escort"))
                return (600, 4500);
            if (Is("corvette", "patrol ship", "submarine chaser", "minesweeper", "minehunter"))
                return (200, 2500);
            if (Is("fast attack", "missile boat", "torpedo boat", "patrol boat", "gunboat"))
                return (50, 800);
            return (800, 4500);
        }

        // --- Ammunition -------------------------------------------------------------------------------

        public string AmmoName(string ammo) => AmmoInfo(ammo).Name;

        private readonly Dictionary<string, WeaponSpec> _weapons = new Dictionary<string, WeaponSpec>();

        // A weapon as auto-resolve fights it, from its ammunition file (WeaponSpec). Unreadable: its category only, no use.
        public WeaponSpec Weapon(string ammo)
        {
            if (string.IsNullOrEmpty(ammo))
                return new WeaponSpec { Key = ammo };
            if (_weapons.TryGetValue(ammo, out WeaponSpec weapon))
                return weapon;
            weapon = new WeaponSpec { Key = ammo, Category = AmmoCategory(ammo) };
            try
            {
                IniHandler ini = Utils.openIniFile("/ammunition", "/" + ammo + ".ini", logErrors: false);
                if (ini != null)
                {
                    string Clean(string value) => (value ?? "").Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
                    var targets = new[] { Clean(ini.readValue("General", "TargetType", "", performLogging: false)),
                                          Clean(ini.readValue("General", "SecondaryTargetType", "", performLogging: false)) };
                    string[] cannot = Clean(ini.readValue("General", "CanNotAttackTypes", "", performLogging: false)).Split(',').Select(t => t.Trim()).ToArray();
                    bool unaimed = weapon.Category == Core.Data.AmmoCategory.Gun || weapon.Category == Core.Data.AmmoCategory.Bomb || weapon.Category == Core.Data.AmmoCategory.Rocket;
                    weapon.Primary = targets[0];
                    weapon.Aaw = targets.Contains("AAW");
                    weapon.Asuw = targets.Contains("ASuW") && !cannot.Contains("Vessel");
                    weapon.Asw = targets.Contains("ASW") && !cannot.Contains("Submarine");
                    weapon.Land = targets.Contains("ASuW") && (unaimed || Clean(ini.readValue("General", "LandAttackCapability", "", performLogging: false)).Length > 0);
                    // ((Package J) Its land-attack kinds as the game reads them (AmmunitionParameters: "All" is Installation
                    // and Mobile; ShoreTargetsOnly alone adds both).)
                    string[] landAttack = Clean(ini.readValue("General", "LandAttackCapability", "", performLogging: false)).Split(',')
                        .Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
                    bool all = landAttack.Any(t => t.Equals("All", StringComparison.OrdinalIgnoreCase));
                    weapon.ShoreTargetsOnly = landAttack.Any(t => t.Equals("ShoreTargetsOnly", StringComparison.OrdinalIgnoreCase));
                    weapon.LandInstallation = all || landAttack.Any(t => t.Equals("Installation", StringComparison.OrdinalIgnoreCase))
                                              || landAttack.Length == 1 && weapon.ShoreTargetsOnly;
                    // ((0.26, auto-resolve step 8) Installations only: never at a mobile unit ashore.)
                    weapon.LandInstallationOnly = landAttack.Length > 0 && !all && !(landAttack.Length == 1 && weapon.ShoreTargetsOnly)
                                                  && !landAttack.Any(t => t.Equals("Mobile", StringComparison.OrdinalIgnoreCase));
                    double range = ini.readValue("Guidance", "MaxLaunchRange", 0f, performLogging: false);
                    if (range <= 0)
                        range = ini.readValue("Physics", "MaxRange", 0f, performLogging: false) / 1852.0;
                    if (range <= 0)
                        // A torpedo's reach: its fuel's at its slowest setting (SpeedSettingRanges, nautical miles).
                        range = Clean(ini.readValue("Guidance", "SpeedSettingRanges", "", performLogging: false)).Split(',')
                            .Select(r => double.TryParse(r.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double nm) ? nm : 0).DefaultIfEmpty(0).Max();
                    weapon.RangeNm = range;
                    // (0.23) The nearest it can be fired from: [Guidance] MinLaunchRange nm, as the game reads it for all but shells
                    // (AmmunitionParameters: 0 for a projectile). Stand-off weapons logged once: the in-game check of what was read.
                    weapon.MinRangeNm = weapon.Category == Core.Data.AmmoCategory.Gun ? 0 : Math.Max(0, ini.readValue("Guidance", "MinLaunchRange", 0f, performLogging: false));
                    if (weapon.MinRangeNm >= 10)
                        Plugin.Log.LogInfo($"Weapon {ammo}: fired from {weapon.MinRangeNm:0.#} to {weapon.RangeNm:0.#} nm");
                    weapon.SpeedKnots = ini.readValue("Guidance", "MaxVelocity", 0f, performLogging: false);
                    // (Allied battle AI, package 2) Its seeker, for the allies' keep-clear rule
                    // (Core/BattleAI/KeepClear): where it switches on and how far it sees, from its file's [Guidance] figures read with
                    // AmmunitionParameters' defaults (TerminalApproachDist float.MaxValue, MaxLaunchRange 40), by the game's rule
                    // (WeaponSpec.SeekerOf: a semi-active round's passive range, a launcher-guided or TV-homing round's early switch-on;
                    // BattleSession.SeekerOnNm, the same rule on the game's own parameters).
                    (weapon.SeekerOnNm, weapon.SeekerNm) = Core.Data.WeaponSpec.SeekerOf(
                        ini.readValue("Guidance", "TerminalApproachDist", float.MaxValue, performLogging: false),
                        ini.readValue("Guidance", "SeekerActiveRange", 0f, performLogging: false), ini.readValue("Guidance", "SeekerPassiveRange", 0f, performLogging: false),
                        ini.readValue("Guidance", "MidCourseCorrection", 0, performLogging: false), ini.readValue("Guidance", "GuidanceType", 0, performLogging: false),
                        ini.readValue("Guidance", "MaxLaunchRange", 40f, performLogging: false));
                    weapon.Power = ini.readValue("WarheadData", "Power", 0f, performLogging: false);
                    if (weapon.Power <= 0)
                        weapon.Power = WeaponSpec.UsualPower(weapon.Category);
                    weapon.GunKill = Core.Data.GunKills.Of(ammo, ini.readValue("WarheadData", "KillProbability", 0f, performLogging: false));   // (Game 0.9: eleven main guns' shells lost the key. GunKills.)
                    weapon.AirLaunched = Clean(ini.readValue("General", "AirLaunched", "", performLogging: false)).Equals("True", StringComparison.OrdinalIgnoreCase);
                    weapon.SeaSkimming = Clean(ini.readValue("Guidance", "SeaSkimmingAlt", "", performLogging: false)).Length > 0;
                    // (0.25, Battle AI package J) An anti-radiation missile: GuidanceType 4 (AntiRadiationHoming, the game's index), or its
                    // land- or vessel-attack guidance so (AmmunitionParameters' LandAttackGuidanceType, VesselAttackGuidanceType: -1 none).
                    const int AntiRadiationHoming = 4;
                    weapon.AntiRadiation = weapon.Category == Core.Data.AmmoCategory.Missile
                                           && (ini.readValue("Guidance", "GuidanceType", 0, performLogging: false) == AntiRadiationHoming
                                               || ini.readValue("Guidance", "LandAttackGuidanceType", -1, performLogging: false) == AntiRadiationHoming
                                               || ini.readValue("Guidance", "VesselAttackGuidanceType", -1, performLogging: false) == AntiRadiationHoming);
                    // (0.22) What it costs a carrier's magazine, as the game's flight deck counts a loadout (SimpleObjectParameters:
                    // its SupplyCategory's round, else its AmmoPoints, 0 when none).
                    string category = Clean(ini.readValue("General", "SupplyCategory", "", performLogging: false));
                    weapon.SupplyCategory = category.Length > 0 ? category : null;
                    weapon.AmmoPoints = ini.readValue("General", "AmmoPoints", 0f, performLogging: false);
                    // (0.26, own ratings) Its guidance, an ASROC's type and a sonobuoy's sonar, for the ratings.
                    RatingFactsReader.Weapon(ini, weapon);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Weapon {ammo} not read for auto-resolve: {e.Message}");
            }
            _weapons[ammo] = weapon;
            return weapon;
        }

        public AmmoCategory AmmoCategory(string ammo) => AmmoInfo(ammo).Category;

        private (string Name, AmmoCategory Category) AmmoInfo(string ammo)
        {
            if (string.IsNullOrEmpty(ammo))
                return ("", Core.Data.AmmoCategory.Other);
            if (_ammo.TryGetValue(ammo, out var info))
                return info;
            Ammunition.Type type = Ammunition.Type.Unknown;
            string name = null;
            if (Singleton<UnitMetadataProvider>.Instance.AmmunitionData.TryGetValue(ammo, out AmmunitionSimpleParameters parameters))
            {
                type = parameters._type;
                name = parameters.DisplayedName;
            }
            else
            {
                IniHandler ini = Utils.openIniFile("/ammunition", "/" + ammo + ".ini", logErrors: false);
                if (ini != null)
                    type = ini.readValue("General", "Type", Ammunition.Type.Unknown);
            }
            // Every weapon named the one way, the game's: its language entry first, then the unit data's name, then its key.
            string named = LanguageName(ammo);
            if (named != null)
                name = named;
            else if (string.IsNullOrWhiteSpace(name) || name == "MISSING TEXT")
                name = UnitNames.Readable(ammo);
            info = (name, Category(type));
            _ammo[ammo] = info;
            return info;
        }

        // A weapon's name as the game shows it (its AmmunitionNameConverter): from the game's virtual language file
        // (language_<lang>/ammunition_names.ini merged with other mods' ammunition_names files; entries
        // <key>=<designation>,<nickname>,<type>,<description>), with the player's NATO-names option applied
        // (game 0.8.3: LocalizationLoader.ApplyNatoWeaponName, by OptionsManager.UseNatoWeaponNames;
        // native names before), as "Designation (Nickname)": "AGM-84C (Harpoon)", "Mk-82". Null if
        // there is no entry. (Names are cached for the session: a change of language mid-campaign shows on the next.)
        private static string LanguageName(string ammo)
        {
            IniHandler names = LocalizationLoader.OpenVirtualLocalizationFile("language_" + Singleton<LanguageResourceHandler>.Instance.Language, "ammunition_names", "ammunition_names");
            string entry = names?.readValue("AmmunitionNames", ammo, "", performLogging: false);
            if (string.IsNullOrWhiteSpace(entry) || entry == "MISSING TEXT")
                return null;
            string[] parts = LocalizationLoader.ApplyNatoWeaponName(names, ammo, entry.Split(','));
            string designation = parts.Length > 0 ? parts[0].Trim() : "", nickname = parts.Length > 1 ? parts[1].Trim() : "";
            if (designation.Length == 0)
                return null;
            return nickname.Length > 0 ? $"{designation} ({nickname})" : designation;
        }

        private static AmmoCategory Category(Ammunition.Type type) => type switch
        {
            Ammunition.Type.Missile => Core.Data.AmmoCategory.Missile,
            Ammunition.Type.Torpedo => Core.Data.AmmoCategory.Torpedo,
            Ammunition.Type.ASROC or Ammunition.Type.RBU or Ammunition.Type.AirDepthCharge => Core.Data.AmmoCategory.AntiSubmarine,
            Ammunition.Type.Bomb or Ammunition.Type.Cluster => Core.Data.AmmoCategory.Bomb,
            Ammunition.Type.AerialRocket or Ammunition.Type.MLRS => Core.Data.AmmoCategory.Rocket,
            Ammunition.Type.Projectile => Core.Data.AmmoCategory.Gun,
            Ammunition.Type.Sonobuoy => Core.Data.AmmoCategory.Sonobuoy,
            Ammunition.Type.Chaff or Ammunition.Type.Noisemaker => Core.Data.AmmoCategory.Countermeasure,
            _ => Core.Data.AmmoCategory.Other,
        };

        // --- Aircraft ---------------------------------------------------------------------------------

        public AircraftSpec Aircraft(string unitIni)
        {
            if (!_aircraft.TryGetValue(unitIni, out AircraftSpec spec))
            {
                spec = LoadAircraft(unitIni);
                spec.Value = ValueOf(unitIni);
                _aircraft[unitIni] = spec;
            }
            return spec;
        }

        // ((0.25, Battle AI package K) Whether the aircraft carries an offensive jammer: one of its [SensorSystemN] of
        // Type ECM whose system the game takes for Offensive or Universal (the game's code, 0.8.5: SensorSystemECM.LoadFromInI makes
        // new ECMParameters(SystemName), its type from the system's EcmRecord). A system the game can't read: none.)
        private static bool OffensiveJammer(IniHandler ini, string unitIni)
        {
            int sensors = ini.readValue("SensorSystems", "NumberOfSensorSystems", 0, performLogging: false);
            for (int i = 1; i <= Math.Max(sensors, 30); i++)
            {
                string section = $"SensorSystem{i}";
                if (!ini.readValue(section, "Type", "", performLogging: false).Trim().Equals("ECM", StringComparison.OrdinalIgnoreCase))
                    continue;
                string system = ini.readValue(section, "SystemName", "", performLogging: false).Trim();
                if (system.Length == 0)
                    continue;
                try
                {
                    if (new ECMParameters(system)._type != ECMParameters.ECMType.Defensive)
                        return true;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Reading the ECM {system} of {unitIni} failed ({e.GetBaseException().Message}); not taken for a jammer.");
                }
            }
            return false;
        }

        // ((1.0.3) tools/UnitSnapshot only: every loadout the file has in Loadouts, those not in service by the year too (their LoadoutSpec.Year
        // tells), as the snapshot always held them; the tests apply the campaign's rule themselves (SnapshotCatalog's campaign view).)
        internal static bool AllLoadouts { get; set; }

        private AircraftSpec LoadAircraft(string unitIni)
        {
            string folder = Find(unitIni).Folder ?? "aircraft";
            var spec = new AircraftSpec { IniName = unitIni, DisplayName = DisplayName(unitIni) };
            spec.Helicopter = Find(unitIni).Parameters?._objectType == ObjectBase.ObjectType.Helicopter;
            // ((1.0.1 package 6) Its first year in service, as the task force builder takes it: the game master brings only types in service.)
            spec.Year = ServiceYear(unitIni);
            IniHandler ini = Utils.openIniFile("/" + folder, "/" + unitIni + ".ini", logErrors: false);
            if (ini == null)
            {
                Plugin.Log.LogWarning($"No unit file for aircraft {unitIni}; using default performance.");
                spec.Loadouts.Add(new LoadoutSpec { Name = "Default" });
                return spec;
            }

            // (0.23) Its size, as the game's SimpleAircraftParameters reads it.
            string size = ini.readValue("General", "Size", "", performLogging: false).Trim();
            spec.Large = size.Equals("Large", StringComparison.OrdinalIgnoreCase) || size.Equals("VeryLarge", StringComparison.OrdinalIgnoreCase);
            // (0.25, audit F68) A VTOL's range after a vertical take-off, as AircraftLoader reads it (Core/Data/AircraftSpec.VtolRangeFactor).
            // (Its [Performance] SpeedAndRange_Cruise is read as the game reads it too: IniHandler keeps a key's first line, the Yak-38's
            // 500 nm, not the 320 written after VTOL_RangeMultiplier.)
            if (ini.readValue("General", "UnitType", "", performLogging: false).Trim().Equals("VTOL", StringComparison.OrdinalIgnoreCase))
            {
                spec.Vtol = true;
                double vtol = ini.readValue("Performance", "VTOL_RangeMultiplier", 0.8f, performLogging: false);
                spec.VtolRangeFactor = vtol > 0.99 || vtol <= 0 ? 0.8 : vtol;
            }
            bool km = ini.readValue("Performance", "RangeUnits", "", performLogging: false).Trim() == "Km";
            (double cruiseSpeed, double cruiseRange) = Pair(ini.readValue("Performance", "SpeedAndRange_Cruise", "0.8,1000", performLogging: false));
            (double loiterSpeed, double loiterFactor) = Pair(ini.readValue("Performance", "SpeedAndRange_Loiter", "0.5,0.6", performLogging: false));
            // (0.24) Mach or knots, as the game reads them (AircraftSpec.KnotsOf): the E-2C gives knots.
            spec.CruiseKnots = AircraftSpec.KnotsOf(cruiseSpeed);
            spec.CruiseRangeNm = km ? cruiseRange / 1.852 : cruiseRange;
            spec.LoiterKnots = Math.Max(100, AircraftSpec.KnotsOf(loiterSpeed));
            spec.LoiterRangeFactor = loiterFactor > 0 ? loiterFactor : 0.6;
            double internalFuel = ini.readValue("Performance", "MaxFuel", 0f, performLogging: false);
            spec.Roles.AddRange(ini.readValue("AI", "Role", "", performLogging: false)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim()));
            spec.CostValue = ini.readValue("AI", "UnitCostValue", 0f, performLogging: false);
            spec.Jammer = OffensiveJammer(ini, unitIni);
            // (0.26, own ratings) Its sensors, for its ASW rating: a dipping sonar, MAD.
            spec.Sensors = RatingFactsReader.Sensors(ini);
            // ((0.26, auto-resolve step 7b) Its chaff and flare dispenser.)
            (spec.ChaffRounds, spec.ChaffSpoof) = RatingFactsReader.Chaff(ini, _weaponsYear);
            // ((0.26, step 7b) Its radar cross-section and the game's burn-through ratio, for an escort's jamming over it.)
            spec.RcsM2 = RatingFactsReader.Rcs(ini, 10);
            spec.BurnThroughRatio = RatingFactsReader.BurnThroughRatio();
            // ((Rework O1) What it sees with on the campaign map (its radar, an AEW one too, and its eyes) and how far it is
            // identified; its RCS as above.)
            spec.Sight = RatingFactsReader.Sight(ini);
            spec.Sight.RcsM2 = spec.RcsM2;
            WarnSight(unitIni, spec.Sight);

            int systems = ini.readValue("WeaponSystems", "NumberOfWeaponSystems", 0, performLogging: false);
            string[] available = ini.readValue("WeaponSystems", "AvailableLoadouts", "", performLogging: false)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
            // ((1.0.3) Each loadout read with its year without the table, for WeaponDates.Offered.)
            var read = new List<(LoadoutSpec Loadout, int Unheld)>();
            foreach (string name in available)
            {
                // A loadout spans the hardpoint systems (WeaponSystem1<name>, WeaponSystem2<name>, ...): the
                // slowest ready-up/cool-down counts, weapons and tanks on all of them add up.
                // ((1.0.1 loadouts) And its year, as the game's loader reads it: Utils, LoadoutDate_<name> in [WeaponSystems].)
                var loadout = new LoadoutSpec { Name = name, Year = ini.readValue("WeaponSystems", "LoadoutDate_" + name, 0, performLogging: false) };
                int readyUp = 0, coolDown = 0;
                double tankFuel = 0;
                for (int j = 1; j <= systems; j++)
                {
                    string system = $"WeaponSystem{j}", section = system + name;
                    if (!ini.doesSectionExist(section))
                        continue;
                    readyUp = Math.Max(readyUp, ini.readValue(section, "ReadyUpTime", 0, performLogging: false));
                    coolDown = Math.Max(coolDown, ini.readValue(section, "CoolDownTime", 0, performLogging: false));
                    int declared = ini.readValue(system, "NumberOfStations", 0, performLogging: false);
                    int stations = declared > 0 ? declared : 40;
                    for (int i = 1; i <= stations; i++)
                    {
                        string[] station = ini.readValue(section, $"Station{i}", "", performLogging: false).Split('|');
                        // (0.25, audit F31: for the weapons' year, as the battle names them.)
                        string ammo = ShipStores.Resolve(ini, station[0], _weaponsYear);
                        if (ammo.Length == 0)
                            continue;
                        int count = station.Length > 1
                            ? Math.Max(1, ini.readValue(system, station[1].Trim() + "Positions", "", performLogging: false).Split('|').Length)
                            : 1;
                        IniHandler weapon = Utils.openIniFile("/ammunition", "/" + ammo + ".ini", logErrors: false);
                        double tank = TankFuel(weapon);
                        if (tank > 0)
                            tankFuel += count * tank;
                        else if (WeaponType(weapon).Equals("container", StringComparison.OrdinalIgnoreCase) && weapon.doesSectionExist("Ammunition"))
                            Add(loadout.Weapons, weapon.readValue("Ammunition", "Ammunition", "", performLogging: false).Trim(),
                                count * weapon.readValue("Ammunition", "NumberOfAttachments", 1, performLogging: false));
                        else
                            Add(loadout.Weapons, ammo, count);
                    }
                }
                // ((1.0.1 package 5, item 13) A missile hung here is air-launched whatever its file says, but only where an
                // aircraft's loadout is judged (SupplyClasses.Of/ByClass `aircraft`): the shared cached weapon is never changed, so a ship's launcher
                // of the same missile keeps its class and ratings whichever unit loaded first.)
                if (readyUp > 0)
                    loadout.ReadyUpMinutes = readyUp;
                if (coolDown > 0)
                    loadout.CoolDownMinutes = coolDown;
                if (internalFuel > 0)
                    loadout.RangeFactor = 1 + TankFuelEfficiency * tankFuel / internalFuel;
                loadout.FuelKg = internalFuel + tankFuel;
                int unheld = LoadoutDates.YearOf(_loadoutDates, unitIni, name, loadout.Year);
                // ((1.0.1 1972 anachronisms) Not in service before the year of a weapon the campaign holds back (Core/Data/WeaponDates: a Harpoon
                // before 1977), whatever its LoadoutDate. ((1.0.3) A weapon whose entry sets its loadouts' year, the table's alone: a HARM loadout
                // in 1985 is allowed.)
                loadout.Year = WeaponDates.LoadoutYear(loadout.Year, loadout.Weapons.Keys);
                // ((1.0.1 package 7) The campaign's own year for it, when it sets one: campaign.json "loadoutDates".)
                loadout.Year = LoadoutDates.YearOf(_loadoutDates, unitIni, name, loadout.Year);
                read.Add((loadout, unheld));
            }
            // ((1.0.3) Only those in service by the year the catalogue names its weapons for
            // (the campaign's: Core/Sim/DatedWeapons.Follow) are its loadouts, so that every path offers only them; the rest are LaterLoadouts
            // (Core/Data/WeaponDates.Offered). Before, a 1972 P-3C's Harpoon loadouts stayed among them, left out only where a path asked. A type
            // with none in service at all keeps every one as before (nothing to fly instead), and the unit snapshot keeps every one (AllLoadouts).)
            List<LoadoutSpec> offered = WeaponDates.Offered(read, _weaponsYear, out List<LoadoutSpec> later);
            if (AllLoadouts || offered.Count == 0)
                spec.Loadouts.AddRange(read.Select(r => r.Loadout));
            else
            {
                spec.Loadouts.AddRange(offered);
                spec.LaterLoadouts = later;
            }
            if (spec.Loadouts.Count == 0)
                spec.Loadouts.Add(new LoadoutSpec { Name = "Default", FuelKg = internalFuel });
            // (0.25, Red Tide's allied air forces) Its squadrons' nations, named as the game's flight deck names them
            // (FlightDeck.LoadAircraftData: [Default], then Squadron1 to NumberOfSquadrons), so that an aircraft of another nation
            // flies that nation's squadron in a battle (AircraftSpec.SquadronOf).
            IniHandler squadrons = Utils.openIniFile("/" + folder, "/" + unitIni + "_squadrons.ini", logErrors: false);
            if (squadrons != null)
            {
                if (squadrons.doesSectionExist("Default"))
                    spec.Squadrons.Add(("Default", squadrons.readValue("Default", "Nation", "", performLogging: false).Trim()));
                int count = squadrons.readValue("General", "NumberOfSquadrons", 0, performLogging: false);
                for (int i = 1; i <= count; i++)
                    spec.Squadrons.Add(($"Squadron{i}", squadrons.readValue($"Squadron{i}", "Nation", "", performLogging: false).Trim()));
            }
            return spec;
        }

        private static void Add(Dictionary<string, int> weapons, string ammo, int count)
        {
            if (string.IsNullOrEmpty(ammo) || count <= 0)
                return;
            weapons[ammo] = (weapons.TryGetValue(ammo, out int n) ? n : 0) + count;
        }

        // The ammunition ini's type: the first section's Type=... (Fueltank, container, Missile, ...).
        private static string WeaponType(IniHandler weapon)
        {
            if (weapon == null)
                return "";
            string general = weapon.readValue("General", "Type", "", performLogging: false).Trim();
            if (general.Length > 0)
                return general;
            foreach (string s in weapon.getNamesOfAllSections())
            {
                string type = weapon.readValue(s, "Type", "", performLogging: false).Trim();
                if (type.Length > 0)
                    return type;
            }
            return "";
        }

        // Fuel in a drop tank, kg (0: not a tank).
        private static double TankFuel(IniHandler weapon)
        {
            if (weapon == null)
                return 0;
            foreach (string s in weapon.getNamesOfAllSections())
            {
                if (weapon.readValue(s, "Type", "", performLogging: false).Trim() == "Fueltank")
                    return weapon.readValue(s, "Fuel", 0f, performLogging: false);
            }
            return 0;
        }

        private static (double, double) Pair(string value)
        {
            string[] parts = value.Split(',');
            double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double a);
            double b = 0;
            if (parts.Length > 1)
                double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out b);
            return (a, b);
        }
    }
}
