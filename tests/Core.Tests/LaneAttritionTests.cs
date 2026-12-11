using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N3) Attrition on the supply lanes (Sim/Lanes/LaneAttrition, LaneTraffic):
// the abstract attacks every 6 h and the escorts' cut, the report and the datum, the escorts' daily cost and the fall back when a side can't
// pay, their cut of the quality loss, the lanes' traffic in battles (chance, composition, losses), the war will of lanes cut, the save.
internal static class LaneAttritionTests
{
    private static NavGrid _pacificNav;

    // Pacific 1985 with the tests' plain catalogue, no aircraft and no group at sea, the lanes weighed once and the attrition's clock set.
    private static CampaignSim Fixture(bool fog = false)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = fog;
        _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _pacificNav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        // (Midnight: the attack hours fall on whole steps of 6 from it.)
        sim.State.Now = sim.State.Now.Date.AddDays(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        return sim;
    }

    // A blue segment of one lane alone (no trunk) nothing threatens, and its lane.
    private static (LaneSegment Segment, SupplyLane Lane) Quiet(CampaignSim sim)
    {
        foreach (LaneSegment segment in sim.Lanes.Network.SegmentsOf("blue").Where(s => s.LengthNm >= 60 && !s.Shared))
            if (sim.Lanes.StateOf(segment).Causes.Count == 0 && sim.Lanes.StateOf(segment).Quality == 100 && sim.Lanes.QualityOf(segment.Lanes[0]).Quality >= Lanes.SecureAt)
                return (segment, segment.Lanes[0]);
        throw new Exception("no quiet blue segment");
    }

    private static TaskForce Boat(CampaignSim sim, GeoPoint at, string side = "red", string unit = "test_ssn", string name = "Test boat")
    {
        var boat = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Position = at };
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = "Sturgeon SSN-637" };
        Logistics.Fill(hull, sim.Catalog.Ship(unit));
        boat.Ships.Add(hull);
        sim.State.TaskForces.Add(boat);
        return boat;
    }

    // `hours` of the lanes and their attrition (nothing else moves).
    private static void Hours(CampaignSim sim, int hours)
    {
        for (int h = 0; h < hours; h++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Lanes.Update();
            sim.Attrition.Update();
        }
    }

    // An exchange that sinks all of the merchants (the escorts' cut alone decides).
    private static AutoResolve.Outcome AllSunk(BattlePlan plan, int seed)
    {
        var outcome = new AutoResolve.Outcome();
        foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId))
            outcome.Destroyed.Add(unit.Tag);
        return outcome;
    }

    // --- The attacks ------------------------------------------------------------------------------------

    // (It affects tonnage: no ships in convoys as a concept) Every 6 h an enemy submarine in the corridor
    // attacks the lane's traffic; the exchange gives its success (0-1) and the loss in tonnes is that share of the level's own share of
    // the side's need (a quarter since 1.0.3: a full success 0.125 % with none, 0.0625 % with Light, 0.025 % with
    // Strong), off the pool; on the
    // segment -5 times the success, raw (no merchants counted), the escorts' quality cut (30 / 60 %) taken once of the whole threat (the
    // submarine's -30 and the attack's -5: target 65, 75.5, 86). Aircraft and convoys attack nothing; a group outside the corridor neither.
    public static void AttacksSinkByEscortLevel()
    {
        foreach (EscortLevel level in new[] { EscortLevel.None, EscortLevel.Light, EscortLevel.Strong })
        {
            CampaignSim sim = Fixture();
            var (segment, lane) = Quiet(sim);
            sim.Attrition.Resolver = AllSunk;
            sim.State.Points["blue"] = 1000;
            Assert.True(sim.Attrition.SetEscortLevel(lane.Key, level) == null, $"{level} set");
            Boat(sim, segment.Mid);
            var attacks = new List<LaneAttack>();
            sim.Attrition.Attacked += attacks.Add;
            double pool = sim.Flow.TonnageOf("blue"), need = sim.Flow.NeedOf("blue");
            Hours(sim, 6);
            Assert.True(attacks.Count == 1 && attacks[0].At.Hour % 6 == 0 && attacks[0].Segment == segment && attacks[0].Level == level, $"{level}: one attack in 6 h, on its segment");
            double share = level == EscortLevel.Strong ? 0.00025 : level == EscortLevel.Light ? 0.000625 : 0.00125;
            Assert.True(LaneFlow.AttackShareOf(level) == share, $"{level}: {share:P2} of the need");
            Assert.True(attacks[0].Success == 1 && Math.Abs(attacks[0].Tonnes - share * need) < 1e-6, $"{level}: success 1, {attacks[0].Tonnes:0} t");
            Assert.True(Math.Abs(pool - sim.Flow.TonnageOf("blue") - attacks[0].Tonnes) < 1e-6, $"{level}: the pool lost its tonnes");
            LaneSinking sinking = sim.State.SeaLanes.Sinkings.Single();
            Assert.True(sinking.Merchants == 0 && sinking.Attack == 1 && Math.Abs(sinking.Tonnes - attacks[0].Tonnes) < 1e-6, $"{level}: on the lane, in tonnes, its success raw, no merchants");
            Hours(sim, 1);
            LaneSegmentState record = sim.Lanes.StateOf(segment);
            LaneCause cause = record.Causes.Single(c => c.Kind == LaneCauseKind.Sinking);
            Assert.True(cause.Points == -Lanes.SinkingThreat && cause.Text.StartsWith("About ") && cause.Text.Contains(" t of shipping sunk in 7 days"),
                        $"{level}: the cause {cause.Text} {cause.Points}");
            double threat = Lanes.SubmarineThreat + Lanes.SinkingThreat;
            Assert.True(Math.Abs(record.Target - (100 - threat * (1 - LaneAttrition.Cut(level)))) < 1e-9
                        && record.Causes.Count(c => c.Kind == LaneCauseKind.EscortLevel) == (level == EscortLevel.None ? 0 : 1),
                        $"{level}: the escorts' cut once, of the whole threat: target {record.Target}");
            Console.WriteLine($"    {level}: {attacks[0].Tonnes:N0} t ({attacks[0].Tonnes / need:P2} of the need), cause \"{cause.Text}\" {cause.Points:0.#}, target {record.Target:0.#}");
        }

        CampaignSim quiet = Fixture();
        var (where, _) = Quiet(quiet);
        quiet.Attrition.Resolver = AllSunk;
        var none = new List<LaneAttack>();
        quiet.Attrition.Attacked += none.Add;
        Boat(quiet, GeoPoint.Offset(where.Mid, 0, 0), side: "red", unit: "civ_ms_freighter_a").Convoy = new Convoy();
        Boat(quiet, new GeoPoint(-30, 170));
        Boat(quiet, where.Mid, side: "blue", unit: "test_ssn");
        Hours(quiet, 12);
        Assert.True(none.Count == 0, $"no attack from a convoy, a boat far from every lane, nor one of the lane's own side ({none.Count})");
    }

    // The attacks through the real exchange are seeded: two campaigns alike see the same attacks with the same success and tonnes.
    // ((Rework M1d) The player's background on a lane attack's exchange as on any battle's (Sim/PlayerCrew.Mark): a
    // submariner's boat raiding the enemy's lane one crew step better; the AI's boat on his lane unchanged, nor his merchants.)
    public static void ThePlayersRaiderGetsHisBackground()
    {
        CampaignSim sim = Fixture();
        sim.State.Player.Background = "submariner";
        var plans = new List<BattlePlan>();
        sim.Attrition.Resolver = (plan, seed) =>
        {
            plans.Add(plan);
            return AllSunk(plan, seed);
        };
        LaneSegment theirs = sim.Lanes.Network.SegmentsOf("red").First(s => s.LengthNm >= 60 && !s.Shared);
        Boat(sim, theirs.Mid, side: "blue");
        var (ours, _) = Quiet(sim);
        Boat(sim, ours.Mid, side: "red");
        Hours(sim, 6);
        BattlePlan raid = plans.FirstOrDefault(p => p.Engagement.EnemySideId == "blue"), against = plans.FirstOrDefault(p => p.Engagement.EnemySideId == "red");
        Assert.True(raid != null && against != null, $"both attacks ({plans.Count})");
        Assert.True(raid.Units.Where(u => u.SideId == "blue").All(u => u.CrewSteps == 1) && raid.Units.Where(u => u.SideId == "red").All(u => u.CrewSteps == 0),
                    "his boat one step better, the enemy's merchants not");
        Assert.True(against.Units.All(u => u.CrewSteps == 0 && u.AswSteps == 0), "the AI's attack on his lane: nothing (his merchants are no command of his)");
    }

    public static void AttacksAreDeterministic()
    {
        string Run()
        {
            CampaignSim sim = Fixture();
            var (segment, _) = Quiet(sim);
            Boat(sim, segment.Mid, unit: "test_ssn");
            var seen = new List<string>();
            sim.Attrition.Attacked += a => seen.Add($"{a.At:ddHH}:{a.Success:0.##}/{a.Tonnes:0}");
            Hours(sim, 6 * 12);
            return string.Join(" ", seen);
        }
        string first = Run(), second = Run();
        Console.WriteLine($"    {first}");
        Assert.True(first == second, $"the same attacks: {first} | {second}");
        Assert.True(first.Split(' ').Length == 12, "12 attacks in 3 days");
    }

    // (Audit M14) An attack hour's attacks are made AttacksPerStep a step, the first by id first, the rest in the next steps: five boats on a
    // lane, three attacks in the hour's step, two waiting (saved with the lanes), made in the next; each still of that hour.
    public static void AnAttackHoursAttacksAreSpreadOverSteps()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Quiet(sim);
        sim.Attrition.Resolver = AllSunk;
        var boats = Enumerable.Range(0, 5).Select(i => Boat(sim, segment.Mid, name: $"Boat {i}")).ToList();
        var attacks = new List<LaneAttack>();
        sim.Attrition.Attacked += attacks.Add;
        Hours(sim, 6);
        Assert.True(attacks.Count == LaneAttrition.AttacksPerStep && sim.State.SeaLanes.AttacksDue.Count == 5 - LaneAttrition.AttacksPerStep,
                    $"{attacks.Count} made in the hour's step, {sim.State.SeaLanes.AttacksDue.Count} waiting");
        Assert.True(attacks.Select(a => a.Attacker.Id).SequenceEqual(boats.Take(LaneAttrition.AttacksPerStep).Select(b => b.Id)), "the first by id first");
        sim.State.Now = sim.State.Now.AddMinutes(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        Assert.True(attacks.Count == 5 && sim.State.SeaLanes.AttacksDue.Count == 0 && attacks.All(a => a.At.Hour == 6 && a.At.Minute == 0),
                    $"the rest in the next step, of the same hour ({attacks.Count}, {string.Join(" ", attacks.Select(a => a.At.ToString("HH:mm")))})");
        // One fast-forward stop for the hour on the lane's side, as when they were made in one step: the first attack's.
        var stops = sim.State.Messages.Where(m => m.SideId == segment.SideId && m.Stop == FastForwardStop.LaneAttacked).ToList();
        Assert.True(stops.Count == 1 && stops[0].MoverId == boats[0].Id, $"one LaneAttacked stop, the first's ({stops.Count}: {string.Join(" | ", stops.Select(m => m.Text))})");
    }

    // (M14) The hour's stop handed on: the first queued attack let go (its group gone), the next of that side and hour
    // made carries the fast-forward stop instead.
    public static void AnHoursStopIsHandedOnWhenItsFirstAttackIsLetGo()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Quiet(sim);
        sim.Attrition.Resolver = AllSunk;
        TaskForce boat = Boat(sim, segment.Mid, name: "Boat 1");
        DateTime at = sim.State.Now;
        sim.State.SeaLanes.AttacksDue.Add(new LaneAttackDue { GroupId = -99, SegmentId = segment.Id, At = at, OwnerId = segment.SideId, Stop = true });
        sim.State.SeaLanes.AttacksDue.Add(new LaneAttackDue { GroupId = boat.Id, SegmentId = segment.Id, At = at, OwnerId = segment.SideId });
        sim.Attrition.Update();
        var stops = sim.State.Messages.Where(m => m.SideId == segment.SideId && m.Stop == FastForwardStop.LaneAttacked).ToList();
        Assert.True(sim.State.SeaLanes.AttacksDue.Count == 0 && stops.Count == 1 && stops[0].MoverId == boat.Id,
                    $"the made one carries the stop ({stops.Count}: {string.Join(" | ", stops.Select(m => m.Text))})");
    }

    // (M14) A fast-forward that stops on a lane attack waits for the rest of that hour's attacks (a few a step): its
    // record has all they sank, as when they were made in one step.
    public static void AFastForwardsLaneStopWaitsForItsHoursAttacks()
    {
        CampaignSim sim = Fixture();
        // ((1.0.1, game master takeover, package 2, row 55) The run's hour lets red take over, after which its idle boats would sink nothing
        // (LaneAttrition.Attacker: only lane work on a side the game master owns): red's own commander here, the stops under test.)
        sim.State.Definition.ai.gameMaster = false;
        var (segment, _) = Quiet(sim);
        Assert.True(segment.SideId == sim.State.PlayerSideId, $"(the player's lane: {segment.SideId} vs {sim.State.PlayerSideId})");
        sim.Attrition.Resolver = AllSunk;
        List<TaskForce> boats = Enumerable.Range(0, 5).Select(i => Boat(sim, segment.Mid, name: $"Boat {i}")).ToList();
        foreach (TaskForce boat in boats)
            sim.State.SeaLanes.AttacksDue.Add(new LaneAttackDue { GroupId = boat.Id, SegmentId = segment.Id, At = sim.State.Now, OwnerId = segment.SideId, Stop = boat == boats[0] });
        var attacks = new List<LaneAttack>();
        sim.Attrition.Attacked += attacks.Add;
        FastForward run = FastForward.Start(sim, new FastForwardStops { ImportantBattle = false, Admiralty = false, ConvoysAndLanes = true },
            FastForwardTarget.Date, sim.State.Now.AddHours(1), 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 100);
        double sunk = attacks.Where(a => a.Attacker.SideId != segment.SideId).Sum(a => a.Tonnes);
        Assert.True(run.Record.Stop == FastForwardStop.LaneAttacked && sim.State.SeaLanes.AttacksDue.Count == 0 && attacks.Count == boats.Count,
                    $"stopped on the lane attack once the hour's {boats.Count} were made ({run.Record.Stop}: {run.Record.StopText}; {attacks.Count} made, {sim.State.SeaLanes.AttacksDue.Count} waiting)");
        Assert.True(sunk > 0 && Math.Abs(run.Record.OurShippingT - sunk) < 0.01, $"all they sank in its record: {run.Record.OurShippingT:N0} of {sunk:N0} t");
    }

    // (M14) A waiting attack whose segment id is gone (a capture redrew its water: Lanes.Rebuild gives it GoneId) looks
    // again for the lane side's nearest segment to its group: never made on a far lane, nor lost.
    public static void AWaitingAttackFindsItsSegmentAgainWhenItsIdIsGone()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Quiet(sim);
        sim.Attrition.Resolver = AllSunk;
        TaskForce boat = Boat(sim, segment.Mid, name: "Boat 1");
        sim.State.SeaLanes.AttacksDue.Add(new LaneAttackDue { GroupId = boat.Id, SegmentId = Lanes.GoneId(segment.Id), At = sim.State.Now, OwnerId = segment.SideId, Stop = true });
        var attacks = new List<LaneAttack>();
        sim.Attrition.Attacked += attacks.Add;
        sim.Attrition.Update();
        Assert.True(attacks.Count == 1 && attacks[0].Segment == segment, $"made on its nearest segment ({attacks.Count}: {attacks.FirstOrDefault()?.Segment?.Id})");
    }

    // (M14) The midnight attack hour's attacks, made over a few steps, all count in the new day: none in the notice of the
    // day just closed, nor one hour split between two notices.
    public static void TheMidnightHoursAttacksAreAllInTheNewDay()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Quiet(sim);
        sim.Attrition.Resolver = AllSunk;
        sim.State.Now = sim.State.Now.AddHours(23).AddMinutes(59);
        sim.Lanes.Update();
        sim.Attrition.Update();
        List<TaskForce> boats = Enumerable.Range(0, 5).Select(i => Boat(sim, segment.Mid, name: $"Boat {i}")).ToList();
        int told = sim.State.Messages.Count;
        sim.State.Now = sim.State.Now.AddMinutes(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        int today = sim.State.SeaLanes.AttacksToday.Values.Sum(d => d.Attacks);
        Assert.True(today == LaneAttrition.AttacksPerStep && sim.State.SeaLanes.AttacksDue.Count == boats.Count - LaneAttrition.AttacksPerStep,
                    $"the new day's first {LaneAttrition.AttacksPerStep} counted in it ({today}; {sim.State.SeaLanes.AttacksDue.Count} waiting)");
        Assert.True(!sim.State.Messages.Skip(told).Any(m => m.Text.StartsWith("Attacks on our lane traffic")), "none in the day closed: no notice for it");
    }

    // The lane's side is told: under the fog an attacker it hadn't identified is "an unknown submarine", one it had is named; the
    // attacker becomes its contact there (a datum, not identified by it), and the segment counts it as a known submarine from the next hour.
    // The attacker's side is told what it sank.
    public static void TheOwnerIsToldAndGetsADatum()
    {
        CampaignSim sim = Fixture(fog: true);
        var (segment, lane) = Quiet(sim);
        sim.Attrition.Resolver = AllSunk;
        TaskForce boat = Boat(sim, segment.Mid);
        int told = sim.State.Messages.Count;
        Hours(sim, 6);
        List<SideMessage> ours = sim.State.Messages.Skip(told).Where(m => m.SideId == "blue").ToList();
        Assert.True(ours.Any(m => m.Text.StartsWith("An unknown submarine sank about ") && m.Text.Contains(" t of shipping on the " + lane.Name + " lane")
                                  && m.Level == MessageLevel.Routine && m.MoverId == 0),
                    "unknown, in tonnes: " + string.Join(" | ", ours.Select(m => m.Text)));
        Assert.True(!ours.Any(m => m.Text.Contains("Sturgeon") || m.Text.Contains("Test boat") || m.Text.Contains("merchant") || m.Text.Contains("freighter")), "not named, no ships counted");
        Assert.True(!ours.Any(m => m.Level != MessageLevel.Routine), "each attack a routine line (the day's notice at its close)");
        Assert.True(sim.State.Messages.Skip(told).Any(m => m.SideId == "red" && m.Text.Contains("Test boat attacked enemy lane traffic") && m.Text.Contains(" t of shipping sunk")),
                    "the attacker's side told");
        Assert.True(sim.State.IntelOf("blue").Contacts.TryGetValue(boat.Id, out Contact datum) && !datum.Identified && datum.Kind == ContactKind.Submarine
                    && datum.Source == LaneAttrition.DatumSource && GeoPoint.DistanceNm(datum.Position, boat.Position) < 0.01 && datum.LastSeen == sim.State.Now,
                    "a datum for the lane's side, not identified");
        Hours(sim, 1);
        LaneSegmentState record = sim.Lanes.StateOf(segment);
        Assert.True(record.Causes.Any(c => c.Kind == LaneCauseKind.Submarine) && record.Causes.Single(c => c.Kind == LaneCauseKind.Sinking).Points == -5,
                    "the segment counts the datum and the attack's success: " + string.Join(", ", record.Causes.Select(c => $"{c.Text} {c.Points}")));

        datum.Identified = true;
        told = sim.State.Messages.Count;
        Hours(sim, 6);
        Assert.True(sim.State.Messages.Skip(told).Any(m => m.SideId == "blue" && m.Text.StartsWith("Sturgeon sank about ") && m.MoverId == boat.Id),
                    "identified: named, " + string.Join(" | ", sim.State.Messages.Skip(told).Select(m => m.Text)));

        // The day's attacks told once, at its close: one notice for the lane's side, in tonnes, its attackers as known.
        told = sim.State.Messages.Count;
        Hours(sim, 11);
        List<SideMessage> day = sim.State.Messages.Skip(told).Where(m => m.SideId == "blue" && m.Level != MessageLevel.Routine).ToList();
        Assert.True(day.Count == 1 && day[0].Level == MessageLevel.Notice && day[0].Text.StartsWith("Attacks on our lane traffic, ")
                    && day[0].Text.Contains($"the {lane.Name} lane about ") && day[0].Text.Contains("Sturgeon") && day[0].Text.Contains("1 unknown attacker")
                    && !day[0].Text.Contains("merchant") && !day[0].Text.Contains("Test boat"),
                    "the day's notice: " + string.Join(" | ", day.Select(m => m.Text)));
        Console.WriteLine($"    {day[0].Text}");
        // ((M14) Cleared at the close: what it holds now is the new day's, the midnight hour's attack, made once the day
        // was closed.)
        Assert.True(sim.State.SeaLanes.AttacksToday.Values.Sum(d => d.Attacks) == 1, $"the day's tally cleared, the midnight attack the new day's ({sim.State.SeaLanes.AttacksToday.Values.Sum(d => d.Attacks)})");
    }

    // --- Escorts ---------------------------------------------------------------------------------------

    // Light 2, Strong 5 points a day per lane, None free: a level raised pays the day's difference at once (refused without the points),
    // and each day at midnight the side pays for the day; short of points, the dearest levels drop a step at a time until it can pay, and
    // it is told. The AI's lanes cost nothing (it sets none yet).
    public static void EscortsCostPointsEveryDay()
    {
        CampaignSim sim = Fixture();
        List<SupplyLane> lanes = sim.Lanes.Network.LanesOf("blue").OrderBy(l => l.Key, StringComparer.Ordinal).Take(2).ToList();
        sim.State.Points["blue"] = 100;
        Assert.True(sim.Attrition.SetEscortLevel(lanes[0].Key, EscortLevel.Light) == null && sim.State.PointsOf("blue") == 98, "Light: 2 for today");
        Assert.True(sim.Attrition.SetEscortLevel(lanes[1].Key, EscortLevel.Strong) == null && sim.State.PointsOf("blue") == 93, "Strong: 5 for today");
        Assert.True(sim.Attrition.SetEscortLevel(lanes[0].Key, EscortLevel.Strong) == null && sim.State.PointsOf("blue") == 90, "Light to Strong: 3 more");
        Assert.True(sim.Attrition.SetEscortLevel(lanes[0].Key, EscortLevel.Light) == null && sim.State.PointsOf("blue") == 90, "lowered: nothing back");
        Assert.True(sim.Attrition.DailyCostOf("blue") == 7 && sim.Attrition.DailyCostOf("red") == 0, $"7 a day ({sim.Attrition.DailyCostOf("blue")})");
        Assert.True(sim.Attrition.GetEscortLevel(lanes[1].Key) == EscortLevel.Strong && sim.Attrition.GetEscortLevel("nowhere>none") == EscortLevel.None, "read back");
        sim.State.Points["blue"] = 1;
        Assert.True(sim.Attrition.SetEscortLevel(lanes[0].Key, EscortLevel.Strong) is string refused && refused.Contains("Not enough points")
                    && sim.Attrition.GetEscortLevel(lanes[0].Key) == EscortLevel.Light, "refused without the points");
        sim.State.Points["blue"] = 50;
        Hours(sim, 24);
        Assert.True(sim.State.PointsOf("blue") == 43, $"a day paid: 7 ({sim.State.PointsOf("blue")})");

        // Short: 3 points at midnight for 7 a day.
        sim.State.Points["blue"] = 3;
        int told = sim.State.Messages.Count;
        Hours(sim, 24);
        Assert.True(sim.Attrition.DailyCostOf("blue") <= 3 && sim.State.PointsOf("blue") == 3 - sim.Attrition.DailyCostOf("blue") && sim.State.PointsOf("blue") >= 0,
                    $"dropped to what it can pay: {sim.Attrition.DailyCostOf("blue")} a day, {sim.State.PointsOf("blue")} left");
        Assert.True(sim.Attrition.GetEscortLevel(lanes[1].Key) != EscortLevel.Strong, "the Strong one dropped first");
        Assert.True(sim.State.Messages.Skip(told).Any(m => m.SideId == "blue" && m.Level == MessageLevel.Notice && m.Text.StartsWith("Not enough points for the lanes' escorts")),
                    "told");
        sim.State.Points["blue"] = 0;
        Hours(sim, 24);
        Assert.True(sim.Attrition.DailyCostOf("blue") == 0 && sim.State.SeaLanes.Escorts.Count == 0 && sim.State.PointsOf("blue") == 0, "no points: no escorts, none owed");

        // Points below 0 at midnight: the levels all dropped, nothing paid, no endless loop.
        sim.State.Points["blue"] = 100;
        sim.Attrition.SetEscortLevel(lanes[0].Key, EscortLevel.Strong);
        sim.State.Points["blue"] = -10;
        Hours(sim, 24);
        Assert.True(sim.Attrition.DailyCostOf("blue") == 0 && sim.State.PointsOf("blue") == -10, $"in debt: escorts dropped, nothing paid ({sim.State.PointsOf("blue")})");
    }

    // A lane's level follows it when its key changes as the network is drawn again (another depot chosen for its
    // base): at that redraw, not at midnight.
    public static void EscortLevelFollowsANewDepot()
    {
        CampaignSim sim = Fixture();
        sim.State.Points["blue"] = 100;
        foreach (SupplyLane lane in sim.Lanes.Network.LanesOf("blue").Where(l => !l.TopUp).OrderBy(l => l.Key, StringComparer.Ordinal).ToList())
        {
            BaseDefinition to = sim.State.Base(lane.ToId);
            foreach (BaseDefinition depot in sim.Supply.DepotsOf("blue").Where(d => d.id != lane.FromId).OrderBy(d => d.id, StringComparer.Ordinal))
            {
                Assert.True(sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Light) == null, "Light set");
                if (sim.Supply.SetSource(to, depot) != null)
                    continue;
                string moved = depot.id + ">" + to.id;
                sim.State.Now = sim.State.Now.AddHours(1);
                sim.Lanes.Update();
                if (sim.Lanes.Network.Lane(moved) == null)
                {
                    sim.Supply.SetSource(to, null);
                    sim.Lanes.Update();
                    continue;
                }
                Assert.True(sim.State.Now.Hour != 0, "(not at midnight)");
                Assert.True(sim.Attrition.GetEscortLevel(moved) == EscortLevel.Light && !sim.State.SeaLanes.Escorts.ContainsKey(lane.Key),
                            $"{lane.Key} -> {moved}: the level moved with the lane at once");
                return;
            }
        }
        throw new Exception("no base whose depot could be changed");
    }

    // Light cuts the threat left on its lane's segments by 30 %, Strong by 60 % (a known submarine's -30: target 79, 88); a Cover order's
    // part first (it cancels all 30: nothing left to cut). On a trunk the best level of the lanes through it.
    public static void EscortsCutTheQualityLoss()
    {
        CampaignSim sim = Fixture();
        var (segment, lane) = Quiet(sim);
        sim.State.Points["blue"] = 1000;
        Boat(sim, segment.Mid);
        LaneSegmentState record = sim.Lanes.StateOf(segment);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        Assert.True(record.Target == 70, $"none: {record.Target}");
        sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Light);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        Assert.True(Math.Abs(record.Target - 79) < 1e-9 && record.Causes.Any(c => c.Kind == LaneCauseKind.EscortLevel && Math.Abs(c.Points - 9) < 1e-9), $"Light: {record.Target}");
        sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Strong);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        Assert.True(Math.Abs(record.Target - 88) < 1e-9, $"Strong: {record.Target}");
        Assert.True(Lanes.FogSafe(record, "red").All(c => c.Kind != LaneCauseKind.EscortLevel), "the enemy isn't shown our escorts");
        sim.Lanes.Cover(segment.Id, true);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        Assert.True(record.Target == 100 && !record.Causes.Any(c => c.Kind == LaneCauseKind.EscortLevel), $"covered: nothing left to cut, {record.Target}");

        LaneSegment trunk = sim.Lanes.Network.SegmentsOf("blue").First(s => s.Lanes.Count >= 2);
        foreach (SupplyLane through in trunk.Lanes)
            sim.Attrition.SetEscortLevel(through.Key, EscortLevel.None);
        sim.Attrition.SetEscortLevel(trunk.Lanes[1].Key, EscortLevel.Light);
        Assert.True(LaneAttrition.LevelOf(sim.State, trunk) == EscortLevel.Light, "a trunk: the best of its lanes'");
        sim.Attrition.SetEscortLevel(trunk.Lanes[0].Key, EscortLevel.Strong);
        Assert.True(LaneAttrition.LevelOf(sim.State, trunk) == EscortLevel.Strong, "Strong on another lane through it");
    }

    // --- Traffic in battles -----------------------------------------------------------------------------

    // A lane into a port lost earlier in the step, still in the network until the step ends
    // (Lanes.Deferring), sends no traffic to a battle there.
    public static void ALaneIntoALostPortSendsNoTraffic()
    {
        CampaignSim sim = Fixture();
        var (segment, lane) = Quiet(sim);
        Assert.True(sim.Traffic.LanesNear("blue", segment.Mid).Any(l => l.Key == lane.Key), "the lane near its own water");
        sim.State.BaseOwner[lane.ToId] = "red";
        Assert.True(sim.Traffic.LanesNear("blue", segment.Mid).All(l => l.Key != lane.Key), "its port lost: not drawn from, the network not yet redrawn");
    }

    // A battle on a lane draws its traffic with a chance of 25-50 % (more for the busier water), none far from every lane; a group of
    // 2-4 merchants of the lane's depot, escorted by its level (None no escort, Light 1, Strong 2 of the depot's escort class), a convoy
    // of its lane that is no campaign unit, the same group however many times the battle is planned.
    public static void TrafficJoinsBattlesOnTheLanes()
    {
        CampaignSim sim = Fixture();
        var (segment, lane) = Quiet(sim);
        double chance = sim.Traffic.ChanceOf("blue", segment.Mid);
        Assert.InRange(chance, LaneTraffic.LeastChance, LaneTraffic.MostChance, "the chance on a lane");
        LaneSegment trunk = sim.Lanes.Network.SegmentsOf("blue").OrderByDescending(s => s.Lanes.Count).First();
        Console.WriteLine($"    chance on {lane.Name}: {chance:P0}; on the busiest trunk ({trunk.Lanes.Count} lanes): {sim.Traffic.ChanceOf("blue", trunk.Mid):P0}");
        Assert.True(sim.Traffic.ChanceOf("blue", trunk.Mid) >= chance, "a trunk at least as likely");
        Assert.True(sim.Traffic.ChanceOf("blue", new GeoPoint(-30, 170)) == 0, "far from every lane: none");

        sim.State.Points["blue"] = 10000;
        foreach (EscortLevel level in new[] { EscortLevel.None, EscortLevel.Light, EscortLevel.Strong })
        {
            foreach (SupplyLane near in sim.Traffic.LanesNear("blue", segment.Mid))
                sim.Attrition.SetEscortLevel(near.Key, level);
            int drawn = 0, tries = 400;
            for (int i = 0; i < tries; i++)
            {
                var engagement = new Engagement { Id = 50000 + (int)level * 1000 + i, Point = segment.Mid, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
                var traffic = sim.Traffic.For(engagement, new List<BattleUnit>()).Where(t => t.Group.SideId == "blue").ToList();
                if (traffic.Count == 0)
                    continue;
                drawn++;
                TaskForce group = traffic.Single().Group;
                int merchants = group.Ships.Count(h => sim.Catalog.Ship(h.UnitIni).Merchant), escorts = group.Ships.Count - merchants;
                Assert.True(merchants >= 2 && merchants <= 4, $"2-4 merchants ({merchants})");
                Assert.True(escorts == (level == EscortLevel.None ? 0 : level == EscortLevel.Light ? 1 : 2), $"{level}: {escorts} escorts");
                Assert.True(group.Ships.Where(h => !sim.Catalog.Ship(h.UnitIni).Merchant).All(h => h.UnitIni == sim.Supply.EscortFor("blue", group.Nation)), "the depot's escort class");
                Assert.True(group.Convoy?.LaneKey != null && sim.Traffic.LanesNear("blue", segment.Mid).Any(l => l.Key == group.Convoy.LaneKey) && !sim.State.TaskForces.Contains(group),
                            "a convoy of a lane there, no campaign unit");
                Assert.True(GeoPoint.DistanceNm(traffic.Single().Placement.Position, segment.Mid) <= Lanes.CorridorNm + LaneNetwork.SampleNm, "placed on its lane by the battle");
                Assert.True(sim.Traffic.For(engagement, new List<BattleUnit>()).Single(t => t.Group.SideId == "blue").Group == group, "planned again: the same group");
            }
            Console.WriteLine($"    {level}: traffic in {drawn} of {tries} battles ({(double)drawn / tries:P0}, chance {chance:P0})");
            Assert.InRange((double)drawn / tries, chance - 0.07, chance + 0.07, $"{level}: the share of battles with traffic");
        }
    }

    // (Rework N3: lane traffic costs the pool only, NOT the result) A battle whose only losses are our
    // traffic's merchants: no defeat, no points or value to the enemy, nothing in ConvoysStruck nor any AI's convoy memory; the pool and
    // the lane pay. Auto-resolved through the real exchange first (which must still run with it), then that result applied.
    public static void TrafficMerchantsLostAreNoDefeat()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Quiet(sim);
        TaskForce enemy = Boat(sim, GeoPoint.Offset(segment.Mid, 0, 15), unit: "test_ffg", name: "Red SAG");
        TaskForce ours = Boat(sim, GeoPoint.Offset(segment.Mid, 180, 15), side: "blue", unit: "test_ffg", name: "Blue SAG");
        BattlePlan plan = null;
        for (int i = 0; i < 50 && plan == null; i++)
        {
            var engagement = new Engagement { Id = sim.State.NextId(), Point = segment.Mid, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            engagement.Contacts.Add(ours);
            engagement.Contacts.Add(enemy);
            sim.State.PendingEngagement = engagement;
            var deployment = new Deployment();
            deployment.TaskForces.Add(ours);
            BattlePlan planned = sim.Battles.Plan(engagement, deployment, autoResolved: true);
            if (planned.Units.Any(u => u.TaskForce?.Convoy?.LaneKey != null && u.SideId == "blue"))
                plan = planned;
        }
        Assert.True(plan != null, "a battle with our traffic in it");
        Assert.True(AutoResolve.Resolve(plan, sim.Catalog, 11) != null, "auto-resolved with it");
        List<BattleUnit> merchants = plan.Units.Where(u => u.SideId == "blue" && Scoring.LaneTrafficMerchant(sim.Catalog, u)).ToList();
        Assert.True(merchants.Count >= 2, "its merchants");
        int struck = sim.State.ConvoysStruck.Values.Sum(l => l.Count), memory = sim.State.AiSides.Values.Sum(a => a.ConvoyLosses.Count);
        double pool = sim.Flow.TonnageOf("blue");
        sim.Battles.Apply(plan, new HashSet<string>(merchants.Select(m => m.Tag)), 1, autoResolved: true);
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Outcome != "Defeat" && !report.Enemy.Victory && report.Enemy.ValueDestroyed == 0 && report.Enemy.Points == 0
                    && report.Player.ShipsLost == 0 && report.Player.Lost.Count == merchants.Count && report.Player.Lost.All(l => l.EndsWith("(lane traffic)")),
                    $"not a defeat ({report.Outcome}, enemy destroyed {report.Enemy.ValueDestroyed}, points {report.Enemy.Points}): " + string.Join(", ", report.Player.Lost));
        Assert.True(sim.State.ConvoysStruck.Values.Sum(l => l.Count) == struck && sim.State.AiSides.Values.Sum(a => a.ConvoyLosses.Count) == memory,
                    "no convoy struck, no AI convoy memory");
        Assert.True(sim.Flow.TonnageOf("blue") < pool, "the pool paid");
    }

    // Through a battle planned and auto-resolved, then applied: the traffic is in the plan when drawn, fights, and what it lost comes off
    // the pool and onto its lane; its merchants cost no war will (only its escorts', as warships), and the group is gone after it.
    public static void TrafficLossesFeedThePoolAndTheLane()
    {
        CampaignSim sim = Fixture();
        sim.State.NewRules = true;
        WarWill.Start(sim.State);
        var (segment, lane) = Quiet(sim);
        sim.State.Points["blue"] = 10000;
        sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Light);
        foreach (SupplyLane near in sim.Traffic.LanesNear("blue", segment.Mid))
            sim.Attrition.SetEscortLevel(near.Key, EscortLevel.Light);
        TaskForce enemy = Boat(sim, GeoPoint.Offset(segment.Mid, 0, 15), unit: "test_ffg", name: "Red SAG");
        TaskForce ours = Boat(sim, GeoPoint.Offset(segment.Mid, 180, 15), side: "blue", unit: "test_ffg", name: "Blue SAG");
        BattlePlan plan = null;
        Engagement engagement = null;
        for (int i = 0; i < 50 && plan == null; i++)
        {
            engagement = new Engagement { Id = sim.State.NextId(), Point = segment.Mid, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            engagement.Contacts.Add(ours);
            engagement.Contacts.Add(enemy);
            sim.State.PendingEngagement = engagement;
            var deployment = new Deployment();
            deployment.TaskForces.Add(ours);
            BattlePlan planned = sim.Battles.Plan(engagement, deployment, autoResolved: true);
            if (planned.Units.Any(u => u.TaskForce?.Convoy?.LaneKey != null && u.SideId == "blue"))
                plan = planned;
        }
        Assert.True(plan != null, "a battle with our traffic in it");
        List<BattleUnit> traffic = plan.Units.Where(u => u.TaskForce?.Convoy?.LaneKey != null && u.SideId == "blue").ToList();
        TaskForce group = traffic[0].TaskForce;
        List<BattleUnit> merchants = traffic.Where(u => sim.Catalog.Ship(u.UnitIni).Merchant).ToList();
        BattleUnit escort = traffic.Single(u => !sim.Catalog.Ship(u.UnitIni).Merchant);
        Assert.True(merchants.Count >= 2 && merchants.All(m => m.Kind == BattleUnitKind.Ship) && escort.Hull.Id == group.Convoy.EscortId, "its merchants and its Light escort");

        // (The real exchange runs on it, then a result of 2 merchants and the escort lost is applied.)
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, sim.Catalog, 7);
        Assert.True(outcome != null, "auto-resolved");
        var destroyed = new HashSet<string> { merchants[0].Tag, merchants[1].Tag, escort.Tag };
        double pool = sim.Flow.TonnageOf("blue"), merchant = sim.Flow.MerchantTonnageOf("blue"), will = WarWill.Of(sim.State, "blue");
        int sinkings = sim.State.SeaLanes.Sinkings.Sum(s => s.Merchants);
        sim.Battles.Apply(plan, destroyed, 1, autoResolved: true);
        Assert.True(Math.Abs(pool - sim.Flow.TonnageOf("blue") - 2 * merchant) < 1e-6, "2 merchants off the pool");
        Assert.True(sim.State.SeaLanes.Sinkings.Sum(s => s.Merchants) == sinkings + 2
                    && sim.State.SeaLanes.Sinkings.Any(s => s.SideId == "blue" && s.Merchants == 2 && GeoPoint.DistanceNm(s.At, segment.Mid) <= Lanes.CorridorNm + 1), "on its lane");
        double lost = will - WarWill.Of(sim.State, "blue");
        Assert.True(Math.Abs(lost - WarWill.Rules(sim.State).warship) < 1e-9 && !sim.State.WarWill.ConvoysLost.Contains(group.Id),
                    $"the escort a warship lost, no convoy lost: -{lost}");
        Assert.True(!sim.State.TaskForces.Contains(group) && sim.State.PendingEngagement == null, "the group gone, the battle over");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains($"Our traffic on the") && m.Text.Contains("2 merchants lost, and 1 of its escorts")), "told");
    }

    // --- A week of it --------------------------------------------------------------------------------------

    private static readonly Dictionary<string, (NavGrid Nav, IUnitCatalog Catalog)> Real = new Dictionary<string, (NavGrid, IUnitCatalog)>();

    // Each playable campaign run for 7 days from its start with the game's units of its year, hour by hour (contacts not fought), at the
    // attack shares in force (LaneFlow.AttackShareOf by escort level; none bought here: 0.125 % since 1.0.3): each side's tonnage sunk by the abstract
    // attacks a day (t, and of its need), its pool and its lanes under 30 % at the day's end (printed; the numbers for the report). The
    // other shares weighed: AttackShareProbe.
    public static void AWeekOfAttritionInEachCampaign() => Probe(null);

    // The week at the other flat shares probed for comparison, 0.5 % and 1 % of the need an attack (set by
    // escort level instead: AWeekOfAttritionInEachCampaign): only with DCM_PROBE set (three weeks of three
    // campaigns are too long for every run), e.g. DCM_PROBE=1 dotnet run ... -- AttackShareProbe.
    public static void AttackShareProbe()
    {
        if (Environment.GetEnvironmentVariable("DCM_PROBE") == null)
            return;
        foreach (double share in new[] { 0.005, 0.01 })
            Probe(share);
    }

    private static void Probe(double? share)
    {
        Console.WriteLine($"    --- attack share {(share is double flat ? $"{flat:P2}" : "by escort level (0.5 / 0.25 / 0.1 %)")} of the need ---");
        foreach (string folder in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
            if (!Real.TryGetValue(folder, out var kept))
                Real[folder] = kept = (new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds),
                                       SnapshotCatalog.Load(definition.start.Year));
            var sim = new CampaignSim(StateFactory.Create(definition, kept.Catalog), kept.Nav, kept.Catalog);
            if (share is double each)
                sim.Attrition.ShareOf = _ => each;
            List<string> sides = sim.State.Definition.sides.Select(s => s.id).ToList();
            var sunk = sides.ToDictionary(s => s, s => 0.0);
            var attacks = sides.ToDictionary(s => s, s => 0);
            sim.Attrition.Attacked += a =>
            {
                sunk[a.Segment.SideId] += a.Tonnes;
                attacks[a.Segment.SideId]++;
            };
            int Cut(string side) => sim.Lanes.Network.LanesOf(side).Count(l => sim.Lanes.QualityOf(l).Quality < Lanes.InterdictedBelow);
            // ((Rework N4) The AI reacting: its groups diverted to its lanes (covers, lane hunters; the most at once in the day), the points its
            // escorts cost it, its escort levels at the day's end.)
            var paid = sides.ToDictionary(s => s, s => 0);
            sim.Attrition.Paid += (side, points) => paid[side] += points;
            var diverted = sides.ToDictionary(s => s, s => 0);
            int Diverted(string side) => sim.State.AiSides.TryGetValue(side, out DynamicCampaignMod.Core.AI.SideAiState ai)
                ? ai.Tasks.Count(t => t is DynamicCampaignMod.Core.AI.CoverLaneTask || t is DynamicCampaignMod.Core.AI.InterceptTask { Why: DynamicCampaignMod.Core.AI.Commander.LaneHuntWhy }
                                      || t is DynamicCampaignMod.Core.AI.LaneTask { Kind: DynamicCampaignMod.Core.AI.LaneTask.Hunt } h && h.Lane.StartsWith(DynamicCampaignMod.Core.AI.LaneTask.Hunt + ":lane"))
                : 0;
            string Levels(string side) => string.Join("/", new[] { EscortLevel.Light, EscortLevel.Strong }.Select(l => sim.Lanes.Network.LanesOf(side).Count(x => LaneAttrition.LevelOf(sim.State, x) == l)));
            Console.WriteLine($"    {folder}: " + string.Join(", ", sides.Select(s => $"{s} pool {sim.Flow.PoolShareOf(s):P0}, {sim.Lanes.Network.LanesOf(s).Count()} lanes, {Cut(s)} under 30 %")));
            for (int day = 1; day <= 7; day++)
            {
                foreach (string side in sides)
                {
                    sunk[side] = 0;
                    attacks[side] = 0;
                    paid[side] = 0;
                    diverted[side] = 0;
                }
                double slowest = 0;
                for (int h = 0; h < 24; h++)
                {
                    sim.State.PendingEngagement = null;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    sim.Advance(sim.State.Now.AddHours(1));
                    if (sim.State.Now.Hour % 6 == 0)
                        slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
                    foreach (string side in sides)
                        diverted[side] = Math.Max(diverted[side], Diverted(side));
                }
                Console.WriteLine($"      day {day}: " + string.Join("; ", sides.Select(s => $"{s} {attacks[s]} attacks, {sunk[s]:N0} t sunk ({(sim.Flow.NeedOf(s) > 0 ? sunk[s] / sim.Flow.NeedOf(s) : 0):P1} of need), pool {sim.Flow.PoolShareOf(s):P0}, {Cut(s)} lanes under 30 %"
                                                                          + (sim.State.IsPlayerSide(s) ? "" : $", AI: {diverted[s]} groups on its lanes, {paid[s]} escort points, Light/Strong lanes {Levels(s)}")))
                                  + $" (slowest attack hour {slowest:0} ms)");
            }
        }
    }

    // --- War will, and the save ---------------------------------------------------------------------------

    // -1 a day ((1.0.4, the statistics study: lanePerDay, 3) for each of the side's lanes under 30 %, no cap, charged at the day's end: a lane cut half a day costs half of it; the
    // cause names it. Nothing under the classic rules.
    public static void InterdictedLanesCostWarWill()
    {
        CampaignSim sim = Fixture();
        sim.State.NewRules = true;
        WarWill.Start(sim.State);
        sim.Attrition.Update();
        var (segment, lane) = Quiet(sim);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        // ((ECONOMY-6) Those cut at the start by their weakest segments, each once.)
        int cut = sim.Lanes.Network.LanesOf("blue").Where(l => sim.Lanes.QualityOf(l).Quality < Lanes.InterdictedBelow).Select(l => sim.Lanes.QualityOf(l).Weakest.Id).Distinct().Count();
        sim.Attrition.Update();
        // (From now, for 12 hours, the lane's segment held at 10 %.)
        double before = WarWill.Of(sim.State, "blue");
        for (int h = 1; h < 24; h++)
        {
            sim.Lanes.StateOf(segment).Quality = h <= 12 ? 10 : 100;
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Attrition.Update();
        }
        List<WarWillChange> changes = sim.State.WarWill.Changes.Where(c => c.SideId == "blue" && c.Kind == WarWillCause.Lane).ToList();
        Assert.True(changes.Count == 1 && Math.Abs(changes[0].Amount - (-(12 + 24.0 * cut) / 24 * WarWill.Rules(sim.State).lanePerDay)) < 1e-6 && changes[0].Cause.Contains(lane.Name),
                    $"one change, half a day for our lane (and a day each for the {cut} cut at the start): "
                    + string.Join(" | ", changes.Select(c => $"{c.Amount:0.###} {c.Cause}")));
        Console.WriteLine($"    {changes[0].Cause}: {changes[0].Amount:0.###}");

        CampaignSim classic = Fixture();
        Assert.True(!classic.State.NewRules, "(classic rules)");
        classic.Lanes.StateOf(Quiet(classic).Segment).Quality = 10;
        Hours(classic, 30);
        Assert.True(!classic.State.WarWill.Changes.Any(c => c.Kind == WarWillCause.Lane), "classic rules: no war will");
    }

    // ((ECONOMY-6) A bad segment several lanes share costs its side once a day, not once a lane; its cause names its
    // lanes.)
    public static void ASharedSegmentCostsOnce()
    {
        CampaignSim sim = Fixture();
        sim.State.NewRules = true;
        WarWill.Start(sim.State);
        sim.Attrition.Update();
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        List<SupplyLane> cutAtStart = sim.Lanes.Network.LanesOf("blue").Where(l => sim.Lanes.QualityOf(l).Quality < Lanes.InterdictedBelow).ToList();
        int cut = cutAtStart.Select(l => sim.Lanes.QualityOf(l).Weakest.Id).Distinct().Count();
        LaneSegment shared = sim.Lanes.Network.SegmentsOf("blue").Where(s => s.Lanes.Count >= 2 && s.Lanes.All(l => !cutAtStart.Contains(l)))
            .OrderByDescending(s => s.Lanes.Count).ThenBy(s => s.Id, StringComparer.Ordinal).First();
        sim.Attrition.Update();
        for (int h = 1; h <= 24; h++)
        {
            sim.Lanes.StateOf(shared).Quality = 10;
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Attrition.Update();
        }
        List<WarWillChange> changes = sim.State.WarWill.Changes.Where(c => c.SideId == "blue" && c.Kind == WarWillCause.Lane).ToList();
        Assert.True(changes.Count == 1 && Math.Abs(changes[0].Amount - (-(23 + 24.0 * cut) / 24 * WarWill.Rules(sim.State).lanePerDay)) < 1e-6 && shared.Lanes.Take(2).All(l => changes[0].Cause.Contains(l.Name) || changes[0].Cause.Contains("more")),
                    $"{shared.Lanes.Count} lanes through it, cost once (and once each for the {cut} segments cut at the start): "
                    + string.Join(" | ", changes.Select(c => $"{c.Amount:0.###} {c.Cause}")));
    }

    // The escort levels, the attrition's clocks and the hours counted are saved and loaded as they were (fields with defaults: the golden
    // saves load, with no escorts and nothing counted).
    public static void EscortLevelsSaveAndLoad()
    {
        CampaignSim sim = Fixture();
        var (segment, lane) = Quiet(sim);
        sim.State.Points["blue"] = 100;
        sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Strong);
        sim.Lanes.StateOf(segment).Quality = 10;
        Hours(sim, 3);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Escorts", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        Assert.True(loaded.SeaLanes.Escorts.TryGetValue(lane.Key, out LaneEscort escort) && escort.Level == EscortLevel.Strong && escort.SideId == "blue", "the level");
        Assert.True(loaded.SeaLanes.AttritionThrough == sim.State.SeaLanes.AttritionThrough && loaded.SeaLanes.AttritionDay == sim.State.SeaLanes.AttritionDay
                    && loaded.SeaLanes.InterdictedHours.SequenceEqual(sim.State.SeaLanes.InterdictedHours), "the clocks and the hours counted");
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(resumed.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Strong && resumed.Attrition.DailyCostOf("blue") == LaneAttrition.StrongCost, "read back after a load");
        Assert.True(CampaignSave.FormatVersion == 6, "no format change (6 since rework P1)");
    }
}
