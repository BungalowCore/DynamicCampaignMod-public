using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;

// ((1.0.1 d2-timing: the game said done, then 1-2 minutes until the main menu) The Core side of what DCM does as the main menu
// comes up, timed: the Campaign menu's parse of every shipped campaign.json (CampaignMenuPatch.Postfix, CampaignDefinition.Load: the file, its hull
// names, its sea regions, Validate, the commanders' and awards' books), the first pass cold (Newtonsoft's contracts made by reflection), then again
// warm. Nothing else of the Core runs at the main menu: the unit catalogue is made on the start screen (StartScreen.SetupCatalog) and in a campaign
// (CampaignSession), the portraits read in a campaign. Printed, so the numbers can be read off a run (once, .NET 10: cold 282 ms for all five,
// 209 of them the first file's; warm 74 ms); the assert only keeps the menu's parse from growing past three seconds unseen.
internal static class StartupTimingTests
{
    private static IEnumerable<string> Shipped() =>
        Directory.GetDirectories(Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")))!)
            .Select(d => Path.Combine(d, "campaign.json")).Where(File.Exists).OrderBy(p => p, StringComparer.Ordinal);

    public static void TheCampaignMenusParseIsTimed()
    {
        var watch = new Stopwatch();
        var lines = new List<string>();
        double cold = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            double all = 0;
            foreach (string path in Shipped())
            {
                watch.Restart();
                CampaignDefinition.Load(path);
                watch.Stop();
                all += watch.Elapsed.TotalMilliseconds;
                lines.Add($"    {(pass == 0 ? "cold" : "warm")} Load {Path.GetFileName(Path.GetDirectoryName(path))}: {watch.Elapsed.TotalMilliseconds:0} ms");
            }
            lines.Add($"    {(pass == 0 ? "cold" : "warm")} Load, all {Shipped().Count()}: {all:0} ms");
            if (pass == 0)
                cold = all;
        }
        Console.WriteLine(string.Join(Environment.NewLine, lines));
        Assert.True(Shipped().Count() >= 5 && cold < 3000, $"the Campaign menu's parse of the shipped campaigns, cold: {cold:0} ms");
    }
}
