using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.24.1, B4 and A1 to A4 (players: "good start, an empty mid game, and a late game that spams capital ships sent alone"): no lone
// surface ship on a mission, a capital ship only with escorts; capital ships limited to a share of the AI's warships; its
// ships arriving faster while it is weak; a floor of 20 warships; at least four groups out at sea.
internal static class LoneShipTests
{
    private static BaseDefinition Base(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    // A red group of `units` in port, full of fuel and weapons.
    private static TaskForce Group(CampaignSim sim, string name, string port, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "red", Nation = "Soviet", PortId = port, Position = sim.State.Position(Base(sim, port)) };
        foreach (string unit in units)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}", Fuel = 1 };
            foreach (var a in sim.Catalog.Ship(unit).Ammo)
                hull.Ammo[a.Key] = a.Value;
            group.Ships.Add(hull);
        }
        group.SpeedKnots = Logistics.SpeedOf(group, sim.Catalog);
        sim.State.TaskForces.Add(group);
        return group;
    }

    private static TaskForce AtSea(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        return group;
    }

    private static string[] Krivaks(int n) => Enumerable.Repeat("wp_skr_krivak2", n).ToArray();

    private static void Plan(CampaignSim sim)
    {
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
    }

    private static bool OnMission(AiTask t) =>
        t is InterceptTask { Homeward: false } or EscortTask || t is LaneTask { Kind: not null and not LaneTask.SubBlockade };

    // A convoy of the player's sailing from Yokosuka to Guam, 400 nm off Zhoushan, known to red (no fog of war).
    private static TaskForce Convoy(CampaignSim sim)
    {
        TaskForce convoy = sim.Supply.Sail("blue", Base(sim, "yokosuka"), Base(sim, "guam"), new BaseStock { ShipFuelT = 5000 });
        convoy.Position = GeoPoint.Offset(sim.State.Position(Base(sim, "zhoushan")), 100, 400);
        sim.Orders.SetCourse(convoy, sim.State.Position(Base(sim, "guam")), append: false);
        return convoy;
    }

    private static CampaignSim Open() => TestWorld.NewSim(c =>
    {
        c.fogOfWar = false;
        c.Base("yokosuka").depot = true;
    });

    // No lone surface ship raids a convoy: one alone 100 nm from it is left be (and goes home to join a group); a pair there is
    // sent.
    public static void ALoneShipIsNeverSentToRaid()
    {
        CampaignSim sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        TaskForce convoy = Convoy(sim);
        SideAiState ai = sim.AI.Memory("red");
        TaskForce lone = AtSea(sim, Group(sim, "Lone", "shanghai", Krivaks(1)), GeoPoint.Offset(convoy.Position, 270, 100));
        Plan(sim);
        Assert.True(!ai.Tasks.OfType<InterceptTask>().Any(t => t.MoverId == lone.Id), "a lone Krivak does not raid: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
        Assert.True(ai.TaskOf(lone.Id) is ReturnTask, $"it goes home to join a group ({ai.TaskOf(lone.Id)?.Describe(sim.State)})");
        TaskForce pair = AtSea(sim, Group(sim, "Pair", "shanghai", Krivaks(2)), GeoPoint.Offset(convoy.Position, 270, 100));
        Plan(sim);
        InterceptTask raid = ai.Tasks.OfType<InterceptTask>().FirstOrDefault(t => t.TargetId == convoy.Id);
        Assert.True(raid != null && raid.MoverId == pair.Id, "two Krivaks do: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
    }

    // No lone surface ship scouts: with only a lone ship in port red sends no scout; with a pair it does.
    public static void ALoneShipIsNeverSentToScout()
    {
        CampaignSim sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        sim.State.Squadrons.RemoveAll(s => s.SideId == "red");
        SideAiState ai = sim.AI.Memory("red");
        Group(sim, "Lone", "vladivostok", Krivaks(1));
        Plan(sim);
        Assert.True(!ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Scout), "no scout of one ship: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
        TaskForce pair = Group(sim, "Pair", "bolshoy_kamen", Krivaks(2));
        Plan(sim);
        LaneTask scout = ai.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.Scout);
        Assert.True(scout != null && scout.MoverId == pair.Id, "two ships scout: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
    }

    // A capital ship sails only with at least two escorts: with one it goes home (or waits in port); with two it may sail.
    public static void ACapitalShipNeedsTwoEscorts()
    {
        CampaignSim sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        SideAiState ai = sim.AI.Memory("red");
        GeoPoint sea = GeoPoint.Offset(sim.State.Position(Base(sim, "vladivostok")), 150, 150);
        Assert.True(Commander.RoleOf(sim.State, sim.Catalog, "usn_cvn_nimitz") == Commander.ShipRole.Capital, "(the test world's capital ship)");
        TaskForce thin = AtSea(sim, Group(sim, "Thin", "vladivostok", "usn_cvn_nimitz", "wp_skr_krivak2"), sea);
        TaskForce full = AtSea(sim, Group(sim, "Full", "vladivostok", "usn_cvn_nimitz", "wp_skr_krivak2", "wp_skr_krivak2"), GeoPoint.Offset(sea, 90, 200));
        Plan(sim);
        Assert.True(ai.TaskOf(thin.Id) is ReturnTask, $"a capital ship with one escort goes home ({ai.TaskOf(thin.Id)?.Describe(sim.State)})");
        Assert.True(ai.TaskOf(full.Id) is not ReturnTask, $"with two it may sail ({ai.TaskOf(full.Id)?.Describe(sim.State)})");
        // In port the thin group is put on no patrol (A4: fewer than four groups out).
        sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        ai = sim.AI.Memory("red");
        TaskForce thinPort = Group(sim, "Thin", "vladivostok", "usn_cvn_nimitz", "wp_skr_krivak2");
        Plan(sim);
        Assert.True(ai.TaskOf(thinPort.Id) == null, $"a capital ship and one escort wait in port ({ai.TaskOf(thinPort.Id)?.Describe(sim.State)})");
    }

    // A lone ship in one port sails for another where a lone ship waits (the one with the lower id), to make a group: it does not wait
    // for ever.
    public static void LoneShipsInDifferentPortsJoinUp()
    {
        CampaignSim sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        SideAiState ai = sim.AI.Memory("red");
        TaskForce first = Group(sim, "First", "vladivostok", Krivaks(1)), second = Group(sim, "Second", "bolshoy_kamen", Krivaks(1));
        Plan(sim);
        Assert.True(ai.TaskOf(second.Id) is RegroupTask { PortId: "vladivostok" } && ai.TaskOf(first.Id) == null,
            $"the later one sails to the earlier: {string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))}");
    }

    // Over a day and a half of planning no red surface group of one ship is on a mission (a chase, a box, a convoy's escort),
    // whatever the campaign sets in motion.
    public static void NoLoneShipIsEverOnAMission()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState red = sim.AI.Memory("red");
        for (int hour = 0; hour < 36; hour++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(1));
            foreach (AiTask task in red.Tasks.Where(OnMission))
            {
                TaskForce group = sim.State.TaskForces.FirstOrDefault(t => t.Id == task.MoverId);
                if (group == null || group.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)))
                    continue;
                Assert.True(group.Ships.Count >= 2, $"hour {hour}: {task.Describe(sim.State)} with one ship");
            }
        }
    }

    // ((Rework P2: the AI no longer builds ships or aircraft) A1's two capital ships of a class, the four days after one is lost,
    // A2's build times, A3's free floor of twenty and the cap on the player's fleet went with the AI's orders, and their tests with them.)

    // A4: at least four surface groups (two ships or more) on missions, weak or not, when it has them. (Counted as the AI counts them,
    // Commander.GroupsOnMission: a blockade, a patrol, a chase, a scout, a coastal patrol; the plan may also start a real mission.)
    public static void FourGroupsAreKeptAtSea()
    {
        string[] ports = { "vladivostok", "bolshoy_kamen", "petropavlovsk", "cam_ranh", "shanghai", "zhanjiang" };
        Assert.True(Commander.MinSortieGroups == 4, "four");
        int Out(CampaignSim s) => s.AI.Commander.GroupsOnMission(s.AI.View("red"), s.AI.Memory("red"));
        // Six pairs in port: four are out, two stay.
        CampaignSim sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        SideAiState ai = sim.AI.Memory("red");
        foreach (string port in ports)
            Group(sim, "Pair " + port, port, Krivaks(2));
        Plan(sim);
        Assert.True(Out(sim) == 4 && ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Sortie), $"four groups out of six ({Out(sim)}): " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
        // Another plan sends no more.
        Plan(sim);
        Assert.True(Out(sim) == 4, $"still four ({Out(sim)})");
        // Three pairs only: all three; and a lone ship and a thin capital group stay in port.
        sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        ai = sim.AI.Memory("red");
        foreach (string port in ports.Take(3))
            Group(sim, "Pair " + port, port, Krivaks(2));
        TaskForce lone = Group(sim, "Lone", "cam_ranh", Krivaks(1));
        TaskForce thin = Group(sim, "Thin", "shanghai", "usn_cvn_nimitz", "wp_skr_krivak2");
        Plan(sim);
        Assert.True(Out(sim) == 3 && ai.TaskOf(lone.Id) is null or RegroupTask && ai.TaskOf(thin.Id) == null,
            $"three pairs out ({Out(sim)}), the lone ship only sails to join the thin capital group, which stays: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
        // Two groups already out on missions: two more.
        sim = Open();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        ai = sim.AI.Memory("red");
        List<TaskForce> sea = ports.Take(2).Select(p => AtSea(sim, Group(sim, "Out " + p, p, Krivaks(2)), GeoPoint.Offset(sim.State.Position(Base(sim, p)), 150, 100))).ToList();
        foreach (TaskForce group in sea)
            ai.Tasks.Add(new LaneTask { Id = sim.State.NextId(), MoverId = group.Id, Kind = LaneTask.Blockade, Lane = "blockade:test" + group.Id, Name = "test", Center = group.Position, Since = sim.State.Now, Plotted = true });
        foreach (string port in ports.Skip(2))
            Group(sim, "Pair " + port, port, Krivaks(2));
        Plan(sim);
        Assert.True(Out(sim) == 4, $"two more out ({Out(sim)}): " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
    }
}
