using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Custom weapons, CS-rules R1, R2, R10: the game item) What the game adapter does with what it reads, pure: a class's pools made
// from its slots (Data/StoreLayout.Pools), their prices (Price), the mission's keys for a ship with a fit (FitKeys), and the ratings, the auto-resolve's facts
// and the Career builder's balance with a fit (Ratings, FitFacts, CareerForce).
// The layout below is a Perry's, as its unit file has it (usn_ffg_oliver_hazard_perry.ini): a Mk 13 magazine (WeaponSystem1, 6 "ssm" and 34 "sam"), a torpedo
// magazine shared by two Mk 32 mounts (WeaponSystem2 and 3, 16 "mk46"), a gun with its own magazine (WeaponSystem4), a CIWS, a noisemaker ejector with a
// magazine of 20 "decoy" (WeaponSystem6), a chaff launcher; with, for these tests, two Mk 141 canister launchers of 4 "ssm" each (WeaponSystem8 and 9) and a
// BPDMS of 8 old "rim7" worth nearly nothing (WeaponSystem10).
internal static class CustomWeaponsGameTests
{
    private static string Of(Dictionary<string, int> load) => string.Join(", ", load.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key} {e.Value}"));

    private static StoreSystem System(string section, string system, string type, string magazine = null) =>
        new StoreSystem { Section = section, System = system, Type = type, Magazine = magazine };

    private static StoreSlot Slot(string section, StorePlace place, string ammo, int count, string system, string type, string magazine = null, int index = 0, int density = 1) =>
        new StoreSlot { WeaponSystemSection = section, Place = place, Ammo = ammo, Count = count, System = system, Type = type, Magazine = magazine, Index = index, Density = density };

    private static List<StoreSystem> Systems() => new List<StoreSystem>
    {
        System("WeaponSystem1", "MK13", "Missile", "WeaponMagazineMK13"),
        System("WeaponSystem2", "MK32", "Torpedo", "WeaponMagazineTorpedo"),
        System("WeaponSystem3", "MK32", "Torpedo", "WeaponMagazineTorpedo"),
        System("WeaponSystem4", "MK75", "Gun", "WeaponMagazineMK75"),
        System("WeaponSystem5", "MK15", "CIWS"),
        System("WeaponSystem6", "CSA_Mk2", "Noisemaker", "NoisemakerMagazine"),
        System("WeaponSystem7", "Mk_36_SRBOC", "Chaff"),
        System("WeaponSystem8", "MK141", "Missile"),
        System("WeaponSystem9", "MK141", "Missile"),
        System("WeaponSystem10", "BPDMS", "Missile"),
    };

    // In ShipStores' order: each magazine's slots as its first system reads them, mounts' ready rounds, launchers' rails.
    private static List<StoreSlot> Slots() => new List<StoreSlot>
    {
        Slot("WeaponSystem1", StorePlace.Magazine, "ssm", 6, "MK13", "Missile", "WeaponMagazineMK13", 1),
        Slot("WeaponSystem1", StorePlace.Magazine, "sam", 34, "MK13", "Missile", "WeaponMagazineMK13", 2),
        Slot("WeaponSystem2", StorePlace.Magazine, "mk46", 16, "MK32", "Torpedo", "WeaponMagazineTorpedo", 1),
        Slot("WeaponSystem4", StorePlace.Magazine, "shell", 450, "MK75", "Gun", "WeaponMagazineMK75", 1),
        Slot("WeaponSystem4", StorePlace.Mount, "shell", 80, "MK75", "Gun", "WeaponMagazineMK75"),
        Slot("WeaponSystem5", StorePlace.Mount, "ciws", 1000, "MK15", "CIWS"),
        Slot("WeaponSystem6", StorePlace.Magazine, "decoy", 20, "CSA_Mk2", "Noisemaker", "NoisemakerMagazine", 1),
        Slot("WeaponSystem7", StorePlace.Mount, "chaff", 70, "Mk_36_SRBOC", "Chaff"),
        Slot("WeaponSystem8", StorePlace.Launcher, "ssm", 4, "MK141", "Missile"),
        Slot("WeaponSystem9", StorePlace.Launcher, "ssm", 4, "MK141", "Missile"),
        Slot("WeaponSystem10", StorePlace.Launcher, "rim7", 8, "BPDMS", "Missile"),
    };

    // The game's answers: what each system may take (the standard ones among them, as the game lists them), "essm" four to a cell in the Mk 13, the
    // game's values a round (the cache's ammo_prices.csv: Harpoon 3.782, SM-1MR 0.502, Mk 46 mod 5 1.513, a RIM-7 0.006; the noisemaker 0).
    private static readonly Dictionary<string, double> Values = new Dictionary<string, double>
    {
        ["ssm"] = 3.782, ["sam"] = 0.502, ["essm"] = 0.6, ["mk46"] = 1.513, ["mk50"] = 2.0, ["ssm2"] = 4.5, ["shell"] = 0.002, ["rim7"] = 0.006, ["decoy"] = 0,
        ["nosupply"] = 3, ["worthless"] = 0,
    };

    private static PoolRules Rules() => new PoolRules
    {
        Allowed = (system, carried) => system switch
        {
            "MK13" => new[] { "ssm", "sam", "essm", "nosupply", "worthless", "decoy" },
            "MK32" => new[] { "mk46", "mk50" },
            "MK141" => new[] { "ssm", "ssm2" },
            "BPDMS" => new[] { "rim7" },
            _ => new string[0],
        },
        Density = (system, ammo) => system == "MK13" && ammo == "essm" ? 4 : 1,
        Value = ammo => Values.TryGetValue(ammo, out double v) ? v : 0,
        Usable = ammo => ammo != "nosupply",
        Countermeasure = ammo => ammo == "decoy" || ammo == "chaff",
    };

    // --- Pools from slots (R1) ----------------------------------------------------------------------------------------------------------

    public static void PoolsAreMadeFromTheSlotsAsTheGameKeepsThem()
    {
        List<StorePool> pools = StoreLayout.Pools(Systems(), Slots(), Rules());
        Assert.True(string.Join(", ", pools.Select(p => p.Id)) == "WeaponMagazineMK13, WeaponMagazineTorpedo, WeaponSystem8",
                    $"the Mk 13, the torpedoes and the Mk 141s; not the gun's magazine, the noisemakers nor the BPDMS: {string.Join(", ", pools.Select(p => p.Id))}");
        StorePool mk13 = pools[0], torpedoes = pools[1], mk141 = pools[2];
        Assert.True(mk13.Kind == PoolKind.Magazine && mk13.System == "MK13" && mk13.Cells == 40 && string.Join(",", mk13.Standard.Select(s => $"{s.Weapon} {s.Rounds}")) == "ssm 6,sam 34",
                    "the Mk 13's 40 cells, its weapons in index order");
        Assert.True(string.Join(",", mk13.Allowed) == "essm" && mk13.DensityOf("essm") == 4,
                    $"essm allowed at four a cell; not a weapon without a supply class, one worth nothing, nor a countermeasure: {string.Join(",", mk13.Allowed)}");
        Assert.True(torpedoes.Kind == PoolKind.Magazine && string.Join(",", torpedoes.Sections) == "WeaponSystem2,WeaponSystem3" && torpedoes.Cells == 16 && torpedoes.Allowed.SequenceEqual(new[] { "mk50" }),
                    "a magazine shared by two mounts: one pool, both its sections");
        Assert.True(mk141.Kind == PoolKind.Launcher && string.Join(",", mk141.Sections) == "WeaponSystem8,WeaponSystem9" && mk141.Cells == 8 && mk141.StandardOf("ssm") == 8
                    && mk141.Allowed.SequenceEqual(new[] { "ssm2" }) && mk141.DensityOf("ssm2") == 1,
                    "two launcher sections of one system: one pool of their 8 rails, a round a rail");
    }

    // A magazine slot's own density packs its standard rounds; a magazine a gun is fed from is never a pool, whatever else it feeds.
    public static void DensityPacksAMagazinesCellsAndAGunsMagazineIsLeftOut()
    {
        var systems = new List<StoreSystem> { System("WeaponSystem1", "VLS", "Missile", "Mag"), System("WeaponSystem2", "Gun", "Gun", "Shared"), System("WeaponSystem3", "Launcher", "Missile", "Shared") };
        var slots = new List<StoreSlot>
        {
            Slot("WeaponSystem1", StorePlace.Magazine, "essm", 5, "VLS", "Missile", "Mag", 1, density: 2),
            Slot("WeaponSystem1", StorePlace.Magazine, "sam", 4, "VLS", "Missile", "Mag", 3),
            Slot("WeaponSystem2", StorePlace.Magazine, "ssm", 2, "Gun", "Gun", "Shared", 1),
        };
        List<StorePool> pools = StoreLayout.Pools(systems, slots, Rules());
        Assert.True(pools.Count == 1 && pools[0].Cells == 3 + 4 && pools[0].DensityOf("essm") == 2, $"5 essm at 2 a cell take 3 cells, 4 sam 4: {pools.FirstOrDefault()?.Cells}");
    }

    // --- Prices (R2) ----------------------------------------------------------------------------------------------------------------------

    // The Perry's prices as the base game makes them (the cache's pointvalues.csv: Default 172 points, air hosting 4.52), no cost shares given: her whole standard
    // load 6 x 3.782 + 34 x 0.502 + 16 x 1.513 / 10 (a surface ship's torpedoes) + 530 x 0.002 (the gun's) = 43.24, worth at most 1.25 times that (a multiplier
    // of 1.91 kept at 1.25): her pools 53 points of weapons, 119 empty. ((Prices as the game's, P1-P5) Each loadout's own list, the default one's also in RoundPrice.)
    public static void ThePerryIsPricedAsTheBaseGamePricesHer()
    {
        var spec = new ShipSpec { IniName = "usn_ffg_perry_like", DefaultLoadout = "Default", Ammo = { ["ssm"] = 6, ["sam"] = 34, ["mk46"] = 16, ["shell"] = 530 } };
        var slots = Slots().Where(s => s.WeaponSystemSection != "WeaponSystem8" && s.WeaponSystemSection != "WeaponSystem9").ToList();
        slots[0].Dated = new List<string> { "ssm", "ssm_late" };
        spec.Pools["Default"] = StoreLayout.Pools(Systems(), slots, Rules());
        double hosting = 4.52 * 1.2 * 1.19;
        var values = new Dictionary<string, double>(Values) { ["ssm_late"] = 4.566 };
        PriceRules At(double price, bool submarine) => new PriceRules
        {
            Value = w => values.TryGetValue(w, out double v) ? v : 0, Torpedo = w => w.StartsWith("mk"), Submarine = submarine, Price = price, AirHosting = hosting,
            Dated = slots.Where(s => s.Dated != null).SelectMany(s => s.Dated),
        };
        StoreLayout.Price(spec, At(172, false));
        Assert.True(Fits.StandardValue(spec, null) == 53, $"53 points of weapons: {Fits.StandardValue(spec, null)}");
        Assert.True(Math.Abs(spec.RoundPrice["mk46"] - 1.513 * 0.1 * 1.25) < 1e-9 && Math.Abs(spec.RoundPrice["mk50"] - 0.25) < 1e-9, "torpedoes at a tenth, times the class's 1.25");
        Assert.True(Math.Abs(spec.RoundPrice["ssm_late"] - 4.566 * 1.25) < 1e-9, "a date-based alternative of a standard weapon priced");
        Assert.True(spec.RoundPrice.ContainsKey("essm") && Fits.Priced(spec, null, spec.Pools["Default"][0], "essm"), "an allowed weapon priced: it may be fitted");
        Assert.True(!spec.RoundPrice.ContainsKey("shell") && ReferenceEquals(spec.PricesFor(null), spec.LoadoutRoundPrice["Default"]), "the gun's rounds reckoned, never priced (not a pool)");
        // Submarine: torpedoes whole.
        StoreLayout.Price(spec, At(172, true));
        Assert.True(Math.Abs(spec.RoundPrice["mk46"] / spec.RoundPrice["ssm"] - 1.513 / 3.782) < 1e-9, "a submarine's torpedoes at their whole value");
        // ((P4) A class priced at nothing: the game's multiplier of 1, each weapon at its catalogue value.)
        StoreLayout.Price(spec, At(0, false));
        Assert.True(Math.Abs(spec.RoundPrice["ssm"] - 3.782) < 1e-9 && spec.RoundPrice.ContainsKey("essm"), "price 0: a multiplier of 1");
        // A weapon worth nothing to the game gets no price, and is no longer allowed.
        values["essm"] = 0;
        StoreLayout.Price(spec, At(172, false));
        Assert.True(!spec.RoundPrice.ContainsKey("essm") && spec.Pools["Default"].All(p => !p.Allowed.Contains("essm") && p.Density.Count == 0), "unpriced weapons are no longer allowed");
    }

    public static void AFallbackValuePricesARoundByItsSupplyClass()
    {
        Assert.True(StoreLayout.FallbackValue(SupplyClass.AntiShip) > StoreLayout.FallbackValue(SupplyClass.SurfaceToAir) && StoreLayout.FallbackValue(SupplyClass.Torpedo) > 0,
                    "missiles and torpedoes worth something");
        Assert.True(StoreLayout.FallbackValue(SupplyClass.Countermeasure) == 0 && StoreLayout.FallbackValue(SupplyClass.HeavyShell) < StoreLayout.NoValue
                    && StoreLayout.FallbackValue(SupplyClass.Sonobuoy) == 0, "countermeasures, shells and sonobuoys nothing: never a pool of them");
        Assert.True(StoreLayout.YearOf(new FixedCatalog(), "ssm") == 0, "the tests' catalogue knows no years of service");
    }

    // --- The mission (R10) ------------------------------------------------------------------------------------------------------------

    private static List<StorePool> PerryPools() => StoreLayout.Pools(Systems(), Slots(), Rules());

    private static ShipFit Fit(params (string Pool, string Weapon, int Rounds)[] rounds)
    {
        var fit = new ShipFit();
        foreach (StorePool pool in PerryPools())
            fit.Pools[pool.Id] = new Dictionary<string, int>();
        foreach (var (pool, weapon, n) in rounds)
            fit.Pools[pool][weapon] = n;
        return fit;
    }

    private static string Keys(IEnumerable<(string Section, string Key, string Value)> keys) =>
        string.Join("\n", keys.GroupBy(k => k.Section).Select(g => $"[{g.Key}] " + string.Join(" ", g.Select(k => $"{k.Key}={k.Value}"))));

    // A ship without a fit, carrying nothing but her standard weapons, is written as before custom weapons.
    public static void AShipWithoutAFitIsWrittenAsBefore()
    {
        List<StoreSlot> slots = Slots();
        var aboard = new Dictionary<string, int> { ["ssm"] = 10, ["sam"] = 34, ["shell"] = 530, ["mk46"] = 16 };
        Assert.True(!StoreLayout.ByPools(PerryPools(), null), "no fit: written as before, whatever she carries");
        Assert.True(Keys(StoreLayout.Depleted(slots, aboard)) == "[WeaponSystem1] Ammunition1_Count=2", $"four Harpoons short of 14, from the magazine: {Keys(StoreLayout.Depleted(slots, aboard))}");
        Assert.True(StoreLayout.ByPools(PerryPools(), Fit()) && !StoreLayout.ByPools(new List<StorePool>(), Fit()), "a fit: by pools; a class without pools never");
    }

    // A fit, full: a magazine's standard weapons by index, no name (0 for one she doesn't carry), a new one named after the highest index, in each section
    // fed from it; launchers loaded section by section, their original weapon first; guns, mounts and the pools left out as before (here full: no key).
    public static void AFitIsWrittenPoolByPool()
    {
        ShipFit fit = Fit(("WeaponMagazineMK13", "sam", 30), ("WeaponMagazineMK13", "essm", 8), ("WeaponMagazineTorpedo", "mk46", 10), ("WeaponMagazineTorpedo", "mk50", 6),
                          ("WeaponSystem8", "ssm2", 3), ("WeaponSystem8", "ssm", 2));
        string keys = Keys(StoreLayout.FitKeys(Slots(), PerryPools(), fit, null));
        string expected = "[WeaponSystem1] NumberOfAmmunitionTypes=3 Ammunition1_Count=0 Ammunition2_Count=30 Ammunition3=essm Ammunition3_Count=8\n"
                          + "[WeaponSystem2] NumberOfAmmunitionTypes=2 Ammunition1_Count=10 Ammunition2=mk50 Ammunition2_Count=6\n"
                          + "[WeaponSystem3] NumberOfAmmunitionTypes=2 Ammunition1_Count=10 Ammunition2=mk50 Ammunition2_Count=6\n"
                          + "[WeaponSystem8] LoadedAmmunitions=ssm,2|ssm2,2\n"
                          + "[WeaponSystem9] LoadedAmmunitions=ssm2,1";
        Assert.True(keys == expected, keys);
        // An empty launcher pool: each section emptied by name (an empty LoadedAmmunitions would leave its rails as the unit file loads them).
        string empty = Keys(StoreLayout.FitKeys(Slots(), PerryPools(), Fit(), null).Where(k => k.WeaponSystem == "WeaponSystem8" || k.WeaponSystem == "WeaponSystem9"));
        Assert.True(empty == "[WeaponSystem8] LoadedAmmunitions=ssm,0\n[WeaponSystem9] LoadedAmmunitions=ssm,0", empty);
    }

    // What is short aboard is missing from the slots outside the pools last and from the last pool first; a gun short is written as before.
    public static void AFitShortOfRoundsIsWrittenFromWhatIsAboard()
    {
        ShipFit fit = Fit(("WeaponMagazineMK13", "ssm", 2), ("WeaponMagazineMK13", "sam", 34), ("WeaponMagazineTorpedo", "mk46", 16), ("WeaponSystem8", "ssm", 6));
        var aboard = new Dictionary<string, int> { ["ssm"] = 5, ["sam"] = 20, ["mk46"] = 16, ["shell"] = 300 };
        string keys = Keys(StoreLayout.FitKeys(Slots(), PerryPools(), fit, aboard));
        string expected = "[WeaponSystem4] Ammunition1_Count=220\n"
                          + "[WeaponSystem1] NumberOfAmmunitionTypes=2 Ammunition1_Count=2 Ammunition2_Count=20\n"
                          + "[WeaponSystem2] NumberOfAmmunitionTypes=1 Ammunition1_Count=16\n"
                          + "[WeaponSystem3] NumberOfAmmunitionTypes=1 Ammunition1_Count=16\n"
                          + "[WeaponSystem8] LoadedAmmunitions=ssm,3\n"
                          + "[WeaponSystem9] LoadedAmmunitions=ssm,0";
        Assert.True(keys == expected, keys);
    }

    // A new weapon goes after the magazine's highest index (the game matches by name: an index of the unit file's left out by the reader is no gap
    // to fill), and a weapon at two indices is named once.
    // (The game's own list counts: index 2 has no weapon this year (left out of its list) and index 4 is "sam" again (kept once), so
    // ShipStores places them 1, 2 and 1 in the game's list (StoreSlot.ListIndex): counts by those, the new weapon named after them.)
    public static void AnAddedTypeGoesAfterTheHighestIndex()
    {
        var systems = new List<StoreSystem> { System("WeaponSystem1", "VLS", "Missile", "Mag") };
        var slots = new List<StoreSlot>
        {
            Slot("WeaponSystem1", StorePlace.Magazine, "sam", 10, "VLS", "Missile", "Mag", 1),
            Slot("WeaponSystem1", StorePlace.Magazine, "ssm", 4, "VLS", "Missile", "Mag", 3),
            Slot("WeaponSystem1", StorePlace.Magazine, "sam", 6, "VLS", "Missile", "Mag", 4),
        };
        slots[0].ListIndex = 1;
        slots[1].ListIndex = 2;
        slots[2].ListIndex = 1;
        var rules = Rules();
        rules.Allowed = (s, c) => new[] { "essm" };
        List<StorePool> pools = StoreLayout.Pools(systems, slots, rules);
        var fit = new ShipFit();
        fit.Pools["Mag"] = new Dictionary<string, int> { ["sam"] = 12, ["essm"] = 4 };
        Assert.True(Fits.CellsUsed(pools[0], fit.Pools["Mag"]) <= pools[0].Cells, "a fit that fits");
        string keys = Keys(StoreLayout.FitKeys(slots, pools, fit, null));
        Assert.True(keys == "[WeaponSystem1] NumberOfAmmunitionTypes=3 Ammunition1_Count=12 Ammunition2_Count=0 Ammunition3=essm Ammunition3_Count=4", keys);
    }

    // --- Slot limits and campaign magazines ----------------------------------------------------------------------------------

    // The game's per-type slot limits: a type limited to 0 is not offered, another's limit times the pool's sections (a launcher pool) caps the rounds of
    // that type, never below the standard ones; Room, Set and Invalid keep to it with their own sentence.
    public static void SlotLimitsCapAWeaponTypeAsTheGamesEditorDoes()
    {
        var rules = Rules();
        rules.Allowed = (s, c) => new[] { "ssm", "ssm2", "sam", "mk50" };
        rules.Target = ammo => ammo.StartsWith("ssm") ? "ASuW" : ammo == "sam" ? "AAW" : ammo.StartsWith("mk") ? "ASW" : null;
        rules.SlotLimit = (system, target) => target == "AAW" ? 1 : target == "ASW" ? 0 : target == "ASuW" ? 3 : -1;
        var systems = new List<StoreSystem> { System("WeaponSystem8", "MK141", "Missile"), System("WeaponSystem9", "MK141", "Missile") };
        var slots = new List<StoreSlot> { Slot("WeaponSystem8", StorePlace.Launcher, "ssm", 4, "MK141", "Missile"), Slot("WeaponSystem9", StorePlace.Launcher, "ssm", 4, "MK141", "Missile") };
        StorePool pool = StoreLayout.Pools(systems, slots, rules).Single();
        Assert.True(pool.Allowed.SequenceEqual(new[] { "ssm2", "sam" }), $"the ASW weapon not offered (a limit of 0): {string.Join(",", pool.Allowed)}");
        Assert.True(pool.SlotLimit["AAW"] == 2 && pool.SlotLimit["ASuW"] == 8, $"1 x 2 sections; 3 x 2 raised to the standard 8: {string.Join(", ", pool.SlotLimit.Select(e => $"{e.Key} {e.Value}"))}");
        var spec = new ShipSpec { IniName = "test_slots", DefaultLoadout = "Default", Ammo = { ["ssm"] = 8 } };
        spec.Pools["Default"] = new List<StorePool> { pool };
        spec.RoundPrice["ssm"] = 4;
        spec.RoundPrice["ssm2"] = 5;
        spec.RoundPrice["sam"] = 1;
        ShipFit fit = Fits.Empty(spec, null);
        fit = Fits.FillPool(spec, null, fit, pool.Id);
        Assert.True(fit.Of(pool.Id, "ssm") == 8, "filled: the standard 8");
        Assert.True(Fits.Set(spec, null, fit, pool.Id, "ssm", 4, out fit) == null && Fits.Room(pool, fit.Pools[pool.Id], "sam") == 2, "4 rails free, 2 for SAMs");
        Assert.True(Fits.Set(spec, null, fit, pool.Id, "sam", 3, out _) == "The MK141 takes 2 sam at most", Fits.Set(spec, null, fit, pool.Id, "sam", 3, out _));
        Assert.True(Fits.Set(spec, null, fit, pool.Id, "sam", 2, out ShipFit two) == null && Fits.Room(pool, two.Pools[pool.Id], "ssm2") == 2, "2 SAMs in: the rails' last 2 for another anti-ship weapon (its type's limit leaves 4)");
        var over = new ShipFit();
        over.Pools[pool.Id] = new Dictionary<string, int> { ["ssm"] = 5, ["sam"] = 3 };
        Assert.True(Fits.Invalid(spec, null, over) == "The MK141 takes 2 rounds against aircraft at most: 3 in this fit", Fits.Invalid(spec, null, over));
    }

    // A system that reloads from a CampaignMagazine (the Kynda's SS-N-3, the Kiev's SS-N-12) is never a pool: her standard load stays.
    public static void ASystemWithACampaignMagazineIsNoPool()
    {
        List<StoreSystem> systems = Systems();
        systems.First(s => s.Section == "WeaponSystem9").CampaignMagazine = true;
        List<StorePool> pools = StoreLayout.Pools(systems, Slots(), Rules());
        Assert.True(string.Join(", ", pools.Select(p => p.Id)) == "WeaponMagazineMK13, WeaponMagazineTorpedo", $"the Mk 141s not a pool: {string.Join(", ", pools.Select(p => p.Id))}");
        systems.First(s => s.Section == "WeaponSystem2").CampaignMagazine = true;
        Assert.True(StoreLayout.Pools(systems, Slots(), Rules()).Select(p => p.Id).SequenceEqual(new[] { "WeaponMagazineMK13" }), "nor a magazine one of its systems reloads from one");
    }

    // --- Ratings and the auto-resolve's facts with a fit (R10) -------------------------------------------------------------------------------

    // A class rated from its facts: a Mk 13 guided by one illuminator, its pool's "essm" allowed (Data/FitFacts).
    private static ShipSpec FactsSpec()
    {
        var spec = new ShipSpec { IniName = "usn_ffg_facts", DefaultLoadout = "Default", Ammo = { ["ssm"] = 6, ["sam"] = 34, ["shell"] = 600 } };
        spec.Facts = new RatingFacts();
        spec.Facts.Sensors.Add(new SensorFact { Slot = "SensorSystem1", Kind = "Radar", Name = "SPG-60", Type = "Targeting", WeaponChannels = 2 });
        spec.Facts.Systems["Default"] = new List<SystemFact>
        {
            new SystemFact { Type = "Missile", Name = "Mk 13", Ammo = { "ssm", "sam" }, Sensors = { "SensorSystem1" } },
            new SystemFact { Type = "Gun", Name = "Mk 75", Ammo = { "shell" } },
        };
        spec.Facts.Launchers["Default"] = new List<LauncherFact> { new LauncherFact { Type = "Missile", Name = "Mk 13", Ammo = { "ssm", "sam" }, Reloads = true } };
        spec.Pools["Default"] = new List<StorePool>
        {
            new StorePool { Id = "Magazine1", Kind = PoolKind.Magazine, System = "Mk 13", Sections = { "WeaponSystem1" }, Cells = 40, Standard = { ("ssm", 6), ("sam", 34) },
                            Allowed = { "essm" }, Density = { ["essm"] = 4 } },
        };
        spec.RoundPrice["sam"] = 1;
        spec.RoundPrice["ssm"] = 4;
        spec.RoundPrice["essm"] = 0.5;
        return spec;
    }

    public static void RatingsFollowTheFit()
    {
        var catalog = new FixedCatalog();
        ShipSpec spec = FactsSpec();
        var standard = Ratings.Ship(catalog, spec);
        Assert.True(Ratings.Ship(catalog, spec, fit: null) == standard && ReferenceEquals(Ratings.PartsOf(catalog, spec), Ratings.PartsOf(catalog, spec, fit: null))
                    && ReferenceEquals(FitFacts.Systems(spec, "Default", null), spec.Facts.Systems["Default"]), "no fit: as before, the class's own lists");
        var noSams = new ShipFit();
        noSams.Pools["Magazine1"] = new Dictionary<string, int> { ["ssm"] = 6 };
        var swapped = new ShipFit();
        swapped.Pools["Magazine1"] = new Dictionary<string, int> { ["ssm"] = 6, ["essm"] = 136 };
        var (aaw0, _, _) = Ratings.Ship(catalog, spec, fit: noSams);
        Assert.True(aaw0 < standard.Aaw, $"no SAMs: less AAW, the gun's left ({aaw0} < {standard.Aaw})");
        Dictionary<string, double> channels = Ratings.ChannelsBySam(catalog, spec, null, swapped);
        Assert.True(channels.Count == 1 && channels["essm"] == Ratings.ChannelsBySam(catalog, spec)["sam"], "a weapon the facts don't know guided by its pool's system");
        Assert.True(Ratings.Ship(catalog, spec, fit: swapped).Aaw > 0, "and it rates");
        List<LauncherFact> launchers = FitFacts.Launchers(spec.Facts.Launchers["Default"], spec, "Default", swapped);
        Assert.True(launchers[0].Ammo.Contains("essm") && !spec.Facts.Launchers["Default"][0].Ammo.Contains("essm") && ReferenceEquals(launchers, FitFacts.Launchers(spec.Facts.Launchers["Default"], spec, "Default", swapped)),
                    "the auto-resolve fires it from its pool's launcher; the class's facts untouched; kept with the fit");
        // A hand-rated class (the tests' catalogue): the kind its fit leaves out counts for nothing (its torpedoes: its ASW; its AAW stays on its gun).
        ShipSpec ffg = catalog.Ship("usn_ffg_stores");
        var hand = Ratings.Ship(catalog, ffg);
        var handNo = Ratings.Ship(catalog, ffg, fit: NoTorpedoes());
        Assert.True(Ratings.Ship(catalog, ffg, fit: null) == hand && hand.Asw > 0 && handNo.Asw == 0 && handNo.Aaw == hand.Aaw, $"{hand} -> {handNo}");
    }

    // The tests' frigate with her Mk 13 as standard and her Mk 32s empty.
    private static ShipFit NoTorpedoes()
    {
        var fit = new ShipFit();
        fit.Pools["Magazine1"] = new Dictionary<string, int> { ["ssm"] = 6, ["sam"] = 34 };
        fit.Pools["WeaponSystem4"] = new Dictionary<string, int>();
        return fit;
    }

    // The auto-resolve's own rating of a ship and her live rating follow her fit; a ship without one rates as before.
    public static void AShipsLiveRatingFollowsHerFit()
    {
        var catalog = new FixedCatalog();
        ShipSpec ffg = catalog.Ship("usn_ffg_stores");
        var plain = new Hull { UnitIni = "usn_ffg_stores" };
        foreach (var e in ffg.Ammo)
            plain.Ammo[e.Key] = e.Value;
        ShipFit fit = NoTorpedoes();
        var fitted = new Hull { UnitIni = "usn_ffg_stores", Fit = fit };
        foreach (var e in Fits.FullLoad(ffg, null, fit))
            fitted.Ammo[e.Key] = e.Value;
        Assert.True(UnitRatings.Hull(catalog, plain) == Ratings.Ship(catalog, ffg, ffg.DefaultLoadout, UnitRatings.Has(ffg, plain)), "no fit: as before");
        Assert.True(UnitRatings.Hull(catalog, plain).Asw > 0 && UnitRatings.Hull(catalog, fitted).Asw == 0 && UnitRatings.Built(catalog, fitted).Asw == 0
                    && UnitRatings.Built(catalog, plain).Asw > 0, "no torpedoes in her fit: no ASW, live and as built");
    }

    // --- The Career builder's balance (R8) ------------------------------------------------------------------------------------------------

    public static void TheCareerBuildersBalanceFollowsTheWeaponsPicked()
    {
        var catalog = new FixedCatalog();
        ShipSpec ffg = catalog.Ship("usn_ffg_stores");
        var standard = CareerForce.Ratings(catalog, "usn_ffg_stores");
        ShipFit empty = Fits.Empty(ffg, null);
        var bought = CareerForce.Ratings(catalog, "usn_ffg_stores", empty);
        Assert.True(CareerForce.Ratings(catalog, "usn_ffg_stores", null) == standard && bought.Asw == 0 && standard.Asw > 0,
                    $"bought empty: no ASW, her torpedoes gone (her gun keeps the hand-rated AAW and ASuW) ({standard} -> {bought})");
        var three = new[] { standard, standard, standard };
        var threeEmpty = new[] { bought, bought, bought };
        Assert.True(CareerForce.Balance(three).Asw > CareerForce.Balance(threeEmpty).Asw && CareerForce.Balance(threeEmpty).Asw == 0, "the bars follow");
        Assert.True(CareerForce.WeaponChips(catalog, "usn_ffg_stores").Count > CareerForce.WeaponChips(catalog, "usn_ffg_stores", fit: empty).Count, "and the chips: the shells alone");
        Assert.True(Of(Fits.FullLoad(ffg, null, empty)) == "mk46s 0, sam 0, shell 600, ssm 0", Of(Fits.FullLoad(ffg, null, empty)));
    }
}
