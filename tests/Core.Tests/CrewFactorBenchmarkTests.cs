using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Review BATTLES-13) The 29 benchmarks were tuned with no crew factor; since then the player's units fight one crew
// step better by his background (Sim/PlayerCrew: a tenth more on each kill chance, WeaponExchange.Skilled), the enemy's never. Two benchmark
// set-ups fought 1,000 times each (seeds 0-999, as the scoreboard) without and with the step on every unit of the player's side: N4, the mirror
// match (2 Perry against 2 Perry, blue the player: a surface officer's step), and A2, the even air fight (2 F-4E against 2 MiG-23MLD, blue the
// player: an aviator's step). The figures are printed for the owner; whether the factor belongs in auto-resolve is the owner's call, so the test
// only checks the step works the player's way and moves nothing against him.
internal static class CrewFactorBenchmarkTests
{
    public static void TheCrewStepMeasuredOnTwoBenchmarks()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (string id in new[] { "N4", "A2" })
        {
            BenchCase c = Benchmarks.All().SelectMany(b => b.Cases).Single(x => x.Id == id);
            (double Player, double Enemy, double Even) Fight(bool step)
            {
                BattlePlan plan = c.Build(catalog);
                string player = plan.Engagement.PlayerSideId;
                foreach (BattleUnit unit in plan.Units)
                    unit.CrewSteps = step && unit.SideId == player ? PlayerCrew.Steps : 0;
                double ours = 0, theirs = 0, even = 0;
                for (int seed = 0; seed < BenchmarkScoring.Runs; seed++)
                {
                    AutoResolve.Outcome outcome = BenchmarkScoring.Resolve(plan, catalog, c, seed);
                    var run = new BenchRun { Plan = plan, Outcome = outcome, Catalog = catalog, Seed = seed };
                    int a = run.Lost(player), b = run.Lost(plan.Engagement.EnemySideId);
                    ours += a;
                    theirs += b;
                    even += a == b ? 1 : 0;
                }
                return (ours / BenchmarkScoring.Runs, theirs / BenchmarkScoring.Runs, 100.0 * even / BenchmarkScoring.Runs);
            }
            var without = Fight(false);
            var with = Fight(true);
            Console.WriteLine($"    {id} ({c.Title}): player's losses a run {without.Player:0.000} -> {with.Player:0.000}, the enemy's {without.Enemy:0.000} -> {with.Enemy:0.000}, "
                              + $"even outcomes {without.Even:0.0} % -> {with.Even:0.0} %");
            Assert.True(with.Player <= without.Player + 0.02 && with.Enemy >= without.Enemy - 0.02,
                        $"{id}: the step never works against the player ({without.Player:0.000}/{without.Enemy:0.000} -> {with.Player:0.000}/{with.Enemy:0.000})");
        }
    }
}
