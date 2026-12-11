using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package T: the guard, EnemyStyle.Stands; the rule: the style shapes the moves, same strength and same chances,
// different choices) A style's turn stands only where the move made with it has the same counts as the move made without it (arrivals, special
// moves, arms brought to an attack already forming, distractions); else today's move is made exactly as with the styles off. The four cases the
// reviews and the long run found, each on East Asia 1985: every minute where the case is met, the counts with the style are those without it;
// with the guard off (EnemyStyle.Guarded) the same minutes change a count, which shows the scene meets the case. Switched off in the code, each
// test fails at its first count.
internal static class EnemyStyleGuardTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    // One everyday draw at `his` from clean records (no arrivals, ambushes, attacks, surprises or raids yet; the arrival count from 0, so the
    // draw's ambush roll is keyed "a1"), with the styles or without, the guard on or off: what it made.
    private static EnemyStyle.Move DrawAt(CampaignSim sim, string region, TaskForce his, bool styles, bool guarded = true)
    {
        SideAiState ai = Ai(sim);
        ai.Arrivals.Clear();
        ai.ArrivalsMade = 0;
        ai.Rhythm.Ambushes.Clear();
        ai.Rhythm.AmbushesMade = 0;
        ai.Rhythm.Attacks.Clear();
        ai.Rhythm.AttacksMade = 0;
        ai.Rhythm.Surprised.Clear();
        ai.Rhythm.LeanRaids.Clear();
        RhythmOf(sim).Measure(Red, ai);
        RegionPace pace = RhythmTests.Pace(sim, region);
        EnemyStyle.Enabled = styles;
        EnemyStyle.Guarded = guarded;
        try
        {
            RhythmOf(sim).Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(his.Id), 0);
        }
        finally
        {
            EnemyStyle.Enabled = true;
            EnemyStyle.Guarded = true;
        }
        int moves = EnemyStyleTests.Moves(ai);
        return new EnemyStyle.Move { Arrivals = ai.ArrivalsMade, Attacks = ai.Rhythm.AttacksMade, Ambushes = moves - ai.Rhythm.AttacksMade };
    }

    private static bool Same(EnemyStyle.Move a, EnemyStyle.Move b) => a.Arrivals == b.Arrivals && a.Moves == b.Moves;

    // Each minute from now (up to `minutes`) where `when` holds, until `want` minutes met the case: the draw without the styles, with them (the
    // guard on: the same counts) and with the guard off (counted when a count changed). The number of such minutes.
    private static int Scan(CampaignSim sim, string region, TaskForce his, Func<bool> when, string what, int minutes = 8000, int want = 3)
    {
        DateTime start = sim.State.Now;
        int met = 0, looked = 0;
        for (int m = 0; m < minutes && met < want; m++)
        {
            sim.State.Now = start.AddMinutes(m);
            if (!when())
                continue;
            looked++;
            EnemyStyle.Move off = DrawAt(sim, region, his, styles: false);
            EnemyStyle.Move on = DrawAt(sim, region, his, styles: true);
            Assert.True(Same(on, off), $"{what}, minute {m}: with the style {on}; without {off}");
            EnemyStyle.Move unguarded = DrawAt(sim, region, his, styles: true, guarded: false);
            if (!Same(unguarded, off))
                met++;
        }
        Console.WriteLine($"    {what}: {looked} minutes looked at, {met} met the case (the guard off changed a count)");
        return met;
    }

    private static double Counter(CampaignSim sim) => Rhythm.Of(sim.State).Counter;

    // (Case 1: a Bold turn dropped the carrier row's second arrival) Midway in open ocean, a bold admiral,
    // the lean roll and the draw's ambush roll fired, the attack roll not: without the style the missile submarine waits ahead and a second
    // arrival makes up her share (two arrivals); a bold turn made the boat the attack's arm and skipped the second (one). Guarded: two.
    public static void ABoldTurnNeverDropsTheCarrierRowsSecondArrival()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Find("CVBG Midway", openOcean: true);
        RhythmTests.Busy(s.Sim);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Bold);
        int met = Scan(s.Sim, s.Region, s.His, () => Rhythm.LeanRoll(s.Sim.State, Red, s.Region, s.His.Id, 0, Counter(s.Sim))
                                                    && !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                                                    && Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, "a1", Counter(s.Sim)), "bold at her carrier row");
        Assert.True(met > 0, "(the case met: with the guard off a bold turn changed the number of arrivals or moves)");
    }

    // (Case 3, the long run: "a Submariner loses a combined attack", Red Storm Rising 07-05 22:06 Normal, 07-01 12:45 Hard) A surface group of his
    // in red's own waters, a submariner admiral, the lean roll and the attack roll fired with the raid to be had: without the style the table's
    // surface action group is the attack's arm (an attack forms); his boat could be no arm there (own waters), so no attack formed. Guarded: the
    // attack forms.
    public static void ASubmarinerNeverLosesACombinedAttack()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        TimedAttackTests.Scene s = TimedAttackTests.Find(CounterTests.SurfaceGroup(sim), given: sim);
        RhythmTests.Busy(s.Sim);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Submariner);
        Assert.True(RhythmOf(s.Sim).CounterOf(Red, s.His, s.Region).Style == EnemyStyle.Kind.Submariner, "(the submariner's boat is the counter there)");
        int met = Scan(s.Sim, s.Region, s.His, () => Rhythm.LeanRoll(s.Sim.State, Red, s.Region, s.His.Id, 0, Counter(s.Sim))
                                                    && Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                                                    && RhythmOf(s.Sim).RaidToBeHad(Red, Ai(s.Sim), s.His), "a submariner's counter on the attack roll");
        Assert.True(met > 0, "(the case met: with the guard off the submariner's boat lost the attack)");
    }

    // (Case 4, the long run: "a Bold admiral makes a move out of nothing", Red Storm Rising 07-02 02:56 Hard) Midway in red's own waters, a typhoon
    // over every wait point ahead of her, a bold admiral, the draw's ambush roll fired (no lean roll, no attack roll): without the style the
    // ambush is set nowhere (the sea test refuses every point), no move; a bold turn made the arrival the arm of a new attack. Guarded: no move.
    public static void ABoldTurnNeverMakesAMoveOutOfNothing()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Find("CVBG Midway");
        RhythmTests.Busy(s.Sim);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Bold);
        RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
        List<GeoPoint> points = RhythmOf(s.Sim).WaitPoints(Red, Ai(s.Sim), s.His, null).Select(p => p.At).ToList();
        Assert.True(points.Count > 0, "(wait points ahead of her)");
        s.Sim.Weather.Sample = (p, utc) => points.Any(w => GeoPoint.DistanceNm(p, w) <= 25)
            ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", Rain = true, HeavyRain = true, CloudIndex = 7 }
            : new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        int met = Scan(s.Sim, s.Region, s.His, () => !Rhythm.LeanRoll(s.Sim.State, Red, s.Region, s.His.Id, 0, Counter(s.Sim))
                                                    && !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                                                    && Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, "a1", Counter(s.Sim)), "bold on an ambush roll that sets nothing");
        Assert.True(met > 0, "(the case met: with the guard off a bold turn made an attack where no ambush was set)");
    }

    // (The guard's "same share committed", found by the long run: Red Storm Rising 07-02 06:29 on Hard, a submariner's boat in place of a
    // surface action group charged the region less, so the next draw there had more room and became an attack's arm.) A surface group of his in
    // red's own waters, a submariner admiral, the lean roll fired and neither the attack roll nor the ambush roll: the boat stands (one plain
    // arrival either way), and the region and his group are charged what the surface group without the style was charged, so the rest of the
    // plan sees the same share. Rule off: the boat's own (smaller) strength.
    public static void AStandingTurnChargesTheShareOfTheMoveWithoutIt()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        TimedAttackTests.Scene s = TimedAttackTests.Find(CounterTests.SurfaceGroup(sim), given: sim);
        RhythmTests.Busy(s.Sim);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Submariner);
        SideAiState ai = Ai(s.Sim);
        DateTime start = s.Sim.State.Now;
        int checkedMinutes = 0;
        for (int m = 0; m < 8000 && checkedMinutes < 3; m++)
        {
            s.Sim.State.Now = start.AddMinutes(m);
            if (!Rhythm.LeanRoll(s.Sim.State, Red, s.Region, s.His.Id, 0, Counter(s.Sim)) || Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                || Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, "a1", Counter(s.Sim)))
                continue;
            (double Region, double AtHim, Arrival Drawn) Charged(bool styles)
            {
                DrawAt(s.Sim, s.Region, s.His, styles);
                Arrival drawn = ai.Arrivals.FirstOrDefault(a => a.TargetId == s.His.Id);
                RegionPace pace = RhythmTests.Pace(s.Sim, s.Region);
                double charge = drawn == null ? 0 : RhythmOf(s.Sim).Charge(drawn);
                return (pace.Committed + charge, pace.Group(s.His.Id).Committed + charge, drawn);
            }
            var off = Charged(styles: false);
            var on = Charged(styles: true);
            if (on.Drawn == null || off.Drawn == null || !s.Sim.Catalog.IsSubmarine(on.Drawn.Classes[0]) || s.Sim.Catalog.IsSubmarine(off.Drawn.Classes[0]))
                continue;
            double boat = s.Sim.AI.Cast.StrengthOf(on.Drawn.Classes), surface = s.Sim.AI.Cast.StrengthOf(off.Drawn.Classes);
            if (Math.Abs(boat - surface) < 1e-6)
                continue;
            checkedMinutes++;
            Assert.True(Math.Abs(on.Region - off.Region) < 1e-6 && Math.Abs(on.AtHim - off.AtHim) < 1e-6,
                        $"minute {m}: the boat ({on.Drawn.TemplateId}, {boat:0.0}) charged {on.Region:0.0} in the region, {on.AtHim:0.0} at him; the surface group "
                        + $"({off.Drawn.TemplateId}, {surface:0.0}) {off.Region:0.0}, {off.AtHim:0.0}");
        }
        Assert.True(checkedMinutes > 0, "(minutes where the submariner's boat stood in place of the surface group)");
    }

    // (The guard's certainty in Commander.SendToShare: a careful turn stands only where the wait will really be given.) The share's scene
    // (Midway in open ocean, one free red surface group, no boat), a careful admiral, the attack roll fired, and a typhoon on the free group's
    // way to its wait point but not on its way to her: the send loop lets it go (MayGo reads the way to her), yet Assign refuses the wait
    // (the weather on its way there). Guarded (Commander.AssignAllowed asked first): the attack forms, one move, as without the style. With that
    // question taken out: the turn is made, the wait refused, no move at all.
    public static void ACarefulTurnWhoseWaitWouldBeRefusedKeepsTheAttack()
    {
        TimedAttackTests.Scene off = StormyWait(EnemyStyle.Kind.Careful, attack: true, styles: false);
        Assert.True(Rhythm.AttackOn(Ai(off.Sim), off.His) != null, $"(styles off: the attack forms: {Show(off)})");
        TimedAttackTests.Scene on = StormyWait(EnemyStyle.Kind.Careful, attack: true, styles: true);
        Assert.True(Rhythm.AttackOn(Ai(on.Sim), on.His) != null && EnemyStyleTests.Moves(Ai(on.Sim)) == EnemyStyleTests.Moves(Ai(off.Sim)),
                    $"careful, its wait would be refused: the attack as without the style ({Show(on)}; off: {Show(off)})");
    }

    // (The bold twin: the ambush roll fired for the free group, whose wait Assign would refuse. Without the style: no ambush is set, no move.
    // Guarded: the same. With Commander.AssignAllowed taken out of the bold check: an attack made out of an ambush that was never there.)
    public static void ABoldTurnOnAnAmbushThatWouldBeRefusedMakesNoMove()
    {
        TimedAttackTests.Scene off = StormyWait(EnemyStyle.Kind.Bold, attack: false, styles: false);
        TimedAttackTests.Scene on = StormyWait(EnemyStyle.Kind.Bold, attack: false, styles: true);
        Assert.True(Ai(on.Sim).Rhythm.AttacksMade == Ai(off.Sim).Rhythm.AttacksMade && EnemyStyleTests.Moves(Ai(on.Sim)) == EnemyStyleTests.Moves(Ai(off.Sim)),
                    $"bold, the ambush would be refused: as without the style ({Show(on)}; off: {Show(off)})");
    }

    // The share's scene with a typhoon on the free group's way to its first wait point and well off its way to her, red's plan at the first
    // minute whose attack roll is `attack` (and, off it, whose ambush roll for the free group fires), with the styles or without.
    private static TimedAttackTests.Scene StormyWait(EnemyStyle.Kind style, bool attack, bool styles)
    {
        {
            TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: false);
            CampaignSim sim = s.Sim;
            EnemyStyleTests.StyleAll(sim, style);
            TaskForce group = s.Surface[0];
            RhythmOf(sim).Measure(Red, Ai(sim));
            GeoPoint wait = RhythmOf(sim).WaitPoints(Red, Ai(sim), s.His, group).First().At;
            GeoPoint? centre = null;
            foreach (double f in new[] { 0.5, 0.6, 0.4, 0.7, 0.3 })
            {
                GeoPoint c = GeoPoint.Offset(group.Position, GeoPoint.BearingDeg(group.Position, wait), GeoPoint.DistanceNm(group.Position, wait) * f);
                if (Cast.SegmentNm(c, group.Position, s.His.Position) > 90 && GeoPoint.DistanceNm(c, wait) > 90)
                {
                    centre = c;
                    break;
                }
            }
            Assert.True(centre != null, "(a place on its way to the wait point well off its way to her)");
            sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, centre.Value) <= 40
                ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", Rain = true, HeavyRain = true, CloudIndex = 7 }
                : new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
            DateTime start = sim.State.Now;
            for (int m = 0; m < 5000; m++)
            {
                sim.State.Now = start.AddMinutes(m);
                if (Rhythm.AttackRoll(sim.State, Red, s.His.Id, Counter(sim)) != attack
                    || !attack && !Rhythm.AmbushRoll(sim.State, Red, s.His.Id, $"g{group.Id}", Counter(sim)))
                    continue;
                EnemyStyle.Enabled = styles;
                try
                {
                    TimedAttackTests.PlanAt(sim, sim.State.Now);
                }
                finally
                {
                    EnemyStyle.Enabled = true;
                }
                return s;
            }
            throw new InvalidOperationException("no such minute");
        }
    }

    // (The guard's certainty for an answer's turn in Commander.SendToShare: a submariner's boat may only change which free group goes first where
    // no move hangs on that order.) The share's scene (Midway in open ocean, a free red surface group and a free boat just beyond it), he sank a
    // red surface group and the raid-or-boat coin fell on the raid, which a submariner turns into the boat; the counter roll fired, the attack
    // roll not and the surface group's ambush roll fired: the boat first could change who waits ahead (or whether the share is met before
    // anyone does), so the turn is refused and today's order kept; the same moves as without the style. With the certainty taken out: the turn
    // stands (nothing refused).
    // (This scene checks only that the turn is refused; with the certainty off its move count still matches. A scene
    // where the boat first really changes what is sent is EnemyStyleSendsTests.ASubmarinersBoatTradesForTheSurfaceGroup.)
    public static void ASubmarinersBoatFirstIsRefusedWhereAnAmbushHangsOnTheOrder()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: true);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Submariner);
        TaskForce sunk = s.Sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && t != s.Surface[0] && t != s.Boat
                                                           && !s.Sim.Catalog.IsSubmarine(t.Ships[0].UnitIni));
        DateTime battle = s.Sim.State.Now;
        for (int i = 0; ; i++)
        {
            Assert.True(i < 200, "(a battle whose coin falls on the raid)");
            Ai(s.Sim).Rhythm.LastMove.Clear();
            battle = s.Sim.State.Now = s.Sim.State.Now.AddMinutes(7);
            var plan = new BattlePlan();
            plan.Units.Add(new BattleUnit { Tag = "red-1", SideId = Red, Kind = BattleUnitKind.Ship, Hull = sunk.Ships[0], TaskForce = sunk, UnitIni = sunk.Ships[0].UnitIni });
            plan.Units.Add(new BattleUnit { Tag = "blue-1", SideId = Blue, Kind = BattleUnitKind.Ship, Hull = s.His.Ships[0], TaskForce = s.His, UnitIni = s.His.Ships[0].UnitIni });
            Rhythm.AfterBattle(s.Sim.State, s.Sim.Catalog, Red, s.His.Position, plan, new List<string> { "red-1" }, enemyLost: true);
            if (RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style == EnemyStyle.Kind.Submariner)
                break;
        }
        // (The boat moved just beyond the surface group, a little farther from him, so that the nearest goes first without the style and the
        // answer's kind may put the boat first with it.)
        double away = GeoPoint.BearingDeg(s.His.Position, s.Surface[0].Position);
        s.Boat.Position = new[] { 0.0, 10, -10, 20, -20, 30, -30 }.Select(off => GeoPoint.Offset(s.His.Position, away + off, GeoPoint.DistanceNm(s.His.Position, s.Surface[0].Position) + 12))
            .First(p => s.Sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int refused = 0, minutes = 0;
        var stood = new List<string>();
        string seen = "";
        for (int m = 0; m < 6000 && minutes < 4; m++)
        {
            DateTime when = start.AddMinutes(m);
            s.Sim.State.Now = when;
            // (Not in Back's quiet after the battle, where the share sends nothing.)
            if ((when - battle).TotalHours >= Rhythm.LastMoveHours - 1 || Rhythm.Quiet(s.Sim.State, Ai(s.Sim), s.Region) || !Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) || Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                || !Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"g{s.Surface[0].Id}", Counter(s.Sim))
                || RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style != EnemyStyle.Kind.Submariner)
                continue;
            minutes++;
            int Run(bool styles, out int refusedHere)
            {
                CampaignState state = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out _);
                var copy = new CampaignSim(state, RhythmTests.Nav("east_asia_1985"), s.Sim.Catalog);
                copy.Weather.Sample = (p, utc) => default;
                // (No everyday draw at this plan (it needs the region short at two plans running), so the answer is the share's to use.)
                copy.AI.Memory(Red).Rhythm.ShortSince.Clear();
                int n = 0;
                EnemyStyle.Refused = (side, style, what, key) =>
                {
                    if (what == "the last move answered by a boat")
                        n++;
                    else
                        stood.Add($"refused {what}");
                };
                EnemyStyle.Turned = (side, style, what, key) => stood.Add($"{what} {key}");
                EnemyStyle.Enabled = styles;
                try
                {
                    TimedAttackTests.PlanAt(copy, when);
                }
                finally
                {
                    EnemyStyle.Enabled = true;
                    EnemyStyle.Refused = null;
                    EnemyStyle.Turned = null;
                }
                refusedHere = n;
                SideAiState c = copy.AI.Memory(Red);
                seen = $"last moves {c.Rhythm.LastMove.Count}, tasks: " + string.Join("; ", c.Tasks.Where(t => t.MoverId == s.Surface[0].Id || t.MoverId == s.Boat.Id).Select(t => t.Describe(copy.State)))
                       + $"; arrivals {c.ArrivalsMade}, moves {EnemyStyleTests.Moves(c)}";
                return EnemyStyleTests.Moves(c);
            }
            int on = Run(styles: true, out int r), off = Run(styles: false, out _);
            refused += r;
            Assert.True(on == off, $"minute {m}: {on} moves with the style, {off} without");
        }
        Assert.True(minutes > 0, "(minutes with the counter roll and the surface group's ambush roll)");
        Assert.True(refused > 0, $"the boat-first turn refused where an ambush hangs on the order ({refused} in {minutes} minutes; "
                                 + $"the boat {GeoPoint.DistanceNm(s.Boat.Position, s.His.Position):0} nm off him, "
                                 + $"the surface group {GeoPoint.DistanceNm(s.Surface[0].Position, s.His.Position):0} nm; turns that stood: {string.Join("; ", stood)}; last plan: {seen})");
    }

    // --- Case 2: the way-out answer (Commander.SendToShare) ---------------------------------------------------------------------------------

    // The share's scene (Midway in open ocean, one free red surface group, no free boat) after her strike landed on Knevichi (her way out is the
    // counter's answer), at the first minute whose counter roll at her fires, whose attack roll is `attack` and (with `ambush`) whose ambush
    // roll for the free group fires; red's plan then, with the guard on or off.
    private static TimedAttackTests.Scene WayOut(EnemyStyle.Kind style, bool attack, bool ambush, bool styles = true, bool guarded = true)
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: false);
        CampaignSim sim = s.Sim;
        EnemyStyleTests.StyleAll(sim, style);
        RhythmOf(sim).OnStrikeLanded(new StrikeLanded { Base = sim.State.Base("knevichi"), AttackerSideId = Blue, CarrierHullId = s.His.Ships[0].Id, Weight = 500, LaunchedAt = sim.State.Now });
        DateTime start = sim.State.Now;
        for (int m = 0; m < 20000; m++)
        {
            sim.State.Now = start.AddMinutes(m);
            if (!Rhythm.CounterRoll(sim.State, Red, s.His.Id, Counter(sim)) || Rhythm.AttackRoll(sim.State, Red, s.His.Id, Counter(sim)) != attack
                || ambush && !Rhythm.AmbushRoll(sim.State, Red, s.His.Id, $"g{s.Surface[0].Id}", Counter(sim)))
                continue;
            Assert.True(RhythmOf(sim).Answer(Red, Ai(sim), s.Region, s.His, commit: false).WayOut, "(her way out is the answer)");
            EnemyStyle.Enabled = styles;
            EnemyStyle.Guarded = guarded;
            try
            {
                TimedAttackTests.PlanAt(sim, sim.State.Now);
            }
            finally
            {
                EnemyStyle.Enabled = true;
                EnemyStyle.Guarded = true;
            }
            return s;
        }
        throw new InvalidOperationException("no such minute");
    }

    private static string Show(TimedAttackTests.Scene s)
    {
        SideAiState ai = Ai(s.Sim);
        return $"attacks {ai.Rhythm.AttacksMade}, moves {EnemyStyleTests.Moves(ai)}, arrivals {ai.ArrivalsMade}, ambushes {ai.Rhythm.Ambushes.Count}";
    }

    // (Case 2: the way-out arrival followed the style) On B5's way-out answer at Midway the share's turns stay
    // today's: careful, the attack roll forms the attack (no wait ahead); bold, the ambush roll sets the ambush (no attack). The same attacks,
    // moves and arrivals as with the styles off. With the guard off the turn is made, so the test bites. (The count changes feared
    // need a wait that Assign refuses after the turn; Commander.AssignAllowed is asked first and B5's answer is left alone outright.)
    // (It compares attacks and ambushes apart (the strict count), so it checks that the turn is not made on her way
    // out, not that a count of the agreed kind would change.)
    public static void TheWayOutAnswerKeepsTodaysMove()
    {
        foreach (var (style, attack, ambush) in new[] { (EnemyStyle.Kind.Careful, true, false), (EnemyStyle.Kind.Bold, false, true) })
        {
            TimedAttackTests.Scene off = WayOut(style, attack, ambush, styles: false);
            TimedAttackTests.Scene on = WayOut(style, attack, ambush);
            SideAiState a = Ai(on.Sim), b = Ai(off.Sim);
            Assert.True(a.Rhythm.AttacksMade == b.Rhythm.AttacksMade && EnemyStyleTests.Moves(a) == EnemyStyleTests.Moves(b) && a.ArrivalsMade == b.ArrivalsMade,
                        $"{style} on her way out: as with the styles off ({Show(on)}; off: {Show(off)})");
            TimedAttackTests.Scene unguarded = WayOut(style, attack, ambush, guarded: false);
            Assert.True(Ai(unguarded.Sim).Rhythm.AttacksMade != b.Rhythm.AttacksMade, $"({style}, the guard off: the turn is made: {Show(unguarded)}; off: {Show(off)})");
        }
    }
}
