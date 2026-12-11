using System;
using System.IO;
using System.Linq;
using System.Reflection;

// ((Rework Q1.2) Out of TestRunner.cs: the asserts and the paths, shared with tests/UI.Tests, which links this file and TestWorld.cs.)
internal static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    public static void InRange(double value, double min, double max, string what) =>
        True(value >= min && value <= max, $"{what} = {value:0.##}, expected {min}..{max}");
}

// Paths to the game install and repository, baked in by the csproj.
internal static class TestPaths
{
    private static string Meta(string key) => typeof(TestPaths).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;

    public static string Heightmap => Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original", "terrain", "data", "lowres.raw");
    public static string Campaign(string id) => Path.Combine(Meta("RepoDir"), "mod", "dynamic_campaigns", id, "campaign.json");
    // The game's unit files (vessels/, submarines/, aircraft/ ...).
    public static string Units => Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original");
    // The campaign the tests run on: a frozen copy of East Asia 1985 (0.6.1), so that changing the real campaign
    // (bases, forces, incomes) does not change what the tests expect.
    public static string Fixture => Path.Combine(Meta("RepoDir"), "tests", "Core.Tests", "fixtures", "test_campaign.json");
    // ((Rework F3b) A campaign.json's text for a copy written elsewhere (a temp folder): its "seaRegions", read beside the campaign
    // folders (CampaignDefinition.Load), made the regions file's full path, so the copy still finds it.)
    public static string CampaignForACopy(string id)
    {
        string path = Campaign(id), text = File.ReadAllText(path);
        return System.Text.RegularExpressions.Regex.Replace(text, "\"seaRegions\"\\s*:\\s*\"([^\"]+)\"", m =>
            "\"seaRegions\": " + Newtonsoft.Json.JsonConvert.ToString(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)), m.Groups[1].Value)));
    }
}
