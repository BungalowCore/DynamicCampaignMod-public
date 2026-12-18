using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework M1b, Career mode: rank is command) Promotion by award points and relief of
// command in Career (Sim/Promotions): the threshold brings HQ's offer of 1-3 posts at the next level (the one holding his flagship's group the
// default), the choice takes the post with his old task force inside it as his flagship group, a task group formed for it; relief by his
// flagship sunk or 40 % of his command's warship value lost in 72 h, one rank down to another post (a Captain another task force), his points
// set to the new rank's threshold; CampaignSim.FlagshipId follows the flagship; a task group of three can't split; a pending offer survives a
// save; Theatre Commander unchanged.
internal static class CareerPromotionTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The tests' world with Pacific 1985's fleets, sectors and ranks (as CareerTests), red's AI asleep; a Career campaign unless `career` is
    // false.
    private static CampaignSim World(bool career = true)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        if (career)
            sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static void Post(CampaignSim sim, CommandNode node)
    {
        string refused = Career.SetPlayerNode(sim.State, node);
        Assert.True(refused == null, refused);
    }

    private static void Tick(CampaignSim sim)
    {
        sim.State.Command.Sync(sim.State);
        Promotions.Tick(sim.State, sim.Catalog);
    }

    // DESRON 15 his task force, in the Sea of Japan with Escort Flotilla 2 and 3 (his flagship counted: one look).
    private static (TaskForce Desron, TaskForce Two, TaskForce Three) Captain(CampaignSim sim)
    {
        TaskForce desron = Group(sim, "DESRON 15"), two = Group(sim, "Escort Flotilla 2"), three = Group(sim, "Escort Flotilla 3");
        foreach (TaskForce g in new[] { desron, two, three })
            Assert.True(sim.State.Command.AssignToSector(sim.State, g.Id, "sea_of_japan") == null, "in one sector");
        Post(sim, NodeOf(sim, desron));
        Tick(sim);
        return (desron, two, three);
    }

    // Promoted to the next rank: the points given, the offer made, its default taken.
    private static CommandNode Promote(CampaignSim sim, int index = -1)
    {
        var (_, need) = Awards.Next(sim.State).Value;
        Promotions.TestGivePoints(sim.State, Math.Max(0, need - Promotions.Points(sim.State)));
        Tick(sim);
        CareerPaper paper = sim.State.CareerProgress.PendingOffer;
        Assert.True(paper != null, "an offer at the threshold");
        string refused = Promotions.Choose(sim.State, sim.Catalog, paper, index);
        Assert.True(refused == null, refused);
        return sim.State.Command.PlayerNode;
    }

    private static double Value(CampaignSim sim, Hull hull) => Math.Max(1, Scoring.ShipValue(sim.Catalog.Ship(hull.UnitIni)));

    // The threshold reached: HQ's offer of 1-3 task groups (2-3 task forces of one sector, his own in each), the one in his own
    // sector the default; a paper and an always-on fast-forward stop; once only while it waits; nothing below the threshold.
    public static void TheThresholdBringsAnOfferWithTheFlagshipsGroupFirst()
    {
        CampaignSim sim = World();
        var (desron, two, three) = Captain(sim);
        CareerState career = sim.State.CareerProgress;
        Assert.True(career.FlagshipHullId != 0 && Promotions.FlagshipGroupId(sim.State) == desron.Id, "his flagship in his task force");
        // ((Rework G4) The steps 30 longer: 90 for the first.) (1.0.1: x2 from 150, x2.5 from fleet to theatre, the last x1.2: 150 for the first.)
        // (1.0.4: fleet command reached relatively fast, then slower to theatre: 75 for the first.)
        Assert.True(Awards.Next(sim.State) == (1, Awards.PromotionPoints[1]) && Awards.PromotionPoints[1] == 75, $"a Captain: the next rank at 75 ({Awards.Next(sim.State)})");
        Promotions.TestGivePoints(sim.State, 74);
        Tick(sim);
        Assert.True(career.Papers.Count == 0, "below the threshold: nothing");
        Promotions.TestGivePoints(sim.State, 1);
        Tick(sim);
        CareerPaper paper = career.PendingOffer;
        Assert.True(paper != null && paper.Rank == 1 && paper.FromRank == 0, "the offer for the next rank");
        Assert.True(paper.Offers.Count >= 1 && paper.Offers.Count <= Promotions.MostOffers && paper.Offers.All(o => o.Level == CommandLevel.TaskGroup), "1-3 task groups");
        PostOffer chosen = paper.Offers[paper.Default];
        Assert.True(chosen.SectorId == "sea_of_japan" && chosen.MoverIds[0] == desron.Id && chosen.MoverIds.Count == 3
                    && chosen.MoverIds.Contains(two.Id) && chosen.MoverIds.Contains(three.Id), $"the default: his sector, his task force and two more ({chosen.Line})");
        Assert.True(paper.Offers.All(o => o.MoverIds.Contains(desron.Id) && o.MoverIds.Count >= Career.TaskGroupLeast), "his own task force in every one");
        Assert.True(sim.State.Messages.Any(m => m.Stop == FastForwardStop.Career && m.Text.StartsWith("Promotion")) && FastForwardStops.Always(FastForwardStop.Career),
                    "told as an always-on stop");
        Assert.True(paper.Offers.All(o => !o.Line.Contains("●") && o.Line.IndexOf("region", StringComparison.OrdinalIgnoreCase) < 0), "no dot, no region");
        Tick(sim);
        Assert.True(career.Papers.Count == 1, "once while it waits");
        Assert.True(Career.LevelOf(PlayerCommander.RankIndex(sim.State)) == CommandLevel.TaskForce, "still a Captain until he chooses");
    }

    // (1.0.1 offer, players: "with CVBG Midway", Midway already sunk) A task group offer names each group with its ships and its flagship, his
    // own with its ships; a group losing ships while the offer waits: its line made again as the paper opens (Refresh), the offer kept.
    public static void AnOfferNamesEachGroupsShipsAsThePaperOpens()
    {
        CampaignSim sim = World();
        var (desron, two, three) = Captain(sim);
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Tick(sim);
        CareerPaper paper = sim.State.CareerProgress.PendingOffer;
        PostOffer chosen = paper.Offers[paper.Default];
        string Words(TaskForce t) => $"{t.Name} ({t.Ships.Count} ship{(t.Ships.Count == 1 ? "" : "s")}, {Hull.ShortName(Commanders.Flagship(sim.Catalog, t).Name)})";
        Assert.True(chosen.Line.StartsWith($"{desron.Name} (your flagship's, {desron.Ships.Count} ships) with ") && chosen.Line.Contains(Words(two)) && chosen.Line.Contains(Words(three)),
                    $"each group's ships and flagship: {chosen.Line}");
        Assert.True(two.Ships.Count > 1, "(Escort Flotilla 2 has ships to lose)");
        two.Ships.RemoveRange(1, two.Ships.Count - 1);
        Assert.True(Promotions.Refresh(sim.State, sim.Catalog, paper) == paper && paper.Offers[paper.Default] == chosen, "the offer kept");
        Assert.True(chosen.Line.Contains($"{two.Name} (1 ship, ") && chosen.Line.Contains(Words(two)), $"its line made again: {chosen.Line}");
    }

    // Choosing: the task group formed (his task force in it, his flagship's group), his rank and title, the record's lines; then a sector (the
    // task group broken up, his task force inside the sector), a fleet, the theatre, and Fleet Admiral's theatre.
    public static void ChoosingTakesThePostUpTheLadder()
    {
        CampaignSim sim = World();
        var (desron, two, three) = Captain(sim);
        CommandTree tree = sim.State.Command;
        string captain = PlayerCommander.RankName(sim.State);
        CommandNode group = Promote(sim);
        Assert.True(group.Level == CommandLevel.TaskGroup && NodeOf(sim, desron).ParentId == group.Id && NodeOf(sim, two).ParentId == group.Id
                    && NodeOf(sim, three).ParentId == group.Id, "the task group formed, his task force in it");
        Assert.True(sim.State.CareerProgress.Rank == 1 && PlayerCommander.RankIndex(sim.State) == 1 && PlayerCommander.RankName(sim.State) != captain, PlayerCommander.RankName(sim.State));
        Assert.True(Career.Commands(sim.State, desron) && Career.Commands(sim.State, two) && !tree.Automatic(NodeOf(sim, desron)), "his: his own task force under his direct command");
        Assert.True(Promotions.FlagshipGroupId(sim.State) == desron.Id, "his flagship's group kept");
        Assert.True(sim.State.Service.Events.Any(e => e.Kind == "promotion") && sim.State.Service.Posts.Last().Level == CommandLevel.TaskGroup
                    && sim.State.Service.Posts.Count(p => p.To == null) == 1, "the record: the promotion and the new post");
        Assert.True(sim.State.CareerProgress.Papers.Count == 0, "the paper answered");

        CommandNode sector = Promote(sim);
        Assert.True(sector.Level == CommandLevel.Sector && sector.SectorId == "sea_of_japan", "the default: his flagship's sector");
        Assert.True(tree.Node(group.Id) == null && Career.Commands(sim.State, desron) && Promotions.FlagshipGroupId(sim.State) == desron.Id, "the task group gone, his task force in the sector");

        CommandNode fleet = Promote(sim);
        Assert.True(fleet.Level == CommandLevel.Fleet && fleet == tree.FleetOf(NodeOf(sim, desron)), "a fleet: his flagship's");
        // ((Rework G6) Only the theatre commander buys: a fleet's asks.)
        Assert.True(Career.Asks(sim.State) && Career.ShipyardRefused(sim.State) != null && sim.Shipyards.TierOf("blue") == 3, "Vice Admiral: he asks, his rank's tiers");

        CommandNode theatre = Promote(sim);
        Assert.True(theatre == tree.Root && PlayerCommander.RankIndex(sim.State) == 4, "Admiral: the theatre");
        var (top, need) = Awards.Next(sim.State).Value;
        Promotions.TestGivePoints(sim.State, need - Promotions.Points(sim.State));
        Tick(sim);
        CareerPaper paper = sim.State.CareerProgress.PendingOffer;
        Assert.True(top == 5 && paper.Offers.Count == 1 && paper.Offers[0].NodeId == tree.Root.Id && paper.Offers[0].Line.Contains("political"), "Fleet Admiral: the theatre, the political choices later");
        Assert.True(Promotions.Choose(sim.State, sim.Catalog, paper, 0) == null && PlayerCommander.RankIndex(sim.State) == 5 && Awards.Next(sim.State) == null, "the top");
    }

    // An offer in another sector: his task force joins the two there; an offer no longer open is made again.
    public static void AnotherSectorsTaskGroupTakesHisTaskForceThere()
    {
        CampaignSim sim = World();
        var (desron, _, _) = Captain(sim);
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Tick(sim);
        CareerPaper paper = sim.State.CareerProgress.PendingOffer;
        int other = paper.Offers.FindIndex(o => o.SectorId != "sea_of_japan");
        Assert.True(other >= 0, $"another sector offered ({string.Join("; ", paper.Offers.Select(o => o.Name))})");
        string sectorId = paper.Offers[other].SectorId;
        Assert.True(Promotions.Choose(sim.State, sim.Catalog, paper, other) == null, "taken");
        CommandTree tree = sim.State.Command;
        Assert.True(tree.SectorOf(NodeOf(sim, desron))?.SectorId == sectorId && NodeOf(sim, desron).ParentId == tree.PlayerNodeId, "his task force moved into the task group there");

        // (A member gone while the paper waited: the offers made again.)
        CampaignSim again = World();
        var (_, two, _) = Captain(again);
        Promotions.TestGivePoints(again.State, Awards.PromotionPoints[1]);
        Tick(again);
        CareerPaper waiting = again.State.CareerProgress.PendingOffer;
        again.State.TaskForces.Remove(two);
        again.State.Command.Sync(again.State);
        Assert.True(!Promotions.Valid(again.State, waiting.Offers[waiting.Default]), "no longer open");
        Promotions.Refresh(again.State, again.Catalog, waiting);
        Assert.True(waiting.Offers.All(o => Promotions.Valid(again.State, o) && !o.MoverIds.Contains(two.Id)), "made again without it");
    }

    // (A Captain or a task group's commander only) His flagship sunk as a task group's commander: relieved one rank down (a
    // Captain, another task force), the task group broken up, his points the new rank's threshold (0), his awards kept, a paper and the
    // record's line, an always-on stop.
    public static void HisFlagshipSunkRelievesHim()
    {
        CampaignSim sim = World();
        Captain(sim);
        CommandNode group = Promote(sim);
        Awards.Give(sim.State, AwardBook.Ids.NavyCross, "test", null, 0);
        int awards = sim.State.Service.Awards.Count;
        Assert.True(sim.State.CareerProgress.Rank == 1 && Promotions.Points(sim.State) > 0, "a task group's commander");
        string sunk = Promotions.TestSinkFlagship(sim.State);
        Tick(sim);
        CareerState career = sim.State.CareerProgress;
        CareerPaper paper = career.NextPaper;
        Assert.True(paper != null && paper.Kind == CareerPaperKind.Relief && paper.Why.Contains("flagship") && paper.Rank == 0 && paper.FromRank == 1, sunk + " / " + paper?.Why);
        Assert.True(career.Rank == 0 && sim.State.Command.PlayerNode?.Level == CommandLevel.TaskForce && sim.State.Command.Node(group.Id) == null,
                    "one rank down, a task force, the task group broken up");
        Assert.True(Promotions.Points(sim.State) == Awards.PromotionPoints[0] && sim.State.Service.Awards.Count == awards, "points at a Captain's threshold, every award kept");
        Assert.True(sim.State.Service.Events.Any(e => e.Kind == "relief") && sim.State.Messages.Any(m => m.Stop == FastForwardStop.Career && m.Text.StartsWith("Relieved")), "recorded and told");
        Assert.True(career.FlagshipHullId != 0 && Promotions.FlagshipGroupId(sim.State) == sim.State.Command.PlayerNode.MoverId, "a new flagship in the new post");
        Promotions.Read(sim.State, paper);
        Tick(sim);
        Assert.True(career.Papers.Count == 0 && career.Rank == 0, "read; not relieved again, not promoted at once");
    }

    // (A Captain gets another task force; no relief for losses) His ships sunk, all but his flagship: no relief (the 40 % rule
    // removed); his flagship sunk: relieved, a Captain still, given another task force (not his own), his points back to 0.
    public static void ACaptainGetsAnotherTaskForceAndLossesAloneDontRelieve()
    {
        CampaignSim sim = World();
        TaskForce flotilla = Group(sim, "Escort Flotilla 2");
        Post(sim, NodeOf(sim, flotilla));
        Tick(sim);
        Promotions.TestGivePoints(sim.State, 30);
        CareerState career = sim.State.CareerProgress;
        foreach (Hull hull in flotilla.Ships.Where(h => h.Id != career.FlagshipHullId).ToList())
            flotilla.Ships.Remove(hull);
        Tick(sim);
        Assert.True(career.Papers.Count == 0 && sim.State.Command.PlayerNode?.MoverId == flotilla.Id, "losses alone: no relief");
        Promotions.TestSinkFlagship(sim.State);
        Tick(sim);
        CareerPaper paper = career.NextPaper;
        Assert.True(paper?.Kind == CareerPaperKind.Relief && paper.Rank == 0, paper?.Why ?? "no relief");
        CommandNode post = sim.State.Command.PlayerNode;
        Assert.True(post?.Level == CommandLevel.TaskForce && post.MoverId != flotilla.Id, $"another task force: {post?.Commander}");
        Assert.True(Promotions.Points(sim.State) == 0 && career.Rank == 0, "a Captain, his points back to 0");
    }

    // A relieved Captain's new task force is no bigger than the one he lost, and the relief costs 30 points
    // beyond his rank's step: a Captain's are a debt his next awards pay off first.
    public static void AReliefGivesNoBiggerTaskForceAndCostsThirty()
    {
        CampaignSim sim = World();
        TaskForce flotilla = Group(sim, "Escort Flotilla 2"), three = Group(sim, "Escort Flotilla 3");
        foreach (TaskForce g in new[] { flotilla, three })
            while (g.Ships.Count > 2)
                g.Ships.RemoveAt(g.Ships.Count - 1);
        Post(sim, NodeOf(sim, flotilla));
        Tick(sim);
        CareerState career = sim.State.CareerProgress;
        Assert.True(career.PostShips == 2, $"his task force's ships looked at ({career.PostShips})");
        Promotions.TestGivePoints(sim.State, 20);
        Promotions.TestSinkFlagship(sim.State);
        Tick(sim);
        Assert.True(career.NextPaper?.Kind == CareerPaperKind.Relief, "(relieved)");
        TaskForce given = sim.State.TaskForces.FirstOrDefault(t => t.Id == sim.State.Command.PlayerNode?.MoverId);
        Assert.True(given != null && given != flotilla && given.Ships.Count <= 2, $"no bigger: {given?.Name} {given?.Ships.Count}");
        Assert.True(Promotions.Points(sim.State) == 0, "points at 0");
        Promotions.TestGivePoints(sim.State, Promotions.ReliefCost);
        Assert.True(Promotions.Points(sim.State) == 0, "the 30 owed paid off first");
        Promotions.TestGivePoints(sim.State, 1);
        Assert.True(Promotions.Points(sim.State) == 1, "then they count");
    }

    // From a sector up his flagship sunk only puts his flag in another ship: no relief, his rank and points kept.
    public static void ASectorsFlagshipLostIsReplacedWithoutRelief()
    {
        CampaignSim sim = World();
        Captain(sim);
        Promote(sim);
        Promote(sim);
        CareerState career = sim.State.CareerProgress;
        int points = Promotions.Points(sim.State), was = career.FlagshipHullId;
        Assert.True(sim.State.Command.PlayerNode.Level == CommandLevel.Sector, "a sector's commander");
        Promotions.TestSinkFlagship(sim.State);
        Tick(sim);
        Assert.True(career.Papers.Count == 0 && career.Rank == 2 && Promotions.Points(sim.State) == points && sim.State.Command.PlayerNode.Level == CommandLevel.Sector,
                    "no relief");
        Assert.True(career.FlagshipHullId != 0 && career.FlagshipHullId != was && Promotions.FlagshipGroupId(sim.State) != 0, "a new flagship");
    }

    // A Captain's air base taken by the enemy: new orders at his rank (a task force), his points kept, a paper, the record's
    // line and the Career stop; not a relief.
    public static void HisAirBaseFallenReassignsHimWithoutDemotion()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode field = tree.Nodes.First(n => n.Level == CommandLevel.Base && !n.Lost);
        Post(sim, field);
        Tick(sim);
        Promotions.TestGivePoints(sim.State, 30);
        sim.State.BaseOwner[field.BaseId] = "red";
        Tick(sim);
        CareerState career = sim.State.CareerProgress;
        CareerPaper paper = career.NextPaper;
        Assert.True(paper?.Kind == CareerPaperKind.Reassigned && paper.Why.Contains("fallen") && career.Rank == 0 && Promotions.Points(sim.State) == 30, paper?.Why ?? "no paper");
        Assert.True(tree.PlayerNode?.Level == CommandLevel.TaskForce, "a task force at his rank");
        Assert.True(sim.State.Service.Events.Any(e => e.Kind == "reassigned") && sim.State.Service.Events.All(e => e.Kind != "relief")
                    && sim.State.Messages.Any(m => m.Stop == FastForwardStop.Career && m.Text.StartsWith("New orders")), "recorded, told, not a relief");
        Promotions.Read(sim.State, paper);
        Assert.True(career.Papers.Count == 0, "read");
    }

    // An older TEST save (Career before M1b) holding a sector: his rank read from it once; a stale pick refused.
    public static void AnOlderCareerSaveTakesItsRankFromThePost()
    {
        CampaignSim sim = World();
        Post(sim, sim.State.Command.SectorNode("sea_of_japan"));
        sim.State.CareerProgress.Seeded = false;
        Tick(sim);
        Assert.True(sim.State.CareerProgress.Rank == 2 && PlayerCommander.RankIndex(sim.State) == 2, "a sector: Rear Admiral");

        CampaignSim stale = World();
        var (_, two, _) = Captain(stale);
        Promotions.TestGivePoints(stale.State, Awards.PromotionPoints[1]);
        Tick(stale);
        CareerPaper paper = stale.State.CareerProgress.PendingOffer;
        stale.State.TaskForces.Remove(two);
        stale.State.Command.Sync(stale.State);
        string refused = Promotions.Choose(stale.State, stale.Catalog, paper, paper.Default);
        Assert.True(refused != null && refused.Contains("made again") && stale.State.CareerProgress.PendingOffer == paper && stale.State.CareerProgress.Rank == 0, refused ?? "taken");
    }

    // A relieved Captain with no task force of his side left: no game over, he waits and is given the first one free.
    public static void NoTaskForceFreeHeWaits()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Post(sim, NodeOf(sim, desron));
        Tick(sim);
        List<TaskForce> others = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t != desron).ToList();
        foreach (TaskForce t in others)
            sim.State.TaskForces.Remove(t);
        Promotions.TestSinkFlagship(sim.State);
        desron.Ships.Clear();
        sim.State.TaskForces.Remove(desron);
        Tick(sim);
        CareerState career = sim.State.CareerProgress;
        Assert.True(career.NextPaper?.Kind == CareerPaperKind.Relief && career.NextPaper.Offers.Count == 0 && sim.State.Command.HasPost && sim.State.Command.PlayerNode == null,
                    "relieved, waiting: no post, the game goes on");
        sim.State.TaskForces.Add(others[0]);
        Tick(sim);
        Assert.True(sim.State.Command.PlayerNode?.MoverId == others[0].Id, "given the first one free");
    }

    // (Carried from M1a) CampaignSim.FlagshipId: his flagship's group, followed when she moves to another of his groups, chosen again when she
    // leaves his command, set each step by the simulation.
    public static void TheFlagshipIdFollowsHisFlagship()
    {
        CampaignSim sim = World();
        var (desron, two, three) = Captain(sim);
        sim.Run(60);
        Assert.True(sim.FlagshipId == desron.Id, $"the simulation's flagship group: {sim.FlagshipId}");
        Promote(sim);
        CareerState career = sim.State.CareerProgress;
        Hull flagship = desron.Ships.First(h => h.Id == career.FlagshipHullId);
        desron.Ships.Remove(flagship);
        two.Ships.Add(flagship);
        Tick(sim);
        Assert.True(Promotions.FlagshipGroupId(sim.State) == two.Id && career.FlagshipHullId == flagship.Id && career.Papers.Count == 0, "followed to another of his groups, no relief");
        two.Ships.Remove(flagship);
        TaskForce outside = Group(sim, "CVBG Kitty Hawk");
        Assert.True(!Career.Commands(sim.State, outside), "(Kitty Hawk outside his command)");
        outside.Ships.Add(flagship);
        Tick(sim);
        Assert.True(career.FlagshipHullId != flagship.Id && Career.Commands(sim.State, sim.State.TaskForces.First(t => t.Id == Promotions.FlagshipGroupId(sim.State))) && career.Papers.Count == 0,
                    "out of his command: another flagship chosen, no relief");
        sim.Run(60);
        Assert.True(sim.FlagshipId == Promotions.FlagshipGroupId(sim.State), "set each step");
    }

    // (Carried from M1a) A task group of three can't split nor form a new group (it would leave his command), said why; of two it can.
    // An outside flight's line names its base, not the sector.
    public static void ATaskGroupOfThreeMayNotSplitAndOutsideFlightsNameTheirBase()
    {
        CampaignSim sim = World();
        var (desron, two, three) = Captain(sim);
        Assert.True(Career.SplitRefused(sim.State, desron)?.Contains("Captain") == true, "a Captain's own: refused");
        Promote(sim);
        string refused = Career.SplitRefused(sim.State, desron);
        Assert.True(!Career.MaySplit(sim.State, desron) && refused != null && refused.Contains("3 task forces") && refused.Contains("leave your command"), refused);
        sim.State.Command.AssignToSector(sim.State, three.Id, "sea_of_japan");
        Assert.True(Career.MaySplit(sim.State, desron) && Career.SplitRefused(sim.State, desron) == null, "of two: may split");

        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && !Career.CommandsBase(sim.State, s.BaseId) && sim.State.Command.NodeOfBase(s.BaseId) != null);
        var flight = new Flight { Id = sim.State.NextId(), Name = "Test 1", SideId = "blue", SquadronId = squadron.Id, UnitIni = squadron.Airframes.FirstOrDefault()?.UnitIni };
        string text = Career.OutsideText(sim.State, flight);
        string baseName = sim.State.Command.NodeOfBase(squadron.BaseId).Commander;
        Assert.True(text != null && text.Contains($"flies from {baseName}") && text.IndexOf("region", StringComparison.OrdinalIgnoreCase) < 0, text);
    }

    // A promotion's offer waiting when the campaign is saved: loaded with it (its posts, its default), and taken after loading.
    public static void APendingOfferSurvivesSaveAndLoad()
    {
        CampaignSim sim = World();
        var (desron, _, _) = Captain(sim);
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Tick(sim);
        CareerPaper paper = sim.State.CareerProgress.PendingOffer;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "M1b", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        CareerPaper back = loaded.CareerProgress.PendingOffer;
        Assert.True(back != null && back.Rank == paper.Rank && back.Default == paper.Default && back.Offers.Count == paper.Offers.Count
                    && back.Offers[back.Default].MoverIds.SequenceEqual(paper.Offers[paper.Default].MoverIds) && loaded.CareerProgress.FlagshipHullId == sim.State.CareerProgress.FlagshipHullId,
                    "the offer and his flagship kept");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        var newSim = World();
        Captain(newSim);
        newSim.State.CareerProgress.PromotionDays = 0;
        newSim.State.CareerProgress.PromotionPoints = 2;
        Promotions.TestGivePoints(newSim.State, 150);
        Tick(newSim);
        var json = CampaignSave.Write(newSim.State, header);
        var custom = CampaignSave.Read(json, newSim.State.Definition, out _, out string error);
        Assert.True(custom != null, error);
        Assert.True(custom.CareerProgress.PromotionDays == 0 && custom.CareerProgress.PromotionPoints == 2 && custom.CareerProgress.PendingOffer?.Rank == 1, "pending offer survived");
        var old = Newtonsoft.Json.Linq.JObject.Parse(saved);
        var jobj = (Newtonsoft.Json.Linq.JObject)old["State"]["CareerProgress"];
        Assert.True(jobj.Remove("PromotionDays") && jobj.Remove("PromotionPoints"), "fields removed");
        var oldState = CampaignSave.Read(old.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string problem);
        Assert.True(oldState != null, problem);
        Assert.True(oldState.CareerProgress.PromotionDays == 1, "old promotion days");
        Assert.True(oldState.CareerProgress.PromotionPoints == 1, "old promotion points");
        var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        again.State.Command.Sync(again.State);
        Assert.True(Promotions.Choose(again.State, again.Catalog, back, back.Default) == null && again.State.Command.PlayerNode.Level == CommandLevel.TaskGroup, "taken after loading");
    }

    // Theatre Commander: no offers, no reliefs, renown's rank and the Admiral's title as before.
    public static void TheatreCommanderIsUnchanged()
    {
        CampaignSim sim = World(career: false);
        Assert.True(Promotions.TestGivePoints(sim.State, 500) == "Career only." && Promotions.Relieve(sim.State, sim.Catalog, "test") == null, "nothing to give or relieve");
        Awards.Give(sim.State, AwardBook.Ids.NavyCross, "test", null, 0);
        TaskForce desron = Group(sim, "DESRON 15");
        desron.Ships.RemoveAt(0);
        Tick(sim);
        Assert.True(sim.State.CareerProgress.Papers.Count == 0, "no paper");
        int renownRank = Shipyards.RenownRank(sim.State, "blue");
        Assert.True(Shipyards.RankOf(sim.State, "blue") == renownRank && sim.Shipyards.TierOf("blue") == renownRank, "the tiers renown's");
        sim.State.Renown["blue"] = 20000;
        Assert.True(Shipyards.RankOf(sim.State, "blue") == 5 && PlayerCommander.RankIndex(sim.State) == 5, "Fleet Admiral by renown, as today");
    }

    // ((Rework M1g-2: the relief and promotion papers as the game's naval message) HQ's papers worded as the game's message traffic
    // (Sim/CareerOrders): a promotion's offer from the side's fleet headquarters to the player, his side's command informed, PRIORITY,
    // CONFIDENTIAL, numbered paragraphs before the posts and after them, the posts in capitals and lettered when there is a choice, the
    // recommended one marked; a relief IMMEDIATE, its post given in the frame; a paper numbered alike each time it is laid out; and the
    // heading's pieces (NavalMessage) as the game prints them.
    public static void ThePapersAreNavalMessages()
    {
        CampaignSim sim = World();
        Captain(sim);
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Tick(sim);
        CareerPaper offer = sim.State.CareerProgress.PendingOffer;
        SideDefinition side = sim.State.Definition.Side(sim.State.PlayerSideId);
        CareerMessage m = CareerOrders.Of(sim.State, offer);
        string name = PlayerCommander.Of(sim.State).Name.ToUpperInvariant();
        Assert.True(m.Subject == "PROMOTION AND COMMAND" && m.Precedence == NavalMessage.Priority && m.Classification == NavalMessage.Confidential
                    && m.From == (string.IsNullOrWhiteSpace(side.hq) ? "HEADQUARTERS" : side.hq.ToUpperInvariant())
                    && m.Info == (string.IsNullOrWhiteSpace(side.command) ? "FILE" : side.command.ToUpperInvariant()) && m.To.EndsWith(" " + name) && !m.To.Contains("."),
                    $"the heading: {m.From} / {m.To} / {m.Info} / {m.Subject}");
        Assert.True(m.Department == "NAVY DEPARTMENT" && m.PrecedenceLine.StartsWith("P ") && m.Sender == (Awards.Book(sim.State).NavyOrGeneric(PlayerCommander.NavyOf(sim.State, PlayerCommander.Of(sim.State))?.id)?.signatory is string office && office.Trim().Length > 0
                        ? $"{m.From} · {office.ToUpperInvariant()}" : $"{m.From} SENDS"), $"{m.Department} / {m.PrecedenceLine} / {m.Sender}");
        Assert.True(m.Sender == $"{m.From} · SECRETARY OF THE NAVY", $"signed by the US Navy's office: {m.Sender}");
        Assert.True(m.Before.Count == 2 && m.Before[0].StartsWith("1. (U) FOR YOUR SERVICES IN COMMAND YOU ARE PROMOTED TO THE RANK OF ")
                    && m.Before[1].StartsWith("2. (C) ") && m.After.Count == 1 && m.After[0].StartsWith("3. (U) ") && m.After[0].EndsWith("THE COMMANDERS HQ APPOINTS."),
                    string.Join(" | ", m.Before.Concat(m.After)));
        Assert.True(m.Posts.Count == offer.Offers.Count && m.Posts.Select((p, i) => p.Name == offer.Offers[i].Name.ToUpperInvariant() && p.Line == offer.Offers[i].Line.ToUpperInvariant()).All(x => x),
                    "the posts, in capitals");
        if (offer.Offers.Count > 1)
            Assert.True(m.Posts.Select((p, i) => p.Letter == $"{(char)('A' + i)}." && p.Recommended == (i == offer.Default)).All(x => x) && m.Before[1].Contains("CHOOSE ONE"),
                        "a choice: lettered, the recommended one marked");
        CareerMessage again = CareerOrders.Of(sim.State, offer);
        Assert.True(again.Number == m.Number && again.Routing == m.Routing && m.Number.StartsWith("#") && m.Routing.StartsWith("ZYUW R"), $"numbered alike: {m.Number} {m.Routing}");
        Assert.True(Promotions.Choose(sim.State, sim.Catalog, offer, -1) == null, "taken");

        // A relief: IMMEDIATE, the post given in the frame, no letter.
        Promotions.TestSinkFlagship(sim.State);
        Tick(sim);
        CareerPaper relief = sim.State.CareerProgress.NextPaper;
        Assert.True(relief != null && relief.Kind == CareerPaperKind.Relief, "relieved");
        CareerMessage r = CareerOrders.Of(sim.State, relief);
        Assert.True(r.Subject == "RELIEF OF COMMAND" && r.Precedence == NavalMessage.Immediate && r.PrecedenceLine.StartsWith("O ") && r.Number != m.Number, r.Subject);
        Assert.True(r.Before.Count == 3 && r.Before[1].Contains("YOU ARE RELIEVED OF COMMAND") && r.Before[2].StartsWith("3. (C) ")
                    && r.Posts.All(p => p.Letter == "" && !p.Recommended) && r.Posts.Count == relief.Offers.Count
                    && (relief.Offers.Count == 0 ? r.Before[2].Contains("NO COMMAND IS FREE") : r.Before[2].Contains("NEW POST. REPORT FORTHWITH TO:")), string.Join(" | ", r.Before));

        // The heading's pieces.
        Assert.True(NavalMessage.Dtg(new DateTime(1985, 7, 19, 22, 0, 0)) == "192200Z JUL 85" && NavalMessage.Spaced("141820ZJUN72") == "141820Z JUN 72"
                    && NavalMessage.Spaced("FILE") == "FILE" && NavalMessage.PrecedenceLine(NavalMessage.Immediate, "141820ZJUN72") == "O 141820Z JUN 72", "the date-time groups");
        Assert.True(NavalMessage.Banner(NavalMessage.Secret) == "*******S E C R E T*******" && NavalMessage.Banner(NavalMessage.Confidential, 3) == "***C O N F I D E N T I A L***",
                    NavalMessage.Banner(NavalMessage.Secret));
        Assert.True(NavalMessage.Prosign(NavalMessage.Flash) == "Z" && NavalMessage.Prosign(NavalMessage.Routine) == "R" && NavalMessage.Prosign(null) == "P", "the prosigns");
        Assert.True(NavalMessage.Department("usn", "United States Navy") == "NAVY DEPARTMENT" && NavalMessage.Department("rn", "Royal Navy") == "ROYAL NAVY"
                    && NavalMessage.Department(null, null) == "NAVAL STAFF", "the department");
        Assert.True(NavalMessage.Routing("CINCPACFLT", "x", null) == "" && NavalMessage.Routing("CINCPACFLT", "x", new DateTime(1985, 7, 19, 22, 0, 0)).EndsWith(" 2002200")
                    && NavalMessage.Serial("x") >= 1000 && NavalMessage.Serial("x") <= 9999, NavalMessage.Routing("CINCPACFLT", "x", new DateTime(1985, 7, 19, 22, 0, 0)));
        Assert.True(NavalMessage.Paragraph(4, NavalMessage.Unclassified, " Carry on. ") == "4. (U) CARRY ON.", "a paragraph");
    }

    // The paper (CareerPaper.xaml): every binding a public member of its model, the game's foreground, no dot, no region; held, shown and put
    // away as the citation; the frame ends on a paper; the Career panel's progress by the real rule.
    public static void ThePaperIsWired()
    {
        string root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src"));
        string Read(params string[] path) => System.IO.File.ReadAllText(System.IO.Path.Combine(new[] { root }.Concat(path).ToArray()));
        string xaml = Read("UI", "Honours", "CareerPaper.xaml"), model = Read("UI", "Honours", "CareerPaperViewModel.cs");
        System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Parse(xaml);
        Assert.True(doc.Root.Attributes().Any(a => a.Name.LocalName == "TextElement.Foreground" && a.Value == "{DynamicResource Brush.Foreground.Highlight}"), "the game's foreground");
        Assert.True(!xaml.Contains("●") && !model.Contains("●") && model.IndexOf("region", StringComparison.OrdinalIgnoreCase) < 0, "no dot, no region");
        foreach (System.Text.RegularExpressions.Match binding in System.Text.RegularExpressions.Regex.Matches(xaml, @"\{Binding (\w+)"))
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(model, $@"public [\w<>\.]+ {binding.Groups[1].Value}\b"), $"CareerPaper.xaml: no public {binding.Groups[1].Value}");
        string ui = Read("UI", "CampaignUI.cs"), career = Read("UI", "CampaignUI.Career.cs");
        Assert.True(ui.Contains("|| CareerPaperHolds;") && ui.Contains("CareerPaperTick();") && ui.Contains("HideCareerPaper();") && ui.Contains("_paperShown != null ? \"HQ paper\""),
                    "held, shown, put away, blocking");
        Assert.True(career.Contains("Promotions.Choose(") && career.Contains("Promotions.Read(") && career.Contains("_sim.FlagshipId = Promotions.FlagshipGroupId("), "answered");
        Assert.True(Read("Core", "Sim", "CampaignSim.cs").Contains("State.CareerProgress.NextPaperId > papers"), "the frame ends on a paper");
        Assert.True(Read("UI", "Honours", "CareerPanelViewModel.cs").Contains("Promotions.ProgressLine(state)") && !Read("UI", "Honours", "CareerPanelViewModel.cs").Contains("still promotes by renown"),
                    "the panel's progress by the real rule");
    }
}
