using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework F3-2) The player's region and fleet commanders (AI/RegionCommand): a region's
// work for its task forces (port groups used, a threatened base guarded, an enemy hunted, a lane covered, patrols), its "needs orders" from
// below, its lanes' escorts within its cap; a fleet's moves between its regions by threat (at most one a group each 12 h; (1.0.5, A2) each 6 h, as many a plan as needed), its land-attack
// strikes (the region's never); stance, priorities and Call me for passed down, the player's own kept; the enemy AI unchanged; saves.
internal static class RegionCommandTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The tests' world with Pacific 1985's fleets and regions (SectorTests.World), nothing of red's at sea, red's AI asleep; `depots`: Yokosuka
    // and Vladivostok depots and the lanes drawn; `evenOdds`: the game's odds (what joins counted, TestWorld's evenOdds).
    private static CampaignSim World(bool depots = false, bool evenOdds = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            if (depots)
            {
                c.Base("yokosuka").depot = true;
                c.Base("vladivostok").depot = true;
            }
        }, evenOdds: evenOdds);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        if (depots)
            sim.Lanes.Update();
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static string RegionOf(CampaignSim sim, TaskForce group) => sim.State.Command.SectorOf(NodeOf(sim, group))?.SectorId;

    // A red group put at sea at `at` (Frunze Group), its last ships taken off until `own` takes it on under Hold.
    private static TaskForce RedAt(CampaignSim sim, GeoPoint at, TaskForce own = null)
    {
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = at;
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        Commander c = sim.AI.Commander;
        while (own != null && !CommandRules.Accepts(Stance.Hold, c.Strength(own), c.Strength(frunze)) && frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        return frunze;
    }

    private static void Automate(CampaignSim sim, CommandNode node)
    {
        sim.State.Command.Set(node, Automation.Automatic);
        sim.State.Command.Sync(sim.State);
    }

    // (A group in port without a mission is its superior's to use) The Sea of Japan released: ((1.0.5, A2: mostly at sea,
    // moved from "one sent out on its patrol (Hold: one) ...; the other a ready reserve in port") both its flotillas in
    // Maizuru sent out, each on its own station inside it, told once with its reason; kept, not given again. Under direct control, none.
    public static void ARegionSendsPortGroupsOnPatrol()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        sim.AI.CommandNow();
        Assert.True(tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce).All(n => n.TaskedBy == 0), "under direct control: nothing given");
        Automate(sim, region);
        sim.AI.CommandNow();
        List<TaskForce> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId)).ToList();
        Assert.True(run.Count >= 2, $"its task forces ({run.Count})");
        string Jobs() => string.Join(", ", run.Select(t => $"{t.Name}: {NodeOf(sim, t).Job}"));
        List<TaskForce> patrolling = run.Where(t => Commander.PatrolStation(NodeOf(sim, t).Job) != null).ToList();
        Assert.True(patrolling.Count == run.Count, $"every one sent on patrol ({Jobs()})");
        Assert.True(patrolling.Select(t => Commander.PatrolStation(NodeOf(sim, t).Job)).Distinct().Count() == patrolling.Count, $"each its own station ({Jobs()})");
        foreach (TaskForce t in patrolling)
        {
            CommandNode node = NodeOf(sim, t);
            Assert.True(node.TaskedBy == region.Id && node.Work?.Kind == MissionKind.Patrol && sim.State.Sectors.SectorAt(node.Work.Point) == "sea_of_japan", "its patrol inside the region");
            Assert.True(t.AtSea || tree.Memory.TaskOf(t.Id) is CommandSortieTask, "out of port");
            // ((1.0.5, A2) Its station and reason in its Doing; no line of its own (no "sailing to take up its
            // mission again" either): the round's patrols said together.)
            Assert.True(node.Doing.StartsWith("ordered by Sea of Japan (") && node.Doing.Contains(" to patrol "), $"its reason in its Doing ({node.Doing})");
            Assert.True(sim.State.Messages.All(m => !m.Text.Contains(t.Name)), $"no line of its own ({string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains(t.Name)).Select(m => m.Text))})");
        }
        // ((Rework F4) Its commander named: "Sea of Japan (RADM ...): ...". Two or more patrols in a round: one line.)
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Sea of Japan (") && m.Text.EndsWith($"): {patrolling.Count} groups to their patrol stations.")) == 1,
                    $"told once, together ({string.Join(" | ", sim.State.Messages.Select(m => m.Text))})");
        int told = sim.State.Messages.Count;
        List<string> before = run.Select(t => NodeOf(sim, t).Job).ToList();
        sim.AI.CommandNow();
        Assert.True(run.Select(t => NodeOf(sim, t).Job).SequenceEqual(before), $"the patrols kept, not given twice ({Jobs()})");
        Assert.True(sim.State.Messages.Skip(told).All(m => !m.Text.StartsWith("Sea of Japan (")), "kept: nothing said");
    }

    // (1.0.1 oilers, players: the allied commander sent the Darwin Replenishment Group on patrol) The Sea of Japan released with only
    // replenishment ships in its port groups: none sent on patrol (a warship's or a submarine's job).
    public static void ARegionSendsNoReplenishmentGroupOnPatrol()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        List<TaskForce> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId)).ToList();
        Assert.True(run.Count >= 2, $"its task forces ({run.Count})");
        sim.State.Definition.replenishment = Pacific.replenishment;
        foreach (Hull ship in run.SelectMany(t => t.Ships))
        {
            ship.UnitIni = "usn_ao_t2";
            ship.Variant = null;
        }
        Automate(sim, region);
        sim.AI.CommandNow();
        Assert.True(run.All(t => NodeOf(sim, t).Work == null), $"no oiler sent out ({string.Join(", ", run.Select(t => $"{t.Name}: {NodeOf(sim, t).Job}"))})");
    }

    // A red surface group 150 nm off Maizuru inside the Sea of Japan: Maizuru guarded first (Guard a base), the other flotilla hunting it
    // (intercept, a Hunt round where it was seen) when strong enough; under Defend no intercept, the guard still ((1.0.5, A2: moved from "the
    // guard only") and the other flotilla patrolling one of its other bases' approaches, nothing else).
    public static void ARegionGuardsAThreatenedBaseAndIntercepts()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce weaker = new[] { Group(sim, "Escort Flotilla 2"), Group(sim, "Escort Flotilla 3") }.OrderBy(t => sim.AI.Commander.Strength(t)).First();
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), weaker);
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "sea_of_japan", "red inside the region");
        Automate(sim, region);
        sim.AI.CommandNow();
        var jobs = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => n.Job).ToList();
        Assert.True(jobs.Contains("guard:maizuru") && jobs.Count(j => j?.StartsWith("guard:") == true) == 1, $"Maizuru guarded, the nearest only ({string.Join(", ", jobs)})");
        CommandNode guard = tree.Children(region).First(n => n.Job == "guard:maizuru");
        Assert.True(guard.Work?.Kind == MissionKind.GuardBase && guard.Work.BaseId == "maizuru", "a Guard a base order");
        Assert.True(jobs.Contains($"intercept:{red.Id}"), $"the enemy hunted ({string.Join(", ", jobs)})");
        Assert.True(tree.Children(region).First(n => n.Job == $"intercept:{red.Id}").Work?.Kind == MissionKind.Hunt, "a Hunt");

        CampaignSim defend = World();
        CommandNode held = defend.State.Command.SectorNode("sea_of_japan");
        RedAt(defend, GeoPoint.Offset(maizuru, 300, 150), weaker);
        held.Steering.Stance = Stance.Defend;
        CommandTree.PlayerSteers(held, CommandRules.StanceKey);
        Automate(defend, held);
        defend.AI.CommandNow();
        var defendJobs = defend.State.Command.Children(held).Where(n => n.Level == CommandLevel.TaskForce).Select(n => n.Job).ToList();
        Assert.True(defendJobs.Contains("guard:maizuru") && !defendJobs.Any(j => j?.StartsWith("intercept:") == true)
                    && defendJobs.Where(j => j?.StartsWith("patrol:") == true).All(j => Commander.PatrolStation(j).StartsWith("approach:") && j != "patrol:approach:maizuru:0")
                    && defendJobs.Count(j => j?.StartsWith("patrol:") == true) >= 1,
            $"Defend: the guard and its other bases' approaches only ({string.Join(", ", defendJobs)})");
    }

    // (1.0.1, defendPatrol: one patrol + sub hunt only on a commander-set Defend) The 7th Fleet North on Automatic
    // outmatched in the Sea of Japan by the whole Frunze Group off Maizuru, a red submarine seen there too: its commander puts the sector on
    // Defend, and the sector keeps one patrol ((1.0.5, A2) patrols at its bases' approaches) and hunts the submarine, besides the guard; never the surface group. (The player's own Defend:
    // the guard only, ARegionGuardsAThreatenedBaseAndIntercepts.)
    public static void ACommandersDefendKeepsAPatrolAndHuntsSubmarines()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north"), region = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150));
        TaskForce sub = sim.State.TaskForces.First(t => t.Name == "Sovgavan Submarine Brigade");
        sim.Orders.Sortie(sub);
        sub.Position = GeoPoint.Offset(maizuru, 330, 120);
        sub.Route.Clear();
        sub.LeavingPortUntil = default;
        sim.State.IntelOf("blue").Contacts[sub.Id] = new Contact { MoverId = sub.Id, Kind = ContactKind.Submarine, Position = sub.Position, LastSeen = sim.State.Now, Count = sub.Ships.Count, Identified = true };
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "sea_of_japan" && sim.State.Sectors.SectorAt(sub.Position) == "sea_of_japan", "(both inside the region)");
        // (The Minsk Group out too, 200 nm off Maizuru.)
        TaskForce minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group");
        sim.Orders.Sortie(minsk);
        minsk.Position = GeoPoint.Offset(maizuru, 330, 200);
        minsk.Route.Clear();
        minsk.LeavingPortUntil = default;
        Assert.True(sim.State.Sectors.SectorAt(minsk.Position) == "sea_of_japan", "(the Minsk Group inside too)");
        // (Outmatched: only Escort Flotilla 2 its own, the rest of its groups given to no sector; once the commander has set Defend, they come
        // back and DESRON 15 joins, within the stance's 6 hours: not clearly enough to change it.)
        List<TaskForce> others = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "sea_of_japan" && t.Name != "Escort Flotilla 2").ToList();
        foreach (TaskForce t in others)
            tree.AssignToSector(sim.State, t.Id, null);
        tree.Set(fleet, Automation.Automatic);
        tree.Sync(sim.State);
        sim.AI.CommandNow();
        foreach (TaskForce t in others.Append(Group(sim, "DESRON 15")))
            tree.AssignToSector(sim.State, t.Id, "sea_of_japan");
        tree.Sync(sim.State);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.AI.CommandNow();
        Assert.True(region.Steering.Stance == Stance.Defend && region.SetByCommander.Contains(CommandRules.StanceKey) && !region.Locked.Contains(CommandRules.StanceKey),
                    $"(its commander's Defend: {region.Steering.Stance}; own {tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Sum(n => sim.AI.Commander.Strength(sim.State.TaskForces.First(t => t.Id == n.MoverId))):0.0} against {sim.AI.Commander.Strength(red):0.0} + {sim.AI.Commander.Strength(sub):0.0})");
        var jobs = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => n.Job).ToList();
        // ((1.0.5, A2: moved from "one patrol") Its patrols keep to its bases' approaches: on a Defend stance the patrols keep
        // to its bases' approaches; a submarine's never off a port: a lane or the middle.)
        List<CommandNode> patrols = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce && n.Job?.StartsWith("patrol:") == true).ToList();
        bool Boat(CommandNode n) => sim.State.TaskForces.First(t => t.Id == n.MoverId).Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni));
        Assert.True(jobs.Contains($"intercept:{sub.Id}") && !jobs.Contains($"intercept:{red.Id}") && patrols.Count >= 1
                    && patrols.All(n => Boat(n) != Commander.PatrolStation(n.Job).StartsWith("approach:")),
                    $"surface patrols at its bases' approaches, boats off them, and the submarine hunted, not the surface group ({string.Join(", ", jobs)})");
        Assert.True(tree.Children(region).Where(n => n.Job?.StartsWith("patrol:") == true).All(n => n.Work?.Kind == MissionKind.Patrol), $"Patrols, not Hunts ({string.Join(", ", tree.Children(region).Where(n => n.Job?.StartsWith("patrol:") == true).Select(n => $"{n.Job}={n.Work?.Kind}/{n.Doing}/{n.TaskedAt:HH:mm}"))})");
    }

    // One of our lane segments inside a region under 50 %: covered (Cover a lane) by one of its warship groups.
    public static void ARegionCoversItsWeakLane()
    {
        CampaignSim sim = World(depots: true);
        CommandTree tree = sim.State.Command;
        LaneSegment segment = sim.Lanes.Network.SegmentsOf("blue").Where(s => sim.State.Sectors.SectorAt(s.Mid) != null).OrderBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault();
        Assert.True(segment != null, "a lane segment of ours");
        string regionId = sim.State.Sectors.SectorAt(segment.Mid);
        CommandNode region = tree.SectorNode(regionId);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == regionId).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        TaskForce flotilla = Group(sim, "Escort Flotilla 2");
        tree.AssignToSector(sim.State, flotilla.Id, regionId);
        sim.Lanes.StateOf(segment).Quality = 40;
        region.Steering.Stance = Stance.Defend;
        CommandTree.PlayerSteers(region, CommandRules.StanceKey);
        Automate(sim, region);
        sim.AI.CommandNow();
        CommandNode node = NodeOf(sim, flotilla);
        Assert.True(node.Job == $"cover:{segment.Id}" && node.Work?.Kind == MissionKind.CoverLane && node.Work.SegmentId == segment.Id,
            $"{segment.Id} in {regionId} covered ({node.Job}, {node.Doing})");
    }

    // (Who hears "needs orders" goes up the tree to the first superior that runs on its own) A group whose mission is
    // over under an Automatic region waits for its region's orders, the player not told; the region gives it the next.
    public static void NeedsOrdersGoToAnAutomaticRegion()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(39.5, 134.5);
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        // (Alone in the Sea of Japan, its patrol open for it.)
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "sea_of_japan").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, desron.Id, "sea_of_japan");
        CommandNode region = tree.SectorNode("sea_of_japan");
        Automate(sim, region);
        CommandNode node = NodeOf(sim, desron);
        // (A follow of a group gone: impossible.)
        node.Work = new GroupMission { Kind = MissionKind.Follow, TargetId = 999999 };
        node.FreeHand = false;
        desron.Mission = null;
        int notices = sim.State.Messages.Count(m => m.Text.Contains("needs orders"));
        sim.AI.CommandNow();
        Assert.True(tree.HandlerOf(node) == region && node.AwaitsSuperior && !node.NeedsOrders, "waiting for its region");
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("needs orders")) == notices, "the player not told");
        sim.AI.CommandNow();
        Assert.True(node.TaskedBy == region.Id && node.Work != null && !node.AwaitsSuperior, $"its region's next orders ({node.Job})");
    }

    // ((Rework F4, traits.json "rigid": "won't change an impossible mission on its own: tells you, even under a sector commander, and takes no
    // new job from it") As NeedsOrdersGoToAnAutomaticRegion, its commander Rigid: the player told, no order from its region.
    public static void ARigidCommanderTellsThePlayer()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(39.5, 134.5);
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "sea_of_japan").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, desron.Id, "sea_of_japan");
        CommandNode region = tree.SectorNode("sea_of_japan");
        Automate(sim, region);
        CommandNode node = NodeOf(sim, desron);
        Commanders.PersonOf(sim.State, node).Flaws.Add("rigid");
        node.Work = new GroupMission { Kind = MissionKind.Follow, TargetId = 999999 };
        node.FreeHand = false;
        desron.Mission = null;
        sim.AI.CommandNow();
        Assert.True(node.NeedsOrders && !node.AwaitsSuperior && sim.State.Messages.Any(m => m.Text.StartsWith("DESRON 15 needs orders")), "the player told");
        sim.AI.CommandNow();
        Assert.True(node.TaskedBy != region.Id && node.Work == null, "no job from its region");
    }

    // ((Rework F4, traits.json "caustic": "its sector commander sends no other group to help against an enemy within 100 nm of it") A red group
    // near a Caustic commander's group (under the player's direct control): the region's other groups get no intercept of it.)
    public static void ACausticCommanderGetsNoHelp()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce weaker = new[] { Group(sim, "Escort Flotilla 2"), Group(sim, "Escort Flotilla 3") }.OrderBy(t => sim.AI.Commander.Strength(t)).First();
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), weaker);
        TaskForce desron = Group(sim, "DESRON 15");
        tree.AssignToSector(sim.State, desron.Id, "sea_of_japan");
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(red.Position, 180, 60);
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        Assert.True(sim.State.Sectors.SectorAt(desron.Position) == "sea_of_japan", "inside the region");
        CommandNode caustic = NodeOf(sim, desron);
        tree.Set(caustic, Automation.Manual);
        Commanders.PersonOf(sim.State, caustic).Flaws.Add("caustic");
        Automate(sim, region);
        sim.AI.CommandNow();
        Assert.True(!tree.Children(region).Any(n => n.Job == $"intercept:{red.Id}"), "no group sent to help");
        Commanders.PersonOf(sim.State, caustic).Flaws.Clear();
        sim.AI.CommandNow();
        Assert.True(tree.Children(region).Any(n => n.Job == $"intercept:{red.Id}"), "without the trait, one is");
    }

    // (The brief: "lane escort levels within a daily points cap (default 10)") A lane into a base of the region cut 12 h: raised to Light
    // (2 points, paid from the player's); under a cap of 1, not; one the player set himself, never.
    public static void ARegionSetsEscortsWithinItsCap()
    {
        CampaignSim sim = World(depots: true);
        CommandTree tree = sim.State.Command;
        SupplyLane lane = sim.Lanes.Network.LanesOf("blue").Where(l => sim.State.Base(l.ToId) is BaseDefinition b && sim.State.Sectors.SectorAt(sim.State.Position(b)) != null)
            .OrderBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
        Assert.True(lane != null, "a lane of ours");
        CommandNode region = tree.SectorAt(sim.State, sim.State.Position(sim.State.Base(lane.ToId)));
        Assert.True(region.EscortCap == CommandRules.DefaultEscortCap, "the cap 10 to begin with");
        sim.State.Points["blue"] = 100;
        void Cut()
        {
            foreach (LaneSegment s in lane.Segments)
                sim.Lanes.StateOf(s).Quality = 10;
            tree.Memory ??= new SideAiState { SideId = "blue" };
            tree.Memory.LaneWatch[lane.Key] = new LaneWatchRecord { CutSince = sim.State.Now.AddHours(-13) };
        }
        region.EscortCap = 1;
        Cut();
        Automate(sim, region);
        sim.AI.CommandNow();
        Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.None, "a cap of 1: not raised");
        region.EscortCap = CommandRules.DefaultEscortCap;
        tree.PlayerSetsEscort(lane.Key);
        Cut();
        sim.AI.CommandNow();
        Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.None, "the player's own: left alone");
        tree.LetCommanderSetEscort(lane.Key);
        Cut();
        int points = sim.State.PointsOf("blue");
        sim.AI.CommandNow();
        Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.Light, "cut 12 h: Light");
        Assert.True(sim.State.PointsOf("blue") == points - LaneAttrition.LightCost, "paid from the player's points");
    }

    // (The fleet commander assigns task forces among its regions by threat, at most one move per TF per 12 h) A red group in
    // the East China Sea, where 7th Fleet North has nothing: one of the two in the quiet Yellow Sea moved there, permanently, reported; moved
    // within 12 h ((1.0.5, A2) 6 h), it isn't moved back.
    public static void AFleetMovesTaskForcesByThreat()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north");
        var a = Group(sim, "DESRON 15");
        var b = Group(sim, "Escort Flotilla 2");
        foreach (TaskForce t in new[] { a, b })
        {
            tree.AssignToSector(sim.State, t.Id, "yellow_sea");
            NodeOf(sim, t).ReassignedAt = default;
        }
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "east_china_sea").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        TaskForce red = RedAt(sim, new GeoPoint(28.5, 125.5));
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "east_china_sea", $"red in the East China Sea ({sim.State.Sectors.SectorAt(red.Position)})");
        Automate(sim, fleet);
        sim.AI.CommandNow();
        List<TaskForce> moved = new[] { a, b }.Where(t => RegionOf(sim, t) == "east_china_sea").ToList();
        Assert.True(moved.Count == 1, $"one moved ({a.Name}: {RegionOf(sim, a)}, {b.Name}: {RegionOf(sim, b)})");
        Assert.True(NodeOf(sim, moved[0]).ReassignedAt == sim.State.Now, "its move's time kept");
        Assert.True(fleet.Report.Any(r => r.Contains(moved[0].Name) && r.Contains("East China Sea")), $"in its sitrep ({string.Join("; ", fleet.Report)})");
        // (The threat moved to the Yellow Sea: the group moved within 6 h (12 h before 1.0.5, A2) stays where it was put.)
        TaskForce other = Group(sim, "Escort Flotilla 3");
        tree.AssignToSector(sim.State, other.Id, "east_china_sea");
        NodeOf(sim, other).ReassignedAt = default;
        red.Position = new GeoPoint(36.0, 123.5);
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "yellow_sea", $"red in the Yellow Sea ({sim.State.Sectors.SectorAt(red.Position)})");
        sim.AI.CommandNow();
        Assert.True(RegionOf(sim, moved[0]) == "east_china_sea", "not moved back within 6 h");
        Assert.True(tree.SectorOf(tree.NodeOfBase("maizuru"))?.SectorId == "sea_of_japan", "bases never move");
    }

    // ((1.0.5, A4) A fleet does not move a kept-safe carrier into a sector where no patrol station passes her
    // safety rules: CVBG Kitty Hawk and DESRON 15 in the quiet Yellow Sea, the East China Sea short with enemy surface groups spread over it
    // (every station there inside one's 150 nm): DESRON 15 goes, Kitty Hawk stays (without the rule she, the nearer, went).
    public static void AFleetDoesNotMoveACarrierWhereNoStationFits()
    {
        (string Moved, string Stayed) Run(bool spread)
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            CommandNode fleet = tree.FleetNode("7th_fleet_north");
            TaskForce hawk = Group(sim, "CVBG Kitty Hawk"), desron = Group(sim, "DESRON 15");
            foreach (TaskForce t in new[] { hawk, desron })
            {
                tree.AssignToSector(sim.State, t.Id, "yellow_sea");
                NodeOf(sim, t).ReassignedAt = default;
                tree.Set(NodeOf(sim, t), Automation.Automatic);
            }
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "east_china_sea").ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            RedAt(sim, new GeoPoint(28.5, 125.5));
            if (spread)
            {
                var more = sim.State.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null && t.Name != "Frunze Group" && t.Ships.Count > 0 && !t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))).OrderBy(t => t.Id).Take(3).ToList();
                GeoPoint[] at = { new GeoPoint(31.0, 127.0), new GeoPoint(26.5, 123.5), new GeoPoint(30.0, 123.5) };
                for (int i = 0; i < more.Count; i++)
                {
                    sim.Orders.Sortie(more[i]);
                    more[i].Position = at[i];
                    more[i].Route.Clear();
                    more[i].LeavingPortUntil = default;
                }
            }
            Assert.True(sim.AI.PlayerCommander.KeptSafe(NodeOf(sim, hawk), hawk), "(Kitty Hawk kept safe)");
            Automate(sim, fleet);
            sim.AI.CommandNow();
            string moved = string.Join(", ", new[] { hawk, desron }.Where(t => RegionOf(sim, t) == "east_china_sea").Select(t => t.Name));
            string stayed = string.Join(", ", new[] { hawk, desron }.Where(t => RegionOf(sim, t) != "east_china_sea").Select(t => t.Name));
            Console.WriteLine($"    {(spread ? "enemy spread over it" : "enemy in one corner")}: moved [{moved}], stayed [{stayed}]");
            return (moved, stayed);
        }
        var spreadOut = Run(true);
        Assert.True(!spreadOut.Moved.Contains("Kitty Hawk") && spreadOut.Moved.Contains("DESRON 15"), $"no station for her there: DESRON 15 goes, she stays ({spreadOut})");
    }

    // (Land-attack strikes decided by the fleet commander, not the sector's) DESRON 15 at sea with Tomahawks, Vladivostok (with
    // ships in port) in the Sea of Japan on Attack: under an Automatic region and a fleet under direct control, nothing fired; the fleet
    // released, one salvo through the Strike base order, once in 24 h.
    public static void LandAttackOnlyByTheFleet()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        GeoPoint yokosuka = sim.State.Position(sim.State.Base("yokosuka"));
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(yokosuka, 180, 30);
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        foreach (Hull ship in desron.Ships)
            ship.Ammo["tlam"] = 8;
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        frunze.PortId = "vladivostok";
        frunze.Position = sim.State.Position(sim.State.Base("vladivostok"));
        CommandNode sea = tree.SectorNode("sea_of_japan"), home = tree.SectorOf(NodeOf(sim, desron));
        sea.Steering.Stance = Stance.Attack;
        CommandTree.PlayerSteers(sea, CommandRules.StanceKey);
        Automate(sim, sea);
        Automate(sim, home);
        sim.AI.CommandNow();
        Assert.True(!sim.State.Salvos.Any(), "the regions never fire at bases");
        Automate(sim, tree.FleetNode("7th_fleet_north"));
        sim.AI.CommandNow();
        Salvo salvo = sim.State.Salvos.SingleOrDefault();
        // (Vladivostok or Bolshoy Kamen next to it, both in the Sea of Japan with ships in port: the nearest of the most it may fire at.)
        Assert.True(salvo != null && salvo.GroupId == desron.Id && sim.State.Sectors.SectorAt(sim.State.Position(sim.State.Base(salvo.BaseId))) == "sea_of_japan"
                    && salvo.Count >= Commander.SeaStrikeLeast, "the fleet's strike, at a base in the region on Attack");
        string struck = sim.State.Base(salvo.BaseId).name;
        Assert.True(tree.FleetNode("7th_fleet_north").Report.Any(r => r.Contains(struck)), "in its sitrep");
        Assert.True(tree.Memory.StruckBases.ContainsKey(salvo.BaseId), "the base's respite kept, with the base commanders'");
        sim.AI.CommandNow();
        Assert.True(sim.State.Salvos.Count == 1, "once in 24 h");
    }

    // (Sector stance, priorities and Call me pass down unless set below; settings the player sets himself stay his)
    public static void SteeringPassesDownUnlessSetBelow()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north"), sea = tree.SectorNode("sea_of_japan"), pacific = tree.SectorNode("japan_pacific");
        CommandNode flotilla = NodeOf(sim, Group(sim, "Escort Flotilla 2")), other = NodeOf(sim, Group(sim, "Escort Flotilla 3")), maizuru = tree.NodeOfBase("maizuru");
        flotilla.Steering.Stance = Stance.Defend;
        tree.Sync(sim.State);
        Assert.True(flotilla.Steering.Stance == Stance.Defend && flotilla.Given.Count == 0, "nothing set above: its own kept");
        sea.Steering.Stance = Stance.Attack;
        sea.Steering.Priorities = new List<CommandPriority> { CommandPriority.Submarines, CommandPriority.Surface, CommandPriority.Lanes, CommandPriority.Bases };
        CommandTree.PlayerSteers(sea, CommandRules.StanceKey);
        CommandTree.PlayerSteers(sea, CommandRules.PrioritiesKey);
        other.Steering.Stance = Stance.Hold;
        CommandTree.PlayerSteers(other, CommandRules.StanceKey);
        tree.Sync(sim.State);
        Assert.True(flotilla.Steering.Stance == Stance.Attack && maizuru.Steering.Stance == Stance.Attack, "the region's stance to its task forces and bases");
        Assert.True(flotilla.Steering.Priorities?[0] == CommandPriority.Submarines && flotilla.Given.Contains(CommandRules.PrioritiesKey), "and its priorities");
        Assert.True(other.Steering.Stance == Stance.Hold, "one the player set himself kept");
        Assert.True(tree.SteeringOwner(other, CommandRules.StanceKey) == "Set by you" && tree.SteeringOwner(flotilla, CommandRules.StanceKey).StartsWith("From Sea of Japan"),
            "whose each is");
        tree.LetCommanderSteer(other, CommandRules.StanceKey);
        Assert.True(other.Steering.Stance == Stance.Attack, "handed back: the region's");
        // (The fleet's own, set by the player: to its regions not set themselves, and on below.)
        fleet.Steering.CallMe = CallMe.None;
        CommandTree.PlayerSteers(fleet, CommandRules.CallMeKey);
        fleet.Steering.Stance = Stance.Defend;
        CommandTree.PlayerSteers(fleet, CommandRules.StanceKey);
        tree.Sync(sim.State);
        Assert.True(pacific.Steering.Stance == Stance.Defend && sea.Steering.Stance == Stance.Attack, "the fleet's stance to the region not set by the player");
        Assert.True(flotilla.Steering.CallMe == CallMe.None && pacific.Steering.CallMe == CallMe.None, "Call me for down two levels");
        // (Under direct control too: a default is a default.)
        Assert.True(!tree.Automatic(fleet) && !tree.Automatic(flotilla), "all under direct control");
        // (The fleet's handed back: what was passed stays, no longer passed.)
        tree.LetCommanderSteer(fleet, CommandRules.StanceKey);
        Assert.True(pacific.Steering.Stance == Stance.Defend && !pacific.Given.Contains(CommandRules.StanceKey), "kept, no longer from above");
        // (A fleet commander's stances for its regions, the player's fleet stance unset.)
        RedAt(sim, new GeoPoint(28.5, 125.5));
        Automate(sim, fleet);
        sim.AI.CommandNow();
        CommandNode ecs = tree.SectorNode("east_china_sea");
        Assert.True(ecs.SetByCommander.Contains(CommandRules.StanceKey) && ecs.Steering.Stance == Stance.Defend, $"outmatched there: Defend ({ecs.Steering.Stance})");
        Assert.True(sea.Steering.Stance == Stance.Attack, "the region the player set: his");
    }

    // (The side AI's code limited to its units) With every node of the player's tree released, the enemy AI's first round is the
    // same as with all of them under direct control: its tasks, its memory, nothing of the player's in it.
    public static void TheEnemyAiIsUnchanged()
    {
        string RedRound(bool automatic)
        {
            CampaignSim sim = TestWorld.NewSim(c =>
            {
                c.fleets = Pacific.fleets;
                c.sectors = Pacific.sectors;
            });
            sim.State.Sectors = SectorMap.For(Pacific);
            sim.State.Command.Sync(sim.State);
            if (automatic)
            {
                sim.State.Command.Set(sim.State.Command.Root, Automation.Automatic);
                sim.State.Command.Sync(sim.State);
            }
            sim.Advance(sim.State.Now.AddMinutes(30));
            Assert.True(!sim.State.AiSides.ContainsKey("blue"), "no AI memory for the player's side");
            return string.Join("|", sim.AI.Memory("red").Tasks.Select(t => $"{t.GetType().Name}:{t.MoverId}:{t.Describe(sim.State)}"));
        }
        string manual = RedRound(false), released = RedRound(true);
        Assert.True(manual.Length > 0, "red planned");
        Assert.True(manual == released, "the same round");
    }

    // (F3-2a) Only a region gives a task force its orders: under a region kept under direct control in an Automatic
    // fleet, the group's needs orders are the player's; the region released (or inheriting the fleet's), its region's.
    public static void OnlyARegionHandlesNeedsOrders()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan"), node = NodeOf(sim, Group(sim, "Escort Flotilla 2"));
        tree.Set(tree.FleetNode("7th_fleet_north"), Automation.Automatic);
        tree.Set(sea, Automation.Manual);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(tree.HandlerOf(node) == null && tree.PlayerIsSuperior(node), "a Manual region in an Automatic fleet: the player");
        tree.Set(sea, Automation.Inherit);
        Assert.True(tree.HandlerOf(node) == sea, "the region running on its fleet's setting: the region");
    }

    // (F3-2a) A hunt's box follows the enemy once it has moved on more than half of it.
    public static void AHuntFollowsItsQuarry()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce weaker = new[] { Group(sim, "Escort Flotilla 2"), Group(sim, "Escort Flotilla 3") }.OrderBy(t => sim.AI.Commander.Strength(t)).First();
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), weaker);
        Automate(sim, region);
        sim.AI.CommandNow();
        CommandNode hunter = tree.Children(region).First(n => n.Job == $"intercept:{red.Id}");
        GeoPoint before = hunter.Work.Point;
        red.Position = GeoPoint.Offset(red.Position, 330, Commander.InterceptBoxNm);
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "sea_of_japan", "still in the region");
        sim.AI.CommandNow();
        Assert.True(hunter.Job == $"intercept:{red.Id}" && GeoPoint.DistanceNm(hunter.Work.Point, red.Position) < GeoPoint.DistanceNm(before, red.Position) - Commander.InterceptBoxNm / 2,
            "its box moved after the enemy");
    }

    // (F3-2a) A fleet's stances: kept StanceHoldHours unless clearly changed (a contact gone stale is no reason), and
    // no longer passed down once the fleet is back under direct control.
    public static void FleetStancesHoldAndStopWhenTakenBack()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north"), ecs = tree.SectorNode("east_china_sea");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "east_china_sea").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.Set(fleet, Automation.Automatic);
        foreach (CommandNode r in tree.SectorsOf(fleet))
            tree.Set(r, Automation.Manual);
        tree.Sync(sim.State);
        TaskForce red = RedAt(sim, new GeoPoint(28.5, 125.5));
        sim.AI.CommandNow();
        Assert.True(ecs.Steering.Stance == Stance.Defend && ecs.StanceSetAt == sim.State.Now, "outmatched: Defend");
        int reported = fleet.Report.Count;
        red.Position = new GeoPoint(45, 160);
        sim.AI.CommandNow();
        // (1.0.1 holdAttack) Only this region's lines: a neighbour the enemy has left goes quiet and on Attack now.
        Assert.True(ecs.Steering.Stance == Stance.Defend && !fleet.Report.Skip(reported).Any(l => l.StartsWith(ecs.Commander + " to", StringComparison.Ordinal)),
            "the threat gone within 6 h: kept, nothing reported");
        ecs.StanceSetAt = sim.State.Now.AddHours(-Commander.StanceHoldHours);
        sim.AI.CommandNow();
        // (1.0.1 holdAttack: a sector with no known threat goes on Attack) After 6 h with no enemy known in it or within
        // 300 nm of it: Attack (it was Hold), a quiet one.
        Assert.True(ecs.Steering.Stance == Stance.Attack && ecs.QuietAttack, "after 6 h, quiet: Attack");
        // (1.0.1 holdAttack, its guards) An enemy known outside it but within 300 nm: not quiet, Hold at once (no 6 h wait).
        GeoPoint near = new GeoPoint(28.5, 125.5);
        for (double nm = 50; nm <= 250 && sim.State.Sectors.SectorAt(near) == "east_china_sea"; nm += 25)
            near = Enumerable.Range(0, 12).Select(k => GeoPoint.Offset(new GeoPoint(28.5, 125.5), k * 30, nm))
                .FirstOrDefault(p => sim.State.Sectors.SectorAt(p) != "east_china_sea" && sim.State.Sectors.SectorAt(p) != null, near);
        Assert.True(sim.State.Sectors.SectorAt(near) != "east_china_sea", "a place outside the region within 250 nm of it");
        red.Position = near;
        sim.AI.CommandNow();
        Assert.True(ecs.Steering.Stance == Stance.Hold && !ecs.QuietAttack && ecs.StanceSetAt == sim.State.Now, "an enemy near: the quiet Attack ends at once, Hold");
        red.Position = new GeoPoint(28.5, 125.5);
        sim.AI.CommandNow();
        Assert.True(ecs.Steering.Stance == Stance.Defend, "back inside: Defend (decisive)");
        tree.Set(fleet, Automation.Manual);
        tree.Sync(sim.State);
        Assert.True(!ecs.SetByCommander.Contains(CommandRules.StanceKey), "the fleet taken back: its stance no longer passed down");
    }

    // Saved and loaded: what passes down and whose, the regions' work and caps, the fleets' reports, the lanes the player set; saved again,
    // the same. An older save's nodes (none of these fields) load with the cap 10 and nothing set.
    public static void RegionCommandSavesAndLoads()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan"), fleet = tree.FleetNode("7th_fleet_north");
        sea.Steering.Stance = Stance.Attack;
        CommandTree.PlayerSteers(sea, CommandRules.StanceKey);
        sea.EscortCap = 7;
        tree.FleetNode("3rd_fleet").SetByCommander.Add(CommandRules.CallMeKey);
        fleet.Report.Add("DESRON 15 from A to B");
        fleet.LastStrike = sim.State.Now;
        tree.PlayerSetsEscort("yokosuka>maizuru");
        Automate(sim, sea);
        sim.AI.CommandNow();
        CommandNode tasked = tree.Nodes.First(n => n.TaskedBy == sea.Id);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F3-2", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        CommandTree back = loaded.Command;
        CommandNode bsea = back.SectorNode("sea_of_japan"), btasked = back.Node(tasked.Id);
        Assert.True(bsea.Locked.Contains(CommandRules.StanceKey) && bsea.EscortCap == 7 && bsea.Steering.Stance == Stance.Attack, "the region's");
        Assert.True(btasked.TaskedBy == sea.Id && btasked.Job == tasked.Job && btasked.TaskedAt == tasked.TaskedAt && btasked.Given.Contains(CommandRules.StanceKey), "the work it gave");
        Assert.True(back.FleetNode("7th_fleet_north").Report.Count == 1 && back.FleetNode("7th_fleet_north").LastStrike == sim.State.Now
                    && back.FleetNode("3rd_fleet").SetByCommander.Contains(CommandRules.CallMeKey), "the fleets'");
        Assert.True(back.EscortsSetByPlayer.SequenceEqual(new[] { "yokosuka>maizuru" }), "the lanes the player set");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        JObject root = JObject.Parse(saved);
        foreach (JObject node in root["State"]["Command"]["Nodes"].Children<JObject>())
            foreach (string field in new[] { "Given", "SetByCommander", "TaskedBy", "Job", "TaskedAt", "ReassignedAt", "EscortCap", "Report", "LastStrike" })
                node.Remove(field);
        ((JObject)root["State"]["Command"]).Remove("EscortsSetByPlayer");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null, refused);
        Assert.True(old.Command.Nodes.All(n => n.EscortCap == CommandRules.DefaultEscortCap && n.Given.Count == 0 && n.TaskedBy == 0) && old.Command.EscortsSetByPlayer.Count == 0,
            "an older save: the cap 10, nothing set");
    }

    // --- 1.0.5, A2: "Mostly at sea" (rules 1 and 3) ---------------------------------------------------------------------------------------------------------------

    // Groups broken into single ships, each a task force of its own at sea at `at`, all under `sector` and nothing else of ours there.
    private static List<TaskForce> SinglesIn(CampaignSim sim, string sector, GeoPoint at, params string[] names)
    {
        CommandTree tree = sim.State.Command;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        var all = new List<TaskForce>();
        foreach (string name in names)
        {
            TaskForce group = Group(sim, name);
            while (group.Ships.Count > 1)
                Assert.True(sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (group, group.Ships.Count - 1) }, $"{group.Name} {group.Ships.Count}") != null, "(a ship split off)");
            tree.Sync(sim.State);
            all.AddRange(sim.State.TaskForces.Where(t => t == group || t.Name.StartsWith(group.Name + " ")));
        }
        foreach (TaskForce t in all)
        {
            sim.Orders.Sortie(t);
            t.Position = at;
            t.Route.Clear();
            t.LeavingPortUntil = default;
            tree.AssignToSector(sim.State, t.Id, sector);
            NodeOf(sim, t).ReassignedAt = default;
        }
        tree.Sync(sim.State);
        return all.OrderBy(t => t.Id).ToList();
    }

    private static string JobsOf(CampaignSim sim, IEnumerable<TaskForce> groups) => string.Join(", ", groups.Select(t => $"{t.Name}: {NodeOf(sim, t).Job}"));

    // (Mostly at sea; rule 1: no cap on patrols, where before 1 went on Hold, 2 hunts on Attack, 0 on Defend,
    // the rest waiting in port) Six warships of the Sea of Japan at sea and no enemy anywhere: on Attack, Hold and Defend alike, every one given
    // work at sea.
    public static void EveryFitGroupPatrolsOnAnyStance()
    {
        foreach (Stance stance in new[] { Stance.Attack, Stance.Hold, Stance.Defend })
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            CommandNode region = tree.SectorNode("sea_of_japan");
            List<TaskForce> ours = SinglesIn(sim, "sea_of_japan", GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 20), "Escort Flotilla 2", "Escort Flotilla 3")
                .Take(6).ToList();
            Assert.True(ours.Count >= 3, $"(our groups: {ours.Count})");
            region.Steering.Stance = stance;
            CommandTree.PlayerSteers(region, CommandRules.StanceKey);
            Automate(sim, region);
            sim.AI.CommandNow();
            Assert.True(ours.All(t => NodeOf(sim, t).Work != null && t.Mission != null), $"{stance}: every group at work at sea ({JobsOf(sim, ours)})");
        }
    }

    // (The brief, rule 2: "each extra patrol gets its own station with a reason the player can read ...; no two groups on one station while a
    // station is empty") The Sea of Japan on Hold, with its lanes, and more single ships than stations: every station once before any twice,
    // each patrol saying why (a base's approaches, a lane, the side toward the enemy, the middle); one on a station sunk, a ship sharing a
    // station moved to it. On Attack, a lone ship goes first to the side toward the enemy, a hunt.
    public static void PatrolStationsAreSpreadWithReasons()
    {
        CampaignSim sim = World(depots: true);
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        List<TaskForce> ours = SinglesIn(sim, "sea_of_japan", GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 20), "Escort Flotilla 2", "Escort Flotilla 3", "DESRON 15", "Submarine Flotilla 1", "SUBRON 15");
        AtHoldBy(region);
        Automate(sim, region);
        sim.AI.CommandNow();
        Assert.True(ours.All(t => Commander.PatrolStation(NodeOf(sim, t).Job) != null), $"(all on patrol: {JobsOf(sim, ours)})");
        List<string> stations = ours.Select(t => Commander.PatrolStation(NodeOf(sim, t).Job)).Distinct().ToList();
        Assert.True(ours.Count > stations.Count, $"(more ships than stations: {ours.Count} on {stations.Count})");
        Assert.True(stations.All(s => ours.Any(t => NodeOf(sim, t).Job == $"patrol:{s}:0")), $"every station once before any twice ({JobsOf(sim, ours)})");
        Assert.True(stations.Count(s => s.StartsWith("approach:")) >= 2 && stations.Any(s => s.StartsWith("lane:")) && stations.Contains("edge") && stations.Contains("middle"),
                    $"its bases' approaches, a lane, its side toward the enemy, its middle ({string.Join(", ", stations)})");
        string Doing(string station) => NodeOf(sim, ours.First(t => NodeOf(sim, t).Job == $"patrol:{station}:0")).Doing;
        string maizuru = stations.FirstOrDefault(s => s == "approach:maizuru");
        Assert.True(maizuru != null, $"(Maizuru's approaches a station: {string.Join(", ", stations)})");
        Assert.True(Doing(maizuru).EndsWith("to patrol the approaches to Maizuru"), $"a base's approaches: {Doing(maizuru)}");
        Assert.True(Doing(stations.First(s => s.StartsWith("lane:"))).Contains(" lane") && Doing(stations.First(s => s.StartsWith("lane:"))).Contains("to patrol the "), $"a lane: {Doing(stations.First(s => s.StartsWith("lane:")))}");
        Assert.True(Doing("edge").Contains("to patrol the ") && Doing("edge").Contains(" of Sea of Japan toward "), $"its side toward the enemy: {Doing("edge")}");
        Assert.True(Doing("middle").EndsWith("to patrol in Sea of Japan"), $"its middle: {Doing("middle")}");
        Assert.True(ours.Select(t => NodeOf(sim, t).Work.Point).Distinct().Count() >= stations.Count, "each station its own place");
        // (One on a station sunk: a ship sharing a station takes it.)
        TaskForce lost = ours.First(t => NodeOf(sim, t).Job == $"patrol:{stations[0]}:0");
        List<TaskForce> sharing = ours.Where(t => Commander.PatrolRound(NodeOf(sim, t).Job) > 0).ToList();
        sim.State.TaskForces.Remove(lost);
        tree.Sync(sim.State);
        sim.AI.CommandNow();
        TaskForce now = sim.State.TaskForces.FirstOrDefault(t => tree.NodeOf(t.Id)?.Job == $"patrol:{stations[0]}:0");
        Assert.True(now != null && sharing.Contains(now), $"a ship sharing a station moved to the empty one ({now?.Name}; {JobsOf(sim, ours.Where(t => t != lost))})");

        CampaignSim attack = World(depots: true);
        CommandNode sea = attack.State.Command.SectorNode("sea_of_japan");
        TaskForce lone = SinglesIn(attack, "sea_of_japan", GeoPoint.Offset(attack.State.Position(attack.State.Base("maizuru")), 0, 20), "Escort Flotilla 2").First();
        foreach (TaskForce t in attack.State.TaskForces.Where(t => t.SideId == "blue" && t != lone && RegionOf(attack, t) == "sea_of_japan").ToList())
            attack.State.Command.AssignToSector(attack.State, t.Id, null);
        sea.Steering.Stance = Stance.Attack;
        CommandTree.PlayerSteers(sea, CommandRules.StanceKey);
        Automate(attack, sea);
        attack.AI.CommandNow();
        CommandNode node = NodeOf(attack, lone);
        Assert.True(node.Job == "patrol:edge:0" && node.Work?.Kind == MissionKind.Hunt && node.Doing.Contains("to hunt the ") && node.Doing.Contains(" toward "),
                    $"Attack: the side toward the enemy first, a hunt ({node.Job}: {node.Doing})");
    }

    private static void AtHoldBy(CommandNode region)
    {
        region.Steering.Stance = Stance.Hold;
        CommandTree.PlayerSteers(region, CommandRules.StanceKey);
    }

    // (The brief, rule 3: "a station where the group would be outmatched is not taken ... A group with nowhere to go at even odds waits in port
    // as today, saying so") A lone frigate of the Maizuru flotilla on Attack in the Sea of Japan: red's Frunze and Minsk together off the station it
    // would take, that one passed over for another at even odds. Put on Defend under the Sea of Okhotsk, with no base of ours by the sea (its one
    // station its middle), red off that middle: it waits in Maizuru, saying so.
    public static void AnOutmatchedStationIsNotTaken()
    {
        (CampaignSim Sim, TaskForce Ours, List<TaskForce> Reds) Scene(string sector, Stance stance)
        {
            CampaignSim sim = World(evenOdds: true);
            CommandTree tree = sim.State.Command;
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && (RegionOf(sim, t) == sector || RegionOf(sim, t) == "sea_of_japan")).ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            TaskForce flotilla = Group(sim, "Escort Flotilla 2");
            while (flotilla.Ships.Count > 1)
                sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (flotilla, flotilla.Ships.Count - 1) }, $"{flotilla.Name} {flotilla.Ships.Count}");
            tree.Sync(sim.State);
            tree.AssignToSector(sim.State, flotilla.Id, sector);
            NodeOf(sim, flotilla).ReassignedAt = default;
            CommandNode region = tree.SectorNode(sector);
            region.Steering.Stance = stance;
            CommandTree.PlayerSteers(region, CommandRules.StanceKey);
            // (Red's Frunze Group with the Minsk Group's ships: a surface group, known without a contact in a world without the fog.)
            TaskForce frunze = Group(sim, "Frunze Group");
            frunze.Ships.AddRange(Group(sim, "Minsk Group").Ships);
            Group(sim, "Minsk Group").Ships.Clear();
            List<TaskForce> reds = new List<TaskForce> { frunze };
            Automate(sim, region);
            return (sim, flotilla, reds);
        }
        void Put(CampaignSim sim, TaskForce red, GeoPoint at)
        {
            sim.Orders.Sortie(red);
            red.Position = at;
            red.Route.Clear();
            red.LeavingPortUntil = default;
        }
        // (Where it goes with no enemy about.)
        var free = Scene("sea_of_japan", Stance.Attack);
        free.Sim.AI.CommandNow();
        GeoPoint first = NodeOf(free.Sim, free.Ours).Work.Point;
        // (Red's big group off that station: another one.)
        var one = Scene("sea_of_japan", Stance.Attack);
        Put(one.Sim, one.Reds[0], first);
        one.Sim.AI.CommandNow();
        CommandNode node = NodeOf(one.Sim, one.Ours);
        Assert.True(node.Work != null && GeoPoint.DistanceNm(node.Work.Point, first) > Commander.InterceptBoxNm / 2,
                    $"the outmatched station passed over ({NodeOf(free.Sim, free.Ours).Job} then {node.Job}: {node.Doing})");
        // (A sector with no base of ours by the sea: its middle its one station on Defend.)
        CampaignSim look = World(evenOdds: true);
        const string bare = "sea_of_okhotsk";
        Assert.True(!look.State.Definition.bases.Any(b => look.State.OwnerOf(b.id) == "blue" && look.Missions.GuardPoint(b) is GeoPoint p && look.State.Sectors.SectorAt(p) == bare),
                    "(none of our bases by the sea in the Sea of Okhotsk)");
        var dry = Scene(bare, Stance.Defend);
        dry.Sim.AI.CommandNow();
        CommandNode middle = NodeOf(dry.Sim, dry.Ours);
        Assert.True(middle.Job == "patrol:middle:0", $"(Defend in {bare}: its middle, {middle.Job}: {middle.Doing})");
        var all = Scene(bare, Stance.Defend);
        Put(all.Sim, all.Reds[0], middle.Work.Point);
        all.Sim.AI.CommandNow();
        CommandNode waiting = NodeOf(all.Sim, all.Ours);
        Assert.True(waiting.Work == null && !all.Ours.AtSea && waiting.Doing == $"waiting in {all.Sim.State.Base(all.Ours.PortId)?.name}: nowhere at even odds",
                    $"nowhere at even odds: in port, saying so ({bare}; {waiting.Job}: {waiting.Doing})");
    }

    // (The brief, rule 4: "Mind ping-pong: a group must not flip between two jobs or two sectors plan after plan; show in a test that it does
    // not") The 7th Fleet North on Automatic, a red group in the East China Sea, the Sea of Japan's ships at sea with lanes to patrol: after the
    // first plans have settled, twelve more half-hourly plans in a still world change no group's job or sector and say no new order.
    public static void NoJobOrSectorFlipsPlanAfterPlan()
    {
        CampaignSim sim = World(depots: true, evenOdds: true);
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north");
        List<TaskForce> ours = SinglesIn(sim, "sea_of_japan", GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 20), "Escort Flotilla 2", "Escort Flotilla 3");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "east_china_sea").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        TaskForce red = RedAt(sim, new GeoPoint(28.5, 125.5));
        Automate(sim, fleet);
        List<TaskForce> blue = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode n && tree.Automatic(n)).ToList();
        string Picture() => string.Join("; ", blue.OrderBy(t => t.Id).Select(t => $"{t.Name}={RegionOf(sim, t)}/{NodeOf(sim, t)?.Job}"));
        for (int i = 0; i < 4; i++)
        {
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        Assert.True(ours.Count(t => NodeOf(sim, t).Job != null) >= 2, $"(at work: {Picture()})");
        // (Those at work then: none given another job; no group of all moved to another sector. One in port refitting may be given its
        // first job meanwhile: no flip.)
        List<TaskForce> working = blue.Where(t => NodeOf(sim, t).Job != null).ToList();
        string Kept() => string.Join("; ", blue.OrderBy(t => t.Id).Select(t => $"{t.Name}={RegionOf(sim, t)}{(working.Contains(t) ? "/" + NodeOf(sim, t)?.Job : "")}"));
        string settled = Kept();
        int told = sim.State.Messages.Count;
        for (int i = 0; i < 12; i++)
        {
            sim.AI.CommandNow();
            Assert.True(Kept() == settled, $"plan {i + 1}: nothing changed\n  was {settled}\n  now {Kept()}");
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        List<string> orders = sim.State.Messages.Skip(told).Select(m => m.Text)
            .Where(m => !m.StartsWith("Sitrep") && (m.Contains(") to ") || m.Contains(" is assigned to ")) && working.Any(t => m.Contains(t.Name + " to ") || m.Contains(t.Name + " is assigned"))).ToList();
        Assert.True(orders.Count == 0, $"no new order to those at work ({string.Join(" | ", orders)})");
    }

    // (A patrol station's key stays stable: no group released and no order line repeated)
    // The Sea of Japan on Hold, its ships on their stations; then, plan after plan, a lane's two segments of its own in it trading the weaker
    // between them, a red group coming within a guard's reach of Otaru and going, the stance going to Attack and back: no patrol is let go but
    // those taken for the guard (and given a station again when it goes), no patrol's order is said again, the others keep their stations,
    // and a patrol's kind and words follow the stance quietly.
    // ((A2's leftovers (a)) The lane's two segments are its own, so the old `lane:<segment>` key would change at
    // each trade (seen to fail with it). Otaru's approaches lie within half a hunt's box of the Yokosuka-Otaru lane's station at its weak
    // segment: the approaches first while Otaru is unguarded, last once it is guarded, so the order of the two flips with the guard; the old
    // order-dependent merge of near stations dropped the held approaches then (seen to fail with it). A free group comes for the guard, so
    // the approaches' own patrol is not the one taken.)
    public static void PatrolStationsHoldWhileTheWorldMoves()
    {
        CampaignSim sim = World(depots: true);
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        List<TaskForce> ours = SinglesIn(sim, "sea_of_japan", GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 20), "Escort Flotilla 2", "Escort Flotilla 3", "DESRON 15");
        // (The Yokosuka-Otaru lane's station at its second segment in the Sea of Japan, off Otaru: weaker than the first, above the cover line.)
        SupplyLane toOtaru = sim.Lanes.Network.LanesOf("blue").First(l => l.Key == "yokosuka>otaru");
        List<LaneSegment> otaruIn = toOtaru.Segments.Where(s => sim.State.Sectors.SectorAt(s.Mid) == "sea_of_japan").ToList();
        GeoPoint otaruOff = sim.Missions.GuardPoint(sim.State.Base("otaru")).Value;
        LaneSegment nearOtaru = otaruIn.OrderBy(s => GeoPoint.DistanceNm(s.Mid, otaruOff)).First();
        Assert.True(GeoPoint.DistanceNm(nearOtaru.Mid, otaruOff) < Commander.InterceptBoxNm / 2, $"(a lane segment within half a box of Otaru's approaches: {GeoPoint.DistanceNm(nearOtaru.Mid, otaruOff):0} nm)");
        // ((1.0.5, B3: the allies cover below 70 %, Commander.AlliedCoverBelow, was 50) Every lane of ours in the Sea of Japan above the cover line
        // (the weighed world has some near Vladivostok under 70 %), the weak ones 72 % and 80 % (were 60 % and 75 %): the same order, no cover.)
        foreach (LaneSegment s in sim.Lanes.Network.SegmentsOf("blue").Where(s => sim.State.Sectors.SectorAt(s.Mid) == "sea_of_japan"))
            sim.Lanes.StateOf(s).Quality = 90;
        sim.Lanes.StateOf(nearOtaru).Quality = 72;
        // (A lane with two segments in the Sea of Japan that are its own (no trunk shared with another lane): the two trade the weaker between
        // them, its station at one of them from the start.)
        List<SupplyLane> lanes = sim.Lanes.Network.LanesOf("blue").ToList();
        List<LaneSegment> Own(SupplyLane l) => l.Segments.Where(s => sim.State.Sectors.SectorAt(s.Mid) == "sea_of_japan" && !lanes.Any(o => o != l && o.Segments.Any(x => x.Id == s.Id))).ToList();
        SupplyLane lane = lanes.Where(l => l != toOtaru && Own(l).Count >= 2).OrderBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
        Assert.True(lane != null, "(a lane with two segments of its own in the Sea of Japan)");
        List<LaneSegment> two = Own(lane).Take(2).ToList();
        void Weaker(int i)
        {
            foreach (LaneSegment s in lane.Segments.Where(s => sim.State.Sectors.SectorAt(s.Mid) == "sea_of_japan"))
                sim.Lanes.StateOf(s).Quality = 90;
            sim.Lanes.StateOf(two[i]).Quality = 72;
            sim.Lanes.StateOf(two[1 - i]).Quality = 80;
        }
        Weaker(0);
        AtHoldBy(region);
        Automate(sim, region);
        void Plan()
        {
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        for (int i = 0; i < 3; i++)
            Plan();
        Dictionary<TaskForce, string> stationOf = ours.ToDictionary(t => t, t => NodeOf(sim, t).Job);
        Assert.True(stationOf.Values.All(j => Commander.PatrolStation(j) != null), $"(all on stations: {JobsOf(sim, ours)})");
        TaskForce offOtaru = ours.FirstOrDefault(t => stationOf[t] == "patrol:approach:otaru:0");
        Assert.True(offOtaru != null, $"(Otaru's approaches held: {JobsOf(sim, ours)})");
        // (Its station by the lane's key, or (the old key, to see this fail with it) by one of its segments.)
        bool OnLane(string station, SupplyLane l) => station == $"lane:{l.Key}" || l.Segments.Any(g => station == $"lane:{g.Id}");
        int told = sim.State.Messages.Count;
        TaskForce red = Group(sim, "Frunze Group");
        GeoPoint otaru = sim.State.Position(sim.State.Base("otaru"));
        // (A group of ours from outside, free in the Sea of Japan off Otaru as red comes: the guard's.)
        string[] notWarships = { "Submarine", "SSN", "Replenishment", "Amphibious", "Landing", "CVBG", "Carrier", "Battleship", "Air" };
        // ((1.0.5, A4) Not a capital group: one keeps 150 nm from red and guards no base he is near. ARG Tarawa without its capital ship, made as
        // strong as red with CVBG Kitty Hawk's escorts.)
        TaskForce spare = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && !ours.Contains(t) && !notWarships.Any(w => t.Name.Contains(w))
                                                          && sim.AI.Commander.Strength(t) > 0).OrderBy(t => t.Id).First();
        bool Capital(Hull h) => BattleImportance.IsCapital(sim.Catalog, h);
        spare.Ships.RemoveAll(Capital);
        TaskForce kittyHawk = Group(sim, "CVBG Kitty Hawk");
        foreach (Hull h in kittyHawk.Ships.Where(h => !Capital(h)).ToList())
        {
            if (sim.AI.Commander.Strength(spare) >= sim.AI.Commander.Strength(red))
                break;
            spare.Ships.Add(h);
            kittyHawk.Ships.Remove(h);
        }
        void Spare()
        {
            sim.Orders.Sortie(spare);
            spare.Position = GeoPoint.Offset(otaruOff, 225, 20);
            spare.Route.Clear();
            spare.LeavingPortUntil = default;
            tree.AssignToSector(sim.State, spare.Id, "sea_of_japan");
            NodeOf(sim, spare).ReassignedAt = default;
            tree.Sync(sim.State);
        }
        var steps = new List<Action>
        {
            () => Weaker(1), () => Weaker(0), () => Weaker(1),
            () => { Spare(); RedAt(sim, GeoPoint.Offset(otaru, 240, 100)); }, () => { }, () => red.Position = new GeoPoint(45, 160), () => { },
            () => { region.Steering.Stance = Stance.Attack; CommandTree.PlayerSteers(region, CommandRules.StanceKey); }, () => { },
            () => AtHoldBy(region), () => Weaker(0),
        };
        var guards = new HashSet<TaskForce>();
        TaskForce onLane = ours.First(t => Commander.PatrolStation(stationOf[t]) is string s && OnLane(s, lane));
        var lanePoints = new HashSet<string>();
        bool guarded = false;
        for (int i = 0; i < steps.Count; i++)
        {
            steps[i]();
            sim.AI.CommandNow();
            if (i < 3 && NodeOf(sim, onLane).Work is GroupMission w)
                lanePoints.Add($"{w.Point.Lat:0.0},{w.Point.Lon:0.0}");
            guards.UnionWith(ours.Where(t => NodeOf(sim, t).Job?.StartsWith("guard:") == true));
            guarded |= NodeOf(sim, spare)?.Job == "guard:otaru";
            foreach (TaskForce t in ours.Where(t => !guards.Contains(t)))
                Assert.True(NodeOf(sim, t).Job == stationOf[t], $"step {i + 1}: {t.Name} kept its station ({stationOf[t]} now {NodeOf(sim, t).Job})");
            if (i == 7)
            {
                // (The middle's patrol, else the side toward the enemy's: both hunts on Attack.)
                CommandNode middle = ours.Select(t => NodeOf(sim, t)).FirstOrDefault(n => n.Job == "patrol:middle:0") ?? ours.Select(t => NodeOf(sim, t)).FirstOrDefault(n => n.Job == "patrol:edge:0");
                Assert.True(middle != null, $"(the middle or the edge held: {JobsOf(sim, ours)})");
                Assert.True(middle.Work.Kind == MissionKind.Hunt && (middle.Doing.EndsWith("to hunt in Sea of Japan") || middle.Doing.Contains("to hunt the ")), $"Attack: its kind and words follow ({middle.Work.Kind}: {middle.Doing})");
            }
            if (i == 9)
            {
                CommandNode middle = ours.Select(t => NodeOf(sim, t)).FirstOrDefault(n => n.Job == "patrol:middle:0") ?? ours.Select(t => NodeOf(sim, t)).First(n => n.Job == "patrol:edge:0");
                Assert.True(middle.Work.Kind == MissionKind.Patrol && (middle.Doing.EndsWith("to patrol in Sea of Japan") || middle.Doing.Contains("to patrol the ")), $"Hold again: back ({middle.Work.Kind}: {middle.Doing})");
            }
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        Assert.True(guarded, $"(Otaru guarded while red was near, by the free group: {spare.Name} ({sim.AI.Commander.Strength(spare):0} to red {sim.AI.Commander.Strength(red):0}) {NodeOf(sim, spare)?.Job})");
        Assert.True(!guards.Contains(offOtaru), "(Otaru's approaches' own patrol not the guard)");
        guards.Add(spare);
        Assert.True(lanePoints.Count >= 2, $"(the lane's patrol box followed its weaker segment, quietly: {string.Join(" ", lanePoints)})");
        List<string> lines = sim.State.Messages.Skip(told).Select(m => m.Text).Where(m => m.StartsWith("Sea of Japan (")).ToList();
        Assert.True(lines.All(l => guards.Any(g => l.Contains(g.Name + " to ")) || !l.Contains(" patrol") || guards.Count >= 2 && l.EndsWith(" groups to their patrol stations.")),
                    $"no patrol's order said again but the guard's ({string.Join(" | ", lines)})");
        // ((1.0.5, C3) The line names no job key any more: no group but a guard let go.)
        Assert.True(ours.Where(t => !guards.Contains(t)).All(t => NodeOf(sim, t).Doing != "awaiting its next order"), "no patrol let go");
    }

    // ((1.0.5, A2's leftover (b): a lane station's point could move within 40 nm of another held station, two patrol boxes side by
    // side) The Sea of Japan on Hold, the Yokosuka-Otaru lane's station and Otaru's approaches both held; then the lane's segment off Otaru
    // becomes its weakest: the lane's patrol keeps its last box, not moved within half a hunt's box of the approaches' patrol.
    public static void ALanePatrolKeepsOffAnotherHeldStation()
    {
        CampaignSim sim = World(depots: true);
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        List<TaskForce> ours = SinglesIn(sim, "sea_of_japan", GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 20), "Escort Flotilla 2", "Escort Flotilla 3", "DESRON 15");
        SupplyLane toOtaru = sim.Lanes.Network.LanesOf("blue").First(l => l.Key == "yokosuka>otaru");
        GeoPoint otaruOff = sim.Missions.GuardPoint(sim.State.Base("otaru")).Value;
        List<LaneSegment> otaruIn = toOtaru.Segments.Where(s => sim.State.Sectors.SectorAt(s.Mid) == "sea_of_japan").OrderBy(s => GeoPoint.DistanceNm(s.Mid, otaruOff)).ToList();
        Assert.True(otaruIn.Count >= 2 && GeoPoint.DistanceNm(otaruIn[0].Mid, otaruOff) < Commander.InterceptBoxNm / 2 && GeoPoint.DistanceNm(otaruIn[1].Mid, otaruOff) >= Commander.InterceptBoxNm / 2,
                    "(the lane's segment off Otaru within half a box of its approaches, another farther)");
        sim.Lanes.StateOf(otaruIn[0]).Quality = 90;
        sim.Lanes.StateOf(otaruIn[1]).Quality = 70;
        AtHoldBy(region);
        Automate(sim, region);
        for (int i = 0; i < 3; i++)
        {
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        CommandNode lanePatrol = ours.Select(t => NodeOf(sim, t)).FirstOrDefault(n => n.Job == "patrol:lane:yokosuka>otaru:0");
        CommandNode approachPatrol = ours.Select(t => NodeOf(sim, t)).FirstOrDefault(n => n.Job == "patrol:approach:otaru:0");
        Assert.True(lanePatrol != null && approachPatrol != null, $"(both held: {JobsOf(sim, ours)})");
        GeoPoint was = lanePatrol.Work.Point;
        sim.Lanes.StateOf(otaruIn[0]).Quality = 60;
        sim.AI.CommandNow();
        Assert.True(lanePatrol.Job == "patrol:lane:yokosuka>otaru:0", $"(still on the lane: {lanePatrol.Job})");
        Assert.True(GeoPoint.DistanceNm(lanePatrol.Work.Point, approachPatrol.Work.Point) >= Commander.InterceptBoxNm / 2 && GeoPoint.DistanceNm(lanePatrol.Work.Point, was) < 1,
                    $"its last box kept, not beside the approaches' ({GeoPoint.DistanceNm(lanePatrol.Work.Point, approachPatrol.Work.Point):0} nm from it)");
    }

    // (Before, a carrier group could take the forward edge station) A carrier group alone in the Sea of Japan on Attack:
    // not the side toward the enemy, though it comes first; its one patrol told in today's line.
    public static void ACapitalGroupKeepsOffTheEnemysSide()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode region = tree.SectorNode("sea_of_japan");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "sea_of_japan").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        TaskForce carrier = Group(sim, "CVBG Kitty Hawk");
        sim.Orders.Sortie(carrier);
        carrier.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 30);
        carrier.Route.Clear();
        carrier.LeavingPortUntil = default;
        tree.AssignToSector(sim.State, carrier.Id, "sea_of_japan");
        region.Steering.Stance = Stance.Attack;
        CommandTree.PlayerSteers(region, CommandRules.StanceKey);
        Automate(sim, region);
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        CommandNode node = NodeOf(sim, carrier);
        Assert.True(Commander.PatrolStation(node.Job) is string s && s != "edge", $"a patrol, not the edge ({node.Job}: {node.Doing})");
        string what = node.Doing.Substring(node.Doing.IndexOf(") to ", StringComparison.Ordinal) + 5);
        Assert.True(sim.State.Messages.Skip(told).Count(m => m.Text.StartsWith("Sea of Japan (") && m.Text.EndsWith($"): {carrier.Name} to {what}.")) == 1,
                    $"one patrol: today's line ({string.Join(" | ", sim.State.Messages.Skip(told).Select(m => m.Text))})");
    }

    // (Before, a boat could sit off its own port) A submarine alone in the Sea of Japan: on Hold and on Defend, never a base's
    // approaches; on Defend a lane (or the middle).
    public static void ASubmarineNeverPatrolsOffAPort()
    {
        foreach (Stance stance in new[] { Stance.Hold, Stance.Defend })
        {
            CampaignSim sim = World(depots: true);
            CommandTree tree = sim.State.Command;
            CommandNode region = tree.SectorNode("sea_of_japan");
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && RegionOf(sim, t) == "sea_of_japan").ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            TaskForce boat = Group(sim, "Submarine Flotilla 1");
            sim.Orders.Sortie(boat);
            boat.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base("maizuru")), 0, 30);
            boat.Route.Clear();
            boat.LeavingPortUntil = default;
            tree.AssignToSector(sim.State, boat.Id, "sea_of_japan");
            region.Steering.Stance = stance;
            CommandTree.PlayerSteers(region, CommandRules.StanceKey);
            Automate(sim, region);
            sim.AI.CommandNow();
            string station = Commander.PatrolStation(NodeOf(sim, boat).Job);
            Assert.True(station != null && !station.StartsWith("approach:") && (stance != Stance.Defend || station.StartsWith("lane:") || station == "middle"),
                        $"{stance}: off the ports ({NodeOf(sim, boat).Job}: {NodeOf(sim, boat).Doing})");
        }
    }
}
