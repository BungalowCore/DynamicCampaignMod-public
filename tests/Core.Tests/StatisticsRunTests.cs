using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.State;

// (The statistics study: the whole suite of statistics planned for 1.0, run on
// 1.0.3) Many whole campaigns, each a statistics run of the openings harness (OpeningsLongRunTests.Run with StatsOptions), one after
// another in this process, each written to its own files; a run already written (its _meta.json there) is skipped, so a batch stopped can be
// started again. The game's rules as the game runs them (the three the test runner turns off for the older tests are put on: the enemy's air
// pace, the Career order's area rule, the time in grade).
// DCM_STATS=1 only. DCM_STATS_JOBS: a file, a run a line "campaign,mode,difficulty,force,seed,days" (mode tc | buy | career; difficulty Easy |
// Normal | Hard; force balanced | player_best | enemy_best | player_total | enemy_total; days the cap, the run ends sooner once the war is
// decided). DCM_STATS_OUT: the folder. DCM_STATS_SLICE "i/n": every n-th line from the i-th, for several processes side by side.
internal static class StatisticsRunTests
{
    public static void Batch()
    {
        if (Environment.GetEnvironmentVariable("DCM_STATS") != "1")
            return;
        string jobs = Environment.GetEnvironmentVariable("DCM_STATS_JOBS");
        string outDir = Environment.GetEnvironmentVariable("DCM_STATS_OUT");
        Assert.True(jobs != null && File.Exists(jobs) && outDir != null, "DCM_STATS_JOBS (a file) and DCM_STATS_OUT (a folder) set");
        int slice = 0, slices = 1;
        if (Environment.GetEnvironmentVariable("DCM_STATS_SLICE") is string s && s.Contains('/'))
        {
            slice = int.Parse(s.Split('/')[0], CultureInfo.InvariantCulture);
            slices = int.Parse(s.Split('/')[1], CultureInfo.InvariantCulture);
        }
        Directory.CreateDirectory(outDir);
        List<string> lines = File.ReadAllLines(jobs).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)).ToList();
        bool area = DynamicCampaignMod.Core.Sim.Admiralty.AreaRule, pace = DynamicCampaignMod.Core.AI.AirPace.Enabled, grade = DynamicCampaignMod.Core.Sim.Promotions.TimeInGrade;
        DynamicCampaignMod.Core.Sim.Admiralty.AreaRule = true;
        DynamicCampaignMod.Core.AI.AirPace.Enabled = true;
        DynamicCampaignMod.Core.Sim.Promotions.TimeInGrade = true;
        string progress = Path.Combine(outDir, $"progress_{slice}of{slices}.log");
        var clock = Stopwatch.StartNew();
        int done = 0, skipped = 0, failed = 0;
        try
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (i % slices != slice)
                    continue;
                string[] p = lines[i].Split(',');
                Assert.True(p.Length >= 6, $"a run a line, six fields: {lines[i]}");
                string id = p[0], mode = p[1], force = p[3];
                var difficulty = (Difficulty)Enum.Parse(typeof(Difficulty), p[2], true);
                int seed = int.Parse(p[4], CultureInfo.InvariantCulture);
                double days = double.Parse(p[5], CultureInfo.InvariantCulture);
                string stem = Path.Combine(outDir, $"{id}__{mode}__{difficulty}__{force}__s{seed}");
                if (File.Exists(stem + "_meta.json"))
                {
                    skipped++;
                    continue;
                }
                var one = Stopwatch.StartNew();
                try
                {
                    if (Environment.GetEnvironmentVariable("DCM_STATS_TRACE") == "1")
                    {
                        string trace = stem + "_production.txt";
                        DynamicCampaignMod.Core.Sim.LandBattle.ProductionTrace = line => File.AppendAllText(trace, line + "\n");
                        DynamicCampaignMod.Core.AI.Cast.FitTrace = new Dictionary<string, int>();
                    }
                    Array.Clear(DynamicCampaignMod.Core.Sim.LandBattle.PhaseTotalMs);
                    Array.Clear(DynamicCampaignMod.Core.Sim.LandBattle.PartTotalMs);
                    OpeningsLongRunTests.Run(id, seed, days, outDir, null, mode, new StatsOptions { Difficulty = difficulty, Force = force, Stem = stem });
                    done++;
                    if (DynamicCampaignMod.Core.AI.Cast.FitTrace is Dictionary<string, int> fits)
                        File.AppendAllLines(stem + "_fits.txt", fits.OrderByDescending(f => f.Value).Select(f => $"{f.Value,6} {f.Key}"));
                    File.AppendAllText(progress, "   land war seconds by phase (prepare, plans, rear, fight, holes): "
                        + string.Join(" / ", DynamicCampaignMod.Core.Sim.LandBattle.PhaseTotalMs.Select(x => (x / 1000).ToString("0.0", CultureInfo.InvariantCulture)))
                        + "; parts (transfers, redeploy, guards, march, embarking, fight, recover, reinforce): "
                        + string.Join(" / ", DynamicCampaignMod.Core.Sim.LandBattle.PartTotalMs.Select(x => (x / 1000).ToString("0.0", CultureInfo.InvariantCulture))) + "\n");
                    File.AppendAllText(progress, $"{DateTime.Now:HH:mm:ss} done {Path.GetFileName(stem)} in {one.Elapsed.TotalMinutes:0.0} min ({done} done, {failed} failed, {clock.Elapsed.TotalMinutes:0} min)\n");
                }
                catch (Exception e)
                {
                    failed++;
                    File.WriteAllText(stem + "_error.txt", e.ToString());
                    File.AppendAllText(progress, $"{DateTime.Now:HH:mm:ss} FAILED {Path.GetFileName(stem)}: {e.Message.Split('\n')[0]}\n");
                }
            }
        }
        finally
        {
            DynamicCampaignMod.Core.Sim.Admiralty.AreaRule = area;
            DynamicCampaignMod.Core.AI.AirPace.Enabled = pace;
            DynamicCampaignMod.Core.Sim.Promotions.TimeInGrade = grade;
        }
        Console.WriteLine($"    statistics batch {slice}/{slices}: {done} run, {skipped} already there, {failed} failed, {clock.Elapsed.TotalMinutes:0.0} min");
    }
}
