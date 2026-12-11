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

// (Rework P4, package C, counters: several arms at once; counter raids on top, in the same
// contact) The game master's timed attack on East Asia 1985 as the mod ships it: two or three arms on one task force of his, at every peak and
// in the Counter share on ordinary days (Rhythm.PeakAttack, Rhythm.Draw, Commander.SendToShare), the surface arms holding outside his contact
// range on their own bearings, the submarine ahead on his route, released to reach 100 nm of him together with the bombers over him
// (Commander.TimedAttacks, AttackRaid), called off when the first arm is beaten (Rhythm.CallOff), ended when he enters port.
internal static class TimedAttackTests
{
    private const string Red = "red", Blue = "blue";

    internal static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    internal static void PlanAt(CampaignSim sim, DateTime when)
    {
        sim.State.Now = when;
        Ai(sim).NextPlan = when;
        sim.AI.Update();
    }

    private static void Stand(CampaignSim sim, TaskForce his)
    {
        RhythmOf(sim).Measure(Red, Ai(sim));
        Ai(sim).Rhythm.RouteSeen[his.Id].Since = sim.State.Now.AddMinutes(-30);
    }

    internal sealed class Scene
    {
        public CampaignSim Sim;
        public TaskForce His;
        public string Region;
        public GeoPoint Start, End;
        public readonly List<TaskForce> Surface = new List<TaskForce>();
        public TaskForce Boat;
    }

    // `name` of his at sea in a region of red's own waters (open ocean with `openOcean`) at least `redClearNm` from every red base, on a 900 nm
    // route through open water that has stood a plan, with a wait point at least 300 nm on.
    internal static Scene Find(string name, bool openOcean = false, Difficulty difficulty = Difficulty.Normal, double redClearNm = 310,
                              CampaignMode mode = CampaignMode.TheatreCommander, CampaignSim given = null)
    {
        CampaignSim sim = given ?? RhythmTests.EastAsia(difficulty, mode);
        SideAiState ai = Ai(sim);
        SectorMap map = sim.State.Sectors;
        List<GeoPoint> redPorts = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red).Select(b => sim.State.Position(b)).ToList();
        // (Its route where red's bombers still reach him 360 nm on first, so that the attack's raid can be had at the contact; else any.)
        foreach (bool reach in new[] { true, false })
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
                if (RhythmOf(sim).WaitPoints(Red, ai, his, null).Any(p => p.Nm >= 300)
                    && (!reach || RhythmOf(sim).Ahead(ai, his).Where(p => p.Nm <= 420).All(p => RhythmOf(sim).RaidHours(Red, p.At) != null)))
                    return new Scene { Sim = sim, His = his, Region = Rhythm.RegionKey(sim.State, at), Start = at, End = end };
            }
        }
        throw new InvalidOperationException($"no scene for {name}");
    }

    // (The scenes of the arms: open ocean off Japan, far from red's bases and its bastion, open-sea ranges, red's bombers in reach.)
    internal static Scene Sea(string name, CampaignMode mode = CampaignMode.TheatreCommander, CampaignSim given = null) =>
        Find(name, openOcean: true, mode: mode, given: given);

    // ((1.0.1, the new starting air forces, about a third) Every red field's squadrons brought back to eight aircraft of their type, as
    // these scenes were written: the attack's raid and an everyday raid the same morning need bombers for both (CounterTests.Bring).
    private static void OldAir(CampaignSim sim)
    {
        foreach (string field in sim.State.Squadrons.Where(q => q.SideId == Red && Rhythm.LandSquadron(q)).Select(q => q.BaseId).Distinct().ToList())
            CounterTests.Bring(sim, field, 8);
    }

    // A point at sea `nm` from `from` on `bearing`, or the nearest bearing to it that is open water.
    private static GeoPoint OpenAt(CampaignSim sim, GeoPoint from, double bearing, double nm)
    {
        foreach (double off in new[] { 0.0, 10, -10, 20, -20, 30, -30, 45, -45 })
        {
            GeoPoint p = GeoPoint.Offset(from, bearing + off, nm);
            if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM))
                return p;
        }
        throw new InvalidOperationException("no open water");
    }

    // A red group made free at sea at `at` (no task, no route).
    // ((1.0.1, game master takeover, the extra rule) `group` recorded as a placed arrival not yet sent (ArrivalPurpose.Test: F7's, never sent,
    // counted nor placed by a pass), so that at sea it keeps a station free for the share as an arrival's group does (Commander.KeepsStation).)
    internal static void ArriveAsTest(CampaignSim sim, TaskForce group, string side = Red)
    {
        SideAiState ai = sim.AI.Memory(side);
        ai.Arrivals.Add(new Arrival { Id = -900000 - group.Id, SideId = side, Purpose = ArrivalPurpose.Test, GroupId = group.Id, Decided = sim.State.Now, Due = sim.State.Now,
                                      PlacedAt = sim.State.Now, Region = Rhythm.RegionKey(sim.State, group.Position) });
    }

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

    // Red's groups busy (RhythmTests.Busy), `surface` free surface groups each under `share` of his top placed 250 nm off him on bearings 60 degrees
    // off his course either side, and with `boat` a free attack submarine 60 nm abeam of his route 360 nm ahead; red's depots each guarded by
    // another group (the free ones are not taken for it).
    internal static Scene Arms(Scene s, int surface, bool boat, double share = 0.4)
    {
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        double top = Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, s.His);
        double course = GeoPoint.BearingDeg(s.Start, s.End);
        bool Held(TaskForce t) => sim.State.Definition.patrols.Any(p => p.force == t.Name);
        foreach (TaskForce red in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t) && !Held(t)
                                                                && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni) && Commander.StrengthOf(sim.Catalog, t) < share * top).Take(surface).ToList())
            s.Surface.Add(Free(sim, red, OpenAt(sim, s.His.Position, course + (s.Surface.Count == 0 ? 60 : -60), 250)));
        Assert.True(s.Surface.Count == surface, $"(red groups free for the arms: {s.Surface.Count} of {surface})");
        if (boat)
        {
            // ((1.0.4: red's ocean boats halved) A lone boat first, in the campaign's order: the scenes were written with the Sea of Japan's
            // Victor I, the four-boat Pacific Fleet Submarine Brigade ahead of it in the list too strong to be taken; of two boats now, it would be.)
            TaskForce sub = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                           && !sim.State.Definition.patrols.Any(p => p.force == t.Name && p.hold)
                                                           && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)) && Commander.StrengthOf(sim.Catalog, t) < share * top)
                .OrderBy(t => t.Ships.Count).First();
            Rhythm.AheadPoint ahead = RhythmOf(sim).Ahead(ai, s.His).First(p => p.Nm >= 360);
            s.Boat = Free(sim, sub, OpenAt(sim, ahead.At, course + 90, 60));
            // (Every red boat in East Asia is a campaign.json standing patrol's, which the commander gives back to it before the share looks
            // (Commander.Home; ShareSends leaves a boat on its patrol): this one renamed off it, as an arrival's boat would be.)
            s.Boat.Name += " (free)";
            // ((1.0.1, game master takeover, the extra rule: "1. Keep, but no extra chases") An idle boat at sea goes home and is no longer free to
            // chase him; an arrival's boat still waiting to be sent keeps its station (Commander.KeepsStation): this one is such an arrival (F7's
            // purpose, which no pass sends or counts by itself).)
            ArriveAsTest(sim, s.Boat);
        }
        var arms = new HashSet<int>(s.Surface.Select(t => t.Id));
        if (s.Boat != null)
            arms.Add(s.Boat.Id);
        // (Red's other groups at sea, its bastion's too, in their nearest port: none meets him on the way.)
        foreach (TaskForce other in sim.State.TaskForces.Where(t => t.SideId == Red && t.AtSea && !arms.Contains(t.Id)).ToList())
        {
            BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), other.Position)).First();
            other.PortId = port.id;
            other.Position = sim.State.Position(port);
            other.Route.Clear();
        }
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red))
            if (sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && !arms.Contains(t.Id) && t.Convoy == null && t.Ships.Count > 0
                                                        && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = sim.State.Position(depot), Since = sim.State.Now });
            }
        return s;
    }

    // The clock moved on by minutes until the attack roll at `his` is `want`.
    private static void RollTo(CampaignSim sim, TaskForce his, bool want = true)
    {
        DateTime start = sim.State.Now;
        int minute = 0;
        while (Rhythm.AttackRoll(sim.State, Red, his.Id, Rhythm.Of(sim.State).Counter) != want)
            sim.State.Now = start.AddMinutes(++minute);
    }

    // Red's plan on the attack's roll: the attack formed by the share (Commander.SendToShare).
    internal static TimedAttack Attack(Scene s)
    {
        RollTo(s.Sim, s.His);
        PlanAt(s.Sim, s.Sim.State.Now);
        TimedAttack a = Rhythm.AttackOn(Ai(s.Sim), s.His);
        Assert.True(a != null, $"(an attack formed at {s.His.Name}: {string.Join("; ", Ai(s.Sim).Tasks.Where(t => s.Surface.Any(g => g.Id == t.MoverId) || t.MoverId == s.Boat?.Id).Select(t => t.Describe(s.Sim.State)))})");
        return a;
    }

    private static List<InterceptTask> ArmsOf(CampaignSim sim, TimedAttack a) => Rhythm.ArmTasks(Ai(sim), a);

    private static double Contact(CampaignSim sim, GeoPoint at, bool carrier) =>
        Math.Max(Battles.RangesAt(sim.Orders.Nav, at).ContactNm, carrier ? ContactRanges.CarrierContactNm : 0);

    private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

    // --- C1: when -----------------------------------------------------------------------------------------------------------------

    // (C1: peaks and some days, at every peak) A peak in Midway's region: at its first plan the attack is formed at her (his
    // strongest surface group there), the warned flag the peak's, and the free boat goes as its submarine arm on her slot (a route and a free boat);
    // at its second plan the peak's arrivals drawn at her are its arms, none of them an ambush. In open ocean too: a free surface group goes as
    // its surface arm and the first submarine arrival waits ahead as its submarine arm.
    // ((1.0.4, the statistics study's tuning: submarines are never part of a peak; capitals and peaks are the AI
    // pushing back) The attack's machinery as it was built, with the two peak rules off (Rhythm.NoPeakSubmarines, Rhythm.PeakCapitalOn): the
    // submarine arm and the arrivals as arms are what it shows. With the rules on: APeakBringsNoSubmarine, below.)
    public static void EveryPeakOpensWithATimedAttack()
    {
        bool boats = Rhythm.NoPeakSubmarines, capital = Rhythm.PeakCapitalOn;
        Rhythm.NoPeakSubmarines = Rhythm.PeakCapitalOn = false;
        try
        {
            EveryPeakOpensWithATimedAttackScene();
        }
        finally
        {
            (Rhythm.NoPeakSubmarines, Rhythm.PeakCapitalOn) = (boats, capital);
        }
    }

    // ((1.0.4) The same peak in Midway's region with the rules on: the attack is formed at her, the free boat is not sent at her, and no
    // submarine is among the peak's arrivals.)
    public static void APeakBringsNoSubmarine()
    {
        Scene s = Arms(Find("CVBG Midway"), 0, boat: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        DateTime due = sim.State.Now;
        ai.Rhythm.Peak = new Peak { Due = due, Region = s.Region, Factor = Rhythm.Of(sim.State).PeakFactor, PlannedAt = due.AddDays(-1), Warned = true };
        PlanAt(sim, due);
        PlanAt(sim, due.AddMinutes(30));
        Assert.True(Rhythm.NoPeakSubmarines && !(ai.TaskOf(s.Boat.Id) is InterceptTask chase && chase.TargetId == s.His.Id), $"the free boat is not sent at her ({ai.TaskOf(s.Boat.Id)?.Describe(sim.State)})");
        List<Arrival> drawn = ai.Arrivals.Where(x => x.Purpose == ArrivalPurpose.Peak).ToList();
        Assert.True(drawn.All(x => sim.AI.Cast.KindOf(x.Classes) != ContactKind.Submarine), $"no submarine among the peak's arrivals ({string.Join(", ", drawn.Select(x => x.TemplateId))})");
    }

    private static void EveryPeakOpensWithATimedAttackScene()
    {
        Scene s = Arms(Find("CVBG Midway"), 0, boat: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        DateTime due = sim.State.Now;
        ai.Rhythm.Peak = new Peak { Due = due, Region = s.Region, Factor = Rhythm.Of(sim.State).PeakFactor, PlannedAt = due.AddDays(-1), Warned = true };
        PlanAt(sim, due);
        TimedAttack a = ai.Rhythm.Attacks.SingleOrDefault();
        Assert.True(a != null && a.Peak && a.PeakDue == due && a.TaskForceId == s.His.Id && a.Warned, $"the peak's attack at her, warned as the peak ({a?.TaskForceId}, {a?.Warned})");
        Assert.True(a.SubArm == s.Boat.Id && ai.TaskOf(s.Boat.Id) is InterceptTask { WaitAt: not null, AttackId: var id } && id == a.Id && !RhythmOf(sim).SlotFree(ai, s.His),
                    $"its submarine arm the free boat, waiting ahead on her slot: {ai.TaskOf(s.Boat.Id)?.Describe(sim.State)} (arm {a.SubArm}, attack {(ai.TaskOf(s.Boat.Id) as InterceptTask)?.AttackId}, "
                    + $"wait {(ai.TaskOf(s.Boat.Id) as InterceptTask)?.WaitAt}, slot {RhythmOf(sim).SlotFree(ai, s.His)}, raid {a.Raid}, ambushes {ai.Rhythm.Ambushes.Count})");
        PlanAt(sim, due.AddMinutes(30));
        // (Her missile submarines may now come at a peak too (never capital, under the floor): a submarine arrival in red's own
        // waters is no arm (the attack's boat is the free one). The first surface arrival at her is an arm. ((1.0.1: so a
        // carrier can get something other than a submarine engagement) Her counter in red's waters is now a surface action group, so the peak's
        // further arrivals at her are surface groups too: arms while the attack has room (Rhythm.Room), plain chases after it (a peak's
        // arrivals keep coming), never an ambush.)
        List<Arrival> drawn = ai.Arrivals.Where(x => x.Purpose == ArrivalPurpose.Peak && x.TargetId == s.His.Id).ToList();
        Assert.True(drawn.Count >= 1 && drawn.All(x => x.WaitAt == null)
                    && drawn.First(x => sim.AI.Cast.KindOf(x.Classes) != ContactKind.Submarine).AttackId == a.Id
                    && ai.Arrivals.Where(x => x.AttackId == a.Id).All(x => x.Purpose == ArrivalPurpose.Peak && x.TargetId == s.His.Id),
                    $"the peak's surface arrivals at her its arms, none an ambush ({string.Join(", ", ai.Arrivals.Select(x => $"{x.TemplateId}:{x.AttackId}:{x.WaitAt != null}"))})");
        Assert.True(a.Over == default && Rhythm.Arms(ai, a) >= 2 && Rhythm.Arms(ai, a) <= Rhythm.AttackArmsMost, $"formed, two or three arms ({Rhythm.Arms(ai, a)}, {a.Why})");
        // (The claim itself: a surface arrival at her that is no arm comes only once the attack has no room left.)
        List<Arrival> plain = drawn.Where(x => sim.AI.Cast.KindOf(x.Classes) != ContactKind.Submarine && x.AttackId != a.Id).ToList();
        Assert.True(plain.Count == 0 || !Rhythm.Room(ai, a), $"a plain chase at her only after the attack's room ({plain.Count} plain, room {Rhythm.Room(ai, a)}, {Rhythm.Arms(ai, a)} arms)");
        Assert.True(ai.Rhythm.Ambushes.Count(x => !x.Sub) == 0, "no other ambush at her");

        // Open ocean.
        Scene o = Arms(Find("Pearl Harbor Surface Action Group", openOcean: true, redClearNm: 0), 1, boat: false, share: 0.8);
        CampaignSim os = o.Sim;
        SideAiState oai = Ai(os);
        TaskForce red = o.Surface[0];
        DateTime odue = os.State.Now;
        oai.Rhythm.Peak = new Peak { Due = odue, Region = o.Region, Factor = Rhythm.Of(os.State).PeakFactor, PlannedAt = odue.AddDays(-1) };
        PlanAt(os, odue);
        TimedAttack oa = oai.Rhythm.Attacks.SingleOrDefault();
        Assert.True(oa != null && oai.TaskOf(red.Id) is InterceptTask { AttackId: var oid, HoldAt: not null } && oid == oa.Id,
                    $"open ocean: the free surface group its surface arm, holding ({oai.TaskOf(red.Id)?.Describe(os.State)}; attacks {oai.Rhythm.Attacks.Count} {oa?.Why} raid {oa?.Raid}; "
                    + $"{GeoPoint.DistanceNm(red.Position, o.His.Position):0} nm off, share sends {Commander.ShareSends(os.State, os.Catalog, oai, red)}, "
                    + $"hold {RhythmOf(os).Hold(o.His, red, new InterceptTask(), new List<double>())}; pace {RhythmTests.Pace(os, o.Region)?.Top:0}/{RhythmTests.Pace(os, o.Region)?.Committed:0})");
        PlanAt(os, odue.AddMinutes(30));
        Arrival boat = oai.Arrivals.FirstOrDefault(x => x.AttackId == oa.Id);
        Assert.True(boat != null && boat.WaitAt != null && oa.SubArrivalId == boat.Id && os.AI.Cast.KindOf(boat.Classes) == ContactKind.Submarine,
                    $"open ocean: a submarine arrival its submarine arm, waiting ahead ({string.Join(", ", oai.Arrivals.Select(x => $"{x.TemplateId}:{x.AttackId}"))})");
    }

    // (C1: "on ordinary days in the Counter share of attacks (Easy 1 in 4, Normal 1 in 3, Hard 1 in 2)") The attack roll's share by difficulty
    // over 600 seeded sends; on it the share forms an attack at DESRON 15, off it none; an everyday arrival at a group of his with nothing at it,
    // on the roll, is an arm with the raid, one arrival only at that group.
    public static void OrdinaryDaysAtTheCounterShare()
    {
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            CampaignSim sim = RhythmTests.EastAsia(d);
            double share = Rhythm.Of(sim.State).Counter;
            DateTime start = sim.State.Now;
            int on = 0, n = 600;
            for (int i = 0; i < n; i++)
            {
                sim.State.Now = start.AddMinutes(30 * (i / 3));
                if (Rhythm.AttackRoll(sim.State, Red, 5000 + i % 3, share))
                    on++;
            }
            double got = (double)on / n;
            Assert.True(Math.Abs(got - share) < 0.06, $"{d}: {got:0.000} of the sends against {share:0.000}");
        }
        Scene off = Arms(Sea("CVBG Midway"), 1, boat: true);
        RollTo(off.Sim, off.His, want: false);
        PlanAt(off.Sim, off.Sim.State.Now);
        Assert.True(Ai(off.Sim).Rhythm.Attacks.Count == 0, "off the roll: no attack");

        Scene s = Arms(Sea("CVBG Midway"), 1, boat: true);
        TimedAttack a = Attack(s);
        Assert.True(!a.Peak && Rhythm.Arms(Ai(s.Sim), a) >= 2, $"on it: an attack of two arms or more ({Rhythm.Arms(Ai(s.Sim), a)})");

        // An everyday arrival on the roll: an arm, with the raid.
        Scene e = Find("CVBG Midway");
        CampaignSim es = e.Sim;
        RhythmTests.Busy(es);
        RollTo(es, e.His);
        RhythmOf(es).Measure(Red, Ai(es));
        RegionPace pace = RhythmTests.Pace(es, e.Region);
        Assert.True(RhythmOf(es).RaidToBeHad(Red, Ai(es), e.His), "(a field reaches her)");
        Arrival drawn = RhythmOf(es).Draw(Red, Ai(es), pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(e.His.Id), 0);
        TimedAttack ea = Rhythm.AttackOn(Ai(es), e.His);
        Assert.True(drawn != null && ea != null && drawn.AttackId == ea.Id && drawn.WaitAt == null && ea.Raid && Rhythm.Arms(Ai(es), ea) == 2,
                    $"an everyday arrival on the roll: an arm with the raid ({drawn?.TemplateId}, {ea?.Raid})");
        Arrival again = RhythmOf(es).Draw(Red, Ai(es), pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(e.His.Id), 1);
        Assert.True(again == null || again.AttackId == ea.Id, "(another drawn at her only as an arm)");
    }

    // (P6, D6: one surprise per task force a day) The ordinary day's two attack rolls skip a task force of his that met its
    // day's surprise: on the roll, the share (Commander.SendToShare) forms no attack at Midway marked surprised today, and an everyday arrival
    // drawn at her (Rhythm.Draw) is no arm; on another of his groups, unmarked, the same roll forms one.
    public static void NoOrdinaryDayAttackOnHisDaysSurprise()
    {
        Scene s = Arms(Sea("CVBG Midway"), 1, boat: true);
        RollTo(s.Sim, s.His);
        Rhythm.Surprise(s.Sim.State, Ai(s.Sim), s.His);
        PlanAt(s.Sim, s.Sim.State.Now);
        Assert.True(Ai(s.Sim).Rhythm.Attacks.Count == 0, "the share on the roll: no attack at a task force surprised today");
        Scene other = Arms(Sea("CVBG Midway"), 1, boat: true);
        Assert.True(Attack(other) != null, "(unmarked: an attack)");

        Scene e = Find("CVBG Midway");
        CampaignSim es = e.Sim;
        RhythmTests.Busy(es);
        RollTo(es, e.His);
        RhythmOf(es).Measure(Red, Ai(es));
        Rhythm.Surprise(es.State, Ai(es), e.His);
        RegionPace pace = RhythmTests.Pace(es, e.Region);
        Arrival drawn = RhythmOf(es).Draw(Red, Ai(es), pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(e.His.Id), 0);
        Assert.True(Rhythm.AttackOn(Ai(es), e.His) == null && (drawn == null || drawn.AttackId == 0),
                    $"an everyday arrival on the roll at a task force surprised today: no arm ({drawn?.TemplateId}, {drawn?.AttackId})");
    }

    // --- C3: the approach ---------------------------------------------------------------------------------------------------------

    // (C3: the arms come from several sides, each from its own direction; one that would be early waits beyond his contact range)
    // Two surface arms at Midway: each holds a point the ring's width from her, outside the contact range plus the common gate's 20 nm of every
    // group of his, within 120 degrees of her course, 60 degrees apart. Stepped with her under way, no arm inside her contact range plus 20 nm
    // until released.
    public static void TheArmsHoldOutsideHisContactRange()
    {
        Scene s = Arms(Sea("CVBG Midway"), 2, boat: false);
        CampaignSim sim = s.Sim;
        TimedAttack a = Attack(s);
        List<InterceptTask> arms = ArmsOf(sim, a).Where(t => t.HoldAt != null).ToList();
        Assert.True(arms.Count == 2, $"two surface arms holding ({arms.Count})");
        double course = Rhythm.CourseOf(s.His).Value;
        foreach (InterceptTask arm in arms)
        {
            GeoPoint hold = arm.HoldAt.Value;
            foreach (TaskForce his in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea))
                Assert.True(GeoPoint.DistanceNm(his.Position, hold) > Contact(sim, hold, true) + Rhythm.WaitGateNm - 1e-6,
                            $"its hold point clear of {his.Name} ({GeoPoint.DistanceNm(his.Position, hold):0} nm)");
            Assert.True(Math.Abs(arm.HoldBearing.Value) <= Rhythm.AheadSectorDeg + 1e-6 && Off(GeoPoint.BearingDeg(Rhythm.Reckoned(s.His, 0.5), hold), course) <= Rhythm.AheadSectorDeg + 1,
                        $"within 120 degrees of her course ({arm.HoldBearing})");
        }
        Assert.True(Off(arms[0].HoldBearing.Value, arms[1].HoldBearing.Value) >= Rhythm.ArmsApartDeg - 1e-6,
                    $"60 degrees apart ({arms[0].HoldBearing:0}, {arms[1].HoldBearing:0})");
        // Stepped: never inside her contact range plus 20 nm before released.
        DateTime until = sim.State.Now.AddHours(3);
        while (sim.State.Now < until && sim.State.PendingEngagement == null)
        {
            sim.Advance(sim.State.Now.AddMinutes(5));
            foreach (InterceptTask arm in ArmsOf(sim, a).Where(t => t.Released == default && t.HoldAt != null))
                if (sim.State.TaskForces.FirstOrDefault(t => t.Id == arm.MoverId) is TaskForce g && g.AtSea)
                    Assert.True(GeoPoint.DistanceNm(g.Position, s.His.Position) > Contact(sim, s.His.Position, true) + Rhythm.WaitGateNm - 30,
                                $"{g.Name} holding outside her contact range ({GeoPoint.DistanceNm(g.Position, s.His.Position):0} nm at {sim.State.Now:HH:mm})");
        }
    }

    // --- C4, C5: the release, the battle --------------------------------------------------------------------------------------------

    // (C4, C5: when the contact opens every surface arm is inside 100 nm and inside its join range, the submarine about 25 nm ahead of
    // him; the bombers are in the battle with the ships) Midway under way on a straight course, a surface arm, the boat and the
    // raid: stepped until the contact, the battle's reach holds the surface arm, the submarine and the raid's flight.
    public static void EveryArmIsInTheBattleWhenItOpens()
    {
        Scene s = Arms(Sea("CVBG Midway"), 1, boat: true);
        CampaignSim sim = s.Sim;
        OldAir(sim);
        SideAiState ai = Ai(sim);
        TimedAttack a = Attack(s);
        Assert.True(a.Raid && a.SubArm == s.Boat.Id && ArmsOf(sim, a).Any(t => t.MoverId == s.Surface[0].Id), $"(three arms: {Rhythm.Arms(ai, a)}, raid {a.Raid}, boat {a.SubArm})");
        GeoPoint subAt = ((InterceptTask)ai.TaskOf(s.Boat.Id)).WaitAt.Value;
        string formed = $"sub point {Rhythm.HoursNear(s.His, subAt, 2):0.0} h ahead, arm closing {RhythmOf(sim).ClosingHours(s.Surface[0], s.His):0.0} h, its map speed {Movement.MapKnots(s.Surface[0]):0} kn";
        DateTime until = sim.State.Now.AddHours(16);
        var trace = new List<string>();
        while (sim.State.Now < until && sim.State.PendingEngagement == null)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            if (sim.State.Now.Minute % 10 == 0 && ai.TaskOf(s.Surface[0].Id) is InterceptTask t)
                trace.Add($"{sim.State.Now:HH:mm} {GeoPoint.DistanceNm(s.Surface[0].Position, s.His.Position):0}nm b{t.HoldBearing:0} hold{(t.HoldAt is GeoPoint h ? GeoPoint.DistanceNm(h, s.His.Position) : -1):0} {Movement.MapKnots(s.Surface[0]):0}kn");
        }
        Engagement engagement = sim.State.PendingEngagement;
        formed += " | " + string.Join("; ", trace);
        Assert.True(engagement != null, $"a contact ({a.Why}; released {a.ReleasedAt}, contact due {a.ContactDue}, raid {a.RaidFlown} {a.RaidWhy})");
        List<Mover> reds = sim.Battles.InReach(engagement, Red);
        string Got() => string.Join(", ", reds.Select(m => $"{m.Name} {GeoPoint.DistanceNm(m.Position, s.His.Position):0} nm")) + $" | contacts {string.Join(", ", engagement.Contacts.Select(m => m.Name))}"
                        + $" | released {a.ReleasedAt:HH:mm}, contact due {a.ContactDue:HH:mm}, now {sim.State.Now:HH:mm}, raid {a.RaidFlown:HH:mm} {a.RaidWhy}; {formed}; "
                        + $"flights {string.Join(", ", sim.State.Flights.Where(f => f.SideId == Red).Select(f => $"{f.Name} {GeoPoint.DistanceNm(f.Position, s.His.Position):0} nm"))}";
        Assert.True(reds.Any(m => m.Id == s.Surface[0].Id), $"the surface arm in it ({Got()})");
        Assert.True(reds.Any(m => m.Id == s.Boat.Id), $"the submarine in it ({Got()})");
        Assert.True(a.RaidFlown != default && reds.OfType<Flight>().Any(f => ai.Tasks.OfType<AirMissionTask>().Any(t => t.MoverId == f.Id && t.Mission == AirMission.Strike && t.TargetId == s.His.Id)),
                    $"the raid's flight in it ({Got()})");
    }

    // (C4: "an arm that turns to a chase (B2), or cannot be on its ring by the time the slowest surface arm is, leaves it; no arm holds on its
    // ring longer than 2 h") Two surface arms and the raid, one on its ring, the other held far off: 2 h after the first reached its ring the far
    // one leaves (a plain chase), the other is released; the boat whose wait turned to a chase leaves its attack.
    public static void AnArmThatTurnsToAChaseLeavesTheAttack()
    {
        Scene s = Arms(Sea("CVBG Midway"), 2, boat: false);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TimedAttack a = Attack(s);
        Assert.True(a.Raid, "(its raid)");
        InterceptTask near = ArmsOf(sim, a).First(t => t.MoverId == s.Surface[0].Id), far = ArmsOf(sim, a).First(t => t.MoverId == s.Surface[1].Id);
        TaskForce farGroup = s.Surface[1];
        DateTime start = sim.State.Now;
        for (int i = 1; i <= 8 && near.Released == default; i++)
        {
            s.Surface[0].Position = near.HoldAt.Value;
            farGroup.Position = OpenAt(sim, s.His.Position, GeoPoint.BearingDeg(s.His.Position, farGroup.Position), 700);
            farGroup.Route.Clear();
            PlanAt(sim, start.AddMinutes(30 * i));
        }
        Assert.True(a.Left.Contains(farGroup.Id) && far.AttackId == 0 && ai.TaskOf(farGroup.Id) is InterceptTask { TargetId: var t } && t == s.His.Id,
                    $"the far arm left it, a plain chase of her ({far.AttackId}, {ai.TaskOf(farGroup.Id)?.Describe(sim.State)}; first on its ring {a.FirstOnRing:HH:mm}, now {sim.State.Now:HH:mm}, "
                    + $"near released {near.Released:HH:mm}, over {a.Why})");
        Assert.True(near.Released != default && (near.Released - a.FirstOnRing).TotalHours <= Rhythm.HoldMostHours + 1e-6 && near.HoldAt == null,
                    $"the other released within 2 h of reaching its ring ({near.Released:HH:mm}, on its ring {a.FirstOnRing:HH:mm})");

        // The boat's wait turned to a chase: it leaves.
        Scene b = Arms(Sea("CVBG Midway"), 1, boat: true);
        TimedAttack ba = Attack(b);
        var boat = (InterceptTask)Ai(b.Sim).TaskOf(b.Boat.Id);
        Assert.True(boat.AttackId == ba.Id, "(the boat its submarine arm)");
        boat.BecomeChase(b.Sim.State, b.Boat);
        PlanAt(b.Sim, b.Sim.State.Now.AddMinutes(30));
        Assert.True(ba.Left.Contains(b.Boat.Id) && boat.AttackId == 0, "the boat turned to a chase: out of the attack");
    }

    // (C5: the same contact; a combined attack does not count as a raid) A surface arm on its ring with the raid: the
    // raid takes off at the last plan that still brings it over her by the contact, with no spotter asked, outside every raid limit: while it
    // forms an everyday raid at another group of his flies (none waits for it), and the attack's bombers still fly an hour after it (the 4 h
    // gap), with a raid at her within 24 h, or with the day's two counter raids spent; they set none of those limits (no counter raid, no
    // everyday raid counted, LastStrike and her 24 h untouched).
    public static void TheBombersTakeOffAtTheReleaseAndAreInTheBattle()
    {
        foreach (string bar in new[] { null, "gap", "target", "counters" })
        {
            Scene s = Arms(Sea("CVBG Midway"), 1, boat: false);
            CampaignSim sim = s.Sim;
            OldAir(sim);
            SideAiState ai = Ai(sim);
            TimedAttack a = Attack(s);
            Assert.True(a.Raid, "(its raid)");
            InterceptTask arm = ArmsOf(sim, a).Single();
            if (bar == null)
            {
                // While it forms: an everyday raid at another group of his worth one flies (his group held by a spotter, the day's time come).
                TaskForce other = RhythmTests.AtSea(sim, "Pearl Harbor Surface Action Group", OpenAt(sim, s.His.Position, GeoPoint.BearingDeg(s.Start, s.End) + 180, 250));
                DailyStrikeTests.AnyTimeToday(sim, Red);
                ai.LastStrike = default;
                sim.State.Now = sim.State.Now.AddMinutes(30);
                sim.State.IntelOf(Red).Spotted[other.Id] = sim.State.Now;
                PlanAt(sim, sim.State.Now);
                Assert.True(a.Over == default && a.RaidFlown == default && ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == other.Id),
                            $"an everyday raid flies while the attack forms ({a.Why}; {string.Join(" | ", ai.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
                other.PortId = sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue).id;
                other.Route.Clear();
            }
            if (bar == "gap")
                ai.LastStrike = sim.State.Now.AddHours(1);
            if (bar == "target")
                ai.Struck[s.His.Id] = sim.State.Now.AddHours(1);
            if (bar == "counters")
                for (int i = 0; i < Rhythm.CounterRaidsPerDay; i++)
                    ai.Rhythm.CounterRaids.Add(sim.State.Now);
            DateTime lastStrike = ai.LastStrike, struck = ai.Struck.TryGetValue(s.His.Id, out DateTime was) ? was : default;
            int counters = ai.Rhythm.CounterRaids.Count, fleetFlown = ai.StrikesToday.TryGetValue(Commander.FleetStrike, out DayStrikes f0) ? f0.Flown : 0;
            DateTime start = sim.State.Now;
            for (int i = 1; i <= 12 && a.RaidFlown == default && a.Raid; i++)
            {
                TaskForce g = s.Surface[0];
                if (arm.HoldAt is GeoPoint hold)
                    g.Position = hold;
                PlanAt(sim, start.AddMinutes(30 * i));
            }
            Assert.True(a.RaidFlown != default && a.ContactDue != default, $"{bar ?? "plain"}: the raid flew ({a.RaidWhy}; contact due {a.ContactDue}; flew {string.Join(",", ai.SquadronFlew.Select(f => $"{f.Key}@{f.Value:HH:mm}"))}; "
                                                                           + $"air {string.Join(",", ai.Tasks.OfType<AirMissionTask>().Select(t => $"{t.SquadronId}:{t.Mission}"))}; refused {string.Join(",", ai.AirRefused.Keys)}; "
                                                                           + $"knevichi {string.Join(",", sim.State.Squadrons.Where(q => q.BaseId == "knevichi").Select(q => q.Id))})");
            double flight = (a.ContactDue - a.RaidDue).TotalHours;
            Assert.True(a.RaidFlown <= a.ContactDue && a.RaidFlown.AddHours(CampaignAI.PlanEveryHours + flight) > a.ContactDue.AddHours(CampaignAI.PlanEveryHours / 2),
                        $"at the last plan in time ({a.RaidFlown:HH:mm}, flight {flight:0.00} h, contact {a.ContactDue:HH:mm})");
            Assert.True(ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == s.His.Id)
                        && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.TargetId == s.His.Id),
                        "launched at her, no spotter asked");
            int fleetNow = ai.StrikesToday.TryGetValue(Commander.FleetStrike, out DayStrikes fleet) && fleet.Day == start.Date ? fleet.Flown : fleetFlown;
            Assert.True(ai.Rhythm.CounterRaids.Count == counters && fleetNow == fleetFlown && ai.LastStrike == lastStrike
                        && (ai.Struck.TryGetValue(s.His.Id, out DateTime now) ? now : default) == struck,
                        $"{bar ?? "plain"}: no raid limit set (counter raids {ai.Rhythm.CounterRaids.Count} of {counters}, fleet {fleetNow} of {fleetFlown}, last {ai.LastStrike:HH:mm} of {lastStrike:HH:mm})");
        }
    }

    // (C3: "The submarine arm lies ahead on his route by B1-B2's rules ... it uses that task force's slot (B1)") The boat's point lies on Midway's
    // route, at least 150 nm ahead of her, a point it reaches an hour before her; her slot used by it, kept for P5.
    public static void TheSubmarineArmLiesAheadOnHisRoute()
    {
        Scene s = Arms(Sea("CVBG Midway"), 1, boat: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TimedAttack a = Attack(s);
        Assert.True(ai.TaskOf(s.Boat.Id) is InterceptTask { WaitAt: GeoPoint wait } boat && boat.AttackId == a.Id, $"the boat waits as its arm: {ai.TaskOf(s.Boat.Id)?.Describe(sim.State)}");
        GeoPoint point = ((InterceptTask)ai.TaskOf(s.Boat.Id)).WaitAt.Value;
        double hers = Rhythm.HoursNear(s.His, point, 2) ?? -1;
        Assert.True(hers >= 0 && GeoPoint.DistanceNm(s.His.Position, point) >= Rhythm.AmbushAheadNm - 1, $"on her route, 150 nm ahead or more ({hers:0.0} h)");
        Assert.True(GeoPoint.DistanceNm(s.Boat.Position, point) / Movement.MapKnots(s.Boat) + Rhythm.AmbushLeadHours <= hers + 1e-6, "reached an hour before her");
        Assert.True(!RhythmOf(sim).SlotFree(ai, s.His) && ai.Rhythm.Ambushes.Single().Sub && Rhythm.SubmarineAhead(sim.State, ai, s.His), "her slot used, kept for P5");
    }

    // --- C6: the call-off -------------------------------------------------------------------------------------------------------------

    // (C6: they call it off) One of two surface arms beaten: the other turns for home (a retreat's respite, its chase given up,
    // not beaten), the raid not flown, the attack over, the region where she is quiet for Back. (Only when beaten) Drawn: nothing
    // changes for the other arm, no quiet. Won: the other presses on as a chase.
    // At a peak, the peak's arrivals still come in that quiet.
    // ((1.0.4, the statistics study's tuning) The scene's peak brings a submarine arm, which a peak no longer does (Rhythm.NoPeakSubmarines): run with that rule off, the calling off is what it shows.
    public static void TheFirstArmBeatenCallsItOff()
    {
        bool rule = Rhythm.NoPeakSubmarines;
        Rhythm.NoPeakSubmarines = false;
        try
        {
            TheFirstArmBeatenCallsItOffScene();
        }
        finally
        {
            Rhythm.NoPeakSubmarines = rule;
        }
    }

    private static void TheFirstArmBeatenCallsItOffScene()
    {
        foreach (string how in new[] { "lost", "drew", "won" })
        {
            Scene s = Arms(Sea("CVBG Midway"), 2, boat: false);
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            TimedAttack a = Attack(s);
            TaskForce beaten = s.Surface[0], other = s.Surface[1];
            Rhythm.AfterBattleOrders(sim.State, Red, enemyLost: how == "lost", draw: how == "drew", new List<TaskForce> { s.His }, new List<TaskForce> { beaten });
            if (how == "won")
            {
                Assert.True(a.Over != default && ai.TaskOf(other.Id) is InterceptTask { AttackId: 0, HoldAt: null } chase && chase.TargetId == s.His.Id,
                            $"won: the other presses on as a chase ({ai.TaskOf(other.Id)?.Describe(sim.State)})");
                continue;
            }
            // ((Only when beaten) A draw changes nothing: the other arm still the attack's, holding; no quiet.)
            if (how == "drew")
            {
                Assert.True(a.Over == default && ai.TaskOf(other.Id) is InterceptTask { AttackId: var id } && id == a.Id && !ai.Retreated.ContainsKey(other.Id)
                            && !Rhythm.Quiet(sim.State, ai, s.Region),
                            $"drew: the other arm keeps coming, no quiet ({a.Why}; {ai.TaskOf(other.Id)?.Describe(sim.State)})");
                continue;
            }
            Assert.True(ai.TaskOf(other.Id) is ReturnTask && ai.Retreated.ContainsKey(other.Id) && InterceptTask.GaveUp(ai, sim.State, other.Id, s.His.Id)
                        && !ai.Rhythm.BeatenAt.ContainsKey(other.Id), $"{how}: the other home, its respite, not beaten ({ai.TaskOf(other.Id)?.Describe(sim.State)})");
            Assert.True(a.Over == sim.State.Now && a.Why.StartsWith("called off") && a.RaidFlown == default && ai.Rhythm.CounterRaids.Count == 0, $"{how}: called off, the raid unflown ({a.Why})");
            Assert.True(Rhythm.Quiet(sim.State, ai, s.Region) && ai.Rhythm.QuietUntil[s.Region] == sim.State.Now.AddHours(Rhythm.Of(sim.State).BackHours), $"{how}: her region quiet for Back");
        }

        // At a peak: the peak's arrivals still come.
        Scene p = Arms(Find("CVBG Midway"), 0, boat: true);
        CampaignSim ps = p.Sim;
        SideAiState pai = Ai(ps);
        DateTime due = ps.State.Now;
        pai.Rhythm.Peak = new Peak { Due = due, Region = p.Region, Factor = Rhythm.Of(ps.State).PeakFactor, PlannedAt = due.AddDays(-1) };
        PlanAt(ps, due);
        TimedAttack pa = pai.Rhythm.Attacks.Single();
        Rhythm.AfterBattleOrders(ps.State, Red, enemyLost: true, draw: false, new List<TaskForce> { p.His }, new List<TaskForce> { p.Boat });
        Assert.True(pa.Over != default && Rhythm.Quiet(ps.State, pai, p.Region), "(called off at the peak, quiet)");
        int before = pai.Arrivals.Count(x => x.Purpose == ArrivalPurpose.Peak);
        PlanAt(ps, due.AddMinutes(30));
        Assert.True(pai.Arrivals.Count(x => x.Purpose == ArrivalPurpose.Peak) > before, "the peak's arrivals still come in the quiet");
    }

    // --- Tops, the end, his submarines ----------------------------------------------------------------------------------------------

    // (C2, My calls: "every arm of a timed attack count[s] in the region's share and stay[s] under the top of the group it goes at") DESRON 15
    // and the arms the share sends: their strength together under her top; a free group too strong for what is left is not an arm.
    public static void ATimedAttackStaysUnderHisGroupsTop()
    {
        foreach (bool career in new[] { false, true })
        {
            Scene s = Arms(Sea("DESRON 15", mode: career ? CampaignMode.Career : CampaignMode.TheatreCommander), 2, boat: true, share: 0.6);
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            RollTo(sim, s.His);
            PlanAt(sim, sim.State.Now);
            TimedAttack a = Rhythm.AttackOn(ai, s.His);
            double top = Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, s.His);
            double sent = ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == s.His.Id && !t.Homeward)
                .Sum(t => Commander.StrengthOf(sim.Catalog, sim.State.TaskForces.First(g => g.Id == t.MoverId)));
            Assert.True(sent <= top + 1e-6, $"{(career ? "Career" : "Theatre")}: what is sent at her under her top ({sent:0} of {top:0}; attack {a?.Id})");
        }
    }

    // (C7: "An attack ends when he enters port ... Then its arms' tasks end ... never left as plain chases that reach him one by one") Midway
    // in port at the next plan: the attack over, no arm chasing her, the raid unflown and unspent.
    public static void HeEntersPortAndTheAttackEnds()
    {
        Scene s = Arms(Sea("CVBG Midway"), 1, boat: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TimedAttack a = Attack(s);
        BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), s.His.Position)).First();
        s.His.PortId = port.id;
        s.His.Position = sim.State.Position(port);
        s.His.Route.Clear();
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(a.Over != default && a.Why == "he entered port", $"over ({a.Why})");
        Assert.True(!ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == s.His.Id && (s.Surface.Any(g => g.Id == t.MoverId) || t.MoverId == s.Boat.Id)),
                    "no arm left chasing her");
        Assert.True(a.RaidFlown == default && ai.Rhythm.CounterRaids.Count == 0, "the raid unflown and unspent");
    }

    // (P4: the 16 h end cut off a released attack; B2: the 16 h counts from ChaseSince or Released) 16 h after it
    // formed, an attack still forming ends and its arms turn away; one already released ends as an attack but its arms run on as chases of
    // her, their own 16 h from their release.
    public static void AReleasedAttackRunsOnPast16Hours()
    {
        foreach (bool released in new[] { true, false })
        {
            Scene s = Arms(Sea("CVBG Midway"), 2, boat: false);
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            TimedAttack a = Attack(s);
            InterceptTask arm = ArmsOf(sim, a).First();
            a.FormedAt = sim.State.Now.AddHours(-Rhythm.AttackHours);
            if (released)
            {
                foreach (InterceptTask each in ArmsOf(sim, a))
                {
                    each.Released = sim.State.Now;
                    each.HoldAt = null;
                    each.HoldBearing = null;
                }
                a.ReleasedAt = sim.State.Now;
                a.ContactDue = sim.State.Now.AddHours(1.5);
            }
            PlanAt(sim, sim.State.Now.AddMinutes(30));
            // (Its own chase going on, let go from the attack; else that chase over.)
            bool chasing = ReferenceEquals(ai.TaskOf(arm.MoverId), arm) && arm.AttackId == 0 && !arm.Homeward && arm.TargetId == s.His.Id;
            Assert.True(a.Over != default && (released ? chasing : !ai.Tasks.Contains(arm)),
                        $"{(released ? "released: its arms run on as chases" : "still forming: its arms turn away")} ({a.Why}; {ai.TaskOf(arm.MoverId)?.Describe(sim.State)})");
        }
    }

    // (P4, fidelity: the aim is one battle: every arm is inside the join distance when the contact opens)
    // In open ocean an attack at Pearl Harbor's group with its surface arm far out (600 nm off her quarter): the submarine arm drawn as an
    // arrival waits no nearer than where she comes when that arm can close to her (its closing time plus a plan); none so far on, the arrival
    // is no arm. Never the nearest point 150 nm ahead, where she would meet the boat alone hours before the surface arm.
    public static void ASubmarineArrivalArmWaitsForTheSurfaceArms()
    {
        Scene o = Arms(Find("Pearl Harbor Surface Action Group", openOcean: true, redClearNm: 0), 1, boat: false, share: 0.8);
        CampaignSim sim = o.Sim;
        SideAiState ai = Ai(sim);
        TimedAttack a = Attack(o);
        TaskForce arm = o.Surface[0];
        Assert.True(ArmsOf(sim, a).Any(t => t.MoverId == arm.Id), "(its surface arm)");
        arm.Position = OpenAt(sim, o.His.Position, GeoPoint.BearingDeg(o.Start, o.End) + 150, 600);
        arm.Route.Clear();
        RhythmOf(sim).Measure(Red, Ai(sim));
        double closing = RhythmOf(sim).ClosingHours(arm, o.His);
        RegionPace pace = RhythmTests.Pace(sim, o.Region);
        double nearest = RhythmOf(sim).WaitPoints(Red, ai, o.His, null).Select(w => w.Hours).DefaultIfEmpty(-1).First();
        Assert.True(nearest >= 0 && nearest < closing + CampaignAI.PlanEveryHours, $"(the nearest wait point {nearest:0.0} h on, sooner than the arm closes, {closing:0.0} h)");
        Arrival drawn = RhythmOf(sim).Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(o.His.Id), 0);
        Assert.True(drawn != null, "(an arrival drawn at her)");
        double? hers = drawn.WaitAt is GeoPoint w0 ? Rhythm.HoursNear(o.His, w0, 2) : null;
        Assert.True(drawn.AttackId == 0 || hers >= closing + CampaignAI.PlanEveryHours - 0.1,
                    $"its submarine arm waits where the surface arm can close first, or is no arm ({drawn.AttackId}, its point {hers:0.0} h on, the arm {closing:0.0} h)");
    }

    // (P4, fidelity: the aim is one battle) An attack at Midway whose submarine arm already waits ahead: a free
    // surface group far astern of her, that could not close on her before she reaches the boat, is not taken as its surface arm.
    public static void ASurfaceArmTooLateForTheBoatIsNoArm()
    {
        Scene s = Arms(Sea("CVBG Midway"), 0, boat: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TimedAttack a = Attack(s);
        Assert.True(a.SubArm == s.Boat.Id && ai.TaskOf(s.Boat.Id) is InterceptTask { WaitAt: not null }, "(its boat waits ahead)");
        double top = Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, s.His);
        TaskForce late = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                         && !sim.State.Definition.patrols.Any(p => p.force == t.Name) && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                                         && Commander.StrengthOf(sim.Catalog, t) < 0.4 * top);
        Free(sim, late, OpenAt(sim, s.His.Position, GeoPoint.BearingDeg(s.Start, s.End) + 180, 450));
        double boat = Rhythm.HoursNear(s.His, ((InterceptTask)ai.TaskOf(s.Boat.Id)).WaitAt.Value, Rhythm.AmbushTurnNm) ?? -1;
        Assert.True(RhythmOf(sim).ClosingHours(late, s.His) > boat - CampaignAI.PlanEveryHours, $"(it could not close first: {RhythmOf(sim).ClosingHours(late, s.His):0.0} h against the boat's {boat:0.0} h)");
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(!(ai.TaskOf(late.Id) is InterceptTask { AttackId: var id } && id == a.Id), $"too late for the boat: not its arm ({ai.TaskOf(late.Id)?.Describe(sim.State)})");
    }

    // (R8 g: Red Storm Rising's ordinary-day attacks ended "too few arms" because their arrival arm was a lone ship, which Home's
    // lone-ship rule sends home before it is sent at him) Red's surface templates trimmed to one ship: an everyday arrival at Midway on the
    // attack's roll is no arm and forms no attack; Commander.SortieClasses: one escort no, two yes.
    public static void ALoneShipArrivalIsNoArm()
    {
        Scene e = Find("CVBG Midway");
        CampaignSim es = e.Sim;
        RhythmTests.Busy(es);
        List<string> escorts = es.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null).SelectMany(t => t.Ships).Select(h => h.UnitIni)
            .Where(u => Commander.RoleOf(es.State, es.Catalog, u) == Commander.ShipRole.Escort).Distinct().Take(2).ToList();
        Assert.True(escorts.Count == 2 && !Commander.SortieClasses(es.State, es.Catalog, new List<string> { escorts[0] })
                    && Commander.SortieClasses(es.State, es.Catalog, new List<string> { escorts[0], escorts[1] }), "one escort is no group fit to sail, two are");
        // (Its submarine templates emptied, none buildable: the arrival is a surface one.)
        var kept = new List<(GroupTemplateDefinition T, int[] Size, List<int[]> Counts, List<GroupSlotDefinition> Slots)>();
        foreach (GroupTemplateDefinition t in GroupTemplates.Of(es.State, Red))
        {
            kept.Add((t, t.size, t.slots.Select(s => s.count).ToList(), t.slots));
            if (t.kind == "submarine")
            {
                t.slots = new List<GroupSlotDefinition>();
                continue;
            }
            t.size = new[] { 1, 1 };
            for (int i = 0; i < t.slots.Count; i++)
                t.slots[i].count = i == 0 ? new[] { 1, 1 } : new[] { 0, 0 };
        }
        try
        {
            RollTo(es, e.His);
            RhythmOf(es).Measure(Red, Ai(es));
            RegionPace pace = RhythmTests.Pace(es, e.Region);
            Arrival drawn = RhythmOf(es).Draw(Red, Ai(es), pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(e.His.Id), 0);
            Assert.True(drawn != null && drawn.Classes.Count == 1 && es.AI.Cast.KindOf(drawn.Classes) != ContactKind.Submarine, $"(a lone ship drawn: {drawn?.TemplateId} {drawn?.Classes.Count})");
            Assert.True(drawn.AttackId == 0 && Rhythm.AttackOn(Ai(es), e.His) == null, $"a lone ship: no arm, no attack ({drawn.AttackId})");
        }
        finally
        {
            foreach (var k in kept)
            {
                k.T.slots = k.Slots;
                k.T.size = k.Size;
                for (int i = 0; i < k.T.slots.Count; i++)
                    k.T.slots[i].count = k.Counts[i];
            }
        }
    }

    // (A group that is part of a combined attack stays with it until the attack ends; other groups defend
    // the base; R8 g found Defend taking an attack's arrival arm before SendArrivals sent it) Red's groups busy; an attack at Midway
    // with its raid and an arrival arm placed 60 nm off DESRON 15, which sails 80 nm off a red naval base, another strong red group 250 nm off
    // him: the arm is not sent at DESRON (with the rule off it is: the nearest), the other group is; once the attack is over, the arm is free
    // again and Defend sends it.
    // ((1.0.4, the statistics study's tuning) The scene's second red group is a capital group in port, which the share no longer sends (Rhythm.CapitalsForPeaksOnly): run with that rule off, the arm staying with its attack is what it shows.
    public static void AnArmStaysWithItsAttackAndAnotherDefends()
    {
        bool rule = Rhythm.CapitalsForPeaksOnly;
        Rhythm.CapitalsForPeaksOnly = false;
        try
        {
            AnArmStaysWithItsAttackAndAnotherDefendsScene();
        }
        finally
        {
            Rhythm.CapitalsForPeaksOnly = rule;
        }
    }

    private static void AnArmStaysWithItsAttackAndAnotherDefendsScene()
    {
        Scene s = Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        TaskForce desron = RhythmTests.Group(sim, "DESRON 15");
        double need = 1.3 * Commander.StrengthOf(sim.Catalog, desron);
        List<TaskForce> strong = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                                 && !sim.State.Definition.patrols.Any(p => p.force == t.Name) && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                                                 && Commander.StrengthOf(sim.Catalog, t) >= need)
            .OrderBy(t => t.Id).Take(2).ToList();
        Assert.True(strong.Count == 2, $"(two red groups strong enough for DESRON 15: {strong.Count})");
        GeoPoint? spot = null;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red).OrderBy(b => b.id, StringComparer.Ordinal))
        {
            for (int bearing = 0; bearing < 360 && spot == null; bearing += 30)
            {
                GeoPoint p = GeoPoint.Offset(sim.State.Position(b), bearing, 80);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && GeoPoint.DistanceNm(p, s.His.Position) > 300
                    && sim.Orders.Nav.IsOpenWater(GeoPoint.Offset(p, bearing, 60), NavGrid.OpenWaterDepthM) && sim.Orders.Nav.IsOpenWater(GeoPoint.Offset(p, bearing, 250), NavGrid.OpenWaterDepthM))
                    spot = p;
            }
            if (spot != null)
                break;
        }
        Assert.True(spot != null, "(open water 80 nm off a red naval base)");
        GeoPoint at = spot.Value;
        RhythmTests.AtSea(sim, "DESRON 15", at);
        double outward = GeoPoint.BearingDeg(sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red)
                                                 .Select(b => sim.State.Position(b)).OrderBy(b => GeoPoint.DistanceNm(b, at)).First(), at);
        TaskForce arm = Free(sim, strong[0], OpenAt(sim, at, outward, 60)), other = Free(sim, strong[1], OpenAt(sim, at, outward, 250));
        // (Red's depots each guarded by a third group, as Arms does: the two are not taken for it.)
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red))
            if (sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && t != arm && t != other && t.Convoy == null && t.Ships.Count > 0
                                                        && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = sim.State.Position(depot), Since = sim.State.Now });
            }
        TimedAttack a = RhythmOf(sim).Form(Red, ai, s.His, null, raid: true);
        var arrival = new Arrival { Id = sim.State.NextId(), SideId = Red, Purpose = ArrivalPurpose.Everyday, Region = s.Region, TargetId = s.His.Id, GroupId = arm.Id,
                                    AttackId = a.Id, Decided = sim.State.Now, Due = sim.State.Now, PlacedAt = sim.State.Now };
        arrival.Classes.AddRange(arm.Ships.Select(h => h.UnitIni));
        ai.Arrivals.Add(arrival);
        void Seen() => sim.State.IntelOf(Red).Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = desron.Ships.Count };
        bool AtDesron(TaskForce t) => ai.TaskOf(t.Id) is InterceptTask { Homeward: false, TargetId: var target } && target == desron.Id;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Seen();
        PlanAt(sim, sim.State.Now);
        Assert.True(!AtDesron(arm), $"the attack's arm stays with it: {ai.TaskOf(arm.Id)?.Describe(sim.State)}");
        Assert.True(ai.Tasks.Any(t => t is InterceptTask { Homeward: false } i && i.TargetId == desron.Id && i.MoverId != arm.Id),
                    $"another group defends instead: {ai.TaskOf(other.Id)?.Describe(sim.State)}");

        // The attack over: the arm free again.
        // ((1.0.1, game master takeover, package 1) Red's round is the game master's: the depots' guards above were let go at its first plan
        // (RetireOld), and its own sends (an everyday arrival placed meanwhile, the share) go before the defence. Every red group but the arm is
        // made busy again; the arm is free: either Defend sends it, as its uncounted home defence, or the game master's own send met him first
        // and the defence added nothing.)
        ai.Tasks.RemoveAll(t => t.MoverId == arm.Id || t is InterceptTask i && i.TargetId == desron.Id);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t != arm))
        {
            ai.Tasks.RemoveAll(x => x.MoverId == t.Id);
            ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = t.Id, Since = sim.State.Now });
        }
        arrival.Sent = false;
        if (a.Over == default)
            Rhythm.End(sim.State, ai, a, "it ran out", plain: true);
        arm.Route.Clear();
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Seen();
        PlanAt(sim, sim.State.Now);
        List<InterceptTask> atDesron = ai.Tasks.OfType<InterceptTask>().Where(i => !i.Homeward && i.TargetId == desron.Id).ToList();
        Assert.True(!Rhythm.AttackArm(ai, arm.Id) && atDesron.Count >= 1
                    && (AtDesron(arm) ? ai.TaskOf(arm.Id) is InterceptTask { HomeDefence: true } : atDesron.All(i => !i.HomeDefence) && !(ai.TaskOf(arm.Id) is InterceptTask { Homeward: false })),
                    $"the attack over, the arm is free: Defend sends it, or the game master's own send went first ({ai.TaskOf(arm.Id)?.Describe(sim.State)}, arrival's attack {arrival.AttackId}; at DESRON: "
                    + string.Join("; ", ai.Tasks.OfType<InterceptTask>().Where(i => i.TargetId == desron.Id).Select(i => $"{i.Describe(sim.State)} {i.Why}")) + ")");
    }

    // ((A combined attack and his landing: the arm stays) As AnArmStaysWithItsAttackAndAnotherDefends, the threat his landing force
    // (battalions aboard, identified, on its way to take the red naval base 80 nm off): the attack's arm 60 nm off it is not sent at it, another
    // red group is (the defence against a landing, AgainstLanding); the attack over, the arm is free and Defend sends it. No code change: Defend's
    // Free already refuses an unsent arm (Commander.AttackArrival).
    public static void AnArmStaysWithItsAttackWhenHisLandingSails()
    {
        Scene s = Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        TaskForce landing = sim.State.TaskForces.FirstOrDefault(t => t.SideId == "blue" && t != s.His && t.Convoy == null && sim.Invasions.Battalions(t) > 0);
        Assert.True(landing != null, "(a landing force of his)");
        List<TaskForce> strong = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && Commander.ShareSends(sim.State, sim.Catalog, ai, t)
                                                                 && !sim.State.Definition.patrols.Any(p => p.force == t.Name) && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni))
            .OrderByDescending(t => Commander.StrengthOf(sim.Catalog, t)).ThenBy(t => t.Id).Take(2).ToList();
        Assert.True(strong.Count == 2, $"(two red surface groups: {strong.Count})");
        GeoPoint? spot = null;
        BaseDefinition target = null;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red).OrderBy(b => b.id, StringComparer.Ordinal))
        {
            for (int bearing = 0; bearing < 360 && spot == null; bearing += 30)
            {
                GeoPoint p = GeoPoint.Offset(sim.State.Position(b), bearing, 80);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && GeoPoint.DistanceNm(p, s.His.Position) > 300
                    && sim.Orders.Nav.IsOpenWater(GeoPoint.Offset(p, bearing, 60), NavGrid.OpenWaterDepthM) && sim.Orders.Nav.IsOpenWater(GeoPoint.Offset(p, bearing, 250), NavGrid.OpenWaterDepthM))
                    spot = p;
            }
            if (spot != null)
            {
                target = b;
                break;
            }
        }
        Assert.True(spot != null, "(open water 80 nm off a red naval base)");
        GeoPoint at = spot.Value;
        RhythmTests.AtSea(sim, landing.Name, at);
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = target.id, Point = sim.State.Position(target) };
        double outward = GeoPoint.BearingDeg(sim.State.Position(target), at);
        TaskForce arm = Free(sim, strong[0], OpenAt(sim, at, outward, 60)), other = Free(sim, strong[1], OpenAt(sim, at, outward, 250));
        foreach (BaseDefinition depot in sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red))
            if (sim.State.TaskForces.FirstOrDefault(t => t.SideId == Red && t != arm && t != other && t.Convoy == null && t.Ships.Count > 0
                                                        && !ai.Tasks.Any(x => x is StationTask { Guard: true } && x.MoverId == t.Id)) is TaskForce guard)
            {
                ai.Tasks.RemoveAll(x => x.MoverId == guard.Id);
                ai.Tasks.Add(new StationTask { Id = sim.State.NextId(), MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = sim.State.Position(depot), Since = sim.State.Now });
            }
        TimedAttack a = RhythmOf(sim).Form(Red, ai, s.His, null, raid: true);
        var arrival = new Arrival { Id = sim.State.NextId(), SideId = Red, Purpose = ArrivalPurpose.Everyday, Region = s.Region, TargetId = s.His.Id, GroupId = arm.Id,
                                    AttackId = a.Id, Decided = sim.State.Now, Due = sim.State.Now, PlacedAt = sim.State.Now };
        arrival.Classes.AddRange(arm.Ships.Select(h => h.UnitIni));
        ai.Arrivals.Add(arrival);
        void Seen() => sim.State.IntelOf(Red).Contacts[landing.Id] = new Contact { MoverId = landing.Id, Kind = ContactKind.Surface, Position = landing.Position, LastSeen = sim.State.Now,
                                                                                 Count = landing.Ships.Count, Identified = true };
        bool AtLanding(TaskForce t) => ai.TaskOf(t.Id) is InterceptTask { Homeward: false, TargetId: var x } && x == landing.Id;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Seen();
        PlanAt(sim, sim.State.Now);
        Assert.True(Rhythm.AttackArm(ai, arm.Id) && !AtLanding(arm), $"the attack's arm stays with it: {ai.TaskOf(arm.Id)?.Describe(sim.State)}");
        Assert.True(ai.Tasks.Any(t => t is InterceptTask { Homeward: false, AgainstLanding: true } i && i.TargetId == landing.Id && i.MoverId != arm.Id),
                    $"another group meets the landing: {ai.TaskOf(other.Id)?.Describe(sim.State)}");

        // The attack over: the arm free again.
        ai.Tasks.RemoveAll(t => t.MoverId == arm.Id || t is InterceptTask i && i.TargetId == landing.Id);
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = other.Id, Since = sim.State.Now });
        arrival.Sent = false;
        if (a.Over == default)
            Rhythm.End(sim.State, ai, a, "it ran out", plain: true);
        arm.Route.Clear();
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Seen();
        PlanAt(sim, sim.State.Now);
        Assert.True(AtLanding(arm), $"the attack over, the arm is free: Defend sends it at the landing ({ai.TaskOf(arm.Id)?.Describe(sim.State)})");
    }

    // (A group that is part of a combined attack stays with it until the attack ends; in P5 Cast.RemoveRefusal
    // had no check for it, so Rhythm's cut and Leave could take an arm off the map) An arrival arm placed for a live attack at Midway, not yet
    // sent, in open water 80 nm off a red naval base far from him, with no use for longer than the Back hours: it is not removed (refused "an
    // attack's arm"); once the attack is over it may leave and does.
    public static void AnUnsentArmNeverLeavesTheMapWhileItsAttackRuns()
    {
        Scene s = Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        RhythmTests.Busy(sim);
        TaskForce armGroup = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                                              && !sim.State.Definition.patrols.Any(p => p.force == t.Name))
            .OrderBy(t => t.Id).First();
        GeoPoint? spot = null;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Red)
                     .OrderByDescending(b => GeoPoint.DistanceNm(sim.State.Position(b), s.His.Position)))
        {
            for (int bearing = 0; bearing < 360 && spot == null; bearing += 30)
            {
                GeoPoint p = GeoPoint.Offset(sim.State.Position(b), bearing, 80);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)
                    && sim.State.TaskForces.Where(t => t.SideId != Red && t.Ships.Count > 0).All(t => GeoPoint.DistanceNm(t.Position, p) > 400))
                    spot = p;
            }
            if (spot != null)
                break;
        }
        Assert.True(spot != null, "(open water 80 nm off a red naval base, far from every blue group)");
        TaskForce arm = Free(sim, armGroup, spot.Value);
        SideIntel blue = sim.State.IntelOf(sim.State.PlayerSideId);
        blue.Contacts.Remove(arm.Id);
        blue.Datums.Remove(arm.Id);
        blue.Spotted.Remove(arm.Id);
        TimedAttack a = RhythmOf(sim).Form(Red, ai, s.His, null, raid: false);
        var arrival = new Arrival { Id = sim.State.NextId(), SideId = Red, Purpose = ArrivalPurpose.Everyday, Region = s.Region, TargetId = s.His.Id, GroupId = arm.Id,
                                    AttackId = a.Id, Decided = sim.State.Now.AddDays(-2), Due = sim.State.Now.AddDays(-2), PlacedAt = sim.State.Now.AddDays(-2) };
        arrival.Classes.AddRange(arm.Ships.Select(h => h.UnitIni));
        ai.Arrivals.Add(arrival);
        ai.Rhythm.NoUseSince[arm.Id] = sim.State.Now.AddHours(-2 * Math.Max(Cast.DefaultBackHours, Rhythm.Of(sim.State).BackHours));
        Assert.True(a.Over == default && !arrival.Sent, "(the attack under way, its arm not yet sent)");
        string why = sim.AI.Cast.RemoveRefusal(arm);
        Assert.True(why == "an attack's arm", $"an unsent arm of a live attack never leaves: {why ?? "it may leave"}");
        Assert.True(sim.AI.Cast.RemoveQuietly(arm) != null && sim.State.TaskForces.Contains(arm), "and is not taken off the map");

        Rhythm.End(sim.State, ai, a, "it ran out", plain: true);
        arrival.Sent = false;
        why = sim.AI.Cast.RemoveRefusal(arm);
        Assert.True(why == null, $"the attack over, it may leave: {why}");
        Assert.True(sim.AI.Cast.RemoveQuietly(arm) == null && !sim.State.TaskForces.Contains(arm), "and it leaves");
    }

    // (P4, the corridor: a targeted unit test for the hold ring's led-point corridor
    // fix) A surface arm off its ring on Midway's side towards her nearest port (in her corridor), 15 to 80 nm outside the ring: the point it
    // is led to (Rhythm.Hold's HoldAt) is never in her corridor, nor its point on the ring (with the led point's corridor test off, the arm
    // 15 nm out is led into it).
    public static void AnArmOffItsRingIsNeverLedThroughHisCorridor()
    {
        Scene s = Arms(Sea("CVBG Midway"), 1, boat: false);
        CampaignSim sim = s.Sim;
        TaskForce arm = s.Surface[0];
        GeoPoint home = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) is string o && sim.State.IsPlayerSide(o))
            .Select(b => sim.State.Position(b)).OrderBy(b => GeoPoint.DistanceNm(b, s.His.Position)).First();
        double toHome = GeoPoint.BearingDeg(s.His.Position, home);
        int tried = 0, led = 0;
        foreach (double off in new[] { 0.0, 20, -20, 40, -40, 60, -60 })
        foreach (double outside in new[] { 15.0, 30, 80 })
        {
            GeoPoint at = GeoPoint.Offset(s.His.Position, toHome + off, RhythmOf(sim).HoldNm(s.His, arm, s.His.Position) + outside);
            if (!sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM) || !RhythmOf(sim).InCorridor(at, s.His))
                continue;
            arm.Position = at;
            var chase = new InterceptTask { MoverId = arm.Id, TargetId = s.His.Id };
            if (!(RhythmOf(sim).Hold(s.His, arm, chase, new List<double>()) is GeoPoint p))
                continue;
            tried++;
            if (chase.HoldAt is GeoPoint hold && GeoPoint.DistanceNm(hold, p) > 1)
                led++;
            Assert.True(!RhythmOf(sim).InCorridor(p, s.His) && !(chase.HoldAt is GeoPoint h && RhythmOf(sim).InCorridor(h, s.His)),
                        $"off {off:0}: its ring point and the point it is led to outside her corridor (ring {p}, led {chase.HoldAt})");
        }
        Assert.True(tried > 0 && led > 0, $"(arms tried in her corridor: {tried}, led off the ring: {led})");
    }

    // (Standing-patrol boats: any combined attack) A red boat on its campaign.json standing patrol (not a hold one) 60 nm abeam
    // of Midway's route 360 nm ahead, a free surface group off her: on the attack's roll the attack takes the patrol boat as its submarine arm;
    // when the attack ends (she enters port) the boat is back on its patrol. Off the roll the share alone leaves it on its patrol. Its patrol
    // made a hold one, it is never taken.
    public static void AStandingPatrolBoatJoinsAnAttackAndGoesBack()
    {
        foreach (string how in new[] { "arm", "share", "hold", "evaded", "fought" })
        {
            Scene s = Arms(Sea("CVBG Midway"), 1, boat: false);
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            double top = Rhythm.Of(sim.State).High * Commander.StrengthOf(sim.Catalog, s.His);
            PatrolDefinition patrol = sim.State.Definition.patrols.First(p => !p.hold && sim.State.TaskForces.Any(t => t.SideId == Red && t.Name == p.force && t.Ships.Count > 0
                && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)) && !t.Ships.Any(h => h.UnitIni.Contains("_ssbn")) && Commander.StrengthOf(sim.Catalog, t) < 0.4 * top));
            TaskForce boat = sim.State.TaskForces.First(t => t.SideId == Red && t.Name == patrol.force);
            Rhythm.AheadPoint ahead = RhythmOf(sim).Ahead(ai, s.His).First(p => p.Nm >= 360);
            Free(sim, boat, OpenAt(sim, ahead.At, GeoPoint.BearingDeg(s.Start, s.End) + 90, 60));
            var task = new PatrolTask { Id = sim.State.NextId(), MoverId = boat.Id, Since = sim.State.Now };
            task.Points.AddRange(patrol.points.Select(p => new GeoPoint(p[0], p[1])));
            ai.Tasks.Add(task);
            if (how == "share")
            {
                RollTo(sim, s.His, want: false);
                PlanAt(sim, sim.State.Now);
                Assert.True(ai.TaskOf(boat.Id) is PatrolTask, $"off the attack's roll: the share leaves {boat.Name} on its patrol ({ai.TaskOf(boat.Id)?.Describe(sim.State)})");
                continue;
            }
            if (how == "hold")
            {
                patrol.hold = true;
                try
                {
                    RollTo(sim, s.His);
                    PlanAt(sim, sim.State.Now);
                    TimedAttack held = Rhythm.AttackOn(ai, s.His);
                    Assert.True(held == null || held.SubArm != boat.Id, $"a hold patrol's boat: never its arm ({ai.TaskOf(boat.Id)?.Describe(sim.State)})");
                }
                finally
                {
                    patrol.hold = false;
                }
                continue;
            }
            if (how == "evaded" || how == "fought")
            {
                // (The share's own filters: a boat he evaded (a quiet disengagement), or one that fought
                // him lately while under InterceptShare of him, is never its arm.)
                if (how == "evaded")
                    sim.State.Disengaged.Add(new Disengagement { A = s.His.Id, B = boat.Id, Until = sim.State.Now.AddHours(6), Quiet = true, CloseNm = 40 });
                else
                {
                    Assert.True(Commander.StrengthOf(sim.Catalog, boat) < Commander.InterceptShare * Commander.StrengthOf(sim.Catalog, s.His), "(the boat under InterceptShare of him)");
                    ai.Rhythm.FoughtAt[InterceptTask.ChaseKey(boat.Id, s.His.Id)] = sim.State.Now;
                }
                RollTo(sim, s.His);
                PlanAt(sim, sim.State.Now);
                TimedAttack evaded = Rhythm.AttackOn(ai, s.His);
                Assert.True(evaded == null || evaded.SubArm != boat.Id, $"a boat {(how == "evaded" ? "he evaded" : "that fought him lately, weak")}: never its arm ({ai.TaskOf(boat.Id)?.Describe(sim.State)})");
                continue;
            }
            TimedAttack a = Attack(s);
            Assert.True(a.SubArm == boat.Id && ai.TaskOf(boat.Id) is InterceptTask { WaitAt: not null, AttackId: var id } && id == a.Id,
                        $"the patrol boat its submarine arm, waiting ahead ({ai.TaskOf(boat.Id)?.Describe(sim.State)}, arm {a.SubArm})");
            // (Whichever way its chase ends, no known group's next mission for it (a shadow, a lane raid): its patrol is its job.)
            Assert.True(boat.AtSea, "(at sea)");
            Rhythm.MarkJobDone(sim.State, ai, boat, s.His.Id);
            Assert.True(!ai.Rhythm.JobDone.ContainsKey(boat.Id), "its job done: no known group's mission for a standing patrol's boat");
            BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), s.His.Position)).First();
            s.His.PortId = port.id;
            s.His.Position = sim.State.Position(port);
            s.His.Route.Clear();
            PlanAt(sim, sim.State.Now.AddMinutes(30));
            Assert.True(a.Over != default, $"(the attack over: {a.Why})");
            if (!(ai.TaskOf(boat.Id) is PatrolTask))
                PlanAt(sim, sim.State.Now.AddMinutes(30));
            Assert.True(ai.TaskOf(boat.Id) is PatrolTask && !ai.Rhythm.JobDone.ContainsKey(boat.Id) && boat.Name == patrol.force,
                        $"the attack over: back on its patrol ({ai.TaskOf(boat.Id)?.Describe(sim.State)})");
        }
    }

    // ((Fidelity) "Goes back to its patrol" is the boats': a red SURFACE group of a
    // campaign.json standing patrol (East Asia's Missile Cruiser Brigade and the like) whose chase of Midway ends at sea still gets
    // D1 (its job done: shadow, lane raid or attack at the next plan); a patrol boat does not.)
    public static void ASurfacePatrolForceWhoseChaseEndsKeepsItsJobDone()
    {
        Scene s = Arms(Sea("CVBG Midway"), 1, boat: false);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TaskForce surface = sim.State.TaskForces.First(t => t.SideId == Red && t.Ships.Count > 0 && !t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))
                                                             && sim.State.Definition.patrols.Any(p => !p.hold && p.force == t.Name));
        TaskForce boat = sim.State.TaskForces.First(t => t.SideId == Red && t.Ships.Count > 0 && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))
                                                          && sim.State.Definition.patrols.Any(p => !p.hold && p.force == t.Name));
        foreach (TaskForce group in new[] { surface, boat })
        {
            Free(sim, group, OpenAt(sim, s.His.Position, 90, 150));
            Assert.True(group.AtSea, $"(at sea: {group.Name})");
            Rhythm.MarkJobDone(sim.State, ai, group, s.His.Id);
        }
        Assert.True(ai.Rhythm.JobDone.ContainsKey(surface.Id), $"a surface patrol force's chase over: its job done, D1 ({surface.Name})");
        Assert.True(!ai.Rhythm.JobDone.ContainsKey(boat.Id), $"a standing patrol's boat: no known group's mission, back to its patrol ({boat.Name})");
    }

    // (C1: "Never at his submarines or convoys") His submarine group at sea with red's free groups in reach, on the attack's roll: no attack;
    // an everyday arrival at it on the roll: none either.
    public static void NoTimedAttackOnHisSubmarines()
    {
        Scene s = Arms(Sea("CVBG Midway"), 2, boat: false);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        TaskForce boat = RhythmTests.AtSea(sim, "SSN Patrol Sea of Japan", s.His.Position);
        s.His.PortId = sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue).id;
        s.His.Route.Clear();
        ai.Tasks.RemoveAll(t => s.Surface.Any(g => g.Id == t.MoverId));
        for (int i = 0; i < 6; i++)
        {
            RollTo(sim, boat);
            PlanAt(sim, sim.State.Now);
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        Assert.True(ai.Rhythm.Attacks.Count == 0, "no attack at his boat");
        RhythmOf(sim).Measure(Red, ai);
        RegionPace pace = RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, boat.Position));
        Arrival drawn = pace?.Group(boat.Id) is HisGroup g ? RhythmOf(sim).Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, false, g, 0) : null;
        Assert.True((drawn == null || drawn.AttackId == 0) && ai.Rhythm.Attacks.Count == 0, "nor from an arrival");
    }

    // --- Who, the quiet, the save ----------------------------------------------------------------------------------------------------

    // (Common) Before red's takeover and with gameMaster false, on the attack's roll: no attack, no arm; the player's commanders never.
    public static void NoTimedAttackForThePlayersSideOrBeforeTheTakeover()
    {
        foreach (bool gameMaster in new[] { true, false })
        {
            CampaignSim given = null;
            if (!gameMaster)
            {
                IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
                CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
                definition.ai.gameMaster = false;
                given = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Difficulty = Difficulty.Normal }), RhythmTests.Nav("east_asia_1985"), catalog);
                given.Weather.Sample = (p, utc) => default;
                given.State.Intel.Clear();
                given.AI.Memory(Red).TakenOver = true;
                given.AI.Memory(Red).TakeoverAt = given.State.Now;
                RhythmTests.AllHome(given);
            }
            Scene s = Arms(Sea("CVBG Midway", given: given), 2, boat: true);
            CampaignSim sim = s.Sim;
            SideAiState ai = Ai(sim);
            if (gameMaster)
            {
                ai.TakenOver = false;
                ai.CastThrough = sim.State.Now.AddDays(10);
            }
            for (int i = 0; i < 6; i++)
            {
                RollTo(sim, s.His);
                Stand(sim, s.His);
                PlanAt(sim, sim.State.Now);
                sim.State.Now = sim.State.Now.AddMinutes(30);
            }
            Assert.True(ai.Rhythm.Attacks.Count == 0 && !ai.Tasks.OfType<InterceptTask>().Any(t => t.AttackId != 0 || t.HoldAt != null),
                        $"{(gameMaster ? "before the takeover" : "gameMaster false")}: no attack");
        }
        Scene career = Find("CVBG Midway", mode: CampaignMode.Career);
        CommandTree tree = career.Sim.State.Command;
        SideAiState mine = tree.Memory ??= new SideAiState { SideId = Blue };
        career.Sim.AI.CommandNow();
        // ((1.0.5, A3, moved: "his commanders: never" any attack record or arm) His commanders now converge on what no single group of theirs can
        // take (AI/AlliedConverge: a TimedAttack with its Sector in the tree's own memory, its arms' InterceptTasks); still never the game
        // master's timed attack (Sector 0) nor an arm of one.)
        Assert.True(mine.Rhythm.Attacks.All(a => a.Sector != 0)
                    && !mine.Tasks.OfType<InterceptTask>().Any(t => t.AttackId != 0 && !mine.Rhythm.Attacks.Any(a => a.Id == t.AttackId && a.Sector != 0)),
                    "his commanders: never the game master's attack");
    }

    // (Common: the rescue is the one thing that may break Back's quiet) Midway's region in Back's quiet: no attack on the roll (nor
    // at a peak there); an attack under way when its region turns quiet ends.
    public static void NoTimedAttackInTheQuiet()
    {
        Scene s = Arms(Sea("CVBG Midway"), 2, boat: true);
        CampaignSim sim = s.Sim;
        SideAiState ai = Ai(sim);
        ai.Rhythm.QuietUntil[s.Region] = sim.State.Now.AddHours(6);
        DateTime due = sim.State.Now;
        ai.Rhythm.Peak = new Peak { Due = due, Region = s.Region, Factor = Rhythm.Of(sim.State).PeakFactor, PlannedAt = due.AddDays(-1) };
        RollTo(sim, s.His);
        PlanAt(sim, sim.State.Now);
        Assert.True(ai.Rhythm.Attacks.Count == 0, "in the quiet: no attack, at a peak neither");

        Scene q = Arms(Sea("CVBG Midway"), 2, boat: false);
        TimedAttack a = Attack(q);
        Ai(q.Sim).Rhythm.QuietUntil[q.Region] = q.Sim.State.Now.AddHours(6);
        PlanAt(q.Sim, q.Sim.State.Now.AddMinutes(30));
        Assert.True(a.Over != default && a.Why == "the quiet" && !Rhythm.ArmTasks(Ai(q.Sim), a).Any(), $"its region quiet: over, its arms' chases ended ({a.Why})");
    }

    // (Common: "Each reads as 'nothing' in an older format-6 save") Package C's state crosses a save (the same attack, the same holds); a save
    // without it loads empty and red plans on.
    public static void ATimedAttackSaveFromBeforeLoadsAndPlaysOn()
    {
        Scene s = Arms(Sea("CVBG Midway"), 2, boat: false);
        CampaignSim sim = s.Sim;
        TimedAttack a = Attack(s);
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"(loaded: {refused})");
        TimedAttack b = loaded.AiSides[Red].Rhythm.Attacks.Single();
        Assert.True(b.Id == a.Id && b.TaskForceId == a.TaskForceId && b.Raid == a.Raid && b.Warned == a.Warned && b.HullIds.SequenceEqual(a.HullIds), "the same attack");
        var holds = loaded.AiSides[Red].Tasks.OfType<InterceptTask>().Where(t => t.AttackId == a.Id).Select(t => (t.MoverId, t.HoldBearing, t.HoldAt)).ToList();
        Assert.True(holds.Count == 2 && holds.All(h => ArmsOf(sim, a).Any(t => t.MoverId == h.MoverId && t.HoldBearing == h.HoldBearing && t.HoldAt?.Lat == h.HoldAt?.Lat)), "the same holds");

        JObject json = JObject.Parse(saved);
        foreach (string field in new[] { "Attacks", "AttacksMade", "AttackId", "HoldBearing", "HoldAt", "Released" })
            foreach (JProperty p in json.Descendants().OfType<JProperty>().Where(p => p.Name == field).ToList())
                p.Remove();
        CampaignState older = CampaignSave.Read(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string refused2);
        Assert.True(older != null && refused2 == null, $"(the older save loaded: {refused2})");
        Assert.True(older.AiSides[Red].Rhythm.Attacks.Count == 0 && older.AiSides[Red].Rhythm.AttacksMade == 0
                    && older.AiSides[Red].Tasks.OfType<InterceptTask>().All(t => t.AttackId == 0 && t.HoldAt == null && t.Released == default), "a save from before: empty, plain chases");
        var again = new CampaignSim(older, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        older.Now = older.Now.AddMinutes(30);
        again.AI.Memory(Red).NextPlan = older.Now;
        again.AI.Update();
        Assert.True(again.AI.Memory(Red).Rhythm.Through == older.Now, "and red plans on");
    }
}
