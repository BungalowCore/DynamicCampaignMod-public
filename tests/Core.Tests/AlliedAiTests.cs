using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G9) The allied AI: guards by the threat, a fleet's moves capped, a commander
// covering a landing, the theatre placing groups with no sector, and what an AI commander outside a Career player's post costs him or tells him.
internal static class AlliedAiTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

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

    private static string SectorOf(CampaignSim sim, TaskForce group) => sim.State.Command.SectorOf(NodeOf(sim, group))?.SectorId;

    // A red group put at sea at `at`, with no more than `ships` ships.
    private static TaskForce RedAt(CampaignSim sim, GeoPoint at, int ships = int.MaxValue)
    {
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = at;
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        while (frunze.Ships.Count > ships)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        return frunze;
    }

    private static void Automate(CampaignSim sim, CommandNode node)
    {
        sim.State.Command.Set(node, Automation.Automatic);
        sim.State.Command.Sync(sim.State);
    }

    private static void AtHold(CommandNode sector)
    {
        sector.Steering.Stance = Stance.Hold;
        CommandTree.PlayerSteers(sector, CommandRules.StanceKey);
    }

    // Only these of ours left in the sector, ready in port at Maizuru.
    private static void OnlyThese(CampaignSim sim, string sector, params TaskForce[] groups)
    {
        CommandTree tree = sim.State.Command;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && SectorOf(sim, t) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in groups)
            tree.AssignToSector(sim.State, t.Id, sector);
    }

    private static void Career_(CampaignSim sim, CommandNode post)
    {
        sim.State.Mode = CampaignMode.Career;
        string refused = Career.SetPlayerNode(sim.State, post, tell: false);
        Assert.True(refused == null, refused);
        sim.State.Command.Sync(sim.State);
    }

    private static List<string> GuardsOf(CommandTree tree, CommandNode sector, string baseId) =>
        tree.Children(sector).Where(n => n.Level == CommandLevel.TaskForce && n.Job?.StartsWith($"guard:{baseId}") == true).Select(n => n.Job).OrderBy(j => j, StringComparer.Ordinal).ToList();

    // A group broken into single ships, each a task force of its own at sea at `at` (the group's first ship keeps it). All of them, by id.
    private static List<TaskForce> Singles(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        while (group.Ships.Count > 1)
        {
            TaskForce one = sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (group, group.Ships.Count - 1) }, $"{group.Name} {group.Ships.Count}");
            Assert.True(one != null, "(a ship split off)");
        }
        sim.State.Command.Sync(sim.State);
        List<TaskForce> all = sim.State.TaskForces.Where(t => t == group || t.Name.StartsWith(group.Name + " ")).OrderBy(t => t.Id).ToList();
        foreach (TaskForce t in all)
        {
            sim.Orders.Sortie(t);
            t.Position = at;
            t.Route.Clear();
            t.LeavingPortUntil = default;
        }
        return all;
    }

    // A strong enemy off Maizuru: one guard the first round, a second and a third on the next ones, none beyond three.
    // ((1.0.1 package 5, item 20: what joins is counted, never below even) The same scene at even odds: no group of the sector
    // guards Maizuru against the Minsk group 150 nm off, each of them weaker than it (a sector job read at its area's odds); the older odds
    // (this file's world) post them one by one, below.)
    public static void NoGuardAgainstAStrongerEnemyAtEvenOdds()
    {
        CampaignSim sim = World(evenOdds: true);
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce[] ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20)).ToArray();
        OnlyThese(sim, "sea_of_japan", ours);
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150));
        red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
        Commander c = sim.AI.Commander;
        Assert.True(ours.All(t => c.Strength(t) < c.Strength(red)), "(each of ours weaker than it)");
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 0, $"no guard ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
    }

    public static void GuardsComeUntilTheyMatchTheThreat()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce[] ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20)).ToArray();
        Assert.True(ours.Length == 4, $"(four groups: {ours.Length})");
        OnlyThese(sim, "sea_of_japan", ours);
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150));
        red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
        Commander c = sim.AI.Commander;
        double need = c.Strength(red) * CommandRules.Odds(Stance.Hold);
        Assert.True(ours.Sum(c.Strength) < need, $"(red stronger than all of ours: {c.Strength(red)} against {ours.Sum(c.Strength)})");
        Assert.True(ours.All(t => c.Strength(red) >= Commander.GuardLeastShare * c.Strength(t)), "(no group too big to guard against it)");
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").SequenceEqual(new[] { "guard:maizuru" }), $"one guard the first round ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 2, $"two the next ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").SequenceEqual(new[] { "guard:maizuru", "guard:maizuru:1", "guard:maizuru:2" }), $"three at most ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
        Assert.True(tree.Children(sea).Count(n => n.Work?.Kind == MissionKind.GuardBase && n.Work.BaseId == "maizuru") == 3, "each a Guard a base order");
    }

    // The guards stop once they match the threat at the sector's odds, and each stance asks its own.
    public static void GuardsStopOnceTheThreatIsMatched()
    {
        // How many guards, of these strengths in order, the threat's need takes.
        static int Expected(IReadOnlyList<double> strengths, double need)
        {
            double have = 0;
            for (int i = 0; i < Commander.GuardsPerBase; i++)
            {
                have += strengths[i];
                if (have >= need)
                    return i + 1;
            }
            return Commander.GuardsPerBase;
        }
        (int Got, int Wanted) GuardsAt(Stance stance, int redShips)
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            CommandNode sea = tree.SectorNode("sea_of_japan");
            GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
            List<TaskForce> ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20));
            OnlyThese(sim, "sea_of_japan", ours.ToArray());
            Commander c = sim.AI.Commander;
            TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), redShips);
            sea.Steering.Stance = stance;
            CommandTree.PlayerSteers(sea, CommandRules.StanceKey);
            Automate(sim, sea);
            for (int i = 0; i < 4; i++)
                sim.AI.CommandNow();
            return (GuardsOf(tree, sea, "maizuru").Count, Expected(ours.Select(c.Strength).ToList(), c.Strength(red) * CommandRules.Odds(stance)));
        }
        // (A red force that Attack's odds and Defend's take a different number of guards to match, found by trying its size.)
        CampaignSim probe = World();
        Commander c0 = probe.AI.Commander;
        List<TaskForce> sample = Singles(probe, Group(probe, "Escort Flotilla 2"), new GeoPoint(39.5, 134.5));
        List<double> strengths = sample.Select(c0.Strength).ToList();
        TaskForce frunze = probe.State.TaskForces.First(t => t.Name == "Frunze Group");
        int ships = Enumerable.Range(1, frunze.Ships.Count).FirstOrDefault(n =>
        {
            double worth = frunze.Ships.Take(n).Sum(s => c0.Strength(new TaskForce { Ships = { s } }));
            return Expected(strengths, worth * CommandRules.Odds(Stance.Attack)) != Expected(strengths, worth * CommandRules.Odds(Stance.Defend));
        });
        Assert.True(ships > 0, "(a red force the stances answer differently)");
        foreach (Stance stance in new[] { Stance.Attack, Stance.Hold, Stance.Defend })
        {
            var (got, wanted) = GuardsAt(stance, ships);
            Assert.True(got == wanted, $"{stance}: {got} guards, wanted {wanted}");
        }
        Assert.True(GuardsAt(Stance.Attack, ships).Got < GuardsAt(Stance.Defend, ships).Got, "Defend asks more guards than Attack");
    }

    // A base's threat is all its enemies together (two reds, each alone wanting fewer guards than both).
    public static void AThreatIsAllItsEnemiesTogether()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        List<TaskForce> ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20));
        OnlyThese(sim, "sea_of_japan", ours.ToArray());
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), 1);
        TaskForce minsk = Group(sim, "Minsk Group");
        sim.Orders.Sortie(minsk);
        minsk.Position = GeoPoint.Offset(maizuru, 320, 150);
        minsk.Route.Clear();
        minsk.LeavingPortUntil = default;
        Commander c = sim.AI.Commander;
        while (minsk.Ships.Count > 1)
            minsk.Ships.RemoveAt(minsk.Ships.Count - 1);
        double weakest = ours.Min(c.Strength);
        // (Each alone within what one guard matches, both together not.)
        Assert.True(Math.Max(c.Strength(red), c.Strength(minsk)) * CommandRules.HoldOdds <= weakest, $"(each alone matched by one: {c.Strength(red)}, {c.Strength(minsk)}, ours {weakest})");
        Assert.True((c.Strength(red) + c.Strength(minsk)) * CommandRules.HoldOdds > ours.Max(c.Strength), $"(both together not: {c.Strength(red) + c.Strength(minsk)}, ours at most {ours.Max(c.Strength)})");
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 2, $"two guards for the two together ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
    }

    // A lost guard is replaced within a round or two; guards go when no longer needed ((1.0.5, A2) at once, RetaskHours (12 h) on
    // before), a too-big one too (held guards are measured again).
    public static void GuardsAreReplacedAndStoodDown()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        List<TaskForce> ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20));
        OnlyThese(sim, "sea_of_japan", ours.ToArray());
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150));
        red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
        AtHold(sea);
        Automate(sim, sea);
        for (int i = 0; i < 3; i++)
            sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 3, "(three guards)");
        // (The first guard sunk: the slot refilled, never above three.)
        TaskForce first = sim.State.TaskForces.First(t => NodeOf(sim, t)?.Job == "guard:maizuru");
        sim.State.TaskForces.Remove(first);
        tree.Sync(sim.State);
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 3 && GuardsOf(tree, sea, "maizuru").Contains("guard:maizuru"), $"refilled ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
        // ((1.0.5, A2: a job is taken back as soon as its reason is gone (was 12 h)) Red gone: released at the next
        // round, no 12 h wait (this test asserted "not before RetaskHours" until then).)
        sim.State.TaskForces.Remove(red);
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 0, $"released at once ({string.Join(", ", GuardsOf(tree, sea, "maizuru"))})");
    }

    // A guard kept when the threat has shrunk under a quarter of it is stood down ((1.0.5, A2) at once; RetaskHours on before).
    public static void AGuardTooBigForTheThreatIsStoodDown()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce big = Group(sim, "Escort Flotilla 2");
        OnlyThese(sim, "sea_of_japan", big);
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150));
        Commander c = sim.AI.Commander;
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, big).Job == "guard:maizuru", "(guards it)");
        foreach (TaskForce donor in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t != big).ToList())
            big.Ships.AddRange(donor.Ships.Take(4));
        while (red.Ships.Count > 1)
            red.Ships.RemoveAt(red.Ships.Count - 1);
        Assert.True(c.Strength(red) < Commander.GuardLeastShare * c.Strength(big), "(the enemy now under a quarter)");
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, big).Job == null || !NodeOf(sim, big).Job.StartsWith("guard:"), $"stood down at once ({NodeOf(sim, big).Job})");
    }

    // A big group doesn't guard against an enemy under a quarter of its strength; a small one does.
    public static void ABigGroupDoesNotGuardAgainstAMinnow()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce big = Group(sim, "Escort Flotilla 2"), small = Group(sim, "Escort Flotilla 3");
        foreach (TaskForce donor in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t != big && t != small).ToList())
            big.Ships.AddRange(donor.Ships.Take(4));
        OnlyThese(sim, "sea_of_japan", big);
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), 1);
        Commander c = sim.AI.Commander;
        Assert.True(c.Strength(red) < Commander.GuardLeastShare * c.Strength(big), $"(the enemy under a quarter: {c.Strength(red)} against {c.Strength(big)})");
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        Assert.True(GuardsOf(tree, sea, "maizuru").Count == 0, "the big group does not guard");
        while (small.Ships.Count > 1)
            small.Ships.RemoveAt(small.Ships.Count - 1);
        Assert.True(c.Strength(red) >= Commander.GuardLeastShare * c.Strength(small), "(the small one's quarter is under it)");
        tree.AssignToSector(sim.State, small.Id, "sea_of_japan");
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, small).Job == "guard:maizuru", $"the small group guards ({NodeOf(sim, small).Job})");
    }

    // ((1.0.5, A2: a fleet moves as many groups a plan as it needs (was one per 6 h); moved from the old "at most
    // one task force in 6 h", AFleetMovesAtMostOnceInSixHours) Against more than one group can meet, more than one moved in the same plan; a
    // moved group not moved again within ReassignHours (6 h).
    public static void AFleetMovesAsManyAsTheThreatNeeds()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north");
        TaskForce[] yellow = { Group(sim, "DESRON 15"), Group(sim, "Escort Flotilla 2"), Group(sim, "Escort Flotilla 3") };
        foreach (TaskForce t in yellow)
        {
            tree.AssignToSector(sim.State, t.Id, "yellow_sea");
            NodeOf(sim, t).ReassignedAt = default;
        }
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && SectorOf(sim, t) == "east_china_sea").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        TaskForce red = RedAt(sim, new GeoPoint(28.5, 125.5));
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "east_china_sea", "(red in the East China Sea)");
        // (Enough of an enemy that a second group is still wanted after the first.)
        red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
        Commander strength = sim.AI.Commander;
        Assert.True(strength.Strength(red) * CommandRules.HoldOdds > yellow.Max(strength.Strength), "(still short after one move)");
        Automate(sim, fleet);
        // (From any quiet sector of the fleet: the nearest able one, not always the Yellow Sea's.)
        int Moved() => sim.State.TaskForces.Count(t => t.SideId == "blue" && t.Convoy == null && SectorOf(sim, t) == "east_china_sea");
        sim.AI.CommandNow();
        int first = Moved();
        Assert.True(first >= 2, $"more than one moved in one plan ({first})");
        Assert.True(fleet.LastMove == sim.State.Now, "its time kept");
        List<TaskForce> there = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && SectorOf(sim, t) == "east_china_sea").ToList();
        // (The threat moves to the Yellow Sea, 5.5 h on: none of those moved is moved again.)
        red.Position = new GeoPoint(36.0, 123.5);
        Assert.True(sim.State.Sectors.SectorAt(red.Position) == "yellow_sea", "(red in the Yellow Sea)");
        foreach (TaskForce t in there)
            NodeOf(sim, t).ReassignedAt = sim.State.Now.AddHours(-5.5);
        sim.AI.CommandNow();
        Assert.True(there.All(t => SectorOf(sim, t) == "east_china_sea"), $"none moved again within 6 h ({string.Join(", ", there.Select(t => $"{t.Name}: {SectorOf(sim, t)}"))})");
        // (6 h on (12 h before 1.0.5, A2): they may go.)
        foreach (TaskForce t in there)
            NodeOf(sim, t).ReassignedAt = sim.State.Now.AddHours(-6);
        sim.AI.CommandNow();
        Assert.True(there.Any(t => SectorOf(sim, t) == "yellow_sea"), $"at 6 h moved to the threat ({string.Join(", ", there.Select(t => $"{t.Name}: {SectorOf(sim, t)}"))})");
    }

    // A landing at sea in the sector gets one warship group; none if a group of the player's is covering it already.
    public static void ASectorCoversALandingAtSea()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        TaskForce landing = Group(sim, "ARG Tarawa"), a = Group(sim, "Escort Flotilla 2"), b = Group(sim, "Escort Flotilla 3");
        OnlyThese(sim, "sea_of_japan", landing, a, b);
        sim.Orders.Sortie(landing);
        landing.Position = new GeoPoint(39.5, 134.5);
        landing.Route.Clear();
        landing.LeavingPortUntil = default;
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing.Position };
        tree.Set(NodeOf(sim, landing), Automation.Manual);
        Assert.True(sim.Missions.LandingGroup(landing), "(a landing at sea)");
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        string job = $"coverlanding:{landing.Id}";
        List<CommandNode> covering = tree.Children(sea).Where(n => n.Job == job).ToList();
        Assert.True(covering.Count == 1 && covering[0].Work?.Kind == MissionKind.CoverLanding && covering[0].Work.TargetId == landing.Id, $"one group given it ({covering.Count})");
        sim.AI.CommandNow();
        Assert.True(tree.Children(sea).Count(n => n.Job == job) == 1, "not given twice");

        // (The landing sails out of the sector: its cover stays with it, past the sector line and a day on; a sector doesn't send a second.)
        CommandNode coverer = covering[0];
        landing.Position = new GeoPoint(28.5, 125.5);
        Assert.True(sim.State.Sectors.SectorAt(landing.Position) != "sea_of_japan", "(out of the sector)");
        coverer.TaskedAt = sim.State.Now.AddHours(-24);
        sim.AI.CommandNow();
        Assert.True(coverer.Job == job && coverer.Work?.Kind == MissionKind.CoverLanding, $"its cover goes on ({coverer.Job}, {coverer.Work?.Kind})");
        // (The next sector has a free warship group in reach and still sends none: the landing has its cover.)
        CommandNode there = tree.SectorAt(sim.State, landing.Position);
        TaskForce nearby = Group(sim, "DESRON 15");
        tree.AssignToSector(sim.State, nearby.Id, there.SectorId);
        sim.Orders.Sortie(nearby);
        nearby.Position = GeoPoint.Offset(landing.Position, 90, 40);
        nearby.Route.Clear();
        nearby.LeavingPortUntil = default;
        Automate(sim, there);
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, nearby).Job != job, $"no second cover in the next sector ({NodeOf(sim, nearby).Job})");

        // (The player's own group covering it: none sent.)
        CampaignSim other = World();
        CommandTree tree2 = other.State.Command;
        CommandNode sea2 = tree2.SectorNode("sea_of_japan");
        TaskForce landing2 = Group(other, "ARG Tarawa"), mine = Group(other, "DESRON 15"), a2 = Group(other, "Escort Flotilla 2");
        OnlyThese(other, "sea_of_japan", landing2, mine, a2);
        foreach (TaskForce t in new[] { landing2, mine })
        {
            other.Orders.Sortie(t);
            t.Position = new GeoPoint(39.5, 134.5);
            t.Route.Clear();
            t.LeavingPortUntil = default;
        }
        landing2.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing2.Position };
        mine.Mission = new GroupMission { Kind = MissionKind.CoverLanding, TargetId = landing2.Id, Point = landing2.Position };
        tree2.Set(NodeOf(other, landing2), Automation.Manual);
        tree2.Set(NodeOf(other, mine), Automation.Manual);
        AtHold(sea2);
        Automate(other, sea2);
        other.AI.CommandNow();
        Assert.True(!tree2.Children(sea2).Any(n => n.Job == $"coverlanding:{landing2.Id}"), "already covered by the player's");
    }

    // Cover a landing ranks after a guard and before an intercept; a submarine group isn't sent; the AI's own landing (run by its commander) is covered as the player's is.
    public static void ACoverRanksBetweenAGuardAndAnIntercept()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
        TaskForce landing = Group(sim, "ARG Tarawa");
        List<TaskForce> ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20));
        OnlyThese(sim, "sea_of_japan", new[] { landing }.Concat(ours).ToArray());
        sim.Orders.Sortie(landing);
        landing.Position = new GeoPoint(39.5, 134.5);
        landing.Route.Clear();
        landing.LeavingPortUntil = default;
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing.Position };
        // (A small enemy: every one of the three jobs is fit for these groups, so the order is the scores'.)
        TaskForce red = RedAt(sim, GeoPoint.Offset(maizuru, 300, 150), 1);
        // (Two groups for the three jobs: the guard and the cover, no intercept.)
        foreach (TaskForce extra in ours.Skip(2))
            tree.AssignToSector(sim.State, extra.Id, null);
        AtHold(sea);
        Automate(sim, sea);
        sim.AI.CommandNow();
        List<string> jobs = tree.Children(sea).Where(n => n.Level == CommandLevel.TaskForce && n.Job != null).Select(n => n.Job).ToList();
        Assert.True(jobs.Contains("guard:maizuru") && jobs.Contains($"coverlanding:{landing.Id}") && !jobs.Any(j => j.StartsWith("intercept:")),
            $"the guard and the cover before the intercept ({string.Join(", ", jobs)})");

        // (A submarine group doesn't cover a landing: with only it and the landing in the sector, the cover goes to nobody.)
        CampaignSim sub = World();
        CommandTree treeS = sub.State.Command;
        CommandNode seaS = treeS.SectorNode("sea_of_japan");
        TaskForce landingS = Group(sub, "ARG Tarawa"), boats = Group(sub, "Submarine Flotilla 1");
        OnlyThese(sub, "sea_of_japan", landingS, boats);
        foreach (TaskForce t in new[] { landingS, boats })
        {
            sub.Orders.Sortie(t);
            t.Position = new GeoPoint(39.5, 134.5);
            t.Route.Clear();
            t.LeavingPortUntil = default;
        }
        landingS.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landingS.Position };
        treeS.Set(NodeOf(sub, landingS), Automation.Manual);
        AtHold(seaS);
        Automate(sub, seaS);
        sub.AI.CommandNow();
        Assert.True(NodeOf(sub, boats).Job?.StartsWith("coverlanding") != true, $"a submarine group doesn't cover ({NodeOf(sub, boats).Job})");

        // (One group for the two: the guard first.)
        CampaignSim one = World();
        CommandTree tree2 = one.State.Command;
        CommandNode sea2 = tree2.SectorNode("sea_of_japan");
        TaskForce landing2 = Group(one, "ARG Tarawa");
        List<TaskForce> ours2 = Singles(one, Group(one, "Escort Flotilla 2"), GeoPoint.Offset(maizuru, 0, 20));
        OnlyThese(one, "sea_of_japan", landing2, ours2[0]);
        one.Orders.Sortie(landing2);
        landing2.Position = new GeoPoint(39.5, 134.5);
        landing2.Route.Clear();
        landing2.LeavingPortUntil = default;
        landing2.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing2.Position };
        tree2.Set(NodeOf(one, landing2), Automation.Manual);
        RedAt(one, GeoPoint.Offset(maizuru, 300, 150), 1);
        AtHold(sea2);
        Automate(one, sea2);
        one.AI.CommandNow();
        Assert.True(NodeOf(one, ours2[0]).Job == "guard:maizuru", $"one group: the guard before the cover ({NodeOf(one, ours2[0]).Job})");
    }

    // A base's first guard comes before another base's second: two bases threatened by more than one group can match, and only one free group left for the two jobs.
    public static void EachBasesFirstGuardComesBeforeAnothersSecond()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        string[] sectors = { "japan_pacific", "sea_of_japan", "east_china_sea", "yellow_sea" };
        CommandNode sector = null;
        List<BaseDefinition> bases = null;
        foreach (string id in sectors)
        {
            bases = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && sim.State.Sectors.SectorAt(sim.State.Position(b)) == id && sim.Missions.GuardPoint(b) != null)
                .OrderBy(b => b.id, StringComparer.Ordinal).ToList();
            if (bases.Count >= 2)
            {
                sector = tree.SectorNode(id);
                break;
            }
        }
        Assert.True(sector != null, "(a sector with two ports of ours)");
        BaseDefinition first = bases[0], second = bases[1];
        GeoPoint a = sim.State.Position(first), b2 = sim.State.Position(second);
        List<TaskForce> ours = Singles(sim, Group(sim, "Escort Flotilla 2"), GeoPoint.Offset(a, 90, 20));
        OnlyThese(sim, sector.SectorId, ours[0]);
        // (One strong enemy off the first, one strong enemy off the second, as far as each is nearest its own.)
        TaskForce red1 = RedAt(sim, GeoPoint.Offset(a, 90, 10));
        TaskForce red2 = Group(sim, "Minsk Group");
        sim.Orders.Sortie(red2);
        red2.Position = GeoPoint.Offset(b2, 90, 10);
        red2.Route.Clear();
        red2.LeavingPortUntil = default;
        Assert.True(GeoPoint.DistanceNm(red1.Position, a) < GeoPoint.DistanceNm(red1.Position, b2) && GeoPoint.DistanceNm(red2.Position, b2) < GeoPoint.DistanceNm(red2.Position, a), "(each off its own)");
        AtHold(sector);
        Automate(sim, sector);
        sim.AI.CommandNow();
        string firstJob = NodeOf(sim, ours[0]).Job;
        Assert.True(firstJob?.StartsWith("guard:") == true, $"(a first guard: {firstJob})");
        // (One more free group: another base's first guard, not this base's second.)
        tree.AssignToSector(sim.State, ours[1].Id, sector.SectorId);
        sim.AI.CommandNow();
        string secondJob = NodeOf(sim, ours[1]).Job;
        Assert.True(secondJob?.StartsWith("guard:") == true && secondJob != firstJob && !secondJob.Contains(firstJob.Substring("guard:".Length) + ":"), $"another base's first guard ({secondJob}, the first {firstJob})");
    }

    // A fleet's moves don't take a group from a landing's cover.
    public static void AFleetMoveDoesNotTakeALandingsCover()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode fleet = tree.FleetNode("7th_fleet_north");
        TaskForce landing = Group(sim, "ARG Tarawa"), cover = Group(sim, "Escort Flotilla 2"), other = Group(sim, "Escort Flotilla 3");
        foreach (TaskForce t in new[] { landing, cover, other })
        {
            tree.AssignToSector(sim.State, t.Id, "yellow_sea");
            NodeOf(sim, t).ReassignedAt = default;
        }
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && SectorOf(sim, t) == "east_china_sea").ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        foreach (TaskForce t in new[] { landing, cover })
        {
            sim.Orders.Sortie(t);
            t.Position = new GeoPoint(36.0, 123.5);
            t.Route.Clear();
            t.LeavingPortUntil = default;
        }
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "qingdao", Point = landing.Position };
        tree.Set(NodeOf(sim, landing), Automation.Manual);
        TaskForce red = RedAt(sim, new GeoPoint(28.5, 125.5));
        red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
        // (A first round with the fleet's move held back: its sector gives the cover. (1.0.5, A2) Held back by the two groups' own 6 h
        // (ReassignHours): the fleet's one-move clock is gone.)
        foreach (TaskForce t in new[] { cover, other })
            NodeOf(sim, t).ReassignedAt = sim.State.Now;
        Automate(sim, fleet);
        sim.AI.CommandNow();
        CommandNode node = NodeOf(sim, cover);
        Assert.True(node.Work?.Kind == MissionKind.CoverLanding, $"(the sector gave the cover: {node.Work?.Kind} {node.Job})");
        // (The next the fleet moves a group to the threat: the other one, not the cover.)
        fleet.LastMove = default;
        foreach (TaskForce t in new[] { cover, other })
            NodeOf(sim, t).ReassignedAt = default;
        sim.AI.CommandNow();
        Assert.True(SectorOf(sim, cover) == "yellow_sea" && NodeOf(sim, cover).Work?.Kind == MissionKind.CoverLanding, $"the cover stays with its landing ({NodeOf(sim, cover).Work?.Kind}, {SectorOf(sim, cover)})");
        Assert.True(fleet.LastMove == sim.State.Now, "(a move was made, of another group)");
    }

    // Obeying a standing "cover" order doesn't cancel it: a Captain whose standing order is a landing's cover takes it up, and the order stands with no new line.
    public static void ObeyingAStandingCoverOrderKeepsIt()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sea = tree.SectorNode("sea_of_japan");
        TaskForce landing = Group(sim, "ARG Tarawa"), mine = Group(sim, "Escort Flotilla 2");
        OnlyThese(sim, "sea_of_japan", landing, mine);
        foreach (TaskForce t in new[] { landing, mine })
        {
            sim.Orders.Sortie(t);
            t.Position = new GeoPoint(39.5, 134.5);
            t.Route.Clear();
            t.LeavingPortUntil = default;
        }
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing.Position };
        Career_(sim, NodeOf(sim, mine));
        Assert.True(tree.Automatic(sea), "(its sector run by its commander)");
        sim.AI.CommandNow();
        CommandNode post = NodeOf(sim, mine);
        string job = $"coverlanding:{landing.Id}";
        Assert.True(post.StandingJob == job, $"(his standing order: {post.StandingJob})");
        Assert.True(sim.Missions.CoverLanding(mine, landing) == null, "(he obeys it)");
        int lines = sim.State.Messages.Count(m => m.Text.Contains("rders from") || m.Text.Contains("Standing"));
        DateTime at = post.StandingAt;
        sim.AI.CommandNow();
        Assert.True(post.StandingJob == job && post.StandingAt == at, $"the order stands ({post.StandingJob})");
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("rders from") || m.Text.Contains("Standing")) == lines, "no new line");
    }

    // Inside his post a sector's tasking line still reaches him (a fleet post, one of his sectors released).
    public static void ACommanderInsideHisPostStillTellsHim()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Career_(sim, tree.FleetNode("7th_fleet_north"));
        CommandNode sea = tree.SectorNode("sea_of_japan");
        Automate(sim, sea);
        int before = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(sim.State.Messages.Skip(before).Any(m => m.Text.StartsWith("Sea of Japan (") && m.Text.Contains(" to ")), "tasking inside his post is told");
    }

    // In Career the sector commanders outside his post raise escorts at no cost, by the raise and by the day, and without a word to him; in
    // his own sector he still pays; in Theatre Commander as before (RegionCommandTests.ARegionSetsEscortsWithinItsCap).
    public static void EscortsOutsideHisPostCostHimNothing()
    {
        CampaignSim sim = World(depots: true);
        CommandTree tree = sim.State.Command;
        SupplyLane lane = sim.Lanes.Network.LanesOf("blue").Where(l => sim.State.Base(l.ToId) is BaseDefinition b && sim.State.Sectors.SectorAt(sim.State.Position(b)) != null)
            .OrderBy(l => l.Key, StringComparer.Ordinal).First();
        CommandNode region = tree.SectorAt(sim.State, sim.State.Position(sim.State.Base(lane.ToId)));
        // (His post: a task force in another sector.)
        CommandNode post = tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && tree.SectorOf(n) is CommandNode s && s != region);
        Career_(sim, post);
        sim.State.Points["blue"] = 3;
        foreach (LaneSegment s in lane.Segments)
            sim.Lanes.StateOf(s).Quality = 10;
        tree.Memory ??= new SideAiState { SideId = "blue" };
        tree.Memory.LaneWatch[lane.Key] = new LaneWatchRecord { CutSince = sim.State.Now.AddHours(-13) };
        // (More than his 3 points' worth over the day, and the raise itself would cost him 2.)
        int lines = sim.State.Messages.Count(m => m.Text.Contains("escorts on the"));
        sim.AI.CommandNow();
        Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.Light, "raised by its commander");
        Assert.True(sim.State.PointsOf("blue") == 3, $"no points taken ({sim.State.PointsOf("blue")})");
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("escorts on the")) == lines, "not told");
        Assert.True(sim.Attrition.DailyCostOf("blue") == 0, $"nothing a day ({sim.Attrition.DailyCostOf("blue")})");
        sim.Attrition.Update();
        sim.State.Now = sim.State.Now.AddDays(1).AddHours(1);
        sim.Attrition.Update();
        Assert.True(sim.State.PointsOf("blue") == 3, $"the day's payment takes nothing ({sim.State.PointsOf("blue")})");
        Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.Light, "and it stays");

        Assert.True(sim.Attrition.PaidLanesOf("blue") == 0, "none shown as paid");

        // (The enemy's lanes in Career: paid as before.)
        Assert.True(sim.Lanes.Network.LanesOf("red").All(l => !sim.Attrition.Free(l)), "the enemy's lanes are never free");

        // (A lane of his own sector's: his to pay, by the raise and by the day.)
        CampaignSim own = World(depots: true);
        CommandTree tree2 = own.State.Command;
        SupplyLane lane2 = own.Lanes.Network.LanesOf("blue").Where(l => own.State.Base(l.ToId) is BaseDefinition b && own.State.Sectors.SectorAt(own.State.Position(b)) != null)
            .OrderBy(l => l.Key, StringComparer.Ordinal).First();
        Career_(own, tree2.SectorAt(own.State, own.State.Position(own.State.Base(lane2.ToId))));
        Assert.True(!own.Attrition.Free(lane2), "inside his post: his");
        own.State.Points["blue"] = 100;
        Assert.True(own.Attrition.SetEscortLevel(lane2.Key, EscortLevel.Light) == null, "(raised)");
        Assert.True(own.State.PointsOf("blue") == 100 - LaneAttrition.LightCost, $"paid at once ({own.State.PointsOf("blue")})");
        Assert.True(own.Attrition.DailyCostOf("blue") == LaneAttrition.LightCost, "and by the day");

        // (An air base post: the sector over it isn't his, so its commander's raise on a lane into his own field is free; one he sets himself is his to pay.)
        CampaignSim field = World(depots: true);
        CommandTree tree3 = field.State.Command;
        SupplyLane lane3 = field.Lanes.Network.LanesOf("blue").Where(l => tree3.NodeOfBase(l.ToId) != null).OrderBy(l => l.Key, StringComparer.Ordinal).First();
        Career_(field, tree3.NodeOfBase(lane3.ToId));
        Assert.True(field.Attrition.Free(lane3), "a base post: its sector commander's");
        tree3.PlayerSetsEscort(lane3.Key);
        Assert.True(!field.Attrition.Free(lane3), "set by himself: his");

        // (A lane he set himself, then moved to a post elsewhere: he no longer pays for it, and its sector commander may change it.)
        CampaignSim moved = World(depots: true);
        CommandTree tree4 = moved.State.Command;
        SupplyLane lane4 = moved.Lanes.Network.LanesOf("blue").Where(l => moved.State.Base(l.ToId) is BaseDefinition b && moved.State.Sectors.SectorAt(moved.State.Position(b)) != null)
            .OrderBy(l => l.Key, StringComparer.Ordinal).First();
        CommandNode home = tree4.SectorAt(moved.State, moved.State.Position(moved.State.Base(lane4.ToId)));
        Career_(moved, home);
        moved.State.Points["blue"] = 100;
        Assert.True(moved.Attrition.SetEscortLevel(lane4.Key, EscortLevel.Strong) == null, "(he sets it)");
        tree4.PlayerSetsEscort(lane4.Key);
        CommandNode elsewhere = tree4.Nodes.First(n => n.Level == CommandLevel.Sector && n != home);
        Career_(moved, elsewhere);
        Assert.True(moved.Attrition.Free(lane4) && moved.Attrition.DailyCostOf("blue") == 0, $"moved away: not his any more ({moved.Attrition.DailyCostOf("blue")})");
        // (Its sector commander takes it back: secure 48 h, a step down, at no cost.)
        int points = moved.State.PointsOf("blue");
        foreach (LaneSegment s in lane4.Segments)
            moved.Lanes.StateOf(s).Quality = 95;
        tree4.Memory ??= new SideAiState { SideId = "blue" };
        tree4.Memory.LaneWatch[lane4.Key] = new LaneWatchRecord { SecureSince = moved.State.Now.AddHours(-Commander.StandDownHours - 1) };
        moved.AI.CommandNow();
        Assert.True(LaneAttrition.LevelOf(moved.State, lane4) < EscortLevel.Strong, $"its commander steps it down ({LaneAttrition.LevelOf(moved.State, lane4)})");
        Assert.True(moved.State.PointsOf("blue") == points, "at no cost");
    }

    // (PlayerCommand's Sitreps: "the rest report to their own superiors, not to him") In Career no sitrep, tasking or move line reaches him from outside his post;
    // in Theatre Commander they do.
    public static void OutsideCommandersReportToTheirOwnSuperiors()
    {
        string atSeaJob = null;
        (int Sitreps, int Tasking, int Moves, int AtSea) Lines(bool career)
        {
            CampaignSim sim = World();
            CommandTree tree = sim.State.Command;
            CommandNode fleet = tree.FleetNode("7th_fleet_north");
            TaskForce[] yellow = { Group(sim, "DESRON 15"), Group(sim, "Escort Flotilla 2") };
            foreach (TaskForce t in yellow)
            {
                tree.AssignToSector(sim.State, t.Id, "yellow_sea");
                NodeOf(sim, t).ReassignedAt = default;
            }
            // (One of them at sea, as a sector's tasking runs through Missions at once then.)
            sim.Orders.Sortie(yellow[0]);
            yellow[0].Position = new GeoPoint(36.0, 123.5);
            yellow[0].Route.Clear();
            yellow[0].LeavingPortUntil = default;
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && SectorOf(sim, t) == "east_china_sea").ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            RedAt(sim, new GeoPoint(28.5, 125.5));
            if (career)
                Career_(sim, NodeOf(sim, Group(sim, "CVBG Enterprise")));
            else
                tree.Set(tree.Root, Automation.Automatic);
            Automate(sim, fleet);
            int before = sim.State.Messages.Count;
            tree.NextSitrep = sim.State.Now.AddHours(1);
            sim.AI.CommandNow();
            tree.NextSitrep = sim.State.Now.AddMinutes(-1);
            sim.AI.CommandNow();
            var fresh = sim.State.Messages.Skip(before).ToList();
            atSeaJob = NodeOf(sim, yellow[0]).Job;
            return (fresh.Count(m => m.Text.StartsWith("Sitrep, 7th Fleet North")),
                    fresh.Count(m => (m.Text.Contains(" to patrol") || m.Text.Contains(" to guard") || m.Text.Contains(" to hunt")) && m.Text.Contains("(")),
                    fresh.Count(m => m.Text.Contains("is assigned to")),
                    fresh.Count(m => m.Text.StartsWith(yellow[0].Name + ": ")));
        }
        var career = Lines(true);
        Assert.True(career == (0, 0, 0, 0), $"Career, outside his post and fleet: nothing ({career})");
        var theatre = Lines(false);
        // ((1.0.5, A2; rule 5: a patrol given says today's sector order line once) The group at sea given a patrol: the sector's
        // order line its one line, no Missions line beside it (this asserted AtSea >= 1 for any job until then); any other job, as before.)
        bool patrol = Commander.PatrolStation(atSeaJob) != null;
        Assert.True(theatre.Sitreps == 1 && theatre.Tasking >= 1 && theatre.Moves >= 1 && (patrol ? theatre.AtSea == 0 : theatre.AtSea >= 1),
                    $"Theatre Commander: told as before ({theatre}, the group at sea on {atSeaJob})");

        // (A post inside that fleet: its own fleet's sitrep he still reads, the one he serves under.)
        CampaignSim sim2 = World();
        CommandTree tree2 = sim2.State.Command;
        CommandNode fleet2 = tree2.FleetNode("7th_fleet_north");
        TaskForce mine = Group(sim2, "DESRON 15");
        tree2.AssignToSector(sim2.State, mine.Id, "yellow_sea");
        Career_(sim2, NodeOf(sim2, mine));
        Assert.True(tree2.FleetOf(NodeOf(sim2, mine)) == fleet2, "(his post under that fleet)");
        Automate(sim2, fleet2);
        tree2.NextSitrep = sim2.State.Now.AddMinutes(-1);
        int before2 = sim2.State.Messages.Count;
        sim2.AI.CommandNow();
        tree2.NextSitrep = sim2.State.Now.AddMinutes(-1);
        sim2.AI.CommandNow();
        Assert.True(sim2.State.Messages.Skip(before2).Any(m => m.Text.StartsWith("Sitrep, 7th Fleet North")), "his own fleet's sitrep reaches him");
    }

    // In Career below the theatre a task force left under the Theatre goes to its sector; if that is his own post's, to the nearest other. Theatre Commander: his.
    public static void TheTheatrePlacesAGroupWithNoSector()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce loose = Group(sim, "Escort Flotilla 2"), mine = Group(sim, "DESRON 15");
        Career_(sim, NodeOf(sim, mine));
        string home = tree.HomeSector(sim.State, loose).SectorId;
        tree.AssignToSector(sim.State, loose.Id, null);
        Assert.True(NodeOf(sim, loose).ParentId == tree.Root.Id, "(under the Theatre)");
        sim.AI.CommandNow();
        Assert.True(SectorOf(sim, loose) == home, $"to its home sector ({SectorOf(sim, loose)})");

        // (His post a sector, the group's home inside it: the nearest other.)
        CampaignSim other = World();
        CommandTree tree2 = other.State.Command;
        TaskForce loose2 = Group(other, "Escort Flotilla 2");
        CommandNode sector = tree2.HomeSector(other.State, loose2);
        Career_(other, sector);
        tree2.AssignToSector(other.State, loose2.Id, null);
        other.AI.CommandNow();
        Assert.True(SectorOf(other, loose2) is string put && put != sector.SectorId && !tree2.Inside(tree2.SectorOf(NodeOf(other, loose2))), $"to the nearest outside his post ({SectorOf(other, loose2)})");
        // (The nearest: by the sectors' labels on the baked map.)
        SectorMap map = other.State.Sectors;
        double Dist(CommandNode n) => GeoPoint.DistanceNm(loose2.Position, map.Labels[map.Index(n.SectorId)]);
        double got = Dist(tree2.SectorOf(NodeOf(other, loose2)));
        Assert.True(tree2.Nodes.Where(n => n.Level == CommandLevel.Sector && !tree2.Inside(n) && map.Index(n.SectorId) >= 0).All(n => Dist(n) >= got - 0.01), "the nearest one, not any");

        // (Theatre Commander: under the Theatre is the player's own.)
        CampaignSim theatre = World();
        CommandTree tree3 = theatre.State.Command;
        TaskForce loose3 = Group(theatre, "Escort Flotilla 2");
        tree3.AssignToSector(theatre.State, loose3.Id, null);
        Automate(theatre, tree3.FleetNode("7th_fleet_north"));
        theatre.AI.CommandNow();
        Assert.True(NodeOf(theatre, loose3).ParentId == tree3.Root.Id, "Theatre Commander: left where the player put it");
    }

    // G6's "on station" line reads the tasks of his bases' commanders.
    public static void AirCoverOnStationIsShown()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        Squadron eagles = sim.State.Squadrons.First(q => q.SideId == "blue" && q.Airframes.Any(a => a.UnitIni == "usaf_f-15c"));
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Eagle 1", SideId = "blue", Nation = "US", SquadronId = eagles.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir",
            Position = desron.Position, SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000,
        };
        flight.Airframes.Add(eagles.Airframes.First(a => a.UnitIni == "usaf_f-15c"));
        sim.State.Flights.Add(flight);
        Assert.True(sim.Admiralty.AirCoverOnStation(desron) == null, "(none up)");
        tree.Memory ??= new SideAiState { SideId = "blue" };
        tree.Memory.Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), MoverId = flight.Id, Mission = AirMission.Cover, TargetId = desron.Id, Since = sim.State.Now });
        string line = sim.Admiralty.AirCoverOnStation(desron);
        Assert.True(line != null && line.Contains("on station"), $"shown ({line})");
    }
}
