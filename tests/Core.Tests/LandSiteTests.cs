using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G7, stage B) The eleven land sites on the real East Asia 1985 under the new rules: each kind's effect through its real reader;
// a real strike through BaseStrikes by aircraft and by salvo; a light strike and one with nothing through; placement on enemy land and inside SAM reach; what would do nothing not
// offered; one open at most; the third offer rule; the order ending and flights turning home; ground taken; Career; the save; the sentences.
internal static class LandSiteTests
{
    private const string Blue = "blue", Red = "red";
    private static readonly string[] Everywhere = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" };

    private static LoadoutSpec[] Loads(string unitIni) => unitIni.Contains("b-52") || unitIni.Contains("tu-16")
        ? new[]
        {
            new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["tlam"] = 12 }, FuelKg = 20000 },
        }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

    private static CampaignSim New(bool sams = false, Action<CampaignDefinition> edit = null)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.warPlan = new List<WarPlanEntry>();
        if (!sams)
            definition.ground.airDefence.Clear();
        edit?.Invoke(definition);
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
        return sim;
    }

    private static void InWar(Action<CampaignSim> test, bool sams = false, Action<CampaignDefinition> edit = null, bool loads = true)
    {
        FixedCatalog.ExtraLoadouts = loads ? Loads : (Func<string, LoadoutSpec[]>)null;
        try
        {
            test(New(sams, edit));
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    private static AdmiraltyOrder Offered(CampaignSim sim, LandTargetKind kind, Func<LandSitePlace, bool> pick = null)
    {
        LandSitePlace site = sim.Admiralty.SitesFor(Blue, kind).First(pick ?? (s => true));
        return sim.Admiralty.OfferSite(Blue, site, "chip", "why");
    }

    private static AdmiraltyOrder Underway(CampaignSim sim, LandTargetKind kind, Func<LandSitePlace, bool> pick = null)
    {
        AdmiraltyOrder order = Offered(sim, kind, pick);
        if (order.Status == OrderStatus.Offered)
            Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        Assert.True(order.Status == OrderStatus.Active, "(under way)");
        return order;
    }

    private static Squadron Wing(CampaignSim sim) => sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");

    // A B-52 over the site (`nm` off it) with so many bombs aboard, not yet sent.
    private static Flight Over(CampaignSim sim, AdmiraltyOrder order, int bombs, Squadron squadron = null, string weapon = "bomb", string loadout = "StrikeHeavy", double nm = 3)
    {
        squadron ??= Wing(sim);
        Airframe airframe = squadron.Airframes.FirstOrDefault(a => a.Status == AirframeStatus.Ready) ?? new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_b-52g", Status = AirframeStatus.Ready };
        if (!squadron.Airframes.Contains(airframe))
            squadron.Airframes.Add(airframe);
        airframe.Status = AirframeStatus.Airborne;
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Buff {sim.State.Flights.Count + 1}", SideId = squadron.SideId, Nation = "US", SquadronId = squadron.Id, UnitIni = airframe.UnitIni,
            LoadoutName = loadout, Position = GeoPoint.Offset(order.Area, 90, nm), SpeedKnots = 450, FuelNm = 9000, MaxFuelNm = 9000,
        };
        flight.Airframes.Add(airframe);
        flight.Weapons[weapon] = bombs;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Strike(CampaignSim sim, AdmiraltyOrder order, int bombs, Squadron squadron = null)
    {
        string refused = sim.Missions.StrikeSite(Over(sim, order, bombs, squadron), order.Id);
        Assert.True(refused == null, refused);
    }

    private static TaskForce Shooter(CampaignSim sim, AdmiraltyOrder order, int each, TaskForce group = null, double nm = 300)
    {
        group ??= sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
        group.PortId = null;
        group.DestinationPortId = null;
        group.Position = GeoPoint.Offset(order.Area, 180, nm);
        group.Route.Clear();
        foreach (Hull ship in group.Ships)
            ship.Ammo["tlam"] = each;
        return group;
    }

    private static void Fire(CampaignSim sim, TaskForce group, AdmiraltyOrder order, int count)
    {
        string refused = sim.Missions.StrikeSite(group, order.Id, count);
        Assert.True(refused == null, refused);
    }

    private static void Land(CampaignSim sim)
    {
        foreach (Salvo salvo in sim.State.Salvos.ToList())
            sim.Strikes.Arrive(salvo);
    }

    private static string Text(Briefing paper) => string.Join(" ", paper.Sections.SelectMany(s => s.Lines));

    // --- Each kind's effect, through its real reader ---------------------------------------------------------------------------------------

    // A headquarters: every division of that corps at 60 % of what it had, the others untouched; the line quotes what was measured then, never the live state, for 24 h.
    public static void AHeadquartersCostsItsCorps40Percent()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.CorpsHeadquarters);
            List<DivisionState> corps = sim.State.Fronts.Divisions.Where(d => sim.Corps.CorpsIdOf(d) == order.SiteCorpsId).ToList();
            List<DivisionState> others = sim.State.Fronts.Divisions.Where(d => sim.Corps.CorpsIdOf(d) != order.SiteCorpsId).ToList();
            Assert.True(corps.Count > 0 && others.Count > 0, "(a corps and the rest)");
            Dictionary<string, double> before = sim.State.Fronts.Divisions.ToDictionary(d => d.Id, d => d.Organisation);
            Strike(sim, order, 12);
            Assert.True(order.Status == OrderStatus.Completed, $"done ({order.Status})");
            Assert.True(corps.All(d => Math.Abs(d.Organisation - before[d.Id] * LandSites.OrganisationLeft) < 1e-6), "the corps at 60 %");
            Assert.True(others.All(d => d.Organisation == before[d.Id]), "the others untouched");
            double percent = 100 * corps.Sum(d => d.Organisation * LandBattle.Size(d)) / corps.Sum(d => sim.Fronts.Battle.FullOrganisation(d) * LandBattle.Size(d));
            string line = sim.State.LandSiteEffects.Single().Line, shortName = LandSites.CorpsWords(sim.Corps.Definition(order.SiteCorpsId)).Short;
            Assert.True(line == $"{order.SiteName} hit: the {shortName} at {percent:0} % organisation.", line);
            Assert.True(LandSites.FrontLines(sim.State, order.SiteFrontId, Blue).Single() == line && LandSites.RunningText(sim.State, Blue) == "1 strike effect running", LandSites.RunningText(sim.State, Blue));
            corps.ForEach(d => d.Organisation = 5);
            Assert.True(LandSites.FrontLines(sim.State, order.SiteFrontId, Blue).Single() == line, "it never reads the live state");
            sim.State.Now = sim.State.Now.AddHours(LandSites.HeadquartersLineHours + 1);
            Assert.True(LandSites.FrontLines(sim.State, order.SiteFrontId, Blue).Count == 0 && LandSites.RunningText(sim.State, Blue) == null, "the line goes after 24 h");
            LandSites.Tidy(sim.State);
            Assert.True(sim.State.LandSiteEffects.Count == 0, "tidied");
        });
    }

    // A radar: that place's air sight 200 down to 50, both bases of a port and field; surface unchanged; no other base; 48 h.
    public static void ARadarCutsTheAirSightNotTheSurface()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.EarlyWarningRadar, s => sim.State.Definition.ColocatedAirfield(sim.State.Base(s.BaseId)) != null);
            BaseDefinition port = sim.State.Base(order.SiteBaseId), field = sim.State.Definition.ColocatedAirfield(port);
            SensorProfile Sight(BaseDefinition b) => sim.Detection.SensorsOf(Red).First(s => GeoPoint.DistanceNm(s.Position, sim.State.Position(b)) < 0.01).Sensors;
            BaseDefinition other = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == Red && LandSites.PlaceKey(sim.State, b) != LandSites.PlaceKey(sim.State, port) && GeoPoint.DistanceNm(sim.State.Position(b), sim.State.Position(port)) > 300);
            Assert.True(Sight(port).AirNm == 200 && Sight(port).SurfaceNm == 100, "(as it was)");
            Strike(sim, order, 12);
            Assert.True(Sight(port).AirNm == 50 && Sight(field).AirNm == 50, $"down to 50: {Sight(port).AirNm}, {Sight(field).AirNm}");
            Assert.True(Sight(port).SurfaceNm == 100, "surface unchanged");
            Assert.True(Sight(other).AirNm == 200, "no other base");
            Assert.True(LandSites.AirSightOut(sim.State, port) && LandSites.AirSightOut(sim.State, field), "a battle's land units read it too");
            sim.State.Now = sim.State.Now.AddHours(LandSites.RadarHours + 1);
            Assert.True(Sight(port).AirNm == 200, "48 h, then back");
        });
    }

    // The land units of a battle at that place stand with their air sight down too (an auto-resolved battle's sensors read it), and those of a place not struck don't.
    public static void ABattleAtThatPlaceReadsTheRadarOut()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.EarlyWarningRadar, s => sim.Invasions.DefendersOf(sim.State.Base(s.BaseId)).Count > 0);
            BaseDefinition b = sim.State.Base(order.SiteBaseId);
            Strike(sim, order, 12);
            BattlePlan plan = sim.Battles.Plan(new Engagement { Id = sim.State.NextId(), Point = sim.State.Position(b), At = sim.State.Now, PlayerSideId = Blue, EnemySideId = Red }, new Deployment());
            List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && sim.Invasions.Place(b).Any(x => x.id == u.BaseId)).ToList();
            Assert.True(land.Count > 0 && land.All(u => u.RadarOut), $"{land.Count} land units, {land.Count(u => u.RadarOut)} with it out");
            sim.Battles.Abandon(plan);
        });
    }

    // Training: on that front the enemy's replacements come at half the rate; the player's there and the enemy's elsewhere don't change.
    public static void ATrainingFacilityHalvesThatFrontsEnemyReplacements()
    {
        Dictionary<string, double> Run(bool hit, out string front)
        {
            CampaignSim sim = New();
            AdmiraltyOrder order = Underway(sim, LandTargetKind.TrainingFacility);
            front = order.SiteFrontId;
            if (hit)
                Strike(sim, order, 12);
            foreach (DivisionState d in sim.State.Fronts.Divisions)
                d.Strength = 50;
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            return sim.State.Fronts.Divisions.ToDictionary(d => d.Id, d => d.Strength);
        }
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignSim look = New();
            Dictionary<string, double> plain = Run(false, out _), struck = Run(true, out string frontId);
            List<DivisionState> all = look.State.Fronts.Divisions;
            bool There(DivisionState d) => look.Fronts.FrontOf(look.Fronts.Map.Cell(d.CellId)) == frontId;
            List<DivisionState> hit = all.Where(d => d.SideId == Red && There(d) && plain.ContainsKey(d.Id) && struck.ContainsKey(d.Id)).ToList();
            Assert.True(hit.Any(d => plain[d.Id] > 50 && Math.Abs((plain[d.Id] - 50) - 2 * (struck[d.Id] - 50)) < 1e-6), $"half the rate: {string.Join(", ", hit.Take(5).Select(d => $"{plain[d.Id]:0.000}/{struck[d.Id]:0.000}"))}");
            Assert.True(all.Where(d => d.SideId == Blue && plain.ContainsKey(d.Id) && struck.ContainsKey(d.Id)).All(d => plain[d.Id] == struck[d.Id]), "the player's unchanged");
            Assert.True(all.Where(d => d.SideId == Red && !There(d) && plain.ContainsKey(d.Id) && struck.ContainsKey(d.Id)).All(d => plain[d.Id] == struck[d.Id]), "the enemy's on other fronts unchanged");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Training: the Fronts window's line, and its end after 7 days.
    public static void ATrainingFacilitysLineShowsUntilItEnds()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.TrainingFacility);
            Strike(sim, order, 12);
            DateTime until = sim.State.Now.AddDays(7);
            Assert.True(LandSites.FrontLines(sim.State, order.SiteFrontId, Blue).Single() == $"{order.SiteName} hit: land replacements here halved until {TimeText.Day(until)}.", LandSites.FrontLines(sim.State, order.SiteFrontId, Blue).Single());
            Assert.True(LandSites.ReplacementsFactor(sim.State, order.SiteFrontId, Red) == 2 && LandSites.ReplacementsFactor(sim.State, order.SiteFrontId, Blue) == 1, "enemy side only");
            sim.State.Now = until.AddMinutes(1);
            Assert.True(LandSites.ReplacementsFactor(sim.State, order.SiteFrontId, Red) == 1 && LandSites.FrontLines(sim.State, order.SiteFrontId, Blue).Count == 0, "over after 7 days");
        });
    }

    // A factory: nothing but the order's reward, and it says so.
    public static void AFactoryPaysAndDoesNothingElse()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory);
            int points = sim.State.PointsOf(Blue), renown = sim.State.RenownOf(Blue);
            double will = WarWill.Of(sim.State, Red);
            Strike(sim, order, 12);
            Assert.True(order.Status == OrderStatus.Completed && sim.State.PointsOf(Blue) >= points + 100 && sim.State.RenownOf(Blue) >= renown + 80, "the raid's pay");
            Assert.True(sim.State.LandSiteEffects.Count == 0 && Math.Abs(WarWill.Of(sim.State, Red) - will) < 1e-6, "nothing else");
            Assert.True(order.SiteEffect.Contains("does nothing more") && sim.State.Reports.Last().Strike == "The order's reward is paid; a factory has no other effect.", sim.State.Reports.Last().Strike);
            Assert.True(sim.State.Outcomes.Last().Why == "The order's reward is paid; a factory has no other effect.", sim.State.Outcomes.Last().Why);
        });
    }

    // The coastal batteries of a battle at this base's place, as Battles lays them out.
    private static List<BattleUnit> BatteriesIn(CampaignSim sim, BaseDefinition b)
    {
        BattlePlan plan = sim.Battles.Plan(new Engagement { Id = sim.State.NextId(), Point = sim.State.Position(b), At = sim.State.Now, PlayerSideId = Blue, EnemySideId = Red }, new Deployment());
        List<BattleUnit> units = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && sim.Invasions.Place(b).Any(x => x.id == u.BaseId) && Invasions.LandRating(u.UnitIni).Asuw > 0).ToList();
        sim.Battles.Abandon(plan);
        return units;
    }

    // Coastal missiles: silent 48 h at both bases of the place, in a battle there (no reach at ships, nothing to fire); silent, not gone: they still stand, and count for a capture.
    public static void ACoastalMissileSiteSilencesItsBatteries()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.CoastalMissileSite, s => sim.State.Definition.ColocatedAirfield(sim.State.Base(s.BaseId)) != null);
            BaseDefinition b = sim.State.Base(order.SiteBaseId), field = sim.State.Definition.ColocatedAirfield(b);
            int batteries = sim.Invasions.BatteriesOf(b).Count, defenders = sim.Invasions.DefendersOf(b).Count, left = sim.Invasions.LandUnitsLeft(b), assault = sim.Invasions.AssaultDefenders(b).Count;
            Assert.True(batteries > 0 && BatteriesIn(sim, b).Count > 0 && BatteriesIn(sim, b).All(u => !u.LandDry && Invasions.LandReachNm(u).AsuwNm > 0), "(batteries there, firing)");
            Strike(sim, order, 12);
            Assert.True(LandSites.BatteriesSilent(sim.State, b) && LandSites.BatteriesSilent(sim.State, field), "both bases of the place");
            List<BattleUnit> silent = BatteriesIn(sim, b);
            Assert.True(silent.Count > 0 && silent.All(u => u.LandDry && Invasions.LandReachNm(u).AsuwNm == 0), $"silent in a battle there: {silent.Count}");
            Assert.True(sim.Invasions.BatteriesOf(b).Count == batteries && sim.Invasions.DefendersOf(b).Count == defenders, "not gone");
            Assert.True(sim.Invasions.LandUnitsLeft(b) == left && sim.Invasions.AssaultDefenders(b).Count == assault, "they still count for a capture (0.22: \"destroy all land units\")");
            sim.State.Now = sim.State.Now.AddHours(LandSites.BatteryHours + 1);
            Assert.True(BatteriesIn(sim, b).All(u => !u.LandDry && Invasions.LandReachNm(u).AsuwNm > 0), "48 h, then firing again");
        });
    }

    // A silent battery, gun or missile, fires nothing at ships in an auto-resolved battle; the same battery not silent does.
    public static void ASilentBatteryFiresNothingWhenAutoResolved()
    {
        FixedCatalog catalog = new FixedCatalog();
        int Fires(string unit, bool silent)
        {
            var battery = new BattleUnit { Tag = "battery", SideId = Red, UnitIni = unit, Kind = BattleUnitKind.Land, BaseId = "fuzhou", LandDry = silent };
            var plan = new BattlePlan { Engagement = new Engagement { Id = 9702, PlayerSideId = Blue, EnemySideId = Red } };
            plan.Units.Add(battery);
            for (int i = 0; i < 4; i++)
            {
                var hull = new Hull { Id = 9800 + i, UnitIni = "wp_bpk_kara", Name = $"Kara {i}" };
                Logistics.Fill(hull, catalog.Ship(hull.UnitIni));
                plan.Units.Add(new BattleUnit { Tag = $"ship{i}", SideId = Blue, UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, Hull = hull });
            }
            return Enumerable.Range(0, 6).Sum(seed => AutoResolve.Resolve(plan, catalog, seed, firstBand: WeaponExchange.Band(12), launch: false).Fired.TryGetValue("battery", out Dictionary<string, int> fired) ? fired.Values.Sum() : 0);
        }
        foreach (string unit in new[] { "pla_hy-2_launcher", "usa_spa_m110a1" })
        {
            Assert.True(Fires(unit, silent: false) > 0, $"(not silent, {unit} fires)");
            Assert.True(Fires(unit, silent: true) == 0, $"silent, {unit} fires nothing");
        }
    }

    // A fuel farm and an ammunition store: 30 % of what the place holds gone at once, what isn't bombs or missiles left alone.
    public static void AFuelFarmBurnsAndAnAmmunitionStoreBlowsUp()
    {
        InWar(sim =>
        {
            AdmiraltyOrder fuel = Underway(sim, LandTargetKind.FuelFarm);
            BaseStock stock = sim.State.StockOf(fuel.SiteBaseId);
            stock.ShipFuelT = 1000;
            stock.JetFuelT = 500;
            Strike(sim, fuel, 12);
            Assert.True(Math.Abs(stock.ShipFuelT - 700) < 1e-6 && Math.Abs(stock.JetFuelT - 350) < 1e-6, $"30 % burnt: {stock.ShipFuelT}, {stock.JetFuelT}");

            sim.State.Now = sim.State.Now.AddHours(30);
            AdmiraltyOrder ammo = Underway(sim, LandTargetKind.AmmunitionStore);
            BaseStock store = sim.State.StockOf(ammo.SiteBaseId);
            store.Clear();
            store.Add("Bomb", 100);
            store.Add("AntiShip", 10);
            store.Add("LightShell", 100);
            store.Add("Torpedo", 20);
            store.ShipFuelT = 100;
            Strike(sim, ammo, 12);
            Assert.True(store.AmmoOf("Bomb") == 70 && store.AmmoOf("AntiShip") == 7, $"30 % destroyed: {store.AmmoOf("Bomb")}, {store.AmmoOf("AntiShip")}");
            Assert.True(store.AmmoOf("LightShell") == 100 && store.AmmoOf("Torpedo") == 20 && store.ShipFuelT == 100, "shells, torpedoes and fuel left");
        });
    }

    // A dry dock: repairs there stop for 4 days and the time to repair says so; another port's go on; then they resume.
    public static void ADryDockStopsRepairsThenTheyResume()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.DryDock);
            List<TaskForce> groups = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0).Take(2).ToList();
            TaskForce Damaged(TaskForce group, string portId)
            {
                group.PortId = portId;
                group.DestinationPortId = null;
                group.Route.Clear();
                group.InPortSince = sim.State.Now.AddDays(-2);
                group.Ships[0].Damage = 0.6;
                return group;
            }
            BaseDefinition other = sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Red && LandSites.PlaceKey(sim.State, b) != LandSites.PlaceKey(sim.State, sim.State.Base(order.SiteBaseId)));
            TaskForce here = Damaged(groups[0], order.SiteBaseId), there = Damaged(groups[1], other.id);
            double before = sim.Logistics.HoursToRepair(here);
            Strike(sim, order, 12);
            Assert.True(Math.Abs(sim.Logistics.HoursToRepair(here) - before - LandSites.DryDockDays * 24) < 1, $"the wait said: {sim.Logistics.HoursToRepair(here)} after {before}");
            sim.State.Now = sim.State.Now.AddHours(24);
            sim.Logistics.Update();
            Assert.True(here.Ships[0].Damage == 0.6, $"no repair: {here.Ships[0].Damage}");
            Assert.True(there.Ships[0].Damage < 0.6, "another port's go on");
            sim.State.Now = sim.State.Now.AddHours(LandSites.DryDockDays * 24);
            sim.Logistics.Update();
            Assert.True(here.Ships[0].Damage < 0.6, "resumed after 4 days");
        });
    }

    // A refinery: the nearest enemy depot's output -25 % for 4 days, the lanes showing it, through the same cut as a strike on the depot; then whole.
    public static void ARefineryCutsTheNearestDepotFor4Days()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.OilRefinery);
            string depot = order.SiteDepotId;
            GeoPoint at = order.Area;
            Assert.True(sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red && sim.State.IsDepot(b)).OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), at)).First().id == depot, "the nearest");
            Assert.True(order.SiteEffect.Contains(sim.State.Base(depot).name), order.SiteEffect);
            sim.Lanes.Update();
            Strike(sim, order, 12);
            Assert.True(Math.Abs(DepotStrikes.CutOf(sim.State, depot) - 0.25) < 1e-9, $"-25 %: {DepotStrikes.CutOf(sim.State, depot)}");
            Assert.True(sim.Flow.FlowOf(Red).Rows.Where(r => r.From.id == depot).All(r => Math.Abs(r.OutputCut - 0.25) < 1e-9), "the lanes show the lower flow");
            sim.State.Now = sim.State.Now.AddHours(LandSites.RefineryDays * 24 - 1);
            Assert.True(DepotStrikes.CutOf(sim.State, depot) > 0, "still at 95 h");
            sim.State.Now = sim.State.Now.AddHours(2);
            Assert.True(DepotStrikes.CutOf(sim.State, depot) == 0 && DepotStrikes.RepairedAt(sim.State, depot) == null, "whole after 4 days");
        });
    }

    // A ministry: the enemy's war will -3, told, and shown in the report; no other kind's.
    public static void AMinistryTakesThreeOffTheEnemysWarWill()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Ministry);
            double will = WarWill.Of(sim.State, Red), ours = WarWill.Of(sim.State, Blue);
            Strike(sim, order, 12);
            Assert.True(Math.Abs(WarWill.Of(sim.State, Red) - will + 3) < 1e-6 && Math.Abs(WarWill.Of(sim.State, Blue) - ours) < 1e-6, $"-3: {WarWill.Of(sim.State, Red) - will}");
            Assert.True(sim.State.Reports.Last().StrikeWarWill == -3, $"{sim.State.Reports.Last().StrikeWarWill}");
            sim.State.Now = sim.State.Now.AddHours(30);
            AdmiraltyOrder factory = Underway(sim, LandTargetKind.Factory);
            Strike(sim, factory, 12);
            Assert.True(sim.State.Reports.Last().StrikeWarWill == 0, "only the ministry");
        });
    }

    // A submarine radio: no enemy submarine takes a new order for 48 h, the order one holds stands; then orders come again.
    public static void ASubmarineRadioStopsNewOrders()
    {
        InWar(sim =>
        {
            var plain = New();
            SideAiState control = plain.AI.Memory(Red);
            List<TaskForce> Boats(CampaignSim s) => s.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(h => s.Catalog.IsSubmarine(h.UnitIni))).ToList();
            control.Tasks.RemoveAll(t => Boats(plain).Any(b => b.Id == t.MoverId));
            control.NextPlan = plain.State.Now;
            plain.AI.Update();
            Assert.True(Boats(plain).Any(b => control.TaskOf(b.Id) != null), "(without the hit its submarines are given orders)");

            AdmiraltyOrder order = Underway(sim, LandTargetKind.SubmarineRadio);
            Strike(sim, order, 12);
            Assert.True(LandSites.SubmarinesDeaf(sim.State, Red) && !LandSites.SubmarinesDeaf(sim.State, Blue), "(the enemy's)");
            SideAiState ai = sim.AI.Memory(Red);
            TaskForce holding = Boats(sim).First();
            ai.Tasks.RemoveAll(t => Boats(sim).Any(b => b.Id == t.MoverId));
            var station = new StationTask { Id = sim.State.NextId(), MoverId = holding.Id, Since = sim.State.Now, Point = holding.Position };
            ai.Tasks.Add(station);
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            Assert.True(ai.TaskOf(holding.Id) == station, $"the order it holds stands: {ai.TaskOf(holding.Id)?.GetType().Name} ({holding.Name}, at sea {holding.AtSea}, port {holding.PortId})");
            Assert.True(Boats(sim).Where(b => b != holding).All(b => ai.TaskOf(b.Id) == null), $"no new order: {string.Join(", ", Boats(sim).Where(b => ai.TaskOf(b.Id) != null).Select(b => b.Name))}");
            sim.State.Now = sim.State.Now.AddHours(LandSites.RadioHours + 1);
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            Assert.True(Boats(sim).Where(b => b != holding).Any(b => ai.TaskOf(b.Id) != null), "48 h, then orders again");
        });
    }

    // --- The strike path ----------------------------------------------------------------------------------------------------------------------

    // Aircraft: a real strike through BaseStrikes finishes it at once: the order done, its pay, a report as a base strike's with the did sentence as its notice, and no war will.
    public static void AnAircraftStrikeFinishesASite()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.FuelFarm);
            Assert.True(order.Title == $"Strike {order.SiteName}" && order.BaseId == null && order.RewardPoints == 100 && order.RewardRenown == 80 && order.PenaltyRenown == 15 && order.DurationHours == 120 && order.AreaNm == LandSites.AreaNm,
                        $"{order.Title}: {order.RewardPoints}/{order.RewardRenown}/{order.PenaltyRenown}, {order.DurationHours} h");
            Assert.True(sim.Admiralty.ProgressOf(order) == "No strike of 200 yet", sim.Admiralty.ProgressOf(order));
            int reports = sim.State.Reports.Count;
            double will = WarWill.Of(sim.State, Blue);
            Flight flight = Over(sim, order, 12);
            Assert.True(sim.Missions.StrikeSite(flight, order.Id) == null && order.Status == OrderStatus.Completed, $"{order.Status}");
            Assert.True(flight.Returning && flight.Weapons["bomb"] == 0, "its bombs spent, home");
            BattleReport report = sim.State.Reports.Last();
            Assert.True(sim.State.Reports.Count == reports + 1 && report.IsStrike && report.SiteStrike && report.StrikeOn == order.SiteName && report.Where == $"{order.SiteName} (air strike)" && report.Striker == Blue, report.Where);
            Assert.True(report.Strike == $"{char.ToUpperInvariant(order.SiteDid[0])}{order.SiteDid.Substring(1)}.", report.Strike);
            Assert.True(report.StrikeFoot.Contains("336 warhead weight on target") && report.StrikeFoot.EndsWith("all home"), report.StrikeFoot);
            Assert.True(sim.State.Outcomes.Last().Why == report.Strike, sim.State.Outcomes.Last().Why);
            Assert.True(OutcomePaperLine(sim).StartsWith("Carried out. ") && OutcomePaperLine(sim) == LandSites.ResultLine(order), OutcomePaperLine(sim));
            Assert.True(Math.Abs(WarWill.Of(sim.State, Blue) - will) < 1e-6, "no war will");
            Assert.True(sim.State.Messages.Any(m => m.SideId == Blue && m.Text.Contains($"Air strike on {order.SiteName}")), "told");
        });
    }

    private static string OutcomePaperLine(CampaignSim sim)
    {
        Briefing paper = OutcomePaper.Of(sim.State, sim.State.Outcomes.Last());
        return paper.Sections.First(s => s.Title == "RESULT").Lines.First();
    }

    // Ship missiles: four Tomahawks (256) in the air, then over it; the salvo on the map names the site; the report a missile strike's.
    public static void ASalvoFinishesASite()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.AmmunitionStore);
            TaskForce group = Shooter(sim, order, 4);
            Fire(sim, group, order, 4);
            Salvo salvo = sim.State.Salvos.Single();
            Assert.True(salvo.SiteOrderId == order.Id && salvo.BaseId == null && order.Status == OrderStatus.Active, "(flying)");
            Assert.True(SalvoView.Of(sim.State, new FixedCatalog(), salvo)?.Label.Contains(order.SiteName) == true, "on the map, at the site");
            Land(sim);
            Assert.True(order.Status == OrderStatus.Completed && sim.State.Reports.Last().MissileStrike && sim.State.Reports.Last().StrikeFoot.Contains("256 warhead weight"), $"{order.Status}");
        });
    }

    // Stand-off missiles from the air: released on the way, flying on as a salvo, resolved over it.
    public static void StandOffMissilesFromTheAirFinishASite()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory);
            Flight flight = Over(sim, order, 4, weapon: "tlam", loadout: "LandAttack", nm: 200);
            sim.Strikes.ReleaseAtSite(flight, order);
            Assert.True(flight.Returning && sim.State.Salvos.Single().SiteOrderId == order.Id && sim.State.Salvos.Single().FlightId == flight.Id, "launched, home");
            Land(sim);
            Assert.True(order.Status == OrderStatus.Completed, $"{order.Status}");
        });
    }

    // A strike of less than 200 does nothing to the site and says so; the progress line tells it; a second light one adds nothing.
    public static void ALightStrikeDoesNotFinishASite()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.EarlyWarningRadar);
            Strike(sim, order, 4);
            Assert.True(order.Status == OrderStatus.Active && order.StrikeLanded && order.StrikeWeight == 112 && sim.State.LandSiteEffects.Count == 0, $"{order.Status}, {order.StrikeWeight}");
            Assert.True(sim.Admiralty.ProgressOf(order) == "No strike of 200 yet; the last landed 112", sim.Admiralty.ProgressOf(order));
            Assert.True(sim.State.Reports.Last().Strike == $"Too light to count: 112 came down on {order.SiteName}, and it takes one strike of 200 or more.", sim.State.Reports.Last().Strike);
            Strike(sim, order, 4);
            Assert.True(order.Status == OrderStatus.Active, "they don't add up");
            Assert.True(AdmiraltyList.Fraction(order) == -1, "no bar");
        });
    }

    // Nothing through: weight 0 changes nothing; at the deadline the paper says no strike yet and it fails at a lane raid's price.
    public static void NothingThroughChangesNothing()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Ministry);
            sim.State.Renown[Blue] = 200;
            Flight flight = Over(sim, order, 0);
            sim.Strikes.StrikeSite(flight, order);
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded && order.Progress == 0 && sim.Admiralty.ProgressOf(order) == "No strike of 200 yet", sim.Admiralty.ProgressOf(order));
            Assert.True(sim.State.Reports.Last().Strike == $"Nothing got through to {order.SiteName}: it stands as it was.", sim.State.Reports.Last().Strike);
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Failed && sim.State.RenownOf(Blue) == 185 && sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.EndsWith("with no strike of 200 yet."), $"{order.Status}: {sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why}");
        });
    }

    // A salvo in the air at the deadline holds it until it lands, and counts; none, it fails.
    public static void ASalvoInTheAirHoldsASitesDeadline()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory);
            Fire(sim, Shooter(sim, order, 4), order, 4);
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active, $"held while it flies: {order.Status}");
            Land(sim);
            Assert.True(order.Status == OrderStatus.Completed, $"its landing counts: {order.Status}");
        });
    }

    // The bases' SAMs defend the site: those whose reach covers its point; with none in reach, those of the holder's nearest place that has any, and no other side's.
    public static void TheBasesSamsDefendASite()
    {
        InWar(sim =>
        {
            LandSitePlace site = sim.Admiralty.SitesFor(Blue, LandTargetKind.FuelFarm).First(s => sim.Invasions.DefendersOf(sim.State.Base(s.BaseId)).Any(Invasions.SamSite));
            BaseDefinition b = sim.State.Base(site.BaseId);
            int own = sim.Invasions.DefendersOf(b).Count(Invasions.SamSite);
            Assert.True(sim.Strikes.SamSitesOver(site.At, Red).Count >= own, $"{sim.Strikes.SamSitesOver(site.At, Red).Count} of {own}");
            Assert.True(sim.Strikes.SamSitesOver(site.At, Blue).Count == 0 || sim.Strikes.SamSitesOver(site.At, Blue).All(s => sim.State.OwnerOf(s.At.id) == Blue), "each side's own");
            GeoPoint far = sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) == Red).Select(x => GeoPoint.Offset(sim.State.Position(x), 0, 600)).First();
            string nearest = sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) == Red && sim.Invasions.DefendersOf(x).Any(Invasions.SamSite)).OrderBy(x => GeoPoint.DistanceNm(sim.State.Position(x), far)).First().id;
            var over = sim.Strikes.SamSitesOver(far, Red);
            Assert.True(over.Count > 0 && over.All(s => s.At.id == nearest || GeoPoint.DistanceNm(sim.State.Position(s.At), far) <= Invasions.LandReachNm(s.Unit).AawNm + 25), $"out of every reach: the nearest place's ({string.Join(",", over.Select(s => s.At.id))})");
        }, sams: true);
    }

    // A site at a key city, out of every SAM's reach: a real salvo there is fired at, by the SAMs of the nearest place.
    public static void ASalvoAtACitySiteMeetsSams()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Ministry, s => s.BaseId == null);
            Assert.True(order.SiteBaseId == null, "(at a key city)");
            Fire(sim, Shooter(sim, order, 4), order, 4);
            Land(sim);
            Assert.True(sim.State.Messages.Any(m => m.Text.Contains("SAM site") && m.Text.Contains("fired") && m.Text.Contains(order.SiteName)) && !sim.State.Messages.Any(m => m.Text.Contains("no SAM site defends it")), "SAM sites fired at it");
        }, sams: true);
    }

    // With no SAM of its holder's standing anywhere, nothing defends a site (and nothing defends his bases either).
    public static void NoSamAnywhereLeavesASiteUndefended()
    {
        InWar(sim =>
        {
            LandSitePlace site = sim.Admiralty.SitesFor(Blue, LandTargetKind.Factory).First();
            Assert.True(sim.Strikes.SamSitesOver(site.At, Red).Count == 0, "no SAM data: none");
        });
    }

    // On every campaign: the "free wins" are gone. Every candidate site of every kind, at a key city or beside a base, has at least one SAM over it (the holder has them
    // everywhere), so a salvo of four can be shot down below 200 there as at any base.
    public static void NoSiteStandsUndefendedWhileItsHolderHasSams()
    {
        foreach (string folder in Everywhere)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder, fixedCatalog: true);
            string player = sim.State.PlayerSideId;
            int cities = 0, bases = 0;
            foreach (LandTargetKind kind in LandSites.Kinds)
                foreach (LandSitePlace site in sim.Admiralty.SitesFor(player, kind))
                {
                    if (!sim.State.Definition.bases.Any(b => sim.State.OwnerOf(b.id) == site.Holder && sim.Invasions.DefendersOf(b).Any(Invasions.SamSite)))
                        continue;
                    List<(string Unit, BaseDefinition At)> over = sim.Strikes.SamSitesOver(site.At, site.Holder);
                    Assert.True(over.Count > 0, $"{folder}: {site.Name} ({kind}) has no SAM over it");
                    if (site.BaseId == null)
                        cities++;
                    else
                        bases++;
                }
            Console.WriteLine($"    {folder}: {cities} at key cities, {bases} beside bases, all defended");
            Assert.True(cities > 0 && bases > 0, $"{folder}: cities {cities}, bases {bases}");
        }
    }

    // --- Placement ------------------------------------------------------------------------------------------------------------------------

    // Every site of every kind stands on land the enemy holds, beside its base by a few to 15 nm, inside the reach of every SAM of the place that has one.
    public static void EverySiteStandsOnEnemyLandInsideItsSams()
    {
        InWar(sim =>
        {
            int beside = 0;
            foreach (LandTargetKind kind in LandSites.Kinds)
                foreach (LandSitePlace site in sim.Admiralty.SitesFor(Blue, kind))
                {
                    LandCell cell = sim.Fronts.Map.CellAt(site.At.Lat, site.At.Lon);
                    Assert.True(cell != null && sim.Fronts.OwnerOf(cell) == Red && site.Holder == Red, $"{site.Name} on enemy land: {(cell == null ? "no cell" : sim.Fronts.OwnerOf(cell))}");
                    if (site.BaseId == null)
                        continue;
                    beside++;
                    BaseDefinition b = sim.State.Base(site.BaseId);
                    double nm = GeoPoint.DistanceNm(sim.State.Position(b), site.At);
                    Assert.True(nm <= LandSites.BesideMostNm + 0.1, $"{site.Name}: {nm:0.0} nm from {b.name}");
                    List<double> reaches = sim.Invasions.DefendersOf(b).Where(Invasions.SamSite).Select(u => Invasions.LandReachNm(u).AawNm).ToList();
                    Assert.True(reaches.Count == 0 || reaches.All(r => r >= nm), $"{site.Name}: {nm:0.0} nm, SAMs reach {string.Join(",", reaches)}");
                }
            Assert.True(beside > 50, $"{beside} beside a base");
        }, sams: true);
    }

    // ("A port and the field beside it are one place") One site of a kind a place, and no two of a kind with one name, on every campaign.
    public static void OneSiteOfAKindAPlaceAndAName()
    {
        foreach (string folder in Everywhere)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder, fixedCatalog: true);
            foreach (LandTargetKind kind in LandSites.Kinds)
            {
                List<LandSitePlace> sites = sim.Admiralty.SitesFor(sim.State.PlayerSideId, kind);
                Assert.True(sites.Select(s => s.Name).Distinct().Count() == sites.Count, $"{folder} {kind}: {string.Join(", ", sites.GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key))}");
                if (kind != LandTargetKind.CorpsHeadquarters)
                {
                    List<string> places = sites.Where(s => s.BaseId != null).Select(s => LandSites.PlaceKey(sim.State, sim.State.Base(s.BaseId))).ToList();
                    Assert.True(places.Distinct().Count() == places.Count, $"{folder} {kind}: a place twice");
                }
            }
        }
    }

    // Each kind has somewhere to stand on the real campaign; none's name or sentence is empty.
    public static void EveryKindCanBePlaced()
    {
        InWar(sim =>
        {
            foreach (LandTargetKind kind in LandSites.Kinds)
            {
                List<LandSitePlace> sites = sim.Admiralty.SitesFor(Blue, kind);
                Assert.True(sites.Count > 0, $"{kind}: nowhere");
                Assert.True(sites.All(s => !string.IsNullOrWhiteSpace(s.Name) && !string.IsNullOrWhiteSpace(s.Type) && !string.IsNullOrWhiteSpace(s.By) && !string.IsNullOrWhiteSpace(s.Effect) && !string.IsNullOrWhiteSpace(s.Did)), $"{kind}: words");
            }
            LandSitePlace hq = sim.Admiralty.SitesFor(Blue, LandTargetKind.CorpsHeadquarters).First();
            Assert.True(hq.Name.EndsWith(" HQ") && hq.CorpsId != null && sim.Corps.Definition(hq.CorpsId).side == Red, hq.Name);
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.Ministry).All(s => sim.State.Definition.AllKeyCities().Any(c => s.By == $"at {c.name}" && c.Tier == KeyCityDefinition.Capital)), "top-tier cities");
        });
    }

    // A radar only beside a place with no other enemy place within its air sight; a port and the field beside it are one.
    public static void ARadarIsNeverPlacedWhereANeighbourCovers()
    {
        InWar(sim =>
        {
            CampaignState state = sim.State;
            List<LandSitePlace> radars = sim.Admiralty.SitesFor(Blue, LandTargetKind.EarlyWarningRadar);
            Assert.True(radars.Count > 0, "(some)");
            foreach (LandSitePlace radar in radars)
            {
                BaseDefinition b = state.Base(radar.BaseId);
                string key = LandSites.PlaceKey(state, b);
                Assert.True(!state.Definition.bases.Any(x => state.OwnerOf(x.id) == Red && LandSites.PlaceKey(state, x) != key && GeoPoint.DistanceNm(state.Position(x), state.Position(b)) <= 200), $"{radar.Name}: a neighbour");
            }
            Assert.True(radars.Any(r => state.Definition.ColocatedAirfield(state.Base(r.BaseId)) != null || state.Definition.ColocatedPort(state.Base(r.BaseId)) != null), "a port and its field count as one place");
            BaseDefinition covered = state.Definition.bases.First(b => state.OwnerOf(b.id) == Red && state.Definition.bases.Any(x => state.OwnerOf(x.id) == Red && LandSites.PlaceKey(state, x) != LandSites.PlaceKey(state, b) && GeoPoint.DistanceNm(state.Position(x), state.Position(b)) <= 150));
            Assert.True(radars.All(r => r.BaseId != covered.id), $"{covered.name} isn't offered");
        });
    }

    // The names as the map's capitals give them, in words.
    public static void CorpsNamesAreReadable()
    {
        (string, string) Of(string name) => LandSites.CorpsWords(new CorpsDefinition { name = name });
        Assert.True(Of("29th ARMY (PLA)") == ("PLA 29th Army", "29th Army"), $"{Of("29th ARMY (PLA)")}");
        Assert.True(Of("8th GUARDS ARMY") == ("8th Guards Army", "8th Guards Army"), $"{Of("8th GUARDS ARMY")}");
        Assert.True(Of("III CORPS (TU)") == ("Turkish III Corps", "III Corps"), $"{Of("III CORPS (TU)")}");
        Assert.True(Of("ROK VII CORPS") == ("ROK VII Corps", "ROK VII Corps"), $"{Of("ROK VII CORPS")}");
        Assert.True(Of("FAR EASTERN MD") == ("Far Eastern MD", "Far Eastern MD"), $"{Of("FAR EASTERN MD")}");
        Assert.True(Of("NORTH-EASTERN ARMY (JGSDF)") == ("JGSDF North-Eastern Army", "North-Eastern Army"), $"{Of("NORTH-EASTERN ARMY (JGSDF)")}");
        Assert.True(LandSites.Stem("Ching Chuan Kang AB") == "Ching Chuan Kang" && LandSites.Stem("NAS Keflavik") == "Keflavik" && LandSites.Stem("Fuzhou") == "Fuzhou", LandSites.Stem("NAS Keflavik"));
        Assert.True(LandSites.Stem("JASDF Tsuiki") == "Tsuiki" && LandSites.Stem("RAAF Amberley") == "Amberley" && LandSites.Stem("RNAS Lossiemouth") == "Lossiemouth" && LandSites.Stem("HMAS Stirling") == "Stirling", LandSites.Stem("JASDF Tsuiki"));
    }

    // A region already called a front isn't called one twice, in any sentence; any other is.
    public static void ARegionCalledAFrontIsNotCalledOneTwice()
    {
        Assert.True(LandSites.FrontPhrase("Central Front") == "Central Front" && LandSites.FrontPhrase("Korea") == "Korea front", LandSites.FrontPhrase("Central Front"));
        var (_, effect, did) = LandSites.Words(LandTargetKind.TrainingFacility, front: "Central Front");
        Assert.True(effect == "A hit halves the Central Front's land replacements for 7 days." && did == "land replacements on the Central Front halved for 7 days", $"{effect} / {did}");

        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            var (sim, _) = LandOutcomeTests.Fresh("atlantic_1972_hold_the_gap", fixedCatalog: true);
            string player = sim.State.PlayerSideId;
            List<LandSitePlace> training = sim.Admiralty.SitesFor(player, LandTargetKind.TrainingFacility).Where(s => s.FrontId == "central_front").ToList();
            Assert.True(training.Count > 0, "(a training centre behind the Central Front)");
            Assert.True(training.All(s => s.Effect.Contains("the Central Front's") && !s.Effect.Contains("Front front") && !s.Did.Contains("Front front")), training[0].Effect);

            // And the card's chip and why, on a real offer.
            Squadron squadron = sim.State.Squadrons.First(s => s.SideId == player && s.AirliftOf == null);
            squadron.BaseId = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == player && b.kind == BaseKind.AirBase).OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), training[0].At)).First().id;
            squadron.Airframes.Clear();
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_b-52g", Status = AirframeStatus.Ready });
            BaseStock stock = sim.State.StockOf(squadron.BaseId);
            foreach (var supply in SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { ["bomb"] = 1 }))
                stock.Add(supply.Key, 500);
            stock.JetFuelT += 5000;
            AdmiraltyOrder order = null;
            sim.State.TaskForces.RemoveAll(t => t.SideId != player && t.AtSea);
            for (int i = 0; i < 12 && order?.SiteFrontId != "central_front"; i++)
            {
                if (order != null)
                    sim.Admiralty.Decline(order);
                sim.State.NextAdmiraltyOrder = sim.State.Now;
                sim.State.NextSiteLook = sim.State.Now;
                sim.Admiralty.OfferLandSite(player);
                order = sim.State.AdmiraltyOrders.LastOrDefault(o => o.IsSite && o.Status == OrderStatus.Offered);
            }
            Assert.True(order?.SiteFrontId == "central_front", $"(a site offered on the Central Front: {order?.Title}, {order?.SiteFrontId})");
            Assert.True(order.StrikeChip == "Serves the Central Front" && order.StrikeWhy == "It serves the Central Front, which is being fought, and your aircraft or missiles reach it.", $"{order.StrikeChip} / {order.StrikeWhy}");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // ("A front being fought", not "any two cells touching") Both sides' divisions in its theatre: Hold the Gap's USSR touches NATO on the map but nobody fights there; its rear districts
    // get no headquarters, and nothing on it is tied to it.
    public static void AFrontBeingFoughtHasBothSidesDivisions()
    {
        var (sim, _) = LandOutcomeTests.Fresh("atlantic_1972_hold_the_gap", fixedCatalog: true);
        string player = sim.State.PlayerSideId;
        sim.Fronts.Battle.Prepare();
        var expected = sim.Fronts.Battle.Theatres.Where(t => t.Divisions.Select(d => d.SideId).Distinct().Count() == 2).Select(t => t.Key.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var contact = sim.Fronts.ContactCells().Select(i => sim.Fronts.Keys[sim.Fronts.KeyOf[i]].Id).Distinct().ToList();
        HashSet<string> fought = sim.Admiralty.FoughtFronts();
        Assert.True(fought.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(expected), $"{string.Join(",", fought)} / {string.Join(",", expected)}");
        Assert.True(contact.Contains("USSR") && !fought.Contains("USSR"), $"the USSR touches, and isn't fought: {string.Join(",", contact)} / {string.Join(",", fought)}");
        Assert.True(fought.Contains("central_front") && fought.Contains("Turkey"), string.Join(",", fought));
        List<LandSitePlace> headquarters = sim.Admiralty.SitesFor(player, LandTargetKind.CorpsHeadquarters);
        Assert.True(headquarters.Count > 0 && headquarters.All(h => fought.Contains(h.FrontId)), string.Join(", ", headquarters.Select(h => $"{h.Name}: {h.FrontId}")));
        Assert.True(!headquarters.Any(h => h.Name.Contains("Moscow MD") || h.Name.Contains("Baltic MD")), string.Join(", ", headquarters.Select(h => h.Name)));
        Assert.True(sim.Admiralty.SitesFor(player, LandTargetKind.TrainingFacility).All(s => fought.Contains(s.FrontId)), "training behind a front being fought only");
    }

    // ((Performance) The search with nothing in reach, the normal case for a post whose own command reaches nothing, costs less than a land-war hour's slowest
    // (LandCombatTests: 30 ms) on every campaign, and backs off 6 hours.
    public static void TheSearchIsCheapAndBacksOff()
    {
        foreach (string folder in Everywhere)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder, fixedCatalog: true);
            string player = sim.State.PlayerSideId;
            sim.Fronts.Battle.Prepare();
            void Search()
            {
                sim.State.NextAdmiraltyOrder = sim.State.Now;
                sim.State.NextSiteLook = sim.State.Now;
                sim.Admiralty.OfferLandSite(player);
            }
            Search();
            Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.IsSite) && sim.State.NextSiteLook == sim.State.Now.AddHours(Admiralty.SiteNothingHours), $"{folder}: found nothing, then waits {(sim.State.NextSiteLook - sim.State.Now).TotalHours} h");
            DateTime next = sim.State.NextSiteLook;
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            sim.Admiralty.OfferLandSite(player);
            Assert.True(sim.State.NextSiteLook == next, $"{folder}: not looked again meanwhile");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var times = new List<double>();
            for (int i = 0; i < 21; i++)
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                Search();
                times.Add(one.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            double median = times[times.Count / 2];
            Console.WriteLine($"    {folder}: a search that finds nothing, median {median:0.0} ms, best {times[0]:0.0}, worst {times[^1]:0.0}");
            Assert.True(median < 30, $"{folder}: {median:0.0} ms a search");
        }
    }

    // --- Would do nothing, and already running ---------------------------------------------------------------------------------------------

    public static void WhatWouldDoNothingIsNotOffered()
    {
        InWar(sim =>
        {
            CampaignState state = sim.State;
            bool Has(LandTargetKind kind, string baseId) => sim.Admiralty.SitesFor(Blue, kind).Any(s => s.BaseId == baseId);
            BaseDefinition b = state.Definition.bases.First(x => state.OwnerOf(x.id) == Red && x.kind != BaseKind.AirBase && sim.Invasions.BatteriesOf(x).Count > 0 && sim.Admiralty.SitesFor(Blue, LandTargetKind.CoastalMissileSite).Any(s => s.BaseId == x.id));
            BaseStock stock = state.StockOf(b.id);
            BaseDefinition field = state.Definition.ColocatedAirfield(b);
            Assert.True(Has(LandTargetKind.FuelFarm, b.id) && Has(LandTargetKind.AmmunitionStore, b.id) && Has(LandTargetKind.CoastalMissileSite, b.id), "(there before)");
            stock.Clear();
            if (field != null)
                state.StockOf(field.id).Clear();
            // (Its batteries are stored, whatever its stocks: only with them gone.)
            Assert.True(!Has(LandTargetKind.FuelFarm, b.id) && !Has(LandTargetKind.AmmunitionStore, b.id) && Has(LandTargetKind.CoastalMissileSite, b.id), "no fuel, no ammunition");
            state.Defenders[sim.Invasions.PlaceKey(b)].RemoveAll(d => d.IsBattery);
            Assert.True(!Has(LandTargetKind.CoastalMissileSite, b.id), "no batteries");

            state.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null && t.AtSea && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SubmarineRadio).Count == 0, "no submarines at sea");

            foreach (BaseDefinition depot in state.Definition.bases.Where(x => state.OwnerOf(x.id) == Red && state.IsDepot(x)).ToList())
                state.BaseOwner[depot.id] = Blue;
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.OilRefinery).Count == 0, "no depot");
        });
    }

    // An effect of that kind already running there: not offered until it ends.
    public static void AnEffectRunningThereIsNotOfferedAgain()
    {
        void Runs(LandTargetKind kind, Func<LandSitePlace, LandSitePlace, bool> same)
        {
            InWar(sim =>
            {
                LandSitePlace first = sim.Admiralty.SitesFor(Blue, kind).First();
                AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, first, "chip", "why");
                sim.Admiralty.Accept(order);
                Strike(sim, order, 12);
                Assert.True(!sim.Admiralty.SitesFor(Blue, kind).Any(s => same(first, s)), $"{kind}: running");
                sim.State.Now = sim.State.Now.AddDays(8);
                Assert.True(sim.Admiralty.SitesFor(Blue, kind).Any(s => same(first, s)), $"{kind}: over");
            });
        }
        Runs(LandTargetKind.EarlyWarningRadar, (a, b) => a.BaseId == b.BaseId);
        Runs(LandTargetKind.CoastalMissileSite, (a, b) => a.BaseId == b.BaseId);
        Runs(LandTargetKind.DryDock, (a, b) => a.BaseId == b.BaseId);
        Runs(LandTargetKind.TrainingFacility, (a, b) => a.FrontId == b.FrontId);
        Runs(LandTargetKind.CorpsHeadquarters, (a, b) => a.CorpsId == b.CorpsId);
        Runs(LandTargetKind.OilRefinery, (a, b) => a.DepotId == b.DepotId);
        Runs(LandTargetKind.SubmarineRadio, (a, b) => true);
    }

    // --- Offers ---------------------------------------------------------------------------------------------------------------------------

    // A field of ours near Korea and bombers on it, so that the front is in reach.
    private static void Reach(CampaignSim sim)
    {
        Squadron wing = Wing(sim);
        wing.BaseId = "tsuiki";
        BaseStock stock = sim.State.StockOf("tsuiki");
        foreach (string weapon in new[] { "bomb", "tlam" })
            foreach (var supply in SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { [weapon] = 1 }))
                stock.Add(supply.Key, 500);
        stock.JetFuelT += 5000;
    }

    private static AdmiraltyOrder Watch(CampaignSim sim)
    {
        // (Nothing of the enemy's at sea for the intelligence orders to be about: they would take the room first.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.AtSea);
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextSiteLook = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.State.StrikeOfferTurn = 1;
        sim.Admiralty.Update(0);
        return sim.State.AdmiraltyOrders.LastOrDefault(o => o.IsSite && o.Status == OrderStatus.Offered);
    }

    // No enemy held front next to anything of ours, no plan, no landing: every cell of the player's handed to the enemy and his divisions gone, so nothing is being fought.
    private static void NoFighting(CampaignSim sim)
    {
        foreach (LandCell cell in sim.Fronts.Map.Cells)
            if (sim.Fronts.OwnerOf(cell) == Blue)
                sim.Fronts.SetOwner(cell, Red);
        sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue);
        sim.Fronts.Battle.Prepare();
    }

    // The third rule: a site serving a front being fought and in reach is offered, saying so; none in reach, or nothing fought: none.
    public static void OfferedWhenItServesAFrontBeingFought()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder order = Watch(sim);
            Assert.True(order?.IsSite == true && order.StrikeChip.StartsWith("Serves the ") && order.StrikeChip.EndsWith(" front") && order.StrikeWhy.Contains("which is being fought, and your aircraft or missiles reach it"), $"{order?.Title}: {order?.StrikeChip} / {order?.StrikeWhy}");
            Assert.True(!Text(OrderBriefing.Of(sim, order)).Contains(" 0 nm from"), Text(OrderBriefing.Of(sim, order)));
        });
        InWar(sim => Assert.True(Watch(sim) == null, "no strike aircraft in reach: no offer"), loads: false);
        InWar(sim =>
        {
            Reach(sim);
            NoFighting(sim);
            Assert.True(Watch(sim) == null, "nothing being fought, no plan, no landing: no offer");
        });
    }

    // The first two rules: a war plan objective, a landing within 300 nm.
    public static void OfferedForAWarPlanOrALanding()
    {
        InWar(sim =>
        {
            Reach(sim);
            NoFighting(sim);
            AdmiraltyOrder order = Watch(sim);
            Assert.True(order?.StrikeChip == "War plan objective: Kaesong drive" && order.StrikeWhy.StartsWith("Kaesong drive is the war plan's next objective, and this site stands "), $"{order?.StrikeChip} / {order?.StrikeWhy}");
        }, edit: c => c.warPlan = new List<WarPlanEntry> { new WarPlanEntry { side = Blue, name = "Kaesong drive", target = NorthKoreanPort(c), hours = 0, days = 10, points = 100, renown = 100, penalty = 10 } });
        InWar(sim =>
        {
            Reach(sim);
            NoFighting(sim);
            TaskForce landing = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
            sim.Orders.Sortie(landing);
            landing.Route.Clear();
            string port = NorthKoreanPort(sim.State.Definition);
            landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = port };
            AdmiraltyOrder order = Watch(sim);
            Assert.True(order?.StrikeChip.EndsWith($"nm from your landing at {sim.State.Base(port).name}") == true && !order.StrikeChip.StartsWith("0 nm") && order.StrikeWhy.Contains("within the 300 nm the staff looks at"), $"{order?.StrikeChip} / {order?.StrikeWhy}");
        });
    }

    // A port of the enemy's in North Korea, or failing that the first he holds, for the tests' plan and landing.
    private static string NorthKoreanPort(CampaignDefinition c) =>
        c.bases.Where(b => b.side == Red && b.kind != BaseKind.AirBase).OrderBy(b => GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), new GeoPoint(39, 127))).First().id;

    // One open at most; the next once it has ended.
    public static void OneSiteOpenAtATime()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder first = Watch(sim);
            Assert.True(first != null, "(offered)");
            Assert.True(Watch(sim) == first && sim.State.AdmiraltyOrders.Count(o => o.IsSite) == 1, "one open");
            sim.Admiralty.Decline(first);
            AdmiraltyOrder second = Watch(sim);
            Assert.True(second != null && second != first && second.SiteName != first.SiteName, "the next, somewhere else");
        });
    }

    // Least used first: one kind doesn't repeat until the others have had their turn.
    public static void OneKindDoesNotRepeat()
    {
        InWar(sim =>
        {
            Reach(sim);
            var kinds = new List<LandTargetKind>();
            for (int i = 0; i < 6; i++)
            {
                AdmiraltyOrder order = Watch(sim);
                Assert.True(order != null, $"(offer {i})");
                kinds.Add(order.StrikeTarget);
                sim.Admiralty.Decline(order);
            }
            Assert.True(kinds.Distinct().Count() == kinds.Count, string.Join(", ", kinds));
        });
    }

    // Base strikes, sites and lane raids in turn: each offered once the one before has had its go.
    public static void TheOffersTakeTheirTurns()
    {
        InWar(sim =>
        {
            Reach(sim);
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.AtSea);
            var said = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                int before = sim.State.AdmiraltyOrders.Count;
                sim.State.NextIntelWatch = sim.State.Now;
                sim.State.NextAdmiraltyOrder = sim.State.Now;
                sim.State.NextSiteLook = sim.State.Now;
                sim.State.NextOperation = DateTime.MaxValue;
                sim.Admiralty.Update(0);
                AdmiraltyOrder order = sim.State.AdmiraltyOrders.Skip(before).LastOrDefault(o => o.Kind == OrderKind.LandStrike || o.OnLanes);
                Assert.True(order != null, $"(offer {i})");
                said.Add(order.IsSite ? "site" : order.Kind == OrderKind.LandStrike ? "base" : "lanes");
                sim.Admiralty.Decline(order);
            }
            Assert.True(said.SequenceEqual(new[] { "base", "site", "lanes" }), string.Join(", ", said));
        }, edit: c => c.warPlan = new List<WarPlanEntry> { new WarPlanEntry { side = Blue, name = "Objective", target = NorthKoreanPort(c), hours = 0, days = 10, points = 100, renown = 100, penalty = 10 } });
    }

    // Declined, the same site isn't offered again within the day, and it stops counting for the room.
    public static void ASiteDeclinedIsNotOfferedAgainAtOnce()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder first = Watch(sim);
            sim.Admiralty.Decline(first);
            for (int i = 0; i < 3; i++)
            {
                AdmiraltyOrder next = Watch(sim);
                Assert.True(next.SiteName != first.SiteName, next.SiteName);
                sim.Admiralty.Decline(next);
            }
        });
    }

    // The planner lists real bases only.
    public static void ThePlannerListsRealBasesOnly()
    {
        InWar(sim =>
        {
            Reach(sim);
            Underway(sim, LandTargetKind.Factory);
            Assert.True(sim.Admiralty.PlanTargets(OperationTemplate.LandStrike).All(t => sim.State.Base(t.BaseId) != null), "bases only");
        });
    }

    // --- The order ending -------------------------------------------------------------------------------------------------------------------

    // Order over: flights on their way turn for home, told; the site can no longer be struck, by aircraft or by missiles; gone as far as the map knows.
    public static void TheOrderEndingSendsFlightsHome()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory);
            Flight flight = Over(sim, order, 12, nm: 100);
            Assert.True(sim.Missions.StrikeSite(flight, order.Id) == null && flight.Mission?.Kind == MissionKind.StrikeSite && !flight.Returning, "(on its way)");
            Assert.True(sim.Missions.Describe(flight).Contains(order.SiteName) && MissionNames.Of(sim, flight).Contains(order.SiteName), sim.Missions.Describe(flight));
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Failed, $"{order.Status}");
            sim.Missions.Update();
            Assert.True(flight.Mission == null && flight.Returning, $"home: {flight.Mission?.Kind}, returning {flight.Returning}");
            Assert.True(sim.State.Messages.Any(m => m.Text.Contains("is no longer there to strike")), "told");
            Flight another = Over(sim, order, 12);
            Assert.True(sim.Missions.StrikeSite(another, order.Id)?.Contains("only while its order runs") == true, sim.Missions.StrikeSite(another, order.Id));
            TaskForce group = Shooter(sim, order, 4);
            Assert.True(sim.Missions.StrikeSite(group, order.Id, 4)?.Contains("only while its order runs") == true, "nor by missiles");
            Assert.True(sim.Strikes.SiteOrder(order.Id) == order, "(the paper keeps its words)");
        });
    }

    // Only while it runs: on offer it can't be struck.
    public static void ASiteOnOfferCannotBeStruck()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Offered(sim, LandTargetKind.Factory);
            Assert.True(sim.Missions.StrikeSite(Over(sim, order, 12), order.Id)?.Contains("only while its order runs") == true, "on offer");
        });
    }

    // A salvo that lands after its order has ended strikes nothing.
    public static void ASalvoLandingAfterTheOrderStrikesNothing()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Ministry);
            Fire(sim, Shooter(sim, order, 4), order, 4);
            double will = WarWill.Of(sim.State, Red);
            sim.Admiralty.Decline(order);
            order.Status = OrderStatus.Cancelled;
            Land(sim);
            Assert.True(Math.Abs(WarWill.Of(sim.State, Red) - will) < 1e-6 && sim.State.Messages.Any(m => m.Text.Contains($"the order for {order.SiteName} is over, nothing struck")), "nothing struck, told why");
            Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("is no longer the enemy's")), "the ground is still the enemy's");
        });
    }

    // A second salvo landing after the first finished the order: nothing more, and the words say the order is over.
    public static void ASecondSalvoAfterTheOrderIsDoneStrikesNothing()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Ministry);
            TaskForce group = Shooter(sim, order, 8);
            Fire(sim, group, order, 4);
            Fire(sim, group, order, 4);
            Assert.True(sim.State.Salvos.Count == 2, "(two in the air)");
            double will = WarWill.Of(sim.State, Red);
            Land(sim);
            Assert.True(order.Status == OrderStatus.Completed && Math.Abs(WarWill.Of(sim.State, Red) - (will - 3)) < 1e-6, $"once only: {WarWill.Of(sim.State, Red) - will}");
            Assert.True(sim.State.Messages.Any(m => m.Text.Contains($"the order for {order.SiteName} is over, nothing struck")), "told");
        });
    }

    // A flight let go after the deadline, landing during a salvo's hold, in Theatre Commander: the reason given is the time, not the command.
    public static void AStrikeLetGoAfterTheDeadlineSaysSo()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory);
            Fire(sim, Shooter(sim, order, 4), order, 4);
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active, "(held by the salvo)");
            Strike(sim, order, 12);
            Assert.True(order.Status == OrderStatus.Active && sim.State.Reports.Last().Strike.Contains("let go after the order's time had run out") && !sim.State.Reports.Last().Strike.Contains("own command"), sim.State.Reports.Last().Strike);
        });
    }

    // Fuel or ammunition gone: the lanes' flow worked out again, as a base strike's stocks are.
    public static void BurntStocksReachTheLanes()
    {
        void Runs(LandTargetKind kind)
        {
            InWar(sim =>
            {
                int struck = 0;
                Action was = sim.Strikes.Struck;
                sim.Strikes.Struck = () => { struck++; was?.Invoke(); };
                AdmiraltyOrder order = Underway(sim, kind);
                Strike(sim, order, 12);
                Assert.True(struck > 0, $"{kind}: flow invalidated");
            });
        }
        Runs(LandTargetKind.FuelFarm);
        Runs(LandTargetKind.AmmunitionStore);
    }

    // A lent carrier whose order is done stays until her flight is down: else it would have nowhere to land.
    public static void ALentCarrierWaitsForHerFlight()
    {
        InWar(sim =>
        {
            CampaignDefinition definition = sim.State.Definition;
            sim.State.Sectors = SectorMap.For(definition);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            TaskForce group = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 1);
            Hull lent = group.Ships[0];
            lent.LoanedFor = 987654;
            int count = group.Ships.Count;
            var flight = new Flight { Id = sim.State.NextId(), Name = "Up", SideId = Blue, Nation = "US", CarrierHullId = lent.Id, UnitIni = "usaf_b-52g", Position = group.Position, FuelNm = 500, MaxFuelNm = 500 };
            sim.State.Flights.Add(flight);
            sim.State.NextIntelWatch = sim.State.Now;
            sim.Admiralty.Update(0);
            Assert.True(group.Ships.Contains(lent), "she waits for her flight");
            sim.State.Flights.Remove(flight);
            sim.State.NextIntelWatch = sim.State.Now;
            sim.Admiralty.Update(0);
            Assert.True(!group.Ships.Contains(lent) && group.Ships.Count == count - 1, "then she goes back");
        });
    }

    // Ground taken by the player, its base lost, its corps destroyed: withdrawn, no penalty, the paper saying why.
    public static void GoneMeansWithdrawnWithNoPenalty()
    {
        InWar(sim =>
        {
            sim.State.Renown[Blue] = 200;
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory, s => s.BaseId == null);
            sim.Fronts.SetOwner(sim.Fronts.Map.CellAt(order.Area.Lat, order.Area.Lon), Blue);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled && sim.State.RenownOf(Blue) == 200, $"{order.Status}");
            Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("is no longer the enemy's"), sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why);
        });
        InWar(sim =>
        {
            sim.State.Renown[Blue] = 200;
            AdmiraltyOrder order = Underway(sim, LandTargetKind.FuelFarm);
            sim.State.BaseOwner[order.SiteBaseId] = Blue;
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled && sim.State.RenownOf(Blue) == 200, $"{order.Status}");
            Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("went with it"), sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why);
        });
        InWar(sim =>
        {
            sim.State.Renown[Blue] = 200;
            AdmiraltyOrder order = Underway(sim, LandTargetKind.CorpsHeadquarters);
            sim.State.Fronts.Divisions.RemoveAll(d => sim.Corps.CorpsIdOf(d) == order.SiteCorpsId);
            sim.State.NextIntelWatch = sim.State.Now;
            sim.Admiralty.Update(0);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled && sim.State.RenownOf(Blue) == 200, $"{order.Status}");
            Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("no longer stands"), sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why);
        });
    }

    // --- Career -----------------------------------------------------------------------------------------------------------------------------

    // In Career only his own command's strike counts, with the usual points; another's lands, does nothing and says why.
    public static void InCareerOnlyHisOwnStrikeCounts()
    {
        InWar(sim =>
        {
            CampaignDefinition definition = sim.State.Definition;
            Squadron mine = Wing(sim), other = sim.State.Squadrons.First(s => s.Name == "2nd Air Wing");
            sim.State.Sectors = SectorMap.For(definition);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOfBase(mine.BaseId), tell: false);
            Assert.True(refused == null, refused);
            Promotions.Tick(sim.State, sim.Catalog);
            Assert.True(Career.CommandsSquadron(sim.State, mine) && !Career.CommandsSquadron(sim.State, other), "(his squadron and not)");
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Factory);
            int points = Promotions.Points(sim.State);
            Strike(sim, order, 12, other);
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded, "another base's strike doesn't count");
            Assert.True(sim.State.Reports.Last().Strike.Contains("only your own command's strikes count"), sim.State.Reports.Last().Strike);
            Strike(sim, order, 12, mine);
            Assert.True(order.Status == OrderStatus.Completed && Promotions.Points(sim.State) == points + Admiralty.OrderPoints, $"his own does: {order.Status}, +{Promotions.Points(sim.State) - points}");
        });
    }

    // Career: the fit is his own command's, as a base strike's.
    public static void InCareerTheSiteIsOfferedOnlyToWhatHisCommandReaches()
    {
        InWar(sim =>
        {
            Reach(sim);
            CampaignDefinition definition = sim.State.Definition;
            sim.State.Sectors = SectorMap.For(definition);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOfBase("andersen"), tell: false);
            Assert.True(refused == null, refused);
            Promotions.Tick(sim.State, sim.Catalog);
            Assert.True(sim.Admiralty.StrikeReachOf(Blue, sim.Admiralty.SitesFor(Blue, LandTargetKind.CorpsHeadquarters).First().At).Aircraft == 0, "the B-52s at Tsuiki aren't his");
        });
    }

    // --- The save and the words ---------------------------------------------------------------------------------------------------------------

    // The effects list and the order's site fields survive a save, to the byte; an older save has neither.
    public static void TheSitesRoundTripInTheSave()
    {
        InWar(sim =>
        {
            AdmiraltyOrder running = Underway(sim, LandTargetKind.EarlyWarningRadar);
            Strike(sim, running, 12);
            AdmiraltyOrder open = Underway(sim, LandTargetKind.CorpsHeadquarters);
            Flight flight = Over(sim, open, 12, nm: 100);
            sim.Missions.StrikeSite(flight, open.Id);
            Fire(sim, Shooter(sim, open, 4), open, 2);
            CampaignDefinition definition = sim.State.Definition;
            var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "sites" };
            string json = CampaignSave.Write(sim.State, header);
            CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
            Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
            LandSiteEffect effect = loaded.LandSiteEffects.Single(e => e.Kind == LandTargetKind.EarlyWarningRadar);
            Assert.True(effect.SideId == Red && effect.BaseId != null && effect.Until == sim.State.LandSiteEffects[0].Until, "the effect kept");
            AdmiraltyOrder back = loaded.AdmiraltyOrders.Single(o => o.Id == open.Id);
            Assert.True(back.IsSite && back.SiteName == open.SiteName && back.SiteType == open.SiteType && back.SiteBy == open.SiteBy && back.SiteEffect == open.SiteEffect && back.SiteDid == open.SiteDid && back.SiteHolder == Red
                        && back.SiteCorpsId == open.SiteCorpsId && back.SiteFrontId == open.SiteFrontId && back.Area.Lat == open.Area.Lat && back.StrikeTarget == LandTargetKind.CorpsHeadquarters, "the order's site kept");
            Assert.True(loaded.Flights.Single(f => f.Id == flight.Id).Mission?.SiteOrderId == open.Id && loaded.Salvos.Single().SiteOrderId == open.Id, "the mission's and the salvo's");
            string old = System.Text.RegularExpressions.Regex.Replace(json, "\"LandSiteEffects\":\\[[^\\]]*\\],?", "");
            Assert.True(old.Length < json.Length, "the field found in the save");
            CampaignState older = CampaignSave.Read(old, definition, out _, out refused);
            Assert.True(older != null && older.LandSiteEffects.Count == 0, $"an older save: none running ({refused})");
        });
    }

    // Every kind's sentences: none with an empty name, none with a stray "0 nm".
    public static void TheSentencesOfAllElevenKinds()
    {
        InWar(sim =>
        {
            foreach (LandTargetKind kind in LandSites.Kinds)
            {
                LandSitePlace site = sim.Admiralty.SitesFor(Blue, kind).First();
                AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, site, "Serves the Korea front", "It serves the Korea front, which is being fought, and your aircraft or missiles reach it.");
                string[] lines =
                {
                    order.Title, LandSites.Situation(order), order.StrikeChip, order.Briefing, order.SiteEffect, order.StrikeWhy, LandSites.Notice(order), LandSites.ResultLine(order),
                    LandSites.PreviewWhere(order), LandSites.PreviewLine(order, 860), sim.Admiralty.CardPlace(order),
                };
                foreach (string line in lines)
                    Assert.True(!string.IsNullOrWhiteSpace(line) && !line.Contains(" 0 nm") && !line.Contains("  ") && !line.Contains("{") && !line.Contains("the base"), $"{kind}: \"{line}\"");
                Assert.True(order.Title == $"Strike {site.Name}" && LandSites.Situation(order).EndsWith(" · up to 5 days") && LandSites.Situation(order).StartsWith(char.ToUpperInvariant(site.Type[0]) + site.Type.Substring(1)), LandSites.Situation(order));
                Assert.True(order.Briefing.StartsWith($"Land one strike of 200 or more on {site.Name} within 5 days: four Tomahawks or one A-6E load. It stands on the map, {site.By}, only while this order runs."), order.Briefing);
                Assert.True(LandSites.PreviewWhere(order) == $"{site.Name} ({site.Type})", LandSites.PreviewWhere(order));
                Assert.True(LandSites.PreviewLine(order, 860) == $"Strike {site.Name}: 860 warhead weight if all get through; it needs one strike of 200 or more. {site.Effect}", LandSites.PreviewLine(order, 860));
                Assert.True(sim.Admiralty.CardPlace(order) == char.ToUpperInvariant(site.Type[0]) + site.Type.Substring(1), sim.Admiralty.CardPlace(order));
                string paper = Text(OrderBriefing.Of(sim, order));
                Assert.True(paper.Contains(site.Effect) && paper.Contains($"sees an opening at {site.Name}") && !paper.Contains(" 0 nm from") && !paper.Contains("at ."), $"{kind}: {paper}");
                sim.Admiralty.Decline(order);
            }
        });
    }

    // The exact sentences, kind by kind.
    public static void TheEffectsReadAsDesigned()
    {
        void Is(LandTargetKind kind, string effect, string did, string place = null, string front = null, string depot = null, string corps = null, string type = null)
        {
            var (_, e, d) = LandSites.Words(kind, place, front, depot, corps, type);
            Assert.True(e == effect && d == did, $"{kind}: {e} / {d}");
        }
        Is(LandTargetKind.CorpsHeadquarters, "A hit costs the 29th Army 40 % of its organisation at once.", "the 29th Army loses 40 % of its organisation", corps: "29th Army");
        Is(LandTargetKind.EarlyWarningRadar, "A hit cuts Ching Chuan Kang AB's air sight from 200 nm to 50 nm for 48 hours.", "Ching Chuan Kang AB's air sight down to 50 nm for 48 h", "Ching Chuan Kang AB");
        Is(LandTargetKind.TrainingFacility, "A hit halves the Taiwan front's land replacements for 7 days.", "land replacements on the Taiwan front halved for 7 days", front: "Taiwan");
        Is(LandTargetKind.Factory, "A hit pays the order's reward and does nothing more.", "the order's reward is paid; a factory has no other effect");
        Is(LandTargetKind.CoastalMissileSite, "A hit silences Fuzhou's coastal batteries for 48 hours.", "Fuzhou's coastal batteries silent for 48 h", "Fuzhou");
        Is(LandTargetKind.FuelFarm, "A hit burns 30 % of Fuzhou's ship and jet fuel at once.", "30 % of Fuzhou's ship and jet fuel burnt", "Fuzhou");
        Is(LandTargetKind.DryDock, "A hit stops ship repairs at Tsoying for 4 days.", "ship repairs at Tsoying stopped for 4 days", "Tsoying");
        Is(LandTargetKind.AmmunitionStore, "A hit destroys 30 % of Longtian AB's bombs and missiles at once.", "30 % of Longtian AB's bombs and missiles destroyed", "Longtian AB");
        Is(LandTargetKind.OilRefinery, "A hit cuts the output of the nearest enemy depot, Shanghai, by 25 % for 4 days, and the lanes behind it show the lower flow.", "Shanghai depot's output −25 % for 4 days", depot: "Shanghai");
        Is(LandTargetKind.Ministry, "A hit takes 3 off the enemy's war will at once.", "enemy war will −3", type: "broadcaster");
        Is(LandTargetKind.SubmarineRadio, "A hit stops new orders to enemy submarines for 48 hours.", "enemy submarines take no new orders for 48 h");
    }

    // The MISSION panel's verdict.
    public static void ThePreviewSaysWhetherItFinishesIt()
    {
        Assert.True(LandSites.PreviewVerdict(256, salvo: true) == "This salvo would finish it" && LandSites.PreviewVerdict(860, salvo: false) == "This load would finish it", "finishes");
        Assert.True(LandSites.PreviewVerdict(128, salvo: true) == "This salvo would be too light", "too light");
    }

    // --- The lent ship (stage A) ----------------------------------------------------------------------------------------------------

    private sealed class TomahawkCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _inner = new FixedCatalog();
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _inner.Ship(unitIni);
            if (unitIni == "usn_cg_ticonderoga")
                spec.Ammo["tlam"] = 8;
            return spec;
        }
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    // A ship lent for a land strike can deliver one: of a gun destroyer and a Tomahawk cruiser, the cruiser; with only the destroyer, nothing.
    public static void ALentShipCanDeliverTheStrike()
    {
        void Lent(string[] units, string expected)
        {
            CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
            campaign.fleets = pacific.fleets;
            campaign.sectors = pacific.sectors;
            campaign.ranks = pacific.ranks;
            campaign.catalogue.Clear();
            foreach (string unit in units)
                campaign.catalogue.Add(new CatalogueEntry { unit = unit, side = Blue, nation = "US", tier = 0 });
            var catalog = new TomahawkCatalog();
            var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
            sim.State.Sectors = SectorMap.For(pacific);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            sim.State.CareerNation = "US";
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Route.Clear();
            sim.State.Command.Sync(sim.State);
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(desron.Id), tell: false);
            Assert.True(refused == null, refused);
            Promotions.Tick(sim.State, sim.Catalog);
            sim.Admiralty.LendOdds = 1;
            AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, sim.State.Definition.Base("longtian"), "chip", "why");
            Assert.True(order.Status == OrderStatus.Active, $"(under way at his post: {order.Status})");
            Hull lent = sim.State.TaskForces.SelectMany(t => t.Ships).FirstOrDefault(h => h.LoanedFor == order.Id);
            Assert.True(lent?.UnitIni == expected, $"{string.Join("+", units)}: lent {lent?.UnitIni ?? "nothing"}");
        }
        Lent(new[] { "usn_ddg_kidd" }, null);
        Lent(new[] { "usn_ddg_kidd", "usn_cg_ticonderoga" }, "usn_cg_ticonderoga");
    }
}
