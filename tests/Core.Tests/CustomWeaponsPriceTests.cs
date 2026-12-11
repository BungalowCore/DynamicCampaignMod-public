using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Custom weapons, prices as the game's, P1-P7) The base game's prices re-made, pinned with its own numbers: the cache's
// ammo_prices.csv (a round's value), pointvalues.csv and taskforce_pointvalues.json (a class's price, air hosting, its named loadouts' costs and its cost
// shares by weapon), the unit files for the standard loads (usn_ffg_oliver_hazard_perry.ini, usn_dd_spruance.ini). Each class goes through the game adapter's
// own path (Data/StoreLayout.Price) with those numbers as plain inputs.
internal static class CustomWeaponsPriceTests
{
    private const string Perry = "usn_ffg_oliver_hazard_perry", Spruance = "usn_dd_spruance";
    private const string H84A = "usn_rgm-84a", H84C = "usn_rgm-84c", Sm66B = "usn_rim-66b", Sm66E = "usn_rim-66e", Mk46 = "usn_mk46_mod5_ship", Mk50 = "usn_mk50",
                         Gun76 = "usn_cal_76mm", Gun20 = "usn_cal_20mm_apds", Gun127 = "usn_cal_127mm", Rim7M = "usn_rim-7m", Asroc = "usn_rur-5";

    // ammo_prices.csv, perRound (Mk 50: made up, an ASW torpedo the Mk 32 may take).
    private static readonly Dictionary<string, double> Values = new Dictionary<string, double>
    {
        [H84A] = 3.782, [H84C] = 4.550, [Sm66B] = 0.502, [Sm66E] = 1.316, [Mk46] = 1.513, [Mk50] = 2.0, [Gun76] = 0.000, [Gun20] = 0.000, [Gun127] = 0.002,
        [Rim7M] = 0.566, [Asroc] = 1.600,
    };

    private static readonly Dictionary<string, string> Targets = new Dictionary<string, string>
    {
        [H84A] = "ASuW", [H84C] = "ASuW", [Sm66B] = "AAW", [Sm66E] = "AAW", [Rim7M] = "AAW", [Mk46] = "ASW", [Mk50] = "ASW", [Asroc] = "ASW",
    };

    // taskforce_pointvalues.json "hosting" x the game's PointValueTuning Scale 1.2 x ShipCostMult 1.19.
    private const double PerryHosting = 4.51573467 * 1.2 * 1.19, SpruanceHosting = 5.01748276 * 1.2 * 1.19;

    private static Dictionary<string, int> Load(params (string Weapon, int Rounds)[] rounds) => rounds.ToDictionary(r => r.Weapon, r => r.Rounds);

    private static StorePool Pool(string id, PoolKind kind, string system, int cells, (string, int)[] standard, params string[] allowed) =>
        new StorePool { Id = id, Kind = kind, System = system, Cells = cells, Standard = standard.ToList(), Allowed = allowed.ToList() };

    // A Perry with the game's "Default" as her class's default and its "Late" as a named loadout (the unit file: a 40-cell Mk 13 of 6 Harpoon and 34 SM-1MR, a
    // torpedo magazine of 16 Mk 46 mod 5 for two Mk 32, 450 rounds of 76 mm, 20,000 of 20 mm). Price 172 (BaseCost); LoadoutCosts Late 36; AmmoCostShares Default
    // 84A 7, 66B 88, 76 mm 3, 20 mm 38 and Late 84C 9, 66E 123, 76 mm 3, 20 mm 39. `mk13Allowed`: other weapons the Mk 13 may take; `premium` P6's.
    private static ShipSpec PerrySpec(string[] mk13Allowed = null, Func<string, double> premium = null, bool shares = true, string classDefault = "Default")
    {
        Dictionary<string, int> guns = Load((Gun76, 450), (Gun20, 20000));
        Dictionary<string, int> With(params (string, int)[] rounds)
        {
            var load = new Dictionary<string, int>(guns);
            foreach (var (w, n) in rounds)
                load[w] = n;
            return load;
        }
        // ((P1) `classDefault`: the loadout she sails in by default, "Late" for a 1985 Perry; her value 172 is the game's "Default" price.)
        var spec = new ShipSpec { IniName = Perry, DefaultLoadout = classDefault, Value = 172 };
        spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = With((H84A, 6), (Sm66B, 34), (Mk46, 16)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "Late", Ammo = With((H84C, 6), (Sm66E, 34), (Mk46, 16)) });
        spec.Ammo = spec.Loadouts.Single(l => l.Name == classDefault).Ammo;
        string[] allowed = mk13Allowed ?? new string[0];
        spec.Pools["Default"] = new List<StorePool>
        {
            Pool("WeaponMagazineMK13", PoolKind.Magazine, "MK13", 40, new[] { (H84A, 6), (Sm66B, 34) }, allowed),
            Pool("WeaponMagazineTorpedo", PoolKind.Magazine, "MK32", 16, new[] { (Mk46, 16) }, Mk50),
        };
        spec.Pools["Late"] = new List<StorePool>
        {
            Pool("WeaponMagazineMK13Late", PoolKind.Magazine, "MK13", 40, new[] { (H84C, 6), (Sm66E, 34) }),
            Pool("WeaponMagazineTorpedo", PoolKind.Magazine, "MK32", 16, new[] { (Mk46, 16) }, Mk50),
        };
        StoreLayout.Price(spec, new PriceRules
        {
            Value = w => Values.TryGetValue(w, out double v) ? v : 0, Torpedo = w => w.StartsWith("usn_mk"), Price = 172, AirHosting = PerryHosting,
            LoadoutCost = new Dictionary<string, int> { ["Late"] = 36, ["Default"] = 0 },
            Shares = !shares ? null : new Dictionary<string, Dictionary<string, int>>
            {
                ["Default"] = new Dictionary<string, int> { [H84A] = 7, [Sm66B] = 88, [Gun76] = 3, [Gun20] = 38 },
                ["Late"] = new Dictionary<string, int> { [H84C] = 9, [Sm66E] = 123, [Gun76] = 3, [Gun20] = 39 },
            },
            Target = w => Targets.TryGetValue(w, out string t) ? t : null,
            Premium = premium ?? (w => 1),
        });
        return spec;
    }

    // A Spruance in the game's "Default" (her unit file: 24 Sea Sparrow in the Mk 29's magazine, 8 Harpoon on two Mk 141, 24 ASROC in its magazine, 16 Mk 46 mod 5
    // in the Mk 32s' magazine, 2 x 600 rounds of 127 mm, 20,000 of 20 mm). Price 249 (BaseCost 158 + LoadoutCosts Default 91); AmmoCostShares Default 7M 104,
    // 84C 24, 127 mm 11, 20 mm 41: no share for the ASROC nor the torpedoes.
    private static ShipSpec SpruanceSpec()
    {
        var spec = new ShipSpec { IniName = Spruance, DefaultLoadout = "Default", Value = 249,
                                  Ammo = Load((Rim7M, 24), (H84C, 8), (Asroc, 24), (Mk46, 16), (Gun127, 1200), (Gun20, 20000)) };
        spec.Pools["Default"] = new List<StorePool>
        {
            Pool("WeaponMagazine_SAM", PoolKind.Magazine, "MK29", 24, new[] { (Rim7M, 24) }),
            Pool("WeaponSystem2", PoolKind.Launcher, "MK141", 8, new[] { (H84C, 8) }),
            Pool("WeaponMagazineASROC", PoolKind.Magazine, "ASROC", 24, new[] { (Asroc, 24) }),
            Pool("WeaponMagazineTorpedo", PoolKind.Magazine, "MK32", 16, new[] { (Mk46, 16) }),
        };
        StoreLayout.Price(spec, new PriceRules
        {
            Value = w => Values.TryGetValue(w, out double v) ? v : 0, Torpedo = w => w.StartsWith("usn_mk"), Price = 249, AirHosting = SpruanceHosting,
            Shares = new Dictionary<string, Dictionary<string, int>> { ["Default"] = new Dictionary<string, int> { [Rim7M] = 104, [H84C] = 24, [Gun127] = 11, [Gun20] = 41 } },
            Target = w => Targets.TryGetValue(w, out string t) ? t : null,
        });
        return spec;
    }

    private static bool Near(double a, double b, double within = 0.005) => Math.Abs(a - b) <= within;

    private static string Prices(ShipSpec spec, string loadout) =>
        string.Join(", ", spec.PricesFor(loadout).OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key} {e.Value:0.####}"));

    // A catalogue as the tests' with these classes' specs as given (each call a copy of the made spec's fields; FixedCatalog makes a new spec each call).
    private static CustomWeaponsTests.Bare Catalog(params ShipSpec[] specs) =>
        new CustomWeaponsTests.Bare(new FixedCatalog(), (unit, spec) =>
        {
            ShipSpec made = specs.FirstOrDefault(s => s.IniName == unit);
            if (made == null)
                return;
            spec.DefaultLoadout = made.DefaultLoadout;
            spec.Value = made.Value;
            spec.VariantLoadouts = made.VariantLoadouts;
            spec.Ammo = made.Ammo;
            spec.Loadouts = made.Loadouts;
            spec.Pools = made.Pools;
            spec.RoundPrice = made.RoundPrice;
            spec.LoadoutRoundPrice = made.LoadoutRoundPrice;
            spec.LoadoutCost = made.LoadoutCost;
            spec.Premium = made.Premium;
        });

    private static Shipyards Yards(IUnitCatalog catalog)
    {
        CampaignSim sim = TestWorld.NewSim();
        return new Shipyards(sim.State, catalog);
    }

    private static ShipFit Set(ShipSpec spec, string loadout, ShipFit fit, string pool, string weapon, int rounds)
    {
        string refused = Fits.Set(spec, loadout, fit, pool, weapon, rounds, out ShipFit changed);
        Assert.True(refused == null, $"set {weapon} {rounds}: {refused}");
        return changed;
    }

    // --- The plan's check: the Perry in "Default" (P1-P5, P7) --------------------------------------------------------------------------------

    // B = (172 − 6.45) × 0.5 = 82.8; her whole load 6 × 3.782 + 34 × 0.502 + 16 × 0.1513 + guns at 0 = 42.18: U = 1.96, kept at 1.25. Shares: Harpoon 7 × 0.5 /
    // 22.69 = 0.154, SM-1MR 88 × 0.5 / 17.07 = 2.578; the guns' value 0, no multiplier. With 47.5 + without 3.0 under 82.8: no scale-down; the floor lifts the
    // Harpoon to 1. A round: 3.78, 1.29, 0.19; her pools 22.7 + 44.0 + 3.0 = 70; empty 102; standard 172.
    public static void ThePerryAsTheGamePricesHer()
    {
        ShipSpec spec = PerrySpec();
        Assert.True(Near(Fits.Multiplier(172, PerryHosting, spec.AmmoFor("Default"), Values.ToDictionary(e => e.Key, e => e.Key == Mk46 ? e.Value * 0.1 : e.Value)), 1.25, 1e-9),
                    "U kept at 1.25");
        Assert.True(Near(Fits.Price(spec, null, H84A), 3.782, 1e-9) && Near(Fits.Price(spec, null, Sm66B), 0.502 * 44 / 17.068, 1e-9) && Near(Fits.Price(spec, null, Mk46), 0.1513 * 1.25, 1e-9),
                    Prices(spec, null));
        Assert.True(Near(Fits.Price(spec, null, H84A), 3.78) && Near(Fits.Price(spec, null, Sm66B), 1.29) && Near(Fits.Price(spec, null, Mk46), 0.19), "3.78, 1.29, 0.19");
        Assert.True(!spec.PricesFor(null).ContainsKey(Gun76) && !spec.PricesFor(null).ContainsKey(Gun20), "the guns: reckoned, never priced");
        var entry = new CatalogueEntry { unit = Perry, side = "blue", cost = 172 };
        Shipyards yards = Yards(Catalog(spec));
        Assert.True(Fits.StandardValue(spec, "Default") == 70 && yards.EmptyCostOf(entry) == 102 && yards.OrderCostOf(entry) == 172 && yards.ShipCostOf(entry) == 172,
                    $"{Fits.StandardValue(spec, "Default")} of weapons, {yards.EmptyCostOf(entry)} empty, {yards.OrderCostOf(entry)} standard");
        // (P5's last line) No cost shares from the game: every weapon at U, as R2 had it: 53 of weapons, 119 empty.
        ShipSpec plain = PerrySpec(shares: false);
        Assert.True(Near(Fits.Price(plain, null, H84A), 3.782 * 1.25, 1e-9) && Near(Fits.Price(plain, null, Sm66B), 0.502 * 1.25, 1e-9) && Fits.StandardValue(plain, null) == 53,
                    $"no shares: {Prices(plain, null)}, {Fits.StandardValue(plain, null)}");
    }

    // --- A second named loadout: the game's "Late" (P1, P3-P5, P7, R6) ------------------------------------------------------------------------

    // Price 172 + 36 = 208; B = 100.8; her whole load 6 × 4.550 + 34 × 1.316 + 16 × 0.1513 = 74.46: U = 1.35, kept at 1.25. Shares: Harpoon C 9 × 0.5 / 27.3 = 0.165,
    // SM-1MR (66E) 123 × 0.5 / 44.74 = 1.374; 66 + 3.0 under 100.8: no scale-down; the Harpoon lifted to 1. A round: 4.55, 1.81, 0.19; her pools 27.3 + 61.5 + 3.0
    // = 92; empty 116; standard 208.
    public static void ThePerrysLateFitIsANamedLoadoutOfItsOwn()
    {
        ShipSpec spec = PerrySpec();
        Assert.True(spec.CostOver("Late") == 36 && spec.CostOver("Default") == 0 && spec.CostOver(null) == 0, "P1: Late 36 more");
        Assert.True(Near(Fits.Price(spec, "Late", H84C), 4.550, 1e-9) && Near(Fits.Price(spec, "Late", Sm66E), 61.5 / 34, 1e-9) && Near(Fits.Price(spec, "Late", Mk46), 0.189125, 1e-9),
                    Prices(spec, "Late"));
        Assert.True(Near(Fits.Price(spec, "Late", H84C), 4.55) && Near(Fits.Price(spec, "Late", Sm66E), 1.81) && Near(Fits.Price(spec, "Late", Mk46), 0.19), "4.55, 1.81, 0.19");
        Assert.True(Near(Fits.Price(spec, "Default", Sm66E), 1.316 * 1.25, 1e-9), "the same weapon, another loadout's price: 66E in Default by U (no share there)");
        var entry = new CatalogueEntry { unit = Perry, side = "blue", cost = 172 };
        Shipyards yards = Yards(Catalog(spec));
        Assert.True(Fits.StandardValue(spec, "Late") == 92 && yards.EmptyCostOf(entry, "Late") == 116 && yards.OrderCostOf(entry, "Late") == 208 && yards.ShipCostOf(entry, "Late") == 208,
                    $"{Fits.StandardValue(spec, "Late")} of weapons, {yards.EmptyCostOf(entry, "Late")} empty, {yards.OrderCostOf(entry, "Late")} standard");
    }

    // (P7, R6) A refit Default → Late → Default nets nothing: 208 − 172 = 36 paid, 36 back; with a custom fit of Default first, its worth against Late's.
    public static void ARefitToTheLateFitAndBackNetsNothing()
    {
        ShipSpec made = PerrySpec();
        CampaignSim sim = CustomWeaponsTests.RefitWorld(Catalog(made));
        sim.State.Definition.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0, cost = 172 });
        var (group, ship) = CustomWeaponsTests.InPort(sim, unit: Perry, name: "USS Perry");
        RefitOffer there = sim.Refits.Quote(group, ship, "Late");
        Assert.True(there != null && there.Points == 36, $"Default → Late: {there?.Points}");
        ship.Loadout = "Late";
        RefitOffer back = sim.Refits.Quote(group, ship, "Default");
        Assert.True(back != null && back.Points == -36 && there.Points + back.Points == 0, $"Late → Default: {back?.Points}");
        // A custom fit of Default (4 Harpoon off: 15.1 less, 87 → her worth 102 + 55 = 157), to Late's 208 and back to that fit.
        ShipSpec spec = sim.Catalog.Ship(Perry);
        ShipFit custom = Set(spec, "Default", null, "WeaponMagazineMK13", H84A, 2);
        ship.Loadout = null;
        ship.Fit = custom;
        RefitOffer up = sim.Refits.Quote(group, ship, "Late");
        ship.Loadout = "Late";
        ship.Fit = null;
        RefitOffer down = sim.Refits.Quote(group, ship, "Default", custom);
        Assert.True(Fits.Value(spec, "Default", custom) == 55 && up.Points == 208 - 157 && down.Points == -up.Points, $"{Fits.Value(spec, "Default", custom)}: {up.Points} / {down.Points}");
    }

    // --- A launcher weapon outside the shares: the Spruance (P5's U) ---------------------------------------------------------------------------

    // Price 249, hosting 7.16, B = 120.92; her whole load 8 × 4.55 + 24 × 0.566 + 24 × 1.6 + 16 × 0.1513 + 1,200 × 0.002 = 93.20: U = 1.30, kept at 1.25. Shares:
    // Sea Sparrow 104 × 0.5 / 13.58 = 3.83, Harpoon 24 × 0.5 / 36.4 = 0.33, 127 mm 11 × 0.5 / 2.4 = 2.29; with 69.5 + without (ASROC and torpedoes at U) 51.0 =
    // 120.53, just under 120.92: no scale-down; the Harpoon lifted to 1. A round: Sea Sparrow 2.17, Harpoon 4.55, ASROC 2.00 and Mk 46 0.19 by U; her pools
    // 36.4 + 52 + 48 + 3.0 = 139; empty 110.
    public static void TheSpruancesAsrocAndTorpedoesAreByTheClasssOwnMultiplier()
    {
        ShipSpec spec = SpruanceSpec();
        Assert.True(Near(Fits.Price(spec, null, Asroc), 1.6 * 1.25, 1e-9) && Near(Fits.Price(spec, null, Mk46), 0.1513 * 1.25, 1e-9), $"ASROC and Mk 46 by U: {Prices(spec, null)}");
        Assert.True(Near(Fits.Price(spec, null, Rim7M), 52.0 / 24, 1e-9) && Near(Fits.Price(spec, null, H84C), 4.55, 1e-9), $"by their shares: {Prices(spec, null)}");
        var entry = new CatalogueEntry { unit = Spruance, side = "blue", cost = 249 };
        Shipyards yards = Yards(Catalog(spec));
        Assert.True(Fits.StandardValue(spec, null) == 139 && yards.EmptyCostOf(entry) == 110 && yards.OrderCostOf(entry) == 249,
                    $"{Fits.StandardValue(spec, null)} of weapons, {yards.EmptyCostOf(entry)} empty, {yards.OrderCostOf(entry)} standard");
    }

    // --- P5 step by step ------------------------------------------------------------------------------------------------------------------

    // Step 2: a weapon the Mk 13 may take, of a standard weapon's target type there, takes its multiplier: SM-1MR 66E (AAW) the 66B's 2.578 (1.316 × 2.578 = 3.39, not
    // U's 1.65); Harpoon C (ASuW) the 84A's 0.154, then lifted to 1 (step 4); the Mk 50 in the Mk 32 (no share there) U. Of several, the highest.
    public static void StepTwoANewerWeaponInheritsInItsSystem()
    {
        ShipSpec spec = PerrySpec(mk13Allowed: new[] { Sm66E, H84C });
        Assert.True(Near(Fits.Price(spec, null, Sm66E), 1.316 * 44 / 17.068, 1e-9) && Near(Fits.Price(spec, null, H84C), 4.55, 1e-9) && Near(Fits.Price(spec, null, Mk50), 0.2 * 1.25, 1e-9),
                    Prices(spec, null));
        // (Of two standard AAW weapons in one system, 3 and 2: the allowed AAW one takes 3; an ASW one there U; one of another system U.)
        var standard = Load(("a1", 10), ("a2", 10), ("t", 10));
        var values = new Dictionary<string, double> { ["a1"] = 1, ["a2"] = 1, ["b"] = 1, ["sub"] = 1, ["t"] = 1, ["far"] = 1 };
        var inputs = new Fits.PriceInputs
        {
            Price = 1000, Standard = standard, Values = values,
            Shares = new Dictionary<string, int> { ["a1"] = 60, ["a2"] = 40 },
            Pools = new List<StorePool>
            {
                Pool("VLS", PoolKind.Magazine, "VLS", 40, new[] { ("a1", 10), ("a2", 10) }, "b", "sub"),
                Pool("Tubes", PoolKind.Launcher, "Mk 32", 10, new[] { ("t", 10) }, "far"),
            },
            Targets = new Dictionary<string, string> { ["a1"] = "AAW", ["a2"] = "AAW", ["b"] = "AAW", ["sub"] = "ASW", ["far"] = "AAW", ["t"] = "ASW" },
        };
        Dictionary<string, double> prices = Fits.LoadoutPrices(inputs);
        Assert.True(prices["a1"] == 3 && prices["a2"] == 2 && prices["b"] == 3 && prices["sub"] == 1.25 && prices["far"] == 1.25 && prices["t"] == 1.25,
                    string.Join(", ", prices.Select(p => $"{p.Key} {p.Value}")));
    }

    // Step 3: shares over the budget scale down. Price 100, no hosting: B 50; "a" 10 rounds of 1 with a share of 100 (M 5: 50), "b" 10 of 1 without (U = 50 / 20 =
    // 2.5, kept at 1.25: 12.5); 62.5 over 50: M × (50 − 12.5) / 50 = 0.75, 3.75. The scale-down's floor: "b" 400 rounds (U 0.25: 100, all the budget and more):
    // (50 − 50) / with is 0, kept at 0.05: a share of 800 (M 40) comes to 2. ("b" of another target type: else step 2 gives it "a"'s multiplier, as the game
    // does, an unknown type alike to an unknown one.)
    public static void StepThreeSharesOverTheBudgetScaleDown()
    {
        var values = new Dictionary<string, double> { ["a"] = 1, ["b"] = 1 };
        var pools = new List<StorePool> { Pool("VLS", PoolKind.Magazine, "VLS", 500, new[] { ("a", 10), ("b", 10) }) };
        var targets = new Dictionary<string, string> { ["a"] = "AAW", ["b"] = "ASuW" };
        Dictionary<string, double> prices = Fits.LoadoutPrices(new Fits.PriceInputs
        {
            Price = 100, Standard = Load(("a", 10), ("b", 10)), Values = values, Shares = new Dictionary<string, int> { ["a"] = 100 }, Pools = pools, Targets = targets,
        });
        Assert.True(Near(prices["a"], 3.75, 1e-9) && prices["b"] == 1.25, $"scaled by 0.75: {prices["a"]}, {prices["b"]}");
        // (Both of unknown type: "b" takes "a"'s 5 (step 2), 100 over 50, both scaled by a half: 2.5.)
        prices = Fits.LoadoutPrices(new Fits.PriceInputs
        {
            Price = 100, Standard = Load(("a", 10), ("b", 10)), Values = values, Shares = new Dictionary<string, int> { ["a"] = 100 }, Pools = pools,
        });
        Assert.True(Near(prices["a"], 2.5, 1e-9) && Near(prices["b"], 2.5, 1e-9), $"unknown alike: {prices["a"]}, {prices["b"]}");
        prices = Fits.LoadoutPrices(new Fits.PriceInputs
        {
            Price = 100, Standard = Load(("a", 10), ("b", 400)), Values = values, Shares = new Dictionary<string, int> { ["a"] = 800 }, Pools = pools, Targets = targets,
        });
        Assert.True(Near(prices["a"], 2, 1e-9) && prices["b"] == 0.25, $"the 0.05 floor: {prices["a"]}, {prices["b"]}");
        // (No budget at all (the price all air hosting): scaled to the 0.05 floor, then lifted to 1 by step 4.)
        prices = Fits.LoadoutPrices(new Fits.PriceInputs
        {
            Price = 100, AirHosting = 100, Standard = Load(("a", 10), ("b", 10)), Values = values, Shares = new Dictionary<string, int> { ["a"] = 100 }, Pools = pools, Targets = targets,
        });
        Assert.True(prices["a"] == 1 && prices["b"] == 0.25, $"no budget: {prices["a"]}, {prices["b"]}");
    }

    // Step 4: no weapon's own multiplier under 1 (the Perry's Harpoon at 0.154 costs its catalogue value, 3.782); a share on a weapon worth nothing (her guns) or
    // not in her standard load gives none.
    public static void StepFourTheFloorOfOne()
    {
        Dictionary<string, double> own = Fits.ShareMultipliers(new Fits.PriceInputs
        {
            Price = 172, AirHosting = PerryHosting, Standard = Load((H84A, 6), (Sm66B, 34), (Gun76, 450)), Values = Values,
            Shares = new Dictionary<string, int> { [H84A] = 7, [Sm66B] = 88, [Gun76] = 3, [H84C] = 9 },
        }, 1.25);
        Assert.True(own[H84A] == 1 && Near(own[Sm66B], 44 / 17.068, 1e-9) && !own.ContainsKey(Gun76) && !own.ContainsKey(H84C),
                    string.Join(", ", own.Select(p => $"{p.Key} {p.Value}")));
        Assert.True(Fits.ShareMultipliers(new Fits.PriceInputs { Price = 172, Standard = Load((H84A, 6)), Values = Values }, 1.25).Count == 0, "no shares: none");
    }

    // --- P6: the premium ---------------------------------------------------------------------------------------------------------------------

    // The 66E allowed in the Mk 13 (3.39 a round) not yet in full production (x2), and the 66B too: the 66E, not in her standard load, costs double from its first
    // round; the 66B only beyond her standard 34. Affordable agrees with Value at the edge.
    public static void APremiumOnlyBeyondTheStandardTotal()
    {
        Assert.True(Fits.Premium(true, true) == 4 && Fits.Premium(false, true) == 2 && Fits.Premium(false, false) == 1, "4 before service, 2 before full production");
        ShipSpec spec = PerrySpec(mk13Allowed: new[] { Sm66E }, premium: w => w == Sm66E || w == Sm66B ? 2 : 1);
        double sm66e = 1.316 * 44 / 17.068;
        Assert.True(Near(Fits.Price(spec, null, Sm66E), sm66e, 1e-9) && Fits.PremiumOf(spec, Sm66E) == 2 && Fits.PremiumOf(spec, H84A) == 1, "the price shown is the plain one");
        Assert.True(Fits.StandardValue(spec, null) == 70, "her standard load: no premium");
        // 6 Harpoon, 33 66B, 1 66E: 22.69 + 42.71 + 6.79 (doubled) + 3.03 = 75.21: 75 (72 without the premium).
        ShipFit one = Set(spec, null, Set(spec, null, null, "WeaponMagazineMK13", Sm66B, 33), "WeaponMagazineMK13", Sm66E, 1);
        Assert.True(Fits.Value(spec, null, one) == 75, $"an added weapon doubled from its first round: {Fits.Value(spec, null, one)}");
        // 4 Harpoon, 36 66B: 15.13 + 34 × 1.294 + 2 × 1.294 × 2 + 3.03 = 67.33: 67 (65 without).
        ShipFit more = Set(spec, null, Set(spec, null, null, "WeaponMagazineMK13", H84A, 4), "WeaponMagazineMK13", Sm66B, 36);
        Assert.True(Fits.Value(spec, null, more) == 67, $"a standard weapon doubled beyond her 34 only: {Fits.Value(spec, null, more)}");
        // Affordable: 6 Harpoon, 30 66B (64.54); each 66E 6.79: two make 78.11 (78), three 84.90 (85). At most 78: two, though the plain price says three.
        ShipFit room = Set(spec, null, null, "WeaponMagazineMK13", Sm66B, 30);
        int most = Fits.Affordable(spec, null, room, "WeaponMagazineMK13", Sm66E, 78);
        Assert.True(most == 2 && Fits.Value(spec, null, Set(spec, null, room, "WeaponMagazineMK13", Sm66E, 2)) == 78 && Fits.Value(spec, null, Set(spec, null, room, "WeaponMagazineMK13", Sm66E, 3)) == 85,
                    $"the edge: {most}");
        Assert.True(Fits.Affordable(spec, null, room, "WeaponMagazineMK13", Sm66E, 77) == 1 && Fits.Affordable(spec, null, room, "WeaponMagazineMK13", Sm66E, 64) == 0, "one less, none");
    }

    // --- P1: a standard ship costs the game's price of the fit she sails in -------------------------------------------------

    // A 1985 Perry sails her Late fit: her class's value 172 (the game's "Default" price) + Late's 36: STANDARD 208, weapons 92, empty 116, Late's prices a
    // round; "Default" as a named fit 172 / 70 / 102. The AI's side pays the same; an entry's own cost is her default fit's; what sinking her is worth stays 172.
    public static void ALatePerryCostsTheGamesLatePrice()
    {
        ShipSpec spec = PerrySpec(classDefault: "Late");
        Shipyards yards = Yards(Catalog(spec));
        var entry = new CatalogueEntry { unit = Perry, side = "blue" };
        Assert.True(spec.CostOver(null) == 36 && spec.CostOver("Default") == 0 && spec.CostOverDefault("Default") == -36, "Late 36 over Default");
        Assert.True(Shipyards.CostOf(Catalog(spec), entry) == 208 && yards.CostOf(entry) == 208 && yards.OrderCostOf(entry) == 208 && yards.ShipCostOf(entry) == 208,
                    $"STANDARD {yards.OrderCostOf(entry)}");
        Assert.True(Fits.StandardValue(spec, null) == 92 && yards.EmptyCostOf(entry) == 116, $"{Fits.StandardValue(spec, null)} of weapons, {yards.EmptyCostOf(entry)} empty");
        Assert.True(Near(Fits.Price(spec, null, H84C), 4.550, 1e-9) && Near(Fits.Price(spec, null, Sm66E), 61.5 / 34, 1e-9) && Near(Fits.Price(spec, null, Mk46), 0.189125, 1e-9),
                    Prices(spec, null));
        Assert.True(yards.OrderCostOf(entry, "Default") == 172 && yards.EmptyCostOf(entry, "Default") == 102 && Fits.StandardValue(spec, "Default") == 70,
                    $"Default as a named fit: {yards.OrderCostOf(entry, "Default")} / {yards.EmptyCostOf(entry, "Default")}");
        Assert.True(Near(Scoring.ShipValue(spec), 172, 1e-9), "what sinking her is worth: her value");
        var red = new CatalogueEntry { unit = Perry, side = "red" };
        Assert.True(yards.CostOf(red) == 208 && yards.OrderCostOf(red) == 208, "the AI's side: the same price");
        var own = new CatalogueEntry { unit = Perry, side = "blue", cost = 200 };
        Assert.True(yards.OrderCostOf(own) == 200 && yards.OrderCostOf(own, "Default") == 164 && yards.EmptyCostOf(own) == 108, $"an entry's own cost: {yards.OrderCostOf(own, "Default")}");
    }

    // (P7) A refit Late → Default → Late: 172 − 208 back, then 36 paid: nothing net.
    public static void ARefitFromTheFitOfTheYearAndBackNetsNothing()
    {
        CampaignSim sim = CustomWeaponsTests.RefitWorld(Catalog(PerrySpec(classDefault: "Late")));
        sim.State.Definition.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0 });
        var (group, ship) = CustomWeaponsTests.InPort(sim, unit: Perry, name: "USS Perry");
        RefitOffer down = sim.Refits.Quote(group, ship, "Default");
        ship.Loadout = "Default";
        RefitOffer up = sim.Refits.Quote(group, ship, "Late");
        Assert.True(down != null && up != null && down.Points == -36 && up.Points == 36, $"{down?.Points} / {up?.Points}");
    }

    // The Spruance shape: the game lists "Default" 91 over BaseCost 158 and nothing for "Early" (pointvalues: Default 249, Early 158). Her value 249 is the
    // "Default" price; the game adapter keeps Early at 0 − 91. In Default: 249; Early (no pools here) as a named fit: 158, the game's price, no 10 %; a
    // campaign whose fit of the year is Early: 158.
    public static void TheSpruanceShapePricesEachFitAsTheGame()
    {
        ShipSpec spec = SpruanceSpec();
        spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = spec.Ammo });
        spec.Loadouts.Add(new ShipLoadout { Name = "Early", Year = 1975, Ammo = new Dictionary<string, int>(spec.Ammo) });
        spec.LoadoutCost["Early"] = -91;
        var entry = new CatalogueEntry { unit = Spruance, side = "blue" };
        Shipyards yards = Yards(Catalog(spec));
        Assert.True(yards.OrderCostOf(entry) == 249 && yards.OrderCostOf(entry, "Early") == 158 && yards.EmptyCostOf(entry) == 110, $"{yards.OrderCostOf(entry)} / {yards.OrderCostOf(entry, "Early")}");
        spec.DefaultLoadout = "Early";
        Assert.True(Yards(Catalog(spec)).OrderCostOf(entry) == 158 && Yards(Catalog(spec)).OrderCostOf(entry, "Default") == 249 + 0, "Early the fit of the year: 158");
    }

    // A Career pick of the Late Perry counts 208 (110 + 92 hull and weapons; empty 116).
    public static void ACareerPickOfTheLatePerryCosts208()
    {
        CampaignSim sim = CustomWeaponsTests.RefitWorld(Catalog(PerrySpec(classDefault: "Late")));
        CampaignDefinition definition = sim.State.Definition;
        definition.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0 });
        CareerStarts.StartClass perry = CareerStarts.Catalogue(definition, sim.Catalog, "US").Single(c => c.Unit == Perry);
        var pick = new CareerStarts.Pick { Units = { Perry } };
        Assert.True(perry.Price == 208 && perry.EmptyPrice == 116 && CareerStarts.CostOf(definition, sim.Catalog, null, "US", pick) == 208,
                    $"{perry.Price} / {perry.EmptyPrice} / {CareerStarts.CostOf(definition, sim.Catalog, null, "US", pick)}");
    }

    // --- Custom weapons, Career fit choice -------------------------------------------------------------------------
    // A 1985 Perry picked in Default at a Career start: 172 with her standard weapons (102 + 70), as the Shipyard prices that fit; her fit of the year Late
    // 208 (116 + 92), named or not; a pick from before the choice (Units, or a ship with no loadout) her fit of the year as before; a fit not of her class
    // refused.
    public static void ACareerPickOfTheDefaultPerryCosts172()
    {
        CampaignSim sim = CustomWeaponsTests.RefitWorld(Catalog(PerrySpec(classDefault: "Late")));
        CampaignDefinition definition = sim.State.Definition;
        definition.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0 });
        CareerStarts.StartClass perry = CareerStarts.Catalogue(definition, sim.Catalog, "US").Single(c => c.Unit == Perry);
        CareerStartDefinition tf = CareerStarts.For(definition, "US").First(s => s.kind == CareerStartKind.Tf);
        Assert.True(perry.Cost == 208 && perry.Tier == 0 && perry.Price == 208 && perry.EmptyPrice == 116, $"the class: cost {perry.Cost}, tier {perry.Tier}");
        Assert.True(CareerStarts.ShipPriceOf(sim.Catalog, perry, null, "Default") == 172 && CareerStarts.EmptyPriceOf(sim.Catalog, perry, "Default") == 102
                    && CareerStarts.ShipPriceOf(sim.Catalog, perry, null, "Late") == 208 && CareerStarts.EmptyPriceOf(sim.Catalog, perry, "Late") == 116
                    && CareerStarts.ShipPriceOf(sim.Catalog, perry, null) == 208, $"Default {CareerStarts.ShipPriceOf(sim.Catalog, perry, null, "Default")} / {CareerStarts.EmptyPriceOf(sim.Catalog, perry, "Default")}");
        CareerStarts.Pick Picked(params string[] loadouts) => new CareerStarts.Pick { Ships = loadouts.Select(l => new CareerStarts.PickedShip { Unit = Perry, Loadout = l }).ToList() };
        Assert.True(CareerStarts.CostOf(definition, sim.Catalog, tf, "US", Picked("Default")) == 172 && CareerStarts.CostOf(definition, sim.Catalog, tf, "US", Picked("Late")) == 208
                    && CareerStarts.CostOf(definition, sim.Catalog, tf, "US", Picked(new string[] { null })) == 208
                    && CareerStarts.CostOf(definition, sim.Catalog, tf, "US", new CareerStarts.Pick { Units = { Perry } }) == 208
                    && CareerStarts.CostOf(definition, sim.Catalog, tf, "US", Picked("Default", null)) == 380, "the pick's cost: each ship in her fit");
        Assert.True(CareerStarts.Refused(definition, sim.Catalog, tf, "US", Picked("Default", null)) == null
                    && CareerStarts.Refused(definition, sim.Catalog, tf, "US", new CareerStarts.Pick { Units = { Perry } }) == null, "picks in Default and in the fit of the year taken; an old pick too");
        // (Her weapons edited in Default: of Default's pools, priced at Default's empty price.)
        ShipSpec spec = sim.Catalog.Ship(Perry);
        ShipFit fewer = Set(spec, "Default", null, "WeaponMagazineMK13", H84A, 2);
        var edited = new CareerStarts.Pick { Ships = { new CareerStarts.PickedShip { Unit = Perry, Loadout = "Default", Fit = fewer } } };
        Assert.True(CareerStarts.CostOf(definition, sim.Catalog, tf, "US", edited) == 102 + Fits.Value(spec, "Default", fewer) && CareerStarts.Refused(definition, sim.Catalog, tf, "US", edited) == null,
                    $"an edited Default fit: {CareerStarts.CostOf(definition, sim.Catalog, tf, "US", edited)}");
        string foreign = CareerStarts.Refused(definition, sim.Catalog, tf, "US", Picked("Bogus"));
        Assert.True(foreign != null && foreign.Contains("is not a fit of her class"), $"a fit not of her class: {foreign}");
    }

    // (The Shipyard's rule, Shipyards.LoadoutTierOf) At a 1985 Career start: her fit of the year and a fit dated before it open; one dated 1986 "from 1986"
    // and refused by Core; an undated special fit one rank above her class's tier, "at <rank>" below it, open at it.
    public static void ACareerFitAfterTheYearIsRefused()
    {
        ShipSpec made = PerrySpec(classDefault: "Default");
        made.Loadouts.Single(l => l.Name == "Default").Year = 1977;
        made.Loadouts.Single(l => l.Name == "Late").Year = 1986;
        made.Loadouts.Add(new ShipLoadout { Name = "AntiShip", Ammo = made.Loadouts[0].Ammo });
        CampaignSim sim = CustomWeaponsTests.RefitWorld(Catalog(made));
        CampaignDefinition definition = sim.State.Definition;
        definition.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0 });
        CareerStarts.StartClass perry = CareerStarts.Catalogue(definition, sim.Catalog, "US").Single(c => c.Unit == Perry);
        CareerStartDefinition tf = CareerStarts.For(definition, "US").First(s => s.kind == CareerStartKind.Tf);
        List<RankDefinition> ranks = Shipyards.RanksOf(definition, "blue");
        Assert.True(definition.start.Year == 1985 && ranks.Count > 2, "(a 1985 campaign, ranks)");
        Assert.True(CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", "Default", 0) == null && CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", null, 0) == null,
                    "her fit of the year: open");
        Assert.True(CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", "Late", 0) == "from 1986" && CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", "Late", ranks.Count - 1) == "from 1986",
                    "a fit dated after the year: closed whatever the rank");
        Assert.True(CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", "AntiShip", 0) == $"at {ranks[1].name}" && CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", "AntiShip", 1) == null,
                    $"an undated special fit: {CareerStarts.FitLock(definition, sim.Catalog, perry, "blue", "AntiShip", 0)}");
        var late = new CareerStarts.Pick { Ships = { new CareerStarts.PickedShip { Unit = Perry, Loadout = "Late" } } };
        string refused = CareerStarts.Refused(definition, sim.Catalog, tf, "US", late);
        Assert.True(refused == $"The {sim.Catalog.DisplayName(Perry)} can't be bought in her Late fit: from 1986.", $"refused: {refused}");
        var special = new CareerStarts.Pick { Ships = { new CareerStarts.PickedShip { Unit = Perry, Loadout = "AntiShip" } } };
        Assert.True(CareerStarts.Refused(definition, sim.Catalog, tf, "US", special) != null && CareerStarts.Refused(definition, sim.Catalog, tf, "US", special, rank: 1) == null,
                    "the special fit: refused below the rank, taken at it");
        // (The Shipyard's own rule unchanged: the same tiers from the shared helper.)
        var entry = new CatalogueEntry { unit = Perry, side = "blue", tier = 0 };
        Assert.True(sim.Shipyards.LoadoutTier(entry, "Late") == Shipyards.LoadoutTierOf(sim.Catalog.Ship(Perry), "Late", 1985, 0, ranks.Count) && sim.Shipyards.LoadoutTier(entry, "Late") == 1
                    && sim.Shipyards.LoadoutTier(entry, "AntiShip") == 1 && sim.Shipyards.LoadoutTier(entry, "Default") == 0, "the Shipyard's tiers");
    }

    // A Career start's ship picked in Default sails in it (Hull.Loadout "Default", her Default rounds aboard), one in her fit of the year with none
    // (as a Shipyard order keeps it); a named hull with her own variant fit sails it only when it costs what was paid for the fit picked.
    public static void ACareerShipSailsInTheFitPicked()
    {
        ShipSpec made = PerrySpec(classDefault: "Late");
        var catalog = Catalog(made);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.catalogue.Add(new CatalogueEntry { unit = Perry, side = "blue", nation = "US", tier = 0 });
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { Mode = CampaignMode.Career }), CustomWeaponsTests.NavOf(definition, "east_asia_1985"), catalog);
        sim.State.Command.Sync(sim.State);
        CareerStartDefinition tf = CareerStarts.For(definition, "US").First(s => s.kind == CareerStartKind.Tf);
        var pick = new CareerStarts.Pick { Ships = { new CareerStarts.PickedShip { Unit = Perry, Loadout = "Default" }, new CareerStarts.PickedShip { Unit = Perry, Loadout = "Late" } } };
        int before = sim.State.TaskForces.Sum(t => t.Ships.Count);
        string applied = CareerStarts.Apply(sim, tf, "US", pick);
        Assert.True(applied == null, $"the start taken: {applied}");
        TaskForce group = sim.State.TaskForces.Single(t => t.Ships.Count == 2 && t.Ships.All(h => h.UnitIni == Perry));
        Hull inDefault = group.Ships[0], inLate = group.Ships[1];
        Assert.True(inDefault.Loadout == "Default" && inDefault.Fit == null && inDefault.Ammo.TryGetValue(H84A, out int a) && a == 6 && (!inDefault.Ammo.TryGetValue(H84C, out int none) || none == 0)
                    && inLate.Loadout == null && inLate.Fit == null && inLate.Ammo.TryGetValue(H84C, out int c) && c == 6, $"Default {inDefault.Loadout}, Late {inLate.Loadout ?? "her fit of the year"}");
        // (The named hull's rule: her own variant fit Default, bought in Default: the same price, she sails it; bought in Late: the fit paid for.)
        made.VariantLoadouts["Variant1"] = "Default";
        var paidDefault = new Hull { UnitIni = Perry, Variant = "Variant1" };
        Shipyards.HullLoadout(catalog, paidDefault, 1985, paid: true, paidIn: "Default");
        var paidLate = new Hull { UnitIni = Perry, Variant = "Variant1" };
        Shipyards.HullLoadout(catalog, paidLate, 1985, paid: true);
        Assert.True(paidDefault.Loadout == "Default" && paidLate.Loadout == null, $"the named hull: {paidDefault.Loadout} / {paidLate.Loadout ?? "her fit of the year"}");
    }

    // A named hull whose own variant loadout the game prices otherwise than the fit she was bought in (a Career pick: Late, 208) sails the fit
    // paid for; one priced the same sails her own; a hull given (the opening forces, the game master's) as before.
    public static void ABoughtHullSailsTheFitPaidFor()
    {
        ShipSpec spec = PerrySpec(classDefault: "Late");
        spec.VariantLoadouts["Variant1"] = "Default";
        var catalog = Catalog(spec);
        var bought = new Hull { UnitIni = Perry, Variant = "Variant1" };
        Shipyards.HullLoadout(catalog, bought, 1985, paid: true);
        var given = new Hull { UnitIni = Perry, Variant = "Variant1" };
        Shipyards.HullLoadout(catalog, given, 1985);
        Assert.True(bought.Loadout == null && given.Loadout == "Default", $"bought {bought.Loadout ?? "her default"}, given {given.Loadout}");
        spec.LoadoutCost.Clear();
        var same = new Hull { UnitIni = Perry, Variant = "Variant1" };
        Shipyards.HullLoadout(Catalog(spec), same, 1985, paid: true);
        Assert.True(same.Loadout == "Default", "priced the same: her own");
    }

    // A class without pools whose fits the game prices (the test Knox, pools taken off, Late 90 and Land Attack 20 over Default): ordered in
    // Late at 150 + 90, no 10 %; refitted to Land Attack for the difference in worth (20), and back for −20, at half her build time; a class whose fits
    // the game doesn't price keeps the 10 % (CustomWeaponsTests.AClassWithoutPoolsRefitsAsBefore).
    public static void AClassWithoutPoolsTheGamePricesPaysItsFitsPrices()
    {
        var catalog = new CustomWeaponsTests.Bare(new FixedCatalog(), (unit, spec) => spec.Pools.Clear());
        CampaignSim sim = CustomWeaponsTests.RefitWorld(catalog);
        sim.State.StockOf("yokosuka").Add("LandAttack", 100);
        CatalogueEntry entry = sim.Refits.EntryOf("blue", "usn_ff_knox_84");
        int points = sim.State.PointsOf("blue");
        Assert.True(sim.Shipyards.OrderCostOf(entry, "Late") == sim.Shipyards.CostOf(entry) + 90 && sim.Shipyards.Order(entry, "Late") == null
                    && sim.State.PointsOf("blue") == points - sim.Shipyards.CostOf(entry) - 90, $"ordered in Late: {sim.Shipyards.OrderCostOf(entry, "Late")} for {sim.Shipyards.CostOf(entry)}");
        var (group, ship) = CustomWeaponsTests.InPort(sim);
        RefitOffer to = sim.Refits.Quote(group, ship, "LandAttack");
        Assert.True(to.Points == 20 && to.Hours == sim.Refits.DaysOf(entry) * 24, $"to Land Attack: {to.Points} p, {to.Hours} h");
        ship.Loadout = "LandAttack";
        RefitOffer back = sim.Refits.Quote(group, ship, "Default");
        Assert.True(back.Points == -20 && back.Hours == to.Hours, $"back: {back.Points} p");
    }

    // --- No rebalancing beyond P1: a standard ship costs her class's value plus the game's difference for her default fit (today's where it is 0) ----

    public static void AStandardShipCostsHerValuePlusTheGamesDifferenceForHerFit()
    {
        CampaignSim sim = CustomWeaponsTests.RefitWorld();
        Shipyards yards = sim.Shipyards;
        int checkedClasses = 0, pooled = 0;
        foreach (CatalogueEntry entry in sim.State.Definition.catalogue.Where(e => !e.aircraft && !e.ground).Concat(new[]
                 {
                     new CatalogueEntry { unit = "usn_ff_knox_84", side = "blue" }, new CatalogueEntry { unit = "usn_ffg_stores", side = "blue" },
                 }))
        {
            checkedClasses++;
            if (Fits.HasAnyPools(sim.Catalog.Ship(entry.unit)))
                pooled++;
            ShipSpec spec = sim.Catalog.Ship(entry.unit);
            int price = entry.cost > 0 ? entry.cost : (int)Math.Round(Scoring.ShipValue(spec) + spec.CostOver(null));
            Assert.True(yards.ShipCostOf(entry) == yards.CostOf(entry) && Shipyards.ShipCostOf(sim.Catalog, entry, null) == Shipyards.CostOf(sim.Catalog, entry)
                        && Shipyards.CostOf(sim.Catalog, entry) == price && (spec.CostOver(null) != 0 || entry.cost > 0 || price == (int)Math.Round(Scoring.ShipValue(spec))),
                        $"{entry.unit}: {yards.ShipCostOf(entry)} for {yards.CostOf(entry)}, wanted {price}");
        }
        foreach (ShipSpec spec in new[] { PerrySpec(), SpruanceSpec(), PerrySpec(classDefault: "Late") })
        {
            var entry = new CatalogueEntry { unit = spec.IniName, side = "blue" };
            int wanted = spec.IniName == Spruance ? 249 : spec.DefaultLoadout == "Late" ? 208 : 172;
            Assert.True(Yards(Catalog(spec)).ShipCostOf(entry) == wanted, $"{spec.IniName} in {spec.DefaultLoadout}: {Yards(Catalog(spec)).ShipCostOf(entry)}");
        }
        Assert.True(checkedClasses > 10 && pooled >= 2, $"{checkedClasses} classes, {pooled} with pools");
    }
}
