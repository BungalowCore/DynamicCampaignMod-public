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

// (Rework P4, package B-a, "P4. Counters": getting ahead of him; the counter share) The game master
// gets ahead of him on East Asia 1985 as the mod ships it: his route read once it has stood a plan (Rhythm.Ahead), an arrival or a group at sea
// waiting ahead on it in the Counter share of the sends at him, once per task force a Back period (Rhythm.Draw, Commander.SendToShare), the wait
// and its end (Commander.Waits), the warning's roll (Rhythm.SetAmbush; (P7, package C) never reported), P5's seam, his carrier's way out.
internal static class AmbushTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    private static void PlanAt(CampaignSim sim, DateTime when)
    {
        sim.State.Now = when;
        Ai(sim).NextPlan = when;
        sim.AI.Update();
    }

    // His route made to have stood since the plan before (RhythmState.RouteSeen, as Measure keeps it).
    internal static void Stand(CampaignSim sim, TaskForce his)
    {
        RhythmOf(sim).Measure(Red, Ai(sim));
        Ai(sim).Rhythm.RouteSeen[his.Id].Since = sim.State.Now.AddMinutes(-30);
    }

    private static string SubClass(CampaignSim sim) =>
        GroupTemplates.Of(sim.State, Red).Where(t => t.kind == "submarine").SelectMany(t => t.slots).SelectMany(s => s.classes.Keys).First(u => sim.Catalog.Ship(u) != null);

    private static string SurfaceClass(CampaignSim sim) =>
        GroupTemplates.Of(sim.State, Red).Where(t => t.kind == "surfaceAction").SelectMany(t => t.slots).SelectMany(s => s.classes.Keys).First(u => sim.Catalog.Ship(u) != null);

    // A scene: `name` of his at sea in a region of red's own waters (open ocean with `openOcean`), on a 900 nm route through open water that has
    // stood a plan, with a wait point at least 330 nm on that an arrival of a submarine (and, in red's waters, of a surface group) could take.
    internal sealed class Scene
    {
        public CampaignSim Sim;
        public TaskForce His;
        public string Region;
        public GeoPoint Start, End;
    }

    // East Asia with red's game master off (campaign.json's "gameMaster": false, the tutorial's; a fresh copy of the definition), red marked
    // taken over as RhythmTests.EastAsia does.
    private static CampaignSim NoGameMaster()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.ai.gameMaster = false;
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Difficulty = Difficulty.Normal }), RhythmTests.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        RhythmTests.AllHome(sim);
        return sim;
    }

    internal static Scene Find(string name, bool openOcean = false, Difficulty difficulty = Difficulty.Normal, double redClearNm = 0, CampaignMode mode = CampaignMode.TheatreCommander,
                              CampaignSim given = null)
    {
        CampaignSim sim = given ?? RhythmTests.EastAsia(difficulty, mode);
        SideAiState ai = Ai(sim);
        Rhythm rhythm = RhythmOf(sim);
        SectorMap map = sim.State.Sectors;
        string sub = SubClass(sim), surface = SurfaceClass(sim);
        bool Passes(GeoPoint p, string unit) =>
            sim.AI.Cast.NearestPortTo(Red, p) is BaseDefinition from && sim.AI.Cast.SeaRefusal(p, new List<string> { unit }, from) == null;
        // (Nearest red's naval bases first: in reach of its groups' fuel.)
        List<GeoPoint> redPorts = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red).Select(b => sim.State.Position(b)).ToList();
        foreach (string region in map.SectorIds.OrderBy(r => redPorts.Min(b => GeoPoint.DistanceNm(b, map.Labels[map.Index(r)]))).ThenBy(r => r, StringComparer.Ordinal))
        {
            if (sim.AI.Cast.OwnWaters(Red, region) == openOcean)
                continue;
            GeoPoint at = map.Labels[map.Index(region)];
            if (!sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM)
                || sim.State.Definition.bases.Any(b => sim.State.OwnerOf(b.id) == Red && GeoPoint.DistanceNm(sim.State.Position(b), at) < redClearNm))
                continue;
            for (int bearing = 0; bearing < 360; bearing += 30)
            {
                GeoPoint end = GeoPoint.Offset(at, bearing, 900);
                if (!sim.Orders.Nav.IsOpenWater(end, NavGrid.OpenWaterDepthM))
                    continue;
                TaskForce his = RhythmTests.AtSea(sim, name, at);
                if (sim.Orders.SetCourse(his, end, append: false, enterPort: false) != null || his.Route.Count == 0)
                    continue;
                Stand(sim, his);
                if (rhythm.WaitPoints(Red, ai, his, null).Any(p => p.Nm >= 330 && Passes(p.At, sub) && (openOcean || Passes(p.At, surface))))
                    return new Scene { Sim = sim, His = his, Region = Rhythm.RegionKey(sim.State, at), Start = at, End = end };
            }
        }
        throw new InvalidOperationException($"no scene for {name}");
    }

    // The clock moved on by minutes until the ambush roll for `by()` at `his` is `want`.
    // ((1.0.1, the new starting air forces) And, for an ambush wanted, a minute whose timed attack roll at him does not fire (that roll
    // comes first in the share's sends: fired, an attack forms or plain chases go, never the ambush). The smaller air forces moved every task
    // force's id, and with it the minute the rolls fall on: the first minute of the ambush roll now fired the attack's too.)
    internal static void RollTo(CampaignSim sim, TaskForce his, Func<string> by, bool want = true)
    {
        DateTime start = sim.State.Now;
        int minute = 0;
        while (Rhythm.AmbushRoll(sim.State, Red, his.Id, by(), Rhythm.Of(sim.State).Counter) != want
               || want && Rhythm.AttackRoll(sim.State, Red, his.Id, Rhythm.Of(sim.State).Counter))
            sim.State.Now = start.AddMinutes(++minute);
    }

    // An everyday arrival drawn at his group now (the rhythm's Draw, as Everyday draws it), the region measured first.
    internal static Arrival DrawAt(Scene s)
    {
        CampaignSim sim = s.Sim;
        RhythmOf(sim).Measure(Red, Ai(sim));
        RegionPace pace = RhythmTests.Pace(sim, s.Region);
        return RhythmOf(sim).Draw(Red, Ai(sim), pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(s.His.Id), 0);
    }

    internal static Arrival DrawOnRoll(Scene s, bool want = true)
    {
        RollTo(s.Sim, s.His, () => $"a{Ai(s.Sim).ArrivalsMade + 1}", want);
        return DrawAt(s);
    }

    private static bool OnHisRoute(TaskForce his, GeoPoint p) => Rhythm.HoursNear(his, p, 2) != null;

    // --- B1: an arrival ahead ---------------------------------------------------------------------------------------------------------

    // (B1: also plans in port; only a route that has stood unchanged since the previous plan is read) On its roll an
    // everyday arrival at DESRON 15 waits on his route: placed there (its At its WaitAt), 300 nm and more from every mover of his, passing the
    // whole sea test, counted where he is. No route, no ambush; a route plotted since the last plan, none.
    public static void AnArrivalWaitsAheadOnHisRoute()
    {
        Scene s = Find("DESRON 15");
        CampaignSim sim = s.Sim;
        Arrival arrival = DrawOnRoll(s);
        Assert.True(arrival?.WaitAt is GeoPoint wait && arrival.At is GeoPoint at && at.Lat == wait.Lat && at.Lon == wait.Lon && arrival.PortId == null,
                    $"the arrival waits ahead on his route ({arrival?.TemplateId}, wait {arrival?.WaitAt}, at {arrival?.At}, port {arrival?.PortId})");
        GeoPoint point = arrival.WaitAt.Value;
        Assert.True(OnHisRoute(s.His, point), "the point lies on his route");
        Assert.True(sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).All(t => GeoPoint.DistanceNm(t.Position, point) >= Cast.ArriveClearNm),
                    "300 nm and more from every mover of his");
        Assert.True(sim.AI.Cast.SeaRefusal(point, arrival.Classes, sim.State.Base(arrival.FromId)) == null && sim.AI.Cast.NearestPortTo(Red, point)?.id == arrival.FromId,
                    "the whole sea test passed, sailing from the nearest supplied port of its side in that sea");
        Assert.True(arrival.Purpose == ArrivalPurpose.Everyday && arrival.Region == s.Region && arrival.TargetId == s.His.Id, "an everyday arrival of his region, at him");
        Ambush ambush = Ai(sim).Rhythm.Ambushes.Single();
        Assert.True(ambush.ArrivalId == arrival.Id && ambush.TaskForceId == s.His.Id && ambush.GroupId == 0 && ambush.Waiting == default, "its ambush recorded, not yet waiting");
        // (Placed at its due time: there, and the commander gives it the waiting chase.)
        sim.State.Now = sim.State.Now.AddMinutes(30);
        string refusal = sim.AI.Cast.Refusal(arrival, new Cast.Spot { At = point, FromId = arrival.FromId });
        PlanAt(sim, sim.State.Now);
        TaskForce placed = sim.State.TaskForces.FirstOrDefault(t => t.Id == arrival.GroupId);
        Assert.True(placed != null && GeoPoint.DistanceNm(placed.Position, point) <= Rhythm.WaitPlacedNm,
                    $"placed at its point ({arrival.PlacedHow}, {placed?.Position} against {point}; its spot's refusal before: {refusal}; at: {arrival.At}, from {arrival.FromId})");
        Assert.True(Ai(sim).TaskOf(placed.Id) is InterceptTask { WaitAt: GeoPoint w } chase && chase.TargetId == s.His.Id && GeoPoint.DistanceNm(w, point) < 0.01
                    && ambush.GroupId == placed.Id && ambush.Waiting == sim.State.Now,
                    $"it waits there, a chase of him: {Ai(sim).TaskOf(placed.Id)?.Describe(sim.State)}");

        // No route: none.
        Scene none = Find("DESRON 15");
        none.His.Route.Clear();
        RhythmOf(none.Sim).Measure(Red, Ai(none.Sim));
        Arrival plain = DrawOnRoll(none);
        Assert.True(plain != null && plain.WaitAt == null && Ai(none.Sim).Rhythm.Ambushes.Count == 0, "no route: no ambush");

        // A route plotted since the last plan: none.
        Scene fresh = Find("DESRON 15");
        fresh.Sim.Orders.SetCourse(fresh.His, fresh.End, append: false, enterPort: false);
        fresh.His.DestinationPortId = null;
        Ai(fresh.Sim).Rhythm.RouteSeen.Clear();
        Arrival early = DrawOnRoll(fresh);
        Assert.True(early != null && early.WaitAt == null, "a route plotted since the last plan: none");
        // (Passing a waypoint is no change: the route stood keeps its time.)
        Scene on = Find("DESRON 15");
        DateTime since = Ai(on.Sim).Rhythm.RouteSeen[on.His.Id].Since;
        on.His.Route.RemoveAt(0);
        RhythmOf(on.Sim).Measure(Red, Ai(on.Sim));
        Assert.True(Ai(on.Sim).Rhythm.RouteSeen[on.His.Id].Since == since, "a route point passed: the same route");
    }

    // --- B1: a group at sea -----------------------------------------------------------------------------------------------------------

    // Midway under way on a scene's route, a free red surface group weaker than her top 120 nm off her route's point 360 nm ahead, everything
    // else of red's busy; red's plan at the first minute whose ambush roll for that group is on.
    private static (Scene Scene, TaskForce Red) Bow(CampaignSim given = null, Action<CampaignSim> before = null)
    {
        Scene s = Find("CVBG Midway", redClearNm: 360, given: given);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        double top = 0.9 * Commander.StrengthOf(sim.Catalog, s.His);
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                         && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni) && Commander.StrengthOf(sim.Catalog, t) < 0.5 * top
                                                         && !sim.State.Definition.patrols.Any(p => p.force == t.Name));
        ai.Tasks.RemoveAll(t => t.MoverId == red.Id);
        if (!red.AtSea)
            sim.Orders.Sortie(red);
        red.Route.Clear();
        red.LeavingPortUntil = default;
        Rhythm.AheadPoint ahead = RhythmOf(sim).Ahead(ai, s.His).First(p => p.Nm >= 360);
        double course = GeoPoint.BearingDeg(s.Start, ahead.At);
        red.Position = new[] { 90, 270, 60, 300, 120, 240 }.Select(d => GeoPoint.Offset(ahead.At, course + d, 120))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        // (Red's depots each with a guard already, other groups of its: the free group is not taken to guard one.)
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red))
            if (sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && t != red && t.Convoy == null && t.Ships.Count > 0 && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = sim.State.Position(depot), Since = sim.State.Now });
            }
        RollTo(sim, s.His, () => $"g{red.Id}");
        before?.Invoke(sim);
        PlanAt(sim, sim.State.Now);
        return (s, red);
    }

    // His course turned about: a new route on open water away from where he was going.
    private static bool TurnAbout(CampaignSim sim, Scene s)
    {
        TaskForce his = sim.State.TaskForces.First(t => t.Id == s.His.Id);
        double away = GeoPoint.BearingDeg(s.End, s.Start);
        foreach (double nm in new[] { 600.0, 400, 250 })
            foreach (double off in new[] { 0.0, 30, -30, 60, -60 })
            {
                GeoPoint back = GeoPoint.Offset(his.Position, away + off, nm);
                if (sim.Orders.Nav.IsOpenWater(back, NavGrid.OpenWaterDepthM) && sim.Orders.SetCourse(his, back, append: false, enterPort: false) == null && his.Route.Count > 0)
                    return true;
            }
        return false;
    }

    // (B1: "a group already at sea: at the nearest point of his route at least 150 nm ahead of him that it reaches at least an hour before he
    // does") On its roll the free red group cuts across Midway's bow: it waits on her route, a point it reaches an hour before her, a chase of
    // her in every count (counted where she is).
    public static void AGroupAtSeaCutsAcrossHisBow()
    {
        var (s, red) = Bow();
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Rhythm rh = RhythmOf(sim);
        Assert.True(ai.TaskOf(red.Id) is InterceptTask { WaitAt: GeoPoint wait } chase && chase.TargetId == s.His.Id,
                    $"it waits ahead of her: {ai.TaskOf(red.Id)?.Describe(sim.State)} | stood {rh.Stood(ai, s.His)}, ahead {rh.Ahead(ai, s.His).Count}, "
                    + $"points {rh.WaitPoints(Red, ai, s.His, red).Count} (any {rh.WaitPoints(Red, ai, s.His, null).Count}), roll {Rhythm.AmbushRoll(sim.State, Red, s.His.Id, $"g{red.Id}", Rhythm.Of(sim.State).Counter)}, "
                    + $"slot {rh.SlotFree(ai, s.His)}, red at {red.Position} {Movement.MapKnots(red):0} kn, her {Movement.MapKnots(s.His):0} kn, route {s.His.Route.Count}");
        var task = (InterceptTask)ai.TaskOf(red.Id);
        GeoPoint point = task.WaitAt.Value;
        double hers = Rhythm.HoursNear(s.His, point, 2) ?? -1, its = GeoPoint.DistanceNm(red.Position, point) / Movement.MapKnots(red);
        Assert.True(hers >= 0 && its + Rhythm.AmbushLeadHours <= hers + 1e-6, $"on her route, reached an hour before her ({its:0.0} h against {hers:0.0} h)");
        Assert.True(GeoPoint.DistanceNm(s.His.Position, point) >= Rhythm.AmbushAheadNm - 1, "at least 150 nm ahead of her");
        Assert.True(Math.Abs((task.WaitUntil - sim.State.Now).TotalHours - hers - Rhythm.AmbushOverHours) < 0.2, "it waits until her time there plus 3 h");
        Ambush ambush = ai.Rhythm.Ambushes.Single();
        Assert.True(ambush.GroupId == red.Id && ambush.Waiting == sim.State.Now && !ambush.Sub, "its ambush, waiting");
        Assert.True(RhythmOf(sim).Attacking(task) is GeoPoint aim && GeoPoint.DistanceNm(aim, s.His.Position) < 1 && Rhythm.TargetOf(task) == s.His.Id,
                    "a chase of her in every count, counted where she is");
        Assert.True(!Rhythm.Filler(task), "never a filler");
    }

    // --- The corridor ---------------------------------------------------------------------------------------------------------------

    // (B1, pitfall "the corridor rule between him and his nearest base (every wait point)") Every wait point of a scene: clear of his bases
    // and of the line from each group of his to its nearest base; a second group of his 400 nm beyond the first wait point, its way home through
    // it: that point no longer one. His route ending at a base of his: neither its end nor a point within 150 nm of the line to it.
    public static void TheAmbushNeverLiesBetweenHimAndHisNearestBase()
    {
        Scene s = Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Rhythm rhythm = RhythmOf(sim);
        List<Rhythm.AheadPoint> waits = rhythm.WaitPoints(Red, ai, s.His, null);
        List<GeoPoint> hisBases = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue).Select(b => sim.State.Position(b)).ToList();
        Assert.True(waits.Count > 0 && waits.All(p => sim.AI.Cast.Corridor(p.At) == null && hisBases.All(b => GeoPoint.DistanceNm(b, p.At) >= Cast.ClearNm)),
                    "every wait point clear of his bases and his corridors");
        GeoPoint first = waits[0].At;
        BaseDefinition home = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Blue)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), first)).First();
        GeoPoint beyond = GeoPoint.Offset(first, GeoPoint.BearingDeg(sim.State.Position(home), first), 400);
        TaskForce other = RhythmTests.AtSea(sim, sim.State.TaskForces.First(t => t.SideId == Blue && t != s.His && t.Convoy == null && t.Ships.Count > 0
                                                                                && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)).Name, beyond);
        if (sim.AI.Cast.Corridor(first) == other)
            Assert.True(!rhythm.WaitPoints(Red, ai, s.His, null).Any(p => GeoPoint.DistanceNm(p.At, first) < 1), "his second group's way home through it: no longer a wait point");
        else
            Assert.True(sim.AI.Cast.Corridor(first) == null, "(its way home elsewhere: the point stands)");
        other.PortId = home.id;
        other.Position = sim.State.Position(home);

        // His route ending at a base of his (its end his port): neither its end nor a point within 150 nm of the line to it.
        BaseDefinition far = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Blue)
            .OrderByDescending(b => GeoPoint.DistanceNm(sim.State.Position(b), s.Start)).First();
        s.His.DestinationPortId = far.id;
        Stand(sim, s.His);
        List<Rhythm.AheadPoint> homeward = rhythm.WaitPoints(Red, ai, s.His, null);
        Assert.True(homeward.All(p => !p.Last && Cast.SegmentNm(p.At, s.His.Position, sim.State.Position(far)) >= Cast.ClearNm),
                    "not its end, nor within 150 nm of the line to his base");
        Assert.True(rhythm.Ahead(ai, s.His).Any(p => p.Last), "(its end 60 nm short of the port, read but not tried)");
    }

    // (B1: in open ocean only submarines arrive) Pearl Harbor's group on a route in open ocean: the arrival waiting ahead is a
    // submarine group.
    public static void InOpenOceanTheAmbushIsASubmarine()
    {
        Scene s = Find("Pearl Harbor Surface Action Group", openOcean: true);
        Arrival arrival = DrawOnRoll(s);
        GroupTemplateDefinition template = arrival == null ? null : GroupTemplates.ById(s.Sim.State, arrival.TemplateId);
        Assert.True(arrival?.WaitAt != null && template?.kind == "submarine", $"a submarine waits ahead ({arrival?.TemplateId}, wait {arrival?.WaitAt})");
        Assert.True(Ai(s.Sim).Rhythm.Ambushes.Single().Sub && Rhythm.SubmarineAhead(s.Sim.State, Ai(s.Sim), s.His), "a submarine's ambush, kept for P5");
    }

    // --- How often --------------------------------------------------------------------------------------------------------------------

    // (The counter share: the group waits ahead on his course in the Counter share of those times (Easy 1 in 4, Normal 1 in 3,
    // Hard 1 in 2); otherwise it chases him as before) The ambush roll by difficulty over 600 seeded sends; off it, an arrival at him is an
    // ordinary one and his slot stays free; on it, it waits.
    public static void TheAmbushComesInTheCounterShare()
    {
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim sim = RhythmTests.EastAsia(d);
            double share = Rhythm.Of(sim.State).Counter;
            DateTime start = sim.State.Now;
            int on = 0, sends = 600;
            for (int i = 0; i < sends; i++)
            {
                sim.State.Now = start.AddMinutes(30 * (i / 3));
                if (Rhythm.AmbushRoll(sim.State, Red, 4242, $"g{i % 3}", share))
                    on++;
            }
            double got = (double)on / sends;
            Assert.True(Math.Abs(got - share) < 0.06, $"{d}: {got:0.000} of the sends against {share:0.000}");
        }
        Scene s = Find("DESRON 15");
        Arrival off = DrawOnRoll(s, want: false);
        Assert.True(off != null && off.WaitAt == null && RhythmOf(s.Sim).SlotFree(Ai(s.Sim), s.His) && Ai(s.Sim).Rhythm.Ambushes.Count == 0,
                    "off the roll: an ordinary arrival, his slot still free");
        Ai(s.Sim).Arrivals.Clear();
        Arrival on2 = DrawOnRoll(s);
        Assert.True(on2?.WaitAt != null && !RhythmOf(s.Sim).SlotFree(Ai(s.Sim), s.His), "on it: it waits, his slot used");
    }

    // (Once a day per group: at most one such move per task force of his per Back period, Easy 36 h, Normal 24 h, Hard 12 h)
    // After an ambush at DESRON 15, another arrival on its roll within the Back hours is an ordinary one; past them his slot is free again. A part
    // split off him and the part keeping his lead hull get no fresh slot.
    public static void OneMovePerTaskForcePerBackPeriod()
    {
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            Scene s = Find("DESRON 15", difficulty: d);
            CampaignSim sim = s.Sim;
            Rhythm rhythm = RhythmOf(sim);
            double back = Rhythm.Of(sim.State).BackHours;
            Assert.True(DrawOnRoll(s)?.WaitAt != null, $"{d}: the first waits");
            DateTime set = sim.State.Now;
            sim.State.Now = set.AddHours(back - 1);
            Ai(sim).Arrivals.Clear();
            Stand(sim, s.His);
            Assert.True(DrawOnRoll(s)?.WaitAt == null || (sim.State.Now - set).TotalHours >= back, $"{d}: within {back} h, another is an ordinary arrival");
            sim.State.Now = set.AddHours(back - 0.5);
            Assert.True(!rhythm.SlotFree(Ai(sim), s.His), $"{d}: his slot used until {back} h");
            // ((Rework P6, D6: one surprise per task force a day, rewritten to the new rule) Past the Back hours his slot is free
            // again only on a new day: the ambush was his day's surprise.)
            sim.State.Now = set.AddHours(back + 0.5);
            bool newDay = sim.State.Now.Date > set.Date;
            Assert.True(rhythm.SlotFree(Ai(sim), s.His) == newDay, $"{d}: after {back} h free again only on a new day ({newDay})");
            sim.State.Now = new[] { set.AddHours(back + 0.5), set.Date.AddDays(1).AddMinutes(30) }.Max();
            Assert.True(rhythm.SlotFree(Ai(sim), s.His), $"{d}: free again after {back} h and on a new day");
        }
        // A split: neither part gets a fresh slot.
        Scene split = Find("DESRON 15");
        Assert.True(DrawOnRoll(split)?.WaitAt != null, "(the first waits)");
        TaskForce his = split.His;
        Assert.True(his.Ships.Count >= 2, "(DESRON 15 of two ships or more)");
        var part = new TaskForce { Id = split.Sim.State.NextId(), Name = "Split", SideId = Blue, Nation = his.Nation, Position = his.Position };
        part.Ships.Add(his.Ships[his.Ships.Count - 1]);
        his.Ships.RemoveAt(his.Ships.Count - 1);
        split.Sim.State.TaskForces.Add(part);
        Assert.True(!RhythmOf(split.Sim).SlotFree(Ai(split.Sim), his) && !RhythmOf(split.Sim).SlotFree(Ai(split.Sim), part), "a split: no fresh slot for either part");
    }

    // --- B2: the wait and its end ----------------------------------------------------------------------------------------------------

    // (It becomes a chase) The red group waiting across Midway's bow: she turns about, and at the next plan it chases her (its
    // wait cleared, the chase's time from now, its ambush ended), never set waiting again; she hove to short of the point: the same.
    public static void HeTurnsAndTheAmbushBecomesAChase()
    {
        var (s, red) = Bow();
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Assert.True(ai.TaskOf(red.Id) is InterceptTask { WaitAt: not null }, "(it waits ahead of her)");
        Assert.True(TurnAbout(sim, s), "(she turns about)");
        DateTime turn = sim.State.Now.AddMinutes(30);
        PlanAt(sim, turn);
        Assert.True(ai.TaskOf(red.Id) is InterceptTask { WaitAt: null } chase && chase.TargetId == s.His.Id && chase.ChaseSince == turn,
                    $"it chases her: {ai.TaskOf(red.Id)?.Describe(sim.State)}");
        Ambush ambush = ai.Rhythm.Ambushes.Single();
        Assert.True(ambush.TurnedAt == turn && ambush.Why == "he turned", $"its ambush ended ({ambush.Why})");
        for (int i = 1; i <= 4; i++)
        {
            PlanAt(sim, turn.AddMinutes(30 * i));
            Assert.True(!ai.Tasks.OfType<InterceptTask>().Any(t => t.WaitAt != null), "never set waiting again");
        }

        // She heaves to short of the point: it chases her.
        var (h, boat) = Bow();
        SideAiState hai = Ai(h.Sim);
        var waiting = (InterceptTask)hai.TaskOf(boat.Id);
        Assert.True(Rhythm.WaitEnds(h.Sim.State, waiting, h.His) == null, "(under way, it waits on)");
        h.His.SpeedKnots = 0;
        Assert.True(Rhythm.WaitEnds(h.Sim.State, waiting, h.His) == "he slowed", "hove to: the wait ends");
        h.His.SpeedKnots = 20;
        h.Sim.State.Now = waiting.WaitUntil;
        Assert.True(Rhythm.WaitEnds(h.Sim.State, waiting, h.His) == "the wait ran out", "3 h past her time there: the wait ends");
    }

    // (Common, "Counting": "whatever is sent at a group of his is counted at that group and in the region where HE is") An arrival waiting ahead
    // is of his region and drawn at him; one whose place lies in another region is counted in his (its committed and his group's), not the
    // other's; marked of the other region, it would not be.
    public static void TheAmbushIsCountedWhereHeIs()
    {
        Scene s = Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Arrival drawn = DrawOnRoll(s);
        Assert.True(drawn?.WaitAt != null && drawn.Region == s.Region && drawn.Purpose == ArrivalPurpose.Everyday, "the ambush's arrival: everyday, of his region");
        ai.Arrivals.Clear();
        string elsewhere = sim.State.Sectors.SectorIds.First(r => r != s.Region);
        GeoPoint other = sim.State.Sectors.Labels[sim.State.Sectors.Index(elsewhere)];
        double Counted(Arrival a)
        {
            ai.Arrivals.Clear();
            ai.Arrivals.Add(a);
            RhythmOf(sim).Measure(Red, ai);
            return RhythmTests.Pace(sim, s.Region)?.Committed ?? 0;
        }
        Arrival At(string region, ArrivalPurpose purpose)
        {
            var a = new Arrival { Id = 9001, SideId = Red, TemplateId = drawn.TemplateId, Region = region, Purpose = purpose, Decided = sim.State.Now, Due = sim.State.Now.AddHours(1),
                                  At = other, WaitAt = other, TargetId = s.His.Id };
            a.Classes.AddRange(drawn.Classes);
            return a;
        }
        double right = Counted(At(s.Region, ArrivalPurpose.Everyday));
        Assert.True(right > 0 && RhythmTests.Pace(sim, s.Region).Group(s.His.Id).Committed > 0, $"counted in his region and at him ({right:0})");
        Assert.True(Counted(At(elsewhere, ArrivalPurpose.Everyday)) == 0, "marked of the other region: not counted in his");
        Assert.True(Counted(At(s.Region, ArrivalPurpose.Test)) == 0, "of another purpose: not counted");
    }

    // --- B3: the warning ----------------------------------------------------------------------------------------------------------------

    // (B3) The warning's roll by difficulty was tested here (TheWarningIsRolledAndSaved). ((Rework P7: the Pace's AmbushWarned share goes)
    // Rewritten to the new rule: an ambush carries no warned roll nor flag, the pace no share, and an older
    // save's ambush with its "Warned" flag still loads, the same ambush.)
    public static void AnAmbushCarriesNoWarning()
    {
        Assert.True(typeof(Ambush).GetField("Warned") == null, "no warned flag on an ambush");
        Assert.True(typeof(Rhythm.Pace).GetField("AmbushWarned") == null, "no ambush warned share in the pace");
        var (b, _) = Bow();
        CampaignSim sim = b.Sim;
        Ambush was = Ai(sim).Rhythm.Ambushes.Single();
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        Assert.True(saved.Contains("\"WayOut\":"), "(the ambush's fields in the save)");
        string older = saved.Replace("\"WayOut\":", "\"Warned\": true, \"WayOut\":");
        CampaignState loaded = CampaignSave.Read(older, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"an older save with the flag loads ({refused})");
        Ambush again = loaded.AiSides[Red].Rhythm.Ambushes.Single();
        Assert.True(again.Id == was.Id && again.Until == was.Until && again.GroupId == was.GroupId, "the same ambush");
    }

    // ((Rework P7, package C: intelligence warns only of peaks and landings) A group waiting ahead of him: no report on
    // it at the report's hour, and no "ambush/" key in his report book. (The warned roll is gone, so one ambush, no flag.)
    public static void NoAmbushIsEverReported()
    {
        var (b, red) = Bow();
        CampaignSim sim = b.Sim;
        Ambush ambush = Ai(sim).Rhythm.Ambushes.Single();
        Assert.True(ambush.Waiting != default && ambush.TurnedAt == default && red.AtSea, "(its group waits ahead of her)");
        int Reports() => sim.State.IntelReports?.Of(Blue).Reports.Count(r => r.Kind == ReportKind.GroupAtSea && r.MoverId == red.Id) ?? 0;
        int before = Reports();
        sim.GradedReports.Update();
        Assert.True(Reports() == before, $"{Reports() - before} report(s) on its group at the report's hour");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.GradedReports.Update();
        Assert.True(!sim.State.IntelReports.Of(Blue).LandingsWeighed.Keys.Any(k => k.StartsWith("ambush/")), "no ambush key written");
    }

    // --- B4: P5's hidden submarine ------------------------------------------------------------------------------------------------------

    // (B4, My calls: "the two never fall on one task force within P5's 4 days") A submarine of P4's set ahead of a task force of his is P5's seam
    // (SubmarineAhead, its own ambush); a surprise submarine of P5's met him within 4 days (a met record, HiddenSubs): no submarine waits ahead of
    // him (in open ocean, no ambush at all); after the 4 days, one may.
    public static void PFivesHiddenSubmarineAndOursNeverMeetOneTaskForce()
    {
        Scene s = Find("Pearl Harbor Surface Action Group", openOcean: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        HiddenSub met = HiddenSubs.RecordFor(sim.State, s.His, 20, 0, new[] { SubClass(sim) }, null, null);
        met.MetAt = sim.State.Now;
        ai.Rhythm.HiddenSubs.Add(met);
        Arrival barred = DrawOnRoll(s);
        Assert.True(barred == null || barred.WaitAt == null, "P5's boat met him: no submarine ahead");
        Assert.True(!Rhythm.SubmarineAhead(sim.State, ai, s.His), "(none kept for P5)");
        sim.State.Now = sim.State.Now.AddDays(Rhythm.SubmarineSeamDays).AddMinutes(30);
        ai.Arrivals.Clear();
        Stand(sim, s.His);
        Arrival after = DrawOnRoll(s);
        Assert.True(after?.WaitAt != null && Rhythm.SubmarineAhead(sim.State, ai, s.His), "after 4 days: one waits, kept for P5");
    }

    // (Rework P5, A1, my calls: "keyed by the lead hull and matched against any of his ships") A submarine of P4's waiting ahead of his group:
    // split off the part holding his lead hull and merge it into another group of his; the seam falls on both (SubmarineAhead true for each);
    // a P5 met record bars both the same way (SubmarineBarred). Fails with the old key by his task force's id.
    public static void TheSubmarineSeamSurvivesASplitAndAMerge()
    {
        Scene s = Find("Pearl Harbor Surface Action Group", openOcean: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Arrival arrival = DrawOnRoll(s);
        Assert.True(arrival?.WaitAt != null && ai.Rhythm.Ambushes.Single().Sub, "(a submarine waits ahead of him)");
        Assert.True(s.His.Ships.Count >= 2, $"(his group has {s.His.Ships.Count} ships)");
        // The lead hull's part split off as a new task force, then merged into another group of his.
        Hull lead = s.His.Ships[0];
        s.His.Ships.Remove(lead);
        var part = new TaskForce { Id = sim.State.NextId(), SideId = Blue, Name = "Split", Position = s.His.Position };
        part.Ships.Add(lead);
        sim.State.TaskForces.Add(part);
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == Blue && t != s.His && t != part && t.Convoy == null && t.Ships.Count > 0);
        other.Ships.Add(lead);
        part.Ships.Clear();
        sim.State.TaskForces.Remove(part);
        Assert.True(Rhythm.SubmarineAhead(sim.State, ai, s.His), "the part he kept: the seam holds (its other ships)");
        Assert.True(Rhythm.SubmarineAhead(sim.State, ai, other), "the group his lead hull went to: the seam holds");
        TaskForce stranger = sim.State.TaskForces.First(t => t.SideId == Blue && t != s.His && t != other && t.Convoy == null && t.Ships.Count > 0);
        Assert.True(!Rhythm.SubmarineAhead(sim.State, ai, stranger), "(a group of his never in it: none)");
        // A P5 boat met him before the split bars both parts.
        HiddenSub met = HiddenSubs.RecordFor(sim.State, other, 20, 0, new[] { SubClass(sim) }, null, null);
        met.MetAt = sim.State.Now;
        ai.Rhythm.HiddenSubs.Add(met);
        lead = other.Ships[0];
        other.Ships.Remove(lead);
        var third = new TaskForce { Id = sim.State.NextId(), SideId = Blue, Name = "Split 2", Position = other.Position };
        third.Ships.Add(lead);
        sim.State.TaskForces.Add(third);
        Assert.True(RhythmOf(sim).SubmarineBarred(ai.Rhythm, other) && RhythmOf(sim).SubmarineBarred(ai.Rhythm, third) && !RhythmOf(sim).SubmarineBarred(ai.Rhythm, stranger),
                    "P5's met boat bars both parts of the group it met, no other");
    }

    // (Rework P5, A1) A submarine of P4's ambush is kept SubmarineSeamDays (P5's seam reads it), though an ambush is otherwise dropped
    // AmbushKeepHours after its end. Fails with the old Forget.
    public static void ASubmarineAmbushIsKeptFourDays()
    {
        Scene s = Find("Pearl Harbor Surface Action Group", openOcean: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Arrival arrival = DrawOnRoll(s);
        Ambush ambush = ai.Rhythm.Ambushes.Single();
        Assert.True(arrival?.WaitAt != null && ambush.Sub, "(a submarine waits ahead of him)");
        Rhythm.Turned(ambush, sim.State.Now, "test");
        sim.State.Now = sim.State.Now.AddDays(3);
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(ai.Rhythm.Ambushes.Contains(ambush) && Rhythm.SubmarineAhead(sim.State, ai, s.His), "3 days after it turned: kept, the seam holds");
        sim.State.Now = sim.State.Now.AddDays(1).AddMinutes(1);
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(!ai.Rhythm.Ambushes.Contains(ambush) && !Rhythm.SubmarineAhead(sim.State, ai, s.His), "after 4 days: dropped");
    }

    // --- B5: her way out ----------------------------------------------------------------------------------------------------------------

    // (B5, A4's CarrierStruck: "his carrier struck its base, so submarines wait on her way out") Midway's strike landed on Knevichi: on a counter
    // roll at her the answer is a submarine on her way out; with no free boat, an arrival of a submarine waiting ahead on her route, her slot
    // used, the record struck off. No route: the record waits.
    public static void ASubmarineWaitsOnHerWayOut()
    {
        Scene s = Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Rhythm rhythm = RhythmOf(sim);
        rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = s.His.Ships[0].Id, Weight = 500, LaunchedAt = sim.State.Now });
        Assert.True(ai.Rhythm.LastMove[s.His.Id].Kind == HisMoveKind.CarrierStruck, "(her strike: her last move)");
        Rhythm.CounterAnswer answer = rhythm.Answer(Red, ai, s.Region, s.His);
        Assert.True(answer.WayOut && answer.Kind == "submarine", $"the answer: a submarine on her way out ({answer.Why})");
        rhythm.Measure(Red, ai);
        RegionPace pace = RhythmTests.Pace(sim, s.Region);
        Arrival boat = rhythm.WayOutArrival(Red, ai, pace, pace.Group(s.His.Id));
        GroupTemplateDefinition template = boat == null ? null : GroupTemplates.ById(sim.State, boat.TemplateId);
        Assert.True(boat?.WaitAt != null && template?.kind == "submarine" && OnHisRoute(s.His, boat.WaitAt.Value), $"a submarine waits ahead on her route ({boat?.TemplateId})");
        Ambush ambush = ai.Rhythm.Ambushes.Single();
        Assert.True(ambush.WayOut && ambush.Sub && !rhythm.SlotFree(ai, s.His) && !ai.Rhythm.LastMove.ContainsKey(s.His.Id), "her slot used, the record struck off");

        // No route: the record waits, the table answers.
        Scene none = Find("CVBG Midway");
        Rhythm r2 = RhythmOf(none.Sim);
        r2.OnStrikeLanded(new StrikeLanded { Base = none.Sim.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = none.His.Ships[0].Id, Weight = 500, LaunchedAt = none.Sim.State.Now });
        none.His.Route.Clear();
        r2.Measure(Red, Ai(none.Sim));
        Rhythm.CounterAnswer table = r2.Answer(Red, Ai(none.Sim), none.Region, none.His);
        Assert.True(!table.WayOut && table.Why == "a carrier group" && Ai(none.Sim).Rhythm.LastMove.ContainsKey(none.His.Id), $"no route: the table, the record kept ({table.Why})");
    }

    // (Never cheated: K4 holds for her way out too.) The way-out arrival is an everyday arrival: none
    // when the region has had MostEverydayArrivals this Back period, none when one was drawn at her already; the record kept then.
    public static void HerWayOutKeepsTheEverydayLimits()
    {
        foreach (bool full in new[] { true, false })
        {
            Scene s = Find("CVBG Midway");
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            Rhythm rhythm = RhythmOf(sim);
            rhythm.OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = s.His.Ships[0].Id, Weight = 500, LaunchedAt = sim.State.Now });
            int[] targets = full ? new[] { -1, -2, -3 } : new[] { s.His.Id };
            foreach (int target in targets)
                ai.Arrivals.Add(new Arrival { Id = ++ai.ArrivalsMade, SideId = Red, Purpose = ArrivalPurpose.Everyday, Region = s.Region, Decided = sim.State.Now.AddHours(-1),
                                              Due = sim.State.Now.AddHours(1), TargetId = target, Sent = true });
            rhythm.Measure(Red, ai);
            RegionPace pace = RhythmTests.Pace(sim, s.Region);
            int before = ai.Arrivals.Count;
            Arrival boat = rhythm.WayOutArrival(Red, ai, pace, pace.Group(s.His.Id));
            string why = full ? "three everyday arrivals this Back period" : "one drawn at her already";
            Assert.True(boat == null && ai.Arrivals.Count == before && ai.Rhythm.Ambushes.Count == 0 && ai.Rhythm.LastMove.ContainsKey(s.His.Id),
                        $"{why}: no way-out arrival, the record kept ({boat?.TemplateId})");
        }
    }

    // (A way-out arrival must be a submarine or nothing.) In red's own waters, where any kind may
    // wait, the arrival drawn on her way-out answer is a submarine waiting ahead (her record struck off); every one of 40 seeded minutes.
    public static void HerWayOutIsASubmarineOrNothing()
    {
        Scene s = Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        Assert.True(sim.AI.Cast.OwnWaters(Red, s.Region), "(red's own waters: a surface group may wait there)");
        DateTime start = sim.State.Now;
        int tried = 0;
        for (int minute = 0; tried < 40 && minute < 4000; minute++)
        {
            sim.State.Now = start.AddMinutes(minute);
            if (!Rhythm.LeanRoll(sim.State, Red, s.Region, s.His.Id, 0, Rhythm.Of(sim.State).Counter))
                continue;
            SideAiState ai = Ai(sim);
            ai.Arrivals.Clear();
            ai.Rhythm.Ambushes.Clear();
            ai.Rhythm.LastMove.Clear();
            RhythmOf(sim).OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = s.His.Ships[0].Id, Weight = 500, LaunchedAt = sim.State.Now });
            Stand(sim, s.His);
            Arrival drawn = DrawAt(s);
            if (drawn == null)
                continue;
            tried++;
            GroupTemplateDefinition template = GroupTemplates.ById(sim.State, drawn.TemplateId);
            if (drawn.WaitAt != null)
                Assert.True(template?.kind == "submarine" && !ai.Rhythm.LastMove.ContainsKey(s.His.Id),
                            $"{sim.State.Now:HH:mm}: waiting on her way out, a submarine ({drawn.TemplateId}, {template?.kind})");
            else
                Assert.True(ai.Rhythm.LastMove.ContainsKey(s.His.Id), $"{sim.State.Now:HH:mm}: not waiting, her record kept ({drawn.TemplateId})");
        }
        Assert.True(tried >= 20, $"(draws made: {tried})");
    }

    // --- The save, who, the quiet ---------------------------------------------------------------------------------------------------------

    // (Pitfall "save probing") Saved while the red group waits across Midway's bow and loaded: the same wait, the same ambush; she turns in both
    // and both become the same chase.
    public static void AReloadReplaysTheAmbush()
    {
        var (s, red) = Bow();
        CampaignSim sim = s.Sim;
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        var a = (InterceptTask)Ai(sim).TaskOf(red.Id);
        var b = Ai(again).TaskOf(red.Id) as InterceptTask;
        Assert.True(b != null && b.WaitAt is GeoPoint w && a.WaitAt is GeoPoint v && w.Lat == v.Lat && w.Lon == v.Lon && a.WaitUntil == b.WaitUntil, "the same wait");
        Ambush x = Ai(sim).Rhythm.Ambushes.Single(), y = Ai(again).Rhythm.Ambushes.Single();
        Assert.True(x.Id == y.Id && x.Until == y.Until && x.GroupId == y.GroupId && x.HullIds.SequenceEqual(y.HullIds), "the same ambush");
        foreach (CampaignSim one in new[] { sim, again })
        {
            Assert.True(TurnAbout(one, s), "(she turns about)");
            PlanAt(one, one.State.Now.AddMinutes(30));
        }
        var ca = (InterceptTask)Ai(sim).TaskOf(red.Id);
        var cb = (InterceptTask)Ai(again).TaskOf(red.Id);
        Assert.True(ca.WaitAt == null && cb.WaitAt == null && ca.ChaseSince == cb.ChaseSince && Ai(sim).Rhythm.Ambushes.Single().Why == Ai(again).Rhythm.Ambushes.Single().Why,
                    "the same chase in both");
    }

    // (Common: "Each package has a test that its rules do nothing for the player's commanders, the tutorial's enemy and a side before its
    // takeover") Before red's takeover and with gameMaster false: on every roll of a day of plans, no red group waits ahead of Midway and no
    // ambush is kept. The player's commanders never wait.
    public static void NoAmbushForThePlayersSideOrBeforeTheTakeover()
    {
        // (Before the takeover: the cast's round held off, so that the side does not take over at these plans.)
        foreach (bool gameMaster in new[] { true, false })
        {
            var (s, red) = Bow(gameMaster ? null : NoGameMaster(), sim =>
            {
                if (gameMaster)
                {
                    Ai(sim).TakenOver = false;
                    Ai(sim).CastThrough = sim.State.Now.AddDays(10);
                }
            });
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            string who = gameMaster ? "before the takeover" : "gameMaster false";
            for (int i = 1; i <= 8; i++)
            {
                Stand(sim, s.His);
                PlanAt(sim, sim.State.Now.AddMinutes(30));
            }
            Assert.True(ai.Rhythm.Ambushes.Count == 0 && !ai.Tasks.OfType<InterceptTask>().Any(t => t.WaitAt != null), $"{who}: none");
        }
        Scene career = Find("CVBG Midway", mode: CampaignMode.Career);
        CommandTree tree = career.Sim.State.Command;
        SideAiState mine = tree.Memory ??= new SideAiState { SideId = Blue };
        career.Sim.AI.CommandNow();
        Assert.True(!mine.Tasks.OfType<InterceptTask>().Any(t => t.WaitAt != null) && mine.Rhythm.Ambushes.Count == 0, "his commanders: never");
    }

    // (The rescue is the one thing that may break Back's quiet) His region in Back's quiet: an arrival on its roll there (a
    // peak's, which the quiet lets by) waits nowhere; the quiet over, it may.
    public static void NoAmbushInTheQuiet()
    {
        Scene s = Find("DESRON 15");
        CampaignSim sim = s.Sim;
        Ai(sim).Rhythm.QuietUntil[s.Region] = sim.State.Now.AddHours(6);
        Arrival quiet = DrawOnRoll(s);
        Assert.True(quiet == null || quiet.WaitAt == null, "in the quiet: no ambush");
        sim.State.Now = sim.State.Now.AddHours(6.5);
        Ai(sim).Arrivals.Clear();
        Stand(sim, s.His);
        Assert.True(DrawOnRoll(s)?.WaitAt != null, "the quiet over: it may");
    }

    // (Never cheated; the common rule: a P4 record whose window runs out in the quiet is dropped.) The red
    // group waiting across Midway's bow: her region goes quiet (she has just won a fight there). At the next plan it gives up waiting, its ambush
    // ended "the quiet", and it is no chase heading for her (as a timed attack's arms in the quiet, C7).
    public static void AnAmbushGivesUpInTheQuiet()
    {
        var (s, red) = Bow();
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        var waiting = ai.TaskOf(red.Id) as InterceptTask;
        Assert.True(waiting?.WaitAt != null, "(it waits ahead of her)");
        DateTime next = sim.State.Now.AddMinutes(30);
        ai.Rhythm.QuietUntil[Rhythm.RegionKey(sim.State, s.His.Position)] = next.AddHours(Rhythm.Of(sim.State).BackHours);
        PlanAt(sim, next);
        Ambush ambush = ai.Rhythm.Ambushes.Single();
        Assert.True(ambush.TurnedAt == next && ambush.Why == "the quiet", $"its ambush ended in the quiet ({ambush.Why}, {ambush.TurnedAt:HH:mm})");
        Assert.True(!ai.Tasks.Contains(waiting) && !(ai.TaskOf(red.Id) is InterceptTask { TargetId: var t, ChaseSince: var since } && t == s.His.Id && since == next),
                    $"it gave up, no chase heading for her: {ai.TaskOf(red.Id)?.Describe(sim.State)}");
        // (Its job done, as an attack's arm's: seen to at the next plan, so it leaves her track then.)
        Assert.True(ai.Rhythm.JobDone.ContainsKey(red.Id), "its job done: seen to at the next plan");
        PlanAt(sim, next.AddMinutes(30));
        Assert.True(ai.TaskOf(red.Id) != null && !ai.Rhythm.JobDone.ContainsKey(red.Id), $"at the next plan it has a task off her track: {ai.TaskOf(red.Id)?.Describe(sim.State)}");
    }

    // An ambush forgotten (its 48 h after its end, its Back period over) leaves nothing in the save.
    // ((Rework P7, package C) Rewritten to the new rule: no warning key is ever written (NoAmbushIsEverReported), so the forgetting takes none;
    // an older save's "ambush/<side>/<id>" key ages out of his report book by IntelReports.WeighedDays, a younger one kept until then.)
    public static void AForgottenAmbushLeavesNoWarningKey()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState ai = Ai(sim);
        DateTime now = sim.State.Now;
        ai.Rhythm.Ambushes.Add(new Ambush { Id = 7, SetAt = now.AddHours(-80), Until = now.AddHours(-60), TurnedAt = now.AddHours(-60) });
        ai.Rhythm.Ambushes.Add(new Ambush { Id = 8, SetAt = now.AddHours(-2), Until = now.AddHours(4) });
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(ai.Rhythm.Ambushes.Select(a => a.Id).SequenceEqual(new[] { 8 }), "(the old ambush forgotten, the new kept)");
        SortedDictionary<string, DateTime> weighed = sim.State.IntelReports.Of(Blue).LandingsWeighed;
        Assert.True(!weighed.Keys.Any(k => k.StartsWith("ambush/")), "no key written for either");
        weighed[$"ambush/{Red}/5"] = now.AddDays(-IntelReports.WeighedDays - 1);
        weighed[$"ambush/{Red}/6"] = now.AddDays(-1);
        sim.GradedReports.Update();
        Assert.True(!weighed.ContainsKey($"ambush/{Red}/5") && weighed.ContainsKey($"ambush/{Red}/6"), "an older save's key ages out, a younger one waits its days");
    }

    // (Never cheated: a course plotted a minute ago is never waited on.) DESRON 15 on a dog-leg route (two
    // waypoints, then the end) that has stood: he sails past the first waypoint and his route still stands; then he re-plots a straight course
    // from there to the same end, cutting the second: a new route, nothing ahead read at the next plan.
    public static void ARePlotThatCutsHisWaypointsIsANewRoute()
    {
        Scene s = Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        Rhythm rhythm = RhythmOf(sim);
        TaskForce his = s.His;
        double course = GeoPoint.BearingDeg(s.Start, s.End);
        GeoPoint? Open(GeoPoint from, double bearing, double nm) =>
            new[] { nm, nm * 0.75, nm * 0.5 }.SelectMany(d => new[] { 0.0, 10, -10, 20, -20, 30, -30 }.Select(o => GeoPoint.Offset(from, bearing + o, d)))
                .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
        // (A dog-leg either side of his course: the second leg off the straight line to his end.)
        GeoPoint w1 = Open(s.Start, course + 40, 200) ?? Open(s.Start, course - 40, 200) ?? throw new InvalidOperationException("no first waypoint");
        double side = ((GeoPoint.BearingDeg(s.Start, w1) - course) % 360 + 540) % 360 - 180 >= 0 ? 1 : -1;
        GeoPoint w2 = Open(w1, course + side * 60, 250) ?? Open(w1, course - side * 50, 250) ?? throw new InvalidOperationException("no second waypoint");
        Assert.True(sim.Orders.SetCourse(his, w1, append: false, enterPort: false) == null && sim.Orders.SetCourse(his, w2, append: true, enterPort: false) == null
                    && sim.Orders.SetCourse(his, s.End, append: true, enterPort: false) == null && his.Route.Count(p => p.IsWaypoint) >= 2,
                    $"(his dog-leg route: {his.Route.Count(p => p.IsWaypoint)} waypoints)");
        Stand(sim, his);
        Assert.True(rhythm.Stood(ai, his), "(it has stood)");
        // He sails past the first waypoint (his route's points up to it behind him, the hours it took gone by).
        int first = his.Route.FindIndex(p => p.IsWaypoint);
        double sailed = Rhythm.LeftNm(his);
        his.Position = his.Route[first].Point;
        his.Route.RemoveRange(0, first + 1);
        sailed -= Rhythm.LeftNm(his);
        sim.State.Now = sim.State.Now.AddHours(sailed / Movement.MapKnots(his));
        rhythm.Measure(Red, ai);
        Assert.True(rhythm.Stood(ai, his) && rhythm.Ahead(ai, his).Count > 0, $"past a waypoint: his route still stands ({sailed:0} nm in {sailed / Movement.MapKnots(his):0.0} h)");
        // A straight course from here to the same end: the second waypoint cut.
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Assert.True(sim.Orders.SetCourse(his, s.End, append: false, enterPort: false) == null, "(the straight course)");
        rhythm.Measure(Red, ai);
        Assert.True(!rhythm.Stood(ai, his) && rhythm.Ahead(ai, his).Count == 0 && ai.Rhythm.RouteSeen[his.Id].Since == sim.State.Now,
                    "a re-plot cutting his waypoints: a new route, nothing ahead read");
    }

    // (Common: "Each reads as 'nothing' in an older format-6 save") Package B-a's saved state crosses a save; a save without it loads empty and
    // red plans on.
    public static void AnAmbushSaveFromBeforeLoadsAndPlaysOn()
    {
        var (s, red) = Bow();
        CampaignSim sim = s.Sim;
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        JObject json = JObject.Parse(saved);
        foreach (string field in new[] { "RouteSeen", "Ambushes", "AmbushesMade", "SubAheadAt", "HiddenSubAt", "WaitAt", "WaitUntil", "ChaseSince" })
            foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == field).ToList())
                p.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string refused);
        Assert.True(older != null && refused == null, $"(the older save loaded: {refused})");
        RhythmState o = older.AiSides[Red].Rhythm;
        Assert.True(o.RouteSeen.Count == 0 && o.Ambushes.Count == 0 && o.AmbushesMade == 0 && o.SubAheadAt.Count == 0 && o.HiddenSubAt.Count == 0, "a save from before: empty");
        Assert.True(older.AiSides[Red].Tasks.OfType<InterceptTask>().All(t => t.WaitAt == null && t.ChaseSince == default), "its chases plain chases");
        var again = new CampaignSim(older, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.AI.Memory(Red).NextPlan = older.Now.AddMinutes(30);
        older.Now = older.Now.AddMinutes(30);
        again.AI.Update();
        Assert.True(again.AI.Memory(Red).Rhythm.Through == older.Now && again.AI.Memory(Red).Rhythm.RouteSeen.ContainsKey(s.His.Id), "and red plans on, his route seen from now");
    }
}
