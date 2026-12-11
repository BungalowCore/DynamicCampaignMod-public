using System.Linq;

// (0.26, auto-resolve step 8: every passing metric becomes a hard test on seeds 0-999, edge values widened, failing
// ones stay pending) The approved benchmarks (Benchmarks/, docs/AUTO-RESOLVE-BENCHMARKS.md) as hard tests: every case fought on seeds
// 0-999 as the scoreboard fights it (BenchmarkRunner.Score), every measured metric within its range unless it is pending
// (BenchMetric.Pending: shown PENDING on the scoreboard), and every invariant I1-I8 passing (I6 within max(3 points, 3 standard errors)).
// Seeded, so a run gives the same figures each time: a change to the engine that moves a metric out of its range fails here.
internal static class BenchmarkHardTests
{
    public static void EveryBenchmarkHoldsItsRange()
    {
        var catalogs = new[] { 1985, 1972 }.ToDictionary(y => y, SnapshotCatalog.Load);
        var failures = Benchmarks.All()
            .SelectMany(b => b.Cases.Select(c => BenchmarkRunner.Score(b, c, catalogs[c.Year])))
            .SelectMany(r => r.Metrics.Where(m => m.Status == "FAIL").Select(m => $"{r.Case.Id} {m.Label}: {m.Value:0.##} (approved {m.Metric.Range})")
                .Concat(r.Invariants.Where(i => i.Status == "FAIL").Select(i => $"{r.Case.Id} {i.Id}: {i.Detail}")))
            .ToList();
        Assert.True(failures.Count == 0, $"{failures.Count} out of range: {string.Join("; ", failures.Take(8))}");
    }
}
