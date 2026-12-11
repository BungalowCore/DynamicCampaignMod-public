using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, C2) Sim/AlliedSuccesses: each success kind said once, the 3 h line and the
// joined line, nothing said twice where a line exists, the list kept 3 days and saved, the fog, never his own groups; AdmiraltyHeld's "no landing
// group to retake" told once a base, one line a fleet and round, B6's planning line when a landing group is back. And the real maps' figures.
internal static class AlliedSuccessTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // Career with Pacific 1985's fleets and sectors, fog on, red's AI asleep and nothing of red's at sea; his post DESRON 15 (on Manual); Escort
    // Flotilla 3 at sea, another commander's; Frunze Group at sea 10 nm from it.
    private static CampaignSim World(bool lanes = false, bool career = true)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.fogOfWar = true;
            c.ground.lift["wp_bdk_ivan_rogov"] = 2;
            c.ground.lift["wp_bdk_ropucha"] = 2;
            if (lanes)
            {
                c.Base("yokosuka").depot = true;
                c.Base("sovetskaya_gavan").depot = true;
            }
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.NextOperation = sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        if (career)
            sim.State.Mode = CampaignMode.Career;
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        foreach (CommandNode fleet in tree.Fleets)
            fleet.NextOperation = sim.State.Now.AddDays(30);
        if (career)
            Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(Group(sim, "DESRON 15").Id), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        if (lanes)
            sim.Lanes.Update();
        AtSea(sim, Group(sim, "Escort Flotilla 3"), OpenSea);
        AtSea(sim, Group(sim, "Frunze Group"), GeoPoint.Offset(OpenSea, 90, 10));
        sim.State.IntelOf("blue").Contacts.Clear();
        // (The world's own lines, his post's among them, out of the way: Said reads what comes after.)
        sim.State.Messages.Clear();
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static void AtSea(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        sim.Orders.Sortie(t);
        t.PortId = null;
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    private static Engagement Contact(CampaignSim sim, params Mover[] movers)
    {
        var engagement = new Engagement { Id = sim.State.NextId(), Point = movers[0].Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.AddRange(movers);
        return engagement;
    }

    private static void Held(CampaignSim sim, TaskForce enemy, bool identified) =>
        sim.State.IntelOf("blue").Contacts[enemy.Id] = new Contact { MoverId = enemy.Id, Kind = ContactKind.Surface, Position = enemy.Position, LastSeen = sim.State.Now, Count = enemy.Ships.Count, Identified = identified };

    private static List<string> Said(CampaignSim sim) => sim.State.Messages.Where(m => m.SideId == "blue" && m.Kind == MessageKind.Fleet).Select(m => m.Text).ToList();

    private static void NoEnemyNamed(CampaignSim sim, IEnumerable<string> lines)
    {
        List<string> red = sim.State.TaskForces.Where(t => t.SideId == "red").Select(t => t.Name).ToList();
        foreach (string line in lines)
            Assert.True(!red.Any(line.Contains), $"no enemy named: {line}");
    }

    private static string Fleet(CampaignSim sim, TaskForce t) => sim.State.Command.FleetOf(sim.State.Command.NodeOf(t.Id)).Commander;

    private static string Kind(CampaignSim sim, Hull hull) =>
        UnitCategories.OfShip(hull.UnitIni, sim.Catalog.Ship(hull.UnitIni)?.TypeAbbr, sim.State.Definition.replenishment.ContainsKey(hull.UnitIni)) switch
        {
            "Cruisers" => "cruiser ", "Destroyers" => "destroyer ", "Frigates and corvettes" => "frigate ", "Amphibious" => "landing ship ", "Submarines" => "submarine ",
            "Battleships" => "battleship ", "Carriers" => "carrier ", _ => "",
        };

    // --- Each kind said once ---------------------------------------------------------------------------------------------------------

    // A battle of another command's group, as its commanders' settlement reads it (the outcome given here): ships sunk and damaged (counted
    // under the fog, named once identified), an enemy group driven off, a raid met, a landing turned back, a lane's raider sunk; each said once at
    // once, recorded with its counts and place; no red group named while his side does not hold it.
    public static void EachBattleKindIsSaidOnce()
    {
        string Run(Action<CampaignSim, TaskForce, TaskForce, AlliedSuccesses.Fight> shape, Func<CampaignSim, Engagement> contact = null, bool lanes = false, Action<CampaignSim> before = null)
        {
            CampaignSim sim = World(lanes);
            TaskForce ours = Group(sim, "Escort Flotilla 3"), frunze = Group(sim, "Frunze Group");
            before?.Invoke(sim);
            Engagement engagement = contact?.Invoke(sim) ?? Contact(sim, ours, frunze);
            AlliedSuccesses.Fight fight = AlliedSuccesses.Before(sim, engagement, null, null);
            Assert.True(fight != null && (fight.Ours.Contains(ours) || fight.OurFlights.Count > 0), "(another command's group or a base's flight read as its commanders')");
            shape(sim, ours, frunze, fight);
            AlliedSuccesses.After(sim, engagement, fight, new List<BattleReport>(), his: false);
            List<string> lines = Said(sim);
            Assert.True(lines.Count == 1 && sim.State.AlliedSuccesses.Count == 1 && sim.State.AlliedSuccesses[0].Text == lines[0] && sim.State.AlliedSuccesses[0].SaidAt == sim.State.Now,
                $"said once, recorded: {string.Join(" | ", lines)}");
            AlliedSuccesses.Step(sim.State);
            Assert.True(Said(sim).Count == 1, "not again");
            Console.WriteLine($"    SUCCESS LINE: {lines[0]}");
            return lines[0];
        }

        // (Sea, under the fog: counted, "a reported contact".)
        string sea = Run((sim, ours, frunze, fight) =>
        {
            fight.Sunk.Add((frunze.Ships[0], frunze));
            fight.Damaged.Add((frunze.Ships[1], frunze));
        });
        Assert.True(sea.EndsWith(": Escort Flotilla 3 engaged a reported contact, 1 ship sunk, 1 damaged."), sea);
        // (Held, identified: the ships named.)
        CampaignSim namedSim = null;
        string named = Run((sim, ours, frunze, fight) =>
        {
            namedSim = sim;
            fight.Damaged.Add((frunze.Ships[0], frunze));
        }, before: sim => Held(sim, Group(sim, "Frunze Group"), identified: true));
        TaskForce f0 = Group(namedSim, "Frunze Group");
        Assert.True(named == $"{Fleet(namedSim, Group(namedSim, "Escort Flotilla 3"))}: Escort Flotilla 3 engaged Frunze Group, {Kind(namedSim, f0.Ships[0])}{f0.Ships[0].Name} damaged.", named);
        // (Held, not identified.)
        string unnamed = Run((sim, ours, frunze, fight) => fight.Sunk.Add((frunze.Ships[0], frunze)), before: sim => Held(sim, Group(sim, "Frunze Group"), identified: false));
        Assert.True(unnamed.EndsWith(": Escort Flotilla 3 engaged an enemy surface group, 1 ship sunk."), unnamed);
        // (Driven off.)
        string off = Run((sim, ours, frunze, fight) => sim.Battles.EnemiesDrivenOff.Add(frunze.Id));
        Assert.True(off.Contains(": Escort Flotilla 3 drove off a reported contact ") && off.EndsWith("."), off);
        // (An air strike: a base's flight alone.)
        string air = Run((sim, ours, frunze, fight) => fight.Sunk.Add((frunze.Ships[0], frunze)), contact: sim =>
        {
            CommandTree tree = sim.State.Command;
            Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0 && tree.NodeOfBase(s.BaseId) is CommandNode b && tree.FleetOf(b) != null
                                                               && !Career.CommandsBase(sim.State, s.BaseId));
            var flight = new Flight { Id = sim.State.NextId(), SideId = "blue", Name = "Raider 1", SquadronId = squadron.Id, Position = OpenSea, UnitIni = squadron.Airframes[0].UnitIni };
            sim.State.Flights.Add(flight);
            (tree.Memory ??= new SideAiState { SideId = "blue" }).Tasks.Add(new AirMissionTask { MoverId = flight.Id, SquadronId = squadron.Id, Mission = AirMission.Strike });
            var e = Contact(sim, flight, Group(sim, "Frunze Group"));
            return e;
        });
        Assert.True(air.Contains(": air strike on a reported contact, 1 ship sunk."), air);
    }

    // The raid, the landing and the lane, each its own world.
    public static void RaidLandingAndLaneAreSaidOnce()
    {
        // (A raid on a base of his side met: 3 raiders shot down; the line names the fleet and its sector.)
        CampaignSim sim = World();
        TaskForce ours = Group(sim, "Escort Flotilla 3");
        BaseDefinition target = sim.State.Base("maizuru");
        var raid = new Flight { Id = sim.State.NextId(), SideId = "red", Name = "Red 1", Position = OpenSea, Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = target.id } };
        sim.State.Flights.Add(raid);
        Engagement e = Contact(sim, ours, raid);
        AlliedSuccesses.Fight fight = AlliedSuccesses.Before(sim, e, null, null);
        fight.Downed = 3;
        AlliedSuccesses.After(sim, e, fight, new List<BattleReport>(), his: false);
        CommandTree tree = sim.State.Command;
        string expected = $"{Fleet(sim, ours)}, {tree.SectorOf(tree.NodeOf(ours.Id)).Commander}: the raid on Maizuru met, 3 raiders shot down.";
        Assert.True(Said(sim).SequenceEqual(new[] { expected }) && sim.State.AlliedSuccesses.Single().Kind == SuccessKind.Raid && sim.State.AlliedSuccesses.Single().Downed == 3,
            $"the raid: {string.Join(" | ", Said(sim))} (expected {expected})");
        Console.WriteLine($"    SUCCESS LINE: {expected}");

        // (A landing turned back: its InvasionTask sent home by the battle; the landing ships named by kind once identified, counted.)
        foreach (bool identified in new[] { false, true })
        {
            CampaignSim land = World();
            TaskForce escort = Group(land, "Escort Flotilla 3"), landing = Group(land, "Amphibious Group");
            AtSea(land, landing, GeoPoint.Offset(OpenSea, 0, 15));
            var task = new InvasionTask { MoverId = landing.Id, BaseId = "maizuru" };
            BaseDefenceTests.Red(land).Tasks.Add(task);
            if (identified)
                Held(land, landing, identified: true);
            Engagement le = Contact(land, escort, landing);
            le.Landing = new Landing { BaseId = "maizuru", TaskForceId = landing.Id, AttackerSideId = "red" };
            AlliedSuccesses.Fight lf = AlliedSuccesses.Before(land, le, null, null);
            List<Hull> lifts = landing.Ships.Where(h => land.Invasions.LiftOf(h) > 0).Take(2).ToList();
            Assert.True(lifts.Count == 2, "(two landing ships)");
            foreach (Hull h in lifts)
                lf.Sunk.Add((h, landing));
            task.Homeward = true;
            AlliedSuccesses.After(land, le, lf, new List<BattleReport>(), his: false);
            CommandTree t2 = land.State.Command;
            string head = $"{Fleet(land, escort)}, {t2.SectorOf(t2.NodeOf(escort.Id)).Commander}: the landing force off Maizuru turned back, ";
            string tail = identified ? "2 landing ships sunk." : "2 ships sunk.";
            Assert.True(Said(land).SequenceEqual(new[] { head + tail }) && land.State.AlliedSuccesses.Single().Kind == SuccessKind.Landing && land.State.AlliedSuccesses.Single().Sunk == 2,
                $"the landing ({identified}): {string.Join(" | ", Said(land))}");
            Console.WriteLine($"    SUCCESS LINE: {head + tail}");
        }

        // (A lane's raider sunk by the group hunting that lane: "a submarine sunk on the <lane> lane by <group>.")
        CampaignSim lane = World(lanes: true);
        TaskForce hunter = Group(lane, "Escort Flotilla 3");
        LaneSegment segment = lane.Lanes.Network.SegmentsOf("blue").OrderBy(s => s.Id, StringComparer.Ordinal).First();
        CommandNode node = lane.State.Command.NodeOf(hunter.Id);
        node.Job = $"{Commander.LaneHuntJob}{segment.Id}";
        TaskForce boat = lane.State.TaskForces.FirstOrDefault(t => t.SideId == "red" && t.Ships.Count > 0 && t.Ships.All(h => lane.Catalog.IsSubmarine(h.UnitIni)));
        Assert.True(boat != null, "(a red submarine)");
        AtSea(lane, boat, GeoPoint.Offset(OpenSea, 180, 10));
        Engagement ne = Contact(lane, hunter, boat);
        AlliedSuccesses.Fight nf = AlliedSuccesses.Before(lane, ne, null, null);
        nf.Sunk.Add((boat.Ships[0], boat));
        AlliedSuccesses.After(lane, ne, nf, new List<BattleReport>(), his: false);
        string laneName = $"the {segment.Lanes.OrderBy(l => l.Key, StringComparer.Ordinal).First().Name} lane";
        string laneLine = $"{Fleet(lane, hunter)}: a submarine sunk on {laneName} by Escort Flotilla 3.";
        Assert.True(Said(lane).SequenceEqual(new[] { laneLine }) && lane.State.AlliedSuccesses.Single().Kind == SuccessKind.Lane, $"the lane: {string.Join(" | ", Said(lane))} (expected {laneLine})");
        Console.WriteLine($"    SUCCESS LINE: {laneLine}");
        NoEnemyNamed(lane, Said(lane));
    }

    // A battle settled by its commanders through the real auto-resolve (CommandBattles.Settle), another command's: when it sank, damaged or drove
    // off anything, one line, its counts the report's.
    public static void ASettledBattleIsSaidWithItsOwnCounts()
    {
        int said = 0;
        for (int seed = 0; seed < 8 && said < 2; seed++)
        {
            CampaignSim sim = World();
            TaskForce ours = Group(sim, "Escort Flotilla 3"), frunze = Group(sim, "Frunze Group");
            while (frunze.Ships.Count > 1)
                frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
            Engagement e = Contact(sim, ours, frunze);
            e.Id = 9000 + seed;
            sim.State.PendingEngagement = e;
            int reports = sim.State.Reports.Count;
            Assert.True(CommandBattles.Settle(sim, e) != null, "(settled)");
            BattleReport report = sim.State.Reports.Skip(reports).FirstOrDefault();
            AlliedSuccess entry = sim.State.AlliedSuccesses.SingleOrDefault();
            Console.WriteLine($"    seed {seed}: report enemy lost {report?.Enemy?.ShipsLost}, ours {report?.Player?.ShipsLost}; line: {entry?.Text ?? "none"}; losses {sim.State.AlliedLosses.Sum(l => l.Ships)}");
            Assert.True(sim.State.AlliedLosses.Sum(l => l.Ships) == (report?.Player?.ShipsLost ?? 0), "its fleet's losses counted as the report's");
            if (entry == null)
            {
                Assert.True(report == null || report.Enemy.ShipsLost == 0, "nothing sunk: no success");
                continue;
            }
            said++;
            Assert.True(entry.Sunk == report.Enemy.ShipsLost && Said(sim).SequenceEqual(new[] { entry.Text }) && entry.Text.StartsWith(Fleet(sim, ours) + ": "), $"its counts, said: {entry.Text}");
            NoEnemyNamed(sim, Said(sim));
        }
        Assert.True(said > 0, "(at least one battle with a success)");
    }

    // --- The 3 h line ----------------------------------------------------------------------------------------------------------------

    // The first success said at once; two more within 3 h wait and are joined into the next line, most important first, at the first step
    // 3 h after the last line; another fleet's is said at once all the same.
    public static void ThreeHoursAndTheJoinedLine()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode north = tree.FleetNode("7th_fleet_north"), other = tree.Fleets.First(f => f != north);
        CommandNode sector = tree.SectorsOf(north).First();
        DateTime start = state.Now;
        AlliedSuccesses.Record(state, north, sector, SuccessKind.Sea, "air strike on a reported contact, 1 ship sunk.", OpenSea, sunk: 1);
        Assert.True(Said(sim).Count == 1, "the first at once");
        state.Now = start.AddHours(1);
        AlliedSuccesses.Record(state, north, sector, SuccessKind.DroveOff, "DESRON 15 drove off a reported contact 40 nm from Maizuru.", OpenSea, damaged: 1);
        state.Now = start.AddHours(2);
        AlliedSuccesses.Record(state, north, sector, SuccessKind.Landing, "the landing force off Maizuru turned back, 2 ships sunk.", OpenSea, sunk: 2);
        AlliedSuccesses.Record(state, other, null, SuccessKind.Phase, "Operation ANVIL, phase 1 of 2 done: blockade Subic Bay.", OpenSea);
        Assert.True(Said(sim).Count == 2 && Said(sim)[1] == $"{other.Commander}: Operation ANVIL, phase 1 of 2 done: blockade Subic Bay.", $"another fleet's at once: {string.Join(" | ", Said(sim))}");
        state.Now = start.AddHours(2.9);
        AlliedSuccesses.Step(state);
        Assert.True(Said(sim).Count == 2 && state.AlliedSuccesses.Count(s => s.Waiting) == 2, "within 3 h: waiting");
        state.Now = start.AddHours(3);
        AlliedSuccesses.Step(state);
        string joined = $"{north.Commander}, {sector.Commander}: the landing force off Maizuru turned back, 2 ships sunk. Also 1 more success (1 ship damaged).";
        Assert.True(Said(sim).Count == 3 && Said(sim)[2] == joined, $"joined: {string.Join(" | ", Said(sim))} (expected {joined})");
        Console.WriteLine($"    JOINED LINE: {joined}");
        Assert.True(state.AlliedSuccesses.All(s => !s.Waiting), "all said");
        // (More than two: counted, their sinkings summed.)
        state.Now = start.AddHours(4);
        for (int i = 0; i < 3; i++)
            AlliedSuccesses.Record(state, north, sector, SuccessKind.Sea, $"DESRON 15 engaged a reported contact, {i + 1} ship{(i == 0 ? "" : "s")} sunk.", OpenSea, sunk: i + 1);
        state.Now = start.AddHours(6);
        AlliedSuccesses.Step(state);
        string counted = $"{north.Commander}: DESRON 15 engaged a reported contact, 3 ships sunk. Also 2 more successes (3 ships sunk).";
        Assert.True(Said(sim).Last() == counted, $"counted: {Said(sim).Last()} (expected {counted})");
        Console.WriteLine($"    JOINED LINE: {counted}");
    }

    // --- The cost (told too) -----------------------------------------------------------------------------------------------------------

    // A fight that cost the credited fleet ships ends ", for the loss of N of ours." (the count AlliedLosses takes), in the line, the stored Text
    // and What; one without says nothing of a cost; a raid the same; a joined line's brackets add what the others cost.
    public static void TheCostIsToldToo()
    {
        AlliedSuccess Fight(int lost, bool raid = false)
        {
            CampaignSim sim = World();
            TaskForce ours = Group(sim, "Escort Flotilla 3"), frunze = Group(sim, "Frunze Group");
            Mover enemy = frunze;
            if (raid)
            {
                var flight = new Flight { Id = sim.State.NextId(), SideId = "red", Name = "Red 1", Position = OpenSea, Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "maizuru" } };
                sim.State.Flights.Add(flight);
                enemy = flight;
            }
            Engagement e = Contact(sim, ours, enemy);
            AlliedSuccesses.Fight fight = AlliedSuccesses.Before(sim, e, null, null);
            if (raid)
                fight.Downed = 3;
            else
                fight.Damaged.Add((frunze.Ships[0], frunze));
            if (lost > 0)
                fight.OurLost[ours] = lost;
            AlliedSuccesses.After(sim, e, fight, new List<BattleReport>(), his: false);
            AlliedSuccess entry = sim.State.AlliedSuccesses.Single();
            Assert.True(Said(sim).SequenceEqual(new[] { entry.Text }) && entry.Lost == lost && sim.State.AlliedLosses.Sum(l => l.Ships) == lost, $"said and counted: {entry.Text} ({entry.Lost})");
            Console.WriteLine($"    COST LINE: {entry.Text}");
            return entry;
        }
        AlliedSuccess cost = Fight(3);
        Assert.True(cost.Text.EndsWith(": Escort Flotilla 3 engaged a reported contact, 1 ship damaged, for the loss of 3 of ours.")
                    && cost.What == "Escort Flotilla 3 engaged a reported contact, 1 ship damaged, for the loss of 3 of ours.", $"the cost: {cost.Text} / {cost.What}");
        AlliedSuccess none = Fight(0);
        Assert.True(none.Text.EndsWith(": Escort Flotilla 3 engaged a reported contact, 1 ship damaged.") && !none.What.Contains("loss"), $"no cost: {none.Text}");
        AlliedSuccess raided = Fight(1, raid: true);
        Assert.True(raided.What == "the raid on Maizuru met, 3 raiders shot down, for the loss of 1 of ours.", raided.What);

        // (Joined: the lead its own cost, the others' in the brackets.)
        CampaignSim sim2 = World();
        CampaignState state = sim2.State;
        CommandTree tree = state.Command;
        CommandNode north = tree.FleetNode("7th_fleet_north");
        DateTime start = state.Now;
        AlliedSuccesses.Record(state, north, null, SuccessKind.Phase, "Operation X, phase 1 of 2 done.", OpenSea);
        state.Now = start.AddHours(1);
        AlliedSuccesses.Record(state, north, null, SuccessKind.Sea, "DESRON 15 engaged a reported contact, 2 ships sunk, for the loss of 1 of ours.", OpenSea, sunk: 2, lost: 1);
        AlliedSuccesses.Record(state, north, null, SuccessKind.Sea, "Escort Flotilla 3 engaged a reported contact, 1 ship sunk, for the loss of 2 of ours.", OpenSea, sunk: 1, lost: 2);
        state.Now = start.AddHours(3);
        AlliedSuccesses.Step(state);
        string joined = $"{north.Commander}: DESRON 15 engaged a reported contact, 2 ships sunk, for the loss of 1 of ours. Also 1 more success (1 ship sunk, 2 of ours lost).";
        Assert.True(Said(sim2).Last() == joined, $"joined: {Said(sim2).Last()} (expected {joined})");
        Console.WriteLine($"    JOINED LINE: {joined}");
    }

    // --- Nothing said twice ------------------------------------------------------------------------------------------------------------

    // A battle his to see (Theatre Commander, his own post) comes up as its report: recorded, never said. A handed operation's phase and end: C1's
    // lines alone, recorded. A battle of his own group (Manual): nothing.
    public static void NothingSaidTwiceAndNeverHisOwn()
    {
        CampaignSim tc = World(career: false);
        TaskForce ours = Group(tc, "Escort Flotilla 3"), frunze = Group(tc, "Frunze Group");
        tc.State.Command.Set(tc.State.Command.NodeOf(ours.Id), Automation.Automatic);
        tc.State.Command.Sync(tc.State);
        Engagement e = Contact(tc, ours, frunze);
        AlliedSuccesses.Fight fight = AlliedSuccesses.Before(tc, e, null, null);
        fight.Sunk.Add((frunze.Ships[0], frunze));
        AlliedSuccesses.After(tc, e, fight, new List<BattleReport>(), his: CommandBattles.PlayersBattle(tc.State, e));
        Assert.True(Said(tc).Count == 0 && tc.State.AlliedSuccesses.Single().ToldElsewhere && !tc.State.AlliedSuccesses.Single().Waiting, "his to see: recorded only");
        AlliedSuccesses.Step(tc.State);
        Assert.True(Said(tc).Count == 0, "never said later");

        // (His own group, under his direct control: nothing read.)
        CampaignSim own = World();
        TaskForce desron = Group(own, "DESRON 15");
        AtSea(own, desron, GeoPoint.Offset(OpenSea, 0, 5));
        own.State.Command.Set(own.State.Command.NodeOf(desron.Id), Automation.Manual);
        own.State.Command.Sync(own.State);
        Engagement mine = Contact(own, desron, Group(own, "Frunze Group"));
        Assert.True(AlliedSuccesses.Before(own, mine, null, null) == null && own.State.AlliedSuccesses.Count == 0, "his own group: nothing");
    }

    // A handed operation's phase done and its end: C1's lines alone in the feed, both recorded.
    public static void AHandedOperationIsToldByC1Alone()
    {
        CampaignSim sim = World(career: false);
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode north = tree.FleetNode("7th_fleet_north");
        tree.Set(north, Automation.Automatic);
        tree.Sync(state);
        TaskForce desron = Group(sim, "DESRON 15");
        AtSea(sim, desron, OpenSea);
        var operation = new AdmiraltyOperation { Id = state.NextId(), SideId = "blue", Name = "TRIDENT", Template = OperationTemplate.Barrier, Status = OrderStatus.Active, Summary = "hold.", Issued = state.Now, Offered = state.Now, Planned = true };
        var phases = new List<AdmiraltyOrder>();
        for (int i = 0; i < 2; i++)
        {
            var p = new AdmiraltyOrder { Id = state.NextId(), SideId = "blue", OperationId = operation.Id, Phase = i + 1, Kind = OrderKind.Barrier, Title = $"TRIDENT phase {i + 1}: barrier {i + 1}", Briefing = "Hold.",
                                         DurationHours = 96, Area = GeoPoint.Offset(OpenSea, 0, 60 * i), AreaNm = 50, Required = 24, Status = i == 0 ? OrderStatus.Active : OrderStatus.Pending, Issued = state.Now };
            p.Deadline = state.Now.AddHours(96);
            state.AdmiraltyOrders.Add(p);
            operation.Phases.Add(p.Id);
            phases.Add(p);
        }
        state.Operations.Add(operation);
        Assert.True(sim.Admiralty.HandDown(operation, north.Id) == null, "(handed down)");
        sim.AI.CommandNow();
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        phases[0].Status = OrderStatus.Completed;
        phases[1].Status = OrderStatus.Active;
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        phases[1].Status = OrderStatus.Completed;
        operation.Status = OrderStatus.Completed;
        tree.NextHeldRound = default;
        sim.Admiralty.Update(0);
        Assert.True(state.Messages.Count(m => m.Text.Contains("phase 1 of 2 done")) == 1 && state.Messages.Count(m => m.Text.Contains("TRIDENT accomplished")) == 1,
            $"C1's lines once each: {string.Join(" | ", state.Messages.Where(m => m.Text.Contains("TRIDENT")).Select(m => m.Text))}");
        Assert.True(state.AlliedSuccesses.Count(s => s.Kind == SuccessKind.Phase && s.ToldElsewhere) == 1 && state.AlliedSuccesses.Count(s => s.Kind == SuccessKind.Operation && s.ToldElsewhere) == 1
                    && !Said(sim).Any(l => l.Contains("TRIDENT") && (l.Contains(" done") || l.Contains("accomplished"))),$"recorded, not said again ({state.AlliedSuccesses.Count}; {string.Join(" | ", Said(sim))})");
    }

    // A fleet's own operation: its phase done said, its end with the base retaken joined into the next line 3 h later: "Operation X accomplished.
    // Niigata is ours again."
    public static void AFleetsOwnOperationAndARetake()
    {
        var (sim, lost) = RetakeWorld(withLanding: true);
        CommandTree tree = sim.State.Command;
        Round(sim);
        HeldOperation held = tree.Held.Single(h => h.HolderId == North(sim).Id);
        Assert.True(held.Phases.Count == 2 && held.Phases[1].BaseId == lost.id, "(the retake planned)");
        held.Phases[0].Progress = held.Phases[0].Required;
        Round(sim);
        string phase = $"{North(sim).Commander}: Operation {held.Operation.Name}, phase 1 of 2 done: {held.Phases[0].Title.Substring(held.Phases[0].Title.IndexOf(':') + 1).Trim()}.";
        Assert.True(Said(sim).Contains(phase), $"its phase: {string.Join(" | ", Said(sim))} (expected {phase})");
        sim.State.BaseOwner[lost.id] = "blue";
        Round(sim);
        AlliedSuccess retake = sim.State.AlliedSuccesses.Single(s => s.Kind == SuccessKind.Retake);
        string line = $"{North(sim).Commander}: Operation {held.Operation.Name} accomplished. Niigata is ours again.";
        Assert.True(retake.Text == line && retake.Waiting, $"recorded, waiting for the 3 h ({retake.Text}, {retake.Waiting})");
        sim.State.Now = sim.State.Now.AddHours(AlliedSuccesses.SuccessLineHours);
        AlliedSuccesses.Step(sim.State);
        Assert.True(Said(sim).Last() == line, $"said: {Said(sim).Last()}");
        Console.WriteLine($"    SUCCESS LINE: {phase}");
        Console.WriteLine($"    SUCCESS LINE: {line}");
    }

    // --- The list --------------------------------------------------------------------------------------------------------------------

    // Kept with its fields, saved and loaded the same; a save from before C2 loads with an empty list; dropped after 3 days, with the losses.
    public static void TheListIsKeptThreeDaysAndSaved()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode north = tree.FleetNode("7th_fleet_north"), sector = tree.SectorsOf(north).First();
        AlliedSuccess entry = AlliedSuccesses.Record(state, north, sector, SuccessKind.Landing, "the landing force off Maizuru turned back, 2 ships sunk.", OpenSea, sunk: 2, damaged: 1, lost: 1);
        AlliedSuccesses.Lost(state, north, sector, 1);
        AlliedSuccesses.Record(state, north, null, SuccessKind.Phase, "Operation X, phase 1 of 2 done.", OpenSea, toldElsewhere: true);
        state.NoLandingGroupTold.Add("niigata");
        Assert.True(entry.FleetId == north.Id && entry.SectorId == sector.Id && entry.Commander == Commanders.Who(state, north) && entry.Sunk == 2 && entry.Damaged == 1 && entry.At == state.Now
                    && entry.Text == $"{north.Commander}, {sector.Commander}: {entry.What}", "its fields");
        Assert.True(AlliedSuccesses.Tally(state, north.Id) == (2, 1) && AlliedSuccesses.Tally(state, north.Id, sector.Id) == (2, 1) && AlliedSuccesses.Of(state, north.Id).Count == 2,
            "the tab's reads: sunk 2, lost 1; two successes");
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "C2", PlayerSideId = "blue", CampaignTime = state.Now };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.AlliedSuccesses.Count == 2 && loaded.AlliedLosses.Single().Ships == 1 && loaded.NoLandingGroupTold.Contains("niigata"), $"loaded ({refused})");
        AlliedSuccess back = loaded.AlliedSuccesses[0];
        Assert.True(back.Text == entry.Text && back.What == entry.What && back.Kind == entry.Kind && back.SaidAt == entry.SaidAt && back.Where.Equals(entry.Where) && back.Sunk == 2 && back.Lost == 1
                    && loaded.AlliedSuccesses[1].ToldElsewhere, "the same");
        string older = json.Replace("\"AlliedSuccesses\"", "\"AlliedSuccessesGone\"").Replace("\"AlliedLosses\"", "\"AlliedLossesGone\"").Replace("\"NoLandingGroupTold\"", "\"NoLandingGroupToldGone\"");
        Assert.True(older != json, "(taken out)");
        CampaignState old = CampaignSave.Read(older, state.Definition, out _, out string oldRefused);
        Assert.True(oldRefused == null && old.AlliedSuccesses.Count == 0 && old.AlliedLosses.Count == 0 && old.NoLandingGroupTold.Count == 0, $"an older save: empty ({oldRefused})");
        state.Now = state.Now.AddDays(AlliedSuccesses.SuccessKeepDays).AddMinutes(-1);
        AlliedSuccesses.Step(state);
        Assert.True(state.AlliedSuccesses.Count == 2, "kept 3 days");
        state.Now = state.Now.AddMinutes(2);
        AlliedSuccesses.Step(state);
        Assert.True(state.AlliedSuccesses.Count == 0 && state.AlliedLosses.Count == 0, "then dropped");
    }

    // --- The real maps ----------------------------------------------------------------------------------------------------------------

    // ((Measured on the real campaigns over 3 days.) Each real campaign three days from its start, fog on, both sides'
    // AI awake, in Career (his post the first task force of his side, everything else its commanders') and in Theatre Commander (everything on
    // Automatic); a contact that stops the clock left to its commanders when it is theirs (CommandBattles.Settle), else passed. Printed: the
    // success lines said a day a fleet, the successes by kind (said alone, joined, told by a line of their own), and the "no landing group" lines
    // of the first day and of the three. Figures only: no bound is asserted.
    public static void AlliedSuccessesOnTheRealMaps()
    {
        foreach (var (id, side) in new[] { ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"), ("atlantic_1972_hold_the_gap", "blue"), ("atlantic_1972_red_storm_rising", "red") })
            foreach (bool career in new[] { true, false })
            {
                CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
                d.fogOfWar = true;
                IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
                var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { PlayerSideId = side }), RhythmTests.Nav(id), catalog);
                sim.Weather.Sample = (p, utc) => default;
                CampaignState state = sim.State;
                state.Sectors ??= SectorMap.For(d);
                CommandTree tree = state.Command;
                tree.Sync(state);
                CommandNode post = null;
                if (career)
                {
                    state.Mode = CampaignMode.Career;
                    tree.Sync(state);
                    post = tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId) is TaskForce t && t.Convoy == null)
                        .OrderBy(n => n.Id).FirstOrDefault();
                    if (post == null)
                    {
                        Console.WriteLine($"    {id} ({side}, Career): no task force post in its tree ({tree.Nodes.Count} nodes, sectors built {tree.SectorsBuilt}): skipped");
                        continue;
                    }
                    Assert.True(Career.SetPlayerNode(state, post, tell: false) == null, $"{id}: (his post)");
                }
                foreach (CommandNode n in tree.Nodes.Where(n => n != post && n.Level is CommandLevel.Fleet or CommandLevel.Sector or CommandLevel.TaskForce).ToList())
                    tree.Set(n, Automation.Automatic);
                tree.Sync(state);
                DateTime start = state.Now, until = start.AddDays(3);
                int settled = 0, passed = 0;
                while (state.Now < until)
                {
                    sim.Advance(state.Now.AddMinutes(30));
                    if (state.PendingEngagement is Engagement met)
                    {
                        if (CommandBattles.Commanders(state, met) && CommandBattles.Settle(sim, met) != null)
                            settled++;
                        else
                        {
                            TestWorld.Pass(sim);
                            passed++;
                        }
                    }
                }
                List<AlliedSuccess> all = state.AlliedSuccesses.ToList();
                var lines = all.Where(s => !s.ToldElsewhere && s.SaidAt != default).GroupBy(s => (s.FleetId, s.SaidAt)).ToList();
                Console.WriteLine($"    {id} ({side}, {(career ? $"Career, post {post.Commander}" : "Theatre Commander")}): {settled} contacts left to commanders, {passed} passed");
                foreach (var fleet in lines.GroupBy(l => l.Key.FleetId).OrderBy(g => g.Key))
                    Console.WriteLine($"      {tree.Node(fleet.Key)?.Commander}: lines a day {string.Join(" / ", Enumerable.Range(0, 3).Select(day => fleet.Count(l => (l.Key.SaidAt - start).TotalDays >= day && (l.Key.SaidAt - start).TotalDays < day + 1)))}"
                                      + $"; joined lines {fleet.Count(l => l.Count() > 1)}");
                foreach (SuccessKind kind in Enum.GetValues(typeof(SuccessKind)))
                {
                    List<AlliedSuccess> of = all.Where(s => s.Kind == kind).ToList();
                    if (of.Count == 0)
                        continue;
                    int alone = of.Count(s => !s.ToldElsewhere && lines.Any(l => l.Contains(s) && l.Count() == 1));
                    int joined = of.Count(s => !s.ToldElsewhere && lines.Any(l => l.Contains(s) && l.Count() > 1));
                    Console.WriteLine($"      {kind}: {of.Count} (said alone {alone}, joined {joined}, waiting {of.Count(s => s.Waiting)}, told by its own line or report {of.Count(s => s.ToldElsewhere)})");
                }
                foreach (var l in lines.OrderBy(l => l.Key.SaidAt).Take(6))
                    Console.WriteLine($"      e.g. {(l.Key.SaidAt - start).TotalHours:0} h: {state.Messages.FirstOrDefault(m => m.Kind == MessageKind.Fleet && m.At == l.Key.SaidAt && m.Text.StartsWith(l.OrderBy(s => AlliedSuccesses.Rank(s.Kind)).First().Text.Split(':')[0]))?.Text}");
                List<SideMessage> noLanding = state.Messages.Where(m => m.Text.Contains("no landing group to retake")).ToList();
                Console.WriteLine($"      no landing group lines: first day {noLanding.Count(m => (m.At - start).TotalDays < 1)}, three days {noLanding.Count}{(noLanding.Count > 0 ? $": {string.Join(" | ", noLanding.Take(4).Select(m => m.Text))}" : "")}");
                Console.WriteLine($"      losses of his commanders' fleets in their battles: {state.AlliedLosses.Sum(x => x.Ships)} ships");
                Assert.True(state.Now >= until, "(three days run)");
            }
    }

    // --- No landing group (item 5) ---------------------------------------------------------------------------------------------------

    private static CommandNode North(CampaignSim sim) => sim.State.Command.FleetNode("7th_fleet_north");

    private static void Round(CampaignSim sim)
    {
        sim.State.Command.NextHeldRound = default;
        sim.Admiralty.Update(0);
    }

    private static void NorthsTurn(CampaignSim sim)
    {
        CommandTree tree = sim.State.Command;
        tree.HeldTurn = tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList().IndexOf(North(sim));
    }

    // AlliedRetakeTests.Career: his post CVBG Enterprise, ARG Tarawa in the Sea of Japan (or taken away), North's other sectors on Defend, Niigata
    // fallen; North's turn next with sea control its rotation's.
    private static (CampaignSim, BaseDefinition) RetakeWorld(bool withLanding, params string[] alsoLost)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        sim.State.Mode = CampaignMode.Career;
        CommandTree tree = sim.State.Command;
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(Group(sim, "CVBG Enterprise").Id), tell: false) == null, "(his post)");
        tree.Sync(sim.State);
        tree.AssignToSector(sim.State, Group(sim, "ARG Tarawa").Id, "sea_of_japan");
        foreach (CommandNode r in tree.SectorsOf(North(sim)).Where(r => r.SectorId != "sea_of_japan"))
        {
            r.Steering.Stance = Stance.Defend;
            CommandTree.PlayerSteers(r, CommandRules.StanceKey);
        }
        NorthsTurn(sim);
        North(sim).OperationsRun = 1;
        // (No landing group of North's: ARG Tarawa in another fleet's sector.)
        if (!withLanding)
        {
            tree.AssignToSector(sim.State, Group(sim, "ARG Tarawa").Id, tree.SectorsOf(tree.Fleets.First(f => f != North(sim))).First().SectorId);
            tree.Sync(sim.State);
        }
        BaseDefinition lost = sim.State.Base("niigata");
        sim.Invasions.Capture(lost, "red", new List<GroundUnit>());
        foreach (string id in alsoLost)
            sim.Invasions.Capture(sim.State.Base(id), "red", new List<GroundUnit>());
        return (sim, lost);
    }

    private static List<string> NoLanding(CampaignSim sim) => sim.State.Messages.Where(m => m.Text.Contains("no landing group to retake")).Select(m => m.Text).ToList();

    // No landing group: "7th Fleet North: no landing group to retake Niigata." once, not at its next turn; a landing group back: B6's planning line.
    // Two lost bases in the same round: one line, "A or B".
    public static void NoLandingGroupIsToldOncePerBase()
    {
        var (sim, lost) = RetakeWorld(withLanding: false);
        CommandTree tree = sim.State.Command;
        Round(sim);
        string once = $"{North(sim).Commander}: no landing group to retake Niigata.";
        Assert.True(NoLanding(sim).SequenceEqual(new[] { once }), $"told: {string.Join(" | ", NoLanding(sim))} (expected {once})");
        Console.WriteLine($"    NO LANDING LINE: {once}");
        SideMessage told = sim.State.Messages.Last(m => m.Text == once);
        Assert.True(told.Level == MessageLevel.Routine && told.Stop == FastForwardStop.None, "routine, no stop");
        tree.Held.Clear();
        North(sim).NextOperation = sim.State.Now;
        NorthsTurn(sim);
        Round(sim);
        Assert.True(NoLanding(sim).Count == 1, "once a base");
        // (A landing group again: the retake planned, B6's line.)
        TaskForce arg = Group(sim, "ARG Tarawa");
        tree.AssignToSector(sim.State, arg.Id, "sea_of_japan");
        tree.Sync(sim.State);
        tree.Held.Clear();
        North(sim).NextOperation = sim.State.Now;
        NorthsTurn(sim);
        Round(sim);
        string planned = $"{North(sim).Commander} ({Commanders.TitleOr(sim.State, North(sim))}): planning to retake Niigata.";
        Assert.True(sim.State.Messages.Count(m => m.Text == planned) == 1 && NoLanding(sim).Count == 1, $"B6's line when a landing group is back ({arg.Name}): {string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(4))}");

        // (Several in one round: one line.)
        List<string> others = sim.State.Definition.bases.Where(b => b.id != lost.id && b.kind != BaseKind.AirBase && Invasions.WasOurs(b, "blue")
                                                                    && sim.State.Sectors.SectorAt(sim.State.Position(b)) == "sea_of_japan").Select(b => b.id).Take(2).ToList();
        Assert.True(others.Count >= 1, "(another port of ours in the Sea of Japan)");
        var (two, _) = RetakeWorld(false, others.ToArray());
        Round(two);
        List<string> lines = NoLanding(two);
        Console.WriteLine($"    NO LANDING LINE: {string.Join(" | ", lines)}");
        Assert.True(lines.Count == 1 && lines[0].StartsWith($"{North(two).Commander}: no landing group to retake ") && lines[0].Contains("Niigata") && (others.Count < 2 || lines[0].Contains(" or ")),
            $"one line for the round: {string.Join(" | ", lines)}");
    }
}
