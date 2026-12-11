using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25, carrier air item 3: the air wing kept, at about 50 % strength; Constellation the same rule as the
// Midway, but more like 40 %) Carriers that start the campaign understrength: campaign.json "startingWingStrength", applied once by
// StateFactory (CarrierWings.StartShort). The rest is their shortfall (Missing), refilled by Replace lost aircraft, never a loss.
internal static class StartingWingTests
{
    private const string Key = "usn_cv_kitty_hawk named Kitty Hawk CV-63";

    // The test campaign on the wing catalogue (24 F-14As, 10 A-7Es), CVBG Kitty Hawk's carrier named, starting at `share` of her wing;
    // Yokosuka a depot.
    private static CampaignSim Sim(double share) => CarrierWingTests.Sim(c =>
    {
        ForceDefinition group = c.forces.First(f => f.name == "CVBG Kitty Hawk");
        group.units[group.units.IndexOf("usn_cv_kitty_hawk")] = "usn_cv_kitty_hawk named Kitty Hawk CV-63";
        c.startingWingStrength[Key] = share;
        c.bases.First(b => b.id == "yokosuka").depot = true;
    });

    private static int AboardOf(ShipSpec spec, Hull hull, string type) => CarrierWings.Aboard(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count);

    // Each type `share` of its count, rounded half up; a type she has never dropped to none; none of none.
    public static void EachTypeIsRoundedNoneToZero()
    {
        Assert.True(CarrierWings.StartCount(21, 0.5) == 11 && CarrierWings.StartCount(11, 0.5) == 6 && CarrierWings.StartCount(20, 0.5) == 10, "half, rounded half up");
        Assert.True(CarrierWings.StartCount(21, 0.4) == 8 && CarrierWings.StartCount(4, 0.4) == 2 && CarrierWings.StartCount(5, 0.4) == 2, "two fifths, rounded");
        Assert.True(CarrierWings.StartCount(1, 0.1) == 1 && CarrierWings.StartCount(10, 0.01) == 1 && CarrierWings.StartCount(0, 0.5) == 0, "at least 1 of a type she has; 0 of none");
        Assert.True(CarrierWings.StartCount(10, 1) == 10, "whole");

        CampaignSim tiny = Sim(0.03);
        Hull hawk = CarrierWingTests.KittyHawk(tiny);
        ShipSpec spec = tiny.Catalog.Ship(hawk.UnitIni);
        Assert.True(AboardOf(spec, hawk, "usn_f-14a") == 1 && AboardOf(spec, hawk, "usn_a-7e") == 1, "3 %: one of each type, none dropped");
    }

    // At the start she has half of each type aboard, her magazine full; the rest is her shortfall (Missing, and what Replace lost
    // aircraft replaces, nothing of it aloft); she flies it into a played battle (her lines cut down) and it rates her; her escorts and
    // every other carrier are whole; nothing is scored or logged as lost.
    public static void ACarrierStartsUnderstrength()
    {
        CampaignSim sim = Sim(0.5);
        Hull hawk = CarrierWingTests.KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        Assert.True(hawk.Name == "Kitty Hawk CV-63" && hawk.Wing != null, "her wing is kept short");
        Assert.True(AboardOf(spec, hawk, "usn_f-14a") == 12 && AboardOf(spec, hawk, "usn_a-7e") == 5, "12 of 24 F-14As, 5 of 10 A-7Es");
        Assert.True(CarrierWings.Missing(spec, hawk) == 17 && CarrierWings.Lost(sim.State, spec, hawk) == 17 && CarrierWings.AloftOf(sim.State, hawk) == 0,
            $"17 short ({CarrierWings.Missing(spec, hawk)})");
        Assert.True(CarrierWings.MagazineFull(spec, hawk) && CarrierWings.Summary(spec, hawk) == "wing 17/34 · magazine 100 %", CarrierWings.Summary(spec, hawk));
        // AIR OPS: by type, aboard and short.
        List<CarrierAir.DeckType> rows = sim.Deck.Wing(hawk);
        Assert.True(rows.Single(r => r.Type == "usn_f-14a") is { Full: 24, Aboard: 12, Lost: 12 } && rows.Single(r => r.Type == "usn_a-7e") is { Full: 10, Aboard: 5, Lost: 5 },
            "AIR OPS rows");
        // A played battle's lines: what she has.
        Dictionary<string, string> lines = CarrierWings.Lines(spec, hawk);
        Assert.True(lines["usn_f-14a"] == "Squadron1,12" && lines["usn_a-7e"] == "Squadron3,5", string.Join("; ", lines.Select(l => $"{l.Key}={l.Value}")));
        // Her rating: her wing's as it is, below a whole one's.
        var whole = new Hull { UnitIni = hawk.UnitIni, Name = hawk.Name, Variant = hawk.Variant };
        var (aaw, _, _) = CarrierWings.Rating(sim.Catalog, spec, hawk);
        Assert.True(aaw < CarrierWings.Rating(sim.Catalog, spec, whole).Aaw, "rated by what she has");
        // The other ships whole.
        Assert.True(sim.State.TaskForces.SelectMany(t => t.Ships).Where(s => s != hawk).All(s => s.Wing == null), "no other wing kept short");
        // No loss: no log line, no recap, no war figure, no message of aircraft lost.
        Assert.True(sim.State.Log.Losses.Count == 0 && sim.State.Recap.IsEmpty && sim.State.War.OurLosses == 0
                    && !sim.State.Messages.Any(m => m.Text.Contains("lost", StringComparison.OrdinalIgnoreCase) && m.Text.Contains("aircraft")),
            "not recorded as losses");
    }

    // Replace lost aircraft in port at a depot makes her whole at its usual price (each aircraft she lacks at CarrierWings.ReplaceShare,
    // 15 %, of its price), as for aircraft lost in battle.
    public static void ReplaceLostAircraftRefillsTheShortfall()
    {
        CampaignSim sim = Sim(0.5);
        Hull hawk = CarrierWingTests.KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        TaskForce group = sim.State.TaskForces.First(t => t.Ships.Contains(hawk));
        int f14 = sim.Wings.PriceOf("blue", "usn_f-14a"), a7 = sim.Wings.PriceOf("blue", "usn_a-7e");
        Assert.True(f14 == CarrierWings.PriceOf(sim.State, sim.Catalog, "blue", "usn_f-14a") && sim.Wings.ReplenishCost(group) == (17, 12 * f14 + 5 * a7),
            $"17 aircraft, {12 * f14 + 5 * a7} points ({sim.Wings.ReplenishCost(group)})");
        if (group.AtSea)
            sim.Orders.Sortie(group);
        group.PortId = "yokosuka";
        sim.State.Points["blue"] = 10000;
        Assert.True(sim.Wings.ReplenishRefused(group) == null, sim.Wings.ReplenishRefused(group));
        Assert.True(sim.Wings.Replenish(group) == null && hawk.Wing == null && CarrierWings.Missing(spec, hawk) == 0
                    && sim.State.PointsOf("blue") == 10000 - 12 * f14 - 5 * a7, "whole, paid");
    }

    // A carrier bought later doesn't take the start's field (it applies only to the ships campaign.json starts): ((decks and
    // fields) the player's joins with CarrierWings.NewShare of each fixed-wing type and all her helicopters, CarrierWings.JoinShort; the AI's
    // comes whole, as before). ((1.0.3, B6) The player's now only for an order of an older save, no BuildOrder.Wing, as this one: one ordered
    // since comes with the wing bought with her, UI.Tests' CarrierWingPurchaseTests.)
    public static void ABoughtCarrierComesWithNewShareForThePlayerWholeForTheAi()
    {
        CampaignSim sim = Sim(0.5);
        var order = new BuildOrder
        {
            Id = sim.State.NextId(), SideId = "blue", UnitIni = "usn_cv_kitty_hawk", Nation = "US", Ordered = sim.State.Now, Started = sim.State.Now, Days = 0,
        };
        sim.State.BuildOrders.Add(order);
        Assert.True(sim.Shipyards.Deliver(order, "yokosuka") == null, "delivered");
        Hull bought = sim.State.TaskForces.SelectMany(t => t.Ships).Single(s => s.UnitIni == "usn_cv_kitty_hawk" && s != CarrierWingTests.KittyHawk(sim));
        ShipSpec spec = sim.Catalog.Ship(bought.UnitIni);
        foreach (var (type, count) in CarrierWings.Full(spec, bought).Where(g => g.Count > 0))
            Assert.True(AboardOf(spec, bought, type) == (sim.Catalog.Aircraft(type).Helicopter ? count : Math.Max(1, (int)Math.Ceiling(count * CarrierWings.NewShare - 1e-9))),
                        $"{bought.Name}: {AboardOf(spec, bought, type)} of {count} {type} (helicopters whole; fixed-wing 30 %, rounded up, one at least)");
        string redPort = sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == "red").id;
        var theirs = new BuildOrder { Id = sim.State.NextId(), SideId = "red", UnitIni = "usn_cv_kitty_hawk", Ordered = sim.State.Now, Started = sim.State.Now, Days = 0 };
        sim.State.BuildOrders.Add(theirs);
        Assert.True(sim.Shipyards.Deliver(theirs, redPort) == null, "the AI's delivered");
        Hull red = sim.State.TaskForces.Where(t => t.SideId == "red").SelectMany(t => t.Ships).Single(s => s.UnitIni == "usn_cv_kitty_hawk");
        Assert.True(red.Wing == null && CarrierWings.Missing(spec, red) == 0, $"{red.Name}: the AI's whole");
    }

    // (The player's carrier discount only for a wing with a fixed-wing type: a Kiev (Yak-38s) ((1.0.3, B6: sold
    // empty, 50 % off) half price, a Moskva (12 Ka-25s, all aboard at delivery) at full price; the AI's at full price as before.)
    public static void OnlyACarrierWithJetsIsCheaper()
    {
        CampaignSim sim = TestWorld.NewSim(catalog: new FixedCatalog { AviationCruisers = true });
        string player = sim.State.PlayerSideId, enemy = sim.State.Definition.sides.First(s => s.id != player).id;
        var kiev = new CatalogueEntry { side = player, unit = "wp_takr_kiev", cost = 750 };
        var moskva = new CatalogueEntry { side = player, unit = "wp_pkr_moskva", cost = 300 };
        var theirs = new CatalogueEntry { side = enemy, unit = "wp_takr_kiev", cost = 750 };
        Assert.True(sim.Shipyards.CostOf(kiev) == 375 && sim.Shipyards.SellsWing(kiev) && !sim.Shipyards.SellsWing(moskva), $"a Kiev: {sim.Shipyards.CostOf(kiev)}");
        Assert.True(sim.Shipyards.CostOf(moskva) == 300, $"a Moskva: {sim.Shipyards.CostOf(moskva)}");
        Assert.True(sim.Shipyards.CostOf(theirs) == 750, $"the AI's: {sim.Shipyards.CostOf(theirs)}");
    }

    // A save keeps her shortfall; loading never applies the field again (it is a new campaign's start only).
    public static void ASaveKeepsTheShortfall()
    {
        CampaignSim sim = Sim(0.5);
        Hull hawk = CarrierWingTests.KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        CarrierWings.Give(spec, hawk, "usn_a-7e", 2);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Short" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Hull back = loaded.TaskForces.SelectMany(t => t.Ships).First(s => s.Id == hawk.Id);
        Assert.True(AboardOf(spec, back, "usn_f-14a") == 12 && AboardOf(spec, back, "usn_a-7e") == 7 && CarrierWings.Missing(spec, back) == 15, "as saved, not cut again");
    }

    // Pacific 1985: Midway (the Kitty Hawk wing with F-4Js for the F-14As, 84 aircraft) starts at half, Constellation (her own hull's
    // wing, Variant2: 78 with F/A-18As) at two fifths, each type rounded, none to zero; Red Tide names none. The game's wings as its
    // files have them (usn_cv_kitty_hawk.ini [AirGroup], usn_cv_kitty_hawk_variants.ini), Midway's from campaign.json "airWings".
    public static void PacificCarriersStartShort()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        Assert.True(real.StartingWingStrength("usn_cv_kitty_hawk", "Midway CV-41") == 0.5 && real.StartingWingStrength("usn_cv_kitty_hawk", "Constellation CV-64") == 0.4,
            "Midway 0.5, Constellation 0.4");
        // ((1.0.1) Named as the forces name ships, either way round: the hull's "Constellation CV-64" against a key's "Constellation", the force's
        // "Constellation" against the key's "Constellation CV-64"; another hull of the class, or another class, not.)
        Assert.True(real.StartingWingStrength("usn_cv_kitty_hawk", "Constellation") == 0.4 && real.StartingWingStrength("usn_cv_kitty_hawk", " constellation cv-64 ") == 0.4
                    && real.StartingWingStrength("usn_cv_kitty_hawk", "Kitty Hawk CV-63") == null && real.StartingWingStrength("usn_cvn_nimitz", "Constellation CV-64") == null
                    && real.StartingWingStrength("usn_cv_kitty_hawk", "Midway") == 0.5, "the Constellation however named");
        var bare = new CampaignDefinition { startingWingStrength = new Dictionary<string, double> { ["usn_cv_kitty_hawk named Constellation"] = 0.4 } };
        Assert.True(bare.StartingWingStrength("usn_cv_kitty_hawk", "Constellation CV-64") == 0.4 && bare.StartingWingStrength("usn_cv_kitty_hawk", "Constellation") == 0.4,
                    "a key naming her short, asked by the hull's full name (AlliedWar)");
        Assert.True(CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide")).startingWingStrength.Count == 0, "Red Tide: every wing whole");
        var catalog = new KittyHawkCatalog(real);
        CampaignState state = StateFactory.Create(real, catalog);
        Hull Ship(string name) => state.TaskForces.SelectMany(t => t.Ships).Single(s => s.Name == name);
        // (By type in a fixed order: a wing's lines are a dictionary.)
        string[] types = { "usn_f-14a", "usn_f-4j", "usn_fa-18a", "usn_a-7e", "usn_a-6e", "usn_e-2c", "usn_ea-6b", "usn_s-3a", "usn_ra-5c", "usn_sh-3h" };
        string Text(List<(string Aircraft, int Count)> wing) =>
            string.Join(", ", types.Where(t => wing.Any(g => g.Aircraft == t)).Select(t => $"{wing.Where(g => g.Aircraft == t).Sum(g => g.Count)} {t}"));
        string Wing(Hull hull) => Text(CarrierWings.Aboard(catalog.Ship(hull.UnitIni), hull));
        string Full(Hull hull) => Text(CarrierWings.Full(catalog.Ship(hull.UnitIni), hull));
        Hull midway = Ship("Midway CV-41"), constellation = Ship("Constellation CV-64");
        Assert.True(Full(midway) == "21 usn_f-4j, 20 usn_a-7e, 11 usn_a-6e, 4 usn_e-2c, 4 usn_ea-6b, 10 usn_s-3a, 4 usn_ra-5c, 10 usn_sh-3h", Full(midway));
        // ((1.0.1) Her SH-3Hs whole: helicopters are always back aboard every ship, from the start
        // (CarrierWings.HelicoptersBack after StartShort): 10 and 5, no longer 5 and 2; the fixed-wing types short as before.)
        Assert.True(Wing(midway) == "11 usn_f-4j, 10 usn_a-7e, 6 usn_a-6e, 2 usn_e-2c, 2 usn_ea-6b, 5 usn_s-3a, 2 usn_ra-5c, 10 usn_sh-3h", Wing(midway));
        Assert.True(Full(constellation) == "21 usn_f-14a, 20 usn_fa-18a, 10 usn_a-6e, 4 usn_e-2c, 4 usn_ea-6b, 10 usn_s-3a, 4 usn_ra-5c, 5 usn_sh-3h", Full(constellation));
        Assert.True(Wing(constellation) == "8 usn_f-14a, 8 usn_fa-18a, 4 usn_a-6e, 2 usn_e-2c, 2 usn_ea-6b, 4 usn_s-3a, 2 usn_ra-5c, 5 usn_sh-3h", Wing(constellation));
        ShipSpec spec = catalog.Ship("usn_cv_kitty_hawk");
        Assert.True(CarrierWings.Missing(spec, midway) == 36 && CarrierWings.Missing(spec, constellation) == 43, "48 of 84, 35 of 78");
        Assert.True(state.TaskForces.SelectMany(t => t.Ships).Where(s => s != midway && s != constellation).All(s => s.Wing == null), "the rest whole");
    }

    // A bad "startingWingStrength" is refused at load (a share outside (0, 1], a class's key, a ship no force names), and at the start
    // one naming a ship that is no carrier.
    public static void BadStartingWingsAreRefused()
    {
        string Refused(string from, string to)
        {
            string text = TestPaths.CampaignForACopy("east_asia_1985");
            Assert.True(text.Contains(from), $"the campaign has {from}");
            string path = Path.Combine(Path.GetTempPath(), $"dcm_wing_{Guid.NewGuid():N}.json");
            File.WriteAllText(path, text.Replace(from, to));
            try
            {
                CampaignDefinition.Load(path);
                return null;
            }
            catch (InvalidDataException e)
            {
                return e.Message;
            }
            finally
            {
                File.Delete(path);
            }
        }
        const string midway = "\"usn_cv_kitty_hawk named Midway CV-41\": 0.5";
        foreach (string bad in new[] { "0", "-0.2", "1.5" })
        {
            string share = Refused(midway, $"\"usn_cv_kitty_hawk named Midway CV-41\": {bad}");
            Assert.True(share != null && share.Contains("startingWingStrength") && share.Contains("at most 1"), share ?? $"{bad} accepted");
        }
        Assert.True(Refused(midway, "\"usn_cv_kitty_hawk named Midway CV-41\": 1") == null, "1: whole, accepted");
        string classKey = Refused(midway, "\"usn_cv_kitty_hawk\": 0.5");
        Assert.True(classKey != null && classKey.Contains("<class> named <ship>"), classKey ?? "a class's key accepted");
        string unknown = Refused(midway, "\"usn_cv_kitty_hawk named Ranger CV-61\": 0.5");
        Assert.True(unknown != null && unknown.Contains("no surface force names"), unknown ?? "an unknown ship accepted");

        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        real.startingWingStrength["usn_cg_leahy named Reeves CG-24"] = 0.5;
        string notCarrier = null;
        try
        {
            StateFactory.Create(real, new KittyHawkCatalog(real));
        }
        catch (InvalidDataException e)
        {
            notCarrier = e.Message;
        }
        Assert.True(notCarrier != null && notCarrier.Contains("no carrier") && notCarrier.Contains("Reeves"), notCarrier ?? "a cruiser accepted");
    }

    // The fixed catalogue with the Kitty Hawk class's air wings as the game's files have them: [AirGroup], Variant1 (Kitty Hawk CV-63)
    // and Variant2 (Constellation CV-64) with their own, and the campaign's named ships' (Midway's F-4Js) on top of the class's.
    private sealed class KittyHawkCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        private readonly CampaignDefinition _campaign;

        public KittyHawkCatalog(CampaignDefinition campaign) => _campaign = campaign;

        private static readonly Dictionary<string, string> ClassLines = new Dictionary<string, string>
        {
            ["usn_f-14a"] = "Squadron6,11|Squadron9,10", ["usn_a-7e"] = "Squadron3,11|Squadron10,9", ["usn_a-6e"] = "Squadron3,11", ["usn_e-2c"] = "Squadron2,4",
            ["usn_ea-6b"] = "Squadron6,4", ["usn_s-3a"] = "Squadron3,10", ["usn_ra-5c"] = "Squadron3,4", ["usn_sh-3h"] = "Squadron1,10",
        };

        private static readonly Dictionary<string, string> Constellation = new Dictionary<string, string>
        {
            ["usn_f-14a"] = "Squadron13,10|Squadron2,11", ["usn_fa-18a"] = "Squadron1,10|Squadron1,10", ["usn_a-6e"] = "Squadron6,10", ["usn_e-2c"] = "Squadron1,4",
            ["usn_ea-6b"] = "Squadron5,4", ["usn_s-3a"] = "Squadron7,10", ["usn_ra-5c"] = "Squadron8,4", ["usn_sh-3h"] = "Squadron1,5",
        };

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni != "usn_cv_kitty_hawk")
                return spec;
            spec.Hulls.Clear();
            spec.Hulls.AddRange(new[] { ("Variant1", "Kitty Hawk CV-63", "Kitty Hawk"), ("Variant2", "Constellation CV-64", "Constellation") });
            var kittyHawk = new Dictionary<string, string>(ClassLines) { ["usn_sh-3h"] = "Squadron1,5" };
            var wings = new Dictionary<string, Dictionary<string, string>> { [""] = ClassLines, ["Variant1"] = kittyHawk, ["Variant2"] = Constellation };
            foreach (var wing in wings)
            {
                spec.WingLines[wing.Key] = wing.Value;
                if (wing.Key == "")
                    spec.AirGroup = AirWings.Counts(wing.Value);
                else
                    spec.HullAirGroups[wing.Key] = AirWings.Counts(wing.Value);
            }
            foreach (var named in AirWings.Named(unitIni, wings, _campaign.airWings))
            {
                spec.NamedAirWingLines[named.Key] = named.Value;
                spec.NamedAirGroups[named.Key] = AirWings.Counts(named.Value);
            }
            return spec;
        }

        public AircraftSpec Aircraft(string unitIni) => _fixed.Aircraft(unitIni);
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }
}
