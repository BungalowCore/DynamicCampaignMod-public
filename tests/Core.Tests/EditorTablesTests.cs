using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// ((Campaign editor 1.1, P2b) What the Tables window reads from its host: the war will's numbers as the game has
// them when a campaign gives none (GET /api/warwill), a unit's own price (/api/units "price") and the two limits it checks against
// (/api/vocab "careerSubsCap", "divisionMostOrganisation"). Each is the game's own, read at run time, never a copy.
internal static class EditorTablesTests
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Shipped => Path.Combine(Repo, "mod", "dynamic_campaigns");

    private static EditorApi Api(IReadOnlyList<EditorUnit> units = null)
    {
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = Shipped, WriteShipped = false, HeightmapPath = TestPaths.Heightmap, ModFolder = Path.Combine(Repo, "mod"),
            WorldFolder = Path.Combine(Repo, "mod", "editor", "world"), Port = 8773, HostKind = "dev", Units = () => units, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static EditorResponse Get(EditorApi api, string path) =>
        api.Handle("GET", path, null, new Dictionary<string, string> { ["Host"] = "localhost:8773" }, null);

    private static JToken Body(EditorResponse r) => EditorJson.Parse(Encoding.UTF8.GetString(r.Bytes));

    // Every number of the "warWill" block the loader reads, named in plain words, with the value an empty block loads to; the meter's top.
    public static void TheWarWillNumbersAreTheGamesOwn()
    {
        EditorResponse r = Get(Api(), "/api/warwill");
        Assert.True(r.Status == 200, $"answered: {r.Status}");
        JToken answer = Body(r);
        Assert.True((double)answer["most"] == WarWillDefinition.Most, $"the top: {answer["most"]}");
        var numbers = answer["numbers"].ToList();
        var keys = numbers.Select(n => (string)n["key"]).ToList();
        var fields = EditorApi.WarWillFields().Select(f => f.Name).ToList();
        Assert.True(keys.Distinct().Count() == keys.Count && keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(fields.OrderBy(k => k, StringComparer.Ordinal)),
                    $"every field the loader reads, once: {string.Join(", ", fields.Except(keys))} missing, {string.Join(", ", keys.Except(fields))} not read");
        WarWillDefinition empty = JsonConvert.DeserializeObject<WarWillDefinition>("{}");
        foreach (JToken n in numbers)
        {
            string key = (string)n["key"], name = (string)n["name"];
            Assert.True(!string.IsNullOrWhiteSpace(name) && name != key && !name.Any(c => c == '_' || c == '"'), $"{key}: a plain name ({name})");
            if (key == "starts")
            {
                Assert.True((bool)n["bySide"] && n["value"] == null, "\"starts\": one a side, no value of its own");
                continue;
            }
            object want = typeof(WarWillDefinition).GetField(key).GetValue(empty);
            Assert.True((double)n["value"] == Convert.ToDouble(want), $"{key}: {n["value"]}, the game's {want}");
            Assert.True((bool)n["whole"] == (want is int), $"{key}: whole number only for an int field");
        }
        // (The two the loader fills in itself when left out, OnDeserialized: 1.0's 100 and 25.)
        double Value(string key) => (double)numbers.First(n => (string)n["key"] == key)["value"];
        Assert.True(Value("pressureAt") == WarWillDefinition.OldPressureAt && Value("talksAt") == WarWillDefinition.OldTalksAt, "pressure and talks as a block leaving them out loads");
        Assert.True(Get(Api(), "/api/warwill").Status == 200 && Api().Handle("POST", "/api/warwill", null,
            new Dictionary<string, string> { ["Host"] = "localhost:8773", ["X-DCM-Editor"] = "1" }, new byte[0]).Status == 405, "GET only");
    }

    // Every key a shipped campaign writes in its "warWill" block is one the window lists: nothing it holds is hidden.
    public static void TheShippedWarWillKeysAreAllListed()
    {
        var keys = new HashSet<string>(Body(Get(Api(), "/api/warwill"))["numbers"].Select(n => (string)n["key"]));
        int seen = 0;
        foreach (string dir in Directory.GetDirectories(Shipped))
        {
            var campaign = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            foreach (JProperty p in ((JObject)campaign["warWill"] ?? new JObject()).Properties())
            {
                seen++;
                Assert.True(keys.Contains(p.Name), $"{Path.GetFileName(dir)}: \"warWill\" \"{p.Name}\" is not listed");
            }
        }
        Assert.True(seen > 50, $"the shipped blocks were read ({seen})");
    }

    // A unit's own price as the game works it out without a "values" entry; none where the host doesn't know what it is made from.
    public static void AUnitCarriesTheGamesOwnPrice()
    {
        var units = new List<EditorUnit>
        {
            new EditorUnit { id = "usn_dd_spruance", kind = "ship", cost = 3000 },
            new EditorUnit { id = "civ_ms_freighter_a", kind = "ship", cost = 3000 },
            new EditorUnit { id = "usn_p-3c", kind = "air", roles = new List<string> { "MPA", "ASW" }, cost = 0 },
            new EditorUnit { id = "usn_f-14a", kind = "air", roles = new List<string> { "Fighter" }, cost = 1500 },
            new EditorUnit { id = "no_facts", kind = "ship" },
            new EditorUnit { id = "plain", kind = "land" },
        };
        JArray list = (JArray)Body(Get(Api(units), "/api/units"));
        double? Price(int i) => list[i]["price"] == null ? (double?)null : (double)list[i]["price"];
        // (Scoring: the rating ÷ ValueDivisor (20); a merchant MerchantValue; an aircraft rated 0 by its roles, an MPA 2000.)
        Assert.True(Price(0) == 3000 / Scoring.ValueDivisor, $"a ship: its rating ÷ {Scoring.ValueDivisor}: {Price(0)}");
        Assert.True(Price(1) == Scoring.MerchantValue, $"a merchant: {Price(1)}");
        Assert.True(Price(2) == 2000 / Scoring.ValueDivisor, $"an aircraft rated 0: by its roles: {Price(2)}");
        Assert.True(Price(3) == 1500 / Scoring.ValueDivisor, $"an aircraft with a rating: {Price(3)}");
        Assert.True(Price(4) == null && Price(5) == null, "nothing known, no price");
    }

    // The two limits the window checks are the loader's constants.
    public static void TheTablesLimitsAreTheLoadersOwn()
    {
        JToken v = Body(Get(Api(), "/api/vocab"));
        Assert.True((int)v["careerSubsCap"] == CareerStartsDefinition.SubsCap, $"subsMost's top: {v["careerSubsCap"]}");
        Assert.True((double)v["divisionMostOrganisation"] == DivisionTemplateDefinition.MostOrganisation, $"organisation's top: {v["divisionMostOrganisation"]}");
    }
}
