using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5: units moving by sea keep the same icons and have an escort, the escort
// acting like the old convoy system) A troop convoy (the game master's R2 convoys and the divisions at sea, FrontState.Voyages,
// any side's: Sim/SupplyTroops) is made, escorted and fought as the supply convoys were before the supply lanes (0.19.1-0.25): its own
// frigate of its nation's escort class 2 nm ahead of its merchants at 12 kn; an AI side's convoys on a lane where two were hit within a week
// get the nearest free warship group of its own as escort (Commander.EscortConvoys, EscortTask), which sails with it, fights its battles and
// goes about its other business once the convoy is in or gone.
internal static class TroopConvoyEscortTests
{
    private static BaseDefinition Base(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    // The fixture with Shanghai a depot and red's merchants and escort class (the old convoys' campaign.json "convoys").
    private static CampaignSim World() => TestWorld.NewSim(c =>
    {
        c.Base("shanghai").depot = true;
        c.convoys.merchants["China"] = new List<string> { "civ_ms_murom" };
        c.convoys.escorts["China"] = "wp_skr_krivak2";
        c.convoys.escorts["Soviet"] = "wp_skr_krivak2";
    });

    private static TaskForce Group(CampaignSim sim, string side, string name, GeoPoint at, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Nation = side == "red" ? "Soviet" : "US", Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Fuel = 1 };
            Logistics.Fill(hull, sim.Catalog.Ship(unit));
            group.Ships.Add(hull);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    private static void Plan(CampaignSim sim, string side = "red")
    {
        sim.AI.Memory(side).NextPlan = sim.State.Now;
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
    }

    private static Hull EscortOf(TaskForce convoy) => convoy.Ships.FirstOrDefault(s => s.Id == convoy.Convoy.EscortId);

    // A troop convoy of red's (a division at sea's) from Shanghai for Yulin.
    private static TaskForce Troops(CampaignSim sim) => sim.Supply.SailTroops("red", Base(sim, "shanghai"), Base(sim, "yulin"), TroopConvoys.VoyagePrefix + "test");

    // A red troop convoy sails as a supply convoy did: its own frigate of its nation's escort class, on station EscortAheadNm ahead of its
    // merchants, at ConvoyKnots, for its port by the sea route; the merchants as R2 set them (TroopMerchants).
    public static void ATroopConvoyIsMadeAsTheOldConvoys()
    {
        CampaignSim sim = World();
        TaskForce supply = sim.Supply.Sail("red", Base(sim, "shanghai"), Base(sim, "yulin"), new BaseStock { ShipFuelT = 5000 }, fromDepot: false);
        TaskForce troops = Troops(sim);
        Assert.True(supply != null && troops != null, "(both sail)");
        Hull a = EscortOf(supply), b = EscortOf(troops);
        Assert.True(a != null && b != null && b.UnitIni == a.UnitIni && b.UnitIni == sim.Supply.EscortFor("red", troops.Nation), $"its own frigate of the escort class ({b?.UnitIni}, a supply convoy's {a?.UnitIni})");
        Assert.True(troops.Stations.TryGetValue(b.Id, out Station s) && Math.Abs(s.Ahead - Supply.EscortAheadNm) < 1e-9
                    && supply.Stations.TryGetValue(a.Id, out Station t) && Math.Abs(t.Ahead - s.Ahead) < 1e-9 && Math.Abs(t.Right - s.Right) < 1e-9, "on station ahead, as a supply convoy's");
        Assert.True(Math.Abs(troops.SpeedKnots - Supply.ConvoyKnots) < 1e-9 && Math.Abs(supply.SpeedKnots - troops.SpeedKnots) < 1e-9, $"at {Supply.ConvoyKnots} kn ({troops.SpeedKnots})");
        Assert.True(troops.Convoy.Merchants(troops).Count() == Supply.TroopMerchants && troops.Convoy.Phase == ConvoyPhase.Outbound && troops.Convoy.ToBaseId == "yulin",
                    $"{Supply.TroopMerchants} merchants bound for Yulin ({troops.Convoy.Phase}, {troops.Convoy.ToBaseId})");
    }

    // The escort group for a troop convoy as for any convoy: losses mounting on its lane (two hit within a week), the nearest free warship
    // group of its own side (the fixture's East Sea Fleet destroyers, nearer than the one put out for it) sails with it on the Escort mission; one loss, none. The convoy sunk: the escort over, the group free again.
    public static void TheAiEscortsATroopConvoyOnceLossesMount()
    {
        foreach (int losses in new[] { 1, 2 })
        {
            CampaignSim sim = World();
            TaskForce convoy = Troops(sim);
            Group(sim, "red", "Depot Guard", sim.State.Position(Base(sim, "shanghai")), "wp_skr_krivak2", "wp_skr_krivak2").PortId = "shanghai";
            Group(sim, "red", "Escort Group", GeoPoint.Offset(convoy.Position, 100, 100), "wp_skr_krivak2", "wp_skr_krivak2", "wp_skr_krivak2");
            SideAiState ai = sim.AI.Memory("red");
            for (int i = 0; i < losses; i++)
                ai.ConvoyLosses.Add(new ConvoyLoss { Lane = ConvoyLoss.LaneOf(convoy.Convoy), When = sim.State.Now.AddDays(-2 - i) });
            Plan(sim);
            EscortTask task = ai.Tasks.OfType<EscortTask>().FirstOrDefault(t => t.ConvoyId == convoy.Id);
            if (losses < Commander.ConvoyEscortLosses)
            {
                Assert.True(task == null, "one convoy hit: no escort");
                continue;
            }
            Assert.True(task != null && sim.State.TaskForces.FirstOrDefault(x => x.Id == task.MoverId) is TaskForce g && g.SideId == "red" && g.Convoy == null, $"an escort of its own for {convoy.Name}: {string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))}");
            TaskForce escortGroup = sim.State.TaskForces.First(x => x.Id == task.MoverId);
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(escortGroup.AtSea && escortGroup.Mission?.Kind == MissionKind.Escort && escortGroup.Mission.TargetId == convoy.Id, "sailing with it");
            sim.State.TaskForces.Remove(convoy);
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(!ai.Tasks.OfType<EscortTask>().Any(t => t.MoverId == escortGroup.Id) && escortGroup.Mission?.Kind != MissionKind.Escort && sim.State.TaskForces.Contains(escortGroup),
                        $"over, the group free: {ai.TaskOf(escortGroup.Id)?.Describe(sim.State)}");
        }
    }

    // A red troop convoy at sea far out with its escort group 12 nm off, DESRON 15 meeting the convoy: the battle has the convoy's merchants
    // and its frigate, and the escort group (real ships that fight and can be sunk), the convoy withdrawing, the group escorting.
    public static void ABattleWithATroopConvoyHasItsEscorts()
    {
        CampaignSim sim = World();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce convoy = Troops(sim);
        convoy.Position = GeoPoint.Offset(AiInBattleTests.FarOut, 90, 70);
        convoy.PortId = null;
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce escortGroup = Group(sim, "red", "Escort Group", GeoPoint.Offset(convoy.Position, 60, 12), "wp_skr_krivak2", "wp_skr_krivak2");
        AiInBattleTests.Tasked(sim, escortGroup, new EscortTask { ConvoyId = convoy.Id, Escorting = true });
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, convoy), AiInBattleTests.Deploy(desron));
        List<BattleUnit> ofConvoy = plan.Units.Where(u => u.TaskForce == convoy).ToList();
        Assert.True(ofConvoy.Count == convoy.Ships.Count && ofConvoy.Any(u => u.Hull?.Id == convoy.Convoy.EscortId), $"the convoy and its frigate in the battle ({ofConvoy.Count} of {convoy.Ships.Count})");
        Assert.True(plan.Units.Count(u => u.TaskForce == escortGroup) == escortGroup.Ships.Count && plan.Units.Where(u => u.TaskForce == escortGroup).All(u => u.Intent == BattleIntent.Escort),
                    "its escort group in it, escorting");
        Assert.True(ofConvoy.Where(u => u.Hull?.Id != convoy.Convoy.EscortId).All(u => u.Intent == BattleIntent.Withdraw), "the merchants withdrawing");
    }

    // A save with a troop convoy at sea under its escort group: written and read the same; the loaded game has the convoy with its frigate,
    // the AI's escort task and the group's Escort mission on it, and the group sails on with it.
    public static void ASaveKeepsAnEscortedTroopConvoyAtSea()
    {
        CampaignSim sim = World();
        TaskForce convoy = Troops(sim);
        Group(sim, "red", "Escort Group", GeoPoint.Offset(convoy.Position, 100, 100), "wp_skr_krivak2", "wp_skr_krivak2", "wp_skr_krivak2");
        SideAiState ai = sim.AI.Memory("red");
        for (int i = 0; i < Commander.ConvoyEscortLosses; i++)
            ai.ConvoyLosses.Add(new ConvoyLoss { Lane = ConvoyLoss.LaneOf(convoy.Convoy), When = sim.State.Now.AddDays(-2 - i) });
        Plan(sim);
        TaskForce escortGroup = sim.State.TaskForces.First(x => x.Id == ai.Tasks.OfType<EscortTask>().First(e => e.ConvoyId == convoy.Id).MoverId);
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(escortGroup.Mission?.Kind == MissionKind.Escort && convoy.AtSea, "(escorted at sea)");
        CampaignDefinition definition = sim.State.Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "escorted" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        string rewritten = loaded == null ? "" : CampaignSave.Write(loaded, header);
        json = json.Replace(":-0.0,", ":0.0,").Replace(":-0.0}", ":0.0}");
        Assert.True(loaded != null && rewritten == json, $"round trip ({refused})");
        TaskForce kept = loaded.TaskForces.First(t => t.Id == convoy.Id), group = loaded.TaskForces.First(t => t.Id == escortGroup.Id);
        Assert.True(kept.Convoy.PoolName == convoy.Convoy.PoolName && EscortOf(kept)?.UnitIni == EscortOf(convoy).UnitIni && kept.Stations.ContainsKey(kept.Convoy.EscortId),
                    "the troop convoy with its frigate");
        Assert.True(loaded.AiSides["red"].Tasks.OfType<EscortTask>().Any(t => t.MoverId == group.Id && t.ConvoyId == kept.Id)
                    && group.Mission?.Kind == MissionKind.Escort && group.Mission.TargetId == kept.Id, "its escort task and mission kept");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.PendingEngagement = null;
        again.Advance(again.State.Now.AddMinutes(10));
        Assert.True(group.Mission?.Kind == MissionKind.Escort && group.Mission.TargetId == kept.Id && group.AtSea, "still escorting after the load");
    }
}
