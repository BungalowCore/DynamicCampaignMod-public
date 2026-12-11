using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Naval assault (0.20: the player needs 5 battalions to capture a port and 15 to capture a depot; the force must
// reach the port within 20 nm and stay there for 4 h, then the port is captured; defensive troops are not
// considered; battalions always part of the ship): Invasions.Hold, Missions.Invade. ((Rework G3b: the requirement
// for ports removed, in the classic rules too) The player's landing carries any battalions and fights
// ashore on every save, these classic test worlds too; the 4 h hold is an older save's hold under way only, and the AI's.)
internal static class AssaultTests
{
    // The test world with lift (a Tarawa 3, an Austin 2, a Newport 1: ARG Tarawa at White Beach carries 6), Red's groups
    // at sea gone and its planning frozen (no contacts, no AI landings).
    private static (CampaignSim Sim, TaskForce Arg) World(System.Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
            edit?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        return (sim, sim.State.TaskForces.First(t => t.Name == "ARG Tarawa"));
    }

    private static void Run(CampaignSim sim, double hours)
    {
        System.DateTime until = sim.State.Now.AddHours(hours);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
    }

    // Six battalions make for Fuzhou on the classic rules (an older save's): the group sails out of port for it and, within 20 nm,
    // its battalions fight ashore (a battle ashore's contact), no hold. (Rework G3b: "remove it".)
    public static void OurLandingFightsAshoreOnAnOlderSave()
    {
        var (sim, arg) = World();
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        Assert.True(!sim.State.NewRules && sim.Invasions.AshoreRules("blue"), "(the classic rules: the battle ashore all the same)");
        Assert.True(sim.Invasions.Battalions(arg) == 6 && sim.Invasions.Required("blue", fuzhou) == 1 && sim.Invasions.RequiredText("blue", fuzhou) == "any battalions",
            "(six battalions; a port needs any)");
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null && arg.AtSea && arg.Mission?.Kind == MissionKind.Invade, "under way");
        Assert.True(sim.Missions.Describe(arg) == "sailing to invade Fuzhou", sim.Missions.Describe(arg));
        bool ashore = false;
        for (int step = 0; step < 6 * 72 && !ashore; step++)
        {
            Run(sim, 1.0 / 6);
            ashore = sim.State.PendingEngagement?.Landing is Landing { Ashore: true } l && l.BaseId == "fuzhou";
            Assert.True(arg.Mission?.HoldSince == null, "never a hold");
        }
        Assert.True(ashore && GeoPoint.DistanceNm(arg.Position, sim.State.Position(fuzhou)) <= Invasions.InvadeNm, "within 20 nm, the battle ashore's contact");
    }

    // An older save's hold already under way off Fuzhou finishes as it began: four hours on, it is ours.
    public static void AHoldUnderWayStillTakesThePort()
    {
        var (sim, arg) = World();
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        arg.PortId = null;
        arg.Position = GeoPoint.Offset(sim.State.Position(fuzhou), 90, 10);
        arg.Route.Clear();
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "(under way)");
        System.DateTime since = sim.State.Now;
        arg.Mission.HoldSince = since;
        sim.State.AssaultsMet.Add($"{arg.Id}>fuzhou");
        for (int step = 0; step < 6 * 8 && sim.State.OwnerOf("fuzhou") == "red"; step++)
            Run(sim, 1.0 / 6);
        Assert.True(sim.State.OwnerOf("fuzhou") == "blue" && (sim.State.Now - since).TotalHours >= Invasions.InvadeHours - 0.01,
            $"Fuzhou ours four hours after the hold began ({since} to {sim.State.Now})");
        Assert.True(arg.Mission == null && sim.State.Messages.Any(m => m.Text == "Fuzhou is ours."), "told; the mission over");
    }

    // What it takes: any battalions for a port or a depot (rework G3b); never an air base, nor a port of ours.
    public static void TheInvasionsRequirements()
    {
        var (sim, arg) = World(c => c.Base("xiamen").depot = true);
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou"), xiamen = sim.State.Definition.Base("xiamen");
        Assert.True(sim.Invasions.AssaultRefused(arg, xiamen) == null, "a depot: any battalions");
        arg.Ships.RemoveAll(s => s.UnitIni == "usn_lha_tarawa" || s.UnitIni == "usn_lpd_austin");
        Assert.True(sim.Invasions.Battalions(arg) == 1 && sim.Invasions.AssaultRefused(arg, fuzhou) == null, "one battalion: enough to try");
        arg.Ships.RemoveAll(s => s.UnitIni == "usn_lst_newport");
        Assert.True(sim.Missions.Invade(arg, fuzhou) is string none && none.Contains("carries no battalions"), "none: refused");
        Assert.True(sim.Missions.Invade(arg, sim.State.Definition.Base("keelung")) != null, "not a port of ours");
        // (An airfield its port supplies falls with the port; one with no port, an island's, is invaded itself: 0.21.)
        var supplied = new BaseDefinition { id = "supplied_strip", name = "Supplied Strip", side = "red", kind = BaseKind.AirBase, port = "fuzhou" };
        sim.State.Definition.bases.Add(supplied);
        sim.State.BaseOwner[supplied.id] = "red";
        Assert.True(!sim.Invasions.Invadable(supplied, "blue"), "not an airfield with a port");
        var island = new BaseDefinition { id = "island_strip", name = "Island Strip", side = "red", kind = BaseKind.AirBase };
        sim.State.Definition.bases.Add(island);
        sim.State.BaseOwner[island.id] = "red";
        Assert.True(sim.Invasions.Invadable(island, "blue"), "an island airfield with no port");
    }

    // A course from the map ends it; out of reach it sails back for it; ships lost until it carries none end it.
    public static void AnInvasionCanBeBrokenOff()
    {
        var (sim, arg) = World();
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        GeoPoint off = GeoPoint.Offset(sim.State.Position(fuzhou), 90, 10);
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "(under way)");
        arg.Position = off;
        arg.Route.Clear();
        Run(sim, 1);
        Assert.True(arg.Mission?.Kind == MissionKind.Invade && arg.Mission.HoldSince == null, "(there, for the battle ashore: no hold)");
        arg.Position = GeoPoint.Offset(sim.State.Position(fuzhou), 90, 40);
        arg.Route.Clear();
        // (0.22: the hold's contact with Fuzhou's defence, or the boats it sortied, may wait: passed over, as Run does.)
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(arg.Mission?.Kind == MissionKind.Invade && arg.Mission.HoldSince == null && arg.Route.Count > 0, "out of reach: back to it");
        arg.Position = off;
        arg.Route.Clear();
        Run(sim, 0.5);
        arg.Ships.RemoveAll(s => s.UnitIni == "usn_lha_tarawa" || s.UnitIni == "usn_lpd_austin" || s.UnitIni == "usn_lst_newport");
        Run(sim, 0.2);
        Assert.True(arg.Mission == null && sim.State.OwnerOf("fuzhou") == "red" && sim.State.Messages.Any(m => m.Text.Contains("gives up the landing at Fuzhou")), "short of battalions: over");
        var (again, arg2) = World();
        Assert.True(again.Missions.Invade(arg2, again.State.Definition.Base("fuzhou")) == null, "(under way)");
        Assert.True(again.Missions.Course(arg2, GeoPoint.Offset(arg2.Position, 0, 30), append: false) == null && arg2.Mission == null, "a course ends it");
    }
}
