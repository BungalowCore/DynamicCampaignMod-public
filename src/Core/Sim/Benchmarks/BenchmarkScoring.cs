using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve test menu) The part of the benchmark scoreboard the in-game test menu shares with it (moved out of the tests'
// BenchmarkRunner, which keeps the invariants, the scoreboard's text and its file): how a case is resolved for a seed (Resolve: a plan with
// places from its real separation, an air fight from its band), and how a metric is measured over the runs (Measure, MetricTally). The
// menu's "Run 1,000 times" (TestRunWork) tallies each run as it is fought, over frames, through the same MetricTally, so that on an
// unchanged set-up its figures and PASS / FAIL / PENDING are the scoreboard's exactly (TestMenuTests.TheMenuScoresAsTheScoreboard).
internal static class BenchmarkScoring
{
    // Seeds 0 to Runs-1 (1,000 runs, seeds 0-999, as the scoreboard).
    public const int Runs = 1000;
    // (Step 2) A metric measured on some runs only (BenchMetric.When) is judged on this many runs at least.
    public const int MinSample = 100;

    // A case fought on `seed`, as the scoreboard fights it: ((0.26, step 6) a plan with places fights from its real separation, band 0:
    // BenchCase.StartAt).
    public static AutoResolve.Outcome Resolve(BattlePlan plan, IUnitCatalog catalog, BenchCase c, int seed) =>
        Resolve(plan, catalog, seed, c.Launch, c.FirstBand);

    // The same with the band an air fight starts in given ((0.26, auto-resolve test menu) a changed start: BenchCase.FirstBandAt).
    public static AutoResolve.Outcome Resolve(BattlePlan plan, IUnitCatalog catalog, int seed, bool launch, int firstBand)
    {
        var (first, bands) = Bands(plan, firstBand);
        return AutoResolve.Resolve(plan, catalog, seed, firstBand: first, bands: bands, launch: launch);
    }

    // The bands a case's plan is fought over: all of them from band 0 for a plan with places, else from `firstBand` to the last.
    public static (int First, int Bands) Bands(BattlePlan plan, int firstBand) =>
        BenchCase.Real(plan) ? (0, AutoResolve.Rounds) : (firstBand, WeaponExchange.BandNm.Length - firstBand);

    public static MetricResult Measure(BenchMetric metric, List<BenchRun> runs)
    {
        var tally = new MetricTally(metric);
        foreach (BenchRun run in runs)
            tally.Add(run);
        return tally.Result();
    }

    // The value as the scoreboard prints it: "-" none, "(12.3 %)" not judged (N/A), "12.3 %" a rate, "1.25" a mean.
    public static string ValueText(MetricResult m) =>
        m.Value == null ? "-"
        : !m.Metric.Measured || m.Status.StartsWith("N/A", StringComparison.Ordinal) ? $"({m.Value:0.#}{(m.Metric.Percent ? " %" : "")})"
        : m.Metric.Percent ? $"{m.Value:0.#} %" : $"{m.Value:0.##}";
}

internal sealed class MetricResult
{
    public BenchMetric Metric;
    // (Points) Measured on the fight with the sides swapped: shown "after the swap".
    public bool Swapped;
    public string Label => Swapped ? $"{Metric.Name} after the swap" : Metric.Name;
    public double? Value;
    public int Counted;
    public string Status;
    // How far outside its range (in range widths, at least 5 points or 0.5): the worst offenders first.
    public double Miss;
}

// A metric over the runs, one run at a time (the scoreboard adds its 1,000 at once, the menu one by one over frames: the same sum in the
// same seed order, so the same figure): the runs it counts (When) and the sum of its value over them, then Result as the scoreboard's
// Measure always judged it.
internal sealed class MetricTally
{
    public readonly BenchMetric Metric;
    public int Runs { get; private set; }
    public int Counted { get; private set; }
    private double _sum;

    public MetricTally(BenchMetric metric) => Metric = metric;

    public void Add(BenchRun run)
    {
        Runs++;
        if (Metric.When != null && !Metric.When(run))
            return;
        Counted++;
        // ((As Enumerable.Average: the values summed in order, then divided by their count.)
        if (Metric.Value != null)
            _sum += Metric.Value(run);
    }

    public MetricResult Result()
    {
        BenchMetric metric = Metric;
        var result = new MetricResult { Metric = metric, Counted = Counted };
        if (metric.Value != null && Counted > 0)
            result.Value = _sum / Counted * (metric.Percent ? 100 : 1);
        if (!metric.Measured)
        {
            result.Status = metric.Step > 0 ? $"N/A until step {metric.Step}" : "N/A";
            return result;
        }
        if (result.Value == null)
        {
            result.Status = "N/A";
            return result;
        }
        // ((0.26, step 3) A fire metric was "N/A until step 3" with fewer than MinSample runs its shooters survived: D5 fixed, every run
        // counts.)
        if (metric.When != null && Counted < Math.Min(BenchmarkScoring.MinSample, Runs))
        {
            result.Status = "N/A";
            return result;
        }
        double v = Math.Round(result.Value.Value, 6);
        bool inside = v >= metric.Min - 1e-9 && v <= metric.Max + 1e-9;
        // ((0.26, step 8) Out of range and pending (BenchMetric.Pending: a known failure, kept for later):
        // PENDING, not a hard failure.)
        result.Status = inside ? "PASS" : metric.Pending != null ? "PENDING" : "FAIL";
        if (!inside)
        {
            double width = double.IsPositiveInfinity(metric.Max) ? 0 : metric.Max - metric.Min;
            double outside = v < metric.Min ? metric.Min - v : v - metric.Max;
            result.Miss = outside / Math.Max(width, metric.Percent ? 5 : 0.5);
        }
        return result;
    }
}
