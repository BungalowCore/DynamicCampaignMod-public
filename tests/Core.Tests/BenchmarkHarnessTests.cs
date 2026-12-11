using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// (0.26, auto-resolve step 2) The benchmark scoreboard's harness (Benchmarks/BenchmarkRunner) kept working in the normal suite: the
// benchmarks themselves are a scoreboard, not tests, until step 8 tunes them in, so what is checked here is only that
// every approved benchmark is there and that each case builds from the snapshot, resolves and is scored, on a few seeds.
internal static class BenchmarkHarnessTests
{
    // Every benchmark of docs/AUTO-RESOLVE-BENCHMARKS.md ("### A1.", ...) is in Benchmarks.All, and none that isn't; ids unique.
    public static void EveryApprovedBenchmarkIsThere()
    {
        string doc = File.ReadAllText(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", "..", "docs", "AUTO-RESOLVE-BENCHMARKS.md"));
        var approved = Regex.Matches(doc, "^### ([A-Z][0-9])\\.", RegexOptions.Multiline).Select(m => m.Groups[1].Value).OrderBy(i => i).ToList();
        var built = Benchmarks.All().Select(b => b.Id).OrderBy(i => i).ToList();
        Assert.True(approved.Count == 29 && approved.SequenceEqual(built), $"approved {string.Join(" ", approved)}; built {string.Join(" ", built)}");
        var cases = Benchmarks.All().SelectMany(b => b.Cases).Select(c => c.Id).ToList();
        Assert.True(cases.Distinct().Count() == cases.Count, $"case ids repeat: {string.Join(" ", cases)}");
    }

    // Each case builds from its year's snapshot (every unit and loadout there), is resolved and scored on 10 seeds: every metric with a
    // status, measured ones with a value or the D5 N/A; the eight invariants listed; the scoreboard renders every case.
    public static void EveryCaseIsScored()
    {
        var catalogs = new[] { 1985, 1972 }.ToDictionary(y => y, SnapshotCatalog.Load);
        var results = Benchmarks.All().SelectMany(b => b.Cases.Select(c => BenchmarkRunner.Score(b, c, catalogs[c.Year], runs: 10))).ToList();
        foreach (BenchmarkRunner.CaseResult r in results)
        {
            Assert.True(r.Metrics.Count > 0 && r.Metrics.All(m => m.Status != null), $"{r.Case.Id}: a metric without a status");
            Assert.True(r.Metrics.Where(m => m.Metric.Measured && m.Metric.Shooters == null).All(m => m.Value != null), $"{r.Case.Id}: a measured metric without a value");
            Assert.True(r.Invariants.Select(i => i.Id).SequenceEqual(new[] { "I1", "I2", "I3", "I4", "I5", "I6", "I7", "I8" }), $"{r.Case.Id}: {string.Join(" ", r.Invariants.Select(i => i.Id))}");
            Assert.True(r.Invariants.Single(i => i.Id == "I7").Status == "PASS", $"{r.Case.Id}: the same seed gave another result");
        }
        string board = BenchmarkRunner.Scoreboard(results, 29, catalogs[1985].Data);
        Assert.True(results.All(r => board.Contains($"== {r.Case.Id} ")) && board.Contains("SUMMARY"), "the scoreboard lists every case");
    }
}
