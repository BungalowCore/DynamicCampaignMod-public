using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P9, package D: everything carries on) A promotion in Career on a
// real Career start (East Asia 1985, "Philippine Sea, east of Samar", a US captain with PHM Squadron 1, red taken over): the groups that come into
// his post keep their commanders and their work, the allied operations under way run to their end, none starts in a fleet he inherits, a group
// whose work ends with nobody above it but him comes to him, and he takes groups back one by one.
internal static class CarryOnTests
{
    private const string North = "7th_fleet_north";

    internal static CampaignSim World(Difficulty difficulty = Difficulty.Normal)
    {
        CampaignSim sim = RhythmTests.EastAsia(difficulty, CampaignMode.Career);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CampaignDefinition d = state.Definition;
        CareerStartDefinition samar = d.careerStarts.Start("pac_us_samar");
        Assert.True(CareerStarts.Apply(sim, samar, "US", CareerStarts.DefaultPick(d, sim.Catalog, samar, "US", state)) == null, "(the Career start taken)");
        state.Command.Sync(state);
        return sim;
    }

    // The Admiralty's round of the commanders' own operations, now, counting `hours` since the last (AlliedOperationsTests.Round).
    private static void HeldRound(CampaignSim sim, double hours = 0.2)
    {
        CommandTree tree = sim.State.Command;
        tree.NextHeldRound = hours <= Admiralty.HeldRoundMinutes / 60 ? default : sim.State.Now.AddHours(Admiralty.HeldRoundMinutes / 60 - hours);
        sim.Admiralty.Update(0);
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static TaskForce His(CampaignSim sim) => sim.State.TaskForces.First(t => t.Id == sim.State.Command.PlayerNode.MoverId);

    // The task forces under a node now, outside his post before the promotion.
    private static List<CommandNode> TaskForcesUnder(CommandTree tree, CommandNode above) =>
        tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && n != above && Under(tree, n, above)).ToList();

    private static bool Under(CommandTree tree, CommandNode n, CommandNode above)
    {
        for (CommandNode up = tree.Superior(n); up != null; up = tree.Superior(up))
            if (up == above)
                return true;
        return false;
    }

    // The commanders' round now (their next plan due).
    private static void CommandersRound(CampaignSim sim)
    {
        sim.State.Command.Memory ??= new SideAiState { SideId = sim.State.PlayerSideId };
        sim.State.Command.Memory.NextPlan = default;
        sim.AI.UpdateCommand();
    }

    // A fleet's operation under way, held by `holder`, its phase a barrier at `at`.
    internal static HeldOperation Operation(CampaignSim sim, CommandNode holder, GeoPoint at)
    {
        var held = new HeldOperation
        {
            HolderId = holder.Id, Operation = new AdmiraltyOperation { Id = 990, Name = "RAMPART", Status = OrderStatus.Active, SideId = sim.State.PlayerSideId },
            Phases =
            {
                new AdmiraltyOrder
                {
                    Id = 991, Status = OrderStatus.Active, Deadline = sim.State.Now.AddDays(3), DurationHours = 72, Kind = OrderKind.Barrier, Required = 48,
                    Title = "RAMPART phase 1: hold the line", Area = at, AreaNm = 60, SideId = sim.State.PlayerSideId, Phase = 1,
                },
            },
        };
        sim.State.Command.Held.Add(held);
        return held;
    }

    // (D0, before package D: TodayInheritedGroupsDropTheirTasks pinned what a promotion did then: every group that came into his post came under
    // his direct control, its work dropped, and a fleet's operation under way was called off. It passed on the tree as it was (7e54da89) and,
    // as the plan says, gave way to the tests below once D landed: with D it fails, as it should.)

    // --- D: everything carries on ------------------------------------------------------------------------------------------------

    // (D1) Promoted to a sector: its groups keep their commanders and their work; only the topmost (the sector's own) are marked.
    // ((1.0.3, A4) Its bases come to him under his direct control: bases come to him.)
    public static void APromotionLeavesInheritedGroupsWithTheirCommanders()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandersRound(sim);
        CommandNode sector = tree.SectorNode("japan_pacific");
        List<CommandNode> under = TaskForcesUnder(tree, sector).Where(n => !tree.Inside(n)).ToList();
        var work = under.ToDictionary(n => n.Id, n => (n.Work?.Kind, n.FreeHand, n.Job));
        Assert.True(under.Count > 0 && under.All(tree.Automatic), $"(its groups run by their commanders: {under.Count})");
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted: the Japan Pacific sector)");
        Assert.True(under.All(tree.Automatic), "every group that came in still runs under its commander");
        Assert.True(under.All(n => (n.Work?.Kind, n.FreeHand, n.Job) == work[n.Id]), "its work kept");
        List<CommandNode> top = tree.Children(sector).Where(n => n != sector && n.Level != CommandLevel.Base).ToList();
        Assert.True(top.Count > 0 && top.All(n => n.Setting == Automation.Automatic && n.CarriedOn), "the sector's own groups set Automatic, carried on");
        Assert.True(tree.Nodes.Where(n => !top.Contains(n)).All(n => !n.CarriedOn), "nothing else marked");
        // ((1.0.3, A4: bases in the new command are under his direct control at once, only task
        // forces carry on) Was "its bases' commanders run on" (P9 D1, everything carries on).)
        List<CommandNode> bases = tree.Children(sector).Where(n => n.Level == CommandLevel.Base).ToList();
        Assert.True(bases.Count > 0 && bases.All(n => !tree.Automatic(n) && !n.CarriedOn), "its bases come to him, under his direct control");
    }

    // ((1.0.3, A4 with A2) A promotion that brings a base to him recalls its commander's flight up at the next step, told in one line.)
    public static void APromotionRecallsItsBasesCommandersFlights()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode sector = tree.SectorNode("japan_pacific");
        SideAiState memory = tree.Memory ??= new SideAiState { SideId = state.PlayerSideId };
        memory.NextPlan = memory.NextReact = DateTime.MaxValue;
        // A base of the sector, run by its commander, with a squadron of ours ready there.
        (CommandNode Node, Squadron Squadron, string Type, string Loadout) pick = tree.Children(sector).Where(n => n.Level == CommandLevel.Base && !n.Lost && tree.Automatic(n))
            .SelectMany(n => state.Squadrons.Where(s => s.BaseId == n.BaseId && s.SideId == state.PlayerSideId && s.AirliftOf == null)
                .SelectMany(s => s.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni).Where(g => g.Count() >= 2)
                    .Select(g => (Node: n, Squadron: s, Type: g.Key, Loadout: sim.Catalog.Aircraft(g.Key)?.LoadoutsIn(state.Now.Year).FirstOrDefault()?.Name))))
            .FirstOrDefault(x => x.Loadout != null);
        Assert.True(pick.Node != null, "(a base of the sector with aircraft ready)");
        PendingFlight arming = sim.Air.Prepare(pick.Squadron, pick.Type, pick.Loadout, 2, "Theirs 1", launchWhenReady: true, out string refused);
        Assert.True(arming != null, $"(armed at {pick.Node.Commander}: {refused})");
        sim.Air.Launch(arming);
        for (int i = 0; i < 12 && !state.Flights.Any(f => f.Name == "Theirs 1"); i++)
            sim.Advance(state.Now.AddMinutes(10));
        Flight theirs = state.Flights.Single(f => f.Name == "Theirs 1");
        memory.Tasks.Add(new AirMissionTask { Mission = AirMission.Cap, SquadronId = pick.Squadron.Id, UnitIni = pick.Type, LoadoutName = pick.Loadout, Callsign = "Theirs 1",
                                              Count = 2, MoverId = theirs.Id, Launched = true, Point = theirs.Position });
        Assert.True(Career.SetPlayerNode(state, sector, tell: false) == null, "(promoted: the Japan Pacific sector)");
        sim.Advance(state.Now.AddMinutes(1));
        Assert.True(theirs.Returning && theirs.ReturnReason == Commander.RecalledReason, $"its commander's flight recalled ({theirs.Returning}, {theirs.ReturnReason})");
        string line = Commander.RecalledLine(state.Base(pick.Node.BaseId).name, 1);
        Assert.True(state.Messages.Count(m => m.Text == line) == 1, $"one line \"{line}\"");
    }

    // (D1) At the theatre post every fleet carries on, and with it every sector and group under it.
    public static void AtTheTheatrePostEveryFleetCarriesOn()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce his = His(sim);
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null, "(promoted: the theatre)");
        Assert.True(tree.Fleets.All(f => f.Setting == Automation.Automatic && f.CarriedOn && tree.Automatic(f)), "every fleet carried on, run by its commander");
        Assert.True(tree.Nodes.Where(n => n.Level == CommandLevel.Sector).All(n => n.Setting == Automation.Inherit && !n.CarriedOn && tree.Automatic(n)),
                    "its sectors follow their fleet (no mark of their own)");
        // ((1.0.1, new starting air forces) The Samar start's default pick now gives him a group under his own task force (Garcia
        // FF-1040): his, as his task force is.)
        CommandNode own = tree.NodeOf(his.Id);
        bool Mine(CommandNode n) => n == own || Under(tree, n, own);
        Assert.True(tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && !Mine(n) && tree.SectorOf(n) != null).All(tree.Automatic), "every group under them too: not "
                    + string.Join(", ", tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && !Mine(n) && tree.SectorOf(n) != null && !tree.Automatic(n)).Select(n => $"{sim.State.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)?.Name} ({n.Setting})")));
        Assert.True(tree.Nodes.Where(Mine).All(n => !tree.Automatic(n)), "his own task force and what is under it stay his");
        // ((1.0.3, A4: bases come to him) Every base, under the carried-on fleets and sectors too, his at once.)
        Assert.True(tree.Nodes.Where(n => n.Level == CommandLevel.Base && !n.Lost).All(n => !tree.Automatic(n) && !n.CarriedOn), "every base under his direct control");
    }

    // (D1) His post is never set Automatic, nor his old post inside the new one: both his, as he left them.
    public static void HisPostIsNeverSetAutomatic()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode own = tree.NodeOf(His(sim).Id);
        CommandNode sector = tree.SectorOf(own);
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted: his own sector)");
        Assert.True(sector.Setting == Automation.Inherit && !sector.CarriedOn && tree.Effective(sector) == Automation.Manual, "his post: his");
        Assert.True(own.Setting == Automation.Inherit && !own.CarriedOn && !tree.Automatic(own), "his old task force: his, under his direct control");
    }

    // (D1) His old post keeps the settings he gave what was his: a group he had set Automatic himself stays so, unmarked.
    public static void HisOldPostKeepsItsSettings()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode own = tree.NodeOf(His(sim).Id);
        CommandNode sector = tree.SectorOf(own);
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(a sector first)");
        CommandNode other = TaskForcesUnder(tree, sector).First(n => n != own);
        tree.Set(other, Automation.Automatic);
        Assert.True(Career.SetPlayerNode(sim.State, tree.FleetOf(sector), tell: false) == null, "(then its fleet)");
        Assert.True(other.Setting == Automation.Automatic && !other.CarriedOn, "a group he released himself: as he left it, not marked");
        Assert.True(own.Setting == Automation.Inherit && !own.CarriedOn && sector.Setting == Automation.Inherit && !sector.CarriedOn, "his old posts: his");
        Assert.True(tree.SectorsOf(tree.FleetOf(sector)).Where(s => s != sector).All(s => s.CarriedOn && s.Setting == Automation.Automatic), "the fleet's other sectors carried on");
    }

    // (D1) He takes groups back one by one: Manual on a sector takes it and its task forces; the mark goes.
    public static void ManualOnASectorTakesItsTaskForcesBack()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Assert.True(Career.SetPlayerNode(sim.State, tree.FleetNode(North), tell: false) == null, "(promoted: the 7th Fleet North)");
        CommandNode sector = tree.SectorNode("japan_pacific");
        List<CommandNode> under = TaskForcesUnder(tree, sector);
        Assert.True(sector.CarriedOn && under.Count > 0 && under.All(tree.Automatic), "(carried on)");
        tree.Set(sector, Automation.Manual);
        tree.Sync(sim.State);
        Assert.True(!sector.CarriedOn && !tree.Automatic(sector) && under.All(n => !tree.Automatic(n)), "taken back: the sector and its task forces his");
        Assert.True(tree.SectorsOf(tree.FleetNode(North)).Where(s => s != sector).All(tree.Automatic), "the others carry on");
    }

    // (D1) A task group formed for him at the promotion: its task forces his, sailing together; none of them carried on.
    public static void ATaskGroupSailsTogetherAfterPromotion()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce his = His(sim);
        CommandNode sector = tree.SectorOf(tree.NodeOf(his.Id));
        TaskForce other = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Id != his.Id && tree.NodeOf(t.Id) is CommandNode n && tree.FleetOf(n) == tree.FleetOf(sector))
            .OrderBy(t => t.Id).First();
        if (tree.SectorOf(tree.NodeOf(other.Id)) != sector)
            Assert.True(tree.AssignToSector(sim.State, other.Id, sector.SectorId) == null, "(into his sector)");
        Assert.True(tree.FormTaskGroup(sim.State, new[] { his.Id, other.Id }, "TG test", out CommandNode group) == null, "(a task group formed)");
        Assert.True(Career.SetPlayerNode(sim.State, group, tell: false) == null, "(promoted: the task group)");
        CommandNode joined = tree.NodeOf(other.Id);
        Assert.True(joined.Setting == Automation.Inherit && !joined.CarriedOn && !tree.Automatic(joined), $"the group joined to his task group is his ({tree.Effective(joined)})");
    }

    // (D2) An allied operation under way when he takes its fleet runs on: its own groups, carried on with him, still count for it.
    public static void AnAlliedOperationUnderWayRunsToItsEndAfterAPromotion()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = RhythmTests.AtSea(sim, "DESRON 15", RhythmTests.Open(sim, sim.State.Position(sim.State.Base("yokosuka")), 80));
        tree.Sync(sim.State);
        HeldOperation held = Operation(sim, tree.FleetNode(North), desron.Position);
        held.Phase.HoldShips = 1;
        Assert.True(Career.SetPlayerNode(sim.State, tree.FleetNode(North), tell: false) == null, "(promoted: the 7th Fleet North)");
        Assert.True(held.Inherited, "marked as inherited");
        Assert.True(tree.HisPostsOwn(tree.NodeOf(desron.Id)) && tree.Automatic(tree.NodeOf(desron.Id)), "(DESRON 15: his post's now, run by its commander)");
        HeldRound(sim, 2);
        Assert.True(tree.Held.Contains(held) && held.Operation.Status == OrderStatus.Active, $"still under way ({held.Operation.Status})");
        Assert.True(held.Phase.Progress >= 2 - 1e-6, $"its own group still holds the area for it ({held.Phase.Progress:0.0} h)");
        Assert.True(held.Phases.All(p => p.PlayerOrderId == 0) && sim.State.AdmiraltyOrders.All(o => o.HeldOperationId != held.Operation.Id), "nothing handed to him");
    }

    // (D3) A carried-on group whose work ends with him its superior comes to him; one still at work carries on.
    public static void ACarriedOnGroupComesToHimWhenItsJobEnds()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandersRound(sim);
        CommandNode sector = tree.SectorNode("japan_pacific");
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted: the Japan Pacific sector)");
        List<CommandNode> top = tree.Children(sector).Where(n => n.Level == CommandLevel.TaskForce && n != sector).ToList();
        Assert.True(top.Count >= 2 && top.All(n => n.CarriedOn && tree.PlayerIsSuperior(n)), $"(the sector's own groups carried on, he their superior: {top.Count})");
        CommandNode done = top[0], busy = top[1];
        tree.Memory?.Tasks.RemoveAll(t => t.MoverId == done.MoverId || t.MoverId == busy.MoverId);
        done.Work = null;
        busy.Work = new GroupMission { Kind = MissionKind.Patrol, Point = sim.State.Position(sim.State.Base("yokosuka")) };
        Career.CarriedOnDone(sim.State);
        Assert.True(!done.CarriedOn && done.Setting == Automation.Inherit && !tree.Automatic(done), "its work over: his, under his direct control");
        Assert.True(busy.CarriedOn && tree.Automatic(busy), "the other, still at work, carries on");
    }

    // ((P9, D2) A landing group carried on into his post (promoted to its fleet), its battalions ashore: its commander sends it home to
    // embark again (PlayerCommand's re-embark rule reads Admiralty.Counts), not left idling off the beach.)
    public static void ACarriedOnLandingGroupGoesHomeToEmbark()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        // (The first allied landing group under a sector of a fleet, outside his command.)
        TaskForce arg = sim.State.TaskForces.Where(t => sim.State.IsPlayerSide(t.SideId) && t.Convoy == null && sim.Invasions.LiftOf(t) > 0 && tree.NodeOf(t.Id) is CommandNode n
                                                        && !tree.Inside(n) && tree.SectorOf(n) != null && tree.FleetOf(n) != null && !tree.Inside(tree.FleetOf(n)))
            .OrderBy(t => t.Id).FirstOrDefault();
        Assert.True(arg != null, "(an allied landing group under a fleet)");
        CommandNode node = tree.NodeOf(arg.Id);
        CommandNode fleet = tree.FleetOf(node);
        GeoPoint home = arg.PortId != null ? sim.State.Position(sim.State.Base(arg.PortId)) : arg.Position;
        RhythmTests.AtSea(sim, arg.Name, RhythmTests.Open(sim, home, 60));
        tree.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, fleet, tell: false) == null, "(promoted: its fleet)");
        Assert.True(tree.Inside(node) && tree.Automatic(node) && !tree.PlayerIsSuperior(node), "(in his post now, run by its sector's commander)");
        foreach (Hull s in arg.Ships)
            sim.Invasions.SetEmpty(s);
        Assert.True(sim.Invasions.Battalions(arg) == 0, "(ashore)");
        arg.Mission = null;
        node.Work = null;
        tree.Memory?.Tasks.RemoveAll(t => t.MoverId == arg.Id);
        CommandersRound(sim);
        Assert.True(tree.Memory.Tasks.Any(t => t.MoverId == arg.Id && t is ReturnTask) && node.Refitting, $"home to embark again ({node.Work?.Kind}, {node.Refitting}, {tree.Memory.TaskOf(arg.Id)?.GetType().Name})");
    }

    // (D4, rewritten: it pinned "a fleet carried on starts no operation of its own" at the theatre post, the only post
    // where a fleet is carried on) At the theatre post a carried-on fleet starts none while the operation it inherited is under way, and plans
    // again once it is over. Fails with Admiralty.PlansAgainAtTheatre off (none ever: the second half). (While its operation runs the fleet
    // starts none by the held round's older rule too: one operation a fleet at a time.)
    public static void NoNewOperationFromACarriedOnFleet()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        tree.Held.Clear();
        CommandNode north = tree.FleetNode(North);
        HeldOperation inherited = Operation(sim, north, sim.State.Position(sim.State.Base("yokosuka")));
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null, "(promoted: the theatre)");
        Assert.True(inherited.Inherited && north.CarriedOn, "(the 7th Fleet North's operation inherited)");
        List<CommandNode> others = tree.Fleets.Where(f => f != north).ToList();
        // (The fleets with no inherited operation kept from planning for this first part: only the 7th Fleet North is looked at.)
        foreach (CommandNode f in others)
            f.NextOperation = sim.State.Now.AddDays(30);
        north.NextOperation = default;
        for (int i = 0; i < 8; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            HeldRound(sim);
        }
        Assert.True(tree.Held.Where(h => h != inherited).All(h => h.HolderId != north.Id) && !Admiralty.CarriedOnPlansAgain(tree, north),
                    $"none started while its inherited operation runs ({tree.Held.Count(h => h != inherited)})");
        // (Its operation over: it plans again, as the fleets that inherited none.)
        tree.Held.Remove(inherited);
        foreach (CommandNode f in tree.Fleets)
            f.NextOperation = default;
        for (int i = 0; i < 8 && tree.Held.Count == 0; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            HeldRound(sim);
        }
        Assert.True(tree.Held.Count > 0 && tree.Held.All(h => !h.Inherited && tree.Node(h.HolderId)?.CarriedOn == true),
                    $"once over, a fleet carried on plans again ({tree.Held.Count}: {string.Join(", ", tree.Held.Select(h => tree.Node(h.HolderId)?.Commander))})");
    }

    // ((Only at the theatre post) Below it a carried-on mark on a fleet still starts nothing: the 7th Fleet South marked as if
    // carried on while he holds the 7th Fleet North, no operation of its own. (No promotion below the theatre carries a fleet on: his fleet
    // post is his own; this holds the gate.) Fails with the theatre gate taken out of CarriedOnPlansAgain.)
    public static void BelowTheTheatrePostACarriedOnFleetStillStartsNothing()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        tree.Held.Clear();
        Assert.True(Career.SetPlayerNode(sim.State, tree.FleetNode(North), tell: false) == null, "(promoted: the 7th Fleet North)");
        CommandNode south = tree.FleetNode("7th_fleet_south");
        Assert.True(south != null && !tree.Inside(south) && tree.Automatic(south), "(the 7th Fleet South: outside his post, run by its commander)");
        south.CarriedOn = true;
        foreach (CommandNode f in tree.Fleets)
            f.NextOperation = f == south ? default : sim.State.Now.AddDays(30);
        for (int i = 0; i < 8; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            HeldRound(sim);
        }
        Assert.True(tree.Held.All(h => h.HolderId != south.Id), $"none started below the theatre post ({tree.Held.Count})");
        // (The same fleet unmarked plans: the scene can start one.)
        south.CarriedOn = false;
        for (int i = 0; i < 8 && tree.Held.Count == 0; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            HeldRound(sim);
        }
        Assert.True(tree.Held.Any(h => h.HolderId == south.Id), "(unmarked, it starts one: the scene allows it)");
    }

    // --- One line for the groups that came to him idle -----------------------------------------------

    private static string Name(CampaignSim sim, CommandNode n) => sim.State.TaskForces.First(t => t.Id == n.MoverId).Name;

    private static List<SideMessage> IdleLines(CampaignSim sim) => sim.State.Messages.Where(m => m.Text.Contains("came to you with no orders to carry on")).ToList();

    // Promoted to a sector, two of its own groups with nothing to carry on (no work, nothing under way), one at work: at the first commanders'
    // round both come to him as built, and ONE Routine line names them both; the busy one carries on and later comes to him quietly (no second
    // line). Fails with Career.IdleLine off (no line).
    public static void IdleInheritedGroupsAreToldInOneLine()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandersRound(sim);
        CommandNode sector = tree.SectorNode("japan_pacific");
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted: the Japan Pacific sector)");
        List<CommandNode> top = tree.Children(sector).Where(n => n.Level == CommandLevel.TaskForce && n != sector).ToList();
        Assert.True(top.Count >= 3 && top.All(n => n.CarriedOn && tree.PlayerIsSuperior(n)), $"(the sector's own groups carried on: {top.Count})");
        foreach (CommandNode n in top)
        {
            tree.Memory?.Tasks.RemoveAll(t => t.MoverId == n.MoverId);
            n.Work = new GroupMission { Kind = MissionKind.Patrol, Point = sim.State.Position(sim.State.Base("yokosuka")) };
        }
        CommandNode a = top[0], b = top[1], busy = top[2];
        a.Work = null;
        b.Work = null;
        int before = sim.State.Messages.Count;
        Career.CarriedOnDone(sim.State);
        List<SideMessage> lines = IdleLines(sim);
        string names = Career.IdleLineOf(new[] { Name(sim, a), Name(sim, b) });
        Assert.True(lines.Count == 1 && lines[0].Text == names && lines[0].Level == MessageLevel.Routine && lines[0].Kind == MessageKind.Fleet
                    && lines[0].Stop == FastForwardStop.None && sim.State.Messages.Count == before + 1,
                    $"one Routine line naming both: {string.Join(" | ", lines.Select(l => $"{l.Text} {l.Level} {l.Stop}"))}");
        Assert.True(!a.CarriedOn && !b.CarriedOn && !tree.Automatic(a) && !tree.Automatic(b) && busy.CarriedOn && tree.Automatic(busy), "the idle two his, the busy one carries on");
        busy.Work = null;
        Career.CarriedOnDone(sim.State);
        Assert.True(!busy.CarriedOn && IdleLines(sim).Count == 1, "its work over later: his, quietly (no second line)");
        Assert.True(Career.IdleLineOf(new[] { "DESRON 15" }) == "DESRON 15 came to you with no orders to carry on: it is yours to command."
                    && Career.IdleLineOf(new[] { "A", "B", "C" }) == "A, B and C came to you with no orders to carry on: they are yours to command.", "the wording, one and three");
    }

    // Every inherited group at work: no line, and the promotion's look is over (a group whose work ends later comes quietly).
    public static void NoLineWhenNoInheritedGroupIsIdle()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandersRound(sim);
        CommandNode sector = tree.SectorNode("japan_pacific");
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted: the Japan Pacific sector)");
        Assert.True(tree.IdleToTell, "(the promotion's look pending)");
        List<CommandNode> top = tree.Children(sector).Where(n => n.Level == CommandLevel.TaskForce && n != sector).ToList();
        foreach (CommandNode n in top)
            n.Work = new GroupMission { Kind = MissionKind.Patrol, Point = sim.State.Position(sim.State.Base("yokosuka")) };
        Career.CarriedOnDone(sim.State);
        Assert.True(IdleLines(sim).Count == 0 && !tree.IdleToTell, "nothing idle: no line, the look over");
        top[0].Work = null;
        tree.Memory?.Tasks.RemoveAll(t => t.MoverId == top[0].MoverId);
        Career.CarriedOnDone(sim.State);
        Assert.True(!top[0].CarriedOn && IdleLines(sim).Count == 0, "a job ending later: his, quietly");
    }

    // The Career start (his captain's task force taken over the default post: nothing comes in with it) tells nothing at the first round; the
    // mark is saved and an older save loads without it.
    public static void TheIdleLookIsSavedAndTheStartTellsNothing()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandersRound(sim);
        Assert.True(!tree.IdleToTell && IdleLines(sim).Count == 0, "the Career start: no line, nothing left to look at");
        Assert.True(Career.SetPlayerNode(sim.State, tree.SectorNode("japan_pacific"), tell: false) == null, "(promoted)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p9q4" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState again = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(again != null && again.Command.IdleToTell, $"saved ({refused})");
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"IdleToTell\"\\s*:\\s*(true|false)", "");
        Assert.True(old != json, "(the field taken out)");
        CampaignState older = CampaignSave.Read(old, sim.State.Definition, out _, out refused);
        Assert.True(older != null && !older.Command.IdleToTell, $"an older save loads without it ({refused})");
    }

    // ((A save and reload across the replanning) At the theatre post, the 7th Fleet North's
    // inherited operation running and due to end at its phase's deadline (failed) within the next hours; saved an hour before that end and
    // reloaded: in both games it ends by itself and the fleet then starts the same operation (name, holder, phases, areas, deadlines). Fails
    // with Admiralty.PlansAgainAtTheatre off (none starts).
    public static void AFleetPlansAgainTheSameAcrossASave()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        tree.Held.Clear();
        CommandNode north = tree.FleetNode(North);
        HeldOperation inherited = Operation(sim, north, sim.State.Position(sim.State.Base("yokosuka")));
        inherited.Phases[0].Deadline = sim.State.Now.AddHours(2.5);
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null, "(promoted: the theatre)");
        Assert.True(inherited.Inherited && north.CarriedOn, "(the 7th Fleet North's operation inherited)");
        foreach (CommandNode f in tree.Fleets)
            f.NextOperation = f == north ? default : sim.State.Now.AddDays(30);
        sim.State.Now = sim.State.Now.AddHours(1);
        HeldRound(sim);
        Assert.True(tree.Held.Contains(inherited) && inherited.Operation.Status == OrderStatus.Active, "(still under way when saved)");
        CampaignSim again = AlliedSurgeTests.Reloaded(sim);
        string Started(CampaignSim s)
        {
            CommandTree t = s.State.Command;
            CommandNode n = t.FleetNode(North);
            // (Its commander rests HeldCooldownHours after an operation ends: up to three days of hourly rounds.)
            for (int i = 0; i < 72 && !t.Held.Any(h => h.HolderId == n.Id && !h.Inherited); i++)
            {
                s.State.Now = s.State.Now.AddHours(1);
                HeldRound(s);
            }
            Assert.True(!t.Held.Any(h => h.Inherited), "(its inherited operation over, by its own deadline)");
            HeldOperation h0 = t.Held.FirstOrDefault(h => h.HolderId == n.Id && !h.Inherited);
            return h0 == null ? null
                : $"{h0.Operation.Name} by {t.Node(h0.HolderId)?.Commander}: " + string.Join("; ", h0.Phases.Select(p => $"{p.Phase} {p.Kind} {p.Title} {p.Area} {p.AreaNm} {p.BaseId} {p.Deadline:dd HH:mm}"));
        }
        string played = Started(sim), reloaded = Started(again);
        Console.WriteLine($"    (started: {played})");
        Assert.True(played != null, "once its inherited operation is over, the carried-on fleet plans again");
        Assert.True(played == reloaded, $"the same after a save and reload:\n played   {played}\n reloaded {reloaded}");
    }

    // ((D) A promotion saved between Career.SetPlayerNode and the first commanders' round: promoted
    // to the Japan Pacific sector, two of its own groups with nothing to carry on, the rest at work; saved and reloaded before any round. At the
    // first commanders' round both games tell the same one line, hand the same groups to him and leave the same carried on, with the same
    // commanders' tasks. Fails with Career.IdleLine off (no line).
    public static void APromotionSavedBeforeItsFirstRoundPlaysTheSame()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandersRound(sim);
        CommandNode sector = tree.SectorNode("japan_pacific");
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted: the Japan Pacific sector)");
        List<CommandNode> top = tree.Children(sector).Where(n => n.Level == CommandLevel.TaskForce && n != sector).ToList();
        Assert.True(top.Count >= 3, $"(the sector's own groups: {top.Count})");
        foreach (CommandNode n in top)
            n.Work = new GroupMission { Kind = MissionKind.Patrol, Point = sim.State.Position(sim.State.Base("yokosuka")) };
        foreach (CommandNode n in top.Take(2))
        {
            tree.Memory?.Tasks.RemoveAll(t => t.MoverId == n.MoverId);
            n.Work = null;
        }
        CampaignSim again = AlliedSurgeTests.Reloaded(sim);
        Assert.True(again.State.Command.IdleToTell, "(the promotion's look saved, pending)");
        string Round(CampaignSim s)
        {
            int before = s.State.Messages.Count;
            CommandersRound(s);
            CommandTree t = s.State.Command;
            string lines = string.Join(" | ", s.State.Messages.Skip(before).Where(m => m.Text.Contains("came to you with no orders to carry on")).Select(m => $"{m.Text} {m.Level} {m.Kind}"));
            string nodes = string.Join(" ", t.Children(t.SectorNode("japan_pacific")).Where(n => n.Level == CommandLevel.TaskForce)
                .Select(n => $"{n.Id}:{n.Setting}:{n.CarriedOn}:{n.Work?.Kind}"));
            string tasks = string.Join(" ", t.Memory.Tasks.OrderBy(x => x.MoverId).Select(x => $"{x.MoverId}:{x.GetType().Name}:{x.Since:dd HH:mm}"));
            return $"line [{lines}]\n   nodes [{nodes}]\n   tasks [{tasks}]";
        }
        string played = Round(sim), reloaded = Round(again);
        Assert.True(played.StartsWith("line [") && !played.StartsWith("line []"), $"the idle line at the first round: {played}");
        Assert.True(played == reloaded, $"the same after a save and reload:\n played   {played}\n reloaded {reloaded}");
    }

    // (Save) The marks are saved; an older save's (no such fields) loads with none.
    public static void APromotionSaveFromBeforeLoads()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        HeldOperation held = Operation(sim, tree.FleetNode(North), sim.State.Position(sim.State.Base("yokosuka")));
        Assert.True(Career.SetPlayerNode(sim.State, tree.FleetNode(North), tell: false) == null, "(promoted: the 7th Fleet North)");
        int marked = tree.Nodes.Count(n => n.CarriedOn);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p9d" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState again = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(again != null && again.Command.Nodes.Count(n => n.CarriedOn) == marked && marked > 0 && again.Command.Held.Single().Inherited, $"saved ({refused})");
        // (A save written before P9's D: the fields not there at all.)
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"(CarriedOn|Inherited)\"\\s*:\\s*(true|false)", "");
        Assert.True(old != json && !old.Contains("\"CarriedOn\""), "(the fields taken out of the save)");
        CampaignState older = CampaignSave.Read(old, sim.State.Definition, out _, out refused);
        Assert.True(older != null && older.Command.Nodes.All(n => !n.CarriedOn) && older.Command.Held.All(h => !h.Inherited), $"an older save loads with none ({refused})");
    }
}
