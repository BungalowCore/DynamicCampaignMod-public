using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1, game master takeover, packages 3 to 6 and the extra rule) On East Asia
// 1985 as the mod ships it, red taken over (Rhythm.OwnsSide):
// - package 3: an idle group at sea goes home idle (ReturnTask.Idle) instead of holding a station toward him, an idle submarine is not sent at him
//   from there (kept, but no extra chases), patrol craft put out only while he is within ThreatNm of their base, a threatened
//   port's group slips away unseen when he is not looking, the doctrine only mends;
// - package 4: red's units sweep for his submarines only (Knowledge.Thin), a raid's spotter is a Spot flight near the target, the battle's
//   datums hold his surface groups as they are;
// - package 5: the day's raids aimed by the rhythm, never into a quiet region; field sorties sized by the game master, none into a timed attack;
// - package 6: red earns nothing, its escorts free by rule, its traffic at a quarter of the chance, its styles pick which group goes.
// With "gameMaster": false the old rules, each test's second half.
internal static class GameMasterTakeoverTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static void Plan(CampaignSim sim)
    {
        Ai(sim).NextPlan = sim.State.Now;
        sim.AI.Update();
    }

    private static CampaignSim Classic()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue, d => d.ai.gameMaster = false);
        sim.State.Intel.Clear();
        RhythmTests.AllHome(sim);
        return sim;
    }

    private static TaskForce FreeRed(CampaignSim sim, Func<TaskForce, bool> what)
    {
        SideAiState ai = sim.AI.Memory(Red);
        TaskForce group = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !sim.State.Definition.patrols.Any(p => p.force == t.Name)
                                                         && Commander.ShareSends(sim.State, sim.Catalog, ai, t) && what(t))
            .OrderBy(t => t.Id).FirstOrDefault();
        Assert.True(group != null, "(a red group of the kind)");
        ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
        return group;
    }

    // ((Package 4) The spotter of a raid at `target` on a side whose units sweep thin (Knowledge.SpotterHolds): a red Spot flight up 50 nm from it,
    // as the older tests' SideIntel.Spotted stood for a spotter's sighting. Its flight, to take away again.)
    internal static Flight HoldWithSpotter(CampaignSim sim, TaskForce target, string side = Red)
    {
        var spotter = new Flight { Id = sim.State.NextId(), Name = "Spotter 9", SideId = side, UnitIni = "wp_tu-95rt", Position = GeoPoint.Offset(target.Position, 90, 50),
                                  FuelNm = 5000, MaxFuelNm = 5000 };
        sim.State.Flights.Add(spotter);
        sim.AI.Memory(side).Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Spot, MoverId = spotter.Id, TargetId = target.Id, Point = spotter.Position,
                                                           Launched = true, UpSince = sim.State.Now });
        return spotter;
    }

    private static bool Boats(CampaignSim sim, TaskForce t) => t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni));

    // --- Package 3, row 24 ----------------------------------------------------------------------------------------------------------

    // A red surface group at sea with nothing to do: home, idle (ReturnTask.Idle), no station toward him. With "gameMaster": false, the old station.
    public static void AnIdleGroupAtSeaGoesHomeIdle()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, _) = GameMasterRoundTests.Spot(sim, 150);
        RhythmTests.Busy(sim);
        // ((1.0.4, the statistics study's tuning: the capital group stays around and performs several
        // tasks rather than just retiring) A group with no capital ship: a capital group at sea holds a station instead (Rhythm.CapitalStays), below.)
        bool Capital(TaskForce t) => t.Ships.Any(s => Commander.RoleOf(sim.State, sim.Catalog, s) == Commander.ShipRole.Capital);
        TaskForce idle = FreeRed(sim, t => !Boats(sim, t) && t.Ships.Count >= 2 && !Capital(t));
        RhythmTests.AtSea(sim, idle.Name, at);
        Plan(sim);
        AiTask task = Ai(sim).TaskOf(idle.Id);
        Assert.True(task is ReturnTask { Idle: true }, $"home idle: {task?.Describe(sim.State) ?? "no task"} ({task?.GetType().Name})");

        CampaignSim with = RhythmTests.EastAsia();
        var (capitalAt, _) = GameMasterRoundTests.Spot(with, 150);
        RhythmTests.Busy(with);
        TaskForce capital = FreeRed(with, t => !Boats(with, t) && t.Ships.Any(s => Commander.RoleOf(with.State, with.Catalog, s) == Commander.ShipRole.Capital) && Commander.SortieKind(with.State, with.Catalog, t));
        RhythmTests.AtSea(with, capital.Name, capitalAt);
        Plan(with);
        AiTask stays = Ai(with).TaskOf(capital.Id);
        Assert.True(stays != null && !(stays is ReturnTask), $"a capital group at sea stays out: {stays?.Describe(with.State) ?? "no task"} ({stays?.GetType().Name})");

        // (The old round: Home's station, which its later passes (a sortie box, a front's task) may take up in the same round; never sent home idle.)
        CampaignSim old = Classic();
        SideAiState ai = old.AI.Memory(Red);
        TaskForce oldIdle = FreeRed(old, t => !Boats(old, t) && t.Ships.Count >= 2 && Commander.SortieKind(old.State, old.Catalog, t));
        var (oldAt, _) = GameMasterRoundTests.Spot(old, 150);
        RhythmTests.AtSea(old, oldIdle.Name, oldAt);
        ai.NextPlan = old.State.Now;
        old.AI.Update();
        AiTask oldTask = ai.TaskOf(oldIdle.Id);
        Assert.True(oldTask != null && !(oldTask is ReturnTask), $"\"gameMaster\": false: not sent home ({oldTask?.Describe(old.State) ?? "no task"})");
    }

    // ((The extra rule: kept, but no extra chases) A red attack submarine group idle at sea 60 nm from his DESRON 15 (every other
    // group busy): it goes home idle and is not sent at him.
    public static void AnIdleSubmarineGoesHomeAndIsNotSentAtHim()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, redAt) = GameMasterRoundTests.Spot(sim, 150);
        TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
        RhythmTests.Busy(sim);
        // (Every red boat in East Asia is a standing patrol's: one not held to a bastion, renamed off it, as TimedAttackTests.Arms does.)
        TaskForce boat = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Boats(sim, t) && !t.Ships.Any(s => s.UnitIni.Contains("_ssbn"))
                                                         && !sim.State.Definition.patrols.Any(p => p.force == t.Name && p.hold)).OrderBy(t => t.Id).First();
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == boat.Id);
        boat.Name += " (free)";
        RhythmTests.AtSea(sim, boat.Name, redAt);
        Plan(sim);
        AiTask task = Ai(sim).TaskOf(boat.Id);
        Assert.True(!(task is InterceptTask { TargetId: var target } && target == his.Id), $"not sent at him: {task?.Describe(sim.State)}");
        Assert.True(task is ReturnTask { Idle: true } && Ai(sim).IdleBoats.Contains(boat.Id), $"home idle, marked: {task?.Describe(sim.State) ?? "no task"}");

        CampaignState saved = CampaignSave.Read(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id }), sim.State.Definition, out _, out string why);
        Assert.True(saved != null && saved.AiSides[Red].IdleBoats.Contains(boat.Id), $"the mark saved and loaded ({why})");

        // ((The probe's scene) The boat docked in red's naval base nearest that spot, no task: marked (sent home idle), it is not
        // sent at him from port; unmarked, the same scene sends it at him, as before: what keeps it home is the mark alone.)
        foreach (bool marked in new[] { true, false })
        {
            CampaignSim docked = RhythmTests.EastAsia();
            TaskForce desron = RhythmTests.AtSea(docked, "DESRON 15", at);
            RhythmTests.Busy(docked);
            TaskForce sub = docked.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Boats(docked, t) && !t.Ships.Any(s => s.UnitIni.Contains("_ssbn"))
                                                                && !docked.State.Definition.patrols.Any(p => p.force == t.Name && p.hold)).OrderBy(t => t.Id).First();
            Ai(docked).Tasks.RemoveAll(t => t.MoverId == sub.Id);
            sub.Name += " (free)";
            BaseDefinition port = docked.State.Definition.bases.Where(b => docked.State.OwnerOf(b.id) == Red && b.kind == BaseKind.NavalBase)
                .OrderBy(b => GeoPoint.DistanceNm(docked.State.Position(b), redAt)).First();
            sub.PortId = port.id;
            sub.Position = docked.State.Position(port);
            sub.Route.Clear();
            if (marked)
                Ai(docked).IdleBoats.Add(sub.Id);
            Plan(docked);
            AiTask now = Ai(docked).TaskOf(sub.Id);
            bool chased = now is InterceptTask { TargetId: var t } && t == desron.Id;
            Assert.True(chased != marked, $"docked at {port.id}, {(marked ? "marked: not sent at him" : "unmarked: sent at him as before")} ({now?.Describe(docked.State) ?? "no task"})");
        }

        // (Gone from the map: its mark forgotten at the next plan.)
        Ai(sim).IdleBoats.Add(boat.Id);
        sim.State.TaskForces.Remove(boat);
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == boat.Id);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Plan(sim);
        Assert.True(!Ai(sim).IdleBoats.Contains(boat.Id), "left the map: its mark forgotten");
    }

    // --- Package 3, rows 26 and 27 ------------------------------------------------------------------------------------------------

    // Every blue group home: no red coastal patrol box anywhere. DESRON 15 at sea: a box only off a base within ThreatNm of him.
    public static void PatrolCraftPutOutOnlyWhileHeIsNear()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        Plan(sim);
        List<LaneTask> boxes = Ai(sim).Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Coastal).ToList();
        Assert.True(boxes.Count == 0, $"none with him in port: {string.Join(", ", boxes.Select(b => b.Lane))}");
        var (at, _) = GameMasterRoundTests.Spot(sim, 120);
        TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Plan(sim);
        boxes = Ai(sim).Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Coastal).ToList();
        foreach (LaneTask box in boxes)
        {
            string port = box.Lane.Split(':')[1];
            Assert.True(GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(port)), his.Position) <= Commander.ThreatNm, $"{box.Lane}: its base within {Commander.ThreatNm} nm of him");
        }
        Console.WriteLine($"    coastal boxes with him 120 nm off a red base: {boxes.Count}");
    }

    // --- Package 3, row 29 ---------------------------------------------------------------------------------------------------------

    // A red port far from him that a land front threatens: its idle group is taken off quietly. Looked at by him within the day: it sails instead.
    public static void AThreatenedPortsGroupSlipsAwayUnlessWatched()
    {
        foreach (bool watched in new[] { false, true })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            SideAiState ai = Ai(sim);
            List<GeoPoint> blue = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue).Select(b => sim.State.Position(b)).ToList();
            TaskForce group = sim.State.TaskForces.Where(t => t.SideId == Red && !t.AtSea && t.Convoy == null && t.Ships.Count >= 2 && ai.TaskOf(t.Id) == null
                                                              && sim.State.Base(t.PortId) is BaseDefinition b && b.kind == BaseKind.NavalBase
                                                              && blue.All(p => GeoPoint.DistanceNm(p, sim.State.Position(b)) > 400)
                                                              && sim.State.TaskForces.Count(o => o.SideId == Red && o.PortId == t.PortId) >= 2)
                .OrderBy(t => t.Id).FirstOrDefault();
            Assert.True(group != null, "(a red group in a red naval base far from him)");
            string port = group.PortId;
            sim.State.Fronts.Threats.Add(new BaseThreat { BaseId = port, SideId = Red, Since = sim.State.Now, Deadline = sim.State.Now.AddHours(24) });
            if (watched)
                sim.State.IntelOf(Blue).PortLooked[(sim.State.Definition.ColocatedPort(sim.State.Base(port)) ?? sim.State.Base(port)).id] = sim.State.Now;
            sim.AI.Commander.MaxReroutesThisRound = 0;
            Plan(sim);
            bool gone = !sim.State.TaskForces.Contains(group);
            if (!watched)
                Assert.True(gone || ai.TaskOf(group.Id) is ReturnTask, $"unwatched: removed quietly or sailing ({(gone ? "gone" : ai.TaskOf(group.Id)?.Describe(sim.State))})");
            if (!watched)
                Assert.True(gone, $"unwatched: removed quietly first ({ai.TaskOf(group.Id)?.Describe(sim.State) ?? "no task"})");
            else
                Assert.True(!gone, "watched within the day: not removed");
        }
    }

    // --- Package 3, row 31 ---------------------------------------------------------------------------------------------------------

    // The doctrine's round on red (Reorganised long ago): no group in port changes its ships but one under its template's least (it may only gain)
    // or over its most (it may only lose); no group is formed from the ships of two.
    public static void TheDoctrineOnlyMends()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        ai.Reorganised = DateTime.MinValue;
        var before = sim.State.TaskForces.Where(t => t.SideId == Red && !t.AtSea && t.Convoy == null && t.Ships.Count > 0)
            .ToDictionary(t => t.Id, t => (Group: t, Ships: new HashSet<int>(t.Ships.Select(s => s.Id)),
                                           Template: GroupTemplates.TemplateOf(sim.State, sim.Catalog, t)));
        Plan(sim);
        var owner = before.SelectMany(b => b.Value.Ships.Select(s => (Ship: s, Group: b.Key))).ToDictionary(x => x.Ship, x => x.Group);
        foreach (var (id, was) in before)
        {
            if (!sim.State.TaskForces.Contains(was.Group) || was.Group.AtSea || was.Template == null)
                continue;
            var now = new HashSet<int>(was.Group.Ships.Select(s => s.Id));
            bool shortOne = was.Ships.Count < was.Template.Least && was.Ships.Count > 1, over = was.Ships.Count > was.Template.Most;
            Assert.True(now.SetEquals(was.Ships) || shortOne && now.IsSupersetOf(was.Ships) || over && now.IsSubsetOf(was.Ships),
                        $"{was.Group.Name} ({was.Ships.Count} of {was.Template.Least}-{was.Template.Most}): {was.Ships.Count} ships, now {now.Count}");
        }
        foreach (TaskForce made in sim.State.TaskForces.Where(t => t.SideId == Red && !t.AtSea && !before.ContainsKey(t.Id) && t.Ships.Count > 0))
        {
            var from = made.Ships.Where(s => owner.ContainsKey(s.Id)).Select(s => owner[s.Id]).Distinct().ToList();
            Assert.True(from.Count <= 1, $"{made.Name}: formed from the ships of {from.Count} groups");
        }
    }

    // --- Package 4 ------------------------------------------------------------------------------------------------------------------

    // Red's sweep with DESRON 15 50 nm off a red naval base: no contact on him (a surface group), no spotter's sighting; the sweep is
    // SubmarinesOnly for red, Full for blue; with F7's "Enemy knowledge" off (EnemyBlind) and with "gameMaster": false, Full.
    public static void TheThinSweepLooksOnlyForHisSubmarines()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, _) = GameMasterRoundTests.Spot(sim, 50);
        TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
        Assert.True(Knowledge.UnitsSweep(sim.State, Red) == Knowledge.Sweep.SubmarinesOnly, $"red: {Knowledge.UnitsSweep(sim.State, Red)}");
        Assert.True(Knowledge.UnitsSweep(sim.State, Blue) == Knowledge.Sweep.Full, $"blue: {Knowledge.UnitsSweep(sim.State, Blue)}");
        sim.State.NextDetection = sim.State.Now;
        sim.Detection.Update();
        SideIntel intel = sim.State.IntelOf(Red);
        Assert.True(!intel.Contacts.ContainsKey(his.Id) && !intel.Spotted.ContainsKey(his.Id), "no contact or spotter's sighting on his surface group");
        Assert.True(intel.Contacts.Values.All(c => sim.State.Mover(c.MoverId) is TaskForce t && Boats(sim, t)), "only submarine groups held");
        sim.State.EnemyBlind = true;
        Assert.True(Knowledge.UnitsSweep(sim.State, Red) == Knowledge.Sweep.Full, "EnemyBlind: Full");
        sim.State.EnemyBlind = false;
        CampaignSim old = Classic();
        old.AI.Memory(Red).TakenOver = true;
        Assert.True(Knowledge.UnitsSweep(old.State, Red) == Knowledge.Sweep.Full, "\"gameMaster\": false: Full");
    }

    // A red Spot flight at DESRON 15, 100 nm from it: his group is spotted in red's view; at 150 nm, not.
    public static void ARaidsSpotterHoldsItsTargetWithin110Nm()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, _) = GameMasterRoundTests.Spot(sim, 150);
        TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
        foreach (var (nm, held) in new[] { (100.0, true), (150.0, false) })
        {
            var bear = new Flight { Id = sim.State.NextId(), Name = "Spotter 1", SideId = Red, UnitIni = "wp_tu-95rt", Position = GeoPoint.Offset(at, 90, nm) };
            sim.State.Flights.Add(bear);
            Ai(sim).Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Spot, MoverId = bear.Id, TargetId = his.Id, Point = bear.Position, Launched = true });
            KnownEnemy seen = sim.AI.View(Red).Enemies.First(e => e.MoverId == his.Id);
            Assert.True(seen.Spotted == held, $"a spotter {nm} nm off: spotted {seen.Spotted}");
            Ai(sim).Tasks.RemoveAll(t => t.MoverId == bear.Id);
            sim.State.Flights.Remove(bear);
        }
    }

    // The chain in the sim, nothing set by hand: Midway at sea in reach of red's bombers, clear of red's bases (no defence raid), red's units
    // holding nothing on her: at red's plan a Spot flight goes first and no raid; the sim stepped on, once the spotter is near her the day's raid
    // follows at a later plan.
    public static void ASpotterSentOutLetsTheRaidFollow()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        DailyStrikeTests.AnyTimeToday(sim, Red);
        // (The day's land strike flown already: its bombers are free for the raid.)
        ai.StrikesToday[Commander.BaseStrike].Flown = Commander.StrikesADay + 2;
        List<GeoPoint> redBases = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red).Select(b => sim.State.Position(b)).ToList();
        GeoPoint at = sim.State.Sectors.Labels.Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.AI.Rhythm.RaidHours(Red, p) != null
                                                          && redBases.All(b => GeoPoint.DistanceNm(b, p) > Commander.ThreatNm)).First();
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", at);
        Plan(sim);
        bool Strike() => ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == midway.Id);
        Assert.True(ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.TargetId == midway.Id) && !Strike(),
                    $"a spotter first, no raid ({string.Join("; ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
        for (int i = 0; i < 36 && !Strike(); i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Held = false;
            midway.Route.Clear();
        }
        Assert.True(Strike(), $"the raid follows its spotter ({string.Join("; ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
    }

    // A battle 100 nm from DESRON 15, red holding no contact on it: its datums hold him, identified, where he is. With "gameMaster": false none.
    public static void TheBattlesDatumsHoldHisSurfaceGroupsAsTheyAre()
    {
        foreach (bool owned in new[] { true, false })
        {
            CampaignSim sim = owned ? RhythmTests.EastAsia() : Classic();
            if (!owned)
                sim.AI.Memory(Red).TakenOver = true;
            var (at, _) = GameMasterRoundTests.Spot(sim, 150);
            TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
            sim.State.IntelOf(Red);
            var plan = new BattlePlan { Engagement = new Engagement { Id = 1, At = sim.State.Now, Point = GeoPoint.Offset(at, 0, 100), PlayerSideId = Blue, EnemySideId = Red } };
            List<DynamicCampaignMod.Core.BattleAI.IntelDatum> datums = DynamicCampaignMod.Core.BattleAI.BattlePictures.Datums(plan, sim.State, sim.Catalog, Red, 0, null, null);
            DynamicCampaignMod.Core.BattleAI.IntelDatum datum = datums.FirstOrDefault(d => d.MoverId == his.Id);
            if (owned)
                Assert.True(datum != null && datum.Identified && GeoPoint.DistanceNm(datum.Position, his.Position) < 1, $"owned: his group as a datum ({datums.Count} datums)");
            else
                Assert.True(datum == null, "\"gameMaster\": false: no datum without a contact");
        }
    }

    // --- Package 5 ------------------------------------------------------------------------------------------------------------------

    // DESRON 15 and another surface group of his at sea in two sea regions: the day's raid order holds both; with one region in Back's quiet,
    // only the other.
    public static void TheDaysRaidsAreAimedByTheRhythmNeverIntoAQuietRegion()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        var (at, _) = GameMasterRoundTests.Spot(sim, 150);
        // (His two strongest surface groups: both worth a raid.)
        List<TaskForce> strongest = sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count >= 2 && !Boats(sim, t))
            .OrderByDescending(t => Commander.StrengthOf(sim.Catalog, t)).ThenBy(t => t.Id).Take(2).ToList();
        TaskForce desron = RhythmTests.AtSea(sim, strongest[0].Name, at);
        string region = Rhythm.RegionKey(sim.State, at);
        TaskForce other = strongest[1];
        GeoPoint elsewhere = sim.State.Sectors.SectorIds.Where(r => r != region).Select(r => sim.State.Sectors.Labels[sim.State.Sectors.Index(r)])
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        RhythmTests.AtSea(sim, other.Name, elsewhere);
        sim.AI.Rhythm.Measure(Red, ai);
        List<int> order = sim.AI.Commander.StrikeOrder(sim.AI.View(Red), ai).Select(e => e.MoverId).ToList();
        Assert.True(order.Contains(desron.Id) && order.Contains(other.Id), $"both: [{string.Join(", ", order)}] ({desron.Id}, {other.Id})");
        ai.Rhythm.QuietUntil[region] = sim.State.Now.AddHours(12);
        order = sim.AI.Commander.StrikeOrder(sim.AI.View(Red), ai).Select(e => e.MoverId).ToList();
        Assert.True(!order.Contains(desron.Id) && order.Contains(other.Id), $"quiet there: only the other [{string.Join(", ", order)}]");
    }

    // A battle with DESRON 15's ships and none of red's: red's anti-ship sortie is the band's top of his strength, over SortieAntiShipRating; with a
    // timed attack's arm of red's in it, none; with "gameMaster": false, InterceptShare as before.
    public static void FieldSortiesAreSizedByTheGameMaster()
    {
        foreach (bool owned in new[] { true, false })
        {
            CampaignSim sim = owned ? RhythmTests.EastAsia() : Classic();
            if (!owned)
                sim.AI.Memory(Red).TakenOver = true;
            var (at, redAt) = GameMasterRoundTests.Spot(sim, 150);
            TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
            var plan = new BattlePlan { Engagement = new Engagement { Id = 1, At = sim.State.Now, Point = at, PlayerSideId = Blue, EnemySideId = Red } };
            foreach (Hull ship in his.Ships)
                plan.Units.Add(new BattleUnit { SideId = Blue, Kind = BattleUnitKind.Ship, TaskForce = his, Hull = ship, UnitIni = ship.UnitIni, Position = at });
            double strength = his.Ships.Sum(s => UnitRatings.Sum(UnitRatings.Class(sim.Catalog, s.UnitIni)));
            double share = owned ? Rhythm.Of(sim.State).High : Commander.InterceptShare;
            int want = Math.Max(Battles.SortieLeast, (int)Math.Ceiling(share * strength / Battles.SortieAntiShipRating));
            var (antiShip, _) = sim.Battles.SortieNeeds(plan);
            Assert.True(antiShip == want, $"{(owned ? "owned" : "\"gameMaster\": false")}: {antiShip} anti-ship, wanted {want}");
            if (!owned)
                continue;
            TaskForce arm = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !Boats(sim, t));
            Ai(sim).Tasks.RemoveAll(t => t.MoverId == arm.Id);
            Ai(sim).Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = arm.Id, TargetId = his.Id, AttackId = 1, Since = sim.State.Now });
            plan.Units.Add(new BattleUnit { SideId = Red, Kind = BattleUnitKind.Ship, TaskForce = arm, Hull = arm.Ships[0], UnitIni = arm.Ships[0].UnitIni, Position = redAt });
            Assert.True(sim.Battles.SortieNeeds(plan).AntiShip == 0, "a timed attack's arm in it: no anti-ship sortie");
        }
    }

    // --- Package 6 ------------------------------------------------------------------------------------------------------------------

    // A day's pay: red (owned) nothing, blue its income; with "gameMaster": false red is paid.
    public static void TheGameMastersSideEarnsNothing()
    {
        foreach (bool owned in new[] { true, false })
        {
            CampaignSim sim = owned ? RhythmTests.EastAsia() : Classic();
            if (!owned)
                sim.AI.Memory(Red).TakenOver = true;
            int red = sim.State.PointsOf(Red), income = sim.Economy.IncomePerDay(Red);
            sim.State.IncomePaidThrough = sim.State.Now.Date.AddDays(-1);
            sim.Economy.Update();
            Assert.True(income > 0, "(red's bases have income)");
            Assert.True(owned ? sim.State.PointsOf(Red) == red : sim.State.PointsOf(Red) == red + income,
                        $"{(owned ? "owned: unpaid" : "\"gameMaster\": false: paid")}: {red} -> {sim.State.PointsOf(Red)} (income {income})");
        }
    }

    // Red's escorts: an older save's Strong goes to Light at its plan, free (its lanes cost nothing); a Light lane secure 48 h stands down. Blue's
    // lanes still cost.
    public static void TheGameMastersEscortsAreFreeByRule()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SupplyLane lane = sim.Lanes.Network.LanesOf(Red).OrderBy(l => l.Key, StringComparer.Ordinal).First();
        Assert.True(sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Strong, free: true) == null, "(Strong set)");
        Plan(sim);
        Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.Light, $"Strong to Light: {LaneAttrition.LevelOf(sim.State, lane)}");
        Assert.True(sim.Attrition.DailyCostOf(Red) == 0, $"red's escorts cost nothing: {sim.Attrition.DailyCostOf(Red)}");
        if (Ai(sim).LaneWatch.TryGetValue(lane.Key, out LaneWatchRecord record) && record.SecureSince != default)
        {
            record.SecureSince = sim.State.Now.AddHours(-49);
            record.EscortChanged = DateTime.MinValue;
            sim.State.Now = sim.State.Now.AddMinutes(30);
            Plan(sim);
            Assert.True(LaneAttrition.LevelOf(sim.State, lane) == EscortLevel.None, $"secure 48 h: stood down ({LaneAttrition.LevelOf(sim.State, lane)})");
        }
        SupplyLane his = sim.Lanes.Network.LanesOf(Blue).OrderBy(l => l.Key, StringComparer.Ordinal).First();
        sim.Attrition.SetEscortLevel(his.Key, EscortLevel.Light, free: true);
        Assert.True(sim.Attrition.DailyCostOf(Blue) > 0, "his lanes still cost");
    }

    // The chance red's traffic joins a battle on its lane: 6.25 to 12.5 %; blue's on his own lane 25 to 50 %; with "gameMaster": false red's 25 to 50 %.
    public static void TheGameMastersTrafficJoinsAtAQuarterOfTheChance()
    {
        foreach (bool owned in new[] { true, false })
        {
            CampaignSim sim = owned ? RhythmTests.EastAsia() : Classic();
            if (!owned)
                sim.AI.Memory(Red).TakenOver = true;
            GeoPoint On(string side) => sim.Lanes.Network.LanesOf(side).Where(l => sim.State.OwnerOf(l.FromId) == side && sim.State.OwnerOf(l.ToId) == side)
                .OrderBy(l => l.Key, StringComparer.Ordinal).SelectMany(l => l.Segments).First().Mid;
            double red = sim.Traffic.ChanceOf(Red, On(Red)), blue = sim.Traffic.ChanceOf(Blue, On(Blue));
            double share = owned ? LaneTraffic.EnemyTrafficShare : 1;
            Assert.InRange(red, LaneTraffic.LeastChance * share - 1e-9, LaneTraffic.MostChance * share + 1e-9, $"red's chance ({(owned ? "owned" : "classic")})");
            Assert.InRange(blue, LaneTraffic.LeastChance - 1e-9, LaneTraffic.MostChance + 1e-9, "blue's chance");
        }
    }

    // Two red groups of about the same strength at about the same distance from a point outside red's fighters, the careful one nearer: the
    // bold one goes first; with the styles off, the order as it came.
    public static void StylesPickWhichGroupGoes()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        List<TaskForce> big = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && !Boats(sim, t) && EnemyCommanders.Big(sim.State, sim.Catalog, t)
                                                              && EnemyCommanders.OfGroup(sim.State, t.Id) != null).OrderBy(t => t.Id).ToList();
        (TaskForce A, TaskForce B) pair = default;
        foreach (TaskForce a in big)
            foreach (TaskForce b in big.Where(b => b.Id > a.Id))
            {
                double sa = Commander.StrengthOf(sim.Catalog, a), sb = Commander.StrengthOf(sim.Catalog, b);
                if (pair.A == null && Math.Abs(sa - sb) <= EnemyStyle.TradeTolerance * sa * 0.9)
                    pair = (a, b);
            }
        Assert.True(pair.A != null, $"(two big red groups with commanders, about as strong: {big.Count} big)");
        EnemyStyleTests.Only(EnemyCommanders.OfGroup(sim.State, pair.A.Id), EnemyStyleTests.TraitOf(EnemyStyle.Kind.Careful));
        EnemyStyleTests.Only(EnemyCommanders.OfGroup(sim.State, pair.B.Id), EnemyStyleTests.TraitOf(EnemyStyle.Kind.Bold));
        GeoPoint target = sim.State.Sectors.Labels.First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)
                                                              && sim.State.Squadrons.Where(s => s.SideId == Red).All(s => GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(s.BaseId)), p) > 900));
        RhythmTests.AtSea(sim, pair.A.Name, GeoPoint.Offset(target, 0, 100));
        RhythmTests.AtSea(sim, pair.B.Name, GeoPoint.Offset(target, 180, 110));
        Func<TaskForce, double> nm = t => GeoPoint.DistanceNm(t.Position, target);
        var able = new List<TaskForce> { pair.A, pair.B };
        List<TaskForce> ranked = sim.AI.Commander.StyleRank(sim.AI.View(Red), ai, able, nm, target);
        Assert.True(ranked.Count == 2 && ranked[0] == pair.B, $"the bold one first: {string.Join(", ", ranked.Select(t => t.Name))}");
        EnemyStyle.Enabled = false;
        try
        {
            ranked = sim.AI.Commander.StyleRank(sim.AI.View(Red), ai, able, nm, target);
            Assert.True(ranked.SequenceEqual(able), "styles off: as it came");
        }
        finally
        {
            EnemyStyle.Enabled = true;
        }
    }

    // Two big red groups with commanders of their own, about as strong, the first careful and the second bold (null when none can be had).
    private static (TaskForce Careful, TaskForce Bold) StyledPair(CampaignSim sim)
    {
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        List<TaskForce> big = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && !Boats(sim, t) && EnemyCommanders.Big(sim.State, sim.Catalog, t)
                                                              && EnemyCommanders.OfGroup(sim.State, t.Id) != null && Commander.ShareSends(sim.State, sim.Catalog, Ai(sim), t)).OrderBy(t => t.Id).ToList();
        foreach (TaskForce a in big)
            foreach (TaskForce b in big.Where(b => b.Id > a.Id))
                if (Math.Abs(Commander.StrengthOf(sim.Catalog, a) - Commander.StrengthOf(sim.Catalog, b)) <= EnemyStyle.TradeTolerance * Commander.StrengthOf(sim.Catalog, a) * 0.9)
                {
                    EnemyStyleTests.Only(EnemyCommanders.OfGroup(sim.State, a.Id), EnemyStyleTests.TraitOf(EnemyStyle.Kind.Careful));
                    EnemyStyleTests.Only(EnemyCommanders.OfGroup(sim.State, b.Id), EnemyStyleTests.TraitOf(EnemyStyle.Kind.Bold));
                    return (a, b);
                }
        return (null, null);
    }

    // ((Package 6, row 57; the plan's test "counts identical with styles off") His group in open ocean far from red's fighters, red's
    // fleet busy but for a careful and a bold big group of about the same strength near him (the careful one nearer, then the bold one nearer):
    // at red's plan as many of its groups are sent at him with the styles on as with them off, every time.
    public static void TheStylesNeverChangeHowManyGo()
    {
        foreach (string hisName in new[] { "DESRON 15", "CVBG Midway" })
            foreach (bool carefulNearer in new[] { true, false })
            {
                int Sent(bool styles)
                {
                    EnemyStyle.Enabled = styles;
                    try
                    {
                        CampaignSim sim = RhythmTests.EastAsia();
                        RhythmTests.Busy(sim);
                        var (careful, bold) = StyledPair(sim);
                        Assert.True(careful != null, "(two big red groups with commanders of their own, about as strong)");
                        GeoPoint target = sim.State.Sectors.Labels.First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)
                                                                              && sim.State.Squadrons.Where(s => s.SideId == Red).All(s => GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(s.BaseId)), p) > 900));
                        TaskForce his = RhythmTests.AtSea(sim, hisName, target);
                        foreach (TaskForce red in new[] { careful, bold })
                            Ai(sim).Tasks.RemoveAll(t => t.MoverId == red.Id);
                        RhythmTests.AtSea(sim, careful.Name, GeoPoint.Offset(target, 0, carefulNearer ? 100 : 110));
                        RhythmTests.AtSea(sim, bold.Name, GeoPoint.Offset(target, 180, carefulNearer ? 110 : 100));
                        Plan(sim);
                        return Ai(sim).Tasks.OfType<InterceptTask>().Count(t => t.TargetId == his.Id && !t.Homeward);
                    }
                    finally
                    {
                        EnemyStyle.Enabled = true;
                    }
                }
                int on = Sent(true), off = Sent(false);
                Console.WriteLine($"    at {hisName}, the careful group {(carefulNearer ? "nearer" : "farther")}: {on} sent with the styles, {off} without");
                Assert.True(on == off, $"at {hisName}, careful {(carefulNearer ? "nearer" : "farther")}: {on} sent with the styles, {off} without");
            }
    }

    // ((Package 6, row 57: "careful kept in port first in home stock and Leave") The order red's groups are looked at for leaving:
    // the careful group after every other of its kind (the cast's own or not), the rest in the state's order; the same groups; with the styles
    // off the old order.
    public static void ACarefulGroupIsTheLastToLeave()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (careful, bold) = StyledPair(sim);
        Assert.True(careful != null, "(two big red groups with commanders of their own)");
        List<TaskForce> ours = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0).ToList();
        ours.Remove(careful);
        ours.Insert(0, careful);
        List<TaskForce> order = Rhythm.LeaveOrder(sim.State, sim.Catalog, ours).ToList();
        bool cast = careful.Ships.Any(s => s.CastAdded);
        List<TaskForce> sameKind = order.Where(t => t.Ships.Any(s => s.CastAdded) == cast).ToList();
        Assert.True(order.Count == ours.Count && new HashSet<TaskForce>(order).SetEquals(ours), "the same groups");
        Assert.True(sameKind.IndexOf(careful) > sameKind.IndexOf(bold)
                    && sameKind.Where(t => EnemyStyle.OfGroup(sim.State, sim.Catalog, t) != EnemyStyle.Kind.Careful).All(t => sameKind.IndexOf(t) < sameKind.IndexOf(careful)),
                    $"the careful group last of its kind (at {sameKind.IndexOf(careful)} of {sameKind.Count})");
        EnemyStyle.Enabled = false;
        try
        {
            List<TaskForce> plain = Rhythm.LeaveOrder(sim.State, sim.Catalog, ours).ToList();
            Assert.True(plain.SequenceEqual(ours.Where(t => t.Ships.Any(s => s.CastAdded)).Concat(ours.Where(t => !t.Ships.Any(s => s.CastAdded)))), "styles off: the old order");
        }
        finally
        {
            EnemyStyle.Enabled = true;
        }
    }

    // ((Package 5, row 22) A group of his 70 nm off a red naval base (no other red base within 75 nm), held by a spotter, red's
    // ships busy, nothing struck before (no 24 h respite at it, no 4 h gap): its defence raid flies and marks the base for the day. The same
    // scene with that base already marked today (its day's defence raid flown at another group of his): no raid. The mark alone holds it.
    public static void ABasesSecondDefenceRaidThatDayIsRefused()
    {
        foreach (bool marked in new[] { false, true })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            SideAiState ai = Ai(sim);
            sim.State.Now = sim.State.Now.Date.AddHours(12);
            RhythmTests.Busy(sim);
            BaseDefinition home = null;
            GeoPoint at = default;
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red && b.kind == BaseKind.NavalBase).OrderBy(b => b.id, StringComparer.Ordinal))
            {
                for (int bearing = 0; bearing < 360 && home == null; bearing += 15)
                {
                    GeoPoint c = GeoPoint.Offset(sim.State.Position(b), bearing, 70);
                    if (sim.Orders.Nav.IsOpenWater(c, NavGrid.OpenWaterDepthM) && sim.AI.Rhythm.RaidHours(Red, c) != null
                        && sim.State.Definition.bases.Where(o => sim.State.OwnerOf(o.id) == Red).All(o => o == b || GeoPoint.DistanceNm(sim.State.Position(o), c) > 75))
                        (home, at) = (b, c);
                }
                if (home != null)
                    break;
            }
            Assert.True(home != null, "(a spot 70 nm off a red naval base, in reach of red's bombers)");
            TaskForce his = RhythmTests.AtSea(sim, sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count >= 3 && !Boats(sim, t)).OrderBy(t => t.Id).First().Name, at);
            HoldWithSpotter(sim, his);
            DailyStrikeTests.AnyTimeToday(sim, Red);
            // (The day's land strike flown already: its bombers are free for the raid.)
            ai.StrikesToday[Commander.BaseStrike].Flown = Commander.StrikesADay + 2;
            if (marked)
                ai.DefenceRaids[home.id] = sim.State.Now.Date;
            Plan(sim);
            int raids = ai.Tasks.OfType<AirMissionTask>().Count(x => x.Mission == AirMission.Strike && x.TargetId == his.Id);
            if (marked)
                Assert.True(raids == 0, $"{home.id} already defended today: no second defence raid ({raids})");
            else
                Assert.True(raids >= 1 && ai.DefenceRaids.TryGetValue(home.id, out DateTime day) && day == sim.State.Now.Date,
                            $"the day's defence raid flies, {home.id} marked ({raids}; {string.Join("; ", ai.Tasks.OfType<AirMissionTask>().Select(x => x.Describe(sim.State)))})");
        }
    }
}
