using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework F1) The player's command tree and his task force commanders: Manual / Automatic
// inherited, the detach rule, stances, priorities, limits, the side-wide jobs never run for him, battles left to the commander, saves.
internal static class CommandTests
{
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The test world (no fog) without red at sea and red's AI asleep, DESRON 15 at sea at OpenSea patrolling round it.
    private static (CampaignSim Sim, TaskForce Desron) World(Action<DynamicCampaignMod.Core.Data.CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(edit);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        Assert.True(sim.Missions.Patrol(desron, OpenSea) == null, "patrol ordered");
        return (sim, desron);
    }

    // Frunze Group at sea `nm` off on `bearing`, cut down (its last ships taken off) until `own` takes it on under `stance`.
    private static TaskForce Enemy(CampaignSim sim, TaskForce own, double nm, double bearing = 90, Stance stance = Stance.Attack)
    {
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(own.Position, bearing, nm);
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        Commander c = sim.AI.Commander;
        while (!CommandRules.Accepts(stance, c.Strength(own), c.Strength(frunze)) && frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        return frunze;
    }

    private static CommandNode Automate(CampaignSim sim, TaskForce group, Stance stance = Stance.Hold)
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(group.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        return node;
    }

    private static AiTask TaskOf(CampaignSim sim, TaskForce group) => sim.State.Command.Memory?.TaskOf(group.Id);

    // A new game: the Theatre, a node for each of our task forces and bases, all Manual (by default the player controls everything);
    // the Theatre on Automatic runs every one not set to Manual; one set to Manual stays the player's.
    public static void TreeInheritsAutomation()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = sim.State.Command;
        List<TaskForce> ours = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null).ToList();
        Assert.True(tree.Root != null && ours.All(t => tree.NodeOf(t.Id)?.ParentId == tree.Root.Id), "a node under the Theatre for each of our groups");
        Assert.True(sim.State.BaseOwner.Where(o => o.Value == "blue").All(o => tree.NodeOfBase(o.Key) != null), "and for each of our bases");
        Assert.True(!sim.State.TaskForces.Where(t => t.SideId == "red").Any(t => tree.NodeOf(t.Id) != null), "none for the enemy's");
        Assert.True(ours.All(t => !tree.Automatic(t.Id)), "all Manual at the start");

        tree.Set(tree.Root, Automation.Automatic);
        TaskForce kept = ours[0];
        tree.Set(tree.NodeOf(kept.Id), Automation.Manual);
        tree.Sync(sim.State);
        Assert.True(ours.Skip(1).All(t => tree.Automatic(t.Id)), "the Theatre on Automatic runs everything under it");
        Assert.True(!tree.Automatic(kept.Id), "but one set to Manual");
        Assert.True(ours.Skip(1).All(t => tree.NodeOf(t.Id).WasAutomatic && (tree.NodeOf(t.Id).Work != null || tree.NodeOf(t.Id).FreeHand)), "handed over");

        tree.Set(tree.Root, Automation.Manual);
        tree.Sync(sim.State);
        Assert.True(ours.All(t => !tree.Automatic(t.Id) && !tree.NodeOf(t.Id).WasAutomatic), "the Theatre back on Manual: all taken back");
    }

    // The detach rule: a direct order takes a group from its commander (Manual, Detached, told); Return to automatic gives it back as it was
    // (inheriting again); one of the player's already is left as it is.
    public static void DetachAndReturn()
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        tree.Set(tree.Root, Automation.Automatic);
        tree.Sync(sim.State);
        CommandNode node = tree.NodeOf(desron.Id);
        Assert.True(tree.Automatic(node) && node.Setting == Automation.Inherit, "automatic by inheritance");
        int told = sim.State.Feed.Count;
        Assert.True(tree.Detach(sim.State, desron.Id), "detached");
        Assert.True(!tree.Automatic(node) && node.Detached && node.Setting == Automation.Manual && node.Work == null, "the player's now");
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text.Contains("direct control")), "told");
        Assert.True(!tree.Detach(sim.State, desron.Id), "a second order detaches nothing");
        tree.ReturnToAutomatic(node);
        tree.Sync(sim.State);
        Assert.True(tree.Automatic(node) && node.Setting == Automation.Inherit && !node.Detached && node.Work?.Kind == MissionKind.Patrol, "back, inheriting, its patrol its work");
    }

    // The stances' odds: Attack 0.6, Hold 0.8, Defend 1.2; their reach: Hold 100 nm, Attack 300 nm.
    public static void StanceOddsAndReach()
    {
        // ((1.0.1 package 5, item 20: count what joins, never below even) Attack and Hold at even, Defend 1.2; the stances' own
        // odds (0.6, 0.8) kept for a fleet's choice of stance and the older test worlds (CampaignState.OldCommandOdds).)
        Assert.True(!CommandRules.Accepts(Stance.Attack, 0.95, 1) && CommandRules.Accepts(Stance.Attack, 1, 1) && CommandRules.Accepts(Stance.Hold, 1, 1), "1: Attack and Hold take it on, never under");
        Assert.True(!CommandRules.Accepts(Stance.Defend, 1.15, 1) && CommandRules.Accepts(Stance.Defend, 1.25, 1), "1.25: Defend does, 1.15 doesn't");
        Assert.True(CommandRules.RawOdds(Stance.Attack) == 0.6 && CommandRules.RawOdds(Stance.Hold) == Commander.InterceptShare && CommandRules.Odds(Stance.Hold) == CommandRules.EvenOdds,
                    "Hold's own odds the side AI's share, fought at even");
        Assert.True(CommandRules.ReachNm(Stance.Hold) == 100 && CommandRules.ReachNm(Stance.Attack) == 300, "reach");
    }

    // Ranked priorities ×2, ×1.5, ×1; the defaults by kind: an ASW group submarines first, a surface group surface groups, a
    // carrier surface groups then bases.
    public static void PrioritiesAreWeighted()
    {
        var ranked = new List<CommandPriority> { CommandPriority.Submarines, CommandPriority.Lanes, CommandPriority.Surface, CommandPriority.Bases };
        Assert.True(CommandRules.Weight(ranked, CommandPriority.Submarines) == 2 && CommandRules.Weight(ranked, CommandPriority.Lanes) == 1.5
                    && CommandRules.Weight(ranked, CommandPriority.Surface) == 1 && CommandRules.Weight(ranked, CommandPriority.Bases) == 1, "weights");
        Assert.True(Commander.DefaultPriorities(Commander.GroupKind.Asw, false)[0] == CommandPriority.Submarines, "ASW: submarines first");
        Assert.True(Commander.DefaultPriorities(Commander.GroupKind.SurfaceAction, false)[0] == CommandPriority.Surface, "SAG: surface first");
        List<CommandPriority> carrier = Commander.DefaultPriorities(Commander.GroupKind.Capital, true);
        Assert.True(carrier[0] == CommandPriority.Surface && carrier[1] == CommandPriority.Bases, "carrier: surface, then bases");

        // A surface group in reach, surface groups first: chased.
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Attack);
        TaskForce frunze = Enemy(sim, desron, 60);
        node.Steering.Priorities = new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Submarines, CommandPriority.Lanes, CommandPriority.Bases };
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask chase && chase.TargetId == frunze.Id, $"chases the surface group ({TaskOf(sim, desron)?.Describe(sim.State)})");
    }

    // A commander chases a known enemy within its stance's reach that it may take on: its patrol put away (kept as its work), a chase;
    // the enemy gone, the chase ends and it takes its patrol up again.
    public static void ChasesWithinReachThenResumes()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Attack);
        TaskForce frunze = Enemy(sim, desron, 80);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask chase && chase.TargetId == frunze.Id, $"chasing Frunze Group ({TaskOf(sim, desron)?.Describe(sim.State)})");
        Assert.True(desron.Mission == null && node.Work?.Kind == MissionKind.Patrol && desron.Route.Count > 0, "its patrol put away, under way");

        sim.State.TaskForces.Remove(frunze);
        // (A step later: (audit L05) a task given and over at the very same step is not seen to before the next round.)
        sim.State.Now = sim.State.Now.AddMinutes(5);
        sim.AI.UpdateCommand();
        Assert.True(TaskOf(sim, desron) == null, "the enemy gone: the chase is over");
        sim.State.Now = sim.State.Now.AddMinutes(5);
        sim.AI.UpdateCommand();
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol, $"its patrol taken up again ({desron.Mission?.Kind})");
    }

    // Out of reach (Hold: 100 nm) it is left alone; Attack's 300 nm reaches it (140 nm off: past its patrol box, but within the pursuit
    // beyond it). Whether it takes one on is its stance's odds: the chase follows CommandRules.Accepts exactly; Frunze Group whole, a
    // Defend stance against it.
    public static void ReachAndOddsDecide()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Hold);
        Enemy(sim, desron, 140);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) == null && desron.Mission?.Kind == MissionKind.Patrol, "Hold: 140 nm off, beyond its reach");
        node.Steering.Stance = Stance.Attack;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask, "Attack: within reach");

        foreach (Stance stance in new[] { Stance.Defend, Stance.Hold, Stance.Attack })
        {
            var (sim2, desron2) = World();
            Automate(sim2, desron2, stance);
            TaskForce frunze2 = sim2.State.TaskForces.First(t => t.Name == "Frunze Group");
            sim2.Orders.Sortie(frunze2);
            frunze2.Position = GeoPoint.Offset(desron2.Position, 90, 50);
            frunze2.Route.Clear();
            Commander c = sim2.AI.Commander;
            // ((1.0.1 package 5) This world keeps the older odds (TestWorld.NewSim: CampaignState.OldCommandOdds): the stance's own.)
            bool accepted = c.Strength(desron2) >= c.Strength(frunze2) * CommandRules.RawOdds(stance);
            sim2.AI.CommandNow();
            Assert.True((TaskOf(sim2, desron2) is CommandChaseTask) == accepted, $"{stance}: a chase as its odds say ({c.Strength(desron2):0} against {c.Strength(frunze2):0})");
        }
    }

    // The player's "don't go past" area: an enemy outside it isn't chased.
    public static void LimitAreaHolds()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Attack);
        Enemy(sim, desron, 80, bearing: 90);
        // A box west of it: the enemy, east, is outside.
        node.Steering.Limit = new[] { 0.0, 90, 180, 270 }.Select(b => GeoPoint.Offset(GeoPoint.Offset(OpenSea, 270, 60), b + 45, 50)).ToList();
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) == null, "outside its limit: left alone");
        node.Steering.Limit = null;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask, "without it: chased");
    }

    // A carrier kept back ("don't commit the carrier", on by default) chases no surface group and opens the range from one within 150 nm;
    // with fewer escorts than it is to keep (the default 3, against the fixture's real carrier group), it chases nothing.
    public static void CarrierIsKeptBack()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(carrier);
        carrier.Position = OpenSea;
        carrier.Route.Clear();
        carrier.LeavingPortUntil = default;
        Assert.True(Commander.HasCarrier(sim.Catalog, carrier), "a carrier group");
        int escorts = Commander.Escorts(sim.State, sim.Catalog, carrier);
        Assert.True(escorts >= CommandRules.DefaultCarrierEscorts, $"the fixture's group has its escorts ({escorts})");
        CommandNode node = Automate(sim, carrier, Stance.Attack);
        Assert.True(node.Steering.CarrierEscorts == 3, "keep 3 escorts by default");
        TaskForce frunze = Enemy(sim, carrier, 100);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, carrier) is CommandMoveTask move && GeoPoint.DistanceNm(move.Point, frunze.Position) > CommandRules.CarrierStandOffNm,
            $"opens the range ({TaskOf(sim, carrier)?.Describe(sim.State)})");

        frunze.Position = GeoPoint.Offset(carrier.Position, 90, 200);
        sim.State.Command.Memory.Tasks.Clear();
        sim.AI.CommandNow();
        Assert.True(!(TaskOf(sim, carrier) is CommandChaseTask), "200 nm off, Attack's reach: not chased all the same");
        node.Steering.KeepCarrierBack = false;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, carrier) is CommandChaseTask, "committed: chased");

        // Two escorts left, a lone enemy ship: the default rule (3) holds it; keeping 2, it chases.
        sim.State.Command.Memory.Tasks.Clear();
        while (Commander.Escorts(sim.State, sim.Catalog, carrier) > 2)
            carrier.Ships.Remove(carrier.Ships.Last(s => Commander.RoleOf(sim.State, sim.Catalog, s) == Commander.ShipRole.Escort));
        frunze.Ships.RemoveRange(1, frunze.Ships.Count - 1);
        sim.AI.CommandNow();
        Assert.True(!(TaskOf(sim, carrier) is CommandChaseTask), "two escorts, three to keep: no chase");
        node.Steering.CarrierEscorts = 2;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, carrier) is CommandChaseTask, "two to keep: chased");
    }

    // Under the fog, an enemy the player's side hasn't seen isn't chased, next to it or not; once its sensors have it, it is.
    // ((1.0.5, A1: the allied commanders plan on the truth) That is now the rule switched off (CampaignState.
    // AlliesBlind); on, an Automatic commander chases it unseen as "a reported contact", named as his side knows it once his sensors have it.)
    public static void FogHidesTheUnseen()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        Assert.True(sim.Missions.Patrol(desron, OpenSea) == null, "patrol ordered");
        Automate(sim, desron, Stance.Attack);
        TaskForce frunze = Enemy(sim, desron, 30);
        sim.State.IntelOf("blue").Contacts.Remove(frunze.Id);
        sim.State.AlliesBlind = true;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) == null && desron.Mission?.Kind == MissionKind.Patrol, "unseen, blind: left alone");
        sim.State.AlliesBlind = false;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask unseen && unseen.TargetId == frunze.Id && unseen.TargetName == Commander.ReportedContact,
                    "unseen, on the truth: chased as a reported contact");
        sim.Detection.Update();
        Assert.True(sim.State.IntelOf("blue").Contacts.ContainsKey(frunze.Id), "seen 30 nm off");
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask chase && chase.TargetId == frunze.Id && chase.TargetName != Commander.ReportedContact, "seen: chased, named as seen");
    }

    // The enemy AI is the same whatever the player's tree: two campaigns, one all Manual and one all Automatic (nothing
    // in reach of his groups, so they stay in port), a day on: red's tasks the same.
    public static void EnemyAiUnchangedByTheTree()
    {
        string RedTasks(bool automatic)
        {
            CampaignSim sim = TestWorld.NewSim();
            if (automatic)
            {
                sim.State.Command.Set(sim.State.Command.Root, Automation.Automatic);
                // ((Rework F2) Its bases kept the player's: their commanders fly (BaseCommandTests), and red meets their aircraft.)
                foreach (CommandNode b in sim.State.Command.Nodes.Where(n => n.Level == CommandLevel.Base))
                    sim.State.Command.Set(b, Automation.Manual);
            }
            for (int step = 0; step < 24 * 6 && sim.State.PendingEngagement == null; step++)
                sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(!automatic || sim.State.Command.Nodes.Any(n => n.WasAutomatic), "the tree automatic");
            Assert.True(!automatic || (sim.State.Command.Memory?.Tasks.Count ?? 0) == 0, $"no commander's task in this world ({sim.State.Command.Memory?.Tasks.Count})");
            return $"{sim.State.Now:O}|" + string.Join("|", sim.AI.Memory("red").Tasks.OrderBy(t => t.MoverId).ThenBy(t => t.GetType().Name).Select(t => $"{t.GetType().Name}:{t.Describe(sim.State)}"));
        }
        string manual = RedTasks(false), automatic = RedTasks(true);
        Assert.True(manual == automatic, $"red's tasks differ:\n{manual}\n{automatic}");
    }

    // A live chase saved and loaded: its task, border and limit as they were; saved again, the same text.
    public static void ChaseSavesAndLoads()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Attack);
        node.Steering.Limit = new[] { 45.0, 135, 225, 315 }.Select(b => GeoPoint.Offset(OpenSea, b, 300)).ToList();
        TaskForce frunze = Enemy(sim, desron, 80);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask, "chasing");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F1", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.Command.Memory?.TaskOf(desron.Id) is CommandChaseTask chase && chase.TargetId == frunze.Id && chase.Border != null
                    && Math.Abs(chase.Border.RadiusNm - Missions.AreaNm * Math.Sqrt(2)) < 0.01 && chase.Limit?.Count == 4 && chase.AimedAt != null, "the chase as it was");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // A reserve handed over in port on a free hand, sortied from the base screen (no detach): it works from where
    // it sails, not sent straight back into port.
    public static void SortiedReserveStaysOut()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        string port = desron.PortId;
        CommandNode node = Automate(sim, desron);
        Assert.True(node.FreeHand && node.HomePortId == port, "a reserve in port");
        Assert.True(sim.Orders.SortieWhenCalm(desron) == null, "sortied");
        sim.State.Command.Sortied(sim.State, desron.Id);
        Assert.True(sim.State.Command.Automatic(node) && node.HomePortId == null && node.HandedOverAt != null, "still its commander's, its area from where it sails");
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        sim.AI.CommandNow();
        Assert.True(!(TaskOf(sim, desron) is ReturnTask) && desron.AtSea, $"not sent back in ({TaskOf(sim, desron)?.Describe(sim.State)})");
    }

    // Under a superior who isn't the player (F3's sector commander, made by hand here): a mission done waits for that commander's
    // orders, the player not told; a reserve in port is that commander's to send out, not its own.
    public static void SuperiorTakesOverWhenNotThePlayer()
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        CommandNode sector = tree.AddCommand(CommandLevel.Sector, tree.Root.Id, "Sea of Japan");
        tree.Set(sector, Automation.Automatic);
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Move(node, sector);
        tree.Sync(sim.State);
        Assert.True(tree.Automatic(node) && !tree.PlayerIsSuperior(node) && tree.Superior(node) == sector, "under the sector's commander");
        Assert.True(node.Work?.Kind == MissionKind.Patrol, "handed over with its patrol");
        node.Work = new GroupMission { Kind = MissionKind.Follow, TargetId = 999999 };
        desron.Mission = null;
        int before = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(node.AwaitsSuperior && !node.NeedsOrders && !sim.State.Messages.Skip(before).Any(m => m.Stop == FastForwardStop.CommanderNeedsOrders),
            "waits for the sector's orders, the player not told");

        // In port on a free hand, a target in reach: the sector's to send out, not its own (F3 tasks it); the same group directly under the
        // player would go.
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        CommandNode reserve = tree.NodeOf(flotilla.Id);
        tree.Move(reserve, sector);
        tree.Sync(sim.State);
        Assert.True(reserve.FreeHand && !flotilla.AtSea, "a reserve in port");
        reserve.Steering.Stance = Stance.Attack;
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        frunze.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base(flotilla.PortId)), 300, 60);
        Assert.True(sim.Orders.Nav.TrySnapToSea(frunze.Position, out GeoPoint sea), "at sea near Sasebo");
        frunze.Position = sea;
        frunze.PortId = null;
        frunze.Ships.RemoveRange(1, frunze.Ships.Count - 1);
        sim.AI.CommandNow();
        Assert.True(!(TaskOf(sim, flotilla) is CommandSortieTask) && !flotilla.AtSea, "not out by itself under the sector");
        tree.Move(reserve, tree.Root);
        Assert.True(tree.PlayerIsSuperior(reserve), "under the player again");
        tree.Set(reserve, Automation.Automatic);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, flotilla) is CommandSortieTask || flotilla.AtSea, $"the player its superior: a ready reserve goes ({TaskOf(sim, flotilla)?.Describe(sim.State)})");
    }

    // A base lost keeps its node and settings, by its id, for when it is retaken.
    public static void BaseNodeKeptWhenLost()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = sim.State.Command;
        CommandNode sasebo = tree.NodeOfBase("sasebo");
        tree.Set(sasebo, Automation.Automatic);
        sim.State.BaseOwner["sasebo"] = "red";
        tree.Sync(sim.State);
        Assert.True(tree.NodeOfBase("sasebo") == sasebo && sasebo.Lost, "lost: kept");
        sim.State.BaseOwner["sasebo"] = "blue";
        tree.Sync(sim.State);
        Assert.True(tree.NodeOfBase("sasebo") == sasebo && !sasebo.Lost && sasebo.Setting == Automation.Automatic, "retaken: as it was");
    }

    // A contact left to the commander during a fast-forward is in its record (the "While you were away" report).
    public static void FastForwardRecordsCommanderContacts()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron);
        node.Steering.CallMe = CallMe.None;
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.Date, sim.State.Now.AddHours(1), 0, out string refused);
        Assert.True(run != null, refused);
        TaskForce frunze = Enemy(sim, desron, 10);
        var engagement = new Engagement { Id = 78, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(desron);
        engagement.Contacts.Add(frunze);
        Assert.True(CommandBattles.LeaveToCommanders(sim, engagement), "left to the commander");
        Assert.True(run.Record.Contacts.Any(c => c.Contains("left to the commander")) && run.Record.Settled.Any(r => r.EngagementId == 78), "in the record, its report kept");
        run.StopByPlayer();
    }

    // A group on Manual is left alone, an enemy next to it or not; a group needing port goes home, its mission kept as its work.
    public static void ManualLeftAloneAndPortWhenNeeded()
    {
        var (sim, desron) = World();
        Enemy(sim, desron, 40);
        sim.State.Command.Sync(sim.State);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) == null && desron.Mission?.Kind == MissionKind.Patrol, "Manual: nothing given");

        CommandNode node = Automate(sim, desron);
        sim.State.TaskForces.RemoveAll(t => t.Name == "Frunze Group");
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 0.2;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is ReturnTask && desron.Mission == null && node.Work?.Kind == MissionKind.Patrol, $"home for fuel ({TaskOf(sim, desron)?.Describe(sim.State)})");
    }

    // A mission done or impossible (the group followed gone): the player told it needs orders (the fast-forward stop), once; it holds on a
    // free hand meanwhile.
    public static void NeedsOrdersWhenMissionIsOver()
    {
        var (sim, desron) = World();
        TaskForce other = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim.Orders.Sortie(other);
        other.Position = GeoPoint.Offset(OpenSea, 0, 30);
        other.Route.Clear();
        Assert.True(sim.Missions.Follow(desron, other) == null, "follow ordered");
        CommandNode node = Automate(sim, desron);
        Assert.True(node.Work?.Kind == MissionKind.Follow, "its work: follow");
        sim.State.TaskForces.Remove(other);
        desron.Mission = null;
        int before = sim.State.Messages.Count;
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        List<SideMessage> told = sim.State.Messages.Skip(before).Where(m => m.Stop == FastForwardStop.CommanderNeedsOrders).ToList();
        Assert.True(node.NeedsOrders && node.FreeHand && told.Count == 1, $"needs orders, told once ({told.Count})");
        Assert.True(new FastForwardStops().Stops(FastForwardStop.CommanderNeedsOrders), "a stop on by default");
    }

    // None of the side-wide jobs runs for the player: no orders at the yards, no groups made over, no air missions, no landings, no supply
    // priorities, and his commanders' memory is never an AI side's.
    public static void SideWideJobsNeverRunForThePlayer()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        CommandTree tree = sim.State.Command;
        tree.Set(tree.Root, Automation.Automatic);
        // ((Rework F2) Its bases kept the player's: their commanders' own air missions are BaseCommandTests'.)
        foreach (CommandNode b in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b, Automation.Manual);
        int orders = sim.State.BuildOrders.Count(o => o.SideId == "blue");
        string groups = string.Join("|", sim.State.TaskForces.Where(t => t.SideId == "blue").OrderBy(t => t.Id).Select(t => $"{t.Id}:{t.Name}:{t.Ships.Count}"));
        int flights = sim.State.Flights.Count(f => f.SideId == "blue") + sim.State.PendingFlights.Count;
        int priorities = sim.State.SupplyPriorities.Count;
        for (int i = 0; i < 4; i++)
            sim.AI.CommandNow();
        Assert.True(sim.State.BuildOrders.Count(o => o.SideId == "blue") == orders, "no orders at the yards");
        Assert.True(string.Join("|", sim.State.TaskForces.Where(t => t.SideId == "blue").OrderBy(t => t.Id).Select(t => $"{t.Id}:{t.Name}:{t.Ships.Count}")) == groups, "no groups made over");
        Assert.True(sim.State.Flights.Count(f => f.SideId == "blue") + sim.State.PendingFlights.Count == flights, "no air missions");
        Assert.True(sim.State.SupplyPriorities.Count == priorities, "no supply priorities");
        Assert.True(!sim.State.AiSides.ContainsKey("blue"), "no AI side's memory for the player");
        Assert.True(tree.Memory.Tasks.All(t => t is CommandChaseTask or CommandMoveTask or CommandSortieTask or ReturnTask), "only its own work's tasks");
    }

    // A split's new group inherits its parent's command (setting, steering); a merge keeps the receiving group's (the other's node goes).
    public static void SplitInheritsMergeKeeps()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Attack);
        node.Steering.CallMe = CallMe.None;
        var (split, refused) = sim.Orders.SplitAtSea(desron, new[] { 0 }, "TG 1");
        Assert.True(split != null, refused);
        CommandNode child = sim.State.Command.NodeOf(split.Id);
        Assert.True(child != null && child.Setting == Automation.Automatic && child.Steering.Stance == Stance.Attack && child.Steering.CallMe == CallMe.None
                    && child.Steering != node.Steering, "inherited, its own copy");
        Assert.True(sim.Orders.MergeAll(split, desron) == null, "merged back");
        sim.State.Command.Sync(sim.State);
        Assert.True(sim.State.Command.NodeOf(split.Id) == null && sim.State.Command.NodeOf(desron.Id) == node, "the receiving group's node stays");
    }

    // A contact of our commanders' groups alone asks the player by their "Call me for": every battle asks, none never does,
    // important ones by the fast-forward's rule. A contact with a group of ours on Manual is the player's.
    public static void CallMeDecidesTheContact()
    {
        Assert.True(CommandBattles.Asks(CallMe.Every, false) && !CommandBattles.Asks(CallMe.None, true), "every / none");
        Assert.True(CommandBattles.Asks(CallMe.Important, true) && !CommandBattles.Asks(CallMe.Important, false), "important");

        var (sim, desron) = World();
        TaskForce frunze = Enemy(sim, desron, 10);
        var engagement = new Engagement { Id = 77, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(desron);
        engagement.Contacts.Add(frunze);
        Assert.True(!CommandBattles.Commanders(sim.State, engagement), "Manual: the player's");
        CommandNode node = Automate(sim, desron);
        Assert.True(CommandBattles.Commanders(sim.State, engagement), "Automatic: the commander's");
        node.Steering.CallMe = CallMe.Every;
        Assert.True(CommandBattles.Call(sim.State, engagement) == CallMe.Every && CommandBattles.Asks(sim, engagement), "every battle asks");
        node.Steering.CallMe = CallMe.None;
        Assert.True(!CommandBattles.Asks(sim, engagement), "none never asks");

        // Left to it: settled at once, a battle report of ours made, the contact gone.
        int reports = sim.State.Reports.Count;
        Assert.True(CommandBattles.LeaveToCommanders(sim, engagement), "left to the commander");
        Assert.True(sim.State.PendingEngagement == null && sim.State.Reports.Count > reports, "fought and reported");
    }

    // (Audit H05) A commander's group of patrol craft in port with work, the sea outside at state 7: it waits, no sortie given, nothing told,
    // no round at the next step. A sortie refused all the same (the sea rising after it was given): no round at the next step either, not
    // tried again for Commander.SortieRetryHours, then out, quietly, the refusal forgotten.
    public static void AGaleHoldsACommandersSortieWithoutARoundEveryStep()
    {
        var catalog = new WeatherEffectsTests.SmallCraftCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        desron.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "PG 1", UnitIni = "jmsdf_ptg_test", Fuel = 1 });
        sim.Weather.Sample = (p, utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 7, WindKnots = 45 };
        CommandNode node = Automate(sim, desron);
        node.Work = new GroupMission { Kind = MissionKind.Patrol, Point = OpenSea };
        node.FreeHand = false;
        Assert.True(!desron.AtSea, "in port");
        int before = sim.State.Messages.Count;
        sim.AI.CommandNow();
        SideAiState ai = sim.State.Command.Memory;
        DateTime next = ai.NextPlan;
        Assert.True(TaskOf(sim, desron) == null && !desron.AtSea && node.Doing != null && node.Doing.Contains("sea to go down"), $"waits in port ({node.Doing})");
        sim.AI.UpdateCommand();
        Assert.True(ai.NextPlan == next && next > sim.State.Now, "no round at the next step");

        ai.Tasks.Add(new CommandSortieTask { MoverId = desron.Id, Since = sim.State.Now });
        sim.AI.UpdateCommand();
        Assert.True(TaskOf(sim, desron) == null && !desron.AtSea && node.SortieFailedAt == sim.State.Now && ai.NextPlan == next, "refused: remembered, no round at the next step");
        sim.Weather.Sample = (p, utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8 };
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) == null && !desron.AtSea, "the sea down, but not tried again within the hour");
        sim.State.Now = sim.State.Now.AddHours(Commander.SortieRetryHours + 0.1);
        sim.AI.CommandNow();
        Assert.True(desron.AtSea && node.SortieFailedAt == default, $"out after the hour, the refusal forgotten ({TaskOf(sim, desron)?.Describe(sim.State)}; {node.Doing})");
        Assert.True(!sim.State.Messages.Skip(before).Any(m => m.Text.StartsWith("DESRON 15 (") && m.Text.Contains("sailing")), "nothing told of the sorties");
    }

    // (Audit M11) A poor planner's group, home only at 20 % fuel, at 25 % with an enemy it would take on in reach: no chase given (it would end
    // on its first step under InterceptTask.ResupplyFuel). A chase over on its first step anyway: given up, its group not seen to again before
    // the next round (audit L05), no chase again.
    public static void ALowFuelChaseIsNeitherGivenNorLooped()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Attack);
        CommanderPerson p = Commanders.PersonOf(sim.State, node);
        p.Personality.Clear();
        p.Flaws.Clear();
        p.Earned.Clear();
        p.Assigned = null;
        p.Flaws.Add("poor_planner");
        TaskForce frunze = Enemy(sim, desron, 80);
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 0.25;
        Assert.True(CommanderTraits.PortLevels(sim.State, node).Fuel < 0.25, "not yet home for fuel, a poor planner");
        sim.AI.CommandNow();
        SideAiState ai = sim.State.Command.Memory;
        Assert.True(!(TaskOf(sim, desron) is CommandChaseTask || TaskOf(sim, desron) is ReturnTask), $"no chase on 25 % fuel ({TaskOf(sim, desron)?.Describe(sim.State)})");

        DateTime next = ai.NextPlan;
        ai.Tasks.RemoveAll(t => t.MoverId == desron.Id);
        ai.Tasks.Add(new CommandChaseTask { MoverId = desron.Id, TargetId = frunze.Id, TargetName = "Frunze Group", Since = sim.State.Now });
        sim.AI.UpdateCommand();
        Assert.True(TaskOf(sim, desron) == null && InterceptTask.GaveUp(ai, sim.State, desron.Id, frunze.Id), "over on its first step: given up");
        int before = sim.State.Messages.Count;
        sim.AI.UpdateCommand();
        sim.AI.UpdateCommand();
        Assert.True(ai.NextPlan == next && !(TaskOf(sim, desron) is CommandChaseTask), "no round at the next step, no chase again");
        Assert.True(!sim.State.Messages.Skip(before).Any(m => m.Text.Contains("intercepting")), "nothing told again");
    }

    // (Audit L34) A landing group on a free hand is never sent after an enemy group, as the regions' commanders never task one.
    public static void ALandingGroupIsNeverSentToChase()
    {
        var (sim, desron) = World(c => c.ground.lift["usn_lst_newport"] = 1);
        desron.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "Newport", UnitIni = "usn_lst_newport", Fuel = 1 });
        Automate(sim, desron, Stance.Attack);
        Enemy(sim, desron, 60);
        sim.AI.CommandNow();
        Assert.True(!(TaskOf(sim, desron) is CommandChaseTask), $"no chase ({TaskOf(sim, desron)?.Describe(sim.State)})");
        desron.Ships.RemoveAll(s => s.Name == "Newport");
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask, $"without its landing ship, chased ({TaskOf(sim, desron)?.Describe(sim.State)})");
    }

    // (Audit L05) A commander's task over: its group seen to at the next step by its commander alone (its mission taken
    // up again), no round. One given at this very step and over at its first Execute: not seen to again before the next round (given again,
    // it would end again, every step).
    public static void ATaskOverAtOnceIsNotGivenAgainEveryStep()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron);
        sim.AI.CommandNow();
        SideAiState ai = sim.State.Command.Memory;
        DateTime next = ai.NextPlan;
        Assert.True(node.Work != null && desron.Mission != null && TaskOf(sim, desron) == null && next > sim.State.Now, "on its patrol, no task");

        // (A move to where the group already is: over at once, cleanly or refused, never looped.)
        desron.Mission = null;
        ai.Tasks.Add(new CommandMoveTask { MoverId = desron.Id, Point = desron.Position, Why = "nowhere", Since = sim.State.Now });
        sim.AI.UpdateCommand();
        Assert.True(TaskOf(sim, desron) == null, "over at its first step");
        sim.AI.UpdateCommand();
        sim.AI.UpdateCommand();
        Assert.True(desron.Mission == null && TaskOf(sim, desron) == null && ai.NextPlan == next, "given at this step: not seen to before the next round");

        // (A chase given at this step is the exception, as a sortie: it put the mission away, so the mission comes back at the next step;
        // GaveUpChase keeps the same chase from coming back.)
        ai.Tasks.Add(new CommandChaseTask { MoverId = desron.Id, TargetId = -1, TargetName = "nobody", Since = sim.State.Now });
        sim.AI.UpdateCommand();
        Assert.True(TaskOf(sim, desron) == null && desron.Mission == null, "chase over at once");
        sim.AI.UpdateCommand();
        Assert.True(desron.Mission?.Kind == node.Work.Kind && TaskOf(sim, desron) == null && ai.NextPlan == next, $"chase given at this step: its mission back at the next step ({node.Doing})");

        desron.Mission = null;
        ai.Tasks.Add(new CommandChaseTask { MoverId = desron.Id, TargetId = -1, TargetName = "nobody", Since = sim.State.Now.AddHours(-0.25) });
        sim.AI.UpdateCommand();
        Assert.True(TaskOf(sim, desron) == null && desron.Mission == null, "over");
        sim.AI.UpdateCommand();
        Assert.True(desron.Mission?.Kind == node.Work.Kind && ai.NextPlan == next, $"given earlier: its mission back at the next step, no round ({node.Doing})");
    }

    // (Audit H05) A refusal's hold-off is forgotten with new work: the group taken back and handed over again with the
    // player's mission sails at once, and says so. A refusal long past is no retry: its sortie is told, not quiet.
    public static void FreshWorkForgetsARefusedSortie()
    {
        CampaignSim sim = InPortWorld(out TaskForce desron);
        CommandTree tree = sim.State.Command;
        CommandNode node = Automate(sim, desron);
        node.Work = new GroupMission { Kind = MissionKind.Patrol, Point = OpenSea };
        node.FreeHand = false;
        node.SortieFailedAt = sim.State.Now;
        sim.AI.CommandNow();
        Assert.True(!desron.AtSea && TaskOf(sim, desron) == null, "refused just now: held off");

        tree.Set(node, Automation.Manual);
        tree.Sync(sim.State);
        desron.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = OpenSea };
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(node.SortieFailedAt == default && node.Work != null, "handed over with the player's work: the refusal forgotten");
        int before = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(desron.AtSea, $"out at once ({TaskOf(sim, desron)?.Describe(sim.State)}; {node.Doing})");
        Assert.True(sim.State.Messages.Skip(before).Any(m => m.Text.StartsWith("DESRON 15 (") && m.Text.Contains("sailing")), "and told");

        sim = InPortWorld(out desron);
        node = Automate(sim, desron);
        node.Work = new GroupMission { Kind = MissionKind.Patrol, Point = OpenSea };
        node.FreeHand = false;
        node.SortieFailedAt = sim.State.Now.AddHours(-5);
        before = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(desron.AtSea && node.SortieFailedAt == default, "a refusal 5 h ago: out");
        Assert.True(sim.State.Messages.Skip(before).Any(m => m.Text.StartsWith("DESRON 15 (") && m.Text.Contains("sailing")), "told, not quiet: no retry");
    }

    // The test world without red at sea and red's AI asleep, DESRON 15 in its port.
    private static CampaignSim InPortWorld(out TaskForce desron)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(!desron.AtSea, "in port");
        return sim;
    }

    // Saved and loaded: the tree, its settings and steering, as they were; an older save (no command tree) loads with everything Manual.
    public static void SaveRoundTripAndOldSaves()
    {
        var (sim, desron) = World();
        CommandNode node = Automate(sim, desron, Stance.Defend);
        node.Steering.Priorities = new List<CommandPriority> { CommandPriority.Lanes, CommandPriority.Bases, CommandPriority.Surface, CommandPriority.Submarines };
        node.Steering.Limit = new List<GeoPoint> { new GeoPoint(39, 134), new GeoPoint(40, 134), new GeoPoint(40, 135) };
        node.Steering.CarrierEscorts = 4;
        node.Steering.CallMe = CallMe.Every;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F1", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        CommandNode back = loaded.Command.NodeOf(desron.Id);
        Assert.True(back != null && loaded.Command.Automatic(back) && back.Steering.Stance == Stance.Defend && back.Steering.CallMe == CallMe.Every
                    && back.Steering.CarrierEscorts == 4 && back.Steering.Limit.Count == 3 && back.Steering.Priorities[0] == CommandPriority.Lanes
                    && back.Work?.Kind == MissionKind.Patrol, "as it was");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        JObject root = JObject.Parse(saved);
        ((JObject)root["State"]).Remove("Command");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null, refused);
        var again = new CampaignSim(old, sim.Nav, sim.Catalog);
        Assert.True(again.State.Command.Root != null && again.State.TaskForces.Where(t => t.SideId == "blue").All(t => !again.State.Command.Automatic(t.Id)),
            "an older save: everything Manual");
    }

    // (Audit M05) The step's Sync (CommandTree.SyncIfChanged, from the AI's turn) runs only when something it reads has changed,
    // and does for each such change; at least every FullSyncMinutes whatever.
    public static void StepSyncRunsOnlyWhenItsInputsChange()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        tree.SyncIfChanged(state);
        Assert.True(!tree.SyncIfChanged(state), "nothing changed: none");
        sim.AI.UpdateCommand();
        Assert.True(!tree.SyncIfChanged(state), "nor after the AI's own turn");
        for (int i = 0; i < 5; i++)
            sim.Advance(state.Now.AddMinutes(1));
        Assert.True(!tree.SyncIfChanged(state), "nor after five steps of groups moving");
        void Changed(string what, Action change)
        {
            change();
            Assert.True(tree.SyncIfChanged(state), $"{what}: synced");
            Assert.True(!tree.SyncIfChanged(state), $"{what}: then none again");
        }
        List<TaskForce> ours = state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 1).ToList();
        TaskForce group = ours[0], other = ours[1];
        CommandNode node = tree.NodeOf(group.Id);
        Changed("a setting", () => tree.Set(node, Automation.Automatic));
        Assert.True(node.WasAutomatic, "handed over in it");
        Changed("detached", () => node.Detached = true);
        Changed("a group renamed", () => group.Name += " II");
        Assert.True(node.Commander == group.Name, "its node renamed in it");
        Changed("a ship lost", () => group.Ships.RemoveAt(group.Ships.Count - 1));
        Changed("a ship's air wing", () => group.Ships[0].Wing = group.Ships[0].Wing == null ? new CarrierWing() : null);
        string baseId = state.BaseOwner.First(o => o.Value == "blue").Key;
        Changed("a base taken", () => state.BaseOwner[baseId] = "red");
        Assert.True(tree.NodeOfBase(baseId).Lost, "its node lost in it");
        Changed("a base retaken", () => state.BaseOwner[baseId] = "blue");
        Changed("a group gone", () => state.TaskForces.Remove(other));
        Assert.True(tree.NodeOf(other.Id) == null, "its node dropped in it");
        TaskForce theirs = state.TaskForces.First(t => t.SideId == "red" && t.Convoy == null);
        Changed("a new group", () => theirs.SideId = "blue");
        Assert.True(tree.NodeOf(theirs.Id) != null, "its node made in it");
        Changed("a stance", () => node.Steering.Stance = Stance.Attack);
        Changed("priorities", () => node.Steering.Priorities = new List<CommandPriority> { CommandPriority.Submarines });
        Changed("their order", () => node.Steering.Priorities[0] = CommandPriority.Surface);
        Changed("call me", () => node.Steering.CallMe = CallMe.Every);
        Changed("a key the player's", () => CommandTree.PlayerSteers(node, CommandRules.StanceKey));
        Changed("a key handed back", () => node.Locked.Clear());
        Changed("a node moved", () => node.ParentId = tree.NodeOf(theirs.Id).Id);
        Changed("a commander's flag", () => node.FlagshipHullId = -1);
        if (tree.Staff.People.FirstOrDefault(p => p.Status == CommanderStatus.Active) is CommanderPerson person)
            Changed("a commander lost", () => person.Status = CommanderStatus.Lost);
        Changed("a pending start", () => state.CareerStartPending = true);
        Changed("Career mode", () => state.Mode = CampaignMode.Career);
        Changed("the player's post", () => tree.PlayerNodeId = node.Id);
        state.Now = state.Now.AddMinutes(CommandTree.FullSyncMinutes);
        Assert.True(tree.SyncIfChanged(state), "FullSyncMinutes on: synced whatever");
    }
}
