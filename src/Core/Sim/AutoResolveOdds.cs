using System;
using System.Diagnostics;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 10: a range of outcomes, best / typical / worst case of the losses per side, the range
    // of outcomes only, no warnings) What the auto-resolve window says of an estimate (AutoResolve.EstimateOf), worked out free of Noesis
    // and tested (AutoResolveStep10Tests): a side's losses as the share of its force by value only (no
    // ship or aircraft counts); best, typical and worst are that side's own percentiles, not one battle's (the window, Rework Q3.3); the
    // line while it works, and what it says when a run fails.
    internal static class AutoResolveOdds
    {
        // (While Work is still running) the window's line in place of the verdict.
        public static string Working(Work work) => $"Working out the odds… {Math.Round(work.Progress * 100):0} %";

        // (A run that failed, Work.Failed: the odds shown as unavailable, the error in the log.)
        public const string Unavailable = "unavailable", UnavailableVerdict = "The odds could not be worked out (the log has why)";

        // A side's value lost as the share of its force (Share).
        public static string Share(AutoResolve.SideEstimate side, double value) => Share(side.Value > 0 ? value / side.Value : 0);

        // (As the window before step 10, 0.18: as a share of each force) "none" below half a per cent, "under 1 %" below one, else
        // whole per cents up to 100.
        public static string Share(double share) =>
            share < 0.005 ? "none" : share < 0.01 ? "under 1 %" : $"{Math.Min(100, Math.Round(share * 100)):0} %";

        // (0.26, auto-resolve step 10: the runs spread over frames, no freeze) The window's odds worked out over
        // frames: the estimate of the plan as the player weighs it (Assumed) and, with possible others, of WithOthers', run after run
        // (AutoResolve.EstimateWork), each Step taking about `budgetMs` (at least one run). Dropped when the window closes, RESOLVE is
        // pressed or "Fight to the end" is ticked (a new Work for the new choice); its result is EstimateOf's exactly.
        public sealed class Work
        {
            // About half a 60 fps frame.
            public const double FrameBudgetMs = 8;

            public readonly AutoResolve.EstimateWork Estimate, WithOthers;
            public readonly bool FightToEnd;
            // The time it has taken in all (the log's).
            public double Ms { get; private set; }

            public Work(BattlePlan assumed, BattlePlan others, IUnitCatalog catalog, int seed, bool fightToEnd)
            {
                FightToEnd = fightToEnd;
                var clock = Stopwatch.StartNew();
                Estimate = new AutoResolve.EstimateWork(assumed, catalog, seed, fightToEnd);
                WithOthers = others == null ? null : new AutoResolve.EstimateWork(others, catalog, seed, fightToEnd);
                Ms = clock.Elapsed.TotalMilliseconds;
            }

            // (Over as soon as a run fails, Failed its error.)
            public bool Done => Failed != null || Estimate.Done && (WithOthers == null || WithOthers.Done);

            public Exception Failed => Estimate.Failed ?? WithOthers?.Failed;

            public double Progress => (Estimate.RunsDone + (WithOthers?.RunsDone ?? 0)) / (double)(AutoResolve.EstimateRuns * (WithOthers == null ? 1 : 2));

            public bool Step(double budgetMs = FrameBudgetMs)
            {
                var clock = Stopwatch.StartNew();
                while (!Done)
                {
                    // (A band at a time: a battle fought on to a decision is one run of up to 16 bands.)
                    (Estimate.Done ? WithOthers : Estimate).StepBand();
                    if (clock.Elapsed.TotalMilliseconds >= budgetMs)
                        break;
                }
                Ms += clock.Elapsed.TotalMilliseconds;
                return Done;
            }
        }
    }
}
