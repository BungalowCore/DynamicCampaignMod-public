using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework I5/I6) Beach landings and beachhead supply: the order's refusals and
// preview; the coastal garrison by terrain, the cell's division, the cap; every land unit of the battle on the game's DEM at several beaches;
// the ground exchange's odds; a won beach's survivors ashore as divisions joining the land war and a corps, the beachhead pushing for a port;
// the 8 h unloading before the beachhead is established; its supply over the beach at 75 % of its port's lane, none before (no starting stock),
// the line gone once joined to its side's supply, a cut line starving; reinforcement; H's coast landing no longer the player's; the save round
// trip and an older save.
internal static class BeachLandingTests
{
    private static string Terrain => Path.Combine(TestPaths.Units, "terrain", "data");

    // Red's coastal cells near these places of East Asia 1985 (North Korea's east coast, Sakhalin's Aniva Bay, Nakhodka, Shandong, Liaodong).
    private static readonly (string Name, double Lat, double Lon)[] Places =
    {
        ("Hamhung", 39.80, 127.62), ("Aniva Bay", 46.68, 142.70), ("Nakhodka", 42.82, 132.88), ("Qingdao", 36.10, 120.45), ("Dalian", 38.95, 121.62),
    };

    // (A beachhead in a region its side feeds across the sea, Korea from Sasebo, is that region's ground: H's rule feeds it at once, its line not
    // needed. One on the Soviet coast is fed by nothing but its line.)
    private const string Unlinked = "Nakhodka";

    // A red coastal cell near a place with a beach of navigable water (Invasions.BeachOf), nearest first; null with none within 40 nm.
    private static LandCell RedBeach(CampaignSim sim, double lat, double lon)
    {
        var at = new GeoPoint(lat, lon);
        for (double nm = 0; nm <= 40; nm += 4)
            for (int bearing = 0; bearing < 360; bearing += nm == 0 ? 360 : 30)
            {
                GeoPoint p = GeoPoint.Offset(at, bearing, nm);
                if (sim.Fronts.Map.CellAt(p.Lat, p.Lon) is LandCell cell && cell.Coast && sim.Fronts.OwnerOf(cell) == "red" && cell.BaseIds.Length == 0 && sim.Invasions.BeachOf(cell, p) != null)
                    return cell;
            }
        return null;
    }

    // The player's group with the most battalions, at sea at `at`, stopped.
    private static TaskForce Landing(CampaignSim sim, GeoPoint at)
    {
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.Where(t => t.SideId == state.PlayerSideId && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        group.PortId = null;
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        return group;
    }

    // A landing group of the player's ordered onto the beach of a red coastal cell near a place, set just off it (within the landing distance).
    private static (CampaignSim Sim, TaskForce Group, LandCell Cell, GeoPoint Beach) OffABeach(string place = "Hamhung")
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        sim.Battles.Seabed = new SeabedFiles(Terrain, p => sim.Nav.DepthM(p));
        var (_, lat, lon) = Places.First(p => p.Name == place);
        LandCell cell = RedBeach(sim, lat, lon);
        Assert.True(cell != null, $"a red beach near {place}");
        var (_, sea) = sim.Invasions.BeachOf(cell, cell.Centre).Value;
        TaskForce group = Landing(sim, sea);
        Assert.True(sim.Invasions.Battalions(group) >= Invasions.PortBattalions, $"{group.Name}: {sim.Invasions.Battalions(group)} battalions");
        Assert.True(sim.Missions.LandBeach(group, cell, cell.Centre) == null, "the LandBeach mission");
        return (sim, group, cell, group.Mission.Point);
    }

    // The battle for the beach's contact.
    private static Engagement BeachContact(CampaignSim sim)
    {
        sim.State.PendingEngagement = null;
        sim.Invasions.Approaches();
        return sim.State.PendingEngagement;
    }

    // The clock on `hours`, the land war and what it changes stepped as CampaignSim does (no naval war on top).
    private static void Hours(CampaignSim sim, int hours)
    {
        sim.Fronts.Update();
        for (int i = 0; i < hours; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Invasions.Update();
            sim.Fronts.Update();
            sim.FrontOutcomes.Update();
        }
    }

    // A won beach: the battle played, every defender destroyed and nothing of ours; the beachhead and its divisions; the battalions it had.
    private static (CampaignSim Sim, TaskForce Group, LandCell Cell, Beachhead Head, List<DivisionState> Landed) Won(string place = Unlinked) => Won(out _, place);

    private static (CampaignSim Sim, TaskForce Group, LandCell Cell, Beachhead Head, List<DivisionState> Landed) Won(out int battalions, string place = Unlinked)
    {
        var (sim, group, cell, _) = OffABeach(place);
        battalions = sim.Invasions.Battalions(group);
        Engagement e = BeachContact(sim);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        int divisions = sim.State.Fronts.Divisions.Count;
        sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag)), 1.5);
        Beachhead head = sim.Invasions.BeachheadAt(cell, sim.State.PlayerSideId);
        return (sim, group, cell, head, sim.State.Fronts.Divisions.Skip(divisions).Where(d => d.SideId == sim.State.PlayerSideId).ToList());
    }

    // ((Rework G3) No port fits: the Amphibious operation's beach variant, on an enemy coast with no port, with two phases at the same pay.)
    public static void TheStaffOffersABeachWhenNoPortFits()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        Assert.True(operation != null, "a beach offered");
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        Assert.True(phases.Select(p => p.Kind).SequenceEqual(new[] { OrderKind.PrepareBeach, OrderKind.LandBeach }) && phases[0].CellId == phases[1].CellId, string.Join(", ", phases.Select(p => p.Kind)));
        LandCell cell = sim.Fronts.Map.Cell(phases[0].CellId);
        Console.WriteLine($"    {operation.Summary} {phases[1].Briefing}");
        Assert.True(cell.Coast && sim.Fronts.OwnerOf(cell) != player && sim.Nav.IsNavigable(phases[0].Area), $"an enemy coast, its area at sea ({cell})");
        Assert.True(!cell.BaseIds.Any(id => sim.State.Base(id) is BaseDefinition b && b.kind != BaseKind.AirBase && sim.Invasions.Invadable(b, player)), "no port to invade there");
        Assert.True(phases[0].Required == Admiralty.BeachPrepareHours && phases[0].AreaNm == Admiralty.BeachPrepareNm && phases[0].DurationHours == Admiralty.BlockadeDays * 24
                    && phases[1].DurationHours == Admiralty.BeachLandingDays * 24 && operation.BonusPoints == 120 * Admiralty.RewardMultiplier, "20 nm, 12 h, then 10 days");
        Assert.True(phases[1].Briefing.Contains("Land on this beach") && phases[1].Briefing.Contains("coastal garrison"), phases[1].Briefing);
        sim.Admiralty.Decline(operation);
        AdmiraltyOperation next = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        Assert.True(next != null && sim.Admiralty.PhasesOf(next).First().CellId != cell.Id, "declined: another beach");
    }

    // ((Rework G3) No battalions aboard anywhere, no beach.)
    public static void TheStaffOffersNoBeachWithoutTheBattalions()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        sim.State.TaskForces.ForEach(t => { if (t.SideId == player) t.Ships.RemoveAll(s => sim.Invasions.LiftOf(s) > 0); });
        Assert.True(sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious) == null, "no landing ships, no beach");
    }

    // ((No battalion minimum, the fronts punish a thin landing) One landing ship, fewer than a port's battalions, still
    // gets a beach; its briefing no longer asks for a number.)
    public static void ABeachNeedsNoBattalionMinimum()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        Hull least = sim.State.TaskForces.Where(t => t.SideId == player && t.Convoy == null).SelectMany(t => t.Ships)
            .Where(s => sim.Invasions.LiftOf(s) > 0).OrderBy(sim.Invasions.LiftOf).ThenBy(s => s.Id).First();
        sim.State.TaskForces.ForEach(t => { if (t.SideId == player) t.Ships.RemoveAll(s => s != least && sim.Invasions.LiftOf(s) > 0); });
        int most = sim.State.TaskForces.Where(t => t.SideId == player && t.Convoy == null).Max(sim.Invasions.Battalions);
        Assert.True(most > 0 && most < Invasions.PortBattalions, $"{most} battalions aboard at most");
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        Assert.True(operation != null && sim.Admiralty.PhasesOf(operation).Last().Kind == OrderKind.LandBeach, "a beach all the same");
        string briefing = sim.Admiralty.PhasesOf(operation).Last().Briefing;
        Assert.True(!briefing.Contains($"{Invasions.PortBattalions} battalions or more") && briefing.Contains("stronger the division"), briefing);
    }

    // ((Not in turns but a 25 % chance) A port that fits still gives way to a beach about a quarter of the
    // time, the same hour always the same; (retakes first) never a base of ours the enemy took, even rolled every time.)
    public static void APortThatFitsGivesWayToABeachAQuarterOfTheTime()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        DateTime start = sim.State.Now;
        var candidate = sim.Admiralty.CaptureCandidate;
        sim.Admiralty.BeachChance = 1;
        AdmiraltyOperation retake = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        AdmiraltyOrder last = retake != null ? sim.Admiralty.PhasesOf(retake).Last() : null;
        Assert.True(last?.Kind == OrderKind.CapturePort && Invasions.WasOurs(sim.State.Base(last.BaseId), player), $"a retake first ({last?.Kind} {last?.BaseId})");
        sim.State.AdmiraltyOrders.RemoveAll(o => o.OperationId == retake.Id);
        sim.State.Operations.Remove(retake);
        sim.Admiralty.BeachChance = Admiralty.DefaultBeachChance;
        // (Ports not ours before, for the roll.)
        sim.Admiralty.CaptureCandidate = (v, free) => candidate(v, b => free(b) && !Invasions.WasOurs(b, player));
        int ports = 0, beaches = 0;
        string Offered()
        {
            AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
            if (operation == null)
                return null;
            string kind = sim.Admiralty.PhasesOf(operation).Last().Kind.ToString();
            sim.State.AdmiraltyOrders.RemoveAll(o => o.OperationId == operation.Id);
            sim.State.Operations.Remove(operation);
            return kind;
        }
        for (int h = 0; h < 120; h++)
        {
            sim.State.Now = start.AddHours(h);
            string kind = Offered();
            if (kind == nameof(OrderKind.CapturePort))
                ports++;
            else if (kind == nameof(OrderKind.LandBeach))
                beaches++;
            if (h < 3)
                Assert.True(Offered() == kind, "the same hour, the same offer");
        }
        Console.WriteLine($"    {ports} ports, {beaches} beaches in 120 hours");
        double share = (double)beaches / Math.Max(1, ports + beaches);
        Assert.True(ports > 0 && beaches > 0 && share > 0.12 && share < 0.40, $"{ports} ports, {beaches} beaches");
    }

    // ((Rework G3) The beach taken and its stores unloaded does the landing; taken ahead of its preparing, that phase is overtaken.)
    public static void ABeachheadEstablishedDoesTheOperation()
    {
        var (sim, group, cell, _) = OffABeach(Unlinked);
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        // (Its marked point here, but its cell a neighbour's: any beach within 20 nm of the point does.)
        LandCell named = cell.Neighbours.First();
        Assert.True(named.Id != cell.Id, "another cell");
        foreach (AdmiraltyOrder phase in phases)
        {
            phase.CellId = named.Id;
            phase.Area = group.Position;
        }
        Assert.True(sim.Admiralty.Accept(operation) == null && phases[0].Status == OrderStatus.Active, "accepted");
        Engagement e = BeachContact(sim);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag)), 1.5);
        Beachhead head = sim.Invasions.BeachheadAt(cell, player);
        Assert.True(head != null && !head.Established, "won, not established");
        Assert.True(phases.All(p => p.CellId == cell.Id && p.BeachLanded), "the operation follows the beach won");
        int points = sim.State.PointsOf(player);
        sim.Admiralty.Update(0);
        sim.Admiralty.Update(0);
        Assert.True(phases[0].Status == OrderStatus.Completed && phases[1].Status == OrderStatus.Active && operation.Status == OrderStatus.Active, $"unloading: overtaken, the landing under way ({phases[0].Status}, {phases[1].Status})");
        head.Established = true;
        sim.Admiralty.Update(0);
        Assert.True(phases[1].Status == OrderStatus.Completed && operation.Status == OrderStatus.Completed, $"{phases[1].Status}, {operation.Status}");
        Assert.True(sim.State.PointsOf(player) - points == (50 + 120 + 120) * Admiralty.RewardMultiplier, $"paid {sim.State.PointsOf(player) - points}");
    }

    // ((Rework G3) One landing, one pay: two beach operations under way marking the same waters, the one naming the cell counts it.)
    public static void OneLandingCountsForOneOperation()
    {
        var (sim, group, cell, _) = OffABeach(Unlinked);
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        AdmiraltyOperation first = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        sim.Admiralty.Accept(first);
        AdmiraltyOperation second = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        sim.Admiralty.Accept(second);
        List<AdmiraltyOrder> near = sim.Admiralty.PhasesOf(first).ToList(), named = sim.Admiralty.PhasesOf(second).ToList();
        near.ForEach(p => { p.CellId = cell.Neighbours.First().Id; p.Area = group.Position; });
        named.ForEach(p => { p.CellId = cell.Id; p.Area = GeoPoint.Offset(group.Position, 0, 10); });
        Engagement e = BeachContact(sim);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag)), 1.5);
        Assert.True(named.All(p => p.BeachLanded) && near.All(p => !p.BeachLanded), $"named {named[0].BeachLanded}, near {near[0].BeachLanded}");
    }

    // ((Rework G3) The land war walks over the beach while the operation runs: withdrawn, nothing paid, no penalty, no false paper.)
    public static void ABeachTheLandWarTookPaysNothing()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        sim.Admiralty.Accept(operation);
        int points = sim.State.PointsOf(player), renown = sim.State.RenownOf(player);
        sim.Fronts.SetOwner(sim.Fronts.Map.Cell(phases[0].CellId), player);
        sim.Admiralty.Update(0);
        sim.Admiralty.Update(0);
        Assert.True(operation.Status == OrderStatus.Cancelled && phases[0].Status == OrderStatus.Cancelled && phases[1].Status != OrderStatus.Completed, $"{operation.Status}, {phases[0].Status}, {phases[1].Status}");
        Assert.True(sim.State.PointsOf(player) == points && sim.State.RenownOf(player) == renown, "nothing paid or lost");
    }

    // ((Rework G3) A port already at its best, or one that isn't the group's best by more than the boost, isn't listed: the boost
    // would do nothing there.)
    public static void AFrontPortMustBeOneTheBoostHelps()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Fronts.PortSupply = (side, port) => 1;
        sim.Fronts.ForgetPortValues();
        sim.Fronts.ForgetGroups();
        Assert.True(sim.Fronts.FrontPorts(player).Count == 0, $"at full: none ({string.Join(", ", sim.Fronts.FrontPorts(player).Select(p => $"{p.Port.name} {p.Supply:0.00}"))})");
        string best = null;
        sim.Fronts.PortSupply = (side, port) => port.id == (best ??= port.id) ? 0.7 : 0.1;
        sim.Fronts.ForgetPortValues();
        sim.Fronts.ForgetGroups();
        Assert.True(sim.Fronts.FrontPorts(player).All(p => p.Port.id == best), $"the 0.1 ports, 0.35 with the boost, don't beat the 0.7 one ({string.Join(", ", sim.Fronts.FrontPorts(player).Select(p => p.Port.name))})");
    }

    // ((Rework G3) A beach on offer that the land war takes meanwhile: moot.)
    public static void ABeachTheLandWarTookLapses()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Admiralty.CaptureCandidate = null;
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.Amphibious);
        LandCell cell = sim.Fronts.Map.Cell(sim.Admiralty.PhasesOf(operation).First().CellId);
        sim.Fronts.SetOwner(cell, player);
        sim.Admiralty.Update(0);
        Assert.True(operation.Status == OrderStatus.Lapsed, $"moot ({operation.Status})");
    }

    // ((Rework G3: an escort mission of a convoy from a to b) A front short of supply: one phase, the convoy sailing as it's accepted, its
    // arrival the front's boost.)
    public static void AFrontShortOfSupplyGetsAnEscortMission()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        sim.Fronts.PortSupply = (side, port) => 0.1;
        sim.Fronts.ForgetPortValues();
        sim.Fronts.ForgetGroups();
        List<(BaseDefinition Port, string Front, double Supply)> ports = sim.Fronts.FrontPorts(player);
        foreach (var (port, front, supply) in ports)
            Console.WriteLine($"    {port.name} feeds {front}: supply {supply:0.00}, depot {sim.State.IsDepot(port)}");
        Assert.True(ports.Count > 0 && ports.SequenceEqual(ports.OrderBy(p => p.Supply).ToList()), "ports feeding the fronts, the hungriest first");
        foreach (var (port, _, _) in ports.Where(p => !sim.State.IsDepot(p.Port) && Supply.SourceOf(sim.State, p.Port) is BaseDefinition))
        {
            BaseDefinition depot = Supply.SourceOf(sim.State, port);
            sim.State.StockOf(depot.id).ShipFuelT = sim.State.TargetOf(depot.id).ShipFuelT + 50_000;
            sim.State.StockOf(port.id).ShipFuelT = 0;
        }
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(player, OperationTemplate.ConvoyRun);
        Assert.True(operation != null, "a run offered");
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        Console.WriteLine($"    {operation.Summary} {phases[0].Briefing}");
        Assert.True(phases.Count == 1 && phases[0].Kind == OrderKind.CoverConvoy && phases[0].TargetId == 0 && ports.Any(p => p.Port.id == phases[0].BaseId) && operation.Summary.Contains("feeds the"),
                    $"{phases.Count} phases: {string.Join(", ", phases.Select(p => p.Kind))}");
        Assert.True(sim.Admiralty.Accept(operation) == null && operation.Status == OrderStatus.Active && phases[0].TargetId != 0, "accepted: its convoy sails");
        Assert.True(!phases[0].Title.Contains("the run's convoy") && !phases[0].Briefing.Contains("the run's convoy"), phases[0].Title);
    }

    // ("Land on this beach") Refused with its reason: a group with no landing ships, a cell with no coast, our own ground (not a
    // beachhead); given on an enemy coastal cell; the preview says the terrain, the garrison, the division as the fog allows, the 8 h.
    public static void TheBeachOrderIsRefusedWithAReason()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        CampaignState state = sim.State;
        LandCell beach = RedBeach(sim, 39.80, 127.62);
        TaskForce lander = Landing(sim, sim.Invasions.BeachOf(beach, beach.Centre).Value.Sea);
        TaskForce warships = state.TaskForces.First(t => t.SideId == state.PlayerSideId && t.Convoy == null && sim.Invasions.LiftOf(t) == 0);
        Assert.True(sim.Invasions.BeachRefused(warships, beach, beach.Centre)?.Contains("no landing ships") == true, sim.Invasions.BeachRefused(warships, beach, beach.Centre));
        LandCell inland = sim.Fronts.Map.Cells.First(c => !c.Coast && sim.Fronts.OwnerOf(c) == "red");
        Assert.True(sim.Invasions.BeachRefused(lander, inland, inland.Centre)?.Contains("no coast") == true, sim.Invasions.BeachRefused(lander, inland, inland.Centre));
        LandCell ours = sim.Fronts.Map.Cells.First(c => c.Coast && sim.Fronts.OwnerOf(c) == state.PlayerSideId);
        Assert.True(sim.Invasions.BeachRefused(lander, ours, ours.Centre)?.Contains("is ours") == true, sim.Invasions.BeachRefused(lander, ours, ours.Centre));
        Assert.True(sim.Missions.LandBeach(warships, beach, beach.Centre) != null && warships.Mission?.Kind != MissionKind.LandBeach, "refused: no mission");
        Assert.True(sim.Invasions.BeachRefused(lander, beach, beach.Centre) == null, "an enemy coastal cell: it can");
        string preview = sim.Invasions.BeachPreview(lander, beach, seen: false);
        Console.WriteLine($"    {preview}");
        Assert.True(preview.Contains(beach.Terrain.ToString().ToLowerInvariant()) && preview.Contains("coastal garrison") && preview.Contains("unseen") && preview.Contains("8 h"),
                    "terrain, garrison, fog, 8 h");
        Assert.True(!sim.Invasions.BeachPreview(lander, beach, seen: true).Contains("unseen"), "seen: the division there or none");
        Assert.True(sim.Missions.LandBeach(lander, beach, beach.Centre) == null && lander.Mission.Kind == MissionKind.LandBeach && lander.Mission.CellId == beach.Id, "given");
        Assert.True(sim.Fronts.Map.CellAt(lander.Mission.Point.Lat, lander.Mission.Point.Lon) == beach && !sim.Nav.IsWater(lander.Mission.Point), "its beach on the cell's land");
        Assert.True(sim.Missions.Describe(lander).Contains("the battle for it") || sim.Missions.Describe(lander).Contains("sailing to land"), sim.Missions.Describe(lander));
    }

    // (Round I-19: "a small coastal garrison by terrain (1-3 battalions, more on a front line or near a city) plus the land war's division in
    // that cell if one is there, capped for playability") Plains 1, hills 2, mountains 3, +1 front line, +1 near a city; a division its battalions
    // by strength; the whole at most BeachMostBattalions; the defenders' vehicles the holder's mixes.
    public static void TheGarrisonIsByTerrain()
    {
        Assert.True(Invasions.CoastalGarrison(FrontTerrain.Plains, false, false) == 1 && Invasions.CoastalGarrison(FrontTerrain.Hills, false, false) == 2
                    && Invasions.CoastalGarrison(FrontTerrain.Mountains, false, false) == 3, "1-3 by terrain");
        Assert.True(Invasions.CoastalGarrison(FrontTerrain.Plains, true, false) == 2 && Invasions.CoastalGarrison(FrontTerrain.Hills, true, true) == 4
                    && Invasions.CoastalGarrison(FrontTerrain.Mountains, true, true) == 5, "more on a front line, near a city");
        Assert.True(Invasions.DivisionBattalions(new DivisionState { Strength = 100 }) == 5 && Invasions.DivisionBattalions(new DivisionState { Strength = 50 }) == 3
                    && Invasions.DivisionBattalions(new DivisionState { Strength = 100, Brigade = true }) == 2 && Invasions.DivisionBattalions(new DivisionState { Strength = 3 }) == 1,
                    "a division by its strength");
        var (g, each) = Invasions.Capped(3, new[] { 5, 2 });
        Assert.True(g == 3 && each.SequenceEqual(new[] { 3, 0 }), "capped: the garrison first, then the divisions");
        (g, each) = Invasions.Capped(1, new[] { 2 });
        Assert.True(g == 1 && each.SequenceEqual(new[] { 2 }), "under the cap: all");

        CampaignSim sim = PortAssaultTests.NewSim();
        foreach (var (name, lat, lon) in Places)
        {
            LandCell cell = RedBeach(sim, lat, lon);
            if (cell == null)
                continue;
            Invasions.BeachDefence d = sim.Invasions.DefenceOf(cell);
            Assert.True(d.GarrisonFull == Invasions.CoastalGarrison(cell.Terrain, d.FrontLine, d.NearCity) && d.Battalions <= Invasions.BeachMostBattalions, $"{name}: {cell}");
            int before = sim.Invasions.BeachDefenders(cell).Count;
            string type = sim.State.Definition.DivisionTemplate("Soviet", "infantry") != null ? "infantry" : "mechanised";
            DivisionState added = sim.Fronts.AddDivision("red", "Soviet", type, "Test Division", cell, 100);
            Invasions.BeachDefence with = sim.Invasions.DefenceOf(cell);
            Assert.True((with.Divisions.Any(x => x.Division == added) || d.Battalions == Invasions.BeachMostBattalions)
                        && with.Battalions == Math.Min(Invasions.BeachMostBattalions, d.Garrison + 5 + d.Divisions.Sum(x => x.Battalions)),
                        $"{name}: the division there defends too, capped ({with.Battalions})");
            List<(string Unit, string Nation, string DivisionId, int Battalion)> units = sim.Invasions.BeachDefenders(cell);
            Assert.True(units.Any(u => u.DivisionId == added.Id) && units.Count > before || d.Battalions == Invasions.BeachMostBattalions, $"{name}: its battalions among the defenders");
            Console.WriteLine($"    {name}: {cell.Terrain}{(d.FrontLine ? ", front line" : "")}{(d.NearCity ? ", near a city" : "")}: garrison {d.Garrison} bn, with a division {with.Battalions} bn, {units.Count} vehicles");
            sim.State.Fronts.Divisions.Remove(added);
        }
    }

    // On the game's own DEM (Geo/Seabed) at several beaches: the defenders round the beach's defence point (as they are, and the cap's 6
    // battalions' worth) and a landing of 5 battalions placed on land, all of them; most of the landing with a waypoint towards the defence.
    public static void TheBeachBattleStandsOnTheDem()
    {
        if (!Directory.Exists(Terrain))
            throw new Exception($"no DEM at {Terrain}");
        CampaignSim sim = PortAssaultTests.NewSim();
        var files = new SeabedFiles(Terrain, p => sim.Nav.DepthM(p));
        int checkedBeaches = 0;
        var said = new List<string>();
        foreach (var (name, lat, lon) in Places)
        {
            LandCell cell = RedBeach(sim, lat, lon);
            if (cell == null)
                continue;
            var (beach, sea) = sim.Invasions.BeachOf(cell, cell.Centre).Value;
            GeoPoint centre = sim.Invasions.DefencePoint(beach, sea);
            Seabed bed = files.Around(centre);
            Assert.True(bed != null, $"{name}: the DEM read ({files.Failure})");
            double Height(GeoPoint p) => -bed.DepthM(p);
            foreach (int defenders in new[] { sim.Invasions.BeachDefenders(cell).Count, 27 })
            {
                const int landing = 22;
                PortAssault.Placed placed = PortAssault.Place(Height, centre, GeoPoint.Offset(sea, GeoPoint.BearingDeg(beach, sea), 8), defenders, landing);
                Assert.True(placed.Garrison.Count == defenders && placed.Landing.Count == landing, $"{name}: room for all ({placed.Garrison.Count}/{defenders}, {placed.Landing.Count}/{landing})");
                Assert.True(placed.Garrison.Concat(placed.Landing).All(p => Height(p) >= PortAssault.LandM), $"{name}: every one on the DEM's land");
                int aimed = placed.Aims.Count(a => a != null);
                Assert.True(aimed * 10 >= landing * 6, $"{name}: most have a waypoint ({aimed}/{landing})");
                said.Add($"{name} {defenders}+{landing}, {aimed} aimed");
            }
            checkedBeaches++;
        }
        Assert.True(checkedBeaches >= 4, $"the beaches checked ({checkedBeaches})");
        Console.WriteLine("    " + string.Join("; ", said));
    }

    // The battle for the beach in the campaign: within the landing distance the contact (Ashore, its cell and defence point); the plan's
    // defenders the beach's (every one the objective, the TakeBeach trigger's), the landing's vehicles ashore, all on the DEM's land.
    public static void TheBeachBattleIsPlannedAsTheRuleSays()
    {
        var (sim, group, cell, beach) = OffABeach();
        Engagement e = BeachContact(sim);
        Assert.True(e?.Landing?.Ashore == true && e.Landing.Beach && e.Landing.BeachCellId == cell.Id && e.Landing.BaseId == null, "the battle for the beach's contact");
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        List<BattleUnit> ours = plan.Units.Where(u => u.AshoreShipId != 0).ToList(), theirs = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).ToList();
        Assert.True(ours.Count == sim.Invasions.LandingForce(group).Sum(f => f.Units.Count) && ours.All(u => u.Ashore), $"the landing's vehicles ashore ({ours.Count})");
        Assert.True(theirs.Count == sim.Invasions.BeachDefenders(cell).Count && theirs.All(u => u.Ashore && u.SideId == "red"), $"the beach's defenders ({theirs.Count})");
        Assert.True(plan.Objectives.Any(o => o.Key == "TakeBeach" && o.UnitTags.Count == theirs.Count && theirs.All(t => o.UnitTags.Contains(t.Tag)) && o.Message != null),
                    "the mission's objective on the same units as the campaign's rule");
        Seabed bed = sim.Battles.Seabed.Around(e.Point);
        Assert.True(ours.Concat(theirs).All(u => -bed.DepthM(u.Position) >= PortAssault.LandM), "every one on the DEM's land");
        Assert.True(sim.Invasions.Support(plan, new HashSet<string>(), group.SideId, ours: true) > 0, "the landing group's gunfire support");
        // (Not again within BeachContactHours.)
        Assert.True(BeachContact(sim) == null, "one contact, not every step");
        // (Out of reach: none.)
        sim.State.BeachContacts.Clear();
        group.Position = GeoPoint.Offset(beach, GeoPoint.BearingDeg(beach, group.Position), Invasions.BeachNm + 5);
        Assert.True(BeachContact(sim) == null, "beyond the landing distance: none");
    }

    // (Round I-4: "auto-resolve plays the same rules") The ground exchange's odds at a beach: 5 US Marine battalions with an amphibious group's
    // own guns (+13 %) against a coastal garrison of 1 to 5 battalions, and 6 (a garrison and a division, the cap); fewer the more defend.
    // Auto-resolved, the battle for the beach goes through the same exchange, seeded.
    public static void TheBeachOddsArePlausible()
    {
        List<string> Units(string mix, int battalions) => PortAssaultTables.Force(PortAssaultTables.Mixes[mix], battalions, 1985).SelectMany(b => b).ToList();
        double Odds(int landing, int battalions, double support)
        {
            List<string> marines = Units("USMC", landing), defenders = Units("NorthKorea", battalions);
            int taken = 0;
            for (int seed = 0; seed < 400; seed++)
            {
                int n = 0;
                var fighters = marines.Select(u => new PortAssault.Fighter { Tag = $"a{n++}", Attacker = true, Rating = PortAssaultTables.GroundRating(u) })
                    .Concat(defenders.Select(u => new PortAssault.Fighter { Tag = $"d{n++}", Attacker = false, Rating = PortAssaultTables.GroundRating(u) })).ToList();
                if (PortAssault.Ground(fighters, support, 0, seed).Taken)
                    taken++;
            }
            return taken / 400.0;
        }
        double[] odds = Enumerable.Range(1, Invasions.BeachMostBattalions).Select(b => Odds(5, b, 0.13)).ToArray();
        Console.WriteLine($"    5 bn USMC (+13 %) against 1-6 bn: {string.Join(" / ", odds.Select(o => $"{o:P0}"))}; 3 bn unsupported {Odds(5, 3, 0):P0}, "
                          + $"with escorts (+40 %) {Odds(5, 3, 0.4):P0}; 4 bn with escorts {Odds(5, 4, 0.4):P0}; 6 bn: 7 bn with escorts {Odds(7, 6, 0.4):P0}, 10 bn {Odds(10, 6, 0.4):P0}");
        Assert.InRange(odds[0], 0.9, 1, "a plains garrison of 1");
        Assert.InRange(odds[2], 0.3, 0.95, "a mountain garrison of 3");
        Assert.InRange(odds[5], 0, 0.4, "the cap's 6");
        for (int i = 1; i < odds.Length; i++)
            Assert.True(odds[i] <= odds[i - 1] + 0.05, $"fewer the more defend ({i + 1} bn)");

        string Settle()
        {
            var (sim, group, cell, _) = OffABeach();
            Engagement e = BeachContact(sim);
            var d = new Deployment();
            d.TaskForces.Add(group);
            BattlePlan battle = sim.Battles.Plan(e, d);
            AutoResolve.Outcome naval = AutoResolve.Resolve(battle, sim.Catalog, 5);
            sim.Battles.Apply(battle, naval.Destroyed, naval.Hours, naval.Fired, autoResolved: true, damage: naval.Damage, airWingLost: naval.AirWingLost,
                              wingUsed: naval.WingUsed, log: naval.Log);
            return $"{sim.Fronts.OwnerOf(cell)} {battle.Engagement.Landing.GroundText} {sim.State.Reports.Last().Landing}";
        }
        string one = Settle(), two = Settle();
        Assert.True(one == two, $"seeded: {one} / {two}");
        Console.WriteLine($"    auto-resolved: {one}");
    }

    // (A beachhead joins the land war; away from a front it pushes for the nearest enemy port.) Every defender destroyed:
    // the cell ours, the landing's battalions ashore as divisions (every 5 one), attached to a corps, the cell its side's entry, the front open,
    // the beachhead kept aiming at the nearest enemy port on its land; the group unloading, its ships empty; no supply until the 8 h are over
    // (no starting stock); then established, the line 75 % of the nearest port's lane, the group free.
    public static void AWonBeachJoinsTheLandWarAndACorps()
    {
        var (sim, group, cell, head, landed) = Won(out int battalions);
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        var formations = PortAssault.Formations(Enumerable.Repeat(1.0, battalions).ToList(), Invasions.PortBattalions);
        Assert.True(sim.Fronts.OwnerOf(cell) == player && head != null && !head.Established, "the beach ours, the beachhead kept, not yet established");
        Assert.True(landed.Count == formations.Count && landed.All(d => d.CellId == cell.Id) && landed.Count(d => !d.Brigade) == formations.Count(f => !f.Brigade),
                    $"{battalions} battalions: {string.Join(", ", landed)}");
        Assert.True(head.Divisions.SequenceEqual(landed.Select(d => d.Id)), "its divisions");
        Assert.True(sim.Fronts.Standing(sim.Fronts.FrontOf(cell)).Entries.TryGetValue(player, out string entry) && entry == cell.Id, "the beachhead its side's entry");
        Assert.True(sim.Fronts.Standing(sim.Fronts.FrontOf(cell)).Open, "its front open");
        Assert.True(head.Aim != null && state.OwnerOf(head.Aim) == "red", $"pushing for an enemy port: {state.Base(head.Aim)?.name}");
        sim.Corps.Resolve();
        Assert.True(landed.All(d => sim.Corps.CorpsIdOf(d) != null), "attached to a corps");
        Assert.True(sim.Invasions.Battalions(group) == 0 && group.Mission?.Kind == MissionKind.LandBeach && group.Mission.HoldSince == state.Now, "its ships empty, unloading");
        Assert.True(sim.Missions.Describe(group).Contains("unloading over the beach"), sim.Missions.Describe(group));
        Assert.True(state.Reports.Last().Landing?.Contains("won") == true, state.Reports.Last().Landing);
        // (No starting stock: nothing until established.)
        sim.Fronts.ForgetPortValues();
        Assert.True(sim.Fronts.SupplyAt(cell, player) == 0 && sim.Fronts.BeachheadSupply(head).OverTheBeach == null, "no supply while unloading");
        Assert.True(FrontReadout.BeachNote(sim.Fronts, state, sim.Fronts.FrontOf(cell), player)?.Contains("unloading") == true, "the readout: unloading");
        state.Now = state.Now.AddHours(Invasions.BeachUnloadHours - 1);
        sim.FrontOutcomes.Update();
        Assert.True(!head.Established && group.Mission?.Kind == MissionKind.LandBeach, "7 h: still unloading");
        state.Now = state.Now.AddHours(1);
        sim.FrontOutcomes.Update();
        Assert.True(head.Established && group.Mission == null, "8 h: established, the group free");
        // (I6: 75 % of the nearest port's lane, its stocks not counted.)
        var (port, value) = sim.Fronts.BeachLine(head);
        Assert.True(port != null && Math.Abs(value - LandFronts.BeachShare * sim.Fronts.PortSupply(player, port)) < 1e-9, $"75 % of {port?.name}'s lane: {value:P0}");
        BaseDefinition nearest = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == player && sim.Fronts.HasLane(player, b))
            .OrderBy(b => GeoPoint.DistanceNm(cell.Centre, state.Position(b))).First();
        Assert.True(port == nearest, $"the nearest port of ours with a lane: {nearest.name}");
        Assert.True(value > 0 && Math.Abs(sim.Fronts.SupplyAt(cell, player) - Math.Min(1, value)) < 1e-9 && sim.Fronts.BeachheadSupply(head).OverTheBeach == port.id,
                    $"supplied over the beach: {sim.Fronts.SupplyAt(cell, player):P0}");
        string note = FrontReadout.BeachNote(sim.Fronts, state, sim.Fronts.FrontOf(cell), player);
        Console.WriteLine($"    {note}");
        Assert.True(note.Contains($"supplied over the beach from {port.name}, 75 % of its lane's quality"), note);
    }

    // ((1.0.1 package 7, item 8: the beachhead supply line) Our beachhead on the map (Core/Sim/OurBeachheads, read by
    // UI/Map/OurBeachLayer): unloading, its countdown and no line; established, "From <port> · 54 %" and the line from the port feeding it
    // (LandFronts.BeachLine); its lane delivering nothing, "No supply: line cut"; the marks' signature unchanged while nothing they show
    // changes (the layer never redraws them); the enemy's beachhead marks untouched by ours.
    public static void OurBeachheadIsMarkedWithItsLineOverTheBeach()
    {
        var (sim, _, cell, head, _) = Won();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        List<OurBeachMark> marks = OurBeachheads.Marks(sim, player);
        Assert.True(marks.Count == 1 && marks[0].State == OurBeachState.Unloading && marks[0].Box.StartsWith("Unloading until ") && marks[0].From == null
                    && marks[0].Key == "b:" + cell.Id && marks[0].Label == "BEACHHEAD", $"unloading: {marks.FirstOrDefault()?.Box}");
        Assert.True(EnemyBeachheads.Marks(sim, player, new List<(GeoPoint, double)>()).All(m => m.CellId != cell.Id), "not among the enemy's");
        state.Now = state.Now.AddHours(Invasions.BeachUnloadHours);
        sim.FrontOutcomes.Update();
        Assert.True(head.Established, "(established)");
        var (port, value) = sim.Fronts.BeachLine(head);
        OurBeachMark mark = OurBeachheads.Marks(sim, player).Single();
        Assert.True(mark.State != OurBeachState.Unloading && mark.State != OurBeachState.Cut && mark.Box == $"From {port.name} · {value * 100:0} %"
                    && mark.From is GeoPoint from && GeoPoint.DistanceNm(from, state.Position(port)) < 0.01, $"supplied: {mark.Box} ({mark.State})");
        Assert.True(mark.Tip.Contains($"Supplied over the beach from {port.name}:") && mark.Tip.EndsWith("Ends once it is joined to our lines by land."), mark.Tip);
        var a = new ViewSignature();
        OurBeachheads.Sign(a.Begin(), OurBeachheads.Marks(sim, player));
        Assert.True(a.Changed(), "(signed)");
        OurBeachheads.Sign(a.Begin(), OurBeachheads.Marks(sim, player));
        Assert.True(!a.Changed(), "nothing changed: the same signature, never redrawn");
        sim.Fronts.PortSupply = (side, p) => 0;
        sim.Fronts.ForgetPortValues();
        OurBeachMark cut = OurBeachheads.Marks(sim, player).Single();
        Assert.True(cut.State == OurBeachState.Cut && cut.Box == "No supply: line cut" && cut.From != null, $"cut: {cut.Box}");
        OurBeachheads.Sign(a.Begin(), OurBeachheads.Marks(sim, player));
        Assert.True(a.Changed(), "cut: the signature changed, redrawn once");
    }

    // (Round I-6: "the line disappears once a land connection to a port exists") A cut line starves: the port's lane giving nothing, the
    // beachhead cut off, its divisions (supplied once) losing their organisation as a pocket's; a port of ours on the beachhead's ground: the
    // group served by it, the beachhead forgotten (its line gone, told).
    public static void TheLineGoesOnALandLinkAndACutLineStarves()
    {
        var (sim, _, cell, head, landed) = Won();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        state.Now = state.Now.AddHours(Invasions.BeachUnloadHours);
        sim.FrontOutcomes.Update();
        Assert.True(head.Established, "established");
        // A cut line: the lanes deliver nothing.
        Func<string, BaseDefinition, double> lanes = sim.Fronts.PortSupply;
        Hours(sim, 1);
        Assert.True(landed.All(d => d.WasSupplied), "supplied once, over the beach");
        sim.Fronts.PortSupply = (side, port) => 0;
        sim.Fronts.ForgetPortValues();
        Assert.True(sim.Fronts.CutOff(cell.Index, sim.Fronts.SideIndex(player)) && sim.Fronts.SupplyAt(cell, player) == 0, "the line cut: cut off");
        Assert.True(FrontReadout.BeachNote(sim.Fronts, state, sim.Fronts.FrontOf(cell), player)?.Contains("cut") == true, "the readout: cut");
        DivisionState first = landed.First(d => state.Fronts.Divisions.Contains(d));
        double org = first.Organisation, full = sim.Fronts.Battle.FullOrganisation(first);
        Hours(sim, 6);
        Assert.True(!state.Fronts.Divisions.Contains(first) || first.Organisation <= org - full * 6 / LandBattle.CutOffHours * 0.9, $"starving as a pocket: {org:0} -> {first.Organisation:0}");
        sim.Fronts.PortSupply = lanes;
        sim.Fronts.ForgetPortValues();
        // A land link: a port on its coast ours, its ground joined to the beachhead's by ours (the cells between handed over, nearest first).
        string linkId = cell.Ports.Select(p => p.BaseId).FirstOrDefault(id => sim.Fronts.PortCellOf(id) >= 0);
        Assert.True(linkId != null, "a port on the beachhead's coast");
        LandCell walk = sim.Fronts.Map.Cells[sim.Fronts.PortCellOf(linkId)];
        if (sim.Fronts.OwnerOf(walk) != player)
            sim.Fronts.HandOver(walk, player);
        for (int guard = 0; guard < 40 && walk != cell; guard++)
        {
            walk = walk.Neighbours.OrderBy(n => GeoPoint.DistanceNm(n.Centre, cell.Centre)).First();
            if (sim.Fronts.OwnerOf(walk) != player)
                sim.Fronts.HandOver(walk, player);
        }
        state.BaseOwner[linkId] = player;
        sim.Fronts.ForgetPortValues();
        Assert.True(sim.Fronts.BeachheadSupply(head).Linked, $"joined to a port of ours ({state.Base(linkId)?.name})");
        sim.FrontOutcomes.Update();
        Assert.True(sim.Invasions.BeachheadAt(cell, player) == null && state.Messages.Any(m => m.Text.Contains("joined to our supply")), "the beachhead forgotten, its line gone");
        Assert.True(FrontReadout.BeachNote(sim.Fronts, state, sim.Fronts.FrontOf(cell), player) == null, "no line in the readout");
    }

    // (Round I-3: "later landings reinforce a beachhead (strength or a new division; an entry point like a port)") A landing group ordered onto
    // our beachhead: no battle, unloading 8 h within the landing distance, then its battalions ashore: every 5 a new division, the rest
    // strengthening the beachhead's weakest division; its ships empty.
    public static void ALandingReinforcesABeachhead()
    {
        var (sim, group, cell, head, landed) = Won();
        CampaignState state = sim.State;
        state.Now = state.Now.AddHours(Invasions.BeachUnloadHours);
        sim.FrontOutcomes.Update();
        // (The same group's landing ships embarked again, as in a port of ours.)
        state.Fronts.EmptyShips.RemoveAll(e => group.Ships.Any(s => s.Id == e.ShipId));
        int battalions = sim.Invasions.Battalions(group);
        Assert.True(battalions >= Invasions.PortBattalions, $"{battalions} battalions aboard again");
        DivisionState weak = landed.First();
        weak.Strength = 50;
        string refused = sim.Invasions.BeachRefused(group, cell, cell.Centre) ?? sim.Missions.LandBeach(group, cell, cell.Centre);
        Assert.True(refused == null, $"to our beachhead ({refused})");
        Assert.True(BeachContact(sim) == null, "no battle at our own beachhead");
        sim.Missions.Update();
        Assert.True(group.Mission?.HoldSince == state.Now, $"unloading: {sim.Missions.Describe(group)}");
        int divisions = state.Fronts.Divisions.Count;
        state.Now = state.Now.AddHours(Invasions.BeachUnloadHours);
        sim.FrontOutcomes.Update();
        int whole = battalions / Invasions.PortBattalions, rest = battalions % Invasions.PortBattalions;
        List<DivisionState> made = state.Fronts.Divisions.Skip(divisions).ToList();
        Assert.True(made.Count(d => !d.Brigade) == whole && made.All(d => d.CellId == cell.Id), $"{whole} new division(s): {string.Join(", ", made)}");
        Assert.True(rest == 0 || weak.Strength > 50, $"the rest strengthens the weakest: {weak}");
        Assert.True(sim.Invasions.Battalions(group) == 0 && group.Mission == null && head.Divisions.Count == landed.Count + made.Count, "its ships empty, free; the beachhead's divisions");
    }

    // (Round I-19: the player's landings land by order) H's coast landing is no longer the player's: a landing group stopped off an enemy coast
    // with no order lands nothing; an older save's hold already under way still lands.
    public static void HsCoastLandingIsNoLongerThePlayers()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        LandCell beach = RedBeach(sim, 39.80, 127.62);
        TaskForce group = Landing(sim, sim.Invasions.BeachOf(beach, beach.Centre).Value.Sea);
        group.Mission = null;
        sim.FrontOutcomes.Update();
        sim.State.Now = sim.State.Now.AddHours(5);
        sim.FrontOutcomes.Update();
        Assert.True(sim.Fronts.OwnerOf(beach) == "red" && sim.Invasions.Battalions(group) > 0 && sim.State.Fronts.LandingHolds.Count == 0, "no coast landing for the player");
        sim.State.Fronts.LandingHolds[group.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = sim.State.Now.AddHours(-5);
        sim.FrontOutcomes.Update();
        Assert.True(sim.Invasions.Battalions(group) == 0, "an older save's hold under way lands");
    }

    // The save round trip keeps the beachhead, the mission's cell and its unloading clock; an older save (no beachheads) loads with none.
    public static void ABeachheadRoundTripsAndAnOlderSaveLoads()
    {
        var (sim, group, cell, head, _) = Won();
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "beach" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        Beachhead again = loaded.Fronts.Beachheads.Single();
        Assert.True(again.CellId == head.CellId && again.Aim == head.Aim && again.Divisions.SequenceEqual(head.Divisions) && again.LandedAt == head.LandedAt && !again.Established, "the beachhead");
        TaskForce g = loaded.TaskForces.First(t => t.Id == group.Id);
        Assert.True(g.Mission?.Kind == MissionKind.LandBeach && g.Mission.CellId == cell.Id && g.Mission.HoldSince == group.Mission.HoldSince, "its unloading");
        CampaignSim fresh = PortAssaultTests.NewSim();
        string old = CampaignSave.Write(fresh.State, header).Replace("\"Beachheads\":[],", "");
        Assert.True(!old.Contains("Beachheads"), "(the field gone, as in an older save)");
        CampaignState older = CampaignSave.Read(old, fresh.State.Definition, out _, out refused);
        Assert.True(older != null && older.Fronts.Beachheads.Count == 0, $"an older save: none ({refused})");
    }
    // A beach won ashore while the naval fight was lost, the landing group routed 61 nm off its mission ended: its
    // LandBeach mission given back, it sails back and unloads, and the beachhead is established 8 h after it is back in reach; with no
    // landing ships left, the player told it stands unestablished.
    public static void ABeachWonAfterALostSeaFightIsStillEstablished()
    {
        var (sim, group, cell, beach) = OffABeach(Unlinked);
        CampaignState state = sim.State;
        Engagement e = BeachContact(sim);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        group.Mission = null;
        group.Position = GeoPoint.Offset(beach, GeoPoint.BearingDeg(beach, group.Position), 61);
        sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag)), 1.5);
        Beachhead head = sim.Invasions.BeachheadAt(cell, state.PlayerSideId);
        Assert.True(head != null && group.Mission?.Kind == MissionKind.LandBeach && group.Mission.CellId == cell.Id && group.Mission.HoldSince == null, "its mission given back");
        Assert.True(state.Messages.Any(m => m.Text.Contains("was driven off the beach")), "told");
        group.Position = sim.Invasions.BeachOf(cell, cell.Centre).Value.Sea;
        sim.Missions.Update();
        Assert.True(group.Mission?.HoldSince == state.Now, $"back in reach: unloading ({sim.Missions.Describe(group)})");
        state.Now = state.Now.AddHours(Invasions.BeachUnloadHours);
        sim.FrontOutcomes.Update();
        Assert.True(head.Established && group.Mission == null, "established");

        var (sim2, group2, cell2, _) = OffABeach(Unlinked);
        Engagement e2 = BeachContact(sim2);
        var d2 = new Deployment();
        d2.TaskForces.Add(group2);
        BattlePlan plan2 = sim2.Battles.Plan(e2, d2);
        var lost = new HashSet<string>(plan2.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag));
        group2.Mission = null;
        group2.Ships.RemoveAll(s => sim2.Invasions.LiftOf(s) > 0);
        sim2.Battles.Apply(plan2, lost, 1.5);
        Assert.True(sim2.State.Messages.Any(m => m.Text.Contains("ashore but not established")) || sim2.Invasions.BeachheadAt(cell2, sim2.State.PlayerSideId) == null,
                    "no landing ships left: told it stands unestablished");

        // ((Audit L24) Every ship of the landing group sunk while its troops won ashore: the beach still won, not "never got ashore".)
        var (sim3, group3, cell3, _) = OffABeach(Unlinked);
        Engagement e3 = BeachContact(sim3);
        var d3 = new Deployment();
        d3.TaskForces.Add(group3);
        BattlePlan plan3 = sim3.Battles.Plan(e3, d3);
        var sunk = new HashSet<string>(plan3.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective || u.Kind == BattleUnitKind.Ship && u.TaskForce == group3).Select(u => u.Tag));
        sim3.Battles.Apply(plan3, sunk, 1.5);
        string player3 = sim3.State.PlayerSideId;
        Assert.True(!sim3.State.TaskForces.Contains(group3), "(the landing group sunk whole)");
        Assert.True(sim3.Invasions.BeachheadAt(cell3, player3) != null && sim3.Fronts.OwnerOf(cell3) == player3 && !sim3.State.Messages.Any(m => m.Text.Contains("never got ashore"))
                    && sim3.State.Messages.Any(m => m.Text.Contains("ashore but not established")),
                    $"the beach won, unestablished: {string.Join(" | ", sim3.State.Messages.Where(m => m.Kind == MessageKind.Landing).Select(m => m.Text))}");
    }

    // "Call off" on a battle for a beach: no throw; the landing group stops, its mission over.
    public static void CallingOffABeachBattleWorks()
    {
        var (sim, group, _, _) = OffABeach();
        Engagement e = BeachContact(sim);
        sim.Invasions.CallOff(e);
        Assert.True(sim.State.PendingEngagement == null && group.Mission == null && sim.State.Messages.Any(m => m.Text.Contains("is broken off")), "called off");
    }

    // A cell holding an enemy port is refused ("invade it instead"); a beachhead in Korea, fed across the sea from
    // Sasebo by H's rule elsewhere, gets nothing before it is established (no starting stock); one joined to our supply before it is
    // established is forgotten, the readout following the real supply; a new order cutting the unloading short warns.
    public static void TheBeachRulesHold()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        TaskForce lander = Landing(sim, new GeoPoint(39.5, 128.5));
        LandCell port = sim.Fronts.Map.Cells.First(c => c.Coast && sim.Fronts.OwnerOf(c) == "red"
                                                        && c.BaseIds.Any(id => sim.State.Base(id) is BaseDefinition b && b.kind != BaseKind.AirBase && sim.Invasions.Invadable(b, "blue")));
        Assert.True(sim.Invasions.BeachRefused(lander, port, port.Centre)?.Contains("invade it instead") == true, sim.Invasions.BeachRefused(lander, port, port.Centre));

        var (korea, group, cell, head, _) = Won("Hamhung");
        string player = korea.State.PlayerSideId;
        korea.Fronts.ForgetPortValues();
        Assert.True(!korea.Fronts.BeachheadSupply(head).Linked && korea.Fronts.SupplyAt(cell, player) == 0, $"Korea's beachhead: nothing across the sea ({korea.Fronts.SupplyAt(cell, player):P0})");
        // (A new order while unloading: warned.)
        korea.Missions.Course(group, GeoPoint.Offset(group.Position, 180, 30), append: false);
        Assert.True(korea.State.Messages.Any(m => m.Level == MessageLevel.Alert && m.Text.Contains("stops unloading over the beach")), "warned");
        // (Joined to our supply before it is established: forgotten.)
        LandCell walk = cell;
        for (int guard = 0; guard < 60 && korea.Fronts.BeachheadSupply(head).Linked == false; guard++)
        {
            walk = walk.Neighbours.OrderBy(n => korea.Fronts.OwnerOf(n) == player ? 1 : 0).ThenBy(n => GeoPoint.DistanceNm(n.Centre, new GeoPoint(37.5, 127.0))).First();
            if (korea.Fronts.OwnerOf(walk) != player)
                korea.Fronts.HandOver(walk, player);
            korea.Fronts.ForgetPortValues();
        }
        Assert.True(korea.Fronts.BeachheadSupply(head).Linked && !head.Established, "joined to our ground before established");
        Assert.True(FrontReadout.BeachNote(korea.Fronts, korea.State, korea.Fronts.FrontOf(cell), player) == null, "the readout follows the real supply");
        korea.FrontOutcomes.Update();
        Assert.True(korea.Invasions.BeachheadAt(cell, player) == null, "forgotten");
    }
}