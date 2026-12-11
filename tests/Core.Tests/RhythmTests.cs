using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P3, the rhythm) The game master's
// rhythm (AI/Rhythm) on East Asia 1985 as the mod ships it (its sea regions, its templates, the game's 1985 units): the table, the band and its
// top, what counts (submarines 2.5 times, nothing in port, splitting changes no sum), the gate, Back, who leaves and home ports stocked (round
// 14: the reserve went), the landing defence at any distance, a raider holding its
// lane, the peaks (the three ways whichever first, the rest, the putting off, none in talks or before day 3, its 24 h), the arrivals (one a region
// each Back period, never above the top, no capital group but one a peak, an ASW group against a boat), the lean (its share, the weak arm),
// Career (a junior post), nothing between plans; and the three later rules (the loser home, the winner's next plan, the pair's bar; quiet
// boats; scouts). Five loop checks are pinned where they can be (a, b, c, d, e).
internal static class RhythmTests
{
    private const string Red = "red", Blue = "blue";

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    private static CampaignDefinition Def(string id)
    {
        lock (Definitions)
        {
            if (!Definitions.TryGetValue(id, out CampaignDefinition definition))
                Definitions[id] = definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            return definition;
        }
    }

    internal static NavGrid Nav(string id)
    {
        lock (Navs)
        {
            if (!Navs.TryGetValue(id, out NavGrid nav))
            {
                CampaignDefinition definition = Def(id);
                Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap);
                if (definition.straits != null && definition.straits.Count > 0)
                    heights = heights.Carve(definition.straits);
                Navs[id] = nav = new NavGrid(heights, definition.bounds);
            }
            return nav;
        }
    }

    // East Asia 1985 (blue played), calm weather, the intel cleared, red taken over now with its strength now; blue's whole fleet in port.
    // ((Rework P4) This file's world and helpers are CounterTests' too.)
    internal static CampaignSim EastAsia(Difficulty difficulty = Difficulty.Normal, CampaignMode mode = CampaignMode.TheatreCommander)
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(Def("east_asia_1985"), catalog, new StartOptions { PlayerSideId = Blue, Difficulty = difficulty, Mode = mode }),
                                  Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        // ((1.0.1 package 5, item 19) A world built far over the game master's cap: off here; the cap's own tests turn it on (GameMasterCapTests).)
        sim.State.NoShipCap = true;
        sim.State.NoFarSea = true;
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        red.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        AllHome(sim);
        return sim;
    }

    internal static void AllHome(CampaignSim sim)
    {
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
        {
            BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Blue)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), t.Position)).First();
            t.PortId = port.id;
            t.Position = sim.State.Position(port);
            t.Route.Clear();
        }
        sim.State.Flights.RemoveAll(f => f.SideId == Blue);
    }

    internal static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    internal static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = Group(sim, name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    internal static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    internal static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    // ((P7 fix) A warned peak is aimed 12 h ahead, an unwarned one at its due time: the roll decides the aim when it is planned.)
    // The game's seed set so that red's next peak rolls `warned` (Rhythm.Peaks's own draw: "{seed}:red:peak:{n}:warned").
    internal static void RollPeakWarned(CampaignSim sim, bool warned)
    {
        double share = Rhythm.Of(sim.State).Warned;
        for (int seed = 1; seed < 1000; seed++)
        {
            sim.State.GroupSeed = seed;
            if (new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(sim.State)}:{Red}:peak:{Ai(sim).Rhythm.Peaks}:warned")).NextDouble() < share == warned)
                return;
        }
        throw new InvalidOperationException("no seed rolls it");
    }

    // A red plan round's rhythm now (CampaignAI.Update's seat), the clock moved by hand.
    private static void Round(CampaignSim sim) => RhythmOf(sim).Run(Red, Ai(sim));

    private static void Later(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        Round(sim);
    }

    // A sea region of red's own waters whose middle (its label point) lies more than `clearNm` from every base, its middle.
    internal static (string Region, GeoPoint At) RedWaters(CampaignSim sim, double clearNm = 150, double depotNm = 0)
    {
        SectorMap map = sim.State.Sectors;
        foreach (string region in map.SectorIds)
        {
            GeoPoint at = map.Labels[map.Index(region)];
            if (sim.AI.Cast.OwnWaters(Red, region) && sim.State.Definition.bases.All(b => GeoPoint.DistanceNm(sim.State.Position(b), at) > clearNm)
                && sim.State.Definition.bases.All(b => !(sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == Red) || GeoPoint.DistanceNm(sim.State.Position(b), at) > depotNm)
                && (depotNm <= 0 || sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM)))
                return (region, at);
        }
        throw new InvalidOperationException("no such region");
    }

    // (Nothing of red's in reach: every group of its busy elsewhere, on its way to its port, so what it has can't bring a region to its share.)
    internal static void Busy(CampaignSim sim)
    {
        SideAiState ai = Ai(sim);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null))
        {
            ai.Tasks.RemoveAll(x => x.MoverId == t.Id);
            ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = t.Id, Since = sim.State.Now });
        }
    }

    internal static RegionPace Pace(CampaignSim sim, string region) => Ai(sim).Rhythm.Pace.TryGetValue(region, out RegionPace p) ? p : null;

    internal static double Strength(CampaignSim sim, TaskForce t) => Commander.StrengthOf(sim.Catalog, t);

    // --- The table ----------------------------------------------------------------------------------------------------------------

    // (The table, as listed) One constant, read from the difficulty.
    public static void TheTableIsAsSet()
    {
        void Is(Difficulty d, double low, double high, double peak, double every, double warned, double back, double counter)
        {
            Rhythm.Pace p = Rhythm.Of(d);
            Assert.True(p.Low == low && p.High == high && p.PeakFactor == peak && p.PeakEveryDays == every && p.Warned == warned && p.BackHours == back
                        && Math.Abs(p.Counter - counter) < 1e-9, $"{d}: {p.Low}-{p.High}, {p.PeakFactor}x every {p.PeakEveryDays} d, warned {p.Warned}, back {p.BackHours} h, counter {p.Counter}");
        }
        Is(Difficulty.Easy, 0.5, 0.7, 1.5, 9, 0.9, 36, 1.0 / 4);
        Is(Difficulty.Normal, 0.6, 0.9, 2, 7, 0.75, 24, 1.0 / 3);
        Is(Difficulty.Hard, 0.8, 1.1, 2.5, 5, 0.5, 12, 1.0 / 2);
        CampaignSim sim = EastAsia(Difficulty.Hard);
        Assert.True(Rhythm.Of(sim.State).BackHours == 12, "read from the campaign's difficulty");
    }

    // --- The measure ------------------------------------------------------------------------------------------------------------

    // (Per sea region, each plan) Midway at sea in a region of red's own waters: ours is her strength, the top 0.9 of it, the day's share
    // in the band (the same all day); a submarine of his counts 2.5 times; in port nothing (loop b's measure); split in two at the same place, the
    // same sum (loop c).
    public static void TheBandItsTopAndWhatCounts()
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        Rhythm rhythm = RhythmOf(sim);
        rhythm.Measure(Red, Ai(sim));
        RegionPace p = Pace(sim, region);
        double her = Strength(sim, midway);
        Assert.True(p != null && Math.Abs(p.Ours - her) < 1e-6 && Math.Abs(p.Top - 0.9 * her) < 1e-6, $"ours {p?.Ours} = Midway {her}, top {p?.Top}");
        Assert.True(p.Share >= 0.6 * her - 1e-6 && p.Share <= 0.9 * her + 1e-6, $"the day's share in the band: {p.Share / her:0.00}");
        double share = p.Share;
        sim.State.Now = sim.State.Now.Date.AddHours(sim.State.Now.Hour < 20 ? 20 : sim.State.Now.Hour);
        rhythm.Measure(Red, Ai(sim));
        Assert.True(Math.Abs(Pace(sim, region).Share - share) < 1e-6, "the same share all day");

        TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", GeoPoint.Offset(at, 90, 30));
        rhythm.Measure(Red, Ai(sim));
        p = Pace(sim, region);
        Assert.True(Math.Abs(p.Ours - her - 2.5 * Strength(sim, boat)) < 1e-6 && Math.Abs(p.Submarines - 2.5 * Strength(sim, boat)) < 1e-6,
                    $"a submarine counts 2.5 times its rating ({p.Ours}, the boat {Strength(sim, boat)})");

        // (Loop c) Split in two where she is: the same sum.
        double before = p.Ours;
        var half = new TaskForce { Id = sim.State.NextId(), Name = "Half", SideId = Blue, Position = midway.Position, Nation = midway.Nation };
        foreach (Hull h in midway.Ships.Skip(midway.Ships.Count / 2).ToList())
        {
            midway.Ships.Remove(h);
            half.Ships.Add(h);
        }
        sim.State.TaskForces.Add(half);
        rhythm.Measure(Red, Ai(sim));
        Assert.True(Math.Abs(Pace(sim, region).Ours - before) < 1e-6, $"splitting changes no sum ({Pace(sim, region).Ours} for {before})");

        // (Loop b's measure) In port, nothing.
        AllHome(sim);
        rhythm.Measure(Red, Ai(sim));
        Assert.True(Ai(sim).Rhythm.Pace.Values.All(x => x.Ours == 0), "his fleet in port: no region has any of his strength");
    }

    // --- The gate -------------------------------------------------------------------------------------------------------------------

    // (Everyday: the commander may not send more than the band's top times ours into a region) The gate: under the top yes, past it
    // no; a whole ASW group may go a little over while the region is under it; the commander's plan keeps a region under its top,
    // and still meets a group of his within 100 nm of its bases whatever its strength.
    public static void TheGateHoldsTheTop()
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RedWaters(sim);
        AtSea(sim, "DESRON 15", at);
        SideAiState ai = Ai(sim);
        RhythmOf(sim).Measure(Red, ai);
        RegionPace p = Pace(sim, region);
        double room = p.Top - p.Committed;
        Assert.True(room > 5, $"(room under its top: {p.Top} - {p.Committed})");
        Assert.True(!Rhythm.Allows(sim.State, ai, region, room + 1, 900001, asw: false, commit: true), "a group past the top: refused");
        Assert.True(Rhythm.Allows(sim.State, ai, region, room - 2, 900002, asw: false, commit: true), "under it: sent");
        Assert.True(!Rhythm.Allows(sim.State, ai, region, 3, 900003, asw: false, commit: true), "then a third: past it, refused");
        Assert.True(Rhythm.Allows(sim.State, ai, region, 3, 900002, asw: false, commit: true), "the same group again: counted once");
        Assert.True(Rhythm.Allows(sim.State, ai, region, 30, 900004, asw: true, commit: false), "a whole ASW group at a boat: a little over, while under the top");

        // The commander's plan: the region kept under its top; a group of his 80 nm off Vladivostok met all the same.
        CampaignSim plan = EastAsia();
        var (r2, at2) = RedWaters(plan);
        AtSea(plan, "DESRON 15", at2);
        GeoPoint vladivostok = plan.State.Position(plan.State.Base("vladivostok"));
        TaskForce near = AtSea(plan, "Escort Flotilla 1", Open(plan, vladivostok, 80));
        Ai(plan).NextPlan = plan.State.Now;
        plan.AI.Update();
        RegionPace after = Pace(plan, r2);
        Assert.True(after == null || after.Committed <= after.Top + 1e-6, $"its region under its top after the plan ({after?.Committed} of {after?.Top})");
        Assert.True(Ai(plan).Tasks.OfType<InterceptTask>().Any(t => t.TargetId == near.Id),
                    "within 100 nm of its base: met whatever the top (" + string.Join("; ", Ai(plan).Tasks.Select(t => t.Describe(plan.State))) + ")");
    }

    // A point at sea `nm` from `from`, the first bearing that is open water.
    internal static GeoPoint Open(CampaignSim sim, GeoPoint from, double nm)
    {
        for (int bearing = 0; bearing < 360; bearing += 15)
        {
            GeoPoint p = GeoPoint.Offset(from, bearing, nm);
            if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM))
                return p;
        }
        throw new InvalidOperationException("no open water");
    }

    // --- Back -------------------------------------------------------------------------------------------------------------------------

    // (Back) A battle red lost in a region: nothing new sent against him there and nothing arriving for it for the Back hours (24 on
    // Normal, 12 on Hard), the peak's region excepted; over then.
    public static void BackKeepsARegionQuiet()
    {
        foreach (Difficulty d in new[] { Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim sim = EastAsia(d);
            var (region, at) = RedWaters(sim);
            AtSea(sim, "DESRON 15", at);
            SideAiState ai = Ai(sim);
            Rhythm.AfterBattle(sim.State, sim.Catalog, Red, at, null, null, enemyLost: true);
            Round(sim);
            Assert.True(Rhythm.Quiet(sim.State, ai, region) && !Rhythm.Allows(sim.State, ai, region, 1, 900001, false, false), $"{d}: quiet after its loss there");
            Assert.True(!ai.Arrivals.Any(a => a.Region == region), $"{d}: nothing arrives for it");
            double back = Rhythm.Of(d).BackHours;
            sim.State.Now = sim.State.Now.AddHours(back - 0.5);
            Assert.True(Rhythm.Quiet(sim.State, ai, region), $"{d}: still quiet at {back - 0.5} h");
            ai.Rhythm.Peak = new Peak { Due = sim.State.Now, Region = region, Factor = 2 };
            Round(sim);
            Assert.True(Rhythm.Allows(sim.State, ai, region, 1, 900002, false, false), $"{d}: a peak there passes the quiet");
            ai.Rhythm.Peak = null;
            sim.State.Now = sim.State.Now.AddHours(1);
            Assert.True(!Rhythm.Quiet(sim.State, ai, region) && Rhythm.Allows(sim.State, ai, region, 1, 900003, false, false), $"{d}: over after {back} h");
        }
    }

    // --- Everyday arrivals ---------------------------------------------------------------------------------------------------------

    // (Everyday; loop a) A massed fleet of his in a region with nothing of red's in reach: ((K4: up to 3 arrivals)
    // up to three arrivals a Back period for it, each at a different group of his (three here), each under the region's top, never a capital
    // group; over three days, nine at most. (It was one a Back period.) ((1.0.1, game master takeover: fewer arrivals per
    // area) Two a Back period now (Rhythm.MostEverydayArrivals): six at most.)
    // ((1.0.4, the statistics study's tuning) One a region in 24 hours now, on every
    // difficulty (Rhythm.EverydayClockHours): three in three days, each a day after the one before.)
    public static void AMassedFleetGetsOneArrivalADay()
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RedWaters(sim);
        foreach (string name in new[] { "CVBG Midway", "DESRON 15", "Pearl Harbor Surface Action Group" })
            AtSea(sim, name, GeoPoint.Offset(at, 0, 10));
        SideAiState ai = Ai(sim);
        Busy(sim);
        var decided = new List<(DateTime At, int Target)>();
        int seen = 0;
        for (int round = 0; round < 3 * 48; round++)
        {
            Later(sim, 0.5);
            RegionPace p = Pace(sim, region);
            List<Arrival> mine = ai.Arrivals.Where(a => a.Region == region && a.Purpose == ArrivalPurpose.Everyday).ToList();
            foreach (Arrival a in mine.Skip(seen))
            {
                decided.Add((a.Decided, a.TargetId));
                Assert.True(sim.AI.Cast.StrengthOf(a.Classes) <= p.Top + 1e-6, $"never above the region's top ({sim.AI.Cast.StrengthOf(a.Classes)} of {p.Top})");
                Assert.True(!RhythmOf(sim).CapitalTemplate(GroupTemplates.ById(sim.State, a.TemplateId)), $"never a capital group ({a.TemplateId})");
            }
            seen = mine.Count;
            // (Placed ones are not tasked here: dropped, so the next Back period finds the region short again.)
            foreach (Arrival a in mine.Where(a => a.GroupId != 0))
                sim.State.TaskForces.RemoveAll(t => t.Id == a.GroupId);
        }
        double back = Rhythm.Of(Difficulty.Normal).BackHours;
        string All() => string.Join(", ", decided.Select(d => $"{d.At:dd HH:mm} at {d.Target}"));
        Assert.True(decided.Count >= 2 && decided.Count <= 3 * Rhythm.MostEverydayArrivals, $"up to {Rhythm.MostEverydayArrivals} a Back period: {decided.Count} in three days ({All()})");
        Assert.True(Rhythm.MostEverydayArrivals == 1 && decided.Zip(decided.Skip(1), (a, b) => (b.At - a.At).TotalHours).All(h => h >= Rhythm.EverydayClockHours - 1e-6),
                    $"one a region in {Rhythm.EverydayClockHours} hours, though three of his are short ({All()})");
        // (The one exception: the carrier's second arrival, at Midway in the same plan as her first.)
        int midway = sim.State.TaskForces.First(t => t.Name == "CVBG Midway").Id;
        foreach (var d in decided)
        {
            var window = decided.Where(x => x.At <= d.At && (d.At - x.At).TotalHours < back - 1e-6).ToList();
            Assert.True(window.Count <= Rhythm.MostEverydayArrivals
                        && window.GroupBy(x => x.Target).All(g => g.Count() == 1 || g.Key == midway && g.Count() == 2 && g.Select(x => x.At).Distinct().Count() == 1),
                        $"within a Back period {Rhythm.MostEverydayArrivals} at most, each at a different group of his but the carrier's second ({All()})");
        }
    }

    // ((Send what it counts) Midway in red's own waters with red's fleet idle in port within 800 nm: at red's plan its
    // free groups are sent at her, nearest first, through the gate, up to the day's share and never past the top, and nothing arrives for the
    // region that plan; still short at the next plan, an arrival fills what is left (a region with nothing of red's free: Busy).
    public static void WhatItHasInReachIsSentBeforeAnythingArrives()
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        SideAiState ai = Ai(sim);
        Assert.True(sim.State.TaskForces.Any(t => t.SideId == Red && !t.AtSea && t.Convoy == null && ai.TaskOf(t.Id) == null
                                                  && GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(t.PortId)), at) <= Commander.InterceptReachNm),
                    "(red's fleet idle in port within 800 nm)");
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        List<InterceptTask> sent = ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == midway.Id && !t.Homeward).ToList();
        RegionPace p = Pace(sim, region);
        Assert.True(sent.Count > 0, "its free groups sent at Midway: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
        double committed = sent.Sum(t => Strength(sim, (TaskForce)sim.State.Mover(t.MoverId)));
        Assert.True(committed <= p.Top + 1e-6, $"never past the top ({committed} of {p.Top})");
        Assert.True(!ai.Arrivals.Any(a => a.Region == region && a.Purpose == ArrivalPurpose.Everyday), "nothing arrives at the plan that sends them");

        // Nothing of red's free: short at one plan, an arrival at the next.
        CampaignSim busy = EastAsia();
        var (r2, at2) = RedWaters(busy);
        AtSea(busy, "CVBG Midway", at2);
        Busy(busy);
        SideAiState red = Ai(busy);
        Later(busy, 0.5);
        Assert.True(!red.Arrivals.Any(a => a.Region == r2), "short at its first plan: the commander's turn first");
        Later(busy, 0.5);
        // (Or, on her counter roll, her answer and a second arrival at her in the same plan. ((1.0.1: so a carrier can get something
        // other than a submarine engagement) Her answer in red's waters a surface action group now, as any surface
        // group's.)
        List<Arrival> drawn = red.Arrivals.Where(a => a.Region == r2 && a.Purpose == ArrivalPurpose.Everyday).ToList();
        Assert.True(drawn.Count == 1 || drawn.Count == 2 && drawn.Select(a => a.Decided).Distinct().Count() == 1 && GroupTemplates.ById(busy.State, drawn[0].TemplateId)?.kind == "surfaceAction",
                    $"still short at the next: one arrival (or the carrier's two) ({string.Join(", ", drawn.Select(a => a.TemplateId))})");
    }

    // (Check.md loop b) His fleet in port: no everyday arrival anywhere in a day.
    public static void AFleetInPortDrawsNothing()
    {
        CampaignSim sim = EastAsia();
        for (int round = 0; round < 48; round++)
            Later(sim, 0.5);
        Assert.True(!Ai(sim).Arrivals.Any(a => a.Purpose == ArrivalPurpose.Everyday || a.Purpose == ArrivalPurpose.Peak), "nothing drawn: " +
                    string.Join(", ", Ai(sim).Arrivals.Select(a => $"{a.Purpose} {a.Region}")));
    }

    // Against a region of his submarines: a whole ASW group or a hunter submarine group, never patrol or coastal craft; and in the
    // everyday draws never a capital group, each under its room.
    public static void ALoneSubmarineDrawsAWholeAswGroupAndNoCapitalComesEveryday()
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RedWaters(sim);
        TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", at);
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        rhythm.Measure(Red, ai);
        RegionPace p = Pace(sim, region);
        Assert.True(p.Submarines > 0.5 * p.Ours, "(a region of submarines)");
        for (int i = 0; i < 20; i++)
        {
            sim.State.Now = sim.State.Now.AddMinutes(7);
            Arrival a = rhythm.Draw(Red, ai, p, ArrivalPurpose.Everyday, p.Top - p.Committed, capital: false);
            GroupTemplateDefinition t = GroupTemplates.ById(sim.State, a.TemplateId);
            Assert.True(Rhythm.AnswersSubmarine(t) && !t.coastal && t.kind != "patrol", $"{t.id} ({t.kind}): a whole ASW group or a hunter");
            Assert.True(a.TargetId == boat.Id, "drawn against the boat");
        }
        AllHome(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        rhythm.Measure(Red, ai);
        p = Pace(sim, region);
        for (int i = 0; i < 40; i++)
        {
            sim.State.Now = sim.State.Now.AddMinutes(7);
            Arrival a = rhythm.Draw(Red, ai, p, ArrivalPurpose.Everyday, 40, capital: false);
            if (a == null)
                continue;
            Assert.True(!rhythm.CapitalTemplate(GroupTemplates.ById(sim.State, a.TemplateId)) && sim.AI.Cast.StrengthOf(a.Classes) <= 40,
                        $"everyday: {a.TemplateId}, {sim.AI.Cast.StrengthOf(a.Classes)} under 40, no capital group");
            Assert.True(a.TargetId == midway.Id, "against Midway");
        }
    }

    // --- Who leaves, home ports stocked ----------------------------------------------------------------------------------------------

    // Red's untasked warship groups in port at a naval base of its holding `least` of them or more and ((K1c) more than the base keeps,
    // Rhythm.Keeps: so none of them is one it keeps, its home stock; `least` 1: any), the base's id first, the groups the share could send
    // (Commander.ShareSends) first; landing ships and "hold" patrols left out.
    private static (string Port, List<TaskForce> Groups) Crowded(CampaignSim sim, int least)
    {
        SideAiState ai = Ai(sim);
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red).OrderBy(b => b.id, StringComparer.Ordinal))
        {
            List<TaskForce> idle = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && !t.AtSea && t.PortId == b.id && ai.TaskOf(t.Id) == null
                                                                  && t.Ships.All(h => sim.Invasions.LiftOf(h) == 0)
                                                                  && sim.State.Definition.patrols.All(p => !(p.hold && p.force == t.Name)))
                .OrderBy(t => Commander.ShareSends(sim.State, sim.Catalog, ai, t) ? 0 : 1).ThenBy(t => t.Id).ToList();
            if (idle.Count >= least && (least <= 1 || idle.Count > Rhythm.Keeps(sim.State, b)))
                return (b.id, idle);
        }
        throw new InvalidOperationException("no such port");
    }

    // ((K1b: his ports with warships in them count like his groups at sea) None of his groups in port (they would give red's groups
    // within reach of their ports a use): his groups at sea, if any, stay.
    private static void NoneOfHisInPort(CampaignSim sim) =>
        sim.State.TaskForces.RemoveAll(t => t.SideId == Blue && t.Convoy == null && !t.AtSea);

    // A Krivak pair of red's (a group the share sends: Commander.ShareSends), or `count` other ships of `unit`, in port at `portId`.
    private static TaskForce RedGroup(CampaignSim sim, string name, string portId, string unit = "wp_skr_krivak2", int count = 2)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = Red, Nation = "Soviet", PortId = portId, Position = sim.State.Position(sim.State.Base(portId)) };
        for (int i = 0; i < count; i++)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {i + 1}", Fuel = 1 };
            foreach (var a in sim.Catalog.Ship(hull.UnitIni).Ammo)
                hull.Ammo[a.Key] = a.Value;
            group.Ships.Add(hull);
        }
        group.SpeedKnots = Logistics.SpeedOf(group, sim.Catalog);
        sim.State.TaskForces.Add(group);
        return group;
    }

    // (Who leaves: completely dynamic) An untasked group in port, nothing of his at sea: no use from the round it is first found; a
    // whole Back period later it leaves (the cast's own first), quietly. With a group of his at sea within reach it stays; a base's only group
    // (its home stock) stays; none leaves from a region an arrival was decided for that day.
    public static void WhoLeavesIsCompletelyDynamic()
    {
        foreach (string how in new[] { "no use", "his group in reach", "the only group", "an arrival today", "arrived lately", "a landing waits in its port", "called in as escort" })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            double back = Rhythm.Of(sim.State).BackHours;
            var (portId, groups) = Crowded(sim, 3);
            TaskForce idle = groups[0];
            GeoPoint port = sim.State.Position(sim.State.Base(portId));
            string region = Rhythm.RegionKey(sim.State, port);
            foreach (Hull h in idle.Ships)
                h.CastAdded = true;
            if (how == "his group in reach")
            {
                Assert.True(Commander.ShareSends(sim.State, sim.Catalog, ai, idle), $"({idle.Name}: a group the share sends)");
                AtSea(sim, "DESRON 15", Open(sim, port, 400));
            }
            // ((K1b) His fleet out of the ports (a port of his within reach would be a use too: HisFleetInPortKeepsWhatCanReachIt).)
            NoneOfHisInPort(sim);
            if (how == "the only group")
                foreach (TaskForce other in groups.Skip(1))
                    sim.State.TaskForces.Remove(other);
            if (how == "arrived lately")
                ai.Arrivals.Add(new Arrival { Id = sim.State.NextId(), SideId = Red, Region = region == "" ? null : region, Purpose = ArrivalPurpose.Everyday, Sent = true,
                                              GroupId = idle.Id, PlacedAt = sim.State.Now, Decided = sim.State.Now, Due = sim.State.Now });
            // ((A part in an operation of its own side, a landing and its escorts, is a use) A landing waiting
            // in its port for its escort (SideAiState.EscortWait): the warships kept there, and one called in to it from another port, have a use.)
            if (how == "a landing waits in its port")
                ai.EscortWait[portId] = sim.State.Now;
            if (how == "called in as escort")
            {
                string other = sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && b.id != portId && sim.State.OwnerOf(b.id) == Red).id;
                ai.EscortWait[other] = sim.State.Now;
                ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = idle.Id, PortId = other, Since = sim.State.Now });
            }
            Later(sim, 0.5);
            DateTime first = sim.State.Now;
            Assert.True(ai.Rhythm.NoUseSince.ContainsKey(idle.Id) == (how is "no use" or "an arrival today"), $"{how}: no use since {first:HH:mm}");
            sim.State.Now = first.AddHours(back - 0.5);
            Round(sim);
            Assert.True(sim.State.TaskForces.Contains(idle), $"{how}: still there within the Back period");
            if (how == "an arrival today")
                ai.Arrivals.Add(new Arrival { Id = sim.State.NextId(), SideId = Red, Region = region == "" ? null : region, Purpose = ArrivalPurpose.Everyday,
                                              Decided = sim.State.Now.AddHours(0.5), Due = sim.State.Now.AddHours(1) });
            Later(sim, 0.5);
            bool gone = !sim.State.TaskForces.Contains(idle);
            Assert.True(gone == (how == "no use"), $"{how}: {(gone ? "left" : "kept")} a Back period on ({sim.AI.Cast.RemoveRefusal(idle)})");
            if (gone)
                Assert.True(ai.Rhythm.RemovedFor.TryGetValue(region, out DateTime when) && when == sim.State.Now && !ai.Rhythm.NoUseSince.ContainsKey(idle.Id), "(its day kept)");
        }
    }

    // (A beaten group leaves once home, without the Back period's wait. If he keeps watching the port it stays there three days,
    // given no task, and is then a group like any other. Its commander goes to the reserve when it leaves and rests three days) A big red group
    // beaten: on its way home it stays; home, it leaves at the next plan and its commander is ashore from then. Home with his group off the port:
    // it stays, the commander gives it nothing for three days, then it is a group like any other.
    public static void ABeatenGroupLeavesOnceHome()
    {
        foreach (bool watched in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            var (portId, groups) = Crowded(sim, 2);
            TaskForce group = groups.OrderByDescending(t => t.Ships.Count).ThenBy(t => t.Id).First();
            GeoPoint port = sim.State.Position(sim.State.Base(portId));
            EnemyCommanders.Sync(sim.State, sim.Catalog);
            CommanderPerson him = EnemyCommanders.OfGroup(sim.State, group.Id);
            sim.Orders.Sortie(group);
            group.Position = Open(sim, port, 150);
            group.LeavingPortUntil = default;
            ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = group.Id, PortId = portId, Since = sim.State.Now });
            ai.Rhythm.BeatenAt[group.Id] = sim.State.Now;
            Later(sim, 0.5);
            Assert.True(sim.State.TaskForces.Contains(group), "beaten, on its way home: stays");
            ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
            group.PortId = portId;
            group.Position = port;
            group.Route.Clear();
            group.InPortSince = sim.State.Now;
            TaskForce watcher = watched ? AtSea(sim, "DESRON 15", Open(sim, port, 120)) : null;
            Later(sim, 0.5);
            if (!watched)
            {
                Assert.True(!sim.State.TaskForces.Contains(group), $"home: it leaves at once ({sim.AI.Cast.RemoveRefusal(group)})");
                EnemyCommanders.Sync(sim.State, sim.Catalog);
                Assert.True(him == null || him.Status == CommanderStatus.Reserve && him.AshoreSince == sim.State.Now, $"its commander to the reserve, ashore now ({him?.Status})");
                continue;
            }
            Assert.True(sim.State.TaskForces.Contains(group) && Rhythm.Resting(sim.State, ai, group), "his group off the port: it stays, resting");
            DateTime home = sim.State.Now;
            Assert.True(Rhythm.RestDays == EnemyCommanders.RestDays, "(the same three days as the commander's rest)");
            // (Nor made over with the others in its port by the doctrine (Organise, every
            // 6 h): merged, its ships would sail under another group's id, the mark gone. A lone escort beaten home too, which the doctrine
            // would gather into a group there (AiTests.AiGathersLoneShipsInPort), stays alone.)
            List<int> ships = group.Ships.Select(s => s.Id).ToList();
            Hull like = groups.SelectMany(t => t.Ships).First(h => Commander.RoleOf(sim.State, sim.Catalog, h.UnitIni) == Commander.ShipRole.Escort);
            var lone = new TaskForce { Id = sim.State.NextId(), Name = "Lone escort", SideId = Red, Nation = groups.First(t => t.Ships.Contains(like)).Nation, PortId = portId, Position = port, InPortSince = sim.State.Now };
            lone.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = like.UnitIni, Name = "Lone " + like.Name });
            sim.State.TaskForces.Add(lone);
            ai.Rhythm.BeatenAt[lone.Id] = sim.State.Now;
            Assert.True(Rhythm.Resting(sim.State, ai, lone), "(the lone escort beaten home, resting)");
            for (double days = 1; days < Rhythm.RestDays; days++)
            {
                sim.State.Now = home.AddDays(days);
                ai.NextPlan = sim.State.Now;
                sim.AI.Update();
                Assert.True(sim.State.TaskForces.Contains(group) && group.Ships.Select(s => s.Id).SequenceEqual(ships), $"day {days}: kept as it came home, not reorganised");
                Assert.True(sim.State.TaskForces.Contains(lone) && lone.Ships.Count == 1 && !lone.AtSea, $"day {days}: the lone escort resting alone, not gathered (at sea {lone.AtSea})");
                Assert.True(ai.TaskOf(group.Id) == null && !group.AtSea, $"day {days}: given no task ({ai.TaskOf(group.Id)?.Describe(sim.State)})");
            }
            sim.State.Now = home.AddDays(Rhythm.RestDays).AddHours(0.5);
            Round(sim);
            Assert.True(!ai.Rhythm.BeatenAt.ContainsKey(group.Id) && !Rhythm.Resting(sim.State, ai, group) && sim.State.TaskForces.Contains(group),
                        "three days on: a group like any other");
        }
    }

    // (Home ports stocked) A naval base of red's emptied: the Back hours after, one small group (a patrol or coastal template, never
    // capital) arrives for it in that port, apart from the share (not committed); a starved base gets none.
    // ((1.0.1 package 5) Emptied also of its groups at sea that sailed from it: those count for the refill.)
    public static void HomePortsAreStocked()
    {
        foreach (bool starved in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            double back = Rhythm.Of(sim.State).BackHours;
            var (portId, _) = Crowded(sim, 1);
            GeoPoint port = sim.State.Position(sim.State.Base(portId));
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null && (t.PortId == portId || t.AtSea && (GeoPoint.DistanceNm(t.Position, port) <= Rhythm.HomeStockNm || t.SailedFrom == portId)));
            if (starved)
                sim.State.LanesRed = id => id == portId;
            Later(sim, 0.5);
            DateTime empty = sim.State.Now;
            Assert.True(ai.Rhythm.EmptySince.ContainsKey(portId) != starved, "empty since now (a starved base: not counted)");
            sim.State.Now = empty.AddHours(back - 0.5);
            Round(sim);
            Assert.True(!ai.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Home && a.PortId == portId), "not within the Back hours");
            Later(sim, 0.5);
            List<Arrival> home = ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Home && a.PortId == portId).ToList();
            if (starved)
            {
                Assert.True(home.Count == 0, "a starved base: nothing");
                continue;
            }
            Assert.True(home.Count == 1 && home[0].PortId == portId && home[0].InPort, $"one group for it, in that port ({home.Count}, {home.FirstOrDefault()?.PortId})");
            GroupTemplateDefinition template = GroupTemplates.ById(sim.State, home[0].TemplateId);
            Assert.True(!RhythmOf(sim).CapitalTemplate(template) && (template.coastal || template.kind == "patrol"), $"a small group ({template.id})");
            Later(sim, 0.5);
            Assert.True(ai.Arrivals.Count(a => a.Purpose == ArrivalPurpose.Home && a.PortId == portId) == 1, "one, not one a round");
            TaskForce placed = sim.AI.Cast.Place(home[0]);
            Assert.True(placed != null && placed.PortId == portId, $"placed in that port ({placed?.PortId})");
            RhythmOf(sim).Measure(Red, ai);
            Assert.True(ai.Rhythm.Pace.Values.All(p => p.Committed == 0), "not committed");
        }
    }

    // (A group left the base's region at 23:30: the emptied base
    // gets no home stock at 00:30 (past midnight, within a rolling Cast.LeftPortHours of the removal), and gets it once they are over.
    // ((1.0.1 package 5) Emptied also of its groups at sea that sailed from it: those count for the refill.)
    public static void TheHomeStockWaitsARollingDayAfterARemoval()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        double back = Rhythm.Of(sim.State).BackHours;
        var (portId, _) = Crowded(sim, 1);
        GeoPoint port = sim.State.Position(sim.State.Base(portId));
        string region = Rhythm.RegionKey(sim.State, port);
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null && (t.PortId == portId || t.AtSea && (GeoPoint.DistanceNm(t.Position, port) <= Rhythm.HomeStockNm || t.SailedFrom == portId)));
        Later(sim, 0.5);
        Assert.True(ai.Rhythm.EmptySince.ContainsKey(portId), "(empty since now)");
        DateTime check = sim.State.Now.AddHours(back).Date.AddDays(1).AddMinutes(30);
        DateTime removed = check.AddHours(-1);
        sim.State.Now = check;
        ai.Rhythm.RemovedFor[region] = removed;
        Round(sim);
        bool Home() => ai.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Home && a.PortId == portId);
        Assert.True(!Home(), "past midnight, within a day of the removal: none yet");
        sim.State.Now = removed.AddHours(Cast.LeftPortHours + 0.5);
        if (ai.Rhythm.RemovedFor.TryGetValue(region, out DateTime last) && last != removed)
            Assert.True(false, $"(another group left the region meanwhile at {last:dd HH:mm})");
        Round(sim);
        Assert.True(Home(), "a day after the removal: its home stock decided");
    }

    // ((Sorties and home stock must not churn each other) A naval base of red's whose only warship group is a surface group fit
    // to sail, red's fewer than four groups out: the commander's sorties never take it out (its base would read empty and draw a home stock).
    // ((K1c) A main naval base keeps three: Cam Ranh's three pairs are all kept and none sails on a sortie; Qingdao's four are more than
    // it keeps (one), so the commander's boxes take them as before (the rule holds only what a base keeps), one of them a sortie (the
    // positive control).)
    public static void TheOnlyHomeStockIsNotSentOnASortie()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        // (Red's fleet replaced by Krivak pairs: one alone in Petropavlovsk, three in Cam Ranh, two in Qingdao; nothing else of red's to send.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null);
        TaskForce alone = RedGroup(sim, "Alone", "petropavlovsk");
        List<TaskForce> camRanh = new[] { "First", "Second", "Third" }.Select(n => RedGroup(sim, n, "cam_ranh")).ToList();
        List<TaskForce> qingdao = new[] { "North", "South", "East", "West" }.Select(n => RedGroup(sim, n, "qingdao")).ToList();
        Assert.True(Rhythm.MainBase(sim.State, sim.State.Base("cam_ranh")) && !Rhythm.MainBase(sim.State, sim.State.Base("qingdao")), "(Cam Ranh a main naval base, Qingdao not)");
        Assert.True(Rhythm.OnlyHomeStock(sim.State, sim.Invasions, alone) && camRanh.All(t => Rhythm.OnlyHomeStock(sim.State, sim.Invasions, t))
                    && qingdao.All(t => !Rhythm.OnlyHomeStock(sim.State, sim.Invasions, t)), "(Petropavlovsk's only home stock, Cam Ranh's three kept; Qingdao has four)");
        // (The guard is made once a call: a group given its sortie is taken off its base's list, so a base of four lets one go
        // and keeps the other three.)
        TaskForce fourth = RedGroup(sim, "Fourth", "cam_ranh");
        Rhythm.HomeStockGuard guard = Rhythm.HomeStockOf(sim.State, sim.Invasions, Red);
        Assert.True(guard != null && camRanh.Concat(new[] { fourth }).All(t => !guard.Keeps(t)), "(Cam Ranh with four: none of them kept)");
        guard.Gone(fourth);
        Assert.True(camRanh.All(t => guard.Keeps(t)), "one gone from Cam Ranh's four: the other three kept");
        sim.State.TaskForces.Remove(fourth);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        bool Sortie(TaskForce t) => ai.TaskOf(t.Id) is LaneTask { Kind: LaneTask.Sortie };
        string Tasks() => string.Join("; ", new[] { alone }.Concat(camRanh).Concat(qingdao).Select(t => $"{t.Name}: {ai.TaskOf(t.Id)?.Describe(sim.State) ?? "no task"}"));
        // (Without the rule the plan sends Petropavlovsk's pair on its sortie box: checked when the rule was made.)
        Assert.True(!Sortie(alone) && !alone.AtSea, "the only home stock is not sent on a sortie (" + Tasks() + ")");
        Assert.True(camRanh.All(t => !Sortie(t) && !t.AtSea), "a main base's three kept are not sent on a sortie (" + Tasks() + ")");
        // ((1.0.1, game master takeover, package 1: the four groups always out go) Red's round is the game master's, which
        // never calls the commander's sorties: no sortie box at all, Qingdao's four included (before it, the positive control: one of
        // them got its sortie box in the same plan).)
        Assert.True(!qingdao.Any(Sortie), "the game master's round gives no sortie box (" + Tasks() + ")");
    }

    // ((Taken back as OverTheTop does) A Krivak pair of red's searching for his boat in a region where his
    // destroyers are at sea, the rest of red's fleet busy: the share sends the pair at the destroyers, counted at them, and the boat's count no
    // longer holds it.
    public static void AGroupResentByTheShareIsTakenOffItsOldTarget()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        TaskForce desron = AtSea(sim, "DESRON 15", at);
        TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", GeoPoint.Offset(at, 90, 40));
        Busy(sim);
        var pair = new TaskForce { Id = sim.State.NextId(), Name = "Pair", SideId = Red, Nation = "Soviet", Position = Open(sim, at, 200) };
        for (int i = 0; i < 2; i++)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak2", Name = $"Pair {i + 1}", Fuel = 1 };
            foreach (var a in sim.Catalog.Ship(hull.UnitIni).Ammo)
                hull.Ammo[a.Key] = a.Value;
            pair.Ships.Add(hull);
        }
        pair.SpeedKnots = Logistics.SpeedOf(pair, sim.Catalog);
        sim.State.TaskForces.Add(pair);
        var hunt = new LaneTask { Id = sim.State.NextId(), MoverId = pair.Id, Kind = LaneTask.Hunt, Lane = LaneTask.Hunt + ":" + boat.Id, Name = "a submarine", Center = boat.Position, Since = sim.State.Now.AddHours(-1) };
        hunt.Points.Add(boat.Position);
        ai.Tasks.Add(hunt);
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(Pace(sim, region).Group(boat.Id)?.Committed >= Strength(sim, pair) - 1e-6, "(the pair's search counted at the boat)");
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(ai.TaskOf(pair.Id) is InterceptTask { TargetId: var t } && t == desron.Id, $"(sent at his destroyers: {ai.TaskOf(pair.Id)?.Describe(sim.State)})");
        HisGroup b = Pace(sim, region).Group(boat.Id), d = Pace(sim, region).Group(desron.Id);
        Assert.True(b.Committed < 1e-6 && d.Committed >= Strength(sim, pair) - 1e-6, $"taken off the boat ({b.Committed}), counted at the destroyers ({d.Committed})");
    }

    // ((R5b: never out and back the same day, by place) A group of red's leaves the map from its port (Leave): for a day
    // (a rolling 24 h, past midnight too) no everyday or peak arrival is placed in that port, whatever region it is for; the
    // home stock is not held, nor the port a day after.
    public static void APortAGroupLeftTodayTakesNoArrivalThatDay()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        double back = Rhythm.Of(sim.State).BackHours;
        var (portId, groups) = Crowded(sim, 3);
        TaskForce idle = groups[0];
        foreach (Hull h in idle.Ships)
            h.CastAdded = true;
        NoneOfHisInPort(sim);
        Later(sim, 0.5);
        sim.State.Now = sim.State.Now.AddHours(back);
        Round(sim);
        Assert.True(!sim.State.TaskForces.Contains(idle) && ai.Rhythm.LeftPort.TryGetValue(portId, out DateTime left) && left == sim.State.Now,
                    $"(the idle group left {portId}: {sim.AI.Cast.RemoveRefusal(idle)})");
        Arrival For(ArrivalPurpose purpose) => new Arrival { Id = sim.State.NextId(), SideId = Red, Purpose = purpose, Classes = { "wp_skr_krivak2", "wp_skr_krivak2" },
                                                             InPort = true, Decided = sim.State.Now, Due = sim.State.Now };
        var spot = new Cast.Spot { PortId = portId };
        foreach (ArrivalPurpose purpose in new[] { ArrivalPurpose.Everyday, ArrivalPurpose.Peak })
            Assert.True(sim.AI.Cast.Refusal(For(purpose), spot) is string why && why.Contains("left"), $"{purpose}: not into {portId} the day a group left it ({sim.AI.Cast.Refusal(For(purpose), spot)})");
        Assert.True(sim.AI.Cast.Refusal(For(ArrivalPurpose.Home), spot)?.Contains("left") != true, "the home stock is not held by it");
        // (A rolling day, not the calendar date: past midnight but within Cast.LeftPortHours still held; after them not.)
        DateTime gone = sim.State.Now;
        sim.State.Now = gone.Date.AddDays(1).AddMinutes(30);
        if ((sim.State.Now - gone).TotalHours < Cast.LeftPortHours)
            Assert.True(sim.AI.Cast.Refusal(For(ArrivalPurpose.Everyday), spot)?.Contains("left") == true, "past midnight, within a day of its leaving: still held");
        sim.State.Now = gone.AddHours(Cast.LeftPortHours - 0.5);
        Assert.True(sim.AI.Cast.Refusal(For(ArrivalPurpose.Everyday), spot)?.Contains("left") == true, "half an hour short of a day: still held");
        sim.State.Now = gone.AddHours(Cast.LeftPortHours + 0.5);
        Assert.True(sim.AI.Cast.Refusal(For(ArrivalPurpose.Everyday), spot)?.Contains("left") != true, "a day after: not held");
    }

    // ((An Everyday or Peak arrival that is never placed expires) Every port of red's starved, so nothing
    // can be placed: an everyday arrival still waits within a Back period of its due time (counted for its region), and is dropped after it.
    public static void AnArrivalNeverPlacedLapsesABackPeriodAfterItsDue()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        AtSea(sim, "DESRON 15", at);
        sim.State.LanesRed = id => true;
        ai.LanesRedAtTakeover = new List<string>();
        double back = Rhythm.Of(sim.State).BackHours;
        var arrival = new Arrival { Id = sim.State.NextId(), SideId = Red, Region = region, Purpose = ArrivalPurpose.Everyday, Classes = { "wp_skr_krivak2", "wp_skr_krivak2" },
                                    Decided = sim.State.Now.AddHours(-back), Due = sim.State.Now.AddHours(-back + 1), InPort = true };
        ai.Arrivals.Add(arrival);
        sim.AI.Cast.Run(Red, ai, back);
        Assert.True(ai.Arrivals.Contains(arrival) && arrival.GroupId == 0, "(not placed: every port starved) within a Back period of its due time: still waiting");
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(Pace(sim, region).Committed > 0, "and counted for its region");
        sim.State.Now = sim.State.Now.AddHours(1.5);
        sim.AI.Cast.Run(Red, ai, back);
        Assert.True(!ai.Arrivals.Contains(arrival), "a Back period after its due time: dropped");
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(Pace(sim, region).Committed == 0, "and no longer counted");
    }

    // (The defence against his landing force passes at any distance) His landing group on its way to take Vladivostok, far beyond
    // DefendingNm of every base of red's, in a region of Back's quiet: red sends at it all the same, a chase never counted against the top. Not
    // heading for red's land: the gate holds it as any group.
    // ((1.0.1, game master takeover, package 1: not any distance, 300 nm) Only red's groups within ThreatNm of the
    // force: red's fleet busy but one strong group, 250 nm off it, sent; 400 nm off it, not.)
    public static void TheDefenceAgainstHisLandingPassesWithin300Nm()
    {
        foreach ((bool invading, double off) in new[] { (true, 250.0), (true, 400.0), (false, 250.0) })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            var (region, at) = RedWaters(sim, clearNm: 1.5 * Commander.DefendingNm);
            TaskForce tarawa = AtSea(sim, "ARG Alpha", at);
            Assert.True(sim.Invasions.Battalions(tarawa) > 0, "(battalions aboard)");
            BaseDefinition goal = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), at)).First();
            if (invading)
                tarawa.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = goal.id };
            Busy(sim);
            GeoPoint? from = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, off))
                .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.Orders.Nav.SameSea(p, at)).Cast<GeoPoint?>().FirstOrDefault();
            Assert.True(from != null, $"(open water {off} nm off the landing)");
            TaskForce ours = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                             && !sim.State.Definition.patrols.Any(p => p.force == t.Name) && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni))
                .OrderByDescending(t => Strength(sim, t)).ThenBy(t => t.Id).First();
            ai.Tasks.RemoveAll(t => t.MoverId == ours.Id);
            AtSea(sim, ours.Name, from.Value);
            ai.Rhythm.QuietUntil[region] = sim.State.Now.AddHours(12);
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            List<InterceptTask> sent = ai.Tasks.OfType<InterceptTask>().Where(c => c.TargetId == tarawa.Id && !c.Homeward).ToList();
            string told = string.Join("; ", sent.Select(c => c.Describe(sim.State)));
            if (!invading)
            {
                Assert.True(sent.Count == 0, $"not heading for red's land: Back's quiet holds it ({told})");
                continue;
            }
            if (off > Commander.ThreatNm)
            {
                Assert.True(sent.Count == 0, $"{off} nm off: not sent ({told})");
                continue;
            }
            Assert.True(sent.Count == 1 && sent[0].MoverId == ours.Id && sent[0].AgainstLanding, $"heading for Vladivostok, {off} nm off: sent at it, in the quiet, beyond 100 nm ({told})");
            RhythmOf(sim).Measure(Red, ai);
            Assert.True(Pace(sim, region) == null || Pace(sim, region).Committed == 0, $"not counted ({Pace(sim, region)?.Committed})");
        }
    }

    // --- Raiders stay ---------------------------------------------------------------------------------------------------------------

    // A raider on its lane holds it 48 h from reaching its station: over the top doesn't send it home, it doesn't leave, a
    // draw leaves it on; then it may go. A lost battle takes it off at once.
    public static void ALaneRaiderHoldsFortyEightHours()
    {
        CampaignSim sim = EastAsia();
        var (region, at) = RedWaters(sim);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(at, 0, 40));
        SideAiState ai = Ai(sim);
        TaskForce raider = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2).OrderByDescending(t => Strength(sim, t)).First();
        if (!raider.AtSea)
            sim.Orders.Sortie(raider);
        raider.Position = at;
        raider.Route.Clear();
        ai.Tasks.RemoveAll(t => t.MoverId == raider.Id);
        var lane = new LaneTask { Id = sim.State.NextId(), MoverId = raider.Id, Kind = Commander.LaneRaid, Lane = Commander.LaneRaid + ":test", Name = "test", Center = at, Since = sim.State.Now, OnStationSince = sim.State.Now };
        ai.Tasks.Add(lane);
        Round(sim);
        RegionPace p = Pace(sim, region);
        Assert.True(p.Committed > p.Top, $"(the raider alone puts the region over its top: {p.Committed} of {p.Top})");
        Assert.True(Rhythm.RaiderHeld(sim.State, lane) && ai.TaskOf(raider.Id) == lane && sim.State.TaskForces.Contains(raider), "over the top: it holds its lane");
        // (DESRON 15 more than 150 nm off, in the same region, a Back period on: the raider still stays (its lane
        // is a use: it never leaves while it holds it).
        TaskForce desron = Group(sim, "DESRON 15");
        desron.Position = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, 200))
            .First(x => sim.Orders.Nav.IsOpenWater(x, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(sim.State, x) == region);
        Later(sim, 1);
        Later(sim, Rhythm.Of(sim.State).BackHours);
        Assert.True(ai.TaskOf(raider.Id) == lane && sim.State.TaskForces.Contains(raider), "a Back period on: it stays");
        Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: false, draw: true, new List<TaskForce> { desron }, new List<TaskForce> { raider });
        Assert.True(ai.TaskOf(raider.Id) == lane, "a draw: it stays on");
        Assert.True(Rhythm.RaiderHeld(sim.State, lane), "(still held)");
        Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: true, draw: false, new List<TaskForce> { desron }, new List<TaskForce> { raider });
        Assert.True(ai.TaskOf(raider.Id) is ReturnTask, "a lost battle while held: home");
        sim.State.Now = lane.OnStationSince.AddHours(Rhythm.RaiderStayHours + 0.5);
        Assert.True(!Rhythm.RaiderHeld(sim.State, lane), "48 h on: free to go");
        Assert.True(Rhythm.RaiderStayHours == 48 && Commander.LaneRaidHours == 24, "the game master's lane raids hold 48 h, the others' their 24 h");
    }

    // ((A raider's 48 h hold starts when it reaches its station, not when it is ordered) A real lane raid given 300 nm
    // from its box: not on station at its first step nor on the way; on station, and held, only once it is there.
    public static void ARaidersHoldStartsOnItsStation()
    {
        CampaignSim sim = EastAsia();
        var (_, at) = RedWaters(sim);
        SideAiState ai = Ai(sim);
        TaskForce raider = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2).OrderByDescending(t => Strength(sim, t)).First();
        GeoPoint start = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, 300)).First(x => sim.Orders.Nav.IsOpenWater(x, NavGrid.OpenWaterDepthM));
        AtSea(sim, raider.Name, start);
        ai.Tasks.RemoveAll(t => t.MoverId == raider.Id);
        var lane = new LaneTask { Id = sim.State.NextId(), MoverId = raider.Id, Kind = Commander.LaneRaid, Lane = Commander.LaneRaid + ":test", Name = "test", Center = at, Since = sim.State.Now };
        lane.Points.Add(at);
        ai.Tasks.Add(lane);
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = ai };
        Assert.True(lane.Execute(context) && lane.OnStationSince == default, "its first step: ordered, not there");
        Assert.True(raider.Route.Count > 0 && lane.Execute(context) && lane.OnStationSince == default, "on its way: not there");
        sim.State.Now = sim.State.Now.AddHours(6);
        raider.Position = at;
        raider.Route.Clear();
        Assert.True(lane.Execute(context) && lane.OnStationSince == sim.State.Now, $"there: on station now ({lane.OnStationSince:HH:mm})");
        Assert.True(Rhythm.RaiderHeld(sim.State, lane), "held from its station");
        sim.State.Now = sim.State.Now.AddHours(Rhythm.RaiderStayHours - 1);
        Assert.True(Rhythm.RaiderHeld(sim.State, lane), "47 h on station: still held");
    }

    // --- Peaks --------------------------------------------------------------------------------------------------------------------

    // (Peaks: the first of: he launched an operation or a landing (due one to two days later), no battle for 48 h (due in a day), the
    // beat (the last peak plus the interval, give or take a day and a half)) Each way, and whichever comes first.
    public static void APeakIsSetThreeWaysWhicheverFirst()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        Rhythm rhythm = RhythmOf(sim);
        // (Battles until day 6: no lull before the beat.)
        sim.State.Now = sim.State.Definition.start.AddDays(6);
        ai.Rhythm.LastBattle = sim.State.Now;
        var (due, why) = rhythm.NextPeak(Red, ai);
        double days = (due - ai.TakeoverAt).TotalDays;
        Assert.True(why == "the beat" && days >= 7 - 1.5 - 1e-6 && days <= 7 + 1.5 + 1e-6, $"the beat: {why}, {days:0.00} d after the takeover");

        // (Day 3 now: the beat 5.5 days on at the soonest.)
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-49);
        (due, why) = rhythm.NextPeak(Red, ai);
        Assert.True(why == "a lull" && Math.Abs((due - ai.Rhythm.LastBattle).TotalHours - 72) < 1e-6, $"a lull: {why}, due {(due - sim.State.Now).TotalHours:0.0} h on");

        ai.Rhythm.LastBattle = sim.State.Now;
        sim.State.Operations.Add(new AdmiraltyOperation { Id = sim.State.NextId(), SideId = Blue, Name = "test", Status = OrderStatus.Active });
        (due, why) = rhythm.NextPeak(Red, ai);
        double after = (due - sim.State.Now).TotalDays;
        Assert.True(why == "his offensive" && after >= 1 - 1e-6 && after <= 2 + 1e-6, $"his offensive: {why}, {after:0.00} d on");

        // Whichever first: a lull due before the offensive's.
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-71);
        (due, why) = rhythm.NextPeak(Red, ai);
        Assert.True(why == "a lull", $"the lull first: {why}");

        // Planned about a day ahead, saved, with its region where his strongest force is; the warned flag rolled.
        var (region, at) = RedWaters(sim);
        AtSea(sim, "CVBG Midway", at);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(sim.State.Position(sim.State.Base("guam")), 0, 300));
        Round(sim);
        Assert.True(ai.Rhythm.Peak != null && ai.Rhythm.Peak.Region == region && ai.Rhythm.Peak.Factor == 2 && ai.Rhythm.Peak.Why == "a lull",
                    $"planned in Midway's region ({ai.Rhythm.Peak?.Region} for {region}, {ai.Rhythm.Peak?.Why})");
    }

    // (Peaks: after a peak the side rests for the interval less two days at least; put off two days when he has just lost a capital
    // ship or a third of a force; none while talks are open; none before day 3) The rest, the putting off (loop d), talks, day 3.
    public static void APeakRestsIsPutOffAndWaitsForDayThreeAndTheTalks()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        Rhythm rhythm = RhythmOf(sim);
        DateTime start = sim.State.Definition.start;
        sim.State.Now = start.AddHours(2);
        ai.TakeoverAt = sim.State.Now;
        ai.Rhythm.LastBattle = sim.State.Now.AddDays(-5);
        var (due, _) = rhythm.NextPeak(Red, ai);
        Assert.True(due >= start.Date.AddDays(2) - TimeSpan.FromSeconds(1), $"none before day 3 ({(due - start).TotalDays:0.00} d)");

        sim.State.Now = start.AddDays(10);
        ai.Rhythm.LastPeakDue = sim.State.Now.AddDays(-1);
        ai.Rhythm.LastBattle = sim.State.Now.AddDays(-3);
        sim.State.Operations.Add(new AdmiraltyOperation { Id = sim.State.NextId(), SideId = Blue, Name = "test", Status = OrderStatus.Active });
        (due, _) = rhythm.NextPeak(Red, ai);
        Assert.True(due >= ai.Rhythm.LastPeakDue.AddDays(7 - 2) - TimeSpan.FromSeconds(1), $"the rest after the last: {(due - ai.Rhythm.LastPeakDue).TotalDays:0.00} d");

        // (Loop d) A peak planned, then he loses a third of a force: put off two days from his loss.
        CampaignSim loss = EastAsia();
        SideAiState red = Ai(loss);
        var (region, at) = RedWaters(loss);
        TaskForce desron = AtSea(loss, "DESRON 15", at);
        loss.State.Now = loss.State.Definition.start.AddDays(5);
        red.Rhythm.Peak = new Peak { Due = loss.State.Now.AddHours(12), Region = region, Factor = 2, PlannedAt = loss.State.Now };
        var plan = new BattlePlan();
        foreach (Hull h in desron.Ships)
            plan.Units.Add(new BattleUnit { SideId = Blue, Hull = h, TaskForce = desron, Kind = BattleUnitKind.Ship, Tag = "d" + h.Id, UnitIni = h.UnitIni });
        Rhythm.AfterBattle(loss.State, loss.Catalog, Red, at, plan, new HashSet<string> { "d" + desron.Ships[0].Id }, enemyLost: false);
        Assert.True(red.Rhythm.HisLossAt == loss.State.Now, "a third of DESRON 15 sunk: his heavy loss kept");
        Round(loss);
        Assert.True(red.Rhythm.Peak.Due == loss.State.Now.AddDays(2) && red.Rhythm.Peak.PutOff == 1, $"put off two days ({(red.Rhythm.Peak.Due - loss.State.Now).TotalHours:0} h)");

        // Talks open: the planned peak dropped, none planned meanwhile.
        loss.State.WarWill.TalksOpen = true;
        Later(loss, 0.5);
        Assert.True(red.Rhythm.Peak == null, "none while talks are open");
        loss.State.Now = loss.State.Now.AddDays(3);
        Round(loss);
        Assert.True(red.Rhythm.Peak == null, "still none");
    }

    // (Peaks: for 24 h from its due time the region's top and share are the peak's factor, arrivals for it are not held to one, and
    // each kind of strike may fly twice a day there. Then the region is quiet for the Back hours.) One capital group at most.
    public static void APeaksTwentyFourHours()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        foreach (string name in new[] { "CVBG Midway", "DESRON 15", "Pearl Harbor Surface Action Group" })
            AtSea(sim, name, GeoPoint.Offset(at, 0, 10));
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        Busy(sim);
        DateTime due = sim.State.Now;
        ai.Rhythm.Peak = new Peak { Due = due, Region = region, Factor = 2, PlannedAt = due.AddDays(-1) };
        Round(sim);
        RegionPace p = Pace(sim, region);
        Assert.True(Math.Abs(p.Top - 2 * p.Ours) < 1e-6 && Math.Abs(p.Share - 2 * p.Ours) < 1e-6, $"top and share at 2x ({p.Top}, {p.Share} of {p.Ours})");
        // (Its first plan is the commander's, to send what it has in reach (none here: Busy); the arrivals at the next.)
        Assert.True(!ai.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Peak), "none at its first plan");
        Later(sim, 0.5);
        List<Arrival> peak = ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Peak).ToList();
        Assert.True(peak.Count >= 2, $"arrivals not held to one ({peak.Count})");
        Assert.True(Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, at) >= 1 && Rhythm.ExtraStrikes(sim.State, ai, Commander.BaseStrike, at) == 1
                    && Rhythm.ExtraStrikes(sim.State, ai, Commander.BaseStrike, sim.State.Position(sim.State.Base("guam"))) == 0,
                    "each kind of strike twice a day there, not elsewhere");
        for (int round = 0; round < 46; round++)
            Later(sim, 0.5);
        int capitals = ai.Arrivals.Count(a => a.Purpose == ArrivalPurpose.Peak && RhythmOf(sim).CapitalTemplate(GroupTemplates.ById(sim.State, a.TemplateId)));
        Assert.True(capitals <= 1, $"one capital group at most ({capitals})");
        Later(sim, 0.5);
        Assert.True(ai.Rhythm.Peak == null && ai.Rhythm.LastPeakDue == due && ai.Rhythm.Peaks == 1, "over after 24 h");
        Assert.True(ai.Rhythm.QuietUntil.TryGetValue(region, out DateTime quiet) && quiet == due.AddHours(24 + 24), $"then quiet for the Back hours ({quiet})");
    }

    // --- After a battle -------------------------------------------------------------------------------------------------------------

    // (After a battle) The loser and a drawn group home with a retreat's respite and the chase given up (a
    // drawn landing keeps on); a winner's chases of his groups end where they are; the pair's bar lasts until red's next plan, never under 40 min.
    public static void TheLoserGoesHomeAndTheWinnerNeedsAPlan()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (_, at) = RedWaters(sim);
        TaskForce desron = AtSea(sim, "DESRON 15", at);
        List<TaskForce> red = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2).Take(3).ToList();
        foreach (TaskForce t in red)
        {
            if (!t.AtSea)
                sim.Orders.Sortie(t);
            t.Position = GeoPoint.Offset(at, 90, 20);
            ai.Tasks.RemoveAll(x => x.MoverId == t.Id);
            ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = t.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
        }
        var ours = new List<TaskForce> { desron };
        // Won: the chases of DESRON 15 end where they are.
        Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: false, draw: false, ours, red);
        Assert.True(red.All(t => ai.TaskOf(t.Id) == null && t.Route.Count == 0), "won: its chases of DESRON 15 over, a new attack the next plan's");
        // Lost: home, with a retreat's respite and the chase given up.
        foreach (TaskForce t in red)
            ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = t.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = red[2].Id, BaseId = "sasebo" });
        ai.Tasks.RemoveAll(x => x.MoverId == red[2].Id && x is InterceptTask);
        Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: false, draw: true, ours, red);
        Assert.True(ai.TaskOf(red[0].Id) is ReturnTask && ai.Retreated.ContainsKey(red[0].Id) && InterceptTask.GaveUp(ai, sim.State, red[0].Id, desron.Id),
                    "a draw: home, its respite, the chase given up");
        Assert.True(ai.TaskOf(red[2].Id) is InvasionTask { Homeward: false }, "a drawn landing keeps on");
        Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: true, draw: false, ours, red);
        Assert.True(ai.TaskOf(red[2].Id) is InvasionTask { Homeward: true }, "a beaten landing turned back");
        // The pair's bar: to red's first plan at or after 40 min.
        ai.NextPlan = sim.State.Now.AddMinutes(10);
        DateTime bar = Rhythm.BarUntil(sim.State, Red);
        Assert.True(bar >= sim.State.Now.AddMinutes(40) && bar == ai.NextPlan.AddMinutes(30 * Math.Ceiling(30.0 / 30)), $"the bar until red's plan after 40 min ({(bar - sim.State.Now).TotalMinutes} min)");
        ai.NextPlan = sim.State.Now.AddMinutes(45);
        Assert.True(Rhythm.BarUntil(sim.State, Red) == ai.NextPlan, "its next plan when that is past 40 min");
    }

    // ((P2/P3: nothing of the rhythm acts before a side's takeover) Red not yet taken over: a battle it lost sets no Back
    // quiet and no record of it, its losers are not sent home nor its winners' chases ended; the aftermath is P1's alone (Rhythm.RunsFor false: the
    // pair's bar the hour, Battles.Disengage). Once taken over, the same battle is the rhythm's.
    public static void NothingOfTheRhythmBeforeTheTakeover()
    {
        foreach (bool takenOver in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            ai.TakenOver = takenOver;
            var (region, at) = RedWaters(sim);
            TaskForce desron = AtSea(sim, "DESRON 15", at);
            TaskForce red = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2);
            if (!red.AtSea)
                sim.Orders.Sortie(red);
            red.Position = GeoPoint.Offset(at, 90, 20);
            ai.Tasks.RemoveAll(x => x.MoverId == red.Id);
            ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = red.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
            Rhythm.AfterBattle(sim.State, sim.Catalog, Red, at, null, null, enemyLost: true);
            Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: true, draw: false, new List<TaskForce> { desron }, new List<TaskForce> { red });
            bool rhythm = ai.Rhythm.QuietUntil.ContainsKey(region) || ai.Rhythm.LastBattle != default || ai.Retreated.ContainsKey(red.Id)
                          || ai.Rhythm.FoughtAt.Count > 0 || ai.TaskOf(red.Id) is ReturnTask;
            Assert.True(rhythm == takenOver && Rhythm.RunsFor(sim.State, Red) == takenOver,
                        takenOver ? "taken over: the battle is the rhythm's (quiet, home, its record)"
                                  : $"before the takeover: no quiet, nobody sent home, no record ({ai.TaskOf(red.Id)?.Describe(sim.State)})");
            if (!takenOver)
                Assert.True(ai.TaskOf(red.Id) is InterceptTask { Homeward: false }, "its chase left as P1 left it");
        }
    }

    // ((A winner may attack again only after its next plan and only if still strong enough) After the
    // takeover, Midway in red's waters and a red surface group beside her, weaker than InterceptShare of her: at red's next plan it is sent at her
    // as the nearest free group; once it has won a battle against her (AfterBattleOrders), it is not sent again. And no patrol craft is sent.
    public static void AWeakenedWinnerIsNotSentAgain()
    {
        foreach (bool fought in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            var (_, at) = RedWaters(sim);
            TaskForce midway = AtSea(sim, "CVBG Midway", at);
            double need = Commander.InterceptShare * Strength(sim, midway);
            TaskForce winner = sim.State.TaskForces
                .Where(t => t.SideId == Red && t.Convoy == null && !t.AtSea && t.Ships.Count >= 2 && ai.TaskOf(t.Id) == null
                            && Commander.KindOf(sim.State, sim.Catalog, t) is Commander.GroupKind.SurfaceAction or Commander.GroupKind.Asw
                            && Strength(sim, t) < need)
                .OrderBy(t => Commander.KindOf(sim.State, sim.Catalog, t) == Commander.GroupKind.SurfaceAction ? 0 : 1).ThenBy(t => t.Id).First();
            sim.Orders.Sortie(winner);
            winner.Position = GeoPoint.Offset(at, 90, 15);
            winner.Route.Clear();
            winner.LeavingPortUntil = default;
            if (fought)
                Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: false, draw: false, new List<TaskForce> { midway }, new List<TaskForce> { winner });
            sim.State.Now = sim.State.Now.AddMinutes(40);
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            bool sent = ai.TaskOf(winner.Id) is InterceptTask { Homeward: false } chase && chase.TargetId == midway.Id;
            Assert.True(sent == !fought, fought ? "the weakened winner not sent again at Midway: " + ai.TaskOf(winner.Id)?.Describe(sim.State)
                                                : "(without the battle it is the nearest free group, sent: " + ai.TaskOf(winner.Id)?.Describe(sim.State) + ")");
            foreach (InterceptTask c in ai.Tasks.OfType<InterceptTask>().Where(c => c.TargetId == midway.Id && !c.Homeward))
                Assert.True(Commander.KindOf(sim.State, sim.Catalog, (TaskForce)sim.State.Mover(c.MoverId)) != Commander.GroupKind.Patrol, "no patrol craft sent at Midway");
        }
    }

    // --- Quiet boats and scouts ------------------------------------------------------------------------------------------------------

    // (Quiet boats) His SSN 90 nm off Vladivostok: red's units holding nothing on it, no chase on its true position and no "sighting";
    // its units holding a fresh contact, a sighting and a chase or a search right on it.
    public static void QuietBoatsAreFoundBeforeTheyAreChased()
    {
        foreach (bool held in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            Assert.True(sim.State.Definition.fogOfWar, "(the fog on: red's units' picture is its sweep's)");
            SideAiState ai = Ai(sim);
            GeoPoint vladivostok = sim.State.Position(sim.State.Base("vladivostok"));
            TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", Open(sim, vladivostok, 90));
            if (held)
            {
                sim.State.IntelOf(Red).Contacts[boat.Id] = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = boat.Position, LastSeen = sim.State.Now, Count = 1 };
                // ((Only a whole ASW group or a hunter goes after a boat; KPUG-1 guards Vladivostok's depot and the corvettes are
                // patrol craft) A KPUG free near it.)
                TaskForce kpug = Group(sim, "KPUG-2");
                ai.Tasks.RemoveAll(x => x.MoverId == kpug.Id);
                if (!kpug.AtSea)
                    sim.Orders.Sortie(kpug);
                kpug.Position = Open(sim, boat.Position, 60);
                kpug.Route.Clear();
                kpug.LeavingPortUntil = default;
            }
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            bool chased = ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == boat.Id && !t.Homeward);
            SubLead lead = ai.SubLeads.FirstOrDefault(l => l.MoverId == boat.Id);
            if (held)
                Assert.True(lead?.Source == "a sighting" && (chased || ai.Tasks.OfType<LaneTask>().Any(l => l.Lane == LaneTask.Hunt + ":" + boat.Id)),
                            $"held: a sighting and ships after it ({lead?.Source}; {string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))})");
            // ((Patrol and coastal templates never count as the answer to a submarine) What goes after it is a whole
            // ASW group or a hunter submarine, never patrol craft.)
            foreach (AiTask after in ai.Tasks.Where(t => t is InterceptTask { Homeward: false } i && i.TargetId == boat.Id || t is LaneTask l && l.Lane == LaneTask.Hunt + ":" + boat.Id))
            {
                var hunter = (TaskForce)sim.State.Mover(after.MoverId);
                Assert.True(GroupTemplates.TemplateOf(sim.State, sim.Catalog, hunter) is GroupTemplateDefinition tpl && Rhythm.AnswersSubmarine(tpl),
                            $"{hunter.Name} after the boat: a whole ASW group or a hunter ({GroupTemplates.TemplateOf(sim.State, sim.Catalog, hunter)?.id})");
            }
            if (!held)
                Assert.True(!chased && lead?.Source != "a sighting", $"not held: no chase on its true position, no sighting ({lead?.Source})");
        }
    }

    // (Scouts: Scout and ScoutBySea count what its units hold (fresh contacts), not the plan's truth) Three of his groups at sea, red's
    // units holding nothing: its patrol and recon aircraft go scouting; holding them, they don't.
    public static void ScoutsCountWhatItsUnitsHold()
    {
        foreach (bool held in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            var groups = new[] { "CVBG Midway", "DESRON 15", "Pearl Harbor Surface Action Group" }.Select((n, i) => AtSea(sim, n, GeoPoint.Offset(sim.State.Position(sim.State.Base("guam")), 120 * i, 200))).ToList();
            if (held)
                foreach (TaskForce t in groups)
                    sim.State.IntelOf(Red).Contacts[t.Id] = new Contact { MoverId = t.Id, Kind = ContactKind.Surface, Position = t.Position, LastSeen = sim.State.Now, Count = t.Ships.Count };
            ai.Tasks.RemoveAll(t => t is AirMissionTask { Mission: AirMission.Search });
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            bool scouting = ai.Tasks.Any(t => t is AirMissionTask { Mission: AirMission.Search } || t is LaneTask { Kind: LaneTask.Scout } l && l.Name.StartsWith("towards"));
            // ((1.0.1, game master takeover, packages 4 and 5, rows 58 and 43) Red's units sweep thin (Knowledge.Thin): their picture holds his surface
            // groups as they are (Commander.Picture), so holding a contact or not, three of his groups are held: no scouting sweep either way.)
            Assert.True(!scouting, $"{(held ? "holding three" : "holding none")}: scouting {scouting}");
        }
    }

    // --- The lean -----------------------------------------------------------------------------------------------------------------

    // (The lean: the difficulty's share of the time, seeded) Over many draws, each difficulty's share; ((rework P4, A2) for each
    // arrival of a plan, its own roll by its number.)
    public static void TheLeansShareOverManyDraws()
    {
        CampaignSim sim = EastAsia();
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
            for (int nth = 0; nth < 3; nth++)
            {
                int leaned = 0, draws = 3000;
                DateTime start = sim.State.Now;
                for (int i = 0; i < draws; i++)
                {
                    sim.State.Now = start.AddMinutes(30 * i);
                    if (Rhythm.LeanRoll(sim.State, Red, "test", 4242, nth, Rhythm.Of(d).Counter))
                        leaned++;
                }
                sim.State.Now = start;
                double share = (double)leaned / draws;
                Assert.True(Math.Abs(share - Rhythm.Of(d).Counter) < 0.03, $"{d}, arrival {nth}: leans {share:0.000} of the time, the table's {Rhythm.Of(d).Counter:0.000}");
            }
    }

    // ((Rework P4, A1: the table plus what the player just did, which replaced the weak arm of his strongest group) The lean reads the table by
    // the kind of the group it is drawn at: Midway (a carrier group; her weak arm is anti-surface, whose surface action group was
    // dropped) drew a missile submarine and one more air raid there that day ((1.0.1) now, as any surface group, a surface action group and
    // the raid); (both, always) DESRON 15, all ASW escorts by
    // their ships, a surface action group AND one more air raid; read from the ships as built.)
    public static void TheLeanReadsTheTable()
    {
        CampaignSim sim = EastAsia();
        Rhythm rhythm = RhythmOf(sim);
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        TaskForce midway = AtSea(sim, "CVBG Midway", at);
        rhythm.Measure(Red, ai);
        DateTime start = sim.State.Now;
        int i = 0;
        while (!Rhythm.LeanRoll(sim.State, Red, region, midway.Id, 0, Rhythm.Of(sim.State).Counter))
            sim.State.Now = start.AddMinutes(++i);
        Rhythm.CounterAnswer her = rhythm.Lean(Red, ai, Pace(sim, region), Pace(sim, region).Group(midway.Id));
        // ((1.0.1: so a carrier can get something other than a submarine engagement) Midway in red's waters: a surface action
        // group and the raid, as any surface group; the answer marked a carrier's.)
        Assert.True(her != null && her.Kind == "surfaceAction" && !her.MissileSubmarine && her.Raid && her.Carrier, $"against Midway: a surface action group and the raid ({her?.Kind}, {her?.Why})");
        Assert.True(Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, midway.Position) == 1, "one more air raid there today");
        // (Most of her floor already sent at her, so that a group brings her to the band: P4 changes what, not how much.)
        HisGroup target = Pace(sim, region).Group(midway.Id);
        target.Committed = Math.Max(0, target.Least - 5);
        Arrival drawn = rhythm.Draw(Red, ai, Pace(sim, region), ArrivalPurpose.Everyday, 1e6, capital: false, target);
        Assert.True(drawn != null && GroupTemplates.ById(sim.State, drawn.TemplateId)?.kind == "surfaceAction", $"drawn: a surface action group's template ({drawn?.TemplateId})");
        ai.Rhythm.LeanRaids.Clear();
        AllHome(sim);
        // (DESRON 15, every US escort being an ASW ship: once an escort or ASW group that drew no raid; now both.)
        TaskForce desron = AtSea(sim, "DESRON 15", at);
        rhythm.Measure(Red, ai);
        Assert.True(rhythm.FieldReaches(Red, desron.Position), "(red's fields reach it)");
        Rhythm.CounterAnswer escorts = rhythm.Answer(Red, ai, region, desron);
        Assert.True(escorts.Kind == "surfaceAction" && escorts.Raid && Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, desron.Position) == 1,
                    $"against DESRON 15: a surface action group and one more air raid there today ({escorts.Kind}, {escorts.Why})");
        Assert.True(Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, sim.State.Position(sim.State.Base("guam"))) == 0, "not elsewhere");
    }

    // --- Career --------------------------------------------------------------------------------------------------------------------

    // (Career: a region's ours is the whole side's. Peaks aim at the player's own command and are sized on its strength there; loop
    // e) A Captain's task force at sea in one region, Midway (not his) with DESRON 15 stronger in another: the peak goes to his region,
    // its share and top twice his task force's strength, not the whole side's there.
    public static void CareerAJuniorPostsPeakIsSizedOnHisCommand()
    {
        CampaignSim sim = EastAsia(mode: CampaignMode.Career);
        SideAiState ai = Ai(sim);
        CommandTree tree = sim.State.Command;
        TaskForce mine = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 1");
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(mine.Id), tell: false) == null, "(his post: a task force)");
        var (region, at) = RedWaters(sim);
        AtSea(sim, "Escort Flotilla 1", at);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(at, 0, 20));
        SectorMap map = sim.State.Sectors;
        string other = map.SectorIds.First(r => r != region && sim.AI.Cast.OwnWaters(Red, r));
        GeoPoint there = map.Labels[map.Index(other)];
        AtSea(sim, "CVBG Midway", there);
        AtSea(sim, "Pearl Harbor Surface Action Group", GeoPoint.Offset(there, 0, 20));
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-71);
        Round(sim);
        Peak peak = ai.Rhythm.Peak;
        RegionPace p = Pace(sim, region);
        Assert.True(peak != null && peak.Region == region, $"the peak aims at his command's region ({peak?.Region}, his {region})");
        double his = Strength(sim, mine);
        Assert.True(Math.Abs(p.Mine - his) < 1e-6 && p.Ours > p.Mine, $"ours the whole side's ({p.Ours}), his command's apart ({p.Mine})");
        Later(sim, 24);
        p = Pace(sim, region);
        // (DESRON 15 (not his) in the region too: the peak is added on his command, the allies keep the everyday top.)
        double high = Rhythm.Of(sim.State).High;
        Assert.True(Rhythm.PeakOn(sim.State, ai, region) && Math.Abs(p.MineTop - 2 * his) < 1e-6 && Math.Abs(p.Top - (high * (p.Ours - p.Mine) + 2 * his)) < 1e-6,
                    $"sized on his command: the peak's part {p.MineTop} for 2 x {his}, top {p.Top} with the allies' everyday {high} x {p.Ours - p.Mine}");
        Assert.True(p.Top >= high * p.Ours - 1e-6, "never quieter than the everyday top for the region");
        // What is sent at the ally is not counted against his command's part.
        TaskForce desron = Group(sim, "DESRON 15");
        TaskForce chaser = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && ai.TaskOf(t.Id) == null).OrderBy(t => Strength(sim, t)).First();
        RhythmOf(sim).Measure(Red, ai);
        double committed = Pace(sim, region).Committed, onHim = Pace(sim, region).CommittedMine;
        ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = chaser.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
        RhythmOf(sim).Measure(Red, ai);
        p = Pace(sim, region);
        Assert.True(Math.Abs(p.CommittedMine - onHim) < 1e-6 && Math.Abs(p.Committed - committed - Strength(sim, chaser)) < 1e-6,
                    $"a chase of the ally: committed {committed} to {p.Committed}, his command's part {onHim} to {p.CommittedMine}");
        ai.Tasks.RemoveAll(t => t.MoverId == chaser.Id);
        ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = chaser.Id, TargetId = mine.Id, Why = "test", Since = sim.State.Now });
        RhythmOf(sim).Measure(Red, ai);
        p = Pace(sim, region);
        Assert.True(Math.Abs(p.CommittedMine - onHim - Strength(sim, chaser)) < 1e-6, $"a chase of his own: counted on his command ({onHim} to {p.CommittedMine})");
    }

    // --- Performance ----------------------------------------------------------------------------------------------------------------

    // (Performance: nothing of theirs runs between plans) Steps between red's plan rounds run nothing of the
    // rhythm; a step run again at the plan's minute adds nothing twice.
    public static void NothingOfTheRhythmRunsBetweenPlans()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        int runs = RhythmOf(sim).Runs;
        Assert.True(runs == 1, $"one at the plan ({runs})");
        sim.AI.Update();
        for (int minute = 5; minute < 30; minute += 5)
        {
            sim.State.Now = sim.State.Now.AddMinutes(5);
            sim.AI.Update();
        }
        Assert.True(RhythmOf(sim).Runs == runs, $"none between plans ({RhythmOf(sim).Runs})");
        ai.Rhythm.Through = default;
        ai.NextPlan = sim.State.Now;
        RhythmOf(sim).Run(Red, ai);
        RhythmOf(sim).Run(Red, ai);
        Assert.True(RhythmOf(sim).Runs == runs + 1, "a re-run at the same minute adds nothing");
    }

    // (Saves) The rhythm's state crosses a save and load: the peak planned, Back's quiet, the arrivals' marks.
    public static void TheRhythmCrossesASaveAndLoad()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        ai.Rhythm.Peak = new Peak { Due = sim.State.Now.AddHours(20), Region = region, Factor = 2, Warned = true, PlannedAt = sim.State.Now, Why = "the beat" };
        ai.Rhythm.QuietUntil[region] = sim.State.Now.AddHours(5);
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-3);
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        RhythmState r = loaded.AiSides[Red].Rhythm;
        Assert.True(r.Peak != null && r.Peak.Region == region && r.Peak.Warned && r.Peak.Due == ai.Rhythm.Peak.Due && r.QuietUntil[region] == ai.Rhythm.QuietUntil[region]
                    && r.LastBattle == ai.Rhythm.LastBattle && r.CommittedIn != null, "the peak, the quiet and the last battle kept");
    }

    // --- The rules R1 to R10 ------------------------------------------------------------------------------------------------------

    private static readonly string[] Warships = { "DESRON 15", "Pearl Harbor Surface Action Group", "Escort Flotilla 1", "Escort Flotilla 2", "Escort Flotilla 3", "Escort Flotilla 4", "RAN Task Group" };

    private static double HullStrength(CampaignSim sim, Hull h) => UnitRatings.Sum(UnitRatings.Hull(sim.Catalog, h));

    // `count` groups of his of about `each` strength at sea round `at` (15 nm off it), made of the escorts of his warship groups (`from`), each
    // hull no stronger than `each`; the groups emptied go.
    private static List<TaskForce> Escorts(CampaignSim sim, GeoPoint at, int count, double each, IEnumerable<string> from = null)
    {
        var pool = (from ?? Warships).Select(n => Group(sim, n)).SelectMany(t => t.Ships.Select(h => (Group: t, Hull: h)))
            .Where(x => HullStrength(sim, x.Hull) < each).ToList();
        var made = new List<TaskForce>();
        for (int i = 0; i < count; i++)
        {
            var g = new TaskForce { Id = sim.State.NextId(), Name = "Frigates " + (i + 1), SideId = Blue, Nation = pool[0].Group.Nation, Position = GeoPoint.Offset(at, i * 72, 15) };
            while (Commander.StrengthOf(sim.Catalog, g) < each - 1e-6 && pool.Count > 0)
            {
                var x = pool[0];
                pool.RemoveAt(0);
                x.Group.Ships.Remove(x.Hull);
                g.Ships.Add(x.Hull);
            }
            sim.State.TaskForces.Add(g);
            made.Add(g);
        }
        sim.State.TaskForces.RemoveAll(t => t.SideId == Blue && t.Ships.Count == 0);
        return made;
    }

    // What red has sent at `target`: its chases of it.
    private static double SentAt(CampaignSim sim, TaskForce target, bool defence = false) =>
        Ai(sim).Tasks.OfType<InterceptTask>().Where(c => !c.Homeward && c.TargetId == target.Id && Defence(c) == defence).Sum(c => Strength(sim, (TaskForce)sim.State.Mover(c.MoverId)));

    // (The defence of its bases and depots, Defend's: not the rhythm's to cap at one group (R1 names SendToShare and the arrivals; the
    // defence against a landing passes at any distance, the others within 100 nm).)
    private static bool Defence(InterceptTask c) => c.Why is "defending a depot" or "intercepting a landing force" or "intercepting a threat to our bases";

    // What the rhythm sent at `target` (SendToShare, the arrivals) never passes its own top, and adds nothing when the defence already did.
    private static void UnderItsOwnTop(CampaignSim sim, TaskForce target, string what)
    {
        double top = Rhythm.Of(sim.State).High * Strength(sim, target), defence = SentAt(sim, target, defence: true), shared = SentAt(sim, target);
        Assert.True(shared <= Math.Max(0, top - defence) + 1e-6, $"{what} ({Strength(sim, target)}): {shared} sent at it with {defence} of defence, its own top {top}: {WhoAt(sim, target)}");
    }

    private static string WhoAt(CampaignSim sim, TaskForce target) =>
        string.Join("; ", Ai(sim).Tasks.OfType<InterceptTask>().Where(c => !c.Homeward && c.TargetId == target.Id)
                          .Select(c => $"{sim.State.Mover(c.MoverId).Name} {Strength(sim, (TaskForce)sim.State.Mover(c.MoverId))} {c.Why}"));

    // (R1: no more than the band's top at one group) Five frigate groups of about 20 in one region: at red's plan nothing
    // sent at any one of them passes 0.9 of its own strength (red's free groups in reach); with nothing in reach, the everyday arrival is drawn
    // against one of them under its own top; once the strongest's own share is met, what is left goes at the next strongest.
    public static void NoGroupOfHisDrawsMoreThanItsOwnTop()
    {
        CampaignSim sim = EastAsia();
        // (Away from red's depots, where Defend's depot defence would take its free groups first.)
        var (region, at) = RedWaters(sim, depotNm: Commander.DepotThreatNm);
        List<TaskForce> frigates = Escorts(sim, at, 5, 20);
        SideAiState ai = Ai(sim);
        // (Red's free surface groups brought within reach, 120 nm off: its warship groups not patrol craft.)
        foreach (TaskForce red in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                                                 && Commander.KindOf(sim.State, sim.Catalog, t) is Commander.GroupKind.SurfaceAction or Commander.GroupKind.Asw)
                     .OrderBy(t => t.Id).Take(8).ToList())
        {
            ai.Tasks.RemoveAll(x => x.MoverId == red.Id);
            AtSea(sim, red.Name, Open(sim, at, 120));
        }
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        RegionPace p = Pace(sim, region);
        Assert.True(p.Groups.Count == 5 && frigates.All(f => p.Group(f.Id) != null), $"(five of his in the region: {p.Groups.Count})");
        foreach (TaskForce f in frigates)
            UnderItsOwnTop(sim, f, f.Name);
        Assert.True(frigates.Any(f => SentAt(sim, f) > 0), "(something sent: " + string.Join(" / ", frigates.Select(f => WhoAt(sim, f))) + ")");

        CampaignSim busy = EastAsia();
        var (r2, at2) = RedWaters(busy);
        List<TaskForce> five = Escorts(busy, at2, 5, 20);
        Busy(busy);
        Later(busy, 0.5);
        Later(busy, 0.5);
        // ((K4) Up to three arrivals, each at a different one of them: UpToThreeArrivalsEachAtADifferentGroup.)
        List<Arrival> arrivals = Ai(busy).Arrivals.Where(x => x.Region == r2 && x.Purpose == ArrivalPurpose.Everyday).ToList();
        Assert.True(arrivals.Count >= 1, "(an arrival for the region)");
        foreach (Arrival a in arrivals)
        {
            HisGroup target = Pace(busy, r2).Group(a.TargetId);
            Assert.True(target != null && busy.AI.Cast.StrengthOf(a.Classes) <= target.Top + 1e-6,
                        $"the arrival ({busy.AI.Cast.StrengthOf(a.Classes)}, {a.TemplateId}) under its own group's top ({target?.Top})");
        }
        RegionPace q = Pace(busy, r2);
        HisGroup strongest = Rhythm.InOrder(q, false, false).First(), second = Rhythm.InOrder(q, false, false).Skip(1).First();
        foreach (HisGroup g in q.Groups)
            g.Committed = 0;
        strongest.Committed = strongest.Share;
        Assert.True(Rhythm.TargetFor(q, false) == second, "the strongest's own share met: the next strongest");
    }

    // (R1: in Career the same holds inside his own command, or a junior captain's 3-5 ship group that happens to be the strongest in a
    // sector of allied frigates would draw 0.9 x the whole sector) His own task force the strongest among three allied frigate groups: what red sends
    // at it, and the arrival drawn against it, never pass 0.9 of his own group.
    public static void CareerTheJuniorCaptainAmongAlliedFrigates()
    {
        foreach (bool busy in new[] { false, true })
        {
            CampaignSim sim = EastAsia(mode: CampaignMode.Career);
            SideAiState ai = Ai(sim);
            CommandTree tree = sim.State.Command;
            TaskForce mine = Group(sim, "Escort Flotilla 1");
            Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(mine.Id), tell: false) == null, "(his post: a task force)");
            var (region, at) = RedWaters(sim);
            AtSea(sim, mine.Name, at);
            double his = Strength(sim, mine);
            List<TaskForce> allies = Escorts(sim, GeoPoint.Offset(at, 180, 20), 3, his * 0.6, Warships.Where(n => n != mine.Name));
            Assert.True(allies.All(t => Strength(sim, t) < his), "(he is the strongest there)");
            double high = Rhythm.Of(sim.State).High;
            if (busy)
            {
                Busy(sim);
                Later(sim, 0.5);
                Later(sim, 0.5);
                foreach (Arrival a in ai.Arrivals.Where(x => x.Region == region && x.TargetId == mine.Id))
                    Assert.True(sim.AI.Cast.StrengthOf(a.Classes) <= high * his + 1e-6, $"the arrival at him {sim.AI.Cast.StrengthOf(a.Classes)}, his own top {high * his}");
                Assert.True(ai.Arrivals.Any(x => x.Region == region), "(an arrival for the region)");
            }
            else
            {
                ai.NextPlan = sim.State.Now;
                sim.AI.Update();
                UnderItsOwnTop(sim, mine, $"his own group (the sector's top {Pace(sim, region).Top})");
            }
        }
    }

    // ((T3, a Career case: the player's allied fleets (G9) at sea next to an arrival and a removal count as his sensors and
    // movers) In Career, his post a task force in port; an allied group of his side (not in his command, run by its own commander) at sea: an
    // arrival at sea within 300 nm of it, and one in a port within 300 nm, are refused by its name; its own sensors are his (the watch the sea
    // test reads sees round it, and the looked-at history samples it); a red group within 150 nm of it, or inside its sensors, may not leave;
    // it counts in his strength at sea for the rhythm (ours).
    public static void CareerAlliedFleetsAreHisSensorsAndMovers()
    {
        CampaignSim sim = EastAsia(mode: CampaignMode.Career);
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        TaskForce mine = Group(sim, "Escort Flotilla 1");
        Assert.True(Career.SetPlayerNode(state, tree.NodeOf(mine.Id), tell: false) == null, "(his post: a task force, in port)");
        Cast cast = sim.AI.Cast;
        var open = new GeoPoint(25, 150);
        TaskForce allied = AtSea(sim, "DESRON 15", GeoPoint.Offset(open, 0, 250));
        Assert.True(!(tree.NodeOf(allied.Id) is CommandNode node && tree.Inside(node)) && allied.SideId == Blue && allied != mine,
                    "(DESRON 15 an allied fleet's: his side's, outside his command)");
        var krivak = new List<string> { "wp_skr_krivak1" };
        BaseDefinition vladivostok = state.Base("vladivostok");
        string why = cast.SeaRefusal(open, krivak, vladivostok);
        Assert.True(why != null && why.Contains("300 nm") && why.Contains("DESRON 15"), $"an arrival at sea 250 nm from the allied group: {why}");
        // A port of red's: the allied group within 300 nm of it refuses an arrival there too.
        BaseDefinition port = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red && !Cast.Starved(state, b)).OrderBy(b => b.id, StringComparer.Ordinal).First();
        allied.Position = GameMasterWorlds.OpenWater(sim, state.Position(port), 250);
        Arrival arrival = cast.Decide(Red, Rhythm.RegionKey(state, state.Position(port)), ArrivalPurpose.Everyday, inPort: true);
        Assert.True(arrival != null, "(an arrival decided)");
        string inPort = cast.Refusal(arrival, new Cast.Spot { PortId = port.id });
        Assert.True(inPort != null && inPort.Contains("DESRON 15") && inPort.Contains("300"), $"an arrival in {port.name}, the allied group 250 nm off: {inPort}");
        // Its sensors are his: the watch sees round it, the looked-at history samples it.
        allied.Position = open;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        cast.Run(Red, Ai(sim));
        Detection.Watch watch = sim.Detection.WatchOf(Blue);
        TargetSignature sig = Detection.SignatureOf(sim.Catalog, krivak);
        Assert.True(watch.Sees(GeoPoint.Offset(open, 90, 10), ContactKind.Surface, sig, 0), "the watch sees a ship 10 nm off the allied group");
        Assert.True(state.IntelOf(Blue).Looked.Any(l => GeoPoint.DistanceNm(l.At, open) < 1 && l.SurfaceNm > 0), "its circle in his looked-at history");
        // A red group next to it may not leave: within 150 nm; past it, inside its sensors if they reach.
        TaskForce red = state.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && t.Ships.All(s => !sim.Catalog.IsSubmarine(s.UnitIni)));
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == red.Id);
        AtSea(sim, red.Name, GeoPoint.Offset(open, 90, 100));
        why = cast.RemoveRefusal(red);
        Assert.True(why != null && why.Contains("DESRON 15"), $"a red group 100 nm from the allied group may not leave: {why}");
        List<string> classes = red.Ships.Select(s => s.UnitIni).ToList();
        double? seen = Enumerable.Range(0, 30).Select(i => 155.0 + 5 * i).Cast<double?>()
            .FirstOrDefault(nm => !watch.Sees(GeoPoint.Offset(open, 90, nm.Value), ContactKind.Surface, Detection.SignatureOf(sim.Catalog, classes), 0)) is double edge && edge > 155
            ? edge - 5 : (double?)null;
        if (seen is double inside)
        {
            red.Position = GeoPoint.Offset(open, 90, inside);
            Assert.True(cast.RemoveRefusal(red) == "inside his sensors", $"{inside:0} nm off, inside the allied group's sensors: {cast.RemoveRefusal(red)}");
        }
        else
            Console.WriteLine("        (the allied group's sensors reach no red ship past 150 nm: the movers' rule alone)");
        // It counts in his strength at sea (the rhythm's `ours`), outside his command (Mine).
        Round(sim);
        RegionPace p = Pace(sim, Rhythm.RegionKey(state, open));
        Assert.True(p != null && p.Group(allied.Id) is HisGroup g && !g.Mine && p.Ours >= g.Counted, $"in his strength at sea, not his command's: {p?.Ours} {p?.Mine}");
    }

    // A sea region of open ocean for red (no naval base of its within 600 nm) whose middle lies more than 300 nm from every base and in open water.
    internal static (string Region, GeoPoint At) OpenOcean(CampaignSim sim)
    {
        SectorMap map = sim.State.Sectors;
        foreach (string region in map.SectorIds)
        {
            GeoPoint at = map.Labels[map.Index(region)];
            if (!sim.AI.Cast.OwnWaters(Red, region) && sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM)
                && sim.State.Definition.bases.All(b => GeoPoint.DistanceNm(sim.State.Position(b), at) > 300))
                return (region, at);
        }
        throw new InvalidOperationException("no such region");
    }

    // (R2: "An arrival is drawn to FIT THE GAP") Midway alone off Japan with nothing of red's in reach: the arrival brings what is sent at her
    // into the band (0.6 to 0.9 of her), at several minutes of the day (the draws' seeds), and with a red group already on her (what is in reach)
    // the arrival fits what is left. The Pearl Harbor group in open ocean: a submarine group, in her band.
    // ((1.0.4, the statistics study's tuning) Drawn in open ocean, where an arrival now comes on one call in four (Rhythm.OpenOceanTurn): run with that rule off, the fit is what it shows.
    public static void AnArrivalFitsTheGap()
    {
        bool rule = Rhythm.OpenOceanRuleOn;
        Rhythm.OpenOceanRuleOn = false;
        try
        {
            AnArrivalFitsTheGapScene();
        }
        finally
        {
            Rhythm.OpenOceanRuleOn = rule;
        }
    }

    private static void AnArrivalFitsTheGapScene()
    {
        Rhythm.Pace pace = Rhythm.Of(Difficulty.Normal);
        foreach (int minutes in new[] { 0, 37, 74, 111 })
            foreach (bool inReach in new[] { false, true })
            {
                CampaignSim sim = EastAsia();
                sim.State.Now = sim.State.Now.AddMinutes(minutes);
                var (region, at) = RedWaters(sim);
                TaskForce midway = AtSea(sim, "CVBG Midway", at);
                double m = Strength(sim, midway), already = 0;
                Busy(sim);
                if (inReach)
                {
                    TaskForce chaser = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni))
                        .Where(t => Strength(sim, t) < 0.3 * m).OrderByDescending(t => Strength(sim, t)).First();
                    if (!chaser.AtSea)
                        sim.Orders.Sortie(chaser);
                    chaser.Position = GeoPoint.Offset(at, 270, 200);
                    Ai(sim).Tasks.RemoveAll(t => t.MoverId == chaser.Id);
                    Ai(sim).Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = chaser.Id, TargetId = midway.Id, Why = "test", Since = sim.State.Now });
                    already = Strength(sim, chaser);
                }
                Later(sim, 0.5);
                Later(sim, 0.5);
                // (On her counter roll her missile submarine and a second arrival in the same plan: the two together.)
                List<Arrival> drawn = Ai(sim).Arrivals.Where(x => x.Region == region && x.Purpose == ArrivalPurpose.Everyday).ToList();
                Assert.True(drawn.Count == 1 || drawn.Count == 2 && drawn.Select(x => x.Decided).Distinct().Count() == 1, $"(one arrival, or the carrier's two: {drawn.Count})");
                double s = drawn.Sum(x => sim.AI.Cast.StrengthOf(x.Classes)), total = s + already;
                Assert.True(total >= pace.Low * m - 1e-6 && total <= pace.High * m + 1e-6,
                            $"{minutes} min, {(inReach ? "a group already on her" : "nothing in reach")}: {string.Join("+", drawn.Select(x => x.TemplateId))} {s} + {already} = {total / m:0.00} of Midway ({m})");
            }

        CampaignSim ocean = EastAsia();
        var (open, point) = OpenOcean(ocean);
        TaskForce pearl = AtSea(ocean, "Pearl Harbor Surface Action Group", point);
        double ps = Strength(ocean, pearl);
        Busy(ocean);
        Later(ocean, 0.5);
        Later(ocean, 0.5);
        Arrival b = Ai(ocean).Arrivals.Single(x => x.Region == open && x.Purpose == ArrivalPurpose.Everyday);
        double bs = ocean.AI.Cast.StrengthOf(b.Classes);
        Assert.True(GroupTemplates.ById(ocean.State, b.TemplateId).kind == "submarine", $"open ocean: a submarine group ({b.TemplateId})");
        // ("or the nearest a submarine template gives") The most any everyday submarine template of red's can bring (its every slot full of its
        // strongest class; the Oscar's makes the missile submarine group a capital one, never everyday): the band when that reaches
        // it, else within a quarter of the gap of that most.
        double most = GroupTemplates.Of(ocean.State, Red).Where(t => t.kind == "submarine" && !RhythmOf(ocean).CapitalTemplate(t))
            .Max(t => t.slots.Sum(s => s.Most * s.classes.Keys.Where(c => ocean.Catalog.Ship(c) != null).Select(c => ocean.AI.Cast.StrengthOf(new List<string> { c })).DefaultIfEmpty(0).Max()));
        double floor = pace.Low * ps, gap = Pace(ocean, open).Share;
        Assert.True(bs <= pace.High * ps + 1e-6 && (most >= floor ? bs >= floor - 1e-6 : bs >= Math.Min(most, gap) - gap / 4 - 1e-6),
                    $"the Pearl Harbor group ({ps}): {b.TemplateId} {bs}, {bs / ps:0.00} of her (the most an everyday submarine template brings: {most})");
    }

    // (R3: "An arrival drawn against one of his boats gets a task") An ASW group arrived against his SSN: at red's plan it searches a box near the
    // boat by chance (not on it, within SearchOffsetNm), and gives no chase on its true position; once its units hold the boat, a chase begins.
    public static void AnArrivalAgainstABoatSearchesNearIt()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        GeoPoint vladivostok = sim.State.Position(sim.State.Base("vladivostok"));
        TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", Open(sim, vladivostok, 200));
        TaskForce kpug = Group(sim, "KPUG-2");
        ai.Tasks.RemoveAll(x => x.MoverId == kpug.Id);
        if (!kpug.AtSea)
            sim.Orders.Sortie(kpug);
        kpug.Position = Open(sim, boat.Position, 150);
        kpug.Route.Clear();
        kpug.LeavingPortUntil = default;
        var arrival = new Arrival { Id = sim.State.NextId(), SideId = Red, Region = Rhythm.RegionKey(sim.State, boat.Position), Purpose = ArrivalPurpose.Everyday,
                                    TargetId = boat.Id, GroupId = kpug.Id, PlacedAt = sim.State.Now, Decided = sim.State.Now, Due = sim.State.Now };
        ai.Arrivals.Add(arrival);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(arrival.Sent && ai.TaskOf(kpug.Id) is LaneTask { Kind: LaneTask.Hunt } box && box.Lane == LaneTask.Hunt + ":" + boat.Id,
                    $"a search box for the boat ({ai.TaskOf(kpug.Id)?.Describe(sim.State)})");
        box = (LaneTask)ai.TaskOf(kpug.Id);
        double off = GeoPoint.DistanceNm(box.Center, boat.Position);
        Assert.True(off >= Commander.HuntBoxNm / 2 - 15 && off <= Commander.SearchOffsetNm + 15, $"near the boat by chance, not on it ({off:0} nm off)");
        Assert.True(!ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == boat.Id && !t.Homeward), "no chase on its true position while its units hold nothing");
        RhythmOf(sim).Measure(Red, ai);
        Assert.True(Pace(sim, arrival.Region).Group(boat.Id)?.Committed >= Strength(sim, kpug) - 1e-6, "counted at the boat");

        // Its units hold the boat now: a chase.
        sim.State.IntelOf(Red).Contacts[boat.Id] = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = boat.Position, LastSeen = sim.State.Now, Count = 1 };
        sim.State.Now = sim.State.Now.AddMinutes(30);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == boat.Id && !t.Homeward),
                    "held: a chase on it (" + string.Join("; ", ai.Tasks.Where(t => t.MoverId == kpug.Id).Select(t => t.Describe(sim.State))) + ")");
    }

    // (R4: "a peak against a region that is mostly submarines brings two ASW groups and one hunter submarine group") Once, for the peak.
    // ((1.0.4, the statistics study's tuning: submarines are never part of a peak) The two ASW groups only: no
    // hunter submarine group any more (Rhythm.NoPeakSubmarines).)
    public static void APeakAgainstSubmarinesBringsTwoAswGroups()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", at);
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        Busy(sim);
        ai.Rhythm.Peak = new Peak { Due = sim.State.Now, Region = region, Factor = 2, PlannedAt = sim.State.Now.AddDays(-1) };
        Round(sim);
        List<Arrival> peak = ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Peak).ToList();
        List<GroupTemplateDefinition> kinds = peak.Select(a => GroupTemplates.ById(sim.State, a.TemplateId)).ToList();
        Assert.True(peak.Count == 2 && kinds.Count(t => t.kind == "asw") == 2 && !kinds.Any(t => t.kind == "submarine")
                    && peak.All(a => a.TargetId == boat.Id), "two ASW groups, no submarine: " + string.Join(", ", kinds.Select(t => t.id)));
        for (int i = 0; i < 4; i++)
            Later(sim, 0.5);
        Assert.True(ai.Arrivals.Count(a => a.Purpose == ArrivalPurpose.Peak) == 2, "once for the peak");
    }

    // (R6: "Nothing of the rhythm before the takeover, also for the raider hold") A box's time on station before the takeover starts at its first
    // step, as before P; after it, only once its course there has been plotted.
    public static void TheRaiderHoldWaitsForTheTakeover()
    {
        foreach (bool takenOver in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            ai.TakenOver = takenOver;
            var (_, at) = RedWaters(sim);
            TaskForce raider = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2).OrderByDescending(t => Strength(sim, t)).First();
            AtSea(sim, raider.Name, at);
            ai.Tasks.RemoveAll(t => t.MoverId == raider.Id);
            var lane = new LaneTask { Id = sim.State.NextId(), MoverId = raider.Id, Kind = Commander.LaneRaid, Lane = Commander.LaneRaid + ":test", Name = "test", Center = at, Since = sim.State.Now };
            lane.Points.Add(at);
            ai.Tasks.Add(lane);
            var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = ai };
            lane.Execute(context);
            Assert.True((lane.OnStationSince != default) == !takenOver, takenOver ? "after the takeover: on station once plotted" : "before the takeover: on station at its first step, as before");
        }
    }

    // (R7: "A beaten group inside its respite is not given an attacking task by Raid, Hunt, Blockade or RaidTrunks either") KPUG-2 near his boat
    // that red's units hold: sent after it; beaten in battle within the respite, not.
    public static void ABeatenGroupIsGivenNoAttackInItsRespite()
    {
        foreach (bool beaten in new[] { false, true })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            GeoPoint vladivostok = sim.State.Position(sim.State.Base("vladivostok"));
            TaskForce boat = AtSea(sim, "SSN Patrol Sea of Japan", Open(sim, vladivostok, 90));
            sim.State.IntelOf(Red).Contacts[boat.Id] = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = boat.Position, LastSeen = sim.State.Now, Count = 1 };
            TaskForce kpug = Group(sim, "KPUG-2");
            ai.Tasks.RemoveAll(x => x.MoverId == kpug.Id);
            if (!kpug.AtSea)
                sim.Orders.Sortie(kpug);
            kpug.Position = Open(sim, boat.Position, 60);
            kpug.Route.Clear();
            kpug.LeavingPortUntil = default;
            if (beaten)
                ai.Retreated[kpug.Id] = sim.State.Now;
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            bool attacking = ai.TaskOf(kpug.Id) is AiTask task && RhythmOf(sim).Attacking(task) != null;
            Assert.True(attacking == !beaten, (beaten ? "beaten, in its respite: no attack" : "(not beaten: after the boat)") + $" ({ai.TaskOf(kpug.Id)?.Describe(sim.State)})");
        }
    }

    // (R8) A chase begun in a peak runs the Back hours after its 24 h before over the top may cut it; a task from before the takeover is never cut.
    public static void OverTheTopSparesPeakChasesAndTheTakeoversTasks()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        TaskForce desron = AtSea(sim, "DESRON 15", at);
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        ai.TakeoverAt = sim.State.Now.AddDays(-3);
        TaskForce chaser = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= 2 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni))
            .OrderByDescending(t => Strength(sim, t)).First();
        Assert.True(Strength(sim, chaser) > 0.9 * Strength(sim, desron), "(the chaser alone over the everyday top)");
        if (!chaser.AtSea)
            sim.Orders.Sortie(chaser);
        chaser.Position = GeoPoint.Offset(at, 90, 60);
        DateTime due = sim.State.Now.AddHours(-24.5);
        ai.Rhythm.Peak = new Peak { Due = due, Region = region, Factor = 2, PlannedAt = due.AddDays(-1) };
        ai.Tasks.RemoveAll(t => t.MoverId == chaser.Id);
        var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = chaser.Id, TargetId = desron.Id, Why = "test", Since = due.AddHours(20) };
        ai.Tasks.Add(chase);
        ai.Rhythm.QuietUntil.Clear();
        Round(sim);
        Assert.True(ai.Rhythm.Peak == null && ai.TaskOf(chaser.Id) == chase, "the peak over: its chase keeps going");
        sim.State.Now = due.AddHours(24 + Rhythm.Of(sim.State).BackHours + 0.5);
        Round(sim);
        Assert.True(ai.TaskOf(chaser.Id) != chase, "the Back hours after: over the top may cut it");

        // A chase from before the takeover, a week on: never cut.
        CampaignSim old = EastAsia();
        SideAiState red = Ai(old);
        var (r2, at2) = RedWaters(old);
        TaskForce d2 = AtSea(old, "DESRON 15", at2);
        TaskForce c2 = old.State.TaskForces.First(t => t.Name == chaser.Name);
        if (!c2.AtSea)
            old.Orders.Sortie(c2);
        c2.Position = GeoPoint.Offset(at2, 90, 60);
        red.Tasks.RemoveAll(t => t.MoverId == c2.Id);
        var before = new InterceptTask { Id = old.State.NextId(), MoverId = c2.Id, TargetId = d2.Id, Why = "test", Since = red.TakeoverAt.AddHours(-1) };
        red.Tasks.Add(before);
        old.State.Now = old.State.Now.AddDays(2);
        red.Rhythm.LastBattle = old.State.Now;
        Round(old);
        Assert.True(Pace(old, r2).Committed > Pace(old, r2).Top && red.Rhythm.Peak == null, $"(over the top, no peak: {Pace(old, r2).Committed} of {Pace(old, r2).Top})");
        Assert.True(red.TaskOf(c2.Id) == before, "a task from before the takeover is not cut");
    }

    // ((The Organisable guard pinned) Two lone Krivaks of red's in one port, both untasked, where the
    // doctrine gathers lone ships into a group (AiTests.AiGathersLoneShipsInPort): the one beaten home and resting (Rhythm.Resting) is left
    // alone through its rest, the other is gathered.
    public static void ARestingGroupIsNotReorganised()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (portId, groups) = Crowded(sim, 2);
        GeoPoint port = sim.State.Position(sim.State.Base(portId));
        string nation = groups[0].Nation;
        TaskForce Lone(string name)
        {
            var t = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = Red, Nation = nation, PortId = portId, Position = port, InPortSince = sim.State.Now };
            t.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak2", Name = name });
            sim.State.TaskForces.Add(t);
            return t;
        }
        TaskForce resting = Lone("Krivak Resting"), other = Lone("Krivak Other");
        ai.Rhythm.BeatenAt[resting.Id] = sim.State.Now;
        // (His group off the port, so the beaten one stays to rest rather than leave.)
        AtSea(sim, "DESRON 15", Open(sim, port, 120));
        Assert.True(Rhythm.Resting(sim.State, ai, resting), "(resting)");
        DateTime home = sim.State.Now;
        for (double hours = 6; hours < Rhythm.RestDays * 24; hours += 6)
        {
            sim.State.Now = home.AddHours(hours);
            ai.NextPlan = sim.State.Now;
            sim.AI.Update();
            Assert.True(sim.State.TaskForces.Contains(resting) && resting.Ships.Count == 1 && !resting.AtSea, $"hour {hours}: the resting Krivak left alone ({resting.Ships.Count} ships, at sea {resting.AtSea})");
        }
        // ((1.0.1, game master takeover, package 3, row 31) On a side the game master owns the doctrine only mends (Commander.Mend: never a group formed
        // of lone ships, never a lone ship sent to join): the other lone Krivak is no longer gathered either; the guard is the same Organisable.)
        Assert.True(!sim.State.TaskForces.Contains(other) || other.Ships.Count == 1, $"(the other lone Krivak not gathered: the doctrine only mends; {other.Ships.Count} ships)");
    }

    // ((No phantom answers) A weak frigate group of his (about 20) in red's own waters, nothing of red's free: the
    // everyday arrival drawn against it is never of patrol or coastal craft (leashed to their coast, it could never be sent, yet it would count
    // as committed), at any minute of the day; the one decided, placed, is sent at him at red's next plan.
    public static void TheShareSendsWhatItDraws()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim, depotNm: Commander.DepotThreatNm);
        TaskForce frigates = Escorts(sim, at, 1, 20).Single();
        Busy(sim);
        // ((Rework P4: the lean's rolls by group moved the draws) Its depots guarded already, so that an arrival placed near one is not taken
        // for its guard (GuardDepots) before it is sent.)
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == Red))
        {
            TaskForce guard = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && ai.TaskOf(t.Id) is ReturnTask);
            ai.Tasks.RemoveAll(t => t.MoverId == guard.Id);
            ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Since = sim.State.Now, Point = sim.State.Position(depot) });
        }
        Later(sim, 0.5);
        Rhythm rhythm = RhythmOf(sim);
        RegionPace p = Pace(sim, region);
        Assert.True(p != null && p.Group(frigates.Id) != null, "(his frigates in the region)");
        DateTime start = sim.State.Now;
        for (int minutes = 0; minutes < 24 * 60; minutes += 30)
        {
            sim.State.Now = start.AddMinutes(minutes);
            Arrival drawn = rhythm.Draw(Red, ai, p, ArrivalPurpose.Everyday, p.Top, capital: false);
            if (drawn == null)
                continue;
            ai.Arrivals.Remove(drawn);
            Assert.True(!Rhythm.PatrolTemplate(GroupTemplates.ById(sim.State, drawn.TemplateId)), $"{sim.State.Now:HH:mm}: {drawn.TemplateId} is patrol or coastal craft");
        }
        sim.State.Now = start;
        Later(sim, 0.5);
        Arrival a = ai.Arrivals.FirstOrDefault(x => x.Region == region && x.Purpose == ArrivalPurpose.Everyday && x.TargetId == frigates.Id);
        Assert.True(a != null, "(an everyday arrival against his frigates)");
        TaskForce group = sim.AI.Cast.Place(a, force: true);
        Assert.True(group != null, "(placed)");
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(a.Sent && ai.TaskOf(group.Id) is InterceptTask { TargetId: var t } && t == frigates.Id,
                    $"the arrival ({a.TemplateId}) sent at his frigates ({ai.TaskOf(group.Id)?.Describe(sim.State) ?? "no task"})");
    }

    // ((The share sends the side's free submarine groups too) The Pearl Harbor group alone in open ocean,
    // red's fleet busy but for one free attack submarine group 300 nm off her, sized between her share and her top: at red's plan the boats are
    // sent at her (a chase through the gate), and at the next plan no everyday arrival is decided for the region (it is not short).
    public static void TheShareSendsItsFreeSubmarines()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (open, point) = OpenOcean(sim);
        TaskForce pearl = AtSea(sim, "Pearl Harbor Surface Action Group", point);
        Busy(sim);
        RhythmOf(sim).Measure(Red, ai);
        HisGroup her = Pace(sim, open).Group(pearl.Id);
        Assert.True(her != null && !her.Submarine, "(the Pearl Harbor group measured in the open-ocean region)");
        double share = Math.Max(her.Share, Pace(sim, open).Share), top = Math.Min(her.Top, Pace(sim, open).Top);
        // (One group of red's attack boats, its hulls taken from red's own submarine groups, the strongest that fit under her top first.)
        List<TaskForce> boats = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0
                                                                && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)) && !t.Ships.Any(s => s.UnitIni.Contains("_ssbn"))
                                                                && !sim.State.Definition.patrols.Any(p => p.hold && p.force == t.Name)).ToList();
        var hulls = boats.SelectMany(t => t.Ships.Select(h => (Group: t, Hull: h))).OrderByDescending(x => HullStrength(sim, x.Hull)).ThenBy(x => x.Hull.Id).ToList();
        GeoPoint off = Open(sim, point, 300);
        var pack = new TaskForce { Id = sim.State.NextId(), Name = "Test Submarine Group", SideId = Red, Nation = boats[0].Nation, Position = off };
        double sum = 0;
        foreach (var (group, hull) in hulls)
        {
            double s = HullStrength(sim, hull);
            if (sum >= share - 1e-6 || sum + s > top - 1e-6)
                continue;
            group.Ships.Remove(hull);
            pack.Ships.Add(hull);
            sum += s;
        }
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Ships.Count == 0);
        sim.State.TaskForces.Add(pack);
        // ((1.0.1, game master takeover, the extra rule: "1. Keep, but no extra chases") An idle boat at sea goes home and is no longer free to chase
        // her; an arrival's boat waiting to be sent is (Commander.KeepsStation): the pack is such an arrival.)
        TimedAttackTests.ArriveAsTest(sim, pack);
        Assert.True(sum >= share - 1e-6 && sum <= top + 1e-6, $"(the pack between her share and her top: {sum} for {share}-{top})");
        Assert.True(ai.TaskOf(pack.Id) == null && Rhythm.RegionKey(sim.State, pack.Position) != null, "(free)");

        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(ai.TaskOf(pack.Id) is InterceptTask { TargetId: var t, Homeward: false } && t == pearl.Id,
                    $"the free boats sent at her ({ai.TaskOf(pack.Id)?.Describe(sim.State) ?? "no task"})");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(!ai.Arrivals.Any(a => a.Region == open && a.Purpose == ArrivalPurpose.Everyday),
                    "no everyday arrival for the region: " + string.Join(", ", ai.Arrivals.Select(a => $"{a.Purpose} {a.Region} {a.TemplateId}")));
        // ((The second send) The pack's chase ends (its task gone): at the next plan it is sent at
        // her again, and at the plan after that still no everyday arrival is decided for the region.)
        ai.Tasks.RemoveAll(t => t.MoverId == pack.Id);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(ai.TaskOf(pack.Id) is InterceptTask { TargetId: var again, Homeward: false } && again == pearl.Id,
                    $"its chase over, the free boats sent at her again ({ai.TaskOf(pack.Id)?.Describe(sim.State) ?? "no task"})");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(!ai.Arrivals.Any(a => a.Region == open && a.Purpose == ArrivalPurpose.Everyday),
                    "sent again, still no everyday arrival for the region: " + string.Join(", ", ai.Arrivals.Select(a => $"{a.Purpose} {a.Region} {a.TemplateId}")));
    }

    // (R9: "SendArrivals checks what any sortie checks") An arrival of patrol craft drawn against DESRON 15 far past its coast is not sent there.
    public static void AnArrivalIsSentOnlyWhereItCanGo()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        TaskForce desron = AtSea(sim, "DESRON 15", at);
        TaskForce boats = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && !t.AtSea && Commander.KindOf(sim.State, sim.Catalog, t) == Commander.GroupKind.Patrol);
        ai.Tasks.RemoveAll(x => x.MoverId == boats.Id);
        var arrival = new Arrival { Id = sim.State.NextId(), SideId = Red, Region = region, Purpose = ArrivalPurpose.Everyday, TargetId = desron.Id, GroupId = boats.Id,
                                    PlacedAt = sim.State.Now, Decided = sim.State.Now, Due = sim.State.Now };
        ai.Arrivals.Add(arrival);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(!arrival.Sent && !(ai.TaskOf(boats.Id) is InterceptTask { TargetId: var t } && t == desron.Id),
                    $"patrol craft not sent past their coast ({ai.TaskOf(boats.Id)?.Describe(sim.State)})");
    }

    // --- K1 to K5 -----------------------------------------------------------------------------------------------------------------------

    // A naval base of red's that is no main naval base, in a region holding no main naval base of red's (so no home stock of three is decided
    // for its region on the day: Leave takes nothing from such a region), with a point at sea `nm` off it in another region, open water.
    private static (BaseDefinition Port, GeoPoint Off) PlainPort(CampaignSim sim, double nm)
    {
        CampaignState state = sim.State;
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red && !Rhythm.MainBase(state, b))
                     .OrderBy(b => b.id, StringComparer.Ordinal))
        {
            string region = Rhythm.RegionKey(state, state.Position(b));
            if (!QuietRegion(sim, region))
                continue;
            for (int bearing = 0; bearing < 360; bearing += 15)
            {
                GeoPoint p = GeoPoint.Offset(state.Position(b), bearing, nm);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(state, p) != region)
                    return (b, p);
            }
        }
        throw new InvalidOperationException("no such port");
    }

    // A region where no home stock is decided soon: no main naval base of red's in it, and every naval base of red's in it with a group of red's
    // in port (a home stock decided for a region holds Leave there that day).
    private static bool QuietRegion(CampaignSim sim, string region)
    {
        CampaignState state = sim.State;
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red && Rhythm.RegionKey(state, state.Position(b)) == region))
            if (Rhythm.MainBase(state, b) || !state.TaskForces.Any(t => t.SideId == Red && t.Convoy == null && !t.AtSea && t.PortId == b.id))
                return false;
        return true;
    }

    private static void Rounds(CampaignSim sim, double hours)
    {
        for (double h = 0; h < hours - 1e-9; h += 0.5)
            Later(sim, 0.5);
    }

    // ((K1a: big bases keep 3; "within reach of something of his" is a use only for a group its commander could
    // really send at him, not patrol craft, not lone ships) DESRON 15 at sea 400 nm off a red port, his fleet out of the ports: there an idle
    // gunboat group and a lone frigate have no use and leave after the Back period; a Krivak pair (a group the share sends: Commander.ShareSends,
    // SendToShare's own test) is within reach of him and stays.
    public static void OnlyWhatTheShareSendsStaysInReach()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        double back = Rhythm.Of(sim.State).BackHours;
        var (port, off) = PlainPort(sim, 400);
        AtSea(sim, "DESRON 15", off);
        NoneOfHisInPort(sim);
        string gunboat = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.KindOf(sim.State, sim.Catalog, t) == Commander.GroupKind.Patrol)
            .SelectMany(t => t.Ships).Select(h => h.UnitIni).OrderBy(u => u, StringComparer.Ordinal).First();
        TaskForce boats = RedGroup(sim, "Gunboats", port.id, gunboat), lone = RedGroup(sim, "Lone", port.id, count: 1), pair = RedGroup(sim, "Pair", port.id);
        foreach (Hull h in new[] { boats, lone, pair }.SelectMany(t => t.Ships))
            h.CastAdded = true;
        Assert.True(!Commander.ShareSends(sim.State, sim.Catalog, ai, boats) && !Commander.ShareSends(sim.State, sim.Catalog, ai, lone)
                    && Commander.ShareSends(sim.State, sim.Catalog, ai, pair), "(the gunboats and the lone frigate are no group the share sends; the pair is)");
        Later(sim, 0.5);
        Assert.True(ai.Rhythm.NoUseSince.ContainsKey(boats.Id) && ai.Rhythm.NoUseSince.ContainsKey(lone.Id) && !ai.Rhythm.NoUseSince.ContainsKey(pair.Id),
                    "within 800 nm of his group: no use for the gunboats and the lone ship, a use for the pair");
        Rounds(sim, back + 1);
        Assert.True(!sim.State.TaskForces.Contains(boats) && !sim.State.TaskForces.Contains(lone),
                    $"a Back period on, the gunboats and the lone ship left ({sim.AI.Cast.RemoveRefusal(boats)}; {sim.AI.Cast.RemoveRefusal(lone)})");
        Assert.True(sim.State.TaskForces.Contains(pair) && !ai.Rhythm.NoUseSince.ContainsKey(pair.Id), "the pair stays");
    }

    // ((K1b: his ports with warships in them count like his groups at sea; resting in port does not empty the map around him) His
    // whole fleet in port for more than a Back period: two Krivak pairs of red's in a port within 800 nm of a port of his with warships in it
    // stay; with his ports empty they leave.
    public static void HisFleetInPortKeepsWhatCanReachIt()
    {
        foreach (bool inPort in new[] { true, false })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            CampaignState state = sim.State;
            double back = Rhythm.Of(state).BackHours;
            List<GeoPoint> his = state.TaskForces.Where(t => t.SideId == Blue && !t.AtSea && t.Convoy == null && t.PortId != null).Select(t => state.Position(state.Base(t.PortId))).ToList();
            BaseDefinition port = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red && !Rhythm.MainBase(state, b)
                                                                    && QuietRegion(sim, Rhythm.RegionKey(state, state.Position(b)))
                                                                    && his.Any(p => GeoPoint.DistanceNm(p, state.Position(b)) <= Rhythm.ReachNm - 100))
                .OrderBy(b => b.id, StringComparer.Ordinal).First();
            Assert.True(state.TaskForces.All(t => t.SideId != Blue || !t.AtSea), "(his whole fleet in port)");
            TaskForce first = RedGroup(sim, "First", port.id), second = RedGroup(sim, "Second", port.id);
            foreach (Hull h in first.Ships.Concat(second.Ships))
                h.CastAdded = true;
            if (!inPort)
                NoneOfHisInPort(sim);
            Rounds(sim, back + 1);
            bool stayed = state.TaskForces.Contains(first) && state.TaskForces.Contains(second);
            bool left = !state.TaskForces.Contains(first) && !state.TaskForces.Contains(second);
            Assert.True(inPort ? stayed && !ai.Rhythm.NoUseSince.ContainsKey(first.Id) : left,
                        $"{(inPort ? "his fleet in port within reach of " + port.id + ": they stay" : "his ports empty: they leave")} ({sim.AI.Cast.RemoveRefusal(first)})");
        }
    }

    // ((K1c: an enemy main naval base keeps at least three groups, every other naval base one) Far from him: Cam Ranh (a yard
    // and a depot) with five idle pairs keeps three; an ordinary base with three keeps one; Cam Ranh emptied and supplied gets one a Back period
    // up to three, the first patrol or coastal craft, the second and third from red's surface templates, never patrol craft, never capital.
    // ((1.0.1 package 5, small groups only) Emptied also of its groups at sea that sailed from it; the
    // second and third drawn small, at their least.)
    public static void AMainBaseKeepsThree()
    {
        int Here(CampaignSim sim, BaseDefinition b) =>
            sim.State.TaskForces.Count(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && (t.AtSea ? GeoPoint.DistanceNm(t.Position, sim.State.Position(b)) <= Rhythm.HomeStockNm : t.PortId == b.id));
        void Empty(CampaignSim sim, BaseDefinition b) =>
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null && (t.PortId == b.id || t.AtSea && (GeoPoint.DistanceNm(t.Position, sim.State.Position(b)) <= Rhythm.HomeStockNm || t.SailedFrom == b.id)));

        foreach (bool main in new[] { true, false })
        {
            CampaignSim sim = EastAsia();
            NoneOfHisInPort(sim);
            BaseDefinition b = main ? sim.State.Base("cam_ranh") : PlainPort(sim, 400).Port;
            Assert.True(Rhythm.MainBase(sim.State, b) == main && Rhythm.Keeps(sim.State, b) == (main ? 3 : 1), $"({b.id}: keeps {Rhythm.Keeps(sim.State, b)})");
            Empty(sim, b);
            for (int i = 0; i < (main ? 5 : 3); i++)
                foreach (Hull h in RedGroup(sim, "Pair " + i, b.id).Ships)
                    h.CastAdded = true;
            Rounds(sim, Rhythm.Of(sim.State).BackHours + 2);
            Assert.True(Here(sim, b) == (main ? 3 : 1), $"{b.id}: {Here(sim, b)} kept (main {main})");
        }

        CampaignSim stock = EastAsia();
        SideAiState ai = Ai(stock);
        stock.State.LanesRed = id => false;
        BaseDefinition camRanh = stock.State.Base("cam_ranh");
        Empty(stock, camRanh);
        Assert.True(!Cast.Starved(stock.State, camRanh), "(Cam Ranh supplied)");
        double back = Rhythm.Of(stock.State).BackHours;
        var templates = new List<GroupTemplateDefinition>();
        var due = new List<DateTime>();
        // (Long enough for three a Back period even where a group of red's leaving its region on a day holds the home stock that day.)
        for (double h = 0; h < 8 * back; h += 0.5)
        {
            Later(stock, 0.5);
            foreach (Arrival a in ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Home && a.PortId == camRanh.id && a.GroupId == 0).ToList())
            {
                templates.Add(GroupTemplates.ById(stock.State, a.TemplateId));
                due.Add(stock.State.Now);
                Assert.True(stock.AI.Cast.Place(a) is TaskForce placed && placed.PortId == camRanh.id, $"(placed in Cam Ranh: {a.TemplateId})");
            }
        }
        string Got() => string.Join(", ", templates.Select((t, i) => $"{due[i]:dd HH:mm} {t.id} ({t.kind}{(t.coastal ? ", coastal" : "")})"));
        Assert.True(templates.Count == 3 && Here(stock, camRanh) == 3, $"restocked to three, then no more: {Got()}");
        Assert.True(Rhythm.PatrolTemplate(templates[0]), $"the first patrol or coastal craft: {Got()}");
        Assert.True(templates.Skip(1).All(t => !Rhythm.PatrolTemplate(t) && !RhythmOf(stock).CapitalTemplate(t) && t.kind != "submarine"), $"the second and third surface groups, not patrol craft, never capital: {Got()}");
        for (int i = 1; i < due.Count; i++)
            Assert.True((due[i] - due[i - 1]).TotalHours >= back - 1e-6, $"one a Back period: {Got()}");
    }

    // (1.0.1 package 5) A naval base of red's emptied while its own group (sailed from it) is out at
    // sea 300 nm off: not empty for the refill (no EmptySince, no home stock decided); that group gone, empty again.
    public static void ARefillWaitsWhileThePortsOwnGroupIsAtSea()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        NoneOfHisInPort(sim);
        BaseDefinition b = PlainPort(sim, 400).Port;
        sim.State.LanesRed = id => false;
        Assert.True(!Cast.Starved(sim.State, b), $"({b.id} supplied)");
        GeoPoint port = sim.State.Position(b);
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null && (t.PortId == b.id || t.AtSea && GeoPoint.DistanceNm(t.Position, port) <= Rhythm.HomeStockNm));
        TaskForce away = RedGroup(sim, "Away", b.id);
        sim.Orders.Sortie(away);
        away.Position = Open(sim, port, 300);
        away.Route.Clear();
        away.LeavingPortUntil = default;
        Assert.True(away.AtSea && away.SailedFrom == b.id && GeoPoint.DistanceNm(away.Position, port) > Rhythm.HomeStockNm, $"(its group out at sea from {away.SailedFrom})");
        Later(sim, 0.5);
        Assert.True(!ai.Rhythm.EmptySince.ContainsKey(b.id) && !ai.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Home && a.PortId == b.id),
                    "its own group at sea: not empty for the refill");
        sim.State.TaskForces.Remove(away);
        Later(sim, 0.5);
        Assert.True(ai.Rhythm.EmptySince.ContainsKey(b.id), "its group gone: empty since now");
    }

    // (1.0.1 package 5: small groups only, one small group) A plain naval base of red's (keeps one)
    // with a big idle group (five Krivaks) and a small one (a pair): only the pair is its floor (the guard keeps it, not the big one); a Back
    // period on, the big one has left and the pair is still there.
    public static void ABigIdleGroupLeavesWhileTheSmallFloorStays()
    {
        CampaignSim sim = EastAsia();
        NoneOfHisInPort(sim);
        BaseDefinition b = PlainPort(sim, 400).Port;
        GeoPoint port = sim.State.Position(b);
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.Convoy == null && (t.PortId == b.id || t.AtSea && GeoPoint.DistanceNm(t.Position, port) <= Rhythm.HomeStockNm));
        TaskForce big = RedGroup(sim, "Big", b.id, count: 5), small = RedGroup(sim, "Small", b.id);
        foreach (Hull h in big.Ships.Concat(small.Ships))
            h.CastAdded = true;
        Rhythm.HomeStockGuard guard = Rhythm.HomeStockOf(sim.State, sim.Invasions, Red);
        Assert.True(guard != null && guard.Keeps(small) && !guard.Keeps(big), "the pair its floor, the big group not");
        Rounds(sim, Rhythm.Of(sim.State).BackHours + 2);
        Assert.True(!sim.State.TaskForces.Contains(big) && sim.State.TaskForces.Contains(small) && small.PortId == b.id,
                    $"the big group left ({sim.AI.Cast.RemoveRefusal(big)}), the pair stays");
    }

    // ((K2: the peak follows the player) A peak planned for Midway's region; before its due time she sails to another region:
    // at its due time it is aimed where she is then, and its arrivals are decided for that region. With nothing of his at sea at its due time it
    // is put off a day and does not use up the week (not counted, no rest after it). Its "aim at the due time" crosses a save and load.
    // ((P7 fix, K2 kept for an unwarned peak: only a warned push's sea area is fixed) Unwarned: she sails only after its 12-hour
    // mark, and at its due time it is still aimed where she is then. Warned (rework P7, B1): aimed 12 hours before its due time, where she is
    // then; it begins at its due time.)
    public static void AMissedPeakFollowsHim()
    {
        foreach (bool warned in new[] { false, true })
        foreach (bool sails in new[] { true, false })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            var (region, at) = RedWaters(sim);
            SectorMap map = sim.State.Sectors;
            string other = map.SectorIds.First(r => r != region && sim.AI.Cast.OwnWaters(Red, r) && sim.Orders.Nav.IsOpenWater(map.Labels[map.Index(r)], NavGrid.OpenWaterDepthM));
            GeoPoint there = map.Labels[map.Index(other)];
            AtSea(sim, "CVBG Midway", at);
            Busy(sim);
            sim.State.Now = sim.State.Definition.start.AddDays(5);
            // ((Rework P7, B1, B2) Due 22 h on: a warned peak due within 12 h is aimed when planned, so the lull's peak is put further out.)
            ai.Rhythm.LastBattle = sim.State.Now.AddHours(-50);
            RollPeakWarned(sim, warned);
            Round(sim);
            Peak peak = ai.Rhythm.Peak;
            Assert.True(peak != null && peak.Warned == warned && peak.Region == region && peak.AimAtDue && peak.Due > sim.State.Now, $"(planned ahead in her region: {peak?.Region}, due {peak?.Due:HH:mm})");
            string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
            CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null && loaded.AiSides[Red].Rhythm.Peak is Peak kept && kept.AimAtDue && kept.Region == region && kept.Due == peak.Due,
                        $"(its aim at the due time kept across a save and load: {refused})");
            DateTime due = peak.Due;
            if (!warned)
            {
                // (Its 12-hour mark passes with her still in its region: nothing aimed yet.)
                sim.State.Now = due.AddHours(-Rhythm.WarnAheadHours);
                Round(sim);
                Assert.True(peak.AimAtDue && peak.AimedAt == default && peak.Region == region, "unwarned: not aimed at its 12-hour mark");
                sim.State.Now = due.AddHours(-1);
                Round(sim);
                if (sails)
                    AtSea(sim, "CVBG Midway", there);
                else
                    AllHome(sim);
                sim.State.Now = due;
                Round(sim);
                if (sails)
                {
                    Assert.True(peak.Region == other && !peak.AimAtDue && Rhythm.PeakOn(sim.State, ai, other) && !Rhythm.PeakOn(sim.State, ai, region),
                                $"at its due time aimed where she is now ({peak.Region}, she is in {other})");
                    Later(sim, 0.5);
                    List<Arrival> unwarnedArrivals = ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Peak).ToList();
                    Assert.True(unwarnedArrivals.Count > 0 && unwarnedArrivals.All(a => a.Region == other), $"its arrivals for her region now: {string.Join(", ", unwarnedArrivals.Select(a => a.Region))}");
                    continue;
                }
                Assert.True(ai.Rhythm.Peak == peak && peak.AimAtDue && peak.Due == sim.State.Now.AddDays(1) && peak.PutOff == 1 && Rhythm.PeakUnderWay(sim.State, ai) == null,
                            $"nothing of his at sea: put off a day ({peak.Due:dd HH:mm}, put off {peak.PutOff})");
                Assert.True(ai.Rhythm.Peaks == 0 && ai.Rhythm.LastPeakDue == default && !ai.Rhythm.QuietUntil.ContainsKey(region), "the week not used up: not counted, no rest, no quiet");
                Rounds(sim, 6);
                Assert.True(!ai.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Peak), "no peak arrivals meanwhile");
                continue;
            }
            if (sails)
                AtSea(sim, "CVBG Midway", there);
            else
                AllHome(sim);
            sim.State.Now = due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            if (sails)
            {
                Assert.True(peak.Region == other && !peak.AimAtDue && peak.Due == due, $"12 h before its due time aimed where she is now ({peak.Region}, she is in {other})");
                sim.State.Now = due;
                Round(sim);
                Assert.True(peak.Region == other && Rhythm.PeakOn(sim.State, ai, other) && !Rhythm.PeakOn(sim.State, ai, region),
                            $"at its due time under way where she is ({peak.Region}, she is in {other})");
                Later(sim, 0.5);
                List<Arrival> arrivals = ai.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Peak).ToList();
                Assert.True(arrivals.Count > 0 && arrivals.All(a => a.Region == other), $"its arrivals for her region now: {string.Join(", ", arrivals.Select(a => a.Region))}");
                continue;
            }
            Assert.True(ai.Rhythm.Peak == peak && peak.AimAtDue && peak.Due == due.AddDays(1) && peak.PutOff == 1 && Rhythm.PeakUnderWay(sim.State, ai) == null,
                        $"nothing of his at sea: put off a day ({peak.Due:dd HH:mm}, put off {peak.PutOff})");
            Assert.True(ai.Rhythm.Peaks == 0 && ai.Rhythm.LastPeakDue == default && !ai.Rhythm.QuietUntil.ContainsKey(region), "the week not used up: not counted, no rest, no quiet");
            Rounds(sim, 6);
            Assert.True(!ai.Arrivals.Any(a => a.Purpose == ArrivalPurpose.Peak), "no peak arrivals meanwhile");
        }
    }

    // ((K4: per region and Back period up to three arrivals for the share, each fitted to a different
    // group of his, until the region's share is met) Five frigate groups of his of about 20 in one region, nothing of red's in reach: three
    // arrivals in one Back period, each at a different group, none over its group's own top; one group alone draws one a Back period.
    // ((1.0.1, game master takeover: fewer arrivals per area) Two a Back period now (Rhythm.MostEverydayArrivals).)
    // ((1.0.4, the statistics study's tuning) One now, on every difficulty: five groups of his
    // or one, one arrival in the period, at one of them.)
    public static void OneArrivalARegionAtOneOfHisGroups()
    {
        foreach (int count in new[] { 5, 1 })
        {
            CampaignSim sim = EastAsia();
            SideAiState ai = Ai(sim);
            var (region, at) = RedWaters(sim);
            List<TaskForce> frigates = Escorts(sim, at, count, 20);
            Busy(sim);
            double back = Rhythm.Of(sim.State).BackHours;
            Rounds(sim, back - 1);
            List<Arrival> arrivals = ai.Arrivals.Where(a => a.Region == region && a.Purpose == ArrivalPurpose.Everyday).ToList();
            string Got() => string.Join(", ", arrivals.Select(a => $"{a.Decided:HH:mm} {a.TemplateId} {sim.AI.Cast.StrengthOf(a.Classes):0} at {sim.State.Mover(a.TargetId)?.Name}"));
            Assert.True(arrivals.Count == Math.Min(count, Rhythm.MostEverydayArrivals) && Rhythm.MostEverydayArrivals == 1, $"{count} of his: {arrivals.Count} in a Back period ({Got()})");
            Assert.True(arrivals.Select(a => a.TargetId).Distinct().Count() == arrivals.Count && arrivals.All(a => frigates.Any(f => f.Id == a.TargetId)), $"each at a different one of his ({Got()})");
            double high = Rhythm.Of(sim.State).High;
            foreach (Arrival a in arrivals)
                Assert.True(sim.AI.Cast.StrengthOf(a.Classes) <= high * Strength(sim, (TaskForce)sim.State.Mover(a.TargetId)) + 1e-6, $"none over its group's own top ({Got()})");
        }
    }

    // ((Never two or three groups placed on the same sea point or in the same port at the same minute) Five
    // frigate groups of his close together: the three arrivals decided at one plan take three different places, and the second and third are
    // due a seeded half hour to two hours after the one before. ((1.0.1, game master takeover: fewer arrivals per area)
    // Two a Back period now (Rhythm.MostEverydayArrivals): the two decided at one plan, apart.)
    public static void ArrivalsOfOnePlanArriveApart()
    {
        CampaignSim sim = EastAsia();
        SideAiState ai = Ai(sim);
        var (region, at) = RedWaters(sim);
        Escorts(sim, at, 5, 20);
        Busy(sim);
        double back = Rhythm.Of(sim.State).BackHours;
        List<Arrival> arrivals = null;
        for (double h = 0; h < back && arrivals == null; h += 0.5)
        {
            Later(sim, 0.5);
            List<Arrival> now = ai.Arrivals.Where(a => a.Region == region && a.Purpose == ArrivalPurpose.Everyday && a.Decided == sim.State.Now).ToList();
            if (now.Count > 0)
                arrivals = now;
        }
        string Got() => arrivals == null ? "none" : string.Join(", ", arrivals.Select(a => $"#{a.Id} due {a.Due:HH:mm} at {a.PortId ?? a.At?.ToString()}"));
        Assert.True(arrivals != null && arrivals.Count == Rhythm.MostEverydayArrivals, $"{Rhythm.MostEverydayArrivals} decided at one plan ({Got()})");
        Assert.True(arrivals.Select(a => a.Due).Distinct().Count() == arrivals.Count && arrivals[0].Due == arrivals[0].Decided, $"different due times, the first now ({Got()})");
        for (int i = 1; i < arrivals.Count; i++)
        {
            double gap = (arrivals[i].Due - arrivals[i - 1].Due).TotalHours;
            Assert.True(gap >= Rhythm.EverydayGapHours.Least - 1e-9 && gap <= Rhythm.EverydayGapHours.Most + 1e-9, $"each {Rhythm.EverydayGapHours.Least}-{Rhythm.EverydayGapHours.Most} h after the one before ({Got()})");
        }
        bool Same(Arrival a, Arrival b) => a.PortId != null ? a.PortId == b.PortId : b.PortId == null && a.At is GeoPoint p && b.At is GeoPoint q && GeoPoint.DistanceNm(p, q) < 1;
        Assert.True(!arrivals.Any(a => arrivals.Any(b => b != a && Same(a, b))), $"different places ({Got()})");
    }

    // ((K5: the everyday share (what is sent and what arrives) goes at his own command first, never
    // past the band's top for its strength, then at the allies' groups) In Career his own task force at sea among three stronger allied frigate
    // groups: the first everyday arrival is drawn against him, under his own top; and what red has in reach is sent at him too.
    public static void CareerHisCommandFirst()
    {
        foreach (bool busy in new[] { true, false })
        {
            CampaignSim sim = EastAsia(mode: CampaignMode.Career);
            SideAiState ai = Ai(sim);
            TaskForce mine = Group(sim, "Escort Flotilla 1");
            Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(mine.Id), tell: false) == null, "(his post: a task force)");
            var (region, at) = RedWaters(sim, depotNm: Commander.DepotThreatNm);
            AtSea(sim, mine.Name, at);
            double his = Strength(sim, mine);
            List<TaskForce> allies = Escorts(sim, GeoPoint.Offset(at, 180, 20), 3, his * 1.5, Warships.Where(n => n != mine.Name));
            Assert.True(allies.All(t => Strength(sim, t) > his), "(the allies stronger than his group)");
            double high = Rhythm.Of(sim.State).High;
            if (busy)
            {
                Busy(sim);
                Later(sim, 0.5);
                Later(sim, 0.5);
                List<Arrival> arrivals = ai.Arrivals.Where(a => a.Region == region && a.Purpose == ArrivalPurpose.Everyday).ToList();
                string Got() => string.Join(", ", arrivals.Select(a => $"{sim.State.Mover(a.TargetId)?.Name} {sim.AI.Cast.StrengthOf(a.Classes):0}"));
                Assert.True(arrivals.Count > 0 && arrivals[0].TargetId == mine.Id && sim.AI.Cast.StrengthOf(arrivals[0].Classes) <= high * his + 1e-6,
                            $"the first arrival at his command, under his own top: {Got()}");
                // ((Then the allies) A later arrival of the same Back period (K4) at an allied group.)
                // ((1.0.4, the statistics study's tuning) One arrival a region in 24 hours now: the period's one is his, none follows at the
                // allies in it.)
                Assert.True(arrivals.Count == 1, $"the period's one arrival, at his command: {Got()}");
                continue;
            }
            // (Red's free surface groups that fit under his own top brought within reach, 120 nm off: two Krivak pairs and the like.)
            RedGroup(sim, "Pair A", "vladivostok");
            RedGroup(sim, "Pair B", "vladivostok");
            List<TaskForce> fit = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                                  && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni) && Strength(sim, t) <= high * his)
                .OrderBy(t => t.Id).Take(3).ToList();
            Assert.True(fit.Count > 0, $"(a red group under his own top {high * his})");
            foreach (TaskForce red in fit)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == red.Id);
                AtSea(sim, red.Name, Open(sim, at, 120));
            }
            ai.NextPlan = sim.State.Now;
            int before = ai.Tasks.Count == 0 ? 0 : ai.Tasks.Max(x => x.Id);
            sim.AI.Update();
            // ((The half that pins K5 here) The first chase the share gives goes at his own group.)
            InterceptTask first = ai.Tasks.OfType<InterceptTask>().Where(x => x.Id > before && fit.Any(f => f.Id == x.MoverId)).OrderBy(x => x.Id).FirstOrDefault();
            Assert.True(first != null && first.TargetId == mine.Id, $"the first chase given goes at his command ({(first == null ? "none" : sim.State.Mover(first.TargetId)?.Name)})");
            Assert.True(SentAt(sim, mine) > 0, "what red has in reach is sent at his command: " + string.Join(" / ", allies.Prepend(mine).Select(f => $"{f.Name}: {WhoAt(sim, f)}")));
            UnderItsOwnTop(sim, mine, "his own group");
        }
    }
}
