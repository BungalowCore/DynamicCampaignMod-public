using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package T: a style's turn is a TRADE, one move for another of about the same size
// (Careful waits ahead instead of attacking, Bold attacks instead of an ambush); an air raid more or fewer can come with it) A style's turn in
// Commander.SendToShare stands only where both moves are really made and trade one for one (EnemyStyle.Move.Same): the same special moves (an
// attack and an ambush count as one), the groups sent at him about the same strength (EnemyStyle.TradeTolerance), the same records left for the
// next plan, a raid more or fewer only with the trade carrying it; the region charged the plain move's share (ChargePlain). Each scene on East
// Asia 1985, red's whole plan made on copies of one saved world, the styles on and off: every minute where the case is met, a trade; with the
// rule's switch off some minute breaks it, which shows the scene meets the case. (Rewritten from the guard's "same groups" rule.)
internal static class EnemyStyleSendsTests
{
    private const string Red = "red", Blue = "blue";

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static Rhythm RhythmOf(CampaignSim sim) => sim.AI.Rhythm;

    private static double Counter(CampaignSim sim) => Rhythm.Of(sim.State).Counter;

    // What red's plan at `when` made on a copy of `saved`: the groups sent at him (their ids, strength and boats), the share committed in his
    // region, the special moves (EnemyStyleTests.Moves) and the attacks among them, and the air raids granted (an attack's, the lean's of the day).
    internal struct Outcome
    {
        public readonly string Groups;
        public readonly double Committed;
        public readonly int Moves, Raids;
        public readonly string Turns;
        // (His last moves left on the records after the plan.)
        public int Left;
        public int Attacks, Boats;
        public double Strength;
        // ((The trade, R4) Of Raids, the new attacks' own; and the raids the trades that stood carried (EnemyStyle.RaidTraded).)
        public int AttackRaids, RaidsTold;

        public Outcome(string groups, double committed, int moves, int raids, string turns)
        {
            Groups = groups;
            Committed = committed;
            Moves = moves;
            Raids = raids;
            Turns = turns;
            Left = Attacks = Boats = AttackRaids = RaidsTold = 0;
            Strength = 0;
        }

        private EnemyStyle.Move Move => new EnemyStyle.Move { Attacks = Attacks, Raids = Raids, AttackRaids = AttackRaids, Boats = Boats };

        public bool SameSends(Outcome o) => Groups == o.Groups && Math.Abs(Committed - o.Committed) < 1e-6 && Moves == o.Moves;

        // (The trade, against the plan without the style `o`: the same special moves, about the same strength at him, the same share charged,
        // the same records left; a raid more only with an attack more that carries it or a boat fewer, a raid fewer only with an attack fewer
        // that carried it or a boat more (EnemyStyle.Move.RaidsTraded, the attacks' own raids apart).)
        public string Trade(Outcome o)
        {
            if (Moves != o.Moves)
                return "another number of special moves";
            if (!EnemyStyle.Move.AboutTheSameSize(o.Strength, Strength))
                return $"strength {Strength:0.0} against {o.Strength:0.0}";
            if (Math.Abs(Committed - o.Committed) > 1e-6)
                return $"share charged {Committed:0.0} against {o.Committed:0.0}";
            if (Left != o.Left)
                return $"{Left} last moves left against {o.Left}";
            if (!EnemyStyle.Move.RaidsTraded(o.Move, Move))
                return $"{Raids} raids ({AttackRaids} of attacks) against {o.Raids} ({o.AttackRaids}) with nothing traded for it";
            if (RaidsTold != Raids - o.Raids)
                return $"{Raids} raids against {o.Raids}, the trades told {RaidsTold:+0;-0;0}";
            return null;
        }

        public override string ToString() =>
            $"groups [{Groups}] ({Strength:0.0}, {Boats} boats), committed {Committed:0.0}, moves {Moves} ({Attacks} attacks), raids {Raids}, {Left} left{(Turns.Length > 0 ? $" ({Turns})" : "")}";
    }

    internal static Outcome Plan(TimedAttackTests.Scene s, string saved, DateTime when, bool styles, bool sends = true, bool raids = true, bool answerAttack = true,
                                 bool size = true, bool charge = true)
    {
        CampaignState state = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out _);
        // ((1.0.1 package 5, item 19) The world's cap switch is never saved: kept across the copy.)
        state.NoShipCap = s.Sim.State.NoShipCap;
        state.NoFarSea = s.Sim.State.NoFarSea;
        var copy = new CampaignSim(state, RhythmTests.Nav("east_asia_1985"), s.Sim.Catalog);
        copy.Weather.Sample = (p, utc) => default;
        SideAiState ai = copy.AI.Memory(Red);
        // (No everyday draw at this plan (it needs the region short at two plans running): the share's sends alone.)
        ai.Rhythm.ShortSince.Clear();
        ai.Rhythm.LeanRaids.Clear();
        int attacksBefore = ai.Rhythm.Attacks.Count, attacksMade = ai.Rhythm.AttacksMade;
        EnemyStyle.Enabled = styles;
        EnemyStyle.SendsGuarded = sends;
        EnemyStyle.RaidsGuarded = raids;
        EnemyStyle.AnswerAttackGuarded = answerAttack;
        EnemyStyle.SizeGuarded = size;
        EnemyStyle.ChargePlain = charge;
        var told = new List<string>();
        EnemyStyle.Turned = (side, style, what, key) => told.Add($"{style} {what}");
        EnemyStyle.OrderOnly = (side, style, what, key) => told.Add($"order only {style} {what}");
        EnemyStyle.Refused = (side, style, what, key) => told.Add($"refused {style} {what}");
        int raidsTold = 0;
        EnemyStyle.RaidTraded = (side, style, key, more) => raidsTold += more;
        try
        {
            TimedAttackTests.PlanAt(copy, when);
        }
        finally
        {
            EnemyStyle.Turned = null;
            EnemyStyle.OrderOnly = null;
            EnemyStyle.Refused = null;
            EnemyStyle.RaidTraded = null;
            EnemyStyle.Enabled = true;
            EnemyStyle.SendsGuarded = true;
            EnemyStyle.RaidsGuarded = true;
            EnemyStyle.AnswerAttackGuarded = true;
            EnemyStyle.SizeGuarded = true;
            EnemyStyle.ChargePlain = true;
        }
        List<TaskForce> sent = ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == s.His.Id)
            .Select(t => state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId)).Where(g => g != null).ToList();
        string groups = string.Join(",", sent.Select(g => g.Id).OrderBy(x => x));
        double committed = ai.Rhythm.Pace.TryGetValue(s.Region, out RegionPace pace) ? pace.Committed : 0;
        int raidsMade = ai.Rhythm.LeanRaids.Count + ai.Rhythm.Attacks.Skip(attacksBefore).Count(a => a.Raid);
        return new Outcome(groups, committed, EnemyStyleTests.Moves(ai), raidsMade, string.Join("; ", told))
        {
            Left = ai.Rhythm.LastMove.Count,
            Attacks = ai.Rhythm.AttacksMade - attacksMade,
            AttackRaids = ai.Rhythm.Attacks.Skip(attacksBefore).Count(a => a.Raid),
            RaidsTold = raidsTold,
            Boats = sent.Count(g => g.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni))),
            Strength = sent.Sum(g => RhythmTests.Strength(copy, g)),
        };
    }

    // Each minute from now (up to `minutes`) where `when` holds, until `want` minutes met the case: the plan with the styles off and on (a
    // trade: Outcome.Trade) and on with the rule off (`unguarded`: counted when `broken` says it breaks the rule). `stood`: also counted, the
    // minutes where the styled plan made a visible trade (`traded`). The minutes that met the case.
    private static int Scan(TimedAttackTests.Scene s, Func<DateTime, bool> when, string what, Func<DateTime, Outcome> unguarded, Func<Outcome, Outcome, bool> broken,
                            Func<Outcome, Outcome, bool> traded = null, Action<int> stood = null, int minutes = 6000, int want = 2, int most = 12)
    {
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int met = 0, looked = 0, trades = 0;
        for (int m = 0; m < minutes && met < want && looked < most; m++)
        {
            DateTime at = start.AddMinutes(m);
            s.Sim.State.Now = at;
            if (!when(at))
                continue;
            looked++;
            Outcome off = Plan(s, saved, at, styles: false);
            Outcome on = Plan(s, saved, at, styles: true);
            Outcome bare = unguarded(at);
            Console.WriteLine($"    {what}, minute {m}: off {off}; on {on}; rule off {bare}");
            Assert.True(on.Trade(off) == null, $"{what}, minute {m}: not a trade ({on.Trade(off)}): with the style {on}; without {off}");
            if (traded != null && traded(on, off))
                trades++;
            if (broken(bare, off))
                met++;
        }
        s.Sim.State.Now = start;
        Console.WriteLine($"    {what}: {looked} minutes looked at, {trades} visible trades, {met} met the case (the rule off broke the trade)");
        stood?.Invoke(trades);
        return met;
    }

    // The share's scene in red's own waters: a surface group of his, one free red surface group 250 nm off him (each under `share` of his top)
    // and a free boat just beyond it, so that the nearest (the surface group) goes first without a style and a boat's answer puts the boat first.
    // ((The trade) `weak` false: the boat's strength made about the surface group's (0.95 to 1.1 of it); true: weaker than three quarters of it
    // but strong enough that the two together pass his top (so the boat first goes alone), with the hulls of red's other boats (never past his
    // top alone). `far`: the boat left where TimedAttackTests.Arms put it, far beyond the surface group (so the boat answer never puts it first).)
    private static TimedAttackTests.Scene OwnWaters(EnemyStyle.Kind style, double share, bool weak = false, bool far = false)
    {
        CampaignSim sim = RhythmTests.EastAsia();
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Find(CounterTests.SurfaceGroup(sim), given: sim), 1, boat: true, share: share);
        EnemyStyleTests.StyleAll(s.Sim, style);
        double away = GeoPoint.BearingDeg(s.His.Position, s.Surface[0].Position);
        if (!far)
            s.Boat.Position = new[] { 0.0, 10, -10, 20, -20, 30, -30 }.Select(off => GeoPoint.Offset(s.His.Position, away + off, GeoPoint.DistanceNm(s.His.Position, s.Surface[0].Position) + 12))
                .First(p => s.Sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
        RegionPace pace = RhythmTests.Pace(s.Sim, s.Region);
        double top = pace.Group(s.His.Id).Top, surface = RhythmTests.Strength(s.Sim, s.Surface[0]);
        // ((1.0.1 package 7, S9) With the Delta IIIs gone from East Asia the weak scene could not be made (his top 31.5, the surface
        // group 17.0: a boat at least 15.0 to pass his top with it, at most 12.6 to stay under three quarters of it). Hulls of red's other surface
        // groups moved into the surface group, the smallest first, until a boat a point wide fits between the two (and the surface group alone
        // still under his top): the same conditions, not looser ones.)
        if (weak)
        {
            List<TaskForce> fleet = s.Sim.State.TaskForces.Where(t => t.SideId == Red && t != s.Boat && !s.Surface.Contains(t) && t.Convoy == null && t.Ships.Count > 1
                                                                     && t.Ships.All(h => !s.Sim.Catalog.IsSubmarine(h.UnitIni))).ToList();
            while (0.74 * surface - (top - surface + 0.5) < 1)
            {
                var pick = fleet.Where(t => t.Ships.Count > 1).SelectMany(t => t.Ships.Select(h => (Group: t, Hull: h, Gain: Commander.StrengthOf(s.Sim.Catalog, new TaskForce { Ships = { h } }))))
                    .Where(x => x.Gain > 0 && surface + x.Gain < top - 1 && new[] { "wp_skr_", "wp_mpk_", "wp_bpk_", "wp_esm_", "wp_rkr_", "wp_kr_" }.Any(x.Hull.UnitIni.StartsWith)).OrderBy(x => x.Gain).FirstOrDefault();
                Assert.True(pick.Hull != null, $"(a red hull to move into the surface group: top {top:0.0}, surface {surface:0.0})");
                pick.Group.Ships.Remove(pick.Hull);
                s.Surface[0].Ships.Add(pick.Hull);
                RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
                pace = RhythmTests.Pace(s.Sim, s.Region);
                top = pace.Group(s.His.Id).Top;
                surface = RhythmTests.Strength(s.Sim, s.Surface[0]);
            }
        }
        double lo = weak ? top - surface + 0.5 : 0.95 * surface, hi = weak ? 0.74 * surface : Math.Min(1.1 * surface, top - 1);
        Assert.True(lo <= hi, $"(a boat between {lo:0.0} and {hi:0.0} can be made)");
        // (Hulls of red's other boats moved in, the strongest that keeps it within the aim first, until it reaches the aim.)
        List<TaskForce> others = s.Sim.State.TaskForces.Where(t => t.SideId == Red && t != s.Boat && t.Convoy == null && t.Ships.Count > 0
                                                                  && t.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni))
                                                                  && Commander.ShareSends(s.Sim.State, s.Sim.Catalog, Ai(s.Sim), t)).ToList();
        while (RhythmTests.Strength(s.Sim, s.Boat) < lo)
        {
            double now = RhythmTests.Strength(s.Sim, s.Boat);
            var pick = others.SelectMany(t => t.Ships.Select(h => (Group: t, Hull: h, Gain: Commander.StrengthOf(s.Sim.Catalog, new TaskForce { Ships = { h } }))))
                .Where(x => now + x.Gain <= hi).OrderByDescending(x => x.Gain).FirstOrDefault();
            if (pick.Hull == null)
                break;
            pick.Group.Ships.Remove(pick.Hull);
            s.Boat.Ships.Add(pick.Hull);
        }
        Assert.True(RhythmTests.Strength(s.Sim, s.Boat) >= lo, $"(the boat made between {lo:0.0} and {hi:0.0}: {RhythmTests.Strength(s.Sim, s.Boat):0.0})");
        RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
        pace = RhythmTests.Pace(s.Sim, s.Region);
        Console.WriteLine($"    (scene: share {pace?.Share:0.0}, region top {pace?.Top:0.0}, his top {pace?.Group(s.His.Id)?.Top:0.0}, surface {RhythmTests.Strength(s.Sim, s.Surface[0]):0.0}, "
                          + $"boat {RhythmTests.Strength(s.Sim, s.Boat):0.0})");
        return s;
    }

    private static bool BoatAnswerMinute(TimedAttackTests.Scene s, DateTime at) =>
        Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) && !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
        && !Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"g{s.Surface[0].Id}", Counter(s.Sim))
        && !Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"g{s.Boat.Id}", Counter(s.Sim));

    // (The submariner's trade: "a boat where a surface group would have come") The counter roll fired at his surface group in red's own waters,
    // the attack roll not and no ambush roll for either free group; a share that the surface group alone meets, and a boat about as strong
    // (0.95 to 1.1 of it). Without the style the surface group goes; with it the boat goes in its place, about the same strength, and the region
    // is charged what the surface group would have charged. ChargePlain off: the boat's own strength is charged.
    // (Rewritten from ASubmarinersBoatFirstSendsTheSameGroups, which pinned the old "same groups" rule.)
    public static void ASubmarinersBoatTradesForTheSurfaceGroup()
    {
        TimedAttackTests.Scene s = OwnWaters(EnemyStyle.Kind.Submariner, share: 1.0);
        Assert.True(RhythmOf(s.Sim).CounterOf(Red, s.His, s.Region).Style == EnemyStyle.Kind.Submariner, "(the submariner's boat is the counter there)");
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        int trades = 0;
        int met = Scan(s, at => BoatAnswerMinute(s, at), "a submariner's boat for the surface group", at => Plan(s, saved, at, styles: true, charge: false),
                       broken: (bare, off) => Math.Abs(bare.Committed - off.Committed) > 1e-6,
                       traded: (on, off) => on.Groups != off.Groups && on.Boats > off.Boats, stood: n => trades = n);
        Assert.True(trades > 0, "(the trade made: a boat went where the surface group would have)");
        Assert.True(met > 0, "(the case met: with ChargePlain off the region was charged the boat's strength)");
    }

    // (R3: "about the same size") The same scene with a weak boat (under three quarters of the surface group, but the two together past his
    // top, so the boat first would go alone): the boat answer is refused and the surface group goes, as without the style. SizeGuarded off: the
    // weak boat goes alone.
    public static void ATradeOutsideAQuarterIsRefused()
    {
        TimedAttackTests.Scene s = OwnWaters(EnemyStyle.Kind.Submariner, share: 1.0, weak: true);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        int met = Scan(s, at => BoatAnswerMinute(s, at), "a weak boat for the surface group", at => Plan(s, saved, at, styles: true, size: false),
                       broken: (bare, off) => !EnemyStyle.Move.AboutTheSameSize(off.Strength, bare.Strength));
        Assert.True(met > 0, "(the case met: with the size rule off a group far weaker or stronger went)");
    }

    // (The careful trade: "Careful waits ahead instead of attacking") Midway in open ocean, a careful admiral, the attack roll fired. Two free
    // red surface groups and no boat: without the style the attack sends both as its arms with its raid; with it one waits ahead on her route
    // and the other chases, the same strength, the attack's raid the one fewer: a trade every minute. With a free boat too: the wait and the
    // chases until the share is met send a quarter more than the attack's arms, so the turn is refused (the attack as without the style).
    // SizeGuarded off: that wait stands. (Rewritten from ACarefulTurnInTheSendsSendsTheSameGroups.)
    public static void ACarefulWaitTradesForTheAttack()
    {
        TimedAttackTests.Scene Careful(bool boat)
        {
            TimedAttackTests.Scene scene = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 2, boat: boat);
            EnemyStyleTests.StyleAll(scene.Sim, EnemyStyle.Kind.Careful);
            // ((1.0, unit data of game 0.9.x; the close-in mount limit) Red's surface groups now rate higher in air
            // defence: the two surface groups 18.0 each (36.0 the attack) and the free boat 9.0, so the wait with the boat, 45.0, came to exactly
            // a quarter more and stood within the tolerance. Hulls of red's other boats moved into it, the smallest first, until the boat is
            // over 0.3 of the attack's strength: the wait with it plainly more than a quarter heavier, as the scene was made to show.
            // 0.3, not EnemyStyle.TradeTolerance's 0.25: at exactly a quarter more the wait still stands (AboutTheSameSize takes its edge
            // in), so the boat is put clear of that edge by a margin, not by a hair.)
            if (boat)
            {
                double attack = scene.Surface.Sum(g => RhythmTests.Strength(scene.Sim, g));
                List<TaskForce> others = scene.Sim.State.TaskForces.Where(t => t.SideId == Red && t != scene.Boat && t.Convoy == null && t.Ships.Count > 1
                                                                              && t.Ships.All(h => scene.Sim.Catalog.IsSubmarine(h.UnitIni))).ToList();
                while (RhythmTests.Strength(scene.Sim, scene.Boat) <= 0.3 * attack)
                {
                    var pick = others.Where(t => t.Ships.Count > 1).SelectMany(t => t.Ships.Select(h => (Group: t, Hull: h, Gain: Commander.StrengthOf(scene.Sim.Catalog, new TaskForce { Ships = { h } }))))
                        .Where(x => x.Gain > 0).OrderBy(x => x.Gain).FirstOrDefault();
                    Assert.True(pick.Hull != null, "(a red boat's hull to move into the free boat)");
                    pick.Group.Ships.Remove(pick.Hull);
                    scene.Boat.Ships.Add(pick.Hull);
                }
                Console.WriteLine($"    (scene: attack {attack:0.0}, boat {RhythmTests.Strength(scene.Sim, scene.Boat):0.0})");
            }
            return scene;
        }
        TimedAttackTests.Scene s = Careful(boat: false);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        int trades = 0;
        Scan(s, at => Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)), "a careful attack roll, two surface groups",
             at => Plan(s, saved, at, styles: true), broken: (bare, off) => false, traded: (on, off) => on.Attacks < off.Attacks, stood: n => trades = n, most: 6);
        Assert.True(trades > 0, "(the trade made: a wait ahead where the attack would have formed)");
        TimedAttackTests.Scene b = Careful(boat: true);
        string savedB = CampaignSave.Write(b.Sim.State, new CampaignSave.Header { CampaignId = b.Sim.State.Definition.id });
        int met = Scan(b, at => Rhythm.AttackRoll(b.Sim.State, Red, b.His.Id, Counter(b.Sim)), "a careful attack roll, a boat too",
                       at => Plan(b, savedB, at, styles: true, size: false), broken: (bare, off) => !EnemyStyle.Move.AboutTheSameSize(off.Strength, bare.Strength));
        Assert.True(met > 0, "(the case met: with the size rule off a wait far stronger than the attack stood)");
    }

    // (The bold trade: "Bold attacks instead of an ambush") Midway in open ocean, two free red surface groups and a free boat, a bold admiral,
    // the attack roll not fired and the first group's ambush roll fired: without the style it waits and the rest chase; with it the attack forms
    // with its arms and its raid (the one raid more), about the same strength (two surface groups against the ambush's three groups, 0.8 of
    // it), the region charged as for the ambush. Every minute a trade. ChargePlain off: the attack's own arms charged.
    // (Rewritten from ABoldTurnInTheSendsSendsTheSameGroups.)
    public static void ABoldAttackTradesForTheAmbush()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 2, boat: true);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Bold);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        TaskForce first = s.Surface.OrderBy(t => GeoPoint.DistanceNm(t.Position, s.His.Position)).ThenBy(t => t.Id).First();
        int trades = 0;
        int met = Scan(s, at => !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) && Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"g{first.Id}", Counter(s.Sim)),
                       "a bold ambush roll", at => Plan(s, saved, at, styles: true, charge: false),
                       broken: (bare, off) => Math.Abs(bare.Committed - off.Committed) > 1e-6,
                       traded: (on, off) => on.Attacks > off.Attacks, stood: n => trades = n, most: 6);
        Assert.True(trades > 0, "(the trade made: a combined attack where the ambush would have waited)");
        Assert.True(met > 0, "(the case met: with ChargePlain off the attack's own arms were charged, not the ambush's sends)");
    }

    // (R4: "a Bold raid in place of a boat stands only where the boat would really have been sent") Midway in open ocean, a free red surface
    // group and a free boat; he sank a red surface group and the raid-or-boat coin fell on the boat, which a bold admiral turns into the raid; the
    // counter roll fired, the attack roll not. Every minute a trade: a raid more only where the boat that would have gone does not. RaidsGuarded
    // off: a raid more with the boat still sent (a raid out of nothing). (Rewritten from ABoldCoinNeverGrantsARaidOutOfNothing.)
    public static void ABoldCoinRaidOnlyForTheBoatItReplaces()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: true, share: 0.6);
        DateTime battle = CoinTurned(s, EnemyStyle.Kind.Bold);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        int met = Scan(s, at => (at - battle).TotalHours < Rhythm.LastMoveHours - 1 && !Rhythm.Quiet(s.Sim.State, Ai(s.Sim), s.Region)
                                && Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) && !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                                && RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style == EnemyStyle.Kind.Bold,
                       "a bold coin", at => Plan(s, saved, at, styles: true, raids: false),
                       broken: (bare, off) => bare.Raids > off.Raids && bare.Boats >= off.Boats);
        Assert.True(met > 0, "(the case met: with the raid rule off the bold coin granted a raid with the boat still sent)");
    }

    // (R4: "the Submariner's boat in place of the coin's raid stands where the boat is really sent") Midway in open ocean, a free red surface
    // group and a free boat; he sank a red surface group and the coin fell on the raid, which a submariner turns into the boat. Every minute a
    // trade: a raid fewer only where a boat goes that would not have. RaidsGuarded off: a raid fewer with no boat traded in.
    // (Rewritten from the earlier ASubmarinersCoinNeverDropsARaid, which pinned "raids equal".)
    // ((1.0.1, stale since 327b612b, carrier helicopters always back) The scene's arms: KPUG-1 (37) and the Sea of Japan Victor I (9), which
    // go together under his top (65.7), so both moves are made. With Midway's SH-3Hs whole her strength went 72 -> 73 and 0.6 of her top from
    // 38.9 to 39.4, past the 4-boat Pacific Fleet Submarine Brigade (39): it became "the free boat", too big to go with KPUG-1, no boat went
    // either way and the guard on the sends refused every turn, the raid rule's case never reached. 0.58 (38.1) keeps the scene's two arms with
    // about a point of room each way (Midway 71 to 74 picks the same), where 0.6 had stood 0.1 short of the brigade. Checked below, so that
    // the next change of strengths says so here.)
    public static void ASubmarinersCoinBoatOnlyWhereTheBoatGoes()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: true, share: 0.58);
        Assert.True(s.Boat.Ships.Count == 1 && Commander.StrengthOf(s.Sim.Catalog, s.Surface[0]) + Commander.StrengthOf(s.Sim.Catalog, s.Boat)
                    <= Rhythm.Of(s.Sim.State).High * Commander.StrengthOf(s.Sim.Catalog, s.His),
                    $"(the scene's arms: a surface group and a lone boat that go together under his top: {s.Surface[0].Name}, {s.Boat.Name})");
        DateTime battle = CoinTurned(s, EnemyStyle.Kind.Submariner);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        int met = Scan(s, at => (at - battle).TotalHours < Rhythm.LastMoveHours - 1 && !Rhythm.Quiet(s.Sim.State, Ai(s.Sim), s.Region)
                                && Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) && !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                                && RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style == EnemyStyle.Kind.Submariner,
                       "a submariner's coin", at => Plan(s, saved, at, styles: true, raids: false),
                       broken: (bare, off) => bare.Raids < off.Raids && bare.Boats <= off.Boats);
        Assert.True(met > 0, "(the case met: with the raid rule off the submariner's coin dropped the raid with no boat traded in)");
    }

    // (his-words' should-fix: "after-effects carried into the next plan") Midway in open ocean, one free red surface group and no free boat; he
    // sank a red surface group and the coin fell on the raid, which a submariner turns into the boat; the counter roll fired, the attack roll
    // not. Without the style the raid's answer strikes his last move off on any send; the boat's answer only when a boat is sent, and none can
    // be, so the record would stay to be answered again at a later plan. Guarded: the same records left. SendsGuarded off (and the raid rule,
    // which refuses the same turn on its own: no boat traded for the raid): one more left.
    public static void ASubmarinersCoinLeavesTheSameRecords()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: false);
        DateTime battle = CoinTurned(s, EnemyStyle.Kind.Submariner);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int met = 0, looked = 0;
        for (int m = 0; m < 6000 && met < 2 && looked < 12; m++)
        {
            DateTime at = start.AddMinutes(m);
            s.Sim.State.Now = at;
            if ((at - battle).TotalHours >= Rhythm.LastMoveHours - 1 || Rhythm.Quiet(s.Sim.State, Ai(s.Sim), s.Region)
                || !Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) || Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                || RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style != EnemyStyle.Kind.Submariner)
                continue;
            looked++;
            Outcome off = Plan(s, saved, at, styles: false);
            Outcome on = Plan(s, saved, at, styles: true);
            Outcome bare = Plan(s, saved, at, styles: true, sends: false, raids: false);
            Console.WriteLine($"    a submariner's coin, minute {m}: off {off}; on {on}; rule off {bare}");
            Assert.True(on.SameSends(off) && on.Left == off.Left, $"a submariner's coin, minute {m}: {on.Left} last moves left with the style, {off.Left} without");
            if (bare.Left != off.Left)
                met++;
        }
        s.Sim.State.Now = start;
        Assert.True(met > 0, $"(the case met: with the rule off the boat's answer left his last move standing; {looked} minutes looked at)");
    }

    // ((The trade, R4: a raid never comes or goes where nothing is traded) The rule itself, move against move: a raid more
    // stands only where the added attack carries its raid, or where exactly one boat fewer goes (the raid takes its place); a raid fewer only
    // where the dropped attack carried one, or exactly one boat more goes (the boat takes the raid's place). Refused: an attack more with no
    // raid of its own and a raid from elsewhere (the answer's, the lean's); an attack fewer that carried none, another raid gone; two boats for
    // one raid; a boat for an attack's raid with the attacks the same; an attack's raid traded and another raid moved with it. (Today's callers
    // never build the refused ones: Move.Attack carries its raid. The looser rule before let each of them stand.)
    public static void ARaidComesOnlyWithTheMoveThatCarriesIt()
    {
        EnemyStyle.Move Raided(EnemyStyle.Move m, int others = 0, int boats = 0)
        {
            m.Raids += others;
            m.Boats = boats;
            return m;
        }
        EnemyStyle.Move ambush = EnemyStyle.Move.Ambush, attack = EnemyStyle.Move.Attack(raid: true), bare = EnemyStyle.Move.Attack(raid: false);
        var cases = new (string What, EnemyStyle.Move Plain, EnemyStyle.Move Styled, bool Stands)[]
        {
            ("bold's attack with its raid for an ambush", ambush, attack, true),
            ("careful's wait for an attack with its raid", attack, ambush, true),
            ("an attack with no raid for an ambush, nothing more", ambush, bare, true),
            ("bold's raid for the coin's boat", Raided(default, boats: 1), Raided(default, others: 1), true),
            ("the submariner's boat for the coin's raid", Raided(default, others: 1), Raided(default, boats: 1), true),
            ("an attack with no raid of its own and a raid from elsewhere", ambush, Raided(bare, others: 1), false),
            ("an attack fewer that carried no raid, and another raid gone", Raided(bare, others: 1), ambush, false),
            ("a raid for two boats", Raided(default, boats: 2), Raided(default, others: 1), false),
            ("a boat for an attack's raid, the attacks the same", attack, Raided(bare, boats: 1), false),
            ("an attack's raid more and another raid fewer", Raided(ambush, others: 1), attack, false),
            ("a raid more with nothing traded", ambush, Raided(ambush, others: 1), false),
        };
        foreach (var c in cases)
        {
            Assert.True(EnemyStyle.Move.RaidsTraded(c.Plain, c.Styled) == c.Stands, $"{c.What}: {(c.Stands ? "stands" : "refused")} ({c.Plain} -> {c.Styled})");
            // (Move.Same reads it: the special moves, size and records the same in every case, the raids decide.)
            Assert.True(EnemyStyle.Move.Same(c.Plain, c.Styled) == c.Stands, $"{c.What}: Move.Same {(c.Stands ? "stands" : "refused")}");
        }
    }

    // ((The trade, R4's positive side: a scene where a coin trade really stands) In red's own waters, a surface group of
    // his, a free red surface group and a free boat about as strong (OwnWaters), a share the one alone meets. He sank a red surface group and
    // the raid-or-boat coin is one the style turns; the counter roll fired, no attack or ambush roll. Bold: the coin's boat would go alone;
    // with the style the raid comes in its place and the surface group goes (one boat fewer, one raid more). Submariner: the coin's raid with
    // the surface group; with the style the boat goes in its place (one boat more, one raid fewer). Each minute a trade (Outcome.Trade, the
    // raid told by the trade: RaidTraded); some minute the trade stands with its raid more or fewer. The raid rule forced to "raids equal" (the
    // earlier reading, in the code): the trade refused, so no such minute.
    public static void ACoinTradeStandsWithItsRaid()
    {
        foreach (EnemyStyle.Kind style in new[] { EnemyStyle.Kind.Bold, EnemyStyle.Kind.Submariner })
        {
            TimedAttackTests.Scene s = OwnWaters(style, share: 1.0);
            DateTime battle = CoinTurned(s, style);
            string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
            int more = style == EnemyStyle.Kind.Bold ? 1 : -1, trades = 0;
            Scan(s, at => (at - battle).TotalHours < Rhythm.LastMoveHours - 1 && !Rhythm.Quiet(s.Sim.State, Ai(s.Sim), s.Region) && BoatAnswerMinute(s, at)
                          && RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style == style,
                 $"a {style} coin", at => Plan(s, saved, at, styles: true), broken: (bare, off) => false,
                 traded: (on, off) => on.Raids - off.Raids == more && off.Boats - on.Boats == more && on.RaidsTold == more, stood: n => trades = n, want: int.MaxValue, most: 8);
            Assert.True(trades > 0, $"({style}: the coin trade stood with its raid {(more > 0 ? "more" : "fewer")} at some minute)");
        }
    }

    // ((The trade, R3 over the whole plan) An everyday draw's bold turn: the arrival is a timed attack's arm in place of the
    // ambush it would have waited as (Rhythm.Draw); later in the same plan the share's sends at him are the plain move's, the chases the ambush
    // would have been followed by, not the attack's arms (Commander.SendToShare, Rhythm.StyledInDraw). Midway in open ocean, a bold admiral,
    // three free red surface groups in reach, the region short since the plan before (so the everyday draw comes), each minute where the draw's
    // ambush roll fires and the attack roll does not: the whole plan's strength sent at her (the existing groups sent and the arrivals drawn)
    // with the style within EnemyStyle.TradeTolerance of the plan without it. DrawnAttackSends off: the attack takes the one arm it has room
    // for in the same plan where the ambush would have been followed by chases until the share is met, and the strength leaves the tolerance.
    // ((1.0.4, the statistics study's tuning) The scene leaned on the day's arrival at him in open ocean, which now comes on one call in four (Rhythm.OpenOceanTurn): run with that rule off, the sends are what it shows.
    public static void ADrawnBoldAttackSendsWhatTheAmbushWould()
    {
        bool rule = Rhythm.OpenOceanRuleOn;
        Rhythm.OpenOceanRuleOn = false;
        try
        {
            ADrawnBoldAttackSendsWhatTheAmbushWouldScene();
        }
        finally
        {
            Rhythm.OpenOceanRuleOn = rule;
        }
    }

    private static void ADrawnBoldAttackSendsWhatTheAmbushWouldScene()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 3, boat: false);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Bold);
        RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int looked = 0, formed = 0, met = 0;
        for (int m = 0; m < 6000 && looked < 12 && met < 2; m++)
        {
            DateTime at = start.AddMinutes(m);
            s.Sim.State.Now = at;
            if (Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) || !Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"a{Ai(s.Sim).ArrivalsMade + 1}", Counter(s.Sim)))
                continue;
            looked++;
            var off = WholePlan(s, saved, at, styles: false);
            var on = WholePlan(s, saved, at, styles: true);
            var bare = WholePlan(s, saved, at, styles: true, drawnSends: false);
            Console.WriteLine($"    a bold draw, minute {m}: off {off.Shown}; on {on.Shown}; rule off {bare.Shown}");
            Assert.True(EnemyStyle.Move.AboutTheSameSize(off.Strength, on.Strength), $"minute {m}: the whole plan's strength {on.Strength:0.0} with the style against {off.Strength:0.0}");
            if (on.DrawnAttack)
                formed++;
            if (bare.DrawnAttack && !EnemyStyle.Move.AboutTheSameSize(off.Strength, bare.Strength))
                met++;
        }
        s.Sim.State.Now = start;
        Assert.True(formed > 0, $"(a draw's bold turn formed the attack at some minute: {formed} of {looked})");
        Assert.True(met > 0, $"(the case met: with the rule off the attack's arms in the same plan passed the tolerance; {looked} minutes looked at)");
    }

    // ((The trade, R3 over the whole plan: Home's KnownGroups joins the drawn attack) As above, with a fourth free red
    // surface group whose attacking chase ended at sea (RhythmState.JobDone: a known group, seen to by Commander.Home after the share's sends).
    // Each minute where the draw's bold turn formed the attack and the known group was given its next step: the same step as without the
    // style (a shadow or a lane raid: without the style there is no attack to join), never an arm of the drawn attack, and the whole plan's
    // strength at her, that group's chase counted, within EnemyStyle.TradeTolerance. The skip taken out of CommanderKnown.JoinAttack: the
    // known group joins the drawn attack in the same plan.
    public static void ADrawnBoldAttackTakesNoKnownGroupInItsPlan()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 4, boat: false);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Bold);
        RhythmOf(s.Sim).Measure(Red, Ai(s.Sim));
        int known = s.Surface[3].Id;
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int looked = 0, seen = 0;
        for (int m = 0; m < 6000 && looked < 40 && seen < 4; m++)
        {
            DateTime at = start.AddMinutes(m);
            s.Sim.State.Now = at;
            if (Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) || !Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"a{Ai(s.Sim).ArrivalsMade + 1}", Counter(s.Sim)))
                continue;
            looked++;
            var off = WholePlan(s, saved, at, styles: false, known: known);
            var on = WholePlan(s, saved, at, styles: true, known: known);
            Console.WriteLine($"    a bold draw with a known group, minute {m}: off {off.Shown}; on {on.Shown}");
            if (!on.DrawnAttack || on.Known == null)
                continue;
            seen++;
            Assert.True(on.Known == off.Known, $"minute {m}: the known group's step with the style {on.Known}, without {off.Known}");
            Assert.True(!on.KnownArm, $"minute {m}: the known group is an arm of the attack the draw formed in this plan ({on.Shown})");
            Assert.True(EnemyStyle.Move.AboutTheSameSize(off.Strength, on.Strength), $"minute {m}: the whole plan's strength {on.Strength:0.0} with the style against {off.Strength:0.0}");
        }
        s.Sim.State.Now = start;
        Assert.True(seen > 0, $"(a draw's bold turn formed the attack and the known group was given its step at some minute: {seen} of {looked})");
    }

    // ((The trade: the counter answer was asked before it knew chasesOnly) As ADrawnBoldAttackSendsWhatTheAmbushWould,
    // but in red's own waters (so the draw's arm can be a surface group, which waits nowhere and sets no ambush: in open ocean the arm is a
    // boat waiting ahead, which holds her slot either way), with a free red boat too and Midway's strike landed on Knevichi (her last move
    // CarrierStruck, B5's way out). Each minute within the
    // record's LastMoveHours where the draw's ambush roll fires, the attack roll does not and the share's counter roll at her fires: where the
    // draw's bold turn formed the attack, the share's answer is the plain plan's (the draw's ambush held her slot, so the table's answer): the
    // same groups sent in the same order (the first the same), the same lean raid granted or not, her last move kept or not as without the
    // style. The slot taken as free (Rhythm.Answer's slotHeld out, in the code): the way-out answer, no lean raid where the plain plan had one.
    public static void ADrawnBoldAttackLeavesTheSharesAnswerAsTheAmbushWould()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Find("CVBG Midway"), 3, boat: true);
        EnemyStyleTests.StyleAll(s.Sim, EnemyStyle.Kind.Bold);
        Rhythm rhythm = RhythmOf(s.Sim);
        rhythm.OnStrikeLanded(new StrikeLanded { Base = s.Sim.State.Base("knevichi"), AttackerSideId = s.His.SideId, CarrierHullId = s.His.Ships[0].Id, Weight = 500, LaunchedAt = s.Sim.State.Now });
        Assert.True(Ai(s.Sim).Rhythm.LastMove[s.His.Id].Kind == HisMoveKind.CarrierStruck, "(her strike: her last move)");
        rhythm.Measure(Red, Ai(s.Sim));
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int looked = 0, seen = 0, raids = 0;
        for (int m = 0; m < 6000 && looked < 40 && seen < 4; m++)
        {
            DateTime at = start.AddMinutes(m);
            s.Sim.State.Now = at;
            if ((at - start).TotalHours >= Rhythm.LastMoveHours - 1)
                break;
            if (Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) || !Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"a{Ai(s.Sim).ArrivalsMade + 1}", Counter(s.Sim))
                || !Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)))
                continue;
            looked++;
            var off = WholePlan(s, saved, at, styles: false);
            var on = WholePlan(s, saved, at, styles: true);
            Console.WriteLine($"    a bold draw after her strike, minute {m}: off {off.Shown}; on {on.Shown}");
            if (!on.DrawnAttack || on.Sent.Count == 0)
                continue;
            seen++;
            if (off.Raid)
                raids++;
            Assert.True(on.Sent.SequenceEqual(off.Sent), $"minute {m}: the groups sent with the style [{string.Join(", ", on.Sent)}], without [{string.Join(", ", off.Sent)}]");
            Assert.True(on.Raid == off.Raid, $"minute {m}: the lean raid {(on.Raid ? "granted" : "not granted")} with the style, {(off.Raid ? "granted" : "not granted")} without");
            Assert.True(on.Kept == off.Kept, $"minute {m}: her last move {(on.Kept ? "kept" : "struck off")} with the style, {(off.Kept ? "kept" : "struck off")} without");
        }
        s.Sim.State.Now = start;
        Assert.True(seen > 0 && raids > 0, $"(a draw's bold turn formed the attack and the share sent at her with the counter roll fired, the plain plan granting the lean raid: {seen} of {looked}, {raids} with the raid)");
    }

    // Red's whole plan at `when` on a copy of `saved`, the region short since the plan before (the everyday draw comes): the strength sent at
    // his group (the existing groups given a chase or a wait at him in the plan, the arrivals drawn at him), and whether an attack at him has an
    // arrival of this plan as its arm (the draw's bold turn). With `known`, that group's job done (a known group): its step at the plan (null:
    // none given) and whether it is an arm of the attack at him.
    // (With the lean raid granted today in the region, the groups sent in the order given (the first sent first) and whether her last move stands.)
    private static (double Strength, bool DrawnAttack, string Shown, string Known, bool KnownArm, bool Raid, List<int> Sent, bool Kept) WholePlan(TimedAttackTests.Scene s, string saved, DateTime when, bool styles,
                                                                                                         bool drawnSends = true, int known = 0)
    {
        CampaignState state = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out _);
        // ((1.0.1 package 5, item 19) The world's cap switch is never saved: kept across the copy.)
        state.NoShipCap = s.Sim.State.NoShipCap;
        state.NoFarSea = s.Sim.State.NoFarSea;
        var copy = new CampaignSim(state, RhythmTests.Nav("east_asia_1985"), s.Sim.Catalog);
        copy.Weather.Sample = (p, utc) => default;
        SideAiState ai = copy.AI.Memory(Red);
        ai.Rhythm.ShortSince[s.Region] = when.AddMinutes(-30);
        ai.Rhythm.LeanRaids.Clear();
        if (known != 0 && state.TaskForces.First(t => t.Id == known) is TaskForce k)
        {
            // (Its job done, and he holds a contact on it: Rhythm.HeHolds, a known group's own test.)
            ai.Rhythm.JobDone[known] = when.AddMinutes(-30);
            state.IntelOf(s.His.SideId).Contacts[known] = new Contact { MoverId = known, Kind = ContactKind.Surface, Position = k.Position, LastSeen = when, Count = k.Ships.Count };
        }
        var groupsBefore = new HashSet<int>(state.TaskForces.Select(t => t.Id));
        EnemyStyle.Enabled = styles;
        EnemyStyle.DrawnAttackSends = drawnSends;
        try
        {
            TimedAttackTests.PlanAt(copy, when);
        }
        finally
        {
            EnemyStyle.Enabled = true;
            EnemyStyle.DrawnAttackSends = true;
        }
        List<TaskForce> sent = ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == s.His.Id && t.Since == when && groupsBefore.Contains(t.MoverId))
            .Select(t => state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId)).Where(g => g != null).ToList();
        List<Arrival> drawn = ai.Arrivals.Where(a => a.Decided == when && a.TargetId == s.His.Id).ToList();
        double strength = sent.Sum(g => RhythmTests.Strength(copy, g)) + drawn.Sum(a => copy.AI.Cast.StrengthOf(a.Classes));
        TimedAttack attack = Rhythm.AttackOn(ai, s.His);
        bool drawnAttack = attack != null && drawn.Any(a => a.AttackId == attack.Id);
        string shown = $"{strength:0.0}: sent [{string.Join(", ", sent.Select(g => $"{g.Id} {RhythmTests.Strength(copy, g):0.0}"))}], drawn [{string.Join(", ", drawn.Select(a => $"{a.TemplateId}{(a.AttackId != 0 ? " arm" : "")}{(a.WaitAt != null ? " waits" : "")}"))}]"
                       + $"{(attack != null ? $", attack {attack.Id} arms {Rhythm.Arms(ai, attack)}" : "")}";
        string step = known == 0 ? null : string.Join("+", ai.Rhythm.KnownMoves.Where(k => k.GroupId == known && k.At == when).Select(k => k.Step));
        if (step == "")
            step = null;
        bool knownArm = known != 0 && attack != null && Rhythm.ArmTasks(ai, attack).Any(t => t.MoverId == known);
        if (known != 0)
            shown += $", known {step ?? "no step"}{(knownArm ? " (arm)" : "")}";
        bool raid = ai.Rhythm.LeanRaids.TryGetValue(s.Region, out DateTime day) && day == when.Date;
        shown += $"{(raid ? ", lean raid" : "")}{(ai.Rhythm.LastMove.ContainsKey(s.His.Id) ? ", her last move kept" : "")}";
        return (strength, drawnAttack, shown, step, knownArm, raid, sent.Select(g => g.Id).ToList(), ai.Rhythm.LastMove.ContainsKey(s.His.Id));
    }

    // ((The guard: certain was true even if an attack was forming or the attack roll fired now) In red's own
    // waters, a submariner admiral, a surface group of his: the counter roll and the attack roll both fired, so the share's send forms a timed
    // attack and sends arms, not the plain chases the guard works out. The submariner's boat answer is refused there whatever the order (the
    // same group first or not): the plan as with no style. AnswerAttackGuarded off: the turn stands where the same group goes first. (With raids
    // equal, no count is left that this order could change today: the test shows the refusal; the rule keeps the guard's comparison honest.)
    public static void AStyledAnswerIsRefusedWhereAnAttackFormsOrRolls()
    {
        TimedAttackTests.Scene s = OwnWaters(EnemyStyle.Kind.Submariner, share: 1.0, far: true);
        string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
        DateTime start = s.Sim.State.Now;
        int looked = 0, stood = 0;
        const string turn = "Submariner a counter's surface group is a boat";
        for (int m = 0; m < 6000 && looked < 8; m++)
        {
            DateTime at = start.AddMinutes(m);
            s.Sim.State.Now = at;
            if (!Rhythm.CounterRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)) || !Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim)))
                continue;
            looked++;
            Outcome off = Plan(s, saved, at, styles: false);
            Outcome on = Plan(s, saved, at, styles: true);
            Outcome bare = Plan(s, saved, at, styles: true, answerAttack: false);
            Console.WriteLine($"    an answer with an attack rolled, minute {m}: off {off}; on {on}; rule off {bare}");
            Assert.True(on.SameSends(off) && on.Raids == off.Raids && on.Left == off.Left, $"minute {m}: with the style {on}; without {off}");
            // (Standing, the turn is told as a trade or, the same group going first, as order only.)
            bool Stood(Outcome o) => o.Turns.Split("; ").Any(t => t == turn || t == "order only " + turn);
            Assert.True(!Stood(on), $"minute {m}: the boat answer refused where the attack rolled ({on.Turns})");
            if (Stood(bare))
                stood++;
        }
        s.Sim.State.Now = start;
        Assert.True(looked > 0 && stood > 0, $"(the case met: with the rule off the boat answer stood where the attack rolled; {looked} minutes, {stood} stood)");
    }

    // ((The guard: the draws' Move.Struck rule) Midway in red's own waters, a submariner
    // admiral; he sank a red surface group and the coin fell on the raid, which the submariner turns into the boat; red's submarine templates
    // made coastal (so never drawn: the coin still sees them), so the draw's arrival is no boat. Without the style the raid's answer strikes his
    // last move off; the boat's answer with an arrival not of its kind leaves it standing, to be answered again. An everyday draw at each minute
    // whose lean roll fires (no attack or ambush roll): the same records with the style. The raid rule off alone: still the same (the Struck rule
    // refuses it). The raid rule and the Struck rule (SendsGuarded) off: a record left standing.
    public static void ADrawLeavesTheSameRecords()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Find("CVBG Midway");
        RhythmTests.Busy(s.Sim);
        var boats = s.Sim.State.Definition.groupTemplates.Where(t => t.side == Red && t.kind == "submarine" && !t.coastal).ToList();
        try
        {
            foreach (var t in boats)
                t.coastal = true;
            DateTime battle = CoinTurned(s, EnemyStyle.Kind.Submariner);
            string saved = CampaignSave.Write(s.Sim.State, new CampaignSave.Header { CampaignId = s.Sim.State.Definition.id });
            DateTime start = s.Sim.State.Now;
            int looked = 0, met = 0;
            for (int m = 0; m < 6000 && looked < 8 && met < 2; m++)
            {
                DateTime at = start.AddMinutes(m);
                s.Sim.State.Now = at;
                if ((at - battle).TotalHours >= Rhythm.LastMoveHours - 1 || Rhythm.Quiet(s.Sim.State, Ai(s.Sim), s.Region)
                    || !Rhythm.LeanRoll(s.Sim.State, Red, s.Region, s.His.Id, 0, Counter(s.Sim)) || Rhythm.AttackRoll(s.Sim.State, Red, s.His.Id, Counter(s.Sim))
                    || Rhythm.AmbushRoll(s.Sim.State, Red, s.His.Id, $"a{Ai(s.Sim).ArrivalsMade + 1}", Counter(s.Sim))
                    || RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style != EnemyStyle.Kind.Submariner)
                    continue;
                looked++;
                var off = DrawOn(s, saved, at, styles: false);
                var on = DrawOn(s, saved, at, styles: true);
                var raidsOff = DrawOn(s, saved, at, styles: true, raids: false);
                var bare = DrawOn(s, saved, at, styles: true, raids: false, sends: false);
                Console.WriteLine($"    a submariner's coin in a draw, minute {m}: off {off}; on {on}; raid rule off {raidsOff}; raid and Struck rules off {bare}");
                Assert.True(on.Left == off.Left && on.Raids == off.Raids, $"minute {m}: with the style {on}, without {off}");
                Assert.True(raidsOff.Left == off.Left, $"minute {m}: the raid rule off, the Struck rule refuses it: {raidsOff}, without {off}");
                if (bare.Left != off.Left)
                    met++;
            }
            s.Sim.State.Now = start;
            Assert.True(met > 0, $"(the case met: with the Struck rule off the boat's answer left his last move standing; {looked} minutes looked at)");
        }
        finally
        {
            foreach (var t in boats)
                t.coastal = false;
        }
    }

    // An everyday draw at his group on a copy of `saved` at `at`: his last moves left, the lean's raids written, the turns told.
    private static (int Left, int Raids, string Arrival, string Turns) DrawOn(TimedAttackTests.Scene s, string saved, DateTime at, bool styles, bool sends = true, bool raids = true)
    {
        CampaignState state = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out _);
        // ((1.0.1 package 5, item 19) The world's cap switch is never saved: kept across the copy.)
        state.NoShipCap = s.Sim.State.NoShipCap;
        state.NoFarSea = s.Sim.State.NoFarSea;
        var copy = new CampaignSim(state, RhythmTests.Nav("east_asia_1985"), s.Sim.Catalog);
        copy.Weather.Sample = (p, utc) => default;
        SideAiState ai = copy.AI.Memory(Red);
        state.Now = at;
        ai.Rhythm.LeanRaids.Clear();
        EnemyStyle.Enabled = styles;
        EnemyStyle.SendsGuarded = sends;
        EnemyStyle.RaidsGuarded = raids;
        var told = new List<string>();
        EnemyStyle.Turned = (side, style, what, key) => told.Add($"{style} {what}");
        EnemyStyle.Refused = (side, style, what, key) => told.Add($"refused {style} {what}");
        Arrival drawn;
        try
        {
            copy.AI.Rhythm.Measure(Red, ai);
            RegionPace pace = RhythmTests.Pace(copy, s.Region);
            drawn = copy.AI.Rhythm.Draw(Red, ai, pace, ArrivalPurpose.Everyday, 1e6, capital: false, pace.Group(s.His.Id), 0);
        }
        finally
        {
            EnemyStyle.Turned = null;
            EnemyStyle.Refused = null;
            EnemyStyle.Enabled = true;
            EnemyStyle.SendsGuarded = true;
            EnemyStyle.RaidsGuarded = true;
        }
        return (ai.Rhythm.LastMove.Count, ai.Rhythm.LeanRaids.Count, drawn?.TemplateId, string.Join("; ", told));
    }

    // He sank a red surface group near Midway, battle after battle 7 minutes apart, until the raid-or-boat coin is one `style` turns. The battle's
    // time.
    private static DateTime CoinTurned(TimedAttackTests.Scene s, EnemyStyle.Kind style)
    {
        EnemyStyleTests.StyleAll(s.Sim, style);
        TaskForce sunk = s.Sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !s.Surface.Contains(t) && t != s.Boat
                                                           && !s.Sim.Catalog.IsSubmarine(t.Ships[0].UnitIni));
        DateTime battle = s.Sim.State.Now;
        for (int i = 0; ; i++)
        {
            Assert.True(i < 200, $"(a battle whose coin {style} turns)");
            Ai(s.Sim).Rhythm.LastMove.Clear();
            battle = s.Sim.State.Now = s.Sim.State.Now.AddMinutes(7);
            var plan = new BattlePlan();
            plan.Units.Add(new BattleUnit { Tag = "red-1", SideId = Red, Kind = BattleUnitKind.Ship, Hull = sunk.Ships[0], TaskForce = sunk, UnitIni = sunk.Ships[0].UnitIni });
            plan.Units.Add(new BattleUnit { Tag = "blue-1", SideId = Blue, Kind = BattleUnitKind.Ship, Hull = s.His.Ships[0], TaskForce = s.His, UnitIni = s.His.Ships[0].UnitIni });
            Rhythm.AfterBattle(s.Sim.State, s.Sim.Catalog, Red, s.His.Position, plan, new List<string> { "red-1" }, enemyLost: true);
            if (RhythmOf(s.Sim).Answer(Red, Ai(s.Sim), s.Region, s.His, commit: false).Style == style)
                return battle;
        }
    }
}
