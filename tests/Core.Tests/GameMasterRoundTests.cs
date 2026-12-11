using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1, game master takeover, package 1: the one switch; rows 7, 20, 21, 23, 30,
// 38) The game master owns the round of a side it runs for (Rhythm.OwnsSide, Commander.GameMasterRound) on East Asia 1985 as the mod ships it:
// no base defence from 100 to 300 nm outside the share (row 7), the defence within 100 nm uncounted and after the share (row 20), his landing
// met by groups within 300 nm of it (row 21: RhythmTests.TheDefenceAgainstHisLandingPassesWithin300Nm), the old commander's kinds of task let
// go (RetireOld); with "gameMaster": false the old round.
internal static class GameMasterRoundTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static double Strength(CampaignSim sim, TaskForce t) => Commander.StrengthOf(sim.Catalog, t);

    private static void Plan(CampaignSim sim)
    {
        Ai(sim).NextPlan = sim.State.Now;
        sim.AI.Update();
    }

    private static readonly string[] DefenceWhy = { "intercepting a threat to our bases", "defending a depot", "intercepting a landing force" };

    // A spot `nm` off a red naval base (not a depot) on open water, every other red base farther; the bearing its red group comes from (60 nm
    // further out on the same side).
    internal static (GeoPoint At, GeoPoint RedAt) Spot(CampaignSim sim, double nm)
    {
        List<BaseDefinition> red = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red).ToList();
        foreach (BaseDefinition b in red.Where(b => b.kind == BaseKind.NavalBase && !sim.State.IsDepot(b)).OrderBy(b => b.id, StringComparer.Ordinal))
            for (int bearing = 0; bearing < 360; bearing += 15)
            {
                GeoPoint at = GeoPoint.Offset(sim.State.Position(b), bearing, nm), from = GeoPoint.Offset(at, bearing, 60);
                if (sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM) && sim.Orders.Nav.IsOpenWater(from, NavGrid.OpenWaterDepthM)
                    && red.All(o => GeoPoint.DistanceNm(sim.State.Position(o), at) >= nm - 1)
                    && sim.State.Definition.bases.Where(o => sim.State.IsDepot(o)).All(o => GeoPoint.DistanceNm(sim.State.Position(o), at) > Commander.DepotThreatNm))
                    return (at, from);
            }
        throw new InvalidOperationException($"no spot {nm} nm off a red naval base");
    }

    // The scene: red's groups all busy (RhythmTests.Busy) but one surface group of the share's kind, free at sea at `redAt`, of a strength in
    // [`least`, `most`] times his; his DESRON 15 at `at`, held by red.
    private static (TaskForce His, TaskForce Ours, string Region) Scene(CampaignSim sim, GeoPoint at, GeoPoint redAt, double least, double most)
    {
        SideAiState ai = Ai(sim);
        TaskForce his = RhythmTests.AtSea(sim, "DESRON 15", at);
        double s = Strength(sim, his);
        RhythmTests.Busy(sim);
        TaskForce ours = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                         && !sim.State.Definition.patrols.Any(p => p.force == t.Name) && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                                         && Strength(sim, t) >= least * s && Strength(sim, t) <= most * s)
            .OrderBy(t => t.Id).FirstOrDefault();
        Assert.True(ours != null, $"(a red surface group of {least}-{most} of his {s})");
        ai.Tasks.RemoveAll(t => t.MoverId == ours.Id);
        RhythmTests.AtSea(sim, ours.Name, redAt);
        sim.State.IntelOf(Red).Contacts[his.Id] = new Contact { MoverId = his.Id, Kind = ContactKind.Surface, Position = his.Position, LastSeen = sim.State.Now,
                                                               Count = his.Ships.Count, Identified = true };
        return (his, ours, Rhythm.RegionKey(sim.State, at));
    }

    private static List<InterceptTask> At(CampaignSim sim, TaskForce his) =>
        Ai(sim).Tasks.OfType<InterceptTask>().Where(c => c.TargetId == his.Id && !c.Homeward).ToList();

    private static string Told(CampaignSim sim, IEnumerable<InterceptTask> chases) =>
        string.Join("; ", chases.Select(c => $"{sim.State.Mover(c.MoverId)?.Name}: {c.Why}{(c.HomeDefence ? " (home defence)" : "")}"));

    // --- The switch ---------------------------------------------------------------------------------------------------------------

    // East Asia, red taken over: the game master owns red's round; not blue's (the player's); not before the takeover; not with "gameMaster":
    // false; not in the tests' frozen campaign (no sea regions).
    public static void TheGameMasterOwnsTheRoundOfASideItRunsFor()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        Assert.True(Rhythm.OwnsSide(sim.State, Red), "red, taken over: owned");
        Assert.True(!Rhythm.OwnsSide(sim.State, Blue), "blue, the player's: never");
        Ai(sim).TakenOver = false;
        Assert.True(!Rhythm.OwnsSide(sim.State, Red), "before the takeover: not owned");
        CampaignSim off = GameMasterWorlds.Start("east_asia_1985", Blue, d => d.ai.gameMaster = false);
        off.AI.Memory(Red).TakenOver = true;
        Assert.True(!Rhythm.OwnsSide(off.State, Red), "\"gameMaster\": false: not owned");
        CampaignSim frozen = TestWorld.NewSim();
        foreach (string side in frozen.State.Definition.sides.Select(x => x.id).Where(x => !frozen.State.IsPlayerSide(x)))
        {
            frozen.AI.Memory(side).TakenOver = true;
            Assert.True(!Rhythm.OwnsSide(frozen.State, side), $"the frozen campaign (no sea regions): {side} not owned");
        }
    }

    // ((The sectors guard) Every shipped campaign the game master runs for has sea regions: the switch can be on in each.)
    public static void EveryGameMasterCampaignHasSeaRegions()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignSim sim = GameMasterWorlds.Start(id);
            if (sim.State.Definition.ai?.gameMaster == false)
                continue;
            Assert.True(Rhythm.Paced(sim.State), $"{id}: sea regions (Sectors)");
        }
    }

    // --- Row 7: no base defence from 100 to 300 nm --------------------------------------------------------------------------------

    // His group 150 nm off a red naval base, a red group in reach under his own top: what goes at him is the share's, counted in his region, never
    // the old "threat to our bases" chase nor a home defence.
    public static void At150NmTheShareGoesCountedNeverTheOldDefence()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, redAt) = Spot(sim, 150);
        double top = Rhythm.Of(sim.State).High;
        var (his, ours, region) = Scene(sim, at, redAt, 0.3, top - 0.05);
        Plan(sim);
        List<InterceptTask> chases = At(sim, his);
        Assert.True(chases.Count > 0, $"(the share sends at him: {TaskOf(sim, ours)})");
        Assert.True(chases.All(c => !c.HomeDefence && !DefenceWhy.Contains(c.Why)), $"never the old defence: {Told(sim, chases)}");
        sim.AI.Rhythm.Measure(Red, Ai(sim));
        Assert.True(RhythmTests.Pace(sim, region).Committed > 0, $"counted in his region ({RhythmTests.Pace(sim, region).Committed})");
    }

    private static string TaskOf(CampaignSim sim, TaskForce t) => Ai(sim).TaskOf(t.Id)?.Describe(sim.State) ?? "no task";

    // --- Row 20: the defence within 100 nm, uncounted, after the share ------------------------------------------------------------

    // In Back's quiet in his region: his group 80 nm off a red naval base still draws the home defence (past the quiet, uncounted: Committed 0);
    // 200 nm off, nothing.
    public static void InBacksQuietThe80NmDefencePassesThe200NmDoesNot()
    {
        foreach (double nm in new[] { 80.0, 200.0 })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            var (at, redAt) = Spot(sim, nm);
            var (his, ours, region) = Scene(sim, at, redAt, Commander.InterceptShare + 0.05, 10);
            Ai(sim).Rhythm.QuietUntil[region] = sim.State.Now.AddHours(12);
            Plan(sim);
            List<InterceptTask> chases = At(sim, his);
            if (nm > Commander.DefendingNm)
            {
                Assert.True(chases.Count == 0, $"{nm} nm in the quiet: nothing ({Told(sim, chases)})");
                continue;
            }
            Assert.True(chases.Count == 1 && chases[0].HomeDefence && chases[0].MoverId == ours.Id && chases[0].Why == "intercepting a threat to our bases",
                        $"{nm} nm in the quiet: the home defence ({Told(sim, chases)}; {TaskOf(sim, ours)})");
            sim.AI.Rhythm.Measure(Red, Ai(sim));
            Assert.True(RhythmTests.Pace(sim, region) is not RegionPace p || p.Committed == 0, $"not counted ({RhythmTests.Pace(sim, region)?.Committed})");
            Assert.True(Rhythm.TargetOf(chases[0]) == null && sim.AI.Rhythm.Attacking(chases[0]) == null, "neither a target nor an attack of the rhythm's");
        }
    }

    // (It is the defence of its bases, nothing more) The home defence at his group 80 nm off a red naval base ends at
    // the plan once he is past ThreatNm of every base of red's: given up there as a leash ends a chase, not followed far out.
    public static void TheHomeDefenceEndsPastThreatNmOfEveryBase()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, redAt) = Spot(sim, 80);
        var (his, ours, region) = Scene(sim, at, redAt, Commander.InterceptShare + 0.05, 10);
        Ai(sim).Rhythm.QuietUntil[region] = sim.State.Now.AddHours(12);
        Plan(sim);
        Assert.True(At(sim, his).Any(c => c.HomeDefence && c.MoverId == ours.Id), $"(the home defence: {Told(sim, At(sim, his))})");
        // He sails on, past 300 nm of every red base: it ends.
        GeoPoint far = new[] { 400, 600, 800, 1000, 1200 }.SelectMany(nm => Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, nm)))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red)
                                                                                         .All(b => GeoPoint.DistanceNm(sim.State.Position(b), p) > Commander.ThreatNm + 20));
        his.Position = far;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.State.IntelOf(Red).Contacts[his.Id] = new Contact { MoverId = his.Id, Kind = ContactKind.Surface, Position = far, LastSeen = sim.State.Now,
                                                               Count = his.Ships.Count, Identified = true };
        Plan(sim);
        Assert.True(!Ai(sim).Tasks.Any(t => t is InterceptTask { HomeDefence: true } c && c.TargetId == his.Id)
                    && Ai(sim).GaveUpChase.ContainsKey(InterceptTask.ChaseKey(ours.Id, his.Id)),
                    $"past 300 nm of every red base: the home defence over ({TaskOf(sim, ours)})");
    }

    // A shadow of red's at his group (a task that never attacks) does not stand in the way of the home defence at him 80
    // nm off a red naval base. (Red's one free group over his top: the share sends nothing, the defence sends it.)
    public static void AShadowDoesNotHoldTheHomeDefence()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, redAt) = Spot(sim, 80);
        var (his, ours, region) = Scene(sim, at, redAt, Rhythm.Of(sim.State).High + 0.05, 10);
        SideAiState ai = Ai(sim);
        TaskForce shadow = sim.State.TaskForces.First(t => t.SideId == Red && t != ours && t.Convoy == null && t.Ships.Count >= 2 && sim.Invasions.Battalions(t) == 0
                                                           && Commander.KindOf(sim.State, sim.Catalog, t) is Commander.GroupKind.SurfaceAction or Commander.GroupKind.Asw
                                                           && !sim.State.Definition.patrols.Any(p => p.force == t.Name));
        RhythmTests.AtSea(sim, shadow.Name, GeoPoint.Offset(at, GeoPoint.BearingDeg(redAt, at), 60));
        ai.Tasks.RemoveAll(t => t.MoverId == shadow.Id);
        var shadowing = new InterceptTask { Id = sim.State.NextId(), MoverId = shadow.Id, TargetId = his.Id, Why = "shadowing the enemy", Shadow = true, Since = sim.State.Now,
                                            ShadowUntil = sim.State.Now.AddHours(Rhythm.ShadowHours) };
        ai.Tasks.Add(shadowing);
        Plan(sim);
        List<InterceptTask> chases = At(sim, his);
        Assert.True(chases.Any(c => c.HomeDefence && c.MoverId == ours.Id), $"the home defence goes all the same ({Told(sim, chases)}; {TaskOf(sim, ours)})");
        Assert.True(ai.Tasks.Contains(shadowing), $"(the shadow still on him: {TaskOf(sim, shadow)})");
    }

    // Not in the quiet, 80 nm off a red naval base, a red group in reach under his own top: the share goes first (counted, not a home defence)
    // and the defence adds nothing on top.
    public static void At80NmTheShareGoesFirstAndTheDefenceAddsNothing()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        var (at, redAt) = Spot(sim, 80);
        var (his, ours, region) = Scene(sim, at, redAt, 0.3, Rhythm.Of(sim.State).High - 0.05);
        Plan(sim);
        List<InterceptTask> chases = At(sim, his);
        Assert.True(chases.Count == 1 && !chases[0].HomeDefence && !DefenceWhy.Contains(chases[0].Why), $"the share's chase, alone: {Told(sim, chases)}");
        sim.AI.Rhythm.Measure(Red, Ai(sim));
        Assert.True(RhythmTests.Pace(sim, region).Committed > 0, "counted");
    }

    // With "gameMaster": false the old commander's 150 nm defence still comes (the old round, word for word).
    public static void WithTheGameMasterOffTheOldDefenceRuns()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue, d => d.ai.gameMaster = false);
        sim.State.Intel.Clear();
        sim.State.NoShipCap = true;
        sim.State.NoFarSea = true;
        RhythmTests.AllHome(sim);
        var (at, redAt) = Spot(sim, 150);
        var (his, ours, _) = Scene(sim, at, redAt, Commander.InterceptShare + 0.05, 10);
        Assert.True(!Rhythm.OwnsSide(sim.State, Red), "(not owned)");
        // (Red's depots each guarded by another group already, so that the old round's GuardDepots does not take ours.)
        SideAiState ai = Ai(sim);
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red))
            if (sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && t != ours && t.Convoy == null && t.Ships.Count > 0
                                                        && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = sim.State.Position(depot), Since = sim.State.Now });
            }
        Plan(sim);
        List<InterceptTask> chases = At(sim, his);
        Assert.True(chases.Any(c => c.Why == "intercepting a threat to our bases" && !c.HomeDefence), $"the old defence at 150 nm: {Told(sim, chases)}; {TaskOf(sim, ours)}");
    }

    // --- RetireOld ---------------------------------------------------------------------------------------------------------------

    // An older save's tasks of the old commander's kinds (a box off a captured port, a sortie box, a scout, a blockade, a barrier, a lane cover, a
    // depot's guard) let go at the first plan; a barrier inside its 48 h hold and a hunt's box stay.
    public static void TheOldCommandersTasksAreLetGo()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        List<TaskForce> red = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !sim.State.Definition.patrols.Any(p => p.force == t.Name))
            .OrderBy(t => t.Id).Take(10).ToList();
        Assert.True(red.Count == 10, "(ten red groups)");
        GeoPoint c = sim.State.Position(sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == Red));
        AiTask Give(int i, AiTask task)
        {
            ai.Tasks.RemoveAll(t => t.MoverId == red[i].Id);
            task.Id = sim.State.NextId();
            task.MoverId = red[i].Id;
            task.Since = sim.State.Now;
            ai.Tasks.Add(task);
            return task;
        }
        // (Each box held where its group is (one point: it holds there), so that none ends by itself at the step: what goes, RetireOld let go.)
        LaneTask Box(int i, string kind, DateTime onStation = default)
        {
            var box = new LaneTask { Kind = kind, Lane = (kind ?? "lane") + ":test" + i, Name = "test", Center = red[i].Position, OnStationSince = onStation, Plotted = true };
            box.Points.Add(red[i].Position);
            return (LaneTask)Give(i, box);
        }
        string segment = sim.Lanes.Network.SegmentsOf(Red).First().Id;
        var gone = new List<AiTask>
        {
            Box(0, LaneTask.Approach), Box(1, LaneTask.Sortie), Box(2, LaneTask.Scout), Box(3, LaneTask.Blockade), Box(4, LaneTask.SubBlockade), Box(5, null),
            Give(6, new CoverLaneTask { SegmentId = segment }),
            Give(7, new StationTask { AnchorId = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == Red).id, Guard = true, Point = c }),
        };
        var kept = new List<AiTask> { Box(8, null, sim.State.Now.AddHours(-1)), Box(9, LaneTask.Hunt) };
        Assert.True(gone.All(t => Commander.RetiredKind(sim.State, ai, t)) && kept.All(t => !Commander.RetiredKind(sim.State, ai, t)), "(the kinds as RetiredKind reads them)");
        Plan(sim);
        Assert.True(gone.All(t => !ai.Tasks.Contains(t)), "let go: " + string.Join(", ", gone.Where(ai.Tasks.Contains).Select(t => t.Describe(sim.State))));
        Assert.True(ai.Tasks.Contains(kept[0]), $"a barrier inside its 48 h hold stays ({TaskOf(sim, red[8])}, at sea {red[8].AtSea})");
        Assert.True(ai.Tasks.Contains(kept[1]), $"a hunt's box stays ({TaskOf(sim, red[9])})");
        Assert.True(!ai.Tasks.Any(t => Commander.RetiredKind(sim.State, ai, t)), "no retired kind after the plan: "
                    + string.Join(", ", ai.Tasks.Where(t => Commander.RetiredKind(sim.State, ai, t)).Select(t => t.Describe(sim.State))));
    }

    // ((Rows 23, 30, 38 and the passes never called) A day of East Asia, his fleet out: no plan of red's leaves a task of a retired kind, no
    // scouting box, no lane cover; and no chase of red's is the old 100-300 nm defence.)
    public static void ADayOfEastAsiaGivesNoRetiredKind()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0).OrderBy(t => t.Id).ToList())
        {
            GeoPoint home = t.Position;
            GeoPoint? target = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(home, (t.Id * 37 + i * 15) % 360, 250))
                .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
            if (target == null || sim.Orders.Sortie(t) != null)
                continue;
            sim.Orders.SetCourse(t, target.Value, append: false, enterPort: false);
        }
        var faults = new List<string>();
        int plans = 0;
        DateTime end = sim.State.Now.AddHours(24), through = default;
        while (sim.State.Now < end)
        {
            sim.Advance(sim.State.Now.AddMinutes(30));
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Held = false;
            if (ai.CastThrough == through)
                continue;
            through = ai.CastThrough;
            plans++;
            foreach (AiTask t in ai.Tasks.Where(t => Commander.RetiredKind(sim.State, ai, t) && t.Since >= sim.State.Now.AddMinutes(-30)))
                faults.Add($"{sim.State.Now:HH:mm} {t.Describe(sim.State)}");
            foreach (InterceptTask c in ai.Tasks.OfType<InterceptTask>().Where(c => !c.Homeward && c.Since >= sim.State.Now.AddMinutes(-30) && c.Why == "intercepting a threat to our bases" && !c.HomeDefence))
                faults.Add($"{sim.State.Now:HH:mm} old defence: {c.Describe(sim.State)}");
        }
        Assert.True(plans >= 20, $"(red's plans: {plans})");
        Assert.True(faults.Count == 0, string.Join(" | ", faults.Take(10)));
    }
}
