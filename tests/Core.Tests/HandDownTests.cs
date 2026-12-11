using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G9-5: "Hand to commander") The player's own operation carried out by a fleet or sector under him (Sim/AdmiraltyHanded):
// who can take it and the greyed reasons, one at a time; he pays or is paid as if he had done it; take back is free and at once; each phase kind gets a real order to a group;
// a Theatre Commander's landing through a hand-down; the rules of the sector's work; saves.
internal static class HandDownTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint SeaOfJapan = new GeoPoint(39.5, 134.5);

    // The test world with the real fleets and sectors, the staff quiet, no fleet about to start an operation of its own.
    private static CampaignSim World(bool lanes = false, Action<CampaignDefinition> edit = null, bool evenOdds = false)
    {
        CampaignSim sim = TestWorld.NewSim(evenOdds: evenOdds, edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
            if (lanes)
            {
                c.Base("yokosuka").depot = true;
                c.Base("sovetskaya_gavan").depot = true;
            }
            edit?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        sim.State.NextOperation = sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        foreach (CommandNode fleet in sim.State.Command.Fleets)
            fleet.NextOperation = sim.State.Now.AddDays(30);
        if (lanes)
            sim.Lanes.Update();
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static CommandNode North(CampaignSim sim) => sim.State.Command.FleetNode("7th_fleet_north");

    private static CommandNode SectorAt(CampaignSim sim, GeoPoint at) => sim.State.Command.SectorAt(sim.State, at);

    private static void Automate(CampaignSim sim, CommandNode node)
    {
        sim.State.Command.Set(node, Automation.Automatic);
        sim.State.Command.Sync(sim.State);
    }

    private static void AtSeaAt(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        sim.Orders.Sortie(t);
        t.PortId = null;
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    // An operation of the player's under way, its first phase begun.
    private static AdmiraltyOperation Running(CampaignSim sim, OperationTemplate template, params AdmiraltyOrder[] phases)
    {
        CampaignState state = sim.State;
        var operation = new AdmiraltyOperation
        {
            Id = state.NextId(), SideId = "blue", Name = "TRIDENT", Template = template, Status = OrderStatus.Active, Summary = "hold the sea.", Issued = state.Now, Offered = state.Now,
            BonusPoints = 80, BonusRenown = 60, PenaltyRenown = 40, Planned = true,
        };
        for (int i = 0; i < phases.Length; i++)
        {
            AdmiraltyOrder p = phases[i];
            p.Id = state.NextId();
            p.SideId = "blue";
            p.OperationId = operation.Id;
            p.Phase = i + 1;
            p.Status = i == 0 ? OrderStatus.Active : OrderStatus.Pending;
            p.Issued = state.Now;
            p.Deadline = state.Now.AddHours(p.DurationHours);
            state.AdmiraltyOrders.Add(p);
            operation.Phases.Add(p.Id);
        }
        state.Operations.Add(operation);
        return operation;
    }

    private static AdmiraltyOrder Hold(OrderKind kind, GeoPoint at, string baseId = null, string cell = null) => new AdmiraltyOrder
    {
        Kind = kind, Title = kind.ToString(), Briefing = "Hold.", DurationHours = 96, Area = at, AreaNm = 50, Required = 24, BaseId = baseId, CellId = cell, RewardPoints = 40, RewardRenown = 30,
    };

    // Only these groups of the sector over `at`, at sea 30 nm from it, its fleet on Automatic; the sector.
    private static CommandNode Manned(CampaignSim sim, GeoPoint at, params TaskForce[] groups)
    {
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        CommandNode sector = SectorAt(sim, at);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector && !groups.Contains(t)).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in groups)
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
            AtSeaAt(sim, t, GeoPoint.Offset(at, 90, 30));
        }
        return sector;
    }

    // Handed to its fleet, done or the test stops; the commanders' round run.
    private static void HandToNorth(CampaignSim sim, AdmiraltyOperation operation)
    {
        string refused = sim.Admiralty.HandDown(operation, North(sim).Id);
        Assert.True(refused == null, $"(handed down: {refused})");
        sim.AI.CommandNow();
    }

    private static CommandNode Tasked(CampaignSim sim, TaskForce group, AdmiraltyOperation operation)
    {
        CommandNode node = NodeOf(sim, group);
        Assert.True(node.Job?.StartsWith($"hand:{operation.Id}:") == true, $"(a job of the operation: {group.Name} has {node.Job ?? "none"})");
        return node;
    }

    private static string Retake(CampaignSim sim, TaskForce group, GroupMission work) => Commander.Retake(new AiContext { State = sim.State, Missions = sim.Missions }, group, work);

    // --- Who can take it ------------------------------------------------------------------------------------------------------

    // Theatre Commander hands to a fleet; one under direct control is greyed, and refused.
    public static void TheTheatreHandsToAFleet()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim), south = tree.FleetNode("7th_fleet_south");
        Automate(sim, north);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(sim.Admiralty.CanHandDown(operation), "the action is there");
        List<HandDownChoice> choices = sim.Admiralty.HandDownChoices(operation);
        Assert.True(choices.Count == tree.Fleets.Count() && choices.All(c => c.Node.Level == CommandLevel.Fleet), "its fleets");
        Assert.True(choices[0].Node == north && choices[0].Greyed == null, "those who can take it first");
        HandDownChoice direct = choices.Single(c => c.Node == south);
        Assert.True(direct.Greyed == "Under your direct control", $"greyed: {direct.Greyed}");
        Assert.True(sim.Admiralty.HandDown(operation, south.Id) == "Under your direct control" && operation.HandedTo == 0, "refused");
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) == null && operation.HandedTo == north.Id && operation.HandedAt == sim.State.Now, "handed down");
        Assert.True(!sim.Admiralty.CanHandDown(operation), "no second time");
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) != null, "refused a second time");
    }

    // A commander running his own, or holding another handed down, is greyed until it ends, one at a time.
    public static void ACommanderAlreadyBusyIsGreyed()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        var own = new HeldOperation { HolderId = north.Id, Operation = new AdmiraltyOperation { Id = 900, Name = "KESTREL" } };
        tree.Held.Add(own);
        Assert.True(sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == north).Greyed == "Running Operation KESTREL until it ends", "his own");
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) != null, "refused");
        tree.Held.Remove(own);
        AdmiraltyOperation other = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        other.Name = "GRANITE";
        Assert.True(sim.Admiralty.HandDown(other, north.Id) == null, "(the other handed down)");
        Assert.True(sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == north).Greyed == "Carrying out Operation GRANITE until it ends", "another handed down");
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) != null, "refused");
        // (Over, he can take it.)
        other.Status = OrderStatus.Completed;
        Assert.True(sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == north).Greyed == null, "free when it ends");
    }

    // A fleet post hands to a sector under it; a sector post has nobody to hand to.
    public static void AFleetPostHandsToASector()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        sim.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(sim.State, north, tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        List<HandDownChoice> choices = sim.Admiralty.HandDownChoices(operation);
        Assert.True(choices.Count == tree.SectorsOf(north).Count() && choices.All(c => c.Node.Level == CommandLevel.Sector), "its sectors");
        Assert.True(choices.All(c => c.Greyed == "Under your direct control"), "his direct control by default");
        CommandNode sector = SectorAt(sim, SeaOfJapan);
        tree.Set(sector, Automation.Automatic);
        Assert.True(sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == sector).Greyed == null, "released: he can take it");
        Assert.True(sim.Admiralty.HandDown(operation, sector.Id) == null && operation.HandedTo == sector.Id, "handed down");
        Assert.True(sim.Admiralty.HandDown(Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan)), tree.FleetNode("7th_fleet_south").Id) != null, "another fleet's is not his to hand to");

        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(a sector post)");
        tree.Sync(sim.State);
        AdmiraltyOperation below = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(!sim.Admiralty.CanHandDown(below) && sim.Admiralty.HandDownChoices(below).Count == 0, "nobody under a sector post");
    }

    // The staff's line: enough, too few, nothing; how many of his task forces can be there.
    public static void TheStaffReadsEachCommander()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(operation).First();
        // (Time for nothing further off to come.)
        phase.Deadline = sim.State.Now.AddHours(25);
        HandDownChoice Read() => sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == North(sim));
        while (desron.Ships.Count < 3)
            desron.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "Extra", UnitIni = desron.Ships[0].UnitIni, Fuel = 1 });
        HandDownChoice enough = Read();
        Assert.True(enough.Mark == HandDownMark.None && enough.InTime == 1 && enough.TaskForces > 0, $"enough: {enough.Estimate} ({enough.Mark}, {enough.InTime} of {enough.TaskForces})");
        Assert.True(enough.Estimate.Contains("Enough warships") && enough.Estimate.Contains("Sea of Japan"), enough.Estimate);
        while (desron.Ships.Count > 2)
            desron.Ships.RemoveAt(desron.Ships.Count - 1);
        HandDownChoice thin = Read();
        Assert.True(thin.Mark == HandDownMark.Thin && thin.Estimate == "One group can be there in time; the barrier needs 3 warships.", $"thin: {thin.Estimate}");
        desron.Position = new GeoPoint(30, 160);
        HandDownChoice none = Read();
        Assert.True(none.Mark == HandDownMark.Nothing && none.InTime == 0 && none.Estimate == "Nothing of his can be there before the deadline.", $"nothing: {none.Estimate}");
    }

    // --- He stays answerable --------------------------------------------------------------------------------------------------

    // Points, renown and war will as if he had done it himself. ((1.0.4, the statistics study's tuning: the war will penalty
    // diminished for operations failed by the AI, because they fail often) But for the war will
    // of one that fails in the commander's hands: 1 (WarWillDefinition.operationHandedFailed), not the 5 his own failure costs.)
    public static void HePaysAsIfHeHadDoneIt()
    {
        (int Points, int Renown, double Will, OrderStatus Status) Run(bool handed, Action<CampaignSim, AdmiraltyOperation> ending)
        {
            CampaignSim sim = World();
            sim.State.NewRules = true;
            sim.State.WarWill.Starts["blue"] = sim.State.WarWill.Starts["red"] = WarWill.Max;
            sim.State.WarWill.Will["blue"] = sim.State.WarWill.Will["red"] = 50;
            TaskForce desron = Group(sim, "DESRON 15");
            Manned(sim, SeaOfJapan, desron);
            while (desron.Ships.Count < 3)
                desron.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "Extra", UnitIni = desron.Ships[0].UnitIni, Fuel = 1 });
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
            if (handed)
                HandToNorth(sim, operation);
            int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue");
            double will = WarWill.Of(sim.State, "blue");
            ending(sim, operation);
            return (sim.State.PointsOf("blue") - points, sim.State.RenownOf("blue") - renown, WarWill.Of(sim.State, "blue") - will, operation.Status);
        }
        void Done(CampaignSim sim, AdmiraltyOperation operation)
        {
            TaskForce desron = Group(sim, "DESRON 15");
            desron.Position = sim.Admiralty.PhasesOf(operation).First().Area;
            desron.Mission = null;
            sim.Admiralty.Update(30);
        }
        void Late(CampaignSim sim, AdmiraltyOperation operation)
        {
            sim.Admiralty.PhasesOf(operation).First().Deadline = sim.State.Now.AddHours(-1);
            sim.Admiralty.Update(0.01);
        }
        void Called(CampaignSim sim, AdmiraltyOperation operation) => Assert.True(sim.Admiralty.CallOff(operation).Done, "(called off)");
        foreach (var (name, ending, status, renown) in new (string, Action<CampaignSim, AdmiraltyOperation>, OrderStatus, int)[] { ("done", Done, OrderStatus.Completed, 90), ("failed", Late, OrderStatus.Failed, -40), ("called off", Called, OrderStatus.Failed, -40) })
        {
            var himself = Run(false, ending);
            var handed = Run(true, ending);
            Assert.True(handed.Status == status && himself.Status == status, $"{name}: {handed.Status}");
            double will = himself.Will < 0 ? -new WarWillDefinition().operationHandedFailed : himself.Will;
            Assert.True(handed.Points == himself.Points && handed.Renown == himself.Renown && Math.Abs(handed.Will - will) < 1e-9, $"{name}: {handed} against {himself} (war will {will})");
            Assert.True(renown < 0 ? handed.Renown <= 0 : handed.Renown == renown, $"{name}: renown {handed.Renown}");
        }
    }

    // In Career his promotion points, handing being inside his command: the group's hours count (Counts).
    public static void CareerPromotionPointsAsIfHeHadDoneIt()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        CommandNode north = North(sim);
        CommandNode sector = SectorAt(sim, SeaOfJapan);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector && t != desron).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, desron.Id, sector.SectorId);
        AtSeaAt(sim, desron, GeoPoint.Offset(SeaOfJapan, 90, 30));
        sim.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(sim.State, north, tell: false) == null, "(his post)");
        tree.Set(sector, Automation.Automatic);
        tree.Sync(sim.State);
        while (desron.Ships.Count < 3)
            desron.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "Extra", UnitIni = desron.Ships[0].UnitIni, Fuel = 1 });
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(sim.Admiralty.HandDown(operation, sector.Id) == null, "(handed to his sector)");
        sim.AI.CommandNow();
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol && Tasked(sim, desron, operation) != null, "his sector sends its group");
        desron.Position = SeaOfJapan;
        sim.Admiralty.Update(30);
        Assert.True(operation.Status == OrderStatus.Completed, $"done by his command's hours ({operation.Status})");
        Assert.True(sim.State.Service.Events.Any(e => e.Points == Admiralty.OperationPoints), "promotion points paid");
    }

    // --- Take back -----------------------------------------------------------------------------------------------------------

    // Free, at once, the deadline unchanged, its groups back to their sector's work; More time open again.
    public static void TakeBackIsFreeAndAtOnce()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(operation).First();
        HandToNorth(sim, operation);
        CommandNode node = Tasked(sim, desron, operation);
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol, "(on the phase)");
        Assert.True(sim.Admiralty.MoreTimeRefused(operation) != null, "no more time while handed down");
        DateTime due = phase.Deadline;
        int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue");
        Assert.True(sim.Admiralty.TakeBack(operation) == null, "taken back");
        Assert.True(operation.HandedTo == 0 && operation.Status == OrderStatus.Active && phase.Status == OrderStatus.Active && phase.Deadline == due, "his again, the phase and deadline as they were");
        Assert.True(node.Job == null && node.Work == null && node.TaskedBy == 0 && desron.Mission == null, $"its group free at once ({node.Job})");
        Assert.True(sim.State.PointsOf("blue") == points && sim.State.RenownOf("blue") == renown, "free");
        Assert.True(sim.Admiralty.MoreTimeRefused(operation) == null, "more time open again");
        Assert.True(sim.Admiralty.CanHandDown(operation), "he can hand it down again");
        Assert.True(sim.Admiralty.TakeBack(operation) != null, "nothing to take back now");
    }

    // A phase over: its groups free at once, the next phase's jobs up the same round.
    public static void APhaseOverFreesItsGroupsAtOnce()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan), Hold(OrderKind.Barrier, GeoPoint.Offset(SeaOfJapan, 0, 60)));
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        HandToNorth(sim, operation);
        Assert.True(NodeOf(sim, desron).Job == $"hand:{operation.Id}:1:0", $"(on phase 1: {NodeOf(sim, desron).Job})");
        phases[0].Status = OrderStatus.Completed;
        phases[1].Status = OrderStatus.Active;
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, desron).Job == $"hand:{operation.Id}:2:0", $"on to phase 2 in the round ({NodeOf(sim, desron).Job})");
        Assert.True(GeoPoint.DistanceNm(desron.Mission.Point, phases[1].Area) < 25, "at the next phase's area");
    }

    // Put under direct control after the handing, or the post lost: it comes back to him, said.
    public static void DirectControlGivesItBack()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(sim, operation);
        tree.Set(North(sim), Automation.Manual);
        tree.Sync(sim.State);
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        Assert.True(operation.HandedTo == 0 && operation.Status == OrderStatus.Active, "his again");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("is yours again")), "said");

        // (Over: its commander is free for another, and says so in his sitrep.)
        Automate(sim, North(sim));
        Assert.True(sim.Admiralty.HandDown(operation, North(sim).Id) == null, "(handed down again)");
        Assert.True(sim.Admiralty.CallOff(operation).Done, "(called off)");
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        Assert.True(operation.HandedTo == 0 && !sim.Admiralty.HoldsHanded(North(sim).Id), "free when it ends");
        Assert.True(North(sim).Report.Any(r => r.Contains(operation.Name)), "in his sitrep");
    }

    // --- Each phase kind: a real order to a group -------------------------------------------------------------------------------

    public static void EveryHoldGetsAPatrol()
    {
        foreach (OrderKind kind in new[] { OrderKind.Barrier, OrderKind.Blockade, OrderKind.PrepareBeach })
        {
            CampaignSim sim = World();
            TaskForce desron = Group(sim, "DESRON 15");
            Manned(sim, SeaOfJapan, desron);
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(kind, SeaOfJapan, kind == OrderKind.Blockade ? "vladivostok" : null));
            HandToNorth(sim, operation);
            CommandNode node = Tasked(sim, desron, operation);
            Assert.True(desron.Mission?.Kind == MissionKind.Patrol && GeoPoint.DistanceNm(desron.Mission.Point, SeaOfJapan) < 25, $"{kind}: a patrol of the area ({desron.Mission?.Kind})");
            Assert.True(Retake(sim, desron, node.Work) == null, $"{kind}: taken up again");
        }
    }

    // A base held: its guard, whatever the threat; a route to clear by anti-submarine ships only.
    public static void ABaseIsGuardedAndARouteSwept()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        BaseDefinition ours = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind != BaseKind.AirBase && SectorAt(sim, sim.State.Position(b)) != null && tree.FleetOf(SectorAt(sim, sim.State.Position(b))) == North(sim) && sim.Missions.GuardPoint(b) != null);
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, sim.State.Position(ours), desron);
        AdmiraltyOperation hold = Running(sim, OperationTemplate.CounterLanding, Hold(OrderKind.DefendBase, sim.State.Position(ours), ours.id));
        HandToNorth(sim, hold);
        Tasked(sim, desron, hold);
        Assert.True(desron.Mission?.Kind == MissionKind.GuardBase && desron.Mission.BaseId == ours.id, $"a guard of {ours.name} ({desron.Mission?.Kind})");
        Assert.True(Retake(sim, desron, NodeOf(sim, desron).Work) == null, "taken up again");

        CampaignSim swept = World();
        IUnitCatalog catalog = swept.State.Command.Catalog;
        TaskForce asw = Group(swept, "DESRON 15"), plain = Group(swept, "Escort Flotilla 3");
        Hull rated = swept.State.TaskForces.SelectMany(t => t.Ships).First(s => Admiralty.Asw(catalog, s) && Admiralty.HoldingWarship(swept.State.Definition, catalog, s));
        Hull unrated = swept.State.TaskForces.SelectMany(t => t.Ships).First(s => !Admiralty.Asw(catalog, s) && Admiralty.HoldingWarship(swept.State.Definition, catalog, s));
        foreach (Hull s in asw.Ships)
            s.UnitIni = rated.UnitIni;
        foreach (Hull s in plain.Ships)
            s.UnitIni = unrated.UnitIni;
        Manned(swept, SeaOfJapan, plain, asw);
        // (The plain one nearer: only the other can sweep.)
        plain.Position = GeoPoint.Offset(SeaOfJapan, 90, 5);
        AdmiraltyOperation sweep = Running(swept, OperationTemplate.AswArea, Hold(OrderKind.ClearRoute, SeaOfJapan));
        HandToNorth(swept, sweep);
        Tasked(swept, asw, sweep);
        Assert.True(asw.Mission?.Kind == MissionKind.Patrol, "the anti-submarine group sweeps");
        Assert.True(NodeOf(swept, plain).Job?.StartsWith("hand:") != true, "not the other");
    }

    // A raid goes on the lanes into the port, where what it sinks counts.
    public static void ARaidGoesOnTheLanes()
    {
        CampaignSim sim = World(lanes: true);
        SupplyLane lane = sim.Lanes.Network.Lanes.First(l => l.SideId == "red");
        BaseDefinition port = sim.State.Base(lane.ToId);
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        var raid = new AdmiraltyOrder { Kind = OrderKind.Interdict, OnLanes = true, Title = "raid", Briefing = "Raid.", DurationHours = 120, BaseId = port.id, Area = sim.State.Position(port), AreaNm = 300, Required = 1000 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.LaneRaid, raid);
        HandToNorth(sim, operation);
        CommandNode node = Tasked(sim, desron, operation);
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol, $"a patrol ({desron.Mission?.Kind})");
        Assert.True(lane.Segments.Min(s => s.DistanceNm(desron.Mission.Point)) <= Lanes.CorridorNm, "on the lane, inside its corridor");
        Assert.True(Retake(sim, desron, node.Work) == null, "taken up again");
    }

    // A fleet action hunts him where he is seen, a hunt following him over the sector; a landing is hunted the same way.
    public static void AFleetActionAndACounterHuntTheEnemy()
    {
        foreach (bool counter in new[] { false, true })
        {
            CampaignSim sim = World();
            TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            AtSeaAt(sim, red, SeaOfJapan);
            // ((1.0.5 A4: a carrier group is kept 150 nm from him and takes no hunt, so the two hunters are escort groups; what a carrier
            // answers to a handed phase is AlliedCapitalTests.AHandedPhaseRefusedForSafetyIsToldPlainly.))
            TaskForce desron = Group(sim, "DESRON 15"), flotilla = Group(sim, "Escort Flotilla 2");
            Manned(sim, SeaOfJapan, desron, flotilla);
            AdmiraltyOrder phase = counter
                ? new AdmiraltyOrder { Kind = OrderKind.DefendBase, Title = "stop", Briefing = "Stop it.", DurationHours = 96, TargetId = red.Id, BaseId = "yokosuka", Area = SeaOfJapan, AreaNm = 150, Required = 2 }
                : new AdmiraltyOrder { Kind = OrderKind.FleetAction, Title = "fight", Briefing = "Fight.", DurationHours = 96, TargetId = red.Id, Area = SeaOfJapan, AreaNm = 150, Required = 2 };
            phase.TargetHulls.AddRange(red.Ships.Select(s => s.Id));
            AdmiraltyOperation operation = Running(sim, counter ? OperationTemplate.CounterLanding : OperationTemplate.FleetAction, phase);
            HandToNorth(sim, operation);
            CommandTree tree = sim.State.Command;
            CommandNode sector = SectorAt(sim, SeaOfJapan);
            CommandNode hunter = tree.Children(sector).FirstOrDefault(n => n.Job?.StartsWith($"hand:{operation.Id}") == true);
            Assert.True(hunter != null, $"(someone on it, counter {counter})");
            TaskForce group = sim.State.TaskForces.First(t => t.Id == hunter.MoverId);
            // ((Its commander may be off after him already, its mission put away: Work is the order.))
            Assert.True(hunter.Work?.Kind == MissionKind.Hunt, $"counter {counter}: a hunt ({hunter.Work?.Kind})");
            Assert.True(Retake(sim, group, hunter.Work) == null, "taken up again");
            GeoPoint box = hunter.Work.Point;
            red.Position = GeoPoint.Offset(red.Position, 200, Commander.InterceptBoxNm);
            sim.AI.CommandNow();
            Assert.True(GeoPoint.DistanceNm(hunter.Work.Point, box) > Commander.InterceptBoxNm / 2, $"counter {counter}: its box follows him");
        }
    }

    // A convoy's cover: the Escort of the named convoy, at sea.
    public static void ACoverEscortsTheConvoy()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), convoy = Group(sim, "Escort Flotilla 2");
        Manned(sim, SeaOfJapan, desron);
        AtSeaAt(sim, convoy, GeoPoint.Offset(SeaOfJapan, 180, 40));
        convoy.Convoy = new Convoy { FromBaseId = "yokosuka", ToBaseId = "yokosuka", Ships = convoy.Ships.Count };
        var cover = new AdmiraltyOrder { Kind = OrderKind.CoverConvoy, Title = "see it in", Briefing = "See it in.", DurationHours = 72, TargetId = convoy.Id, Area = convoy.Position, AreaNm = 30, Required = 1, TargetShips = convoy.Ships.Count };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.ConvoyRun, cover);
        HandToNorth(sim, operation);
        CommandNode node = Tasked(sim, desron, operation);
        Assert.True(desron.Mission?.Kind == MissionKind.Escort && desron.Mission.TargetId == convoy.Id, $"its escort ({desron.Mission?.Kind})");
        Assert.True(Retake(sim, desron, node.Work) == null, "taken up again");
    }

    // A cable tap: a submarine, the ring; a surface group takes no part in it.
    public static void ATapGoesToABoat()
    {
        CampaignSim sim = World();
        IUnitCatalog catalog = sim.State.Command.Catalog;
        TaskForce boat = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(s => catalog.IsSubmarine(s.UnitIni)) && t.Ships.Any(s => Admiralty.TapBoat(catalog, s))),
            surface = Group(sim, "Escort Flotilla 3");
        Manned(sim, SeaOfJapan, surface, boat);
        surface.Position = GeoPoint.Offset(SeaOfJapan, 90, 5);
        var tap = new AdmiraltyOrder { Kind = OrderKind.CableTap, Title = "tap", Briefing = "Tap it.", DurationHours = 120, Area = SeaOfJapan, AreaNm = Admiralty.CableRingNm, Required = (int)Admiralty.CableHoldHours, HoldShips = 1 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.CableTap, tap);
        HandToNorth(sim, operation);
        Tasked(sim, boat, operation);
        Assert.True(boat.Mission?.Kind == MissionKind.Patrol && GeoPoint.DistanceNm(boat.Mission.Point, SeaOfJapan) < 25, $"her patrol of the ring ({boat.Mission?.Kind})");
        Assert.True(NodeOf(sim, surface).Job?.StartsWith("hand:") != true, "no surface group");
    }

    // A strike: a group of his with missiles in reach fires, one every FleetStrikeHours; one out of reach is sent to close.
    public static void ALandStrikeIsFiredOnceADay()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        desron.Ships[0].Ammo["tlam"] = 8;
        Manned(sim, SeaOfJapan, desron);
        BaseDefinition target = sim.State.Base("vladivostok");
        var strike = new AdmiraltyOrder { Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Port, Title = "strike", Briefing = "Strike.", DurationHours = 120, BaseId = target.id, Area = sim.State.Position(target), AreaNm = 40, Required = 200 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.LandStrike, strike);
        HandToNorth(sim, operation);
        Assert.True(sim.State.Salvos.Count > 0 && North(sim).LastStrike == sim.State.Now, $"fired ({sim.State.Salvos.Count})");
        int salvos = sim.State.Salvos.Count;
        desron.Ships[0].Ammo["tlam"] = 8;
        sim.AI.CommandNow();
        Assert.True(sim.State.Salvos.Count == salvos, "no second strike the same day");
        North(sim).LastStrike = sim.State.Now.AddHours(-Commander.FleetStrikeHours);
        sim.AI.CommandNow();
        Assert.True(sim.State.Salvos.Count > salvos, "a strike a day");
        // (Nothing of his in reach: the one with missiles is sent closer.)
        CampaignSim far = World();
        TaskForce shooter = Group(far, "DESRON 15");
        shooter.Ships[0].Ammo["tlam"] = 8;
        Manned(far, SeaOfJapan, shooter);
        shooter.Position = new GeoPoint(33, 150);
        BaseDefinition port = far.State.Base("vladivostok");
        AdmiraltyOperation closing = Running(far, OperationTemplate.LandStrike, new AdmiraltyOrder { Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Port, Title = "strike", Briefing = "Strike.", DurationHours = 120, BaseId = port.id, Area = far.State.Position(port), AreaNm = 40, Required = 200 });
        HandToNorth(far, closing);
        Assert.True(shooter.Mission?.Kind == MissionKind.Patrol && NodeOf(far, shooter).Job?.StartsWith("hand:") == true && far.State.Salvos.Count == 0, $"closing, nothing fired ({shooter.Mission?.Kind})");
    }

    // A strike on a base: an air base under the holder flies it, first of what it might do; one a day with the ships' (FleetStrikeHours).
    public static void ItsBasesFlyAStrikeOnABase()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            Squadron bombers = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            bombers.BaseId = "chitose";
            Logistics.AddAircraftStores(sim.State.StockOf("chitose"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
            CommandNode field = tree.NodeOfBase("chitose"), fleet = tree.FleetOf(field);
            Assert.True(fleet != null, "(the field under a fleet)");
            Automate(sim, fleet);
            tree.Set(field, Automation.Automatic);
            field.Steering.Stance = Stance.Hold;
            CommandTree.PlayerSteers(field, CommandRules.StanceKey);
            tree.Sync(sim.State);
            BaseDefinition target = sim.State.Base("sokol");
            var strike = new AdmiraltyOrder { Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Airfield, Title = "strike", Briefing = "Strike.", DurationHours = 120, BaseId = target.id, Area = sim.State.Position(target), AreaNm = 40, Required = 24 };
            AdmiraltyOperation operation = Running(sim, OperationTemplate.LandStrike, strike);
            bool Flown() => tree.Memory.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == target.id);
            sim.AI.CommandNow();
            Assert.True(!Flown(), "(under Hold, none before it is handed down)");
            Assert.True(sim.Admiralty.HandDown(operation, fleet.Id) == null, "(handed down)");
            sim.AI.CommandNow();
            Assert.True(Flown(), "its aircraft fly it");
            Assert.True(fleet.LastStrike == sim.State.Now, "counted as the day's strike");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // In Theatre Commander a landing is his order through a hand-down, a landing group sent; without one none goes; a sector holder uses only its own.
    public static void ATheatreCommandersLandingGoesThroughAHandDown()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce arg = Group(sim, "ARG Tarawa");
        Manned(sim, SeaOfJapan, arg);
        BaseDefinition port = sim.State.Base("vladivostok");
        var capture = new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 240, BaseId = port.id, Area = sim.State.Position(port), AreaNm = 50, Required = 1 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Amphibious, capture);
        Assert.True(sim.Invasions.Battalions(arg) >= Admiralty.GarrisonOf(sim.State, port), $"(the garrison's battalions: {sim.Invasions.Battalions(arg)})");
        sim.AI.CommandNow();
        Assert.True(arg.Mission?.Kind != MissionKind.Invade, "not without handing it down");
        // ((Its free hand was sending it back to where it was handed over: nothing to do with the landing.))
        tree.Memory.Tasks.RemoveAll(t => t.MoverId == arg.Id);
        Assert.True(sim.Admiralty.HandDown(operation, North(sim).Id) == null, "(handed down)");
        sim.AI.CommandNow();
        CommandNode node = Tasked(sim, arg, operation);
        Assert.True(arg.Mission?.Kind == MissionKind.Invade && arg.Mission.BaseId == port.id && capture.LandingGroupId == arg.Id, $"its landing sent ({arg.Mission?.Kind}, {capture.LandingGroupId})");
        arg.Mission = null;
        Assert.True(Retake(sim, arg, node.Work) == null, "taken up again");
        // (Take back: the group free at once.)
        Assert.True(sim.Admiralty.TakeBack(operation) == null && node.Job == null && capture.LandingGroupId == 0, "taken back");

        CampaignSim other = World();
        CommandTree tree2 = other.State.Command;
        TaskForce arg2 = Group(other, "ARG Tarawa");
        Manned(other, SeaOfJapan, arg2);
        tree2.AssignToSector(other.State, arg2.Id, tree2.SectorsOf(North(other)).First(s => s != SectorAt(other, SeaOfJapan)).SectorId);
        other.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(other.State, North(other), tell: false) == null, "(a fleet post)");
        CommandNode sector = SectorAt(other, SeaOfJapan);
        tree2.Set(sector, Automation.Automatic);
        foreach (CommandNode r in tree2.SectorsOf(North(other)))
            tree2.Set(r, Automation.Automatic);
        tree2.Sync(other.State);
        BaseDefinition port2 = other.State.Base("vladivostok");
        AdmiraltyOperation mine = Running(other, OperationTemplate.Amphibious, new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 240, BaseId = port2.id, Area = other.State.Position(port2), AreaNm = 50, Required = 1 });
        Assert.True(other.Admiralty.HandDown(mine, sector.Id) == null, "(handed to the sector)");
        other.AI.CommandNow();
        Assert.True(arg2.Mission?.Kind != MissionKind.Invade, "a sector holder uses only its own groups");
    }

    // A beach landing by a landing group, taken up again; a land site struck by the ship's missiles.
    public static void ABeachAndALandSite()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        state.NextOperation = state.NextAdmiraltyOrder = state.Now.AddDays(30);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        if (state.Sectors == null)
            state.Sectors = SectorMap.For(state.Definition);
        tree.Sync(state);
        Assert.True(tree.SectorsBuilt && tree.Fleets.Any(), "(the real fleets and sectors)");
        LandCell cell = null;
        foreach (LandCell c in sim.Fronts.Map.Cells.Where(c => c.Coast && sim.Fronts.OwnerOf(c) == "red" && c.BaseIds.Length == 0 && sim.Invasions.BeachOf(c, c.Centre) != null))
            if (tree.SectorAt(state, sim.Invasions.BeachOf(c, c.Centre).Value.Sea) is CommandNode s && tree.FleetOf(s) != null)
            {
                cell = c;
                break;
            }
        Assert.True(cell != null, "(a red beach in a sector)");
        GeoPoint sea = sim.Invasions.BeachOf(cell, cell.Centre).Value.Sea;
        CommandNode sector = tree.SectorAt(state, sea);
        CommandNode fleet = tree.FleetOf(sector);
        tree.Set(fleet, Automation.Automatic);
        TaskForce lander = state.TaskForces.Where(t => t.SideId == state.PlayerSideId && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        Assert.True(sim.Invasions.Battalions(lander) > 0, "(battalions aboard)");
        tree.AssignToSector(state, lander.Id, sector.SectorId);
        tree.Sync(state);
        NodeOf(sim, lander).Work = null;
        AtSeaAt(sim, lander, GeoPoint.Offset(sea, 90, 20));
        var beach = new AdmiraltyOrder { Kind = OrderKind.LandBeach, Title = "land", Briefing = "Land.", DurationHours = 120, CellId = cell.Id, Area = sea, AreaNm = Invasions.BeachNm, Required = 1 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Amphibious, beach);
        Assert.True(sim.Admiralty.HandDown(operation, fleet.Id) == null, "(handed down)");
        sim.AI.CommandNow();
        CommandNode node = Tasked(sim, lander, operation);
        Assert.True(lander.Mission?.Kind == MissionKind.LandBeach && lander.Mission.CellId == cell.Id && beach.LandingGroupId == lander.Id, $"landing on the beach ({lander.Mission?.Kind})");
        lander.Mission = null;
        Assert.True(Retake(sim, lander, node.Work) == null && lander.Mission?.Kind == MissionKind.LandBeach, "Retake has a beach landing's case");
        Assert.True(sim.Admiralty.TakeBack(operation) == null, "(taken back)");

        // (A land site on red ground: the ship's missiles, not the order's name for a base.)
        LandCell ground = sim.Fronts.Map.Cells.First(c => c.Coast && sim.Fronts.OwnerOf(c) == "red" && tree.SectorOf(sector) != null);
        TaskForce shooter = state.TaskForces.First(t => t.SideId == state.PlayerSideId && t.Convoy == null && t != lander && sim.Missions.Strikes.LandAttackLoad(t).Count > 0 && !t.Ships.Any(s => sim.Invasions.LiftOf(s) > 0));
        tree.AssignToSector(state, shooter.Id, sector.SectorId);
        tree.Sync(state);
        NodeOf(sim, shooter).Work = null;
        AtSeaAt(sim, shooter, GeoPoint.Offset(ground.Centre, 90, 200));
        var site = new AdmiraltyOrder
        {
            Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.CorpsHeadquarters, Title = "site", Briefing = "Strike it.", DurationHours = 120, Area = ground.Centre, AreaNm = 20, Required = 200, SiteName = "PLA HQ",
        };
        AdmiraltyOperation struck = Running(sim, OperationTemplate.LandStrike, site);
        Assert.True(site.IsSite, "(a land site)");
        fleet.LastStrike = default;
        Assert.True(sim.Admiralty.HandDown(struck, fleet.Id) == null, "(handed down)");
        int salvos = state.Salvos.Count;
        sim.AI.CommandNow();
        Assert.True(state.Salvos.Count > salvos, $"fired at the site ({state.Salvos.Count})");
    }

    // --- The sector's work ----------------------------------------------------------------------------------------------------

    // A phase outside the fleet's sectors: its sector nearest it does it.
    public static void OutsideItsWatersItsNearestSectorDoesIt()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        CommandNode south = tree.FleetNode("7th_fleet_south");
        SectorMap map = sim.State.Sectors;
        // ((A label can lie over the next sector's water: one that is really inside another fleet's.))
        CommandNode away = tree.SectorsOf(south).First(s => tree.SectorAt(sim.State, map.Labels[map.Index(s.SectorId)]) == s);
        GeoPoint there = map.Labels[map.Index(away.SectorId)];
        CommandNode expected = tree.SectorsOf(North(sim)).OrderBy(r => GeoPoint.DistanceNm(map.Labels[map.Index(r.SectorId)], there)).ThenBy(r => r.Id).First();
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == expected && t != desron).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, desron.Id, expected.SectorId);
        tree.Sync(sim.State);
        desron.Ships[0].Fuel = 1;
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, there));
        // (In time for the staff's line: a group already in the ring.)
        desron.Position = GeoPoint.Offset(there, 90, 30);
        HandDownChoice line = sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == North(sim));
        Assert.True(line.Estimate.Contains("outside his waters") || line.Mark == HandDownMark.Thin, $"the staff says so ({line.Estimate})");
        HandToNorth(sim, operation);
        Assert.True(Admiralty.HandedRegion(sim.State, tree, operation, sim.Admiralty.PhasesOf(operation).First()) == expected, "the fleet's nearest sector");
        Assert.True(NodeOf(sim, desron).TaskedBy == expected.Id && desron.Mission?.Kind == MissionKind.Patrol, $"its group goes ({NodeOf(sim, desron).Job})");
    }

    // The fleet moves a task force into the sector doing a hold, as for its own operation; while it holds one it starts none of its own.
    public static void TheFleetSendsShipsAndStartsNoneOfItsOwn()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        CommandNode sector = SectorAt(sim, SeaOfJapan);
        // ((One ship in the sector doing it: it is that sector's phase, and it is short.))
        TaskForce lone = Group(sim, "DESRON 15");
        while (lone.Ships.Count > 1)
            lone.Ships.RemoveAt(lone.Ships.Count - 1);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector && t != lone).ToList())
            tree.AssignToSector(sim.State, t.Id, tree.SectorsOf(north).First(s => s != sector).SectorId);
        tree.AssignToSector(sim.State, lone.Id, sector.SectorId);
        tree.Sync(sim.State);
        foreach (CommandNode n in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce))
            n.ReassignedAt = default;
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(sim, operation);
        Assert.True(north.LastMove == sim.State.Now, "a task force moved to the sector short of warships");
        Assert.True(tree.Children(sector).Count(n => n.Level == CommandLevel.TaskForce) > 1, "there now");

        north.NextOperation = sim.State.Now;
        north.OperationsRun = 1;
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(north);
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        Assert.True(!tree.Held.Any(h => h.HolderId == north.Id), "no operation of its own while it holds his");
    }

    // Nobody free for it: said, once.
    // ((1.0.5, C1) With nothing of his at all the staff's estimate is "Nothing" and he refuses at once (HisPlainNoAndItIsHisAgain); one group of
    // the kind, in port refitting, leaves it with him and nobody on it.)
    public static void NobodyOnItIsSaidOnce()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.FleetOf(NodeOf(sim, t)) == north).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        TaskForce desron = Group(sim, "DESRON 15");
        Refitting(sim, desron, SectorAt(sim, SeaOfJapan));
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(sim, operation);
        Assert.True(sim.Admiralty.HandedDoing(operation).Contains("No group"), sim.Admiralty.HandedDoing(operation));
        operation.HandedAt = sim.State.Now.AddHours(-Admiralty.HandedShortHours);
        sim.Admiralty.PhasesOf(operation).First().Issued = operation.HandedAt;
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        int told = sim.State.Messages.Count(m => m.Text.Contains("no group of his is free"));
        Assert.True(told == 1, $"told ({told})");
        Assert.True(operation.HandedTo == North(sim).Id, "still his commander's");
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("no group of his is free")) == 1, "once");
    }

    // (A real 20 nm ring: the hold's patrol orbits inside it, the hours count, the phase ends.)
    public static void ATwentyMileBeachRingIsHeldToTheEnd()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        // ((Nobody to fight: it is the ring's geometry on trial, and a hit sends the group home.))
        state.TaskForces.RemoveAll(t => t.SideId == "red");
        state.Squadrons.RemoveAll(q => q.SideId == "red");
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        while (desron.Ships.Count < 3)
            desron.Ships.Add(new Hull { Id = state.NextId(), Name = "Extra", UnitIni = desron.Ships[0].UnitIni, Fuel = 1 });
        AdmiraltyOrder ring = Hold(OrderKind.PrepareBeach, SeaOfJapan);
        ring.AreaNm = Admiralty.BeachPrepareNm;
        ring.Required = (int)Admiralty.BeachPrepareHours;
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Amphibious, ring);
        HandToNorth(sim, operation);
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol && desron.Mission.AreaNm * Math.Sqrt(2) < ring.AreaNm, $"its orbit inside the ring ({desron.Mission?.AreaNm})");
        DateTime until = state.Now.AddHours(ring.Required * 3);
        while (ring.Status == OrderStatus.Active && state.Now < until)
        {
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.Advance(state.Now.AddMinutes(5));
        }
        Assert.True(ring.Status == OrderStatus.Completed && operation.Status == OrderStatus.Completed, $"held to the end ({ring.Status}, {ring.Progress:0.0} of {ring.Required} h; {desron.Mission?.Kind}, {NodeOf(sim, desron).Doing}, {GeoPoint.DistanceNm(desron.Position, SeaOfJapan):0} nm off, at sea {desron.AtSea}, on station {sim.Admiralty.HoldingThere(ring)}, fuel {desron.Ships.Min(s => s.Fuel):0.00}, job {NodeOf(sim, desron).Job})");
    }

    // ((The picker counts the whole fleet, the engine one sector) No group of the kind in the sector over the phase: the fleet's nearest sector with one takes it.)
    public static void ASiblingSectorTakesWhatTheNearestCannot()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        IUnitCatalog catalog = tree.Catalog;
        TaskForce boat = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(s => catalog.IsSubmarine(s.UnitIni)) && t.Ships.Any(s => Admiralty.TapBoat(catalog, s))),
            surface = Group(sim, "Escort Flotilla 3");
        CommandNode over = Manned(sim, SeaOfJapan, surface);
        CommandNode sibling = tree.SectorsOf(North(sim)).First(r => r != over);
        tree.AssignToSector(sim.State, boat.Id, sibling.SectorId);
        AtSeaAt(sim, boat, GeoPoint.Offset(SeaOfJapan, 180, 60));
        var tap = new AdmiraltyOrder { Kind = OrderKind.CableTap, Title = "tap", Briefing = "Tap it.", DurationHours = 120, Area = SeaOfJapan, AreaNm = Admiralty.CableRingNm, Required = (int)Admiralty.CableHoldHours, HoldShips = 1 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.CableTap, tap);
        HandToNorth(sim, operation);
        Tasked(sim, boat, operation);
        Assert.True(NodeOf(sim, boat).TaskedBy == sibling.Id && boat.Mission?.Kind == MissionKind.Patrol, $"the boat in the next sector ({NodeOf(sim, boat).TaskedBy}, {boat.Mission?.Kind})");
        Assert.True(NodeOf(sim, surface).Job?.StartsWith("hand:") != true, "not the surface group");

        // (Empty water over a fleet action: the carrier 60 nm off, in the next sector.)
        CampaignSim fight = World();
        CommandTree tree2 = fight.State.Command;
        TaskForce red = fight.State.TaskForces.First(t => t.Name == "Frunze Group");
        AtSeaAt(fight, red, SeaOfJapan);
        CommandNode empty = Manned(fight, SeaOfJapan);
        CommandNode next = tree2.SectorsOf(North(fight)).First(r => r != empty);
        TaskForce kitty = Group(fight, "CVBG Kitty Hawk");
        foreach (TaskForce t in fight.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree2.SectorOf(NodeOf(fight, t)) == next).ToList())
            tree2.AssignToSector(fight.State, t.Id, null);
        tree2.AssignToSector(fight.State, kitty.Id, next.SectorId);
        NodeOf(fight, kitty).Work = null;
        // ((A carrier kept back takes no hunt, the steering's default, as for a fleet's own operation.))
        NodeOf(fight, kitty).Steering.KeepCarrierBack = false;
        AtSeaAt(fight, kitty, GeoPoint.Offset(SeaOfJapan, 180, 60));
        var action = new AdmiraltyOrder { Kind = OrderKind.FleetAction, Title = "fight", Briefing = "Fight.", DurationHours = 96, TargetId = red.Id, Area = SeaOfJapan, AreaNm = 150, Required = 2 };
        action.TargetHulls.AddRange(red.Ships.Select(s => s.Id));
        AdmiraltyOperation battle = Running(fight, OperationTemplate.FleetAction, action);
        HandToNorth(fight, battle);
        Assert.True(NodeOf(fight, kitty).TaskedBy == next.Id && NodeOf(fight, kitty).Job?.StartsWith($"hand:{battle.Id}:") == true, $"she goes ({NodeOf(fight, kitty).Job})");

        // (A group of the kind where the phase lies: nobody else's job.)
        CampaignSim own = World();
        CommandTree tree3 = own.State.Command;
        TaskForce here = Group(own, "DESRON 15");
        CommandNode there = Manned(own, SeaOfJapan, here);
        AdmiraltyOperation hold = Running(own, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(own, hold);
        Assert.True(NodeOf(own, here).TaskedBy == there.Id, "the sector over it does it");
        Assert.True(!tree3.Nodes.Any(n => n.Job?.StartsWith("hand:") == true && n.TaskedBy != there.Id), "and no other");
    }

    // (The sector over the phase with every group busy, a sibling with one that can go now: the sibling works it; a group already on it stays (sticky); with none free
    // anywhere, the fit test as before: the sector over it.)
    // ((1.0.5, C1) Since a handed phase comes first in the whole fleet: its nearest group that may be taken, free or off a patrol or a lane's cover,
    // in any of its sectors.)
    public static void AHandedPhaseGoesToTheSectorThatCanGoNow()
    {
        // ((1.0.5, A4's fix round: failing since A2, b2820557) Busy with a real job its sector keeps: the cover of one of its lane segments
        // under the cover line. The made-up "guard:busy" before is no job of the sector's, which A2 takes back the round its reason is gone.)
        CampaignSim sim = World(lanes: true);
        CommandTree tree = sim.State.Command;
        TaskForce busy = Group(sim, "DESRON 15"), free = Group(sim, "Escort Flotilla 3");
        CommandNode over = Manned(sim, SeaOfJapan, busy);
        CommandNode sibling = tree.SectorsOf(North(sim)).First(r => r != over);
        tree.AssignToSector(sim.State, free.Id, sibling.SectorId);
        AtSeaAt(sim, free, GeoPoint.Offset(SeaOfJapan, 180, 60));
        LaneSegment weak = sim.Lanes.Network.SegmentsOf("blue").Where(s => sim.State.Sectors.SectorAt(s.Mid) == over.SectorId).OrderBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault();
        Assert.True(weak != null, "(a lane segment of ours in the sector over the phase)");
        foreach (LaneSegment s in sim.Lanes.Network.SegmentsOf("blue"))
            sim.Lanes.StateOf(s).Quality = 90;
        sim.Lanes.StateOf(weak).Quality = 20;
        Assert.True(Retake(sim, busy, new GroupMission { Kind = MissionKind.CoverLane, SegmentId = weak.Id }) == null, "(its cover given)");
        NodeOf(sim, busy).Work = CommandRules.Copy(busy.Mission);
        NodeOf(sim, busy).TaskedBy = over.Id;
        NodeOf(sim, busy).Job = $"cover:{weak.Id}";
        NodeOf(sim, busy).TaskedAt = sim.State.Now;
        NodeOf(sim, free).Work = null;
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        // ((1.0.5, C1; the rule sheet, item 2: "may take a group off ... a lane's cover") The nearest group of the fleet now, off its cover; the
        // other free one keeps to its own sector's work.)
        HandToNorth(sim, operation);
        Assert.True(Tasked(sim, busy, operation).TaskedBy == over.Id, $"the nearest, off its lane cover ({NodeOf(sim, busy).Job})");
        Assert.True(NodeOf(sim, free).Job?.StartsWith("hand:") != true, $"not the farther free one ({NodeOf(sim, free).Job})");

        // (Sticky: the group on it keeps it, and no second group for the same slot, which would double the hold.)
        sim.AI.CommandNow();
        Assert.True(Tasked(sim, busy, operation).Job == $"hand:{operation.Id}:1:0", "the group on it stays");
        Assert.True(sim.State.Command.Nodes.Count(n => n.Job == $"hand:{operation.Id}:1:0") == 1, "one group on the slot");

        // (Patrols count as able to go.)
        CampaignSim patrol = World();
        CommandTree tree2 = patrol.State.Command;
        TaskForce patrolling = Group(patrol, "DESRON 15"), other = Group(patrol, "Escort Flotilla 3");
        CommandNode here = Manned(patrol, SeaOfJapan, patrolling);
        CommandNode next = tree2.SectorsOf(North(patrol)).First(r => r != here);
        tree2.AssignToSector(patrol.State, other.Id, next.SectorId);
        AtSeaAt(patrol, other, GeoPoint.Offset(SeaOfJapan, 180, 60));
        NodeOf(patrol, patrolling).Work = new GroupMission { Kind = MissionKind.Patrol, Point = SeaOfJapan, AreaNm = 40 };
        NodeOf(patrol, patrolling).TaskedBy = here.Id;
        NodeOf(patrol, patrolling).Job = "patrol:0";
        AdmiraltyOperation second = Running(patrol, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(patrol, second);
        Assert.True(Tasked(patrol, patrolling, second).TaskedBy == here.Id, "a patrol of the sector over it is taken off for it");

        // (Nobody free anywhere: (1.0.5, C1) the nearest of the fleet off its cover, whichever sector it is in; the other keeps its cover.)
        // ((1.0.5, A4's fix round) Each busy with a real job its sector keeps: the cover of a lane segment of its own sector under the cover line.)
        CampaignSim none = World(lanes: true);
        CommandTree tree3 = none.State.Command;
        TaskForce a = Group(none, "DESRON 15"), b = Group(none, "Escort Flotilla 3");
        CommandNode where = Manned(none, SeaOfJapan, a);
        CommandNode beside = tree3.SectorsOf(North(none)).First(r => r != where && none.Lanes.Network.SegmentsOf("blue").Any(s => none.State.Sectors.SectorAt(s.Mid) == r.SectorId));
        tree3.AssignToSector(none.State, b.Id, beside.SectorId);
        AtSeaAt(none, b, GeoPoint.Offset(SeaOfJapan, 180, 60));
        foreach (LaneSegment s in none.Lanes.Network.SegmentsOf("blue"))
            none.Lanes.StateOf(s).Quality = 90;
        var covers = new Dictionary<TaskForce, string>();
        foreach (TaskForce t in new[] { a, b })
        {
            CommandNode own = tree3.SectorOf(NodeOf(none, t));
            LaneSegment seg = none.Lanes.Network.SegmentsOf("blue").Where(s => none.State.Sectors.SectorAt(s.Mid) == own.SectorId).OrderBy(s => s.Id, StringComparer.Ordinal).First();
            none.Lanes.StateOf(seg).Quality = 20;
            Assert.True(Retake(none, t, new GroupMission { Kind = MissionKind.CoverLane, SegmentId = seg.Id }) == null, "(its cover given)");
            NodeOf(none, t).Work = CommandRules.Copy(t.Mission);
            NodeOf(none, t).TaskedBy = own.Id;
            NodeOf(none, t).Job = covers[t] = $"cover:{seg.Id}";
            NodeOf(none, t).TaskedAt = none.State.Now;
        }
        AdmiraltyOperation third = Running(none, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(none, third);
        Assert.True(Tasked(none, a, third) != null, $"the nearer, off its cover ({NodeOf(none, a).Job})");
        Assert.True(NodeOf(none, b).Job == covers[b], $"the farther keeps its cover ({NodeOf(none, b).Job})");
    }

    // (A route to clear counts anti-submarine ships: three other warships there don't make it held, and the ship the fleet sends is one that can sweep.)
    public static void ARouteShortOfAntiSubmarineShipsIsSentThem()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        IUnitCatalog catalog = tree.Catalog;
        CommandNode north = North(sim);
        string rated = sim.State.TaskForces.SelectMany(t => t.Ships).First(s => Admiralty.Asw(catalog, s) && Admiralty.HoldingWarship(sim.State.Definition, catalog, s)).UnitIni;
        string unrated = sim.State.TaskForces.SelectMany(t => t.Ships).First(s => !Admiralty.Asw(catalog, s) && Admiralty.HoldingWarship(sim.State.Definition, catalog, s)).UnitIni;
        TaskForce plain = Group(sim, "Escort Flotilla 3"), one = Group(sim, "Escort Flotilla 2"), far = Group(sim, "DESRON 15"), nearer = Group(sim, "CVBG Kitty Hawk");
        foreach (Hull s in plain.Ships.Concat(nearer.Ships))
            s.UnitIni = unrated;
        while (plain.Ships.Count < 3)
            plain.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "Extra", UnitIni = unrated, Fuel = 1 });
        foreach (Hull s in one.Ships.Concat(far.Ships))
            s.UnitIni = rated;
        while (one.Ships.Count > 1)
            one.Ships.RemoveAt(one.Ships.Count - 1);
        CommandNode over = Manned(sim, SeaOfJapan, plain, one);
        CommandNode quiet = tree.SectorsOf(north).First(r => r != over);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == quiet).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in new[] { far, nearer })
        {
            tree.AssignToSector(sim.State, t.Id, quiet.SectorId);
            NodeOf(sim, t).ReassignedAt = default;
            NodeOf(sim, t).Work = null;
        }
        AtSeaAt(sim, far, GeoPoint.Offset(SeaOfJapan, 180, 300));
        AtSeaAt(sim, nearer, GeoPoint.Offset(SeaOfJapan, 180, 60));
        AdmiraltyOperation operation = Running(sim, OperationTemplate.AswArea, Hold(OrderKind.ClearRoute, SeaOfJapan));
        HandToNorth(sim, operation);
        Assert.True(north.LastMove == sim.State.Now, "short: a move");
        Assert.True(tree.SectorOf(NodeOf(sim, far)) == over, "the anti-submarine group");
        Assert.True(tree.SectorOf(NodeOf(sim, nearer)) == quiet, "not the nearer one that can't sweep");
    }

    // A landing group for the sector's post-holder: his fleet post's own groups go (no AI operation may touch them, his order may).
    public static void AFleetPostsOwnLandingGroupGoes()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce arg = Group(sim, "ARG Tarawa");
        CommandNode north = North(sim), sector = SectorAt(sim, SeaOfJapan);
        Manned(sim, SeaOfJapan, arg);
        sim.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(sim.State, north, tell: false) == null, "(his post)");
        tree.Set(sector, Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(tree.HisPostsOwn(NodeOf(sim, arg)), "(his post's own group)");
        BaseDefinition port = sim.State.Base("vladivostok");
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Amphibious, new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 240, BaseId = port.id, Area = sim.State.Position(port), AreaNm = 50, Required = 1 });
        Assert.True(sim.Admiralty.HandDown(operation, sector.Id) == null, "(handed to his sector)");
        sim.AI.CommandNow();
        Tasked(sim, arg, operation);
        Assert.True(arg.Mission?.Kind == MissionKind.Invade && arg.Mission.BaseId == port.id, $"his own group lands ({arg.Mission?.Kind})");
    }

    // A landing group's way out of a handed landing: unloading at Take back it goes on; freed when its phase is over or called off, unless it is unloading.
    public static void ALandingAtTheEndOfItsPhase()
    {
        (CampaignSim Sim, TaskForce Arg, AdmiraltyOperation Operation, AdmiraltyOrder Capture, CommandNode Node) Sent()
        {
            CampaignSim sim = World();
            TaskForce arg = Group(sim, "ARG Tarawa");
            Manned(sim, SeaOfJapan, arg);
            BaseDefinition port = sim.State.Base("vladivostok");
            var capture = new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 240, BaseId = port.id, Area = sim.State.Position(port), AreaNm = 50, Required = 1 };
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Amphibious, capture);
            HandToNorth(sim, operation);
            Assert.True(arg.Mission?.Kind == MissionKind.Invade, $"(sent: {arg.Mission?.Kind})");
            return (sim, arg, operation, capture, NodeOf(sim, arg));
        }

        var back = Sent();
        back.Arg.Mission.HoldSince = back.Sim.State.Now;
        Assert.True(back.Sim.Admiralty.TakeBack(back.Operation) == null, "(taken back)");
        Assert.True(back.Arg.Mission?.Kind == MissionKind.Invade && back.Arg.Mission.HoldSince != null && back.Node.Work != null, "unloading: it goes on");
        Assert.True(back.Node.Job == null && back.Node.TaskedBy == 0, "his own mission now, the sector's job over");

        var called = Sent();
        Assert.True(called.Sim.Admiralty.CallOff(called.Operation).Done, "(called off)");
        called.Sim.AI.CommandNow();
        Assert.True(called.Node.Job == null && called.Node.Work == null && called.Arg.Mission == null, $"freed in the round ({called.Node.Job}, {called.Arg.Mission?.Kind})");
        Assert.True(called.Sim.State.Command.Memory.Tasks.All(t => t.MoverId != called.Arg.Id || !(t is ReturnTask)), "troops aboard: no trip home to embark");

        var over = Sent();
        over.Capture.Status = OrderStatus.Completed;
        over.Operation.Status = OrderStatus.Completed;
        over.Sim.AI.CommandNow();
        Assert.True(over.Node.Job == null && over.Node.Work == null, $"phase over: freed ({over.Node.Job})");

        var ashore = Sent();
        ashore.Arg.Mission.HoldSince = ashore.Sim.State.Now;
        Assert.True(ashore.Sim.Admiralty.CallOff(ashore.Operation).Done, "(called off)");
        ashore.Sim.AI.CommandNow();
        Assert.True(ashore.Arg.Mission?.Kind == MissionKind.Invade && ashore.Node.Job != null, "unloading: not cut short by the round");
    }

    // Its battalions landed, a landing group goes home to embark again: its phase running or over, Theatre Commander's among them.
    public static void ALandingGroupGoesHomeToEmbark()
    {
        foreach (bool phaseOver in new[] { false, true })
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            TaskForce arg = Group(sim, "ARG Tarawa");
            Manned(sim, SeaOfJapan, arg);
            BaseDefinition port = sim.State.Base("vladivostok");
            var capture = new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 240, BaseId = port.id, Area = sim.State.Position(port), AreaNm = 50, Required = 1 };
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Amphibious, capture);
            HandToNorth(sim, operation);
            CommandNode node = Tasked(sim, arg, operation);
            foreach (Hull s in arg.Ships)
                sim.Invasions.SetEmpty(s);
            Assert.True(sim.Invasions.Battalions(arg) == 0, "(ashore)");
            arg.Mission = null;
            if (phaseOver)
            {
                capture.Status = OrderStatus.Completed;
                operation.Status = OrderStatus.Completed;
            }
            sim.AI.CommandNow();
            Assert.True(tree.Memory.Tasks.Any(t => t.MoverId == arg.Id && t is ReturnTask) && node.Refitting && node.Work == null, $"phase over {phaseOver}: home to embark again ({node.Work?.Kind}, {node.Refitting})");
        }
    }

    // A Career theatre post hands to a fleet, as Theatre Commander does.
    public static void ACareerTheatrePostHandsToAFleet()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        sim.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null, "(the theatre post)");
        tree.Sync(sim.State);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(sim.Admiralty.CanHandDown(operation) && sim.Admiralty.HandDownChoices(operation).All(c => c.Node.Level == CommandLevel.Fleet), "its fleets");
        Assert.True(sim.Admiralty.HandDownChoices(operation).Single(c => c.Node == North(sim)).Greyed == null, "released: he can take it");
        HandToNorth(sim, operation);
        Tasked(sim, desron, operation);
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol, $"its sector's group goes ({desron.Mission?.Kind})");
    }

    // A promotion, a commander gone, a post lost: the operation comes back as the case is, said or withdrawn.
    public static void APostChangeReturnsIt()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim), sector = SectorAt(sim, SeaOfJapan);
        sim.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(sim.State, north, tell: false) == null, "(his fleet post)");
        tree.Set(sector, Automation.Automatic);
        tree.Sync(sim.State);
        CareerState career = sim.State.CareerProgress;
        career.OrdersPostId = north.Id;
        career.Rank = career.OrdersRank = 3;
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(sim.Admiralty.HandDown(operation, sector.Id) == null, "(handed to his sector)");
        // (Promoted to the theatre: kept, but a sector isn't his to hand to any more.)
        career.Rank = 4;
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null, "(promoted)");
        tree.Set(sector, Automation.Automatic);
        tree.Sync(sim.State);
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        Assert.True(operation.Status == OrderStatus.Active && operation.HandedTo == 0, $"his again ({operation.Status}, {operation.HandedTo})");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("no longer reports to you directly")), "said truly: he is still under him");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("no longer under you")), "not that he has left his command");

        // (The commander gone.)
        CampaignSim gone = World();
        Automate(gone, North(gone));
        AdmiraltyOperation lost = Running(gone, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(gone.Admiralty.HandDown(lost, North(gone).Id) == null, "(handed down)");
        lost.HandedTo = 987654;
        gone.State.Command.NextHeldRound = default;
        gone.Admiralty.Update(0);
        Assert.True(lost.HandedTo == 0 && lost.Status == OrderStatus.Active && gone.State.Messages.Any(m => m.Text.Contains("its commander is gone")), "said");

        // (The post lost: withdrawn as any order of his, the commander free.)
        CampaignSim fell = World();
        CommandTree tree3 = fell.State.Command;
        CommandNode fleet3 = North(fell), sector3 = SectorAt(fell, SeaOfJapan);
        fell.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(fell.State, fleet3, tell: false) == null, "(his fleet post)");
        tree3.Set(sector3, Automation.Automatic);
        tree3.Sync(fell.State);
        CareerState career3 = fell.State.CareerProgress;
        career3.OrdersPostId = fleet3.Id;
        career3.Rank = career3.OrdersRank = 3;
        AdmiraltyOperation last = Running(fell, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(fell.Admiralty.HandDown(last, sector3.Id) == null, "(handed down)");
        tree3.PlayerNodeId = 0;
        tree3.NextHeldRound = default;
        fell.Admiralty.Update(0);
        Assert.True(last.Status == OrderStatus.Cancelled && last.HandedTo == 0, $"withdrawn ({last.Status}, {last.HandedTo})");
    }

    // (What the notice goes by is a strike for this operation, not any strike of his; and it stops a fast-forward.)
    public static void ARoutineStrikeDoesNotManAPhase()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = North(sim);
        Automate(sim, north);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.FleetOf(NodeOf(sim, t)) == north).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        BaseDefinition target = sim.State.Base("vladivostok");
        var strike = new AdmiraltyOrder { Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Port, Title = "strike", Briefing = "Strike.", DurationHours = 120, BaseId = target.id, Area = sim.State.Position(target), AreaNm = 40, Required = 200 };
        AdmiraltyOperation operation = Running(sim, OperationTemplate.LandStrike, strike);
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) == null, "(handed down)");
        // ((C1) With no group at all his plain no now comes at the next step; this test is about the line after 6 h, so as if he had taken it.)
        operation.HandedAnswer = Admiralty.HandedWillTake;
        operation.HandedKeptClear = null;
        strike.Issued = operation.HandedAt = sim.State.Now.AddHours(-Admiralty.HandedShortHours);
        north.LastStrike = sim.State.Now;
        Assert.True(sim.Admiralty.HandedDoing(operation).Contains("No group"), sim.Admiralty.HandedDoing(operation));
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        SideMessage told = sim.State.Messages.FirstOrDefault(m => m.Text.Contains("no group of his is free"));
        Assert.True(told != null, "a routine strike hides nothing");
        Assert.True(told.Stop == FastForwardStop.CommanderNeedsOrders, $"a stop ({told.Stop})");

        // (One for the operation does man it: no notice.)
        CampaignSim done = World();
        CommandTree tree2 = done.State.Command;
        CommandNode fleet2 = North(done);
        Automate(done, fleet2);
        foreach (TaskForce t in done.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree2.FleetOf(NodeOf(done, t)) == fleet2).ToList())
            tree2.AssignToSector(done.State, t.Id, null);
        BaseDefinition port = done.State.Base("vladivostok");
        var strike2 = new AdmiraltyOrder { Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Port, Title = "strike", Briefing = "Strike.", DurationHours = 120, BaseId = port.id, Area = done.State.Position(port), AreaNm = 40, Required = 200 };
        AdmiraltyOperation struck = Running(done, OperationTemplate.LandStrike, strike2);
        Assert.True(done.Admiralty.HandDown(struck, fleet2.Id) == null, "(handed down)");
        struck.HandedAnswer = Admiralty.HandedWillTake;
        struck.HandedKeptClear = null;
        strike2.Issued = struck.HandedAt = done.State.Now.AddHours(-Admiralty.HandedShortHours);
        struck.HandedStruckAt = done.State.Now.AddHours(-1);
        tree2.NextHeldRound = default;
        done.Admiralty.Update(0);
        Assert.True(!done.State.Messages.Any(m => m.Text.Contains("no group of his is free")), "manned by its own strike");
        Assert.True(done.Admiralty.HandedDoing(struck).Contains("His last strike"), done.Admiralty.HandedDoing(struck));
    }

    // Saved and loaded: the same, whoever carries it out.
    public static void AHandedDownOperationIsSaved()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Manned(sim, SeaOfJapan, desron);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(sim, operation);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "G9-5", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(refused == null && loaded != null, $"read ({refused})");
        AdmiraltyOperation back = loaded.Operations.Single(o => o.Id == operation.Id);
        Assert.True(back.HandedTo == North(sim).Id && back.HandedAt == operation.HandedAt, "who carries it out, since when");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // --- 1.0.5 C1: a handed operation comes first, and he answers at once (package C's rule sheet, items 2 and 3) ---------

    // Every group of the northern fleet out of its sectors, then only these back in the sector over `at`, at sea 30 nm from it.
    private static CommandNode Alone(CampaignSim sim, GeoPoint at, params TaskForce[] groups)
    {
        CommandTree tree = sim.State.Command;
        Automate(sim, North(sim));
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.FleetOf(NodeOf(sim, t)) == North(sim)).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        CommandNode sector = Manned(sim, at, groups);
        // ((Its commanders take them over now, not at the next round's sync, which would forget work a test gives them.))
        tree.Sync(sim.State);
        return sector;
    }

    // In Maizuru, under `sector`, short of fuel: refuelling.
    private static void Refitting(CampaignSim sim, TaskForce t, CommandNode sector)
    {
        InPort(sim, t, sector);
        foreach (Hull s in t.Ships)
            s.Fuel = 0.1;
    }

    private static void InPort(CampaignSim sim, TaskForce t, CommandNode sector)
    {
        sim.State.Command.AssignToSector(sim.State, t.Id, sector.SectorId);
        CommandNode node = NodeOf(sim, t);
        node.Work = null;
        node.Job = null;
        node.TaskedBy = 0;
        node.ReassignedAt = sim.State.Now;
        BaseDefinition port = sim.State.Base("maizuru");
        t.PortId = port.id;
        t.Position = sim.State.Position(port);
        t.Route.Clear();
        t.Mission = null;
        t.InPortSince = sim.State.Now.AddDays(-3);
    }

    private static void HeldRound(CampaignSim sim)
    {
        sim.State.Command.NextHeldRound = default;
        sim.Admiralty.Update(0);
    }

    private static string Speaker(CampaignSim sim) => $"{Commanders.Who(sim.State, North(sim))}, {North(sim).Commander}";

    private static List<string> Lines(CampaignSim sim, string part) => sim.State.Messages.Where(m => m.Text.Contains(part)).Select(m => m.Text).ToList();

    // (Rule A1) No red group named in any line.
    private static void NoEnemyNamed(CampaignSim sim, IEnumerable<string> lines)
    {
        List<string> red = sim.State.TaskForces.Where(t => t.SideId == "red").Select(t => t.Name).ToList();
        foreach (string line in lines)
            Assert.True(!red.Any(line.Contains), $"no enemy named: {line}");
    }

    // (a) The jobs in every sector of the fleet: a hold of three warships worked by three one-ship groups of three of its sectors, one a round,
    // the nearest first, each tasked by its own sector.
    public static void AHandedPhaseIsWorkedFromEverySectorOfTheFleet()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce a = Group(sim, "DESRON 15"), b = Group(sim, "Escort Flotilla 3"), c = Group(sim, "Escort Flotilla 2");
        foreach (TaskForce t in new[] { a, b, c })
            while (t.Ships.Count > 1)
                t.Ships.RemoveAt(t.Ships.Count - 1);
        CommandNode over = Alone(sim, SeaOfJapan, a);
        List<CommandNode> others = tree.SectorsOf(North(sim)).Where(r => r != over).OrderBy(r => r.Id).ToList();
        Assert.True(others.Count >= 2, $"(two other sectors: {others.Count})");
        foreach (var (t, sector, bearing, nm) in new[] { (b, others[0], 180.0, 60.0), (c, others[1], 270.0, 90.0) })
        {
            tree.AssignToSector(sim.State, t.Id, sector.SectorId);
            NodeOf(sim, t).Work = null;
            AtSeaAt(sim, t, GeoPoint.Offset(SeaOfJapan, bearing, nm));
        }
        foreach (TaskForce t in new[] { a, b, c })
            NodeOf(sim, t).ReassignedAt = sim.State.Now;
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        int On() => tree.Nodes.Count(n => n.Job?.StartsWith($"hand:{operation.Id}:") == true);
        HandToNorth(sim, operation);
        Assert.True(On() == 1 && Tasked(sim, a, operation).TaskedBy == over.Id, $"round 1: the nearest ({On()})");
        sim.AI.CommandNow();
        Assert.True(On() == 2 && Tasked(sim, b, operation).TaskedBy == others[0].Id, $"round 2: the next, from another sector ({On()}, {NodeOf(sim, b).Job})");
        sim.AI.CommandNow();
        Assert.True(On() == 3 && Tasked(sim, c, operation).TaskedBy == others[1].Id, $"round 3: the third, from a third sector ({On()}, {NodeOf(sim, c).Job})");
        sim.AI.CommandNow();
        Assert.True(On() == 3, "no more than the hold needs");
    }

    // (b) Taken off its sector's patrol, lane cover, hunt or intercept, when it is the nearest.
    public static void AHandedPhaseTakesAGroupOffItsSectorsWork()
    {
        foreach (string job in new[] { "patrol:middle:0", "cover:a-segment", "lanehunt:a-segment", "intercept:12345" })
        {
            CampaignSim sim = World();
            TaskForce desron = Group(sim, "DESRON 15");
            CommandNode over = Alone(sim, SeaOfJapan, desron);
            CommandNode node = NodeOf(sim, desron);
            node.Work = new GroupMission { Kind = job.StartsWith("cover") ? MissionKind.CoverLane : job.StartsWith("patrol") ? MissionKind.Patrol : MissionKind.Hunt, Point = SeaOfJapan, AreaNm = 40 };
            node.TaskedBy = over.Id;
            node.Job = job;
            node.TaskedAt = sim.State.Now;
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
            HandToNorth(sim, operation);
            Assert.True(Tasked(sim, desron, operation) != null && desron.Mission?.Kind == MissionKind.Patrol, $"off its {job} ({node.Job}, {desron.Mission?.Kind})");
        }
    }

    // (c) Never taken: a base's guard, a group in action, one refuelling in port, one at sea going in to refuel; (g) his line after 6 h names
    // the real reason; also the odds. Nothing of any of it names an enemy (h).
    public static void NeverTakenAndTheLineAfterSixHoursSaysWhy()
    {
    // ((1.0.5: says so at once) At the first round, one line saying he takes it but no group can go yet, with that reason; the 6 h line
    // still comes as the reminder. (Gives nothing away) The odds said as such only on an enemy his side holds a contact on; else "held back".)
        foreach (string case_ in new[] { "guard", "action", "refitting", "going in", "odds held", "odds not held" })
        {
            bool odds = case_.StartsWith("odds");
            CampaignSim sim = World(evenOdds: true, edit: odds ? c => c.fogOfWar = true : null);
            CommandTree tree = sim.State.Command;
            TaskForce desron = Group(sim, "DESRON 15"), red = Group(sim, "Frunze Group");
            CommandNode over = Alone(sim, SeaOfJapan, desron);
            CommandNode node = NodeOf(sim, desron);
            string why;
            switch (case_)
            {
                case "guard":
                    node.Work = new GroupMission { Kind = MissionKind.GuardBase, BaseId = "maizuru", Point = desron.Position, AreaNm = 20 };
                    node.TaskedBy = over.Id;
                    node.Job = "guard:maizuru";
                    why = "DESRON 15 is defending Maizuru";
                    break;
                case "action":
                    AtSeaAt(sim, red, GeoPoint.Offset(SeaOfJapan, 0, 400));
                    (tree.Memory ??= new SideAiState { SideId = "blue" }).Tasks.Add(new InterceptTask { MoverId = desron.Id, TargetId = red.Id });
                    why = "DESRON 15 is in action";
                    break;
                case "refitting":
                    Refitting(sim, desron, over);
                    why = "DESRON 15 is refitting in Maizuru";
                    break;
                case "going in":
                    foreach (Hull s in desron.Ships)
                        s.Fuel = 0.1;
                    why = "DESRON 15 is going in to refit";
                    break;
                default:
                    AtSeaAt(sim, red, GeoPoint.Offset(SeaOfJapan, 270, 10));
                    sim.State.IntelOf("blue").Contacts.Remove(red.Id);
                    if (case_ == "odds held")
                        sim.State.IntelOf("blue").Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now, Count = red.Ships.Count };
                    why = case_ == "odds held" ? "the odds there are against DESRON 15" : "DESRON 15 is held back";
                    break;
            }
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
            HandToNorth(sim, operation);
            Assert.True(node.Job?.StartsWith("hand:") != true, $"{case_}: not taken ({node.Job})");
            HeldRound(sim);
            Assert.True(operation.HandedTo == North(sim).Id && operation.HandedAnswer == Admiralty.HandedWaiting, $"{case_}: kept, no group can go yet ({operation.HandedTo}, {operation.HandedAnswer})");
            string atOnce = $"{Speaker(sim)}: Operation TRIDENT is mine. No group can go yet ({why}).";
            HeldRound(sim);
            List<string> mine = Lines(sim, "is mine");
            Assert.True(mine.Count == 1 && mine[0] == atOnce, $"{case_}: said at once, once: {string.Join(" | ", mine)} (expected {atOnce})");
            NoEnemyNamed(sim, mine);
            operation.HandedAt = sim.State.Now.AddHours(-Admiralty.HandedShortHours);
            sim.Admiralty.PhasesOf(operation).First().Issued = operation.HandedAt;
            HeldRound(sim);
            List<string> lines = Lines(sim, "no group of his is free for Operation TRIDENT");
            string expected = $"{Speaker(sim)}: no group of his is free for Operation TRIDENT, phase 1 ({why}).";
            Assert.True(lines.Count == 1 && lines[0] == expected, $"{case_}: {string.Join(" | ", lines)} (expected {expected})");
            NoEnemyNamed(sim, lines);
        }
    }

    // ((1.0.5) "No group can go yet" kept over a save, said once; when the group is ready it takes it, told without "is mine" again.)
    public static void NoGroupYetThenTheGroupWithoutIsMineAgain()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.FleetOf(NodeOf(sim, t)) == North(sim)).ToList())
            tree.AssignToSector(state, t.Id, null);
        TaskForce desron = Group(sim, "DESRON 15");
        CommandNode over = Alone(sim, SeaOfJapan);
        Refitting(sim, desron, over);
        tree.Sync(state);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        HandToNorth(sim, operation);
        HeldRound(sim);
        string atOnce = $"{Speaker(sim)}: Operation TRIDENT is mine. No group can go yet (DESRON 15 is refitting in Maizuru).";
        Assert.True(Lines(sim, "is mine").SequenceEqual(new[] { atOnce }), $"at once: {string.Join(" | ", Lines(sim, "is mine"))}");

        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "C1r9", PlayerSideId = "blue", CampaignTime = state.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.Operations.Single(o => o.Id == operation.Id).HandedAnswer == Admiralty.HandedWaiting, $"kept over a save ({refused})");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        HeldRound(again);
        Assert.True(loaded.Messages.Count(m => m.Text.Contains("No group can go yet")) == 1, "not said again after loading");

        foreach (Hull s in desron.Ships)
            s.Fuel = 1;
        sim.AI.CommandNow();
        HeldRound(sim);
        Assert.True(Tasked(sim, desron, operation) != null, "(ready: it takes it)");
        string head = $"{Speaker(sim)}: DESRON 15 takes the barrier for Operation TRIDENT and will be on station by ";
        List<string> taken = Lines(sim, "takes the barrier");
        Assert.True(taken.Count == 1 && taken[0].StartsWith(head), $"the group's line: {string.Join(" | ", taken)}");        Assert.True(Lines(sim, "is mine").Count == 1, "\"is mine\" said once only");
        NoEnemyNamed(sim, Lines(sim, "TRIDENT"));
    }

    // (d) Yes: which group and when it will be there, at the first held round after a commanders' round; a group already at sea gets no
    // "sailed" line after it.
    public static void HisYesNamesTheGroupAndWhenItWillBeThere()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Alone(sim, SeaOfJapan, desron);
        desron.Position = GeoPoint.Offset(SeaOfJapan, 180, 150);
        desron.SailedAt = sim.State.Now.AddHours(-12);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(sim.Admiralty.HandDown(operation, North(sim).Id) == null, "(handed down)");
        HeldRound(sim);
        Assert.True(Lines(sim, "is mine").Count == 0 && !operation.HandedRoundSeen, "not before a commanders' round has worked it");
        sim.AI.CommandNow();
        HeldRound(sim);
        List<string> yes = Lines(sim, "Operation TRIDENT is mine.");
        // (At sea: along the route just plotted for it, to the phase's area, at its speed, rounded up to the hour.)
        CommandNode node = Tasked(sim, desron, operation);
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(operation).First();
        double? routeNm = Admiralty.RouteNm(desron, node.Work.Point, phase.AreaNm);
        Assert.True(routeNm > 0, "(a route plotted)");
        DateTime eta = sim.State.Now.AddHours(routeNm.Value / (desron.SpeedKnots * Movement.MapFactor(desron)));
        DateTime hour = new DateTime(eta.Year, eta.Month, eta.Day, eta.Hour, 0, 0, eta.Kind);
        string expected = $"{Speaker(sim)}: Operation TRIDENT is mine. DESRON 15 takes the barrier and will be on station by {TimeText.At(hour < eta ? hour.AddHours(1) : hour)}.";
        Assert.True(yes.Count == 1 && yes[0] == expected, $"the yes line: {string.Join(" | ", yes)} (expected {expected})");
        HeldRound(sim);
        sim.AI.CommandNow();
        HeldRound(sim);
        Assert.True(Lines(sim, "is mine").Count == 1, "said once");
        Assert.True(Lines(sim, "has sailed for").Count == 0, "already at sea: no sailed line");
        NoEnemyNamed(sim, yes);

        // ((Within half an hour) Through the whole loop: said within half an hour of the hand-down.)
        CampaignSim loop = World();
        TaskForce group = Group(loop, "DESRON 15");
        Alone(loop, SeaOfJapan, group);
        group.Position = GeoPoint.Offset(SeaOfJapan, 180, 150);
        AdmiraltyOperation timed = Running(loop, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        loop.Advance(loop.State.Now.AddMinutes(10));
        DateTime handed = loop.State.Now;
        Assert.True(loop.Admiralty.HandDown(timed, North(loop).Id) == null, "(handed down)");
        while (Lines(loop, "is mine").Count == 0 && loop.State.Now < handed.AddHours(1))
        {
            loop.Advance(loop.State.Now.AddMinutes(5));
            if (loop.State.PendingEngagement != null)
                TestWorld.Pass(loop);
        }
        SideMessage said = loop.State.Messages.FirstOrDefault(m => m.Text.Contains("is mine"));
        Assert.True(said != null && (said.At - handed).TotalMinutes <= 30, $"within half an hour ({(said == null ? "never" : $"{(said.At - handed).TotalMinutes:0} min")})");
    }

    // (e) No: nothing of his can be there before the deadline (the staff's own estimate): a plain no, the operation his again; a landing's says
    // what kind of group.
    public static void HisPlainNoAndItIsHisAgain()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Alone(sim, SeaOfJapan, desron);
        desron.Position = new GeoPoint(30, 160);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        sim.Admiralty.PhasesOf(operation).First().Deadline = sim.State.Now.AddHours(25);
        HandToNorth(sim, operation);
        // (Decided before any group is sent: none ordered out, no order line, before the no.)
        Assert.True(NodeOf(sim, desron).Job?.StartsWith("hand:") != true && !sim.State.Messages.Any(m => m.Text.Contains("for Operation TRIDENT")),
            $"nothing sent ({NodeOf(sim, desron).Job}; {string.Join(" | ", Lines(sim, "TRIDENT"))})");
        HeldRound(sim);
        List<string> no = Lines(sim, "I cannot take");
        string expected = $"{Speaker(sim)}: I cannot take Operation TRIDENT. Nothing of mine can be there before the deadline. It stays with you.";
        Assert.True(no.Count == 1 && no[0] == expected, $"the no line: {string.Join(" | ", no)}");
        Assert.True(operation.HandedTo == 0 && operation.Status == OrderStatus.Active && sim.Admiralty.CanHandDown(operation), "his again, to do or hand down again");
        Assert.True(!sim.State.Command.Nodes.Any(n => n.Job?.StartsWith($"hand:{operation.Id}:") == true), "nobody left on it");
        HeldRound(sim);
        Assert.True(Lines(sim, "I cannot take").Count == 1, "said once");

        CampaignSim land = World();
        TaskForce arg = Group(land, "ARG Tarawa");
        Alone(land, SeaOfJapan, arg);
        arg.Position = new GeoPoint(30, 160);
        BaseDefinition port = land.State.Base("vladivostok");
        AdmiraltyOperation take = Running(land, OperationTemplate.Amphibious,
            new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 25, BaseId = port.id, Area = land.State.Position(port), AreaNm = 50, Required = 1 });
        HandToNorth(land, take);
        Assert.True(arg.Mission?.Kind != MissionKind.Invade && land.Admiralty.PhasesOf(take).First().LandingGroupId == 0, $"no landing sent before the no ({arg.Mission?.Kind})");
        HeldRound(land);
        List<string> refused = Lines(land, "I cannot take");
        Assert.True(refused.Count == 1 && refused[0] == $"{Speaker(land)}: I cannot take Operation TRIDENT. No landing group of mine with {Admiralty.GarrisonOf(land.State, port)} battalions can be there before the deadline. It stays with you.",
            $"the landing's no: {string.Join(" | ", refused)}");
        Assert.True(take.HandedTo == 0, "his again");
    }

    // (f) The sailing, each phase done and the end, each said once, and kept over a save.
    public static void SailedPhaseDoneAndTheEndAreSaidOnce()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        TaskForce desron = Group(sim, "DESRON 15");
        CommandNode over = Alone(sim, SeaOfJapan, desron);
        InPort(sim, desron, over);
        AdmiraltyOrder first = Hold(OrderKind.Barrier, SeaOfJapan), second = Hold(OrderKind.Barrier, GeoPoint.Offset(SeaOfJapan, 0, 60));
        first.Title = "TRIDENT phase 1: barrier in the Sea of Japan";
        second.Title = "TRIDENT phase 2: barrier north of it";
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, first, second);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        HandToNorth(sim, operation);
        HeldRound(sim);
        List<string> yes = Lines(sim, "Operation TRIDENT is mine.");
        Assert.True(yes.Count == 1 && yes[0].Contains("DESRON 15 takes the barrier"), $"his yes: {string.Join(" | ", yes)}");
        string sailed = $"{North(sim).Commander}: DESRON 15 has sailed for Operation TRIDENT, phase 1.";
        for (int i = 0; i < 12 && Lines(sim, sailed).Count == 0; i++)
        {
            sim.Advance(state.Now.AddMinutes(10));
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
        }
        Assert.True(Lines(sim, sailed).Count == 1, $"sailed, told ({desron.AtSea}, {Lines(sim, "has sailed").FirstOrDefault()})");
        HeldRound(sim);
        Assert.True(Lines(sim, "has sailed for").Count == 1, "once");

        phases[0].Status = OrderStatus.Completed;
        phases[1].Status = OrderStatus.Active;
        HeldRound(sim);
        HeldRound(sim);
        string done = $"{North(sim).Commander}: Operation TRIDENT, phase 1 of 2 done: barrier in the Sea of Japan.";
        Assert.True(Lines(sim, "phase 1 of 2 done").Count == 1 && Lines(sim, "phase 1 of 2 done")[0] == done, $"phase done, once: {string.Join(" | ", Lines(sim, "done"))}");

        // (Phase 2 given to the group already at sea: marked told, no "has sailed" line.)
        sim.AI.CommandNow();
        HeldRound(sim);
        Assert.True(NodeOf(sim, desron).Job == $"hand:{operation.Id}:2:0", $"(on phase 2: {NodeOf(sim, desron).Job})");
        Assert.True(Lines(sim, "phase 2.").Count == 0 && operation.HandedSailedTold == 2, $"no sailed line for a group at sea ({string.Join(" | ", Lines(sim, "phase 2."))}, {operation.HandedSailedTold})");

        // (Saved and loaded: the marks kept, nothing said again.)
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "C1", PlayerSideId = "blue", CampaignTime = state.Now };
        string json = CampaignSave.Write(state, header);
        // (A save from before C1, without the marks: set as if all had been said, nothing told or refused again.)
        string older = json.Replace("\"HandedRoundSeen\"", "\"HandedRoundSeenGone\"").Replace("\"HandedAnswer\"", "\"HandedAnswerGone\"")
            .Replace("\"HandedSailedTold\"", "\"HandedSailedToldGone\"").Replace("\"HandedDoneTold\"", "\"HandedDoneToldGone\"");
        Assert.True(older != json, "(the marks taken out)");
        CampaignState migrated = CampaignSave.Read(older, state.Definition, out _, out string olderRefused);
        Assert.True(olderRefused == null && migrated != null, $"read ({olderRefused})");
        AdmiraltyOperation was = migrated.Operations.Single(o => o.Id == operation.Id);
        Assert.True(was.HandedRoundSeen && was.HandedAnswer == Admiralty.HandedNamed && was.HandedSailedTold == 2 && was.HandedDoneTold == 1,
            $"migrated ({was.HandedRoundSeen}, {was.HandedAnswer}, {was.HandedSailedTold}, {was.HandedDoneTold})");
        var oldSim = new CampaignSim(migrated, TestWorld.Nav, sim.Catalog);
        int before = migrated.Messages.Count;
        HeldRound(oldSim);
        oldSim.AI.CommandNow();
        HeldRound(oldSim);
        Assert.True(!migrated.Messages.Skip(before).Any(m => m.Text.Contains("is mine") || m.Text.Contains("I cannot take") || m.Text.Contains(" done") || m.Text.Contains("has sailed"))
                    && was.HandedTo == North(sim).Id,
            $"nothing said or refused after loading an older save: {string.Join(" | ", migrated.Messages.Skip(before).Select(m => m.Text))}");

        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(refused == null && loaded != null, $"read ({refused})");
        AdmiraltyOperation back = loaded.Operations.Single(o => o.Id == operation.Id);
        Assert.True(back.HandedRoundSeen && back.HandedAnswer == 2 && back.HandedSailedTold == operation.HandedSailedTold && back.HandedDoneTold == 1,
            $"the marks kept ({back.HandedRoundSeen}, {back.HandedAnswer}, {back.HandedSailedTold}, {back.HandedDoneTold})");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        int count = loaded.Messages.Count;
        HeldRound(again);
        Assert.True(!loaded.Messages.Skip(count).Any(m => m.Text.Contains("is mine") || m.Text.Contains("phase 1 of 2 done") || m.Text.Contains("phase 1.")),
            $"nothing said again after loading: {string.Join(" | ", loaded.Messages.Skip(count).Select(m => m.Text))}");

        phases[1].Status = OrderStatus.Completed;
        operation.Status = OrderStatus.Completed;
        HeldRound(sim);
        HeldRound(sim);
        List<string> end = Lines(sim, "Operation TRIDENT accomplished.");
        Assert.True(end.Count(l => l == $"{North(sim).Commander}: Operation TRIDENT accomplished.") == 1, $"the end, once: {string.Join(" | ", end)}");
        NoEnemyNamed(sim, state.Messages.Where(m => m.Text.Contains("TRIDENT")).Select(m => m.Text));
    }

    // (An enemy landing making for Maizuru: neither the group on its intercept (in another sector)
    // nor a free group of Maizuru's sector is taken for his operation; a free group of another sector is. With only those two, the line after 6 h
    // says why, naming no enemy.)
    // ((C1) "is defending" only for the group on the landing's intercept or the base's guard; another group of the base's
    // sector "is kept back for the defence of" it; the shared form likewise.)
    public static void ABaseALandingMakesForKeepsItsGroups()
    {
        foreach (string mode in new[] { "spare", "both", "local only" })
        {
            bool spare = mode == "spare";
            CampaignSim sim = World(evenOdds: true, edit: c =>
            {
                c.ground.lift["wp_bdk_ivan_rogov"] = 2;
                c.ground.lift["wp_bdk_ropucha"] = 2;
            });
            CommandTree tree = sim.State.Command;
            CommandNode north = North(sim);
            Automate(sim, north);
            GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
            CommandNode home = SectorAt(sim, maizuru);
            Assert.True(home != null && tree.FleetOf(home) == north, "(Maizuru's sector under the northern fleet)");
            CommandNode other = tree.SectorsOf(north).First(r => r != home);
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.FleetOf(NodeOf(sim, t)) == north).ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            TaskForce hunter = Group(sim, "DESRON 15"), local = Group(sim, "Escort Flotilla 3"), far = Group(sim, "Escort Flotilla 2");
            var placed = new List<(TaskForce, CommandNode, double)> { (local, home, 40) };
            if (mode != "local only")
                placed.Add((hunter, other, 30));
            if (spare)
                placed.Add((far, other, 120));
            foreach (var (t, sector, nm) in placed)
            {
                tree.AssignToSector(sim.State, t.Id, sector.SectorId);
                AtSeaAt(sim, t, GeoPoint.Offset(SeaOfJapan, 90, nm));
            }
            tree.Sync(sim.State);
            foreach (var (t, _, _) in placed)
                NodeOf(sim, t).ReassignedAt = sim.State.Now;
            // (Red's landing 150-250 nm off Maizuru, as far from the operation's area as the sea allows.)
            GeoPoint landAt = Enumerable.Range(0, 24).SelectMany(i => new[] { 150.0, 200.0, 250.0 }.Select(nm => GeoPoint.Offset(maizuru, i * 15, nm)))
                .Where(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).OrderByDescending(p => GeoPoint.DistanceNm(p, SeaOfJapan)).First();
            TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
            AtSeaAt(sim, landing, landAt);
            BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "maizuru" });
            Assert.True(sim.Invasions.Battalions(landing) > 0 && sim.Invasions.Landings().Any(l => l.TaskForce == landing && l.Base.id == "maizuru"), "(a landing making for Maizuru)");
            if (mode != "local only")
            {
                CommandNode node = NodeOf(sim, hunter);
                node.Work = new GroupMission { Kind = MissionKind.Hunt, Point = landAt, AreaNm = Commander.InterceptBoxNm };
                node.TaskedBy = other.Id;
                node.Job = $"{Commander.InterceptJob}{landing.Id}";
                node.TaskedAt = sim.State.Now;
            }
            AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
            HandToNorth(sim, operation);
            Assert.True(NodeOf(sim, hunter).Job?.StartsWith("hand:") != true, $"spare {spare}: the landing's intercept kept ({NodeOf(sim, hunter).Job})");
            Assert.True(NodeOf(sim, local).Job?.StartsWith("hand:") != true, $"spare {spare}: Maizuru's sector's group kept ({NodeOf(sim, local).Job})");
            if (spare)
            {
                Assert.True(Tasked(sim, far, operation) != null, "a group of another sector takes it");
                continue;
            }
            operation.HandedAt = sim.State.Now.AddHours(-Admiralty.HandedShortHours);
            sim.Admiralty.PhasesOf(operation).First().Issued = operation.HandedAt;
            HeldRound(sim);
            List<string> lines = Lines(sim, "no group of his is free for Operation TRIDENT");
            string expected = $"{Speaker(sim)}: no group of his is free for Operation TRIDENT, phase 1 ("
                              + (mode == "both" ? "every group of his that could take it is kept back for the defence of a base" : "Escort Flotilla 3 is kept back for the defence of Maizuru") + ").";
            Assert.True(lines.Count == 1 && lines[0] == expected, $"{mode} why: {string.Join(" | ", lines)} (expected {expected})");
            NoEnemyNamed(sim, lines);
        }
    }

    // ((C1) A plain no to a fleet with no sector on Automatic: said at the next Admiralty step, no full
    // stop inside a bracket; an older save between two phases mapped; "No group can go yet" with the reason for a landing and a convoy not at sea.)
    public static void C1LeftoversNoStuckRefusalOlderSaveAndReasons()
    {
        Assert.True(Admiralty.Bracketed("Nothing of his can be there before the deadline.") == " (Nothing of his can be there before the deadline)" && Admiralty.Bracketed(null) == "",
            "a bracket never holds the staff's full stop");

        // (1) Refused with no sector on Automatic: no commanders' round ever works it, the no is said all the same, once.
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        Alone(sim, SeaOfJapan, desron);
        foreach (CommandNode r in tree.SectorsOf(North(sim)))
            tree.Set(r, Automation.Manual);
        tree.Sync(sim.State);
        AdmiraltyOperation operation = Running(sim, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan));
        Assert.True(sim.Admiralty.HandDown(operation, North(sim).Id) == null && operation.HandedAnswer == Admiralty.HandedRefuses, $"(handed down, a no coming: {operation.HandedAnswer})");
        sim.AI.CommandNow();
        HeldRound(sim);
        List<string> no = Lines(sim, "I cannot take");
        Assert.True(no.Count == 1 && operation.HandedTo == 0, $"said at the next step, his again: {string.Join(" | ", no)}");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains(".)")), $"no full stop in a bracket: {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains(".)")).Select(m => m.Text))}");

        // (3) An older save with the first phase done and the second not begun: mapped, the phase done not told again.
        CampaignSim older = World();
        TaskForce d2 = Group(older, "DESRON 15");
        Alone(older, SeaOfJapan, d2);
        AdmiraltyOperation two = Running(older, OperationTemplate.Barrier, Hold(OrderKind.Barrier, SeaOfJapan), Hold(OrderKind.Barrier, GeoPoint.Offset(SeaOfJapan, 0, 60)));
        HandToNorth(older, two);
        HeldRound(older);
        List<AdmiraltyOrder> phases = older.Admiralty.PhasesOf(two).ToList();
        phases[0].Status = OrderStatus.Completed;
        var header = new CampaignSave.Header { CampaignId = older.State.Definition.Id, CampaignName = older.State.Definition.name, Name = "C1r2", PlayerSideId = "blue", CampaignTime = older.State.Now };
        string json = CampaignSave.Write(older.State, header)
            .Replace("\"HandedRoundSeen\"", "\"HandedRoundSeenGone\"").Replace("\"HandedAnswer\"", "\"HandedAnswerGone\"")
            .Replace("\"HandedSailedTold\"", "\"HandedSailedToldGone\"").Replace("\"HandedDoneTold\"", "\"HandedDoneToldGone\"");
        CampaignState loaded = CampaignSave.Read(json, older.State.Definition, out _, out string refused);
        AdmiraltyOperation was = loaded?.Operations.Single(o => o.Id == two.Id);
        Assert.True(refused == null && was.HandedAnswer != Admiralty.HandedOlderSave && was.HandedRoundSeen && was.HandedDoneTold == 1,
            $"mapped with no phase under way ({refused}; {was?.HandedAnswer}, {was?.HandedDoneTold})");
        var again = new CampaignSim(loaded, TestWorld.Nav, older.Catalog);
        loaded.AdmiraltyOrders.First(p => p.Id == phases[1].Id).Status = OrderStatus.Active;
        int before = loaded.Messages.Count;
        HeldRound(again);
        Assert.True(!loaded.Messages.Skip(before).Any(m => m.Text.Contains("phase 1 of 2 done")), "the phase done before the save not told again");

        // (4) A landing whose only landing group is refitting: the reason with "No group can go yet".
        CampaignSim land = World();
        TaskForce arg = Group(land, "ARG Tarawa");
        CommandNode over = Alone(land, SeaOfJapan, arg);
        Refitting(land, arg, over);
        land.State.Command.Sync(land.State);
        BaseDefinition port = land.State.Base("vladivostok");
        AdmiraltyOperation take = Running(land, OperationTemplate.Amphibious,
            new AdmiraltyOrder { Kind = OrderKind.CapturePort, Title = "take", Briefing = "Take it.", DurationHours = 240, BaseId = port.id, Area = land.State.Position(port), AreaNm = 50, Required = 1 });
        HandToNorth(land, take);
        HeldRound(land);
        string landing = $"{Speaker(land)}: Operation TRIDENT is mine. No group can go yet (ARG Tarawa is refitting in Maizuru).";
        Assert.True(Lines(land, "is mine").SequenceEqual(new[] { landing }), $"the landing's reason: {string.Join(" | ", Lines(land, "is mine"))} (expected {landing})");

        // (4) A convoy to cover not at sea yet.
        CampaignSim cover = World();
        TaskForce escort = Group(cover, "DESRON 15"), convoy = Group(cover, "Escort Flotilla 2");
        CommandNode coverSector = Alone(cover, SeaOfJapan, escort);
        InPort(cover, convoy, coverSector);
        cover.State.Command.AssignToSector(cover.State, convoy.Id, null);
        convoy.Convoy = new Convoy { FromBaseId = "maizuru", ToBaseId = "yokosuka", Ships = convoy.Ships.Count };
        var see = new AdmiraltyOrder { Kind = OrderKind.CoverConvoy, Title = "see it in", Briefing = "See it in.", DurationHours = 72, TargetId = convoy.Id, Area = convoy.Position, AreaNm = 30, Required = 1, TargetShips = convoy.Ships.Count };
        AdmiraltyOperation run = Running(cover, OperationTemplate.ConvoyRun, see);
        HandToNorth(cover, run);
        HeldRound(cover);
        string waiting = $"{Speaker(cover)}: Operation TRIDENT is mine. No group can go yet (the convoy is not at sea yet).";
        Assert.True(Lines(cover, "is mine").SequenceEqual(new[] { waiting }), $"the convoy's reason: {string.Join(" | ", Lines(cover, "is mine"))} (expected {waiting})");
    }
}
