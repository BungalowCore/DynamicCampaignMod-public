using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod;

// ((1.0.1 startupLog, players: "the campaigns are not listed") The startup's log lines (src/StartupLog.cs): the Harmony, AnchorChain and BepInEx
// versions and files; a warning for an assembly loaded twice, naming where from; the Campaign menu's count and folders, or where to look with
// none. Plugin.cs and CampaignMenuPatch.cs (they need the game) read in their source: the lines go through StartupLog.
internal static class StartupLogTests
{
    public static void TheStartupLogSaysWhatTheModRunsWith()
    {
        string versions = StartupLog.Versions(new[]
        {
            ("Harmony", "2.10.2.0", @"F:\Sea Power\BepInEx\core\0Harmony.dll"), ("AnchorChain", "1.2.0.0", @"F:\Sea Power\BepInEx\plugins\AnchorChain.dll"), ("BepInEx", null, ""),
        });
        Assert.True(versions == @"Running with Harmony 2.10.2.0 (F:\Sea Power\BepInEx\core\0Harmony.dll), AnchorChain 1.2.0.0 (F:\Sea Power\BepInEx\plugins\AnchorChain.dll), BepInEx ?.",
                    versions);
        Assert.True(StartupLog.Twice("0Harmony", new[] { @"F:\a\0Harmony.dll" }) == null && StartupLog.Twice("0Harmony", null) == null, "one copy: nothing");
        string twice = StartupLog.Twice("0Harmony", new[] { @"F:\Sea Power\BepInEx\core\0Harmony.dll", "" });
        Assert.True(twice != null && twice.StartsWith(@"2 copies of 0Harmony are loaded, where one is expected: F:\Sea Power\BepInEx\core\0Harmony.dll; one loaded from memory, no file."), twice);
        Assert.True(StartupLog.Menu(3, new[] { @"F:\mods\dcm\dynamic_campaigns" }) == @"Campaign menu: 3 dynamic campaigns from 1 folder (F:\mods\dcm\dynamic_campaigns)."
                    && StartupLog.Menu(1, new[] { "a", "b" }) == "Campaign menu: 1 dynamic campaign from 2 folders (a; b)."
                    && StartupLog.Menu(0, new string[0]).Contains("is Dynamic Campaign Mod ticked in the game's Mods menu?")
                    && StartupLog.Menu(2, null) == "Campaign menu: 2 dynamic campaigns.", "the menu's line");

        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string plugin = File.ReadAllText(Path.Combine(repo, "src", "Plugin.cs")), menu = File.ReadAllText(Path.Combine(repo, "src", "Game", "Patches", "CampaignMenuPatch.cs"));
        Assert.True(plugin.Contains("LogWhatItRunsWith();\n") || plugin.Contains("LogWhatItRunsWith();\r\n"), "logged as patching begins");
        Assert.True(plugin.Contains("Of(\"Harmony\", typeof(Harmony).Assembly), Of(\"AnchorChain\", typeof(ACPlugin).Assembly), Of(\"BepInEx\", typeof(BepInEx.Logging.Logger).Assembly)")
                    && plugin.Contains("StartupLog.Twice(name, loaded.Where(a => a.GetName().Name == name).Select(Location).ToList()) is string twice"), "the versions; each name loaded twice");
        Assert.True(menu.Contains("string line = StartupLog.Menu(entries.Count, Folders(files));") && menu.Contains("files.Layers.Candidates(CampaignsFolder)"), "the menu's count");
    }

    // ((1.0.1 d2-timing: 1-2 minutes before the main menu) The timing lines: when the mod was loaded, when the menu came up against it, the
    // patching by part with its three slowest classes, and the Campaign menu's time with its reading; each written where it happens (Plugin.cs, CampaignMenuPatch.cs).
    public static void TheStartupLogTimesTheModsWork()
    {
        Assert.True(StartupLog.Loaded(12.34) == "Loaded 12.3 s after the game started.", StartupLog.Loaded(12.34));
        Assert.True(StartupLog.MenuUp(95, 82.66) == "Main menu up 95.0 s after the game started, 82.7 s after the mod was loaded (the mod does nothing in between).", StartupLog.MenuUp(95, 82.66));
        string patched = StartupLog.Patched(1234.4, 3.2, 45, 34, 1100, new[] { ("A", 10.0), ("AiPatch", 80.0), ("B", 60.0), ("C", 40.0) }, 30);
        Assert.True(patched == "Patched in 1,234 ms: what it runs with 3 ms, the game's members checked 45 ms, 34 patch classes 1,100 ms (slowest: AiPatch 80 ms, B 60 ms, C 40 ms), the globe's 30 ms.", patched);
        Assert.True(StartupLog.Patched(5, 1, 1, 1, 2, null, 1) == "Patched in 5 ms: what it runs with 1 ms, the game's members checked 1 ms, 1 patch class 2 ms, the globe's 1 ms.", "one class, none listed");
        Assert.True(StartupLog.MenuTime("Campaign menu: 5 dynamic campaigns.", 412.2, 380) == "Campaign menu: 5 dynamic campaigns. Listed in 412 ms, 380 ms of it reading the campaign.json files.", "the menu's time");

        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "RepoDir").Value;
        string plugin = File.ReadAllText(Path.Combine(repo, "src", "Plugin.cs")), menu = File.ReadAllText(Path.Combine(repo, "src", "Game", "Patches", "CampaignMenuPatch.cs"));
        Assert.True(plugin.Contains("Log.LogInfo(StartupLog.Loaded(LoadedAt));") && plugin.Contains("Plugin.Log.LogInfo(StartupLog.MenuUp(now, now - Plugin.LoadedAt));")
                    && plugin.Contains("Plugin.Log.LogInfo(StartupLog.Patched(total.Elapsed.TotalMilliseconds, runsWith, facts, each.Count, patches, each, part.Elapsed.TotalMilliseconds));"), "Plugin's lines");
        Assert.True(menu.Contains("StartupLog.MenuTime(_menuLine = line, total.Elapsed.TotalMilliseconds, reading.Elapsed.TotalMilliseconds)"), "the menu's");
    }
}
