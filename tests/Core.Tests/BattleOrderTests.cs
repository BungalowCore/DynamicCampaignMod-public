using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The AI's groups with no business fighting break away in a battle (0.20, Sim/BattleOrders: retreat only applies to
// the AI, the player controls his ships; 0.20.1: lone ships in transit, convoys, groups heading home, scouts): no
// attacks on ships of their own, and off for a retreat point away from us once the AI knows we are there.
internal static class BattleOrderTests
{
    private static TaskForce TaskForce(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The Frunze Group (red) at OpenSea under `redRules`, our Escort Flotilla 3 (`blueRules`) 60 nm south of it; the battle.
    private static (BattlePlan Plan, TaskForce Frunze, TaskForce Flotilla) Battle(Rules redRules, Rules blueRules)
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce frunze = TaskForce(sim, "Frunze Group");
        TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
        foreach (TaskForce t in new[] { frunze, flotilla }.Where(t => !t.AtSea))
            Assert.True(sim.Orders.Sortie(t) == null, $"(to sea: {t.Name})");
        frunze.Position = OpenSea;
        flotilla.Position = GeoPoint.Offset(OpenSea, 180, 60);
        // (No AI task nor course of its own: only its rules decide.)
        frunze.Route.Clear();
        frunze.DestinationPortId = null;
        foreach (SideAiState ai in sim.State.AiSides.Values)
            ai.Tasks.RemoveAll(task => task.MoverId == frunze.Id);
        frunze.Rules = redRules;
        flotilla.Rules = blueRules;
        var engagement = new Engagement { Id = 77, Point = GeoPoint.Midpoint(frunze.Position, flotilla.Position), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(flotilla);
        engagement.Contacts.Add(frunze);
        var deployment = new Deployment();
        deployment.TaskForces.Add(flotilla);
        return (sim.Battles.Plan(engagement, deployment), frunze, flotilla);
    }

    // An AI group under Avoid contact: no surface attacks of its own, and it retreats, (0.23) every ship of it for its group's
    // anchor, where its leader's way out ends: on open water, away from us, out of the fight (beyond where it counts as gone from
    // each of our units).
    public static void AiGroupUnderAvoidContactBreaksAway()
    {
        var (plan, frunze, flotilla) = Battle(Rules.AvoidContact, Rules.EngageAll);
        List<BattleUnit> red = plan.Units.Where(u => u.TaskForce == frunze).ToList();
        List<BattleUnit> blue = plan.Units.Where(u => u.TaskForce == flotilla).ToList();
        Assert.True(red.Count > 0 && blue.Count > 0, "(both groups in the battle)");
        Assert.True(red.All(u => u.Retreats), "the Frunze Group retreats");
        Assert.True(plan.Units.Where(u => u.SideId == "blue").All(u => !u.Retreats && u.Anchor == null), "our units get no such orders");
        BattleUnit leader = red.OrderBy(u => u.ShipIndex).First();
        Assert.True(leader.Loop == null && leader.Path?.Count > 0 && red.All(u => u.Anchor is GeoPoint a && a.Equals(leader.Path[leader.Path.Count - 1]) && u.Run == null),
                    "every ship for the end of its leader's way out");
        GeoPoint point = leader.Anchor.Value;
        var redMiddle = new GeoPoint(red.Average(u => u.Position.Lat), red.Average(u => u.Position.Lon));
        var blueMiddle = new GeoPoint(blue.Average(u => u.Position.Lat), blue.Average(u => u.Position.Lon));
        double started = blue.Min(b => GeoPoint.DistanceNm(b.Position, leader.Position));
        Assert.True(TestWorld.Nav.IsOpenWater(point), "on open water");
        Assert.True(blue.All(b => GeoPoint.DistanceNm(b.Position, point) >= Math.Max(BattleExit.GoneNm, started + BattleExit.DrawnOffMarginNm)), "out of the fight");
        Assert.True(GeoPoint.DistanceNm(blueMiddle, point) > GeoPoint.DistanceNm(blueMiddle, redMiddle), "further from us than it was");
    }

    // The player's groups are the player's (the player controls his ships): under Avoid contact, no orders, no retreat point.
    public static void PlayerGroupUnderAvoidContactIsLeftToThePlayer()
    {
        var (plan, frunze, _) = Battle(Rules.EngageAll, Rules.AvoidContact);
        Assert.True(plan.Units.Where(u => u.SideId == "blue").All(u => !u.Retreats), "our units are not ordered off");
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => !u.Retreats), "nor is the Frunze Group, engaging");
    }

    // A convoy's merchants run their own way (Battles.Scatter), whatever their group's rules; land units never move.
    public static void OnlyShipsAndSubmarinesUnderAvoidContactRetreat()
    {
        var avoiding = new TaskForce { Rules = Rules.AvoidContact };
        Assert.True(BattleOrders.Runs(new BattleUnit { TaskForce = avoiding, Kind = BattleUnitKind.Ship }, null), "a ship");
        Assert.True(BattleOrders.Runs(new BattleUnit { TaskForce = avoiding, Kind = BattleUnitKind.Submarine }, null), "a submarine");
        Assert.True(!BattleOrders.Runs(new BattleUnit { TaskForce = avoiding, Kind = BattleUnitKind.Ship, FleeWay = new List<GeoPoint> { OpenSea } }, null), "not a merchant that scatters");
        Assert.True(!BattleOrders.Runs(new BattleUnit { TaskForce = new TaskForce(), Kind = BattleUnitKind.Ship }, null), "not a group engaging");
        Assert.True(!BattleOrders.Runs(new BattleUnit { Kind = BattleUnitKind.Land }, null), "not a base's defences");
        // A convoy's escort runs; its merchants keep their scatter.
        var convoy = new TaskForce { Convoy = new Convoy() };
        Assert.True(BattleOrders.Runs(new BattleUnit { TaskForce = convoy, Kind = BattleUnitKind.Ship }, null), "a convoy's escort");
        Assert.True(!BattleOrders.Runs(new BattleUnit { TaskForce = convoy, Kind = BattleUnitKind.Ship, FleeWay = new List<GeoPoint> { OpenSea } }, null), "a convoy's merchant scatters");
    }

    private static TaskForce Group(int ships, bool route = false, string port = null)
    {
        var group = new TaskForce { DestinationPortId = port };
        for (int i = 0; i < ships; i++)
            group.Ships.Add(new Hull { Id = i + 1, UnitIni = "usn_ff_knox" });
        if (route)
            group.Route.Add(new RoutePoint { Point = OpenSea });
        return group;
    }

    // Which AI groups break away (0.20.1): lone ships in transit, convoys, groups heading home, scouts (and any under
    // Avoid contact); not a group on a mission against us.
    public static void GroupsWithNoBusinessFightingBreakAway()
    {
        Assert.True(BattleOrders.Why(Group(1), new RegroupTask()) == BreakAway.LoneShipInTransit, "a lone ship sailing to join a group");
        Assert.True(BattleOrders.Why(Group(1, route: true), null) == BreakAway.LoneShipInTransit, "a lone ship on a course of no task");
        Assert.True(BattleOrders.Why(Group(1), new ReturnTask { PortId = "yokosuka" }) == BreakAway.LoneShipInTransit, "a lone ship called in to a port");
        Assert.True(BattleOrders.Why(new TaskForce { Convoy = new Convoy() }, null) == BreakAway.Convoy, "a convoy");
        Assert.True(BattleOrders.Why(Group(3), new ReturnTask()) == BreakAway.HeadingHome, "a group returning to base");
        Assert.True(BattleOrders.Why(Group(3), new StationTask { Homeward = true }) == BreakAway.HeadingHome, "a group leaving its station for port");
        Assert.True(BattleOrders.Why(Group(3), new InterceptTask { Homeward = true }) == BreakAway.HeadingHome, "a chase given up for port");
        Assert.True(BattleOrders.Why(Group(3), new InvasionTask { Homeward = true }) == BreakAway.HeadingHome, "a landing force going home");
        Assert.True(BattleOrders.Why(Group(3, route: true, port: "yokosuka"), null) == BreakAway.HeadingHome, "a group sailing into port of no task");
        Assert.True(BattleOrders.Why(Group(3), new LaneTask { Kind = LaneTask.Scout }) == BreakAway.Scout, "a scout");
        Assert.True(BattleOrders.Why(Group(3), null) == null, "a group holding where it is");
        Assert.True(BattleOrders.Why(Group(3), new InterceptTask()) == null, "a group chasing one of ours stays and fights");
        Assert.True(BattleOrders.Why(Group(1), new InterceptTask()) == null, "a lone ship chasing one of ours stays and fights");
        Assert.True(BattleOrders.Why(Group(3), new LaneTask { Kind = LaneTask.Blockade }) == null, "a blockade stays");
        Assert.True(BattleOrders.Why(Group(3), new StationTask()) == null, "a group on station stays");
    }

    // (0.23, the audit's battle orders, the recommended ones) What each AI group does in a battle, from its
    // campaign task: a chase attacks; station, patrol and every box hold; an escort escorts, a landing lands; one called in to a
    // port, joining a group or on a course of no task is in transit; every group that breaks away withdraws. Blockades, hunts and
    // a surface group's approaches charge once their side detects us; lanes, coastal patrols and submarines' boxes don't.
    // Submarines go slow.
    public static void EachTaskHasItsBattleOrders()
    {
        TaskForce avoiding = Group(3);
        avoiding.Rules = Rules.AvoidContact;
        var cases = new (TaskForce Group, AiTask Task, BattleIntent Intent, string What)[]
        {
            (Group(3), new InterceptTask(), BattleIntent.Attack, "a chase"),
            (Group(1), new InterceptTask(), BattleIntent.Attack, "a lone ship's chase"),
            (Group(3), new InterceptTask { Homeward = true }, BattleIntent.Withdraw, "a chase given up for port"),
            (avoiding, new InterceptTask(), BattleIntent.Withdraw, "a chase under Avoid contact"),
            (Group(3), new StationTask(), BattleIntent.Hold, "on station"),
            (Group(3), new StationTask { Guard = true }, BattleIntent.Hold, "a depot's guard"),
            (Group(3), new StationTask { Homeward = true }, BattleIntent.Withdraw, "leaving its station for port"),
            (Group(3), new PatrolTask(), BattleIntent.Hold, "on patrol"),
            (Group(3), new PatrolTask { Resupplying = true }, BattleIntent.Withdraw, "a patrol going in to resupply"),
            (Group(2), new LaneTask(), BattleIntent.Hold, "on a lane"),
            (Group(3), new LaneTask { Kind = LaneTask.Blockade }, BattleIntent.Hold, "a blockade"),
            (Group(2), new LaneTask { Kind = LaneTask.SubBlockade }, BattleIntent.Hold, "a submarine blockade"),
            (Group(3), new LaneTask { Kind = LaneTask.Approach }, BattleIntent.Hold, "the approaches to a port"),
            (Group(3), new LaneTask { Kind = LaneTask.Hunt }, BattleIntent.Hold, "a hunt"),
            (Group(3), new LaneTask { Kind = LaneTask.Coastal }, BattleIntent.Hold, "a coastal patrol"),
            (Group(3), new LaneTask { Kind = LaneTask.Scout }, BattleIntent.Withdraw, "a scout"),
            (Group(3), new EscortTask(), BattleIntent.Escort, "escorting a convoy"),
            (Group(3), new InvasionTask(), BattleIntent.Land, "a landing"),
            (Group(3), new InvasionTask { Homeward = true }, BattleIntent.Withdraw, "a landing going home"),
            (Group(3), new ReturnTask { PortId = "yokosuka" }, BattleIntent.Transit, "called in to a port"),
            (Group(1), new ReturnTask { PortId = "yokosuka" }, BattleIntent.Withdraw, "a lone ship called in to a port"),
            (Group(3), new ReturnTask(), BattleIntent.Withdraw, "returning to base"),
            (Group(2), new RegroupTask(), BattleIntent.Transit, "sailing to join a group"),
            (Group(1), new RegroupTask(), BattleIntent.Withdraw, "a lone ship sailing to join a group"),
            (Group(3), null, BattleIntent.Hold, "no task, no course"),
            (Group(3, route: true), null, BattleIntent.Transit, "a course of no task"),
            (Group(3, route: true, port: "yokosuka"), null, BattleIntent.Withdraw, "a course into port of no task"),
            (Group(1, route: true), null, BattleIntent.Withdraw, "a lone ship on a course of no task"),
            (new TaskForce { Convoy = new Convoy() }, null, BattleIntent.Withdraw, "a convoy"),
        };
        foreach (var (group, task, intent, what) in cases)
            Assert.True(BattleOrders.Intent(group, task) == intent, $"{what}: {BattleOrders.Intent(group, task)}, expected {intent}");

        foreach (string kind in new[] { LaneTask.Blockade, LaneTask.Hunt, LaneTask.Approach })
            Assert.True(BattleOrders.Charges(Group(3), new LaneTask { Kind = kind }, submarines: false) && !BattleOrders.Charges(Group(2), new LaneTask { Kind = kind }, submarines: true),
                        $"{kind}: it charges, not submarines");
        foreach (string kind in new[] { null, LaneTask.SubBlockade, LaneTask.Coastal, LaneTask.Scout })
            Assert.True(!BattleOrders.Charges(Group(3), new LaneTask { Kind = kind }, submarines: false), $"{kind ?? "a lane"}: no charge");
        Assert.True(!BattleOrders.Charges(Group(3), new StationTask(), false) && !BattleOrders.Charges(Group(3), new PatrolTask(), false) && !BattleOrders.Charges(Group(3), null, false),
                    "on station, on patrol, no task: no charge");
        Assert.True(!BattleOrders.Charges(avoiding, new LaneTask { Kind = LaneTask.Blockade }, false), "a blockade under Avoid contact withdraws");

        Assert.True(BattleOrders.TelegraphOf(BattleIntent.Attack, false) == 4 && BattleOrders.TelegraphOf(BattleIntent.Hold, false) == 3
                    && BattleOrders.TelegraphOf(BattleIntent.Withdraw, false) == 3, "ships: Ahead Full to attack, else Ahead Standard");
        Assert.True(BattleOrders.TelegraphOf(BattleIntent.Hold, true) == 1 && BattleOrders.TelegraphOf(BattleIntent.Transit, true) == 2
                    && BattleOrders.TelegraphOf(BattleIntent.Attack, true) == 2, "submarines: Ahead Slow holding, Ahead Half on their way");
    }

    // (0.23: ships should not run aground in the first place) Two enemy groups going home, one either side of
    // DESRON 15 in open sea: each has an anchor of its own, where its own leader's way out ends, on open water out of the fight
    // from each of our units; not one point for both (the one before 0.23 lay beyond their middle, by DESRON 15). Our forces split,
    // a group west of the eastern runner and one north of it: its anchor clears both.
    public static void EachRunningGroupHasItsOwnAnchor()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce east = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 50));
        TaskForce west = AiInBattleTests.AtSea(sim, "North Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 270, 50));
        foreach (TaskForce group in new[] { east, west })
            AiInBattleTests.Tasked(sim, group, new DynamicCampaignMod.Core.AI.ReturnTask());
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, east, west), AiInBattleTests.Deploy(desron));
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList();
        var anchors = new List<GeoPoint>();
        foreach (TaskForce group in new[] { east, west })
        {
            List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == group).ToList();
            BattleUnit leader = AiInBattleTests.LeaderOf(plan, group);
            Assert.True(ships.Count > 0 && ships.All(u => u.Retreats) && leader.Loop == null && leader.Path?.Count > 0, $"{group.Name}: (in the battle, going home)");
            GeoPoint end = leader.Path[leader.Path.Count - 1];
            Assert.True(ships.Where(u => u.Kind == BattleUnitKind.Ship).All(u => u.Anchor is GeoPoint a && a.Equals(end)), $"{group.Name}: its ships for the end of its leader's way out");
            double started = ours.Min(o => GeoPoint.DistanceNm(o.Position, leader.Position));
            Assert.True(TestWorld.Nav.IsOpenWater(end) && ours.All(o => GeoPoint.DistanceNm(o.Position, end) >= Math.Max(BattleExit.GoneNm, started + BattleExit.DrawnOffMarginNm)),
                        $"{group.Name}: on open water, out of the fight ({ours.Min(o => GeoPoint.DistanceNm(o.Position, end)):0} nm from the nearest of ours)");
            anchors.Add(end);
        }
        Assert.True(GeoPoint.DistanceNm(anchors[0], anchors[1]) > 2 * BattleExit.GoneNm
                    && GeoPoint.DistanceNm(anchors[0], GeoPoint.Offset(AiInBattleTests.FarOut, 90, 100)) < GeoPoint.DistanceNm(anchors[0], GeoPoint.Offset(AiInBattleTests.FarOut, 270, 100)),
                    $"an anchor each, on its own side ({GeoPoint.DistanceNm(anchors[0], anchors[1]):0} nm apart)");

        TaskForce north = AiInBattleTests.AtSea(sim, "Escort Flotilla 2", GeoPoint.Offset(east.Position, 0, 80));
        var split = new Deployment();
        split.TaskForces.Add(desron);
        split.TaskForces.Add(north);
        plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, east, north), split);
        BattleUnit runner = AiInBattleTests.LeaderOf(plan, east);
        ours = plan.Units.Where(u => u.SideId == "blue").ToList();
        double from = ours.Min(o => GeoPoint.DistanceNm(o.Position, runner.Position));
        Assert.True(runner.Anchor is GeoPoint anchor && ours.All(o => GeoPoint.DistanceNm(o.Position, anchor) >= Math.Max(BattleExit.GoneNm, from + BattleExit.DrawnOffMarginNm)),
                    $"our forces split: out of the fight from each group ({string.Join(" and ", new[] { desron, north }.Select(t => $"{GeoPoint.DistanceNm(AiInBattleTests.LeaderOf(plan, t).Position, runner.Anchor ?? runner.Position):0} nm"))})");
    }
}
