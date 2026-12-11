using System;
using System.IO;
using System.Linq;

// ((C1) The memory census (src/Game/Session/MemoryCensus.cs) and its extra unload pass off by
// default in every build; F7's "Memory census" row turns them on for the session; one log line, flushed, right before the walk. The walk itself
// needs Unity: read from the source here.
internal static class MemoryCensusSwitchTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { Repo, "src" }.Concat(path).ToArray())).Replace("\r\n", "\n");

    public static void TheCensusRunsOnlyWhenSwitchedOn()
    {
        string session = Source("Game", "Session", "CampaignSession.cs");
        int gate = session.IndexOf("if (MemoryCensus.On)\n", StringComparison.Ordinal);
        Assert.True(gate > 0, "the census behind its switch");
        string block = session.Substring(gate, session.IndexOf('}', gate) - gate);
        Assert.True(block.Contains("yield return Resources.UnloadUnusedAssets();") && block.Contains("MemoryCensus.Take();"), "the unload pass and the count both inside the switch");
        Assert.True(session.Split(new[] { "Resources.UnloadUnusedAssets" }, StringSplitOptions.None).Length == 2
                    && session.Split(new[] { "MemoryCensus.Take()" }, StringSplitOptions.None).Length == 2, "nowhere else in the session");
        Assert.True(session.Contains("MemoryCensus.Reset();"), "a new campaign still counts afresh");
    }

    public static void TheCensusIsOffByDefaultInEveryBuild()
    {
        string census = Source("Game", "Session", "MemoryCensus.cs");
        Assert.True(census.Contains("public static bool On;\n"), "a plain switch with no initialiser (off)");
        Assert.True(!census.Contains("On = ") && !census.Contains("BuildInfo"), "never set from the build or inside the census");
        string cheats = Source("UI", "Cheats", "CheatsViewModel.cs");
        Assert.True(cheats.Contains("Toggle(\"Memory census\"") && cheats.Contains("Game.Session.MemoryCensus.On = !Game.Session.MemoryCensus.On;"), "F7's row switches it for the session");
        Assert.True(cheats.IndexOf("Toggle(\"Memory census\"", StringComparison.Ordinal) > cheats.IndexOf("// ---- Map and performance ----", StringComparison.Ordinal), "in Map and performance");
    }

    public static void TheCensusSaysItIsCountingBeforeTheWalk()
    {
        string census = Source("Game", "Session", "MemoryCensus.cs");
        int take = census.IndexOf("public static void Take()", StringComparison.Ordinal);
        int line = census.IndexOf("A crash right after this line is the census's", take, StringComparison.Ordinal);
        int flush = census.IndexOf("FlushLog();", take, StringComparison.Ordinal);
        int walk = census.IndexOf("Resources.FindObjectsOfTypeAll", take, StringComparison.Ordinal);
        Assert.True(take > 0 && line > take && flush > line && walk > flush, "the line, then the flush, then the walk");
        Assert.True(census.Contains("disk.LogWriter?.Flush();"), "the log file flushed at once");
        Assert.True(census.Contains("\"the first count\"") && !census.Contains("the campaign's first map"), "the first count is no longer the campaign's first map");
    }
}
