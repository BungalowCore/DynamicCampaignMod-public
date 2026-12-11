using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P9, package G, "P9. The war around the player": sometimes, as the story needs) Help he did not ask
// for (AI/AlliedWar.HelpLook, Sim/Admiralty.SendUnaskedHelp), on a real Career start (East Asia 1985, "Philippine Sea, east of Samar", a US captain
// with PHM Squadron 1, red taken over): his task force at sea off Samar; a Captain's warship group of his sector at sea 100 nm off; red groups
// placed near him, seen by his side or not.
internal static class AlliedHelpTests
{
    private const string Blue = "blue", Red = "red";

    private static (CampaignSim Sim, TaskForce His) World(Difficulty difficulty = Difficulty.Normal)
    {
        CampaignSim sim = CarryOnTests.World(difficulty);
        CampaignState state = sim.State;
        TaskForce his = His(sim);
        GeoPoint home = his.PortId != null ? state.Position(state.Base(his.PortId)) : his.Position;
        RhythmTests.AtSea(sim, his.Name, RhythmTests.Open(sim, home, 60));
        state.Command.Sync(state);
        Assert.True(AlliedWar.On(state), "(P9 runs)");
        sim.AI.AlliedWar.Run();
        Assert.True(W(sim).Occasions.Count == 0, "(nothing seen yet: no occasion)");
        return (sim, his);
    }

    private static TaskForce His(CampaignSim sim) => sim.State.TaskForces.First(t => t.Id == sim.State.Command.PlayerNode.MoverId);

    private static AlliedWarState W(CampaignSim sim) => sim.State.Command.Allied;

    // A Captain's free warship group of his sector at sea `nm` off him: the one his superior would send (FindHelper).
    private static TaskForce Helper(CampaignSim sim, TaskForce his, double nm = 100)
    {
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode sector = tree.SectorOf(tree.PlayerNode);
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t != his && t.Ships.Count >= 2
                                                            && t.Ships.All(h => !sim.Catalog.IsSubmarine(h.UnitIni)) && !Commanders.CarrierGroup(state, t)
                                                            && tree.NodeOf(t.Id) is CommandNode n && !tree.Inside(n)).OrderBy(t => t.Id).ToList())
        {
            tree.AssignToSector(state, t.Id, sector.SectorId);
            RhythmTests.AtSea(sim, t.Name, RhythmTests.Open(sim, his.Position, nm));
            tree.Sync(state);
            CommandNode node = tree.NodeOf(t.Id);
            node.Work = null;
            node.Job = null;
            node.TaskedBy = 0;
            node.NeedsOrders = false;
            t.Mission = null;
            if (Commanders.PersonOf(state, node) == null)
                Commanders.Sync(state);
            if (sim.AI.FindHelper(his) == t)
                return t;
        }
        throw new InvalidOperationException("(no group his superior would send)");
    }

    // A red group of `ships` Krivaks at sea `nm` off him; in his side's contacts when `seen`.
    private static TaskForce Enemy(CampaignSim sim, TaskForce his, int ships, double nm = 80, bool seen = true, bool identified = true)
    {
        TaskForce force = null;
        for (int i = 0; i < ships; i++)
            force = sim.Shipyards.Replace("wp_skr_krivak1", null, sim.State.Base("vladivostok"), Red, force);
        force.PortId = null;
        force.Position = RhythmTests.Open(sim, his.Position, nm);
        force.Route.Clear();
        if (seen)
            Seen(sim, force, identified);
        return force;
    }

    private static void Seen(CampaignSim sim, TaskForce force, bool identified = true) =>
        sim.State.IntelOf(Blue).Contacts[force.Id] = new Contact { MoverId = force.Id, Kind = ContactKind.Surface, Position = force.Position, LastSeen = sim.State.Now, Count = force.Ships.Count, Identified = identified };

    // The fewest Krivaks that outmatch him (HelpOdds), at sea 80 nm off, seen.
    private static TaskForce Outmatching(CampaignSim sim, TaskForce his)
    {
        double mine = Commander.StrengthOf(sim.Catalog, his);
        TaskForce one = Enemy(sim, his, 1, seen: false);
        double each = Commander.StrengthOf(sim.Catalog, one);
        sim.State.TaskForces.Remove(one);
        int n = Math.Max(1, (int)Math.Ceiling(AlliedWar.HelpOdds * mine / each + 1e-9));
        return Enemy(sim, his, n);
    }

    // The plan `hours` later (its own clock run again).
    private static void Plan(CampaignSim sim, double hours = CampaignAI.PlanEveryHours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.AI.AlliedWar.Run();
    }

    // A game seed whose roll at this plan helps (or does not).
    private static void RollTo(CampaignSim sim, bool helps)
    {
        CampaignState state = sim.State;
        DateTime at = state.Now.AddHours(CampaignAI.PlanEveryHours);
        double share = AlliedWar.HelpShare(state.Difficulty);
        for (int seed = 1; seed < 1000; seed++)
        {
            state.GroupSeed = seed;
            if (new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:help:{state.Command.PlayerNode.Id}:{at:yyyyMMddHHmm}")).NextDouble() < share == helps)
                return;
        }
        throw new InvalidOperationException("no seed rolls it");
    }

    // --- G1: clearly outmatched -------------------------------------------------------------------------------------------------------

    public static void NoHelpWhenNotOutmatched()
    {
        var (sim, his) = World();
        Helper(sim, his);
        double mine = Commander.StrengthOf(sim.Catalog, his);
        TaskForce one = Enemy(sim, his, 1, seen: false);
        double each = Commander.StrengthOf(sim.Catalog, one);
        sim.State.TaskForces.Remove(one);
        int under = (int)Math.Ceiling(AlliedWar.HelpOdds * mine / each - 1e-9) - 1;
        Assert.True(under >= 1 && under * each < AlliedWar.HelpOdds * mine, $"(a group short of the odds: {under} x {each:0.0} against his {mine:0.0})");
        TaskForce red = Enemy(sim, his, under);
        RollTo(sim, helps: true);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 0 && sim.State.Command.Help == null,
                    $"at {under * each / mine:0.00} times his strength, short of {AlliedWar.HelpOdds}: no occasion ({W(sim).Occasions.Count})");
        sim.Shipyards.Replace("wp_skr_krivak1", null, sim.State.Base("vladivostok"), Red, red);
        Seen(sim, red);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 1 && W(sim).Occasions[0].Odds >= AlliedWar.HelpOdds, $"one Krivak more, {(under + 1) * each / mine:0.00} times: an occasion");
    }

    // Detected, not the truth: a strong red group within reach that his side has no contact on is no occasion; once seen, it is.
    public static void HelpReadsOnlyWhatHisSideDetected()
    {
        var (sim, his) = World();
        Helper(sim, his);
        TaskForce red = Outmatching(sim, his);
        sim.State.IntelOf(Blue).Contacts.Remove(red.Id);
        RollTo(sim, helps: true);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 0, $"an unseen enemy group is no occasion ({W(sim).Occasions.Count})");
        Seen(sim, red);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 1, "seen, it is");
    }

    // An unidentified contact counts as his side reckons it: a middling ship each (Commander's measure), not its true ships.
    public static void AnUnidentifiedContactCountsAsHisSideReckonsIt()
    {
        var (sim, his) = World();
        TaskForce red = Outmatching(sim, his);
        Seen(sim, red, identified: false);
        sim.State.IntelOf(Blue).Contacts[red.Id].Count = 1;
        double reckoned = UnitRatings.UnknownShip(sim.State, sim.Catalog, Red);
        double mine = Commander.StrengthOf(sim.Catalog, his);
        (TaskForce worst, double odds) = sim.AI.AlliedWar.MostOutmatched(sim.AI.View(Blue));
        bool expected = reckoned >= AlliedWar.HelpOdds * mine;
        Assert.True((worst != null) == expected && (worst == null || Math.Abs(odds - reckoned / mine) < 1e-6),
                    $"one unidentified contact reckoned at {reckoned:0.0} against his {mine:0.0}: outmatched {worst != null} (odds {odds:0.00})");
    }

    // With the fog off his side sees what he sees: every enemy group (the truth, as his map shows it).
    public static void HelpWithFogOff()
    {
        var (sim, his) = World();
        // (The definition is shared by the tests: the fog put back after.)
        bool fog = sim.State.Definition.fogOfWar;
        sim.State.Definition.fogOfWar = false;
        try
        {
            Helper(sim, his);
            TaskForce red = Outmatching(sim, his);
            sim.State.IntelOf(Blue).Contacts.Remove(red.Id);
            RollTo(sim, helps: true);
            Plan(sim);
            Assert.True(W(sim).Occasions.Count == 1 && sim.State.Command.Help?.HelperId != null && sim.State.Command.Help.Unasked,
                        $"fog off: an occasion and help ({W(sim).Occasions.Count}, {sim.State.Command.Help?.HelperId})");
        }
        finally
        {
            sim.State.Definition.fogOfWar = fog;
        }
    }

    // --- G2: one roll per occasion ----------------------------------------------------------------------------------------------------

    // 2,000 seeded occasions per difficulty: helped within 0.02 of 1 in 2, 1 in 3, 1 in 4 (his numbers).
    public static void AnOutmatchedOccasionIsSometimesHelped()
    {
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            var (sim, his) = World(d);
            Outmatching(sim, his);
            int sent = 0;
            sim.AI.AlliedWar.SendHelp = g => ++sent;
            const int occasions = 2000;
            for (int i = 0; i < occasions; i++)
            {
                sim.State.GroupSeed = 1000 + i;
                W(sim).Occasions.Clear();
                Plan(sim);
                sim.State.Command.Help = null;
            }
            double share = sent / (double)occasions, want = AlliedWar.HelpShare(d);
            Console.WriteLine($"    ({d}: {sent} of {occasions} helped, {share:0.000}, his {want:0.000})");
            Assert.True(Math.Abs(share - want) <= 0.02, $"{d}: helped {share:0.000} of the occasions, his {want:0.000}");
        }
    }

    // Three of his groups outmatched, and one of them split in two at sea: one roll for his whole command within a Back period. (A sector post:
    // a Captain may not split his one task force.)
    public static void ThreeOutmatchedGroupsStillOneRoll()
    {
        var (sim, his) = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode sector = tree.SectorOf(tree.PlayerNode);
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t != his && t.Ships.Count >= 2
                                                           && t.Ships.All(h => !sim.Catalog.IsSubmarine(h.UnitIni)) && !Commanders.CarrierGroup(state, t)).OrderBy(t => t.Id).Take(2).ToList())
        {
            tree.AssignToSector(state, t.Id, sector.SectorId);
            RhythmTests.AtSea(sim, t.Name, RhythmTests.Open(sim, his.Position, 20));
        }
        tree.Sync(state);
        state.CareerProgress.Rank = 2;
        Assert.True(Career.SetPlayerNode(state, sector, tell: false) == null, "(his sector post)");
        tree.Sync(state);
        List<TaskForce> Mine() => state.TaskForces.Where(t => t.SideId == Blue && t.AtSea && t.Convoy == null && Career.Commands(state, t)
                                                            && GeoPoint.DistanceNm(t.Position, his.Position) <= AlliedWar.HelpLookNm).ToList();
        Assert.True(Mine().Count >= 3, $"(three groups of his at sea together: {Mine().Count})");
        // (Outmatched together: the enemy at the odds against all three.)
        double mine = Mine().Sum(t => Commander.StrengthOf(sim.Catalog, t));
        TaskForce one = Enemy(sim, his, 1, seen: false);
        double each = Commander.StrengthOf(sim.Catalog, one);
        state.TaskForces.Remove(one);
        Enemy(sim, his, (int)Math.Ceiling(AlliedWar.HelpOdds * mine / each + 1e-9) + 2);
        RollTo(sim, helps: false);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 1 && W(sim).Occasions[0].HelperId == 0, $"(an occasion, not helped: {W(sim).Occasions.Count})");
        // (One of them split at sea, as the player splits it.)
        TaskForce big = Mine().OrderByDescending(t => t.Ships.Count).First();
        (TaskForce split, string refused) = sim.Orders.SplitAtSea(big, new[] { big.Ships.Count - 1 }, null);
        Assert.True(refused == null && split != null, $"(split: {refused})");
        tree.Sync(state);
        int groups = Mine().Count;
        Assert.True(groups >= 4, $"(his command now {groups} groups)");
        double back = Rhythm.Of(sim.State).BackHours;
        for (double h = CampaignAI.PlanEveryHours; h < back - 1e-6; h += CampaignAI.PlanEveryHours)
            Plan(sim);
        Assert.True(W(sim).Occasions.Count == 1, $"{groups} groups outmatched for a Back period ({back} h): still one roll ({W(sim).Occasions.Count})");
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 2, $"a Back period on, a new occasion ({W(sim).Occasions.Count})");
    }

    // --- G3-G5: the help ---------------------------------------------------------------------------------------------------------

    // A yes: his superior's group follows him for 24 h, unasked, his line in Messages, the help line on the map.
    public static void AnOutmatchedCaptainIsSentHelp()
    {
        var (sim, his) = World();
        TaskForce helper = Helper(sim, his);
        Outmatching(sim, his);
        RollTo(sim, helps: true);
        int points = sim.State.PointsOf(Blue);
        int lines = sim.State.Messages.Count;
        Plan(sim);
        GroupHelp help = sim.State.Command.Help;
        Assert.True(help != null && help.HelperId == helper.Id && help.ForId == his.Id && help.Unasked && help.Until == sim.State.Now.AddHours(Admiralty.GroupHelpHours),
                    $"his superior's group follows him for 24 h, unasked ({help?.HelperId}, {help?.Unasked})");
        Assert.True(helper.Mission?.Kind == MissionKind.Follow && helper.Mission.TargetId == his.Id, $"a real Follow ({helper.Mission?.Kind})");
        Assert.True(W(sim).Occasions.Single().HelperId == helper.Id, "the occasion names it");
        Assert.True(sim.Admiralty.HelpLine() != null, "the help line on the map");
        List<SideMessage> told = sim.State.Messages.Skip(lines).ToList();
        string captain = Commanders.Title(sim.State, Commanders.PersonOf(sim.State, sim.State.Command.NodeOf(helper.Id)));
        Assert.True(told.Count(m => m.Text.StartsWith(Career.SuperiorName(sim.State) + ": ") && m.Text.Contains(helper.Name) && m.Text.Contains(captain)) == 1
                    && told.All(m => m.Level == MessageLevel.Routine),
                    $"one line from his superior naming the Captain and the group: {string.Join(" | ", told.Select(m => m.Text))}");
        Assert.True(sim.State.PointsOf(Blue) == points, "free");
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.Running, "his own ask shows it running");
    }

    // The lines that stand without an ask only: never "Approved: ...", "You can have ... Then they come back to me.", "... I want it back whole."
    public static void UnaskedHelpUsesNoAskLine()
    {
        var seen = new HashSet<string>();
        foreach (string temper in new[] { "sharp", "bold", "careful", "staff", "plain" })
            for (int i = 0; i < 200; i++)
            {
                string line = Admiralty.UnaskedLine(temper, new Voice("unaskedgroup", i), "CAPT Smith", "DESRON 15", "18:00");
                seen.Add(line);
                Assert.True(!line.StartsWith("Approved") && !line.Contains("You can have") && !line.Contains("back whole") && !line.Contains("come back to me"),
                            $"{temper}: an ask's own line: {line}");
                Assert.True(line.Contains("CAPT Smith") && line.Contains("DESRON 15") && line.Contains("18:00"), $"{temper}: names the Captain, the group, the time: {line}");
            }
        Assert.True(seen.Count == 7, $"the seven lines that stand without an ask ({seen.Count}: {string.Join(" | ", seen)})");
    }

    // Help he did not ask for: when it ends, no wait for his own ask; he may ask at once. (Asked help keeps its 48 h: AskForAGroupTests.)
    public static void UnaskedHelpLeavesHisAskFree()
    {
        var (sim, his) = World();
        TaskForce helper = Helper(sim, his);
        Outmatching(sim, his);
        RollTo(sim, helps: true);
        Plan(sim);
        Assert.True(sim.State.Command.Help?.Unasked == true, "(helped, unasked)");
        DateTime before = sim.State.Command.NoHelpBefore;
        sim.State.Now = sim.State.Command.Help.Until.AddMinutes(1);
        sim.Admiralty.Update(0);
        Assert.True(sim.State.Command.Help == null, "(its 24 h over)");
        Assert.True(sim.State.Command.NoHelpBefore == before && sim.Admiralty.GroupAskOf(his) == GroupAsk.Available,
                    $"his ask is free at once ({sim.Admiralty.GroupAskOf(his)}, no help before {sim.State.Command.NoHelpBefore:MM-dd HH:mm})");
        Assert.True(sim.State.Command.NodeOf(helper.Id)?.Job?.StartsWith(Admiralty.HelpJob) != true, "the helper back to its sector's work");
    }

    // One helper at a time: none rolled while a group follows him (asked), nor while the wait after his own ask runs.
    public static void OneHelperAtATime()
    {
        var (sim, his) = World();
        TaskForce helper = Helper(sim, his);
        Outmatching(sim, his);
        sim.Admiralty.GroupRefuseOdds = 0;
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Approved && sim.State.Command.Help?.HelperId == helper.Id, "(asked, and it follows him)");
        RollTo(sim, helps: true);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 0 && !sim.State.Command.Help.Unasked, $"a group already follows him: no occasion ({W(sim).Occasions.Count})");
        sim.State.Command.Help = null;
        sim.State.Command.NoHelpBefore = sim.State.Now.AddHours(10);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 0, $"the wait after his own ask: no occasion ({W(sim).Occasions.Count})");
        sim.State.Command.NoHelpBefore = default;
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 1, "free again: an occasion");
    }

    // His own weekly peak on his region: help may still come (my call told to him).
    public static void HelpCanComeDuringHisPeak()
    {
        var (sim, his) = World();
        Helper(sim, his);
        Outmatching(sim, his);
        RhythmState r = RhythmTests.Ai(sim).Rhythm;
        r.Peak = new Peak { Due = sim.State.Now.AddHours(-1), Region = Rhythm.RegionKey(sim.State, his.Position), Factor = 2, PlannedAt = sim.State.Now.AddDays(-1), Begun = true };
        Assert.True(Rhythm.PeakOn(sim.State, RhythmTests.Ai(sim), r.Peak.Region), "(his peak on in his region)");
        RollTo(sim, helps: true);
        Plan(sim);
        Assert.True(sim.State.Command.Help?.Unasked == true, "helped during his peak");
    }

    // No free group: the occasion passes, nothing said.
    public static void NobodyFreeTheOccasionPasses()
    {
        var (sim, his) = World();
        Outmatching(sim, his);
        sim.AI.AlliedWar.SendHelp = g => sim.Admiralty.FindHelper(g) == null ? 0 : -1;
        Assert.True(sim.Admiralty.FindHelper(his) == null, "(nobody of his sector free and in reach)");
        sim.AI.AlliedWar.SendHelp = sim.Admiralty.SendUnaskedHelp;
        RollTo(sim, helps: true);
        int lines = sim.State.Messages.Count;
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 1 && W(sim).Occasions[0].HelperId == 0 && sim.State.Command.Help == null && sim.State.Messages.Count == lines,
                    "an occasion, nobody sent, nothing said");
    }

    // --- Save, and where it never runs ------------------------------------------------------------------------------------------------

    public static void HelpIsDecidedOnceAndReplaysAcrossASave()
    {
        var (sim, his) = World();
        Helper(sim, his);
        Outmatching(sim, his);
        RollTo(sim, helps: true);
        Plan(sim);
        HelpOccasion o = W(sim).Occasions.Single();
        CampaignState state = sim.State;
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "p9g" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        HelpOccasion k = again.State.Command.Allied.Occasions.Single();
        Assert.True(k.At == o.At && k.Roll == o.Roll && k.Share == o.Share && k.HelperId == o.HelperId && k.ForId == o.ForId && k.PostId == o.PostId && k.Odds == o.Odds,
                    "the occasion and its roll are saved");
        Assert.True(again.State.Command.Help?.Unasked == true && again.State.Command.Help.HelperId == state.Command.Help.HelperId, "the help, unasked, saved");
        // (Both games a Back period on: the same next occasion.)
        double back = Rhythm.Of(state).BackHours;
        Plan(sim, back);
        Plan(again, back);
        string Of(CampaignSim s) => string.Join(";", s.State.Command.Allied.Occasions.Select(x => $"{x.At:MM-dd HH:mm} {x.Roll:R} {x.HelperId}"));
        Assert.True(Of(sim) == Of(again), $"the same occasions after: {Of(sim)} / {Of(again)}");
    }

    public static void AnOlderSaveHasNoUnaskedHelp()
    {
        var (sim, his) = World();
        TaskForce helper = Helper(sim, his);
        sim.State.Command.Help = new GroupHelp { HelperId = helper.Id, ForId = his.Id, Until = sim.State.Now.AddHours(24) };
        CampaignState state = sim.State;
        string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "p9g" });
        string older = System.Text.RegularExpressions.Regex.Replace(json, "\"Unasked\"\\s*:\\s*(true|false)\\s*,?", "");
        older = System.Text.RegularExpressions.Regex.Replace(older, "\"Occasions\"\\s*:\\s*\\[[^\\]]*\\]\\s*,?", "");
        Assert.True(!older.Contains("\"Unasked\"") && !older.Contains("\"Occasions\""), "(the fields taken out)");
        CampaignState loaded = CampaignSave.Read(older, state.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.Command.Help != null && !loaded.Command.Help.Unasked && loaded.Command.Allied.Occasions.Count == 0,
                    $"an older save: asked help, no occasions ({refused})");
    }

    // ((P9) Help never comes unasked where he could not ask: at an air base's post (Admiralty.AsksAt, GroupAskOf's
    // own rule), his task force counted as his there (put under the base for the test, as a group of his post would be), outmatched, the
    // roll a yes: no occasion, no help, and his ask not offered either. Fails with AlliedWar.HelpOnlyWhereHeAsks off (an occasion rolled
    // and help sent at the base's post).)
    public static void NoHelpUnaskedWhereHeCouldNotAsk()
    {
        var (sim, his) = World();
        Helper(sim, his);
        Outmatching(sim, his);
        CommandTree tree = sim.State.Command;
        CommandNode sector = tree.SectorOf(tree.NodeOf(his.Id));
        CommandNode field = tree.Nodes.FirstOrDefault(n => n.Level == CommandLevel.Base && !n.Lost && tree.Superior(n) == sector);
        Assert.True(field != null, "(an air base's post in his sector)");
        Assert.True(Career.SetPlayerNode(sim.State, field, tell: false) == null, $"(his post: {field.Commander})");
        tree.NodeOf(his.Id).ParentId = field.Id;
        Assert.True(Career.Commands(sim.State, his) && AlliedWar.On(sim.State), "(his task force his at the base's post; P9 runs)");
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.NotOffered, "(he could not ask from there)");
        RollTo(sim, helps: true);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 0 && tree.Help == null, $"an air base's post: no help unasked ({W(sim).Occasions.Count} occasions, helper {tree.Help?.HelperId})");
    }

    // The full game for `hours` (every system's step, ten minutes at a time); his own contact is left alone (nobody fights it here; a battle
    // of an allied group's own, the helper's chase among them, the game resolves). Each step: whether
    // the helper is on its Follow of his group, or off it in a chase (its sector's: a chase ends in the Follow again).
    private static (int Steps, int Following, int Chasing) Play(CampaignSim sim, TaskForce helper, TaskForce his, double hours, Func<bool> until = null)
    {
        int steps = 0, following = 0, chasing = 0;
        DateTime end = sim.State.Now.AddHours(hours);
        while (sim.State.Now < end && !(until?.Invoke() ?? false))
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            // ((1.0.4 contact rings, S4) A contact of his commanders' groups with a group of his out in its can-join area waits for his word
            // (CommandBattles.JoinAsked: he could tick it in); he stays out, as the contact screen's STAY OUT does: left to its commanders
            // (CommandBattles.Settle). Before the rings his group, as far off, was outside the old 100 nm core and the commanders settled it
            // by themselves.)
            if (sim.State.PendingEngagement is Engagement waiting && !CommandBattles.PlayersBattle(sim.State, waiting) && CommandBattles.JoinAsked(sim, waiting))
                CommandBattles.Settle(sim, waiting);
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Held = false;
            steps++;
            if (helper.Mission?.Kind == MissionKind.Follow && helper.Mission.TargetId == his.Id)
                following++;
            else if (sim.State.Command.Memory?.TaskOf(helper.Id) != null)
                chasing++;
        }
        return (steps, following, chasing);
    }

    // ((P9: the Career month never sent unasked help) Sent, following and its end, in the full game loop: the
    // helper sent unasked follows his group (a real Follow, closing on him; from its first step on, off it only to chase the enemy near him,
    // its sector's chase, which ends in the Follow again) until its 24 h are up; then it leaves him with its line, back to its
    // sector's work, and his ask is free. And a second game where he is promoted to his sector while it follows: the help runs to its end, the
    // helper now inside his post is his (no line, its job gone), and his ask is still free.)
    // (1.0.1, rankPace) Played with the rank ease off (AlliedWar.RankPaceOn), as this seeded game was written: with a Captain's
    // ease the enemy's arrivals in the full loop differ, and here the helper is gone (sunk or merged) at 17:00, which ends the help early by
    // its own rule (the helper no longer there); that path is not what this test follows.
    public static void AHelperFollowsAndEndsInTheFullGame()
    {
        bool eased = AlliedWar.RankPaceOn;
        AlliedWar.RankPaceOn = false;
        try
        {
            HelperFollowsAndEnds();
        }
        finally
        {
            AlliedWar.RankPaceOn = eased;
        }
    }

    // (1.0.1) The same game with a Captain's ease on: the help is sent and followed, and ends by its own rule,
    // at its time or earlier with the helper gone; which, and why (sunk: none of its hulls afloat; merged: its hulls in another group), told.
    public static void AHelperEndsByItsRulesWithTheEase()
    {
        var (sim, his) = World();
        Assert.True(AlliedWar.RankPaceOn && AlliedWar.RankEase(sim.State) > 0, "(the ease on, a Captain)");
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        TaskForce helper = Helper(sim, his);
        Outmatching(sim, his);
        RollTo(sim, helps: true);
        Plan(sim);
        GroupHelp help = tree.Help;
        Assert.True(help != null && help.Unasked && help.HelperId == helper.Id, $"(sent unasked: {helper.Name})");
        var hulls = helper.Ships.Select(h => h.Id).ToList();
        // (As AHelperFollowsAndEndsInTheFullGame plays it: 6 hours, then on until it ends.)
        Play(sim, helper, his, 6);
        Play(sim, helper, his, 24, () => tree.Help == null);
        bool afloat = state.TaskForces.Contains(helper);
        TaskForce into = afloat ? null : state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => hulls.Contains(h.Id)));
        string how = afloat ? "at its time" : into != null ? $"merged into {into.Name}" : "sunk";
        Console.WriteLine($"    (the help ended {state.Now:dd HH:mm}, until {help.Until:dd HH:mm}: {how})");
        Assert.True(tree.Help == null && (afloat ? state.Now >= help.Until && state.Now <= help.Until.AddHours(1) : state.Now <= help.Until.AddHours(1)),
                    $"ended by its own rule: {how} ({state.Now:dd HH:mm}, until {help.Until:dd HH:mm})");
    }

    private static void HelperFollowsAndEnds()
    {
        foreach (bool promoted in new[] { false, true })
        {
            var (sim, his) = World();
            CampaignState state = sim.State;
            CommandTree tree = state.Command;
            TaskForce helper = Helper(sim, his);
            Outmatching(sim, his);
            RollTo(sim, helps: true);
            Plan(sim);
            GroupHelp help = tree.Help;
            Assert.True(help != null && help.Unasked && help.HelperId == helper.Id, $"(sent unasked: {helper.Name})");
            DateTime noAskBefore = tree.NoHelpBefore;
            double before = GeoPoint.DistanceNm(helper.Position, his.Position);
            int hulls = helper.Ships.Count;
            var (steps, following, chasing) = Play(sim, helper, his, 6);
            double after = GeoPoint.DistanceNm(helper.Position, his.Position);
            // ((Game 0.9 port, package 4) Closing on him, unless its chase's battle cost it a ship and its retreat took it off: a force added
            // to the campaign moves the ids by one and with them that battle's dice (the game resolves an allied group's own battle), and the
            // helper, a destroyer down, is beaten off, a retreat of at most Battles.RetreatMostNm, and is on its Follow again from there.)
            // ((The jump off: the loser sails away instead; a beaten allied group stands down like the enemy's)
            // Beaten in its chase (here Towers sunk, routed), it stands down and sails away as its commander's own task (home to Apra Harbor for a
            // rout, Battles.SailAway), no longer chasing the ship that beat it: before, it chased on and fought it again 3.5 and 4.5 h later.)
            SideAiState memory = tree.Memory;
            bool withdrew = helper.Ships.Count < hulls && memory.Retreated.ContainsKey(helper.Id)
                            && (memory.TaskOf(helper.Id) is ReturnTask or CommandMoveTask || helper.Mission?.Kind == MissionKind.Follow)
                            && !(memory.TaskOf(helper.Id) is CommandChaseTask)
                            // ((1.0.5, A2: "Mostly at sea") With every allied group of the sector at sea the seeded game's battle comes out
                            // otherwise: no ship lost, but damaged past its commander's line, so home for repairs (AiTask.NeedsPort) from its
                            // chase of the enemy near him; that is a withdrawal too.)
                            || memory.TaskOf(helper.Id) is ReturnTask && tree.NodeOf(helper.Id)?.Doing == "returning to port (damaged)";
            Assert.True(tree.Help == help && following + chasing >= steps - 1
                        && (following > 0 && helper.Mission?.Kind == MissionKind.Follow && after < before || withdrew),
                        $"with him for 6 h: on its Follow {following} and chasing the enemy near him or withdrawing {chasing} of {steps} steps, ending on its Follow or withdrawn ({memory.TaskOf(helper.Id)?.Describe(state)}), {before:0} nm to {after:0} nm");
            if (promoted)
            {
                CommandNode sector = tree.SectorOf(tree.NodeOf(his.Id));
                Assert.True(Career.SetPlayerNode(state, sector, tell: false) == null, "(promoted to his sector while it follows)");
                Assert.True(tree.Inside(tree.NodeOf(helper.Id)) && !tree.NodeOf(helper.Id).CarriedOn, "(the helper inside his post now, not carried on)");
            }
            int lines = state.Messages.Count;
            Play(sim, helper, his, 24, () => tree.Help == null);
            // ((1.0.1, the squadron rule for every side) The enemy's squadrons made one a type at the start move the ids, and with them this seeded
            // game's dice: the helper may be gone before its time (sunk or merged), which ends the help by its own rule, as
            // AHelperEndsByItsRulesWithTheEase follows; its end at its time and its line are then not this game's to show.)
            bool gone = !state.TaskForces.Contains(helper);
            Assert.True(tree.Help == null && (gone || state.Now >= help.Until) && state.Now <= help.Until.AddHours(1), $"ended at its time ({state.Now:dd HH:mm}, until {help.Until:dd HH:mm}; the helper {(state.TaskForces.Contains(helper) ? "afloat" : "gone")})");
            Assert.True(tree.NoHelpBefore == noAskBefore, "his ask free after it");
            if (gone)
            {
                Console.WriteLine($"    (game {(promoted ? 2 : 1)}: the helper gone at {state.Now:dd HH:mm}, the help ended by its own rule)");
                continue;
            }
            bool left = state.Messages.Skip(lines).Any(m => m.Text == $"{helper.Name} leaves you and goes back to its sector's work.");
            CommandNode node = tree.NodeOf(helper.Id);
            if (!promoted)
            {
                Assert.True(left && !tree.Inside(node), $"it leaves him with its line ({node.Job}, {node.Doing})");
                // (In a chase as it ends: its sector lets it go once the chase is over, as the asked help's end does.)
                Play(sim, helper, his, 24, () => node.Job?.StartsWith(Admiralty.HelpJob) != true);
                Assert.True(node.Job?.StartsWith(Admiralty.HelpJob) != true, $"back to its sector's work ({node.Job}, {node.Doing})");
            }
            else
                Assert.True(!left && tree.Inside(node) && !tree.Automatic(node) && node.Job == null, $"promoted while it followed: his now, no line ({node.Job})");
        }
    }

    public static void NoHelpAtTheTheatrePostOrInTheatreCommander()
    {
        var (sim, his) = World();
        Helper(sim, his);
        Outmatching(sim, his);
        RollTo(sim, helps: true);
        CommandTree tree = sim.State.Command;
        sim.State.CareerProgress.Rank = 5;
        Assert.True(Career.SetPlayerNode(sim.State, tree.Nodes.First(n => n.Level == CommandLevel.Theatre), tell: false) == null, "(the theatre post)");
        tree.Sync(sim.State);
        Plan(sim);
        Assert.True(W(sim).Occasions.Count == 0 && tree.Help == null, "the theatre post: no help unasked");
        var (tc, histc) = World();
        Outmatching(tc, histc);
        tc.State.Mode = CampaignMode.TheatreCommander;
        RollTo(tc, helps: true);
        Plan(tc);
        Assert.True(W(tc).Occasions.Count == 0 && tc.State.Command.Help == null, "Theatre Commander: none");
    }
}
