using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class InvasionTests
{
    // The test world with landing forces: three Marine battalions (strength 4 each) at White Beach, where ARG Tarawa
    // (lift 3 + 2 + 1) is; garrisons of US and Chinese land units; Red's ships at sea gone (no contacts).
    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ground.units.Add(new GroundUnitTemplate { id = "usmc_bn", name = "Marine Battalion", side = "blue", nation = "US", strength = 4, landUnits = { "usa_mbt_m60", "usa_apc_aav7 x3" } });
            campaign.ground.lift["usn_lha_tarawa"] = 3;
            campaign.ground.lift["usn_lpd_austin"] = 2;
            campaign.ground.lift["usn_lst_newport"] = 1;
            campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher", "pla_aaa_type55", "pla_lt_type_63 x2" };
            campaign.ground.garrisons["US"] = new List<string> { "usa_mim-23_launcher", "usa_aaa_vulcan", "usa_mbt_m60" };
            campaign.forces.Add(new ForceDefinition { name = "3rd Marines", side = "blue", @base = "white_beach", type = ForceType.Ground, units = { "usmc_bn x3" } });
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        return sim;
    }

    private static TaskForce Arg(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");

    private static void EmbarkAll(CampaignSim sim)
    {
        foreach (GroundUnit unit in sim.State.GroundUnits.Where(g => g.SideId == "blue").ToList())
            Assert.True(sim.Invasions.Embark(unit, Arg(sim)) == null, $"{unit.Name} embarks");
    }

    // Off an enemy base, at sea (its port's way out).
    private static void Off(CampaignSim sim, TaskForce taskForce, string baseId)
    {
        if (!taskForce.AtSea)
            sim.Orders.Sortie(taskForce);
        sim.Nav.TrySnapToSea(sim.State.Position(sim.State.Definition.Base(baseId)), out GeoPoint sea);
        taskForce.Position = sea;
        taskForce.Route.Clear();
    }

    private static BattlePlan Plan(CampaignSim sim, Engagement engagement, params TaskForce[] ours)
    {
        var deployment = new Deployment();
        deployment.TaskForces.AddRange(ours);
        return sim.Battles.Plan(engagement, deployment);
    }

    // Battalions embark in port in ships with lift (one per point) and go ashore again; not in a group without lift.
    public static void EmbarkingNeedsLiftInPort()
    {
        CampaignSim sim = World();
        Assert.True(sim.State.GroundUnits.Count(g => g.SideId == "blue") == 3 && sim.State.GroundUnits.All(g => g.BaseId == "white_beach"), "three battalions at White Beach");
        Assert.True(sim.Invasions.LiftOf(Arg(sim)) == 6, "ARG Tarawa lifts 6");
        GroundUnit first = sim.State.GroundUnits.First();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(sim.Invasions.Embark(first, desron) != null, "not in a group elsewhere without lift");
        EmbarkAll(sim);
        Assert.True(sim.Invasions.Aboard(Arg(sim)).Count == 3 && sim.Invasions.FreeLift(Arg(sim)) == 3, "three aboard, room for three more");
        Assert.True(sim.Invasions.Disembark(first) == null && first.BaseId == "white_beach" && !first.Embarked, "ashore again");
    }

    // Troops aboard a ship that is sunk are lost with it.
    public static void TroopsGoDownWithTheirShip()
    {
        CampaignSim sim = World();
        EmbarkAll(sim);
        Hull tarawa = Arg(sim).Ships.First(s => s.UnitIni == "usn_lha_tarawa");
        int aboard = sim.State.GroundUnits.Count(g => g.ShipId == tarawa.Id);
        Arg(sim).Ships.Remove(tarawa);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(aboard == 3 && sim.State.GroundUnits.Count(g => g.SideId == "blue") == 0, "all three went down with the Tarawa");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("went down with its ship")), "reported");
    }

    // A strong landing takes a weak port: the battle has its garrison ashore; the port changes hands with half its stock,
    // the troops go ashore and hold it, the enemy's ships there escape to sea, the Admiralty's capture order is done.
    // The Admiralty's amphibious operation (0.20: a port our groups carry the battalions for, the nearest; ARG Tarawa's
    // six battalions, its landing ships' lift): its phases done, the group holds off the port Invasions.InvadeHours (the
    // Invade mission) and takes it with half its fuel; the capture order is done; the enemy's boats there put to sea.
    public static void LandingTakesAWeakPort()
    {
        CampaignSim sim = World();
        TaskForce arg = Arg(sim);
        TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Fujian Missile Boat Squadron");
        sim.Admiralty.BeachChance = 0; // (a port is what this is about, not the 25 % beach)
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.Amphibious);
        AdmiraltyOrder order = operation != null ? sim.Admiralty.PhasesOf(operation).Last() : null;
        Assert.True(order?.Kind == OrderKind.CapturePort, $"the Admiralty proposes an amphibious operation ending in a capture ({order?.Kind} {order?.BaseId})");
        BaseDefinition target = sim.State.Definition.Base(order.BaseId);
        Assert.True(sim.Invasions.Invadable(target, "blue"), $"of an enemy port ({order.BaseId})");
        double fuel = sim.State.StockOf(target.id).ShipFuelT;
        sim.Admiralty.Accept(operation);
        foreach (AdmiraltyOrder phase in sim.Admiralty.PhasesOf(operation).Where(p => p != order))
        {
            phase.Progress = phase.Required;
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(1));
        }
        sim.State.PendingEngagement = null;
        Assert.True(order.Status == OrderStatus.Active, $"the landing phase under way ({order.Status})");
        Off(sim, arg, target.id);
        Assert.True(sim.Missions.Invade(arg, target) == null, "invasion ordered");
        // (Its land units destroyed first: 0.22, the player needs to destroy all land units to start
        // the base capture.)
        TestWorld.DestroyDefences(sim, target.id);
        // ((Rework G3b, "remove it") Our landing fights ashore now on every save (PortAssaultTests covers that battle): what this is
        // about is the capture after it, so the landing is an older save's hold under way, which still takes the port as it did.)
        arg.Mission.HoldSince = sim.State.Now;
        sim.State.AssaultsMet.Add($"{arg.Id}>{target.id}");
        // ((Rework A) Red's groups quiet and off the sea: at 6x one came within the 20 nm in the 4 h and held the landing up.)
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        sim.AI.Memory("red").Tasks.Clear();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        for (int step = 0; step < 6 * (int)(Invasions.InvadeHours + 1) && sim.State.OwnerOf(target.id) != "blue"; step++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.OwnerOf(target.id) == "blue",
                    $"{target.name} taken ({GeoPoint.DistanceNm(arg.Position, sim.State.Position(target)):0} nm off, mission {sim.Missions.Describe(arg)}, at sea {arg.AtSea}, in sim {sim.State.TaskForces.Contains(arg)})");
        Assert.InRange(sim.State.StockOf(target.id).ShipFuelT, fuel * Invasions.CaptureStockShare * 0.98, fuel * Invasions.CaptureStockShare * 1.02, "5 % of its fuel captured (rework N2; half before)");
        Assert.True(target.id != "fuzhou" || !sim.State.TaskForces.Contains(boats) || boats.AtSea, "the missile boats escaped or were lost");
        Assert.True(order.Status == OrderStatus.Completed, $"capture order done ({order.Status})");
    }

    // A captured airfield's squadrons withdraw to the nearest field still held and take their stores target along:
    // the refuge wants their weapons now, the captured field no longer does.
    public static void WithdrawingSquadronsTakeTheirStoresAlong()
    {
        CampaignSim sim = World();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        int floor = Logistics.TypicalSquadron(sim.State, sim.Catalog, "blue").AmmoOf("AirToAir");
        int aam = sim.State.TargetOf("kadena").AmmoOf("AirToAir");
        Assert.True(aam > 0 && eagles.BaseId == "kadena", "(Kadena's F-15s want their missiles)");
        sim.Invasions.Capture(sim.State.Definition.Base("kadena"), "red", new List<GroundUnit>());
        string refuge = eagles.BaseId;
        Assert.True(refuge != "kadena" && sim.State.Squadrons.Contains(eagles), $"the F-15s withdraw ({refuge})");
        Assert.True(sim.State.TargetOf(refuge).AmmoOf("AirToAir") >= aam - floor, $"{refuge} wants their missiles ({sim.State.TargetOf(refuge).AmmoOf("AirToAir")})");
        Assert.True(sim.State.TargetOf("kadena").AmmoOf("AirToAir") == floor, "Kadena no longer does (beyond an air base's floor)");
    }

    // Aircraft lost no longer count in their field's target (their stock stays on hand), so losses and replacements
    // don't pile up.
    public static void LostAircraftLeaveTheTarget()
    {
        CampaignSim sim = World();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        int aam = sim.State.TargetOf("kadena").AmmoOf("AirToAir"), based = eagles.Airframes.Count;
        // Beyond the field's floor (Logistics.BaselineAircraft), what its aircraft want.
        aam -= Logistics.TypicalSquadron(sim.State, sim.Catalog, "blue").AmmoOf("AirToAir");
        int kadenaTarget = sim.State.TargetOf("kadena").AmmoOf("AirToAir");
        var engagement = new Engagement { Id = 996, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> lost = plan.Units.Where(u => u.Squadron == eagles).ToList();
        int stock = sim.State.StockOf("kadena").AmmoOf("AirToAir");
        sim.Battles.Apply(plan, new HashSet<string>(lost.Select(u => u.Tag)), 1);
        Assert.True(sim.State.TargetOf("kadena").AmmoOf("AirToAir") == kadenaTarget - aam * 2 / based, $"two F-15s lost: Kadena wants {aam * 2 / based} fewer AAMs");
        Assert.True(sim.State.StockOf("kadena").AmmoOf("AirToAir") == stock - 2 * 4, "the stock loses only what went down with them");

        // A flight's aircraft shot down, and a flight lost for want of fuel, leave it too.
        int target = sim.State.TargetOf("kadena").AmmoOf("AirToAir"), each = aam / based;
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 2", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight one = sim.State.Flights.First(f => f.Name == "Eagle 1"), two = sim.State.Flights.First(f => f.Name == "Eagle 2");
        var fight = new Engagement { Id = 995, Point = one.Position, PlayerSideId = "blue", EnemySideId = "red" };
        BattlePlan air = sim.Battles.Plan(fight, new Deployment { Flights = { one } });
        sim.Battles.Apply(air, new HashSet<string> { air.Units.First(u => u.Flight == one).Tag }, 0.5);
        Assert.True(sim.State.TargetOf("kadena").AmmoOf("AirToAir") == target - each, "one of Eagle 1 shot down");
        // ((Aircraft never run out of fuel on the map) Eagle 2 run dry turns home, the target as it was.)
        two.FuelNm = 1;
        sim.Air.UpdateFlight(two, 5, 0, arrived: false);
        Assert.True(sim.State.Flights.Contains(two) && two.Returning && sim.State.TargetOf("kadena").AmmoOf("AirToAir") == target - each, "Eagle 2 dry: home, not lost");
    }

    // A weak landing against a naval base is thrown back and the battalion is lost.
    public static void WeakLandingIsThrownBack()
    {
        CampaignSim sim = World();
        GroundUnit unit = sim.State.GroundUnits.First(g => g.SideId == "blue");
        sim.Invasions.Embark(unit, Arg(sim));
        unit.Strength = 1;
        TaskForce arg = Arg(sim);
        Off(sim, arg, "zhoushan");
        BaseDefinition zhoushan = sim.State.Definition.Base("zhoushan");
        Assert.True(sim.Invasions.Land(arg, zhoushan) == null, "landing ordered");
        BattlePlan plan = Plan(sim, sim.State.PendingEngagement, arg);
        sim.Battles.Apply(plan, new HashSet<string>(), 2);
        Assert.True(sim.State.OwnerOf("zhoushan") == "red", "Zhoushan holds");
        Assert.True(!sim.State.GroundUnits.Contains(unit), "the battalion is lost");
        Assert.True(sim.State.Reports.Last().Landing.Contains("thrown back"), sim.State.Reports.Last().Landing);
    }

    // A battle off an enemy base has its coastal defences (0.22: its batteries by its stock level, Invasions.Batteries; a
    // quarter stocked, one: the first of its nation's list); the one destroyed is the battle's loss only (destroyed
    // batteries in combat DO NOT deplete stocks). (Stored by the first day's stocks, then fixed: no longer following the supplies.)
    public static void CoastalDefencesAndGarrisons()
    {
        CampaignSim sim = World();
        BaseStock stock = sim.State.StockOf("zhoushan"), target = sim.State.TargetOf("zhoushan");
        stock.Clear();
        stock.Add(target, 0.3);
        BaseDefenceTests.Reseed(sim, "zhoushan");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Off(sim, desron, "zhoushan");
        var engagement = new Engagement { Id = 994, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red" };
        BattlePlan plan = Plan(sim, engagement, desron);
        List<BattleUnit> defences = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "zhoushan").ToList();
        Assert.True(defences.Count == 1 && defences[0].UnitIni == "pla_hy-2_launcher", $"its coastal missiles only ({defences.Count})");
        sim.Battles.Apply(plan, new HashSet<string> { defences[0].Tag }, 1);
        BaseDefinition zhoushan = sim.State.Definition.Base("zhoushan");
        Assert.True(sim.Invasions.BatteriesOf(zhoushan).Count == 0, "the battery destroyed: gone");
        stock.Clear();
        stock.Add(target);
        Assert.True(sim.Invasions.BatteriesOf(zhoushan).Count == 0, "supplied again: its batteries don't come back by themselves");
    }
}
