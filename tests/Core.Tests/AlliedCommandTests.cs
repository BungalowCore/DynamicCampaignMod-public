using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;
using AirMission = DynamicCampaignMod.Core.AI.AirMission;

// (Allied battle AI, package 2, the Core half) The battle AI leads the allied side: the groups under other
// commanders get battle orders from THEIR campaign orders as their mission is settled (Core/Sim/BattleOrders.Allies, BattleSides.Settle),
// measured from the enemy and never from the player; their mission is written with their way and no classic trigger; the orders come off
// again; the commander's picture for the allied key (Core/BattleAI/BattlePictures.Of) holds its own groups, the enemy only as contacts
// and the player's units as friends; every planner plans for it and none ever names a friend; a friend in reach counts in its odds; the
// enemy's pictures and plans do not care who commands our ships.
internal static class AlliedCommandTests
{
    // In the Sea of Japan, deep water all round (AlliedSideTests' place).
    private static readonly GeoPoint Point = new GeoPoint(41.5, 137.5);
    private const string Blue = "blue", Red = "red";
    private static readonly string Key = BattleSides.AlliedKey(Blue);

    // A Captain's battle with the fog off: Escort Flotilla 3 (another commander's: allied) at Point, DESRON 15 (his post) 30 nm west-south-
    // west of it, the Frunze Group (on station) 60 nm east. The enemy on one side of the allies, the player on the other: what is
    // measured from the enemy and what from the player are told apart.
    private sealed class Scene
    {
        public CampaignSim Sim;
        public TaskForce Desron, Flotilla, Frunze;
        public CampaignState State => Sim.State;
    }

    private static Scene Captain()
    {
        CampaignSim sim = AlliedSideTests.World();
        sim.State.Definition.fogOfWar = false;
        var scene = new Scene
        {
            Sim = sim, Flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", Point), Desron = AiInBattleTests.AtSea(sim, "DESRON 15", GeoPoint.Offset(Point, 250, 30)),
            Frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 60)),
        };
        AlliedSideTests.Post(sim, sim.State.Command.NodeOf(scene.Desron.Id));
        AiInBattleTests.Tasked(sim, scene.Frunze, new StationTask { Point = scene.Frunze.Position });
        return scene;
    }

    // The battle's plan with `more` of ours deployed beside the two, as PLAY BATTLE has it before its mission is written; not settled.
    private static BattlePlan Planned(Scene s, Action<Deployment> edit = null, params TaskForce[] more)
    {
        var deployment = new Deployment();
        foreach (TaskForce group in new[] { s.Desron, s.Flotilla }.Concat(more))
            deployment.TaskForces.Add(group);
        edit?.Invoke(deployment);
        return s.Sim.Battles.Plan(AiInBattleTests.Meet(s.Sim, null, new Mover[] { s.Desron, s.Frunze, s.Flotilla }.Concat(more).ToArray()), deployment);
    }

    // That plan settled for its mission, the battle AI on: the allied groups with their battle orders.
    private static BattlePlan Settled(Scene s, Action<Deployment> edit = null, params TaskForce[] more)
    {
        BattlePlan plan = Planned(s, edit, more);
        BattleSides.Settled settled = BattleSides.Settle(s.Sim, plan, battleAi: true, () => true);
        Assert.True(settled.Allied && settled.Units == plan.Units.Count(u => u.Allied) && settled.Units > 0, "(an allied side)");
        return plan;
    }

    // The flotilla's campaign orders cleared: no mission, no task of its commander's, no course, its rules as they were.
    private static void NoOrders(Scene s, TaskForce group = null)
    {
        group ??= s.Flotilla;
        group.Mission = null;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.Rules = Rules.EngageAll;
        s.State.Command.Memory?.Tasks.RemoveAll(t => t.MoverId == group.Id);
    }

    private static void Commanding(Scene s, AiTask task)
    {
        s.State.Command.Memory ??= new SideAiState { SideId = Blue };
        task.Since = s.State.Now;
        s.State.Command.Memory.Tasks.Add(task);
    }

    private static List<BattleUnit> Of(BattlePlan plan, TaskForce group) => plan.Units.Where(u => u.TaskForce == group).ToList();

    private static BattleUnit Leader(BattlePlan plan, TaskForce group) => AiInBattleTests.LeaderOf(plan, group);

    private static double Turned(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

    // What a unit's battle orders are, in a line: every field Plot, Give and the allies' orders may set.
    private static string OrdersOf(BattleUnit u)
    {
        string Way(List<GeoPoint> way) => way == null ? "-" : string.Join(">", way.Select(p => $"{p.Lat:R},{p.Lon:R}"));
        return $"{u.Tag} {u.Intent} {u.Charges} {u.Telegraph} {u.LoopTelegraph} {u.Radars} {u.Silent} {u.Retreats} {u.Anchor} {u.Blind} {u.LoopNm:R} {u.MissionType} "
               + $"{u.Waypoint} {u.Station?.Right:R}/{u.Station?.Ahead:R} {u.OffStation} {Way(u.Path)} {Way(u.Loop)} {Way(u.Charge)} {Way(u.Run)}";
    }

    // --- 1. Battle orders from the allies' own campaign orders ---------------------------------------------------------------------

    // Holding, hunting, guarding, chasing: an allied group on patrol holds on a racetrack where it starts, across the bearing of the
    // ENEMY's nearest group (not the player's, who lies elsewhere); on a hunt or guarding a base it holds and charges, its charge aimed at
    // the enemy's nearest ship; with no order at all it holds; sent after the Frunze Group by its commander it attacks: Ahead Full,
    // radars on, to where that group starts.
    public static void AnAlliedGroupHoldsHuntsAndChasesByItsCampaignOrders()
    {
        Scene s = Captain();
        CampaignState state = s.State;

        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = Point, AreaNm = 30 };
        BattlePlan plan = Settled(s);
        BattleUnit leader = Leader(plan, s.Flotilla);
        GeoPoint enemy = Leader(plan, s.Frunze).Position, his = Leader(plan, s.Desron).Position;
        Assert.True(BattleOrders.TaskOf(state, s.Flotilla) is PatrolTask, "(a patrol read as the AI's patrol)");
        Assert.True(Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Hold && u.Telegraph == BattleOrders.AheadStandard && !u.Radars && !u.Charges), "on patrol: it holds, at Ahead Standard");
        Assert.True(leader.Path?.Count == 0 && leader.Loop?.Count == 2 && GeoPoint.DistanceNm(GeoPoint.Midpoint(leader.Loop[0], leader.Loop[1]), leader.Position) < 0.5, "on a racetrack where it starts");
        double leg = GeoPoint.BearingDeg(leader.Loop[0], leader.Loop[1]), toEnemy = GeoPoint.BearingDeg(leader.Position, enemy), toHim = GeoPoint.BearingDeg(leader.Position, his);
        Assert.True(Math.Min(Turned(leg, toEnemy + 90), Turned(leg, toEnemy - 90)) < 1 && Math.Min(Turned(leg, toHim + 90), Turned(leg, toHim - 90)) > 15,
                    $"across the enemy's bearing, not the player's (its legs {leg:0}, the enemy {toEnemy:0}, the player {toHim:0})");
        Assert.True(Of(plan, s.Flotilla).All(u => u.Silent == null && !u.Retreats && u.Anchor == null && u.Run == null && u.Deployed != null),
                    "no EMCON for the auto-resolve, no classic withdrawal: what the deployment gave kept for after");

        foreach (MissionKind kind in new[] { MissionKind.Hunt, MissionKind.GuardBase })
        {
            NoOrders(s);
            s.Flotilla.Mission = new GroupMission { Kind = kind, Point = Point, AreaNm = 30, BaseId = "maizuru" };
            plan = Settled(s);
            leader = Leader(plan, s.Flotilla);
            GeoPoint nearest = plan.Units.Where(u => u.SideId == Red && u.Kind == BattleUnitKind.Ship).Select(u => u.Position)
                .OrderBy(p => GeoPoint.DistanceNm(p, BattleOrders.HoldsAt(leader))).First();
            Assert.True(Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Hold && u.Charges) && leader.Charge?.Count > 0, $"{kind}: it holds and charges what its side finds");
            GeoPoint end = leader.Charge[leader.Charge.Count - 1];
            Assert.True(GeoPoint.DistanceNm(end, nearest) < 1 && plan.Units.Where(u => u.SideId == Blue).All(u => GeoPoint.DistanceNm(end, u.Position) > 20),
                        $"{kind}: its charge at the enemy's nearest ship, never at one of ours ({GeoPoint.DistanceNm(end, nearest):0.0} nm from it)");
            Assert.True(BattlePictures.Commanded(plan).Contains(s.Flotilla.Id), $"{kind}: a group the battle AI drives");
        }

        NoOrders(s);
        plan = Settled(s);
        Assert.True(BattleOrders.TaskOf(state, s.Flotilla) == null && Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Hold && !u.Charges), "no order at all: it holds");

        NoOrders(s);
        Commanding(s, new CommandChaseTask { MoverId = s.Flotilla.Id, TargetId = s.Frunze.Id, TargetName = s.Frunze.Name });
        plan = Settled(s);
        leader = Leader(plan, s.Flotilla);
        Assert.True(BattleOrders.TaskOf(state, s.Flotilla) is InterceptTask { } chase && chase.TargetId == s.Frunze.Id, "(its commander's chase read as the AI's intercept)");
        Assert.True(Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Attack && u.Telegraph == BattleOrders.AheadFull && u.Radars), "sent after the enemy: it attacks, Ahead Full, radars on");
        Assert.True(leader.Path?.Count >= 1 && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], Leader(plan, s.Frunze).Position) < 0.5 && leader.Loop?.Count >= 2,
                    "to where the group it chases starts, then searching there");
        Assert.True(state.Command.Memory.Tasks.OfType<InterceptTask>().Count() == 0 && state.Command.Memory.Tasks.OfType<CommandChaseTask>().Count() == 1,
                    "the stand-in task kept nowhere: the campaign unchanged");
    }

    // Escorting: an allied group escorting an allied convoy sails to where the convoy starts and holds there; the convoy itself has no
    // business fighting (its merchants withdraw, its own escort fights); a group its commander sent to sail with the PLAYER's group
    // (Follow) escorts it: its way ends where his group starts.
    public static void AnAlliedEscortStaysWithItsConvoyAndAHelperWithThePlayersGroup()
    {
        Scene s = Captain();
        TaskForce convoy = AiInBattleTests.AtSea(s.Sim, "Escort Flotilla 2", GeoPoint.Offset(Point, 330, 25));
        convoy.Convoy = new Convoy { FromBaseId = "sasebo", ToBaseId = "maizuru", Ships = convoy.Ships.Count, EscortId = convoy.Ships[0].Id };
        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Escort, TargetId = convoy.Id, Point = convoy.Position };
        BattlePlan plan = Settled(s, null, convoy);
        BattleUnit leader = Leader(plan, s.Flotilla);
        Assert.True(Of(plan, convoy).Count == convoy.Ships.Count && Of(plan, convoy).All(u => u.Allied), "(the convoy in the battle, allied)");
        Assert.True(BattleOrders.TaskOf(s.State, s.Flotilla) is EscortTask { } escort && escort.ConvoyId == convoy.Id, "(an escort mission read as the AI's escort task)");
        Assert.True(Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Escort && u.Telegraph == BattleOrders.AheadStandard && !u.Radars), "escorting: at Ahead Standard");
        Assert.True(leader.Path?.Count >= 1 && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], Leader(plan, convoy).Position) < 0.5 && leader.Loop?.Count == 2,
                    "to where its convoy starts, then back and forth there");
        List<BattleUnit> merchants = Of(plan, convoy).Where(u => !BattleOrders.IsEscort(u)).ToList();
        Assert.True(merchants.Count == convoy.Ships.Count - 1 && merchants.All(u => u.Intent == BattleIntent.Withdraw) && Of(plan, convoy).Single(BattleOrders.IsEscort).Intent == BattleIntent.Escort,
                    "the convoy: its merchants withdraw, its escort fights");
        Assert.True(Leader(plan, convoy).Path?.Count > 0 && Leader(plan, convoy).Loop == null && !Of(plan, convoy).Any(u => u.Retreats), "the convoy's way leads out, no classic retreat");

        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Follow, TargetId = s.Desron.Id, Point = s.Desron.Position };
        plan = Settled(s);
        leader = Leader(plan, s.Flotilla);
        Assert.True(BattleOrders.TaskOf(s.State, s.Flotilla) is CoverLandingTask { } cover && cover.LandingId == s.Desron.Id, "(sailing with a group read as the AI's cover)");
        Assert.True(Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Escort) && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], Leader(plan, s.Desron).Position) < 0.5,
                    "sent to sail with the player's group: it escorts it, to where his group starts");
    }

    // No business fighting: an allied group under Avoid contact, one ordered back to port and one its commander sends home for fuel leave
    // the battle on deep water, AWAY FROM THE ENEMY (not from the player's group, which lies on its way out), far enough from every enemy
    // unit to count as gone; one on a course of no order is in transit along it.
    public static void AnAlliedGroupWithNoBusinessFightingLeavesAwayFromTheEnemy()
    {
        Scene s = Captain();
        var cases = new (string What, Action Set, BreakAway Why)[]
        {
            ("under Avoid contact", () => s.Flotilla.Rules = Rules.AvoidContact, BreakAway.AvoidContact),
            ("ordered back to port", () => s.Flotilla.Mission = new GroupMission { Kind = MissionKind.ReturnToPort, BaseId = "maizuru" }, BreakAway.HeadingHome),
            ("sent home by its commander", () => Commanding(s, new ReturnTask { MoverId = s.Flotilla.Id }), BreakAway.HeadingHome),
        };
        foreach (var (what, set, why) in cases)
        {
            NoOrders(s);
            set();
            BattlePlan plan = Settled(s);
            BattleUnit leader = Leader(plan, s.Flotilla);
            Assert.True(BattleOrders.Why(s.Flotilla, BattleOrders.TaskOf(s.State, s.Flotilla)) == why && Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Withdraw), $"{what}: it withdraws ({why})");
            Assert.True(leader.Loop == null && leader.Path?.Count > 0 && BattleOrders.AnchorOf(leader) is GeoPoint, $"{what}: a way out, no loop");
            AiInBattleTests.DeepAllAlong(new[] { leader.Position }.Concat(leader.Path).ToList(), what);
            GeoPoint end = leader.Path[leader.Path.Count - 1];
            List<GeoPoint> enemies = plan.Units.Where(u => u.SideId == Red).Select(u => u.Position).ToList(), ours = Of(plan, s.Desron).Select(u => u.Position).ToList();
            double started = enemies.Min(e => GeoPoint.DistanceNm(e, leader.Position)), ended = enemies.Min(e => GeoPoint.DistanceNm(e, end));
            Assert.True(ended >= Math.Max(BattleExit.GoneNm, started + BattleExit.DrawnOffMarginNm) + BattleOrders.ClearNm - 0.01,
                        $"{what}: it ends {ended:0} nm from the nearest enemy unit (started {started:0} nm off): gone from them");
            double out_ = GeoPoint.BearingDeg(leader.Position, end), fromEnemy = GeoPoint.BearingDeg(Leader(plan, s.Frunze).Position, leader.Position);
            Assert.True(Turned(out_, fromEnemy) < 60 && Turned(out_, GeoPoint.BearingDeg(leader.Position, ours[0])) < 90,
                        $"{what}: away from the enemy ({out_:0} against {fromEnemy:0}), the player's group on its side of the way out, not run from");
            Assert.True(Of(plan, s.Flotilla).All(u => !u.Retreats && u.Anchor == null), $"{what}: no classic retreat for the mission's triggers");
        }

        // Under the fog of war it leaves from what ITS campaign side knows (the enemy's groups its side holds a contact on), as an enemy
        // group from what the enemy knows of us: none held, its way is plotted blind (no enemy to turn from: for its nearest port); our
        // side's contact on the Frunze Group held, away from where that has it.
        s.State.Definition.fogOfWar = true;
        NoOrders(s);
        s.Flotilla.Rules = Rules.AvoidContact;
        s.State.IntelOf(Blue).Contacts.Remove(s.Frunze.Id);
        BattlePlan unseen = Settled(s);
        Assert.True(Leader(unseen, s.Flotilla).Blind && Leader(unseen, s.Flotilla).Intent == BattleIntent.Withdraw, "under the fog, no enemy group known to its side: its way out plotted blind");
        s.State.IntelOf(Blue).Contacts[s.Frunze.Id] = new Contact { MoverId = s.Frunze.Id, Kind = ContactKind.Surface, Position = s.Frunze.Position, LastSeen = s.State.Now, Count = 4, SideId = Red };
        BattlePlan seen = Settled(s);
        BattleUnit knowing = Leader(seen, s.Flotilla);
        Assert.True(!knowing.Blind && Turned(GeoPoint.BearingDeg(knowing.Position, knowing.Path[knowing.Path.Count - 1]), GeoPoint.BearingDeg(s.Frunze.Position, knowing.Position)) < 60,
                    "our side's contact on the enemy group held: away from it");
        s.State.Definition.fogOfWar = false;

        NoOrders(s);
        s.Flotilla.Route.Add(new RoutePoint { Point = GeoPoint.Offset(Point, 0, 200) });
        BattlePlan transit = Settled(s);
        BattleUnit first = Leader(transit, s.Flotilla);
        Assert.True(Of(transit, s.Flotilla).All(u => u.Intent == BattleIntent.Transit) && first.Loop == null && first.Path?.Count > 0
                    && Turned(GeoPoint.BearingDeg(first.Position, first.Path[0]), 0) < 30, "on a course of no order: in transit, on along it");
    }

    // A landing and a submarine: an allied landing group sent to take a port sails in to its hold 5-10 nm off it; an allied submarine
    // group on patrol holds quietly, each boat on its own racetrack at Ahead Slow.
    public static void AnAlliedLandingLandsAndAnAlliedSubmarineHoldsQuietly()
    {
        Scene s = Captain();
        GeoPoint nakhodka = s.State.Position(s.State.Base("nakhodka"));
        TaskForce landing = AiInBattleTests.AtSea(s.Sim, "ARG Tarawa", GeoPoint.Offset(Point, 300, 40));
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "nakhodka", Point = nakhodka };
        TaskForce boats = AiInBattleTests.AtSea(s.Sim, "Submarine Flotilla 1", GeoPoint.Offset(Point, 20, 25));
        boats.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = boats.Position, AreaNm = 30 };
        NoOrders(s);
        BattlePlan plan = Settled(s, null, landing, boats);
        BattleUnit leader = Leader(plan, landing);
        Assert.True(BattleOrders.TaskOf(s.State, landing) is InvasionTask { } invasion && invasion.BaseId == "nakhodka", "(a landing's mission read as the AI's invasion)");
        Assert.True(Of(plan, landing).All(u => u.Allied && u.Intent == BattleIntent.Land && u.Telegraph == BattleOrders.AheadStandard), "an allied landing: it lands");
        double off = GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], nakhodka);
        Assert.True(leader.Path.Count >= 2 && off >= BattleOrders.LandNearNm - 0.05 && off <= BattleOrders.LandFarNm + 0.05 && leader.Loop?.Count == 2,
                    $"in to its hold {off:0.0} nm off the port, then back and forth there");
        AiInBattleTests.DeepAllAlong(new[] { leader.Position }.Concat(leader.Path).ToList(), "the landing's way in");

        List<BattleUnit> subs = Of(plan, boats);
        Assert.True(subs.Count == boats.Ships.Count && subs.All(u => u.Kind == BattleUnitKind.Submarine && u.Allied), "(the allied boats)");
        Assert.True(subs.All(u => u.Intent == BattleIntent.Hold && u.Telegraph == BattleOrders.AheadSlow && u.LoopTelegraph == BattleOrders.AheadSlow && !u.Radars),
                    "an allied submarine on patrol: it holds at Ahead Slow");
        Assert.True(subs.All(u => u.Path?.Count == 0 && u.Loop?.Count == 2 && GeoPoint.DistanceNm(GeoPoint.Midpoint(u.Loop[0], u.Loop[1]), u.Position) < 0.5
                                  && TestWorld.Nav.DeepLine(u.Loop[0], u.Loop[1], NavGrid.SubmarineDepthM)), "each boat on its own racetrack where it starts");
    }

    // The orders are the allies' alone: the player's own units have none, and the enemy's are what they are in a plan that was never
    // settled, field for field. Before settling the allied units have none either: an auto-resolved plan never does.
    public static void TheOrdersAreTheAlliesAloneAndTheEnemysUnchanged()
    {
        Scene s = Captain();
        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Hunt, Point = Point, AreaNm = 30 };
        AiInBattleTests.Tasked(s.Sim, s.Frunze, new LaneTask { Kind = LaneTask.Blockade });
        BattlePlan plan = Planned(s);
        Assert.True(Of(plan, s.Flotilla).All(u => u.Allied && u.Intent == null && u.Path == null && u.Deployed == null), "as planned: the allied units marked, no orders yet");
        List<string> enemyBefore = plan.Units.Where(u => u.SideId == Red).Select(OrdersOf).ToList(), hisBefore = Of(plan, s.Desron).Select(OrdersOf).ToList();
        Assert.True(Of(plan, s.Frunze).All(u => u.Intent == BattleIntent.Hold && u.Charges) && Leader(plan, s.Frunze).Charge != null, "(the enemy's blockade: it holds and charges)");
        BattleSides.Settled settled = BattleSides.Settle(s.Sim, plan, battleAi: true, () => true);
        Assert.True(settled.Allied && settled.Orders.Count == 1 && settled.Orders[0].StartsWith($"{s.Flotilla.Name}: Hold") && settled.Orders[0].Contains("charging")
                    && settled.Orders[0].Contains("mission Hunt"), $"its orders told in a line ({string.Join(" | ", settled.Orders)})");
        Assert.True(Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Hold), "settled: the allied group has its orders");
        Assert.True(plan.Units.Where(u => u.SideId == Red).Select(OrdersOf).SequenceEqual(enemyBefore), "the enemy's orders as they were, field for field");
        Assert.True(Of(plan, s.Desron).Select(OrdersOf).SequenceEqual(hisBefore) && Of(plan, s.Desron).All(u => u.Intent == null && u.Path == null && u.Deployed == null && !u.Allied),
                    "the player's own units: no orders");
        // (The enemy's charge still goes for the nearest of OUR ships, the allies' among them: friend and foe by campaign side.)
        GeoPoint charge = Leader(plan, s.Frunze).Charge[Leader(plan, s.Frunze).Charge.Count - 1];
        Assert.True(plan.Units.Where(u => u.SideId == Blue && u.Kind == BattleUnitKind.Ship).Min(u => GeoPoint.DistanceNm(u.Position, charge)) < 1, "(the enemy's charge at our nearest ship)");
    }

    // --- 2. Allied flights ----------------------------------------------------------------------------------------------------------

    // An allied aircraft's mission type, as the enemy's flights get theirs: from its commander's air mission for its flight (the one
    // mapping, BattleOrders.MissionTypeOf), else its flight's own mission, else its loadout as a field's sortie; none on its way home.
    // Settled, an allied field's fighters fly AntiAir and the mission writes it in their own taskforce; the player's own aircraft have
    // none, as ever; taken off again with the orders.
    public static void AnAlliedFlightGetsItsMissionType()
    {
        Assert.True(BattleOrders.MissionTypeOf(AirMission.Strike) == "AntiShip" && BattleOrders.MissionTypeOf(AirMission.StrikeBase) == "AntiGround"
                    && new[] { AirMission.Cap, AirMission.Intercept, AirMission.Escort, AirMission.Cover }.All(m => BattleOrders.MissionTypeOf(m) == "AntiAir")
                    && new[] { AirMission.Search, AirMission.Spot, AirMission.Ferry, AirMission.StrikeRail }.All(m => BattleOrders.MissionTypeOf(m) == null), "the one mapping of an air mission");

        Scene s = Captain();
        CampaignState state = s.State;
        BattleUnit Flown(string loadout, Action<Flight> edit = null)
        {
            var flight = new Flight { Id = state.NextId(), SideId = Blue, LoadoutName = loadout };
            edit?.Invoke(flight);
            return new BattleUnit { Tag = $"f{flight.Id}", SideId = Blue, Allied = true, Kind = BattleUnitKind.Aircraft, LoadoutName = loadout, Flight = flight };
        }
        BattleUnit tasked = Flown("AirToAir");
        foreach (var (mission, type) in new[] { (AirMission.Strike, "AntiShip"), (AirMission.Cap, "AntiAir"), (AirMission.StrikeBase, "AntiGround"), (AirMission.Search, (string)null) })
        {
            state.Command.Memory?.Tasks.Clear();
            Commanding(s, new AirMissionTask { MoverId = tasked.Flight.Id, Mission = mission });
            Assert.True(BattleOrders.AlliedMissionType(state, tasked) == type, $"its commander's {mission}: {type ?? "none"} (whatever its loadout)");
        }
        state.Command.Memory.Tasks.Clear();
        Assert.True(BattleOrders.AlliedMissionType(state, Flown("AntiShip", f => f.Mission = new GroupMission { Kind = MissionKind.Cap })) == "AntiAir", "a flight on a combat air patrol: AntiAir");
        Assert.True(BattleOrders.AlliedMissionType(state, Flown("Strike", f => f.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "nakhodka" })) == "AntiGround", "a flight striking a base: AntiGround");
        Assert.True(BattleOrders.AlliedMissionType(state, Flown("AirToAir", f => f.Mission = new GroupMission { Kind = MissionKind.Search })) == null, "a flight on a search: none");
        Assert.True(BattleOrders.AlliedMissionType(state, Flown("AntiShip")) == "AntiShip" && BattleOrders.AlliedMissionType(state, Flown("AirToAir")) == "AntiAir"
                    && BattleOrders.AlliedMissionType(state, Flown("ASW")) == null, "a flight with no mission: by its loadout, as a field's sortie");
        Assert.True(BattleOrders.AlliedMissionType(state, Flown("AntiShip", f => f.Returning = true)) == null, "on its way home: none");
        var sortie = new BattleUnit { Tag = "s", SideId = Blue, Allied = true, Kind = BattleUnitKind.Aircraft, LoadoutName = "AntiShip", Squadron = state.Squadrons.First(q => q.BaseId == "misawa") };
        Assert.True(BattleOrders.AlliedMissionType(state, sortie) == "AntiShip", "a field's sortie in an anti-ship loadout: AntiShip");

        // Settled and written.
        NoOrders(s);
        BattlePlan plan = Planned(s, d => d.Sorties.Add(new AirfieldSortie { Squadron = state.Squadrons.First(q => q.BaseId == "misawa"), UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = 2 }));
        List<BattleUnit> fighters = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == Blue).ToList();
        Assert.True(fighters.Count == 2 && fighters.All(u => u.Allied && u.MissionType == null && u.Waypoint != null), "(two fighters off another commander's field, no mission type as planned)");
        GeoPoint? placed = fighters[0].Waypoint;
        Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied && fighters.All(u => u.MissionType == "AntiAir" && u.Waypoint.Equals(placed)),
                    "settled: AntiAir, their first waypoint as the deployment gave it");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "allied-command-air");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Battle", folder, null, null, new HashSet<int>()));
            foreach (BattleUnit fighter in fighters)
            {
                var section = ini.First(x => x.Value.TryGetValue("CampaignTag", out string tag) && tag == fighter.Tag);
                Assert.True(section.Key.StartsWith("Taskforce3Aircraft") && section.Value["MissionType"] == "AntiAir", $"written in the allies' taskforce with its mission type ({section.Key})");
            }
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        BattleOrders.Release(plan);
        Assert.True(fighters.All(u => u.MissionType == null && u.Deployed == null && u.Waypoint.Equals(placed)), "taken off again: no mission type");
    }

    // --- 3. The mission ---------------------------------------------------------------------------------------------------------------

    private static string Folder => Path.Combine(Path.GetTempPath(), "dcm-tests", "allied-command");

    private static Dictionary<string, Dictionary<string, string>> Mission(BattlePlan plan, ICollection<int> commanded) =>
        AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Battle", Folder, null, null, commanded));

    private static KeyValuePair<string, Dictionary<string, string>> SectionOf(Dictionary<string, Dictionary<string, string>> ini, BattleUnit unit) =>
        ini.First(x => x.Value.TryGetValue("CampaignTag", out string tag) && tag == unit.Tag);

    // The sections of a mission whose name starts with one of `starts`, as text: for telling two missions' parts the same.
    private static string Part(Dictionary<string, Dictionary<string, string>> ini, params string[] starts) =>
        string.Join("\n", ini.Where(x => starts.Any(p => x.Key.StartsWith(p, StringComparison.Ordinal))).OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => $"[{x.Key}] " + string.Join(";", x.Value.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}"))));

    // An allied group that withdraws (ordered back to port) has its way out written in its own section, through the AI side's branch, and
    // NO classic trigger: none of the mission's triggers acts on an allied unit or is named after its group, the trigger count and the
    // retreat anchors are the enemy's alone, and every trigger and every unit of the enemy's is written exactly as in the mission of the
    // same plan before the allies had orders. An attacking allied group is written at Ahead Full with its radars on. The commanded set
    // (the groups the battle AI drives) has the allied group in it, and that writes it no disabled trigger either.
    public static void AnAlliedGroupsWayIsWrittenWithNoTrigger()
    {
        Scene s = Captain();
        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.ReturnToPort, BaseId = "maizuru" };
        AiInBattleTests.Tasked(s.Sim, s.Frunze, new LaneTask { Kind = LaneTask.Blockade });
        TaskForce scout = AiInBattleTests.AtSea(s.Sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(Point, 60, 55));
        AiInBattleTests.Tasked(s.Sim, scout, new LaneTask { Kind = LaneTask.Scout });
        try
        {
            BattlePlan plan = Planned(s);
            HashSet<int> enemyCommanded = BattlePictures.Commanded(plan);
            Assert.True(enemyCommanded.SetEquals(new[] { s.Frunze.Id, scout.Id }), "(as planned, the battle AI drives the enemy's two groups)");
            Dictionary<string, Dictionary<string, string>> before = Mission(plan, enemyCommanded);
            Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied, "(settled: an allied side)");
            HashSet<int> commanded = BattlePictures.Commanded(plan);
            Assert.True(commanded.SetEquals(new[] { s.Frunze.Id, scout.Id, s.Flotilla.Id }), "settled, the battle AI drives the allied group too");
            Dictionary<string, Dictionary<string, string>> ini = Mission(plan, commanded);

            BattleUnit leader = Leader(plan, s.Flotilla);
            var section = SectionOf(ini, leader);
            Assert.True(leader.Intent == BattleIntent.Withdraw && leader.Path.Count > 0 && leader.Loop == null, "(the allied group withdraws on a way out)");
            Assert.True(section.Key.StartsWith("Taskforce3Vessel") && section.Value["Waypoints"] == MissionWriter.Way(leader, plan.Engagement.Point).Waypoints
                        && section.Value["Waypoints"].Split('|').Length == leader.Path.Count && section.Value["Telegraph"] == "3" && !section.Value.ContainsKey("RadarsActive"),
                        $"its way out written in its own section, at Ahead Standard ({section.Value["Waypoints"].Split('|').Length} points)");
            List<string> allied = plan.Units.Where(u => u.Allied).Select(u => SectionOf(ini, u).Key).ToList();
            List<Dictionary<string, string>> triggers = ini.Where(x => x.Key.StartsWith("Trigger")).Select(x => x.Value).ToList();
            Assert.True(triggers.Count > 0 && triggers.All(t => !t.TryGetValue("Action_Units", out string acts) || !acts.Split(',').Any(allied.Contains)), "no trigger acts on an allied unit");
            Assert.True(triggers.All(t => !t["Name"].StartsWith(s.Flotilla.Name)), "none is named after the allied group");
            Assert.True(ini["Mission"]["NumberOfTriggers"] == before["Mission"]["NumberOfTriggers"] && triggers.Count == int.Parse(ini["Mission"]["NumberOfTriggers"]), "the trigger count the enemy's alone");
            Assert.True(Part(ini, "Trigger", "Taskforce2", "GameplayAnchors", "RetreatPoint") == Part(before, "Trigger", "Taskforce2", "GameplayAnchors", "RetreatPoint")
                        && Part(ini, "Trigger").Contains(MissionWriter.DisabledKey.Split('=')[0]) && ini.Keys.Count(k => k.StartsWith("RetreatPoint_Red_")) == 1,
                        "every trigger, retreat anchor and unit of the enemy's as before the allies had orders");
            Assert.True(Part(ini, "Taskforce1") == Part(before, "Taskforce1"), "the player's own units as before");
            // (The session's set is taken before the plan is settled: the same file.)
            Assert.True(Part(Mission(plan, enemyCommanded), "") == Part(ini, ""), "with the commanded set taken before the settling: the same mission");

            NoOrders(s);
            Commanding(s, new CommandChaseTask { MoverId = s.Flotilla.Id, TargetId = s.Frunze.Id });
            BattlePlan chasing = Settled(s);
            Dictionary<string, Dictionary<string, string>> attack = Mission(chasing, BattlePictures.Commanded(chasing));
            Assert.True(Of(chasing, s.Flotilla).All(u => SectionOf(attack, u).Value["Telegraph"] == "4" && SectionOf(attack, u).Value["RadarsActive"] == "True"),
                        "an attacking allied group: Ahead Full, its radars on");
            Assert.True(attack.Where(x => x.Key.StartsWith("Trigger")).All(t => !t.Value["Name"].StartsWith(s.Flotilla.Name)), "and no trigger for its search box either");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // A group he dispersed on the deployment screen: allied and with its orders, it sails in formation under its own commander (each ship
    // given its station, sailing onto it from where he placed it, none with a waypoint of his), and its formation is written; his own
    // dispersed group has none, as before. Without the orders (as planned, or the battle AI off) the allied group is dispersed as he
    // chose, as in package 1.
    public static void AnAlliedGroupSailsInFormationWhateverTheDeploymentSaid()
    {
        Scene s = Captain();
        NoOrders(s);
        try
        {
            BattlePlan plan = Planned(s, d =>
            {
                d.DispersedIds.Add(s.Flotilla.Id);
                d.DispersedIds.Add(s.Desron.Id);
                d.Placements[s.Flotilla.Id] = new Placement { Position = s.Flotilla.Position, Waypoint = GeoPoint.Offset(s.Flotilla.Position, 180, 12) };
            });
            List<BattleUnit> ships = Of(plan, s.Flotilla);
            Assert.True(ships.All(u => u.Station == null && u.Waypoint != null && !u.OffStation), "(as deployed: dispersed, each ship with his waypoint, no station)");
            int Formations(Dictionary<string, Dictionary<string, string>> ini, string taskforce) => ini["Mission"].TryGetValue($"{taskforce}_NumberOfFormations", out string n) ? int.Parse(n) : 0;
            Assert.True(Formations(Mission(plan, new HashSet<int>()), "Taskforce3") == 0, "without orders: no formation written for it, as he chose");

            Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied, "(settled)");
            Assert.True(ships.Where(u => u.ShipIndex > 0).All(u => u.Station.HasValue && u.OffStation && u.Waypoint == null
                                                                   && u.Station.Value.Equals(DynamicCampaignMod.Core.Sim.Formations.StationOf(s.Flotilla, u.ShipIndex))),
                        "settled: each ship its station, sailing onto it, no waypoint of his");
            Dictionary<string, Dictionary<string, string>> ini = Mission(plan, new HashSet<int>());
            Assert.True(Formations(ini, "Taskforce3") == 1 && ini["Mission"]["Taskforce3_Formation1"].Split('|')[0].Split(',').Length == ships.Count
                        && !ini["Mission"]["Taskforce3_Formation1"].Contains("OverrideSpawnPositions"), $"its formation written, no teleport ({ini["Mission"]["Taskforce3_Formation1"]})");
            Assert.True(ships.Where(u => u.ShipIndex > 0).All(u => SectionOf(ini, u).Value.ContainsKey("StationPosition") && !SectionOf(ini, u).Value.ContainsKey("Waypoints")),
                        "each ship's station written, no waypoint");
            Assert.True(Formations(ini, "Taskforce1") == 0 && Of(plan, s.Desron).All(u => u.Station == null), "his own dispersed group: no formation, as before");

            BattleOrders.Release(plan);
            Assert.True(ships.All(u => u.Station == null && !u.OffStation && u.Waypoint != null && u.Intent == null), "the orders off: dispersed again, as he deployed it");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // --- 4. The orders come off again ---------------------------------------------------------------------------------------------------

    // Settled once with an allied side and again without (the Battle AI switched off meanwhile): every unit of ours is exactly what the
    // plan made it, his first waypoint back, and the mission is the one written before any settling, to the byte. Settled a third time
    // with one: the same orders as the first time.
    public static void SettledAgainWithoutAnAlliedSideThePlanIsAsItWas()
    {
        Scene s = Captain();
        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Hunt, Point = Point, AreaNm = 30 };
        try
        {
            BattlePlan plan = Planned(s, d =>
            {
                d.Placements[s.Flotilla.Id] = new Placement { Position = s.Flotilla.Position, Waypoint = GeoPoint.Offset(s.Flotilla.Position, 180, 12) };
                d.Sorties.Add(new AirfieldSortie { Squadron = s.State.Squadrons.First(q => q.BaseId == "misawa"), UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = 2 });
            });
            string Text(ICollection<int> commanded) => File.ReadAllText(MissionWriter.Write(plan, "Battle", Folder, null, null, commanded));
            BattleSides.Unmark(plan);
            List<string> units = plan.Units.Select(OrdersOf).ToList();
            string classic = Text(null);
            Assert.True(Leader(plan, s.Flotilla).Waypoint != null, "(the allied group's leader with the waypoint he set)");

            Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied, "(settled with an allied side)");
            List<string> ordered = plan.Units.Select(OrdersOf).ToList();
            Assert.True(!ordered.SequenceEqual(units) && Leader(plan, s.Flotilla).Path != null, "(the allied units changed by their orders)");

            BattleSides.Settled off = BattleSides.Settle(s.Sim, plan, battleAi: false, () => true);
            Assert.True(!off.Allied && off.Why == BattleSides.NoAllies.BattleAiOff && plan.Units.Select(OrdersOf).SequenceEqual(units) && plan.Units.All(u => u.Deployed == null && !u.Allied),
                        "settled again with the Battle AI off: every unit as the plan made it");
            Assert.True(Text(null) == classic, "and the mission the one of before any settling, to the byte");

            Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied && plan.Units.Select(OrdersOf).SequenceEqual(ordered), "settled a third time: the same orders");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // The auto-resolve is not touched: a played battle left with the enemy still at us is settled (what is in reach fights on) exactly as
    // it is with no unit marked, though an allied group in it had a withdrawing intent, which the exchange takes for leaving from an AI
    // unit: the orders come off the plan as the battle is left.
    public static void LeavingABattleTakesTheOrdersOffBeforeItIsFoughtOn()
    {
        string Fought(bool allied, out bool hadOrders)
        {
            Scene s = Captain();
            NoOrders(s);
            s.Flotilla.Mission = new GroupMission { Kind = MissionKind.ReturnToPort, BaseId = "maizuru" };
            AiInBattleTests.Tasked(s.Sim, s.Frunze, new InterceptTask { TargetId = s.Flotilla.Id });
            BattlePlan plan = Planned(s);
            plan.Engagement.Id = 9401;
            if (allied)
                Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied, "(settled: an allied side)");
            else
                BattleSides.Unmark(plan);
            hadOrders = Of(plan, s.Flotilla).All(u => u.Intent == BattleIntent.Withdraw);
            s.State.PendingEngagement = plan.Engagement;
            Dictionary<string, GeoPoint> alive = plan.Units.GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().Position);
            // ((1.0.1 package 5, item 18: "2. Only what's close fights on") The enemy 30 nm from the flotilla, so that something fights on.)
            GeoPoint near = GeoPoint.Offset(Of(plan, s.Flotilla).First().Position, 90, 30);
            foreach (BattleUnit enemy in plan.Units.Where(u => u.SideId == Red))
                alive[enemy.Tag] = near;
            BattleExit.Result result = BattleExit.Leave(s.Sim, plan, new BattleExit.Readback { Hours = 0.2, Alive = alive, Destroyed = new HashSet<string>() });
            Assert.True(result.Settled != null, "(left with the enemy still at us: fought on)");
            Assert.True(plan.Units.All(u => u.Deployed == null && (u.SideId == Red || u.Intent == null)), "the orders off the plan as it is left");
            BattleReport report = s.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id);
            return $"{report.Outcome}|{report.Settled}|{report.Hours:R}|{result.Settled}|{string.Join(",", result.Destroyed.OrderBy(t => t, StringComparer.Ordinal))}|"
                   + string.Join(";", result.Damage.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => $"{d.Key} {d.Value:R}")) + "|"
                   + string.Join(";", result.Fired.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key} {string.Join(",", f.Value.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}{a.Value}"))}"))
                   + "|" + string.Join(";", s.State.TaskForces.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => $"{t.Name}: {string.Join(",", t.Ships.Select(h => $"{h.Name} {h.Damage:R}"))}"));
        }
        string with = Fought(allied: true, out bool ordered), without = Fought(allied: false, out bool none);
        Assert.True(ordered && !none, "(the allied group had a withdrawing intent in the battle; unmarked, none)");
        Assert.True(with.Split('|')[6].Length > 0, $"(a fight settled: rounds fired; {with.Substring(0, Math.Min(160, with.Length))})");
        // ((1.0.4: the player can leave the battle when he has nothing left to do in it, the AI
        // doing the fighting) With the allied side nothing of his own command is in the group that fights on, so the leave reads as
        // left to the allied commanders (BattleExit.LeftToAllies); the fight itself is settled the same, to the last round and hull.)
        const string toAllies = "left the battle to the allied commanders: 3 of theirs fought on", own = "left after 12 min: 3 of ours fought on";
        Assert.True(with.Contains(toAllies) && without.Contains(own), $"(each leave in its own words:\n{with}\n{without})");
        Assert.True(with.Replace(toAllies, own) == without, $"settled the same with the allied side as without:\n{with}\n{without}");
    }

    // --- 5. The commander's picture for the allied key ----------------------------------------------------------------------------------

    // Every string and place in an object, with the path of member names to it (fields, public and not; lists and dictionaries walked):
    // for looking through a picture, a commander's orders and its memory for a unit's tag, whatever member holds it.
    private static List<(string Path, string Text)> Walk(params object[] roots)
    {
        var found = new List<(string, string)>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        void Into(object o, string path, int depth)
        {
            if (o == null || depth > 16 || o is Delegate)
                return;
            if (o is string text)
            {
                found.Add((path, text));
                return;
            }
            Type type = o.GetType();
            if (type.IsPrimitive || type.IsEnum || o is decimal || o is DateTime)
            {
                found.Add((path, Convert.ToString(o, CultureInfo.InvariantCulture)));
                return;
            }
            if (o is GeoPoint at)
            {
                found.Add((path, $"@{at.Lat:R},{at.Lon:R}"));
                return;
            }
            if (!type.IsValueType && !seen.Add(o))
                return;
            if (o is IDictionary map)
            {
                foreach (DictionaryEntry entry in map)
                {
                    Into(entry.Key, path + "{key}", depth + 1);
                    Into(entry.Value, path + "[]", depth + 1);
                }
                return;
            }
            if (o is IEnumerable list)
            {
                foreach (object item in list)
                    Into(item, path + "[]", depth + 1);
                return;
            }
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                Into(field.GetValue(o), $"{path}.{field.Name}", depth + 1);
        }
        for (int i = 0; i < roots.Length; i++)
            Into(roots[i], $"#{i}", 0);
        return found;
    }

    private static string Dump(params object[] roots) => string.Join("\n", Walk(roots).Select(x => $"{x.Path}={x.Text}"));

    // A close battle of three commands: DESRON 15 (the player's: a destroyer, a frigate and, the third hull, a submarine), Escort Flotilla
    // 3 (allied: two ships and, the third hull, a submarine; on a hunt), the Frunze Group (the enemy: three ships and a submarine; a
    // blockade) 45 nm east, the fields within reach placed; settled for its mission.
    private static (Scene Scene, BattlePlan Plan) ThreeCommands()
    {
        Scene s = Captain();
        s.Desron.Ships[2].UnitIni = "usn_ssn_test";
        s.Flotilla.Ships[2].UnitIni = "jmsdf_ss_test";
        s.Frunze.Ships[3].UnitIni = "wp_ss_test";
        s.Frunze.Position = GeoPoint.Offset(Point, 90, 45);
        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Hunt, Point = Point, AreaNm = 30 };
        AiInBattleTests.Tasked(s.Sim, s.Frunze, new LaneTask { Kind = LaneTask.Blockade });
        BattlePlan plan = Planned(s);
        s.Sim.Battles.PlaceFields(plan, look: false);
        // (A SAM site by a field of each side, as a base's defences are: none of these fields' bases has any within this battle's reach.)
        foreach (BattleUnit field in plan.Units.Where(u => u.Kind == BattleUnitKind.Field).GroupBy(u => u.SideId).Select(g => g.First()).ToList())
            plan.Units.Add(new BattleUnit
            {
                Tag = $"{field.Tag}-sam", SideId = field.SideId, UnitIni = field.SideId == Red ? "wp_sam_site_sa-2" : "usa_sam_site_nike_hercules", Kind = BattleUnitKind.Land,
                Position = GeoPoint.Offset(field.Position, 0, 0.5), GroupName = $"{field.GroupName} defences", GroupId = -900000 - plan.Units.Count, BaseId = field.BaseId,
            });
        Assert.True(BattleSides.Settle(s.Sim, plan, battleAi: true, () => true).Allied, "(settled: an allied side)");
        Assert.True(plan.Units.Count(u => u.Kind == BattleUnitKind.Submarine) == 3 && plan.Units.Any(u => u.Kind == BattleUnitKind.Field && u.SideId == Red)
                    && plan.Units.Any(u => u.Kind == BattleUnitKind.Field && u.SideId == Blue) && plan.Units.Any(u => u.Kind == BattleUnitKind.Land && u.SideId == Red),
                    $"(a submarine each, fields of both sides, the enemy's defences ashore: {plan.Units.Count(u => u.Kind == BattleUnitKind.Submarine)} submarines, "
                    + $"{string.Join(", ", plan.Units.Where(u => u.Kind == BattleUnitKind.Field || u.Kind == BattleUnitKind.Land).GroupBy(u => $"{u.SideId} {u.Kind}").Select(g => $"{g.Count()} {g.Key}"))})");
        return (s, plan);
    }

    // A track on EVERY unit of the plan, the player's and the allies' own among them (what a careless adapter might hand in): live,
    // classified, identified, its radars heard.
    private static Dictionary<string, BattlePictures.TrackRead> TracksOnEverything(BattlePlan plan) =>
        plan.Units.GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => new BattlePictures.TrackRead { Position = g.First().Position, Live = true, Classified = true, Identified = true, Esm = true, CourseDeg = 270, SpeedKn = 12 });

    // The ships and submarines of `which` as the game would have them at the start: where they are, the first of each group leading, a
    // sonar aboard; a submarine's own table holding everything too, every unit identified by it.
    private static Dictionary<string, BattlePictures.UnitRead> Reads(BattlePlan plan, Func<BattleUnit, bool> which)
    {
        Dictionary<string, BattlePictures.TrackRead> everything = TracksOnEverything(plan);
        return plan.Units.Where(u => which(u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).ToDictionary(u => u.Tag, u => new BattlePictures.UnitRead
        {
            Position = u.Position, CourseDeg = 90, SpeedKn = 12, Leads = u.ShipIndex == 0, Sonar = true, WaterM = 3000, DepthM = u.Kind == BattleUnitKind.Submarine ? 50 : 0,
            OwnTracks = u.Kind == BattleUnitKind.Submarine ? everything : null, OwnIdentified = u.Kind == BattleUnitKind.Submarine ? everything.Keys.ToList() : null,
        });
    }

    private static BattlePicture AlliedPicture(Scene s, BattlePlan plan, double minutes = 10, bool friends = true) =>
        BattlePictures.Of(plan, s.State, s.Sim.Catalog, Key, minutes, Reads(plan, u => u.Allied), TracksOnEverything(plan), BattlePictures.Commanded(plan), null,
                          friends ? Reads(plan, u => u.SideId == Blue && !u.Allied) : null);

    // The allied commander's picture: its own groups are the allied ones alone (never the player's), with their plan and their nation;
    // its contacts, each boat's own contacts, its land tracks, the fields and bases it knows as the enemy's and its campaign datums are
    // the enemy's alone, though a track was handed in on every unit of the plan; the player's group and his submarine are its friends,
    // where they are and how strong; a group sent to sail with the player's group guards it where the friends' read has it; its campaign
    // task, its home port, its intelligence and the stand-in for an unknown ship are its campaign side's.
    public static void TheAlliedPictureIsItsOwnGroupsTheEnemyAndItsFriends()
    {
        var (s, plan) = ThreeCommands();
        CampaignState state = s.State;
        // (Campaign intelligence either way: ours on an enemy group not in the battle, the enemy's on one of ours.)
        state.IntelOf(Blue).Contacts[9001] = new Contact { MoverId = 9001, Kind = ContactKind.Surface, Position = GeoPoint.Offset(Point, 0, 120), LastSeen = state.Now.AddHours(-0.5), Count = 3, SideId = Red };
        state.IntelOf(Red).Contacts[9002] = new Contact { MoverId = 9002, Kind = ContactKind.Surface, Position = GeoPoint.Offset(Point, 180, 120), LastSeen = state.Now.AddHours(-0.5), Count = 3, SideId = Blue };
        // (A class each side can buy: what an unknown ship of that side is taken for.)
        state.Definition.catalogue.Add(new CatalogueEntry { unit = "wp_em_sovremenny", side = Red, cost = 100 });
        state.Definition.catalogue.Add(new CatalogueEntry { unit = "usn_dd_spruance", side = Blue, cost = 100 });
        BattlePicture picture = AlliedPicture(s, plan);
        HashSet<string> blue = new HashSet<string>(plan.Units.Where(u => u.SideId == Blue).Select(u => u.Tag)), red = new HashSet<string>(plan.Units.Where(u => u.SideId == Red).Select(u => u.Tag));

        GroupPicture group = picture.Groups.Single();
        List<BattleUnit> alliedShips = Of(plan, s.Flotilla).Where(u => u.Kind == BattleUnitKind.Ship).ToList();
        Assert.True(picture.SideId == Key && group.Id == s.Flotilla.Id && group.Commanded && group.Units.Select(u => u.Tag).SequenceEqual(alliedShips.OrderBy(u => u.ShipIndex).Select(u => u.Tag)),
                    "its groups: the allied one alone, its ships its own");
        Assert.True(group.Intent == BattleIntent.Hold && group.Charges && group.HoldLoop.Count == 2 && group.Nation == alliedShips[0].Nation && group.Mission == MissionWeight.Important,
                    $"with its plan, its nation and its campaign order's weight ({group.Intent}, {group.Nation}, {group.Mission})");
        GeoPoint home = state.Definition.bases.Where(b => (b.kind == BaseKind.Port || b.kind == BaseKind.NavalBase) && state.OwnerOf(b.id) == Blue).Select(b => state.Position(b))
            .OrderBy(p => GeoPoint.DistanceNm(p, group.Position)).First();
        Assert.True(group.Home is GeoPoint port && GeoPoint.DistanceNm(port, home) < 0.01, "its home the nearest port of its campaign side");
        UnitPicture boat = picture.Submarines.Single();
        Assert.True(boat.Tag == Of(plan, s.Flotilla).Single(u => u.Kind == BattleUnitKind.Submarine).Tag && boat.Intent == BattleIntent.Hold, "its submarines: the allied boat alone");

        // Contacts: the enemy's alone.
        List<string> afloat = plan.Units.Where(u => u.SideId == Red && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Aircraft)).Select(u => u.Tag).ToList();
        Assert.True(picture.Contacts.Select(c => c.Key).OrderBy(k => k).SequenceEqual(afloat.OrderBy(k => k)) && picture.Contacts.Any(c => c.Kind == TrackKind.Submarine),
                    $"its contacts: every enemy ship, submarine and aircraft, and none of ours ({picture.Contacts.Count} of {afloat.Count})");
        Assert.True(boat.OwnContacts.Count > 0 && boat.OwnContacts.All(c => red.Contains(c.Key)), "its boat's own contacts: the enemy's alone, though it hears everything");
        Assert.True(picture.LandTracks.Count > 0 && picture.LandTracks.All(c => red.Contains(c.Key)) && picture.Bases.Count > 0 && picture.Bases.All(b => red.Contains(b.Key)),
                    "its land tracks and the fields it may strike: the enemy's alone");
        List<(string Path, string Text)> held = Walk(picture.Contacts, picture.LandTracks, picture.Bases, picture.Datums, picture.Submarines.Select(b => b.OwnContacts).ToList(), picture.AirTracks, picture.SubDatums);
        Assert.True(held.Count > 0 && !held.Any(x => blue.Contains(x.Text)), "no tag of a unit of ours anywhere among what it holds of the others");
        Assert.True(picture.EnemyBases.Count == state.Definition.bases.Count(b => state.OwnerOf(b.id) == Red) && picture.EnemyBases.Count > 0, "the bases it knows as the enemy's: the enemy's");
        Assert.True(picture.Datums.Single().MoverId == 9001, "its campaign datums: its side's intelligence on the enemy, not the enemy's on us");
        ContactEstimate theirMedian = BattlePictures.Unknown(state, s.Sim.Catalog, Red), ourMedian = BattlePictures.Unknown(state, s.Sim.Catalog, Blue);
        Assert.True(picture.UnknownSurface.UnitIni == theirMedian.UnitIni && theirMedian.UnitIni != null && theirMedian.UnitIni != ourMedian.UnitIni,
                    $"an unknown ship taken for the enemy's median class ({picture.UnknownSurface.UnitIni}; the enemy's {theirMedian.UnitIni}, ours {ourMedian.UnitIni})");

        // Friends: the player's group and his boat.
        List<BattleUnit> hisShips = Of(plan, s.Desron).Where(u => u.Kind == BattleUnitKind.Ship).ToList();
        FriendPicture friend = picture.Friends.Single(f => !f.Submarine), friendBoat = picture.Friends.Single(f => f.Submarine);
        Assert.True(friend.Id == s.Desron.Id && friend.Units.Select(u => u.Tag).SequenceEqual(hisShips.OrderBy(u => u.ShipIndex).Select(u => u.Tag))
                    && GeoPoint.DistanceNm(friend.Position, Leader(plan, s.Desron).Position) < 0.01 && friend.Strength > 0
                    && Math.Abs(friend.Strength - friend.Units.Sum(u => BattleOdds.Strength(u))) < 1e-9, $"its friends: the player's group, where it is and how strong ({friend.Strength:0.0})");
        Assert.True(friendBoat.Units.Single().Tag == Of(plan, s.Desron).Single(u => u.Kind == BattleUnitKind.Submarine).Tag, "and his submarine, alone");
        Assert.True(AlliedPicture(s, plan, friends: false).Friends.Count == 0, "(none read: none)");

        // The enemy's picture of the same battle: its own groups, every unit of ours a contact whoever commands it, no friends.
        BattlePicture theirs = BattlePictures.Of(plan, state, s.Sim.Catalog, Red, 10, Reads(plan, u => u.SideId == Red), TracksOnEverything(plan), BattlePictures.Commanded(plan), null,
                                                 Reads(plan, u => u.SideId == Blue));
        List<string> ours = plan.Units.Where(u => u.SideId == Blue && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Aircraft)).Select(u => u.Tag).ToList();
        Assert.True(theirs.Groups.Single().Id == s.Frunze.Id && theirs.Contacts.Select(c => c.Key).OrderBy(k => k).SequenceEqual(ours.OrderBy(k => k)) && theirs.Friends.Count == 0
                    && theirs.Datums.Single().MoverId == 9002, "the enemy's picture: the allies' units contacts as the player's, no friends, its own intelligence");

        // A group sent to sail with the player's group guards it where the friends' read has it.
        NoOrders(s);
        s.Flotilla.Mission = new GroupMission { Kind = MissionKind.Follow, TargetId = s.Desron.Id, Point = s.Desron.Position };
        BattlePlan following = Settled(s);
        Dictionary<string, BattlePictures.UnitRead> his = Reads(following, u => u.SideId == Blue && !u.Allied);
        GeoPoint moved = GeoPoint.Offset(Leader(following, s.Desron).Position, 180, 7);
        his[Leader(following, s.Desron).Tag].Position = moved;
        GroupPicture helper = BattlePictures.Of(following, state, s.Sim.Catalog, Key, 10, Reads(following, u => u.Allied), TracksOnEverything(following), BattlePictures.Commanded(following), null, his).Groups.Single();
        Assert.True(helper.Intent == BattleIntent.Escort && helper.Guards == s.Desron.Id && helper.GuardAt is GeoPoint guarded && GeoPoint.DistanceNm(guarded, moved) < 0.01 && helper.Mission == MissionWeight.Vital,
                    "sent to sail with his group: it guards it, where the friends' read has his leader now");
    }

    // --- 6. No order against a friend ---------------------------------------------------------------------------------------------------

    private static readonly FixedCatalog Catalog = new FixedCatalog();

    // A deck of the allies' for the air commander: its types aboard, every loadout ready for a strike and a CAP (BattleAirOpsTests' deck).
    private static DeckPicture Deck(string tag, string nation, GeoPoint at, DeckKind kind, params (string Type, int Count)[] aboard)
    {
        var read = new AirPictures.DeckRead { Tag = tag, Name = tag, Nation = nation, Kind = kind, Position = at };
        foreach (var (type, count) in aboard)
        {
            var a = new AirPictures.AboardRead { Type = type, Count = count };
            foreach (LoadoutSpec loadout in Catalog.Aircraft(type).Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = count, StrikeReady = count, CapReady = count });
            read.Aboard.Add(a);
        }
        return AirPictures.Deck(Catalog, read);
    }

    // Every planner's look at a picture, in the session's order (the ASW hunts, the surface commander with the side plan, the salvos,
    // the submarines, the air commander with its decks, strikes, SEAD, field strikes, CAP rules and EW, the ASW's aircraft), its orders
    // and the memory they left.
    private static (List<CommandOrder> Orders, CommanderMemory Memory) Planned(BattlePicture picture, double again = 0)
    {
        var memory = new CommanderMemory();
        var orders = new List<CommandOrder>();
        void Look()
        {
            orders.AddRange(AswCommander.Hunts(picture, memory));
            orders.AddRange(BattleCommander.Plan(picture, null, memory));
            orders.AddRange(SalvoPlanner.Plan(picture, memory));
            orders.AddRange(SubCommander.Plan(picture, memory));
            orders.AddRange(AirCommander.Plan(picture, memory));
            orders.AddRange(AswCommander.Air(picture, memory));
        }
        Look();
        if (again > 0)
        {
            picture.Minutes += again;
            Look();
        }
        return (orders, memory);
    }

    // The proof: the player's ships, an allied group and the enemy close together; the allied commander's picture made with a track on
    // EVERYTHING, the player's units and its own among them; every planner that names a target runs on it (two looks), with decks to
    // strike from and ASW aircraft to hunt with. No order and nothing its memory keeps names a unit of the player's; nothing in a target's,
    // a contact's, an emitter's or a hunt's place is a unit of its own campaign side; no threat it turns from is where one of ours is.
    // And it does plan: its group goes for an enemy ship, its salvos, its strike, its boat and its hunt are on the enemy's units, the
    // player's submarine, nearer than the enemy's, never hunted.
    public static void NoOrderOfTheAlliedCommanderNamesAFriend()
    {
        var (s, plan) = ThreeCommands();
        HashSet<string> blue = new HashSet<string>(plan.Units.Where(u => u.SideId == Blue).Select(u => u.Tag)), red = new HashSet<string>(plan.Units.Where(u => u.SideId == Red).Select(u => u.Tag));
        HashSet<string> his = new HashSet<string>(plan.Units.Where(u => u.SideId == Blue && !u.Allied).Select(u => u.Tag));
        BattleUnit hisBoat = Of(plan, s.Desron).Single(u => u.Kind == BattleUnitKind.Submarine), theirBoat = Of(plan, s.Frunze).Single(u => u.Kind == BattleUnitKind.Submarine);
        GeoPoint flotilla = Leader(plan, s.Flotilla).Position;
        Assert.True(GeoPoint.DistanceNm(hisBoat.Position, flotilla) < GeoPoint.DistanceNm(theirBoat.Position, flotilla), "(the player's submarine nearer the allies than the enemy's)");

        BattlePicture picture = AlliedPicture(s, plan);
        picture.DeckOps = true;
        BattleUnit field = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.Allied);
        picture.Decks.Add(Deck(field.Tag, "US", field.Position, DeckKind.Airfield, ("wp_tu-22m", 12), ("usaf_f-4e", 8)));
        var helos = new DeckPicture { Tag = Leader(plan, s.Flotilla).Tag, Name = "Haruna", Nation = "Japan", Kind = DeckKind.Cvs, Position = flotilla };
        var type = new AboardPicture { Type = "sh-60", Count = 3, Helicopter = true };
        type.Loadouts.Add(new LoadoutPicture { Name = "ASW", Ready = 3, Role = AirRole.Asw, RadiusNm = 100 });
        helos.Aboard.Add(type);
        picture.AswDecks.Add(helos);
        Assert.True(picture.Friends.Count == 2 && picture.Contacts.All(c => red.Contains(c.Key)), "(its picture: friends, and the enemy's units alone as contacts)");

        var (orders, memory) = Planned(picture, again: 1);
        string said = string.Join(" | ", orders.Select(o => o.Describe()));
        List<(string Path, string Text)> all = Walk(orders, memory);
        Assert.True(orders.Count > 5 && all.Count > 100, $"(it plans: {orders.Count} orders)");
        List<(string Path, string Text)> friendly = all.Where(x => his.Contains(x.Text)).ToList();
        Assert.True(friendly.Count == 0, $"no order nor memory names a unit of the player's: {string.Join(", ", friendly.Take(5).Select(x => $"{x.Path}={x.Text}"))}");
        // (A target's place: a member named for a target, an emitter or a contact; the keys of what its memory keeps by target (its salvos,
        // its last strikes); a hunt's submarine; what its fighters are sent at.)
        bool Aimed(string path) => new[] { "Target", "Emitter", "Contact", "ClosingOn" }.Any(path.Contains)
                                   || new[] { "Salvos{key}", "LastStrikeOn{key}", "Hunts[].Key", "Intercepts[]", "Identifying[].Item1", "Investigating[].Item1", "BoatsHeld[].Item2" }.Any(path.EndsWith);
        List<(string Path, string Text)> aimed = all.Where(x => Aimed(x.Path)).ToList();
        List<(string Path, string Text)> own = aimed.Where(x => blue.Contains(x.Text)).ToList();
        Assert.True(aimed.Any(x => red.Contains(x.Text)) && own.Count == 0, $"nothing in a target's place is a unit of ours: {string.Join(", ", own.Take(5).Select(x => $"{x.Path}={x.Text}"))}");
        List<GeoPoint> ours = plan.Units.Where(u => u.SideId == Blue && u.Kind != BattleUnitKind.Field && u.Kind != BattleUnitKind.Land).Select(u => u.Position).ToList();
        List<GeoPoint> threats = orders.OfType<WithdrawOrder>().SelectMany(o => o.Threats).ToList();
        Assert.True(threats.All(t => ours.All(o => GeoPoint.DistanceNm(o, t) > 0.5)), "no threat it turns from is where a ship of ours is");

        // It plans for the allied side: each planner on the enemy's units.
        GroupMemory group = memory.Of(s.Flotilla.Id);
        Assert.True(group.TargetKey != null && red.Contains(group.TargetKey) && orders.OfType<PostureOrder>().Any(o => o.GroupId == s.Flotilla.Id), $"the surface commander: its group on an enemy ship ({said})");
        Assert.True(orders.OfType<RoleOrder>().Any() || memory.Side.MainEffort == s.Flotilla.Id, $"the side plan: its group the main effort ({memory.Side.MainEffort})");
        List<CommandOrder> salvos = orders.Where(o => o is SalvoOrder || o is SalvoNote).ToList();
        Assert.True(salvos.Count > 0 && salvos.All(o => (o as SalvoOrder)?.TargetKey is string k ? red.Contains(k) : (o as SalvoNote)?.TargetKey is string n ? red.Contains(n) : true)
                    && (orders.OfType<SalvoOrder>().Any() || memory.Salvos.Keys.Any(red.Contains) || orders.OfType<SalvoNote>().Any(n => n.TargetKey != null)),
                    $"the salvos: on the enemy's ships ({string.Join(" | ", salvos.Select(o => o.Describe()))})");
        StrikeOrder strike = orders.OfType<StrikeOrder>().FirstOrDefault();
        Assert.True(strike != null && red.Contains(strike.TargetKey), $"the air commander: a strike on an enemy unit ({strike?.Describe()})");
        Assert.True(orders.OfType<DeckReadyOrder>().Any() || orders.OfType<DeckLaunchOrder>().Any() || orders.OfType<CapOrder>().Any() || orders.OfType<ScoutOrder>().Any(), "the decks: readied or flown");
        SubMemory boat = memory.SubOf(Of(plan, s.Flotilla).Single(u => u.Kind == BattleUnitKind.Submarine).Tag);
        Assert.True(boat.TargetKey != null && red.Contains(boat.TargetKey) && orders.OfType<SubPostureOrder>().Any(), $"the submarines: its boat on an enemy unit ({boat.TargetKey})");
        List<HuntMemory> hunts = memory.Asw.Hunts.Values.ToList();
        Assert.True(hunts.Count == 1 && hunts[0].Key == theirBoat.Tag && orders.OfType<HuntNote>().Any(), $"the ASW: one hunt, on the enemy's submarine, never the player's nearer one ({hunts.Count})");
        Assert.True(orders.OfType<AswLaunchOrder>().Any(), "its helicopters sent to it");
    }

    // The mirror: the enemy's commander does not care who commands our ships. Its picture of that battle, the orders of every planner
    // on it and the memory they leave are the same, member for member, with the allied units marked (and under their orders) and with
    // the markers taken off.
    public static void TheEnemysPictureAndPlansAreTheSameWhoeverCommandsOurShips()
    {
        var (s, plan) = ThreeCommands();
        string Enemy()
        {
            BattlePicture picture = BattlePictures.Of(plan, s.State, s.Sim.Catalog, Red, 10, Reads(plan, u => u.SideId == Red), TracksOnEverything(plan), BattlePictures.Commanded(plan));
            picture.DeckOps = true;
            BattleUnit field = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.SideId == Red);
            picture.Decks.Add(Deck(field.Tag, "Soviet", field.Position, DeckKind.Airfield, ("wp_tu-22m", 12), ("wp_su-15", 8)));
            string before = Dump(picture);
            var (orders, memory) = Planned(picture, again: 1);
            Assert.True(orders.Count > 5 && picture.Contacts.Count > 0, "(the enemy plans)");
            return before + "\n--\n" + Dump(orders, memory);
        }
        Assert.True(plan.Units.Any(u => u.Allied && u.Intent != null), "(allied units, under their orders)");
        string marked = Enemy();
        BattleOrders.Release(plan);
        BattleSides.Unmark(plan);
        string unmarked = Enemy();
        string[] a = marked.Split('\n'), b = unmarked.Split('\n');
        int differs = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i], -1);
        Assert.True(marked == unmarked, $"the enemy's picture and plans differ ({a.Length} lines against {b.Length})" + (differs >= 0 ? $" at line {differs + 1}: {a[differs]} / {b[differs]}" : ""));
        Assert.True(a.Length > 500, $"(a picture and plans worth comparing: {a.Length} lines)");
    }

    // --- 7. Odds with the player's force in reach ---------------------------------------------------------------------------------------

    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static UnitPicture Ship(string tag, int aaw, int asuw, GeoPoint at)
    {
        var unit = new UnitPicture { Tag = tag, UnitIni = "x", Name = tag, Position = at, CourseDeg = 90, SpeedKn = 15, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(aaw, asuw, 3, 0), Role = ContactRole.Combatant };
        unit.Weapons.Add(Harpoon());
        return unit;
    }

    // (Allied battle AI, package 2) Anti-ship rounds with their seekers as game 0.9.3's files give them:
    // a Harpoon's switches on 8 nm from its aim and sees 20 nm (usn_rgm-84a.ini); an SS-N-19's 30 and 35 (wp_ss-n-19.ini), a lofting
    // round (its flight's TerminalNm zeroed by the Game layer's read, as for TerminalLoft) out beyond 100 nm at 1,525 kn.
    private static WeaponPicture Harpoon(int rounds = 8) =>
        new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = rounds, Full = rounds, SeekerOnNm = 8, SeekerNm = 20 };

    private static WeaponPicture Granit(int rounds = 20) =>
        new WeaponPicture
        {
            Ammo = "ssn19", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 270, Rounds = rounds, Full = rounds, SpeedKn = 1100, TerminalSpeedKn = 1100,
            TerminalNm = 0, LoftSpeedKn = 1525, LoftBeyondNm = 100, SeekerOnNm = 30, SeekerNm = 35,
        };

    // An allied frigate holding 50 nm from an enemy cruiser, on the same picture but for its friends: alone it leaves (odds 0.4); with
    // the player's group of three destroyers within its doctrine's support range it stays and fights (the fight weighed with them on its
    // side, as its side's own other groups there); with that group out of reach, or only a submarine of his beside it, it leaves as when
    // alone. An enemy side's picture has no friends: its odds are its own.
    public static void AnAlliedGroupWeighsTheFightWithThePlayersForceInReach()
    {
        Doctrine doctrine = Doctrine.Generic;
        Posture? Decides(Action<BattlePicture> friends, out double ours)
        {
            var frigate = new GroupPicture { Id = 1, Name = "Frigate", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here, PlanTelegraph = BattleOrders.AheadStandard };
            frigate.HoldLoop.AddRange(new[] { GeoPoint.Offset(Here, 0, 6), GeoPoint.Offset(Here, 180, 6) });
            frigate.Units.Add(Ship("ff", 2, 3, Here));
            var picture = new BattlePicture { SideId = Key, Minutes = 10 };
            picture.Groups.Add(frigate);
            picture.Contacts.Add(new ContactPicture
            {
                Key = "cg", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, 50), Classified = true, Identified = true, Rating = new AutoResolve.Rating(5, 8, 3, 0), ReachNm = 65,
                Role = ContactRole.Combatant, Name = "cg", CourseDeg = 270, SpeedKn = 0,
            });
            friends?.Invoke(picture);
            ours = BattleOdds.Ours(picture, doctrine, frigate);
            IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(picture, doctrine, new CommanderMemory());
            return orders.OfType<PostureOrder>().Where(o => o.GroupId == 1).Select(o => (Posture?)o.To).LastOrDefault() ?? BattleCommander.Baseline(frigate);
        }
        FriendPicture Group(double nm, bool submarine = false)
        {
            var friend = new FriendPicture { Id = 2, Name = "DESRON", Submarine = submarine };
            for (int i = 0; i < (submarine ? 1 : 3); i++)
                friend.Units.Add(Ship($"dd{i}", 3, 6, GeoPoint.Offset(Here, 270, nm + i)));
            return friend;
        }
        double support = doctrine.SupportNm;
        Posture? alone = Decides(null, out double own);
        Assert.True(alone == Posture.Withdraw && Math.Abs(own - 4) < 1e-9, $"alone against a cruiser: it leaves ({alone}, its strength {own:0.0})");
        Posture? beside = Decides(p => p.Friends.Add(Group(support / 2)), out double with);
        Assert.True(beside != Posture.Withdraw && beside != Posture.StandOff && Math.Abs(with - (4 + 3 * 7.5)) < 1e-9,
                    $"with the player's group {support / 2:0} nm off: it stays and fights ({beside}, its side's strength {with:0.0})");
        Posture? far = Decides(p => p.Friends.Add(Group(support + 10)), out double without);
        Assert.True(far == Posture.Withdraw && Math.Abs(without - own) < 1e-9, $"the player's group beyond the support range ({support + 10:0} nm): as alone ({far})");
        Posture? boat = Decides(p => p.Friends.Add(Group(5, submarine: true)), out double under);
        Assert.True(boat == Posture.Withdraw && Math.Abs(under - own) < 1e-9, $"only a submarine of his beside it: as alone ({boat})");
        Assert.True(BattleOdds.Friends(new BattlePicture { SideId = Red }, doctrine, new GroupPicture { HoldsAt = Here }) == 0, "an enemy side: no friends, nothing added");
    }

    // --- 8. Doctrine, memory and words by key --------------------------------------------------------------------------------------------

    // The allied side fights by its own nations' doctrines: its groups' own (the JMSDF's for Escort Flotilla 3), the side plan's and the
    // salvos' its groups', never the enemy's. Its decisions' words are its own: what it leaves for is "the enemy" (an enemy commander's
    // log says "us"), and its log lines carry their own prefix, so that the battle report's "enemy intentions" never take an ally's:
    // an allied commander's salvo and withdrawal are not told as the enemy's, the enemy's own are.
    public static void TheAlliedSideHasItsOwnDoctrineAndItsOwnWords()
    {
        var (s, plan) = ThreeCommands();
        BattlePicture picture = AlliedPicture(s, plan);
        GroupPicture group = picture.Groups.Single();
        Doctrine own = Doctrine.Of(group.Nation), soviet = Doctrine.Of("Soviet");
        Assert.True(group.Nation == "Japan" && own.Name != soviet.Name && own.Name != Doctrine.Generic.Name, $"(the flotilla's doctrine its navy's: {own.Name})");
        var (orders, memory) = Planned(picture);
        Assert.True(orders.OfType<PostureOrder>().Where(o => o.GroupId == group.Id).All(o => o.Doctrine == own.Name) && orders.OfType<PostureOrder>().Any(o => o.GroupId == group.Id),
                    $"its group decides by its own navy's doctrine ({string.Join(", ", orders.OfType<PostureOrder>().Select(o => o.Doctrine).Distinct())})");
        Assert.True(orders.OfType<SalvoOrder>().All(o => o.Doctrine == own.Name), "its salvos by its shooters' doctrine");
        Assert.True(memory.Groups.Keys.All(id => id == s.Flotilla.Id), "its memory: its own groups' alone");

        // Words: a group with no business fighting that leaves once its side holds a contact.
        string Leaves(string key)
        {
            var scout = new GroupPicture { Id = 1, Name = "Scout", Nation = "Generic", Intent = BattleIntent.Withdraw, Why = BreakAway.Scout, Commanded = true, HoldsAt = Here, ExitAt = GeoPoint.Offset(Here, 270, 150) };
            scout.Units.Add(Ship("s", 2, 3, Here));
            var p = new BattlePicture { SideId = key, Minutes = 5 };
            p.Groups.Add(scout);
            p.Contacts.Add(new ContactPicture { Key = "c", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, 80), Classified = true, Name = "surface contact" });
            return BattleCommander.Plan(p, Doctrine.Generic, new CommanderMemory()).OfType<PostureOrder>().Single(o => o.To == Posture.Withdraw).Reason;
        }
        Assert.True(Leaves(Red).Contains("its side knows of us (1 contact)") && Leaves(Key).Contains("its side knows of the enemy (1 contact)") && !Leaves(Key).Contains(" us "),
                    $"an enemy commander leaves for \"us\", the allied one for \"the enemy\" ({Leaves(Key)})");
        Assert.True(new BattlePicture { SideId = Key }.TheOthers == "the enemy" && new BattlePicture { SideId = Red }.TheOthers == "us", "(the picture's word for its contacts)");

        // The log: the allied commander's lines are not the enemy's intentions.
        Assert.True(BattleSides.LogPrefix(Red) == "Battle AI: " && BattleSides.LogPrefix(Key) == BattleSides.AlliedLogPrefix && !BattleSides.AlliedLogPrefix.StartsWith(BattleSides.EnemyLogPrefix)
                    && !BattleSides.EnemyLogPrefix.StartsWith(BattleSides.AlliedLogPrefix), "each commander's log prefix its own");
        string[] lines =
        {
            "12 min: salvo 1 (JMSDF) on the Kirov: 8 missiles (6 to swamp its air defence), Haruna 8 ssm at 12.5 min (40 nm), all arriving at 15.0 min (massed).",
            "14 min: Escort Flotilla 3: withdraws at telegraph 5 away from 2 contacts (its anti-ship missiles spent: 0 % left).",
            // ((1.0.1 intentions) A salvo is told as fired: its shots.)
            "13 min: salvo 1 on the Kirov: Haruna fires 8 ssm (its part).",
        };
        var allied = new EnemyIntentions();
        var enemy = new EnemyIntentions();
        foreach (string line in lines)
        {
            allied.Add(BattleSides.LogPrefix(Key) + line);
            enemy.Add(BattleSides.LogPrefix(Red) + line);
        }
        Assert.True(allied.Count == 0 && allied.Summary(s.State.Now).Count == 0, "an allied commander's lines: none of the enemy's intentions");
        Assert.True(enemy.Count == 2 && enemy.Summary(s.State.Now).Count == 2, "(the enemy commander's own: told)");
        Assert.True(AiTestLog.Classify(AiLogLevel.Info, BattleSides.LogPrefix(Key) + lines[0]).Count == 0 && AiTestLog.Classify(AiLogLevel.Info, BattleSides.LogPrefix(Red) + lines[0]).Count > 0,
                    "nor are they counted as the test report's battle AI lines (the enemy's are)");
    }

    // --- 9. The allies' fire kept clear of the player's units (Core/BattleAI/KeepClear) ------------------------------
    // The game's seekers do not tell sides apart: no anti-ship missile, ASW weapon or torpedo of the allied commander's is released with
    // one of the player's units it could take within the keep-clear radius of the aim, and no offensive jam order is given with one in
    // the jammer's cone. Each kind is held with a friend inside the radius and released with it outside; an enemy's picture (no friends)
    // is never held.

    private static FriendPicture FriendShip(string name, GeoPoint at)
    {
        var friend = new FriendPicture { Id = 90, Name = name };
        friend.Units.Add(Ship(name, 3, 6, at));
        return friend;
    }

    private static FriendPicture FriendBoat(string name, GeoPoint at, double depthM)
    {
        var friend = new FriendPicture { Id = 91, Name = name, Submarine = true };
        UnitPicture boat = Ship(name, 0, 4, at);
        boat.DepthM = depthM;
        friend.Units.Add(boat);
        return friend;
    }

    private static ContactPicture Enemy(string key, GeoPoint at, TrackKind kind = TrackKind.Surface, double course = 0, double speed = 0, double age = 0) =>
        new ContactPicture
        {
            Key = key, Kind = kind, Position = at, Classified = true, Identified = true, Rating = new AutoResolve.Rating(2, 6, 3, 0), Role = ContactRole.Combatant, Name = key,
            ReachNm = 65, AgeMinutes = age, CourseDeg = speed > 0 ? course : (double?)null, SpeedKn = speed,
        };

    private static string Told(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // The rule itself, by weapon: an anti-ship missile is held by a ship or a surfaced boat within 10 nm of the aim, never by a
    // submerged boat; an ASW weapon by a submarine within 3 nm, never by a ship; a torpedo by a submarine within 3 nm, and by a ship
    // when it takes ships; a jam by a ship, a surfaced boat or an aircraft within the jammer's reach and cone. The nearest friend is
    // named. With no friends (every enemy side's picture) nothing is ever held.
    public static void TheKeepClearRuleHoldsByWhatTheWeaponCouldTake()
    {
        GeoPoint aim = GeoPoint.Offset(Here, 90, 40);
        List<KeepClear.Friend> Friends(params (string Name, double Nm, bool Submarine, bool Surfaced)[] those) =>
            those.Select(f => new KeepClear.Friend(f.Name, GeoPoint.Offset(aim, 0, f.Nm), f.Submarine, f.Surfaced)).ToList();
        Assert.True(KeepClear.AntiShipNm == 10 && KeepClear.SeekerMarginNm == 2 && KeepClear.AswNm == 3,
                    "(the radii: 10 nm at least for anti-ship missiles, their seeker's switch-on distance + 2 nm; 3 nm for ASW weapons and torpedoes)");
        // Anti-ship missiles (a Harpoon's radius at a target: 10 nm).
        double harpoon = KeepClear.AntiShipRadiusNm(Harpoon(), atPoint: false);
        KeepClear.Held held = KeepClear.AntiShip(Friends(("Far", 9.5, false, true), ("Near", 4, false, true)), aim, harpoon);
        Assert.True(held != null && held.Name == "Near" && Math.Abs(held.Nm - 4) < 0.01 && held.RadiusNm == 10 && held.Text == "Near is within 10 nm of the aim", $"a ship 4 nm from the aim holds it ({held?.Text})");
        Assert.True(KeepClear.AntiShip(Friends(("Ship", 10.5, false, true)), aim, harpoon) == null, "a ship 10.5 nm from the aim does not");
        Assert.True(KeepClear.AntiShip(Friends(("Boat", 2, true, false)), aim, harpoon) == null && KeepClear.AntiShip(Friends(("Boat", 2, true, true)), aim, harpoon) != null,
                    "a submerged boat does not hold an anti-ship missile, one on the surface does");
        // ASW weapons.
        Assert.True(KeepClear.Asw(Friends(("Boat", 2.5, true, false)), aim)?.Text == "Boat is within 3 nm of the aim" && KeepClear.Asw(Friends(("Boat", 3.5, true, false)), aim) == null,
                    "a submarine 2.5 nm from the drop holds an ASW weapon, one 3.5 nm off does not");
        Assert.True(KeepClear.Asw(Friends(("Ship", 1, false, true)), aim) == null, "a ship never holds an ASW weapon");
        // Torpedoes.
        Assert.True(KeepClear.Torpedo(Friends(("Boat", 2, true, false)), aim, takesShips: false) != null && KeepClear.Torpedo(Friends(("Ship", 2, false, true)), aim, takesShips: false) == null
                    && KeepClear.Torpedo(Friends(("Ship", 2, false, true)), aim, takesShips: true) != null && KeepClear.Torpedo(Friends(("Ship", 4, false, true)), aim, takesShips: true) == null,
                    "a torpedo: a submarine within 3 nm always, a ship within 3 nm when it takes ships");
        // Jamming: a jammer at Here aimed east, reaching 80 nm with a 60 deg cone (and the 10 deg margin: 40 deg either side).
        List<KeepClear.Friend> At(double bearing, double nm, bool submarine = false, bool surfaced = true) =>
            new List<KeepClear.Friend> { new KeepClear.Friend("Friend", GeoPoint.Offset(Here, bearing, nm), submarine, surfaced) };
        Assert.True(KeepClear.Jam(At(100, 60), Here, aim, 80, 60)?.Text == "Friend is in its jammer's cone, 60 nm off", "a friend 10 deg off the jam's axis, in reach: held");
        Assert.True(KeepClear.Jam(At(135, 60), Here, aim, 80, 60) == null && KeepClear.Jam(At(90, 85), Here, aim, 80, 60) == null, "45 deg off its axis, or beyond its reach: not");
        Assert.True(KeepClear.Jam(At(90, 30, submarine: true, surfaced: false), Here, aim, 80, 60) == null && KeepClear.Jam(At(90, 30, submarine: true), Here, aim, 80, 60) != null,
                    "a submerged boat is not jammed, a surfaced one is");
        Assert.True(KeepClear.Jam(At(270, 0.2), Here, aim, 80, 60) != null, "alongside the jammer: held whatever the bearing");
        // On a picture: its friends as read (a boat's depth: on the surface down to 5 m; not read: taken for surfaced); none for an enemy side.
        var picture = new BattlePicture { SideId = Key, Minutes = 10 };
        picture.Friends.Add(FriendBoat("Boat", GeoPoint.Offset(aim, 0, 2), depthM: 60));
        WeaponPicture[] rounds = { Harpoon() };
        Assert.True(KeepClear.AntiShip(picture, aim, rounds, atPoint: false) == null && KeepClear.Asw(picture, aim)?.Name == "Boat" && KeepClear.Torpedo(picture, aim, takesShips: false) != null,
                    "a friend's boat at 60 m: clear for an anti-ship missile, held for an ASW weapon and a torpedo");
        picture.Friends[0].Units[0].DepthM = 0;
        Assert.True(KeepClear.AntiShip(picture, aim, rounds, atPoint: false)?.Name == "Boat", "the same boat on the surface (or its depth not read): held for an anti-ship missile too");
        var group = new GroupPicture { Id = 1, Name = "Flotilla", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here };
        group.Units.Add(Ship("a", 4, 6, Here));
        picture.Groups.Add(group);
        picture.Contacts.Add(Enemy("cg", aim));
        picture.Contacts.Add(Enemy("far", GeoPoint.Offset(aim, 90, 30)));
        picture.Contacts.Add(Enemy("ssn", GeoPoint.Offset(aim, 0, 1), TrackKind.Submarine));
        Assert.True(KeepClear.KeptClear(picture).Single() is var kept && kept.Key == "a" && kept.Value.SequenceEqual(new[] { "cg" }),
                    $"the surface contacts kept clear of its ship's single shots: the one beside the friend ({string.Join(", ", KeepClear.KeptClear(picture).SelectMany(e => e.Value))})");
        var enemy = new BattlePicture { SideId = Red, Minutes = 10 };
        enemy.Groups.Add(group);
        enemy.Contacts.Add(Enemy("cg", aim));
        // (Even a round whose seeker was not read, which holds wherever a friend is: an enemy side has none.)
        var unread = new WeaponPicture { Ammo = "x", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 4 };
        Assert.True(enemy.Friends.Count == 0 && KeepClear.AntiShip(enemy, aim, new[] { unread }, atPoint: true) == null && KeepClear.Asw(enemy, aim) == null
                    && KeepClear.Torpedo(enemy, aim, true) == null && KeepClear.KeptClear(enemy).Count == 0 && KeepClear.FriendsOf(enemy).Count == 0,
                    "an enemy side's picture has no friends: never held");
    }

    // The anti-ship radius is the round's own (the game's code, 0.9.3: its seeker switches on within
    // TerminalApproachDist of its aim, and then takes any echo within its seeker's range, whatever its side): at a target the larger
    // of 10 nm and its switch-on distance + 2 nm; at a point (a datum, an ESM fix) its seeker's range too, a round that finds nothing
    // there flying on with its seeker open. A lofting round (its flight's TerminalNm zeroed) keeps it; a mixed salvo takes its
    // largest; a round not read holds wherever a friend is, said so.
    public static void TheAntiShipRadiusIsTheRoundsOwn()
    {
        double Radius(double on, double seeker, double reach, bool atPoint) => KeepClear.AntiShipRadiusNm(on, seeker, reach, atPoint);
        // The game's figures (TerminalApproachDist, the larger seeker range, MaxLaunchRange).
        Assert.True(Radius(8, 20, 65, false) == 10 && Radius(8, 20, 65, true) == 20, "a Harpoon: 10 nm at a target, 20 at a point");
        Assert.True(Radius(30, 35, 270, false) == 32 && Radius(30, 35, 270, true) == 35, "an SS-N-19: 32 nm at a target, 35 at a point");
        Assert.True(Radius(32, 40, 250, false) == 34 && Radius(32, 40, 250, true) == 40, "an AS-4: 34 and 40");
        Assert.True(Radius(18, 160, 160, false) == 20 && Radius(18, 160, 160, true) == 160, "an AS-6: 20 and 160");
        Assert.True(Radius(14, 50, 250, false) == 16 && Radius(50, 50, 248, false) == 52,
                    "an anti-ship Tomahawk 16; an SS-N-3b, launcher-guided (its switch-on read as its seeker's range), 52");
        Assert.True(Radius(1000, 10, 13.5, false) == 15.5, "a round on from its launch (TerminalApproachDist 1,000): no farther than its reach + 2");
        Assert.True(KeepClear.AntiShipRadiusNm(Granit(), atPoint: false) == 32 && Granit().TerminalNm == 0, "a lofting round (its flight's TerminalNm 0) keeps its 32 nm");
        Assert.True(KeepClear.AntiShipRadiusNm(new[] { Harpoon(), Granit() }, atPoint: false) == 32 && KeepClear.AntiShipRadiusNm(new[] { Harpoon(), Granit() }, atPoint: true) == 35,
                    "a mixed salvo: its largest");
        var unread = new WeaponPicture { Ammo = "x", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 4 };
        Assert.True(double.IsPositiveInfinity(KeepClear.AntiShipRadiusNm(unread, atPoint: false)) && double.IsPositiveInfinity(KeepClear.AntiShipRadiusNm(new WeaponPicture[0], atPoint: false))
                    && double.IsPositiveInfinity(KeepClear.AntiShipRadiusNm(new[] { Harpoon(), unread }, atPoint: false)), "not read, or none: unbounded");
        GeoPoint aim = GeoPoint.Offset(Here, 90, 40);
        KeepClear.Held far = KeepClear.AntiShip(new[] { new KeepClear.Friend("Elliot", GeoPoint.Offset(aim, 0, 150), false, true) }, aim, KeepClear.AntiShipRadiusNm(unread, atPoint: false));
        Assert.True(far?.Text == "Elliot is 150 nm from the aim and its missile's seeker was not read", $"held 150 nm off, said why ({far?.Text})");

        // A shooter's own single shots: a Kirov's SS-N-19s keep a cruiser clear with his ship 25 nm from it, a frigate's Harpoons do not.
        var picture = new BattlePicture { SideId = Key, Minutes = 10 };
        var group = new GroupPicture { Id = 1, Name = "Flotilla", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here };
        UnitPicture kirov = Ship("kirov", 6, 9, Here);
        kirov.Weapons.Clear();
        kirov.Weapons.Add(Granit());
        group.Units.Add(kirov);
        group.Units.Add(Ship("krivak", 3, 4, Here));
        picture.Groups.Add(group);
        picture.Contacts.Add(Enemy("cg", aim));
        picture.Friends.Add(FriendShip("Elliot", GeoPoint.Offset(aim, 90, 25)));
        Dictionary<string, List<string>> kept = KeepClear.KeptClear(picture);
        Assert.True(kept.Count == 1 && kept["kirov"].SequenceEqual(new[] { "cg" }), $"kept clear of the Kirov's shots alone ({string.Join("; ", kept.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}"))})");
    }

    // (The third fix round) The single shots kept clear are every allied ship's and boat's, not the salvo shooters' alone: a group
    // leaving (Withdraw: no salvo shooter), a convoy's escort (a convoy is neither commanded nor a shooter), a ship detached home and a
    // boat clearing its datum fire under the game's own auto-engage all the same. The enemy's picture: nothing.
    public static void EveryAlliedShipsSingleShotsAreKeptClear()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 40);
        BattlePicture Look(string side, bool friends)
        {
            var picture = new BattlePicture { SideId = side, Minutes = 10 };
            var leaving = new GroupPicture { Id = 1, Name = "Leaving", Nation = "Generic", Intent = BattleIntent.Withdraw, Commanded = true, HoldsAt = Here };
            leaving.Units.Add(Ship("leaver", 3, 4, Here));
            var convoy = new GroupPicture { Id = 2, Name = "Convoy", Nation = "Generic", Intent = BattleIntent.Withdraw, Convoy = true, HoldsAt = Here };
            convoy.Units.Add(Ship("escort", 3, 4, Here));
            picture.Groups.Add(leaving);
            picture.Groups.Add(convoy);
            picture.Detached.Add(Ship("cripple", 3, 4, Here));
            UnitPicture boat = Ship("ss", 0, 4, Here);
            picture.Submarines.Add(boat);
            picture.Contacts.Add(Enemy("cg", cruiser));
            if (friends)
                picture.Friends.Add(FriendShip("Elliot", GeoPoint.Offset(cruiser, 0, 6)));
            return picture;
        }
        BattlePicture allied = Look(Key, friends: true);
        var memory = new CommanderMemory();
        memory.SubOf("ss").Posture = SubPosture.Evade;
        Assert.True(SalvoPlanner.Shooters(allied, memory).Count == 0, $"(none of them a salvo shooter: {string.Join(", ", SalvoPlanner.Shooters(allied, memory).Select(s => s.Tag))})");
        Dictionary<string, List<string>> kept = KeepClear.KeptClear(allied);
        Assert.True(new[] { "leaver", "escort", "cripple", "ss" }.All(t => kept.TryGetValue(t, out List<string> keys) && keys.SequenceEqual(new[] { "cg" })) && kept.Count == 4,
                    $"each of them kept clear of the cruiser beside his ship ({string.Join("; ", kept.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}"))})");
        Assert.True(KeepClear.KeptClear(Look(Red, friends: false)).Count == 0, "the enemy's picture: nothing");

        // ((The fourth fix round) The same rule for the Game layer's other shooters, by their own radii: a Lynx's Sea Skuas (15.5 nm)
        // and a coastal battery's SS-N-2s or AS-4-like rounds (34 nm), with his ship 12 and 30 nm from two enemy ships.)
        GeoPoint elliot = GeoPoint.Offset(Here, 180, 60);
        var friendsNow = new List<KeepClear.Friend> { new KeepClear.Friend("Elliot", elliot, false, true), new KeepClear.Friend("Drum", GeoPoint.Offset(elliot, 90, 5), true, false) };
        var radii = new Dictionary<string, double> { ["lynx"] = 15.5, ["battery"] = 34, ["far"] = 10 };
        var targets = new[] { ("near", GeoPoint.Offset(elliot, 0, 12)), ("mid", GeoPoint.Offset(elliot, 270, 30)), ("beside the boat", GeoPoint.Offset(elliot, 90, 12)) };
        Dictionary<string, List<string>> others = KeepClear.KeptClearOf(radii, targets, friendsNow);
        Assert.True(others["lynx"].SequenceEqual(new[] { "near", "beside the boat" }) && others["battery"].SequenceEqual(new[] { "near", "mid", "beside the boat" }) && !others.ContainsKey("far"),
                    $"each by its own radius, his submerged boat not counted ({string.Join("; ", others.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}"))})");
        Assert.True(KeepClear.KeptClearOf(radii, targets, new List<KeepClear.Friend>()).Count == 0, "no friends: nothing");
    }

    // (The third fix round) The seeker figures as the catalogue reads them (WeaponSpec.SeekerOf, Units/UnitCatalog), on game 0.9.3's own
    // ammunition files: a Harpoon switches on 8 nm out and sees 20; an SS-N-19 30 and 35; an SS-N-3b, datalink-guided, 50 (its seeker's
    // range, not its TerminalApproachDist of 20); a Sea Skua, semi-active, sees 13.5 (the smaller of 1,000 and its reach, as the game
    // sets it, not its file's 20); a Walleye, TV-homing and launcher-guided, is on from its launch.
    public static void TheSeekerFiguresAreTheGameFiles()
    {
        (double On, double Seeker) Read(string file)
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(Path.Combine(TestPaths.Units, "ammunition", file + ".ini"));
            double Number(string key, double none) =>
                ini.TryGetValue("Guidance", out var keys) && keys.TryGetValue(key, out string value)
                && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n) ? n : none;
            return WeaponSpec.SeekerOf(Number("TerminalApproachDist", float.MaxValue), Number("SeekerActiveRange", 0), Number("SeekerPassiveRange", 0),
                                       (int)Number("MidCourseCorrection", 0), (int)Number("GuidanceType", 0), Number("MaxLaunchRange", 40));
        }
        Assert.True(Read("usn_rgm-84a") == (8, 20), $"a Harpoon: {Read("usn_rgm-84a")}");
        Assert.True(Read("wp_ss-n-19") == (30, 35), $"an SS-N-19: {Read("wp_ss-n-19")}");
        Assert.True(Read("wp_ss-n-3b") == (50, 50), $"an SS-N-3b, datalink-guided: {Read("wp_ss-n-3b")}");
        Assert.True(Read("wp_ss-n-12") == (25, 25), $"an SS-N-12, radio-command: {Read("wp_ss-n-12")}");
        Assert.True(Read("rn_sea_skua") == (1000, 13.5), $"a Sea Skua, semi-active: {Read("rn_sea_skua")}");
        Assert.True(Read("usn_walleye2").On == 10000, $"a Walleye, TV-homing: {Read("usn_walleye2")}");
        Assert.True(KeepClear.AntiShipRadiusNm(1000, 13.5, 13.5, atPoint: true) == 15.5, "(the Sea Skua's radius at a point: 15.5, as the Game layer's read of its own parameters)");
    }

    // A salvo: two allied ships in reach of an enemy cruiser 40 nm off. Clear, they fire. With one of the player's ships 8 nm from the
    // cruiser there is no salvo, at the target or at its datum, the commander says so once, and the cruiser is among the targets the
    // game's own single shots are held at; the next look says nothing more; the ship 12 nm off, they fire. His submerged boat beside the
    // cruiser holds nothing, the same boat on the surface does. A cruiser under way: the salvo's aim (where it is led to) is kept clear
    // too, of a ship more than 10 nm from where the cruiser is now. The enemy's commander, the same ships and target: never held.
    public static void AnAlliedSalvoIsHeldClearOfThePlayersShips()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 40);
        BattlePicture Look(string side, double minutes, ContactPicture target, params FriendPicture[] friends)
        {
            var group = new GroupPicture { Id = 1, Name = "Flotilla", Nation = "Generic", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
            group.Units.Add(Ship("a", 4, 6, Here));
            group.Units.Add(Ship("b", 4, 6, Here));
            var picture = new BattlePicture { SideId = side, Minutes = minutes };
            picture.Groups.Add(group);
            picture.Contacts.Add(target);
            picture.Friends.AddRange(friends);
            return picture;
        }
        IReadOnlyList<CommandOrder> clear = SalvoPlanner.Plan(Look(Key, 10, Enemy("cg", cruiser)), new CommanderMemory());
        Assert.True(clear.OfType<SalvoOrder>().Single().TargetKey == "cg" && !clear.OfType<KeepClearNote>().Any(), $"(clear: the allied ships fire: {Told(clear)})");

        var memory = new CommanderMemory();
        BattlePicture near = Look(Key, 10, Enemy("cg", cruiser), FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 8)));
        IReadOnlyList<CommandOrder> held = SalvoPlanner.Plan(near, memory);
        Assert.True(!held.OfType<SalvoOrder>().Any() && !memory.Salvos.ContainsKey("cg"), $"one of the player's ships 8 nm from the target: no salvo ({Told(held)})");
        Assert.True(held.OfType<KeepClearNote>().Single().Text == "holds its fire on the cg: Elliot is within 10 nm of the aim", $"said so ({Told(held)})");
        Assert.True(KeepClear.KeptClear(near).Count == 2 && KeepClear.KeptClear(near).Values.All(v => v.SequenceEqual(new[] { "cg" })),
                    "and the target among those its ships' own single shots are held at");
        IReadOnlyList<CommandOrder> again = SalvoPlanner.Plan(Look(Key, 11, Enemy("cg", cruiser), FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 8))), memory);
        Assert.True(!again.OfType<SalvoOrder>().Any() && !again.OfType<KeepClearNote>().Any(), $"the next look: still held, not said again ({Told(again)})");
        IReadOnlyList<CommandOrder> opened = SalvoPlanner.Plan(Look(Key, 12, Enemy("cg", cruiser), FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 12))), memory);
        Assert.True(opened.OfType<SalvoOrder>().Single().TargetKey == "cg", $"the ship 12 nm off: tried again, they fire ({Told(opened)})");
        IReadOnlyList<CommandOrder> closed = SalvoPlanner.Plan(Look(Key, 30, Enemy("cg", cruiser), FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 8))), new CommanderMemory());
        Assert.True(closed.OfType<KeepClearNote>().Count() == 1, "(a new spell is said again)");

        Assert.True(SalvoPlanner.Plan(Look(Key, 10, Enemy("cg", cruiser), FriendBoat("Drum", GeoPoint.Offset(cruiser, 0, 2), depthM: 60)), new CommanderMemory()).OfType<SalvoOrder>().Any(),
                    "his submerged boat 2 nm from the target: an anti-ship missile cannot take it, they fire");
        Assert.True(!SalvoPlanner.Plan(Look(Key, 10, Enemy("cg", cruiser), FriendBoat("Drum", GeoPoint.Offset(cruiser, 0, 2), depthM: 0)), new CommanderMemory()).OfType<SalvoOrder>().Any(),
                    "the same boat on the surface: held");

        // The aim: a cruiser making 30 kn east is led along its track; a ship of his 9 nm beyond the aim, more than 10 nm from the cruiser.
        SalvoOrder led = SalvoPlanner.Plan(Look(Key, 10, Enemy("cg", cruiser, course: 90, speed: 30)), new CommanderMemory()).OfType<SalvoOrder>().Single();
        GeoPoint ahead = GeoPoint.Offset(led.Aim, 90, 9);
        Assert.True(GeoPoint.DistanceNm(led.Aim, cruiser) > 1.5 && GeoPoint.DistanceNm(ahead, cruiser) > 10.5, $"(its aim led {GeoPoint.DistanceNm(led.Aim, cruiser):0.0} nm; the ship {GeoPoint.DistanceNm(ahead, cruiser):0.0} nm from the cruiser)");
        IReadOnlyList<CommandOrder> atAim = SalvoPlanner.Plan(Look(Key, 10, Enemy("cg", cruiser, course: 90, speed: 30), FriendShip("Elliot", ahead)), new CommanderMemory());
        Assert.True(!atAim.OfType<SalvoOrder>().Any() && atAim.OfType<KeepClearNote>().Single().Text.Contains("Elliot is within 10 nm of the aim"), $"held at its aim ({Told(atAim)})");

        // The enemy's commander with the same ships and target: no friends, never held.
        IReadOnlyList<CommandOrder> theirs = SalvoPlanner.Plan(Look(Red, 10, Enemy("cg", cruiser)), new CommanderMemory());
        Assert.True(theirs.OfType<SalvoOrder>().Single().Rounds == clear.OfType<SalvoOrder>().Single().Rounds && !theirs.OfType<KeepClearNote>().Any(), "an enemy commander: as ever");
    }

    // (Self-defence allowed.) An allied ship under missile attack fires back at its
    // attacker when the player's nearest ship is beyond its Harpoons' switch-on distance (8 nm) from it: his ship 9 nm off (inside the
    // usual 10) lets it fire, alone of its group, said so; 7 nm off holds it. Not under attack, an attacker not on its table (another
    // contact), a shot at a datum: held. Its single shots likewise. The enemy's commander: as ever.
    public static void AnAlliedShipUnderAttackFiresBackInSelfDefence()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 40);
        BattlePicture Look(string side, double friendNm, string attackedBy, double age = 0, bool friends = true)
        {
            var group = new GroupPicture { Id = 1, Name = "Flotilla", Nation = "Generic", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
            UnitPicture a = Ship("a", 4, 6, Here), b = Ship("b", 4, 6, Here);
            if (attackedBy != null)
            {
                a.AttackedBy = new List<string> { attackedBy };
                a.Inbound = 1;
            }
            group.Units.Add(a);
            group.Units.Add(b);
            var picture = new BattlePicture { SideId = side, Minutes = 10 };
            picture.Groups.Add(group);
            picture.Contacts.Add(Enemy("cg", cruiser, age: age));
            if (friends)
                picture.Friends.Add(FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, friendNm)));
            return picture;
        }
        IReadOnlyList<CommandOrder> back = SalvoPlanner.Plan(Look(Key, 9, "cg"), new CommanderMemory());
        SalvoOrder fired = back.OfType<SalvoOrder>().SingleOrDefault();
        Assert.True(fired != null && fired.SelfDefence && fired.Shots.All(s => s.ShooterTag == "a")
                    && back.OfType<KeepClearNote>().Single().Text == "a fires back at the cg in self-defence: Elliot is 9.0 nm from it",
                    $"under attack by the cruiser, his ship 9 nm from it: the attacked ship alone fires back, said so ({Told(back)})");
        IReadOnlyList<CommandOrder> inside = SalvoPlanner.Plan(Look(Key, 7, "cg"), new CommanderMemory());
        Assert.True(!inside.OfType<SalvoOrder>().Any() && inside.OfType<KeepClearNote>().Single().Text.Contains("holds its fire"),
                    $"his ship 7 nm from it, within the switch-on distance: held ({Told(inside)})");
        Assert.True(!SalvoPlanner.Plan(Look(Key, 9, null), new CommanderMemory()).OfType<SalvoOrder>().Any(), "not under attack: held");
        Assert.True(!SalvoPlanner.Plan(Look(Key, 9, "other"), new CommanderMemory()).OfType<SalvoOrder>().Any(), "under attack by another contact (its attacker not on its table): held");
        BattlePicture stale = Look(Key, 9, "cg", age: 2);
        SalvoOrder control = SalvoPlanner.Plan(Look(Red, 9, null, age: 2, friends: false), new CommanderMemory()).OfType<SalvoOrder>().SingleOrDefault();
        Assert.True(control != null && control.Datum, $"(the same stale track: the enemy's commander fires at its datum: {control?.Describe()})");
        Assert.True(!SalvoPlanner.Plan(stale, new CommanderMemory()).OfType<SalvoOrder>().Any(), "its track 2 min stale (a shot at a datum): never in self-defence, held");
        // Its single shots: the attacked ship's kept clear of nothing, its sister's still of the cruiser.
        Dictionary<string, List<string>> kept = KeepClear.KeptClear(Look(Key, 9, "cg"));
        Assert.True(!kept.ContainsKey("a") && kept["b"].SequenceEqual(new[] { "cg" }), $"its single shots likewise ({string.Join("; ", kept.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}"))})");
        Assert.True(KeepClear.KeptClear(Look(Key, 7, "cg")).ContainsKey("a"), "(7 nm: its single shots held too)");
        // The enemy's commander, its ship under attack or not: the same salvo.
        SalvoOrder theirs = SalvoPlanner.Plan(Look(Red, 9, "cg", friends: false), new CommanderMemory()).OfType<SalvoOrder>().Single();
        SalvoOrder plain = SalvoPlanner.Plan(Look(Red, 9, null, friends: false), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(!theirs.SelfDefence && theirs.Rounds >= plain.Rounds && !plain.SelfDefence, "an enemy commander: no self-defence exception (it is never held)");
    }

    // A long-seeker weapon keeps its own radius: an allied Kirov's SS-N-19 salvo (a lofting round,
    // switching on 30 nm out) at an enemy cruiser 45 nm off is held with one of the player's ships 25 nm beyond the cruiser and fired
    // with it 40 nm beyond; a Harpoon salvo with the ship 25 nm off is fired. The enemy's commander, the same ships: as ever.
    public static void ALongSeekerSalvoIsHeldFartherOut()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 45);
        BattlePicture Look(string side, WeaponPicture weapon, params FriendPicture[] friends)
        {
            var group = new GroupPicture { Id = 1, Name = "Kirov", Nation = "Generic", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
            foreach (string tag in new[] { "a", "b" })
            {
                UnitPicture ship = Ship(tag, 6, 9, Here);
                ship.Weapons.Clear();
                ship.Weapons.Add(weapon);
                group.Units.Add(ship);
            }
            var picture = new BattlePicture { SideId = side, Minutes = 10 };
            picture.Groups.Add(group);
            picture.Contacts.Add(Enemy("cg", cruiser));
            picture.Friends.AddRange(friends);
            return picture;
        }
        IReadOnlyList<CommandOrder> held = SalvoPlanner.Plan(Look(Key, Granit(), FriendShip("Elliot", GeoPoint.Offset(cruiser, 90, 25))), new CommanderMemory());
        Assert.True(!held.OfType<SalvoOrder>().Any() && held.OfType<KeepClearNote>().Single().Text == "holds its fire on the cg: Elliot is within 32 nm of the aim",
                    $"SS-N-19s, his ship 25 nm beyond the target: held ({Told(held)})");
        IReadOnlyList<CommandOrder> fired = SalvoPlanner.Plan(Look(Key, Granit(), FriendShip("Elliot", GeoPoint.Offset(cruiser, 90, 40))), new CommanderMemory());
        Assert.True(fired.OfType<SalvoOrder>().SingleOrDefault()?.TargetKey == "cg" && !fired.OfType<KeepClearNote>().Any(), $"his ship 40 nm beyond: fired ({Told(fired)})");
        IReadOnlyList<CommandOrder> harpoons = SalvoPlanner.Plan(Look(Key, Harpoon(), FriendShip("Elliot", GeoPoint.Offset(cruiser, 90, 25))), new CommanderMemory());
        Assert.True(harpoons.OfType<SalvoOrder>().SingleOrDefault()?.TargetKey == "cg", $"Harpoons with his ship 25 nm beyond: fired ({Told(harpoons)})");
        IReadOnlyList<CommandOrder> theirs = SalvoPlanner.Plan(Look(Red, Granit()), new CommanderMemory());
        Assert.True(theirs.OfType<SalvoOrder>().Single().Rounds == fired.OfType<SalvoOrder>().Single().Rounds && !theirs.OfType<KeepClearNote>().Any(), "an enemy commander: as ever");
    }

    // A missile strike: none is made on a ship with one of the player's ships within 10 nm of it (said once; made once it is clear);
    // one on its way is called back when he closes within 10 nm of its target; one stalled at its launch range fires at its datum only
    // when the datum is clear, else goes home without firing. The enemy's commander: as ever.
    public static void AnAlliedStrikeIsHeldClearOfThePlayersShips()
    {
        GeoPoint cruiser = GeoPoint.Offset(Here, 90, 150);
        BattlePicture Look(string side, double minutes, ContactPicture target, params FriendPicture[] friends)
        {
            var picture = new BattlePicture { SideId = side, Minutes = minutes };
            picture.Decks.Add(Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 20)));
            picture.Contacts.Add(target);
            picture.Friends.AddRange(friends);
            return picture;
        }
        FriendPicture beside = FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 8));
        // A new strike.
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> held = AirCommander.Plan(Look(Key, 10, Enemy("cg", cruiser), beside), memory);
        Assert.True(!held.OfType<StrikeOrder>().Any() && memory.Air.Strikes.Count == 0, $"one of the player's ships 8 nm from the target: no strike made ({Told(held)})");
        Assert.True(held.OfType<KeepClearNote>().Single().Text.Contains("holds its strike on the cg, holds its fire: Elliot is within 10 nm of the aim"), $"said so ({Told(held)})");
        Assert.True(!AirCommander.Plan(Look(Key, 11, Enemy("cg", cruiser), beside), memory).OfType<KeepClearNote>().Any(), "not said again at the next look");
        IReadOnlyList<CommandOrder> made = AirCommander.Plan(Look(Key, 12, Enemy("cg", cruiser), FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 12))), memory);
        Assert.True(made.OfType<StrikeOrder>().Single().TargetKey == "cg" && made.OfType<StrikeOrder>().Single().Missile, $"the ship 12 nm off: the strike is made ({Told(made)})");
        Assert.True(AirCommander.Plan(Look(Red, 10, Enemy("cg", cruiser)), new CommanderMemory()).OfType<StrikeOrder>().Any(), "(an enemy commander strikes, as ever)");

        // On its way: called back once he is within 10 nm of its target; left alone while he is not.
        BattlePicture OnItsWay(double minutes, FriendPicture friend, bool stalled = false, double age = 0, double speed = 0)
        {
            BattlePicture picture = Look(Key, minutes, Enemy("cg", cruiser, course: 90, speed: speed, age: age), friend);
            picture.Strikes.Add(new StrikePicture
            {
                Number = 1, TargetKey = "cg", Phase = StrikePhase.Transit, Aircraft = 6, Missiles = 12, Leader = GeoPoint.Offset(cruiser, 180, 60), LeaderSpeedKn = 420, LaunchNm = 60,
                InAttack = stalled, Stalled = stalled,
                // (Its missile as the Game layer reads it off an aircraft: an air-launched Harpoon, 8 and 20.)
                Weapon = new WeaponPicture { Ammo = "asm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 60, SpeedKn = 540, SeekerOnNm = 8, SeekerNm = 20 },
            });
            return picture;
        }
        IReadOnlyList<CommandOrder> away = AirCommander.Plan(OnItsWay(20, FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 12))), memory);
        Assert.True(!away.OfType<StrikeAbortOrder>().Any(), $"on its way, his ship 12 nm from its target: left ({Told(away)})");
        IReadOnlyList<CommandOrder> back = AirCommander.Plan(OnItsWay(21, beside), memory);
        Assert.True(back.OfType<StrikeAbortOrder>().Single().Reason == "holds its fire: Elliot is within 10 nm of the aim" && memory.Air.Strikes[1].Aborted, $"his ship 8 nm from it: called back ({Told(back)})");

        // Stalled at its launch range: its datum shot only at a clear datum.
        CommanderMemory Stalled() =>
            new CommanderMemory { Air = { Strikes = { [1] = new StrikeMemory { Number = 1, TargetKey = "cg", TargetName = "cg", Missile = true, Since = 1, ReadyUpMinutes = 30, Seen = true } } } };
        CommanderMemory fires = Stalled();
        StrikeDatumOrder datum = AirCommander.Plan(OnItsWay(44, FriendShip("Elliot", GeoPoint.Offset(cruiser, 180, 40)), stalled: true, age: 10, speed: 20), fires, Doctrine.UsNavy).OfType<StrikeDatumOrder>().SingleOrDefault();
        Assert.True(datum != null && fires.Air.Strikes[1].DatumFired && GeoPoint.DistanceNm(datum.Aim, cruiser) > 3, "(clear: it fires at its datum, led along the track)");
        // (A shot at a point keeps its missiles' seeker range clear: a Harpoon's 20 nm.)
        GeoPoint ahead = GeoPoint.Offset(datum.Aim, 90, 15);
        Assert.True(GeoPoint.DistanceNm(ahead, cruiser) > 15.5, "(a ship of his 15 nm beyond the datum, more than 15 nm from where the target was last seen)");
        CommanderMemory holds = Stalled();
        IReadOnlyList<CommandOrder> home = AirCommander.Plan(OnItsWay(44, FriendShip("Elliot", ahead), stalled: true, age: 10, speed: 20), holds, Doctrine.UsNavy);
        Assert.True(!home.OfType<StrikeDatumOrder>().Any() && !holds.Air.Strikes[1].DatumFired && holds.Air.Strikes[1].Aborted
                    && home.OfType<StrikeAbortOrder>().Single().Reason == "holds its fire at its datum: Elliot is within 20 nm of the aim", $"his ship 15 nm beyond the datum: home without firing ({Told(home)})");
        // The same ship and strike, its target held live (its run at the target itself, not at a point): its 10 nm, not held by him.
        CommanderMemory live = Stalled();
        IReadOnlyList<CommandOrder> run = AirCommander.Plan(OnItsWay(44, FriendShip("Elliot", ahead), speed: 20), live, Doctrine.UsNavy);
        Assert.True(!run.OfType<StrikeAbortOrder>().Any() && !live.Air.Strikes[1].Aborted, $"a Harpoon strike at its target, his ship 15 nm beyond the datum: on ({Told(run)})");
    }

    // ASW weapons and torpedoes: a hunt's helicopter with its side's track live on an enemy submarine attacks it; with one of the
    // player's submarines within 3 nm of that track it drops nothing (said once) and keeps its pattern; his boat 4 nm off, or only a ship
    // of his beside the track, it attacks. An allied boat within its torpedoes' reach of an enemy destroyer fires; with his submarine,
    // or (the target a ship) his ship, within 3 nm of the destroyer it holds its fire, said once; 4 nm off it fires. The enemy's: as ever.
    public static void AnAlliedAswAttackAndTorpedoAreHeldClearOfThePlayersSubmarine()
    {
        GeoPoint datum = GeoPoint.Offset(Here, 0, 20);
        (IReadOnlyList<CommandOrder> Orders, CommanderMemory Memory) Hunt(string side, params FriendPicture[] friends)
        {
            var memory = new CommanderMemory();
            BattlePicture Look(double minutes, bool tasked)
            {
                var picture = new BattlePicture { SideId = side, Minutes = minutes };
                picture.Contacts.Add(Enemy("ssn", datum, TrackKind.Submarine, course: 90, speed: 6));
                var deck = new DeckPicture { Tag = "ddh", Name = "Haruna", Nation = "Generic", Kind = DeckKind.Cvs, Position = Here };
                var type = new AboardPicture { Type = "sh-60", Count = 3, Helicopter = true };
                type.Loadouts.Add(new LoadoutPicture { Name = "ASW", Ready = 3, Role = AirRole.Asw, RadiusNm = 100 });
                deck.Aboard.Add(type);
                picture.AswDecks.Add(deck);
                picture.AswAir.Add(new AswAircraftPicture
                {
                    Key = "helo", Helicopter = true, Hunt = tasked ? 1 : (int?)null, Mission = tasked ? DynamicCampaignMod.Core.BattleAI.AirMission.Hunt : DynamicCampaignMod.Core.BattleAI.AirMission.Search,
                    Position = GeoPoint.Offset(datum, 180, 2), Buoys = 0, Weapons = 2, HomeTag = "ddh",
                });
                picture.Friends.AddRange(friends);
                return picture;
            }
            AswCommander.Hunts(Look(10, tasked: false), memory, Doctrine.Generic);
            AswCommander.Air(Look(10, tasked: false), memory, Doctrine.Generic);
            var orders = new List<CommandOrder>(AswCommander.Air(Look(12, tasked: true), memory, Doctrine.Generic));
            orders.AddRange(AswCommander.Air(Look(13, tasked: true), memory, Doctrine.Generic).OfType<KeepClearNote>());
            return (orders, memory);
        }
        var clear = Hunt(Key);
        Assert.True(clear.Orders.OfType<AswAttackOrder>().SingleOrDefault()?.TargetKey == "ssn" && !clear.Orders.OfType<KeepClearNote>().Any(), $"(clear: the helicopter attacks: {Told(clear.Orders)})");
        var held = Hunt(Key, FriendBoat("Drum", GeoPoint.Offset(datum, 270, 2), depthM: 80));
        Assert.True(!held.Orders.OfType<AswAttackOrder>().Any(), $"the player's submarine 2 nm from the track: nothing dropped ({Told(held.Orders)})");
        Assert.True(held.Orders.OfType<KeepClearNote>().Count() == 1 && held.Orders.OfType<KeepClearNote>().Single().Text.Contains("helo holds its fire on the submarine")
                    && held.Orders.OfType<KeepClearNote>().Single().Text.EndsWith("Drum is within 3 nm of the aim"), $"said once over two looks ({Told(held.Orders)})");
        Assert.True(Hunt(Key, FriendBoat("Drum", GeoPoint.Offset(datum, 270, 4), depthM: 80)).Orders.OfType<AswAttackOrder>().Any(), "his boat 4 nm off: it attacks");
        Assert.True(Hunt(Key, FriendShip("Elliot", GeoPoint.Offset(datum, 270, 1))).Orders.OfType<AswAttackOrder>().Any(), "only a ship of his beside the track: an ASW weapon does not take it, it attacks");
        Assert.True(Hunt(Red).Orders.OfType<AswAttackOrder>().Any(), "(an enemy commander's helicopter attacks, as ever)");

        // A boat's torpedo.
        GeoPoint destroyer = GeoPoint.Offset(Here, 90, 8);
        IReadOnlyList<CommandOrder> Shot(string side, CommanderMemory memory, double minutes, params FriendPicture[] friends)
        {
            var boat = new UnitPicture
            {
                Tag = "ss", Name = "Yushio", UnitIni = "sub", Nation = "US", Position = Here, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(0, 4, 4, 0),
                Role = ContactRole.Combatant, Intent = BattleIntent.Hold, PlanHold = Here,
            };
            boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 12, Full = 12 });
            boat.OwnIdentified.Add("dd");
            var picture = new BattlePicture { SideId = side, Minutes = minutes };
            picture.Submarines.Add(boat);
            picture.Contacts.Add(Enemy("dd", destroyer));
            picture.Friends.AddRange(friends);
            return SubCommander.Plan(picture, memory);
        }
        Assert.True(Shot(Key, new CommanderMemory(), 10).OfType<TorpedoOrder>().SingleOrDefault()?.TargetKey == "dd", "(clear: the allied boat fires)");
        var quiet = new CommanderMemory();
        IReadOnlyList<CommandOrder> first = Shot(Key, quiet, 10, FriendBoat("Drum", GeoPoint.Offset(destroyer, 0, 2), depthM: 80));
        Assert.True(!first.OfType<TorpedoOrder>().Any() && double.IsNegativeInfinity(quiet.SubOf("ss").LastShotAt), $"the player's submarine 2 nm from its target: no torpedo ({Told(first)})");
        Assert.True(first.OfType<KeepClearNote>().Single().Text.StartsWith("Yushio: holds its fire on ") && first.OfType<KeepClearNote>().Single().Text.EndsWith("Drum is within 3 nm of the aim"), $"said so ({Told(first)})");
        IReadOnlyList<CommandOrder> second = Shot(Key, quiet, 11, FriendBoat("Drum", GeoPoint.Offset(destroyer, 0, 2), depthM: 80));
        Assert.True(!second.OfType<TorpedoOrder>().Any() && !second.OfType<KeepClearNote>().Any(), "the next look: still held, not said again");
        Assert.True(Shot(Key, quiet, 12, FriendBoat("Drum", GeoPoint.Offset(destroyer, 0, 4), depthM: 80)).OfType<TorpedoOrder>().Any(), "his boat 4 nm off: tried again, it fires");
        Assert.True(!Shot(Key, new CommanderMemory(), 10, FriendShip("Elliot", GeoPoint.Offset(destroyer, 0, 2))).OfType<TorpedoOrder>().Any(), "a ship of his 2 nm from a target that is a ship: held");
        Assert.True(Shot(Key, new CommanderMemory(), 10, FriendShip("Elliot", GeoPoint.Offset(destroyer, 0, 4))).OfType<TorpedoOrder>().Any(), "4 nm off: it fires");
        Assert.True(Shot(Red, new CommanderMemory(), 10).OfType<TorpedoOrder>().Any(), "(an enemy commander's boat fires, as ever)");

        // (Its fire held, the boat no longer runs straight in at its attack telegraph: it goes
        // to TorpedoKeepOffNm beyond its torpedo's reach of the target (20 + 2 nm), outside the game's own submarine AI's reach, at
        // Ahead Slow, and holds there, quiet; the hold comes before its own shot; held ClearHeldMinutes, it takes another target.)
        SubOrder Helm(IReadOnlyList<CommandOrder> orders) => orders.OfType<SubOrder>().Single(o => o.Tag == "ss");
        IReadOnlyList<CommandOrder> Boat(string side, CommanderMemory memory, double minutes, double ddNm, bool engaging, bool other, params FriendPicture[] friends)
        {
            var boat = new UnitPicture
            {
                Tag = "ss", Name = "Yushio", UnitIni = "sub", Nation = "US", Position = Here, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(0, 4, 4, 0),
                Role = ContactRole.Combatant, Intent = BattleIntent.Hold, PlanHold = Here,
            };
            boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 12, Full = 12 });
            boat.OwnIdentified.Add("dd");
            if (engaging)
                boat.Engaging.Add("dd");
            var picture = new BattlePicture { SideId = side, Minutes = minutes };
            picture.Submarines.Add(boat);
            picture.Contacts.Add(Enemy("dd", GeoPoint.Offset(Here, 90, ddNm)));
            if (other)
                picture.Contacts.Add(Enemy("dd2", GeoPoint.Offset(Here, 270, 25)));
            picture.Friends.AddRange(friends);
            return SubCommander.Plan(picture, memory);
        }
        FriendPicture Beside(double ddNm) => FriendShip("Elliot", GeoPoint.Offset(GeoPoint.Offset(Here, 90, ddNm), 0, 2));
        IReadOnlyList<CommandOrder> inReach = Boat(Key, new CommanderMemory(), 10, 8, false, false, Beside(8));
        SubOrder opens = Helm(inReach);
        Assert.True(!opens.Hold && opens.Contact == BattleOrders.AheadSlow && opens.Sprint == BattleOrders.AheadSlow && opens.To is GeoPoint to
                    && Math.Abs(GeoPoint.DistanceNm(to, destroyer) - 22) < 0.5 && !inReach.OfType<TorpedoOrder>().Any(),
                    $"8 nm off, inside its torpedoes' reach, its fire held: out to 22 nm off, quiet ({Told(inReach)})");
        SubOrder waits = Helm(Boat(Key, new CommanderMemory(), 10, 22, false, false, Beside(22)));
        Assert.True(waits.Hold && waits.Contact == BattleOrders.AheadSlow && waits.Sprint == BattleOrders.AheadSlow, $"22 nm off: holds there, quiet ({waits.Describe()})");
        SubOrder attacks = Helm(Boat(Key, new CommanderMemory(), 10, 8, false, false));
        Assert.True(!attacks.Hold && attacks.Contact > BattleOrders.AheadSlow, $"(clear: straight in at its attack telegraph: {attacks.Describe()})");
        // Its own attack (its game AI's torpedo running at the target): not counted as its shot while the target is held.
        var own = new CommanderMemory();
        Boat(Key, own, 10, 8, true, false, Beside(8));
        var ownClear = new CommanderMemory();
        Boat(Key, ownClear, 10, 8, true, false);
        Assert.True(double.IsNegativeInfinity(own.SubOf("ss").LastShotAt) && ownClear.SubOf("ss").LastShotAt == 10, "the hold before its own shot (clear: its own shot counted)");
        // Held ClearHeldMinutes on the destroyer, with another one 25 nm the other way: it takes that one.
        var patient = new CommanderMemory();
        Boat(Key, patient, 10, 8, false, true, Beside(8));
        Boat(Key, patient, 15, 8, false, true, Beside(8));
        Assert.True(patient.SubOf("ss").TargetKey == "dd", $"(5 min held: still on the destroyer: {patient.SubOf("ss").TargetKey})");
        Boat(Key, patient, 20.5, 8, false, true, Beside(8));
        Assert.True(patient.SubOf("ss").TargetKey == "dd2", $"10 min held: another target ({patient.SubOf("ss").TargetKey})");
        // ((The fourth fix round) Held on two targets in turn, it does not go back to the first while that one stays held: a third,
        // clear one, after the second's 10 minutes.)
        IReadOnlyList<CommandOrder> Three(CommanderMemory memory, double minutes)
        {
            var boat = new UnitPicture
            {
                Tag = "ss", Name = "Yushio", UnitIni = "sub", Nation = "US", Position = Here, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(0, 4, 4, 0),
                Role = ContactRole.Combatant, Intent = BattleIntent.Hold, PlanHold = Here,
            };
            boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 12, Full = 12 });
            var picture = new BattlePicture { SideId = Key, Minutes = minutes };
            picture.Submarines.Add(boat);
            foreach (var (key, bearing, nm) in new[] { ("dd", 90.0, 8.0), ("dd2", 270.0, 15.0), ("dd3", 0.0, 28.0) })
            {
                picture.Contacts.Add(Enemy(key, GeoPoint.Offset(Here, bearing, nm)));
                boat.OwnIdentified.Add(key);
                if (key != "dd3")
                    picture.Friends.Add(FriendShip("Elliot " + key, GeoPoint.Offset(GeoPoint.Offset(Here, bearing, nm), 0, 2)));
            }
            return SubCommander.Plan(picture, memory);
        }
        var turns = new CommanderMemory();
        var seen = new List<string>();
        foreach (double minute in new[] { 10, 20.5, 31.0 })
        {
            Three(turns, minute);
            seen.Add(turns.SubOf("ss").TargetKey);
        }
        Assert.True(seen.SequenceEqual(new[] { "dd", "dd2", "dd3" }), $"held on the first, then the second: then the third, not the first again ({string.Join(", ", seen)})");
        // ((The fourth fix round) Holding 22 nm off, its target opening to 24.5 nm (beyond the hold's edge at 23): it stays held, quiet,
        // within the band; it does not sprint after it.)
        var band = new CommanderMemory();
        Boat(Key, band, 10, 22, false, false, Beside(22));
        IReadOnlyList<CommandOrder> bandOrders = Boat(Key, band, 11, 24.5, false, false, Beside(24.5));
        Assert.True(band.SubOf("ss").ClearHolding == "dd" && band.SubOf("ss").Held && band.SubOf("ss").Posture == SubPosture.Approach
                    && bandOrders.OfType<SubOrder>().All(o => o.Sprint == BattleOrders.AheadSlow && o.Contact == BattleOrders.AheadSlow),
                    $"24.5 nm off after holding at 22: still held off, quiet, no new helm ({Told(bandOrders)})");
        SubOrder theirs = Helm(Boat(Red, new CommanderMemory(), 10, 8, false, false));
        Assert.True(!theirs.Hold && theirs.Contact > BattleOrders.AheadSlow, $"(an enemy commander's boat goes straight in, as ever: {theirs.Describe()})");
    }

    // A friend's group opening the range from the enemy counts for nothing in the allied odds, as the commander's
    // own leaving groups: the player's destroyers within support range, steaming away from the enemy cruiser, leave the allied frigate
    // as alone; closing on it, or stopped, they count.
    public static void AFriendOpeningTheRangeIsNoSupport()
    {
        Doctrine doctrine = Doctrine.Generic;
        double Ours(double course, double speed)
        {
            var frigate = new GroupPicture { Id = 1, Name = "Frigate", Nation = "Generic", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here };
            frigate.Units.Add(Ship("ff", 2, 3, Here));
            var picture = new BattlePicture { SideId = Key, Minutes = 10 };
            picture.Groups.Add(frigate);
            picture.Contacts.Add(Enemy("cg", GeoPoint.Offset(Here, 90, 50)));
            var friend = new FriendPicture { Id = 2, Name = "DESRON" };
            for (int i = 0; i < 3; i++)
            {
                UnitPicture ship = Ship($"dd{i}", 3, 6, GeoPoint.Offset(Here, 270, doctrine.SupportNm / 2 + i));
                (ship.CourseDeg, ship.SpeedKn) = (course, speed);
                friend.Units.Add(ship);
            }
            picture.Friends.Add(friend);
            Assert.True(BattleOdds.Opening(picture, doctrine, friend) == BattleOdds.Friends(picture, doctrine, frigate) < 1e-9, "(left out exactly when it is opening)");
            return BattleOdds.Ours(picture, doctrine, frigate);
        }
        double alone = BattleOdds.Strength(Ship("ff", 2, 3, Here));
        Assert.True(Ours(90, 15) > alone + 20, $"closing on the enemy at 15 kn: his group counts ({Ours(90, 15):0.0})");
        Assert.True(Math.Abs(Ours(270, 15) - alone) < 1e-9, $"steaming away from it: as alone ({Ours(270, 15):0.0} against {alone:0.0})");
        Assert.True(Ours(190, 15) > alone + 20 == false && Ours(170, 15) > alone + 20, "more than 90 deg off the enemy's bearing: opening; within it: not");
        Assert.True(Ours(270, 0) > alone + 20 && Ours(270, 2) > alone + 20, "stopped, or barely under way: not opening");
        var none = new BattlePicture { SideId = Key, Minutes = 10 };
        var lone = new FriendPicture { Id = 2, Name = "DESRON" };
        lone.Units.Add(Ship("dd", 3, 6, Here));
        Assert.True(!BattleOdds.Opening(none, doctrine, lone), "no enemy ship held: not opening");
    }
}
