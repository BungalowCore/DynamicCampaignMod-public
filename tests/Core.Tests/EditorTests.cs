using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Campaign editor on the globe) The contract between the editor's page and its host, answered by
// Core's EditorApi: the campaigns' list, a campaign, the land and sectors as LandMap and SectorMap have them, the check in the loader's own
// words, a save that bakes again only what changed, the house style written twice to the same bytes, the host's refusals, the shipped
// campaigns read-only in the game; and the bakes' code hashes pinned to their sources (the mod has none at run time).
internal static class EditorTests
{
    private const int Port = 8773;
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Shipped => Path.Combine(Repo, "mod", "dynamic_campaigns");
    private const string Tutorial = "black_sea_1985_tutorial";

    private static EditorApi Api(string shipped, string player, bool writeShipped, string page = null, IReadOnlyList<EditorUnit> units = null)
    {
        // (A copy outside the mod's folder takes its commanders from the mod's, as TestWorld sets it.)
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = shipped, PlayerRoot = player, WriteShipped = writeShipped, HeightmapPath = TestPaths.Heightmap,
            WorldFolder = Path.Combine(Repo, "mod", "editor", "world"), PageFolder = page, Port = Port, HostKind = "dev",
            Units = () => units, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static Dictionary<string, string> Headers(bool post = false, string host = "localhost:8773", string origin = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = host };
        if (post)
            headers["X-DCM-Editor"] = "1";
        if (origin != null)
            headers["Origin"] = origin;
        return headers;
    }

    private static EditorResponse Get(EditorApi api, string path, string query = null) => api.Handle("GET", path, query, Headers(), null);

    private static EditorResponse Post(EditorApi api, string path, string query, string body) =>
        api.Handle("POST", path, query, Headers(post: true), Encoding.UTF8.GetBytes(body));

    // (Dates kept as the text they are, as the page reads them.)
    private static JToken Body(EditorResponse r) => EditorJson.Parse(Encoding.UTF8.GetString(r.Bytes));

    private static string Scratch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dcm-tests", "editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CopyCampaign(string from, string root, string folder)
    {
        Directory.CreateDirectory(Path.Combine(root, folder));
        foreach (string file in Directory.GetFiles(Path.Combine(Shipped, from)))
            File.Copy(file, Path.Combine(root, folder, Path.GetFileName(file)));
        string regions = EditorJson.Parse(File.ReadAllText(Path.Combine(root, folder, "campaign.json")))["seaRegions"]?.ToString();
        if (regions != null && !File.Exists(Path.Combine(root, regions)))
            File.Copy(Path.Combine(Shipped, regions), Path.Combine(root, regions));
    }

    private static void Delete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- The bakes' code ----

    // (The mod can't hash sources it doesn't have: the hashes a bake made in the game carries are constants, which must be the sources'.)
    public static void TheBakesCodeHashesArePinnedToTheirSources()
    {
        string land = LandMap.ToolHashOf(Repo);
        Assert.True(land == LandMap.BakerHash, $"LandMap.BakerHash is {LandMap.BakerHash}, the bake's sources hash to {land}: put that in LandMap.cs and bake the shipped campaigns again (tools/LandBake)");
        string sectors = SectorMap.ToolHashOf(Path.Combine(Repo, "src", "Core", "Sim", "SectorMap.cs"));
        Assert.True(sectors == EditorApi.SectorBakerHash, $"EditorApi.SectorBakerHash is {EditorApi.SectorBakerHash}, SectorMap.cs hashes to {sectors}: put that in EditorCampaigns.cs");
    }

    // ---- Reading ----

    // The list: the shipped campaigns first, each loading, then the player's; a player's campaign that doesn't load listed with the loader's words.
    public static void TheListGivesTheShippedCampaignsFirst()
    {
        string player = Scratch();
        try
        {
            Directory.CreateDirectory(Path.Combine(player, "fixture"));
            File.Copy(TestPaths.Fixture, Path.Combine(player, "fixture", "campaign.json"));
            Directory.CreateDirectory(Path.Combine(player, "broken"));
            File.WriteAllText(Path.Combine(player, "broken", "campaign.json"), "{ \"name\": \"Broken\" }");
            JArray list = (JArray)Body(Get(Api(Shipped, player, false), "/api/campaigns"));
            var shipped = Directory.GetDirectories(Shipped).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToList();
            Assert.True(list.Take(shipped.Count).Select(c => (string)c["folder"]).SequenceEqual(shipped), "the shipped campaigns first, by folder");
            Assert.True(list.Take(shipped.Count).All(c => (bool)c["loads"] && !(bool)c["mine"] && ((string)c["start"]).Length == 20), $"each loads, none the player's, a start: {list}");
            JToken fixture = list.First(c => (string)c["folder"] == "fixture"), broken = list.First(c => (string)c["folder"] == "broken");
            Assert.True((bool)fixture["mine"] && (bool)fixture["loads"], "the player's fixture: mine, loads");
            Assert.True((bool)broken["mine"] && !(bool)broken["loads"] && (string)broken["name"] == "Broken" && ((string)broken["error"]).Length > 0, $"a broken one: listed with its error ({broken["error"]})");
        }
        finally
        {
            Delete(player);
        }
    }

    // One campaign: its file's text as on disk, its sea regions and the campaigns sharing them.
    public static void ACampaignComesWithItsRegions()
    {
        JToken answer = Body(Get(Api(Shipped, null, false), "/api/campaign", "folder=east_asia_1985"));
        Assert.True((string)answer["json"] == File.ReadAllText(TestPaths.Campaign("east_asia_1985")), "the file's text as it is");
        Assert.True((string)answer["regionsFile"] == "sea_regions_pacific.json" && answer["regions"]?["regions"] is JArray, "its regions file and regions");
        Assert.True(answer["sharedWith"].Select(t => (string)t).Contains("pacific_1985_red_tide") && !(bool)answer["mine"], "shared with Red Tide; not the player's");
        Assert.True(Get(Api(Shipped, null, false), "/api/campaign", "folder=no_such").Status == 404, "an unknown folder: 404");
    }

    // The land and sectors answers say what LandMap and SectorMap say: the same cells in the same order, the same raster, the start owners
    // LandFronts gives; a campaign with neither says so.
    public static void LandAndSectorsAgreeWithTheMaps()
    {
        AgreesWithTheMaps(Tutorial);

        string player = Scratch();
        try
        {
            Directory.CreateDirectory(Path.Combine(player, "fixture"));
            File.Copy(TestPaths.Fixture, Path.Combine(player, "fixture", "campaign.json"));
            EditorApi mine = Api(Shipped, player, false);
            Assert.True((bool)Body(Get(mine, "/api/land", "folder=fixture"))["none"] && (bool)Body(Get(mine, "/api/sectors", "folder=fixture"))["none"], "the fixture: no land, no sectors");
        }
        finally
        {
            Delete(player);
        }
    }

    // A theatre past 180° (the Pacific's raster columns run past 7200): the same, and every centre, border, label and line
    // in the campaign's own continuous longitudes, inside its window.
    public static void LandAndSectorsPastTheDatelineLieInTheirWindow() => AgreesWithTheMaps("pacific_1985_red_tide");

    private static void AgreesWithTheMaps(string folder)
    {
        EditorApi api = Api(Shipped, null, false);
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        // (The start owners without the painted cells, as the answer gives them: the page lays those over them.)
        if (definition.landWar != null)
            definition.landWar.startCells = new Dictionary<string, string>();
        LandMap map = LandMap.Load(Path.GetDirectoryName(TestPaths.Campaign(folder)));
        JToken land = Body(Get(api, "/api/land", "folder=" + folder));
        GeoBounds b = definition.bounds;
        bool Inside(double lon) => lon >= b.lonMin - 1 && lon <= b.lonMax + 1;
        List<double> Lons(IEnumerable<JToken> flat) => flat.Select((t, i) => (t, i)).Where(p => p.i % 2 == 1).Select(p => (double)p.t).ToList();
        Assert.True(Lons(land["cells"]["centres"]).All(Inside), $"{folder}: every cell centre within {b.lonMin}..{b.lonMax} (continuous)");
        Assert.True(land["borders"].All(line => Lons(line).All(Inside)), $"{folder}: every border point within the window");
        JToken cells = land["cells"];
        Assert.True(cells["ids"].Select(t => (string)t).SequenceEqual(map.Cells.Select(c => c.Id)), "the cells' ids in LandMap's order");
        Assert.True(cells["q"].Select(t => (int)t).SequenceEqual(map.Cells.Select(c => c.Q)) && cells["coast"].Select(t => (int)t == 1).SequenceEqual(map.Cells.Select(c => c.Coast)), "their hexes and coasts");
        var countries = land["countries"].Select(t => (string)t).ToList();
        Assert.True(cells["country"].Select(t => countries[(int)t]).SequenceEqual(map.Cells.Select(c => c.Country)), "their countries");
        Assert.True(cells["neighbours"].Select(n => string.Join(",", n.Select(t => (int)t))).SequenceEqual(map.Cells.Select(c => string.Join(",", c.Neighbours.Select(x => x.Index)))), "their neighbours");
        var state = new CampaignState { Definition = definition };
        state.Fronts.Started = true;
        var fronts = new LandFronts(state, map);
        Assert.True(cells["owner"].Select(t => (string)t).SequenceEqual(map.Cells.Select(c => fronts.StartOwnerOf(c) ?? "")), "the start owners LandFronts gives");
        Assert.True(cells["owner"].Any(t => (string)t == "blue") && cells["owner"].Any(t => (string)t == "red"), "both sides own land at the start");
        JToken window = land["window"];
        Assert.True((int)window["rows"] == map.Rows && (int)window["cols"] == map.Cols && (int)window["row0"] == map.Row0 && (int)window["col0"] == map.Col0, "the raster's window");
        byte[] raster = Convert.FromBase64String((string)land["raster"]);
        Assert.True(raster.Length == 2 * map.Rows * map.Cols, "16 bits a pixel");
        int wrong = 0;
        for (int row = 0; row < map.Rows; row++)
            for (int col = 0; col < map.Cols; col++)
                if (raster[2 * (row * map.Cols + col)] + 256 * raster[2 * (row * map.Cols + col) + 1] != map.RasterValue(row, col))
                    wrong++;
        Assert.True(wrong == 0, $"{wrong} pixels unlike LandMap's");
        Assert.True(!(bool)land["stale"] && (string)land["hash"] == map.CampaignHash, "current, with the bake's hash");
        Assert.True(land["borders"].Count() == map.Borders.Count, "the country borders");

        SectorMap sectors = SectorMap.Load(Path.GetDirectoryName(TestPaths.Campaign(folder)));
        JToken sea = Body(Get(api, "/api/sectors", "folder=" + folder));
        Assert.True(sea["sectors"].Select(s => (string)s["id"]).SequenceEqual(sectors.SectorIds), "the sectors in the bake's order");
        Assert.True(sea["sectors"].Select(s => (string)s["name"]).SequenceEqual(sectors.SectorIds.Select(id => definition.sectors.First(s => s.id == id).name)), "with campaign.json's names");
        Assert.True(Convert.FromBase64String((string)sea["raster"]).SequenceEqual(sectors.Raster), "the same raster");
        Assert.True(sea["lines"].Count() == SectorMap.BordersOf(sectors).All.Count && (int)sea["window"]["cols"] == sectors.Cols, "the same lines and window");
        Assert.True(sea["sectors"].All(s => Inside((double)s["lon"])), $"{folder}: every sector label within the window");
        Assert.True(sea["lines"].All(line => Lons(line).All(Inside)), $"{folder}: every sector line within the window");
    }

    // ---- Check ----

    // A broken campaign refused with exactly what the loader says; bad JSON too; a unit the game lacks stops it as the game's start does.
    public static void TheCheckRefusesWithTheLoadersOwnWords()
    {
        string player = Scratch();
        try
        {
            Directory.CreateDirectory(Path.Combine(player, "fixture"));
            File.Copy(TestPaths.Fixture, Path.Combine(player, "fixture", "campaign.json"));
            string text = File.ReadAllText(TestPaths.Fixture);
            var obj = EditorJson.Parse(text);
            obj["bases"][0]["side"] = "green";
            string broken = obj.ToString();
            string said = null;
            try
            {
                CampaignDefinition.FromText(broken, Path.Combine(player, "fixture", "campaign.json"));
            }
            catch (InvalidDataException e)
            {
                said = e.Message;
            }
            Assert.True(said != null && said.Contains("green"), "the loader refuses an unknown side");
            EditorApi api = Api(Shipped, player, false);
            JToken answer = Body(Post(api, "/api/check", "folder=fixture", broken));
            Assert.True(!(bool)answer["ok"] && (string)answer["errors"][0]["text"] == said, $"the check says the loader's words: {answer["errors"]}");
            JToken bad = Body(Post(api, "/api/check", "folder=fixture", "{ \"name\": "));
            Assert.True(!(bool)bad["ok"] && bad["errors"].Count() == 1, "bad JSON: refused");
            JToken good = Body(Post(api, "/api/check", "folder=fixture", text));
            Assert.True((bool)good["ok"] && good["warnings"].Any(w => ((string)w["text"]).Contains("no unit list")), $"the fixture passes, its units unchecked without a list: {good}");
            var units = new List<EditorUnit> { new EditorUnit { id = "nothing_at_all", kind = "ship" } };
            JToken unknown = Body(Post(Api(Shipped, player, false, units: units), "/api/check", "folder=fixture", text));
            Assert.True(!(bool)unknown["ok"] && unknown["errors"].Any(e => ((string)e["text"]).StartsWith("This game has no")), $"units the game lacks: refused as at the start ({unknown["errors"]})");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- Save ----

    // In a scratch copy of the tutorial: saved unchanged, nothing baked; a base moved, the land baked again (no longer stale, the sectors
    // left as they were), the old file kept as campaign.json.bak; saved again unchanged, nothing baked.
    public static void ASaveBakesOnlyWhatChanged()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, "tutorial");
            string dir = Path.Combine(player, "tutorial"), file = Path.Combine(dir, "campaign.json");
            EditorApi api = Api(Shipped, player, false);
            JToken first = Body(Post(api, "/api/save", "folder=tutorial", File.ReadAllText(file)));
            Assert.True((bool)first["ok"] && !(bool)first["baked"]["land"] && !(bool)first["baked"]["sectors"], $"unchanged: nothing baked ({first})");
            DateTime sectorsWritten = File.GetLastWriteTimeUtc(Path.Combine(dir, SectorMap.File));
            var obj = (JObject)EditorJson.Parse(File.ReadAllText(file));
            JToken moved = obj["bases"].First(b => (string)b["kind"] != "AirBase");
            moved["lat"] = (decimal)moved["lat"] + 0.05m;
            string text = EditorJson.HouseStyle(obj);
            Assert.True(LandMap.Load(dir).CampaignHash != LandMap.CampaignInputsHash(CampaignDefinition.FromText(text, file)), "the move makes the land bake stale");
            JToken second = Body(Post(api, "/api/save", "folder=tutorial", text));
            Assert.True((bool)second["ok"] && (bool)second["baked"]["land"] && !(bool)second["baked"]["sectors"], $"a base moved: the land baked again, not the sectors ({second})");
            Assert.True(!second["warnings"].Any(w => ((string)w["text"]).Contains("saving makes")), "no stale note left once baked");
            CampaignDefinition saved = CampaignDefinition.Load(file);
            LandMap land = LandMap.Load(dir);
            Assert.True(land.CampaignHash == LandMap.CampaignInputsHash(saved) && land.ToolHash == LandMap.BakerHash, "the land bake current again");
            Assert.True(saved.Base((string)moved["id"]).lat == (double)(decimal)moved["lat"], "the base where it was moved to");
            Assert.True(File.Exists(file + ".bak") && File.GetLastWriteTimeUtc(Path.Combine(dir, SectorMap.File)) == sectorsWritten, "the old file kept; sectors.bin untouched");
            Assert.True(!Directory.GetDirectories(dir).Any() && !File.Exists(file + ".tmp"), "no temporary file or folder left");
            JToken third = Body(Post(api, "/api/save", "folder=tutorial", File.ReadAllText(file)));
            Assert.True((bool)third["ok"] && !(bool)third["baked"]["land"] && !(bool)third["baked"]["sectors"], "saved again unchanged: nothing baked");
            // (A campaign the loader refuses: nothing written.)
            string before = File.ReadAllText(file);
            obj["bases"][0]["side"] = "green";
            JToken refused = Body(Post(api, "/api/save", "folder=tutorial", EditorJson.HouseStyle(obj)));
            Assert.True(!(bool)refused["ok"] && File.ReadAllText(file) == before, "refused: the file as it was");
        }
        finally
        {
            Delete(player);
        }
    }

    // (The bake texts tell a player to save the campaign in the editor: LandMap.BakeAgain.) A land raster and a sectors.bin cut short behind
    // current headers: the check sees nothing stale, the save bakes both again and they load.
    public static void ASaveBakesAgainWhatDoesNotLoad()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, "tutorial");
            string dir = Path.Combine(player, "tutorial"), file = Path.Combine(dir, "campaign.json");
            foreach (string cut in new[] { LandMap.RasterFile, SectorMap.File })
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(dir, cut));
                File.WriteAllBytes(Path.Combine(dir, cut), bytes.Take(bytes.Length * 2 / 3).ToArray());
            }
            EditorApi api = Api(Shipped, player, false);
            JToken check = Body(Post(api, "/api/check", "folder=tutorial", File.ReadAllText(file)));
            Assert.True((bool)check["ok"] && !check["warnings"].Any(w => ((string)w["text"]).Contains("saving makes")), $"the headers current: nothing stale to the check ({check})");
            bool loads = true;
            try { LandMap.Load(dir); } catch (InvalidDataException) { loads = false; }
            Assert.True(!loads, "the land raster cut short doesn't load");
            JToken saved = Body(Post(api, "/api/save", "folder=tutorial", File.ReadAllText(file)));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["land"] && (bool)saved["baked"]["sectors"], $"both baked again ({saved})");
            Assert.True(LandMap.Load(dir).BordersNote == null && SectorMap.Load(dir).SectorIds.Length > 0, "and they load");
            Assert.True(LandMap.BakeAgain.Contains("Campaign Editor") && !LandMap.BakeAgain.Contains("tools/"), "the texts' advice is a player's");
        }
        finally
        {
            Delete(player);
        }
    }

    // A copy's folder names its id ("mine.<folder>"): one with "campaigns" in it (where the game cuts the generated files' path) or longer than
    // MaxCopyFolder is refused, leaving nothing.
    public static void ACopysFolderMakesASafeId()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(Shipped, player, false);
            foreach (string folder in new[] { "my_campaigns", "Campaigns2", new string('a', EditorApi.MaxCopyFolder + 1) })
            {
                EditorResponse refused = Post(api, "/api/copy", null, "{\"from\": \"" + Tutorial + "\", \"folder\": \"" + folder + "\", \"name\": \"X\"}");
                Assert.True(refused.Status == 400, $"{folder}: refused ({refused.Status} {Encoding.UTF8.GetString(refused.Bytes)})");
            }
            Assert.True(!Directory.EnumerateFileSystemEntries(player).Any(), "nothing left");
            string longest = new string('b', EditorApi.MaxCopyFolder);
            Assert.True(Post(api, "/api/copy", null, "{\"from\": \"" + Tutorial + "\", \"folder\": \"" + longest + "\", \"name\": \"Long\"}").Status == 200, "the longest allowed: copied");
            CampaignDefinition copy = CampaignDefinition.Load(Path.Combine(player, longest, "campaign.json"));
            Assert.True(copy.Id == MyCampaigns.IdPrefix + longest && MyCampaigns.IsMine(copy), "its id the player's");
            Assert.True(!MyCampaigns.IsMine(CampaignDefinition.Load(Path.Combine(Shipped, Tutorial, "campaign.json"))), "a shipped campaign isn't");
        }
        finally
        {
            Delete(player);
        }
    }

    // The player's campaigns as the Campaign menu lists them (MyCampaigns.Files): each folder with a campaign.json, by name; a folder without
    // one or with a name the editor can't give passed over; no folder at all, none. Under the game's user folder, never with "campaigns".
    public static void ThePlayersCampaignsAreListed()
    {
        string user = Scratch();
        try
        {
            string root = MyCampaigns.Root(user);
            Assert.True(MyCampaigns.Files(root).Count == 0, "no folder yet: none");
            Assert.True(root.StartsWith(user) && root.IndexOf("campaigns", StringComparison.OrdinalIgnoreCase) < 0, $"under the user folder, no \"campaigns\": {root}");
            foreach (string folder in new[] { "zulu", "alpha", "empty", "bad name" })
            {
                Directory.CreateDirectory(Path.Combine(root, folder));
                if (folder != "empty")
                    File.WriteAllText(Path.Combine(root, folder, "campaign.json"), "{}");
            }
            List<string> files = MyCampaigns.Files(root);
            Assert.True(files.Select(f => Path.GetFileName(Path.GetDirectoryName(f))).SequenceEqual(new[] { "alpha", "zulu" }), "alpha and zulu, in order: " + string.Join(", ", files));
            Assert.True(files.All(f => Path.GetFileName(f) == "campaign.json" && File.Exists(f)), "their campaign.json files");
        }
        finally
        {
            Delete(user);
        }
    }

    // ---- The house style ----

    // Each shipped campaign.json written once and again: the same bytes the second time, the same values as the file, every number's text kept,
    // the campaign loading to the same bake inputs.
    public static void TheHouseStyleIsStable()
    {
        foreach (string dir in Directory.GetDirectories(Shipped))
        {
            string path = Path.Combine(dir, "campaign.json"), text = File.ReadAllText(path);
            JToken parsed = EditorJson.Parse(text);
            string once = EditorJson.HouseStyle(parsed), twice = EditorJson.HouseStyle(EditorJson.Parse(once));
            Assert.True(once == twice, $"{Path.GetFileName(dir)}: written twice, not the same text");
            Assert.True(JToken.DeepEquals(parsed, EditorJson.Parse(once)), $"{Path.GetFileName(dir)}: the values changed");
            CampaignDefinition a = CampaignDefinition.FromText(text, path), b = CampaignDefinition.FromText(once, path);
            Assert.True(LandMap.CampaignInputsHash(a) == LandMap.CampaignInputsHash(b) && SectorMap.InputsHash(a) == SectorMap.InputsHash(b), $"{Path.GetFileName(dir)}: other bake inputs");
            Assert.True(once.Split('\n').Count(l => l.StartsWith("  \"", StringComparison.Ordinal)) == ((JObject)parsed).Count, $"{Path.GetFileName(dir)}: each top-level key on a line of its own");
            Assert.True(EditorJson.HouseStyle(parsed, "\r\n") == once.Replace("\n", "\r\n"), "the file's line ends kept");
        }
        string numbers = EditorJson.HouseStyle(EditorJson.Parse("{\"a\": 0.1, \"b\": 139.4500, \"c\": 5, \"d\": -47.0, \"f\": [{\"x\": 1}, {\"x\": 2}], \"g\": \"1985-06-01T00:00:00Z\"}"));
        Assert.True(numbers.Contains("\"a\": 0.1,") && numbers.Contains("\"b\": 139.4500,") && numbers.Contains("\"c\": 5,") && numbers.Contains("\"d\": -47.0,"), $"numbers as written: {numbers}");
        Assert.True(EditorJson.HouseStyle(EditorJson.Parse("{\"e\": 1e30}")).Contains("\"e\": 1E+30") && numbers.Contains("    { \"x\": 1 },\n    { \"x\": 2 }\n") && numbers.Contains("\"g\": \"1985-06-01T00:00:00Z\""), $"a list of objects one a line, a date kept: {numbers}");
    }

    // ---- The host's rules ----

    public static void TheHostRefusesWhatIsNotItsOwnPage()
    {
        string player = Scratch(), page = Scratch();
        try
        {
            File.WriteAllText(Path.Combine(page, "index.html"), "<!doctype html>");
            File.WriteAllText(Path.Combine(player, "secret.txt"), "no");
            EditorApi api = Api(Shipped, player, false, page);
            Assert.True(api.Handle("GET", "/api/info", null, Headers(host: "evil.example:8773"), null).Status == 403, "another Host: refused");
            Assert.True(api.Handle("GET", "/api/info", null, Headers(host: "localhost:9999"), null).Status == 403, "another port: refused");
            Assert.True(api.Handle("GET", "/api/info", null, Headers(host: "127.0.0.1:8773"), null).Status == 200, "127.0.0.1: answered");
            Assert.True(api.Handle("GET", "/api/info", null, new Dictionary<string, string>(), null).Status == 403, "no Host: refused");
            JToken info = Body(Get(api, "/api/info"));
            Assert.True((int)info["version"] == 1 && (string)info["host"] == "dev" && !(bool)info["writeShipped"], $"info: {info}");
            string text = File.ReadAllText(TestPaths.Fixture);
            Assert.True(api.Handle("POST", "/api/check", "folder=" + Tutorial, Headers(), Encoding.UTF8.GetBytes(text)).Status == 403, "a POST without X-DCM-Editor: refused");
            Assert.True(api.Handle("POST", "/api/check", "folder=" + Tutorial, Headers(post: true, origin: "https://evil.example"), Encoding.UTF8.GetBytes(text)).Status == 403, "another Origin: refused");
            Assert.True(api.Handle("POST", "/api/check", "folder=" + Tutorial, Headers(post: true, origin: "http://localhost:8773"), Encoding.UTF8.GetBytes(text)).Status == 200, "its own Origin: answered");
            foreach (string folder in new[] { "..", "../" + Tutorial, "a/b", "a\\b", "x..y", "", "%2e%2e" })
                Assert.True(Get(api, "/api/campaign", "folder=" + Uri.EscapeDataString(folder)).Status == 400, $"folder \"{folder}\": refused");
            Assert.True(Encoding.UTF8.GetString(Get(api, "/").Bytes) == "<!doctype html>" && Get(api, "/").Headers["Cache-Control"] == "no-store", "the page's index, not cached");
            Assert.True(Get(api, "/../" + Path.GetFileName(player) + "/secret.txt").Status == 404 && Get(api, "/%2e%2e/secret.txt").Status == 404, "nothing outside the page's folder");
            EditorResponse heights = Get(api, "/api/heightmap");
            using (heights.Stream)
                Assert.True(heights.Stream != null && heights.Stream.Length == 7200L * 3600 * 2 && heights.Bytes.Length == 0, "the heightmap streamed, not read into memory");
        }
        finally
        {
            Delete(player);
            Delete(page);
        }
    }

    // The game's host (writeShipped false): a shipped campaign can't be saved, a copy under the player's can, with an id and regions file of its own.
    public static void AShippedCampaignIsReadOnlyInTheGame()
    {
        string player = Scratch(), shipped = Scratch();
        try
        {
            CopyCampaign(Tutorial, shipped, Tutorial);
            EditorApi api = Api(shipped, player, false);
            string text = File.ReadAllText(Path.Combine(shipped, Tutorial, "campaign.json"));
            Assert.True(Post(api, "/api/save", "folder=" + Tutorial, text).Status == 403, "a shipped campaign: not saved");
            Assert.True(File.ReadAllText(Path.Combine(shipped, Tutorial, "campaign.json")) == text, "and not touched");
            EditorResponse copy = Post(api, "/api/copy", null, "{\"from\": \"" + Tutorial + "\", \"folder\": \"my_black_sea\", \"name\": \"My Black Sea\"}");
            Assert.True(copy.Status == 200 && (string)Body(copy)["folder"] == "my_black_sea", $"copied: {Encoding.UTF8.GetString(copy.Bytes)}");
            CampaignDefinition mine = CampaignDefinition.Load(Path.Combine(player, "my_black_sea", "campaign.json"));
            Assert.True(mine.name == "My Black Sea" && mine.Id == "mine.my_black_sea" && mine.seaRegions == "sea_regions_my_black_sea.json", "its own name, id and regions file");
            Assert.True(LandMap.Load(Path.Combine(player, "my_black_sea")).CampaignHash == LandMap.CampaignInputsHash(mine), "its bake copied, still current");
            Assert.True(Post(api, "/api/copy", null, "{\"from\": \"" + Tutorial + "\", \"folder\": \"my_black_sea\", \"name\": \"Again\"}").Status == 409, "the same folder again: refused");
            Assert.True(Post(api, "/api/copy", null, "{\"from\": \"" + Tutorial + "\", \"folder\": \"../out\", \"name\": \"Out\"}").Status == 400, "a folder out of the root: refused");
            JToken saved = Body(Post(api, "/api/save", "folder=my_black_sea", File.ReadAllText(Path.Combine(player, "my_black_sea", "campaign.json"))));
            Assert.True((bool)saved["ok"] && !(bool)saved["baked"]["land"], $"the copy saves: {saved}");
            JToken list = Body(Get(api, "/api/campaigns"));
            Assert.True(list.Any(c => (string)c["folder"] == "my_black_sea" && (bool)c["mine"]), "the copy listed as the player's");
        }
        finally
        {
            Delete(player);
            Delete(shipped);
        }
    }

    // ---- Follow-up fixes ----

    // The unit check by the exact name, as the game's UnitCatalog looks names up: a name differing in case, or with a space after it, is
    // refused as the game's start refuses it.
    public static void TheUnitCheckTakesNamesExactly()
    {
        string player = Scratch();
        try
        {
            Directory.CreateDirectory(Path.Combine(player, "fixture"));
            string file = Path.Combine(player, "fixture", "campaign.json");
            File.Copy(TestPaths.Fixture, file);
            string text = File.ReadAllText(file);
            CampaignDefinition definition = CampaignDefinition.Load(file);
            List<string> names = definition.forces.Where(f => f.type != ForceType.Ground).SelectMany(f => f.units).Select(s => ForceDefinition.ParseUnit(s).Unit)
                .Concat(definition.catalogue.Where(c => !c.ground).Select(c => c.unit))
                .Concat(definition.convoys?.escorts?.Values ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            List<EditorUnit> Units(Func<string, string> each) => names.Select(n => new EditorUnit { id = each(n), kind = "ship" }).ToList();
            JToken exact = Body(Post(Api(Shipped, player, false, units: Units(n => n)), "/api/check", "folder=fixture", text));
            Assert.True(!exact["errors"].Any(), $"every name the host has: no error ({exact["errors"]})");
            string knox = names.First(n => n.StartsWith("usn_ff_knox", StringComparison.Ordinal));
            JToken cased = Body(Post(Api(Shipped, player, false, units: Units(n => n == knox ? n.ToUpperInvariant() : n)), "/api/check", "folder=fixture", text));
            Assert.True(!(bool)cased["ok"] && cased["errors"].Any(e => ((string)e["text"]).Contains(knox)), $"the host's name in another case: refused ({cased["errors"]})");
            var obj = (JObject)EditorJson.Parse(text);
            JToken catalogued = obj["catalogue"]?.FirstOrDefault(c => c["unit"] != null && c["ground"]?.Type != JTokenType.Boolean);
            if (catalogued != null)
            {
                string unit = (string)catalogued["unit"];
                catalogued["unit"] = unit + " ";
                JToken spaced = Body(Post(Api(Shipped, player, false, units: Units(n => n)), "/api/check", "folder=fixture", obj.ToString()));
                Assert.True(!(bool)spaced["ok"] && spaced["errors"].Any(e => ((string)e["text"]).Contains(unit + " ")), $"a catalogue name with a space after it: refused ({spaced["errors"]})");
            }
        }
        finally
        {
            Delete(player);
        }
    }

    // A bake whose header has a string length damaged (ReadString's FormatException): the check calls it damaged, not a 500, and the save
    // bakes it again.
    public static void ADamagedBakeHeaderIsBakedAgain()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, "tutorial");
            string dir = Path.Combine(player, "tutorial"), file = Path.Combine(dir, "campaign.json");
            void Damage(string name, string magic, int version)
            {
                var bytes = new List<byte>(Encoding.ASCII.GetBytes(magic));
                bytes.AddRange(BitConverter.GetBytes(version));
                bytes.AddRange(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });
                File.WriteAllBytes(Path.Combine(dir, name), bytes.ToArray());
            }
            Damage(LandMap.TableFile, "DCMLAND1", LandMap.FormatVersion);
            Damage(SectorMap.File, "DCMSECT1", SectorMap.FormatVersion);
            EditorApi api = Api(Shipped, player, false);
            EditorResponse checkedResponse = Post(api, "/api/check", "folder=tutorial", File.ReadAllText(file));
            JToken check = Body(checkedResponse);
            Assert.True(checkedResponse.Status == 200 && (bool)check["ok"] && check["warnings"].Count(w => ((string)w["text"]).Contains("damaged")) == 2, $"both called damaged ({checkedResponse.Status} {check})");
            JToken saved = Body(Post(api, "/api/save", "folder=tutorial", File.ReadAllText(file)));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["land"] && (bool)saved["baked"]["sectors"], $"both baked again ({saved})");
            Assert.True(LandMap.Load(dir).BordersNote == null && SectorMap.Load(dir).SectorIds.Length > 0, "and they load");
            Assert.True(!Directory.GetFiles(dir, "*.prev").Any(), "no .prev file left");
        }
        finally
        {
            Delete(player);
        }
    }

    // A save whose campaign.json can't be moved into place (held open by another program) after the bakes were made: the old bakes are
    // put back, so the campaign file and its bakes still belong together.
    public static void AFailedSavePutsTheOldBakesBack()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, "tutorial");
            string dir = Path.Combine(player, "tutorial"), file = Path.Combine(dir, "campaign.json");
            var before = new[] { LandMap.TableFile, LandMap.RasterFile, LandBorders.File }.ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(dir, f)));
            string text = File.ReadAllText(file);
            var obj = (JObject)EditorJson.Parse(text);
            JToken moved = obj["bases"].First(b => (string)b["kind"] != "AirBase");
            moved["lat"] = (decimal)moved["lat"] + 0.05m;
            EditorResponse answer;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                answer = Post(Api(Shipped, player, false), "/api/save", "folder=tutorial", EditorJson.HouseStyle(obj));
            Assert.True(answer.Status == 500, $"the save failed ({answer.Status} {Encoding.UTF8.GetString(answer.Bytes)})");
            Assert.True(File.ReadAllText(file) == text, "campaign.json as it was");
            Assert.True(before.All(p => File.ReadAllBytes(Path.Combine(dir, p.Key)).SequenceEqual(p.Value)), "the land bake as it was");
            Assert.True(!Directory.GetFiles(dir, "*.prev").Any() && !File.Exists(file + ".tmp") && !Directory.GetDirectories(dir).Any(), "nothing left behind");
        }
        finally
        {
            Delete(player);
        }
    }

    // The page's numbers are JSON.stringify's ("78" for "78.0"): a save keeps the file's own text where the value didn't change.
    public static void ASaveKeepsTheFilesNumberText()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, "tutorial");
            string file = Path.Combine(player, "tutorial", "campaign.json");
            EditorApi api = Api(Shipped, player, false);
            Assert.True((bool)Body(Post(api, "/api/save", "folder=tutorial", File.ReadAllText(file)))["ok"], "saved once (house style)");
            string house = File.ReadAllText(file);
            string stripped = System.Text.RegularExpressions.Regex.Replace(house, @"(?<=\d)\.0(?=[,\s\]\}])", "");
            Assert.True(stripped.Length < house.Length, "the test strips some trailing zeros");
            JToken saved = Body(Post(api, "/api/save", "folder=tutorial", stripped));
            Assert.True((bool)saved["ok"] && File.ReadAllText(file) == house, "saved with the zeros dropped: the file's text unchanged");
            var obj = (JObject)EditorJson.Parse(house);
            obj["stars"] = 2;
            JToken changed = Body(Post(api, "/api/save", "folder=tutorial", EditorJson.HouseStyle(obj)));
            Assert.True((bool)changed["ok"] && (int)EditorJson.Parse(File.ReadAllText(file))["stars"] == 2, $"a changed number takes its new value ({changed})");
            JToken fresh = EditorJson.Parse("{\"a\": 78, \"b\": [1, 2.5], \"c\": 3}"), old = EditorJson.Parse("{\"a\": 78.0, \"b\": [1.0, 2.50], \"c\": 4.0}");
            EditorJson.KeepNumberText(fresh, old);
            Assert.True(EditorJson.Compact(fresh) == "{ \"a\": 78.0, \"b\": [1.0, 2.50], \"c\": 3 }", $"same values the old text, others their own: {EditorJson.Compact(fresh)}");
        }
        finally
        {
            Delete(player);
        }
    }

    // A sea regions file the saved campaign wouldn't load with (a fleet naming a region taken away) is refused and the old one kept.
    public static void RegionsTheCampaignCannotLoadAreRefused()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, "tutorial");
            string file = Path.Combine(player, "tutorial", "campaign.json");
            string regionsFile = (string)EditorJson.Parse(File.ReadAllText(file))["seaRegions"], regionsPath = Path.Combine(player, regionsFile);
            string before = File.ReadAllText(regionsPath);
            EditorApi api = Api(Shipped, player, false);
            var regions = (JObject)EditorJson.Parse(before);
            string used = CampaignDefinition.Load(file).fleets.SelectMany(f => f.regions).First();
            var list = (JArray)regions["regions"];
            list.First(r => (string)r["id"] == used).Remove();
            EditorResponse refused = Post(api, "/api/regions", "folder=tutorial", regions.ToString());
            Assert.True(refused.Status == 422, $"a region a fleet uses taken away: refused ({refused.Status} {Encoding.UTF8.GetString(refused.Bytes)})");
            Assert.True(File.ReadAllText(regionsPath) == before && CampaignDefinition.Load(file) != null, "the old file kept; the campaign loads");
            EditorResponse same = Post(api, "/api/regions", "folder=tutorial", before);
            Assert.True(same.Status == 200 && CampaignDefinition.Load(file) != null, $"the same regions: written ({Encoding.UTF8.GetString(same.Bytes)})");
        }
        finally
        {
            Delete(player);
        }
    }

    // Copy: a "seaRegions" leading out of the roots is refused, nothing copied; a folder ending in '.' (which Windows drops) or starting with
    // "mine." is refused.
    public static void ACopyStaysInsideTheRoots()
    {
        string player = Scratch(), outside = Scratch();
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.json"), "{\"regions\": []}");
            Directory.CreateDirectory(Path.Combine(player, "evil"));
            var obj = (JObject)EditorJson.Parse(File.ReadAllText(TestPaths.Fixture));
            obj["seaRegions"] = Path.Combine("..", Path.GetFileName(outside), "secret.json");
            Assert.True(File.Exists(Path.Combine(player, (string)obj["seaRegions"])), "the test's path reaches the file outside");
            File.WriteAllText(Path.Combine(player, "evil", "campaign.json"), obj.ToString());
            EditorApi api = Api(Shipped, player, false);
            EditorResponse copy = Post(api, "/api/copy", null, "{\"from\": \"evil\", \"folder\": \"evil2\", \"name\": \"X\"}");
            Assert.True(copy.Status == 422 && !Directory.Exists(Path.Combine(player, "evil2")) && !File.Exists(Path.Combine(player, "sea_regions_evil2.json")),
                $"a regions path out of the roots: refused, nothing copied ({copy.Status} {Encoding.UTF8.GetString(copy.Bytes)})");
            obj["seaRegions"] = Path.Combine(outside, "secret.json");
            File.WriteAllText(Path.Combine(player, "evil", "campaign.json"), obj.ToString());
            Assert.True(Post(api, "/api/copy", null, "{\"from\": \"evil\", \"folder\": \"evil3\", \"name\": \"X\"}").Status == 422, "an absolute regions path: refused");
            Assert.True(!EditorApi.ValidFolderName("rev_dot.") && EditorApi.ValidFolderName("rev.dot"), "a trailing '.' is no folder name");
            foreach (string folder in new[] { "rev_dot.", "mine.x" })
                Assert.True(Post(api, "/api/copy", null, "{\"from\": \"" + Tutorial + "\", \"folder\": \"" + folder + "\", \"name\": \"X\"}").Status == 400, $"{folder}: refused");
        }
        finally
        {
            Delete(player);
            Delete(outside);
        }
    }

    // A player's campaign goes by "mine.<folder>" whatever its file says (a folder duplicated by hand, a shipped one copied in), in the list,
    // in MyCampaigns.Load and in what a save writes; one whose folder name a shipped campaign also has is listed and opened as
    // "mine.<folder>", never hidden.
    public static void APlayersCampaignIsItsFoldersOwn()
    {
        string player = Scratch();
        try
        {
            CopyCampaign(Tutorial, player, Tutorial);
            string file = Path.Combine(player, Tutorial, "campaign.json");
            Assert.True(MyCampaigns.Load(file).Id == MyCampaigns.IdPrefix + Tutorial && CampaignDefinition.Load(file).Id != MyCampaigns.IdPrefix + Tutorial, "MyCampaigns.Load: the folder's id, not the file's");
            EditorApi api = Api(Shipped, player, false);
            JArray list = (JArray)Body(Get(api, "/api/campaigns"));
            JToken own = list.FirstOrDefault(c => (bool)c["mine"]);
            Assert.True(own != null && (string)own["folder"] == MyCampaigns.IdPrefix + Tutorial && (string)own["id"] == MyCampaigns.IdPrefix + Tutorial, $"listed as mine.<folder>: {own}");
            Assert.True(list.Count(c => (string)c["folder"] == Tutorial && !(bool)c["mine"]) == 1, "the shipped one listed too");
            JToken opened = Body(Get(api, "/api/campaign", "folder=" + MyCampaigns.IdPrefix + Tutorial));
            Assert.True((bool)opened["mine"] && (string)opened["folder"] == MyCampaigns.IdPrefix + Tutorial, $"opened as the player's: {opened["folder"]} {opened["mine"]}");
            JToken saved = Body(Post(api, "/api/save", "folder=" + MyCampaigns.IdPrefix + Tutorial, File.ReadAllText(file)));
            Assert.True((bool)saved["ok"] && (string)EditorJson.Parse(File.ReadAllText(file))["id"] == MyCampaigns.IdPrefix + Tutorial, $"saved into the player's folder with the folder's id ({saved})");
            Assert.True(Post(api, "/api/save", "folder=" + Tutorial, File.ReadAllText(file)).Status == 403, "the bare name is still the shipped one (read-only)");
        }
        finally
        {
            Delete(player);
        }
    }

    // The hosts read a body only after the headers pass, and no more than EditorApi.MaxBody (a declared length over it, or a body without
    // one that runs past it, is refused). The developer's host serves the page's tests under /tests/; a host without the folder doesn't.
    public static void BodiesAreCappedAndTestsServedOnlyWhenGiven()
    {
        EditorApi api = Api(Shipped, null, false);
        Assert.True(api.RefusesByHeaders("POST", Headers()) && api.RefusesByHeaders("post", Headers(post: true, origin: "https://evil.example")), "a POST without the header, or from another Origin: refused by its headers");
        Assert.True(!api.RefusesByHeaders("POST", Headers(post: true)) && !api.RefusesByHeaders("GET", Headers()), "the page's own: not refused");
        Assert.True(EditorApi.ReadBody(new MemoryStream(new byte[10]), 2000, max: 1000) == null, "a declared length over the cap: refused unread");
        Assert.True(EditorApi.ReadBody(new MemoryStream(new byte[1500]), -1, max: 1000) == null, "no length, running past the cap: refused");
        Assert.True(EditorApi.ReadBody(new MemoryStream(new byte[700]), -1, max: 1000)?.Length == 700, "under the cap: read whole");
        Assert.True(EditorApi.TooLarge().Status == 413, "413");
        string tests = Scratch(), page = Scratch();
        try
        {
            File.WriteAllText(Path.Combine(tests, "index.html"), "tests");
            File.WriteAllText(Path.Combine(page, "index.html"), "page");
            EditorApi dev = Api(Shipped, null, true, page);
            Assert.True(Get(dev, "/tests/").Status == 404, "no tests folder given: none served");
            dev.Options.TestsFolder = tests;
            Assert.True(Encoding.UTF8.GetString(Get(dev, "/tests/").Bytes) == "tests" && Encoding.UTF8.GetString(Get(dev, "/").Bytes) == "page", "the tests' index under /tests/, the page at /");
            Assert.True(Get(dev, "/tests/../index.html").Status == 404 && Get(dev, "/tests/x.js").Status == 404, "nothing outside or missing");
        }
        finally
        {
            Delete(tests);
            Delete(page);
        }
    }

    // The bridge: commands an outside client queues reach the page's next sync, its results reach that client once.
    public static void TheBridgeCarriesCommandsAndResults()
    {
        EditorApi api = Api(Shipped, null, false);
        Assert.True((int)Body(Get(api, "/api/state"))["secondsSincePageSpoke"] == -1, "the page never spoke");
        Assert.True(Post(api, "/api/do", null, "{\"id\": \"7\", \"commands\": [{\"op\": \"select\"}]}").Status == 200, "a command queued");
        JToken sync = Body(Post(api, "/api/sync", null, "{\"campaign\": \"x\"}"));
        Assert.True(sync["commands"].Count() == 1 && (string)sync["commands"][0]["id"] == "7" && !(bool)sync["needState"], $"handed to the page: {sync}");
        Assert.True(Body(Post(api, "/api/sync", null, ""))["commands"].Count() == 0, "once");
        Assert.True((string)Body(Get(api, "/api/state"))["page"]["campaign"] == "x", "the page's state for the agent");
        Post(api, "/api/results", null, "{\"id\": \"7\", \"results\": [true]}");
        Assert.True((bool)Body(Get(api, "/api/result", "id=7"))["results"][0] && Body(Get(api, "/api/result", "id=7")).Type == JTokenType.Null, "the results once");
        Assert.True(Post(api, "/api/do", null, "not json").Status == 400, "a broken command refused");
    }
}
