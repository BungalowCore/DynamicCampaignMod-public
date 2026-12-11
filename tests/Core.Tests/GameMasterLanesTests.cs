using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1, game master takeover, package 2: chases, hunts and lanes; rows 8-15, 34-37 and 55,
// one a week per area, subs must be found) On East Asia 1985 as the mod ships it, red owned by the game master
// (Rhythm.OwnsSide): the hunts for his boats through the gate with no 100 nm bypass and counted (rows 9, 10), the lane hunt of his boats only
// (row 11), the convoy raid counted (row 8), about one lane raider a sea region a week and no barriers or standing blockades (rows 12-15), a
// troop convoy's escort group made with it (row 34, Red Storm Rising), a sunk boat's patrol let lapse (row 35), only lane work sinking his
// tonnage (row 55); with "gameMaster": false the old round.
internal static class GameMasterLanesTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static void Plan(CampaignSim sim)
    {
        Ai(sim).NextPlan = sim.State.Now;
        sim.AI.Update();
    }

    private static string Tasks(CampaignSim sim) => string.Join("; ", Ai(sim).Tasks.Select(t => t.Describe(sim.State)));

    // A red group whose template answers a submarine (Rhythm.AnswersSubmarine: what Commander.SubHunter sends on the game master's side), the
    // first by id; at sea at `at`, its task gone.
    private static TaskForce Hunter(CampaignSim sim, GeoPoint at)
    {
        TaskForce hunter = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0
                                                          && !sim.State.Definition.patrols.Any(p => p.force == t.Name)
                                                          && GroupTemplates.TemplateOf(sim.State, sim.Catalog, t) is GroupTemplateDefinition template && Rhythm.AnswersSubmarine(template)
                                                          && !Rhythm.PatrolTemplate(template))
            .OrderBy(t => t.Id).FirstOrDefault();
        Assert.True(hunter != null, "(a red group that answers a submarine)");
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == hunter.Id);
        return RhythmTests.AtSea(sim, hunter.Name, at);
    }

    // A blue submarine group at sea at `at`, held by red's units (a fresh contact).
    private static TaskForce HisBoat(CampaignSim sim, GeoPoint at)
    {
        TaskForce boat = sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)))
            .OrderBy(t => t.Id).First();
        RhythmTests.AtSea(sim, boat.Name, at);
        Held(sim, boat, ContactKind.Submarine);
        return boat;
    }

    // A new red nuclear attack boat (a Victor III, full), in port at `portId` or at sea at `at`.
    private static TaskForce NewBoat(CampaignSim sim, string portId, GeoPoint at)
    {
        const string unit = "wp_ssn_victor3";
        var boat = new TaskForce { Id = sim.State.NextId(), Name = "New boat " + sim.State.TaskForces.Count, SideId = Red, Nation = "Soviet", PortId = portId, Position = at };
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = "Victor III", Fuel = 1 };
        Logistics.Fill(hull, sim.Catalog.Ship(unit));
        boat.Ships.Add(hull);
        boat.SpeedKnots = Logistics.SpeedOf(boat, sim.Catalog);
        sim.State.TaskForces.Add(boat);
        return boat;
    }

    private static void Held(CampaignSim sim, TaskForce his, ContactKind kind) =>
        sim.State.IntelOf(Red).Contacts[his.Id] = new Contact { MoverId = his.Id, Kind = kind, Position = his.Position, LastSeen = sim.State.Now, Count = his.Ships.Count, Identified = true };

    // --- Rows 9 and 10: the hunts, gated, counted --------------------------------------------------------------------------------

    // His boat 80 nm off a red naval base, a red hunter 60 nm further out, the rest of red busy: in Back's quiet there no hunt (no 100 nm bypass on
    // a side the game master owns: the defence ring passes only Defend's own chase); out of it the hunt goes, with the asw slack, counted in his
    // region.
    public static void AHuntAt80NmIsTheGatesAndCounted()
    {
        foreach (bool quiet in new[] { true, false })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            var (at, redAt) = GameMasterRoundTests.Spot(sim, 80);
            RhythmTests.Busy(sim);
            TaskForce boat = HisBoat(sim, at);
            TaskForce hunter = Hunter(sim, redAt);
            string region = Rhythm.RegionKey(sim.State, at);
            if (quiet)
                Ai(sim).Rhythm.QuietUntil[region] = sim.State.Now.AddHours(12);
            Plan(sim);
            List<AiTask> hunts = Ai(sim).Tasks.Where(t => t is InterceptTask { Why: "hunting a submarine", Homeward: false } i && i.TargetId == boat.Id
                                                          || t is LaneTask { Kind: LaneTask.Hunt } l && l.Lane == LaneTask.Hunt + ":" + boat.Id).ToList();
            if (quiet)
            {
                Assert.True(hunts.Count == 0, $"in the quiet, 80 nm off its base: no hunt ({Tasks(sim)})");
                continue;
            }
            Assert.True(hunts.Count == 1 && hunts[0] is InterceptTask { HomeDefence: false }, $"out of the quiet: the hunt ({Tasks(sim)})");
            sim.AI.Rhythm.Measure(Red, Ai(sim));
            Assert.True(RhythmTests.Pace(sim, region).Committed > 0 && Ai(sim).Rhythm.CommittedIn.TryGetValue(hunts[0].MoverId, out string counted) && counted == region,
                $"counted in his region ({RhythmTests.Pace(sim, region).Committed})");
        }
    }

    // --- Row 11: the lane hunt, his boats only ------------------------------------------------------------------------------------

    // A red segment cut (5 %) far from red's bases, his boat and his surface group on it, both held, a red hunter in reach: the boat is hunted as
    // a lane raider (Commander.LaneHuntWhy, through the gate, counted); the surface group is never the lane hunt's (the share's, if any).
    public static void TheLaneHuntTakesHisBoatNeverHisSurfaceRaider()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        List<GeoPoint> redBases = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red).Select(b => sim.State.Position(b)).ToList();
        LaneSegment segment = sim.Lanes.Network.SegmentsOf(Red).Where(s => redBases.Min(p => GeoPoint.DistanceNm(p, s.Mid)) > Commander.HuntNm + 30
                                                                      && sim.Orders.Nav.IsOpenWater(s.Mid, NavGrid.OpenWaterDepthM))
            .OrderBy(s => s.Id, StringComparer.Ordinal).First();
        sim.Lanes.StateOf(segment).Quality = 5;
        RhythmTests.Busy(sim);
        TaskForce boat = HisBoat(sim, segment.Mid);
        TaskForce raider = RhythmTests.AtSea(sim, "DESRON 15", GeoPoint.Offset(segment.Mid, 90, 10));
        Held(sim, raider, ContactKind.Surface);
        TaskForce hunter = Hunter(sim, GameMasterWorlds.OpenWater(sim, segment.Mid, 100));
        Plan(sim);
        bool LaneHunt(AiTask t, int id) => t is InterceptTask { Why: Commander.LaneHuntWhy, Homeward: false } i && i.TargetId == id
                                           || t is LaneTask { Kind: LaneTask.Hunt } l && l.Lane == LaneTask.Hunt + ":lane" + id;
        AiTask hunt = Ai(sim).Tasks.FirstOrDefault(t => LaneHunt(t, boat.Id));
        Assert.True(hunt != null, $"his boat on the cut segment hunted ({Tasks(sim)})");
        Assert.True(!Ai(sim).Tasks.Any(t => LaneHunt(t, raider.Id)), $"never his surface raider by the lane hunt ({Tasks(sim)})");
        sim.AI.Rhythm.Measure(Red, Ai(sim));
        Assert.True(Ai(sim).Rhythm.CommittedIn.ContainsKey(hunt.MoverId), "the lane hunt counted");
    }

    // --- Row 8: the convoy raid, counted ------------------------------------------------------------------------------------------

    // His convoy at sea, held, a free red boat 100 nm off it: it is raided ("raiding an enemy convoy"), and the raid counts in the convoy's region.
    public static void AConvoyRaidIsCounted()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        TaskForce convoy = sim.Supply.Sail(Blue, sim.State.Base("yokosuka"), sim.State.Base("guam"), new BaseStock { ShipFuelT = 5000 }, fromDepot: false);
        Assert.True(convoy != null, "(his convoy sails)");
        GeoPoint at = GameMasterWorlds.OpenWater(sim, sim.State.Position(sim.State.Base("guam")), 500);
        convoy.Position = at;
        sim.Orders.SetCourse(convoy, sim.State.Position(sim.State.Base("guam")), append: false);
        Held(sim, convoy, ContactKind.Surface);
        RhythmTests.Busy(sim);
        // ((Packages 3-6, the extra rule: "1. Keep, but no extra chases") An idle boat at sea goes home and is not free to chase him; an arrival's
        // boat still waiting to be sent is (Commander.KeepsStation): this one such an arrival.)
        TimedAttackTests.ArriveAsTest(sim, NewBoat(sim, null, GameMasterWorlds.OpenWater(sim, at, 100)));
        Plan(sim);
        InterceptTask raid = Ai(sim).Tasks.OfType<InterceptTask>().FirstOrDefault(t => t.TargetId == convoy.Id && !t.Homeward);
        Assert.True(raid != null && raid.Why.StartsWith("raiding"), $"his convoy raided ({Tasks(sim)})");
        sim.AI.Rhythm.Measure(Red, Ai(sim));
        string region = Rhythm.RegionKey(sim.State, convoy.Position);
        Assert.True(RhythmTests.Pace(sim, region)?.Committed > 0 && Ai(sim).Rhythm.CommittedIn.TryGetValue(raid.MoverId, out string counted) && counted == region,
            $"in his region's Committed ({RhythmTests.Pace(sim, region)?.Committed})");
    }

    // --- Rows 12-15: lane raiders, one a region a week; no barriers, no standing blockades ----------------------------------------

    // 21 days of red's plans every 6 h (nothing moves: the decisions alone), the far-sea rule on: each sea region's lane raider (RhythmState.
    // LaneRaidAt) at most once in 7 days, only in a week whose one far-sea roll went (RhythmState.LaneWeek, Rhythm.FarRollOn); each raid's box
    // on a trunk of his LaneClearNm clear of his bases, on water, held RaiderStayHours; a lane raider's arrival never capital, a submarine group
    // in open ocean, else a submarine or a light group of four or fewer, placed on water; no submarine barrier, no blockade but the doorstep
    // peak's, no lane cover, ever.
    public static void LaneRaidersComeOneARegionAWeek()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        state.NoFarSea = false;
        SideAiState ai = Ai(sim);
        NavGrid nav = sim.Orders.Nav;
        List<GeoPoint> hisBases = state.Definition.bases.Where(b => state.OwnerOf(b.id) == Blue).Select(b => state.Position(b)).ToList();
        var seenTasks = new HashSet<int>();
        var seenArrivals = new HashSet<int>();
        var events = new Dictionary<string, List<DateTime>>(StringComparer.Ordinal);
        var weeks = new HashSet<string>(StringComparer.Ordinal);
        var faults = new List<string>();
        int boxes = 0, arrivals = 0;
        DateTime end = state.Now.AddDays(21);
        while (state.Now < end)
        {
            var before = new Dictionary<string, DateTime>(ai.Rhythm.LaneRaidAt, StringComparer.Ordinal);
            Plan(sim);
            List<Commander.Lane> trunks = sim.AI.Commander.EnemyTrunks(sim.AI.View(Red));
            foreach (var kv in ai.Rhythm.LaneRaidAt.Where(kv => !before.TryGetValue(kv.Key, out DateTime was) || was != kv.Value))
            {
                if (!events.TryGetValue(kv.Key, out List<DateTime> list))
                    events[kv.Key] = list = new List<DateTime>();
                if (list.Count > 0 && (kv.Value - list[list.Count - 1]).TotalDays < Commander.LaneRaidDays - 1e-9)
                    faults.Add($"{state.Now:MM-dd HH:mm} region {kv.Key}: a second lane raider within 7 days");
                list.Add(kv.Value);
                // (Only in a week whose one far-sea roll, at the region's busiest trunk on the week's first day, went (or where
                // his groups are counted).)
                Commander.Lane busiest = trunks.First(t => Rhythm.RegionKey(state, t.Center) == kv.Key);
                if (!Rhythm.FarRollOn(state, Red, busiest.Center, "lane", ai.Rhythm.LaneWeek[kv.Key]))
                    faults.Add($"{state.Now:MM-dd HH:mm} region {kv.Key}: a lane raider in a week whose far-sea roll failed");
                // (Never where his groups are counted.)
                if (Rhythm.HisCountedAt(state, ai, busiest.Center))
                    faults.Add($"{state.Now:MM-dd HH:mm} region {kv.Key}: a lane raider where his groups are counted");
            }
            foreach (var kv in ai.Rhythm.LaneWeek)
                weeks.Add($"{kv.Key}:{kv.Value:yyyyMMddHHmm}");
            foreach (Arrival a in ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Lane && seenArrivals.Add(a.Id)))
            {
                arrivals++;
                GroupTemplateDefinition template = GroupTemplates.ById(state, a.TemplateId);
                bool boat = a.Classes.All(sim.Catalog.IsSubmarine);
                if (a.Box == null || !a.Box.StartsWith(Commander.LaneRaid + ":") || sim.AI.Rhythm.CapitalTemplate(template) || Rhythm.PatrolTemplate(template)
                    || !boat && (a.Classes.Count > Commander.LightRaidShips || !sim.AI.Cast.OwnWaters(Red, a.Region)))
                    faults.Add($"{state.Now:MM-dd HH:mm} a lane raider's arrival {a.TemplateId} [{string.Join(",", a.Classes)}] for {a.Region}, box {a.Box}");
            }
            foreach (AiTask task in ai.Tasks.Where(t => seenTasks.Add(t.Id)))
            {
                if (task is CoverLaneTask || task is LaneTask { Kind: null or LaneTask.Blockade, Distraction: false }
                    || task is LaneTask { Kind: LaneTask.SubBlockade, Distraction: false } sub && !ai.Rhythm.DoorstepCounted.ContainsKey(sub.MoverId))
                    faults.Add($"{state.Now:MM-dd HH:mm} given: {task.Describe(state)}");
                if (!(task is LaneTask { Kind: Commander.LaneRaid, Distraction: false } box) || ai.Rhythm.DoorstepCounted.ContainsKey(box.MoverId))
                    continue;
                boxes++;
                if (Math.Abs(box.Hours - Rhythm.RaiderStayHours) > 1e-9 || hisBases.Min(p => GeoPoint.DistanceNm(p, box.Center)) < Commander.LaneClearNm
                    || !nav.IsOpenWater(box.Center, 0))
                    faults.Add($"{state.Now:MM-dd HH:mm} a lane raid's box: {box.Describe(state)}, {box.Hours} h, {hisBases.Min(p => GeoPoint.DistanceNm(p, box.Center)):0} nm from his bases");
            }
            state.Now = state.Now.AddHours(6);
        }
        foreach (Arrival a in ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Lane && a.GroupId != 0 && a.At is GeoPoint))
            if (!nav.IsOpenWater(a.At.Value, a.Classes.All(sim.Catalog.IsSubmarine) ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM))
                faults.Add($"a lane raider placed off the water at {a.At}");
        int raids = events.Values.Sum(l => l.Count);
        Console.WriteLine($"    21 days: {raids} lane raiders in {events.Count} regions ({string.Join(", ", events.Select(e => $"{e.Key} {e.Value.Count}"))}); {weeks.Count} region-weeks opened; "
                          + $"{boxes} boxes, {arrivals} arrivals");
        Assert.True(raids > 0, "(some lane raiders came)");
        Assert.True(events.Values.All(l => l.Count <= 3), "at most one a region a week");
        Assert.True(faults.Count == 0, string.Join(" | ", faults.Take(8)));
    }

    // ((Package 2) A lane raider given its box (a free boat, on its way, his task force at sea within its reach and held, the
    // rest of red busy) is never taken off it by the share on the way, nor in its 48 h on station.
    public static void ALaneRaiderKeepsItsBoxUntilItsStintEnds()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        LaneSegment segment = sim.Lanes.Network.SegmentsOf(Blue).OrderBy(s => s.Id, StringComparer.Ordinal).First(s => sim.Orders.Nav.IsOpenWater(s.Mid, NavGrid.SubmarineDepthM));
        TaskForce boat = NewBoat(sim, null, GameMasterWorlds.OpenWater(sim, segment.Mid, 150));
        TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, boat.Position, 80));
        Held(sim, his, ContactKind.Surface);
        var box = new LaneTask { Id = sim.State.NextId(), MoverId = boat.Id, Since = sim.State.Now, Kind = Commander.LaneRaid, Lane = Commander.LaneRaid + ":" + segment.Id,
                                 Name = "test", Center = segment.Mid, Hours = Rhythm.RaiderStayHours };
        box.Points.Add(segment.Mid);
        ai.Tasks.Add(box);
        string TaskOf() => ai.TaskOf(boat.Id)?.Describe(sim.State) ?? "no task";
        // (On its way: three plans.)
        for (int i = 0; i < 3; i++)
        {
            Plan(sim);
            Assert.True(ai.TaskOf(boat.Id) == box, $"on its way, plan {i + 1}: still its lane raid ({TaskOf()}; {Tasks(sim)})");
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        // (On station within its 48 h.)
        box.OnStationSince = sim.State.Now.AddHours(-1);
        boat.Position = segment.Mid;
        boat.Route.Clear();
        Plan(sim);
        Assert.True(ai.TaskOf(boat.Id) == box, $"on station within its 48 h: still its lane raid ({TaskOf()})");
        Assert.True(!ai.Tasks.OfType<InterceptTask>().Any(c => c.MoverId == boat.Id && c.TargetId == his.Id), "never sent at him meanwhile");
    }

    // (Rows 14 and 15: "inside the ship cap") A lane raider's arrival and a troop convoy's escort group are held to the cap: East Asia's start
    // stands far over it, so with the cap on no lane raider is decided.
    public static void ALaneRaiderIsInsideTheShipCap()
    {
        Assert.True(Rhythm.Capped(ArrivalPurpose.Lane) && Rhythm.Capped(ArrivalPurpose.Escort), "both purposes capped");
        CampaignSim sim = RhythmTests.EastAsia();
        sim.State.NoShipCap = false;
        LaneSegment segment = sim.Lanes.Network.SegmentsOf(Blue).OrderBy(s => s.Id, StringComparer.Ordinal).First(s => sim.Orders.Nav.IsOpenWater(s.Mid, NavGrid.SubmarineDepthM));
        int refused = sim.AI.Cast.CapRefused;
        Arrival arrival = sim.AI.Rhythm.LaneArrival(Red, Ai(sim), Rhythm.RegionKey(sim.State, segment.Mid), segment.Mid, Commander.LaneRaid + ":" + segment.Id, out bool capped);
        Assert.True(arrival == null && capped && sim.AI.Cast.CapRefused == refused + 1 && !Ai(sim).Arrivals.Any(a => a.Purpose == ArrivalPurpose.Lane),
            $"over the cap: none decided, refused once and said so ({sim.AI.Cast.CapRefused - refused} refusals)");
    }

    // ((Package 2: the near battle's guard) A lane raider is numbered on its own (SideAiState.LaneArrivalsMade, its id below 0):
    // the side-wide count every other arrival's seed reads is untouched, so the next everyday draw is the one it would have been without it.
    public static void ALaneRaiderNeverShiftsTheOtherArrivalsNumbering()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        LaneSegment segment = sim.Lanes.Network.SegmentsOf(Blue).OrderBy(s => s.Id, StringComparer.Ordinal).First(s => sim.Orders.Nav.IsOpenWater(s.Mid, NavGrid.SubmarineDepthM));
        string region = Rhythm.RegionKey(sim.State, segment.Mid);
        int made = ai.ArrivalsMade, lanes = ai.LaneArrivalsMade;
        Arrival lane = sim.AI.Rhythm.LaneArrival(Red, ai, region, segment.Mid, Commander.LaneRaid + ":" + segment.Id, out _);
        Assert.True(lane != null && lane.Id == -(lanes + 1) && ai.LaneArrivalsMade == lanes + 1 && ai.ArrivalsMade == made,
            $"its own count, its id below 0, the side-wide count untouched ({lane?.Id}; {made} -> {ai.ArrivalsMade})");
    }

    // ((The one switch) "gameMaster": false: no lane raider of the game master's, the old round's passes as before.
    public static void NoLaneRaidersWithTheGameMasterOff()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue, d => d.ai.gameMaster = false);
        Ai(sim).TakenOver = true;
        Assert.True(!Rhythm.OwnsSide(sim.State, Red), "(not owned)");
        for (int i = 0; i < 4; i++)
        {
            Plan(sim);
            sim.State.Now = sim.State.Now.AddHours(6);
        }
        Assert.True(Ai(sim).Rhythm.LaneRaidAt.Count == 0 && !Ai(sim).Arrivals.Any(a => a.Purpose == ArrivalPurpose.Lane), "no lane raider");
    }

    // RhythmState.LaneRaidAt and LaneWeek, SideAiState.LaneArrivalsMade saved and loaded; an older save without them loads with none.
    public static void LaneRaidAtSavesAndAnOlderSaveHasNone()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        DateTime when = sim.State.Now.AddHours(-30), week = sim.State.Now.AddHours(-40);
        Ai(sim).Rhythm.LaneRaidAt["test-region"] = when;
        Ai(sim).Rhythm.LaneWeek["test-region"] = week;
        Ai(sim).LaneArrivalsMade = 7;
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, Name = "lane raids" });
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.AiSides[Red].Rhythm.LaneRaidAt.TryGetValue("test-region", out DateTime back) && back == when
                    && loaded.AiSides[Red].Rhythm.LaneWeek.TryGetValue("test-region", out DateTime weekBack) && weekBack == week && loaded.AiSides[Red].LaneArrivalsMade == 7,
            $"saved and loaded ({refused})");
        string older = Regex.Replace(json, "\"(LaneRaidAt|LaneWeek)\"\\s*:\\s*\\{[^{}]*\\}\\s*,?", "");
        older = Regex.Replace(older, "\"LaneArrivalsMade\"\\s*:\\s*\\d+\\s*,?", "");
        Assert.True(older != json && !older.Contains("LaneWeek") && !older.Contains("LaneArrivalsMade"), "(the fields taken out)");
        CampaignState old = CampaignSave.Read(older, sim.State.Definition, out _, out string why);
        Assert.True(old != null && old.AiSides[Red].Rhythm.LaneRaidAt.Count == 0 && old.AiSides[Red].Rhythm.LaneWeek.Count == 0 && old.AiSides[Red].LaneArrivalsMade == 0,
            $"an older save: none ({why})");
    }

    // --- Row 34: a troop convoy's escort group ------------------------------------------------------------------------------------

    // Red Storm Rising, the Pact played, NATO owned: a US division's troop convoy sails from Norfolk with one escort group made there with it (the
    // smallest surface template listing "escort", never capital), on an escort task for that convoy, never counted in a region's share; at the
    // next minute it is at sea escorting it.
    public static void ATroopConvoySailsWithItsEscortGroup()
    {
        const string rsr = "atlantic_1972_red_storm_rising";
        CampaignDefinition definition = GameMasterWorlds.Def(rsr);
        definition.fogOfWar = true;
        IUnitCatalog catalog = RatingsTests.CatalogOf(1972);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Red, NewRules = true }), GameMasterWorlds.Nav(rsr), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NoShipCap = true;
        sim.State.Intel.Clear();
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.State.Flights.RemoveAll(f => f.SideId == Red);
        SideAiState nato = sim.AI.Memory(Blue);
        nato.TakenOver = true;
        nato.TakeoverAt = sim.State.Now;
        nato.LanesRedAtTakeover = sim.State.Definition.bases.Where(b => sim.State.LanesRed?.Invoke(b.id) == true).Select(b => b.id).ToList();
        for (int i = 0; i < 48 && sim.AI.Cast.MakeInPortRefusal(Blue, sim.State.Base("norfolk")) != null; i++)
            sim.State.Now = sim.State.Now.AddMinutes(30);
        Assert.True(Rhythm.OwnsSide(sim.State, Blue), "(NATO owned)");
        // ((Fix: the pool removed, it made the schedule complicated) The REFORGER convoy schedule went: a US standard
        // division aboard at Norfolk for Wilhelmshaven (FrontState.Voyages), its convoy sailed at the land war's hour, with the escort group.)
        var aboard = new DivisionVoyage
        {
            Division = new DivisionState { Id = sim.State.Fronts.NewDivisionId(), Name = "US 1st Armour Division", SideId = Blue, Nation = "US", Type = "armour", Strength = 100 },
            FromBaseId = "norfolk", ToBaseId = "wilhelmshaven",
        };
        sim.State.Fronts.Voyages.Add(aboard);
        sim.AI.TroopConvoys.RunUnrun();
        TaskForce convoy = sim.State.TaskForces.FirstOrDefault(t => t.Id == aboard.GroupId && aboard.GroupId != 0);
        Assert.True(convoy != null, "(the US division's convoy sails)");
        EscortTask escort = nato.Tasks.OfType<EscortTask>().FirstOrDefault(e => e.ConvoyId == convoy.Id);
        Assert.True(escort != null && sim.AI.TroopConvoys.EscortsMade >= 1, $"an escort task for it ({string.Join("; ", nato.Tasks.Select(t => t.Describe(sim.State)))})");
        TaskForce group = sim.State.TaskForces.First(t => t.Id == escort.MoverId);
        Arrival made = nato.Arrivals.FirstOrDefault(a => a.GroupId == group.Id);
        GroupTemplateDefinition template = made == null ? null : GroupTemplates.ById(sim.State, made.TemplateId);
        Assert.True(made != null && made.Purpose == ArrivalPurpose.Escort && made.PortId == "norfolk" && template != null && template.missions.Contains("escort")
                    && template.kind != "submarine" && !sim.AI.Rhythm.CapitalTemplate(template) && !Rhythm.PatrolTemplate(template),
            $"made at Norfolk from an escort template, never capital ({made?.TemplateId}, {made?.PortId})");
        double smallest = GroupTemplates.Of(sim.State, Blue).Where(t => t.kind != "submarine" && t.missions.Contains("escort") && !sim.AI.Rhythm.CapitalTemplate(t) && !Rhythm.PatrolTemplate(t))
            .Min(t => t.Least);
        Assert.True(template.Least == smallest, $"the smallest such template ({template.id} {template.Least}, the least {smallest})");
        Assert.True(sim.AI.Rhythm.Attacking(escort) == null, "never counted in a region's share");
        sim.AI.Memory(Blue).NextPlan = DateTime.MaxValue;
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(group.AtSea && group.Mission?.Kind == MissionKind.Escort, $"at sea escorting it ({group.Mission?.Kind}, at sea {group.AtSea})");
    }

    // --- Row 35: a sunk boat's patrol lapses ---------------------------------------------------------------------------------------

    // A red submarine standing patrol whose boats are gone (sunk): on red's owned round no free boat takes it over; on the old round
    // ("gameMaster": false) one does, as before.
    public static void ASunkBoatsPatrolLapses()
    {
        foreach (bool owned in new[] { true, false })
        {
            CampaignSim sim = owned ? RhythmTests.EastAsia() : GameMasterWorlds.Start("east_asia_1985", Blue, d => d.ai.gameMaster = false);
            List<string> before = Commander.EmptySubmarinePatrols(sim.State, sim.Catalog, Red).Select(p => p.force).ToList();
            PatrolDefinition patrol = sim.State.Definition.patrols.Where(p => !p.hold && !before.Contains(p.force)).OrderBy(p => p.force, StringComparer.Ordinal)
                .First(p => sim.State.TaskForces.Any(t => t.SideId == Red && t.Name == p.force && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni) && !s.UnitIni.Contains("_ssbn"))));
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Name == patrol.force);
            // (A free nuclear boat in port at red's naval base nearest the patrol, able to take it.)
            var middle = new GeoPoint(patrol.points.Average(p => p[0]), patrol.points.Average(p => p[1]));
            BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), middle)).First();
            NewBoat(sim, port.id, sim.State.Position(port));
            Assert.True(Commander.EmptySubmarinePatrols(sim.State, sim.Catalog, Red).Any(p => p.force == patrol.force), $"(the {patrol.force} gone)");
            Ai(sim).TakenOver = true;
            Plan(sim);
            bool refilled = sim.State.TaskForces.Any(t => t.SideId == Red && t.Name == patrol.force);
            Assert.True(refilled == !owned, owned ? $"owned: the {patrol.force} lapses" : $"the old round: a free boat takes the {patrol.force}");
        }
    }

    // --- Row 55: only lane work sinks his tonnage ---------------------------------------------------------------------------------

    // East Asia, the tests' plain catalogue, red owned: a red boat in the corridor of a quiet blue segment sinks nothing with no task or on a
    // chase of one of his warship groups, and sinks with a lane raid's box or on a chase of his convoy. With red not owned (before its
    // takeover) the idle boat sinks as before.
    public static void OnlyLaneWorkSinksHisTonnage()
    {
        int Attacks(bool owned, Func<CampaignSim, TaskForce, AiTask> task)
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.fogOfWar = false;
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog), GameMasterWorlds.Nav("east_asia_1985"), catalog);
            sim.State.Squadrons.Clear();
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            sim.State.Now = sim.State.Now.Date.AddDays(1);
            sim.Lanes.Update();
            sim.Attrition.Update();
            sim.AI.Memory(Red).TakenOver = owned;
            Assert.True(Rhythm.OwnsSide(sim.State, Red) == owned, $"(red owned {owned})");
            LaneSegment segment = sim.Lanes.Network.SegmentsOf(Blue).Where(s => s.LengthNm >= 60 && !s.Shared && sim.Lanes.StateOf(s).Causes.Count == 0)
                .OrderBy(s => s.Id, StringComparer.Ordinal).First();
            var boat = new TaskForce { Id = sim.State.NextId(), Name = "Test boat", SideId = Red, Position = segment.Mid };
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "test_ssn", Name = "Test boat" };
            Logistics.Fill(hull, sim.Catalog.Ship("test_ssn"));
            boat.Ships.Add(hull);
            sim.State.TaskForces.Add(boat);
            if (task?.Invoke(sim, boat) is AiTask given)
            {
                given.Id = sim.State.NextId();
                given.MoverId = boat.Id;
                given.Since = sim.State.Now;
                sim.AI.Memory(Red).Tasks.Add(given);
            }
            var attacks = new List<LaneAttack>();
            sim.Attrition.Attacked += attacks.Add;
            for (int h = 0; h < 6; h++)
            {
                sim.State.Now = sim.State.Now.AddHours(1);
                sim.Lanes.Update();
                sim.Attrition.Update();
            }
            return attacks.Count(a => a.Attacker == boat);
        }
        TaskForce HisGroup(CampaignSim sim, bool convoy)
        {
            // (At sea, off Yokosuka: a chase's target is a mover at sea.)
            var his = new TaskForce { Id = sim.State.NextId(), Name = convoy ? "His convoy" : "His group", SideId = Blue,
                                      Position = GameMasterWorlds.OpenWater(sim, sim.State.Position(sim.State.Base("yokosuka")), 60) };
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "test_ssn", Name = "His ship" };
            his.Ships.Add(hull);
            if (convoy)
                his.Convoy = new Convoy();
            sim.State.TaskForces.Add(his);
            return his;
        }
        LaneTask Raid(CampaignSim sim, TaskForce boat)
        {
            var box = new LaneTask { Kind = Commander.LaneRaid, Lane = Commander.LaneRaid + ":test", Name = "test", Center = boat.Position, Plotted = true, Hours = Rhythm.RaiderStayHours };
            box.Points.Add(boat.Position);
            return box;
        }
        int idleOwned = Attacks(true, null), chaseOwned = Attacks(true, (sim, boat) => new InterceptTask { TargetId = HisGroup(sim, false).Id, Why = "intercepting the enemy" });
        int raidOwned = Attacks(true, Raid), convoyOwned = Attacks(true, (sim, boat) => new InterceptTask { TargetId = HisGroup(sim, true).Id, Why = "raiding an enemy convoy" });
        int idleOld = Attacks(false, null);
        Assert.True(idleOwned == 0 && chaseOwned == 0, $"owned: an idle boat {idleOwned}, a chase of his warships {chaseOwned}: nothing sunk");
        Assert.True(raidOwned == 1 && convoyOwned == 1, $"owned: a lane raid {raidOwned}, a chase of his convoy {convoyOwned}: it sinks");
        Assert.True(idleOld == 1, $"not owned: the idle boat sinks as before ({idleOld})");
    }
}
