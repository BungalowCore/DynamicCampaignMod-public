using DynamicCampaignMod.Core.Data;

// (0.22) Text the mod writes into the game's ini files, as the game reads it back (Core/Data/IniText: its IniHandler cuts
// each line at the first ';', '//' or '#', and splits its file lists at commas).
internal static class IniTextTests
{
    // A briefing's line, with a semicolon, a "//" and a "#", and on two lines: one value the game reads whole.
    public static void FreeTextIsReadWhole()
    {
        string briefing = "The convoy is to be spent; the assault ships are not.\nSee orders // No #3";
        string value = IniText.Value(briefing);
        string line = "Description=" + value;
        Assert.True(IniText.AsGameReads(line) == line, $"read whole: {IniText.AsGameReads(line)}");
        Assert.True(!value.Contains("\n") && value.Contains("to be spent, the assault ships") && value.Contains("No. 3"), value);
        Assert.True(IniText.AsGameReads("Description=one; two") == "Description=one", "(the game's rule: up to the first mark)");
        // Three slashes and more: no '//' left (one Replace left "a/ //b").
        foreach (string slashes in new[] { "a///b", "a////b", "http:///x", "/////" })
            Assert.True(!IniText.Value(slashes).Contains("//") && IniText.AsGameReads("X=" + IniText.Value(slashes)) == "X=" + IniText.Value(slashes),
                $"{slashes}: {IniText.Value(slashes)}");
        Assert.True(IniText.Value("a///b") == "a/ / /b", IniText.Value("a///b"));
        Assert.True(IniText.Name("Local|Defence, Group; 1") == "Local/Defence  Group  1", $"a formation's name, between its '|' and ',': {IniText.Name("Local|Defence, Group; 1")}");
    }

    // A folder for the game's files: none of its comment marks, no comma.
    public static void PathsTheGameCanTake()
    {
        Assert.True(IniText.SafePath(@"C:\Users\Joe\AppData\LocalLow\Triassic Games\Sea Power\DynamicCampaignMod\campaigns\x"), "a usual one");
        Assert.True(!IniText.SafePath(@"C:\Users\Joe;Ann\x") && !IniText.SafePath(@"C:\Users\#1\x") && !IniText.SafePath(@"C:\Users\Smith, J\x")
                    && !IniText.SafePath(@"\\server\share\x"), "not with ; # , or //");
    }
}
