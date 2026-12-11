using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 10) The odds window's range of outcomes (best / typical /
// worst case of the losses per side, 200 runs, a range of outcomes only, each cell the value share only, the runs spread over frames):
// AutoResolve.EstimateOf's spread (Percentile, Spread, SideEstimate.RunLoss), seeded, on the plan the player can weigh (Assumed), worked out
// over frames (EstimateWork, AutoResolveOdds.Work) to the same result, and its time.
internal static class AutoResolveStep10Tests
{
    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);

    // The percentile by nearest rank: the ceil(p × n)-th smallest, one of the values; 200 values give the 20th, 100th and 180th.
    public static void PercentilesByNearestRank()
    {
        List<double> hundred = Enumerable.Range(1, 100).Select(i => (double)i).Reverse().ToList();
        Assert.True(AutoResolve.Percentile(hundred, 0.1) == 10 && AutoResolve.Percentile(hundred, 0.5) == 50 && AutoResolve.Percentile(hundred, 0.9) == 90,
                    "1..100 (unsorted): 10, 50, 90");
        List<double> runs = Enumerable.Range(0, 200).Select(i => (double)((i * 37) % 200)).ToList();
        Assert.True(AutoResolve.Percentile(runs, 0.1) == 19 && AutoResolve.Percentile(runs, 0.5) == 99 && AutoResolve.Percentile(runs, 0.9) == 179,
                    "200 runs: the 20th, 100th and 180th smallest");
        Assert.True(AutoResolve.Percentile(new List<double>(), 0.5) == 0 && AutoResolve.Percentile(new List<double> { 7 }, 0.1) == 7
                    && AutoResolve.Percentile(new List<double> { 1, 2 }, 0) == 1 && AutoResolve.Percentile(new List<double> { 1, 2 }, 1) == 2, "edges");
        // Mostly no loss, a few heavy ones: the typical case is none, the worst 1 in 10 shows them.
        List<double> skewed = Enumerable.Repeat(0.0, 170).Concat(Enumerable.Repeat(500.0, 30)).ToList();
        AutoResolve.Spread spread = AutoResolve.Spread.Of(skewed);
        Assert.True(spread.Low == 0 && spread.Typical == 0 && spread.High == 500, $"skewed: {spread}");
    }

    // A side's losses as the window says them (AutoResolveOdds.Share): the share of its force by value only (no ship or aircraft counts).
    public static void TheSharesReadByValue()
    {
        var side = new AutoResolve.SideEstimate { SideId = B, Value = 1000 };
        Assert.True(AutoResolveOdds.Share(side, 180) == "18 %" && AutoResolveOdds.Share(new AutoResolve.SideEstimate { SideId = R }, 180) == "none", "by value");
        Assert.True(AutoResolveOdds.Share(0.004) == "none" && AutoResolveOdds.Share(0.007) == "under 1 %" && AutoResolveOdds.Share(1.3) == "100 %", "shares");
    }

    // A Kirov group against a carrier group placed 150 nm apart, the carrier's wing up, and a Backfire regiment and a Victor III with
    // the Kirov: the biggest battle the tests time (a campaign's carrier battle).
    private static BattlePlan Big(IUnitCatalog catalog)
    {
        BattlePlan plan = new PlanBuilder(catalog)
            .Ships(B, "usn_cv_kitty_hawk").Ships(B, "usn_cg_ticonderoga").Ships(B, "usn_dd_spruance", 2).Ships(B, "usn_ffg_oliver_hazard_perry", 2)
            .Aircraft(B, "usn_f-14a", 4, "AirToAirLongRange").Aircraft(B, "usn_e-2c", 1, "AEW")
            .Ships(R, "wp_rkr_kirov").Ships(R, "wp_rkr_slava").Ships(R, "wp_em_sovremenny", 2).Ships(R, "wp_bpk_udaloy").Ships(R, "wp_ssn_victor3")
            .Aircraft(R, "wp_tu-22m2", 8, "AntiShip").Plan;
        foreach (BattleUnit unit in plan.Units)
            unit.Position = unit.SideId == B ? Here : GeoPoint.Offset(Here, 90, 150);
        return plan;
    }

    // 200 runs; each run's loss kept by side, ExpectedLoss their mean, the spread their 10th / 50th / 90th percentiles (ordered); the same
    // seed gives the same runs, the first run is Resolve's on seed × 31 + 1.
    public static void TheOddsAreARangeOver200Runs()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        Assert.True(AutoResolve.EstimateRuns == 200, "200 runs");
        AutoResolve.Estimate estimate = AutoResolve.EstimateOf(Big(catalog), catalog, 5);
        foreach (AutoResolve.SideEstimate side in estimate.Sides.Values)
        {
            Assert.True(side.RunLoss.Count == 200, $"{side.SideId}: a loss for each of the 200 runs");
            Assert.True(Math.Abs(side.ExpectedLoss - side.RunLoss.Average()) < 1e-6, $"{side.SideId}: the expected loss is the runs' mean");
            Assert.True(side.Loss.Low == AutoResolve.Percentile(side.RunLoss, 0.1) && side.Loss.Typical == AutoResolve.Percentile(side.RunLoss, 0.5)
                        && side.Loss.High == AutoResolve.Percentile(side.RunLoss, 0.9), $"{side.SideId}: the spread is the runs' percentiles");
            Assert.True(side.Loss.Low <= side.Loss.Typical && side.Loss.Typical <= side.Loss.High, $"{side.SideId}: ordered, {side.Loss}");
        }
        Assert.True(estimate.Sides[B].Loss.High > estimate.Sides[B].Loss.Low || estimate.Sides[R].Loss.High > estimate.Sides[R].Loss.Low,
                    "a real battle spreads its outcomes");
        AutoResolve.Estimate again = AutoResolve.EstimateOf(Big(catalog), catalog, 5);
        foreach (string side in new[] { B, R })
            Assert.True(again.Sides[side].RunLoss.SequenceEqual(estimate.Sides[side].RunLoss), $"{side}: seeded, the same runs again");
        BattlePlan plan = Big(catalog);
        AutoResolve.Outcome first = AutoResolve.Resolve(plan, catalog, 5 * 31 + 1);
        Assert.True(estimate.Sides[R].RunLoss[0] > 0 == plan.Units.Any(u => u.SideId == R && (first.Destroyed.Contains(u.Tag) || first.Damage.ContainsKey(u.Tag))),
                    "run 0 is Resolve's on seed × 31 + 1");
    }

    // (The runs spread over frames.) The window's work, stepped a run at a time or by a frame's time budget, the possible others'
    // estimate after ours, gives EstimateOf's result exactly; the sides' orders of battle and values are there before any run; progress
    // goes 0 → 1 over both estimates.
    public static void OverFramesTheSameOdds()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        BattlePlan withOthers = Big(catalog);
        BattlePlan ours = Big(catalog);
        ours.Units.RemoveAll(u => u.UnitIni == "wp_ssn_victor3");
        var work = new AutoResolveOdds.Work(ours, withOthers, catalog, 9, fightToEnd: true);
        Assert.True(work.Progress == 0 && !work.Done && work.Estimate.Estimate.Sides[R].OrderOfBattle.Count > 0 && work.Estimate.Estimate.Sides[B].Value > 0,
                    "the sides at once, no run yet");
        Assert.True(AutoResolveOdds.Working(work) == "Working out the odds… 0 %", AutoResolveOdds.Working(work));
        int steps = 0;
        double last = 0;
        while (!work.Step(steps % 2 == 0 ? 0 : 3))
        {
            Assert.True(work.Progress > last && (work.WithOthers.RunsDone == 0 || work.Estimate.Done), "ours first, then with the others");
            last = work.Progress;
            steps++;
        }
        Assert.True(work.Done && work.Progress == 1 && steps < 400, $"{steps} steps");
        AutoResolve.Estimate at = AutoResolve.EstimateOf(ours, catalog, 9, true), others = AutoResolve.EstimateOf(withOthers, catalog, 9, true);
        foreach (string side in new[] { B, R })
        {
            Assert.True(work.Estimate.Estimate.Sides[side].RunLoss.SequenceEqual(at.Sides[side].RunLoss) && work.Estimate.Estimate.Sides[side].Loss.Equals(at.Sides[side].Loss)
                        && Math.Abs(work.Estimate.Estimate.Sides[side].ExpectedLoss - at.Sides[side].ExpectedLoss) < 1e-9, $"{side}: as EstimateOf");
            Assert.True(work.WithOthers.Estimate.Sides[side].RunLoss.SequenceEqual(others.Sides[side].RunLoss), $"{side}: with others, as EstimateOf");
        }
    }

    // A catalogue that breaks once told to (Breaking): every call after throws.
    private sealed class BreakingCatalog : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        public bool Breaking;

        public BreakingCatalog(IUnitCatalog inner) => _inner = inner;

        private T Or<T>(Func<T> f) => Breaking ? throw new InvalidOperationException("broken on purpose") : f();

        public WeaponSpec Weapon(string ammo) => Or(() => _inner.Weapon(ammo));
        public AircraftSpec Aircraft(string unitIni) => Or(() => _inner.Aircraft(unitIni));
        public ShipSpec Ship(string unitIni) => Or(() => _inner.Ship(unitIni));
        public string DisplayName(string unitIni) => Or(() => _inner.DisplayName(unitIni));
        public double ShipSpeedKnots(string unitIni) => Or(() => _inner.ShipSpeedKnots(unitIni));
        public bool IsSubmarine(string unitIni) => Or(() => _inner.IsSubmarine(unitIni));
        public string AmmoName(string ammo) => Or(() => _inner.AmmoName(ammo));
        public AmmoCategory AmmoCategory(string ammo) => Or(() => _inner.AmmoCategory(ammo));
    }

    // A run that throws ends the work at once (Done, Failed kept), the spread filled in from the runs it has (not left
    // at zero); the window's Work is over too and says so; EstimateOf throws it.
    public static void AFailedRunEndsTheWorkVisibly()
    {
        SnapshotCatalog snapshot = SnapshotCatalog.Load(1985);
        var catalog = new BreakingCatalog(snapshot);
        var work = new AutoResolveOdds.Work(Big(catalog), null, catalog, 4, false);
        work.Step(0);
        work.Step(0);
        catalog.Breaking = true;
        Assert.True(work.Step(1000) && work.Done && work.Failed is InvalidOperationException, "a failed run ends the work, its error kept");
        AutoResolve.SideEstimate ours = work.Estimate.Estimate.Sides[B];
        Assert.True(ours.RunLoss.Count >= 2 && ours.RunLoss.Count < AutoResolve.EstimateRuns && ours.Loss.Equals(AutoResolve.Spread.Of(ours.RunLoss)),
                    $"the spread of the {ours.RunLoss.Count} runs done");
        bool threw = false;
        try
        {
            catalog.Breaking = false;
            BattlePlan plan = Big(catalog);
            catalog.Breaking = true;
            AutoResolve.EstimateOf(plan, catalog, 4);
        }
        catch (Exception)
        {
            threw = true;
        }
        Assert.True(threw, "EstimateOf throws it");
    }

    // Fog: the estimate is of the plan Assumed gives, never of the true enemy. An unidentified group's true classes changed (a different
    // ship behind the same contact): the very same runs; only identified does the true force count.
    public static void TheRangeKnowsOnlyWhatThePlayerKnows()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            foreach (string unit in new[] { "wp_aaa_test", "wp_bbb_test", "wp_ccc_test" })
                c.catalogue.Add(new CatalogueEntry { unit = unit, side = "red", nation = "Soviet", tier = 0 });
        });
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group"), desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        BattlePlan Plan(string enemyIni)
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = 502, Point = new GeoPoint(30, 150), At = sim.State.Now, PlayerSideId = B, EnemySideId = R } };
            foreach (Hull hull in frunze.Ships)
                plan.Units.Add(new BattleUnit { Tag = $"r{hull.Id}", SideId = R, UnitIni = enemyIni ?? hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = frunze, Hull = enemyIni == null ? hull : null, GroupName = frunze.Name });
            foreach (Hull hull in desron.Ships)
                plan.Units.Add(new BattleUnit { Tag = $"b{hull.Id}", SideId = B, UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = hull, GroupName = desron.Name });
            return plan;
        }
        // ((Audit M20) Seen as many as it has: the odds count an unidentified group by its contact.)
        sim.State.IntelOf(B).Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Identified = false, LastSeen = sim.State.Now, Position = frunze.Position, Count = frunze.Ships.Count };
        AutoResolve.Estimate Odds(BattlePlan plan) => AutoResolve.EstimateOf(AutoResolve.Assumed(plan, sim.State, sim.Catalog), sim.Catalog, 11);
        AutoResolve.Estimate truth = Odds(Plan(null)), other = Odds(Plan("wp_ccc_test"));
        foreach (string side in new[] { B, R })
            Assert.True(truth.Sides[side].RunLoss.SequenceEqual(other.Sides[side].RunLoss), $"{side}: unidentified, the same range whatever the enemy truly is");
        string median = sim.Catalog.DisplayName(AutoResolve.MedianClass(sim.State, sim.Catalog, R, BattleUnitKind.Ship));
        Assert.True(truth.Sides[R].OrderOfBattle.Count == 1 && truth.Sides[R].OrderOfBattle[0] == $"{frunze.Ships.Count} × {median}",
                    $"only the assumed median class: {string.Join(", ", truth.Sides[R].OrderOfBattle)}");
        sim.State.IntelOf(B).Contacts[frunze.Id].Identified = true;
        Assert.True(AutoResolve.Assumed(Plan("wp_ccc_test"), sim.State, sim.Catalog).Units.Any(u => u.UnitIni == "wp_ccc_test"), "identified: as it is");
    }

    // The window's cost: no frame takes much more than AutoResolveOdds.Work.FrameBudgetMs (a run may overrun it: the slowest run is the
    // overrun), and how long the odds take to fill in at 60 frames a second. Timed over every benchmark case (one estimate) and the big
    // carrier battle (two: with possible others); printed for the report; failed only on a gross slowdown.
    public static void TheOddsFillInWithoutFreezing()
    {
        var all = new List<(string Id, double Ms, int Frames, double WorstFrame)>();
        var catalogs = new Dictionary<int, SnapshotCatalog>();
        (double, int, double) Fill(BattlePlan plan, BattlePlan others, IUnitCatalog catalog)
        {
            var work = new AutoResolveOdds.Work(plan, others, catalog, 1, false);
            int frames = 0;
            double worst = 0;
            var clock = Stopwatch.StartNew();
            while (!work.Done)
            {
                var frame = Stopwatch.StartNew();
                work.Step();
                worst = Math.Max(worst, frame.Elapsed.TotalMilliseconds);
                frames++;
            }
            return (clock.Elapsed.TotalMilliseconds, frames, worst);
        }
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            if (!catalogs.TryGetValue(c.Year, out SnapshotCatalog catalog))
                catalogs[c.Year] = catalog = SnapshotCatalog.Load(c.Year);
            var (ms, frames, worst) = Fill(c.Build(catalog), null, catalog);
            all.Add((c.Id, ms, frames, worst));
        }
        SnapshotCatalog year = catalogs[1985];
        var (bigMs, bigFrames, bigWorst) = Fill(Big(year), Big(year), year);
        all.Add(("carrier battle + others", bigMs, bigFrames, bigWorst));
        var slowest = all.OrderByDescending(t => t.Ms).First();
        double worstFrame = all.Max(t => t.WorstFrame);
        Console.WriteLine($"        work: median {all.Select(t => t.Ms).OrderBy(m => m).ElementAt(all.Count / 2):0} ms, slowest {slowest.Ms:0} ms ({slowest.Id}, "
                          + $"{slowest.Frames} frames, {slowest.Frames / 60.0:0.0} s at 60 fps); longest frame {worstFrame:0.0} ms");
        // ((Rework Q3.3) 500, not 100: a frame runs at least one band, the slowest 88-96 ms alone on this machine, so 100 failed whenever
        // anything else ran beside it (at older commits too). This catches a band gone badly long, not a frame's exact time.)
        Assert.True(worstFrame < 500 && slowest.Ms < 10000, $"longest frame {worstFrame:0} ms, slowest {slowest.Ms:0} ms");
    }
}
