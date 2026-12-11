using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 7) Breaking off in the exchange,
// a test a rule: WeaponExchange.BreakOff.cs. On the 1985 snapshot (SnapshotCatalog) through
// AutoResolve.Resolve and its event log, seeded.
internal static class AutoResolveStep7Tests
{
    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);
    private const int Seeds = 60;

    // Blue at Here, red `east` nm east of it.
    private static BattlePlan Placed(BattlePlan plan, double east)
    {
        foreach (BattleUnit unit in plan.Units)
            unit.Position = unit.SideId == B ? Here : GeoPoint.Offset(Here, 90, east);
        return plan;
    }

    private static List<AutoResolve.Outcome> Fights(Func<BattlePlan> plan, IUnitCatalog catalog, bool fightToEnd = false, int seeds = Seeds) =>
        Enumerable.Range(0, seeds).Select(seed => AutoResolve.Resolve(plan(), catalog, seed, launch: false, fightToEnd: fightToEnd)).ToList();

    private static LogUnit U(AutoResolve.Outcome o, string tag) => o.Log.UnitOf(tag);

    // The first band (its key) a unit had one of these events in; int.MaxValue: never.
    private static int First(AutoResolve.Outcome o, string tag, params LogEventKind[] kinds) =>
        U(o, tag) is LogUnit u ? o.Log.Events.Where(e => e.Unit == u.Id && kinds.Contains(e.Kind)).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min() : int.MaxValue;

    private static bool Withdrew(AutoResolve.Outcome o, string tag) => First(o, tag, LogEventKind.BrokeOff) < int.MaxValue;

    private static bool Attack(LogPhase p) => p == LogPhase.Air || p == LogPhase.Strike || p == LogPhase.Missile || p == LogPhase.Gun || p == LogPhase.Torpedo || p == LogPhase.Asw;

    private static List<LogSalvo> Attacks(AutoResolve.Outcome o, string tag) =>
        U(o, tag) is LogUnit u ? o.Log.Salvos.Where(s => s.Shooter == u.Id && Attack(s.Phase) && s.Rounds > 0).ToList() : new List<LogSalvo>();

    private static void AddsUp(AutoResolve.Outcome o, string what)
    {
        string breach = o.Log.Check(o) ?? o.Log.CheckDetection();
        Assert.True(breach == null, $"{what}: the log adds up and fires at nothing unseen ({breach})");
    }

    // (Rule 1: "badly outmatched") A Knox against two Ludas 70 nm off (benchmark N3): her strength against ships (her ASuW) is under
    // half theirs. ("Outmatched" only once the side is in the fight.) At 70 nm neither reaches the other and
    // nobody has fired: she closes, fires her Harpoons (65 nm), and only then may break off. (Rule 5) With "fight to the end" she
    // never breaks off and fires her Harpoons.
    public static void AnOutmatchedSideBreaksOff()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan() => Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84").Ships(R, "plan_dd_luda1", 2).Plan, 70);
        List<AutoResolve.Outcome> runs = Fights(Plan, catalog);
        foreach (AutoResolve.Outcome o in runs)
            AddsUp(o, "outmatched");
        string knox = "blue-usn_ff_knox_84-0";
        Assert.True(runs.All(o => !Withdrew(o, knox) || Attacks(o, knox).Count > 0 || o.Log.Salvos.Any(s => s.Results.Any(r => r.Target == U(o, knox).Id))),
            "she breaks off only once she fired or was fired at");
        Assert.True(runs.Count(o => Attacks(o, knox).Any(s => s.Phase == LogPhase.Missile)) >= runs.Count * 9 / 10 && runs.Any(o => Withdrew(o, knox)),
            $"she fires her Harpoons ({runs.Count(o => Attacks(o, knox).Any(s => s.Phase == LogPhase.Missile))} of {runs.Count}), then may break off");
        List<AutoResolve.Outcome> held = Fights(Plan, catalog, fightToEnd: true);
        Assert.True(held.All(o => !Withdrew(o, "blue-usn_ff_knox_84-0")) && held.Any(o => o.Fired.TryGetValue("blue-usn_ff_knox_84-0", out var f) && f.Values.Sum() > 0),
            "fight to the end: the Knox fights on and fires");
        // (The enemy still breaks off by its own rules: a Luda alone and hurt, in some run.)
        Assert.True(held.All(o => !o.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && o.Log.Units[e.Unit].SideId == B)), "only ours held");
    }

    // (Rule 3b) An unfound submarine doesn't count in the strength that makes the other side break off: a Perry with a Victor III 60 nm
    // off, beyond any sonar, never breaks off for it in the first band.
    public static void AnUnfoundSubmarineDoesNotCount()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry").Ships(R, "wp_ssn_victor3").Plan, 60), catalog);
        Assert.True(runs.All(o => First(o, "blue-usn_ffg_oliver_hazard_perry-0", LogEventKind.BrokeOff) > o.Log.Bands[0]
                                  || First(o, "red-wp_ssn_victor3-0", LogEventKind.Detected) <= o.Log.Bands[0]),
            "no break-off in the first band for a submarine nobody found");
    }

    // (Rule 1: "heavy losses", about 40 % of its warships' value in this battle) Two Perrys against two (N4): a side that lost one of its
    // two (half its value) and has the other afloat at the end had her withdraw.
    public static void HeavyLossesBreakOff()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry", 2).Ships(R, "usn_ffg_oliver_hazard_perry", 2).Plan, 60), catalog, seeds: 150);
        int checkedRuns = 0;
        foreach (AutoResolve.Outcome o in runs)
            foreach (string side in new[] { B, R })
            {
                string[] tags = { $"{side}-usn_ffg_oliver_hazard_perry-0", $"{side}-usn_ffg_oliver_hazard_perry-1" };
                if (tags.Count(o.Destroyed.Contains) != 1)
                    continue;
                checkedRuns++;
                string survivor = tags.Single(t => !o.Destroyed.Contains(t));
                Assert.True(Withdrew(o, survivor), $"{survivor}: her side lost half its value, she withdrew");
            }
        Assert.True(checkedRuns >= 10, $"enough runs with one of two lost ({checkedRuns})");
    }

    // (Rule 1: "nothing it carries can hurt the enemy") A Knox with her magazines empty facing a freighter (which rates nothing, so
    // nobody is outmatched) breaks off after the first band.
    public static void NothingToHurtWithBreaksOff()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84", 1, h => h.Ammo.Clear()).Ships(R, "civ_ms_freighter_a").Plan, 20), catalog);
        Assert.True(runs.All(o => First(o, "blue-usn_ff_knox_84-0", LogEventKind.BrokeOff) <= o.Log.Bands[Math.Min(1, o.Log.Bands.Count - 1)]),
            "the empty Knox breaks off after the first band");
        // (With something to fire she stays: her 5-inch gun reaches the freighter in the close band.)
        List<AutoResolve.Outcome> armed = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84").Ships(R, "civ_ms_freighter_a").Plan, 20), catalog);
        Assert.True(armed.All(o => !Withdrew(o, "blue-usn_ff_knox_84-0")), "armed, she fights on");
    }

    // (Rule 2, rule 1's "mission done") A convoy scatters from the band one of its merchants is attacked in (hit that band, then out), and
    // its escorts, their work done, withdraw (benchmark C3: 6 freighters, a Knox and a Perry against a Victor III 15 nm off).
    public static void AConvoyScattersAndItsEscortsLeave()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan() => Placed(new PlanBuilder(catalog).Ships(B, "civ_ms_freighter_a", 6).Ships(B, "usn_ff_knox_84").Ships(B, "usn_ffg_oliver_hazard_perry")
            .Ships(R, "wp_ssn_victor3").Plan, 15);
        int scattered = 0;
        foreach (AutoResolve.Outcome o in Fights(Plan, catalog))
        {
            AddsUp(o, "convoy");
            var merchants = Enumerable.Range(0, 6).Select(i => $"blue-civ_ms_freighter_a-{i}").ToList();
            int attacked = o.Log.Salvos.Where(s => s.Results.Any(r => r.Target >= 0 && merchants.Contains(o.Log.Units[r.Target].Tag)) || false)
                .Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
            if (attacked == int.MaxValue)
                continue;
            scattered++;
            Assert.True(merchants.All(m => First(o, m, LogEventKind.Scattered, LogEventKind.Lost) <= attacked), "every merchant scattered (or lost) in the band one was hit");
            foreach (string escort in new[] { "blue-usn_ff_knox_84-0", "blue-usn_ffg_oliver_hazard_perry-0" }.Where(t => !o.Destroyed.Contains(t)))
                Assert.True(Withdrew(o, escort), $"{escort}: the convoy gone, she withdraws");
        }
        Assert.True(scattered >= Seeds / 2, $"the convoy attacked in most runs ({scattered})");
        // (Fight to the end: convoys still scatter.)
        Assert.True(Fights(Plan, catalog, fightToEnd: true, seeds: 20).Any(o => o.Log.Events.Any(e => e.Kind == LogEventKind.Scattered)), "fight to the end: the convoy still scatters");
    }

    // A group breaking away on the map (an AI Withdraw intent) only defends in the first band and is out after it; an enemy fires at
    // it only if faster: a Perry (29 kn) never at a withdrawing Perry, a Spruance (32.5 kn) may.
    public static void AWithdrawingGroupOnlyDefends()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (string pursuer in new[] { "usn_ffg_oliver_hazard_perry", "usn_dd_spruance" })
        {
            List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, pursuer).Ships(R, "usn_ffg_oliver_hazard_perry")
                .With(p => p.Units.Single(u => u.SideId == R).Intent = BattleIntent.Withdraw).Plan, 20), catalog);
            string leaver = "red-usn_ffg_oliver_hazard_perry-0";
            Assert.True(runs.All(o => Attacks(o, leaver).Count == 0 && First(o, leaver, LogEventKind.BrokeOff, LogEventKind.Lost) == o.Log.Bands[0]),
                $"{pursuer}: the withdrawing Perry fires nothing and is out after the first band");
            bool fired = runs.Any(o => Attacks(o, $"blue-{pursuer}-0").Count > 0);
            Assert.True(fired == (pursuer == "usn_dd_spruance"), $"{pursuer} fires at her: {fired}");
        }
    }

    // (Rule 2) A landing committed to its beach (a beach battle's landing group) and a base's defenders (the groups sortied from its
    // port) fight on: the outmatched Knox of AnOutmatchedSideBreaksOff never breaks off as either.
    public static void ACommittedLandingAndTheDefendersFightOn()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (bool beach in new[] { true, false })
        {
            BattlePlan Plan()
            {
                BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84").Ships(R, "plan_dd_luda1", 2).Plan, 70);
                plan.Units.Single(u => u.SideId == B).GroupId = 7;
                plan.Engagement.Landing = beach ? new Landing { Beach = true, TaskForceId = 7, AttackerSideId = B } : new Landing { Approach = true, TaskForceId = 9, AttackerSideId = R };
                if (!beach)
                    plan.Engagement.Landing.Sortied.Add(7);
                return plan;
            }
            Assert.True(Fights(Plan, catalog, seeds: 20).All(o => !Withdrew(o, "blue-usn_ff_knox_84-0")), $"{(beach ? "a committed landing" : "a base's defenders")}: she fights on");
        }
    }

    // A damaged ship alone: the Spruance at 60 % (N6) breaks off after the first band, out by the end of her parting band.
    public static void ADamagedShipRetiresAlone()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_dd_spruance", 1, h => h.Damage = 0.6).Ships(B, "usn_dd_spruance")
            .Ships(R, "wp_em_sovremenny").Plan, 60), catalog);
        string damaged = "blue-usn_dd_spruance-0";
        foreach (AutoResolve.Outcome o in runs.Where(o => First(o, damaged, LogEventKind.Lost) > o.Log.Bands[0]))
            Assert.True(First(o, damaged, LogEventKind.BrokeOff, LogEventKind.Lost) <= o.Log.Bands[Math.Min(1, o.Log.Bands.Count - 1)], "the damaged Spruance retires after the first band");
    }

    // (Rule 2) A submarine evades after attacking when the enemy holds it or its torpedoes are gone, or once damaged; undetected with
    // torpedoes left it attacks again (U5: a Los Angeles 25 nm from two Udaloys): it never withdraws before it fired or was hit.
    // ((0.26, auto-resolve step 7b) Three Udaloys here, not two: since the countermeasures' fixes (the game's
    // home-on-jam order and 0.01 floor, terminal speeds) the LA withdrew in none of the 60 runs against two (U5: an Udaloy sunk 94 %), so
    // the rule had nothing to show; the rule itself is unchanged.)
    public static void ASubmarineEvadesAfterAttacking()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(R, "wp_bpk_udaloy", 3).Ships(B, "usn_ssn_los_angeles").Plan, 25), catalog);
        string la = "blue-usn_ssn_los_angeles-0";
        int withdrew = 0;
        foreach (AutoResolve.Outcome o in runs)
        {
            AddsUp(o, "LA");
            int broke = First(o, la, LogEventKind.BrokeOff);
            if (broke == int.MaxValue)
                continue;
            withdrew++;
            bool firedOrHit = Attacks(o, la).Any(s => s.Band <= broke) || o.Log.Salvos.Any(s => s.Band <= broke && s.Results.Any(r => r.Fate == RoundFate.Hit && r.Target == U(o, la).Id));
            Assert.True(firedOrHit, "the LA withdraws only after it fired or was hit");
        }
        Assert.True(withdrew > 0, "the LA withdraws in some runs");
    }

    // (Rule 2) Bingo: bands on station = (fuel − reserve − the way home) ÷ the loiter burn a band, one at least; a P-3C coming in with
    // a twentieth of its fuel goes home after the first band.
    public static void AircraftGoHomeAtBingo()
    {
        Assert.True(WeaponExchange.BingoBands(1000, 0, 0, 500) == 4 && WeaponExchange.BingoBands(1000, 100, 150, 500) == 3 && WeaponExchange.BingoBands(50, 0, 0, 500) == 1,
            "bands on station from the fuel");
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan(double fuel) => new PlanBuilder(catalog).Aircraft(B, "usn_p-3c", 1, "ASW").Ships(R, "wp_ss_foxtrot").With(p => p.Units.Single(u => u.SideId == B).FuelShare = fuel).Plan;
        var low = Enumerable.Range(0, 20).Select(s => AutoResolve.Resolve(Plan(0.05), catalog, s)).ToList();
        Assert.True(low.All(o => First(o, "blue-usn_p-3c-0", LogEventKind.Left) == o.Log.Bands[0]), "a P-3C at a twentieth of its fuel (242 of its 4,833 nm, 172 a band) goes home after one band");
        var full = Enumerable.Range(0, 20).Select(s => AutoResolve.Resolve(Plan(1), catalog, s)).ToList();
        Assert.True(full.Any(o => First(o, "blue-usn_p-3c-0", LogEventKind.Left) > o.Log.Bands[0]), "full, it stays longer");
    }

    // (Rules 3a, 3c) An undetected submarine keeps attacking those that broke off while it can catch them, at most MaxPursuitBands bands
    // past the battle's end; then the report says it missed its chance (a Victor III, 15 kn, 12 nm from 4 freighters slowed to 10 kn by
    // their damage).
    public static void AnUndetectedSubmarinePursues()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(R, "wp_ssn_victor3").Ships(B, "civ_ms_freighter_a", 4, h => h.Damage = 0.6).Plan, 12), catalog);
        int afterScatter = 0, missed = 0;
        foreach (AutoResolve.Outcome o in runs)
        {
            AddsUp(o, "pursuit");
            Assert.True(o.Log.Bands.Count <= WeaponExchange.Schedule(12, 0, AutoResolve.Rounds, false, out _).Count + WeaponExchange.MaxPursuitBands + 1, "pursuit bands capped");
            int scattered = o.Log.Events.Where(e => e.Kind == LogEventKind.Scattered).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min();
            if (o.Log.Salvos.Any(s => s.Phase == LogPhase.Torpedo && s.Band > scattered && s.Results.Any(r => r.Fate == RoundFate.Hit)))
                afterScatter++;
            if (o.Log.Events.Any(e => e.Kind == LogEventKind.MissedChance))
                missed++;
        }
        Assert.True(afterScatter > 0, $"the Victor hits scattered merchants after they broke off ({afterScatter} runs)");
        // (A Los Angeles slowed to 10.5 kn by the damage it came in with (no snorkel, nothing to find it), its missiles off, 30 nm from freighters
        // of 14.4 kn: they scatter at its first Mk 48s and gain on it; it pursues while they are within its torpedoes' reach, MaxPursuitBands
        // at most, then it missed its chance.)
        foreach (AutoResolve.Outcome o in Fights(() => Placed(new PlanBuilder(catalog).Ships(R, "usn_ssn_los_angeles", 1, h => { h.Damage = 0.6; h.Ammo.Remove("usn_ugm-84c"); h.Ammo.Remove("usn_ugm-109b"); })
                     .Ships(B, "civ_ms_freighter_a", 4).Plan, 30), catalog))
            if (o.Log.Events.Any(e => e.Kind == LogEventKind.MissedChance))
                missed++;
        Assert.True(missed > 0, $"the LA misses its chance in the end in some runs ({missed})");
    }

    // (Rule 7) The salvo reserve is fired too when the shooter is badly damaged, a capital ship is in reach, or the ships in reach
    // are numerous: at least two ships beyond those its salvos this band can cover, one is not.
    public static void TheReserveIsFiredWhenItMustBe()
    {
        Assert.True(!WeaponExchange.ReserveReleased(false, false, 1, 8, 2) && !WeaponExchange.ReserveReleased(false, false, 5, 8, 2), "4 salvos of 2: up to 5 ships, the reserve kept");
        Assert.True(WeaponExchange.ReserveReleased(false, false, 6, 8, 2) && !WeaponExchange.ReserveReleased(false, false, 1, 8, 10)
                    && WeaponExchange.ReserveReleased(false, false, 2, 8, 10), "two ships or more beyond its salvos: fired; one ship it can't make a salvo at: kept");
        Assert.True(WeaponExchange.ReserveReleased(true, false, 1, 8, 2) && WeaponExchange.ReserveReleased(false, true, 1, 8, 2), "badly damaged, or a capital ship in reach: fired");
        Assert.True(!WeaponExchange.ReserveReleased(false, false, 0, 8, 2), "no ship in reach: nothing");
        // (A Spruance against the Kirov, a capital ship, 60 nm off: all eight Harpoons go in the band they reach in some runs.)
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        List<AutoResolve.Outcome> runs = Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_dd_spruance").Ships(R, "wp_rkr_kirov").Plan, 60), catalog, seeds: 20);
        Assert.True(runs.Any(o => o.Log.Bands.Any(b => Attacks(o, "blue-usn_dd_spruance-0").Where(s => s.Band == b && s.Phase == LogPhase.Missile).Sum(s => s.Rounds) == 8)),
            "at a capital ship the Spruance fires all eight Harpoons in a band");
    }

    // (Rule 6) The report says who withdrew, which convoy scattered, which submarine missed its chance: the summary and the band's table.
    public static void TheReportSaysWhoWithdrew()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(R, "wp_ss_kilo").Ships(B, "civ_ms_freighter_a", 4).Ships(B, "usn_ff_knox_84").Plan, 12);
        foreach (int seed in Enumerable.Range(0, 40))
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, catalog, seed, launch: false);
            if (!o.Log.Events.Any(e => e.Kind == LogEventKind.Scattered) || !o.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff))
                continue;
            BattleLog stored = BattleLogs.Store(o.Log, plan, catalog, null);
            var report = new BattleReport { PlayerSideId = B, Log = stored };
            BattleLogs.View view = BattleLogs.Render(report);
            Assert.True(view.Summary.Any(l => l.StartsWith("Withdrew: ")) && view.Summary.Any(l => l.StartsWith("Scattered: ")), $"the summary: {string.Join(" | ", view.Summary)}");
            Assert.True(view.Tables.Any(t => t.Lines.Any(l => l.StartsWith("Withdrew: "))), "the band's table says who withdrew");
            return;
        }
        throw new Exception("no run with a convoy scattered and an escort withdrawn");
    }

    // (Rule 3c's submarine "hunts it": one with no contact on any enemy ship adds no band and missed no chance. A Victor
    // III (15 kn, faster than the freighters' 14.4) joining from 400 nm beyond the contact (its own sensors 50 nm, the freighters' radars,
    // once on, heard by ESM at 225): the freighters 20 nm off are seen only by a Perry of its side breaking away (a Withdraw intent), out after
    // the first band; from then nobody of its side holds them: no pursuit, no "missed its chance".)
    public static void ASubmarineWithNoContactHuntsNobody()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan()
        {
            BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "civ_ms_freighter_a", 2).Ships(R, "usn_ffg_oliver_hazard_perry").Ships(R, "wp_ssn_victor3").Plan, 20);
            plan.Engagement.Contacts.Add(new TaskForce { Id = 1, SideId = B, Name = "Convoy" });
            plan.Engagement.Contacts.Add(new TaskForce { Id = 2, SideId = R, Name = "Perry" });
            foreach (BattleUnit u in plan.Units)
                u.GroupId = u.SideId == B ? 1 : u.UnitIni == "wp_ssn_victor3" ? 3 : 2;
            BattleUnit victor = plan.Units.Single(u => u.UnitIni == "wp_ssn_victor3");
            victor.Position = GeoPoint.Offset(victor.Position, 90, 400);
            plan.Units.Single(u => u.UnitIni == "usn_ffg_oliver_hazard_perry").Intent = BattleIntent.Withdraw;
            return plan;
        }
        foreach (AutoResolve.Outcome o in Fights(Plan, catalog, seeds: 30))
        {
            AddsUp(o, "no contact");
            Assert.True(!o.Log.Events.Any(e => e.Kind == LogEventKind.MissedChance), "no contact: no chance missed");
            Assert.True(o.Log.Bands.Count <= WeaponExchange.Schedule(20, 0, AutoResolve.Rounds, false, out _).Count + 1, $"no pursuit band ({o.Log.Bands.Count} bands)");
        }
    }

    // (AI convoys behave like the player's.) An AI convoy's merchants (their orders' Withdraw intent) and its
    // escort scatter or leave only once attacked: a Victor III 60 nm off, beyond its torpedoes' reach (54 nm) in the first band, never makes them
    // go after it.
    public static void AnAiConvoyScattersOnlyWhenAttacked()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan()
        {
            BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "civ_ms_freighter_a", 4).Ships(B, "usn_ff_knox_84").Ships(R, "wp_ssn_victor3").Plan, 60);
            var convoy = new TaskForce { Id = 4, SideId = B, Name = "Convoy", Convoy = new Convoy() };
            foreach (BattleUnit u in plan.Units.Where(u => u.SideId == B))
            {
                u.TaskForce = convoy;
                u.Intent = u.UnitIni == "usn_ff_knox_84" ? BattleIntent.Escort : BattleIntent.Withdraw;
            }
            return plan;
        }
        foreach (AutoResolve.Outcome o in Fights(Plan, catalog, seeds: 30))
        {
            AddsUp(o, "AI convoy");
            Assert.True(Enumerable.Range(0, 4).All(i => First(o, $"blue-civ_ms_freighter_a-{i}", LogEventKind.BrokeOff, LogEventKind.Scattered) > o.Log.Bands[0]),
                "no merchant out after the first band, unattacked");
            Assert.True(First(o, "blue-usn_ff_knox_84-0", LogEventKind.BrokeOff) > o.Log.Bands[0], "nor its escort");
        }
    }

    // Both sides breaking off at once have no parting band: two Knoxes with nothing aboard 20 nm apart, each nothing to hurt the other
    // with, are both out after the one band.
    public static void BothSidesBreakingOffHaveNoPartingBand()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (AutoResolve.Outcome o in Fights(() => Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84", 1, h => h.Ammo.Clear())
                     .Ships(R, "usn_ff_knox_84", 1, h => h.Ammo.Clear()).Plan, 20), catalog, seeds: 10))
            Assert.True(o.Log.Bands.Count == 1 && Withdrew(o, "blue-usn_ff_knox_84-0") && Withdrew(o, "red-usn_ff_knox_84-0"), "both out after the one band");
    }

    // Outclassed fighters turn away once the air fight has begun (A4: four MiG-23MS, AA-2s of 6.5 nm, against four F-15Cs, Sparrows of 38
    // nm): never before an air-to-air missile was fired, and in some runs.
    public static void OutclassedFightersTurnAway()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Aircraft(R, "wp_mig-23ms", 4, "AirToAir").Aircraft(B, "usaf_f-15c", 4, "AirToAir").Plan;
        int turned = 0;
        foreach (AutoResolve.Outcome o in Enumerable.Range(0, 40).Select(s => AutoResolve.Resolve(plan, catalog, s, firstBand: 1, bands: 4)))
        {
            int firstAam = o.Log.Salvos.Where(s => s.Phase == LogPhase.Air).Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
            foreach (BattleUnit mig in plan.Units.Where(u => u.SideId == R))
            {
                int broke = First(o, mig.Tag, LogEventKind.BrokeOff);
                Assert.True(broke == int.MaxValue || broke >= firstAam, "a MiG turns away only once the air fight has begun");
                if (broke < int.MaxValue)
                    turned++;
            }
        }
        Assert.True(turned > 0, "the MiGs turn away in some runs");
    }

    // A player's group under Avoid contact only defends in the first band and is out after it; fighting to the end, it stays.
    public static void APlayerGroupUnderAvoidContactLeaves()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan Plan()
        {
            BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry").Ships(R, "usn_ffg_oliver_hazard_perry").Plan, 20);
            plan.Units.Single(u => u.SideId == B).TaskForce = new TaskForce { Id = 5, SideId = B, Name = "Avoiding", Rules = Rules.AvoidContact };
            return plan;
        }
        string ours = "blue-usn_ffg_oliver_hazard_perry-0";
        Assert.True(Fights(Plan, catalog, seeds: 20).All(o => Attacks(o, ours).Count == 0 && First(o, ours, LogEventKind.BrokeOff, LogEventKind.Lost) == o.Log.Bands[0]),
            "Avoid contact: fires nothing, out after the first band");
        Assert.True(Fights(Plan, catalog, fightToEnd: true, seeds: 20).All(o => !Withdrew(o, ours)), "fight to the end: it stays");
    }

    // (Invariant I6 for Decide) The same fight with the player's side swapped breaks off alike: the Knox against two Ludas (N3), her
    // withdrawal rate within 5 points whichever side is the player's.
    public static void BreakingOffDoesNotHangOnTheSides()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        double Rate(bool swapped)
        {
            var runs = Fights(() =>
            {
                BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "usn_ff_knox_84").Ships(R, "plan_dd_luda1", 2).Plan, 70);
                if (swapped)
                {
                    plan.Engagement.PlayerSideId = R;
                    plan.Engagement.EnemySideId = B;
                }
                return plan;
            }, catalog, seeds: 3000);
            // ((0.26, step 8) 3,000 seeds, not 300: with MissileHit the 300 gave 16.7 against 27.3 %, sampling; the 3,000 hold within 5 points.)
            return runs.Count(o => Withdrew(o, "blue-usn_ff_knox_84-0")) / 30.0;
        }
        double a = Rate(false), b = Rate(true);
        Assert.True(Math.Abs(a - b) <= 5, $"the Knox withdraws in {a:0.#} % as the player's, {b:0.#} % as the enemy's");
    }

    // (Speed) Breaking off and pursuit keep a typical battle well under 2 ms.
    public static void BreakingOffStaysFast()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = Placed(new PlanBuilder(catalog).Ships(B, "civ_ms_freighter_a", 6).Ships(B, "usn_ff_knox_84").Ships(B, "usn_ffg_oliver_hazard_perry").Ships(R, "wp_ssn_victor3").Plan, 15);
        AutoResolve.Resolve(plan, catalog, 0);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int seed = 0; seed < 50; seed++)
            AutoResolve.Resolve(plan, catalog, seed);
        double ms = watch.Elapsed.TotalMilliseconds / 50;
        Assert.True(ms < 2, $"{ms:0.###} ms a battle");
    }
}
