using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework P4, package D, "P4. Counters": a known group whose job is done; after a fight, and at the bases; shadowing just outside contact;
// any chaser, 1 in 3) After the fight, on East Asia 1985 as the mod ships it: a known group
// whose job is done shadows him just outside his contact range, then joins a timed attack or raids his lane, or falls back under its fighters
// weakened (Commander.KnownGroups); the shadow never opens the fight and is a raid's scout; a beaten group limping home gets two fighters, and a
// fresh group meets its chaser at a peak or in the Counter share, through Back's quiet (Commander.Rescues); his cripples are followed in the
// Counter share, never within 150 nm of his base (Commander.Cripples).
internal static class AfterTheFightTests
{
    private const string Red = "red", Blue = "blue";

    private static CampaignSim EastAsia(Difficulty difficulty = Difficulty.Normal) => RhythmTests.EastAsia(difficulty);

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at) => RhythmTests.AtSea(sim, name, at);

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Base(baseId));

    private static void PlanAt(CampaignSim sim, DateTime when)
    {
        sim.State.Now = when;
        Ai(sim).NextPlan = when;
        sim.AI.Update();
    }

    // A point of open water `nm` from `from` (Knevichi) more than Commander.ThreatNm from every base of red's (no defence of its bases in it).
    private static GeoPoint OffRed(CampaignSim sim, double nm, GeoPoint? from = null)
    {
        bool Clear(GeoPoint p) => sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Red)
            .All(b => GeoPoint.DistanceNm(sim.State.Position(b), p) > (sim.State.IsDepot(b) ? Commander.DepotThreatNm : Commander.ThreatNm) + 20);
        for (double d = nm; d <= nm + 300; d += 30)
            for (int i = 0; i < 24; i++)
            {
                GeoPoint p = GeoPoint.Offset(from ?? At(sim, "knevichi"), 15 * i, d);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Clear(p))
                    return p;
            }
        throw new InvalidOperationException("no open water clear of red's bases");
    }

    // A point on open water `nm` from `from`, the first 15-degree bearing from `first` on that is, and `also` holds.
    private static GeoPoint OpenFrom(CampaignSim sim, GeoPoint from, double nm, int first = 0, Func<GeoPoint, bool> also = null)
    {
        for (int i = 0; i < 24; i++)
        {
            GeoPoint p = GeoPoint.Offset(from, first + 15 * i, nm);
            if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && (also == null || also(p)))
                return p;
        }
        throw new InvalidOperationException($"no open water {nm} nm from {from}");
    }

    // Red's groups busy going home (RhythmTests.Busy) but `free`, made free at sea at `at` (no task, no route) when given.
    private static TaskForce Free(CampaignSim sim, TaskForce red, GeoPoint at)
    {
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == red.Id);
        if (!red.AtSea)
            sim.Orders.Sortie(red);
        red.Position = at;
        red.Route.Clear();
        red.LeavingPortUntil = default;
        return red;
    }

    // A red surface group the share sends (two warships or more, not held to a patrol) of strength under `cap`, not one of `not`.
    private static TaskForce RedSurface(CampaignSim sim, double cap, params TaskForce[] not) =>
        sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, Ai(sim), t)
                                        && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni) && !sim.State.Definition.patrols.Any(p => p.force == t.Name)
                                        && Commander.StrengthOf(sim.Catalog, t) < cap && !not.Contains(t));

    // ((Counters appear and work within 1,000 nm) The only red group under these scenes' caps is Chinese (the North Sea Fleet
    // Destroyer Flotilla), and three scenes put it, or the group of his it is to go at, far beyond China's home waters (up to 2,000 nm out),
    // where the commander now sends it home first (CommanderHomeWaters, tested in HomeWatersTests). Those scenes test P4's counters, not the
    // home waters: run with the hold off.)
    private static void HoldOff(Action run)
    {
        Commander.HoldsToHomeWaters = false;
        try
        {
            run();
        }
        finally
        {
            Commander.HoldsToHomeWaters = true;
        }
    }

    // Red's depots each guarded by a group not among `not` (GuardDepots takes none of the test's groups for it).
    private static void Guards(CampaignSim sim, params TaskForce[] not)
    {
        SideAiState ai = Ai(sim);
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red))
            if (sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && !not.Contains(t) && t.Convoy == null && t.Ships.Count > 0
                                                        && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = sim.State.Position(depot), Since = sim.State.Now });
            }
    }

    // A point of open water more than `blueNm` from every base of blue's and clear of red's (OffRed's test), searched outward from Knevichi.
    private static GeoPoint FarFromBoth(CampaignSim sim, double blueNm)
    {
        bool Clear(GeoPoint p) => sim.State.Definition.bases.All(b => sim.State.OwnerOf(b.id) == Red
            ? GeoPoint.DistanceNm(sim.State.Position(b), p) > (sim.State.IsDepot(b) ? Commander.DepotThreatNm : Commander.ThreatNm) + 20
            : GeoPoint.DistanceNm(sim.State.Position(b), p) > blueNm);
        for (double d = 350; d <= 2000; d += 50)
            for (int i = 0; i < 24; i++)
            {
                GeoPoint p = GeoPoint.Offset(At(sim, "knevichi"), 15 * i, d);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Clear(p))
                    return p;
            }
        throw new InvalidOperationException("no open water far from both");
    }

    // East Asia with red's campaign.json gameMaster false (the tutorial's rule), red taken over as RhythmTests.EastAsia.
    private static CampaignSim NoGameMaster()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.ai.gameMaster = false;
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Difficulty = Difficulty.Normal }), RhythmTests.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        Ai(sim).TakenOver = true;
        Ai(sim).TakeoverAt = sim.State.Now;
        RhythmTests.AllHome(sim);
        return sim;
    }

    // He holds a contact on `red` now.
    private static void Held(CampaignSim sim, TaskForce red) =>
        sim.State.IntelOf(Blue).Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now, Count = red.Ships.Count };

    // The clock moved on by minutes from `start` until `roll` is `want`.
    private static DateTime Minute(CampaignSim sim, DateTime start, Func<bool> roll, bool want = true)
    {
        for (int m = 0; m < 2000; m++)
        {
            sim.State.Now = start.AddMinutes(m);
            if (roll() == want)
                return sim.State.Now;
        }
        throw new InvalidOperationException("no such minute");
    }

    // The scene of a known group: Midway at sea off red's bases, a red surface group 200 nm off her whose chase of her just ended (its job done),
    // held by him; red's other groups busy going home.
    private sealed class Known
    {
        public CampaignSim Sim;
        public TaskForce His, Red;
        public DateTime T0;
    }

    private static Known KnownScene(string his = "CVBG Midway", CampaignSim given = null)
    {
        CampaignSim sim = given ?? EastAsia();
        RhythmTests.Busy(sim);
        TaskForce h = AtSea(sim, his, OffRed(sim, 350));
        TaskForce red = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, h)), OpenFrom(sim, h.Position, 200));
        Held(sim, red);
        Ai(sim).Rhythm.JobDone[red.Id] = sim.State.Now;
        return new Known { Sim = sim, His = h, Red = red, T0 = sim.State.Now };
    }

    // --- D1 and D2: known groups, the shadow -------------------------------------------------------------------------------------------

    // (D1: one sequence, just outside contact) A strong red group whose chase of Midway ended, held
    // by him: at the next plan it shadows her (his nearest task force within 300 nm) at the pair's contact range plus 10 nm (130 nm: a carrier),
    // counted at her group; after its 12 h it raids his nearest trunk (a lane raid held 48 h). Not held by him: nothing of it.
    public static void AStrongKnownGroupShadowsThenRaidsHisLane()
    {
        Known k = KnownScene();
        CampaignSim sim = k.Sim;
        SideAiState ai = Ai(sim);
        PlanAt(sim, k.T0.AddMinutes(30));
        InterceptTask shadow = ai.TaskOf(k.Red.Id) as InterceptTask;
        Assert.True(shadow != null && shadow.Shadow && shadow.TargetId == k.His.Id && shadow.HoldAt != null,
                    $"it shadows her: {ai.TaskOf(k.Red.Id)?.Describe(sim.State)} (known {string.Join(",", ai.Rhythm.KnownMoves.Select(m => m.Step))})");
        double off = GeoPoint.DistanceNm(shadow.HoldAt.Value, k.His.Position);
        double want = RhythmOf(sim).ShadowNm(k.His, k.Red, k.His.Position);
        // ((1.0.4 contact rings) The pair's contact range: her carrier ring on Far, 130 nm (ContactRings.PlanningNm).)
        Assert.True(Math.Abs(want - (ContactRings.CarrierFar + Rhythm.ShadowSlackNm)) < 1e-6 && Math.Abs(off - want) < 25,
                    $"its point just outside her contact range: {off:0} nm (wanted {want:0})");
        Assert.True(ai.Rhythm.KnownMoves.Any(m => m.GroupId == k.Red.Id && m.Step == KnownMove.ShadowStep), "its move kept");
        RegionPace p = RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, k.His.Position));
        Assert.True(p?.Group(k.His.Id) is HisGroup at && at.Committed >= Commander.StrengthOf(sim.Catalog, k.Red) - 1e-6 && at.Committed <= at.Top + 1e-6,
                    "counted at her group, under its top");
        Assert.True(ai.Rhythm.ShadowPairs.Count == 1 && Rhythm.Shadowing(sim.State, Red, k.Red.Id, k.His.Id), "the pair made at the plan");
        // Its 12 h over: his nearest trunk.
        PlanAt(sim, shadow.ShadowUntil.AddMinutes(1));
        Assert.True(ai.TaskOf(k.Red.Id) is LaneTask { Kind: Commander.LaneRaid } lane && lane.Hours == Rhythm.RaiderStayHours,
                    $"then a raid on his lane: {ai.TaskOf(k.Red.Id)?.Describe(sim.State)}");
        Assert.True(ai.Rhythm.KnownMoves.Any(m => m.GroupId == k.Red.Id && m.Step == KnownMove.LaneStep), "its move kept");

        // Not held by him: as today.
        Known unheld = KnownScene();
        unheld.Sim.State.IntelOf(Blue).Contacts.Remove(unheld.Red.Id);
        PlanAt(unheld.Sim, unheld.T0.AddMinutes(30));
        Assert.True(!(Ai(unheld.Sim).TaskOf(unheld.Red.Id) is InterceptTask { Shadow: true }) && Ai(unheld.Sim).Rhythm.KnownMoves.Count == 0,
                    $"he holds nothing on it: no shadow ({Ai(unheld.Sim).TaskOf(unheld.Red.Id)?.Describe(unheld.Sim.State)})");
    }

    // (Your command first.) In Career, his post DESRON 15 260 nm from the known red group and the
    // allied Midway nearer (200 nm): it shadows his command, not the ally.
    public static void InCareerTheShadowTakesHisCommandFirst() => HoldOff(ShadowTakesHisCommandFirst);

    private static void ShadowTakesHisCommandFirst()
    {
        CampaignSim sim = RhythmTests.EastAsia(mode: CampaignMode.Career);
        CommandTree tree = sim.State.Command;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(desron.Id), tell: false) == null, "(his post: DESRON 15)");
        RhythmTests.Busy(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
        double least = Math.Min(Commander.StrengthOf(sim.Catalog, midway), Commander.StrengthOf(sim.Catalog, desron));
        TaskForce red = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * least), OpenFrom(sim, midway.Position, 200));
        desron = AtSea(sim, "DESRON 15", OpenFrom(sim, red.Position, 260, also: p => GeoPoint.DistanceNm(p, midway.Position) > 150));
        Held(sim, red);
        SideAiState ai = Ai(sim);
        ai.Rhythm.JobDone[red.Id] = sim.State.Now;
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(ai.TaskOf(red.Id) is InterceptTask { Shadow: true, TargetId: var target } && target == desron.Id,
                    $"it shadows his command: {ai.TaskOf(red.Id)?.Describe(sim.State)} (DESRON {GeoPoint.DistanceNm(desron.Position, red.Position):0} nm, Midway {GeoPoint.DistanceNm(midway.Position, red.Position):0} nm)");
        // (Counted in his command's part too, as the share's sends at it are: a peak there sends no more than its MineTop.)
        RegionPace p = RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, desron.Position));
        Assert.True(p != null && p.CommittedMine >= Commander.StrengthOf(sim.Catalog, red) - 1e-6, $"counted at his command ({p?.CommittedMine:0.0} of {Commander.StrengthOf(sim.Catalog, red):0.0})");
    }

    // (Every counter takes his own command's groups first.) In Career, an ally's cripple recorded first
    // and his own command's (DESRON 15) second, both to be followed by a group, one free red group in reach of both: it follows his command's.
    public static void InCareerHisOwnCripplesAreServedFirst() => HoldOff(OwnCripplesServedFirst);

    private static void OwnCripplesServedFirst()
    {
        CampaignSim sim = RhythmTests.EastAsia(mode: CampaignMode.Career);
        CommandTree tree = sim.State.Command;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(desron.Id), tell: false) == null, "(his post: DESRON 15)");
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        desron = AtSea(sim, "DESRON 15", FarFromBoth(sim, Rhythm.CrippleStopNm + 150));
        TaskForce ally = sim.State.TaskForces.First(t => t.Name == "Pearl Harbor Surface Action Group");
        ally = AtSea(sim, ally.Name, OpenFrom(sim, desron.Position, 80));
        Assert.True(!(tree.NodeOf(ally.Id) is CommandNode n && tree.Inside(n)), "(Pearl Harbor's group an ally's)");
        double least = Math.Min(Commander.StrengthOf(sim.Catalog, ally), Commander.StrengthOf(sim.Catalog, desron));
        TaskForce follower = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * least), OpenFrom(sim, desron.Position, 200));
        Guards(sim, follower);
        foreach (TaskForce his in new[] { ally, desron })
            ai.Rhythm.Cripples.Add(new Cripple { TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, BattleAt = sim.State.Now.AddHours(-1), Rolled = true, Follow = true, How = "group" });
        ai.Rhythm.ShortSince.Clear();
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(ai.TaskOf(follower.Id) is InterceptTask { StopNearHisBaseNm: > 0, TargetId: var target } && target == desron.Id,
                    $"his command's cripple followed first: {ai.TaskOf(follower.Id)?.Describe(sim.State)} (cripples {string.Join(", ", ai.Rhythm.Cripples.Select(c => $"{c.TaskForceId}:{c.GroupId}"))}; "
                    + $"DESRON {desron.Id}, ally {ally.Id}; mine {Rhythm.MineGroup(ai.Rhythm, desron.Id)}/{Rhythm.MineGroup(ai.Rhythm, ally.Id)})");
    }

    // In Career, his post the Pearl Harbor group and an ally's DESRON 15 (a lower id) both chasing a beaten
    // red group at a peak in their region, one fresh red group in reach: it goes at his command's chaser.
    public static void InCareerTheRescueMeetsHisCommandsChaserFirst()
    {
        CampaignSim career = RhythmTests.EastAsia(mode: CampaignMode.Career);
        CommandTree tree = career.State.Command;
        TaskForce pearl = career.State.TaskForces.First(t => t.Name == "Pearl Harbor Surface Action Group");
        Assert.True(Career.SetPlayerNode(career.State, tree.NodeOf(pearl.Id), tell: false) == null, "(his post: the Pearl Harbor group)");
        Limp l = LimpScene(pearl.Name, career);
        CampaignSim sim = l.Sim;
        SideAiState ai = Ai(sim);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(desron.Id < l.His.Id && !(tree.NodeOf(desron.Id) is CommandNode n && tree.Inside(n)), "(DESRON 15 an ally's, the lower id)");
        desron = AtSea(sim, desron.Name, OpenFrom(sim, l.His.Position, 30, also: p => Rhythm.RegionKey(sim.State, p) == Rhythm.RegionKey(sim.State, l.His.Position)
                                                                                    && GeoPoint.DistanceNm(p, l.Beaten.Position) <= Rhythm.LimpNm - 20));
        sim.Orders.SetCourse(desron, l.Beaten.Position, append: false, enterPort: false);
        string region = Rhythm.RegionKey(sim.State, l.His.Position);
        DateTime when = sim.State.Now.AddMinutes(30);
        ai.Rhythm.Peak = new Peak { Due = when, Region = region, Factor = Rhythm.Of(sim.State).PeakFactor, PlannedAt = when.AddDays(-1) };
        PlanAt(sim, when);
        Assert.True(ai.TaskOf(l.Fresh.Id) is InterceptTask { Why: "meeting the enemy's chaser", TargetId: var target } && target == l.His.Id,
                    $"the fresh group at his command's chaser: {ai.TaskOf(l.Fresh.Id)?.Describe(sim.State)} (his {l.His.Id}, DESRON {desron.Id}; "
                    + string.Join(", ", ai.Rhythm.LimpGap.Values.Select(g => $"{g.HisId}:{g.SentId}")) + ")");
    }

    // (The corridor rule: never between him and his nearest base.) A red group sitting between Midway and her
    // nearest port: its shadow's point is not on her way home (Rhythm.InCorridor) but round her, still just outside her contact range.
    public static void TheShadowNeverSitsOnHisWayHome()
    {
        CampaignSim sim = EastAsia();
        RhythmTests.Busy(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
        GeoPoint home = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) is string o && sim.State.IsPlayerSide(o))
            .Select(b => sim.State.Position(b)).OrderBy(b => GeoPoint.DistanceNm(b, midway.Position)).First();
        double toHome = GeoPoint.BearingDeg(midway.Position, home);
        TaskForce red = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, midway)),
                             OpenFrom(sim, midway.Position, 200, (int)Math.Round(toHome), p => Math.Abs(((GeoPoint.BearingDeg(midway.Position, p) - toHome) % 360 + 540) % 360 - 180) < 30));
        var chase = new InterceptTask { MoverId = red.Id, TargetId = midway.Id, Shadow = true };
        Assert.True(RhythmOf(sim).ShadowPoint(midway, red, chase) is GeoPoint p && !RhythmOf(sim).InCorridor(p, midway)
                    && Math.Abs(GeoPoint.DistanceNm(p, midway.Position) - RhythmOf(sim).ShadowNm(midway, red, midway.Position)) < 25,
                    $"its point round her, off her way home ({chase.HoldAt}, bearing {chase.HoldBearing:0} against home {toHome:0})");
    }

    // (D1: "then joins an attack forming within its reach that lacks its kind of arm") A strong known group that has shadowed already, with a
    // timed attack forming at Midway (its raid planned, no surface arm yet): it joins the attack as its surface arm, holding its ring.
    public static void AStrongKnownGroupShadowsThenJoinsTheNextTimedAttack()
    {
        Known k = KnownScene();
        CampaignSim sim = k.Sim;
        SideAiState ai = Ai(sim);
        RhythmOf(sim).Measure(Red, ai);
        TimedAttack a = RhythmOf(sim).Form(Red, ai, k.His, null, raid: true);
        Rhythm.Known(ai.Rhythm, k.T0, k.Red.Id, k.His.Id, KnownMove.ShadowStep);
        PlanAt(sim, k.T0.AddMinutes(30));
        Assert.True(ai.TaskOf(k.Red.Id) is InterceptTask { AttackId: var id, HoldAt: not null } && id == a.Id,
                    $"it joins the attack as its surface arm: {ai.TaskOf(k.Red.Id)?.Describe(sim.State)} (attack {a.Why}, arms {Rhythm.Arms(ai, a)})");
        Assert.True(ai.Rhythm.KnownMoves.Any(m => m.GroupId == k.Red.Id && m.Step == KnownMove.AttackStep), "its move kept");
    }

    // (D1: "If weakened, it falls back to a StationTask with a new FallBack flag (not a Filler) within DefendingNm (100 nm) of its nearest base
    // under its fighters ... until he holds nothing on it or 48 h, then home") A red group with a ship half damaged whose job is done near
    // Vladivostok, held by him: it falls back within 100 nm of a base of red's, a use (no filler), not taken by the share; he lets go of it: home.
    public static void AWeakenedKnownGroupFallsBackUnderItsFighters()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        GeoPoint near = OpenFrom(sim, At(sim, "vladivostok"), 180, 120);
        // (Weapons fired: under 0.8 of its strength as built, not yet short enough of them to need port: the first red surface group and share of
        // its weapons left that is so. A ship half damaged needs port, AiTask.PortDamage, and goes home as built.)
        TaskForce red = null;
        foreach (TaskForce candidate in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                                       && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni) && !sim.State.Definition.patrols.Any(p => p.force == t.Name)).ToList())
        {
            var full = candidate.Ships.ToDictionary(h => h, h => h.Ammo.ToDictionary(a => a.Key, a => a.Value));
            for (double left = 0.95; left > 0.3 && red == null; left -= 0.05)
            {
                foreach (Hull hull in candidate.Ships)
                    foreach (var ammo in full[hull])
                        hull.Ammo[ammo.Key] = (int)(ammo.Value * left);
                if (!RhythmOf(sim).Strong(candidate) && AiTask.NeedsPort(sim.State, sim.Catalog, candidate) == null)
                    red = candidate;
            }
            if (red != null)
                break;
            foreach (Hull hull in candidate.Ships)
                foreach (var ammo in full[hull])
                    hull.Ammo[ammo.Key] = ammo.Value;
            // (Its weapons fired one kind at a time, the others full: its anti-ship missiles, say.)
            foreach (string kind in full.Values.SelectMany(a => a.Keys).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToList())
            {
                foreach (Hull hull in candidate.Ships.Where(h => h.Ammo.ContainsKey(kind)))
                    hull.Ammo[kind] = 0;
                if (AiTask.NeedsPort(sim.State, sim.Catalog, candidate) != null)
                {
                    foreach (Hull hull in candidate.Ships.Where(h => full[h].ContainsKey(kind)))
                        hull.Ammo[kind] = full[hull][kind];
                    continue;
                }
                if (!RhythmOf(sim).Strong(candidate))
                {
                    red = candidate;
                    break;
                }
            }
            if (red != null)
                break;
            foreach (Hull hull in candidate.Ships)
                foreach (var ammo in full[hull])
                    hull.Ammo[ammo.Key] = ammo.Value;
            // (A carrier's wing: aircraft lost one by one.)
            foreach (Hull deck in candidate.Ships.Where(h => CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(h.UnitIni), h)))
            {
                ShipSpec spec = sim.Catalog.Ship(deck.UnitIni);
                for (int i = 0; i < 40 && red == null && AiTask.NeedsPort(sim.State, sim.Catalog, candidate) == null; i++)
                {
                    var aboard = CarrierWings.Aboard(spec, deck).Where(a => a.Count > 0).ToList();
                    if (aboard.Count == 0 || CarrierWings.Lose(spec, deck, aboard[i % aboard.Count].Aircraft) == 0)
                        break;
                    if (!RhythmOf(sim).Strong(candidate) && AiTask.NeedsPort(sim.State, sim.Catalog, candidate) == null)
                        red = candidate;
                }
            }
            if (red != null)
                break;
        }
        Assert.True(red != null, "(a red group weakened by its weapons fired, needing no port)");
        Free(sim, red, near);
        Guards(sim, red);
        AtSea(sim, "CVBG Midway", OpenFrom(sim, near, 250));
        Held(sim, red);
        ai.Rhythm.JobDone[red.Id] = sim.State.Now;
        Assert.True(!RhythmOf(sim).Strong(red) && AiTask.NeedsPort(sim.State, sim.Catalog, red) == null,
                    $"(weakened, needing no port: {AiTask.NeedsPort(sim.State, sim.Catalog, red)})");
        DateTime t0 = sim.State.Now;
        PlanAt(sim, t0.AddMinutes(30));
        StationTask back = ai.TaskOf(red.Id) as StationTask;
        Assert.True(back != null && back.FallBack && back.Until == t0.AddMinutes(30).AddHours(Rhythm.FallBackHours)
                    && sim.State.Definition.bases.Any(b => sim.State.OwnerOf(b.id) == Red && GeoPoint.DistanceNm(sim.State.Position(b), back.Point) <= Commander.DefendingNm),
                    $"it falls back within 100 nm of a base of red's: {ai.TaskOf(red.Id)?.Describe(sim.State)} (known {string.Join(",", ai.Rhythm.KnownMoves.Select(m => m.Step))}, "
                    + $"jobs {ai.Rhythm.JobDone.Count}, sends {Commander.ShareSends(sim.State, sim.Catalog, ai, red)}, strong {RhythmOf(sim).Strong(red)}, needs {AiTask.NeedsPort(sim.State, sim.Catalog, red)}, "
                    + $"held {RhythmOf(sim).HeHolds(red)}, at sea {red.AtSea})");
        Assert.True(!Rhythm.Filler(back) && Rhythm.Filler(new StationTask()), "a use, not a filler");
        PlanAt(sim, t0.AddHours(1));
        Assert.True(ai.TaskOf(red.Id) is StationTask { FallBack: true }, $"the share does not take it: {ai.TaskOf(red.Id)?.Describe(sim.State)}");
        sim.State.IntelOf(Blue).Contacts.Remove(red.Id);
        PlanAt(sim, t0.AddHours(1.5));
        Assert.True(ai.TaskOf(red.Id) is ReturnTask, $"he holds nothing on it: home ({ai.TaskOf(red.Id)?.Describe(sim.State)})");
    }

    // (D2: about 110 to 130 nm in open sea, less near coasts) The shadow's distance: the pair's contact range for the waters plus
    // 10 nm; 130 nm with a carrier; less near a coast; its point clear of his other movers by that plus.
    public static void TheShadowKeepsJustOutsideHisContactRange()
    {
        Known k = KnownScene("DESRON 15");
        CampaignSim sim = k.Sim;
        Rhythm rhythm = RhythmOf(sim);
        // ((1.0.4 contact rings) The pair's contact range: the larger of their two rings at their settings for the waters (ContactRings.PlanningNm).)
        double open = ContactRings.PlanningNm(sim.Catalog, k.His, k.Red, ContactRings.WatersT(sim.Orders.Nav.CoastDistanceNm(k.His.Position)));
        Assert.True(Math.Abs(rhythm.ShadowNm(k.His, k.Red, k.His.Position) - (open + Rhythm.ShadowSlackNm)) < 1e-6,
                    $"open sea: {rhythm.ShadowNm(k.His, k.Red, k.His.Position):0} nm ({open:0} + 10)");
        TaskForce midway = RhythmTests.Group(sim, "CVBG Midway");
        Assert.True(Math.Abs(rhythm.ShadowNm(midway, k.Red, k.His.Position) - (ContactRings.CarrierFar + Rhythm.ShadowSlackNm)) < 1e-6, "with a carrier: 140 nm");
        GeoPoint coast = OpenFrom(sim, At(sim, "vladivostok"), 30, 120);
        double near = rhythm.ShadowNm(k.His, k.Red, coast);
        Assert.True(near < open + Rhythm.ShadowSlackNm, $"near a coast less: {near:0} nm");
        // His other group 140 nm off the point he would take: the shadow takes another bearing, clear of it by its contact range plus 10.
        var chase = new InterceptTask { MoverId = k.Red.Id, TargetId = k.His.Id, Shadow = true };
        GeoPoint first = rhythm.ShadowPoint(k.His, k.Red, chase).Value;
        TaskForce other = AtSea(sim, "CVBG Midway", OpenFrom(sim, first, 60));
        var again = new InterceptTask { MoverId = k.Red.Id, TargetId = k.His.Id, Shadow = true };
        GeoPoint? moved = rhythm.ShadowPoint(k.His, k.Red, again);
        Assert.True(moved != null && GeoPoint.DistanceNm(moved.Value, other.Position) > ContactRings.CarrierFar + Rhythm.ShadowSlackNm,
                    $"clear of his other group: {(moved == null ? "none" : $"{GeoPoint.DistanceNm(moved.Value, other.Position):0} nm")}");
    }

    // (D2: "it never opens the fight itself; he may, by his own detection") A red shadow 60 nm off DESRON 15, inside the contact range: no
    // contact opened from red's knowledge; without the shadow, the same chase opens one; once blue's own units see it, he opens it.
    public static void TheShadowNeverOpensTheFightButHeCan()
    {
        foreach (string how in new[] { "chase", "shadow", "he sees it" })
        {
            Known k = KnownScene("DESRON 15");
            CampaignSim sim = k.Sim;
            SideAiState ai = Ai(sim);
            ai.Rhythm.JobDone.Clear();
            sim.State.IntelOf(Blue).Contacts.Remove(k.Red.Id);
            Free(sim, k.Red, OpenFrom(sim, k.His.Position, 60));
            var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = k.Red.Id, TargetId = k.His.Id, Since = sim.State.Now, Why = "test", Shadow = how != "chase", ShadowUntil = sim.State.Now.AddHours(12) };
            if (chase.Shadow)
                RhythmOf(sim).ShadowPoint(k.His, k.Red, chase);
            ai.Tasks.Add(chase);
            Rhythm.BuildShadows(ai);
            ai.NextPlan = sim.State.Now.AddHours(1);
            if (how == "he sees it")
                Held(sim, k.Red);
            // ((1.0.4 contact rings, S3: a far radar look, a datum, is a hold of his too) The shadow 60 nm off DESRON 15 on Close (50 nm): his own
            // ring does not reach it, so only red's knowledge could open the fight, and it never does.)
            if (how == "shadow")
                k.His.Ring = ContactRing.Close;
            sim.Advance(sim.State.Now.AddMinutes(10));
            bool met = sim.State.PendingEngagement != null;
            Assert.True(met == (how != "shadow"), $"{how}: a contact {(met ? "opened" : "none")}");
        }
    }

    // (D2: "While it holds him it is a raid's scout") Midway in red's bombers' reach, held by no spotter: red's day's fleet raid sends a spotter
    // first; with a red shadow on her at its distance, the raid goes.
    public static void TheShadowIsARaidsScout()
    {
        foreach (bool shadowed in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            RhythmTests.Busy(sim);
            DateTime t0 = sim.State.Now;
            DailyStrikeTests.AnyTimeToday(sim, Red);
            TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
            Assert.True(RhythmOf(sim).RaidHours(Red, midway.Position) != null, "(red's bombers reach her)");
            if (shadowed)
            {
                TaskForce red = Free(sim, RedSurface(sim, double.MaxValue), midway.Position);
                var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = red.Id, TargetId = midway.Id, Since = t0, Why = "test", Shadow = true, ShadowUntil = t0.AddHours(12) };
                red.Position = RhythmOf(sim).ShadowPoint(midway, red, chase).Value;
                ai.Tasks.Add(chase);
            }
            PlanAt(sim, t0.AddMinutes(30));
            int raids = ai.Tasks.OfType<AirMissionTask>().Count(t => t.Mission == AirMission.Strike && t.TargetId == midway.Id);
            Assert.True(raids == (shadowed ? 1 : 0), $"{(shadowed ? "a shadow on her" : "no spotter")}: {raids} raids ("
                        + string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State))) + ")");
        }
    }

    // (ShadowHolds' map is made once a minute: a shadow sent home later in that same minute is no
    // raid's scout any more.)
    public static void AShadowSentHomeInTheSameMinuteIsNoScout()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
        TaskForce red = Free(sim, RedSurface(sim, double.MaxValue), midway.Position);
        var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = red.Id, TargetId = midway.Id, Since = sim.State.Now, Why = "test", Shadow = true, ShadowUntil = sim.State.Now.AddHours(12) };
        red.Position = RhythmOf(sim).ShadowPoint(midway, red, chase).Value;
        ai.Tasks.Add(chase);
        Assert.True(RhythmOf(sim).ShadowHolds(ai, midway.Id), "(the shadow holds her)");
        chase.Homeward = true;
        Assert.True(!RhythmOf(sim).ShadowHolds(ai, midway.Id), "sent home in the same minute: no scout");
        chase.Homeward = false;
        ai.Tasks.Remove(chase);
        Assert.True(!RhythmOf(sim).ShadowHolds(ai, midway.Id), "its task gone in the same minute: no scout");
    }

    // (The shadow is in the battle when the bombers arrive at the task
    // force it shadows, or when he opens a fight there) Midway in red's bombers' reach, a red shadow on her at its distance (contact range plus
    // 10 nm), red's other groups in port: stepped minute by minute, (a) the raid the shadow scouts reaches her and the battle's reach holds the
    // shadow, still shadowing, no contact of its own; (b) with no raid, a red group sent at her from 60 nm off meets her and the battle's reach
    // holds the shadow. The join rules as they stand do it (Battles.InReach: within its join range, JoinsAnAirContact's chase of a contact).
    public static void TheShadowIsInTheBattleItScouts()
    {
        foreach (string how in new[] { "raid", "fight" })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            RhythmTests.Busy(sim);
            DateTime t0 = sim.State.Now;
            DailyStrikeTests.AnyTimeToday(sim, Red);
            TaskForce midway = AtSea(sim, "CVBG Midway", OffRed(sim, 350));
            Assert.True(RhythmOf(sim).RaidHours(Red, midway.Position) != null, "(red's bombers reach her)");
            TaskForce shadow = Free(sim, RedSurface(sim, double.MaxValue), midway.Position);
            // (Red's other groups at sea in their nearest port: none meets her on the way.)
            foreach (TaskForce red in sim.State.TaskForces.Where(t => t.SideId == Red && t.AtSea && t != shadow).ToList())
            {
                BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red)
                    .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), red.Position)).First();
                red.PortId = port.id;
                red.Position = sim.State.Position(port);
                red.Route.Clear();
            }
            var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = shadow.Id, TargetId = midway.Id, Since = t0, Why = "test", Shadow = true, ShadowUntil = t0.AddHours(12) };
            shadow.Position = RhythmOf(sim).ShadowPoint(midway, shadow, chase).Value;
            ai.Tasks.Add(chase);
            Rhythm.BuildShadows(ai);
            TaskForce other = null;
            if (how == "fight")
            {
                // (No raid: red's aircraft all away; a red group 60 nm off sent at it, both held.)
                sim.State.Squadrons.RemoveAll(s => s.SideId == Red);
                other = Free(sim, RedSurface(sim, double.MaxValue, shadow), OpenFrom(sim, midway.Position, 60, (int)GeoPoint.BearingDeg(midway.Position, shadow.Position) + 90));
                ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = other.Id, TargetId = midway.Id, Since = t0, Why = "intercepting the enemy" });
                Held(sim, other);
                sim.State.IntelOf(Red).Spotted[midway.Id] = t0;
            }
            ai.NextPlan = t0;
            DateTime until = t0.AddHours(8);
            while (sim.State.Now < until && sim.State.PendingEngagement == null)
                sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement engagement = sim.State.PendingEngagement;
            Assert.True(engagement != null && engagement.Contacts.Contains(midway), $"{how}: a contact at Midway ({engagement?.Contacts.Count} contacts: "
                        + string.Join(", ", engagement?.Contacts.Select(m => m.Name) ?? Enumerable.Empty<string>()) + "; "
                        + string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State))) + ")");
            if (how == "raid")
                Assert.True(engagement.Contacts.Any(m => m is Flight f && ai.Tasks.OfType<AirMissionTask>().Any(t => t.MoverId == f.Id && t.Mission == AirMission.Strike && t.TargetId == midway.Id))
                            || sim.Battles.InReach(engagement, Red).OfType<Flight>().Any(f => ai.Tasks.OfType<AirMissionTask>().Any(t => t.MoverId == f.Id && t.Mission == AirMission.Strike)),
                            $"(the raid's bombers at it: {string.Join(", ", engagement.Contacts.Select(m => $"{m.Name} {GeoPoint.DistanceNm(m.Position, midway.Position):0} nm"))}; shadow {shadow.Name} "
                            + $"{GeoPoint.DistanceNm(shadow.Position, midway.Position):0} nm; at {sim.State.Now:HH:mm}; {string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
            else
                Assert.True(engagement.Contacts.Contains(other), $"(the red group in it: {string.Join(", ", engagement.Contacts.Select(m => m.Name))})");
            List<Mover> reds = sim.Battles.InReach(engagement, Red);
            Assert.True(reds.Any(m => m.Id == shadow.Id) && !engagement.Contacts.Contains(shadow) && ai.TaskOf(shadow.Id) is InterceptTask { Shadow: true },
                        $"{how}: the shadow in the battle ({GeoPoint.DistanceNm(shadow.Position, engagement.Point):0} nm from it, join {engagement.Ranges.JoinNm(shadow):0} nm; in reach "
                        + string.Join(", ", reds.Select(m => m.Name)) + ")");
        }
    }

    // --- D3: the limping group -------------------------------------------------------------------------------------------------------

    // (D3: fighters and a rescue) A red group beaten, on its way home 150 nm off Vladivostok, held by him: two fighters over it,
    // no air threat needed; once in 6 h; not held, none.
    public static void ALimpingGroupGetsTwoFighters()
    {
        foreach (bool held in new[] { true, false })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            RhythmTests.Busy(sim);
            TaskForce red = Free(sim, RedSurface(sim, double.MaxValue), OpenFrom(sim, At(sim, "vladivostok"), 150, 120));
            ai.Rhythm.BeatenAt[red.Id] = sim.State.Now;
            ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = red.Id, Since = sim.State.Now });
            if (held)
                Held(sim, red);
            PlanAt(sim, sim.State.Now.AddMinutes(30));
            List<AirMissionTask> cover = ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Cover && t.TargetId == red.Id).ToList();
            Assert.True(held ? cover.Count == 1 && ai.Covered.ContainsKey(red.Id) : cover.Count == 0,
                        $"{(held ? "held" : "not held")}: {cover.Count} cover missions ({string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
        }
    }

    // The scene of a rescue: a red group beaten on its way home off red's bases, held by him; DESRON 15 (or Midway) 150 nm off it, its route
    // ending on it (his chaser); a free red surface group under his top 250 nm off him.
    private sealed class Limp
    {
        public CampaignSim Sim;
        public TaskForce Beaten, His, Fresh;
    }

    private static Limp LimpScene(string his, CampaignSim given = null)
    {
        CampaignSim sim = given ?? EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        GeoPoint at = OffRed(sim, 400);
        TaskForce h = AtSea(sim, his, OpenFrom(sim, at, 150));
        TaskForce beaten = Free(sim, RedSurface(sim, double.MaxValue), at);
        ai.Rhythm.BeatenAt[beaten.Id] = sim.State.Now;
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = beaten.Id, Since = sim.State.Now, Ordered = true });
        Held(sim, beaten);
        sim.Orders.SetCourse(h, beaten.Position, append: false, enterPort: false);
        TaskForce fresh = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, h), beaten), OpenFrom(sim, h.Position, 250, 180));
        Guards(sim, beaten, fresh);
        return new Limp { Sim = sim, Beaten = beaten, His = h, Fresh = fresh };
    }

    private static bool RescueRoll(Limp l) => Rhythm.RescueRoll(l.Sim.State, Red, l.Beaten.Id, l.His.Id, Rhythm.Of(l.Sim.State).Counter);

    // A fresh group of red's sent at his chaser for the beaten group (the pair's record), on that chase.
    private static bool Rescued(Limp l) =>
        Ai(l.Sim).Rhythm.LimpGap.Values.FirstOrDefault(g => g.BeatenId == l.Beaten.Id && g.HisId == l.His.Id) is LimpGap gap && gap.SentId != 0
        && Ai(l.Sim).TaskOf(gap.SentId) is InterceptTask { Shadow: false, TargetId: var t, Why: "meeting the enemy's chaser" } && t == l.His.Id;

    // (D3: any chaser, 1 in 3; a fresh group comes to meet his chaser at a peak always, and otherwise in the Counter share of
    // chases, whatever his chaser's strength) The rescue roll's share by difficulty over many seeded chases; on it a fresh group sent at his
    // chaser, against Midway (strong) as against DESRON 15; off it none; at a peak in his region, off the roll, one all the same. The roll is
    // saved: after a save and load, at a minute whose roll would differ, the pair is not rolled again.
    public static void ARescueComesAtAPeakAndInTheCounterShare()
    {
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim sim = EastAsia(d);
            double share = Rhythm.Of(sim.State).Counter;
            DateTime start = sim.State.Now;
            int on = 0, n = 900;
            for (int i = 0; i < n; i++)
            {
                sim.State.Now = start.AddMinutes(i / 3);
                if (Rhythm.RescueRoll(sim.State, Red, 7000 + i % 3, 9000, share))
                    on++;
            }
            Assert.True(Math.Abs((double)on / n - share) < 0.06, $"{d}: {(double)on / n:0.000} of the chases against {share:0.000}");
        }
        foreach (string his in new[] { "CVBG Midway", "DESRON 15" })
        {
            Limp l = LimpScene(his);
            DateTime when = Minute(l.Sim, l.Sim.State.Now.AddMinutes(30), () => RescueRoll(l));
            PlanAt(l.Sim, when);
            LimpGap gap = Ai(l.Sim).Rhythm.LimpGap.Values.FirstOrDefault(g => g.HisId == l.His.Id);
            Assert.True(gap != null && gap.Rolled && gap.Rescue && Rescued(l),
                        $"{his}, on the roll: a fresh group at his chaser ({Ai(l.Sim).TaskOf(l.Fresh.Id)?.Describe(l.Sim.State)}; gap {gap?.Rolled} {gap?.Rescue} {gap?.SentId})");
        }
        Limp off = LimpScene("DESRON 15");
        PlanAt(off.Sim, Minute(off.Sim, off.Sim.State.Now.AddMinutes(30), () => RescueRoll(off), want: false));
        Assert.True(!Rescued(off), "off the roll: none");

        // At a peak in his region: off the roll, it comes.
        Limp peak = LimpScene("DESRON 15");
        DateTime due = Minute(peak.Sim, peak.Sim.State.Now.AddMinutes(30), () => RescueRoll(peak), want: false);
        Ai(peak.Sim).Rhythm.Peak = new Peak { Due = due, Region = Rhythm.RegionKey(peak.Sim.State, peak.His.Position), Factor = Rhythm.Of(peak.Sim.State).PeakFactor, PlannedAt = due.AddDays(-1) };
        PlanAt(peak.Sim, due);
        Assert.True(Rescued(peak) && Ai(peak.Sim).Rhythm.LimpGap.Values.Any(g => g.Peak), $"at a peak: it comes ({Ai(peak.Sim).TaskOf(peak.Fresh.Id)?.Describe(peak.Sim.State)})");

        // Rolled once, saved: no second roll after a load.
        Limp once = LimpScene("DESRON 15");
        DateTime first = Minute(once.Sim, once.Sim.State.Now.AddMinutes(30), () => RescueRoll(once), want: false);
        PlanAt(once.Sim, first);
        string saved = CampaignSave.Write(once.Sim.State, new CampaignSave.Header { CampaignId = once.Sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, once.Sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), once.Sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        LimpGap kept = again.AI.Memory(Red).Rhythm.LimpGap.Values.FirstOrDefault(g => g.HisId == once.His.Id);
        Assert.True(kept != null && kept.Rolled && !kept.Rescue && kept.ChaserAt == first, "the roll saved with the pair");
        var reloaded = new Limp { Sim = again, Beaten = loaded.TaskForces.First(t => t.Id == once.Beaten.Id), His = loaded.TaskForces.First(t => t.Id == once.His.Id),
                                  Fresh = loaded.TaskForces.First(t => t.Id == once.Fresh.Id) };
        DateTime later = Minute(again, first.AddMinutes(30), () => RescueRoll(reloaded));
        PlanAt(again, later);
        Assert.True(!Rescued(reloaded) && !again.AI.Memory(Red).Rhythm.LimpGap.Values.First(g => g.HisId == once.His.Id).Rescue, "not rolled again after the load");
    }

    // (The rescue is the one thing that may break Back's quiet; common: no ambush, attack, cripple's raid,
    // reinforcement or known group's move in it) His region in Back's quiet: the rescue comes; a known group held by him does not shadow him
    // there; his cripple heading home there is not followed.
    public static void OnlyTheRescueBreaksTheQuiet()
    {
        Limp l = LimpScene("DESRON 15");
        CampaignSim sim = l.Sim;
        SideAiState ai = Ai(sim);
        string region = Rhythm.RegionKey(sim.State, l.His.Position);
        DateTime when = Minute(sim, sim.State.Now.AddMinutes(30), () => RescueRoll(l));
        ai.Rhythm.QuietUntil[region] = when.AddHours(12);
        // A known group 150 nm off him, its job done, held.
        TaskForce known = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, l.His), l.Beaten, l.Fresh), OpenFrom(sim, l.His.Position, 150, 90));
        Held(sim, known);
        ai.Rhythm.JobDone[known.Id] = when.AddMinutes(-10);
        // His cripple there, homeward, on its roll (its region quiet too).
        TaskForce cripple = AtSea(sim, "CVBG Midway", OpenFrom(sim, l.His.Position, 40, 270));
        BaseDefinition home = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue).OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), cripple.Position)).First();
        sim.Orders.SetCourse(cripple, sim.State.Position(home), append: false);
        ai.Rhythm.Cripples.Add(new Cripple { TaskForceId = cripple.Id, LeadHullId = cripple.Ships[0].Id, BattleAt = when.AddHours(-1), Rolled = true, Follow = true });
        ai.Rhythm.QuietUntil[Rhythm.RegionKey(sim.State, cripple.Position)] = when.AddHours(12);
        PlanAt(sim, when);
        Assert.True(Rescued(l), $"in the quiet: the rescue comes ({ai.TaskOf(l.Fresh.Id)?.Describe(sim.State)})");
        Assert.True(!(ai.TaskOf(known.Id) is InterceptTask { Shadow: true, TargetId: var t } && t == l.His.Id), $"no shadow on him in the quiet ({ai.TaskOf(known.Id)?.Describe(sim.State)})");
        Cripple c = ai.Rhythm.Cripples.Single();
        Assert.True(c.How == null && c.GroupId == 0 && c.RaidFlown == default, $"his cripple not followed in the quiet ({c.How})");
        Assert.True(!ai.Rhythm.Ambushes.Any() && !ai.Rhythm.Attacks.Any(), "no ambush, no timed attack");
    }

    // --- D4: his cripples ---------------------------------------------------------------------------------------------------------------

    // (D4: sometimes one raid or one group follows a task force of his that lost ships and turned for home, never closer
    // than 150 nm to his nearest base) The roll's share over many seeded battles; written for each task force of his that lost a ship (none for
    // his submarines); on the roll a group follows DESRON 15 homeward on a chase ending 150 nm from his base (the chase ends once he is inside
    // it); a raid where it is worth one and in reach (a counter raid); nothing once he is within 150 nm.
    public static void HisCripplesAreFollowedSometimesNeverWithin150NmOfHisBase() => HoldOff(CripplesFollowedSometimes);

    private static void CripplesFollowedSometimes()
    {
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim s = EastAsia(d);
            double share = Rhythm.Of(s.State).Counter;
            int on = 0, n = 900;
            for (int i = 0; i < n; i++)
                if (Rhythm.CrippleRoll(s.State, Red, 100 + i % 7, s.State.Now.AddMinutes(i), share))
                    on++;
            Assert.True(Math.Abs((double)on / n - share) < 0.06, $"{d}: {(double)on / n:0.000} of the battles against {share:0.000}");
        }

        // A group follows.
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        TaskForce his = AtSea(sim, "DESRON 15", FarFromBoth(sim, Rhythm.CrippleStopNm + 100));
        BaseDefinition home = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue).OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), his.Position)).First();
        TaskForce follower = Free(sim, RedSurface(sim, 0.5 * Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, his)), OpenFrom(sim, his.Position, 250));
        Guards(sim, follower);
        DateTime battle = Enumerable.Range(0, 500).Select(m => sim.State.Now.AddMinutes(-m)).First(t => Rhythm.CrippleRoll(sim.State, Red, his.Id, t, Rhythm.Of(sim.State).Counter));
        ai.Rhythm.Cripples.Add(new Cripple { TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, BattleAt = battle, How = "group" });
        DateTime t0 = sim.State.Now;
        ai.Rhythm.ShortSince.Clear();
        GeoPoint followerAt = follower.Position;
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = follower.Id, Since = t0, Ordered = true });
        PlanAt(sim, t0.AddMinutes(30));
        Assert.True(!ai.Rhythm.Cripples[0].Rolled, "no route home yet: no roll");
        RhythmTests.Busy(sim);
        // (The everyday arrival drawn at him meanwhile, counted at him, set aside: the follower is the share's first.)
        ai.Arrivals.RemoveAll(a => a.TargetId == his.Id && a.GroupId == 0);
        ai.Rhythm.ShortSince.Clear();
        Free(sim, follower, followerAt);
        Guards(sim, follower);
        sim.Orders.SetCourse(his, sim.State.Position(home), append: false);
        PlanAt(sim, t0.AddMinutes(60));
        Cripple c = ai.Rhythm.Cripples[0];
        Assert.True(c.Rolled && c.Follow && c.GroupId != 0 && ai.TaskOf(c.GroupId) is InterceptTask { StopNearHisBaseNm: Rhythm.CrippleStopNm, TargetId: var t } && t == his.Id,
                    $"on the roll: a group follows him ({ai.TaskOf(follower.Id)?.Describe(sim.State)}, {c.Rolled} {c.Follow} {c.How} {c.GroupId}; quiet "
                    + $"{Rhythm.Quiet(sim.State, ai, Rhythm.RegionKey(sim.State, his.Position))}, near {Rhythm.NearHisBase(sim.State, his, Rhythm.CrippleStopNm)}, "
                    + $"pace {RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, his.Position))?.Group(his.Id)?.Top:0}/{RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, his.Position))?.Group(his.Id)?.Committed:0} "
                    + $"region {RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, his.Position))?.Top:0}/{RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, his.Position))?.Committed:0}, "
                    + $"follower {Commander.StrengthOf(sim.Catalog, follower):0} {GeoPoint.DistanceNm(follower.Position, his.Position):0} nm, needs {AiTask.NeedsPort(sim.State, sim.Catalog, follower)})");
        follower = sim.State.TaskForces.First(x => x.Id == c.GroupId);
        // He comes within 150 nm of his base: the chase goes on between plans (nothing per step) and ends at the
        // next plan.
        his.Position = OpenFrom(sim, sim.State.Position(home), Rhythm.CrippleStopNm - 20);
        his.Route.Clear();
        ai.NextPlan = sim.State.Now.AddHours(1);
        sim.AI.Update();
        Assert.True(ai.TaskOf(follower.Id) is InterceptTask { StopNearHisBaseNm: > 0 }, $"between plans: the chase still on ({ai.TaskOf(follower.Id)?.Describe(sim.State)})");
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(!(ai.TaskOf(follower.Id) is InterceptTask { StopNearHisBaseNm: > 0 }), $"inside 150 nm: the cripple's chase over at the plan ({ai.TaskOf(follower.Id)?.Describe(sim.State)})");
        // ((Never cheated: never closer than 150 nm, between plans too) Just outside 150 nm on his way in, inside
        // it a plan on: the chase over at this plan, before the follower can close on him inside it.)
        his.Position = OpenFrom(sim, sim.State.Position(home), Rhythm.CrippleStopNm + 5);
        sim.Orders.SetCourse(his, sim.State.Position(home), append: false);
        ai.Tasks.RemoveAll(x => x.MoverId == follower.Id);
        ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = follower.Id, TargetId = his.Id, Why = "following a damaged enemy force", StopNearHisBaseNm = Rhythm.CrippleStopNm, Since = sim.State.Now });
        Assert.True(!Rhythm.NearHisBase(sim.State, his, Rhythm.CrippleStopNm) && Rhythm.NearHisBase(sim.State, his, Rhythm.CrippleStopNm, Rhythm.Reckoned(his, CampaignAI.PlanEveryHours)),
                    $"(outside 150 nm now, inside a plan on: {Movement.MapKnots(his):0} kn)");
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(!(ai.TaskOf(follower.Id) is InterceptTask { StopNearHisBaseNm: > 0 }), $"inside 150 nm a plan on: the chase over now ({ai.TaskOf(follower.Id)?.Describe(sim.State)})");

        // A raid where it is worth one: a counter raid; inside 150 nm none.
        foreach (bool inside in new[] { false, true })
        {
            CampaignSim raid = EastAsia();
            SideAiState rai = Ai(raid);
            RhythmTests.Busy(raid);
            DailyStrikeTests.AnyTimeToday(raid, Red);
            TaskForce midway = AtSea(raid, "CVBG Midway", FarFromBoth(raid, Rhythm.CrippleStopNm + 100));
            Assert.True(RhythmOf(raid).RaidHours(Red, midway.Position) != null, "(red's bombers reach her)");
            BaseDefinition port = raid.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && raid.State.OwnerOf(b.id) == Blue).OrderBy(b => GeoPoint.DistanceNm(raid.State.Position(b), midway.Position)).First();
            raid.Orders.SetCourse(midway, raid.State.Position(port), append: false);
            if (inside)
                rai.Rhythm.Cripples.Add(new Cripple { TaskForceId = midway.Id, LeadHullId = midway.Ships[0].Id, BattleAt = raid.State.Now, Rolled = true, Follow = true, How = "raid" });
            else
                rai.Rhythm.Cripples.Add(new Cripple { TaskForceId = midway.Id, LeadHullId = midway.Ships[0].Id, BattleAt = raid.State.Now, Rolled = true, Follow = true });
            if (inside)
            {
                midway.Position = OpenFrom(raid, raid.State.Position(port), Rhythm.CrippleStopNm - 20);
                raid.Orders.SetCourse(midway, raid.State.Position(port), append: false);
            }
            DateTime when = raid.State.Now.AddMinutes(30);
            raid.State.Now = when;
            raid.State.IntelOf(Red).Spotted[midway.Id] = when;
            PlanAt(raid, when);
            int raids = rai.Tasks.OfType<AirMissionTask>().Count(x => x.Mission == AirMission.Strike && x.TargetId == midway.Id);
            Assert.True(inside ? rai.Rhythm.Cripples[0].RaidFlown == default : rai.Rhythm.Cripples[0].How == "raid" && raids == 1 && rai.Rhythm.CounterRaids.Count == 1,
                        $"{(inside ? "inside 150 nm" : "worth a raid")}: {raids} raids, {rai.Rhythm.CounterRaids.Count} counter, how {rai.Rhythm.Cripples[0].How}");
        }
    }

    // (Never cheated: never closer than 150 nm where the bombers meet him.) Midway homeward just outside 150 nm
    // of her port, but inside it by the time a raid launched now would be over her (her reckoned place after its ready-up and flight): no raid;
    // far enough out that she is still outside it then: the raid.
    public static void ACripplesRaidNeverMeetsHimWithin150Nm()
    {
        foreach (bool meetsInside in new[] { true, false })
        {
            CampaignSim raid = EastAsia();
            SideAiState rai = Ai(raid);
            Rhythm rhythm = RhythmOf(raid);
            RhythmTests.Busy(raid);
            DailyStrikeTests.AnyTimeToday(raid, Red);
            // (The day's everyday raids flown already, a peak's and the lean's extra ones too: a raid at her can only be the cripple's counter raid.)
            foreach (DayStrikes day in rai.StrikesToday.Values)
                day.Flown = Commander.StrikesADay + 2;
            TaskForce midway = AtSea(raid, "CVBG Midway", FarFromBoth(raid, Rhythm.CrippleStopNm + 100));
            BaseDefinition port = raid.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && raid.State.OwnerOf(b.id) == Blue).OrderBy(b => GeoPoint.DistanceNm(raid.State.Position(b), midway.Position)).First();
            GeoPoint home = raid.State.Position(port);
            double far = Rhythm.CrippleStopNm + 30;
            // (In reach of red's bombers, clear of the defence of red's bases: Commander.Defend's raids apart.)
            bool Fit(GeoPoint p) => rhythm.RaidHours(Red, p) != null && raid.State.Definition.bases.Where(b => raid.State.OwnerOf(b.id) == Red)
                .All(b => GeoPoint.DistanceNm(raid.State.Position(b), p) > (raid.State.IsDepot(b) ? Commander.DepotThreatNm : Commander.ThreatNm) + 20);
            midway.Position = OpenFrom(raid, home, far, also: Fit);
            raid.Orders.SetCourse(midway, home, append: false);
            double flight = rhythm.RaidHours(Red, midway.Position).Value, run = Movement.MapKnots(midway) * flight;
            Assert.True(run > 10, $"(her run while a raid flies: {run:0} nm)");
            double nm = meetsInside ? Rhythm.CrippleStopNm + Math.Min(25, run / 2) : Rhythm.CrippleStopNm + run + 40;
            midway.Position = OpenFrom(raid, home, nm, also: Fit);
            raid.Orders.SetCourse(midway, home, append: false);
            flight = rhythm.RaidHours(Red, midway.Position).Value;
            bool inside = Rhythm.NearHisBase(raid.State, midway, Rhythm.CrippleStopNm, Rhythm.Reckoned(midway, flight));
            Assert.True(!Rhythm.NearHisBase(raid.State, midway, Rhythm.CrippleStopNm) && inside == meetsInside,
                        $"(outside 150 nm now, {(meetsInside ? "inside" : "outside")} when the raid is over her: {GeoPoint.DistanceNm(midway.Position, home):0} nm, flight {flight:0.0} h)");
            rai.Rhythm.Cripples.Add(new Cripple { TaskForceId = midway.Id, LeadHullId = midway.Ships[0].Id, BattleAt = raid.State.Now, Rolled = true, Follow = true, How = "raid" });
            DateTime when = raid.State.Now.AddMinutes(30);
            raid.State.Now = when;
            raid.State.IntelOf(Red).Spotted[midway.Id] = when;
            PlanAt(raid, when);
            int raids = rai.Tasks.OfType<AirMissionTask>().Count(x => x.Mission == AirMission.Strike && x.TargetId == midway.Id);
            // (The cripple's own raid, a counter raid; the day's everyday raid may still fly at her by its own rules.)
            Assert.True(meetsInside ? raids == 0 && rai.Rhythm.Cripples[0].RaidFlown == default && rai.Rhythm.CounterRaids.Count == 0
                                    : raids == 1 && rai.Rhythm.Cripples[0].RaidFlown != default && rai.Rhythm.CounterRaids.Count == 1,
                        $"{(meetsInside ? "she would be inside 150 nm when it is over her: no raid of the cripple's" : "outside 150 nm then too: the raid")} ({raids} raids, {rai.Rhythm.CounterRaids.Count} counter: "
                        + string.Join("; ", rai.Tasks.OfType<AirMissionTask>().Where(x => x.TargetId == midway.Id).Select(x => x.Describe(raid.State))) + $"; how {rai.Rhythm.Cripples[0].How}, last strike {rai.LastStrike:HH:mm})");
        }
    }

    // (D1: a beaten group goes home and leaves) A beaten red group on its way home, its job marked done and held by him:
    // D1 leaves it on its way home.
    public static void ABeatenGroupStillGoesHomeAndLeaves()
    {
        Known k = KnownScene();
        SideAiState ai = Ai(k.Sim);
        ai.Rhythm.BeatenAt[k.Red.Id] = k.T0;
        ai.Tasks.Add(new ReturnTask { Id = k.Sim.State.NextId(), MoverId = k.Red.Id, Since = k.T0 });
        PlanAt(k.Sim, k.T0.AddMinutes(30));
        Assert.True(ai.TaskOf(k.Red.Id) is ReturnTask && ai.Rhythm.KnownMoves.Count == 0, $"home: {ai.TaskOf(k.Red.Id)?.Describe(k.Sim.State)}");
    }

    // --- Who, the save --------------------------------------------------------------------------------------------------------------------

    // (Common) Before red's takeover, and for the player's commanders: no job marked done, no shadow; a job marked by hand before the takeover
    // gives nothing.
    public static void NoAfterTheFightRuleForThePlayersSideOrBeforeTheTakeover()
    {
        Known k = KnownScene();
        SideAiState ai = Ai(k.Sim);
        ai.Rhythm.JobDone.Clear();
        ai.TakenOver = false;
        Rhythm.MarkJobDone(k.Sim.State, ai, k.Red, k.His.Id);
        Assert.True(ai.Rhythm.JobDone.Count == 0, "before the takeover: no job marked");
        // (gameMaster false, the tutorial's rule: a job marked by hand gives nothing.)
        Known tutorial = KnownScene(given: NoGameMaster());
        PlanAt(tutorial.Sim, tutorial.T0.AddMinutes(30));
        Assert.True(!(Ai(tutorial.Sim).TaskOf(tutorial.Red.Id) is InterceptTask { Shadow: true }) && Ai(tutorial.Sim).Rhythm.KnownMoves.Count == 0,
                    $"gameMaster false: nothing ({Ai(tutorial.Sim).TaskOf(tutorial.Red.Id)?.Describe(tutorial.Sim.State)})");
        CampaignSim career = RhythmTests.EastAsia(mode: CampaignMode.Career);
        SideAiState mine = career.State.Command.Memory ??= new SideAiState { SideId = Blue };
        TaskForce blue = career.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 1);
        RhythmTests.AtSea(career, blue.Name, OffRed(career, 350));
        Rhythm.MarkJobDone(career.State, mine, blue, career.State.TaskForces.First(t => t.SideId == Red).Id);
        Assert.True(mine.Rhythm.JobDone.Count == 0, "his commanders: never");
    }

    // (Common: "a save without its fields loads and plays on") Package D's saved state crosses a save; a save without it loads empty and red plans on.
    public static void AnAfterTheFightSaveFromBeforeLoadsAndPlaysOn()
    {
        Known k = KnownScene();
        CampaignSim sim = k.Sim;
        SideAiState ai = Ai(sim);
        PlanAt(sim, k.T0.AddMinutes(30));
        ai.Rhythm.Cripples.Add(new Cripple { TaskForceId = k.His.Id, LeadHullId = k.His.Ships[0].Id, BattleAt = sim.State.Now, Rolled = true });
        ai.Rhythm.LimpGap["1:2"] = new LimpGap { BeatenId = 1, HisId = 2, Nm = 100, Rolled = true };
        ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = 999999, FallBack = true, Until = sim.State.Now.AddHours(4) });
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        RhythmState r = loaded.AiSides[Red].Rhythm;
        SideAiState lai = loaded.AiSides[Red];
        Assert.True(r.KnownMoves.Count == 1 && r.ShadowPairs.Count == 1 && r.Cripples.Count == 1 && r.LimpGap.Count == 1
                    && lai.TaskOf(k.Red.Id) is InterceptTask { Shadow: true } s && s.ShadowUntil == ((InterceptTask)ai.TaskOf(k.Red.Id)).ShadowUntil
                    && lai.Tasks.OfType<StationTask>().Any(t => t.FallBack), "kept across the save");
        JObject json = JObject.Parse(saved);
        foreach (string field in new[] { "JobDone", "KnownMoves", "ShadowPairs", "LimpGap", "Cripples", "Shadow", "ShadowUntil", "StopNearHisBaseNm", "FallBack", "Until" })
            foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == field).ToList())
                p.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string olderRefused);
        Assert.True(older != null && olderRefused == null, $"(the older save loaded: {olderRefused})");
        RhythmState o = older.AiSides[Red].Rhythm;
        Assert.True(o.JobDone.Count == 0 && o.KnownMoves.Count == 0 && o.ShadowPairs.Count == 0 && o.LimpGap.Count == 0 && o.Cripples.Count == 0, "a save from before: empty");
        var again = new CampaignSim(older, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.AI.Memory(Red).NextPlan = older.Now;
        again.AI.Update();
        Assert.True(again.AI.Memory(Red).Rhythm.Through == older.Now, "and red plans on");
    }
}
