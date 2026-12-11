using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Custom weapons, CS-rules R1-R9) A ship's fit: pools, room and density, values and prices, the empty price, the Shipyard's
// order with a fit, the custom refit (points both ways, port stock held and returned, time), rearming to the fit, Career's start, DatedWeapons, saves.
// The tests' catalogue: "usn_ffg_stores" (a 40-cell Mk 13 shared by 6 "ssm" and 34 "sam", "essm" 4 to a cell; two Mk 32 mounts of 6 "mk46s"), the Knox's
// three loadouts (TestWorld.FixedCatalog), every other class without pools.
internal static class CustomWeaponsTests
{
    private const string Ffg = "usn_ffg_stores", Knox = "usn_ff_knox_84";
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    private static ShipSpec Spec(string unit) => new FixedCatalog().Ship(unit);

    private static string Of(Dictionary<string, int> load) => string.Join(", ", load.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key} {e.Value}"));

    private static ShipFit Set(ShipSpec spec, ShipFit fit, string pool, string weapon, int rounds, string loadout = null)
    {
        string refused = Fits.Set(spec, loadout, fit, pool, weapon, rounds, out ShipFit changed);
        Assert.True(refused == null, $"set {weapon} {rounds}: {refused}");
        return changed;
    }

    // --- Pools, room, density (R1, R4) ---------------------------------------------------------------------------------------------

    public static void RoomIsSharedAndDensityPacksCells()
    {
        ShipSpec spec = Spec(Ffg);
        StorePool mk13 = Fits.Pool(spec, null, "Magazine1");
        ShipFit fit = Fits.Standard(spec, null);
        Assert.True(Fits.CellsUsed(mk13, fit.Pools["Magazine1"]) == 40 && Fits.Room(mk13, fit.Pools["Magazine1"], "essm") == 0, "the standard 6 + 34 fill the 40 cells");
        Assert.True(Fits.Room(mk13, fit.Pools["Magazine1"], "sam") == 34 && Fits.Room(mk13, fit.Pools["Magazine1"], "ssm") == 6, "room for a weapon given the rest");
        fit = Set(spec, fit, "Magazine1", "sam", 30);
        Assert.True(Fits.Room(mk13, fit.Pools["Magazine1"], "essm") == 16, $"4 cells free, 4 to a cell: {Fits.Room(mk13, fit.Pools["Magazine1"], "essm")}");
        fit = Set(spec, fit, "Magazine1", "essm", 13);
        Assert.True(Fits.CellsUsed(mk13, fit.Pools["Magazine1"]) == 40, "13 at 4 to a cell take 4 cells");
        Assert.True(Fits.Set(spec, null, fit, "Magazine1", "essm", 17, out ShipFit same) == "No room in the Mk 13: 16 essm at most" && same == fit, "17 refused, the fit as it was");
        Assert.True(Fits.Set(spec, null, fit, "Magazine1", "sam", 31, out _) == "No room in the Mk 13: 30 sam at most", "a round more of sam: no room");
        // A launcher pool without a magazine: its own cells only.
        Assert.True(Fits.Set(spec, null, fit, "WeaponSystem4", "mk46s", 7, out _) == "No room in the Mk 32: 6 mk46s at most", "the two mounts hold 6");
        Assert.True(Fits.Set(spec, null, fit, "WeaponSystem4", "mk46", 1, out _) == "No room in the Mk 32 for mk46", "full of mk46s: no room for another");
        Assert.True(Fits.Set(spec, null, fit, "WeaponSystem4", "mk46", -1, out _) == "Can't go below zero", "no negative");
        // The editor's changes make new fits: the old one untouched.
        Assert.True(fit.Pools["Magazine1"]["essm"] == 13 && Set(spec, fit, "Magazine1", "essm", 0).Pools["Magazine1"].ContainsKey("essm") == false && fit.Pools["Magazine1"]["essm"] == 13, "never changed in place");
    }

    // Only allowed weapons go in; Invalid names each refusal with its sentence.
    public static void ANotAllowedWeaponAndAnOverfullPoolAreRefused()
    {
        ShipSpec spec = Spec(Ffg);
        Assert.True(Fits.Set(spec, null, null, "Magazine1", "tlam", 1, out _) == "tlam can't go in the Mk 13", "not allowed in the magazine");
        Assert.True(Fits.Set(spec, null, null, "Magazine1", "mk46", 1, out _) == "mk46 can't go in the Mk 13", "a torpedo not in the missile magazine");
        Assert.True(Fits.Set(spec, null, null, "NoSuchPool", "sam", 1, out _) == "She has no such magazine or launcher", "no such pool");
        var bad = new ShipFit();
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["sam"] = 30, ["tlam"] = 2 };
        Assert.True(Fits.Invalid(spec, null, bad) == "tlam can't go in the Mk 13", Fits.Invalid(spec, null, bad));
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["sam"] = 36, ["ssm"] = 6 };
        Assert.True(Fits.Invalid(spec, null, bad) == "No room in the Mk 13: 42 cells for 40", Fits.Invalid(spec, null, bad));
        Assert.True(Fits.Invalid(spec, null, null) == null && Fits.Invalid(spec, null, Fits.Empty(spec, null)) == null, "standard and empty are fine");
    }

    // Fill, Empty and Revert on a pool; Standard, Empty and Revert on the ship.
    public static void FillEmptyAndRevert()
    {
        ShipSpec spec = Spec(Ffg);
        ShipFit original = Set(spec, null, "Magazine1", "sam", 20);
        ShipFit empty = Fits.EmptyPool(spec, null, original, "Magazine1");
        Assert.True(empty.Pools["Magazine1"].Count == 0 && empty.Pools["WeaponSystem4"]["mk46s"] == 6, "one pool emptied, the other as it was");
        ShipFit filled = Fits.FillPool(spec, null, empty, "Magazine1");
        Assert.True(Of(filled.Pools["Magazine1"]) == "sam 34, ssm 6", $"filled to standard: {Of(filled.Pools["Magazine1"])}");
        // Another weapon kept: the standard ones up to room in order, ssm first.
        ShipFit withEssm = Fits.FillPool(spec, null, Set(spec, empty, "Magazine1", "essm", 8), "Magazine1");
        Assert.True(Of(withEssm.Pools["Magazine1"]) == "essm 8, sam 32, ssm 6", Of(withEssm.Pools["Magazine1"]));
        // Room over the standard ones: the first standard weapon takes the rest (the Knox's Land Attack magazine: 40 sam in 44 cells).
        ShipSpec knox = Spec(Knox);
        ShipFit la = Fits.FillPool(knox, "LandAttack", Fits.Empty(knox, "LandAttack"), "Magazine1");
        Assert.True(Of(la.Pools["Magazine1"]) == "sam 44", Of(la.Pools["Magazine1"]));
        Assert.True(Of(Fits.RevertPool(spec, null, filled, "Magazine1", original).Pools["Magazine1"]) == "sam 20, ssm 6", "the pool back to the original");
        Assert.True(Of(Fits.RevertPool(spec, null, filled, "Magazine1", null).Pools["Magazine1"]) == "sam 34, ssm 6", "no original: the standard");
        Assert.True(Fits.Same(spec, null, Fits.Revert(original), original) && !ReferenceEquals(Fits.Revert(original), original), "the ship's revert: a copy of the original");
        Assert.True(Fits.Same(spec, null, Fits.Standard(spec, null), null) && Fits.NoRounds(spec, null, Fits.Empty(spec, null)) && !Fits.NoRounds(spec, null, null), "the ship's Standard and Empty");
    }

    // A fit equal to the standard one is stored as none; any other a copy with its zeros dropped.
    public static void AStandardFitIsStoredAsNone()
    {
        ShipSpec spec = Spec(Ffg);
        Assert.True(Fits.Normalise(spec, null, Fits.Standard(spec, null)) == null, "standard: none");
        ShipFit changed = Set(spec, null, "Magazine1", "sam", 20);
        ShipFit back = Set(spec, changed, "Magazine1", "sam", 34);
        Assert.True(Fits.Normalise(spec, null, back) == null, "changed and changed back: none");
        ShipFit stored = Fits.Normalise(spec, null, Set(spec, changed, "Magazine1", "ssm", 0));
        Assert.True(stored != null && !stored.Pools["Magazine1"].ContainsKey("ssm") && stored.Pools["Magazine1"]["sam"] == 20 && stored.Pools["WeaponSystem4"]["mk46s"] == 6, "zeros dropped, every pool in it");
        Assert.True(Fits.Normalise(Spec("usn_dd_oneloadout"), null, new ShipFit()) == null, "a class without pools: never a fit");
    }

    // The full load of a fit: its rounds plus the standard guns; no fit: the spec's own dictionary, not a copy.
    public static void TheFullLoadIsTheFitsPlusTheGuns()
    {
        ShipSpec spec = Spec(Ffg);
        Assert.True(ReferenceEquals(Fits.FullLoad(spec, null, null), spec.Ammo) && ReferenceEquals(Logistics.FullLoad(spec, new Hull()), spec.Ammo), "no fit: the spec's own, no allocation");
        ShipFit fit = Set(spec, Set(spec, null, "Magazine1", "sam", 30), "Magazine1", "essm", 16);
        fit = Set(spec, Set(spec, fit, "WeaponSystem4", "mk46s", 2), "WeaponSystem4", "mk46", 4);
        Assert.True(Of(Fits.FullLoad(spec, null, fit)) == "essm 16, mk46 4, mk46s 2, sam 30, shell 600, ssm 6", Of(Fits.FullLoad(spec, null, fit)));
        Assert.True(Of(Logistics.FullLoad(spec, new Hull { Fit = Set(spec, null, "Magazine1", "ssm", 0) })) == "mk46s 6, sam 34, shell 600, ssm 0", "a standard weapon left out: a real 0");
        Assert.True(Of(Fits.FullLoad(Spec("usn_dd_oneloadout"), null, new ShipFit())) == "sam 40, shell 600, ssm 8", "a class without pools: as before");
    }

    // --- Values and prices (R2) ------------------------------------------------------------------------------------------------------------

    public static void AFitsValueIsRoundedOnceAtTheEnd()
    {
        ShipSpec spec = Spec(Ffg);
        Assert.True(Fits.StandardValue(spec, null) == 98 && Fits.Value(spec, null, null) == 98, $"34 × 2 + 6 × 4 + 6 × 1 = 98: {Fits.StandardValue(spec, null)}");
        ShipFit fit = Set(spec, Set(spec, null, "Magazine1", "sam", 33), "Magazine1", "essm", 1);
        Assert.True(Fits.Value(spec, null, fit) == 97, $"66 + 0.75 + 24 + 6 = 96.75: {Fits.Value(spec, null, fit)}");
        // Each round at 0.5 or 0.75 alone would round to 1 apiece; the sum once: 4 × 0.75 + 3 × 0.5 = 4.5, to 5.
        ShipFit small = Set(spec, Set(spec, Fits.Empty(spec, null), "Magazine1", "essm", 4), "WeaponSystem4", "mk46", 3);
        Assert.True(Fits.Value(spec, null, small) == 5 && Fits.Value(spec, null, Fits.Empty(spec, null)) == 0, $"{Fits.Value(spec, null, small)}");
        ShipSpec knox = Spec(Knox);
        Assert.True(Fits.StandardValue(knox, "Default") == 84 && Fits.StandardValue(knox, "Late") == 168 && Fits.StandardValue(knox, "LandAttack") == 100 && Fits.StandardValue(knox, null) == 84, "the Knox's three");
    }

    // ((The Shipyard) The most rounds the points buy, by Value's own rounding (once, at the end): the screens ask, never reckon.
    public static void TheMostThePointsBuyFollowsValuesRounding()
    {
        ShipSpec spec = Spec(Ffg);
        ShipFit fit = Set(spec, Fits.Empty(spec, null), "WeaponSystem4", "mk46", 1);
        Assert.True(Fits.Value(spec, null, fit) == 1, "(0.5, rounded: 1)");
        // 0.5 + 0.75 = 1.25, still 1 point: one essm fits a budget of 1, though 1 − 1 leaves "nothing" to a screen's own sum.
        Assert.True(Fits.Affordable(spec, null, fit, "Magazine1", "essm", 1) == 1, $"{Fits.Affordable(spec, null, fit, "Magazine1", "essm", 1)}");
        Assert.True(Fits.Affordable(spec, null, fit, "Magazine1", "essm", 4) == 5 && Fits.Value(spec, null, Set(spec, fit, "Magazine1", "essm", 5)) == 4, "0.5 + 3.75 = 4.25: 4");
        Assert.True(Fits.Affordable(spec, null, fit, "Magazine1", "essm", 0) == 0, "the rest over the budget: none");
        Assert.True(Fits.Affordable(spec, null, fit, "Magazine1", "unpriced", 0) == int.MaxValue, "no price: no limit from points");
    }

    // ((Custom weapons, prices as the game's, P2, P4; replaces R2's test) The class's own multiplier: her whole standard load worth half of (price less air
    // hosting), kept inside 0.25 to 1.25, a surface ship's torpedoes at a tenth; and the game's fallbacks.
    public static void RoundPricesAsTheBaseGameMakesThem()
    {
        var values = new Dictionary<string, double> { ["sam"] = 10, ["ssm"] = 40, ["torp"] = Fits.CatalogueValue(100, true, false), ["essm"] = 4 };
        var standard = new Dictionary<string, int> { ["sam"] = 34, ["ssm"] = 6, ["torp"] = 2 };
        // 34 × 10 + 6 × 40 + 2 × 10 (torpedoes at a tenth) = 600; half of 1,500 − 300 is 600: a multiplier of 1.
        Dictionary<string, double> prices = Fits.LoadoutPrices(new Fits.PriceInputs { Price = 1500, AirHosting = 300, Standard = standard, Values = values });
        Assert.True(prices["sam"] == 10 && prices["ssm"] == 40 && prices["torp"] == 10 && prices["essm"] == 4, string.Join(", ", prices.Select(p => $"{p.Key} {p.Value}")));
        Assert.True(Math.Abs(Fits.Multiplier(1500, 300, standard, values) - 1) < 1e-9, "1");
        // Low: 0.5 × 260 / 600 = 0.217, kept at 0.25; high: 0.5 × 5,000 / 600 = 4.2, kept at 1.25.
        Assert.True(Fits.Multiplier(300, 40, standard, values) == 0.25 && Fits.Multiplier(5000, 0, standard, values) == 1.25, "clamped both ways");
        // A submarine's torpedoes at full value.
        Assert.True(Fits.CatalogueValue(100, true, true) == 100 && Fits.CatalogueValue(100, false, false) == 100, "a submarine's torpedoes whole; a missile whole");
        // ((P4) The game's fallbacks: nothing standard worth over 0.01, or a price not above 0: 1; price less hosting not above 0: 0.25. Unlike R2, no cap at
        // three quarters of the price: 4 rounds worth 100 on a 100-point ship keep 0.25 (100 points of weapons), the empty price's 1-point floor guards.)
        Assert.True(Fits.Multiplier(1000, 0, new Dictionary<string, int>(), values) == 1 && Fits.Multiplier(0, 0, standard, values) == 1 && Fits.Multiplier(-5, 0, standard, values) == 1,
                    "nothing standard, or no price: 1");
        Assert.True(Fits.Multiplier(100, 100, standard, values) == 0.25 && Fits.Multiplier(100, 250, standard, values) == 0.25, "the price all hosting: the minimum");
        Assert.True(Fits.Multiplier(100, 0, new Dictionary<string, int> { ["big"] = 4 }, new Dictionary<string, double> { ["big"] = 100 }) == 0.25, "no three-quarter cap");
    }

    // R6's time: a loadout with other launchers (system, kind or capacity).
    public static void SameLaunchersComparesSystemKindAndCapacity()
    {
        ShipSpec knox = Spec(Knox);
        Assert.True(Fits.SameLaunchers(knox, "Default", "Default") && Fits.SameLaunchers(knox, null, "Default"), "her own");
        Assert.True(!Fits.SameLaunchers(knox, "Default", "Late") && !Fits.SameLaunchers(knox, "Default", "LandAttack"), "Late's capacities, Land Attack's ABL");
        knox.Pools["Late"] = knox.Pools["Default"].Select(p => new StorePool { Id = p.Id + "x", Kind = p.Kind, System = p.System, Cells = p.Cells, Standard = p.Standard }).ToList();
        Assert.True(Fits.SameLaunchers(knox, "Default", "Late"), "alike but for their ids");
    }

    // --- The Shipyard (R3, R5) -------------------------------------------------------------------------------------------------------

    private static CampaignSim Yard()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ranks["blue"] = new List<RankDefinition> { new RankDefinition { name = "Captain", renown = 0 }, new RankDefinition { name = "Commodore", renown = 250 } };
            campaign.catalogue.Add(new CatalogueEntry { unit = Knox, side = "blue", nation = "US", tier = 0 });
            campaign.catalogue.Add(new CatalogueEntry { unit = Ffg, side = "blue", nation = "US", tier = 0 });
            campaign.catalogue.Add(new CatalogueEntry { unit = "usn_dd_oneloadout", side = "blue", nation = "US", tier = 0 });
            campaign.Base("yokosuka").depot = true;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        sim.State.Points["blue"] = 2000;
        sim.State.Renown["blue"] = 300;
        return sim;
    }

    private static CatalogueEntry Entry(CampaignSim sim, string unit) => sim.State.Definition.catalogue.First(e => e.unit == unit);

    public static void TheEmptyPriceAndTheStandardFitIsTodaysPrice()
    {
        CampaignSim sim = Yard();
        Shipyards yards = sim.Shipyards;
        CatalogueEntry knox = Entry(sim, Knox), ffg = Entry(sim, Ffg), plain = Entry(sim, "usn_dd_oneloadout");
        Assert.True(yards.CostOf(knox) == 150 && yards.EmptyCostOf(knox) == 66 && yards.OrderCostOf(knox) == 150 && yards.ShipCostOf(knox) == 150, $"150 − 84: {yards.EmptyCostOf(knox)}");
        // ((Prices as the game's, P1, P7) A named loadout: the class's price plus the game's difference for it (the test Knox's Late 90, LandAttack 20), less its
        // standard weapons empty; with them, that price. No 10 %.)
        Assert.True(yards.EmptyCostOf(knox, "Late") == 240 - 168 && yards.OrderCostOf(knox, "Late") == 240 && yards.EmptyCostOf(knox, "LandAttack") == 170 - 100
                    && yards.OrderCostOf(knox, "LandAttack") == 170, $"Late {yards.OrderCostOf(knox, "Late")}, Land Attack {yards.OrderCostOf(knox, "LandAttack")}");
        Assert.True(yards.EmptyCostOf(ffg) == 52 && yards.OrderCostOf(ffg, null, 0, Fits.Empty(Spec(Ffg), null)) == 52, "empty");
        ShipFit fit = Set(Spec(Ffg), Set(Spec(Ffg), null, "Magazine1", "sam", 30), "Magazine1", "essm", 16);
        Assert.True(yards.OrderCostOf(ffg, null, 0, fit) == 52 + 102, $"52 + 60 + 12 + 24 + 6: {yards.OrderCostOf(ffg, null, 0, fit)}");
        // ((Prices as the game's, P7) An entry priced near or under its weapons (hand-set prices here, worth 98 of a 100-point frigate,
        // then of an 80-point one; in a campaign an entry's own `cost`): the price less the weapons, never under 1 point, so ordering it empty never pays the
        // player; with her weapons, today's price while they are worth less than it, else 1 point plus their worth.
        var cheap = new CatalogueEntry { unit = Ffg, side = "blue", cost = 100 };
        Assert.True(yards.EmptyCostOf(cheap) == 2 && yards.OrderCostOf(cheap) == 100 && yards.OrderCostOf(cheap, null, 0, Fits.Empty(Spec(Ffg), null)) == 2, $"100 − 98: {yards.EmptyCostOf(cheap)}");
        var cheaper = new CatalogueEntry { unit = Ffg, side = "blue", cost = 80 };
        Assert.True(yards.EmptyCostOf(cheaper) == 1 && yards.OrderCostOf(cheaper) == 99 && yards.OrderCostOf(cheaper, null, 0, Fits.Empty(Spec(Ffg), null)) == 1
                    && Shipyards.ShipCostOf(sim.Catalog, cheaper, Fits.Empty(Spec(Ffg), null)) == 1, $"under its weapons: {yards.EmptyCostOf(cheaper)}, {yards.OrderCostOf(cheaper)}");
        Assert.True(Shipyards.EmptyCostOf(sim.Catalog, knox) == 66 && Shipyards.ShipCostOf(sim.Catalog, ffg, Fits.Empty(Spec(Ffg), null)) == 52, "the static ones (Career)");
        // A class without pools: today's price.
        Assert.True(yards.EmptyCostOf(plain) == 150 && yards.OrderCostOf(plain) == 150, "no pools");
    }

    // A class without pools keeps UpgradeShare for a loadout above its tier.
    public static void AClassWithoutPoolsKeepsTheTenPerCent()
    {
        CampaignSim sim = Yard();
        CatalogueEntry knox = Entry(sim, Knox);
        var bare = new Bare(new FixedCatalog());
        var yards = new Shipyards(sim.State, bare);
        Assert.True(yards.OrderCostOf(knox, "Late") == 165 && yards.EmptyCostOf(knox) == 150, $"{yards.OrderCostOf(knox, "Late")}");
    }

    // ((Prices as the game's, P1) A class whose default loadout has no pools but another has: that loadout's price (150 + the test Knox's
    // 90 for Late; no 10 %) with its standard fit, more or less by the fit's value: 8 sam off at 1.5 is 12 less.)
    public static void ALoadoutWithPoolsOverADefaultWithoutCostsTodaysPrice()
    {
        CampaignSim sim = Yard();
        CatalogueEntry knox = Entry(sim, Knox);
        var yards = new Shipyards(sim.State, new Bare(new FixedCatalog(), (unit, spec) => spec.Pools.Remove("Default")));
        ShipSpec spec = Spec(Knox);
        Assert.True(yards.EmptyCostOf(knox) == 150 && yards.OrderCostOf(knox) == 150 && yards.OrderCostOf(knox, "Late") == 240, $"{yards.OrderCostOf(knox, "Late")}");
        Assert.True(yards.OrderCostOf(knox, "Late", 0, Set(spec, null, "Magazine1", "sam", 72, "Late")) == 228, $"{yards.OrderCostOf(knox, "Late", 0, Set(spec, null, "Magazine1", "sam", 72, "Late"))}");
    }

    // A catalogue as `inner` with some classes' specs edited (by default: no pools anywhere, and (P1) no fit the game prices: the
    // classes as before custom weapons).
    internal sealed class Bare : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        private readonly Action<string, ShipSpec> _edit;
        public Bare(IUnitCatalog inner, Action<string, ShipSpec> edit = null)
        {
            _inner = inner;
            _edit = edit ?? ((unit, spec) =>
            {
                spec.Pools.Clear();
                spec.LoadoutCost.Clear();
            });
        }
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _inner.Ship(unitIni);
            _edit(unitIni, spec);
            return spec;
        }
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    // Ordered with a fit: paid by it, kept by the order, delivered with it and full; the base's targets follow her own load. A fit she can't carry is refused.
    public static void AnOrderKeepsItsFitAndDeliversItFull()
    {
        CampaignSim sim = Yard();
        CatalogueEntry ffg = Entry(sim, Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        var bad = new ShipFit();
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["tlam"] = 4 };
        int points = sim.State.PointsOf("blue");
        Assert.True(sim.Shipyards.Order(ffg, fit: bad) == "tlam can't go in the Mk 13." && sim.State.PointsOf("blue") == points && sim.State.BuildOrders.Count == 0, "refused, nothing paid");
        ShipFit fit = Set(spec, Set(spec, null, "Magazine1", "sam", 30), "Magazine1", "essm", 16);
        Assert.True(sim.Shipyards.Order(ffg, fit: fit) == null, "ordered");
        BuildOrder order = sim.State.BuildOrders.Single();
        Assert.True(order.Cost == 154 && sim.State.PointsOf("blue") == points - 154 && order.Fit != null && order.Fit != fit && order.Fit.Pools["Magazine1"]["essm"] == 16, "paid 154, the fit kept as a copy");
        Assert.True(sim.Shipyards.Order(ffg, fit: Fits.Standard(spec, null)) == null && sim.State.BuildOrders.Last().Fit == null, "the standard fit: kept as none");
        BaseStock target = sim.State.TargetOf("yokosuka");
        int sams = target.AmmoOf("SurfaceToAir");
        order.Started = sim.State.Now.AddDays(-30);
        Assert.True(sim.Shipyards.Deliver(order, "yokosuka") == null, "delivered");
        Hull hull = sim.State.TaskForces.SelectMany(t => t.Ships).Single(s => s.UnitIni == Ffg && s.Fit != null);
        Assert.True(Of(hull.Ammo) == "essm 16, mk46s 6, sam 30, shell 600, ssm 6" && sim.Logistics.IsFull(hull), $"full with her fit: {Of(hull.Ammo)}");
        // (Surface-to-air: 30 sam + 16 essm, as the test catalogue classes them.)
        Assert.True(target.AmmoOf("SurfaceToAir") == sams + 46 * Logistics.HomeLoads, $"the target by her own load: {target.AmmoOf("SurfaceToAir")} from {sams}");
    }

    // (1.0.1, package 3, M1) Decommissioning pays 35 % of her worth as she is: an EMPTY ship ordered, delivered and decommissioned
    // pays back no more than she cost (buying empty never prints points); one with her standard fit full exactly 35 % of the standard price; her
    // magazines emptied, less.
    public static void DecommissioningAnEmptyShipPaysNoMoreThanSheCost()
    {
        CampaignSim sim = Yard();
        CatalogueEntry ffg = Entry(sim, Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        sim.State.Points["blue"] = 5000;
        Assert.True(sim.Shipyards.Order(ffg, fit: Fits.Empty(spec, null)) == null, "ordered empty");
        BuildOrder order = sim.State.BuildOrders.Single();
        order.Started = sim.State.Now.AddDays(-30);
        Assert.True(sim.Shipyards.Deliver(order, "yokosuka") == null, "delivered");
        TaskForce group = sim.State.TaskForces.First(t => t.Ships.Any(s => s.UnitIni == Ffg && s.Fit != null));
        Hull empty = group.Ships.First(s => s.UnitIni == Ffg && s.Fit != null);
        int points = sim.State.PointsOf("blue"), back = sim.Shipyards.DecommissionPoints(empty, "blue");
        Assert.True(back <= order.Cost && back < (int)Math.Round(0.35 * sim.Shipyards.CostOf(ffg)), $"empty: {back} back for {order.Cost} paid");
        Assert.True(sim.Shipyards.Decommission(new List<(TaskForce, Hull)> { (group, empty) }) == null && sim.State.PointsOf("blue") == points + back, "decommissioned for that");

        var standard = new Hull { Id = 999001, UnitIni = Ffg, Name = "Standard" };
        foreach (KeyValuePair<string, int> e in Logistics.FullLoad(spec, standard))
            standard.Ammo[e.Key] = e.Value;
        Assert.True(sim.Shipyards.DecommissionPoints(standard, "blue") == (int)Math.Round(0.35 * sim.Shipyards.CostOf(ffg)), "her standard fit full: 35 % of the standard price");
        standard.Ammo.Clear();
        standard.Ammo["shell"] = 1;
        Assert.True(sim.Shipyards.DecommissionPoints(standard, "blue") < (int)Math.Round(0.35 * sim.Shipyards.CostOf(ffg)), "her magazines emptied: less");
    }

    // --- Rearming (R7) -----------------------------------------------------------------------------------------------------------------

    public static void APortRearmsToHerFit()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        ship.Fit = Fits.Normalise(spec, null, Set(spec, Set(spec, null, "Magazine1", "sam", 30), "Magazine1", "essm", 16));
        ship.Ammo.Clear();
        ship.Ammo["shell"] = 600;
        sim.State.StockOf("yokosuka").Add("SurfaceToAir", 500);
        sim.State.StockOf("yokosuka").Add("AntiShip", 500);
        sim.State.StockOf("yokosuka").Add("Torpedo", 500);
        Assert.True(sim.Logistics.AmmoLevel(ship) == 0 && !sim.Logistics.IsFull(ship), "empty");
        for (int i = 0; i < 20; i++)
            Hours(sim, 1);
        Assert.True(Of(ship.Ammo) == "essm 16, mk46s 6, sam 30, shell 600, ssm 6" && sim.Logistics.IsFull(ship), $"rearmed to her fit, nothing more: {Of(ship.Ammo)}");
    }

    // (Buying an empty ship and having it sit in port to refill all is not an exploit) A ship bought
    // empty has an empty fit, and a port rearms to her fit (R7): three days in a port that holds every round put nothing aboard and cost
    // nothing. Her weapons come only by a custom refit (R6), which charges what the empty hull saved (98, what emptying her pays back).
    public static void AShipBoughtEmptyIsNotFilledInPort()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        ship.Fit = Fits.Empty(spec, null);
        ship.Ammo.Clear();
        ship.Ammo["shell"] = 600;
        foreach (string supply in new[] { "SurfaceToAir", "AntiShip", "Torpedo" })
            sim.State.StockOf("yokosuka").Add(supply, 500);
        Assert.True(sim.Logistics.IsFull(ship), "full already: her load is her fit's, and that is her guns' shells");
        for (int i = 0; i < 72; i++)
            Hours(sim, 1);
        Assert.True(ship.Ammo.Where(a => a.Key != "shell").Sum(a => a.Value) == 0 && ship.Ammo["shell"] == 600 && sim.State.PointsOf("blue") == 1000,
                    $"three days in port: nothing loaded, nothing paid ({Of(ship.Ammo)}; {sim.State.PointsOf("blue")} points)");
        RefitOffer offer = sim.Refits.Quote(group, ship, "Default", Fits.Standard(spec, null));
        Assert.True(offer.Points == 98 && offer.In == 46 && offer.Off == 0, $"her standard weapons by refit: {offer.Points} points, {offer.In} rounds in");
    }

    // --- The custom refit (R6) ---------------------------------------------------------------------------------------------------------

    internal static NavGrid NavOf(CampaignDefinition definition, string id)
    {
        if (!Navs.TryGetValue(id, out NavGrid nav))
            Navs[id] = nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        return nav;
    }

    // As RefitTests: East Asia 1985, nothing at sea, Fleet Admiral's rank, 1,000 points; the two test classes in the blue catalogue.
    internal static CampaignSim RefitWorld(IUnitCatalog catalog = null)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.catalogue.Add(new CatalogueEntry { unit = Ffg, side = "blue", nation = "US", tier = 0 });
        catalog ??= new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), NavOf(definition, "east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Points["blue"] = 1000;
        sim.State.Ranks["blue"] = 5;
        return sim;
    }

    private static BaseDefinition B(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    internal static (TaskForce Group, Hull Ship) InPort(CampaignSim sim, string port = "yokosuka", string unit = Knox, string name = "USS Stump")
    {
        var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = name, HomeId = port };
        Logistics.Fill(ship, sim.Catalog.Ship(unit));
        var taskForce = new TaskForce { Id = sim.State.NextId(), Name = "TF " + name, SideId = "blue", Nation = "US", PortId = port, Position = sim.State.Position(B(sim, port)), InPortSince = sim.State.Now.AddHours(-10) };
        taskForce.Ships.Add(ship);
        sim.State.TaskForces.Add(taskForce);
        return (taskForce, ship);
    }

    private static void Hours(CampaignSim sim, int hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Logistics.Update();
    }

    private static List<SideMessage> Told(CampaignSim sim, string text) => sim.State.Messages.Where(m => m.Text.Contains(text)).ToList();

    // Points both ways: more rounds worth more she pays for; fewer, she is paid; time by the rounds in and out at 6 an hour.
    public static void ACustomRefitsPointsGoBothWaysAndItsTimeIsByRounds()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        // 12 sam off, 48 essm in (12 cells): 36 − 24 = 12 points; 60 rounds, 10 hours.
        ShipFit swap = Set(spec, Set(spec, null, "Magazine1", "sam", 22), "Magazine1", "essm", 48);
        RefitOffer offer = sim.Refits.Quote(group, ship, "Default", swap);
        Assert.True(offer.Points == 12 && offer.In == 48 && offer.Off == 12 && offer.Hours == 10 && !offer.OtherLaunchers && offer.Changes, $"{offer.Points} p, {offer.In} in, {offer.Off} off, {offer.Hours} h");
        // Empty: 98 points back, 46 rounds off: 8 hours.
        ShipFit empty = Fits.Empty(spec, null);
        offer = sim.Refits.Quote(group, ship, "Default", empty);
        Assert.True(offer.Points == -98 && offer.In == 0 && offer.Off == 46 && offer.Hours == 8, $"{offer.Points} p, {offer.Off} off, {offer.Hours} h");
        // (Paid only when the work is done, never at the order.)
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "Default", empty) == null && sim.State.PointsOf("blue") == 1000 && ship.RefitPaid == -98 && ship.RefitHoursLeft == 8 && ship.RefitHoursTotal == 8, "nothing paid at the order");
        Assert.True(ship.RefitTo == "Default" && ship.RefitFit != null && ship.RefitHeld == null && ship.Fit == null && ship.Ammo["sam"] == 34, "her old fit stands meanwhile");
        // A round in: at least an hour.
        var (g2, s2) = InPort(sim, unit: Ffg, name: "USS Two");
        offer = sim.Refits.Quote(g2, s2, "Default", Set(spec, null, "Magazine1", "sam", 33));
        Assert.True(offer.Hours == 1 && offer.Points == -2, $"{offer.Hours} h, {offer.Points} p");
        // The way it changes nothing is refused.
        Assert.True(sim.Refits.Order(yokosuka, g2, s2, "Default", Fits.Standard(spec, null)) == Refits.NothingText && s2.RefitTo == null, "nothing to change");
    }

    // ((The Refits tab) The points split, whole, adding up exactly: what goes in, what comes off (each sum rounded once), the named fit's own difference;
    // with fractional prices where the rounding bites, and with a premium on rounds beyond her standard load.)
    public static void ARefitsPointsSplitIntoInOffAndHull()
    {
        // (The test catalogue makes its specs afresh: the prices and the premium set as each is made.)
        bool premium = false;
        void Edit(string unit, ShipSpec s)
        {
            if (unit != Ffg)
                return;
            foreach (Dictionary<string, double> prices in s.LoadoutRoundPrice.Values.Append(s.RoundPrice))
            {
                prices["essm"] = 0.7625;
                prices["sam"] = 1.96;
            }
            if (premium)
                s.Premium["essm"] = 2;
        }
        CampaignSim sim = RefitWorld(new Bare(new FixedCatalog(), Edit));
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        bool Adds(RefitOffer o) => o.PointsIn - o.PointsOff + o.PointsHull == o.Points && o.PointsOff >= 0;
        int Worth(ShipFit f) => Fits.Value(sim.Catalog.Ship(Ffg), "Default", f);
        // 48 essm in: 36.6 → 37; 12 sam off: 23.52, taking up the rounding (24 alone, or 23); Points the worth difference, untouched.
        ShipFit swap = Set(spec, Set(spec, null, "Magazine1", "sam", 22), "Magazine1", "essm", 48);
        RefitOffer offer = sim.Refits.Quote(group, ship, "Default", swap);
        Assert.True(offer.PointsIn == 37 && Math.Abs(offer.PointsOff - 24) <= 1 && offer.PointsHull == 0 && offer.Points == Worth(swap) - Worth(null) && Adds(offer),
                    $"{offer.PointsIn} in, {offer.PointsOff} off, {offer.PointsHull} hull, {offer.Points}");
        RefitPrice essm = offer.Prices.Single(p => p.Key == "essm"), sam = offer.Prices.Single(p => p.Key == "sam");
        Assert.True(essm.Rounds == 48 && essm.Price == 0.7625 && essm.Beyond == 0 && sam.Rounds == -12 && sam.Price == 1.96, "the prices a round");
        // ((The Refits tab) The rounding goes to a side that has rounds: only put in (from 22 sam, 48 essm added), all of the points are "in" and
        // nothing is "off"; only taken off (the 48 essm again), all of them are "off".)
        ShipFit fewer = Set(spec, null, "Magazine1", "sam", 22);
        ship.Fit = fewer;
        RefitOffer adds = sim.Refits.Quote(group, ship, "Default", swap);
        Assert.True(adds.PointsOff == 0 && adds.PointsIn == adds.Points && adds.Points == Worth(swap) - Worth(fewer) && adds.Points > 0, $"only in: {adds.PointsIn} in, {adds.PointsOff} off, {adds.Points}");
        ship.Fit = swap;
        RefitOffer takes = sim.Refits.Quote(group, ship, "Default", fewer);
        Assert.True(takes.PointsIn == 0 && takes.PointsOff == -takes.Points && takes.Points == -adds.Points, $"only off: {takes.PointsIn} in, {takes.PointsOff} off, {takes.Points}");
        ship.Fit = null;
        // A cycle of three fits nets exactly nothing, the split adding up at each step.
        ShipFit third = Set(spec, Set(spec, null, "Magazine1", "sam", 29), "Magazine1", "essm", 20);
        int net = 0;
        ShipFit at = null;
        foreach (ShipFit next in new[] { swap, third, null })
        {
            ship.Fit = at;
            RefitOffer step = sim.Refits.Quote(group, ship, "Default", next);
            Assert.True(Adds(step) && step.PointsHull == 0, $"a step: {step.PointsIn} − {step.PointsOff} + {step.PointsHull} = {step.Points}");
            net += step.Points;
            at = next;
        }
        ship.Fit = null;
        Assert.True(net == 0, $"round the cycle: {net}");
        // A premium: essm isn't standard, every round of it beyond her standard load at x2: 73.2 → 73.
        premium = true;
        offer = sim.Refits.Quote(group, ship, "Default", swap);
        essm = offer.Prices.Single(p => p.Key == "essm");
        Assert.True(offer.PointsIn == 73 && essm.Beyond == 48 && essm.Premium == 2 && offer.Points == Worth(swap) - Worth(null) && Adds(offer), $"{offer.PointsIn} in, {essm.Beyond} beyond, {offer.Points}");
        // Another named loadout: the worth difference stands, the rest of it the hull's.
        var (g2, knox) = InPort(sim, name: "USS Knox");
        foreach (string loadout in new[] { "Late", "LandAttack" })
        {
            RefitOffer other = sim.Refits.Quote(g2, knox, loadout);
            Assert.True(other.PointsIn - other.PointsOff + other.PointsHull == other.Points, $"{loadout}: {other.PointsIn} − {other.PointsOff} + {other.PointsHull} = {other.Points}");
        }
    }

    // A class without pools refits between its named loadouts at today's price (10 %) and time (half the build), the port's stock held all the same.
    public static void AClassWithoutPoolsRefitsAsBefore()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var catalog = new Bare(new FixedCatalog());
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), NavOf(definition, "east_asia_1985"), catalog);
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Points["blue"] = 1000;
        sim.State.Ranks["blue"] = 5;
        sim.State.StockOf("yokosuka").Add("LandAttack", 100);
        var (group, ship) = InPort(sim);
        CatalogueEntry entry = sim.Refits.EntryOf("blue", Knox);
        RefitOffer offer = sim.Refits.Quote(group, ship, "LandAttack");
        Assert.True(offer.Points == sim.Refits.PointsOf(entry) && offer.Points == (int)Math.Round(sim.Shipyards.CostOf(entry) * Shipyards.UpgradeShare) && offer.Hours == sim.Refits.DaysOf(entry) * 24,
                    $"{offer.Points} p, {offer.Hours} h");
        int la = sim.State.StockOf("yokosuka").AmmoOf("LandAttack");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null && sim.State.StockOf("yokosuka").AmmoOf("LandAttack") == la - 8, "ordered, 8 held");
        var (oneGroup, one) = InPort(sim, unit: "usn_dd_oneloadout", name: "USS One");
        Assert.True(sim.Refits.OffersFor(oneGroup, one).Count == 0, "one loadout, no pools: none");
    }

    // Another named loadout with other launchers: half the build time; its standard fit's value less hers.
    public static void OtherLaunchersTakeHalfTheBuildTime()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim);
        CatalogueEntry entry = sim.Refits.EntryOf("blue", Knox);
        RefitOffer late = sim.Refits.Quote(group, ship, "Late"), land = sim.Refits.Quote(group, ship, "LandAttack");
        // ((Prices as the game's, P7) Worth against worth: Late's 240 less her 150, Land Attack's 170 less 150.)
        Assert.True(late.OtherLaunchers && late.Hours == sim.Refits.DaysOf(entry) * 24 && late.Points == 90, $"Late: {late.Hours} h, {late.Points} p");
        Assert.True(land.OtherLaunchers && land.Points == 20 && land.Hours == late.Hours, $"Land Attack: {land.Points} p");
        // The same launchers: a custom fit of Default by the rounds.
        ShipSpec spec = sim.Catalog.Ship(Knox);
        // (4 ssm out of the magazine, 4 tlam in: 8 rounds, 2 hours; 20 − 12 points.)
        ShipFit tlams = Set(spec, Set(spec, null, "Magazine1", "ssm", 0, "Default"), "Magazine1", "tlam", 4, "Default");
        RefitOffer own = sim.Refits.Quote(group, ship, "Default", tlams);
        Assert.True(!own.OtherLaunchers && own.Hours == 2 && own.Points == 8 && own.Need["tlam"] == 4 && own.In == 4 && own.Off == 4, $"{own.Hours} h, {own.Points} p");
    }

    // The rounds added must be in the port's stock at the order: taken out and held for her; short, refused with the port's words.
    public static void ThePortsStockIsHeldAndAShortPortRefuses()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Ammo.Remove("LandAttack");
        stock.Add("LandAttack", 5);
        RefitOffer offer = sim.Refits.Quote(group, ship, "LandAttack");
        Assert.True(sim.Refits.Refused(yokosuka, group, ship, offer) == "Yokosuka holds 5 of 8 land-attack missiles", sim.Refits.Refused(yokosuka, group, ship, offer));
        RefitPreview preview = sim.Refits.Preview(yokosuka, group, ship, offer);
        Assert.True(preview.Short == "Yokosuka holds 5 of 8 land-attack missiles." && preview.ToLoad == 8, preview.Short);
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == "Yokosuka holds 5 of 8 land-attack missiles" && ship.RefitTo == null && stock.AmmoOf("LandAttack") == 5, "refused, nothing taken");
        stock.Add("LandAttack", 10);
        int sams = stock.AmmoOf("SurfaceToAir"), ships = stock.AmmoOf("AntiShip");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "ordered");
        Assert.True(stock.AmmoOf("LandAttack") == 7 && ship.RefitHeld["tlam"] == 8 && stock.AmmoOf("SurfaceToAir") == sams && stock.AmmoOf("AntiShip") == ships, "8 taken out and held; nothing else");
        // Done: her 8 anti-ship missiles back to the stock, the held rounds aboard.
        ship.RefitHoursLeft = 1;
        Hours(sim, 1);
        Assert.True(ship.RefitTo == null && ship.Loadout == "LandAttack" && ship.Ammo["tlam"] == 8 && !ship.Ammo.ContainsKey("ssm") && ship.RefitHeld == null, Of(ship.Ammo));
        Assert.True(stock.AmmoOf("AntiShip") >= ships + 8 && stock.AmmoOf("LandAttack") <= 7, $"her ssm back: {stock.AmmoOf("AntiShip")} from {ships}");
        Assert.True(Told(sim, "USS Stump's refit to Land Attack is finished at Yokosuka.").Count == 1 && sim.Logistics.IsFull(ship), "full, nothing to load");
    }

    // Each refusal sentence: not allowed, no room, rank, points short, port short.
    public static void EachRefusalHasItsSentence()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        var bad = new ShipFit();
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["tlam"] = 4 };
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "Default", bad) == "tlam can't go in the Mk 13", "not allowed");
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["sam"] = 41 };
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "Default", bad) == "No room in the Mk 13: 41 cells for 40", "no room");
        var (kg, ks) = InPort(sim, name: "USS Knox");
        sim.State.Ranks["blue"] = 0;
        Assert.True(sim.Refits.Order(yokosuka, kg, ks, "Late") == "At 1,200 renown", sim.Refits.Order(yokosuka, kg, ks, "Late"));
        sim.State.Ranks["blue"] = 5;
        sim.State.Points["blue"] = 80;
        Assert.True(sim.Refits.Order(yokosuka, kg, ks, "Late") == "10 points short" && ks.RefitTo == null, sim.Refits.Order(yokosuka, kg, ks, "Late"));
        sim.State.Points["blue"] = 1000;
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Add("SurfaceToAir", 1000);
        stock.Ammo.Remove("AntiShip");
        stock.Add("AntiShip", 2);
        Assert.True(sim.Refits.Order(yokosuka, kg, ks, "Late") == "Yokosuka holds 2 of 8 anti-ship missiles", sim.Refits.Order(yokosuka, kg, ks, "Late"));
    }

    // Cancel in 24 h: points back the way they came, held rounds back; one that paid her can't cancel without the points; after 24 h abandon: points stay, held rounds back.
    public static void CancelAndAbandonReturnTheHeldRounds()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Add("LandAttack", 20);
        int la = stock.AmmoOf("LandAttack");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null && sim.State.PointsOf("blue") == 980 && stock.AmmoOf("LandAttack") == la - 8, "ordered, 20 paid (prices as the game's, P7: 170 less 150), 8 held");
        Assert.True(sim.Refits.Cancel(yokosuka, group, ship) == null && sim.State.PointsOf("blue") == 1000 && stock.AmmoOf("LandAttack") == la && ship.RefitHeld == null && ship.RefitTo == null, "cancelled: both back");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "again");
        ship.RefitOrdered = sim.State.Now.AddHours(-25);
        Assert.True(sim.Refits.Cancel(yokosuka, group, ship) == null && sim.State.PointsOf("blue") == 980 && stock.AmmoOf("LandAttack") == la && ship.Loadout == null, "abandoned: points stay, rounds back");
        // (A refit that would pay her: cancelled in the first 24 h, nothing moves; abandoned after, the points unchanged and she as she was;
        // finished, paid exactly once.)
        var (g2, s2) = InPort(sim, unit: Ffg, name: "USS Two");
        ShipFit empty = Fits.Empty(sim.Catalog.Ship(Ffg), null);
        Assert.True(sim.Refits.Order(yokosuka, g2, s2, "Default", empty) == null && sim.State.PointsOf("blue") == 980, "nothing paid at the order");
        Assert.True(sim.Refits.Cancel(yokosuka, g2, s2) == null && sim.State.PointsOf("blue") == 980 && s2.RefitTo == null && s2.Fit == null, "cancelled: nothing moves");
        Assert.True(sim.Refits.Order(yokosuka, g2, s2, "Default", empty) == null, "again");
        s2.RefitOrdered = sim.State.Now.AddHours(-25);
        Assert.True(sim.Refits.Cancel(yokosuka, g2, s2) == null && sim.State.PointsOf("blue") == 980 && s2.Fit == null && s2.Ammo["sam"] == 34, "abandoned: the points unchanged, she as she was");
        Assert.True(sim.Refits.Order(yokosuka, g2, s2, "Default", empty) == null, "and again");
        s2.RefitHoursLeft = 1;
        Hours(sim, 1);
        Assert.True(s2.RefitTo == null && s2.Fit != null && sim.State.PointsOf("blue") == 980 + 98 && Told(sim, "98 points paid for what came off").Count == 1, $"finished: paid once ({sim.State.PointsOf("blue")})");
        Hours(sim, 2);
        Assert.True(sim.State.PointsOf("blue") == 980 + 98, "once");
    }

    // ((Held rounds never vanish) A ship sunk or removed during the work: her held rounds back to her port's stock on the hour, nothing said.)
    public static void ASunkShipsHeldRoundsGoBack()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim);
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Add("LandAttack", 20);
        int la = stock.AmmoOf("LandAttack");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null && stock.AmmoOf("LandAttack") == la - 8 && sim.State.Refitting.Contains(ship), "ordered, 8 held");
        sim.State.TaskForces.Remove(group);
        int messages = sim.State.Messages.Count;
        Hours(sim, 1);
        Assert.True(stock.AmmoOf("LandAttack") == la && ship.RefitTo == null && ship.RefitHeld == null && !sim.State.Refitting.Contains(ship), "the 8 back");
        Assert.True(sim.State.Messages.Skip(messages).All(m => !m.Text.Contains("USS Stump's refit")), "nothing said");
        // A port no longer ours: lost with it.
        var (g2, s2) = InPort(sim, name: "USS Two");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), g2, s2, "LandAttack") == null, "ordered");
        g2.Ships.Remove(s2);
        sim.State.BaseOwner["yokosuka"] = "red";
        int now = stock.AmmoOf("LandAttack");
        Hours(sim, 1);
        Assert.True(stock.AmmoOf("LandAttack") == now && s2.RefitTo == null, "not ours: nothing returned");
    }

    // ((CS-rules R6) A weapon of no supply class is never held: it loads by the usual rearm; a weapon without a price can't be fitted unless standard.)
    public static void UnclassedAndUnpricedWeapons()
    {
        var catalog = new Bare(new FixedCatalog(), (unit, spec) =>
        {
            if (unit != Ffg)
                return;
            spec.Pools["Default"][0].Allowed.Add("pod");
            spec.RoundPrice["pod"] = 1;
            spec.RoundPrice.Remove("sam");
        });
        ShipSpec ffg = catalog.Ship(Ffg);
        Assert.True(Fits.StandardValue(ffg, null) == 30 && Fits.Set(ffg, null, null, "Magazine1", "sam", 20, out _) == null, "a standard weapon without a price: 0, and fittable");
        ShipSpec unpriced = catalog.Ship(Ffg);
        unpriced.RoundPrice.Remove("essm");
        Assert.True(Fits.Set(unpriced, null, Set(unpriced, null, "Magazine1", "sam", 30), "Magazine1", "essm", 4, out _) == "essm has no price for this class: it can't be fitted", "an allowed weapon without a price");
        var bad = new ShipFit();
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["essm"] = 4 };
        Assert.True(Fits.Invalid(unpriced, null, bad) == "essm has no price for this class: it can't be fitted", Fits.Invalid(unpriced, null, bad));
        CampaignSim sim = RefitWorld(catalog);
        var (group, ship) = InPort(sim, unit: Ffg);
        RefitOffer offer = sim.Refits.Quote(group, ship, "Default", Set(ffg, Set(ffg, null, "Magazine1", "sam", 30), "Magazine1", "pod", 4));
        Assert.True(offer.In == 4 && offer.Need.Count == 0, "the pods count for the time, not held");
    }

    // The base falls: as abandoned, the held rounds lost with it; put in elsewhere: lost, the held rounds back at her port.
    public static void TheBaseFallsAndTheHeldRoundsAreLost()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim);
        sim.State.StockOf("yokosuka").Add("LandAttack", 20);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        int points = sim.State.PointsOf("blue");
        sim.Invasions.Capture(B(sim, "yokosuka"), "red", new List<GroundUnit>());
        Assert.True(ship.RefitTo == null && ship.RefitHeld == null && sim.State.PointsOf("blue") == points, "over, points stay");
        Assert.True(Told(sim, "Yokosuka fell: USS Stump's refit is lost, 20 points gone. The rounds held for her are lost with it. It sailed with its old weapons.").Count == 1,
            string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(4)));

        CampaignSim other = RefitWorld();
        var (g2, s2) = InPort(other);
        BaseStock stock = other.State.StockOf("yokosuka");
        stock.Add("LandAttack", 20);
        int la = stock.AmmoOf("LandAttack");
        Assert.True(other.Refits.Order(B(other, "yokosuka"), g2, s2, "LandAttack") == null && stock.AmmoOf("LandAttack") == la - 8, "ordered");
        g2.PortId = "kure";
        Hours(other, 1);
        Assert.True(s2.RefitTo == null && stock.AmmoOf("LandAttack") == la && Told(other, "USS Stump's refit is lost: it put in at Kure, not Yokosuka. 20 points gone").Count == 1, "lost elsewhere: the rounds back at Yokosuka");
    }

    // A custom fit of her own loadout done: the fit stored, what is over her new full load back to the stock, held rounds aboard, the rest by the usual rearm.
    public static void ACustomRefitDoneStoresTheFit()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Add("SurfaceToAir", 100);
        ship.Ammo["ssm"] = 2;
        ShipFit fit = Set(spec, Set(spec, null, "Magazine1", "sam", 22), "Magazine1", "essm", 48);
        int sams = stock.AmmoOf("SurfaceToAir");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "Default", fit) == null && stock.AmmoOf("SurfaceToAir") == sams - 48, "48 essm held");
        ship.RefitHoursLeft = 1;
        DateTime berthed = group.InPortSince;
        group.InPortSince = sim.State.Now.AddDays(1000);
        Hours(sim, 1);
        group.InPortSince = berthed;
        Assert.True(ship.RefitTo == null && ship.Loadout == "Default" && ship.Fit != null && ship.Fit.Pools["Magazine1"]["essm"] == 48, "her fit stored");
        Assert.True(Of(ship.Ammo) == "essm 48, mk46s 6, sam 22, shell 600, ssm 2" && stock.AmmoOf("SurfaceToAir") == sams - 48 + 12, $"12 sam back, essm aboard, ssm short as before: {Of(ship.Ammo)}");
        Assert.True(Told(sim, "USS Stump's refit is finished at Yokosuka: 4 rounds to load.").Count == 1, string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(2)));
        Assert.True(Of(Logistics.FullLoad(spec, ship)) == "essm 48, mk46s 6, sam 22, shell 600, ssm 6", "her full load is the fit's");
    }

    // --- Career (R8) -------------------------------------------------------------------------------------------------------------------

    // ((Prices as the game's) A Career pick is charged as the Shipyard charges: an entry priced under its weapons (80 points, 98 of
    // weapons) costs 1 empty and 99 with her standard weapons, never 80 (her first refit to empty would then pay back 98).
    public static void ACareerPickIsChargedAsTheShipyardCharges()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        string side = definition.catalogue.First(e => e.nation == "US" && !e.aircraft && !e.ground).side;
        definition.catalogue.Add(new CatalogueEntry { unit = Ffg, side = side, nation = "US", cost = 80 });
        var catalog = new FixedCatalog();
        CareerStarts.StartClass ffg = CareerStarts.Catalogue(definition, catalog, "US").First(c => c.Unit == Ffg);
        Assert.True(ffg.EmptyPrice == 1 && ffg.Price == 99, $"{ffg.EmptyPrice} / {ffg.Price}");
        ShipSpec spec = catalog.Ship(Ffg);
        Assert.True(CareerStarts.ShipPriceOf(catalog, ffg, null) == 99 && CareerStarts.ShipPriceOf(catalog, ffg, Fits.Empty(spec, null)) == 1
                    && CareerStarts.ShipPriceOf(catalog, ffg, Fits.Standard(spec, null)) == 99, "standard as the Shipyard's, empty 1");
    }

    private static CampaignSim CareerSim()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { Mode = CampaignMode.Career }), NavOf(definition, "east_asia_1985"), catalog);
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    public static void ACareerStartBuysEmptyAndSailsWithWhatWasBought()
    {
        CampaignSim sim = CareerSim();
        CampaignDefinition d = sim.State.Definition;
        CareerStartDefinition samar = d.careerStarts.Start("pac_us_samar");
        ShipSpec spec = sim.Catalog.Ship(Knox);
        CareerStarts.StartClass knox = CareerStarts.Catalogue(d, sim.Catalog, "US").First(c => c.Unit == Knox);
        Assert.True(knox.Price == 150 && knox.EmptyPrice == 66, $"{knox.Price} / {knox.EmptyPrice}");
        var pick = new CareerStarts.Pick { Units = { Knox, Knox, Knox } };
        Assert.True(CareerStarts.CostOf(d, sim.Catalog, samar, "US", pick) == 450, "standard: today's price");
        ShipFit light = Set(spec, Fits.Empty(spec, "Default"), "Magazine1", "sam", 20, "Default");
        // (Each fit kept with its ship.)
        CareerStarts.PickedShip P(ShipFit fit) => new CareerStarts.PickedShip { Unit = Knox, Fit = fit };
        pick = new CareerStarts.Pick { Ships = { P(null), P(light), P(Fits.Empty(spec, "Default")) } };
        Assert.True(CareerStarts.CostOf(d, sim.Catalog, samar, "US", pick) == 150 + 66 + 30 + 66, $"{CareerStarts.CostOf(d, sim.Catalog, samar, "US", pick)}");
        string refused = CareerStarts.Refused(d, sim.Catalog, samar, "US", pick);
        // ((The Career builder) One wording with the builder's line: NoRoundsText.)
        Assert.True(refused == "The usn_ff_knox_84 has no rounds in her launchers and magazines: give her weapons on the WEAPONS tab." && refused == CareerStarts.NoRoundsText(sim.Catalog, new[] { Knox })
                    && CareerStarts.NoRoundsText(sim.Catalog, new[] { Knox, Knox }) == "2 ships have no rounds in their launchers and magazines: give them weapons on the WEAPONS tab.", refused);
        pick.Ships[2].Fit = Set(spec, Fits.Empty(spec, "Default"), "WeaponSystem3", "ssm", 4, "Default");
        var bad = new ShipFit();
        bad.Pools["Magazine1"] = new Dictionary<string, int> { ["sam"] = 50 };
        pick.Ships[0].Fit = bad;
        Assert.True(CareerStarts.Refused(d, sim.Catalog, samar, "US", pick) == "usn_ff_knox_84: No room in the Mk 16: 50 cells for 44.", CareerStarts.Refused(d, sim.Catalog, samar, "US", pick));
        pick.Ships[0].Fit = null;
        // A ship taken out of the middle takes her fit with her: 150 + (66 + 12).
        CareerStarts.PickedShip middle = pick.Ships[1];
        pick.Ships.RemoveAt(1);
        Assert.True(CareerStarts.CostOf(d, sim.Catalog, samar, "US", pick) == 150 + 66 + 12, $"the others keep theirs: {CareerStarts.CostOf(d, sim.Catalog, samar, "US", pick)}");
        pick.Ships.Insert(1, middle);
        Assert.True(CareerStarts.Refused(d, sim.Catalog, samar, "US", pick) == null && CareerStarts.CostOf(d, sim.Catalog, samar, "US", pick) == 150 + 66 + 30 + 66 + 12, "valid, within the budget");
        var both = new CareerStarts.Pick { Units = { Knox }, Ships = { P(null) } };
        Assert.True(CareerStarts.Refused(d, sim.Catalog, samar, "US", both) == "Pick the ships with their weapons or without, not both.", CareerStarts.Refused(d, sim.Catalog, samar, "US", both));
        // Over the budget with the fits' value counted.
        // (4 tlam for 4 ssm in the magazine: 92 points of weapons, 150 + 150 + 150 + 66 + 92; (game 0.9.2's prices) the budget 515, was 450.)
        var dear = new CareerStarts.Pick { Ships = { P(null), P(null), P(null), P(Set(spec, Set(spec, null, "Magazine1", "ssm", 0, "Default"), "Magazine1", "tlam", 4, "Default")) } };
        Assert.True(CareerStarts.Refused(d, sim.Catalog, samar, "US", dear) == "That costs 608 points: the budget is 515.", CareerStarts.Refused(d, sim.Catalog, samar, "US", dear) ?? "taken");
        Assert.True(CareerStarts.Apply(sim, samar, "US", pick) == null, "taken");
        TaskForce group = sim.State.TaskForces.First(t => t.Id == Career.PlayerNode(sim.State).MoverId);
        Assert.True(group.Ships[0].Fit == null && Of(group.Ships[0].Ammo) == "sam 40, shell 600, ssm 8", "standard");
        Assert.True(group.Ships[1].Fit != null && Of(group.Ships[1].Ammo) == "sam 20, shell 600, ssm 0", $"what was bought: {Of(group.Ships[1].Ammo)}");
        Assert.True(Of(group.Ships[2].Ammo) == "sam 0, shell 600, ssm 4" && group.Ships.All(s => s.Loadout == null || s.Fit == null), Of(group.Ships[2].Ammo));
    }

    // --- DatedWeapons and saves (R9) ---------------------------------------------------------------------------------------------------

    // A catalogue that renames "ssm" to "ssm2" from 1986 (every slot), as the game's DateBased_ entries do.
    private sealed class Dated : IUnitCatalog, IDatedWeapons
    {
        private readonly FixedCatalog _inner = new FixedCatalog();
        // (By default "ssm" to "ssm2"; a test's own: a weapon to another name, or to none, null.)
        private readonly Dictionary<string, string> _renames;
        public Dated(Dictionary<string, string> renames = null) => _renames = renames ?? new Dictionary<string, string> { ["ssm"] = "ssm2" };
        public int WeaponsYear { get; private set; } = 1985;
        public void SetWeaponsYear(int year) => WeaponsYear = year;
        public List<(string From, string To, int Count)> Changes(string unitIni, string loadout, int fromYear, int toYear) =>
            _renames.Select(e => (e.Key, e.Value, 1)).ToList();
        public ShipSpec Ship(string unitIni) => _inner.Ship(unitIni);
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    public static void DatedWeaponsRenameAFit()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        ShipFit fit = Fits.Normalise(spec, null, Set(spec, null, "Magazine1", "ssm", 4));
        ship.Fit = fit;
        ship.Ammo["ssm"] = 4;
        var order = new BuildOrder { SideId = "blue", UnitIni = Ffg, Fit = fit.Copy() };
        sim.State.BuildOrders.Add(order);
        sim.State.WeaponsYear = 1985;
        sim.State.Now = new DateTime(1986, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DatedWeapons.Follow(sim.State, new Dated());
        Assert.True(ship.Fit != fit && ship.Fit.Of("Magazine1", "ssm2") == 4 && ship.Fit.Of("Magazine1", "ssm") == 0 && fit.Of("Magazine1", "ssm") == 4, "renamed in a copy");
        Assert.True(ship.Ammo["ssm2"] == 4 && !ship.Ammo.ContainsKey("ssm"), "aboard alike");
        Assert.True(order.Fit.Of("Magazine1", "ssm2") == 4, "an order's fit too");
        Assert.True(ship.Fit.Of("Magazine1", "sam") == 34 && ship.Fit.Of("WeaponSystem4", "mk46s") == 6, "the rest as it was");
    }

    // (During a refit: her fit, the fit going in and the held rounds renamed alike; a held weapon renamed to none goes back to the port's stock.)
    public static void DatedWeaponsDuringARefit()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Add("AntiShip", 100);
        stock.Add("SurfaceToAir", 100);
        ship.Fit = Fits.Normalise(spec, null, Set(spec, null, "Magazine1", "ssm", 2));
        ship.Ammo["ssm"] = 2;
        // In: 4 more ssm (6) and 16 essm for 4 sam: held 4 ssm, 16 essm.
        ShipFit target = Set(spec, Set(spec, Set(spec, null, "Magazine1", "sam", 30), "Magazine1", "essm", 16), "Magazine1", "ssm", 6);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "Default", target) == null && ship.RefitHeld["ssm"] == 4 && ship.RefitHeld["essm"] == 16, "ordered");
        int sams = stock.AmmoOf("SurfaceToAir");
        sim.State.WeaponsYear = 1985;
        sim.State.Now = new DateTime(1986, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DatedWeapons.Follow(sim.State, new Dated(new Dictionary<string, string> { ["ssm"] = "ssm2", ["essm"] = null }));
        Assert.True(ship.Fit.Of("Magazine1", "ssm2") == 2 && ship.RefitFit.Of("Magazine1", "ssm2") == 6 && ship.RefitHeld["ssm2"] == 4 && !ship.RefitHeld.ContainsKey("ssm"),
                    "her fit, the fit going in and the held rounds renamed");
        Assert.True(!ship.RefitHeld.ContainsKey("essm") && stock.AmmoOf("SurfaceToAir") == sams + 16, $"the essm with none in the new year back in stock: {stock.AmmoOf("SurfaceToAir")} from {sams}");
    }

    // The new fields save and load; an older save, none of them in it, loads with no fit anywhere.
    public static void TheFitsSaveAndAnOlderSaveLoadsWithNone()
    {
        CampaignSim sim = RefitWorld();
        var (group, ship) = InPort(sim, unit: Ffg);
        ShipSpec spec = sim.Catalog.Ship(Ffg);
        ship.Fit = Fits.Normalise(spec, null, Set(spec, null, "Magazine1", "sam", 30));
        sim.State.StockOf("yokosuka").Add("SurfaceToAir", 100);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "Default", Set(spec, Set(spec, null, "Magazine1", "sam", 30), "Magazine1", "essm", 16)) == null, "ordered");
        sim.State.BuildOrders.Add(new BuildOrder { Id = 99, SideId = "blue", UnitIni = Ffg, Fit = Fits.Empty(spec, null) });
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Fits", CampaignTime = sim.State.Now });
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        Hull back = loaded.TaskForces.First(t => t.Id == group.Id).Ships.Single();
        Assert.True(back.Fit.Of("Magazine1", "sam") == 30 && back.RefitFit.Of("Magazine1", "essm") == 16 && back.RefitHeld["essm"] == 16 && back.RefitHoursTotal == ship.RefitHoursTotal,
                    "her fit, the refit's fit, held rounds, hours");
        Assert.True(loaded.BuildOrders.Single(o => o.Id == 99).Fit.Pools["Magazine1"].Count == 0, "an order's fit");
        Newtonsoft.Json.Linq.JObject root = Newtonsoft.Json.Linq.JObject.Parse(json);
        int cut = 0;
        foreach (Newtonsoft.Json.Linq.JObject o in root.SelectTokens("$..Ships[*]").Concat(root.SelectTokens("$..BuildOrders[*]")).OfType<Newtonsoft.Json.Linq.JObject>().ToList())
            foreach (string field in new[] { "Fit", "RefitFit", "RefitHeld", "RefitHoursTotal" })
                cut += o.Remove(field) ? 1 : 0;
        Assert.True(cut >= 4, $"(the fields taken out: {cut})");
        CampaignState older = CampaignSave.Read(root.ToString(), sim.State.Definition, out _, out refused);
        Assert.True(older != null && refused == null, $"an older save loads ({refused})");
        Assert.True(older.TaskForces.SelectMany(t => t.Ships).All(h => h.Fit == null && h.RefitFit == null && h.RefitHeld == null && h.RefitHoursTotal == 0) && older.BuildOrders.All(o => o.Fit == null), "no fit anywhere");
        Hull olderShip = older.TaskForces.First(t => t.Id == group.Id).Ships.Single();
        Assert.True(ReferenceEquals(Logistics.FullLoad(spec, olderShip), spec.Ammo), "her full load the standard one");
    }

    // (R9) The AI's ships, Theatre Commander's starting ships and a request's have no fit.
    public static void NoFitForTheAiNorTheStartingForces()
    {
        CampaignSim sim = RefitWorld();
        Assert.True(sim.State.TaskForces.SelectMany(t => t.Ships).All(s => s.Fit == null), "the starting forces, both sides: standard");
    }
}
