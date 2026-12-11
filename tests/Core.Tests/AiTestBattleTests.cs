using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.25, Battle AI overhaul, package G: the Battle AI test battles (Core/Sim/TestBattles) and their report (Core/BattleAI/AiTestLog): every
// scenario resolves in both Pacific campaigns (its classes in the catalogue, its sea point deep, its fields held), is planned through
// Battles.Plan on a copy of the campaign with each of its groups in the battle, and leaves the campaign's own state as it was, a battle's
// result applied to the copy included; the report counts the commanders' lines by the wording of their orders.
internal static class AiTestBattleTests
{
    private static CampaignDefinition _pacific, _red;
    private static NavGrid _nav;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static CampaignDefinition Red => _red ??= CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Pacific.bounds, TestPaths.Heightmap), Pacific.bounds);

    private static CampaignSim NewSim(CampaignDefinition definition)
    {
        var catalog = new FixedCatalog();
        return new CampaignSim(StateFactory.Create(definition, catalog), Nav, catalog);
    }

    private static string Saved(CampaignState state) =>
        CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id, Name = "check", SavedAt = new DateTime(2000, 1, 1) });

    // Every scenario resolves in East Asia 1985 (blue) and Red Tide (red): its classes from the campaign's catalogue, its sea point in
    // the theatre and deep enough for every group, its fields at airfields of their side within the battle's reach (Knevichi's Backfires,
    // a blue field's P-3Cs).
    public static void EveryScenarioResolvesInBothPacificCampaigns()
    {
        // ((Allied battle AI, package 2) Eight with the one that has allies, "allied-action".)
        Assert.True(TestBattles.Scenarios.Count == 8 && TestBattles.Scenarios.Select(s => s.Id).Distinct().Count() == 8, "(eight scenarios, ids apart)");
        foreach (CampaignDefinition definition in new[] { Pacific, Red })
        {
            CampaignSim sim = NewSim(definition);
            foreach (TestScenario scenario in TestBattles.Scenarios)
            {
                TestSetup setup = TestBattles.Resolve(sim.State, Nav, scenario);
                Assert.True(setup.Refused == null, $"{definition.Id} {scenario.Id}: {setup.Refused}");
                Assert.True(Nav.IsNavigable(setup.Anchor) && Nav.DepthM(setup.Anchor) >= scenario.MinDepthM,
                            $"{definition.Id} {scenario.Id}: its sea point {TestBattles.Where(setup.Anchor)} in {Nav.DepthM(setup.Anchor)} m");
                foreach (TestGroup group in scenario.Groups.Where(g => g.Kind != TestGroupKind.Flight))
                {
                    GeoPoint start = setup.StartOf(group);
                    Assert.True(Nav.IsNavigable(start) && Nav.DepthM(start) >= scenario.MinDepthM, $"{scenario.Id} {group.Name} starts in {Nav.DepthM(start)} m");
                    Assert.True(setup.Units[group].Count == (group.Kind == TestGroupKind.Convoy ? group.Merchants : group.Units.Length)
                                && setup.Units[group].All(u => group.Kind == TestGroupKind.Convoy || definition.catalogue.Any(e => e.unit == u && e.side == group.Side)),
                                $"{scenario.Id} {group.Name}: {string.Join(", ", setup.Units[group])}");
                }
                foreach (TestField field in scenario.Fields)
                    Assert.True(setup.Fields.TryGetValue(field, out var at) && sim.State.OwnerOf(at.Field.id) == field.Side
                                && GeoPoint.DistanceNm(BattleFields.PlaceOf(at.Field), setup.Anchor) <= ContactRanges.OpenSea.AirJoinNm,
                                $"{scenario.Id} {field.Name} at a field of {field.Side}'s in reach");
            }
            Assert.True(TestBattles.Resolve(sim.State, Nav, TestBattles.Scenario("carrier-strike")).Fields.Values.Single().Field.id == "knevichi"
                        && TestBattles.Resolve(sim.State, Nav, TestBattles.Scenario("carrier-strike")).Units.Any(u => u.Value.Contains("wp_rkr_kirov") && u.Value.Contains("wp_rkr_slava")),
                        $"{definition.Id}: the Backfires at Knevichi, Kirov and Slava in the SAG");
        }
    }

    // A scenario that can't be staged says why instead of failing: a class the catalogue lacks, a side the campaign hasn't, no sea point in
    // the theatre.
    public static void AScenarioThatCannotBeStagedSaysWhy()
    {
        CampaignSim sim = NewSim(Pacific);
        var unknown = new TestScenario
        {
            Id = "x", Title = "X", Anchors = new[] { new[] { 25.0, 135.0 } },
            Groups = new[]
            {
                new TestGroup { Side = "blue", Name = "A", Units = new[] { new[] { "usn_dd_spruance" } } },
                new TestGroup { Side = "red", Name = "B", Nm = 50, Units = new[] { new[] { "no_such_ship" } } },
            },
        };
        Assert.True(TestBattles.Resolve(sim.State, Nav, unknown).Refused?.Contains("no_such_ship") == true, $"a class it lacks: {TestBattles.Resolve(sim.State, Nav, unknown).Refused}");
        unknown.Groups[1].Units = new[] { new[] { "wp_em_sovremenny" } };
        unknown.Anchors = new[] { new[] { 35.0, 20.0 } };
        Assert.True(TestBattles.Resolve(sim.State, Nav, unknown).Refused?.Contains("outside the theatre") == true, $"no sea point: {TestBattles.Resolve(sim.State, Nav, unknown).Refused}");
        unknown.Groups[1].Side = "green";
        TestBattle battle = TestBattles.Build(sim, unknown, night: false);
        Assert.True(battle.Refused?.Contains("no side \"green\"") == true && battle.Plan == null && battle.Sim == null, $"a side it hasn't: {battle.Refused}");
    }

    // Each scenario is planned through Battles.Plan (and PlaceFields) on a copy of the campaign: every group of it in the battle, on its
    // side (the player's as the campaign's player side), at the hour asked for (local solar time), the battle marked as a test; the
    // campaign's own state is as it was, byte for byte.
    public static void EachScenarioIsPlannedOnACopyOfTheCampaign()
    {
        foreach (CampaignDefinition definition in new[] { Pacific, Red })
        {
            CampaignSim live = NewSim(definition);
            string before = Saved(live.State);
            int i = 0;
            foreach (TestScenario scenario in TestBattles.Scenarios)
            {
                bool night = i++ % 2 == 1;
                TestBattle battle = TestBattles.Build(live, scenario, night);
                Assert.True(battle.Refused == null && battle.Plan != null && !ReferenceEquals(battle.Sim.State, live.State), $"{definition.Id} {scenario.Id}: {battle.Refused}");
                BattlePlan plan = battle.Plan;
                Assert.True(plan.Weather.Special == "" && plan.Weather.SeaState == 2, $"{scenario.Id}: fair weather ({plan.Weather.Describe()})");
                Assert.True(battle.Title.StartsWith("BATTLE AI TEST") && plan.Briefing.Sections[0].Lines[0].StartsWith("THIS IS A TEST BATTLE"), "(marked a test)");
                Assert.True(!battle.Notes.Any(n => n.Contains("LEFT OUT")), $"{scenario.Id}: every group in the battle ({string.Join("; ", battle.Notes)})");
                foreach (TestGroup group in scenario.Groups)
                {
                    List<BattleUnit> units = plan.Units.Where(u => (u.TaskForce?.Name ?? u.Flight?.Name) == group.Name).ToList();
                    int expected = group.Kind == TestGroupKind.Convoy ? group.Merchants : group.Kind == TestGroupKind.Flight ? group.Aircraft : group.Units.Length;
                    Assert.True(units.Count == expected && units.All(u => u.SideId == group.Side), $"{definition.Id} {scenario.Id} {group.Name}: {units.Count} of {expected} in the battle");
                }
                // ((Package L2) A scenario played from the other side: the player's its own PlayerSide, on the copy alone.)
                string player = scenario.PlayerSide ?? live.State.PlayerSideId;
                Assert.True(plan.Engagement.PlayerSideId == player && battle.Sim.State.PlayerSideId == player && plan.Units.Any(u => u.SideId == player)
                            && plan.Units.Any(u => u.SideId == plan.Engagement.EnemySideId), $"{scenario.Id}: both sides, the player's {player}");
                double local = (plan.Engagement.At.TimeOfDay.TotalHours + plan.Engagement.Point.Lon / 15) % 24;
                Assert.True(Math.Abs(local - (night ? TestBattles.NightHour : TestBattles.DayHour)) < 0.01 && plan.Engagement.At > live.State.Now,
                            $"{scenario.Id}: fought at {local:0.0} local ({(night ? "night" : "day")})");
                // Only the scenario's units: nothing of the campaign's at sea or in the air came in.
                var ours = new HashSet<string>(scenario.Groups.Select(g => g.Name));
                Assert.True(plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine).All(u => ours.Contains(u.TaskForce?.Name)),
                            $"{scenario.Id}: no campaign group in it");
                if (scenario.Fields.Length > 0)
                {
                    TestField field = scenario.Fields[0];
                    BattleUnit placed = plan.Units.FirstOrDefault(u => u.Kind == BattleUnitKind.Field && u.SideId == field.Side && u.ParkedIds.Count + plan.Units.Count(s => s.HomeTag == u.Tag) > 0);
                    Assert.True(placed != null, $"{scenario.Id}: the {field.Name}'s field in the battle with its aircraft");
                }
            }
            Assert.True(Saved(live.State) == before, $"{definition.Id}: the campaign's own state unchanged by building the tests");
        }
    }

    // The computer's groups get the campaign tasks that put its commanders to work: the Soviet SAG and the Oscar sent at the carrier (an
    // InterceptTask), the Bear-D shadowing it (a Spot mission: its orbit round the carrier in the plan); in Red Tide the US carrier group
    // is the computer's and sails on.
    public static void TheComputersGroupsAreTaskedForTheTest()
    {
        CampaignSim live = NewSim(Pacific);
        TestBattle battle = TestBattles.Build(live, TestBattles.Scenario("carrier-strike"), night: false);
        CampaignState copy = battle.Sim.State;
        TaskForce carrier = copy.TaskForces.Single(t => t.Name == "Carrier group");
        var tasks = copy.AiSides["red"].Tasks;
        // ((Package H) Two SAGs: the Kirov group and the Sovremenny group.)
        Assert.True(tasks.OfType<DynamicCampaignMod.Core.AI.InterceptTask>().Count(t => t.TargetId == carrier.Id) == 3, $"the two SAGs and the Oscar sent at the carrier ({tasks.Count} tasks)");
        BattleUnit bear = battle.Plan.Units.Single(u => u.Flight?.Name == "Bear-D");
        Assert.True(tasks.OfType<DynamicCampaignMod.Core.AI.AirMissionTask>().Any(t => t.Mission == DynamicCampaignMod.Core.AI.AirMission.Spot && t.TargetId == carrier.Id) && bear.Loop?.Count == 4,
                    "the Bear-D shadows the carrier: its spotter's orbit");

        CampaignSim red = NewSim(Red);
        TestBattle inverted = TestBattles.Build(red, TestBattles.Scenario("carrier-strike"), night: true);
        Assert.True(inverted.Plan.Engagement.PlayerSideId == "red" && inverted.Plan.Units.Where(u => u.TaskForce?.Name == "Carrier group").All(u => u.SideId == "blue")
                    && inverted.Plan.Engagement.EnemySideId == "blue", "Red Tide: the carrier group is the computer's");
    }

    // ((Package L2) "Your Soviet SAG vs a US carrier group", sides swapped for that test only: from East Asia 1985 (blue)
    // the copy's player side is red, the computer's campaign AI given to blue (its carrier group and SSN sent at your SAG), the plan's
    // player red, the US carrier the computer's with its air wing aboard; the live campaign byte for byte as it was, its player still blue.
    // From Red Tide (red already) nothing is swapped.
    public static void TheSwappedTestLeavesTheCampaignAlone()
    {
        TestScenario swapped = TestBattles.Scenario("sag-vs-cvbg");
        CampaignSim live = NewSim(Pacific);
        string before = Saved(live.State);
        TestBattle battle = TestBattles.Build(live, swapped, night: false);
        Assert.True(battle.Refused == null, battle.Refused);
        CampaignState copy = battle.Sim.State;
        Assert.True(copy.PlayerSideId == "red" && live.State.PlayerSideId == "blue" && Saved(live.State) == before, "the copy swapped, the campaign untouched");
        Assert.True(copy.AiSides.ContainsKey("blue") && !copy.AiSides.ContainsKey("red") && live.State.AiSides.ContainsKey("red") && !live.State.AiSides.ContainsKey("blue"),
                    "the computer's AI on blue in the copy alone");
        TaskForce sag = copy.TaskForces.Single(t => t.Name == "Soviet SAG");
        Assert.True(copy.AiSides["blue"].Tasks.OfType<DynamicCampaignMod.Core.AI.InterceptTask>().Count(t => t.TargetId == sag.Id) == 2, "the carrier group and the SSN sent at your SAG");
        BattlePlan plan = battle.Plan;
        Assert.True(plan.Engagement.PlayerSideId == "red" && plan.Engagement.EnemySideId == "blue"
                    && plan.Units.Where(u => u.TaskForce?.Name == "Carrier group").All(u => u.SideId == "blue" && u.Intent == BattleIntent.Attack),
                    "the US carrier group the computer's, on an attack");
        Assert.True(BattlePictures.Commanded(plan).Contains(plan.Units.First(u => u.TaskForce?.Name == "Carrier group").GroupId), "commanded by the battle AI");
        Assert.True(battle.Notes.Any(n => n.Contains("sides swapped")) && plan.Briefing.Sections[0].Lines[1].Contains("Yours: Soviet SAG"), "told");

        CampaignSim red = NewSim(Red);
        string redBefore = Saved(red.State);
        TestBattle native = TestBattles.Build(red, swapped, night: true);
        Assert.True(native.Refused == null && native.Sim.State.PlayerSideId == "red" && !native.Notes.Any(n => n.Contains("sides swapped")) && Saved(red.State) == redBefore,
                    "Red Tide: nothing to swap");
    }

    // ((Package L2) The second test's battle: the Kiev's landing group (the computer's in East Asia 1985) is sent to land at the port of the
    // other side's nearest its sea point, commanded by the battle AI with its beach as its objective; your carrier group south of it.)
    public static void TheLandingTestLandsAtTheNearestPort()
    {
        CampaignSim live = NewSim(Pacific);
        TestBattle battle = TestBattles.Build(live, TestBattles.Scenario("landing-kiev"), night: false);
        Assert.True(battle.Refused == null, battle.Refused);
        CampaignState copy = battle.Sim.State;
        var landing = copy.AiSides["red"].Tasks.OfType<DynamicCampaignMod.Core.AI.InvasionTask>().Single();
        Assert.True(copy.OwnerOf(landing.BaseId) == "blue" && GeoPoint.DistanceNm(copy.Position(copy.Base(landing.BaseId)), battle.Plan.Engagement.Point) <= TestBattles.LandingPortNm,
                    $"its beach a blue port in reach ({landing.BaseId})");
        List<BattleUnit> ships = battle.Plan.Units.Where(u => u.TaskForce?.Name == "Pacific Fleet Landing Group").ToList();
        Assert.True(ships.All(u => u.Intent == BattleIntent.Land) && BattlePictures.Commanded(battle.Plan).Contains(ships[0].GroupId), "landing, commanded");
        GroupObjective objective = BattlePictures.ObjectiveOf(copy, ships[0].TaskForce, landing, landing: true);
        Assert.True(objective?.BaseId == landing.BaseId && objective.Kind == ObjectiveKind.Landing, "its objective its beach");
    }

    // What a scenario says it puts to work is for the side the computer has: in East Asia 1985 the carrier battle tests
    // the Soviet salvos and Backfires, not the carrier's decks (yours); in Red Tide the US carrier's decks. The briefing says the same.
    public static void TheTextsFollowTheComputersSide()
    {
        TestScenario carrier = TestBattles.Scenario("carrier-strike");
        var (blue, _) = TestBattles.TextsFor(NewSim(Pacific).State, carrier);
        var (red, _) = TestBattles.TextsFor(NewSim(Red).State, carrier);
        Assert.True(blue.Contains("Backfires") && !blue.Contains("decks") && red.Contains("carrier's decks"), $"by the computer's side: {blue} / {red}");
        TestBattle battle = TestBattles.Build(NewSim(Red), carrier, night: false);
        Assert.True(battle.Plan.Briefing.Sections.Single(s => s.Title == "MISSION").Lines[0].Contains("carrier's decks"), "the briefing alike");
        Assert.True(TestBattles.Scenarios.All(s => s.Exercises != null && s.Watch != null), "(every scenario has its texts)");
    }

    // The autosave before a test is in one fixed slot out of the autosaves' rotation: three tests leave one save of
    // it, never counted among the kept autosaves nor pruned, and the player's earlier dailies stay; as ordinary autosaves, three tests
    // would have pushed the three dailies out.
    public static void TestAutosavesStayOutOfTheRotation()
    {
        var dailies = new[] { ("autosave-19850603-0000", true, (string)null), ("autosave-19850602-0000", true, null), ("autosave-19850601-0000", true, null) };
        // Three tests: one slot, written over.
        var slots = new HashSet<string> { SaveSlots.AiTestSlot, SaveSlots.AiTestSlot, SaveSlots.AiTestSlot };
        Assert.True(slots.Count == 1 && SaveSlots.AiTestSlot.StartsWith(SaveSlots.AutoPrefix), "(one fixed slot)");
        var folder = new[] { (SaveSlots.AiTestSlot, true, SaveSlots.AiTestNote) }.Concat(dailies).ToList();
        var pruned = SaveSlots.Pruned(folder, s => s.Item2, s => s.Item3 == "battle", s => SaveSlots.OutOfRotation(s.Item3), 3);
        Assert.True(pruned.Count == 0, $"the test's save and the three dailies kept ({string.Join(", ", pruned.Select(p => p.Item1))})");
        var asBefore = Enumerable.Range(1, 3).Select(i => ($"autosave-19850603-12{i}0", true, (string)null)).Concat(dailies).ToList();
        Assert.True(SaveSlots.Pruned(asBefore, s => s.Item2, s => s.Item3 == "battle", s => false, 3).Count == 3, "(in the rotation, three tests pushed the dailies out)");
        // A fourth daily later: only the oldest daily goes, the test's save stays.
        var later = new[] { ("autosave-19850604-0000", true, (string)null) }.Concat(folder).ToList();
        List<(string, bool, string)> gone = SaveSlots.Pruned(later, s => s.Item2, s => s.Item3 == "battle", s => SaveSlots.OutOfRotation(s.Item3), 3);
        Assert.True(gone.Count == 1 && gone[0].Item1 == "autosave-19850601-0000", "a new daily pushes out only the oldest daily");
    }

    // The test's result is thrown away with its copy: a battle's result applied to the copy (every unit of the player's destroyed, an hour
    // fought) changes the copy, never the campaign's own state.
    public static void ATestBattlesResultNeverReachesTheCampaign()
    {
        CampaignSim live = NewSim(Pacific);
        string before = Saved(live.State);
        int renown = live.State.RenownOf(live.State.PlayerSideId), ships = live.State.TaskForces.Sum(t => t.Ships.Count), reports = live.State.Reports.Count;
        TestBattle battle = TestBattles.Build(live, TestBattles.Scenario("surface-action"), night: false);
        BattlePlan plan = battle.Plan;
        var destroyed = new HashSet<string>(plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId && u.Kind == BattleUnitKind.Ship).Select(u => u.Tag));
        var alive = plan.Units.Where(u => !destroyed.Contains(u.Tag)).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().Position);
        string copyBefore = Saved(battle.Sim.State);
        BattleExit.Leave(battle.Sim, plan, new BattleExit.Readback { Hours = 1, Alive = alive, Destroyed = destroyed });
        Assert.True(Saved(battle.Sim.State) != copyBefore && battle.Sim.State.PendingEngagement == null, "(the result applied to the copy)");
        Assert.True(Saved(live.State) == before && live.State.RenownOf(live.State.PlayerSideId) == renown && live.State.TaskForces.Sum(t => t.Ships.Count) == ships
                    && live.State.PendingEngagement == null && live.State.Reports.Count == reports,
                    "the campaign's own state unchanged: no losses, renown, reports");
    }

    // (Allied battle AI, package 1) A test battle run from a Career campaign never has allied units. The copy keeps
    // Career and the post; the scenario's groups are in no command tree (another commander's, by the campaign's rule) while a field of
    // the post within reach is the player's: without the test's own rule (BattlePlan.TestBattle) the tester's own ships would sail as an
    // allied side. None is marked as it is built, nor as its mission is written (BattleSides.Settle marks again from the copy). The
    // campaign's own state is left as it was.
    public static void ATestBattleFromACareerCampaignHasNoAllies()
    {
        // (The fields a test battle brings in, to give the player a post that holds one: found on a campaign of its own.)
        TestScenario scenario = null;
        string field = null;
        foreach (TestScenario candidate in TestBattles.Scenarios.Where(s => s.PlayerSide == null || s.PlayerSide == "blue"))
        {
            CampaignSim probe = NewSim(Pacific);
            probe.State.Command.Sync(probe.State);
            TestBattle first = TestBattles.Build(probe, candidate, night: false);
            field = first.Plan?.Units.Where(u => u.Kind == BattleUnitKind.Field && u.SideId == first.Plan.Engagement.PlayerSideId)
                .Select(u => u.BaseId).FirstOrDefault(b => probe.State.Command.NodeOfBase(b) is CommandNode n && probe.State.Command.SectorOf(n) != null);
            if (field != null)
            {
                scenario = candidate;
                break;
            }
        }
        Assert.True(scenario != null, "(a scenario with a field of ours in reach that has a place in the command tree)");

        CampaignSim live = NewSim(Pacific);
        live.State.Mode = CampaignMode.Career;
        live.State.Command.Sync(live.State);
        CommandTree tree = live.State.Command;
        string refused = Career.SetPlayerNode(live.State, tree.SectorOf(tree.NodeOfBase(field)));
        Assert.True(refused == null, refused);
        string before = Saved(live.State);
        TestBattle battle = TestBattles.Build(live, scenario, night: false);
        Assert.True(battle.Refused == null, battle.Refused);
        BattlePlan plan = battle.Plan;
        CampaignState copy = battle.Sim.State;
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId).ToList();
        Assert.True(Career.On(copy) && copy.Command.HasPost, "(the copy keeps Career and the post)");
        Assert.True(ours.Any(u => u.Kind == BattleUnitKind.Field && Career.CommandsBase(copy, u.BaseId)) && ours.Any(u => u.TaskForce != null && !Career.Commands(copy, u.TaskForce)),
                    "(a field of the post in reach, the scenario's own ships in no command)");
        Assert.True(plan.TestBattle && plan.Units.All(u => !u.Allied), $"no unit marked ({plan.Units.Count(u => u.Allied)} are)");
        Assert.True(!BattleSides.Settle(battle.Sim, plan, battleAi: true, gameHasSides: () => true).Allied && !BattleSides.HasAllies(plan), "nor as its mission is written");
        Assert.True(Saved(live.State) == before && Career.On(live.State) && live.State.Command.HasPost, "the campaign's own state as it was, Career and the post");
        // (The same units in a campaign battle's plan would be: the rule is the test's alone.)
        plan.TestBattle = false;
        BattleSides.Mark(copy, plan);
        Assert.True(BattleSides.HasAllies(plan), "(a campaign battle's plan of these units would have allies)");
    }

    // (Allied battle AI, package 2) The one test battle with allies ("allied-action"): its two groups marked Allied by the scenario
    // itself are the allied side's, in both Pacific campaigns and whatever the campaign's mode (no Career needed, none of its command
    // tree read); the tester's own destroyers and the enemy's group are not; a carrier's aircraft would go with her. Settled for its
    // mission (BattleSides.Settle, the session's one call) it has an allied side whose two groups have their battle orders and are
    // among the groups the battle AI drives; with the Battle AI off, or on a game without named sides, they are the tester's. Every
    // other scenario has no ally, as before; nor has this one played from the other side.
    public static void TheAlliedScenarioMarksItsOwnAllies()
    {
        TestScenario scenario = TestBattles.Scenario("allied-action");
        Assert.True(scenario != null && scenario.PlayerSide == "blue" && scenario.Groups.Count(g => g.Allied) == 2 && scenario.Groups.Count(g => g.Side == "blue" && !g.Allied) == 1
                    && scenario.Groups.Count(g => g.Side == "red") == 1, "(a group of the tester's own, two allied ones, one of the enemy's)");
        foreach (CampaignDefinition definition in new[] { Pacific, Red })
        {
            CampaignSim live = NewSim(definition);
            string before = Saved(live.State);
            TestBattle battle = TestBattles.Build(live, scenario, night: false);
            Assert.True(battle.Refused == null && battle.Plan != null, $"{definition.Id}: {battle.Refused}");
            BattlePlan plan = battle.Plan;
            var allied = new HashSet<string>(scenario.Groups.Where(g => g.Allied).Select(g => g.Name));
            Assert.True(plan.TestBattle && plan.TestAllies != null && plan.TestAllies.Count == 2, $"{definition.Id}: the plan's own switch ({plan.TestAllies?.Count})");
            List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce != null).ToList();
            Assert.True(ships.Where(u => allied.Contains(u.TaskForce.Name)).All(u => u.Allied && u.SideId == "blue") && ships.Count(u => u.Allied) == 7,
                        $"{definition.Id}: the two allied groups' 7 ships marked ({ships.Count(u => u.Allied)})");
            Assert.True(ships.Where(u => u.TaskForce.Name == "Destroyer division").All(u => !u.Allied && u.SideId == "blue") && plan.Units.Where(u => u.SideId == "red").All(u => !u.Allied),
                        $"{definition.Id}: the tester's own destroyers and the enemy's units not");
            Assert.True(plan.Units.Where(u => u.Allied).All(u => u.TaskForce != null && allied.Contains(u.TaskForce.Name)), $"{definition.Id}: nothing else marked");
            Assert.True(battle.Notes.Any(n => n.StartsWith("allies for this test only: Allied cruiser group, Allied carrier group"))
                        && battle.Notes.Any(n => n.StartsWith("Allied carrier group (an ally's, hold)")) && battle.Notes.Any(n => n.StartsWith("Destroyer division (yours, transit)")),
                        $"{definition.Id}: told in its notes ({string.Join("; ", battle.Notes)})");
            Assert.True(plan.Briefing.Sections[0].Lines[1].Contains("Yours: Destroyer division. Under other commanders, fighting beside you in this battle: Allied cruiser group, Allied carrier group."),
                        $"{definition.Id}: and in its briefing ({plan.Briefing.Sections[0].Lines[1]})");

            // Settled for its mission, as the session does: an allied side, its groups on their battle orders and among those driven.
            BattleSides.Settled settled = BattleSides.Settle(battle.Sim, plan, battleAi: true, gameHasSides: () => true);
            Assert.True(settled.Allied && settled.Units == plan.Units.Count(u => u.Allied) && settled.Orders.Count == 2, $"{definition.Id}: an allied side of {settled.Units} units, {settled.Orders.Count} groups' orders");
            Assert.True(settled.Orders.Any(o => o.StartsWith("Allied cruiser group: ") && o.Contains("mission Hunt")) && settled.Orders.Any(o => o.StartsWith("Allied carrier group: ") && o.Contains("mission Patrol")),
                        $"{definition.Id}: from their missions ({string.Join(" | ", settled.Orders)})");
            HashSet<int> commanded = BattlePictures.Commanded(plan);
            Assert.True(ships.Where(u => u.Allied).All(u => u.Intent != null && commanded.Contains(u.GroupId))
                        && ships.Where(u => u.TaskForce.Name == "Destroyer division").All(u => !commanded.Contains(u.GroupId)),
                        $"{definition.Id}: the allied groups are the battle AI's to drive, the tester's own never");
            string key = BattleSides.AlliedKey("blue");
            Assert.True(ships.Where(u => u.Allied).All(u => BattleSides.KeyOf(u) == key) && ships.Where(u => u.TaskForce.Name == "Destroyer division").All(u => BattleSides.KeyOf(u) == "blue"),
                        $"{definition.Id}: under the allied key");
            // The Battle AI off, or a game without named sides: no allied side, every unit the tester's; settled again with them: back.
            Assert.True(!BattleSides.Settle(battle.Sim, plan, battleAi: false, gameHasSides: () => true).Allied && !BattleSides.HasAllies(plan)
                        && plan.Units.Where(u => u.SideId == "blue").All(u => u.Intent == null), $"{definition.Id}: the Battle AI off: the tester's, no AI orders");
            Assert.True(!BattleSides.Settle(battle.Sim, plan, battleAi: true, gameHasSides: () => false).Allied && !BattleSides.HasAllies(plan), $"{definition.Id}: no named sides: the tester's");
            Assert.True(BattleSides.Settle(battle.Sim, plan, battleAi: true, gameHasSides: () => true).Allied && plan.Units.Count(u => u.Allied) == 7, $"{definition.Id}: settled again: allied again");
            Assert.True(Saved(live.State) == before, $"{definition.Id}: the campaign's own state as it was");
        }

        // Every other scenario: no ally named, none marked, none as its mission is settled.
        CampaignSim sim = NewSim(Pacific);
        foreach (TestScenario other in TestBattles.Scenarios.Concat(TestBattles.Specials).Where(s => s.Id != "allied-action"))
        {
            Assert.True(other.Groups.All(g => !g.Allied), $"{other.Id}: names no ally");
            TestBattle battle = TestBattles.Build(sim, other, night: false);
            if (battle.Plan == null)
                continue;
            Assert.True(battle.Plan.TestBattle && battle.Plan.TestAllies == null && battle.Plan.Units.All(u => !u.Allied), $"{other.Id}: none marked");
            Assert.True(!BattleSides.Settle(battle.Sim, battle.Plan, battleAi: true, gameHasSides: () => true).Allied, $"{other.Id}: none as its mission is written");
        }
        // Played from the other side (the auto-resolve menu's swap), its blue groups are the computer's: no ally.
        TestBattle swapped = TestBattles.Build(NewSim(Pacific), scenario.WithPlayer("red"), night: false);
        Assert.True(swapped.Refused == null && swapped.Plan.TestAllies == null && swapped.Plan.Units.All(u => !u.Allied)
                    && !BattleSides.Settle(swapped.Sim, swapped.Plan, battleAi: true, gameHasSides: () => true).Allied, $"played as red: no ally ({swapped.Refused})");
    }

    // The report counts each commander's lines by the wording of its orders (their own Describe, logged as the Game layer logs them), its
    // salvos' sizes and arrival spread, and its fallbacks and the orders the game did not take; other lines of the mod are kept, not counted.
    public static void TheReportCountsTheCommandersLines()
    {
        var log = new AiTestLog();
        void Info(string text) => log.Add(AiLogLevel.Info, text);
        Info("Battle AI: the new commander drives 2 surface group(s) of the computer, a look every 30 s.");
        Info("Battle AI: 3 min: " + new PostureOrder { GroupName = "Kirov group", Doctrine = "Soviet", From = Posture.Transit, To = Posture.Close, Reason = "odds 2.1" }.Describe() + ".");
        Info("Battle AI: 9 min: " + new PostureOrder { GroupName = "Kirov group", Doctrine = "Soviet", From = Posture.Close, To = Posture.Withdraw, Reason = "odds 0.4" }.Describe() + ".");
        Info("Battle AI: 9 min: " + new WithdrawOrder { GroupName = "Kirov group", Telegraph = 5, Reason = "beaten" }.Describe() + ".");
        Info("Battle AI: 4 min: " + new DefensiveTurnOrder { GroupName = "Carrier group", CourseDeg = 90, ThreatDeg = 40, Reason = "missiles" }.Describe() + ".");
        var salvo = new SalvoOrder { Number = 1, Doctrine = "Soviet", TargetName = "Kitty Hawk", Rounds = 12, Needed = 10, ArrivalMinutes = 14.5, Reason = "massed" };
        salvo.Shots.Add(new SalvoShot { ShooterName = "Kirov", Rounds = 8, Ammo = "P-700", LaunchAtMinutes = 6, RangeNm = 200 });
        salvo.Shots.Add(new SalvoShot { ShooterName = "Slava", Rounds = 4, Ammo = "P-500", LaunchAtMinutes = 7, RangeNm = 180 });
        Info("Battle AI: 5 min: " + salvo.Describe() + ".");
        var now = new SalvoOrder { Number = 2, Doctrine = "Soviet", TargetName = "Kitty Hawk", Rounds = 6, Needed = 6, Now = true, Reason = "urgent" };
        now.Shots.Add(new SalvoShot { ShooterName = "Oscar", Rounds = 6, Ammo = "P-700", FlightSeconds = 600, RippleSeconds = 60, RangeNm = 150 });
        Info("Battle AI: 5 min: " + now.Describe() + ".");
        Info("Battle AI: 6.0 min: salvo 1 on Kitty Hawk: Kirov fires 8 P-700, its track 0.5 min old.");
        Info("Battle AI: 7.0 min: salvo 1 on Kitty Hawk: Slava fires 4 P-500, its track 0.5 min old.");
        var strike = new StrikeOrder { Number = 1, Doctrine = "Soviet", TargetName = "Kitty Hawk", Strikers = 8, Loadout = "AntiShip", Missile = true, Missiles = 16, Reason = "spotted" };
        strike.Types.Add("Tu-22M2");
        strike.DeckNames.Add("Knevichi");
        Info("Battle AI: 10 min: air: " + strike.Describe() + ".");
        Info("Battle AI: 12 min: air: " + new StrikeAbortOrder { Number = 1, TargetName = "Kitty Hawk", Reason = "its target gone" }.Describe() + ".");
        Info("Battle AI: 1 min: air: " + new CapOrder { DeckName = "Kitty Hawk", RadiusNm = 60, BearingDeg = 320, Reason = "threat bearing" }.Describe() + ".");
        Info("Battle AI: 1 min: air: " + new DeckLaunchOrder { DeckName = "Kitty Hawk", Type = "E-2C", Loadout = "AEW", Task = DeckTask.Aew, Count = 1, Reason = "station" }.Describe() + ".");
        var relief = new DeckLaunchOrder { DeckName = "Kitty Hawk", Type = "F-14A", Loadout = "AirToAir", Task = DeckTask.Cap, Count = 2, Reason = "fuel" };
        relief.Relieves.Add("ac1");
        Info("Battle AI: 50 min: air: " + relief.Describe() + ".");
        Info("Battle AI: 20 min: air: " + new ScrambleOrder { DeckName = "Kitty Hawk", Count = 2, Reason = "raid" }.Describe() + "; 2 were on deck.");
        Info("Battle AI: 21 min: air: " + new DeckLaunchOrder { DeckName = "Kitty Hawk", Type = "F-14A", Loadout = "AirToAir", Task = DeckTask.Cap, Count = 2, Reason = "x" }.Describe() + "; the deck refused it (its magazine or squadron short), tried again each look (not logged again).");
        Info("Battle AI: 2 min: " + new SubPostureOrder { Name = "Oscar", Doctrine = "Soviet", From = SubPosture.Patrol, To = SubPosture.Approach, Reason = "contact" }.Describe() + ".");
        Info("Battle AI: 30 min: " + new TorpedoOrder { Name = "Kilo 1", Shots = 2, Ammo = "53-65K", TargetName = "Convoy", RangeNm = 4.2, Reason = "in range" }.Describe() + ".");
        Info("Battle AI: 31 min: " + new HuntNote { Text = "hunt 1 (US) on a submarine contact at 28.1N 136.9E, live" }.Describe() + ".");
        Info("Battle AI: 32 min: " + new AswLaunchOrder { Helo = true, Type = "SH-3H", Loadout = "ASW", DeckName = "Spruance", Hunt = 1, Reason = "datum" }.Describe() + ".");
        Info("Battle AI: 60 min: " + new HuntNote { Text = "hunt 1 on a submarine contact over", Reason = "cold for 30 min" }.Describe() + ".");
        log.Add(AiLogLevel.Warning, "Battle AI: the deck plan failed; the decks are the game's own again (its AEW, CAP, interceptor and patrol launches; 0 launch(es) of the commander's still on deck aborted).");
        log.Add(AiLogLevel.Info, "Battle: 12 units, mission x.ini.");

        Assert.True(log.Count(AiTestLog.Surface, "groups taken by the commander") == 1 && log.Count(AiTestLog.Surface, "postures changed") == 2
                    && log.Count(AiTestLog.Surface, "withdrawals") == 1 && log.Count(AiTestLog.Surface, "defensive turns") == 1, "surface: taken, 2 postures, a withdrawal, a turn");
        Assert.True(log.Count(AiTestLog.Salvos, "salvos planned") == 2 && log.Count(AiTestLog.Salvos, "shots fired") == 2 && log.MissilesFired == 12,
                    $"salvos: 2 planned, 2 shots of 12 missiles ({log.MissilesFired})");
        string salvos = log.Summary().Single(s => s.Heading.StartsWith(AiTestLog.Salvos)).Lines.Last();
        Assert.True(salvos.Contains("sizes 6-12 missiles") && salvos.Contains("spread 0.0-1.0 min"), $"salvo sizes and spread: {salvos}");
        Assert.True(log.Count(AiTestLog.Air, "strikes launched") == 1 && log.Count(AiTestLog.Air, "strikes called back") == 1 && log.Count(AiTestLog.Air, "CAP stations set") == 1,
                    "air: a strike launched and called back, a CAP station");
        Assert.True(log.Count(AiTestLog.Decks, "AEW launches") == 1 && log.Count(AiTestLog.Decks, "CAP launches") == 2 && log.Count(AiTestLog.Decks, "reliefs on station") == 1
                    && log.Count(AiTestLog.Decks, "scrambles") == 1, "decks: an AEW, two CAP launches (one a relief), a scramble");
        Assert.True(log.Count(AiTestLog.Subs, "postures changed") == 1 && log.Count(AiTestLog.Subs, "torpedo shots fired") == 1, "subs: a posture, a shot");
        Assert.True(log.Count(AiTestLog.Asw, "hunts started") == 1 && log.Count(AiTestLog.Asw, "aircraft launched for hunts") == 1 && log.Count(AiTestLog.Asw, "hunts over (given up or done)") == 1,
                    "ASW: a hunt started, a helicopter, the hunt over");
        Assert.True(log.Count(AiTestLog.Problems, "commanders handed back to the game") == 1 && log.Count(AiTestLog.Problems, "orders the game did not take (tried again)") == 1
                    && log.ProblemLines.Count == 2, "a fallback and a refused launch");
        Assert.True(log.BattleAiLines == 22 && log.Lines.Count == 23 && log.Last.Count == 22 && log.LinesOf(AiTestLog.Other) == 0,
                    $"every line kept, the Battle AI's counted ({log.BattleAiLines}, {log.Lines.Count}, other {log.LinesOf(AiTestLog.Other)})");
        AiTestReport report = AiTestReport.Of("T", new[] { "h" }, log);
        string file = report.FileText(log);
        Assert.True(file.Contains("Battle: 12 units") && file.Contains(AiTestLog.Decks) && report.Sections.Count >= 6, "the file holds the tally and every line");
        // Capped: past KeptLines, counted, not kept.
        var big = new AiTestLog();
        for (int i = 0; i < AiTestLog.KeptLines + 5; i++)
            big.Add(AiLogLevel.Info, $"Battle AI: {i} min: Kirov group: telegraph 3 (x).");
        Assert.True(big.Lines.Count == AiTestLog.KeptLines && big.Dropped == 5 && big.Last.Count == AiTestLog.LastLines && big.Count(AiTestLog.Surface, "speed changes") == AiTestLog.KeptLines + 5,
                    "capped: the rest counted, not kept");
        Assert.True(report.Alerts.Count == 0 && !file.Contains("!!!"), "a battle the battle AI commanded throughout: no alert");
    }

    // (0.25.0, the battle AI's first test: a session of tests ran the classic AI, told in the log alone) A test battle that ran the classic
    // AI, and each part of the battle AI handed back to the game's own in it, come first in the report and in its file, in the Game layer's
    // own wording (BattleSession.NoteClassic, WriteMission, HandedBack).
    public static void AClassicOrFallenBackBattleIsReportedFirst()
    {
        var classic = new AiTestLog();
        classic.Add(AiLogLevel.Warning, $"{AiTestLog.UnavailableLine} (the game has no ObjectBase._geoPosition); this battle uses the classic AI.");
        classic.Add(AiLogLevel.Info, $"{AiTestLog.ClassicLine} (scripted orders and triggers), the Battle AI option on but unavailable (no ObjectBase._geoPosition).");
        classic.Add(AiLogLevel.Info, "Battle: 12 units, mission x.ini.");
        AiTestReport report = AiTestReport.Of("T", new[] { "h" }, classic);
        Assert.True(classic.RanClassic && report.Alerts.Count == 1
                    && report.Alerts[0] == "This battle ran the CLASSIC AI: the battle AI is unavailable with this game version (the game has no ObjectBase._geoPosition). Nothing below tests the battle AI.",
                    $"the classic battle and why: {string.Join(" | ", report.Alerts)}");
        string[] lines = report.FileText(classic).Split('\n');
        Assert.True(lines[0].Trim() == "T" && lines[1].StartsWith("!!! This battle ran the CLASSIC AI: ") && lines[2].Trim() == "h", "the file: the alert right under the title, before the heading");
        // (The classic battle with no reason logged still told.)
        var plain = new AiTestLog();
        plain.Add(AiLogLevel.Info, $"{AiTestLog.ClassicLine} (scripted orders and triggers).");
        Assert.True(AiTestReport.Of("T", new string[0], plain).Alerts.Single().StartsWith("This battle ran the CLASSIC AI: the battle AI did not command it"), "no reason: still told");
        // Fallbacks in the battle, each in its order; a part a wider release took along (the Game layer's AlongMarker) folded into its alert.
        var fell = new AiTestLog();
        fell.Add(AiLogLevel.Info, "Battle: the new battle AI commands 2 of the computer's surface groups (their charges and withdrawals its own).");
        fell.Add(AiLogLevel.Warning, $"{AiTestLog.HandedBackLine}its air operations (its air operations failed).");
        fell.Add(AiLogLevel.Warning, $"{AiTestLog.HandedBackLine}its carrier ops (its air operations failed){AiTestLog.AlongMarker}its air operations].");
        fell.Add(AiLogLevel.Warning, $"{AiTestLog.HandedBackLine}its submarines (its submarines failed).");
        AiTestReport fellReport = AiTestReport.Of("T", new[] { "h" }, fell);
        Assert.True(!fell.RanClassic && fellReport.Alerts.Count == 2
                    && fellReport.Alerts[0] == "The battle AI FELL BACK in this battle: its air operations (its air operations failed), taking along its carrier ops, handed back to the game's own AI from then on."
                    && fellReport.Alerts[1].Contains("its submarines (its submarines failed)"), $"each fallback, in order: {string.Join(" | ", fellReport.Alerts)}");
        Assert.True(fell.Count(AiTestLog.Problems, "commanders handed back to the game") == 3, "still counted among the fallbacks");
        // The commander's own fallback: one alert, all it took along named (its air's decks too, along with the whole battle).
        var whole = new AiTestLog();
        string all = "the whole battle (surface groups, salvos, air, submarines, ASW)";
        whole.Add(AiLogLevel.Warning, $"{AiTestLog.HandedBackLine}{all} (the commander failed).");
        foreach (string part in new[] { "its air operations", "its carrier ops", "its submarines", "its ASW" })
            whole.Add(AiLogLevel.Warning, $"{AiTestLog.HandedBackLine}{part} (the commander fell back (the commander failed)){AiTestLog.AlongMarker}{all}].");
        Assert.True(AiTestReport.Of("T", new string[0], whole).Alerts.Single()
                    == $"The battle AI FELL BACK in this battle: {all} (the commander failed), taking along its air operations, its carrier ops, its submarines, its ASW, handed back to the game's own AI from then on.",
                    $"one alert: {string.Join(" | ", AiTestReport.Of("T", new string[0], whole).Alerts)}");
    }
}
