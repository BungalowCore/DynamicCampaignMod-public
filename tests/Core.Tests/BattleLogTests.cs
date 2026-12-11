using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 4) The battle's event log (Sim/ExchangeLog) and its report (Sim/
// BattleLogs, State/BattleLog): seeded (I7), adding up to the outcome (I8), told under the fog as the report's columns are, a battle left
// early told part by part, kept through a save. The benchmarks check I7 and I8 on 1,000 seeds a case (BenchmarkRunner); here 20.
internal static class BattleLogTests
{
    private const int Seeds = 20;

    // ((0.26, battle viewer) Rounds on a target already gone (Overkill) told
    // apart from the hits, by the word the target's kind takes: a unit ashore "already destroyed", several ships "on targets already sunk", a
    // ship and a submarine "sunk" alike; the same in the salvo table's effect and the feed's card.
    public static void RoundsOnATargetAlreadyGoneAreToldApart()
    {
        var log = new BattleLog();
        log.Units.AddRange(new[] { "blue|S|2||Knox", "blue|S|2||Spruance", "blue|S|2||Perry", "red|S|2||Slava", "red|U|2||Victor", "red|L|2||SAM site", "red|S|2||Kara" });
        log.Weapons.Add("Harpoon");
        int band = ExchangeLog.KeyOf(40);
        log.Bands.Add(band);
        log.Rows.Add($"{band};M;0;0;3;blue;H:3:-1:-1:1,O:5:-1:-1:2");
        log.Rows.Add($"{band};M;1;0;3;blue;O:3:-1:-1:1,O:6:-1:-1:2");
        log.Rows.Add($"{band};M;2;0;2;blue;O:3:-1:-1:1,O:4:-1:-1:1");
        var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Log = log };
        List<BattleLogs.Row> rows = BattleLogs.Render(report).Tables.SelectMany(t => t.Rows).ToList();
        string Effect(string shooter) => rows.Single(r => r.Shooter == shooter).Effect;
        Assert.True(Effect("Knox") == "Slava hit; 2 on a target already destroyed" && rows.Single(r => r.Shooter == "Knox").Hits == "1", $"ashore: {Effect("Knox")}");
        Assert.True(Effect("Spruance") == "3 on targets already sunk", $"several ships: {Effect("Spruance")}");
        Assert.True(Effect("Perry") == "2 on targets already sunk", $"a ship and a submarine: {Effect("Perry")}");
        List<BattleLogs.FeedCard> cards = BattleLogs.Feed(report).Where(c => c.Kind == BattleLogs.FeedKind.Attack).ToList();
        Assert.True(cards.Any(c => c.Result == "1 hit: Slava hit; 2 on a target already destroyed") && cards.Any(c => c.Result == "3 on targets already sunk")
                    && cards.Any(c => c.Result == "2 on targets already sunk"), $"the cards: {string.Join(" / ", cards.Select(c => c.Result))}");
    }

    // ((0.26, battle viewer) Why a battle ended (BattleLogs.EndCause): a side
    // is destroyed when its ships, submarines and units ashore are all lost, or, a side only in the air, its aircraft; that comes before
    // breaking off (the winners' aircraft going home); a base's SAM sites still standing, its CAP shot down, is no side destroyed.
    // Each fixture: the units "side|kind" and the events "unit:kind" (L lost, H gone home, B broke off).
    public static void TheEndCauseCountsEachSidesFightingUnits()
    {
        string Cause(string[] units, string[] events)
        {
            var log = new BattleLog();
            foreach (string u in units)
                log.Units.Add($"{u}|2||unit");
            foreach (string e in events)
            {
                string[] f = e.Split(':');
                log.Events.Add($"0;{f[1]};{f[0]};0");
            }
            return BattleLogs.EndCause(new BattleReport { PlayerSideId = "blue", AutoResolved = true, Log = log });
        }
        var cases = new (string Name, string[] Units, string[] Events, string Expected)[]
        {
            // (Their ships sunk, their aircraft left aloft and gone home; ours went home too.)
            ("ships lost, aircraft left", new[] { "blue|S", "blue|A", "red|S", "red|S", "red|A" }, new[] { "2:L", "3:L", "4:H", "1:H" }, "the enemy was destroyed"),
            // (A raid shot down to the last aircraft, our ships still afloat.)
            ("an all-aircraft raid shot down", new[] { "blue|S", "blue|S", "red|A", "red|A" }, new[] { "2:L", "3:L" }, "the enemy was destroyed"),
            // (A1: the Bear shot down, the F-14s and the E-2C home.)
            ("A1", new[] { "blue|A", "blue|A", "blue|A", "red|A" }, new[] { "2:H", "3:L", "0:H", "1:H" }, "the enemy was destroyed"),
            // (Our all-aircraft strike lost, their ships untouched.)
            ("our all-aircraft strike lost", new[] { "blue|A", "blue|A", "red|S" }, new[] { "0:L", "1:L" }, "our forces were lost"),
            // (Our base: its CAP shot down, its SAM sites standing; the raid went home.)
            ("our base's CAP lost, its SAMs standing", new[] { "blue|L", "blue|L", "blue|A", "blue|A", "red|A" }, new[] { "2:L", "3:L", "4:H" }, "the enemy broke off"),
            // (A strike on their base: its interceptors shot down, its SAM sites standing; our strikers went home.)
            ("their interceptors lost, their SAMs standing", new[] { "blue|A", "blue|A", "red|L", "red|A" }, new[] { "3:L", "0:H", "1:H" }, "our forces broke off"),
            // (Their base's SAM sites and interceptors all destroyed.)
            ("their base destroyed", new[] { "blue|A", "red|L", "red|A" }, new[] { "1:L", "2:L", "0:H" }, "the enemy was destroyed"),
            // (Our ships sunk, our aircraft gone home.)
            ("our ships lost, our aircraft home", new[] { "blue|S", "blue|A", "red|A" }, new[] { "0:L", "1:H", "2:H" }, "our forces were lost"),
        };
        foreach (var (name, units, events, expected) in cases)
        {
            string cause = Cause(units, events);
            Assert.True(cause == expected, $"{name}: \"{cause}\", expected \"{expected}\"");
        }
    }

    private static string Text(BattleLogs.View view) =>
        string.Join("\n", view.Summary.Concat(view.Tables.SelectMany(t => new[] { t.Part, t.Title }.Concat(t.Lines)
            .Concat(t.Rows.Select(r => string.Join(" | ", r.Shooter, r.Weapon, r.Fired, r.Stopped, r.Hits, r.Effect))))).Where(s => s != null));

    // (Before, an in-flight row's side was taken from a round's target, and a round stopped, decoyed or missed has none, so
    // our missiles in flight all stopped were "The enemy's, in flight" and counted as the enemy's in the feed) Our Harpoons in flight at a
    // Slava, every one stopped (the seeds where they are): ours in the table and in the feed's count; the enemy's at us likewise theirs.
    public static void WeaponsInFlightKeepTheirSide()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships("blue", "usn_dd_spruance").Ships("red", "wp_rkr_slava").Plan;
        string ours = plan.Units.First(u => u.SideId == "blue").Tag, theirs = plan.Units.First(u => u.SideId == "red").Tag;
        var weapons = new List<(string, string)> { ("usn_rgm-84c", theirs), ("usn_rgm-84c", theirs) };
        int checkedSeeds = 0;
        for (int seed = 0; seed < 200 && checkedSeeds < 3; seed++)
        {
            AutoResolve.Outcome outcome = WeaponExchange.InFlight(plan, catalog, seed, weapons, null, null, out List<string> hit);
            if (hit.Count > 0)
                continue;
            checkedSeeds++;
            Assert.True(outcome.Log.Salvos.Where(s => s.Phase == LogPhase.InFlight).All(s => s.Side == "blue" && s.Results.All(r => r.Target < 0)),
                        $"seed {seed}: (stopped, no target) still ours");
            var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Log = BattleLogs.Store(outcome.Log, plan, catalog, null, partial: true) };
            BattlesLogsRowCheck(BattleLogs.Render(report), seed);
            Assert.True(BattleLogs.FeedLine(report.Log, "blue")?.StartsWith("Salvos: we fired 2, 0 hit") == true, $"seed {seed}: {BattleLogs.FeedLine(report.Log, "blue")}");
        }
        Assert.True(checkedSeeds > 0, "(some seed where both were stopped)");
        // The enemy's at us: theirs.
        AutoResolve.Outcome at = WeaponExchange.InFlight(plan, catalog, 1, new List<(string, string)> { ("wp_ss-n-12", ours) }, null, null, out _);
        Assert.True(at.Log.Salvos.Single(s => s.Phase == LogPhase.InFlight).Side == "red", "the enemy's in flight at us: theirs");
    }

    private static void BattlesLogsRowCheck(BattleLogs.View view, int seed)
    {
        BattleLogs.Row row = view.Tables.Single(t => t.Title == "Weapons in flight as we left").Rows.Single(r => r.Shooter.Contains("in flight"));
        Assert.True(row.Shooter == "Ours, in flight" && row.Ours && row.Fired == "2" && row.Hits == "0", $"seed {seed}: {row.Shooter} | {row.Fired} | {row.Stopped} | {row.Hits}");
    }

    // (Unidentified aircraft are grouped by flight: "Unidentified flight 1 (12 aircraft)", one row per flight, never
    // one per aircraft) Two unidentified flights, of three and two aircraft, each firing: one row a flight and weapon, numbered, its size
    // given; what our SAMs did to a flight told as how many of it went down; its aircraft gone home counted of it. An identified flight's
    // aircraft by type as before.
    public static void UnidentifiedAircraftAreToldByFlight()
    {
        var catalog = new FixedCatalog();
        var plan = new BattlePlan { Engagement = new Engagement { Id = 4, PlayerSideId = "blue", EnemySideId = "red" } };
        var knox = new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "us_ff", Kind = BattleUnitKind.Ship, Hull = new Hull { Name = "Knox" } };
        plan.Units.Add(knox);
        var log = new ExchangeLog();
        int k = log.Add(knox, "blue", BattleUnitKind.Ship, "us_ff", null, 60, 0).Id;
        var raiders = new List<int>();
        foreach (var (tag, group, id) in new[] { ("a1", "Raid", 10), ("a2", "Raid", 10), ("a3", "Raid", 10), ("b1", "Second", 11), ("b2", "Second", 11) })
        {
            var unit = new BattleUnit { Tag = tag, SideId = "red", UnitIni = "su_bomber", Kind = BattleUnitKind.Aircraft, GroupName = group, GroupId = id };
            plan.Units.Add(unit);
            raiders.Add(log.Add(unit, "red", BattleUnitKind.Aircraft, "su_bomber", null, 1, 0).Id);
        }
        log.Bands.Add(0);
        foreach (int r in raiders)
            log.Salvo(0, LogPhase.Strike, r, "asm", 1).Miss();
        LogSalvo sams = log.Salvo(0, LogPhase.AirDefence, k, "sam", 3);
        sams.Hit(raiders[0]);
        sams.Hit(raiders[1]);
        sams.Miss();
        log.Event(0, LogEventKind.Lost, raiders[0]);
        log.Event(0, LogEventKind.Lost, raiders[1]);
        log.Event(0, LogEventKind.Left, raiders[3]);
        log.Event(0, LogEventKind.Left, raiders[4]);
        var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Fog = true, Log = BattleLogs.Store(log, plan, catalog, u => Scoring.Sight.Seen) };
        BattleLogs.View view = BattleLogs.Render(report);
        List<BattleLogs.Row> rows = view.Tables[0].Rows;
        Assert.True(rows.Count(r => r.Weapon == "asm") == 2, $"one row a flight:\n{Text(view)}");
        Assert.True(rows.Any(r => r.Shooter == "Unidentified flight 1 (3 aircraft)" && r.Fired == "3")
                    && rows.Any(r => r.Shooter == "Unidentified flight 2 (2 aircraft)" && r.Fired == "2"), Text(view));
        Assert.True(rows.Single(r => r.Shooter == "Knox").Effect == "Unidentified flight 1 (3 aircraft): 2 shot down", Text(view));
        // ((0.26, battle viewer redesign) The whole flight by its name alone, not "2 of ... (2 aircraft)".)
        Assert.True(view.Tables[0].Lines.Single() == "Gone home: Unidentified flight 2 (2 aircraft).", Text(view));
        Assert.True(!Text(view).Contains("su_bomber") && !Text(view).Contains("Raid") && !Text(view).Contains("Second"), $"nothing named:\n{Text(view)}");
        var known = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Log = BattleLogs.Store(log, plan, catalog, null) };
        Assert.True(BattleLogs.Render(known).Tables[0].Rows.Count(r => r.Weapon == "asm") == 5, "identified: an aircraft a row, by type, as before");
    }

    // Every benchmark case on the game's own unit data, 20 seeds: the same seed on a plan built anew gives the same log, field by field
    // (I7: "same seed, same result and same report"), and every log accounts for its outcome (I8: each unit lost with its line and what
    // caused it, each point of damage, each wing aircraft lost, each round fired). Its bands are those fought, and its hours the outcome's.
    public static void EveryBenchmarkLogIsSeededAndAddsUp()
    {
        var catalogs = new Dictionary<int, SnapshotCatalog>();
        int salvos = 0, losses = 0;
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            if (!catalogs.TryGetValue(c.Year, out SnapshotCatalog catalog))
                catalogs[c.Year] = catalog = SnapshotCatalog.Load(c.Year);
            BattlePlan plan = c.Build(catalog), again = c.Build(catalog);
            for (int seed = 0; seed < Seeds; seed++)
            {
                // ((0.26, auto-resolve step 6) As the scoreboard fights it: a plan with places from its real separation.)
                AutoResolve.Outcome Fight(BattlePlan p) => BenchCase.Real(p)
                    ? AutoResolve.Resolve(p, catalog, seed, launch: c.Launch)
                    : AutoResolve.Resolve(p, catalog, seed, firstBand: c.FirstBand, bands: WeaponExchange.BandNm.Length - c.FirstBand, launch: c.Launch);
                AutoResolve.Outcome outcome = Fight(plan);
                Assert.True(outcome.Log != null, $"{c.Id}: a log");
                Assert.True(outcome.Log.Canonical() == Fight(again).Log.Canonical(), $"{c.Id} seed {seed}: the same log again");
                string breach = outcome.Log.Check(outcome);
                Assert.True(breach == null, $"{c.Id} seed {seed}: {breach}");
                // ((0.26, step 6) Its bands' keys their ranges, in the order fought: the first the standard band it starts in, or (real
                // positions) its separation, at most the opening band's.) ((0.26, step 8) An air-only raid's too (S1c: its raiders' real
                // distance, Geometry.Separation): an opening band beyond the standard first.)
                bool opened = outcome.Log.Bands[0] < ExchangeLog.KeyOf(WeaponExchange.BandNm[0]);
                Assert.True(outcome.Log.Bands.Count == (int)Math.Round(outcome.Hours / AutoResolve.RoundHours)
                            && (BenchCase.Real(plan) || opened ?ExchangeLog.NmOf(outcome.Log.Bands[0]) <= WeaponExchange.OpeningNm : outcome.Log.Bands[0] == ExchangeLog.KeyOf(WeaponExchange.BandNm[c.FirstBand]))
                            && outcome.Log.Bands.SequenceEqual(outcome.Log.Bands.OrderBy(b => b))
                            && Math.Abs(outcome.Log.Hours - outcome.Hours) < 1e-9, $"{c.Id}: its bands, {string.Join(",", outcome.Log.Bands)}, as fought ({outcome.Hours} h)");
                salvos += outcome.Log.Salvos.Count;
                losses += outcome.Log.Events.Count(e => e.Kind == LogEventKind.Lost);
            }
        }
        Assert.True(salvos > 0 && losses > 0, $"(something fired and lost: {salvos} salvos, {losses} losses)");
    }

    // The check is no rubber stamp: a loss, a point of damage or a round left out of the log, or put in it, is found.
    public static void TheCheckFindsWhatDoesntAddUp()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        // ((0.26, auto-resolve step 7b) A Kresta II and a Luda, not a Slava: against the Slava's SS-N-12s, as their game figures fight now,
        // a ship was sunk or left at 95 % and more in every run, no run with one damaged less.)
        BattlePlan plan = new PlanBuilder(catalog).Ships("blue", "usn_dd_spruance").Ships("blue", "usn_ffg_oliver_hazard_perry", 2).Ships("red", "wp_bpk_kresta2").Ships("red", "plan_dd_luda1").Plan;
        var runs = Enumerable.Range(0, 60).Select(seed => AutoResolve.Resolve(plan, catalog, seed, launch: false, fightToEnd: true)).ToList();
        // ((0.26, auto-resolve step 7) Fighting to the end (outmatched by the Slava, ours would break off at once), and a ship damaged below
        // MaxCarried: one at 99 % takes a point more without its share moving.)
        AutoResolve.Outcome sunk = runs.FirstOrDefault(o => o.Destroyed.Count > 0), damaged = runs.FirstOrDefault(o => o.Damage.Any(d => d.Value < WeaponExchange.MaxCarried - 0.05));
        Assert.True(sunk != null && damaged != null, "(a run with a ship sunk, one with a ship damaged)");

        LogEvent loss = sunk.Log.Events.First(e => e.Kind == LogEventKind.Lost);
        sunk.Log.Events.Remove(loss);
        Assert.True(sunk.Log.Check(sunk) is string noLine && noLine.Contains("no line"), "a loss without its line");
        sunk.Log.Events.Add(loss);
        Assert.True(sunk.Log.Check(sunk) == null, "(put back, it adds up)");

        LogRound hit = damaged.Log.Salvos.SelectMany(s => s.Results).First(r => r.Fate == RoundFate.Hit && r.Power > 0
                                                                                    && damaged.Log.Units[r.Target].Tag is string t && damaged.Damage.TryGetValue(t, out double share) && share < WeaponExchange.MaxCarried - 0.05
                                                                                    && !damaged.Destroyed.Contains(t));
        hit.Power += 1;
        Assert.True(damaged.Log.Check(damaged) is string off && off.Contains("add up"), "a point of damage more than the outcome's");
        hit.Power -= 1;

        LogSalvo salvo = damaged.Log.Salvos.First(s => s.Shooter >= 0 && s.Rounds > 0 && !damaged.Log.Units[s.Shooter].Virtual);
        salvo.Rounds += 1;
        Assert.True(damaged.Log.Check(damaged) != null, "a round more than fired");
        salvo.Rounds -= 1;
        Assert.True(damaged.Log.Check(damaged) == null, "(as it was, it adds up)");
    }

    // A small log told: the table's six columns (shooter, weapon, fired, stopped by what, hits, effect), the summary's losses and damage,
    // the defence's own line, an aircraft gone home; every number from the log.
    public static void TheTableTellsEachSalvo()
    {
        var catalog = new FixedCatalog();
        var knox = new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "us_ff", Kind = BattleUnitKind.Ship, Hull = new Hull { Name = "Knox" }, GroupName = "DESRON" };
        var slava = new BattleUnit { Tag = "slava", SideId = "red", UnitIni = "su_cg", Kind = BattleUnitKind.Ship, GroupName = "SAG" };
        var bear = new BattleUnit { Tag = "bear", SideId = "red", UnitIni = "su_bear", Kind = BattleUnitKind.Aircraft, GroupName = "Bear 1" };
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.AddRange(new[] { knox, slava, bear });
        var log = new ExchangeLog();
        int k = log.Add(knox, "blue", BattleUnitKind.Ship, "us_ff", null, 60, 0).Id, s = log.Add(slava, "red", BattleUnitKind.Ship, "su_cg", null, 120, 0).Id;
        int b = log.Add(bear, "red", BattleUnitKind.Aircraft, "su_bear", null, 1, 0).Id;
        log.Bands.Add(1);
        LogSalvo missiles = log.Salvo(1, LogPhase.Missile, s, "ssn12", 8);
        for (int i = 0; i < 5; i++)
            missiles.Stop(RoundFate.ShotDown, k, "sm1");
        missiles.Stop(RoundFate.Ciws, k, ExchangeLog.CiwsKey);
        missiles.Stop(RoundFate.Decoyed, k, ExchangeLog.EcmKey);
        missiles.Hit(k, 24);
        LogSalvo sams = log.Salvo(1, LogPhase.MissileDefence, k, "sm1", 7);
        for (int i = 0; i < 5; i++)
            sams.Hit(-1);
        sams.Miss(2);
        log.Event(1, LogEventKind.Damaged, k, 0.4);
        log.Event(1, LogEventKind.Left, b);
        log.Hours = 0.5;
        var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Log = BattleLogs.Store(log, plan, catalog, null) };
        BattleLogs.View view = BattleLogs.Render(report);
        Assert.True(view.Missing == null && view.Tables.Count == 1 && view.Tables[0].Title == "40 nm, medium range", Text(view));
        BattleLogs.Row attack = view.Tables[0].Rows[0], defence = view.Tables[0].Rows[1];
        // ((10d D) The Knox's ECM by name: "1 jammed (Knox)", not "1 decoyed".)
        Assert.True(attack.Shooter == "su_cg" && attack.Weapon == "ssn12" && attack.Fired == "8" && attack.Stopped == "5 sm1 (Knox), 1 CIWS (Knox), 1 jammed (Knox)"
                    && attack.Hits == "1" && attack.Effect == "Knox damaged 40 %" && !attack.Ours,
                    $"the salvo: {attack.Shooter} | {attack.Weapon} | {attack.Fired} | {attack.Stopped} | {attack.Hits} | {attack.Effect}");
        Assert.True(defence.Shooter == "Knox" && defence.Fired == "7" && defence.Hits == "5" && defence.Effect == "5 incoming missiles stopped" && defence.Ours,
                    $"the defence: {defence.Shooter} | {defence.Fired} | {defence.Hits} | {defence.Effect}");
        Assert.True(view.Tables[0].Lines.SequenceEqual(new[] { "Gone home: su_bear (Bear 1)" + "." }), string.Join(" / ", view.Tables[0].Lines));
        Assert.True(view.Summary.SequenceEqual(new[] { "Auto-resolved: fought at 40 nm (0.5 h).", "Lost: ours none; the enemy none.", "Damaged: ours Knox 40 %." }),
                    string.Join(" / ", view.Summary));
        Assert.True(BattleLogs.FeedLine(report.Log, "blue") == "Salvos: the enemy fired 8 at us, 7 stopped, 1 hit. The battle report has every salvo (Victory panel, Battles).",
                    BattleLogs.FeedLine(report.Log, "blue"));
    }

    // ((0.26, auto-resolve 10c: torpedoes by guidance, decoys, reliability) A torpedo decoyed names the ship's decoy:
    // a Victor's SET-65s at a Perry, two taken by her towed Nixie, one by her noisemakers, one missed.)
    public static void ADecoyedTorpedoNamesTheDecoy()
    {
        var catalog = new FixedCatalog();
        var perry = new BattleUnit { Tag = "perry", SideId = "blue", UnitIni = "us_ff", Kind = BattleUnitKind.Ship, Hull = new Hull { Name = "Perry" }, GroupName = "DESRON" };
        var victor = new BattleUnit { Tag = "victor", SideId = "red", UnitIni = "su_ssn", Kind = BattleUnitKind.Submarine, GroupName = "Sub" };
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.AddRange(new[] { perry, victor });
        var log = new ExchangeLog();
        int p = log.Add(perry, "blue", BattleUnitKind.Ship, "us_ff", null, 60, 0).Id, v = log.Add(victor, "red", BattleUnitKind.Submarine, "su_ssn", null, 40, 0).Id;
        log.Bands.Add(1);
        LogSalvo torpedoes = log.Salvo(1, LogPhase.Torpedo, v, "set65", 4);
        torpedoes.Stop(RoundFate.Decoyed, p, ExchangeLog.TowedDecoyKey);
        torpedoes.Stop(RoundFate.Decoyed, p, ExchangeLog.TowedDecoyKey);
        torpedoes.Stop(RoundFate.Decoyed, p, ExchangeLog.NoisemakerKey);
        torpedoes.Miss();
        log.Hours = 0.5;
        var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Log = BattleLogs.Store(log, plan, catalog, null) };
        BattleLogs.Row row = BattleLogs.Render(report).Tables[0].Rows[0];
        Assert.True(row.Stopped == "2 decoyed by Nixie (towed decoy) (Perry), 1 decoyed by noisemakers (Perry), 1 missed", $"the torpedoes: {row.Stopped}");
    }

    // (Only what was seen) Under the fog of war, an enemy unit the player's side never saw nor identified is named in the salvo
    // tables by its kind alone, as the report's columns name it (Scoring.SightOf): "Unidentified ship", "Unidentified submarine", never
    // its class nor its group; the group identified is named; ours always. The real exchange, through Battles.Apply, a few seeds.
    public static void TheReportNamesOnlyWhatWasSeen()
    {
        bool unidentified = false;
        for (int seed = 0; seed < 6; seed++)
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            TaskForce Named(string name) => sim.State.TaskForces.First(t => t.Name == name);
            TaskForce desron = Named("DESRON 15"), frunze = Named("Frunze Group"), eastSea = Named("East Sea Fleet Destroyer Flotilla");
            TaskForce kamchatka = Named("Kamchatka Submarine Flotilla"), minsk = Named("Minsk Group");
            var plan = new BattlePlan { Engagement = new Engagement { Id = 9400 + seed, Point = new GeoPoint(30, 150), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
            foreach (TaskForce t in new[] { desron, frunze, eastSea, kamchatka, minsk })
                foreach (Hull hull in t.Ships)
                    plan.Units.Add(new BattleUnit
                    {
                        Tag = $"t{hull.Id}", SideId = t.SideId, UnitIni = hull.UnitIni, Kind = sim.Catalog.IsSubmarine(hull.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                        TaskForce = t, Hull = hull, GroupName = t.Name, GroupId = t.Id,
                    });
            SideIntel intel = sim.State.IntelOf("blue");
            intel.Contacts.Clear();
            intel.Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Count = frunze.Ships.Count, LastSeen = sim.State.Now, Position = frunze.Position };
            intel.Contacts[eastSea.Id] = new Contact { MoverId = eastSea.Id, Kind = ContactKind.Surface, Count = eastSea.Ships.Count, Identified = true, LastSeen = sim.State.Now,
                                                       Position = eastSea.Position };
            // ((0.26, auto-resolve step 7) Fighting to the end: DESRON 15 would break off before it met the enemy's ships up close.)
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, sim.Catalog, seed, fightToEnd: true);
            sim.State.PendingEngagement = plan.Engagement;
            sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage, airWingLost: outcome.AirWingLost,
                              wingUsed: outcome.WingUsed, log: outcome.Log);
            BattleReport report = sim.State.Reports.Last();
            Assert.True(report.Log != null && report.Fog, "(the report has its log, under the fog)");
            string text = Text(BattleLogs.Render(report));
            // (Their classes, as the test catalogue names them: the unit's ini. Not one the identified group has too.)
            var hidden = new HashSet<string>(frunze.Ships.Concat(kamchatka.Ships).Concat(minsk.Ships).Select(h => sim.Catalog.DisplayName(h.UnitIni)));
            hidden.ExceptWith(eastSea.Ships.Concat(desron.Ships).Select(h => sim.Catalog.DisplayName(h.UnitIni)));
            // ((0.26, auto-resolve step 5) Nor one the battle itself identified: seen within 12 nm, a Detected event of share 2, which raises
            // what the report knows of it; a submarine found stays unidentified.)
            hidden.ExceptWith(outcome.Log.Events.Where(e => e.Kind == LogEventKind.Detected && e.Share >= 2 && outcome.Log.Units[e.Unit].SideId == "red")
                .Select(e => sim.Catalog.DisplayName(outcome.Log.Units[e.Unit].UnitIni)));
            foreach (string name in hidden.Concat(new[] { frunze.Name, kamchatka.Name, minsk.Name }))
                Assert.True(!text.Contains(name), $"seed {seed}: {name}, never identified, named in the report:\n{text}");
            Assert.True(desron.Ships.Where(h => outcome.Fired.ContainsKey($"t{h.Id}")).All(h => text.Contains(h.Name)), $"seed {seed}: ours by name:\n{text}");
            unidentified |= text.Contains(BattleLogs.UnidentifiedShip) || text.Contains(BattleLogs.UnidentifiedSubmarine);
            // (One line per battle) The salvo summary ends the battle's own line, no line of its own.
            Assert.True(sim.State.Messages.Count(m => m.Text.Contains("Salvos:")) <= 1
                        && sim.State.Messages.Where(m => m.Text.Contains("Salvos:")).All(m => m.Text.StartsWith("Battle ")), $"seed {seed}: one line a battle");
        }
        Assert.True(unidentified, "(an unidentified enemy in some report)");
    }

    // ("Unidentified ship 1", "Unidentified ship 2", stable through the bands of one report) Two unidentified ships
    // numbered, the same number in both bands; (numbered even when alone) a lone unidentified submarine numbered too; an
    // unidentified ship the report never names (it fired nothing, was never hit) counts for nothing.
    // ((0.26, battle viewer: the same numbers everywhere, by first detection, stable for the whole battle in the viewer,
    // the action report and the history) Changed: numbered in the order each first came into the log (b fired first: ship 1; before, a was
    // ship 1 by its place in the list), kept with the stored log (BattleLog.Numbers); a ship identified later keeps the others' numbers, and
    // one found after it takes the next (3), not the freed 2; the same log stored half way numbers alike; an older save's report (no
    // Numbers) numbers as before.)
    public static void SeveralUnidentifiedEnemiesAreNumbered()
    {
        var catalog = new FixedCatalog();
        BattleUnit Red(string tag, BattleUnitKind kind) => new BattleUnit { Tag = tag, SideId = "red", UnitIni = "su_" + tag, Kind = kind, GroupName = "SAG" };
        BattleUnit quiet = Red("quiet", BattleUnitKind.Ship), a = Red("a", BattleUnitKind.Ship), b = Red("b", BattleUnitKind.Ship), sub = Red("sub", BattleUnitKind.Submarine);
        var knox = new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "us_ff", Kind = BattleUnitKind.Ship, Hull = new Hull { Name = "Knox" } };
        var plan = new BattlePlan { Engagement = new Engagement { Id = 3, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.AddRange(new[] { quiet, a, b, sub, knox });
        var log = new ExchangeLog();
        int q = log.Add(quiet, "red", BattleUnitKind.Ship, "su_quiet", null, 60, 0).Id, ia = log.Add(a, "red", BattleUnitKind.Ship, "su_a", null, 60, 0).Id;
        int ib = log.Add(b, "red", BattleUnitKind.Ship, "su_b", null, 60, 0).Id, s = log.Add(sub, "red", BattleUnitKind.Submarine, "su_sub", null, 40, 0).Id;
        int k = log.Add(knox, "blue", BattleUnitKind.Ship, "us_ff", null, 60, 0).Id;
        log.Bands.AddRange(new[] { 1, 2 });
        log.Salvo(1, LogPhase.Missile, ib, "ssm", 1).Miss();
        log.Salvo(1, LogPhase.Missile, ia, "ssm", 1).Miss();
        log.Salvo(2, LogPhase.Missile, ia, "ssm", 1).Miss();
        log.Salvo(2, LogPhase.Torpedo, s, "torp", 1).Miss();
        log.Salvo(2, LogPhase.Gun, k, "shell", 1).Hit(ib, 5);
        log.Event(2, LogEventKind.Damaged, ib, 5 / 60.0);
        var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Fog = true, Log = BattleLogs.Store(log, plan, catalog, u => Scoring.Sight.Seen) };
        BattleLogs.View view = BattleLogs.Render(report);
        List<string> band1 = view.Tables[0].Rows.Select(r => r.Shooter).ToList(), band2 = view.Tables[1].Rows.Select(r => r.Shooter).ToList();
        Assert.True(band1.SequenceEqual(new[] { "Unidentified ship 1", "Unidentified ship 2" }), $"band 1: {string.Join(" / ", band1)}");
        Assert.True(band2.Contains("Unidentified ship 2") && band2.Contains("Unidentified submarine 1") && !band2.Contains("Unidentified submarine"),
                    $"band 2: {string.Join(" / ", band2)}");
        Assert.True(view.Tables[1].Rows.Single(r => r.Shooter == "Knox").Effect == "Unidentified ship 1 damaged", Text(view));
        Assert.True(!Text(view).Contains("Unidentified ship 3") && q >= 0, $"(the quiet one not counted) {Text(view)}");
        // (An older save's report: no Numbers, the log's order as before.)
        report.Log.Numbers = null;
        List<string> old = BattleLogs.Render(report).Tables[0].Rows.Select(r => r.Shooter).ToList();
        Assert.True(old.SequenceEqual(new[] { "Unidentified ship 2", "Unidentified ship 1" }), $"an older save's band 1: {string.Join(" / ", old)}");
        // (Half way, then on: a identified in band 3, the quiet one found after it. b keeps 1, the quiet one takes 3, a its name.)
        var halfWay = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Fog = true, Log = BattleLogs.Store(log, plan, catalog, u => Scoring.Sight.Seen) };
        log.Bands.Add(3);
        log.Event(3, LogEventKind.Detected, ia, 2);
        log.Event(3, LogEventKind.Detected, q, 1);
        log.Salvo(3, LogPhase.Missile, q, "ssm", 1).Miss();
        var later = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Fog = true, Log = BattleLogs.Store(log, plan, catalog, u => Scoring.Sight.Seen) };
        List<(string Name, bool Known)> before = BattleLogs.Names(halfWay), after = BattleLogs.Names(later);
        Assert.True(before[ib].Name == "Unidentified ship 1" && after[ib].Name == "Unidentified ship 1" && before[ia].Name == "Unidentified ship 2"
                    && after[ia].Known && after[q].Name == "Unidentified ship 3" && after[s].Name == "Unidentified submarine 1",
                    $"half way {before[ib].Name}, {before[ia].Name}; after {after[ib].Name}, {after[ia].Name}, {after[q].Name}, {after[s].Name}");
        Assert.True(BattleLogs.Render(later).Tables[2].Rows.Any(r => r.Shooter == "Unidentified ship 3"), "the report says so too");
    }

    // (Step 5, designed in) A detection in the battle itself (LogEventKind.Detected, the share 2: identified) names a unit the campaign's
    // contacts didn't: the higher of the two. Seen only (1), it stays unidentified.
    public static void DetectionsInTheBattleRefineTheFog()
    {
        var catalog = new FixedCatalog();
        var sub = new BattleUnit { Tag = "sub", SideId = "red", UnitIni = "su_ssn", Kind = BattleUnitKind.Submarine, GroupName = "Wolfpack" };
        var ship = new BattleUnit { Tag = "ship", SideId = "red", UnitIni = "su_dd", Kind = BattleUnitKind.Ship, GroupName = "SAG" };
        var knox = new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "us_ff", Kind = BattleUnitKind.Ship, Hull = new Hull { Name = "Knox" } };
        var plan = new BattlePlan { Engagement = new Engagement { Id = 2, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.AddRange(new[] { sub, ship, knox });
        string Told(int detected)
        {
            var log = new ExchangeLog();
            int s = log.Add(sub, "red", BattleUnitKind.Submarine, "su_ssn", null, 40, 0).Id, d = log.Add(ship, "red", BattleUnitKind.Ship, "su_dd", null, 60, 0).Id;
            int k = log.Add(knox, "blue", BattleUnitKind.Ship, "us_ff", null, 60, 0).Id;
            log.Bands.Add(2);
            log.Salvo(2, LogPhase.Torpedo, s, "torp", 1).Miss();
            log.Salvo(2, LogPhase.Missile, d, "ssm", 1).Hit(k, 10);
            log.Event(2, LogEventKind.Damaged, k, 10 / 60.0);
            if (detected > 0)
                log.Event(2, LogEventKind.Detected, s, detected);
            var report = new BattleReport { PlayerSideId = "blue", AutoResolved = true, Fog = true, Log = BattleLogs.Store(log, plan, catalog, u => Scoring.Sight.Unseen) };
            return Text(BattleLogs.Render(report));
        }
        string unseen = Told(0), seen = Told(1), identified = Told(2);
        Assert.True(unseen.Contains("Unidentified submarine 1 | torp") && unseen.Contains("Unidentified ship 1 | ssm") && !unseen.Contains("su_ssn") && !unseen.Contains("su_dd"), unseen);
        Assert.True(seen.Contains("Unidentified submarine 1 | torp"), seen);
        Assert.True(identified.Contains("su_ssn (Wolfpack) | torp") || identified.Contains("su_ssn | torp"), identified);
        Assert.True(!identified.Contains("su_dd"), $"(the ship still unidentified) {identified}");
    }

    // (A battle left early lists what happened while the player played (losses from the debrief) and then the salvo table for
    // the auto-resolved remainder, clearly labelled) Left after 12 minutes with a ship of each side lost in the part played, a salvo of
    // the enemy's in flight and the enemy 80 nm off: the report's log tells the part played and its losses first, then the weapons in
    // flight and the bands fought on, under their headings; its losses and damage add up with the debrief's.
    public static void ABattleLeftEarlyTellsThePartPlayedThenTheRest()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 9970, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.State.PendingEngagement = engagement;
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue" && u.Hull != null).ToList(), theirs = plan.Units.Where(u => u.SideId == "red" && u.Hull != null).ToList();
        Assert.True(ours.Count >= 2 && theirs.Count >= 2, "(ships on both sides)");
        var destroyed = new HashSet<string> { ours[0].Tag, theirs[0].Tag };
        GeoPoint at = ours[1].Position;
        // ((1.0.1 package 5, item 18: "2. Only what's close fights on") 30 nm, not 80: beyond 40 nm nothing fights on.)
        var alive = plan.Units.Where(u => !destroyed.Contains(u.Tag)).ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(at, 90, 30));
        var readback = new BattleExit.Readback { Hours = 0.2, Alive = alive, Destroyed = destroyed, InFlight = new List<(string, string)> { ("ssm", ours[1].Tag), ("ssm", ours[1].Tag) } };
        BattleExit.Result result = BattleExit.Leave(sim, plan, readback);
        Assert.True(result.Log != null && result.Played != null && result.Played.Lost.SetEquals(destroyed) && Math.Abs(result.Played.Hours - 0.2) < 1e-9,
                    "the part played, as read, with the log of what was settled");
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Log?.Partial == true && report.Log.PlayedLost.Count == 2, "kept with the report, the part played's losses in it");
        BattleLogs.View view = BattleLogs.Render(report);
        Assert.True(view.Tables[0].Part == "WHILE WE FOUGHT" && view.Tables[0].Rows.Count == 0
                    && view.Tables[0].Lines[0] == $"We lost: {ours[0].Hull.Name}." && view.Tables[0].Lines[1].StartsWith("The enemy lost: "), Text(view));
        Assert.True(view.Tables[1].Part == "AFTER WE LEFT: AUTO-RESOLVED" && view.Tables[1].Title == "Weapons in flight as we left"
                    && view.Tables[1].Rows.Single(r => !r.Ours).Shooter == "The enemy's, in flight" && view.Tables[1].Rows.Single(r => !r.Ours).Fired == "2", Text(view));
        // ((10d G) A band fought on from the ladder while the forces stood 78 nm apart: by that distance, "78 nm to the nearest enemy held,
        // long range".)
        Assert.True(view.Tables.Skip(2).Any() && view.Tables.Skip(2).All(t => t.Part == null && (t.Title.Contains(" nm, ") || t.Title.Contains(" nm to the nearest enemy held, ") || t.Title.Contains(" nm from "))),
                    $"then the bands fought on:\n{Text(view)}");
        Assert.True(view.Summary[0].StartsWith("Played for 0.2 h, then left: the fighting still going on was auto-resolved, fought "), view.Summary[0]);
        // (What the log has lost, and the part played, are the result's losses.)
        var logLost = new HashSet<string>(result.Log.Events.Where(e => e.Kind == LogEventKind.Lost && !result.Log.Units[e.Unit].Virtual).Select(e => result.Log.Units[e.Unit].Tag));
        Assert.True(logLost.Concat(destroyed).Distinct().Count() == result.Destroyed.Count && result.Destroyed.SetEquals(logLost.Concat(destroyed)),
                    $"the losses add up: {result.Destroyed.Count} destroyed, {destroyed.Count} played, {logLost.Count} settled");
    }

    // Kept through a save: the report's log saved and loaded tells the same; an older save's report, with no log, says "No report for
    // this battle" (an auto-resolved one; a battle played to its end and an air strike, nothing). The kept log is lines of text: small.
    public static void TheLogIsKeptThroughASave()
    {
        CampaignSim sim = TestWorld.NewSim();
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan plan = new PlanBuilder(catalog).Ships("blue", "usn_dd_spruance").Ships("blue", "usn_ffg_oliver_hazard_perry", 2).Ships("red", "wp_rkr_slava").Plan;
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, 3, launch: false);
        var report = new BattleReport { EngagementId = 77, PlayerSideId = sim.State.PlayerSideId, AutoResolved = true, Where = "here",
                                        Log = BattleLogs.Store(outcome.Log, plan, catalog, null) };
        report.Sides[sim.State.PlayerSideId] = new SideResult { SideId = sim.State.PlayerSideId };
        sim.State.Reports.Add(report);
        var old = new BattleReport { EngagementId = 78, PlayerSideId = sim.State.PlayerSideId, AutoResolved = true, Where = "there" };
        sim.State.Reports.Add(old);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", CampaignTime = sim.State.Now,
                                               PlayerSideId = sim.State.PlayerSideId };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        BattleReport back = loaded.Reports.Single(r => r.EngagementId == 77);
        Assert.True(Text(BattleLogs.Render(back)) == Text(BattleLogs.Render(report)) && Text(BattleLogs.Render(report)).Length > 0, "told the same after loading");
        Assert.True(BattleLogs.Render(loaded.Reports.Single(r => r.EngagementId == 78)).Missing == BattleLogs.NoReport, "an older report: no report for this battle");
        Assert.True(BattleLogs.Render(new BattleReport { PlayerSideId = "blue" }).Missing == null, "a battle played to its end: nothing to say");
        int size = string.Join("", report.Log.Units.Concat(report.Log.Weapons).Concat(report.Log.Rows).Concat(report.Log.Events)).Length;
        Assert.True(size < 4000, $"small: {size} characters for {outcome.Log.Salvos.Count} salvos");
        // A big one: S1, a Backfire regiment against the Kitty Hawk group, its wing aloft. Its log as saved (JSON, as
        // CampaignSave writes it), every seed of 20 under BigLog characters: 100 reports kept at most that, the save's growth bounded.
        BenchCase s1 = Benchmarks.All().SelectMany(b => b.Cases).First(c => c.Id == "S1");
        BattlePlan big = s1.Build(catalog);
        int largest = Enumerable.Range(0, Seeds).Max(seed =>
            Newtonsoft.Json.JsonConvert.SerializeObject(BattleLogs.Store(AutoResolve.Resolve(big, catalog, seed, firstBand: s1.FirstBand, launch: s1.Launch).Log, big, catalog, null)).Length);
        Assert.True(largest < BigLog, $"S1's log as saved: {largest} characters at most");
    }

    // The most an S1 battle's saved log may take. Measured: 1,582 characters at most over 20 seeds; the largest of every 1985
    // benchmark case (5 seeds each) 2,403: 100 kept reports add some 160-240 KB to a save.
    private const int BigLog = 3000;

    // The "While you were away" report's line (package E): a battle in a line, its losses as the report lists them; the full report is the
    // battle record's (CampaignState.Reports by EngagementId).
    public static void ABattleInOneLine()
    {
        var report = new BattleReport { PlayerSideId = "blue", Where = "40 nm from Sasebo", AutoResolved = true };
        report.Sides["blue"] = new SideResult { SideId = "blue", Lost = { "Knox" } };
        report.Sides["red"] = new SideResult { SideId = "red", Lost = { "Unidentified ship", "Unidentified aircraft" }, Victory = true };
        Assert.True(BattleLogs.OneLine(report) == "Defeat 40 nm from Sasebo (auto-resolved): we lost 1, the enemy 2.", BattleLogs.OneLine(report));
    }
}
