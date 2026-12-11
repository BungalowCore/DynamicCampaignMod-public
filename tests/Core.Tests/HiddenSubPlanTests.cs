using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework P5, package B, B1-B6) The decision on the plan for the surprise submarine of package A, on East
// Asia 1985 as the mod ships it (and Red Tide for its blue side): when and for whom it runs, his task forces that can meet one, submarine waters
// (bases, the straits the map names, his lanes), the day's seeded roll by difficulty, the meeting with the fleet's one every 7 days, which boat.
internal static class HiddenSubPlanTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    // East Asia, red taken over, blue home, red's plans held (the decision run by hand: HiddenSubs.Run).
    private static CampaignSim World(Difficulty difficulty = Difficulty.Normal, CampaignMode mode = CampaignMode.TheatreCommander)
    {
        CampaignSim sim = RhythmTests.EastAsia(difficulty, mode);
        if (sim.State.Now.TimeOfDay > TimeSpan.FromHours(20))
            sim.State.Now = sim.State.Now.Date.AddDays(1).AddHours(1);
        Ai(sim).NextPlan = DateTime.MaxValue;
        Ai(sim).NextReact = DateTime.MaxValue;
        return sim;
    }

    private static GeoPoint BaseAt(CampaignSim sim, string id) => sim.State.Position(sim.State.Base(id));

    // Open water 150 nm from every red group at sea and 120 nm from every base, where `fit` holds.
    private static GeoPoint Spot(CampaignSim sim, Func<GeoPoint, bool> fit)
    {
        CampaignState state = sim.State;
        NavGrid nav = sim.Orders.Nav;
        List<GeoPoint> red = state.TaskForces.Where(t => t.SideId == Red && t.AtSea).Select(t => t.Position).ToList();
        List<GeoPoint> bases = state.Definition.bases.Select(b => state.Position(b)).ToList();
        for (int lat = 10; lat <= 50; lat++)
            for (int lon = 110; lon <= 175; lon++)
            {
                var at = new GeoPoint(lat, lon);
                if (nav.IsOpenWater(at, NavGrid.OpenWaterDepthM) && red.All(p => GeoPoint.DistanceNm(p, at) >= 150) && bases.All(b => GeoPoint.DistanceNm(b, at) >= 120) && fit(at))
                    return at;
            }
        throw new InvalidOperationException("no spot");
    }

    // His group `name` at sea at `at` on a 300 nm course through open water.
    private static TaskForce Sail(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce his = RhythmTests.AtSea(sim, name, at);
        for (int bearing = 0; bearing < 360; bearing += 30)
        {
            GeoPoint end = GeoPoint.Offset(at, bearing, 300);
            if (sim.Orders.Nav.IsOpenWater(end, NavGrid.OpenWaterDepthM) && sim.Orders.SetCourse(his, end, append: false, enterPort: false) == null && his.Route.Count > 0)
                return his;
        }
        throw new InvalidOperationException($"no course for {name} at {at}");
    }

    // In the base waters of red's (150-250 nm from its nearest naval base).
    private static bool BaseWaters(CampaignSim sim, GeoPoint at) =>
        sim.HiddenSubs.WatersAt(Red, Blue, at) is HiddenSubs.Waters w && w.Kind == HiddenSubs.BaseWaters && w.StraitNm >= 150 && w.StraitNm <= 250;

    // DESRON 15 sailing in red's base waters, free to meet one.
    private static (CampaignSim Sim, TaskForce His) Scene(Difficulty difficulty = Difficulty.Normal, CampaignMode mode = CampaignMode.TheatreCommander)
    {
        CampaignSim sim = World(difficulty, mode);
        TaskForce his = Sail(sim, "DESRON 15", Spot(sim, p => BaseWaters(sim, p)));
        Assert.True(sim.HiddenSubs.Refused(his, Ai(sim), out _) == null, $"(he can meet one: {sim.HiddenSubs.Refused(his, Ai(sim), out _)})");
        return (sim, his);
    }

    // A hit of today for `his`, due at `dueAt` (the roll made by hand).
    private static HiddenSub DueHit(CampaignSim sim, TaskForce his, DateTime dueAt)
    {
        HiddenSub h = HiddenSubs.RecordFor(sim.State, his, 0, 0, Enumerable.Empty<string>(), null, null);
        h.Hit = true;
        h.DueAt = dueAt;
        Ai(sim).Rhythm.HiddenSubs.Add(h);
        return h;
    }

    private static string Refused(CampaignSim sim, TaskForce his) => sim.HiddenSubs.Refused(his, Ai(sim), out _);

    // --- B3: submarine waters ------------------------------------------------------------------------------------------------------------------

    // (Rule 6: every strait the map names counts) 150 nm off Vladivostok: base waters; the Tsugaru Strait (400 nm and more from
    // red's naval bases): a strait, near; Bass Strait: a strait, far (beyond FarStraitNm of red's nearest naval base); a point on his lanes
    // 600 nm and more from red's naval bases: his lane; open Pacific far from both: none.
    public static void SubmarineWatersAreBasesLanesAndStraits()
    {
        CampaignSim sim = World();
        HiddenSubs subs = sim.HiddenSubs;
        GeoPoint vlad = GeoPoint.Offset(BaseAt(sim, "vladivostok"), 180, 150);
        Assert.True(subs.WatersAt(Red, Blue, vlad)?.Kind == HiddenSubs.BaseWaters, $"off Vladivostok: base ({subs.WatersAt(Red, Blue, vlad)?.Kind})");
        HiddenSubs.Waters? tsugaru = subs.WatersAt(Red, Blue, new GeoPoint(41.5, 140.7));
        Assert.True(tsugaru?.Kind == HiddenSubs.StraitWaters && tsugaru.Value.StraitNm < HiddenSubs.FarStraitNm, $"the Tsugaru Strait: a near strait ({tsugaru?.Kind}, {tsugaru?.StraitNm:0} nm)");
        HiddenSubs.Waters? bass = subs.WatersAt(Red, Blue, new GeoPoint(-39.55, 146.0));
        Assert.True(bass?.Kind == HiddenSubs.StraitWaters && bass.Value.StraitNm > HiddenSubs.FarStraitNm, $"Bass Strait: a far strait ({bass?.Kind}, {bass?.StraitNm:0} nm)");
        List<GeoPoint> redBases = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red).Select(b => sim.State.Position(b)).ToList();
        bool Far(GeoPoint p, double nm) => redBases.All(b => GeoPoint.DistanceNm(b, p) > nm) && subs.WatersAt(Red, Blue, p)?.Kind != HiddenSubs.StraitWaters;
        GeoPoint? lane = null, open = null;
        for (int lat = -40; lat <= 55 && (lane == null || open == null); lat += 2)
            for (int lon = 120; lon <= 205 && (lane == null || open == null); lon += 2)
            {
                var p = new GeoPoint(lat, lon);
                if (!sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) || !Far(p, 600))
                    continue;
                if (lane == null && sim.Lanes.Network.Nearest(Blue, p, 10) != null)
                    lane = p;
                else if (open == null && sim.Lanes.Network.Nearest(Blue, p, 300) == null)
                    open = p;
            }
        Assert.True(lane != null && open != null, "(a point on his lanes far out, and open Pacific)");
        Assert.True(subs.WatersAt(Red, Blue, lane.Value)?.Kind == HiddenSubs.LaneWaters, $"on his lane far out ({lane}): lane ({subs.WatersAt(Red, Blue, lane.Value)?.Kind})");
        Assert.True(subs.WatersAt(Red, Blue, open.Value) == null, $"open Pacific ({open}): none ({subs.WatersAt(Red, Blue, open.Value)?.Kind})");
    }

    // --- B6: which boat --------------------------------------------------------------------------------------------------------------------------

    private static bool Attack(string unit) => (unit.Contains("_ss_") || unit.Contains("_ssn_")) && !unit.Contains("_ssg") && !unit.Contains("_ssbn");

    private static bool Nuclear(CampaignSim sim, string unit) => sim.Catalog.Ship(unit)?.Nuclear == true;

    // (Rule 8) East Asia: off Vladivostok and in the Tsugaru Strait a Soviet diesel; off Qingdao a Chinese attack boat, never the Wuhan (a missile
    // boat in a patrol template); on his lane far out a nuclear attack boat. Red Tide (blue the game master's): off Maizuru a Japanese diesel.
    public static void TheHiddenBoatIsAnAttackBoatOfTheNearestNation()
    {
        CampaignSim sim = World();
        HiddenSubs subs = sim.HiddenSubs;
        string Show(List<(string Unit, double Weight, string Nation)> boats) => string.Join(", ", boats.Select(b => $"{b.Unit} {b.Nation} {b.Weight}"));
        foreach (var (what, at) in new[] { ("off Vladivostok", GeoPoint.Offset(BaseAt(sim, "vladivostok"), 180, 150)), ("in the Tsugaru Strait", new GeoPoint(41.5, 140.7)) })
        {
            var boats = subs.Boats(Red, at, subs.WatersAt(Red, Blue, at).Value);
            Assert.True(boats.Count > 0 && boats.All(b => b.Nation == "Soviet" && Attack(b.Unit) && !Nuclear(sim, b.Unit)), $"{what}: a Soviet diesel ({Show(boats)})");
        }
        GeoPoint qingdao = GeoPoint.Offset(BaseAt(sim, "qingdao"), 120, 100);
        var chinese = subs.Boats(Red, qingdao, subs.WatersAt(Red, Blue, qingdao).Value);
        Assert.True(chinese.Count > 0 && chinese.All(b => b.Nation == "China" && Attack(b.Unit) && !b.Unit.Contains("wuhan")), $"off Qingdao: a Chinese attack boat, never the Wuhan ({Show(chinese)})");
        var lane = subs.Boats(Red, new GeoPoint(30, 170), new HiddenSubs.Waters(HiddenSubs.LaneWaters, 2000));
        Assert.True(lane.Count > 0 && lane.All(b => Attack(b.Unit) && Nuclear(sim, b.Unit)), $"on his lane far out: a nuclear attack boat ({Show(lane)})");

        CampaignSim tide = GameMasterWorlds.Start("pacific_1985_red_tide", Red);
        GeoPoint maizuru = GeoPoint.Offset(tide.State.Position(tide.State.Base("maizuru")), 0, 100);
        var japanese = tide.HiddenSubs.Boats(Blue, maizuru, tide.HiddenSubs.WatersAt(Blue, Red, maizuru).Value);
        Assert.True(japanese.Count > 0 && japanese.All(b => b.Nation == "Japan" && Attack(b.Unit) && !tide.Catalog.Ship(b.Unit).Nuclear), $"Red Tide off Maizuru: a Japanese diesel ({Show(japanese)})");
    }

    // (All straits, a nuclear boat far out) In Bass Strait, beyond FarStraitNm of red's nearest naval base: a nuclear attack boat; with red's
    // nuclear boats struck from its templates: its diesel.
    public static void AFarStraitGetsANuclearBoat()
    {
        CampaignSim sim = World();
        var bass = new GeoPoint(-39.55, 146.0);
        HiddenSubs.Waters waters = sim.HiddenSubs.WatersAt(Red, Blue, bass).Value;
        var boats = sim.HiddenSubs.Boats(Red, bass, waters);
        Assert.True(boats.Count > 0 && boats.All(b => Attack(b.Unit) && Nuclear(sim, b.Unit)), $"Bass Strait: a nuclear attack boat ({string.Join(", ", boats.Select(b => b.Unit))})");
        // (The definition is shared by the tests' worlds: struck here, put back after.)
        var kept = new List<(GroupSlotDefinition Slot, string Unit, double Weight)>();
        foreach (GroupTemplateDefinition t in sim.State.Definition.groupTemplates.Where(t => t.side == Red))
            foreach (GroupSlotDefinition slot in t.slots)
                foreach (string unit in slot.classes.Keys.Where(u => Nuclear(sim, u)).ToList())
                {
                    kept.Add((slot, unit, slot.classes[unit]));
                    slot.classes.Remove(unit);
                }
        List<(string Unit, double Weight, string Nation)> diesel;
        try
        {
            diesel = sim.HiddenSubs.Boats(Red, bass, waters);
        }
        finally
        {
            foreach (var k in kept)
                k.Slot.classes[k.Unit] = k.Weight;
        }
        Assert.True(diesel.Count > 0 && diesel.All(b => Attack(b.Unit) && !Nuclear(sim, b.Unit)), $"no nuclear boat on its side: its diesel ({string.Join(", ", diesel.Select(b => b.Unit))})");
    }

    // (B6: "none: the record lapses ('no boat')") Red's submarine templates struck: a hit due on his group is never decided and lapses "no boat".
    public static void ASideWithNoAttackBoatGetsNoHiddenSubmarine()
    {
        var (sim, his) = Scene();
        // (The definition is shared by the tests' worlds: struck here, put back after.)
        List<GroupTemplateDefinition> all = sim.State.Definition.groupTemplates.ToList();
        HiddenSub due = DueHit(sim, his, sim.State.Now);
        try
        {
            sim.State.Definition.groupTemplates.RemoveAll(t => t.side == Red && t.kind == "submarine");
            sim.HiddenSubs.Run(Red, Ai(sim));
        }
        finally
        {
            sim.State.Definition.groupTemplates.Clear();
            sim.State.Definition.groupTemplates.AddRange(all);
        }
        Assert.True(Ai(sim).Rhythm.HiddenSubDue == null && due.DecidedAt == default && due.Why == "no boat", $"none: lapsed ({due.Why})");
    }

    // --- B4: the day's roll ----------------------------------------------------------------------------------------------------------------------

    // (Rule 5: "Easy 1 in 6, Normal 1 in 4, Hard 1 in 3") The table holds exactly those; the roll a plan makes is the seeded one (game, side, lead
    // hull, day), saved hit or not; over 2,000 seeded task-force days each difficulty's share lands within 0.02.
    public static void TheHiddenSubmarineShareFollowsTheDifficulty()
    {
        double[] want = { 1.0 / 6, 1.0 / 4, 1.0 / 3 };
        for (int d = 0; d < 3; d++)
            Assert.True(Rhythm.Table[d].HiddenSub == want[d], $"{(Difficulty)d}: {Rhythm.Table[d].HiddenSub} ({want[d]})");
        foreach (Difficulty difficulty in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            var (sim, his) = Scene(difficulty);
            sim.HiddenSubs.Run(Red, Ai(sim));
            HiddenSub rolled = Ai(sim).Rhythm.HiddenSubs.SingleOrDefault(h => h.Falls(his));
            double share = Rhythm.Of(sim.State).HiddenSub;
            bool hit = HiddenSubs.DayRoll(sim.State, Red, his.Ships[0].Id, share, out DateTime dueAt);
            Assert.True(rolled != null && rolled.Hit == hit && rolled.DueAt == dueAt && rolled.Day == sim.State.Now.Date, $"{difficulty}: the plan's roll is the seeded one, saved ({rolled?.Hit} / {hit})");
            Assert.True(!hit || dueAt >= sim.State.Now && dueAt < sim.State.Now.Date.AddDays(1), $"{difficulty}: due between now and midnight ({dueAt})");
            int hits = 0;
            for (int i = 0; i < 2000; i++)
            {
                sim.State.Now = sim.State.Now.Date.AddDays(i % 50).AddHours(1);
                if (HiddenSubs.DayRoll(sim.State, Red, 1000 + i / 50, share, out _))
                    hits++;
            }
            Assert.True(Math.Abs(hits / 2000.0 - share) <= 0.02, $"{difficulty}: {hits / 2000.0:0.000} of 2,000 days ({share:0.000})");
        }
    }

    // ((1.0.1 package 7: the surprise subs are left alone, they are already rare) The far-sea rule never scales it: with the rule on,
    // the plan's roll at his task force is the seeded one at the difficulty's whole share.
    public static void TheSurpriseSubmarineIsNotScaledFarOut()
    {
        var (sim, his) = Scene(Difficulty.Normal);
        sim.State.NoFarSea = false;
        double share = Rhythm.Of(sim.State).HiddenSub;
        sim.HiddenSubs.Run(Red, Ai(sim));
        HiddenSub rolled = Ai(sim).Rhythm.HiddenSubs.SingleOrDefault(h => h.Falls(his));
        bool hit = HiddenSubs.DayRoll(sim.State, Red, his.Ships[0].Id, share, out _);
        Assert.True(rolled != null && rolled.Hit == hit, $"the plan's roll at the whole share ({rolled?.Hit} / {hit}), far factor there {Rhythm.FarAt(sim.State, Red, his.Position):0.00}");
    }

    // --- B5: the meeting -------------------------------------------------------------------------------------------------------------------------

    // (One a week at most: a rolling 7 days since the side's last one) Three task forces of his hit and due at one plan: one boat
    // decided (the earliest due). One met on day 0 at 23:50: on day 7 at 23:40 none (and no roll), from day 7 at 23:50 one again.
    public static void OneHiddenSubmarineEverySevenDaysAcrossHisFleet()
    {
        var (sim, desron) = Scene();
        CampaignState state = sim.State;
        RhythmState r = Ai(sim).Rhythm;
        var groups = new List<TaskForce> { desron };
        foreach (string name in new[] { "CVBG Midway", "Pearl Harbor Surface Action Group" })
        {
            GeoPoint near = new[] { 30, 60, 90, 120, 150 }.SelectMany(nm => new[] { 0, 90, 180, 270 }.Select(b => GeoPoint.Offset(desron.Position, b, nm)))
                .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && groups.All(g => GeoPoint.DistanceNm(g.Position, p) >= 25) && BaseWaters(sim, p));
            groups.Add(Sail(sim, name, near));
        }
        Assert.True(groups.All(g => Refused(sim, g) == null), $"(all three can meet one: {string.Join(", ", groups.Select(g => Refused(sim, g)))})");
        state.Now = state.Now.Date.AddHours(23).AddMinutes(50);
        List<HiddenSub> hits = groups.Select((g, i) => DueHit(sim, g, state.Now.AddMinutes(-10 * (i + 1)))).ToList();
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(r.HiddenSubDue == hits[2].KeyOf() && hits.Count(h => h.DecidedAt != default) == 1,
                    $"one boat, the earliest due ({r.HiddenSubDue}; {string.Join(", ", hits.Select(h => h.Held ?? h.Why))})");
        // (Met at 23:50 on day 0: the boat's contact over.)
        hits[2].MetAt = state.Now;
        r.HiddenSubDue = null;
        DateTime day0 = state.Now;
        state.Now = day0.AddDays(7).AddMinutes(-10);
        int records = r.HiddenSubs.Count;
        HiddenSub later = DueHit(sim, desron, state.Now);
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(r.HiddenSubDue == null && later.DecidedAt == default && later.Held == "fleet gap" && r.HiddenSubs.Count == records + 1,
                    $"day 7 at 23:40: none, no roll ({r.HiddenSubDue}, {later.Held}, {r.HiddenSubs.Count - records} records)");
        state.Now = day0.AddDays(7);
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(r.HiddenSubDue == later.KeyOf() && later.DecidedAt == state.Now, $"day 7 at 23:50: one again ({r.HiddenSubDue}, {later.Held})");
    }

    // (A rolling 7 days, and every roll saved) The 7 days hold across a save: a boat met on day 0 at 23:50, saved
    // and loaded; on the loaded game a hit due on day 7 at 23:49 is held ("fleet gap"), at 23:50 it is decided.
    public static void TheSevenDaysHoldAcrossASave()
    {
        var (sim, his) = Scene();
        CampaignState state = sim.State;
        state.Now = state.Now.Date.AddHours(23).AddMinutes(50);
        HiddenSub met = HiddenSubs.RecordFor(state, his, 20, 0, new[] { "x" }, null, null);
        met.Hit = true;
        met.MetAt = state.Now;
        Ai(sim).Rhythm.HiddenSubs.Add(met);
        DateTime day0 = state.Now;
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id }), state.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        RhythmState r = Ai(again).Rhythm;
        TaskForce twin = loaded.TaskForces.Single(t => t.Id == his.Id);
        Assert.True(r.HiddenSubs.Any(h => h.MetAt == day0), "(the met record crossed the save)");
        loaded.Now = day0.AddDays(7).AddMinutes(-1);
        HiddenSub later = DueHit(again, twin, loaded.Now);
        again.HiddenSubs.Run(Red, Ai(again));
        Assert.True(r.HiddenSubDue == null && later.DecidedAt == default && later.Held == "fleet gap", $"day 7 at 23:49 after the load: none ({r.HiddenSubDue}, {later.Held})");
        loaded.Now = day0.AddDays(7);
        again.HiddenSubs.Run(Red, Ai(again));
        Assert.True(r.HiddenSubDue == later.KeyOf() && later.DecidedAt == loaded.Now, $"day 7 at 23:50 after the load: one ({r.HiddenSubDue}, {later.Held})");
    }

    // (B4: a hit is due at or before the day's last plan, so a plan of its day can always decide it) 2,000 hits rolled at
    // midnight: each due by 23:30; one rolled at 23:45: due at once.
    public static void AHitIsAlwaysDueByTheDaysLastPlan()
    {
        var (sim, his) = Scene();
        CampaignState state = sim.State;
        DateTime last = state.Now.Date.AddDays(1).AddHours(-CampaignAI.PlanEveryHours);
        state.Now = state.Now.Date;
        var late = new List<string>();
        for (int hull = 1; hull <= 2000; hull++)
            if (HiddenSubs.DayRoll(state, Red, hull, 1, out DateTime due) && (due > last || due < state.Now))
                late.Add($"{hull}: {due:HH:mm}");
        Assert.True(late.Count == 0, $"due by the day's last plan: {late.Count} later ({string.Join(", ", late.Take(5))})");
        state.Now = state.Now.AddHours(23).AddMinutes(45);
        Assert.True(HiddenSubs.DayRoll(state, Red, 7, 1, out DateTime now) && now == state.Now, $"rolled after the last plan: due now ({now:HH:mm})");
    }

    // (The 4-day seam with P4's submarine ahead holds both ways) P4's submarine set ahead of him 3 days ago: none; 5 days ago: one. And
    // the reverse: a surprise submarine met by him 3 days ago bars P4's submarine (SubmarineBarred), 5 days ago no longer.
    public static void NoHiddenSubmarineInsideFourDaysOfPFoursSubmarine()
    {
        var (sim, his) = Scene();
        SideAiState ai = Ai(sim);
        var ambush = new Ambush { Id = 1, TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, Sub = true, SetAt = sim.State.Now.AddDays(-3), Until = sim.State.Now.AddDays(-3).AddHours(6) };
        ambush.HullIds.AddRange(his.Ships.Select(h => h.Id));
        ai.Rhythm.Ambushes.Add(ambush);
        Assert.True(Refused(sim, his) == "P4 submarine", $"3 days after P4's submarine: none ({Refused(sim, his)})");
        ambush.SetAt = sim.State.Now.AddDays(-5);
        Assert.True(Refused(sim, his) == null, $"5 days after: one ({Refused(sim, his)})");
        ai.Rhythm.Ambushes.Clear();
        HiddenSub met = HiddenSubs.RecordFor(sim.State, his, 20, 0, new[] { "x" }, null, null);
        met.MetAt = sim.State.Now.AddDays(-3);
        ai.Rhythm.HiddenSubs.Add(met);
        Assert.True(sim.AI.Rhythm.SubmarineBarred(ai.Rhythm, his), "a surprise submarine 3 days ago: no submarine of P4's ahead");
        met.MetAt = sim.State.Now.AddDays(-5);
        Assert.True(!sim.AI.Rhythm.SubmarineBarred(ai.Rhythm, his), "5 days ago: P4's again");
    }

    // (Never on a task force P4 has a move on) A group waiting ahead of him, a timed attack on him, a shadow on him: none; the
    // ambush turned to a chase, the attack over, the shadow gone: one.
    public static void NoHiddenSubmarineOnAGroupP4HasAMoveOn()
    {
        var (sim, his) = Scene();
        SideAiState ai = Ai(sim);
        var ambush = new Ambush { Id = 1, TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, SetAt = sim.State.Now, Until = sim.State.Now.AddHours(6) };
        ai.Rhythm.Ambushes.Add(ambush);
        Assert.True(Refused(sim, his) == "P4 move", $"a group waiting ahead: none ({Refused(sim, his)})");
        ambush.TurnedAt = sim.State.Now;
        Assert.True(Refused(sim, his) == null, $"turned to a chase: one ({Refused(sim, his)})");
        var attack = new TimedAttack { Id = 2, TaskForceId = his.Id, FormedAt = sim.State.Now };
        ai.Rhythm.Attacks.Add(attack);
        Assert.True(Refused(sim, his) == "P4 move", $"a timed attack on him: none ({Refused(sim, his)})");
        attack.Over = sim.State.Now;
        Assert.True(Refused(sim, his) == null, $"the attack over: one ({Refused(sim, his)})");
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0);
        var shadow = new InterceptTask { Id = sim.State.NextId(), MoverId = red.Id, TargetId = his.Id, Since = sim.State.Now, Why = "test", Shadow = true, ShadowUntil = sim.State.Now.AddHours(12) };
        ai.Tasks.Add(shadow);
        Assert.True(Refused(sim, his) == "P4 move", $"a shadow on him: none ({Refused(sim, his)})");
        ai.Tasks.Remove(shadow);
        Assert.True(Refused(sim, his) == null, "the shadow gone: one");
    }

    // (Rule 7: "never a group stopped, in port, in a fight or within the hour after one; never convoys; never his submarine groups") Stopped, in
    // port, a convoy, his submarines, within the hour after a battle: none. ((A landing force is a prime target, rewritten from number
    // 4's "last approach") A landing 40 nm off its target and one 60 nm off: one each.)
    public static void HiddenSubmarinesMeetOnlyGroupsUnderWay()
    {
        var (sim, his) = Scene();
        CampaignState state = sim.State;
        GeoPoint at = his.Position;
        List<RoutePoint> route = his.Route.ToList();
        void Reset()
        {
            his.PortId = null;
            his.Position = at;
            his.Route.Clear();
            his.Route.AddRange(route);
            his.Convoy = null;
            his.Mission = null;
        }
        // (Every case looked at, each one that is wrong named.)
        var failed = new List<string>();
        void Check(string what, TaskForce t, string want)
        {
            string why = Refused(sim, t);
            if (why != want)
                failed.Add($"{what}: {why ?? "one"} (want {want ?? "one"})");
        }
        his.Route.Clear();
        Check("stopped", his, "stopped");
        Reset();
        his.PortId = "yokosuka";
        Check("in port", his, "in port");
        Reset();
        his.Convoy = new Convoy();
        Check("a convoy", his, "a convoy");
        Reset();
        his.LeavingPortAt = his.Position;
        his.LeavingPortUntil = state.Now.AddMinutes(30);
        Check("on its way out of port", his, "leaving port");
        his.LeavingPortUntil = default;
        state.PendingMerge = new PendingMerge { FromId = his.Id, IntoId = 0 };
        Check("held for a merge", his, "merging");
        state.PendingMerge = null;
        TaskForce red = state.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0);
        var pair = new FoughtPair { A = his.Id, B = red.Id, Until = state.Now.AddMinutes(40) };
        state.Fought.Add(pair);
        Check("within the hour after a battle", his, "in a fight");
        state.Fought.Remove(pair);
        Check("under way", his, null);
        TaskForce boats = Sail(sim, "SSN Patrol Sea of Japan", at);
        Check("his submarines", boats, "submarines");
        BaseDefinition target = state.Base("vladivostok");
        foreach (double nm in new[] { 40.0, 60.0 })
        {
            GeoPoint off = Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(state.Position(target), i * 10, nm)).First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
            Sail(sim, his.Name, off);
            his.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = target.id, Point = state.Position(target) };
            Check($"a landing {nm:0} nm off its target", his, null);
        }
        Assert.True(failed.Count == 0, string.Join("; ", failed));
    }

    // (Never in Back's quiet) His region in Back's quiet: none; the quiet over: one.
    public static void NoHiddenSubmarineInBacksQuiet()
    {
        var (sim, his) = Scene();
        string region = Rhythm.RegionKey(sim.State, his.Position);
        Ai(sim).Rhythm.QuietUntil[region] = sim.State.Now.AddHours(2);
        Assert.True(Refused(sim, his) == "quiet", $"in Back's quiet ({Refused(sim, his)})");
        Ai(sim).Rhythm.QuietUntil[region] = sim.State.Now;
        Assert.True(Refused(sim, his) == null, "the quiet over");
    }

    // (Career: his own command's task forces only) Career, his post DESRON 15: DESRON 15 can meet one, CVBG Midway (not his command)
    // can't; in Theatre Commander both can.
    public static void HiddenSubmarinesMeetOnlyHisCommandInCareer()
    {
        CampaignSim sim = World(mode: CampaignMode.Career);
        CommandTree tree = sim.State.Command;
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(RhythmTests.Group(sim, "DESRON 15").Id), tell: false) == null, "(his post: DESRON 15)");
        TaskForce desron = Sail(sim, "DESRON 15", Spot(sim, p => BaseWaters(sim, p)));
        GeoPoint near = Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(desron.Position, i * 10, 40)).First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && BaseWaters(sim, p));
        TaskForce midway = Sail(sim, "CVBG Midway", near);
        Assert.True(!tree.Inside(tree.NodeOf(midway.Id)), "(Midway is not his command)");
        Assert.True(Refused(sim, desron) == null && Refused(sim, midway) == "not his command", $"his command only ({Refused(sim, desron)}, {Refused(sim, midway)})");
        var (theatre, desron2) = Scene();
        TaskForce midway2 = Sail(theatre, "CVBG Midway", Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(desron2.Position, i * 10, 40)).First(p => theatre.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && BaseWaters(theatre, p)));
        Assert.True(Refused(theatre, midway2) == null, $"Theatre Commander: Midway too ({Refused(theatre, midway2)})");
    }

    // (Common: "nothing runs for the player's own commanders, the allied AI, the tutorial or a side before its takeover") Red before its takeover:
    // nothing rolled; the player's commanders' memory: nothing; the Black Sea tutorial (gameMaster false): nothing. Red taken over: it rolls.
    public static void NoHiddenSubmarineForThePlayersCommandersTheTutorialOrBeforeTheTakeover()
    {
        var (sim, his) = Scene();
        SideAiState ai = Ai(sim);
        int runs = sim.HiddenSubs.Runs;
        ai.TakenOver = false;
        sim.HiddenSubs.Run(Red, ai);
        Assert.True(sim.HiddenSubs.Runs == runs && ai.Rhythm.HiddenSubs.Count == 0, "before the takeover: nothing");
        SideAiState mine = sim.State.Command.Memory ??= new SideAiState { SideId = Blue };
        sim.HiddenSubs.Run(Blue, mine);
        sim.AI.UpdateCommand();
        Assert.True(sim.HiddenSubs.Runs == runs && mine.Rhythm.HiddenSubs.Count == 0, "the player's commanders: nothing");
        ai.TakenOver = true;
        sim.HiddenSubs.Run(Red, ai);
        Assert.True(sim.HiddenSubs.Runs == runs + 1 && ai.Rhythm.HiddenSubs.Any(h => h.Falls(his)), "taken over: it rolls");

        CampaignSim tutorial = GameMasterWorlds.Start("black_sea_1985_tutorial");
        string side = tutorial.State.Definition.sides.Select(s => s.id).First(s => !tutorial.State.IsPlayerSide(s));
        SideAiState theirs = tutorial.AI.Memory(side);
        theirs.TakenOver = true;
        tutorial.HiddenSubs.Run(side, theirs);
        Assert.True(tutorial.HiddenSubs.Runs == 0 && theirs.Rhythm.HiddenSubs.Count == 0, "the tutorial: nothing");
    }

    // (Rule 2: "only ahead") 500 seeded meetings drawn: each 15-25 nm off, within 20 deg of his heading; placed ahead of him (Ahead) likewise.
    public static void AHiddenSubmarineIsNeverAstern()
    {
        var (sim, his) = Scene();
        HiddenSubs.Waters waters = sim.HiddenSubs.WatersAt(Red, Blue, his.Position).Value;
        double heading = GeoPoint.BearingDeg(his.Position, his.Route[0].Point);
        DateTime start = sim.State.Now;
        var bad = new List<string>();
        int two = 0;
        for (int i = 0; i < 500; i++)
        {
            sim.State.Now = start.AddMinutes(i * 7);
            HiddenSub due = HiddenSubs.RecordFor(sim.State, his, 0, 0, Enumerable.Empty<string>(), null, null);
            due.LeadHullId += i % 3;
            Assert.True(sim.HiddenSubs.Draw(Red, due, his, waters), "(a boat drawn)");
            if (due.StartNm < HiddenSubs.MinStartNm || due.StartNm > HiddenSubs.MaxStartNm || Math.Abs(due.OffsetDeg) > HiddenSubs.MostOffsetDeg || due.Classes.Count < 1 || due.Classes.Count > 2)
                bad.Add($"drawn {due.StartNm:0.0} nm {due.OffsetDeg:0.0} deg {due.Classes.Count} boats");
            if (due.Classes.Count == 2)
                two++;
            if (sim.HiddenSubs.Ahead(his, due) is GeoPoint at)
            {
                double nm = GeoPoint.DistanceNm(his.Position, at), off = Math.Abs(((GeoPoint.BearingDeg(his.Position, at) - heading) % 360 + 540) % 360 - 180);
                if (nm < HiddenSubs.MinStartNm - 0.1 || nm > HiddenSubs.MaxStartNm + 0.1 || off > HiddenSubs.MostOffsetDeg + 0.1)
                    bad.Add($"placed {nm:0.0} nm {off:0.0} deg");
            }
        }
        Assert.True(bad.Count == 0, $"never astern: {string.Join("; ", bad.Take(5))}");
        // ((Two boats now and then) Two boats 1 time in 4.)
        Assert.True(Math.Abs(two / 500.0 - HiddenSubs.TwoBoatsShare) <= 0.06, $"two boats {two} of 500 ({HiddenSubs.TwoBoatsShare})");
    }

    // (B5: "a hit not met by midnight: lapsed (the reason kept)") A hit due today held by his Back's quiet: its reason kept; at the first plan of
    // the next day it lapses, kept until then, and is dropped at the plan after (Rhythm's Forget).
    public static void AHitNotMetByMidnightLapses()
    {
        var (sim, his) = Scene();
        CampaignState state = sim.State;
        RhythmState r = Ai(sim).Rhythm;
        HiddenSub due = DueHit(sim, his, state.Now);
        r.QuietUntil[Rhythm.RegionKey(state, his.Position)] = state.Now.Date.AddDays(2);
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(due.DecidedAt == default && due.Held == "quiet" && due.Why == null, $"held by the quiet ({due.Held})");
        state.Now = state.Now.Date.AddDays(1).AddMinutes(10);
        HiddenSubs.Forget(state, r);
        Assert.True(r.HiddenSubs.Contains(due), "kept until its lapse is said");
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(due.Why == "lapsed" && due.Held == "quiet", $"lapsed, the reason kept ({due.Why}, {due.Held})");
        state.Now = state.Now.AddMinutes(30);
        HiddenSubs.Forget(state, r);
        Assert.True(!r.HiddenSubs.Contains(due), "dropped at the next plan");
    }

    // (Common: "every roll seeded ... and saved before it acts, so a reload replays the same game") A game whose roll hits DESRON 15 within the
    // hour: saved after the roll, loaded; both run on with a plan every 30 min: the boat met at the same minute, of the same class, at the same
    // place.
    public static void AHiddenSubmarineReplaysAcrossASave()
    {
        var (sim, his) = Scene();
        CampaignState state = sim.State;
        double share = Rhythm.Of(state).HiddenSub;
        for (state.GroupSeed = 1; state.GroupSeed < 5000; state.GroupSeed++)
            if (HiddenSubs.DayRoll(state, Red, his.Ships[0].Id, share, out DateTime due) && (due - state.Now).TotalMinutes <= 40)
                break;
        sim.HiddenSubs.Run(Red, Ai(sim));
        HiddenSub rolled = Ai(sim).Rhythm.HiddenSubs.Single(h => h.Falls(his));
        Assert.True(rolled.Hit && rolled.DueAt <= state.Now.AddMinutes(40), $"(hit within the hour, seed {state.GroupSeed}: due {rolled.DueAt:HH:mm})");
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id }), state.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        (DateTime At, string Unit, GeoPoint Where) Play(CampaignSim s)
        {
            SideAiState ai = s.AI.Memory(Red);
            ai.NextPlan = DateTime.MaxValue;
            ai.NextReact = DateTime.MaxValue;
            DateTime end = s.State.Now.AddHours(2);
            while (s.State.Now < end)
            {
                s.Advance(s.State.Now.AddMinutes(10));
                if (s.State.TaskForces.FirstOrDefault(t => t.HiddenSub) is TaskForce boat)
                    return (s.State.Now, boat.Ships[0].UnitIni, boat.Position);
                if (s.State.PendingEngagement != null)
                    return (s.State.Now, "another contact", default);
                if (s.State.Now.Minute % 30 == 0)
                    s.HiddenSubs.Run(Red, ai);
            }
            return (default, "none", default);
        }
        var first = Play(sim);
        var second = Play(again);
        Assert.True(first.At != default && first.Unit != "none" && first.Unit != "another contact", $"(met: {first.At:HH:mm} {first.Unit}; {rolled.Why} {rolled.Held})");
        Assert.True(first.At == second.At && first.Unit == second.Unit && GeoPoint.DistanceNm(first.Where, second.Where) < 0.01,
                    $"the same after the load: {first.At:HH:mm} {first.Unit} / {second.At:HH:mm} {second.Unit}");
    }

    // (B1: "nothing between plans") Red's plan clock running: no decision between its plans, one at each.
    public static void HiddenSubmarinesAreDecidedOnlyOnThePlan()
    {
        var (sim, his) = Scene();
        SideAiState ai = Ai(sim);
        ai.NextPlan = sim.State.Now.AddMinutes(30);
        int runs = sim.HiddenSubs.Runs;
        sim.Advance(sim.State.Now.AddMinutes(10));
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        sim.State.PendingEngagement = null;
        Assert.True(sim.HiddenSubs.Runs == runs, $"between plans: none ({sim.HiddenSubs.Runs - runs})");
        sim.Advance(ai.NextPlan);
        Assert.True(sim.HiddenSubs.Runs == runs + 1, $"at the plan: one ({sim.HiddenSubs.Runs - runs})");
    }

    // (Common: "new state reads as empty from an older save") A save with a rolled record, its HiddenSubThrough and Held stripped: loads empty.
    public static void AHiddenSubmarinePlanSaveFromBeforeLoadsEmpty()
    {
        var (sim, his) = Scene();
        HiddenSub due = DueHit(sim, his, sim.State.Now.AddHours(1));
        due.Held = "fleet gap";
        sim.HiddenSubs.Run(Red, Ai(sim));
        JObject json = JObject.Parse(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id }));
        foreach (string field in new[] { "HiddenSubThrough", "Held" })
            foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == field).ToList())
                p.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string refused);
        Assert.True(older != null && refused == null, $"(loaded: {refused})");
        RhythmState r = older.AiSides[Red].Rhythm;
        Assert.True(r.HiddenSubThrough == default && r.HiddenSubs.Count == 1 && r.HiddenSubs[0].Held == null && r.HiddenSubs[0].Hit, "the new fields empty, the record kept");
    }

    // --- Landing forces and groups you run -------------------------------------------------------------------------------------------------

    // ((A landing force is a prime target: never spared, and first pick) His landing force (battalions aboard) and
    // DESRON 15 both hit and due at one plan, DESRON 15 due earlier: the boat goes to the landing force; it can be met 30 nm off its target too.
    public static void ALandingForceIsStruckAnywhereAndPickedFirst()
    {
        var (sim, desron) = Scene();
        CampaignState state = sim.State;
        TaskForce landing = state.TaskForces.FirstOrDefault(t => t.SideId == Blue && t != desron && t.Convoy == null && sim.Invasions.Battalions(t) > 0);
        Assert.True(landing != null, "(a landing force of his)");
        GeoPoint near = new[] { 30, 60, 90, 120 }.SelectMany(nm => new[] { 0, 90, 180, 270 }.Select(b => GeoPoint.Offset(desron.Position, b, nm)))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && GeoPoint.DistanceNm(p, desron.Position) >= 25 && BaseWaters(sim, p));
        landing = Sail(sim, landing.Name, near);
        Assert.True(Refused(sim, landing) == null && sim.HiddenSubs.LandingForce(landing) && !sim.HiddenSubs.LandingForce(desron), $"(both can meet one: {Refused(sim, landing)})");
        // (The order the landing force must beat: DESRON 15 due first.)
        HiddenSub first = DueHit(sim, desron, state.Now.AddMinutes(-20));
        HiddenSub prime = DueHit(sim, landing, state.Now.AddMinutes(-5));
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(Ai(sim).Rhythm.HiddenSubDue == prime.KeyOf() && prime.DecidedAt == state.Now && first.DecidedAt == default && first.Held == "another due",
                    $"the landing force first ({Ai(sim).Rhythm.HiddenSubDue}; DESRON {first.Held ?? first.Why}, landing {prime.Held ?? prime.Why})");
        BaseDefinition target = state.Base("vladivostok");
        GeoPoint off = Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(state.Position(target), i * 10, 30)).First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        Sail(sim, landing.Name, off);
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = target.id, Point = state.Position(target) };
        Assert.True(Refused(sim, landing) == null, $"30 nm off its target: one ({Refused(sim, landing)})");
    }

    // ((When the week's one boat could go to several of the player's groups on the same day, it goes to the landing force first) DESRON 15's
    // hit due now, his landing force's due two hours later the same day: DESRON 15 waits ("a landing first"), the landing force is struck at its
    // hour. With the rule off DESRON 15 takes the boat. A landing force that can't meet it at its hour lapses, and DESRON 15 is met that day.
    public static void ALandingForcesLaterHitOfTheDayComesFirst()
    {
        foreach (bool on in new[] { true, false })
        {
            var (sim, desron, landing) = LandingScene();
            sim.HiddenSubs.LandingFirstAllDay = on;
            CampaignState state = sim.State;
            HiddenSub early = DueHit(sim, desron, state.Now.AddMinutes(-20));
            HiddenSub prime = DueHit(sim, landing, state.Now.AddHours(2));
            sim.HiddenSubs.Run(Red, Ai(sim));
            if (!on)
            {
                Assert.True(early.DecidedAt == state.Now, $"rule off: DESRON 15 takes the boat ({early.Held ?? early.Why})");
                continue;
            }
            Assert.True(early.DecidedAt == default && early.Held == "a landing first" && Ai(sim).Rhythm.HiddenSubDue == null,
                        $"DESRON 15 waits for the landing force ({early.Held ?? early.Why}, due {Ai(sim).Rhythm.HiddenSubDue})");
            state.Now = state.Now.AddHours(2);
            sim.HiddenSubs.Run(Red, Ai(sim));
            Assert.True(prime.DecidedAt == state.Now && Ai(sim).Rhythm.HiddenSubDue == prime.KeyOf() && early.DecidedAt == default,
                        $"the landing force is struck at its hour ({prime.Held ?? prime.Why}; DESRON {early.Held ?? early.Why})");
        }
        // (It lapses: stopped at its hour, the landing force's hit lapses and DESRON 15's is met at the same plan.)
        var (lapse, d2, l2) = LandingScene();
        HiddenSub wait = DueHit(lapse, d2, lapse.State.Now.AddMinutes(-20));
        HiddenSub gone = DueHit(lapse, l2, lapse.State.Now.AddHours(2));
        lapse.HiddenSubs.Run(Red, Ai(lapse));
        Assert.True(wait.Held == "a landing first", $"(DESRON 15 waits: {wait.Held})");
        lapse.State.Now = lapse.State.Now.AddHours(2);
        l2.Route.Clear();
        lapse.HiddenSubs.Run(Red, Ai(lapse));
        Assert.True(gone.Why == "lapsed" && gone.Held == "stopped" && wait.DecidedAt == lapse.State.Now,
                    $"the landing force lapses, DESRON 15 is met ({gone.Why}/{gone.Held}; DESRON {wait.Held ?? wait.Why})");
    }

    // (A lapse only for a hit really held for it) His landing force's hit due at 10:00, another group's (DESRON 15's,
    // standing for a carrier group's) due at 18:00 the same day. At 10:00 the landing force is briefly stopped: its hit is held ("stopped") but
    // does not lapse, since nothing else is due yet; at 10:30, under way again, it is struck. (Shown failing with the lapse taken whenever another
    // hit of the day is open, due or not, as before.)
    public static void ALandingForceStoppedBrieflyIsStillStruckThatDay()
    {
        var (sim, desron, landing) = LandingScene();
        CampaignState state = sim.State;
        state.Now = (state.Now.TimeOfDay <= TimeSpan.FromHours(10) ? state.Now.Date : state.Now.Date.AddDays(1)).AddHours(10);
        HiddenSub later = DueHit(sim, desron, state.Now.Date.AddHours(18));
        HiddenSub prime = DueHit(sim, landing, state.Now);
        var route = landing.Route.ToList();
        landing.Route.Clear();
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(prime.Held == "stopped" && prime.Why == null && prime.DecidedAt == default && Ai(sim).Rhythm.HiddenSubDue == null,
                    $"10:00, stopped: held, not lapsed ({prime.Held}/{prime.Why}; DESRON {later.Held ?? later.Why})");
        state.Now = state.Now.AddMinutes(30);
        landing.Route.AddRange(route);
        sim.HiddenSubs.Run(Red, Ai(sim));
        Assert.True(prime.DecidedAt == state.Now && Ai(sim).Rhythm.HiddenSubDue == prime.KeyOf() && later.DecidedAt == default,
                    $"10:30, under way: struck ({prime.Held ?? prime.Why}; DESRON {later.Held ?? later.Why})");
    }

    // DESRON 15 and his landing force (battalions aboard) both sailing in red's base waters, free to meet one.
    private static (CampaignSim Sim, TaskForce Desron, TaskForce Landing) LandingScene()
    {
        var (sim, desron) = Scene();
        TaskForce landing = sim.State.TaskForces.FirstOrDefault(t => t.SideId == Blue && t != desron && t.Convoy == null && sim.Invasions.Battalions(t) > 0);
        Assert.True(landing != null, "(a landing force of his)");
        GeoPoint near = new[] { 30, 60, 90, 120 }.SelectMany(nm => new[] { 0, 90, 180, 270 }.Select(b => GeoPoint.Offset(desron.Position, b, nm)))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && GeoPoint.DistanceNm(p, desron.Position) >= 25 && BaseWaters(sim, p));
        landing = Sail(sim, landing.Name, near);
        Assert.True(Refused(sim, landing) == null && sim.HiddenSubs.LandingForce(landing), $"(both can meet one: {Refused(sim, landing)})");
        return (sim, desron, landing);
    }

    // ((Only groups the player runs) Theatre Commander: DESRON 15 run by an automatic commander can't meet one ("an automatic
    // commander's"); his to run again: it can. Career, his post the command above it: the same.
    public static void HiddenSubmarinesStrikeOnlyGroupsHeRuns()
    {
        foreach (CampaignMode mode in new[] { CampaignMode.TheatreCommander, CampaignMode.Career })
        {
            CampaignSim sim = World(mode: mode);
            CommandTree tree = sim.State.Command;
            if (mode == CampaignMode.Career)
            {
                CommandNode post = tree.Superior(tree.NodeOf(RhythmTests.Group(sim, "DESRON 15").Id));
                Assert.True(post != null && Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post: the command above DESRON 15)");
            }
            TaskForce his = Sail(sim, "DESRON 15", Spot(sim, p => BaseWaters(sim, p)));
            tree.Set(tree.NodeOf(his.Id), Automation.Automatic);
            Assert.True(tree.Automatic(his.Id) && Refused(sim, his) == "an automatic commander's", $"{mode}: an automatic commander's group: none ({Refused(sim, his)})");
            tree.Set(tree.NodeOf(his.Id), Automation.Manual);
            Assert.True(Refused(sim, his) == null, $"{mode}: his to run: one ({Refused(sim, his)})");
        }
    }

    // ((An ally's nuclear boat) Red Tide, blue the game master: out on red's lanes beyond 300 nm of blue's naval bases, Maizuru
    // (Japan's, no nuclear boat) nearest: an American nuclear attack boat, not a Japanese diesel.
    public static void FarOnHisLanesTheBoatIsAnAllysNuclearBoat()
    {
        CampaignSim tide = GameMasterWorlds.Start("pacific_1985_red_tide", Red);
        GeoPoint off = GeoPoint.Offset(tide.State.Position(tide.State.Base("maizuru")), 0, 100);
        var boats = tide.HiddenSubs.Boats(Blue, off, new HiddenSubs.Waters(HiddenSubs.LaneWaters, 400));
        Assert.True(boats.Count > 0 && boats.All(b => b.Nation == "US" && Attack(b.Unit) && tide.Catalog.Ship(b.Unit).Nuclear),
                    $"on his lane far out: an American nuclear attack boat ({string.Join(", ", boats.Select(b => $"{b.Unit} {b.Nation}"))})");
    }

    // ((US and Soviet boats can be everywhere) East Asia, red's boat far out on blue's lanes nearest a harbour of a navy with no
    // nuclear boat of its own. The shipped data has no such red harbour (red's smaller navies' harbours fly the Soviet or Chinese flag), so
    // the red harbour farthest from China is given the Vietnamese flag here: the boat is the Soviet Navy's nuclear boat, never China's Han
    // thousands of miles from its home waters (the side's other nuclear boats, which the fallback took before).
    public static void FarOutTheFallbackIsTheSuperpowersNuclearBoat()
    {
        CampaignSim asia = World();
        CampaignState state = asia.State;
        var chinese = state.Definition.bases.Where(b => b.nation == "China" && b.kind != BaseKind.AirBase).Select(b => state.Position(b)).ToList();
        BaseDefinition far = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red && b.nation == "Soviet")
            .OrderByDescending(b => chinese.Min(c => GeoPoint.DistanceNm(c, state.Position(b)))).ThenBy(b => b.id, StringComparer.Ordinal).First();
        far.nation = "Vietnam";
        var waters = new HiddenSubs.Waters(HiddenSubs.LaneWaters, 400);
        var boats = asia.HiddenSubs.Boats(Red, state.Position(far), waters);
        string Show(IEnumerable<(string Unit, double Weight, string Nation)> l) => string.Join(", ", l.Select(b => $"{b.Unit} {b.Nation}"));
        Console.WriteLine($"    off {far.name} ({chinese.Min(c => GeoPoint.DistanceNm(c, state.Position(far))):0} nm from China's nearest harbour): {Show(boats)}");
        Assert.True(boats.Count > 0 && boats.All(x => x.Nation == "Soviet" && asia.Catalog.Ship(x.Unit).Nuclear), $"far out off {far.name}: a Soviet nuclear boat ({Show(boats)})");
    }

    // ((A two-boat group is one navy's) Red Tide, blue's nuclear boats struck from its templates, off Apra Harbor (an American base, no
    // American diesel) on red's lane: the boats drawn from Japan's and Australia's diesels; every two-boat group of 400 draws is one nation's.
    public static void ATwoBoatGroupIsOneNavys()
    {
        CampaignSim tide = GameMasterWorlds.Start("pacific_1985_red_tide", Red);
        GeoPoint off = GeoPoint.Offset(tide.State.Position(tide.State.Base("guam")), 0, 100);
        var waters = new HiddenSubs.Waters(HiddenSubs.LaneWaters, 400);
        var kept = new List<(GroupSlotDefinition Slot, string Unit, double Weight)>();
        foreach (GroupTemplateDefinition t in tide.State.Definition.groupTemplates.Where(t => t.side == Blue))
            foreach (GroupSlotDefinition slot in t.slots)
                foreach (string unit in slot.classes.Keys.Where(u => tide.Catalog.Ship(u)?.Nuclear == true).ToList())
                {
                    kept.Add((slot, unit, slot.classes[unit]));
                    slot.classes.Remove(unit);
                }
        var his = new TaskForce { Id = 1, SideId = Red, Position = off };
        var mixed = new List<string>();
        int two = 0;
        HashSet<string> nations;
        try
        {
            nations = new HashSet<string>(tide.HiddenSubs.Boats(Blue, off, waters).Select(b => b.Nation));
            DateTime start = tide.State.Now;
            for (int i = 0; i < 400; i++)
            {
                tide.State.Now = start.AddMinutes(i * 7);
                HiddenSub due = HiddenSubs.RecordFor(tide.State, his, 0, 0, Enumerable.Empty<string>(), null, null);
                Assert.True(tide.HiddenSubs.Draw(Blue, due, his, waters), "(a boat drawn)");
                if (due.Classes.Count < 2)
                    continue;
                two++;
                string Of(string unit) => unit.StartsWith("ran_") ? "Australia" : unit.StartsWith("jmsdf_") ? "Japan" : unit;
                if (Of(due.Classes[0]) != Of(due.Classes[1]))
                    mixed.Add($"{due.Classes[0]} + {due.Classes[1]}");
            }
        }
        finally
        {
            foreach (var k in kept)
                k.Slot.classes[k.Unit] = k.Weight;
        }
        Assert.True(nations.Count >= 2 && two > 0, $"(two navies to draw from: {string.Join(", ", nations)}; {two} two-boat groups)");
        Assert.True(mixed.Count == 0, $"one navy's: {mixed.Count} mixed ({string.Join("; ", mixed.Take(3))})");
    }
}
