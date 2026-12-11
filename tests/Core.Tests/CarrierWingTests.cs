using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.22, batch 3b part 2) Carrier air wings (aircraft lost on carriers persist; a carrier replenishes its air wing at a depot,
// with a separate button; aircraft on carriers are not the same as individual aircraft on air bases; ordnance drawn from the
// carrier's magazine; the air wing's rating in auto-resolve; carriers priced by tier; points per aircraft, for the AI too):
// Sim/CarrierWings.
internal static class CarrierWingTests
{
    // The fixed catalogue with a Kitty Hawk wing of 24 F-14As (fighters, AirToAir: 4 "aam" of 400 points each) and 10 A-7Es
    // (an AntiShip loadout of 2 "asm", accountable as Harpoons), and a magazine of 20,000 points and 16 Harpoons; a Knox with
    // one SH-2F (a destroyer's helicopter: no kept wing).
    internal sealed class WingCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        public static readonly Dictionary<string, string> Lines = new Dictionary<string, string>
        {
            ["usn_f-14a"] = "Squadron1,12|Squadron2,12",
            ["usn_a-7e"] = "Squadron3,10",
        };
        public const double DeckPoints = 20000;
        public const int DeckHarpoons = 16;

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            if (unitIni == "usn_f-14a")
                spec.Roles.Add("Fighter");
            if (unitIni == "usn_a-7e")
            {
                spec.Roles.Add("Attack");
                spec.Loadouts.Add(new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 120, Weapons = { ["asm"] = 2 }, FuelKg = 6000 });
            }
            return spec;
        }

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni == "usn_cv_kitty_hawk")
            {
                spec.WingLines[""] = new Dictionary<string, string>(Lines);
                spec.AirGroup = AirWings.Counts(Lines);
                spec.Deck = new DeckMagazine { Points = DeckPoints, Stores = { ["Harpoon"] = DeckHarpoons } };
            }
            if (unitIni.StartsWith("usn_ff_knox"))
                spec.AirGroup = new List<(string, int)> { ("usn_sh-2f", 1) };
            if (unitIni == "usn_cv_kitty_hawk" && WithHelicopters)
                spec.AirGroup.Add(("usn_sh-3h", 6));
            return spec;
        }

        // ((1.0.1) ACarriersHelicoptersAreAlwaysBack) The Kitty Hawk's air group with six SH-3H helicopters too.
        public static bool WithHelicopters;

        public WeaponSpec Weapon(string ammo)
        {
            WeaponSpec weapon = _fixed.Weapon(ammo);
            if (ammo == "aam")
                weapon.AmmoPoints = 400;
            if (ammo == "asm")
                weapon.SupplyCategory = "Harpoon";
            return weapon;
        }

        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // A simulation of the test campaign on the wing catalogue (`edit`: on a copy of the campaign).
    internal static CampaignSim Sim(Action<CampaignDefinition> edit = null)
    {
        var catalog = new WingCatalog();
        CampaignDefinition campaign = TestWorld.Campaign;
        if (edit != null)
        {
            campaign = CampaignDefinition.Load(TestPaths.Fixture);
            edit(campaign);
        }
        return new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
    }

    internal static Hull KittyHawk(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk").Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");

    // CVBG Kitty Hawk at sea against `enemies` red fighters (MiG-23MLDs, AirToAir), alone (`withShips` false) or with the East
    // Sea Fleet flotilla.
    private static BattlePlan Battle(CampaignSim sim, int enemies, bool withShips = false)
    {
        var engagement = new Engagement { Id = 3201, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        if (!carrier.AtSea)
            sim.Orders.Sortie(carrier);
        carrier.Position = GeoPoint.Offset(engagement.Point, 120, 40);
        var deployment = new Deployment();
        deployment.TaskForces.Add(carrier);
        if (withShips)
        {
            TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
            if (!eastSea.AtSea)
                sim.Orders.Sortie(eastSea);
            eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        }
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        if (!withShips)
            plan.Units.RemoveAll(u => u.SideId == "red");
        // (0.23: at the contact, 40 nm from the carrier; left at 0 N 0 E they would never get there, nor, with no red ships, its wing:
        // WeaponExchange.Arrival.)
        for (int i = 0; i < enemies; i++)
            plan.Units.Add(new BattleUnit { Tag = $"mig-{i}", SideId = "red", UnitIni = "wp_mig-23mld", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir", GroupName = "Red fighters",
                                            Position = engagement.Point });
        return plan;
    }

    // A carrier's wing is kept apart from airfield squadrons: whole until a battle; the F-14s shot down in auto-resolve are taken
    // off it (Battles.Apply) and scored ("carrier air-wing losses count"), the carrier flies fewer in the next battle, and a
    // destroyer's helicopter lost is neither kept nor scored (it comes back whole, as before).
    public static void CarrierLossesPersist()
    {
        CampaignSim sim = Sim();
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        Assert.True(CarrierWings.Tracked(spec, hawk) && hawk.Wing == null && CarrierWings.Aboard(spec, hawk).Sum(g => g.Count) == 34 && CarrierWings.Missing(spec, hawk) == 0,
            "a whole wing of 34, null in the state (an older save's carrier: the same)");
        Assert.True(!sim.State.Squadrons.Any(s => s.Airframes.Any(a => a.UnitIni == "usn_f-14a")), "not airfield squadrons");
        BattlePlan plan = Battle(sim, 8);
        string tag = plan.Units.First(u => u.Hull == hawk).Tag;
        AutoResolve.Outcome outcome = Enumerable.Range(0, 40).Select(seed => AutoResolve.Resolve(plan, sim.Catalog, seed)).First(o => o.AirWingLost.Any(l => l.CarrierTag == tag));
        List<(string SideId, string CarrierTag, string UnitIni)> ours = outcome.AirWingLost.Where(l => l.CarrierTag == tag).ToList();
        int lost = ours.Count, fighters = ours.Count(l => l.UnitIni == "usn_f-14a");
        Assert.True(ours.All(l => WingCatalog.Lines.ContainsKey(l.UnitIni)), "its wing's aircraft (F-14s, and A-7Es flying cover), by their carrier");
        sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, airWingLost: outcome.AirWingLost, wingUsed: outcome.WingUsed);
        int left = CarrierWings.Aboard(spec, hawk).First(g => g.Aircraft == "usn_f-14a").Count;
        Assert.True(left == 24 - fighters && CarrierWings.Missing(spec, hawk) == lost, $"{lost} lost, {left} F-14s left");
        BattleReport report = sim.State.Reports.Last();
        double value = ours.Sum(l => Scoring.AircraftValue(sim.Catalog.Aircraft(l.UnitIni)));
        Assert.True(Scoring.CountAirWingLosses && report.Player.Lost.Count(l => l.Contains("(air wing)")) == lost && report.Player.ValueLost >= value - 1e-6,
            $"scored: {string.Join(", ", report.Player.Lost)} ({report.Player.ValueLost:0})");
        // The next battle flies the F-14s it has: a smaller fighter cover aloft.
        Hull whole = new Hull { UnitIni = hawk.UnitIni, Name = hawk.Name, Variant = hawk.Variant };
        Assert.True(CarrierWings.Rating(sim.Catalog, spec, hawk).Aaw <= CarrierWings.Rating(sim.Catalog, spec, whole).Aaw, "rated on what it has");
        // A Knox's helicopter: not a kept wing, not scored.
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Hull knox = desron.Ships.First(s => s.UnitIni.StartsWith("usn_ff_knox"));
        var helo = new BattlePlan { Engagement = new Engagement { Id = 3202, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        helo.Units.Add(new BattleUnit { Tag = "k1", SideId = "blue", UnitIni = knox.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = knox, GroupName = desron.Name });
        sim.Battles.Apply(helo, new HashSet<string>(), 1, autoResolved: true, airWingLost: new List<(string, string, string)> { ("blue", "k1", "usn_sh-2f") });
        Assert.True(knox.Wing == null && sim.State.Reports.Last().Player.Lost.Count == 0, "a destroyer's helicopter comes back whole, unscored");
    }

    // ((1.0.1: helicopters are always back aboard every ship) A carrier that lost two of her six SH-3Hs and
    // an F-14 in a battle has all six helicopters back for the next one, the F-14 still lost (her deck short 1, Replace counting the F-14
    // alone, the losses all scored); three SH-3Hs lost outside a battle (a flight of hers) are back at the next step (CarrierAir.Update); her
    // rating counts all six. Fails with CarrierWings.HelicoptersBack off (4 and 3 aboard).)
    public static void ACarriersHelicoptersAreAlwaysBack()
    {
        WingCatalog.WithHelicopters = true;
        try
        {
            CampaignSim sim = Sim();
            Hull hawk = KittyHawk(sim);
            ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
            int Of(string type) => CarrierWings.Aboard(spec, hawk).Single(g => g.Aircraft == type).Count;
            Assert.True(sim.Catalog.Aircraft("usn_sh-3h").Helicopter && Of("usn_sh-3h") == 6 && CarrierWings.Tracked(spec, hawk), "(six SH-3Hs in her kept wing)");
            BattlePlan plan = Battle(sim, 0);
            string tag = plan.Units.First(u => u.Hull == hawk).Tag;
            sim.Battles.Apply(plan, new HashSet<string>(), 1, autoResolved: true,
                              airWingLost: new List<(string, string, string)> { ("blue", tag, "usn_sh-3h"), ("blue", tag, "usn_sh-3h"), ("blue", tag, "usn_f-14a") });
            Assert.True(Of("usn_sh-3h") == 6 && Of("usn_f-14a") == 23, $"after the battle: {Of("usn_sh-3h")} SH-3Hs, {Of("usn_f-14a")} F-14s");
            Assert.True(CarrierWings.Missing(spec, hawk) == 1 && CarrierWings.LostOf(sim.State, spec, hawk, "usn_sh-3h") == 0 && CarrierWings.Lost(sim.State, spec, hawk) == 1,
                        $"her deck short the F-14 alone ({CarrierWings.Missing(spec, hawk)})");
            TaskForce group = sim.State.TaskForces.First(t => t.Ships.Contains(hawk));
            Assert.True(sim.Wings.ReplenishCost(group).Aircraft == 1, $"Replace counts the F-14 alone ({sim.Wings.ReplenishCost(group).Aircraft})");
            Assert.True(sim.State.Reports.Last().Player.Lost.Count(l => l.Contains("(air wing)")) == 3, $"all three scored ({string.Join(", ", sim.State.Reports.Last().Player.Lost)})");
            CarrierWings.Lose(spec, hawk, "usn_sh-3h", 3);
            Assert.True(Of("usn_sh-3h") == 3, "(three lost outside a battle)");
            sim.Deck.Update();
            Assert.True(Of("usn_sh-3h") == 6 && Of("usn_f-14a") == 23, $"back at the next step: {Of("usn_sh-3h")} SH-3Hs, {Of("usn_f-14a")} F-14s");
            var whole = new Hull { UnitIni = hawk.UnitIni, Name = hawk.Name, Variant = hawk.Variant };
            Assert.True(CarrierWings.Rating(sim.Catalog, spec, hawk).Asw == CarrierWings.Rating(sim.Catalog, spec, whole).Asw, "her ASW rating whole");
        }
        finally
        {
            WingCatalog.WithHelicopters = false;
        }
    }

    // Its aircraft arm from its magazine (ordnance drawn from the carrier's magazine): the A-7Es' Harpoons and the F-14s'
    // missiles are drawn from it in auto-resolve (what is fired, and the load of one shot down); with no Harpoons left the
    // A-7Es stay aboard; in port it refills from the stock's classes (the Harpoons from anti-ship missiles, the points from
    // air-to-air missiles, as its loadouts carry them).
    public static void TheWingArmsFromItsMagazine()
    {
        CampaignSim sim = Sim();
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        BattlePlan plan = Battle(sim, 4, withShips: true);
        string tag = plan.Units.First(u => u.Hull == hawk).Tag;
        // ((0.26, auto-resolve step 3, D7) Over LongAamCatalog: the fixture's 20 nm "aam" fires in the 12 and 3 nm bands only, and the F-14s go
        // home with the raid struck before those.)
        List<AutoResolve.Outcome> outcomes = Enumerable.Range(0, 20).Select(seed => AutoResolve.Resolve(plan, new LongAamCatalog(sim.Catalog), seed)).ToList();
        Assert.True(outcomes.Any(o => o.WingUsed.TryGetValue(tag, out WingDraw d) && d.Stores.TryGetValue("Harpoon", out int h) && h > 0),
            "the A-7Es' Harpoons drawn from the magazine");
        Assert.True(outcomes.Any(o => o.WingUsed.TryGetValue(tag, out WingDraw d) && d.Points > 0), "and the F-14s' missiles, as points");
        AutoResolve.Outcome used = outcomes.First(o => o.WingUsed.ContainsKey(tag) && o.WingUsed[tag].Stores.ContainsKey("Harpoon"));
        sim.Battles.Apply(plan, used.Destroyed, used.Hours, used.Fired, autoResolved: true, airWingLost: used.AirWingLost, wingUsed: used.WingUsed);
        if (!used.Destroyed.Contains(tag))
            Assert.True(CarrierWings.StoreOf(spec, hawk, "Harpoon") == WingCatalog.DeckHarpoons - used.WingUsed[tag].Stores["Harpoon"]
                        && CarrierWings.PointsOf(spec, hawk) <= WingCatalog.DeckPoints - used.WingUsed[tag].Points + 1e-6, "kept on its magazine");

        // No Harpoons left: no A-7E strikes (the magazine can't arm them), nothing drawn of them.
        CampaignSim dry = Sim();
        Hull empty = KittyHawk(dry);
        CarrierWings.Draw(spec, empty, new WingDraw { Stores = { ["Harpoon"] = WingCatalog.DeckHarpoons } });
        BattlePlan dryPlan = Battle(dry, 4, withShips: true);
        string dryTag = dryPlan.Units.First(u => u.Hull == empty).Tag;
        Assert.True(Enumerable.Range(0, 20).All(seed => !(AutoResolve.Resolve(dryPlan, dry.Catalog, seed).WingUsed.TryGetValue(dryTag, out WingDraw d) && d.Stores.ContainsKey("Harpoon"))),
            "no Harpoons aboard: the A-7Es stay aboard");
        Assert.True(CarrierWings.DeckKeys(spec, empty).Any(k => k.Value == $"Harpoon,0/{WingCatalog.DeckHarpoons}"), "and a played battle's flight deck has none");

        // In port: refilled from the stock, an hour at a time.
        var stock = new BaseStock();
        stock.Add(SupplyClasses.Key(SupplyClass.AntiShip), 100);
        stock.Add(SupplyClasses.Key(SupplyClass.AirToAir), 100);
        CarrierWings.Draw(spec, empty, new WingDraw { Points = 8000 });
        List<string> shortOf = CarrierWings.Refill(dry.Catalog, spec, empty, stock);
        Assert.True(shortOf.Count == 0 && CarrierWings.StoreOf(spec, empty, "Harpoon") == CarrierWings.StoresPerHour && stock.AmmoOf("AntiShip") == 100 - CarrierWings.StoresPerHour,
            $"Harpoons from anti-ship missiles, {CarrierWings.StoresPerHour} an hour ({CarrierWings.StoreOf(spec, empty, "Harpoon")})");
        Assert.True(CarrierWings.PointsOf(spec, empty) > WingCatalog.DeckPoints - 8000 && stock.AmmoOf("AirToAir") < 100, "the points from air-to-air missiles");
        for (int hour = 0; hour < 10; hour++)
            CarrierWings.Refill(dry.Catalog, spec, empty, stock);
        Assert.True(CarrierWings.MagazineFull(spec, empty), "full again in a few hours");
    }

    // (The carrier replenishes its air wing at a depot, with a separate button; points per aircraft, for the AI too)
    // Made whole in port at a depot of its side, each aircraft at 15 % of its catalogue price, as far as the points go; refused at sea
    // or at another port. ((Rework P2) The AI's carriers no longer pay for theirs: the game master refills them, CarrierWings.CanRefillWing.)
    public static void WingsAreReplenishedAtADepot()
    {
        CampaignSim sim = Sim(c => c.bases.First(b => b.id == "yokosuka").depot = true);
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        CarrierWings.Lose(spec, hawk, "usn_f-14a", 5);
        int price = sim.Wings.PriceOf("blue", "usn_f-14a");
        Assert.True(price > 0 && sim.Wings.ReplenishCost(group) == (5, 5 * price), $"5 F-14s at {price} each");
        sim.Orders.Sortie(group);
        Assert.True(sim.Wings.ReplenishRefused(group)?.Contains("depot") == true, "at sea: refused");
        group.PortId = "sasebo";
        Assert.True(sim.Wings.ReplenishRefused(group)?.Contains("depot") == true, "at a port that is no depot: refused");
        group.PortId = "yokosuka";
        sim.State.Points["blue"] = 2 * price;
        Assert.True(sim.Wings.Replenish(group) == null && CarrierWings.Missing(spec, hawk) == 3 && sim.State.PointsOf("blue") == 0, "as far as the points go: 2 of 5");
        Assert.True(sim.Wings.ReplenishRefused(group)?.StartsWith("Not enough points") == true, "then not enough points");
        sim.State.Points["blue"] = 10000;
        Assert.True(sim.Wings.Replenish(group) == null && CarrierWings.Missing(spec, hawk) == 0 && hawk.Wing == null && sim.State.PointsOf("blue") == 10000 - 3 * price,
            "whole again: forgotten, as a carrier that never fought");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("missing aircraft replaced at Yokosuka")), "told");
    }

    // A carrier's air-wing rating counts in auto-resolve (its rating) and for the AI (Commander.Strength): the Kitty
    // Hawk's fixed 5 is now its wing's; it falls as the wing loses aircraft.
    public static void TheWingRatesTheCarrier()
    {
        CampaignSim sim = Sim();
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        var unit = new BattleUnit { Tag = "c", SideId = "blue", UnitIni = hawk.UnitIni, Kind = BattleUnitKind.Ship, Hull = hawk };
        int full = AutoResolve.RatingOf(sim.Catalog, unit).Aaw;
        var commander = new DynamicCampaignMod.Core.AI.Commander(sim.State, sim.Catalog, sim.Orders, sim.Invasions);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        double strength = commander.Strength(group);
        Assert.True(full > spec.HandAaw && strength > group.Ships.Sum(s => sim.Catalog.Ship(s.UnitIni) is ShipSpec x ? x.HandAaw + x.HandAsuw + x.HandAsw : 0),
            $"its wing rates it: AAW {full} (the ship's {spec.HandAaw}); the group's strength {strength:0}");
        CarrierWings.Lose(spec, hawk, "usn_f-14a", 24);
        Assert.True(AutoResolve.RatingOf(sim.Catalog, unit).Aaw < full && commander.Strength(group) < strength, "its fighters lost: lower");
        // A dry magazine rates its wing low too, whatever it has aboard; its torpedoes or Harpoons run out
        // count for the AI's coming home (MagazineLowest), not its points alone.
        CampaignSim dry = Sim();
        Hull empty = KittyHawk(dry);
        var dryUnit = new BattleUnit { Tag = "d", SideId = "blue", UnitIni = empty.UnitIni, Kind = BattleUnitKind.Ship, Hull = empty };
        CarrierWings.Draw(spec, empty, new WingDraw { Stores = { ["Harpoon"] = WingCatalog.DeckHarpoons } });
        Assert.True(CarrierWings.MagazineLevel(spec, empty) == 1 && CarrierWings.MagazineLowest(spec, empty) == 0, "Harpoons out: its lowest");
        CarrierWings.Draw(spec, empty, new WingDraw { Points = WingCatalog.DeckPoints });
        Assert.True(CarrierWings.Rating(dry.Catalog, spec, empty) == (0, 0, 0) && AutoResolve.RatingOf(dry.Catalog, dryUnit).Aaw <= spec.HandAaw, "dry: its wing rates nothing");
    }

    // (Naval bases held none of the classes a carrier's magazine refills from) A naval base that is no depot
    // should hold its side's carriers' magazines' classes (convoys bring them); a carrier there refills from them, and is promised
    // only what the port has (none of it: nothing to wait for).
    public static void MagazinesRefillAtNavalBases()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        BaseStock target = sim.State.TargetOf("sasebo");
        Assert.True(!sim.State.IsDepot(sim.State.Base("sasebo")) && target.AmmoOf("AirToAir") > 0 && target.AmmoOf("AntiShip") > 0, "Sasebo should hold aviation stores");
        BaseStock stock = sim.State.StockOf("sasebo");
        stock.Clear();
        stock.Add(target);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        group.PortId = "sasebo";
        group.Position = sim.State.Position(sim.State.Base("sasebo"));
        group.InPortSince = sim.State.Now.AddHours(-6);
        CarrierWings.Draw(spec, hawk, new WingDraw { Points = 15000, Stores = { ["Harpoon"] = 10 } });
        double hours = sim.Logistics.HoursToSupply(group);
        Assert.True(hours > 0 && !sim.Logistics.IsFull(hawk), $"supplying: {hours} h");
        for (int h = 0; h < 30 && !CarrierWings.MagazineFull(spec, hawk); h++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(CarrierWings.MagazineFull(spec, hawk) && hawk.Wing == null, $"refilled at Sasebo ({CarrierWings.MagazineLevel(spec, hawk):P0})");
        // A port with none of it: no hours promised, counted full there.
        CarrierWings.Draw(spec, hawk, new WingDraw { Points = 5000 });
        foreach (string c in new[] { "AirToAir", "AntiShip" })
            stock.Ammo[c] = 0;
        Assert.True(sim.Logistics.IsFull(hawk) && CarrierWings.HoursToRefill(sim.Catalog, spec, hawk, stock) == 0, "nothing to wait for");
        // An older save's targets gain the classes (Logistics.AddWingStores, once).
        CampaignSim old = Sim();
        BaseStock oldTarget = old.State.TargetOf("sasebo");
        int had = oldTarget.AmmoOf("AirToAir");
        old.State.WingStores = false;
        oldTarget.Ammo["AirToAir"] = 0;
        Logistics.AddWingStores(old.State, old.Catalog);
        Logistics.AddWingStores(old.State, old.Catalog);
        Assert.True(oldTarget.AmmoOf("AirToAir") > 0 && oldTarget.AmmoOf("AirToAir") <= had && old.State.WingStores, $"migrated ({oldTarget.AmmoOf("AirToAir")} of {had})");
    }

    // (Red's carriers worked from ports that can't replace aircraft, and stayed hollow) An AI carrier short of
    // its wing needs port ("its air wing short"), sails for the nearest depot of its side from another port. ((Rework P2) Its refill
    // there is the game master's; a depot whose fuel is under a quarter of its target is starved: none to go to, no "wing short".)
    public static void AiCarriersGoToADepot()
    {
        CampaignSim sim = Sim(c =>
        {
            c.bases.First(b => b.id == "vladivostok").depot = true;
            c.bases.First(b => b.id == "shanghai").depot = false;
        });
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "usn_cv_kitty_hawk", Name = "Red carrier" };
        Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
        var carrier = new TaskForce { Id = sim.State.NextId(), Name = "Red carrier group", SideId = "red", Nation = "Soviet", PortId = "shanghai",
                                      Position = sim.State.Position(sim.State.Base("shanghai")), InPortSince = sim.State.Now.AddDays(-2) };
        carrier.Ships.Add(hull);
        carrier.SpeedKnots = Logistics.SpeedOf(carrier, sim.Catalog);
        sim.State.TaskForces.Add(carrier);
        ShipSpec spec = sim.Catalog.Ship(hull.UnitIni);
        CarrierWings.Lose(spec, hull, "usn_f-14a", 12);
        // ((P2/P3) Only where the game master refills it: red taken over.)
        sim.AI.Memory("red").TakenOver = true;
        Assert.True(DynamicCampaignMod.Core.AI.AiTask.NeedsPort(sim.State, sim.Catalog, carrier) == "its air wing short", "short of a third of its wing: wants a depot");
        var commander = new DynamicCampaignMod.Core.AI.Commander(sim.State, sim.Catalog, sim.Orders, sim.Invasions);
        var ai = new DynamicCampaignMod.Core.AI.SideAiState { SideId = "red" };
        var context = new DynamicCampaignMod.Core.AI.AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = ai };
        // Not again while a way there failed lately: it backs off (SideAiState.HomeFailed).
        ai.HomeFailed[carrier.Id] = sim.State.Now;
        commander.Home(sim.AI.View("red"), ai, context);
        Assert.True(ai.TaskOf(carrier.Id) == null, "a way to the depot failed lately: not sent again yet");
        ai.HomeFailed.Clear();
        commander.Home(sim.AI.View("red"), ai, context);
        Assert.True(ai.TaskOf(carrier.Id) is DynamicCampaignMod.Core.AI.ReturnTask { PortId: "vladivostok" }, $"sent to Vladivostok ({ai.TaskOf(carrier.Id)?.Describe(sim.State)})");
        // ((Rework P2) Whatever its points: none, still sent.)
        sim.State.Points["red"] = 0;
        Assert.True(CarrierWings.CanRefillWing(sim.State, sim.Catalog, carrier), "no points needed");
        // (Rework P2) Vladivostok starved (its ship fuel under a quarter of its target): no depot to go to, nothing wanted.
        BaseStock target = Logistics.TargetFor(sim.State, "vladivostok");
        target.ShipFuelT = Math.Max(target.ShipFuelT, 1000);
        sim.State.StockOf("vladivostok").ShipFuelT = target.ShipFuelT * CarrierWings.StarvedFuelShare * 0.9;
        Assert.True(!CarrierWings.RefillsAt(sim.State, sim.State.Base("vladivostok"), "red") && !CarrierWings.CanRefillWing(sim.State, sim.Catalog, carrier)
                    && DynamicCampaignMod.Core.AI.AiTask.NeedsPort(sim.State, sim.Catalog, carrier) != "its air wing short", "a starved depot refills no wing");
        sim.State.StockOf("vladivostok").ShipFuelT = target.ShipFuelT;
        Assert.True(CarrierWings.CanRefillWing(sim.State, sim.Catalog, carrier), "supplied again");
    }

    // The tiers' carriers priced at first (Forrestal 450, America and Kitty Hawk 500, Enterprise 600, Nimitz 650; red's
    // Kiev 450 and Orel 650), then (carriers' prices doubled; the America
    // and Enterprise classes swapped: tier and price) Forrestal 900 (tier 2), Kitty Hawk 1,000 and Enterprise 1,000 (tier 3),
    // America 1,200 (tier 4), Nimitz 1,300 (tier 5); red's Kiev 900, Orel 1,300, Moskva 500, in the real campaign; and the air
    // wing lines cut down to what is left (a type with none left goes).
    public static void CarriersArePricedByTier()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        // (0.23.1: the ladder rescaled, in campaign.json "values", priced from the game's values, carriers keeping their tiers.)
        double Cost(string unit) => real.values[unit];
        int Tier(string unit) => real.catalogue.First(e => e.unit == unit).tier;
        Assert.True(Cost("usn_cv_forrestal_75") == 1250 && Cost("usn_cv_america_79") == 1500 && Cost("usn_cv_kitty_hawk") == 1400
                    && Cost("usn_cvn_enterprise") == 1400 && Cost("usn_cvn_nimitz") == 1600, "blue's carriers by tier");
        Assert.True(Tier("usn_cv_forrestal_75") == 2 && Tier("usn_cv_kitty_hawk") == 3 && Tier("usn_cvn_enterprise") == 3 && Tier("usn_cv_america_79") == 4
                    && Tier("usn_cvn_nimitz") == 5, "the America and the Enterprise switched");
        Assert.True(Cost("wp_takr_kiev") == 750 && Cost("wp_cv_orel") == 1300 && Cost("wp_pkr_moskva") == 300, "red's");
        Dictionary<string, string> cut = AirWings.Reduce(WingCatalog.Lines, new Dictionary<string, int> { ["usn_f-14a"] = 15, ["usn_a-7e"] = 0 });
        Assert.True(cut.Count == 1 && cut["usn_f-14a"] == "Squadron1,12|Squadron2,3", string.Join(", ", cut.Select(c => $"{c.Key}={c.Value}")));
    }

    // A played battle's wing (BattleSession: the wing's aircraft found destroyed, what its magazine gave) is kept as auto-resolve's
    // is, through the battle's exit; the carrier writes what it has into its next mission (CarrierWings.Lines, DeckKeys).
    public static void PlayedBattlesKeepTheWing()
    {
        CampaignSim sim = Sim();
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        BattlePlan plan = Battle(sim, 2);
        string tag = plan.Units.First(u => u.Hull == hawk).Tag;
        // Far apart, after two hours: nothing settled.
        var alive = plan.Units.Where(u => u.SideId == "blue").ToDictionary(u => u.Tag, u => u.Position);
        var lost = new List<(string, string, string)> { ("blue", tag, "usn_a-7e"), ("blue", tag, "usn_a-7e"), ("blue", tag, "usn_f-14a") };
        var used = new Dictionary<string, WingDraw> { [tag] = new WingDraw { Points = 1200, Stores = { ["Harpoon"] = 6 } } };
        BattleExit.Result result = BattleExit.Leave(sim, plan, new BattleExit.Readback { Hours = 2, Alive = alive, WingLost = lost, WingUsed = used });
        Assert.True(result.Settled == null && CarrierWings.Missing(spec, hawk) == 3 && CarrierWings.StoreOf(spec, hawk, "Harpoon") == WingCatalog.DeckHarpoons - 6
                    && Math.Abs(CarrierWings.PointsOf(spec, hawk) - (WingCatalog.DeckPoints - 1200)) < 1e-6, "kept");
        Assert.True(sim.State.Reports.Last().Player.Lost.Count(l => l.Contains("(air wing)")) == 3, "and scored");
        Dictionary<string, string> lines = CarrierWings.Lines(spec, hawk);
        Assert.True(lines["usn_a-7e"] == "Squadron3,8" && lines["usn_f-14a"] == "Squadron1,12|Squadron2,11", "its next mission's wing: what it has");
        List<(string Key, string Value)> deck = CarrierWings.DeckKeys(spec, hawk);
        Assert.True(deck.Any(k => k.Key == "FlightDeck_AmmoCapacity" && k.Value == $"{WingCatalog.DeckPoints - 1200:0}/{WingCatalog.DeckPoints:0}")
                    && deck.Any(k => k.Value == $"Harpoon,{WingCatalog.DeckHarpoons - 6}/{WingCatalog.DeckHarpoons}"), string.Join(", ", deck));
        // The rest of a battle left early flies what the part played left it: every F-14 lost there, none aloft after.
        CampaignSim other = Sim();
        BattlePlan rest = Battle(other, 8);
        string carrier = rest.Units.First(u => u.Hull == KittyHawk(other)).Tag;
        var fighters = Enumerable.Range(0, 24).Select(_ => ("blue", carrier, "usn_f-14a")).ToList();
        Assert.True(Enumerable.Range(0, 20).All(seed => !AutoResolve.Resolve(rest, other.Catalog, seed, wingLost: fighters).AirWingLost.Any(l => l.UnitIni == "usn_f-14a")),
            "no F-14 left to lose");
    }

    // A carrier's wing and a replenishment ship's load are saved and loaded with the campaign; a hull without (an older save's)
    // has its whole wing.
    public static void WingsAndLoadsAreSaved()
    {
        CampaignSim sim = Sim();
        Hull hawk = KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        CarrierWings.Lose(spec, hawk, "usn_f-14a", 7);
        CarrierWings.Draw(spec, hawk, new WingDraw { Points = 500, Stores = { ["Harpoon"] = 2 } });
        Hull other = sim.State.TaskForces.First(t => t.Name == "DESRON 15").Ships[0];
        other.Cargo = new BaseStock { ShipFuelT = 1234 };
        other.Cargo.Add("AntiShip", 7);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Wings" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Hull back = loaded.TaskForces.SelectMany(t => t.Ships).First(s => s.Id == hawk.Id);
        Assert.True(CarrierWings.Missing(spec, back) == 7 && CarrierWings.StoreOf(spec, back, "Harpoon") == WingCatalog.DeckHarpoons - 2
                    && Math.Abs(CarrierWings.PointsOf(spec, back) - (WingCatalog.DeckPoints - 500)) < 1e-6, "its wing");
        Hull cargo = loaded.TaskForces.SelectMany(t => t.Ships).First(s => s.Id == other.Id);
        Assert.True(cargo.Cargo != null && Math.Abs(cargo.Cargo.ShipFuelT - 1234) < 1e-6 && cargo.Cargo.AmmoOf("AntiShip") == 7, "a load");
        Hull older = new Hull { UnitIni = hawk.UnitIni, Name = hawk.Name, Variant = hawk.Variant };
        Assert.True(CarrierWings.Missing(spec, older) == 0 && CarrierWings.MagazineFull(spec, older), "an older save's carrier: whole");
    }

    // A carrier of ours sunk is an alert of its own, its air wing gone with it (0.22; before, only the battle
    // report said so); an escort sunk is not.
    public static void CarrierLostIsAnAlert()
    {
        CampaignSim sim = Sim();
        Hull hawk = KittyHawk(sim);
        BattlePlan plan = Battle(sim, 2);
        BattleUnit escort = plan.Units.FirstOrDefault(u => u.SideId == "blue" && u.Hull != null && u.Hull != hawk && !CarrierWings.Tracked(sim.Catalog.Ship(u.UnitIni), u.Hull));
        if (escort != null)
        {
            sim.Battles.Apply(plan, new HashSet<string> { escort.Tag }, 1, autoResolved: true);
            Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("air wing is gone")), "an escort: no such alert");
            plan = Battle(sim, 2);
        }
        string tag = plan.Units.First(u => u.Hull == hawk).Tag;
        sim.Battles.Apply(plan, new HashSet<string> { tag }, 1, autoResolved: true);
        SideMessage told = sim.State.Messages.LastOrDefault(m => m.Text.Contains($"lost {hawk.Name}: her air wing is gone with her"));
        Assert.True(told != null && told.Level == MessageLevel.Alert && told.SideId == "blue", "the carrier: an alert");
    }
}
