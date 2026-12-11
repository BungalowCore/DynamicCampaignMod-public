using System;
using System.IO;
using System.Linq;

// (1.0.1, the players' reports of the first day after 1.0: package 1, campaign side) The fixes that live in the game
// adapter are checked on their source (the game's assemblies aren't loaded here); those with a rule in Core, on it, in their own classes.
internal static class CampaignFixes101Tests
{
    private static string Source => Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src");
    private static string Src(params string[] path) => File.ReadAllText(Path.Combine(new[] { Source }.Concat(path).ToArray())).Replace("\r\n", "\n");

    // (escape: the Escape menu didn't pause the campaign map) The menu pauses a running clock as it opens and notes it did; each
    // frame of the map runs it again once the menu (its Options, the save window from it) has closed, only if the menu paused it and it is
    // still paused; a new campaign scene forgets it.
    public static void TheEscapeMenuPausesTheMapAndRunsItAgain()
    {
        string patch = Src("Game", "Patches", "PauseMenuPatch.cs");
        int post = patch.IndexOf("private static void Postfix()", StringComparison.Ordinal);
        string postfix = patch.Substring(post, patch.IndexOf("pmvm.Initialise(", post, StringComparison.Ordinal) - post);
        Assert.True(postfix.Contains("if (!GameTime.IsPaused())") && postfix.Contains("TimeCompression.PlayPause.Execute(null);") && postfix.Contains("_pausedClock = true;"),
                    "paused as it opens, only a running clock, noted");
        // (The pause in its own try, before the menu's buttons: its failure never costs the menu.)
        int pause = postfix.IndexOf("if (!GameTime.IsPaused())", StringComparison.Ordinal);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(postfix.Substring(0, pause), @"\btry\n").Count == 2
                    && postfix.IndexOf("catch (System.Exception e)", pause, StringComparison.Ordinal) > pause, "the pause in a try of its own, inside the menu's");
        int resume = patch.IndexOf("internal static void ResumeIfClosed()", StringComparison.Ordinal);
        Assert.True(resume >= 0, "ResumeIfClosed");
        string body = patch.Substring(resume, patch.IndexOf("\n        }\n", resume, StringComparison.Ordinal) - resume);
        Assert.True(body.Contains("if (!_pausedClock") && body.Contains("window is PauseMenuView || window is OptionsMenuView || CampaignSession.UI?.SavesOpen == true")
                    && body.Contains("_pausedClock = false;") && body.Contains("if (GameTime.IsPaused())"), "run again only when closed, only its own pause");
        string driver = Src("Game", "Session", "CampaignDriver.cs");
        Assert.True(driver.Contains("Guard(\"Pause menu\", Patches.PauseMenuPatch.ResumeIfClosed);") && driver.Contains("Patches.PauseMenuPatch.Reset();"),
                    "asked each frame; reset with a new campaign scene");
    }
}
