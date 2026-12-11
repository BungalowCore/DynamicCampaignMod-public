using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G9) The operations AI commanders run on their own (Sim/AdmiraltyHeld): one a fleet, on its own waters, phases
// as sector jobs, kept out of the player's Admiralty lists and paying nothing.
internal static class AlliedOperationsTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static CampaignSim World(bool lanes = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            if (lanes)
            {
                c.Base("yokosuka").depot = true;
                c.Base("sovetskaya_gavan").depot = true;
            }
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        if (lanes)
            sim.Lanes.Update();
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static CommandNode North(CampaignSim sim) => sim.State.Command.FleetNode("7th_fleet_north");

    private static void Automate(CampaignSim sim, CommandNode node)
    {
        sim.State.Command.Set(node, Automation.Automatic);
        sim.State.Command.Sync(sim.State);
    }

    // The commanders' round, as often as the step comes; the hours are what the Admiralty's held round counts.
    private static void Round(CampaignSim sim, double hours = 0.2)
    {
        CommandTree tree = sim.State.Command;
        tree.NextHeldRound = hours <= Admiralty.HeldRoundMinutes / 60 ? default : sim.State.Now.AddHours(Admiralty.HeldRoundMinutes / 60 - hours);
        sim.Admiralty.Update(0);
    }

    // A fleet's first operation started (its turn first if another is automatic).
    private static HeldOperation Started(CampaignSim sim)
    {
        Round(sim);
        CommandTree tree = sim.State.Command;
        Assert.True(tree.Held.Count == 1, $"(one operation started: {tree.Held.Count})");
        return tree.Held[0];
    }

    private static void AtSeaAt(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    // A fleet released starts a Sea Control on an enemy port in its own waters: its phases in hand, none of it in the Admiralty's lists, no pay, no line to the player.
    public static void AFleetStartsASeaControlOutOfThePlayersLists()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        int orders = sim.State.AdmiraltyOrders.Count, operations = sim.State.Operations.Count, points = sim.State.PointsOf("blue"), lines = sim.State.Messages.Count, renown = sim.State.RenownOf("blue");
        HeldOperation held = Started(sim);
        Assert.True(held.HolderId == North(sim).Id && held.Operation.Template == OperationTemplate.SeaControl, $"Sea Control by 7th Fleet North ({held.Operation.Template})");
        Assert.True(held.Phases.Count >= 2 && held.Phase.Kind == OrderKind.Barrier && held.Phase.Status == OrderStatus.Active, $"its barrier under way ({held.Phase?.Kind})");
        Assert.True(sim.State.Sectors.SectorAt(held.Phase.Area) is string s && tree.SectorNode(s) is CommandNode n && tree.FleetOf(n) == North(sim), "on its own waters");
        Assert.True(held.Operation.Status == OrderStatus.Active && !string.IsNullOrEmpty(held.Operation.Name), "named, under way");
        Assert.True(sim.State.AdmiraltyOrders.Count == orders && sim.State.Operations.Count == operations, "nothing in the Admiralty's lists");
        Assert.True(sim.State.PointsOf("blue") == points && sim.State.RenownOf("blue") == renown, "paid nothing");
        Assert.True(sim.State.Messages.Count == lines, "nothing told at once");
        Assert.True(North(sim).Report.Any(r => r.Contains(held.Operation.Name)), "in its sitrep's report");
    }

    // With no fleet released, nothing at all: no operation, no id, no name used.
    public static void NothingWithAllUnderDirectControl()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        int ids = sim.State.NextId();
        Round(sim);
        Assert.True(tree.Held.Count == 0 && tree.HeldNames == 0 && tree.HeldTurn == 0, "nothing started");
        Assert.True(sim.State.NextId() == ids + 1, "no id drawn");
    }

    // One a fleet; the next waits 48 h from the last's end; a fleet on Defend, or its target's sector on Defend, starts none.
    public static void OneAFleetAndItsWait()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = North(sim);
        Automate(sim, fleet);
        HeldOperation held = Started(sim);
        Round(sim);
        Assert.True(tree.Held.Count == 1, "not two for one fleet");
        tree.Set(fleet, Automation.Manual);
        tree.Sync(sim.State);
        Round(sim);
        Assert.True(tree.Held.Count == 0 && held.Operation.Status == OrderStatus.Cancelled, $"under direct control: over ({tree.Held.Count}, {held.Operation.Status})");
        Assert.True(fleet.NextOperation == sim.State.Now.AddHours(Admiralty.HeldCooldownHours), "its wait begun");
        Automate(sim, fleet);
        Round(sim);
        Assert.True(tree.Held.Count == 0, "not within 48 h");
        fleet.NextOperation = sim.State.Now;
        // ((Its stance set by the player: a default is a default, but Defend is his order.))
        fleet.Steering.Stance = Stance.Defend;
        CommandTree.PlayerSteers(fleet, CommandRules.StanceKey);
        tree.Sync(sim.State);
        Round(sim);
        Assert.True(tree.Held.Count == 0, "a fleet on Defend starts none");

        CampaignSim other = World();
        CommandTree tree2 = other.State.Command;
        CommandNode north2 = North(other);
        foreach (CommandNode r in tree2.SectorsOf(north2))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        Automate(other, north2);
        Round(other);
        Assert.True(tree2.Held.Count == 0, "no target in a sector on Defend");
    }

    // No more than five running at once, whatever the number of fleets.
    public static void FiveAtMost()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        for (int i = 0; i < Admiralty.MaxHeldOperations; i++)
            tree.Held.Add(new HeldOperation { HolderId = North(sim).Id, Operation = new AdmiraltyOperation { Id = 900 + i, Name = "X" }, Phases = { new AdmiraltyOrder { Status = OrderStatus.Active, Deadline = sim.State.Now.AddDays(9), Kind = OrderKind.Barrier, Required = 24, Title = "X phase 1: hold", Area = new GeoPoint(0, 0), AreaNm = 1 } } });
        tree.HeldTurn = 0;
        // (At the limit no fleet is even looked at: the turn doesn't move.)
        Round(sim);
        Assert.True(tree.Held.Count == Admiralty.MaxHeldOperations && tree.HeldTurn == 0, $"not looked for at the limit ({tree.Held.Count}, {tree.HeldTurn})");
        // (One done: the next look happens.)
        tree.Held.RemoveAt(0);
        Round(sim);
        Assert.True(tree.HeldTurn == 1, $"looked for below the limit ({tree.HeldTurn})");
    }

    // A port the player has an order on is left to him, and another fleet's is not taken twice.
    public static void APortAlreadyAboutIsLeftAlone()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation first = Started(sim);
        string port = first.Phases.First(p => p.BaseId != null).BaseId;

        CampaignSim other = World();
        CommandTree tree2 = other.State.Command;
        Automate(other, North(other));
        other.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = other.State.NextId(), SideId = "blue", Kind = OrderKind.Blockade, BaseId = port, Status = OrderStatus.Active, Deadline = other.State.Now.AddDays(4) });
        Round(other);
        Assert.True(tree2.Held.All(h => h.Phases.All(p => p.BaseId != port)), "not the port the player is about");

        // (Another fleet's operation on it: the first's left running under another fleet, this one looks again and takes another or none.)
        CampaignSim third = World();
        CommandTree tree3 = third.State.Command;
        CommandNode north = North(third), south = tree3.FleetNode("7th_fleet_south");
        Automate(third, north);
        Automate(third, south);
        tree3.HeldTurn = 0;
        Round(third);
        Assert.True(tree3.Held.Count == 1 && tree3.Held[0].HolderId == north.Id, "(north first)");
        string taken = tree3.Held[0].Phases.First(p => p.BaseId != null).BaseId;
        tree3.Held[0].HolderId = south.Id;
        tree3.HeldTurn = 0;
        Round(third);
        Assert.True(tree3.Held.Where(h => h.HolderId == north.Id).All(h => h.Phases.All(p => p.BaseId != taken)), "not the port another fleet's operation is on");
    }

    // A force another fleet's operation is after isn't taken twice.
    public static void AForceAlreadyAboutIsLeftAlone()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim), south = tree.FleetNode("7th_fleet_south");
        north.OperationsRun = 1;
        Automate(sim, north);
        Automate(sim, south);
        TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(sim, red, new GeoPoint(39.5, 134.5));
        tree.HeldTurn = 0;
        Round(sim);
        Assert.True(tree.Held.Count == 1 && tree.Held[0].Phase.TargetId == red.Id, "(a fleet action on it)");
        tree.Held[0].HolderId = south.Id;
        tree.HeldTurn = 0;
        north.OperationsRun = 1;
        Round(sim);
        Assert.True(tree.Held.Where(h => h.HolderId == north.Id).All(h => h.Phases.All(p => p.TargetId != red.Id)), "not the force another fleet's operation is after");
    }

    // Its waters are its own: never another fleet's, never a sector under direct control, none but a sector post's own side of him; every phase inside them.
    public static void AnOperationStaysOnItsFleetsWaters()
    {
        // (Only one sector eligible at a time: whatever comes lies wholly inside it.)
        CampaignSim first = World();
        List<string> ids = first.State.Command.SectorsOf(North(first)).Select(r => r.SectorId).ToList();
        int started = 0;
        foreach (string only in ids)
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            CommandNode north = North(sim);
            foreach (CommandNode r in tree.SectorsOf(north).Where(r => r.SectorId != only))
            {
                r.Steering.Stance = Stance.Defend;
                CommandTree.PlayerSteers(r, CommandRules.StanceKey);
            }
            Automate(sim, north);
            Round(sim);
            foreach (AdmiraltyOrder p in tree.Held.SelectMany(h => h.Phases))
                Assert.True(sim.State.Sectors.SectorAt(p.Area) == only, $"{p.Title} in {sim.State.Sectors.SectorAt(p.Area)}, only {only} eligible");
            started += tree.Held.Count;
        }
        Assert.True(started > 0, "(some sector's operation to check)");

        // (A sector left under his direct control, the fleet released: no operation there, and no ship sent to one.)
        CampaignSim manual = World();
        CommandTree tree2 = manual.State.Command;
        CommandNode north2 = North(manual);
        Automate(manual, north2);
        foreach (CommandNode r in tree2.SectorsOf(north2))
        {
            tree2.Set(r, Automation.Manual);
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        tree2.Set(tree2.SectorNode("sea_of_japan"), Automation.Automatic);
        tree2.Sync(manual.State);
        Round(manual);
        foreach (AdmiraltyOrder p in tree2.Held.SelectMany(h => h.Phases))
            Assert.True(manual.State.Sectors.SectorAt(p.Area) == "sea_of_japan", $"{p.Title}: not in a sector under direct control");

        // (A Career sector post: the fleet above him stays out of his sector.)
        CampaignSim post = World();
        CommandTree tree3 = post.State.Command;
        post.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(post.State, tree3.SectorNode("sea_of_japan"), tell: false) == null, "(his post)");
        tree3.Sync(post.State);
        Automate(post, North(post));
        Round(post);
        Assert.True(tree3.Held.SelectMany(h => h.Phases).All(p => post.State.Sectors.SectorAt(p.Area) != "sea_of_japan"), "not his sector");
        Assert.True(tree3.Held.Count > 0, "(another sector's)");

        // (A force in another fleet's waters: no fleet action.)
        CampaignSim away = World();
        CommandTree tree4 = away.State.Command;
        CommandNode north4 = North(away);
        north4.OperationsRun = 1;
        Automate(away, north4);
        TaskForce red = away.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(away, red, new GeoPoint(15.0, 145.0));
        Assert.True(!tree4.SectorsOf(north4).Any(r => r.SectorId == away.State.Sectors.SectorAt(red.Position)), "(outside its waters)");
        Round(away);
        Assert.True(tree4.Held.All(h => h.Operation.Template != OperationTemplate.FleetAction), "no fleet action on a force outside its waters");
    }

    // A raid on his shipping (a lane into the port): counted in hours a group is on the lanes, submarines too; a port no lane runs into drops the phase.
    public static void ARaidCountsHoursOnTheLanes()
    {
        CampaignSim sim = World(lanes: true);
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        AdmiraltyOrder raid = held.Phases.FirstOrDefault(p => p.Kind == OrderKind.Interdict && p.OnLanes);
        Assert.True(raid != null, $"(a raid phase, with a lane into the port: {string.Join(", ", held.Phases.Select(p => p.Kind))})");
        TaskForce three = Group(sim, "DESRON 15");
        AtSeaAt(sim, three, held.Phase.Area);
        Round(sim, 26);
        Assert.True(held.Phase == raid && raid.Status == OrderStatus.Active && raid.Required == (int)Admiralty.HeldRaidHours, $"the raid under way ({held.Phase?.Kind})");
        // (The group that held the barrier is sent far off the lanes.)
        three.Position = new GeoPoint(15, 145);
        double before = raid.Progress;
        Round(sim, 5);
        Assert.True(raid.Progress == before, $"no group on the lanes: nothing counted ({raid.Progress})");
        TaskForce boats = Group(sim, "Submarine Flotilla 1");
        AtSeaAt(sim, boats, raid.Area);
        Round(sim, 5);
        Assert.True(raid.Progress > before, "a boat on the lanes counts");
        // (The next one begun at once when it is full.)
        Round(sim, 30);
        Assert.True(held.Phase != raid && raid.Status == OrderStatus.Completed, $"its 24 h done ({raid.Status})");

        // (No lane into the port: the phase dropped, the next begun.)
        CampaignSim other = World(lanes: true);
        CommandTree tree2 = other.State.Command;
        Automate(other, North(other));
        HeldOperation held2 = Started(other);
        AdmiraltyOrder raid2 = held2.Phases.First(p => p.Kind == OrderKind.Interdict && p.OnLanes);
        other.Lanes.Network.Lanes.RemoveAll(l => l.ToId == raid2.BaseId);
        TaskForce three2 = Group(other, "DESRON 15");
        AtSeaAt(other, three2, held2.Phase.Area);
        Round(other, 26);
        Assert.True(raid2.Status == OrderStatus.Cancelled && held2.Phase.Kind == OrderKind.Blockade, $"moot: dropped ({raid2.Status}, {held2.Phase?.Kind})");
    }

    // A fleet action's target merged into another group is followed by the hulls, the operation going on.
    public static void AFleetActionFollowsItsHulls()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        north.OperationsRun = 1;
        Automate(sim, north);
        TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(sim, red, new GeoPoint(39.5, 134.5));
        HeldOperation held = Started(sim);
        TaskForce minsk = Group(sim, "Minsk Group");
        AtSeaAt(sim, minsk, new GeoPoint(39.5, 134.0));
        minsk.Ships.AddRange(red.Ships);
        sim.State.TaskForces.Remove(red);
        Round(sim);
        Assert.True(tree.Held.Count == 1 && held.Phase.TargetId == minsk.Id && held.Phase.Status == OrderStatus.Active, $"followed ({held.Phase?.TargetId}, {held.Operation.Status})");
    }

    // A fleet action's hunters follow him while he is seen.
    public static void AHuntFollowsTheForce()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        north.OperationsRun = 1;
        Automate(sim, north);
        TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(sim, red, new GeoPoint(39.5, 134.5));
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        // ((1.0.5, A4) Not CVBG Kitty Hawk: a carrier group 40 nm off red neither hunts nor guards against him, she keeps 150 nm off.)
        var mine = new[] { Group(sim, "Escort Flotilla 2"), Group(sim, "Escort Flotilla 3") };
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && !mine.Contains(t) && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in mine)
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            AtSeaAt(sim, t, GeoPoint.Offset(red.Position, 90, 40));
        }
        sim.AI.CommandNow();
        CommandNode hunter = tree.Children(sector).First(n => n.Job?.StartsWith($"op:{held.Operation.Id}") == true);
        GeoPoint box = hunter.Work.Point;
        red.Position = GeoPoint.Offset(red.Position, 200, Commander.InterceptBoxNm);
        Round(sim);
        sim.AI.CommandNow();
        Assert.True(GeoPoint.DistanceNm(hunter.Work.Point, box) > Commander.InterceptBoxNm / 2, $"its box follows him ({GeoPoint.DistanceNm(hunter.Work.Point, box):0} nm)");
    }

    // Unseen under the fog, the phase stays on what the side last knew: no following a ship nobody sees.
    public static void AHiddenForceIsNotTracked()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        north.OperationsRun = 1;
        Automate(sim, north);
        TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(sim, red, new GeoPoint(39.5, 134.5));
        HeldOperation held = Started(sim);
        GeoPoint where = held.Phase.Area;
        sim.State.Definition.fogOfWar = true;
        try
        {
            sim.State.IntelOf("blue").Contacts.Remove(red.Id);
            red.Position = GeoPoint.Offset(red.Position, 90, 200);
            Round(sim);
            Assert.True(GeoPoint.DistanceNm(held.Phase.Area, where) < 0.01, "the fog respected");
        }
        finally
        {
            sim.State.Definition.fogOfWar = false;
        }
    }

    // A slot closing while the phase goes on is let go ((1.0.5, A2; the rule sheet, rule 3: "a job is taken back as soon as its reason is
    // gone (was 12 h)") at once; it waited RetaskHours, 12 h, before and this test asserted it); the phase over, its groups are free at once.
    public static void AHoldsGroupsStandDownByTheRule()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        HeldOperation held = TwoManned(sim, out CommandNode sector, out List<TaskForce> ours, out CommandNode second);
        // (The first group grows to 3 warships: the second slot isn't wanted any more; let go at the next round.)
        ours[0].Ships.AddRange(ours[1].Ships.Take(1));
        sim.AI.CommandNow();
        Assert.True(second.Job?.StartsWith("op:") != true, $"released at once ({second.Job})");

        // (The phase over: free the same round.)
        HeldOperation held2 = TwoManned(sim = World(), out sector, out ours, out second);
        tree = sim.State.Command;
        CommandNode first = NodeOf(sim, ours[0]);
        foreach (TaskForce t in ours)
            t.Position = held2.Phase.Area;
        Round(sim, 40);
        Assert.True(held2.Phases[0].Status == OrderStatus.Completed, "(phase over)");
        sim.AI.CommandNow();
        Assert.True(first.Job?.StartsWith($"op:{held2.Operation.Id}:1:") != true, $"free at once ({first.Job})");
    }

    // A started operation with two groups on its hold's two first slots.
    private static HeldOperation TwoManned(CampaignSim sim, out CommandNode sector, out List<TaskForce> ours, out CommandNode second)
    {
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        sector = tree.SectorAt(sim.State, held.Phase.Area);
        ours = new List<TaskForce> { Group(sim, "DESRON 15"), Group(sim, "Escort Flotilla 3") };
        CommandNode here = sector;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == here).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in ours)
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
            while (t.Ships.Count > 2)
                t.Ships.RemoveAt(t.Ships.Count - 1);
            AtSeaAt(sim, t, GeoPoint.Offset(held.Phase.Area, 90, 30));
        }
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        Assert.True(tree.Children(sector).Count(n => n.Job?.StartsWith($"op:{held.Operation.Id}") == true) == 2, "(two groups manned)");
        second = tree.Children(sector).First(n => n.Job?.EndsWith(":1") == true);
        return held;
    }

    // Rank: a cover before a phase's job, a phase's job before an intercept.
    public static void APhaseRanksBetweenACoverAndAnIntercept()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        TaskForce landing = Group(sim, "ARG Tarawa"), first = Group(sim, "DESRON 15"), second = Group(sim, "Escort Flotilla 3"), third = Group(sim, "Escort Flotilla 2");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in new[] { landing, first })
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
            AtSeaAt(sim, t, GeoPoint.Offset(held.Phase.Area, 90, 30));
        }
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing.Position };
        tree.Set(NodeOf(sim, landing), Automation.Manual);
        // (One group for the cover and the phase: the cover.)
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, first).Job == $"coverlanding:{landing.Id}", $"the cover first ({NodeOf(sim, first).Job})");

        // (A one-ship enemy, near a port of ours: a guard, then the phase, ahead of the intercept: three groups for four jobs.)
        foreach (TaskForce t in new[] { second, third })
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
            AtSeaAt(sim, t, GeoPoint.Offset(held.Phase.Area, 90, 30));
        }
        TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(sim, red, GeoPoint.Offset(held.Phase.Area, 270, 30));
        while (red.Ships.Count > 1)
            red.Ships.RemoveAt(red.Ships.Count - 1);
        sim.AI.CommandNow();
        List<string> jobs = new[] { first, second, third }.Select(t => NodeOf(sim, t).Job).ToList();
        Assert.True(jobs.Any(j => j?.StartsWith($"op:{held.Operation.Id}") == true) && !jobs.Any(j => j?.StartsWith("intercept:") == true), $"the phase, not the intercept ({string.Join(", ", jobs)})");
    }

    // A phase in the sector of a Career post shows as his free standing order, and no job is given to his group.
    public static void APhaseIsFreeGuidanceToHisPostBelowItsFleet()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        sim.State.Mode = CampaignMode.Career;
        TaskForce mine = Group(sim, "Escort Flotilla 3");
        Assert.True(Career.SetPlayerNode(sim.State, NodeOf(sim, mine), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        tree.AssignToSector(sim.State, mine.Id, sector.SectorId);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t != mine && t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        AtSeaAt(sim, mine, GeoPoint.Offset(held.Phase.Area, 90, 30));
        sim.AI.CommandNow();
        CommandNode post = NodeOf(sim, mine);
        Assert.True(post.StandingJob?.StartsWith($"op:{held.Operation.Id}") == true, $"as free guidance ({post.StandingJob})");
        Assert.True(post.Job?.StartsWith("op:") != true, "and not as his work");
    }

    // A phase under way is work for the sector it lies in: a free warship group patrols it, kept in a 20 nm box inside the phase's area.
    public static void APhaseIsItsSectorsWork()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        TaskForce mine = Group(sim, "Escort Flotilla 3");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t != mine && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, mine.Id, sector.SectorId);
        NodeOf(sim, mine).Work = null;
        AtSeaAt(sim, mine, GeoPoint.Offset(held.Phase.Area, 90, 30));
        sim.AI.CommandNow();
        CommandNode node = NodeOf(sim, mine);
        Assert.True(node.Job == $"op:{held.Operation.Id}:{held.Phase.Phase}:0" && node.TaskedBy == sector.Id, $"its sector gives it ({node.Job})");
        Assert.True(node.Work?.Kind == MissionKind.Patrol && node.Work.AreaNm == Missions.Sizes.Min(), $"a patrol in the smallest box ({node.Work?.Kind}, {node.Work?.AreaNm})");
        Assert.True(GeoPoint.DistanceNm(node.Work.Point, held.Phase.Area) < held.Phase.AreaNm, "inside the phase's area");
        Assert.True(node.Doing.Contains(held.Operation.Name), $"its Doing names it ({node.Doing})");
    }

    // A submarine group doesn't hold an area.
    public static void BoatsDoNotHold()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        TaskForce boats = Group(sim, "Submarine Flotilla 1");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, boats.Id, sector.SectorId);
        AtSeaAt(sim, boats, GeoPoint.Offset(held.Phase.Area, 90, 30));
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, boats).Job?.StartsWith("op:") != true, $"not a hold's ({NodeOf(sim, boats).Job})");
    }

    // A hold takes as many groups as make up its 3 warships, one a round, and a phase held its 24 h goes to the next.
    public static void AHoldIsMannedThenCounted()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        HeldOperation held = Started(sim);
        AdmiraltyOrder barrier = held.Phase;
        CommandNode sector = tree.SectorAt(sim.State, barrier.Area);
        var ships = new List<TaskForce> { Group(sim, "DESRON 15"), Group(sim, "Escort Flotilla 3"), Group(sim, "Escort Flotilla 2") };
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in ships)
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
            while (t.Ships.Count > 2)
                t.Ships.RemoveAt(t.Ships.Count - 1);
            AtSeaAt(sim, t, GeoPoint.Offset(barrier.Area, 90, 30));
        }
        sim.AI.CommandNow();
        int Tasked() => tree.Children(sector).Count(n => n.Job?.StartsWith($"op:{held.Operation.Id}") == true);
        Assert.True(Tasked() == 1, $"one group the first round ({Tasked()})");
        sim.AI.CommandNow();
        Assert.True(Tasked() == 2, $"a second, its 3 warships not yet ({Tasked()})");
        sim.AI.CommandNow();
        Assert.True(Tasked() == 2, $"no third once 3 warships are found ({Tasked()})");

        // (Fewer than 3 there: its hours don't run.)
        foreach (TaskForce t in ships)
            t.Position = GeoPoint.Offset(barrier.Area, 90, 300);
        Round(sim, 25);
        Assert.True(barrier.Progress == 0 && held.Phase == barrier, $"not held with no one there ({barrier.Progress})");
        // (Three there: 24 h held, the next phase begins, its groups free at once.)
        foreach (TaskForce t in ships.Take(2))
            t.Position = barrier.Area;
        Round(sim, 25);
        Assert.True(barrier.Status == OrderStatus.Completed && held.Phase != barrier && held.Phase.Status == OrderStatus.Active, $"phase over, the next begun ({barrier.Status}, {held.Phase?.Kind})");
        Assert.True(north.Report.Any(r => r.Contains(held.Operation.Name) && r.Contains("begun")), "its fleet reports it");
    }

    // The last phase done: over, accomplished, its fleet's wait begun, no pay. A deadline passed fails it, the same quietly.
    public static void AnOperationEndsAndFails()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        HeldOperation held = Started(sim);
        TaskForce three = Group(sim, "DESRON 15");
        AtSeaAt(sim, three, held.Phase.Area);
        int points = sim.State.PointsOf("blue");
        for (int i = 0; i < held.Phases.Count && tree.Held.Count > 0; i++)
        {
            three.Position = held.Phase.Area;
            Round(sim, 40);
        }
        Assert.True(tree.Held.Count == 0 && held.Operation.Status == OrderStatus.Completed, $"accomplished ({tree.Held.Count}, {held.Operation.Status})");
        Assert.True(north.NextOperation == sim.State.Now.AddHours(Admiralty.HeldCooldownHours), "its wait begun");
        Assert.True(sim.State.PointsOf("blue") == points, "no pay");
        Assert.True(north.Report.Any(r => r.Contains("accomplished")), "reported");

        CampaignSim other = World();
        CommandTree tree2 = other.State.Command;
        Automate(other, North(other));
        HeldOperation doomed = Started(other);
        other.State.Now = doomed.Phase.Deadline.AddMinutes(1);
        Round(other);
        Assert.True(tree2.Held.Count == 0 && doomed.Operation.Status == OrderStatus.Failed, $"its deadline passed: failed ({doomed.Operation.Status})");
    }

    // A phase's sector without its warships: the fleet moves a task force there, from a quiet sector, the threatened sector's need added to it.
    public static void TheFleetMovesShipsToAPhase()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        CommandNode quiet = tree.SectorsOf(north).First(r => r != sector);
        foreach (TaskForce t in new[] { Group(sim, "DESRON 15"), Group(sim, "Escort Flotilla 2") })
        {
            tree.AssignToSector(sim.State, t.Id, quiet.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
        }
        sim.AI.CommandNow();
        Assert.True(tree.Children(sector).Any(n => n.Level == CommandLevel.TaskForce), "a task force moved into the phase's sector");
        Assert.True(north.LastMove == sim.State.Now, "its move counted");
        Assert.True(north.Report.Any(r => r.Contains(sector.Commander)), $"reported ({string.Join("; ", north.Report)})");
    }

    // A fleet action against a force seen in its waters: a hunt where it is, the capital ships sunk ending it.
    public static void AFleetActionHuntsASeenForce()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        north.OperationsRun = 1;
        Automate(sim, north);
        TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(red);
        red.Position = new GeoPoint(39.5, 134.5);
        red.Route.Clear();
        red.LeavingPortUntil = default;
        Assert.True(red.Ships.Count >= Admiralty.MinSortieShips, "(a force big enough)");
        HeldOperation held = Started(sim);
        Assert.True(held.Operation.Template == OperationTemplate.FleetAction && held.Phase.Kind == OrderKind.FleetAction && held.Phase.TargetId == red.Id, $"a fleet action on it ({held.Operation.Template})");
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        // ((1.0.5, A4) Not CVBG Kitty Hawk: a carrier group 40 nm off red neither hunts nor guards against him, she keeps 150 nm off.)
        TaskForce mine = Group(sim, "Escort Flotilla 2"), mine2 = Group(sim, "Escort Flotilla 3");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t != mine && t != mine2 && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in new[] { mine, mine2 })
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            AtSeaAt(sim, t, GeoPoint.Offset(red.Position, 90, 40));
        }
        // (Red is near enough to a base to want a guard: the guard's group and the hunt's group each find one.)
        sim.AI.CommandNow();
        CommandNode node = tree.Children(sector).FirstOrDefault(n => n.Job?.StartsWith($"op:{held.Operation.Id}") == true);
        Assert.True(node != null && node.Work?.Kind == MissionKind.Hunt, $"its sector hunts it ({string.Join(", ", tree.Children(sector).Select(n => n.Job))})");
        foreach (int id in held.Phase.TargetHulls.ToList())
            red.Ships.RemoveAll(s => s.Id == id);
        Round(sim);
        Assert.True(tree.Held.Count == 0 && held.Operation.Status == OrderStatus.Completed, $"its capital ships sunk: done ({held.Operation.Status})");
    }

    // In Career, an operation of the fleet above him doesn't touch his post's group, nor count it.
    public static void HisPostsGroupIsLeftAlone()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        sim.State.Mode = CampaignMode.Career;
        TaskForce mine = Group(sim, "Escort Flotilla 3");
        Assert.True(Career.SetPlayerNode(sim.State, NodeOf(sim, mine), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        CommandNode sector = tree.SectorAt(sim.State, held.Phase.Area);
        tree.AssignToSector(sim.State, mine.Id, sector.SectorId);
        AtSeaAt(sim, mine, held.Phase.Area);
        AdmiraltyOrder phase = held.Phase;
        Round(sim, 30);
        Assert.True(phase.Progress == 0, $"his ships aren't counted ({phase.Progress})");
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, mine).Job?.StartsWith("op:") != true, "and aren't given it");
    }

    // A theatre post: its fleets, released, run operations as in Theatre Commander.
    public static void AtTheTheatrePostHisReleasedFleetsRunOperations()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        sim.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null, "(the theatre post)");
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        Assert.True(held.HolderId == North(sim).Id, "its fleet runs one");
    }

    // Career, a Captain whose task force is in the only eligible sector, with an operation of the fleet above him on it.
    private static (CampaignSim Sim, TaskForce Mine, HeldOperation Held, AdmiraltyOrder Phase) CaptainWithAPhase(string name = "Escort Flotilla 3", CommandLevel? up = null, bool lanes = false)
    {
        CampaignSim sim = World(lanes);
        CommandTree tree = sim.State.Command;
        sim.State.Mode = CampaignMode.Career;
        TaskForce mine = Group(sim, name);
        foreach (CommandNode r in tree.SectorsOf(North(sim)).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        tree.AssignToSector(sim.State, mine.Id, "sea_of_japan");
        AtSeaAt(sim, mine, new GeoPoint(38.0, 134.0));
        Assert.True(Career.SetPlayerNode(sim.State, up == CommandLevel.Sector ? tree.SectorNode("sea_of_japan") : NodeOf(sim, mine), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        Automate(sim, North(sim));
        Round(sim);
        Assert.True(tree.Held.Count == 1, "(its operation)");
        return (sim, mine, tree.Held[0], tree.Held[0].Phase);
    }

    // A phase of the fleet above him in his sector, within his means: his own order, under way for a Captain, signed by his superior, no pay of the side's, a line on its paper.
    public static void APhaseReachesHisPostAsAnOrder()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase();
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held.Operation.Id);
        Assert.True(phase.PlayerOrderId == order.Id && order.Status == OrderStatus.Active && order.Kind == phase.Kind, $"his, under way ({order.Status})");
        Assert.True(order.RewardPoints == 0 && order.RewardRenown == 0 && order.PenaltyRenown == 0, "no pay for the side");
        string paper = OrderBriefing.Of(sim, order).Text();
        Assert.True(paper.Contains($"Part of Operation {held.Operation.Name}, 7th Fleet North.") && paper.Contains("the fleet's operation fails"), paper);
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Orders from")), "told as his orders are");
        // (The fleet sends no one else for it.)
        CommandTree tree = sim.State.Command;
        TaskForce other = Group(sim, "Escort Flotilla 2");
        tree.AssignToSector(sim.State, other.Id, "sea_of_japan");
        AtSeaAt(sim, other, GeoPoint.Offset(phase.Area, 90, 30));
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, other).Job?.StartsWith("op:") != true, $"no other ships for it ({NodeOf(sim, other).Job})");
    }

    // His order carried out: the operation goes on. Failed: it fails. Withdrawn: the fleet's own ships take it on, its raid counted as theirs.
    public static void HisOrderDecidesThePhase()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase();
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held.Operation.Id);
        order.Status = OrderStatus.Completed;
        Round(sim);
        Assert.True(phase.Status == OrderStatus.Completed && held.Phase != phase, $"done: the next begins ({phase.Status})");

        var (sim2, mine2, held2, phase2) = CaptainWithAPhase();
        AdmiraltyOrder order2 = sim2.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held2.Operation.Id);
        order2.Status = OrderStatus.Failed;
        Round(sim2);
        Assert.True(!sim2.State.Command.Held.Contains(held2) && held2.Operation.Status == OrderStatus.Failed, $"failed: the operation fails ({held2.Operation.Status})");

        var (sim3, mine3, held3, phase3) = CaptainWithAPhase();
        AdmiraltyOrder order3 = sim3.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held3.Operation.Id);
        order3.Status = OrderStatus.Cancelled;
        Round(sim3);
        Assert.True(phase3.PlayerOrderId == 0 && phase3.Status == OrderStatus.Active && sim3.State.Command.Held.Contains(held3), "withdrawn: the fleet's own ships to do it");
    }

    // His order pays as any of his orders: failing it at its deadline costs promotion points and fails the operation; carried out, +10.
    public static void HisOrderPaysAsAnOrder()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase();
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held.Operation.Id);
        int points = sim.State.PointsOf("blue");
        order.Deadline = sim.State.Now.AddMinutes(-1);
        sim.Admiralty.Update(0);
        Assert.True(order.Status == OrderStatus.Failed, $"(failed: {order.Status})");
        Assert.True(sim.State.Service.Events.Any(e => e.Points == -Admiralty.OrderPoints), "-10 promotion points");
        Round(sim);
        Assert.True(!sim.State.Command.Held.Contains(held) && held.Operation.Status == OrderStatus.Failed && sim.State.PointsOf("blue") == points, "the operation fails, nothing paid");

        var (sim2, mine2, held2, phase2) = CaptainWithAPhase();
        AdmiraltyOrder order2 = sim2.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held2.Operation.Id);
        order2.Progress = order2.Required;
        int before = sim2.State.PointsOf("blue");
        sim2.Admiralty.Update(0);
        Assert.True(order2.Status == OrderStatus.Completed && sim2.State.Service.Events.Any(e => e.Points == Admiralty.OrderPoints), "+10 promotion points");
        Assert.True(sim2.State.PointsOf("blue") == before && sim2.State.Messages.Any(m => m.Text.StartsWith("Order carried out") && !m.Text.Contains("+0 points")), "no side's points, and not said");
        Round(sim2);
        Assert.True(phase2.Status == OrderStatus.Completed && held2.Phase != phase2, "the operation goes on");
    }

    // A raid given to him stays in tonnes on his order; withdrawn, the fleet's phase counts hours, from a fresh deadline.
    public static void ARaidGivenToHimKeepsItsTonnes()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase(lanes: true);
        AdmiraltyOrder raid = held.Phases.FirstOrDefault(p => p.Kind == OrderKind.Interdict && p.OnLanes);
        Assert.True(raid != null, "(a raid in the operation)");
        AdmiraltyOrder first = sim.State.AdmiraltyOrders.Single(o => o.HeldOperationId == held.Operation.Id);
        first.Status = OrderStatus.Completed;
        Round(sim);
        Assert.True(held.Phase == raid && raid.PlayerOrderId != 0, $"(the raid is his: {held.Phase?.Kind}, {raid.PlayerOrderId})");
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.Single(o => o.Id == raid.PlayerOrderId);
        Assert.True(order.OnLanes && order.Required == raid.Required && order.Required > (int)Admiralty.HeldRaidHours, $"in tonnes on his order ({order.Required})");
        sim.State.Now = sim.State.Now.AddHours(100);
        order.Status = OrderStatus.Cancelled;
        Round(sim);
        Assert.True(raid.PlayerOrderId == 0 && raid.Required == (int)Admiralty.HeldRaidHours, $"withdrawn: hours ({raid.Required})");
        Assert.True(raid.Deadline > sim.State.Now.AddHours(100), "and a fresh deadline for the fleet");
    }

    // While his order stands, the fleet waits and moves no ship towards it: at a sector post, offered, a round goes by and nothing changes.
    public static void WhileItIsHisTheFleetWaits()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase(up: CommandLevel.Sector);
        int id = phase.PlayerOrderId;
        CommandTree tree = sim.State.Command;
        Assert.True(sim.State.AdmiraltyOrders.Single(o => o.Id == id).Status == OrderStatus.Offered, "(offered)");
        Round(sim);
        Assert.True(phase.PlayerOrderId == id && phase.Status == OrderStatus.Active && tree.Held.Contains(held), "it waits while offered");

        // (A Captain's order under way: donors in another sector of the fleet stay where they are.)
        var (sim2, mine2, held2, phase2) = CaptainWithAPhase();
        CommandTree tree2 = sim2.State.Command;
        CommandNode north = North(sim2);
        CommandNode quiet = tree2.SectorsOf(north).First(r => r.SectorId != "sea_of_japan");
        foreach (TaskForce t in new[] { Group(sim2, "DESRON 15"), Group(sim2, "Escort Flotilla 2") })
        {
            tree2.AssignToSector(sim2.State, t.Id, quiet.SectorId);
            NodeOf(sim2, t).ReassignedAt = default;
        }
        north.LastMove = default;
        sim2.AI.CommandNow();
        Assert.True(north.LastMove == default, "no ship moved towards a phase that is his");
    }

    // Refused in his own sector: dropped, no failure, the refusal his -2.
    public static void RefusedInHisOwnSectorIsDropped()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase(up: CommandLevel.Sector);
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.Single(o => o.Id == phase.PlayerOrderId);
        Assert.True(sim.Admiralty.Decline(order) == null, "(declined)");
        Assert.True(sim.State.Service.Events.Any(e => e.Points == -Admiralty.OrderRefusedPoints), "-2 for refusing");
        Round(sim);
        Assert.True(phase.Status == OrderStatus.Cancelled && held.Operation.Status != OrderStatus.Failed, $"dropped, no failure ({phase.Status}, {held.Operation.Status})");
    }

    // A sector post that can't take a phase in his sector: the plan is passed over for another port, no operation started and called off.
    public static void APlanHeCannotTakeIsPassedOver()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        sim.State.Mode = CampaignMode.Career;
        CommandNode north = North(sim);
        // (Which sector does the fleet's first plan lie in? That one is his, with nothing to hold it.)
        CampaignSim probe = World();
        Automate(probe, North(probe));
        string first = probe.State.Sectors.SectorAt(Started(probe).Phases.First(p => p.BaseId != null).Area);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t))?.SectorId == first).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        Assert.True(Career.SetPlayerNode(sim.State, tree.SectorNode(first), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        Automate(sim, north);
        Round(sim);
        Assert.True(tree.HeldNames == 1 && tree.Held.Count == 1 && tree.Held[0].HolderId == north.Id, $"one operation started ({tree.HeldNames}, {tree.Held.Count})");
        Assert.True(tree.Held[0].Phases.All(p => sim.State.Sectors.SectorAt(p.Area) != first), "elsewhere than his sector");
    }

    // No room for it, or not within his means: free guidance on his standing order, no new order; the fleet's own ships do it.
    public static void AnOrderHeCannotTakeIsFreeGuidance()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        sim.State.Mode = CampaignMode.Career;
        TaskForce mine = Group(sim, "Escort Flotilla 3");
        foreach (CommandNode r in tree.SectorsOf(North(sim)).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        tree.AssignToSector(sim.State, mine.Id, "sea_of_japan");
        AtSeaAt(sim, mine, new GeoPoint(38.0, 134.0));
        Assert.True(Career.SetPlayerNode(sim.State, NodeOf(sim, mine), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        // (His one room taken.)
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Intercept, Status = OrderStatus.Active, Deadline = sim.State.Now.AddDays(1), Title = "x" });
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        Assert.True(held.Phase.PlayerOrderId == 0 && !sim.State.AdmiraltyOrders.Any(o => o.HeldOperationId != 0), "not given to him");
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, mine).StandingJob?.StartsWith($"op:{held.Operation.Id}") == true, $"free guidance ({NodeOf(sim, mine).StandingJob})");
    }

    // A phase in a sector post's own sector he can't take is dropped: nobody else's ships go there. A sector post that can: his order, offered.
    public static void InAPostsOwnSector()
    {
        var (sim, mine, held, phase) = CaptainWithAPhase(up: CommandLevel.Sector);
        CommandTree tree = sim.State.Command;
        Assert.True(tree.PlayerNode.Level == CommandLevel.Sector, "(a sector post)");
        Assert.True(phase.PlayerOrderId != 0 && sim.State.AdmiraltyOrders.Single(o => o.Id == phase.PlayerOrderId).Status == OrderStatus.Offered, "offered to him, a sector post may refuse");

        CampaignSim weak = World();
        CommandTree tree2 = weak.State.Command;
        weak.State.Mode = CampaignMode.Career;
        foreach (CommandNode r in tree2.SectorsOf(North(weak)).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        foreach (TaskForce t in weak.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree2.SectorOf(NodeOf(weak, t))?.SectorId == "sea_of_japan").ToList())
            tree2.AssignToSector(weak.State, t.Id, null);
        Assert.True(Career.SetPlayerNode(weak.State, tree2.SectorNode("sea_of_japan"), tell: false) == null, "(a sector post, nothing to hold with)");
        tree2.Sync(weak.State);
        Automate(weak, North(weak));
        Round(weak);
        // (Its only eligible sector is his and he can't take a thing there: no operation at all, not one begun and called off.)
        Assert.True(tree2.Held.Count == 0 && tree2.HeldNames == 0, $"nothing started ({tree2.Held.Count}, {tree2.HeldNames})");
    }

    // Career, the post away from the fleet in question; a landing group in its waters, the port's garrison aboard.
    private static CampaignSim CareerWithLanding(Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
            edit?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        sim.State.Mode = CampaignMode.Career;
        CommandTree tree = sim.State.Command;
        Assert.True(Career.SetPlayerNode(sim.State, NodeOf(sim, Group(sim, "CVBG Enterprise")), tell: false) == null, "(his post, in another fleet)");
        tree.Sync(sim.State);
        tree.AssignToSector(sim.State, Group(sim, "ARG Tarawa").Id, "sea_of_japan");
        return sim;
    }

    // In Career a fleet with a landing group may take a port: blockade first, then its group lands; it isn't a Theatre Commander's.
    public static void AFleetInCareerTakesAPort()
    {
        CampaignSim sim = CareerWithLanding();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        TaskForce arg = Group(sim, "ARG Tarawa");
        Assert.True(sim.Invasions.Battalions(arg) > 0, "(battalions aboard)");
        foreach (CommandNode r in tree.SectorsOf(north).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        // (Only north looks.)
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(north);
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == north.Id);
        Assert.True(held.Operation.Template == OperationTemplate.Amphibious, $"take a port ({held.Operation.Template})");
        Assert.True(held.Phases.Count == 2 && held.Phases[0].Kind == OrderKind.Blockade && held.Phases[1].Kind == OrderKind.CapturePort, string.Join(", ", held.Phases.Select(p => p.Kind)));
        AdmiraltyOrder capture = held.Phases[1];
        Assert.True(sim.State.Sectors.SectorAt(capture.Area) == "sea_of_japan", "on its own waters");
        // (Blockade done, the group sails: at sea at once, an Invade in hand, the phase's group set.)
        TaskForce three = Group(sim, "DESRON 15");
        sim.Orders.Sortie(three);
        three.Position = held.Phase.Area;
        three.Route.Clear();
        three.LeavingPortUntil = default;
        Round(sim, 26);
        Assert.True(held.Phase == capture, $"(the landing's turn: {held.Phase?.Kind})");
        AtSeaAt(sim, arg, new GeoPoint(38.5, 134.0));
        NodeOf(sim, arg).Work = null;
        sim.AI.CommandNow();
        Assert.True(capture.LandingGroupId == arg.Id && arg.Mission?.Kind == MissionKind.Invade && arg.Mission.BaseId == capture.BaseId, $"its group sent ({capture.LandingGroupId}, {arg.Mission?.Kind})");
        Assert.True(NodeOf(sim, arg).Job?.StartsWith($"op:{held.Operation.Id}") == true, "a job of the operation's");
        int points = sim.State.PointsOf("blue");
        // (Sent home meanwhile: its commander takes it up again.)
        arg.Mission = null;
        Assert.True(Commander.Retake(new AiContext { State = sim.State, Missions = sim.Missions }, arg, NodeOf(sim, arg).Work) == null, "the landing taken up again");
        // (The port is taken: done, nothing paid.)
        sim.State.BaseOwner[capture.BaseId] = "blue";
        Round(sim);
        Assert.True(held.Operation.Status == OrderStatus.Completed && !tree.Held.Contains(held), $"done ({held.Operation.Status})");
        Assert.True(sim.State.PointsOf("blue") == points, "no pay");
    }

    // A landing group with fewer battalions than the port's garrison doesn't try it.
    public static void ALandingNeedsThePortsGarrison()
    {
        CampaignSim sim = CareerWithLanding();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        TaskForce arg = Group(sim, "ARG Tarawa");
        // (Its lift cut to one small ship, one battalion.)
        arg.Ships.RemoveAll(s => s.UnitIni != "usn_lst_newport");
        Assert.True(sim.Invasions.Battalions(arg) < DynamicCampaignMod.Core.Data.PortAssaultTables.GarrisonBattalions(BaseKind.NavalBase, false), "(fewer than the garrison)");
        foreach (CommandNode r in tree.SectorsOf(north).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(north);
        Round(sim);
        Assert.True(!tree.Held.Any(h => h.HolderId == north.Id && h.Operation.Template == OperationTemplate.Amphibious), "no landing with too few battalions");
    }

    // A base of ours the enemy took comes first.
    public static void ARetakeComesFirst()
    {
        CampaignSim sim = CareerWithLanding();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        foreach (CommandNode r in tree.SectorsOf(north).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        BaseDefinition lost = sim.State.Base("niigata") ?? sim.State.Base("maizuru");
        sim.State.BaseOwner[lost.id] = "red";
        Assert.True(Invasions.WasOurs(lost, "blue"), "(a base of ours, lost)");
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(north);
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == north.Id);
        Assert.True(held.Phases.Last().BaseId == lost.id, $"the lost base first ({held.Phases.Last().BaseId})");
    }

    // Theatre Commander: no AI landings, whatever group lies about.
    public static void TheatreCommandersLandingsAreHis()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        tree.AssignToSector(sim.State, Group(sim, "ARG Tarawa").Id, "sea_of_japan");
        Automate(sim, North(sim));
        for (int i = 0; i < 2; i++)
        {
            Round(sim);
            North(sim).NextOperation = default;
            tree.Held.Clear();
        }
        Assert.True(tree.HeldNames > 0 && tree.Held.Count == 0, "(looked at twice)");
        North(sim).OperationsRun = 0;
        Round(sim);
        Assert.True(tree.Held.All(h => h.Operation.Template != OperationTemplate.Amphibious), "no landing of the AI's own");
    }

    // The war plan: come due, the theatre's commander takes it with any fleet's free landing group, the entry marked; none free, it waits; his own capture order leaves it to him.
    public static void TheTheatreTakesTheWarPlan()
    {
        Action<CampaignDefinition> plan = c => c.warPlan = new List<WarPlanEntry>
        {
            new WarPlanEntry { side = "blue", name = "Maritime", target = "vladivostok", hours = 0, days = 4, points = 100, renown = 50, penalty = 10 },
        };
        CampaignSim sim = CareerWithLanding(plan);
        CommandTree tree = sim.State.Command;
        TaskForce arg = Group(sim, "ARG Tarawa");
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == tree.Root.Id);
        Assert.True(held.Phase.Kind == OrderKind.CapturePort && held.Phase.BaseId == "vladivostok" && sim.State.WarPlanDealtWith.Contains(sim.State.Definition.warPlan[0].Key), "taken in hand, marked");
        AtSeaAt(sim, arg, new GeoPoint(38.5, 134.0));
        sim.AI.CommandNow();
        Assert.True(held.Phase.LandingGroupId == arg.Id && arg.Mission?.Kind == MissionKind.Invade, "its landing group sent");

        // (No free landing group: not marked, looked at again.)
        CampaignSim none = CareerWithLanding(plan);
        CommandTree tree2 = none.State.Command;
        foreach (TaskForce t in none.State.TaskForces.Where(t => t.SideId == "blue" && none.Invasions.Battalions(t) > 0).ToList())
            none.State.TaskForces.Remove(t);
        tree2.Sync(none.State);
        Round(none);
        Assert.True(!tree2.Held.Any(h => h.HolderId == tree2.Root.Id) && !none.State.WarPlanDealtWith.Contains(none.State.Definition.warPlan[0].Key), "it waits");

        // (His own capture order on it: left to him.)
        CampaignSim his = CareerWithLanding(plan);
        CommandTree tree3 = his.State.Command;
        his.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = his.State.NextId(), SideId = "blue", Kind = OrderKind.CapturePort, BaseId = "vladivostok", Status = OrderStatus.Active, Deadline = his.State.Now.AddDays(4), Title = "x" });
        Round(his);
        Assert.True(!tree3.Held.Any(h => h.HolderId == tree3.Root.Id), "left to him");

        // (At the theatre post the plan is his: no AI taking it.)
        CampaignSim top = CareerWithLanding(plan);
        CommandTree tree4 = top.State.Command;
        Assert.True(Career.SetPlayerNode(top.State, tree4.Root, tell: false) == null, "(the theatre post)");
        tree4.Sync(top.State);
        Round(top);
        Assert.True(!tree4.Held.Any(h => h.HolderId == tree4.Root.Id), "the theatre post's plan is his");
    }

    // The garrison goes by the port's size: a depot needs 5, a naval base 3.
    public static void ALandingCountsTheGarrisonByThePortsSize()
    {
        CampaignSim sim = CareerWithLanding(c => c.Base("vladivostok").depot = true);
        CommandTree tree = sim.State.Command;
        TaskForce arg = Group(sim, "ARG Tarawa");
        BaseDefinition depot = sim.State.Base("vladivostok");
        arg.Ships.RemoveAll(s => s.UnitIni == "usn_lst_newport" || s.UnitIni == "usn_lpd_austin");
        Assert.True(sim.Invasions.Battalions(arg) == 3, $"(three battalions: {sim.Invasions.Battalions(arg)})");
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, tree.Root.Id, depot) == null, "a depot needs 5");
        depot.depot = false;
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, tree.Root.Id, depot) == arg, "a naval base 3");
    }

    // A landing group of his own post isn't used by another's landing, nor one of another fleet's.
    public static void LandingGroupsStayWithTheirCommanders()
    {
        CampaignSim sim = CareerWithLanding();
        CommandTree tree = sim.State.Command;
        TaskForce arg = Group(sim, "ARG Tarawa");
        BaseDefinition port = sim.State.Base("vladivostok");
        CommandNode north = North(sim), south = tree.FleetNode("7th_fleet_south");
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, north.Id, port) == arg, "(its own fleet's)");
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, south.Id, port) == null, "not another fleet's");
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, tree.Root.Id, port) == arg, "the theatre's: any");
        Assert.True(Career.SetPlayerNode(sim.State, NodeOf(sim, arg), tell: false) == null, "(his post now)");
        tree.Sync(sim.State);
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, tree.Root.Id, port) == null, "not his post's own");
    }

    // A landing group that has put its battalions ashore goes home; a landing goes from port too, and its order isn't released a day on (RetaskHours, gone in 1.0.5 A2).
    public static void ALandingGroupsWayOutAndHome()
    {
        CampaignSim sim = CareerWithLanding();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        TaskForce arg = Group(sim, "ARG Tarawa");
        foreach (CommandNode r in tree.SectorsOf(north).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(north);
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == north.Id);
        AdmiraltyOrder capture = held.Phases[1];
        Assert.True(capture.LandingGroupId == arg.Id, "(promised through the blockade)");
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, tree.Root.Id, sim.State.Base(capture.BaseId)) == null, "no other landing can have it meanwhile");
        TaskForce three = Group(sim, "DESRON 15");
        AtSeaAt(sim, three, held.Phase.Area);
        Round(sim, 26);
        Assert.True(held.Phase == capture, "(the landing's turn)");
        Assert.True(!arg.AtSea, "(in port)");
        sim.AI.CommandNow();
        CommandNode node = NodeOf(sim, arg);
        Assert.True(node.Work?.Kind == MissionKind.Invade && capture.LandingGroupId == arg.Id, $"its landing in hand from port ({node.Work?.Kind})");
        node.TaskedAt = sim.State.Now.AddHours(-24);
        sim.AI.CommandNow();
        Assert.True(node.Work?.Kind == MissionKind.Invade, "kept a day on");
        AtSeaAt(sim, arg, new GeoPoint(38.5, 134.0));
        node.Work = null;
        arg.Mission = null;
        foreach (Hull s in arg.Ships)
            sim.Invasions.SetEmpty(s);
        Assert.True(sim.Invasions.Battalions(arg) == 0, "(ashore)");
        sim.AI.CommandNow();
        Assert.True(tree.Memory.TaskOf(arg.Id) is ReturnTask, $"home to embark ({tree.Memory.TaskOf(arg.Id)?.GetType().Name})");
    }

    // An AI commander's landing raises no alert: a line in the feed only.
    public static void AnotherCommandersLandingIsNoCallToHim()
    {
        CampaignSim sim = CareerWithLanding();
        TaskForce arg = Group(sim, "ARG Tarawa");
        BaseDefinition port = sim.State.Base("fuzhou");
        AtSeaAt(sim, arg, GeoPoint.Offset(sim.State.Position(port), 90, 25));
        Assert.True(sim.Missions.Invade(arg, port) == null, "(under way)");
        Assert.True(!Career.Commands(sim.State, arg), "(not his)");
        DateTime until = sim.State.Now.AddHours(6);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.Messages.Count(m => m.Level == MessageLevel.Alert && m.Text.Contains(arg.Name)) == 0, "no alert to him");
    }

    // A port another's landing takes reaches him as a line, not a stop; one his own landing took stays a stop.
    public static void ACaptureByAnothersLandingStopsNothing()
    {
        CampaignSim sim = CareerWithLanding();
        TaskForce arg = Group(sim, "ARG Tarawa");
        BaseDefinition port = sim.State.Base("fuzhou");
        AtSeaAt(sim, arg, GeoPoint.Offset(sim.State.Position(port), 90, 10));
        arg.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = port.id, Point = sim.State.Position(port) };

        sim.Invasions.Capture(port, "blue", new List<GroundUnit>());
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains(port.name + " is ours") && m.Stop == FastForwardStop.LandingAshore), "no stop for another's capture");

        CampaignSim own = CareerWithLanding();
        TaskForce arg2 = Group(own, "ARG Tarawa");
        Assert.True(Career.SetPlayerNode(own.State, NodeOf(own, arg2), tell: false) == null, "(his post now)");
        own.State.Command.Sync(own.State);
        AtSeaAt(own, arg2, GeoPoint.Offset(own.State.Position(own.State.Base("fuzhou")), 90, 10));
        own.Invasions.Capture(own.State.Base("fuzhou"), "blue", new List<GroundUnit>());
        Assert.True(own.State.Messages.Any(m => m.Text.Contains("Fuzhou is ours") && m.Stop == FastForwardStop.LandingAshore), "his own stays a stop");
    }

    // A war-plan objective in his own sector waits, not lost.
    public static void TheWarPlanWaitsInHisSector()
    {
        Action<CampaignDefinition> plan = c => c.warPlan = new List<WarPlanEntry>
        {
            new WarPlanEntry { side = "blue", name = "Maritime", target = "vladivostok", hours = 0, days = 4, points = 100, renown = 50, penalty = 10 },
        };
        CampaignSim sim = CareerWithLanding(plan);
        CommandTree tree = sim.State.Command;
        // (A landing group free elsewhere: only his sector keeps the theatre from it.)
        tree.AssignToSector(sim.State, Group(sim, "ARG Tarawa").Id, "japan_pacific");
        Assert.True(Career.SetPlayerNode(sim.State, tree.SectorNode("sea_of_japan"), tell: false) == null, "(a sector post over it)");
        tree.Sync(sim.State);
        Assert.True(Admiralty.LandingFor(sim.State, sim.Invasions, tree, tree.Root.Id, sim.State.Base("vladivostok")) != null, "(a landing group could go)");
        Round(sim);
        Assert.True(!sim.State.WarPlanDealtWith.Contains(sim.State.Definition.warPlan[0].Key) && !tree.Held.Any(h => h.HolderId == tree.Root.Id), "it waits");
    }

    // Two entries due in one pass, one landing group: the second waits for one of its own.
    public static void OneLandingGroupOneObjective()
    {
        Action<CampaignDefinition> plan = c => c.warPlan = new List<WarPlanEntry>
        {
            new WarPlanEntry { side = "blue", name = "A", target = "vladivostok", hours = 0, days = 4, points = 100, renown = 50, penalty = 10 },
            new WarPlanEntry { side = "blue", name = "B", target = "korsakov", hours = 0, days = 4, points = 100, renown = 50, penalty = 10 },
        };
        CampaignSim sim = CareerWithLanding(plan);
        CommandTree tree = sim.State.Command;
        Round(sim);
        Assert.True(tree.Held.Count(h => h.HolderId == tree.Root.Id) == 1, $"one taken in hand ({tree.Held.Count(h => h.HolderId == tree.Root.Id)})");
        Assert.True(!sim.State.WarPlanDealtWith.Contains(sim.State.Definition.warPlan[1].Key), "the second waits");
    }

    // A held operation survives a save.
    public static void HeldOperationsAreSaved()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        HeldOperation held = Started(sim);
        held.Phase.Progress = 3;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "G9", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        CommandTree tree2 = loaded.Command;
        Assert.True(tree2.Held.Count == 1 && tree2.Held[0].Operation.Name == held.Operation.Name && tree2.Held[0].Phase.Progress == 3 && tree2.Held[0].HolderId == held.HolderId,
            $"kept ({tree2.Held.Count})");
        Assert.True(tree2.NextHeldId == tree.NextHeldId && tree2.HeldNames == tree.HeldNames && tree2.Node(held.HolderId).NextOperation == North(sim).NextOperation, "its counters kept");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }
}
