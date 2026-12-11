using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.Data
{
    // Where a ship type keeps a round (Game/Units/ShipStores reads them from its unit file, as the game's loader does).
    internal enum StorePlace
    {
        Magazine,
        Mount,
        Launcher,
    }

    // One slot of a ship type's stores (Game/Units/ShipStores): its weapon system section, where the rounds are, its magazine (a mount's: the one
    // it is fed from; null: none, its rounds its own), Ammunition<Index> of the magazine, the weapon and its rounds.
    // ((Custom weapons, CS-rules R1) Its weapon system's SystemName and Type, the rounds a magazine slot packs to a cell (its
    // Ammunition<Index>_Density, 1 when none), and the weapons a date-based one may be by year (Dated; null: not date-based).)
    internal sealed class StoreSlot
    {
        public string WeaponSystemSection;
        public StorePlace Place;
        public string Magazine;
        public int Index;
        public string Ammo;
        public int Count;
        public string System = "";
        public string Type = "";
        public int Density = 1;
        public List<string> Dated;
        // (A magazine slot's place in the game's list of the magazine's ammunition (WeaponMagazineSystem.LoadFromInI: each
        // weapon once, in index order, those with no weapon for the year left out, those at 0 kept), which a count without a name is matched to;
        // 0: Index.)
        public int ListIndex;
        // ((1.0.1 1972 anachronisms) A weapon the campaign's year doesn't have yet (Core/Data/WeaponDates: a 1972 Lütjens' Harpoons): Count 0,
        // in no full load nor pool, and written at 0 in every mission (StoreLayout.Withhold).)
        public bool Withheld;

        public int GameIndex => ListIndex > 0 ? ListIndex : Index;
    }

    // ((Custom weapons, CS-rules R1) One weapon system section of a ship type's loadout, as the game's loader keeps it: its SystemName, its Type
    // (Missile, Torpedo, Gun, CIWS, Chaff, Noisemaker, ...) and its AssociatedMagazine (null: none).)
    internal sealed class StoreSystem
    {
        public string Section;
        public string System = "";
        public string Type = "";
        public string Magazine;
        // (The rounds on its rails (NumberOfContainers x weapons.ini NumberOfAttachments; 0: not read), for a magazine's slot
        // limit; and whether it reloads from a CampaignMagazine (the unit file's reserve, ObjectBaseLoader: a magazine the game marks
        // _isCampaignMagazine, which a mission can't set and ShipStores doesn't count): such a system is never a pool.)
        public int Rails;
        public bool CampaignMagazine;
    }

    // ((Custom weapons, CS-rules R1) What the game adapter answers about weapons while it makes a class's pools; the tests' own in theirs.)
    internal sealed class PoolRules
    {
        // The weapons the game's campaign rule allows on a system (its UnitMetadataProvider.GetCampaignCompatibleAmmo for the loadout and year;
        // `carried`: the pool's standard weapons, allowed whatever their year). None: no extra weapon.
        public Func<string, IReadOnlyCollection<string>, IEnumerable<string>> Allowed = (system, carried) => Enumerable.Empty<string>();
        // Rounds of a weapon to a cell in a magazine of this system (the game's GetLauncherCompatibleAmmoDensity; 1 when none).
        public Func<string, string, int> Density = (system, ammo) => 1;
        // The game's value of a round (PointValueAmmoPricer.GetPerRoundValue, or the fallback by supply class).
        public Func<string, double> Value = ammo => 0;
        // Whether the catalogue can name the weapon and stock it (a supply class).
        public Func<string, bool> Usable = ammo => true;
        // A countermeasure (chaff, noisemakers, decoys): never in a pool.
        public Func<string, bool> Countermeasure = ammo => false;
        // (A weapon's target type ("AAW", "ASuW", "ASW"; null: none known), and a system's slot limit for a type (the game's
        // GetLauncherTargetSlotLimit: WeaponSystemRecord.MaxSlots; -1 none, 0 the type not taken at all).
        public Func<string, string> Target = ammo => null;
        public Func<string, string, int> SlotLimit = (system, target) => -1;
        // ((1.0.1 1972 anachronisms) The campaign year the pools are made for (StorePool.Year; 0: none).)
        public int Year;
    }

    // ((Custom weapons, prices as the game's, P1-P6) What the game adapter reads for a class's prices (StoreLayout.Price); the tests' own in theirs.
    // Loadouts by their key in ShipSpec.Pools.)
    internal sealed class PriceRules
    {
        // (P2) The game's value of a round (PointValueAmmoPricer.GetPerRoundValue, or the fallback by supply class), and whether it is a torpedo.
        public Func<string, double> Value = ammo => 0;
        public Func<string, bool> Torpedo = ammo => false;
        public bool Submarine;
        // (P1) The class's price (her default loadout's), and her air hosting in points.
        public double Price, AirHosting;
        // (P1) Each named loadout's price over the class's value, the game's "Default" price (_taskForceLoadoutCosts, its own
        // less "Default"'s), her default loadout of the year included; none: 0.
        public Dictionary<string, int> LoadoutCost;
        // (P5) The game's cost shares by loadout (_taskForceAmmoCostShares); a loadout without: every weapon at the class's own multiplier.
        public Dictionary<string, Dictionary<string, int>> Shares;
        // (P5 step 2) A weapon's target type ("AAW", "ASuW", "ASW"; null: unknown).
        public Func<string, string> Target = ammo => null;
        // (P6) A weapon's premium at the campaign's year (Sim/Fits.Premium: 4, 2 or 1).
        public Func<string, double> Premium = ammo => 1;
        // The date-based alternatives of her weapons, priced too (DatedWeapons renames a fit's weapons to them).
        public IEnumerable<string> Dated;
    }

    // ((Custom weapons) The weapons' years of service, for the screens: the catalogue that knows them (Game/Units/UnitCatalog); 0 when none.)
    internal interface IWeaponYears
    {
        int AmmoYear(string ammo);
    }

    // (Custom weapons, CS-rules R1, R2, R10) A class's stores, pure: its pools made from the slots the game adapter
    // reads (Pools), their prices per round (Price), and the keys a mission writes for what a ship has aboard (Depleted as before custom weapons,
    // FitKeys pool by pool). Game/Units/UnitCatalog reads the game and calls these.
    internal static class StoreLayout
    {
        // (R1) A would-be pool whose every possible weapon is worth less than this a round to the game is not one: noisemakers and decoys.
        public const double NoValue = 0.05;

        // The weapon systems that are mounts (their rounds stay, free: never a pool).
        public static bool IsMount(string type) =>
            string.Equals(type, "Gun", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "CIWS", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "Chaff", StringComparison.OrdinalIgnoreCase);

        // ((Custom weapons, CS-rules R1) A weapon's year of service through a catalogue that knows it (0: none, or a catalogue that doesn't).)
        public static int YearOf(IUnitCatalog catalog, string ammo) => catalog is IWeaponYears years ? years.AmmoYear(ammo) : 0;

        // --- Pools (R1) ------------------------------------------------------------------------------------------------------------------

        // A loadout's pools from its weapon systems and slots (ShipStores of that loadout):
        // - one per magazine (id: the magazine's section name), unless a mount (gun, CIWS, chaff) is fed from it too: its sections the weapon
        //   systems fed from it, its cells the sum of its slots' ceil(rounds / density), its standard contents its slots in index order, the
        //   weapons the game allows on its first system (as the game's stores editor asks its first entry's system) packed at the game's density;
        // - one per system name for its launchers without a magazine (id: its first section): its sections each launcher of that name, its
        //   cells their rounds (a launcher holds a round a rail: the game's WeaponContainer has no density), its standard contents each
        //   section's in order;
        // - none where a standard weapon is a countermeasure, nor where every weapon it may hold is worth less than NoValue a round;
        // - (none for a system that reloads from a CampaignMagazine (the Kynda's SS-N-3, the Kiev's SS-N-12): the reserve is the
        //   unit file's, a mission can't set it, and her standard load stays as before custom weapons).
        // Allowed: those the rules give, less the standard ones, the unusable, the countermeasures and those worth nothing to the game.
        // (Slot limits: AddLimits.)
        public static List<StorePool> Pools(IReadOnlyList<StoreSystem> systems, IReadOnlyList<StoreSlot> slots, PoolRules rules)
        {
            // ((1.0.1 1972 anachronisms) A withheld weapon is no standard one: neither carried nor a cell.)
            slots = slots.Where(s => !s.Withheld).ToList();
            var pools = new List<StorePool>();
            var reserve = new HashSet<string>(systems.Where(s => s.CampaignMagazine).Select(s => s.Section));
            var magazines = new List<string>();
            foreach (StoreSlot slot in slots)
                if (slot.Place == StorePlace.Magazine && slot.Magazine != null && !magazines.Contains(slot.Magazine))
                    magazines.Add(slot.Magazine);
            foreach (string magazine in magazines)
            {
                List<StoreSystem> fed = systems.Where(s => s.Magazine == magazine).ToList();
                if (fed.Count == 0 || fed.Any(s => IsMount(s.Type) || s.CampaignMagazine))
                    continue;
                var pool = new StorePool { Id = magazine, Kind = PoolKind.Magazine, System = fed[0].System ?? "", Year = rules.Year };
                pool.Sections.AddRange(fed.Select(s => s.Section));
                foreach (StoreSlot slot in slots.Where(s => s.Place == StorePlace.Magazine && s.Magazine == magazine).OrderBy(s => s.Index))
                {
                    int density = Math.Max(1, slot.Density);
                    pool.Standard.Add((slot.Ammo, slot.Count));
                    pool.Cells += (slot.Count + density - 1) / density;
                    if (density > 1 && !pool.Density.ContainsKey(slot.Ammo))
                        pool.Density[slot.Ammo] = density;
                }
                AddAllowed(pool, rules, magazine: true);
                // (The game's factor for a magazine: its loads, (rails + magazine) / rails, rounded up.)
                int rails = fed.Sum(s => Math.Max(0, s.Rails)), stock = pool.Standard.Sum(s => s.Rounds);
                AddLimits(pool, rules, rails <= 0 ? 1 : Math.Max(1, (rails + stock + rails - 1) / rails));
                if (Keeps(pool, rules))
                    pools.Add(pool);
            }
            var launchers = new List<string>();
            foreach (StoreSlot slot in slots)
                if (slot.Place == StorePlace.Launcher && slot.Magazine == null && !IsMount(slot.Type) && !launchers.Contains(slot.System ?? ""))
                    launchers.Add(slot.System ?? "");
            foreach (string system in launchers)
            {
                List<StoreSlot> own = slots.Where(s => s.Place == StorePlace.Launcher && s.Magazine == null && !IsMount(s.Type) && (s.System ?? "") == system).ToList();
                if (own.Any(s => reserve.Contains(s.WeaponSystemSection)))
                    continue;
                var pool = new StorePool { Id = own[0].WeaponSystemSection, Kind = PoolKind.Launcher, System = system, Year = rules.Year };
                foreach (StoreSlot slot in own)
                {
                    if (!pool.Sections.Contains(slot.WeaponSystemSection))
                        pool.Sections.Add(slot.WeaponSystemSection);
                    pool.Cells += slot.Count;
                    int at = pool.Standard.FindIndex(s => s.Weapon == slot.Ammo);
                    if (at >= 0)
                        pool.Standard[at] = (slot.Ammo, pool.Standard[at].Rounds + slot.Count);
                    else
                        pool.Standard.Add((slot.Ammo, slot.Count));
                }
                AddAllowed(pool, rules, magazine: false);
                // (The game's factor for a launcher pool: its sections.)
                AddLimits(pool, rules, pool.Sections.Count);
                if (Keeps(pool, rules))
                    pools.Add(pool);
            }
            return pools;
        }

        // (The game's per-type slot limits, as its stores editor applies them (MissionEditorStoresViewModel.ClampToLauncherSlotLimit,
        // HasLauncherSlotForAmmo): a type limited to 0 on the pool's system is not offered (an allowed weapon of it dropped; a standard one stays);
        // any other limit times `factor` (a launcher pool's sections; a magazine's loads) is the most rounds of that type, never below her standard
        // rounds of it (the editor's floor is the stock). Approximation: the editor counts a magazine's loads from its entries' rail and magazine
        // maxima, this from the magazine's standard rounds and its systems' rails (StoreSystem.Rails).)
        private static void AddLimits(StorePool pool, PoolRules rules, int factor)
        {
            var types = new List<string>();
            foreach (string w in pool.Weapons())
            {
                string t = rules.Target(w);
                if (string.IsNullOrEmpty(t))
                    continue;
                pool.TargetOf[w] = t;
                if (!types.Contains(t))
                    types.Add(t);
            }
            foreach (string t in types)
            {
                int limit = rules.SlotLimit(pool.System, t);
                if (limit < 0)
                    continue;
                if (limit == 0)
                    foreach (string w in pool.Allowed.Where(w => pool.TargetOf.TryGetValue(w, out string of) && of == t).ToList())
                    {
                        pool.Allowed.Remove(w);
                        pool.Density.Remove(w);
                    }
                int standard = pool.Standard.Where(s => pool.TargetOf.TryGetValue(s.Weapon, out string of) && of == t).Sum(s => s.Rounds);
                pool.SlotLimit[t] = Math.Max(limit * Math.Max(1, factor), standard);
            }
            foreach (string w in pool.TargetOf.Keys.ToList())
                if (!pool.Allows(w) || !pool.SlotLimit.ContainsKey(pool.TargetOf[w]))
                    pool.TargetOf.Remove(w);
        }

        private static void AddAllowed(StorePool pool, PoolRules rules, bool magazine)
        {
            var carried = new List<string>();
            foreach (var (w, _) in pool.Standard)
                if (!carried.Contains(w))
                    carried.Add(w);
            foreach (string weapon in rules.Allowed(pool.System, carried) ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrEmpty(weapon) || carried.Contains(weapon) || pool.Allowed.Contains(weapon))
                    continue;
                if (!rules.Usable(weapon) || rules.Countermeasure(weapon) || !(rules.Value(weapon) > 0))
                    continue;
                pool.Allowed.Add(weapon);
                int density = magazine ? Math.Max(1, rules.Density(pool.System, weapon)) : 1;
                if (density > 1)
                    pool.Density[weapon] = density;
            }
        }

        private static bool Keeps(StorePool pool, PoolRules rules)
        {
            if (pool.Cells <= 0 || pool.Standard.Count == 0 || pool.Standard.Any(s => rules.Countermeasure(s.Weapon)))
                return false;
            return pool.Weapons().Any(w => rules.Value(w) >= NoValue);
        }

        // --- Prices (Custom weapons, prices as the game's, P1-P6) -------------------------------------------------------------------------

        // Each loadout's price a round (ShipSpec.LoadoutRoundPrice; the default one's also in RoundPrice) of every weapon its pools may hold (in any
        // loadout) and of every date-based alternative of one (PriceRules.Dated), by Fits.LoadoutPrices on that loadout's whole standard load
        // (ShipSpec.AmmoFor, guns included), its price (P1: the class's price plus the game's difference for it, PriceRules.LoadoutCost), her air
        // hosting and the game's cost shares for it; ShipSpec.LoadoutCost (P1) and Premium (P6) kept beside. Only weapons priced above 0 are kept; an
        // allowed weapon without a price in its loadout is no longer allowed there (Fits.Priced: it would be free). Once per class and catalogue load.
        public static void Price(ShipSpec spec, PriceRules rules)
        {
            var weapons = new List<string>();
            void Add(string w)
            {
                if (!string.IsNullOrEmpty(w) && !weapons.Contains(w))
                    weapons.Add(w);
            }
            foreach (List<StorePool> pools in spec.Pools.Values)
                foreach (StorePool pool in pools)
                    foreach (string w in pool.Weapons())
                        Add(w);
            foreach (string w in rules.Dated ?? Enumerable.Empty<string>())
                Add(w);
            int priced = weapons.Count;
            // (P4: her whole standard load is reckoned, guns included; only the weapons above get a price kept.)
            foreach (string key in spec.Pools.Keys)
                foreach (string w in spec.AmmoFor(key).Keys)
                    Add(w);
            var values = new Dictionary<string, double>();
            var targets = new Dictionary<string, string>();
            foreach (string w in weapons)
            {
                double v = rules.Value(w);
                v = double.IsNaN(v) || double.IsInfinity(v) ? 0 : Math.Max(0, v);
                values[w] = Fits.CatalogueValue(v, rules.Torpedo(w), rules.Submarine);
                targets[w] = rules.Target(w);
            }
            spec.RoundPrice.Clear();
            spec.LoadoutRoundPrice.Clear();
            spec.LoadoutCost.Clear();
            spec.Premium.Clear();
            foreach (KeyValuePair<string, int> e in rules.LoadoutCost ?? new Dictionary<string, int>())
                if (e.Value != 0)
                    spec.LoadoutCost[e.Key] = e.Value;
            foreach (KeyValuePair<string, List<StorePool>> loadout in spec.Pools)
            {
                Dictionary<string, double> prices = Fits.LoadoutPrices(new Fits.PriceInputs
                {
                    Price = rules.Price + spec.CostOver(loadout.Key),
                    AirHosting = rules.AirHosting,
                    Standard = spec.AmmoFor(loadout.Key),
                    Values = values,
                    Shares = rules.Shares != null && rules.Shares.TryGetValue(loadout.Key, out Dictionary<string, int> shares) ? shares : null,
                    Pools = loadout.Value,
                    Targets = targets,
                });
                var kept = new Dictionary<string, double>();
                for (int i = 0; i < priced; i++)
                    if (prices.TryGetValue(weapons[i], out double p) && p > 0)
                        kept[weapons[i]] = p;
                spec.LoadoutRoundPrice[loadout.Key] = kept;
                foreach (StorePool pool in loadout.Value)
                {
                    pool.Allowed.RemoveAll(w => !kept.ContainsKey(w));
                    foreach (string w in pool.Density.Keys.ToList())
                        if (!pool.Allows(w))
                            pool.Density.Remove(w);
                }
            }
            if (spec.LoadoutRoundPrice.TryGetValue(spec.DefaultLoadout, out Dictionary<string, double> main))
                foreach (KeyValuePair<string, double> e in main)
                    spec.RoundPrice[e.Key] = e.Value;
            for (int i = 0; i < priced; i++)
            {
                double premium = rules.Premium(weapons[i]);
                if (premium > 1)
                    spec.Premium[weapons[i]] = premium;
            }
        }

        // A round's value to the game when its pricer can't be asked (an update took it away, another mod broke it): by supply class, about the
        // game's own for a weapon of the period (its cache's ammo_prices.csv: Harpoon 3.8, SM-1MR 0.5, Mk 46 1.5, ASROC 1.6). Shells, sonobuoys
        // and countermeasures nothing.
        public static double FallbackValue(SupplyClass c) => c switch
        {
            SupplyClass.AntiShip => 4,
            SupplyClass.LandAttack => 4,
            SupplyClass.SurfaceToAir => 0.5,
            SupplyClass.AirToAir => 1,
            SupplyClass.AirToGround => 1,
            SupplyClass.Torpedo => 1.5,
            SupplyClass.AntiSubmarine => 1.5,
            SupplyClass.Bomb => 0.1,
            SupplyClass.Rocket => 0.1,
            _ => 0,
        };

        // --- Weapons not yet in service (1.0.1 1972 anachronisms) -------------------------------------------------------------------

        // Each slot whose weapon the campaign doesn't let be carried in `year` (Core/Data/WeaponDates) withheld: its rounds 0. The game's file
        // still loads it, so every mission writes it at 0 (Depleted, FitKeys).
        public static void Withhold(IEnumerable<StoreSlot> slots, int year)
        {
            foreach (StoreSlot slot in slots)
                if (!WeaponDates.InService(slot.Ammo, year))
                {
                    slot.Withheld = true;
                    slot.Count = 0;
                }
        }

        // --- The mission (R10) ---------------------------------------------------------------------------------------------------------

        // Each slot's count once what the ship no longer has is taken out: from its magazines first (the last slot first), then from
        // launchers and mounts. Ammunition not listed in `aboard` stays full. (Was ShipStores.Deplete.)
        public static List<(StoreSlot Slot, int Count)> Deplete(IReadOnlyList<StoreSlot> slots, IReadOnlyDictionary<string, int> aboard)
        {
            var list = slots.ToList();
            var counts = list.ToDictionary(s => s, s => s.Count);
            foreach (var group in list.GroupBy(s => s.Ammo))
            {
                if (!aboard.TryGetValue(group.Key, out int have))
                    continue;
                int missing = group.Sum(s => s.Count) - Math.Max(0, have);
                foreach (StoreSlot slot in group.OrderBy(s => s.Place == StorePlace.Magazine ? 0 : 1).ThenByDescending(s => list.IndexOf(s)))
                {
                    if (missing <= 0)
                        break;
                    int take = Math.Min(missing, counts[slot]);
                    counts[slot] -= take;
                    missing -= take;
                }
            }
            return list.Select(s => (s, counts[s])).ToList();
        }

        // The keys of a ship without a fit, as before custom weapons: magazine counts (Ammunition<i>_Count, no name: by index), mount rounds
        // (InternalAmmoCount, with LoadedAmmunitions on a mount without a magazine) and launcher rounds (LoadedAmmunitions=<ammo>,<n>) below full.
        // (Was UnitCatalog.Depleted.)
        public static IEnumerable<(string WeaponSystem, string Key, string Value)> Depleted(IReadOnlyList<StoreSlot> slots, IReadOnlyDictionary<string, int> aboard)
        {
            foreach (var (slot, count) in Deplete(slots, aboard))
            {
                // ((1.0.1 1972 anachronisms) A withheld slot always, at 0.)
                if (count >= slot.Count && !slot.Withheld)
                    continue;
                foreach (var key in SlotKeys(slot, count))
                    yield return key;
            }
        }

        private static IEnumerable<(string WeaponSystem, string Key, string Value)> SlotKeys(StoreSlot slot, int count)
        {
            string c = count.ToString(CultureInfo.InvariantCulture);
            switch (slot.Place)
            {
                case StorePlace.Magazine:
                    // ((1.0.1 1972 anachronisms) A withheld slot by its place in the game's list (GameIndex), as the fit path writes it:
                    // a count without a name goes to the K-th of the list. The others by Index, as before, byte for byte.)
                    yield return (slot.WeaponSystemSection, $"Ammunition{(slot.Withheld ? slot.GameIndex : slot.Index)}_Count", c);
                    break;
                case StorePlace.Mount:
                    // (0.23) A mount without a magazine, its loaded rounds too: else the battle refilled it (WeaponLoad.MountKeys).
                    foreach (var (key, value) in WeaponLoad.MountKeys(slot.Ammo, count, slot.Magazine != null))
                        yield return (slot.WeaponSystemSection, key, value);
                    break;
                default:
                    yield return (slot.WeaponSystemSection, "LoadedAmmunitions", $"{slot.Ammo},{c}");
                    break;
            }
        }

        // (R10) Whether a ship is written pool by pool: her class has pools in her loadout and she has a fit. Else she is written as before custom
        // weapons (Depleted), byte for byte. (No fit is always the old way, whatever she carries.)
        public static bool ByPools(List<StorePool> pools, ShipFit fit) => fit != null && pools != null && pools.Count > 0;

        // (R10) The keys of a ship written pool by pool, from what she has aboard (`aboard`; a weapon not listed: full) placed as her fit places it
        // (a weapon aboard that no pool of the fit holds is not written):
        // - what is aboard of a weapon goes to her slots outside the pools first (guns, mounts, pools left out: written as before, below full only),
        //   the rest to her pools in order, a pool taking up to her fit's rounds of it: rounds short are missing from the last pool first;
        // - a magazine: each standard weapon's count by its place in the game's list (AmmunitionK_Count=<n>, no name, as before custom weapons: 0
        //   for one she doesn't carry; a weapon at two indices once, the game keeping it once), the weapons she adds named after the highest index
        //   (AmmunitionK=<name>, AmmunitionK_Count=<n>), NumberOfAmmunitionTypes the last index; the same keys in the section of each weapon system
        //   fed from it. The game (WeaponMagazineSystem.LoadAmmoCountFromFile, read by SceneCreator for a mission that is not a save, with
        //   isInitialLoadout) reads indices 1 to NumberOfAmmunitionTypes (an index without a _Count key skipped); a count with a name it matches
        //   by name, else adds the weapon to the magazine (and to its launchers' references); a count without one it gives to the K-th of its list
        //   (_ammunitionList[K - 1], made by LoadFromInI: StoreSlot.ListIndex). So a standard weapon is never named: one the game resolves under
        //   another date-based name for the battle's date can't come in as a second type next to the real one, left full. It sets the initial
        //   count the same, then reseats the section's launcher from the magazine
        //   (WeaponSystem.ReseatPreloadedAmmunitionFromMagazine: its rails emptied, loaded again with its preload index's weapon if any is left);
        // - a launcher pool: each section LoadedAmmunitions=<a>,<n>|<b>,<m>, filled to its own rounds, its original weapon (the section's own) first,
        //   then the pool's others in order; an empty section "<original>,0". The game (WeaponSystem.LoadAmmoCountFromFile, a launcher without a
        //   magazine: WeaponSystemLauncher.ApplyLoadoutOverride) empties its rails and loads these in order, a round a free attachment.
        public static List<(string WeaponSystem, string Key, string Value)> FitKeys(IReadOnlyList<StoreSlot> slots, List<StorePool> pools, ShipFit fit,
                                                                                   IReadOnlyDictionary<string, int> aboard)
        {
            var keys = new List<(string, string, string)>();
            var pooledMagazines = new HashSet<string>(pools.Where(p => p.Kind == PoolKind.Magazine).Select(p => p.Id));
            var pooledSections = new HashSet<string>(pools.Where(p => p.Kind == PoolKind.Launcher).SelectMany(p => p.Sections));
            bool Pooled(StoreSlot s) => s.Place == StorePlace.Magazine && s.Magazine != null && pooledMagazines.Contains(s.Magazine)
                                        || s.Place == StorePlace.Launcher && s.Magazine == null && pooledSections.Contains(s.WeaponSystemSection);
            List<StoreSlot> outside = slots.Where(s => !Pooled(s)).ToList();
            // ((1.0.1 1972 anachronisms) A withheld weapon in a fit (one made before it was withheld) is not loaded: its slots are written at 0.)
            var withheld = new HashSet<string>(slots.Where(s => s.Withheld).Select(s => s.Ammo));
            var contents = pools.Select(p => Fits.Contents(p, fit).Where(e => !withheld.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value)).ToList();

            // What is aboard of each weapon: the slots outside the pools first, the pools the rest.
            var poolShare = new Dictionary<string, int>();
            var outsideAboard = new Dictionary<string, int>();
            var weapons = new List<string>();
            foreach (var c in contents)
                foreach (string w in c.Keys)
                    if (!weapons.Contains(w))
                        weapons.Add(w);
            foreach (string w in weapons)
            {
                int inPools = contents.Sum(c => c.TryGetValue(w, out int n) ? Math.Max(0, n) : 0);
                int elsewhere = outside.Where(s => s.Ammo == w).Sum(s => s.Count);
                int have = aboard != null && aboard.TryGetValue(w, out int a) ? Math.Max(0, a) : inPools + elsewhere;
                int share = Math.Max(0, Math.Min(inPools, have - elsewhere));
                poolShare[w] = share;
                if (aboard != null && aboard.ContainsKey(w))
                    outsideAboard[w] = have - share;
            }
            if (aboard != null)
                foreach (KeyValuePair<string, int> e in aboard)
                    if (!outsideAboard.ContainsKey(e.Key) && !poolShare.ContainsKey(e.Key))
                        outsideAboard[e.Key] = e.Value;
            keys.AddRange(Depleted(outside, outsideAboard));

            // Each pool's rounds: its fit's, short ones taken from the last pool first.
            var left = new Dictionary<string, int>(poolShare);
            for (int i = 0; i < pools.Count; i++)
            {
                StorePool pool = pools[i];
                var load = new Dictionary<string, int>();
                foreach (KeyValuePair<string, int> e in contents[i])
                {
                    int give = Math.Min(Math.Max(0, e.Value), left.TryGetValue(e.Key, out int l) ? l : 0);
                    if (give <= 0)
                        continue;
                    load[e.Key] = give;
                    left[e.Key] -= give;
                }
                if (pool.Kind == PoolKind.Magazine)
                    keys.AddRange(MagazineKeys(pool, slots.Where(s => s.Place == StorePlace.Magazine && s.Magazine == pool.Id).OrderBy(s => s.Index).ToList(), load));
                else
                    keys.AddRange(LauncherKeys(pool, slots.Where(s => s.Place == StorePlace.Launcher && s.Magazine == null && pool.Sections.Contains(s.WeaponSystemSection)).ToList(), load));
            }
            return keys;
        }

        private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

        private static IEnumerable<(string, string, string)> MagazineKeys(StorePool pool, List<StoreSlot> own, Dictionary<string, int> load)
        {
            var lines = new List<(string Key, string Value)>();
            var named = new HashSet<string>();
            int last = 0;
            foreach (StoreSlot slot in own.OrderBy(s => s.GameIndex))
            {
                last = Math.Max(last, slot.GameIndex);
                if (!named.Add(slot.Ammo))
                    continue;
                lines.Add(($"Ammunition{slot.GameIndex}_Count", N(load.TryGetValue(slot.Ammo, out int n) ? n : 0)));
            }
            List<string> order = pool.Weapons();
            foreach (string w in load.Keys.Where(w => !named.Contains(w) && load[w] > 0)
                         .OrderBy(w => order.IndexOf(w) < 0 ? int.MaxValue : order.IndexOf(w)).ThenBy(w => w, StringComparer.Ordinal).ToList())
            {
                last++;
                named.Add(w);
                lines.Add(($"Ammunition{last}", w));
                lines.Add(($"Ammunition{last}_Count", N(load[w])));
            }
            foreach (string section in pool.Sections)
            {
                yield return (section, "NumberOfAmmunitionTypes", N(last));
                foreach (var (key, value) in lines)
                    yield return (section, key, value);
            }
        }

        private static IEnumerable<(string, string, string)> LauncherKeys(StorePool pool, List<StoreSlot> own, Dictionary<string, int> load)
        {
            var left = new Dictionary<string, int>(load);
            List<string> order = pool.Weapons();
            foreach (string w in left.Keys.OrderBy(w => w, StringComparer.Ordinal))
                if (!order.Contains(w))
                    order.Add(w);
            foreach (string section in pool.Sections)
            {
                List<StoreSlot> mine = own.Where(s => s.WeaponSystemSection == section).ToList();
                int room = mine.Sum(s => s.Count);
                string original = mine.OrderByDescending(s => s.Count).Select(s => s.Ammo).FirstOrDefault() ?? order.FirstOrDefault() ?? "";
                var parts = new List<string>();
                foreach (string w in new[] { original }.Concat(order.Where(w => w != original)))
                {
                    int n = Math.Min(room, left.TryGetValue(w, out int l) ? l : 0);
                    if (n <= 0)
                        continue;
                    parts.Add($"{w},{N(n)}");
                    left[w] -= n;
                    room -= n;
                }
                yield return (section, "LoadedAmmunitions", parts.Count > 0 ? string.Join("|", parts) : $"{original},0");
            }
        }
    }
}
