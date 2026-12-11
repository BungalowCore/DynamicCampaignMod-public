using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;

// ((Campaign editor 1.1, P0, the guard harness) Each shipped campaign as the game loads it (CampaignDefinition.Load,
// every default filled in and every derived value worked out) recorded once, so that moving data, texts and rule numbers out of the code into
// JSON is proved to change nothing the game reads. The record (fixtures/golden/<campaign>.definition.txt) is small: a hash per top-level member
// of the definition, and for a long list or dictionary its count and a hash per block of GoldenDump.BlockSize entries, so a failure names the
// member and block that changed. To see what changed, the readable dump of both trees: DUMP_GOLDEN=<folder> writes <campaign>.definition.txt
// there (run on each commit into its own folder, then diff the folders). RECORD_GOLDEN=1 records again, only ever for a change that is meant.
internal static class GoldenDefinitionTests
{
    public const string RecordVariable = "RECORD_GOLDEN", DumpVariable = "DUMP_GOLDEN";

    // The shipped campaigns: every folder of mod/dynamic_campaigns with a campaign.json, by name.
    public static List<string> Shipped() =>
        Directory.GetDirectories(Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("x"))))
            .Where(d => File.Exists(Path.Combine(d, "campaign.json")))
            .Select(Path.GetFileName)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    public static string HowToSee(string filter) =>
        $"to see what changed, run `{DumpVariable}=<folder> dotnet run --project tests/Core.Tests -- {filter}` on the recorded commit and on this one, "
        + $"each into its own folder, and diff the two; {RecordVariable}=1 records again (only for a change that is meant)";

    public static void EveryShippedCampaignLoadsAsRecorded()
    {
        List<string> campaigns = Shipped();
        Assert.True(campaigns.Count == 5, $"(the five shipped campaigns: {string.Join(", ", campaigns)})");
        string dump = Environment.GetEnvironmentVariable(DumpVariable);
        var failures = new List<string>();
        foreach (string id in campaigns)
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            var record = new TextRecord($"golden/{id}.definition", RecordVariable);
            var full = new List<string>();
            foreach (var (name, read) in GoldenDump.Members(typeof(CampaignDefinition)))
            {
                object value;
                try
                {
                    value = read(definition);
                }
                catch (System.Reflection.TargetInvocationException e)
                {
                    value = $"(throws {e.InnerException?.GetType().Name})";
                }
                GoldenDump.Record(name, value, record, full, definition);
            }
            if (!string.IsNullOrEmpty(dump))
                GoldenDump.WriteDump(dump, $"{id}.definition.txt", full);
            List<string> differences = record.Differences();
            if (differences.Count > 0)
                failures.Add($"{id}: {differences.Count} section(s) differ from fixtures/golden/{id}.definition.txt: {string.Join("; ", differences.Take(12))}"
                             + (differences.Count > 12 ? $"; and {differences.Count - 12} more" : ""));
        }
        Assert.True(failures.Count == 0, string.Join(" | ", failures) + $" ({HowToSee("GoldenDefinition")})");
    }
}
