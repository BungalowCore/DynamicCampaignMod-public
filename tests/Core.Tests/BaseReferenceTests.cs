using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

// (1.0: Keflavik looked like a removed base still haunting the battles; it is kept, Reykjavik Airport
// dropped) No ghost bases: every base id a campaign names anywhere is one of that campaign's "bases". Read from the raw campaign.json,
// so a key the typed definition doesn't load is checked too: a force's or squadron's "base", "baseId", "target", "from", "to",
// "crossFrom", "depot", "home", "bases", "port", "supplyFrom" (the invasions, the enemy's landings and distractions, the war plan, the
// fleets, the Career starts' first orders, the land war's reinforcements, the lessons), "outposts", "yards", "yardChoices" and
// "aircraftYards" (comma-separated lists), and seal_spots.json's keys. Under the land war's "rail" the nodes are named instead: a link's
// two ends and a crossing's "a" and "b" (and any "from"/"to" there) are rail nodes, a node's "baseId" a base.
internal static class BaseReferenceTests
{
    // Keys whose string values (or arrays of strings) are base ids.
    private static readonly HashSet<string> BaseKeys = new HashSet<string>(StringComparer.Ordinal)
        { "base", "baseId", "target", "from", "to", "crossFrom", "depot", "home", "bases", "port", "supplyFrom" };

    // Objects whose every property holds base ids: arrays (outposts) or comma-separated lists (yards).
    private static readonly HashSet<string> BaseMaps = new HashSet<string>(StringComparer.Ordinal)
        { "outposts", "yards", "yardChoices", "aircraftYards" };

    // Free text: never ids.
    private static readonly HashSet<string> Prose = new HashSet<string>(StringComparer.Ordinal) { "texts", "story", "labels", "mapNames", "description" };

    private static string CampaignsFolder => Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")));

    public static void EveryBaseNamedIsACampaignBase()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();
        string[] folders = Directory.GetDirectories(CampaignsFolder).Where(d => File.Exists(Path.Combine(d, "campaign.json"))).OrderBy(d => d, StringComparer.Ordinal).ToArray();
        Assert.True(folders.Length >= 5, $"the campaigns ({folders.Length})");
        foreach (string folder in folders)
        {
            string name = Path.GetFileName(folder);
            JObject campaign = JObject.Parse(File.ReadAllText(Path.Combine(folder, "campaign.json")));
            var bases = new HashSet<string>(((campaign["bases"] as JArray) ?? new JArray()).Select(b => (string)b["id"]), StringComparer.Ordinal);
            var nodes = new HashSet<string>((campaign.SelectToken("landWar.rail.nodes") as JArray ?? new JArray()).Select(n => (string)n["id"]), StringComparer.Ordinal);
            int refs = 0;

            void Check(string value, bool railNode, string path)
            {
                refs++;
                if (railNode ? !nodes.Contains(value) : !bases.Contains(value))
                    problems.Add($"{name}: {path} names \"{value}\", no {(railNode ? "rail node" : "base")}");
            }

            void Walk(JToken token, bool underRail)
            {
                switch (token)
                {
                    case JObject obj:
                        foreach (JProperty p in obj.Properties())
                        {
                            if (Prose.Contains(p.Name))
                                continue;
                            bool rail = underRail || p.Name == "rail";
                            if (BaseMaps.Contains(p.Name) && p.Value is JObject map)
                            {
                                seen.Add(p.Name);
                                foreach (JProperty entry in map.Properties())
                                    foreach (string id in Strings(entry.Value).SelectMany(s => s.Split(',')).Select(s => s.Trim()).Where(s => s.Length > 0))
                                        Check(id, false, $"{p.Path}.{entry.Name}");
                                continue;
                            }
                            // (Inside the land war's rail: a node's "baseId" is a base, every other reference a node.)
                            if (rail && (p.Name is "links" or "a" or "b" or "from" or "to"))
                            {
                                seen.Add("rail " + p.Name);
                                foreach (string id in Strings(p.Value, deep: true))
                                    Check(id, true, p.Path);
                                continue;
                            }
                            // (The top-level "bases" is the list itself, its entries' "port" and "supplyFrom" checked inside.)
                            if (BaseKeys.Contains(p.Name) && !(p.Name == "bases" && ReferenceEquals(p.Parent, campaign)))
                            {
                                List<string> ids = Strings(p.Value).ToList();
                                if (ids.Count > 0)
                                    seen.Add(p.Name);
                                foreach (string id in ids)
                                    Check(id, false, p.Path);
                            }
                            Walk(p.Value, rail);
                        }
                        break;
                    case JArray array:
                        foreach (JToken item in array)
                            if (item is JObject || item is JArray)
                                Walk(item, underRail);
                        break;
                }
            }

            Walk(campaign, false);
            string seals = Path.Combine(folder, "seal_spots.json");
            if (File.Exists(seals))
                foreach (JProperty spot in JObject.Parse(File.ReadAllText(seals)).Properties())
                {
                    seen.Add("seal_spots");
                    Check(spot.Name, false, "seal_spots.json");
                }
            Assert.True(bases.Count == 0 || refs > bases.Count, $"{name}: {refs} references checked for {bases.Count} bases");
        }
        Assert.True(problems.Count == 0, $"{problems.Count} ghost references: {string.Join("; ", problems.Take(20))}");
        // (Not vacuous: each kind of reference was met somewhere.)
        // ((1.0.4) No "to" any more: the reinforcement schedules that named their ports went with the standard production; one written again
        // is still checked above.)
        string[] expected = { "base", "baseId", "target", "from", "crossFrom", "depot", "home", "bases", "port", "supplyFrom", "outposts", "yards", "yardChoices",
                              "aircraftYards", "seal_spots", "rail links", "rail a", "rail b" };
        Assert.True(expected.All(seen.Contains), "kinds of reference never met: " + string.Join(", ", expected.Where(k => !seen.Contains(k))));
    }

    // The strings of a value: itself, or an array's strings (deep: arrays of arrays too, as the rail's links).
    private static IEnumerable<string> Strings(JToken value, bool deep = false)
    {
        if (value.Type == JTokenType.String)
            yield return (string)value;
        else if (value is JArray array)
            foreach (JToken item in array)
            {
                if (item.Type == JTokenType.String)
                    yield return (string)item;
                else if (deep && item is JArray)
                    foreach (string inner in Strings(item, true))
                        yield return inner;
            }
    }
}
