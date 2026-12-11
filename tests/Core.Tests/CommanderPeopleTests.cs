using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F4) The player's named commanders: drawn from the campaign's seed for
// every node, ranks by post, navy and era, traits within their limits, experience and grades, earned traits, the assigned trait at
// Veteran, relief to the reserve, the replacement's three candidates and the hour, loss with the flagship, merge and split, a few trait
// effects on decisions, saves and older saves, and the data files.
internal static class CommanderPeopleTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static CommandTree Tree(CampaignSim sim) => sim.State.Command;

    private static CommanderPerson PersonOf(CampaignSim sim, CommandNode node) => Commanders.PersonOf(sim.State, node);

    private static CommandNode NodeOf(CampaignSim sim, string group) => Tree(sim).NodeOf(sim.State.TaskForces.First(t => t.Name == group).Id);

    // The draw of every node as text, in the tree's order (name, navy, traits, points).
    private static string Roster(CampaignSim sim) =>
        string.Join("|", Tree(sim).Nodes.OrderBy(n => n.Id).Select(n => PersonOf(sim, n) is CommanderPerson p
            ? $"{n.Id}:{p.Navy}:{p.Name}:{string.Join(",", p.Traits)}:{p.Xp}" : $"{n.Id}:-"));

    // Every node's commander drawn again from scratch (an older save's draw), with `seed` the game's seed.
    private static void Redraw(CampaignSim sim, int seed)
    {
        sim.State.GroupSeed = seed;
        Tree(sim).Staff = new CommanderStaff();
        foreach (CommandNode node in Tree(sim).Nodes)
            node.PersonId = 0;
        Tree(sim).Sync(sim.State);
    }

    // (Every node has a named commander, drawn from the campaign seed) Every node but the Theatre has one, of its navy
    // (a task force's flag), names unique in a navy; the same seed draws the same commanders, another seed others.
    public static void EveryNodeDrawnBySeed()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandTree tree = Tree(sim);
        Assert.True(tree.Nodes.Where(n => n.Level != CommandLevel.Theatre).All(n => PersonOf(sim, n) != null), "every node named");
        Assert.True(PersonOf(sim, tree.Root) == null, "the Theatre is the player");
        List<CommanderPerson> people = tree.Staff.People.Where(p => p.Status == CommanderStatus.Active).ToList();
        Assert.True(people.GroupBy(p => p.Navy + p.Name).All(g => g.Count() == 1), "names unique in a navy");
        CommanderBook book = sim.State.Definition.commanders;
        Assert.True(book != CommanderBook.Builtin && book.navies.Count >= 20, "the mod's lists read");
        foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce))
        {
            TaskForce group = sim.State.TaskForces.First(t => t.Id == node.MoverId);
            Assert.True(PersonOf(sim, node).Navy == (book.NavyOfNation(group.Nation) ?? book.NavyOfNation("US")).id, $"{group.Name}'s commander of its flag's navy ({group.Nation})");
        }
        string first = Roster(sim);
        Assert.True(Roster(TestWorld.NewSim(commanderTraits: true)) == first, "the same seed, the same commanders");
        Redraw(sim, 0);
        Assert.True(Roster(sim) == first, "an older save's draw (no staff) is the same draw");
        Redraw(sim, 12345);
        Assert.True(Roster(sim) != first, "another game's seed, others");
    }

    // (Up to 2 personality traits and up to 1 flaw at the start, never two that exclude each other; earned and assigned none.)
    public static void TraitLimitsAtTheStart()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommanderBook book = sim.State.Definition.commanders;
        NavyDefinition usn = book.Navy("usn");
        var drawn = Enumerable.Range(0, 300).Select(_ => Commanders.Draw(sim.State, usn, CommanderBook.Captain, false, CommanderStatus.Candidate)).ToList();
        Assert.True(drawn.All(p => p.Personality.Count >= 1 && p.Personality.Count <= 2 && p.Flaws.Count <= 1 && p.Earned.Count == 0 && p.Assigned == null), "the limits");
        Assert.True(drawn.Any(p => p.Personality.Count == 2) && drawn.Any(p => p.Flaws.Count == 1) && drawn.Any(p => p.Flaws.Count == 0), "both kinds drawn, sometimes");
        Assert.True(drawn.All(p => p.Personality.All(t => book.Trait(t).kind == CommanderBook.Personality) && p.Flaws.All(t => book.Trait(t).kind == CommanderBook.Flaw)), "of their kinds");
        foreach (CommanderPerson p in drawn)
            foreach (string t in p.Traits)
                Assert.True(!book.Trait(t).excludes.Any(p.Has), $"{p.Name}: {t} with a trait it excludes");
        Assert.True(drawn.All(p => p.Xp == 0) && Commanders.Grade(0) == "Green", "Green");
    }

    // (Navy ranks everywhere: task force Captain; carrier group Commodore in 1985 / Rear Admiral (lower half) in 1972; base Captain;
    // sector Rear Admiral; fleet Vice Admiral; Soviet and PLA equivalents)
    public static void RanksByPostNavyAndEra()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommanderBook book = sim.State.Definition.commanders;
        Assert.True(Commanders.RankKeyOf(sim.State, new CommandNode { Level = CommandLevel.Fleet }) == CommanderBook.ViceAdmiral
                    && Commanders.RankKeyOf(sim.State, new CommandNode { Level = CommandLevel.Sector }) == CommanderBook.RearAdmiral
                    && Commanders.RankKeyOf(sim.State, new CommandNode { Level = CommandLevel.Base }) == CommanderBook.Captain, "by post");
        Assert.True(Commanders.RankKeyOf(sim.State, NodeOf(sim, "DESRON 15")) == CommanderBook.Captain, "a task force: Captain");
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        Assert.True(Commanders.CarrierGroup(sim.State, carrier) && Commanders.RankKeyOf(sim.State, NodeOf(sim, "CVBG Kitty Hawk")) == CommanderBook.Flag1, "a carrier group: the one-star");
        NavyDefinition usn = book.Navy("usn");
        Assert.True(usn.Rank(CommanderBook.Flag1, 1985) == "Commodore" && usn.Rank(CommanderBook.Flag1, 1972) == "Rear Admiral (lower half)", "the US one-star by era");
        Assert.True(book.Navy("rn").Rank(CommanderBook.Flag1, 1972) == "Commodore", "the RN's Commodore, a post title");
        Assert.True(book.Navy("soviet").Rank(CommanderBook.RearAdmiral, 1985) == "Vitse-admiral" && book.Navy("soviet").Rank(CommanderBook.Captain, 1985) == "Kapitan 1-go ranga",
            "Soviet equivalents (section 5's table)");
        CommanderPerson cvbg = PersonOf(sim, NodeOf(sim, "CVBG Kitty Hawk"));
        Assert.True(Commanders.Title(sim.State, cvbg).StartsWith("Cdre "), $"titled: {Commanders.Title(sim.State, cvbg)}");
        // (PLA Navy ranks as from 1988; names family name first.)
        NavyDefinition plan = book.Navy("plan");
        Assert.True(plan.Rank(CommanderBook.Captain, 1985) == "Senior Captain" && plan.Rank(CommanderBook.ViceAdmiral, 1985) == "Admiral" && plan.familyFirst, "the PLA Navy's");
        CommanderPerson zhang = Commanders.Draw(sim.State, plan, CommanderBook.Captain, false, CommanderStatus.Candidate);
        Assert.True(zhang.Name == $"{zhang.Last} {zhang.First}", "family name first");
    }

    // ((F4a) No famous real person drawn: a navy's "avoid" pairs never come up, whatever the draw.)
    public static void FamousNamesNeverDrawn()
    {
        CampaignSim sim = TestWorld.NewSim();
        foreach (NavyDefinition navy in sim.State.Definition.commanders.navies.Where(n => n.avoid.Count > 0))
        {
            var drawn = Enumerable.Range(0, 400).Select(_ => Commanders.Draw(sim.State, navy, CommanderBook.Captain, false, CommanderStatus.Candidate)).ToList();
            Assert.True(!drawn.Any(p => navy.avoid.Contains(p.First + " " + p.Last)), $"{navy.id}: none of its avoided names");
        }
        Assert.True(sim.State.Definition.commanders.Navy("jmsdf").avoid.Contains("Shigeru Yoshida") && sim.State.Definition.commanders.Navy("plan").avoid.Contains("Yongkang Zhou"), "listed");
    }

    // (Each fleet's navy set explicitly in campaign.json; sectors follow their fleet unless set) Every fleet of both sides in
    // our campaigns names its navy; a sector takes its fleet's, unless its own is set.
    public static void FleetNaviesExplicit()
    {
        var expected = new Dictionary<string, string>
        {
            ["strikfltlant"] = "usn", ["baltap"] = "rdn", ["eastlant"] = "rn", ["6th_fleet"] = "usn", ["westlant"] = "usn", ["7th_fleet_north"] = "usn",
            ["7th_fleet_south"] = "usn", ["3rd_fleet"] = "usn", ["australian_fleet"] = "ran", ["pacific_fleet"] = "soviet", ["17th_opsqn"] = "soviet",
            ["pla_north_sea"] = "plan", ["pla_east_sea"] = "plan", ["pla_south_sea"] = "plan", ["northern_fleet"] = "soviet", ["baltic_fleet"] = "soviet",
            ["black_sea_fleet"] = "soviet",
        };
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
            foreach (FleetDefinition fleet in CampaignDefinition.Load(TestPaths.Campaign(id)).fleets)
                Assert.True(expected.TryGetValue(fleet.id, out string navy) && fleet.navy == navy, $"{id} {fleet.id}: {fleet.navy}");
        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = Tree(sim);
        CampaignDefinition atlantic = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        FleetDefinition baltap = atlantic.fleets.First(f => f.id == "baltap");
        sim.State.Definition.fleets.Add(baltap);
        try
        {
            var fleetNode = new CommandNode { Level = CommandLevel.Fleet, FleetId = "baltap" };
            var sectorNode = new CommandNode { Level = CommandLevel.Sector, FleetId = "baltap", SectorId = baltap.regions[0] };
            Assert.True(Commanders.NavyFor(sim.State, fleetNode).id == "rdn" && Commanders.NavyFor(sim.State, sectorNode).id == "rdn", "a fleet's and its sector's");
            baltap.sectorNavies[baltap.regions[0]] = "bundesmarine";
            Assert.True(Commanders.NavyFor(sim.State, sectorNode).id == "bundesmarine", "a sector's own when set");
        }
        finally
        {
            baltap.sectorNavies.Clear();
            sim.State.Definition.fleets.Remove(baltap);
        }
    }

    // (+1 per battle won ..., Seasoned at 5, Veteran at 12; sector and fleet commanders share their units' results at half rate)
    public static void ExperienceGradesAndShare()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandTree tree = Tree(sim);
        CommandNode sector = tree.AddCommand(CommandLevel.Sector, tree.Root.Id, "Test sector");
        CommandNode desron = NodeOf(sim, "DESRON 15");
        tree.Move(desron, sector);
        tree.Sync(sim.State);
        CommanderPerson captain = PersonOf(sim, desron), admiral = PersonOf(sim, sector);
        Assert.True(admiral != null && admiral.Xp == 0, "the sector's commander drawn, Green (everyone starts Green)");
        captain.Personality.Clear();
        captain.Flaws.Clear();
        admiral.Personality.Clear();
        admiral.Flaws.Clear();
        captain.Xp = 0;
        double before = admiral.Xp;
        Commanders.Gain(sim.State, desron, 4);
        Assert.True(captain.Xp == 4 && Commanders.Grade(captain.Xp) == "Green" && Math.Abs(admiral.Xp - before - 2) < 1e-9, "the unit's points, the sector half");
        Commanders.Gain(sim.State, desron, 1);
        Assert.True(Commanders.Grade(captain.Xp) == "Seasoned" && sim.State.Messages.Any(m => m.Text.Contains("is Seasoned now")), "Seasoned at 5, told");
        Commanders.Gain(sim.State, desron, 7);
        Assert.True(Commanders.Grade(captain.Xp) == "Veteran" && captain.AssignPending && sim.State.Messages.Any(m => m.Text.Contains("is a Veteran now")), "Veteran at 12, the trait to pick");
        captain.Personality.Add("career_officer");
        double xp = captain.Xp;
        Commanders.Gain(sim.State, desron, 1);
        Assert.True(Math.Abs(captain.Xp - xp - 1.25) < 1e-9, "a career officer's 25 % more");
        Commanders.Gain(sim.State, desron, -100);
        Assert.True(captain.Xp == 0, "never under 0");
    }

    // (Earned: 2 at most; the thresholds in traits.json.)
    public static void EarnedTraitsByThreshold()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommanderPerson p = PersonOf(sim, NodeOf(sim, "DESRON 15"));
        p.Deeds.SubsSunk = 1;
        Commanders.CheckEarned(sim.State, p);
        Assert.True(p.Earned.Count == 0, "1 submarine: not yet");
        p.Deeds.SubsSunk = 2;
        Commanders.CheckEarned(sim.State, p);
        Assert.True(p.Earned.SequenceEqual(new[] { "hunter_killer" }), "2: Hunter-killer");
        p.Deeds.FirstDetections = 10;
        p.Deeds.ShotDown = 20;
        p.Deeds.ColdBattles = 3;
        Commanders.CheckEarned(sim.State, p);
        Assert.True(p.Earned.Count == Commanders.MaxEarned && p.Earned.Contains("spotter"), "two at most, in the list's order");
    }

    // (The assigned trait is picked at Veteran, once; only to a commander below the player; it can't be changed)
    public static void AssignedTraitAtVeteranOnce()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandNode node = NodeOf(sim, "DESRON 15");
        CommanderPerson p = PersonOf(sim, node);
        p.Personality.RemoveAll(t => t == "career_officer");
        p.Flaws.RemoveAll(t => t == "old_guard");
        Assert.True(Commanders.AssignTrait(sim.State, p, "concealment_expert") != null, "not before Veteran");
        Commanders.Add(sim.State, p, Commanders.VeteranAt);
        Assert.True(p.AssignPending, "a Veteran under the player: to pick");
        Assert.True(Commanders.AssignTrait(sim.State, p, "lone_wolf") != null, "not one its earned traits haven't opened");
        Assert.True(Commanders.AssignTrait(sim.State, p, "concealment_expert") == null && p.Assigned == "concealment_expert" && !p.AssignPending, "assigned");
        Assert.True(Commanders.AssignTrait(sim.State, p, "flight_deck_manager") != null && p.Assigned == "concealment_expert", "never changed");
        CommanderPerson other = PersonOf(sim, NodeOf(sim, "Escort Flotilla 2"));
        Commanders.Add(sim.State, other, Commanders.VeteranAt);
        Commanders.Relieve(sim.State, NodeOf(sim, "Escort Flotilla 2"));
        Assert.True(other.Status == CommanderStatus.Reserve && Commanders.AssignTrait(sim.State, other, "concealment_expert") != null, "not one in the reserve (no post under the player)");
    }

    // (Relieved commanders go to a reserve pool; three seeded candidates (Green or Seasoned, traits shown), the first takes over if
    // the player doesn't pick within the hour; candidates can come from the pool)
    public static void ReliefReserveAndReplacement()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandTree tree = Tree(sim);
        CommandNode node = NodeOf(sim, "DESRON 15");
        CommanderPerson first = PersonOf(sim, node);
        int told = sim.State.Feed.Count;
        Assert.True(Commanders.Relieve(sim.State, node) == null, "relieved");
        Assert.True(first.Status == CommanderStatus.Reserve && node.PersonId == 0 && PersonOf(sim, node) == null, "to the reserve, the post vacant");
        Replacement open = tree.Staff.ReplacementFor(node.Id);
        Assert.True(open != null && open.Candidates.Count == Commanders.CandidateCount && !open.Candidates.Contains(first.Id), "three candidates, not the one relieved");
        Assert.True(open.Candidates.Select(tree.Staff.Person).All(c => c.Xp == 0 || c.Xp >= Commanders.SeasonedAt && c.Xp < Commanders.VeteranAt), "Green or Seasoned");
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text.Contains("needs a new commander") && m.Stop == FastForwardStop.CommanderNeedsOrders), "a notice with the choice, a stop");
        Assert.True(Commanders.Relieve(sim.State, node) != null, "nothing to relieve meanwhile");
        int pick = open.Candidates[1];
        var others = open.Candidates.Where(c => c != pick).ToList();
        Assert.True(Commanders.Pick(sim.State, node, pick) == null && PersonOf(sim, node)?.Id == pick, "picked");
        Assert.True(others.All(c => tree.Staff.Person(c) == null || tree.Staff.Person(c).Status == CommanderStatus.Reserve), "the drawn others gone");

        // Relieved again: the first, in the reserve and of the navy, offered first; no pick within the hour, they take over.
        CommanderPerson second = PersonOf(sim, node);
        Commanders.Relieve(sim.State, node);
        open = tree.Staff.ReplacementFor(node.Id);
        Assert.True(open.Candidates[0] == first.Id && !open.Candidates.Contains(second.Id), "one from the reserve");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        tree.Sync(sim.State);
        Assert.True(PersonOf(sim, node) == null, "within the hour: still open");
        sim.State.Now = sim.State.Now.AddMinutes(31);
        tree.Sync(sim.State);
        Assert.True(PersonOf(sim, node) == first && tree.Staff.ReplacementFor(node.Id) == null, "past the hour: the first takes over");
    }

    // A battle of ours, `lost` (tags) destroyed: our task forces' units, their flagship among them when asked.
    private static BattlePlan Battle(CampaignSim sim, TaskForce group, out List<string> tags)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9001, Point = group.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now } };
        tags = new List<string>();
        int i = 0;
        foreach (Hull hull in group.Ships)
        {
            string tag = $"b{i++}";
            tags.Add(tag);
            plan.Units.Add(new BattleUnit { Tag = tag, SideId = "blue", TaskForce = group, Hull = hull, UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship });
        }
        return plan;
    }

    // (Commanders can be lost with their flagship (a notice; the task force carries on under its sector until the replacement); the
    // flagship is the group's largest/command ship) Another ship sunk: the commander stays; the flagship: lost, the post's choice opened.
    public static void LostWithTheFlagship()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        CommandNode node = NodeOf(sim, "CVBG Kitty Hawk");
        Hull flagship = Commanders.Flagship(sim.Catalog, group);
        Assert.True(node.FlagshipHullId == flagship.Id && group.Ships.All(s => (sim.Catalog.Ship(s.UnitIni)?.DisplacementT ?? 0) <= (sim.Catalog.Ship(flagship.UnitIni)?.DisplacementT ?? 0)),
            "the flagship: the largest");
        CommanderPerson admiral = PersonOf(sim, node);
        BattlePlan plan = Battle(sim, group, out List<string> tags);
        string escort = plan.Units.First(u => u.Hull.Id != flagship.Id).Tag;
        Commanders.AfterBattle(sim.State, sim.Catalog, plan, new List<string> { escort });
        Assert.True(PersonOf(sim, node) == admiral && admiral.ShipsLost == 1, "an escort lost: still in command");
        string flag = plan.Units.First(u => u.Hull.Id == flagship.Id).Tag;
        Commanders.AfterBattle(sim.State, sim.Catalog, plan, new List<string> { flag });
        Assert.True(admiral.Status == CommanderStatus.Lost && PersonOf(sim, node) == null && Tree(sim).Staff.ReplacementFor(node.Id) != null, "lost with her, the choice open");
        Assert.True(sim.State.Feed.Any(m => m.Level == MessageLevel.Alert && m.Text.Contains("was lost with " + flagship.Name)), "an alert");
        Assert.True(admiral.CapitalsLost >= 1 && sim.State.Feed.Any(m => m.Text.StartsWith("Consider relieving")) || !Commanders.Capital(sim.Catalog, flagship),
            "a capital ship lost: relief suggested (before the loss)");
    }

    // (Merge: the receiving group's commander stays, the other goes to the reserve; split: the new group's commander comes from the
    // reserve, else a new one is drawn)
    public static void MergeAndSplit()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandTree tree = Tree(sim);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        TaskForce kittyHawk = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        CommanderPerson captain = PersonOf(sim, tree.NodeOf(desron.Id)), admiral = PersonOf(sim, tree.NodeOf(kittyHawk.Id));
        // (Merged: its ships into the carrier group, the group gone.)
        kittyHawk.Ships.AddRange(desron.Ships);
        desron.Ships.Clear();
        sim.State.TaskForces.Remove(desron);
        tree.Sync(sim.State);
        Assert.True(PersonOf(sim, tree.NodeOf(kittyHawk.Id)) == admiral && captain.Status == CommanderStatus.Reserve, "the receiver's stays, the other to the reserve");
        Assert.True(tree.Staff.Events.Any(e => e.Text.Contains("reserve pool")), "recorded");
        // (Split at sea: the new group's from the reserve, of its navy.)
        sim.Orders.Sortie(kittyHawk);
        kittyHawk.Position = OpenSea;
        kittyHawk.LeavingPortUntil = default;
        var (split, refused) = sim.Orders.SplitAtSea(kittyHawk, new[] { kittyHawk.Ships.Count - 1 }, "TG 1");
        Assert.True(split != null, refused);
        tree.Sync(sim.State);
        CommanderPerson taken = PersonOf(sim, tree.NodeOf(split.Id));
        Assert.True(taken == captain || captain.Navy != Commanders.NavyFor(sim.State, tree.NodeOf(split.Id)).id, "the reserve's, of its navy");
        int people = tree.Staff.People.Count;
        var (again, _) = sim.Orders.SplitAtSea(kittyHawk, new[] { kittyHawk.Ships.Count - 1 }, "TG 2");
        tree.Sync(sim.State);
        Assert.True(PersonOf(sim, tree.NodeOf(again.Id)) != null && tree.Staff.People.Count == people + 1, "none left in the reserve: drawn");
    }

    // (Decisions only) The traits' effects on decisions: the stance, the odds, port, priorities; and a task force commander's chase.
    public static void TraitsChangeDecisions()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandNode node = NodeOf(sim, "DESRON 15");
        CommanderPerson p = PersonOf(sim, node);
        p.Personality.Clear();
        p.Flaws.Clear();
        node.Steering.Stance = Stance.Hold;
        Assert.True(CommanderTraits.StanceOf(sim.State, node) == Stance.Hold && CommanderTraits.OddsOf(sim.State, node) == CommandRules.HoldOdds, "none: as set");
        p.Personality.Add("aggressive");
        Assert.True(CommanderTraits.StanceOf(sim.State, node) == Stance.Attack && Math.Abs(CommanderTraits.OddsOf(sim.State, node) - (CommandRules.AttackOdds - 0.1)) < 1e-9,
            "aggressive: Hold fought as Attack, 0.1 worse odds");
        p.Personality.Clear();
        p.Personality.Add("cautious");
        Assert.True(CommanderTraits.StanceOf(sim.State, node) == Stance.Defend && CommanderTraits.PortLevels(sim.State, node).Damage == CommanderTraits.CautiousDamage, "cautious");
        p.Personality.Clear();
        p.Personality.Add("logistician");
        Assert.True(CommanderTraits.PortLevels(sim.State, node).Fuel == 0.5 && CommanderTraits.PortLevels(sim.State, node).Weapons == 0.5, "logistician: half fuel or weapons");
        p.Personality.Clear();
        p.Personality.Add("convoy_man");
        var ranked = new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Submarines, CommandPriority.Lanes, CommandPriority.Bases };
        Assert.True(CommanderTraits.Ranked(sim.State, node, ranked)[1] == CommandPriority.Lanes, "convoy man: lanes a place higher");
        p.Personality.Clear();
        p.Flaws.Add("craven");
        Assert.True(!CommanderTraits.HoldsOn(sim.State, node, 0.9, 1) && CommanderTraits.Accepts(sim.State, node, 0.9, 1), "craven: takes on at 0.9 but breaks off there");
        p.Flaws.Clear();
        p.Assigned = "mine_craft";
        Assert.True(!CommanderTraits.Has(sim.State, node, "mine_craft"), "a pending trait: no effect");
        p.Assigned = null;

        // A task force commander on Hold doesn't go for an enemy 200 nm off (Hold's reach 100); an aggressive one does (fought as Attack, 300).
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        Assert.True(sim.Missions.Patrol(desron, OpenSea) == null, "patrol ordered");
        CommandTree tree = Tree(sim);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 200);
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        while (!CommandRules.Accepts(Stance.Attack, sim.AI.Commander.Strength(desron) * 0.9, sim.AI.Commander.Strength(frunze)) && frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        node.Steering.Limit = null;
        node.Steering.Stance = Stance.Hold;
        // (A free hand round the enemy too, so its border is no reason.)
        node.Work = null;
        node.FreeHand = true;
        node.HandedOverAt = desron.Position;
        sim.AI.CommandNow();
        Assert.True(!(tree.Memory?.TaskOf(desron.Id) is CommandChaseTask), "Hold: 200 nm is out of reach");
        p.Personality.Add("aggressive");
        // (And Political: its chase a notice that stops the fast-forward.)
        p.Flaws.Add("political");
        sim.AI.CommandNow();
        Assert.True(tree.Memory?.TaskOf(desron.Id) is CommandChaseTask chase && chase.TargetId == frunze.Id, "aggressive: chased");
        SideMessage told = sim.State.Feed.LastOrDefault(m => m.Text.StartsWith($"DESRON 15 ({Commanders.Title(sim.State, p)}): intercepting"));
        Assert.True(told != null, "told by name");
        Assert.True(told.Level == MessageLevel.Notice && told.Stop == FastForwardStop.CommanderNeedsOrders, "political: a stop");
    }

    // ((F4a: one decision test per trait group) The rules each trait changes, one by one.)
    public static void EachTraitsDecision()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandNode node = NodeOf(sim, "DESRON 15");
        CommanderPerson p = PersonOf(sim, node);
        GeoPoint at = new GeoPoint(39.5, 134.5);
        KnownEnemy Enemy(bool identified, double hoursAgo) =>
            new KnownEnemy { MoverId = 4242, Kind = ContactKind.Surface, Position = at, Identified = identified, Seen = sim.State.Now.AddHours(-hoursAgo) };
        void Only(string trait)
        {
            p.Personality.Clear();
            p.Flaws.Clear();
            p.Earned.Clear();
            p.Assigned = null;
            node.KnownSince.Clear();
            if (trait != null)
                p.Personality.Add(trait);
        }

        Only(null);
        Assert.True(CommanderTraits.MayChase(sim.State, node, Enemy(false, 2)), "none: anything chased");
        Only("hesitant");
        Assert.True(!CommanderTraits.MayChase(sim.State, node, Enemy(true, 0)), "hesitant: not when first known");
        sim.State.Now = sim.State.Now.AddHours(1.1);
        Assert.True(CommanderTraits.MayChase(sim.State, node, Enemy(true, 0)), "hesitant: an hour on, yes");
        Only("methodical");
        Assert.True(!CommanderTraits.MayChase(sim.State, node, Enemy(true, 2)) && CommanderTraits.MayChase(sim.State, node, Enemy(true, 0.5)), "methodical: a fix within the hour");
        Only("cool_head");
        Assert.True(!CommanderTraits.MayChase(sim.State, node, Enemy(false, 0)) && CommanderTraits.MayChase(sim.State, node, Enemy(true, 0)), "cool head: identified only");

        Only("weather_wise");
        Assert.True(CommanderTraits.Grounded(sim.State, node, (g, t) => new WeatherSample { SeaState = 7 }, at)
                    && !CommanderTraits.Grounded(sim.State, node, (g, t) => new WeatherSample { SeaState = 4 }, at), "weather-wise: grounded at sea state 6+");
        Only(null);
        Assert.True(!CommanderTraits.Grounded(sim.State, node, (g, t) => new WeatherSample { SeaState = 9 }, at), "none: flies in a storm");

        Only(null);
        Assert.True(CommanderTraits.InterceptExtraNm(sim.State, node) == 0 && CommanderTraits.RaidSize(sim.State, node, 4) == 4 && CommanderTraits.LookHours(sim.State, node, 12) == 12,
            "none: as the rules");
        p.Assigned = "fighter_director";
        Assert.True(CommanderTraits.InterceptExtraNm(sim.State, node) == 50, "fighter director: 50 nm farther");
        p.Assigned = "search_pattern_expert";
        Assert.True(CommanderTraits.LookHours(sim.State, node, 12) == 8, "search pattern expert: every 8 h");
        p.Assigned = "flight_deck_manager";
        Assert.True(CommanderTraits.CapPairs(sim.State, node, 1, 12) == 2 && CommanderTraits.CapPairs(sim.State, node, 1, 4) == 1, "flight deck manager: a pair more when fighters allow");
        Only("aviation_enthusiast");
        Assert.True(CommanderTraits.RaidSize(sim.State, node, 4) == 6, "aviation enthusiast: half as large again");
        Only("missile_adherent");
        Assert.True(CommanderTraits.CapPairs(sim.State, node, 2, 12) == 1 && CommanderTraits.ReachNm(sim.State, node) == CommandRules.HoldReachNm + 50, "missile adherent");

        Only("night_fighter");
        var noon = new DateTime(1985, 6, 1, 3, 0, 0, DateTimeKind.Utc);   // 12:00 local at 135 E
        var midnight = new DateTime(1985, 6, 1, 15, 0, 0, DateTimeKind.Utc);
        sim.State.Now = noon;
        Assert.True(CommanderTraits.TargetWeight(sim.State, sim.Catalog, node, Enemy(true, 0), CommandPriority.Surface) == 1, "night fighter: by day as any");
        sim.State.Now = midnight;
        Assert.True(CommanderTraits.TargetWeight(sim.State, sim.Catalog, node, Enemy(true, 0), CommandPriority.Surface) == CommanderTraits.NightWeight, "night fighter: at night more");
        Only("glory_seeker");
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        KnownEnemy capital = Enemy(true, 0);
        capital.MoverId = carrier.Id;
        Assert.True(CommanderTraits.TargetWeight(sim.State, sim.Catalog, node, capital, CommandPriority.Surface) == CommanderTraits.GloryWeight
                    && CommanderTraits.TargetWeight(sim.State, sim.Catalog, node, Enemy(true, 0), CommandPriority.Surface) == 1, "glory-seeker: a capital ship twice");
        Only(null);
        p.Assigned = "torpedo_expert";
        Assert.True(CommanderTraits.TargetWeight(sim.State, sim.Catalog, node, Enemy(true, 0), CommandPriority.Submarines) == CommanderTraits.TorpedoWeight, "torpedo expert");
        Only("opportunist");
        Assert.True(CommanderTraits.Opportune(sim.State, node, 10, 5, 140) && !CommanderTraits.Opportune(sim.State, node, 10, 6, 140) && !CommanderTraits.Opportune(sim.State, node, 10, 5, 160),
            "opportunist: half its strength within 150 nm");
        Only(null);
        Assert.True(!CommanderTraits.Opportune(sim.State, node, 10, 1, 10), "none: never");
        p.Assigned = "silent_hunter";
        Assert.True(CommanderTraits.LaneReach(sim.State, node, true, 100) == 150 && CommanderTraits.LaneReach(sim.State, node, false, 100) == 100, "silent hunter: a submarine group's");
        p.Assigned = "lone_wolf";
        Assert.True(CommanderTraits.OddsOf(sim.State, node, alone: true) < CommanderTraits.OddsOf(sim.State, node, alone: false), "lone wolf: alone, worse odds taken");
        Only(null);
        p.Flaws.Add("reckless");
        Assert.True(Math.Abs(CommanderTraits.OddsOf(sim.State, node) - (CommandRules.HoldOdds - 0.2)) < 1e-9, "reckless");
        Only(null);
        p.Flaws.Add("poor_planner");
        Assert.True(CommanderTraits.PortLevels(sim.State, node).Fuel == CommanderTraits.PoorPlannerFuel, "poor planner");
        Only(null);
        p.Personality.Add("naval_lineage");
        Assert.True(CommanderTraits.HoldsOn(sim.State, node, 0.65, 1), "naval lineage: holds on below its odds");
        Only(null);
        p.Flaws.Add("old_guard");
        Assert.True(CommanderTraits.PursuitNm(sim.State, node) == 0, "old guard: no pursuit past its border");
    }

    // ((traits.json "concealment_expert") On a free hand, a stronger enemy surface group within 100 nm: the range opened.
    public static void ConcealmentExpertKeepsOutOfSight()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        CommandTree tree = Tree(sim);
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 60);
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        Assert.True(sim.AI.Commander.Strength(frunze) > sim.AI.Commander.Strength(desron), "the enemy the stronger");
        PersonOf(sim, node).Assigned = "concealment_expert";
        sim.AI.CommandNow();
        Assert.True(tree.Memory?.TaskOf(desron.Id) is CommandMoveTask move && move.Why == "keeping out of sight", $"kept out of sight ({tree.Memory?.TaskOf(desron.Id)?.Describe(sim.State)})");
    }

    // ((traits.json "media_personality") A battle won by its group with a capital ship in it: +1 war will at home; none for another commander.
    public static void MediaPersonalityPress()
    {
        CampaignDefinition campaign = TestWorld.Campaign;
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog, new StartOptions { NewRules = true }), TestWorld.Nav, catalog);
        WarWill.TestSet(sim.State, "blue", 50);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        CommanderPerson p = PersonOf(sim, Tree(sim).NodeOf(group.Id));
        double Won()
        {
            BattlePlan plan = Battle(sim, group, out _);
            var report = new BattleReport { EngagementId = plan.Engagement.Id, PlayerSideId = "blue", Where = "off Yokosuka" };
            report.Sides["blue"] = new SideResult { SideId = "blue", Victory = true };
            report.Sides["red"] = new SideResult { SideId = "red" };
            sim.State.Reports.Add(report);
            double before = WarWill.Of(sim.State, "blue");
            Commanders.AfterBattle(sim.State, catalog, plan, new List<string>());
            return WarWill.Of(sim.State, "blue") - before;
        }
        Assert.True(Won() == 0, "another commander: no press");
        p.Personality.Add("media_personality");
        Assert.True(Math.Abs(Won() - 1) < 1e-9, "a media personality: +1");
    }

    // ((F4a) A group sunk whole (taken off before the battle's listeners run): its commander lost with it, no post to fill
    // nor a stop; and a reserve commander never booked for two posts at once.)
    public static void GroupSunkWholeAndReserveBookedOnce()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = Tree(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        CommandNode node = tree.NodeOf(group.Id);
        CommanderPerson p = PersonOf(sim, node);
        BattlePlan plan = Battle(sim, group, out List<string> tags);
        sim.State.TaskForces.Remove(group);
        int told = sim.State.Feed.Count;
        Commanders.AfterBattle(sim.State, sim.Catalog, plan, tags);
        Assert.True(p.Status == CommanderStatus.Lost && tree.Staff.ReplacementFor(node.Id) == null, "lost with it, no post to fill");
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text == $"{Commanders.Title(sim.State, p)} was lost with DESRON 15.")
                    && !sim.State.Feed.Skip(told).Any(m => m.Text.Contains("carries on") || m.Stop == FastForwardStop.CommanderNeedsOrders), "told once, no stop");
        tree.Sync(sim.State);

        // One in the reserve (relieved from Escort Flotilla 2, a candidate picked there), offered for Escort Flotilla 3's post: not given to a
        // new group, nor offered again, nor picked once at a post.
        CommandNode two = NodeOf(sim, "Escort Flotilla 2"), three = NodeOf(sim, "Escort Flotilla 3");
        CommanderPerson reserve = PersonOf(sim, two);
        Commanders.Relieve(sim.State, two);
        Commanders.Pick(sim.State, two, tree.Staff.ReplacementFor(two.Id).Candidates[0]);
        Commanders.Relieve(sim.State, three);
        Replacement open = tree.Staff.ReplacementFor(three.Id);
        Assert.True(reserve.Status == CommanderStatus.Reserve && open.Candidates.Contains(reserve.Id) || reserve.Navy != Commanders.NavyFor(sim.State, three).id, "offered for Flotilla 3");
        if (open.Candidates.Contains(reserve.Id))
        {
            CommandNode four = tree.Nodes.FirstOrDefault(n => n != two && n != three && PersonOf(sim, n) != null && Commanders.NavyFor(sim.State, n).id == reserve.Navy);
            if (four != null)
            {
                Commanders.Relieve(sim.State, four);
                Assert.True(!tree.Staff.ReplacementFor(four.Id).Candidates.Contains(reserve.Id), "not offered for a second post");
            }
            reserve.Status = CommanderStatus.Active;
            Assert.True(Commanders.Pick(sim.State, three, reserve.Id) != null, "one at a post can't be picked");
            reserve.Status = CommanderStatus.Reserve;
        }
    }

    // ((F4a) A vacant post's lines name no one: "DESRON 15 (commander): ...", never "DESRON 15 (DESRON 15)".)
    public static void VacantPostLines()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandNode node = NodeOf(sim, "DESRON 15");
        Commanders.Relieve(sim.State, node);
        Assert.True(Commanders.TitleOr(sim.State, node) == "commander" && Commanders.Who(sim.State, node) == "DESRON 15", "vacant");
        Commanders.Pick(sim.State, node, Tree(sim).Staff.ReplacementFor(node.Id).Candidates[0]);
        Assert.True(Commanders.TitleOr(sim.State, node) == Commanders.Title(sim.State, PersonOf(sim, node)), "filled");
    }

    // ((F4a) Past the hour, a first candidate no longer free: the next one takes over (told); none free, the
    // player told and the post filled. And a group sunk whole: its commander's alert placed where the group was last.)
    public static void NextCandidateAndLastPlace()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = Tree(sim);
        CommandNode node = NodeOf(sim, "DESRON 15");
        Commanders.Relieve(sim.State, node);
        Replacement open = tree.Staff.ReplacementFor(node.Id);
        CommanderPerson first = tree.Staff.Person(open.Candidates[0]), second = tree.Staff.Person(open.Candidates[1]);
        first.Status = CommanderStatus.Lost;
        sim.State.Now = sim.State.Now.AddMinutes(61);
        tree.Sync(sim.State);
        Assert.True(PersonOf(sim, node) == second && sim.State.Feed.Any(m => m.Text.StartsWith($"{Commanders.Title(sim.State, second)} takes command of DESRON 15")), "the next one, told");

        CommandNode other = NodeOf(sim, "Escort Flotilla 2");
        Commanders.Relieve(sim.State, other);
        foreach (int id in tree.Staff.ReplacementFor(other.Id).Candidates)
            tree.Staff.Person(id).Status = CommanderStatus.Lost;
        sim.State.Now = sim.State.Now.AddMinutes(61);
        tree.Sync(sim.State);
        Assert.True(PersonOf(sim, other) != null && sim.State.Feed.Any(m => m.Text.StartsWith("None of the candidates for Escort Flotilla 2")), "none free: told, filled");

        TaskForce group = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        CommanderPerson p = PersonOf(sim, tree.NodeOf(group.Id));
        BattlePlan plan = Battle(sim, group, out List<string> tags);
        sim.State.TaskForces.Remove(group);
        Commanders.AfterBattle(sim.State, sim.Catalog, plan, tags);
        SideMessage alert = sim.State.Feed.Last(m => m.Text == $"{Commanders.Title(sim.State, p)} was lost with Escort Flotilla 3.");
        Assert.True(alert.Where is GeoPoint at && GeoPoint.DistanceNm(at, group.Position) < 0.01, "placed where it was last");
    }

    // ((F4b) Relieve on a second click within TwoClick.ConfirmSeconds; a fleet's or sector's vacancy picked under Posts to
    // fill (no commander block of its own).)
    public static void RelieveConfirmedAndFleetVacancies()
    {
        var click = new TwoClick();
        DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(!click.Click(t0) && click.Armed(t0.AddSeconds(1)), "the first click arms");
        Assert.True(click.Click(t0.AddSeconds(2)) && !click.Armed(t0.AddSeconds(2)), "the second acts");
        Assert.True(!click.Click(t0.AddSeconds(10)) && !click.Click(t0.AddSeconds(10 + TwoClick.ConfirmSeconds + 1)), "too late: armed again, not acted");

        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = Tree(sim);
        CommandNode sector = tree.AddCommand(CommandLevel.Sector, tree.Root.Id, "Test sector");
        tree.Sync(sim.State);
        int told = sim.State.Feed.Count;
        Commanders.Relieve(sim.State, sector);
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text.Contains("pick one of three under Posts to fill in the Admiralty's Commanders tab")), "a sector's: under Posts to fill");
        Commanders.Relieve(sim.State, NodeOf(sim, "DESRON 15"));
        Assert.True(sim.State.Feed.Last(m => m.Text.Contains("needs a new commander")).Text.Contains("in its commander block"), "a task force's: its block");
    }

    // (Rework F4b) The commander block as the panels show it (Core/Sim/CommanderView): the badge (initials, the navy's colour, the rank's short
    // form) or the portrait, rank, name, traits with their effects, grade and experience, record, Relieve; a vacant post's candidates and
    // countdown; a Veteran's assigned trait to pick; the roster with the reserve pool.
    public static void TheCommanderCard()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandTree tree = Tree(sim);
        CommandNode node = NodeOf(sim, "DESRON 15");
        CommanderPerson p = PersonOf(sim, node);
        CommanderView.Card card = CommanderView.CardOf(sim.State, node);
        Assert.True(!card.Vacant && card.Title == Commanders.Title(sim.State, p) && card.Rank == "Captain" && card.RankShort == "Capt." && card.Colour == "#1C3F7A"
                    && card.PortraitFile?.Contains("usn_") == true, "navy colour, rank, a US Navy face (M1f: no initials on the pictures)");
        Assert.True(card.Traits.Count == p.Traits.Count() && card.Traits.All(t => t.Tip.Contains(sim.State.Definition.commanders.Trait(t.Id).text)), "traits with their effects");
        Assert.True(card.Grade == "Green" && card.XpShare == 0 && card.XpText.Contains("5 to Seasoned") && card.CanRelieve && !card.AssignOpen, "grade, bar, Relieve");
        Commanders.Add(sim.State, p, 7);
        card = CommanderView.CardOf(sim.State, node);
        Assert.True(Math.Abs(card.XpShare - 2.0 / 7) < 1e-9 || p.Xp != 7, $"the bar towards Veteran ({card.XpText})");
        Commanders.Add(sim.State, p, 20);
        card = CommanderView.CardOf(sim.State, node);
        Assert.True(card.Grade == "Veteran" && card.XpShare == 1 && card.AssignOpen && card.Assignable.Any(t => t.Id == "concealment_expert"), "a Veteran: the trait to pick");
        Commanders.AssignTrait(sim.State, p, "concealment_expert");
        Assert.True(!CommanderView.CardOf(sim.State, node).AssignOpen, "once");

        // A portrait when one fits.
        CommanderBook book = sim.State.Definition.commanders;
        List<PortraitEntry> manifest = book.portraits;
        book.portraits = new List<PortraitEntry> { new PortraitEntry { navy = "usn", rank = CommanderBook.Captain, file = "usn_capt.png" } };
        try
        {
            Assert.True(CommanderView.CardOf(sim.State, node).PortraitFile?.EndsWith(Path.Combine("portraits", "usn_capt.png")) == true, "the portrait's file");
        }
        finally
        {
            book.portraits = manifest;
        }

        // Vacant: its three candidates, the countdown.
        Commanders.Relieve(sim.State, node);
        card = CommanderView.CardOf(sim.State, node);
        Assert.True(card.Vacant && card.Candidates.Count == 3 && card.Countdown.Contains("takes over in 60 min") && !card.CanRelieve, "the choice and its countdown");
        Assert.True(card.Candidates.All(c => c.Grade == "Green" || c.Grade == "Seasoned"), "Green or Seasoned");
        Assert.True(CommanderView.Vacant(sim.State).Contains(node), "a post to fill");
        sim.State.Now = sim.State.Now.AddMinutes(20);
        Assert.True(CommanderView.CardOf(sim.State, node).Countdown.Contains("in 40 min"), "counting down");

        // The roster: at posts, then the reserve.
        List<CommanderView.RosterLine> roster = CommanderView.Roster(sim.State);
        Assert.True(roster.Any(l => l.PersonId == p.Id && l.Status.StartsWith("Reserve") && !l.CanRelieve), "the relieved in the reserve");
        Assert.True(roster.Where(l => l.NodeId != 0).All(l => l.CanRelieve && l.Record.Length > 0 && l.Grade != null), "those at posts");
        Assert.True(roster.FindIndex(l => l.NodeId == 0) > roster.FindLastIndex(l => l.NodeId != 0), "the reserve after");
        Assert.True(CommanderView.Record(new CommanderPerson { Battles = 3, Won = 2, Lost = 1, TonnageSunk = 12400, ShipsLost = 1 }) == "3 battles (2 won, 1 lost) · 12,400 t sunk · 1 ship lost", "the record");
        // ((Rework M1f-3) The initials are gone from the map (command flags); the name keeps the family name first.)
        Assert.True(new CommanderPerson { First = "Wei", Last = "Zhang", FamilyFirst = true }.Name == "Zhang Wei", "family name first");
    }

    // Saved and loaded: the commanders as they were (posts, reserve, the choice open), saved again the same; an older save (no staff) drawn at load.
    public static void SavedAndLoaded()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommandNode node = NodeOf(sim, "DESRON 15");
        CommanderPerson p = PersonOf(sim, node);
        p.Deeds.SubsSunk = 2;
        Commanders.CheckEarned(sim.State, p);
        Commanders.Relieve(sim.State, node);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F4", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.Command.Staff.People.Count == sim.State.Command.Staff.People.Count && loaded.Command.Staff.Person(p.Id) is CommanderPerson back
                    && back.Status == CommanderStatus.Reserve && back.Earned.Contains("hunter_killer") && back.Deeds.SubsSunk == 2, "the reserve's as it was");
        Assert.True(loaded.Command.Staff.ReplacementFor(node.Id)?.Candidates.Count == Commanders.CandidateCount, "the choice still open");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        // An older save: no staff, no node's commander. Loaded, every node named, as a new game of its seed draws them.
        CampaignSim fresh = TestWorld.NewSim(commanderTraits: true);
        string expected = Roster(fresh);
        fresh.State.Command.Staff = new CommanderStaff();
        foreach (CommandNode n in fresh.State.Command.Nodes)
            n.PersonId = 0;
        string old = CampaignSave.Write(fresh.State, header);
        CampaignState older = CampaignSave.Read(old, fresh.State.Definition, out _, out refused);
        Assert.True(older != null, refused);
        var again = new CampaignSim(older, TestWorld.Nav, new FixedCatalog());
        Assert.True(Roster(again) == expected, "an older save's commanders drawn at load, from its seed");
    }

    // The data files: every navy's ranks and names; the traits (no Lucky, no Popular), each kind there, every nation of our
    // campaigns' playable sides with a navy; the portraits' manifest read, a portrait picked when one fits.
    public static void DataFiles()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommanderBook book = sim.State.Definition.commanders;
        Assert.True(book.Trait("lucky") == null && book.Trait("popular") == null, "Lucky and Popular dropped");
        Assert.True(CommanderBook.Kinds.All(k => book.OfKind(k).Any()), "every kind");
        Assert.True(book.OfKind(CommanderBook.Earned).All(t => t.deed != null && new CommanderDeeds().Get(t.deed) == 0), "earned by known deeds");
        Assert.True(book.traits.Where(t => !t.InEffect).Select(t => t.id).OrderBy(t => t).SequenceEqual(new[] { "mine_craft" }), "only mining waits");
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            foreach (SideDefinition side in campaign.PlayableSides())
                Assert.True(side.nations.Any(n => book.NavyOfNation(n) != null), $"{id} {side.id}: a navy for its commanders");
            Assert.True(campaign.commanders == book, $"{id}: the mod's lists");
        }
        List<PortraitEntry> manifest = book.portraits;
        book.portraits = new List<PortraitEntry> { new PortraitEntry { navy = "usn", rank = CommanderBook.Captain, from = 1980, to = 1990, file = "usn_capt.png" } };
        try
        {
            Assert.True(book.Portrait("usn", CommanderBook.Captain, 1985, 7)?.file == "usn_capt.png" && book.Portrait("usn", CommanderBook.Captain, 1972, 7) == null
                        && book.Portrait("rn", CommanderBook.Captain, 1985, 7) == null, "by navy, rank and era");
        }
        finally
        {
            book.portraits = manifest;
        }
    }

    // (The only rule: the portrait the player chooses does not appear as a duplicate; the player cannot play all of
    // the countries) The set: every listed file there, each navy a known one, every navy of a playable side's with two at least, so that one
    // taken still leaves a face. The portrait the player chose goes to no one else, whatever their number; one of his own pictures changes
    // nothing; a navy's only portrait taken: no photo, and a rank left out of the list, so a promotion keeps the face.
    public static void ThePlayersPortraitIsHisAlone()
    {
        CampaignSim sim = TestWorld.NewSim(commanderTraits: true);
        CommanderBook book = sim.State.Definition.commanders;
        Assert.True(book.portraits.Count == 86, $"the set: {book.portraits.Count} listed");
        Assert.True(book.portraits.Select(p => p.file).Distinct().Count() == 86, "no file listed twice");
        Assert.True(book.navies.All(n => book.portraits.Any(p => p.navy == n.id)), "every navy has a face: NO PHOTO only where the player took a navy's last one");
        foreach (PortraitEntry entry in book.portraits)
        {
            Assert.True(File.Exists(book.PortraitFile(entry)), $"{entry.file}: the image is there");
            Assert.True(book.Navy(entry.navy) != null, $"{entry.file}: navy {entry.navy}");
            Assert.True(entry.rank == null, $"{entry.file}: no rank, a promotion keeps the face");
        }
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" })
            foreach (SideDefinition side in CampaignDefinition.Load(TestPaths.Campaign(id)).PlayableSides())
                foreach (string nation in side.nations)
                    if (book.NavyOfNation(nation) is NavyDefinition navy)
                        Assert.True(book.portraits.Count(p => p.navy == navy.id) >= 2, $"{id}: {navy.id} needs two for a player to take one");

        const int Year = 1985;
        string taken = book.portraits.First(p => p.navy == "usn").file;
        Assert.True(Enumerable.Range(0, 280).Any(n => book.Portrait("usn", null, Year, n)?.file == taken), "the portrait goes to someone while it is free");
        Assert.True(Enumerable.Range(0, 280).All(n => book.Portrait("usn", null, Year, n, taken)?.file is string file && file != taken), "taken: no one else's, and all still have a face");
        Assert.True(book.Portrait("rn", null, Year, 3, taken)?.navy == "rn", "another navy as it was");

        sim.State.Player = PlayerCommander.Make(sim.State.Definition, CampaignMode.TheatreCommander, "US", "A B", "surface", null, PlayerCommander.ModPrefix + taken);
        Assert.True(PlayerCommander.ModFile(sim.State.Player) == taken, "the file he chose");
        foreach (CommanderPerson person in sim.State.Command.Staff.People)
            Assert.True(CommanderView.PortraitOf(sim.State, person)?.EndsWith(taken, StringComparison.OrdinalIgnoreCase) != true, $"{person.Name}: not his portrait");
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, CampaignMode.TheatreCommander, "US", "A B", "surface", null, PlayerCommander.MinePrefix + "me.png");
        Assert.True(PlayerCommander.ModFile(sim.State.Player) == null && PlayerCommander.ModFile(null) == null, "his own picture: nothing to keep from the others");

        // (An older save carries the stickman's "Pose": read as if it were not there, its portrait kept.)
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, CampaignMode.TheatreCommander, "US", "A B", "surface", null, PlayerCommander.ModPrefix + taken);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Pose", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header), older = saved.Replace("\"RankFloor\"", "\"Pose\":\"binoculars\",\"RankFloor\"");
        Assert.True(older != saved, "the save has its player's fields");
        CampaignState read = CampaignSave.Read(older, sim.State.Definition, out _, out string refused);
        Assert.True(read?.Player?.Portrait == PlayerCommander.ModPrefix + taken, refused ?? "an older save's pose ignored");

        List<PortraitEntry> manifest = book.portraits;
        book.portraits = new List<PortraitEntry> { new PortraitEntry { navy = "usn", file = "only.png" } };
        try
        {
            Assert.True(book.Portrait("usn", null, Year, 1, "only.png") == null, "a navy's only portrait taken: no photo");
        }
        finally
        {
            book.portraits = manifest;
        }
    }
}
