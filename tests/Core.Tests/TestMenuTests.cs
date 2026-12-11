using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve test menu) The in-game
// test menu's core (Core/Sim/Benchmarks/TestMenu): its 1,000 runs give the scoreboard's figures and statuses on the same seeds, over frames as
// at once; a change of side stays judged, any other change shows the ranges for reference; the options change the plan as meant (start,
// weather, EMCON held silent, radiating, the side; an AI dev or big battle's enemy groups moved by the same amount); and nothing of a test,
// staged, run or watched, reaches the campaign it was made from.
internal static class TestMenuTests
{
    private static CampaignDefinition _pacific;
    private static NavGrid _nav;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Pacific.bounds, TestPaths.Heightmap), Pacific.bounds);
    private static readonly Dictionary<int, SnapshotCatalog> Years = new Dictionary<int, SnapshotCatalog>();

    // The benchmarks' catalogue: the game's own data for the year (the snapshot the scoreboard reads; in game, new UnitCatalog(year)).
    private static IUnitCatalog Year(int year)
    {
        lock (Years)
        {
            if (!Years.TryGetValue(year, out SnapshotCatalog catalog))
                Years[year] = catalog = SnapshotCatalog.Load(year);
            return catalog;
        }
    }

    private static CampaignSim NewSim()
    {
        var catalog = new FixedCatalog();
        return new CampaignSim(StateFactory.Create(Pacific, catalog), Nav, catalog);
    }

    private static string Saved(CampaignState state) =>
        CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id, Name = "check", SavedAt = new DateTime(2000, 1, 1) });

    private static TestEntry Entry(string id) => TestMenu.Entries().Single(e => e.Id == id);

    private static PreparedTest Bench(string id, TestOptions options = null) => TestMenu.Prepare(Entry(id), options, null, Year);

    // The menu's 1,000 runs (seeds 0-999, tallied one by one) give every metric the scoreboard gives (BenchmarkRunner.Score): the same
    // label, value (exactly), runs counted and status, N4's "after the swap" line too; on cases of each kind (an air fight from its band, ships
    // at places, a mean in points with its swap, D3a's metric that fights each seed again, a beach landing, a raid from real positions).
    public static void TheMenuScoresAsTheScoreboard()
    {
        foreach (string id in new[] { "A2", "N3", "N4", "D3a", "L5", "S1c" })
        {
            TestEntry entry = Entry(id);
            BenchmarkRunner.CaseResult board = BenchmarkRunner.Score(entry.Bench, entry.Case, Year(entry.Case.Year));
            PreparedTest test = Bench(id);
            Assert.True(test.Refused == null && test.Judged && test.Changes.Count == 0, $"{id}: the approved set-up ({string.Join("; ", test.Changes)})");
            TestRunWork work = new TestRunWork(test).RunAll();
            Assert.True(work.Failed == null && work.Done == work.Total && work.Total == (id == "N4" ? 2000 : 1000), $"{id}: {work.Done} of {work.Total} runs ({work.Failed?.Message})");
            List<MetricResult> menu = work.Results;
            Assert.True(menu.Count == board.Metrics.Count, $"{id}: {menu.Count} metrics, the scoreboard {board.Metrics.Count}");
            for (int i = 0; i < menu.Count; i++)
            {
                MetricResult m = menu[i], b = board.Metrics[i];
                Assert.True(m.Label == b.Label && m.Status == b.Status && m.Counted == b.Counted && Nullable.Equals(m.Value, b.Value),
                            $"{id} {b.Label}: the menu {m.Status} {m.Value:R} ({m.Counted}), the scoreboard {b.Status} {b.Value:R} ({b.Counted})");
            }
            Assert.True(work.Stats.Judged && work.Stats.Banner == null && work.Stats.Metrics.Select(l => l.Status).SequenceEqual(board.Metrics.Select(b => b.Status)),
                        $"{id}: the screen shows the scoreboard's statuses");
            Assert.True(work.Stats.Sides.Count == 2 && work.Stats.Sides.All(s => s.Lines.Any(l => l.StartsWith("Value lost a run"))), $"{id}: each side's losses");
        }
    }

    // Over frames (a slice of a few runs each step, the in-game 8 ms) the same figures as at once.
    public static void OverFramesTheSame()
    {
        TestRunWork once = new TestRunWork(Bench("N3"), 120).RunAll();
        var framed = new TestRunWork(Bench("N3"), 120);
        int steps = 0;
        while (!framed.Step(0.01))
            steps++;
        Assert.True(steps > 10 && framed.Progress == "" && framed.Done == 120, $"stepped over {steps} slices");
        Assert.True(framed.Results.Select(r => (r.Label, r.Status, r.Value)).SequenceEqual(once.Results.Select(r => (r.Label, r.Status, r.Value))), "the same figures");
        var cancelled = new TestRunWork(Bench("N3"), 120);
        cancelled.Step(0.01);
        cancelled.Cancel();
        Assert.True(cancelled.Finished && cancelled.Cancelled && cancelled.Stats == null && cancelled.Step(), "cancelled: nothing more, no statistics");
    }

    // Changing only the side you command stays judged; weather, start or EMCON changed: the values against the approved ranges,
    // coloured, under "Set-up changed: ranges for reference".
    public static void OnlyTheApprovedSetUpIsJudged()
    {
        PreparedTest red = Bench("N4", new TestOptions { PlayerSide = "red" });
        Assert.True(red.Judged && red.Plan.Engagement.PlayerSideId == "red" && red.Plan.Engagement.EnemySideId == "blue" && red.Swapped?.Engagement.PlayerSideId == "blue",
                    "the side alone: judged, the swap's line the other way round");
        TestStats judged = new TestRunWork(red, 100).RunAll().Stats;
        Assert.True(judged.Judged && judged.Banner == null && judged.Metrics.All(l => l.Status == "PASS" || l.Status == "FAIL" || l.Status == "PENDING" || l.Status.StartsWith("N/A")),
                    $"judged: {string.Join(", ", judged.Metrics.Select(l => l.Status))}");
        foreach (TestOptions changed in new[] { new TestOptions { Weather = TestWeather.Rough }, new TestOptions { StartNm = 25 }, new TestOptions { Emcon = TestEmcon.Silent } })
        {
            PreparedTest test = Bench("N3", changed);
            TestStats stats = new TestRunWork(test, 100).RunAll().Stats;
            Assert.True(!test.Judged && test.Swapped == null && stats.Banner != null && stats.Banner.StartsWith("Set-up changed") && stats.Banner.EndsWith("ranges for reference")
                        && stats.Metrics.All(l => l.Status == "in range" || l.Status.StartsWith("out of range") || l.Status.StartsWith("N/A"))
                        && stats.Metrics.All(l => l.Range.Length > 0), $"{string.Join("; ", test.Changes)}: {stats.Banner} / {string.Join(", ", stats.Metrics.Select(l => l.Status))}");
        }
    }

    // The options as meant: a benchmark's start (its sides that far apart; an air fight from that band), the weather, EMCON silent and held
    // (no radar of ours on in the whole battle, though N3's Ludas hold the Knox within 70 nm) or radiating (D2's group in EMCON radiating).
    public static void TheOptionsChangeThePlan()
    {
        PreparedTest near = Bench("N3", new TestOptions { StartNm = 40 });
        double apart = GeoPoint.DistanceNm(near.Plan.Units.First(u => u.SideId == "blue").Position, near.Plan.Units.First(u => u.SideId == "red").Position);
        Assert.True(Math.Abs(apart - 40) < 0.1 && near.FirstBand == 0 && near.Changes.Single().StartsWith("start 40 nm (approved 70)"), $"N3 at 40 nm: {apart:0.0} nm apart");
        PreparedTest air = Bench("A2", new TestOptions { StartNm = 25 });
        Assert.True(air.FirstBand == BenchCase.FirstBandAt(25) && air.Bands == WeaponExchange.BandNm.Length - air.FirstBand && Bench("A2").FirstBand == BenchCase.FirstBandAt(40),
                    $"an air fight from its band: {air.FirstBand}");
        Assert.True(Bench("N3", new TestOptions { StartNm = 70 }).Judged, "the approved start chosen: judged");
        // (S1c, placed by its own build (the raid 300 nm off): the raid moved in, not judged; at 300, judged.)
        PreparedTest raid = Bench("S1c", new TestOptions { StartNm = 200 });
        Assert.True(!raid.Judged && Math.Abs(TestMenu.NearestEnemyNm(raid.Plan).Value - 200) < 0.5 && raid.Changes.Single() == "start 200 nm (approved 300)"
                    && Math.Abs(TestMenu.NearestEnemyNm(Bench("S1c").Plan).Value - 300) < 0.5, $"S1c at 200 nm: {string.Join("; ", raid.Changes)}");
        Assert.True(Bench("S1c", new TestOptions { StartNm = 300 }).Judged, "S1c at its own 300 nm: judged");
        PreparedTest typhoon = Bench("N3", new TestOptions { Weather = TestWeather.Typhoon });
        Assert.True(typhoon.Plan.Weather.SeaState == 8 && typhoon.Plan.Weather.Typhoon && Bench("N3").Plan.Weather == null, "the weather");
        // (The scenario's own weather picked by name is no change: Rough on D3a, Typhoon on D3b judged; Calm on D3a not.)
        Assert.True(Bench("D3a", new TestOptions { Weather = TestWeather.Rough }).Judged && Bench("D3b", new TestOptions { Weather = TestWeather.Typhoon }).Judged
                    && !Bench("D3a", new TestOptions { Weather = TestWeather.Calm }).Judged, "the scenario's own weather by name: judged");

        PreparedTest silent = Bench("N3", new TestOptions { Emcon = TestEmcon.Silent });
        Assert.True(silent.HoldSilent && silent.Plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship).All(u => u.Silent == true), "your ships silent");
        // (Held: no radar of ours on in the whole battle. Silent without the hold, the step 5 rule switches the Knox on once the Ludas hold her.)
        PreparedTest unheld = Bench("N3", new TestOptions { Emcon = TestEmcon.Silent });
        unheld.HoldSilent = false;
        bool switchedOn = false;
        for (int seed = 0; seed < 20; seed++)
        {
            foreach (var (test, held) in new[] { (silent, true), (unheld, false) })
            {
                ExchangeLog log = test.Resolve(seed).Log;
                var ours = new HashSet<int>(test.Plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship).Select(u => log.UnitOf(u.Tag)?.Id ?? -1));
                bool on = log.Events.Any(e => e.Kind == LogEventKind.RadarsOn && ours.Contains(e.Unit));
                Assert.True(!(held && on), $"seed {seed}: a radar of ours switched on though held silent");
                switchedOn |= !held && on;
            }
        }
        Assert.True(switchedOn, "silent without the hold: the Knox switches on once detected");
        var (steps, viewer) = silent.Watch(3);
        Assert.True(viewer.Orders.PendingRadars(viewer.Current.Units.First(u => u.Ours && u.Kind == BattleUnitKind.Ship).Row) == false, "watched: the order given on the first picture");
        viewer.Skip();
        Assert.True(steps.Outcome.Log.Canonical() == silent.Resolve(3).Log.Canonical(), "watched to the end: the run's battle");

        PreparedTest radiating = Bench("D2", new TestOptions { Emcon = TestEmcon.Radiating });
        Assert.True(Bench("D2").Plan.Units.Where(u => u.SideId == "blue").All(u => u.Silent == true) && radiating.Plan.Units.Where(u => u.SideId == "blue").All(u => u.Silent == false) && !radiating.HoldSilent,
                    "D2's group radiating");
    }

    // An AI dev or big battle's start: the nearest enemy group that far from your group, every enemy group moved along its bearing by the
    // same amount (the carrier's SSGNs 80 nm off and Backfires 300 nm: at 40 nm, 40 and 260); the side you command.
    public static void TheStartMovesEveryEnemyGroup()
    {
        CampaignSim live = NewSim();
        TestEntry carrier = Entry("big-carrier");
        PreparedTest asIs = TestMenu.Prepare(carrier, null, live, Year);
        Assert.True(asIs.Refused == null && Math.Abs(asIs.ScenarioStartNm.Value - 80) < 0.5, $"the carrier battle: {asIs.Refused} {asIs.ScenarioStartNm}");
        PreparedTest moved = TestMenu.Prepare(carrier, new TestOptions { StartNm = 40 }, live, Year);
        GeoPoint ours = moved.Plan.Units.First(u => u.SideId == "blue").Position;
        double Nm(string group) => moved.Plan.Units.Where(u => u.GroupName == group).Min(u => GeoPoint.DistanceNm(ours, u.Position));
        Assert.True(Math.Abs(TestMenu.NearestEnemyNm(moved.Plan).Value - 40) < 0.5 && Math.Abs(Nm("SSGN 1") - 40) < 0.5 && Math.Abs(Nm("SSGN 2") - 40) < 0.5
                    && Math.Abs(Nm("Backfire regiment") - 260) < 0.5, $"moved by 40: {Nm("SSGN 1"):0.0}, {Nm("Backfire regiment"):0.0}");
        PreparedTest red = TestMenu.Prepare(carrier, new TestOptions { PlayerSide = "red" }, live, Year);
        Assert.True(red.Plan.Engagement.PlayerSideId == "red" && red.Plan.Engagement.EnemySideId == "blue", "you command red");

        PreparedTest surface = TestMenu.Prepare(Entry("surface-action"), new TestOptions { StartNm = 60 }, live, Year);
        Assert.True(surface.Refused == null && Math.Abs(TestMenu.NearestEnemyNm(surface.Plan).Value - 60) < 0.5 && surface.Changes.Any(c => c.StartsWith("start 60 nm")),
                    $"the AI dev surface action at 60 nm: {surface.Refused} {TestMenu.NearestEnemyNm(surface.Plan)}");
    }

    // The four big battles are of both Pacific campaigns' own units (East Asia 1985 and Red Tide); a campaign lacking a class is refused
    // with what it lacks (the Atlantic's has no Kirov nor Iowa), never built short.
    public static void TheBigBattlesAreTheCampaignsOwn()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            foreach (BigBattle battle in BigBattles.All)
            {
                BattlePlan plan = BigBattles.Build(battle, definition, new FixedCatalog(), new DateTime(1985, 6, 1), out string refused);
                Assert.True(refused == null && plan.Units.All(u => u.Kind == BattleUnitKind.Land || u.UnitIni.StartsWith("civ_")
                                                                   || definition.catalogue.Any(e => e.unit == u.UnitIni && e.side == u.SideId)),
                            $"{id} {battle.Id}: {refused}");
            }
            BattlePlan convoy = BigBattles.Build(BigBattles.Of("big-convoy"), definition, new FixedCatalog(), new DateTime(1985, 6, 1), out _);
            Assert.True(convoy.Units.Count(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship) == 16 && convoy.Units.Count(u => u.SideId == "red") == 3
                        && convoy.Units.Count(u => u.Kind == BattleUnitKind.Aircraft) == 1, $"{id}: 12 merchants, 4 escorts, a P-3C, 3 submarines");
        }
        CampaignDefinition atlantic = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        BigBattles.Build(BigBattles.Of("big-surface"), atlantic, new FixedCatalog(), new DateTime(1972, 7, 15), out string none);
        Assert.True(none != null && none.Contains("usn_bb_iowa") && none.Contains("more"), $"the Atlantic's surface battle refused: {none}");
    }

    // Nothing of a test reaches the campaign: every AI dev battle staged on a copy (its own state), every big battle a plan of its own, run
    // and watched to their reports with options changed, and the campaign's state byte for byte as it was.
    public static void NothingReachesTheCampaign()
    {
        CampaignSim live = NewSim();
        string before = Saved(live.State);
        var options = new TestOptions { Weather = TestWeather.Moderate, Emcon = TestEmcon.Silent, StartNm = 60 };
        foreach (TestEntry entry in TestMenu.Entries().Where(e => e.Kind != TestKind.Benchmark))
        {
            PreparedTest test = TestMenu.Prepare(entry, options, live, Year);
            Assert.True(test.Refused == null, $"{entry.Id}: {test.Refused}");
            Assert.True(entry.Kind != TestKind.AiBattle || test.Copy != null && !ReferenceEquals(test.Copy.State, live.State), $"{entry.Id}: staged on a copy");
            Assert.True(!test.Plan.Units.Any(u => u.Hull != null && live.State.TaskForces.SelectMany(t => t.Ships).Contains(u.Hull)), $"{entry.Id}: none of the campaign's hulls");
            TestRunWork work = new TestRunWork(test, 5).RunAll();
            Assert.True(work.Failed == null && work.Stats.Sides.Count == 2 && work.Stats.Metrics.Count == 0, $"{entry.Id}: {work.Failed}");
            var (steps, viewer) = test.Watch(7);
            viewer.Skip();
            BattleReport report = test.Report(steps.Outcome);
            Assert.True(report.Log != null && report.AutoResolved && report.Where.StartsWith("Auto-resolve test"), $"{entry.Id}: its report");
        }
        Assert.True(live.State.Reports.Count == 0 || !live.State.Reports.Any(r => r.Where?.StartsWith("Auto-resolve test") == true), "no report kept");
        Assert.True(Saved(live.State) == before, "the campaign's own state unchanged");
    }
}
