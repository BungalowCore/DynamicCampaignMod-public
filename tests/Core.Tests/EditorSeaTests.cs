using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json.Linq;

// (Sea sectors in the editor, package 2) The sea regions with the campaign: the pair { campaign,
// regions } checked and saved together, all or nothing; a shared regions file made the campaign's own, the other campaigns untouched; a
// campaign without one given its first; nothing written outside the roots; the fill previewed as a save bakes it, writing nothing; the supply
// lanes as the game draws them as a campaign starts; and what the game leaves out of its lists given as warnings naming the entry.
internal static class EditorSeaTests
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Shipped => Path.Combine(Repo, "mod", "dynamic_campaigns");
    private const string Tutorial = "black_sea_1985_tutorial", BlackSea = "sea_regions_black_sea.json";

    private static EditorApi Api(string player, bool writeShipped = false)
    {
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = Shipped, PlayerRoot = player, WriteShipped = writeShipped, HeightmapPath = TestPaths.Heightmap,
            WorldFolder = Path.Combine(Repo, "mod", "editor", "world"), Port = 8773, HostKind = "dev",
            Units = () => null, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static EditorResponse Post(EditorApi api, string path, string query, string body) =>
        api.Handle("POST", path, query, new Dictionary<string, string> { ["Host"] = "localhost:8773", ["X-DCM-Editor"] = "1" }, Encoding.UTF8.GetBytes(body));

    private static EditorResponse Get(EditorApi api, string path, string query) =>
        api.Handle("GET", path, query, new Dictionary<string, string> { ["Host"] = "localhost:8773" }, null);

    private static JToken Body(EditorResponse r) => EditorJson.Parse(Encoding.UTF8.GetString(r.Bytes));

    private static string Text(EditorResponse r) => $"{r.Status} {Encoding.UTF8.GetString(r.Bytes.Take(600).ToArray())}";

    private static string Pair(string campaign, JToken regions) =>
        new JObject { ["campaign"] = campaign, ["regions"] = regions ?? JValue.CreateNull() }.ToString();

    private static string Scratch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dcm-tests", "editor-sea-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Delete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // The tutorial copied under `root` as `folder`, its regions file beside it (once).
    private static string CopyTutorial(string root, string folder)
    {
        string dir = Path.Combine(root, folder);
        Directory.CreateDirectory(dir);
        foreach (string file in Directory.GetFiles(Path.Combine(Shipped, Tutorial)))
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        if (!File.Exists(Path.Combine(root, BlackSea)))
            File.Copy(Path.Combine(Shipped, BlackSea), Path.Combine(root, BlackSea));
        return dir;
    }

    private static JObject Regions() => (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(Shipped, BlackSea)));

    // The Black Sea's regions with the corner the western and southern sectors share moved a degree east (the fill changes along it).
    private static JObject Moved(double by = 1.0)
    {
        JObject regions = Regions();
        var corner = (JArray)regions["regions"].First(r => (string)r["id"] == "western_black_sea")["areas"][1][1];
        corner[1] = (double)corner[1] + by;
        return regions;
    }

    // Every file under `root` with its length and time written: what a request that writes nothing leaves as it was.
    private static Dictionary<string, (long, long)> Snapshot(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => (new FileInfo(f).Length, File.GetLastWriteTimeUtc(f).Ticks));

    private static bool Same(Dictionary<string, (long, long)> a, Dictionary<string, (long, long)> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var q) && q.Equals(p.Value));

    // ---- Saved together ----

    // The pair saved: both files, the sector bake made again, each file before kept as .bak. A regions change the campaign can't load with
    // (a region its fleet holds taken away): neither written. A save that fails as campaign.json is moved into place: both as they were.
    public static void ThePairIsWrittenTogetherOrNotAtAll()
    {
        string player = Scratch();
        try
        {
            string dir = CopyTutorial(player, "tut"), file = Path.Combine(dir, "campaign.json"), regionsPath = Path.Combine(player, BlackSea);
            string text = File.ReadAllText(file), regionsBefore = File.ReadAllText(regionsPath);
            EditorApi api = Api(player);
            JToken saved = Body(Post(api, "/api/save", "folder=tut", Pair(text, Moved())));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["sectors"] && (string)saved["regionsFile"] == BlackSea, $"the pair saved, the sectors baked again ({saved})");
            CampaignDefinition loaded = CampaignDefinition.Load(file);
            Assert.True(loaded.sectors.First(s => s.id == "western_black_sea").areas[1][1][1] == 32.5, "the moved corner in the file the campaign names");
            Assert.True(SectorMap.Load(dir).CampaignHash == SectorMap.InputsHash(loaded), "the sector bake of the new regions");
            Assert.True(File.ReadAllText(regionsPath + ".bak") == regionsBefore, "the regions file before kept as .bak");
            Assert.True(!Directory.GetFiles(player, "*.tmp", SearchOption.AllDirectories).Any() && !Directory.GetFiles(player, "*.prev", SearchOption.AllDirectories).Any(), "no temporary file left");

            // (A region a fleet holds taken away: the campaign wouldn't load. Nothing written.)
            string textNow = File.ReadAllText(file), regionsNow = File.ReadAllText(regionsPath);
            byte[] sectorsNow = File.ReadAllBytes(Path.Combine(dir, SectorMap.File));
            JObject cut = Moved();
            string used = loaded.fleets.SelectMany(f => f.regions).First();
            ((JArray)cut["regions"]).First(r => (string)r["id"] == used).Remove();
            JToken refused = Body(Post(api, "/api/save", "folder=tut", Pair(textNow, cut)));
            Assert.True(!(bool)refused["ok"] && refused["errors"].Any(e => ((string)e["text"]).Contains(used)), $"refused in the loader's words ({refused})");
            Assert.True(File.ReadAllText(file) == textNow && File.ReadAllText(regionsPath) == regionsNow
                        && File.ReadAllBytes(Path.Combine(dir, SectorMap.File)).SequenceEqual(sectorsNow), "neither file written, nor the bake");

            // (campaign.json held open by another program: the regions and the bake put back.)
            EditorResponse failed;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                failed = Post(api, "/api/save", "folder=tut", Pair(textNow, Moved(2.0)));
            Assert.True(failed.Status == 500, $"the save failed ({Text(failed)})");
            Assert.True(File.ReadAllText(file) == textNow && File.ReadAllText(regionsPath) == regionsNow
                        && File.ReadAllBytes(Path.Combine(dir, SectorMap.File)).SequenceEqual(sectorsNow), "the regions and the bake as they were");
            Assert.True(!Directory.GetFiles(player, "*.tmp", SearchOption.AllDirectories).Any() && !Directory.GetFiles(player, "*.prev", SearchOption.AllDirectories).Any()
                        && !Directory.GetDirectories(dir).Any(), "nothing left behind");
            // (The old shape still saves campaign.json alone, the regions file untouched.)
            JToken plain = Body(Post(api, "/api/save", "folder=tut", textNow));
            Assert.True((bool)plain["ok"] && plain["regionsFile"] == null && File.ReadAllText(regionsPath) == regionsNow, $"campaign.json alone as before ({plain})");
            JToken nullRegions = Body(Post(api, "/api/save", "folder=tut", Pair(textNow, null)));
            Assert.True((bool)nullRegions["ok"] && File.ReadAllText(regionsPath) == regionsNow, "\"regions\": null: the regions file untouched");
            Assert.True(Post(api, "/api/save", "folder=tut", "{\"campaign\": \"" + "x\", \"regions\": 3}").Status == 400, "regions that are no object: 400");
        }
        finally
        {
            Delete(player);
        }
    }

    // Two campaigns naming one regions file: the one saved with regions gets its own (sea_regions_<folder>.json, "seaRegions" set to it), the
    // other and the shared file untouched. An own file another campaign already names: refused, nothing written.
    public static void ASharedRegionsFileBecomesTheCampaignsOwn()
    {
        string player = Scratch();
        try
        {
            string a = CopyTutorial(player, "tut_a"), b = CopyTutorial(player, "tut_b");
            string shared = Path.Combine(player, BlackSea), sharedBefore = File.ReadAllText(shared), bText = File.ReadAllText(Path.Combine(b, "campaign.json"));
            byte[] bSectors = File.ReadAllBytes(Path.Combine(b, SectorMap.File));
            EditorApi api = Api(player);
            JToken before = Body(Get(api, "/api/campaign", "folder=tut_a"));
            Assert.True(before["sharedWith"].Select(t => (string)t).Contains("tut_b"), $"shared at first ({before["sharedWith"]})");
            string aText = File.ReadAllText(Path.Combine(a, "campaign.json"));

            // (Somebody else's campaign already names the own file's name.)
            Directory.CreateDirectory(Path.Combine(player, "squatter"));
            var squatter = (JObject)EditorJson.Parse(File.ReadAllText(TestPaths.Fixture));
            squatter["seaRegions"] = "sea_regions_tut_a.json";
            File.WriteAllText(Path.Combine(player, "squatter", "campaign.json"), squatter.ToString());
            JToken refused = Body(Post(api, "/api/save", "folder=tut_a", Pair(aText, Moved())));
            Assert.True(!(bool)refused["ok"] && refused["errors"].Any(e => ((string)e["text"]).Contains("sea_regions_tut_a.json")), $"refused, naming the file ({refused})");
            Assert.True(!File.Exists(Path.Combine(player, "sea_regions_tut_a.json")) && File.ReadAllText(Path.Combine(a, "campaign.json")) == aText, "nothing written");
            JToken checkRefused = Body(Post(api, "/api/check", "folder=tut_a", Pair(aText, Moved())));
            Assert.True(!(bool)checkRefused["ok"], "the check says so too");
            Directory.Delete(Path.Combine(player, "squatter"), true);

            JToken saved = Body(Post(api, "/api/save", "folder=tut_a", Pair(aText, Moved())));
            Assert.True((bool)saved["ok"] && (string)saved["regionsFile"] == "sea_regions_tut_a.json", $"saved to its own file ({saved})");
            CampaignDefinition loaded = CampaignDefinition.Load(Path.Combine(a, "campaign.json"));
            Assert.True(loaded.seaRegions == "sea_regions_tut_a.json" && loaded.sectors.First(s => s.id == "western_black_sea").areas[1][1][1] == 32.5,
                "the campaign names its own file, which has the change");
            Assert.True(File.ReadAllText(shared) == sharedBefore && File.ReadAllText(Path.Combine(b, "campaign.json")) == bText
                        && File.ReadAllBytes(Path.Combine(b, SectorMap.File)).SequenceEqual(bSectors), "the other campaign, its bake and the shared file untouched");
            Assert.True(!Body(Get(api, "/api/campaign", "folder=tut_a"))["sharedWith"].Any() && SectorMap.Load(a).CampaignHash == SectorMap.InputsHash(loaded),
                "shared with nobody now, its bake of its own regions");
            // (Saved again: the same own file, no other made.)
            JToken again = Body(Post(api, "/api/save", "folder=tut_a", Pair(File.ReadAllText(Path.Combine(a, "campaign.json")), Moved(1.5))));
            Assert.True((bool)again["ok"] && (string)again["regionsFile"] == "sea_regions_tut_a.json" && File.Exists(Path.Combine(player, "sea_regions_tut_a.json.bak"))
                        && Directory.GetFiles(player, "sea_regions_*.json").Length == 2, $"saved again to the same file ({again})");
        }
        finally
        {
            Delete(player);
        }
    }

    // A campaign naming no regions file gets its own with its first regions; one naming a file elsewhere (a path out of the roots, relative or
    // whole) gets its own too, and nothing is written outside the roots.
    public static void ACampaignWithoutRegionsGetsItsFirstAndNothingLeavesTheRoots()
    {
        string player = Scratch(), outside = Scratch();
        try
        {
            string dir = CopyTutorial(player, "tut");
            var obj = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            obj.Remove("seaRegions");
            EditorApi api = Api(player);
            JToken first = Body(Post(api, "/api/save", "folder=tut", Pair(obj.ToString(), Regions())));
            Assert.True((bool)first["ok"] && (string)first["regionsFile"] == "sea_regions_tut.json" && File.Exists(Path.Combine(player, "sea_regions_tut.json")),
                $"its first regions file ({first})");
            Assert.True(CampaignDefinition.Load(Path.Combine(dir, "campaign.json")).seaRegions == "sea_regions_tut.json", "named by the campaign");

            File.Copy(Path.Combine(Shipped, BlackSea), Path.Combine(outside, "x.json"));
            var outsideBefore = Snapshot(outside);
            foreach (var (folder, named) in new[] { ("rel", Path.Combine("..", Path.GetFileName(outside), "x.json")), ("abs", Path.Combine(outside, "x.json")) })
            {
                string evil = CopyTutorial(player, folder);
                obj["seaRegions"] = named;
                File.WriteAllText(Path.Combine(evil, "campaign.json"), obj.ToString());
                JToken saved = Body(Post(api, "/api/save", "folder=" + folder, Pair(obj.ToString(), Moved())));
                Assert.True((bool)saved["ok"] && (string)saved["regionsFile"] == $"sea_regions_{folder}.json", $"{folder}: saved to its own file ({saved})");
                Assert.True(CampaignDefinition.Load(Path.Combine(evil, "campaign.json")).seaRegions == $"sea_regions_{folder}.json", $"{folder}: named by the campaign");
                // (A preview of a path out of the roots with no regions given reads nothing there.)
                Assert.True(Post(api, "/api/sectors/preview", "folder=" + folder, Pair(obj.ToString(), null)).Status == 422, $"{folder}: no preview from outside the roots");
            }
            Assert.True(Same(outsideBefore, Snapshot(outside)), "nothing written outside the roots");
        }
        finally
        {
            Delete(player);
            Delete(outside);
        }
    }

    // ---- The fill ----

    // The preview is the fill a save then bakes (the same raster, window and sectors) and writes nothing; a region in no fleet yet is filled
    // all the same; a region with no sea of its own, or an area of two points, is refused in the game's words.
    public static void ThePreviewIsWhatTheSaveBakes()
    {
        string player = Scratch();
        try
        {
            string dir = CopyTutorial(player, "tut"), text = File.ReadAllText(Path.Combine(dir, "campaign.json"));
            EditorApi api = Api(player);
            var before = Snapshot(player);
            EditorResponse response = Post(api, "/api/sectors/preview", "folder=tut", Pair(text, Moved()));
            Assert.True(response.Status == 200, $"previewed ({Text(response)})");
            JToken preview = Body(response);
            Console.WriteLine($"    the tutorial's fill previewed in {preview["ms"]} ms, {response.Bytes.Length} bytes");
            Assert.True(Same(before, Snapshot(player)), "the preview wrote nothing");
            JToken onDisk = Body(Get(api, "/api/sectors", "folder=tut"));
            Assert.True((string)onDisk["raster"] != (string)preview["raster"], "the moved corner changes the fill");
            JToken saved = Body(Post(api, "/api/save", "folder=tut", Pair(text, Moved())));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["sectors"], $"saved ({saved})");
            JToken baked = Body(Get(api, "/api/sectors", "folder=tut"));
            Assert.True((string)baked["raster"] == (string)preview["raster"] && JToken.DeepEquals(baked["window"], preview["window"])
                        && JToken.DeepEquals(baked["sectors"], preview["sectors"]) && JToken.DeepEquals(baked["lines"], preview["lines"]), "the save bakes what the preview showed");

            // (A new region in no fleet yet, listed first so that the water it covers is its own: the check refuses the campaign, the fill
            // shows it.)
            JObject added = Moved();
            ((JArray)added["regions"]).Insert(0,EditorJson.Parse("{\"id\": \"probe\", \"name\": \"Probe\", \"areas\": [[[42.6, 33.0], [42.6, 34.0], [42.1, 34.0], [42.1, 33.0]]]}"));
            string savedText = File.ReadAllText(Path.Combine(dir, "campaign.json"));
            Assert.True(!(bool)Body(Post(api, "/api/check", "folder=tut", Pair(savedText, added)))["ok"], "a region in no fleet: the check refuses it");
            EditorResponse loose = Post(api, "/api/sectors/preview", "folder=tut", Pair(savedText, added));
            Assert.True(loose.Status == 200 && Body(loose)["sectors"].Any(s => (string)s["id"] == "probe"), $"but the fill shows it ({Text(loose)})");

            // (A region inland, in Ukraine: no sea of its own. An area of two points.)
            JObject inland = Moved();
            ((JArray)inland["regions"]).Add(EditorJson.Parse("{\"id\": \"inland\", \"name\": \"Inland\", \"areas\": [[[49.5, 31.0], [49.5, 32.0], [49.0, 32.0], [49.0, 31.0]]]}"));
            EditorResponse dry = Post(api, "/api/sectors/preview", "folder=tut", Pair(savedText, inland));
            Assert.True(dry.Status == 422 && ((string)Body(dry)["error"]).Contains("inland") && ((string)Body(dry)["error"]).Contains("no sea"), $"no sea: refused in the game's words ({Text(dry)})");
            JObject thin = Moved();
            ((JArray)thin["regions"][0]["areas"][0]).RemoveAt(0);
            ((JArray)thin["regions"][0]["areas"][0]).RemoveAt(0);
            EditorResponse two = Post(api, "/api/sectors/preview", "folder=tut", Pair(savedText, thin));
            Assert.True(two.Status == 422 && ((string)Body(two)["error"]).Contains("three [lat, lon] points"), $"two points: refused ({Text(two)})");
            Assert.True(Post(api, "/api/sectors/preview", "folder=tut", Pair(savedText, null)).Status == 200, "regions null: the file on disk filled");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- The lanes ----

    // The lanes of a shipped campaign are those the game draws as it starts (a CampaignSim made from the same campaign: the same lanes, kinds
    // and lines), nothing written; each lane from a depot of its side (a feeder from its fleet's base, a port of its side) and no point of its
    // line on land by the game's own grid away from its ends; a pair that doesn't load is refused in the loader's words.
    public static void TheLanesAreTheGames()
    {
        const string folder = "east_asia_1985";
        EditorApi api = Api(null);
        JToken campaign = Body(Get(api, "/api/campaign", "folder=" + folder));
        var before = Snapshot(Shipped);
        EditorResponse response = Post(api, "/api/lanes", "folder=" + folder, Pair((string)campaign["json"], campaign["regions"]));
        Assert.True(response.Status == 200, $"lanes ({Text(response)})");
        JToken answer = Body(response);
        Assert.True(Same(before, Snapshot(Shipped)), "nothing written");
        var lanes = ((JArray)answer["lanes"]).ToList();
        Console.WriteLine($"    {folder}: {lanes.Count} lanes ({string.Join(", ", lanes.GroupBy(l => (string)l["kind"]).Select(g => $"{g.Count()} {g.Key}"))}), "
                          + $"{answer["unreached"].Count()} unreached, {answer["ms"]} ms, {response.Bytes.Length} bytes");
        Assert.True(lanes.Count > 10 && lanes.Any(l => (string)l["kind"] == "trunk") && lanes.Any(l => (string)l["kind"] == "feeder"), "trunks and feeders");

        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        var (nav, _) = TheGamesLanes(answer, definition, folder);
        InBounds(answer, definition, folder);

        // (The game's own rule for its lanes, LaneTests.LanesStayAtSea: no leg over land away from the lane's ends, but a few grid steps
        // through a strait's mixed cells.)
        int over = 0, steps = 0;
        foreach (JToken lane in lanes)
        {
            BaseDefinition from = definition.Base((string)lane["from"]), to = definition.Base((string)lane["to"]);
            string side = (string)lane["side"], kind = (string)lane["kind"];
            Assert.True(from != null && to != null && from.side == side && to.side == side, $"{lane["from"]}>{lane["to"]}: both ends of its side");
            Assert.True(kind == "feeder" ? from.kind != BaseKind.AirBase : from.depot, $"{lane["from"]}>{lane["to"]}: a {kind} from {(kind == "feeder" ? "a port" : "a depot")}");
            var points = ((JArray)lane["points"]).Select(p => (double)p).ToList();
            var ends = new[] { new GeoPoint(from.lat, from.lon), new GeoPoint(to.lat, to.lon) };
            bool NearEnd(GeoPoint p) => ends.Any(e => GeoPoint.DistanceNm(p, e) < 12);
            for (int i = 2; i < points.Count; i += 2)
            {
                GeoPoint a = new GeoPoint(points[i - 2], points[i - 1]), p = new GeoPoint(points[i], points[i + 1]);
                if (NearEnd(a) || NearEnd(p) || nav.LineOfSight(a, p, c => !nav.IsWater(c)))
                    continue;
                if (GeoPoint.DistanceNm(a, p) <= 7.5)
                    steps++;
                else
                    over++;
            }
        }
        Console.WriteLine($"    {over} legs over land, {steps} grid steps through a strait's mixed cells");
        Assert.True(over == 0 && steps <= 20, $"{over} legs over land, {steps} grid steps touching land (a few straits' only)");

        var broken = (JObject)EditorJson.Parse((string)campaign["json"]);
        ((JArray)broken["fleets"])[0]["regions"] = new JArray();
        EditorResponse refused = Post(api, "/api/lanes", "folder=" + folder, Pair(broken.ToString(), campaign["regions"]));
        Assert.True(refused.Status == 422 && ((string)Body(refused)["error"]).Contains("sea region"), $"a pair that doesn't load: refused in the loader's words ({Text(refused)})");

        // (Red Tide, which also runs past 180°: its lanes' longitudes in its bounds' continuous ones, as the page's globe takes them.)
        const string redTide = "pacific_1985_red_tide";
        JToken tide = Body(Get(api, "/api/campaign", "folder=" + redTide));
        EditorResponse tideLanes = Post(api, "/api/lanes", "folder=" + redTide, Pair((string)tide["json"], tide["regions"]));
        Assert.True(tideLanes.Status == 200, $"{redTide}: lanes ({Text(tideLanes)})");
        InBounds(Body(tideLanes), CampaignDefinition.Load(TestPaths.Campaign(redTide)), redTide);
    }

    // The lanes in `answer` are those a CampaignSim made from `definition` (its folder's bake) draws as it starts: the same lanes, kinds and
    // lines, the same unreached. The theatre's grid and the game's lanes given back.
    private static (NavGrid Nav, List<SupplyLane> Game) TheGamesLanes(JToken answer, CampaignDefinition definition, string label)
    {
        var lanes = ((JArray)answer["lanes"]).ToList();
        var catalog = SnapshotCatalog.Load(definition.start.Year);
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        List<SupplyLane> game = sim.Lanes.Network.Lanes;
        var ours = lanes.Select(LaneKey).ToList();
        var theirs = game.Select(l => $"{l.SideId}:{EditorApi.KindOf(l.Role)}:{l.FromId}>{l.ToId}").ToList();
        Assert.True(ours.SequenceEqual(theirs), $"{label}: the game's lanes: ours not theirs {string.Join(", ", ours.Except(theirs).Take(5))}; theirs not ours {string.Join(", ", theirs.Except(ours).Take(5))}");
        for (int i = 0; i < game.Count; i++)
        {
            var points = ((JArray)lanes[i]["points"]).Select(p => (double)p).ToList();
            Assert.True(points.Count == 2 * game[i].Route.Count && Math.Abs(points[0] - game[i].Route[0].Lat) < 0.001
                        && Math.Abs(points[points.Count - 2] - game[i].Route[game[i].Route.Count - 1].Lat) < 0.001, $"{label}: {ours[i]}: the game's line");
        }
        Assert.True(answer["unreached"].Count() == sim.Lanes.Network.Unreached.Count, $"{label}: the same unreached");
        return (nav, game);
    }

    private static string LaneKey(JToken l) => $"{l["side"]}:{l["kind"]}:{l["from"]}>{l["to"]}";

    // Every point of every lane inside the campaign's bounds, its longitude the continuous one (past 180° for a theatre that crosses it); and,
    // for a theatre that crosses it, some lane past it.
    private static void InBounds(JToken answer, CampaignDefinition definition, string label)
    {
        GeoBounds b = definition.bounds;
        int outside = 0, past = 0;
        foreach (JToken lane in answer["lanes"])
        {
            var points = ((JArray)lane["points"]).Select(p => (double)p).ToList();
            for (int i = 0; i < points.Count; i += 2)
            {
                if (points[i] < b.latMin - 0.01 || points[i] > b.latMax + 0.01 || points[i + 1] < b.lonMin - 0.01 || points[i + 1] > b.lonMax + 0.01)
                    outside++;
                if (points[i + 1] > 180)
                    past++;
            }
        }
        Console.WriteLine($"    {label}: {answer["lanes"].Count()} lanes, {outside} points outside the bounds, {past} past 180°");
        Assert.True(outside == 0, $"{label}: {outside} lane points outside the bounds {b.lonMin}..{b.lonMax}");
        Assert.True(b.lonMax <= 180 || past > 0, $"{label}: crosses 180° but no lane point past it");
    }

    // The lanes are worked out from the regions sent, not the file on disk: two regions of fleets of the same sides with other bases swapped
    // (their areas), the lanes change, and they are the ones the game draws once that pair is saved and its sectors baked.
    public static void TheLanesFollowTheRegionsSent()
    {
        string player = Scratch();
        try
        {
            const string folder = "east_asia_1985";
            string dir = Path.Combine(player, "ea");
            Directory.CreateDirectory(dir);
            foreach (string file in Directory.GetFiles(Path.Combine(Shipped, folder)))
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
            File.Copy(Path.Combine(Shipped, "sea_regions_pacific.json"), Path.Combine(player, "sea_regions_pacific.json"));
            EditorApi api = Api(player);
            JToken campaign = Body(Get(api, "/api/campaign", "folder=ea"));
            string text = (string)campaign["json"];
            JToken onDisk = Body(Post(api, "/api/lanes", "folder=ea", Pair(text, campaign["regions"])));
            var before = ((JArray)onDisk["lanes"]).Select(LaneKey).ToList();

            // (The Sea of Japan's water and the Philippine Sea's swapped: Japan's ports now in 7th Fleet South's and the 17th's regions, so
            // fed from Guam and Cam Ranh rather than Yokosuka and Vladivostok.)
            var regions = (JObject)campaign["regions"].DeepClone();
            JToken japan = regions["regions"].First(r => (string)r["id"] == "sea_of_japan"), philippine = regions["regions"].First(r => (string)r["id"] == "philippine_sea");
            JToken areas = japan["areas"].DeepClone();
            japan["areas"] = philippine["areas"].DeepClone();
            philippine["areas"] = areas;
            EditorResponse response = Post(api, "/api/lanes", "folder=ea", Pair(text, regions));
            Assert.True(response.Status == 200, $"lanes of the swapped regions ({Text(response)})");
            JToken swapped = Body(response);
            var after = ((JArray)swapped["lanes"]).Select(LaneKey).ToList();
            Console.WriteLine($"    swapped: {after.Except(before).Count()} lanes new, {before.Except(after).Count()} gone");
            Assert.True(!after.SequenceEqual(before), "the regions sent change the lanes");

            JToken saved = Body(Post(api, "/api/save", "folder=ea", Pair(text, regions)));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["sectors"], $"the pair saved, its sectors baked ({saved})");
            TheGamesLanes(swapped, CampaignDefinition.Load(Path.Combine(dir, "campaign.json")), "swapped");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- Taking turns ----

    // A preview or lanes request waiting for its turn that a newer one for the same campaign has replaced is answered 409, the newer one
    // answered: the turn held while both are given their tickets.
    public static void AnOlderWaitingRequestIsDropped()
    {
        string player = Scratch();
        try
        {
            string dir = CopyTutorial(player, "tut"), text = File.ReadAllText(Path.Combine(dir, "campaign.json"));
            EditorApi api = Api(player);
            void Ticketed(long count)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (System.Threading.Volatile.Read(ref api._tickets) < count)
                {
                    Assert.True(timer.ElapsedMilliseconds < 20000, "a request given its ticket");
                    System.Threading.Thread.Sleep(5);
                }
            }
            foreach (var (path, turn) in new[] { ("/api/sectors/preview", api._fillLock), ("/api/lanes", api._lanesLock) })
            {
                System.Threading.Tasks.Task<EditorResponse> older, newer;
                lock (turn)
                {
                    long tickets = System.Threading.Volatile.Read(ref api._tickets);
                    older = System.Threading.Tasks.Task.Run(() => Post(api, path, "folder=tut", Pair(text, Moved())));
                    Ticketed(tickets + 1);
                    newer = System.Threading.Tasks.Task.Run(() => Post(api, path, "folder=tut", Pair(text, Moved(1.5))));
                    Ticketed(tickets + 2);
                }
                Assert.True(older.Result.Status == 409 && ((string)Body(older.Result)["error"]).Contains("newer request"), $"{path}: the older dropped ({Text(older.Result)})");
                Assert.True(newer.Result.Status == 200, $"{path}: the newer answered ({Text(newer.Result)})");
            }
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- The check ----

    // The rules of what the page edits in this package, in the loader's words through /api/check; and the entries of the game master's lists
    // that the game leaves out without refusing the campaign, as warnings naming each.
    public static void TheCheckGivesTheGamesRules()
    {
        string player = Scratch();
        try
        {
            string dir = CopyTutorial(player, "tut");
            string text = File.ReadAllText(Path.Combine(dir, "campaign.json"));
            EditorApi api = Api(player);
            JToken Check(Action<JObject> change, JObject regions = null)
            {
                var obj = (JObject)EditorJson.Parse(text);
                change(obj);
                return Body(Post(api, "/api/check", "folder=tut", regions == null ? obj.ToString() : Pair(obj.ToString(), regions)));
            }
            bool Refuses(JToken answer, string words) => !(bool)answer["ok"] && answer["errors"].Any(e => ((string)e["text"]).Contains(words));
            string red = (string)EditorJson.Parse(text)["sides"].Last["id"];

            Assert.True((bool)Check(_ => { })["ok"], "the tutorial as shipped passes");
            Assert.True(Refuses(Check(o => o["fleets"][0]["regions"] = new JArray()), "fleets of"), "a region in no fleet of its side");
            Assert.True(Refuses(Check(o => o["fleets"][0]["base"] = "no_such"), "unknown base"), "a fleet's unknown base");
            Assert.True(Refuses(Check(o => o["fleets"][0]["navy"] = "no_such_navy"), "names the navy"), "a fleet's unknown navy");
            JObject unknown = Regions();
            ((JArray)unknown["regions"]).RemoveAt(0);
            Assert.True(Refuses(Check(_ => { }, unknown), "unknown sea region"), "a fleet naming a region the regions don't have");
            Assert.True(Refuses(Check(o => o["straits"] = JArray.Parse("[{\"name\": \"Probe\", \"points\": [[41.1, 29.0]]}]")), "strait \"Probe\""), "a strait of one point");
            Assert.True(Refuses(Check(o => o["patrols"] = JArray.Parse("[{\"force\": \"no such force\", \"points\": [[43.0, 33.0]]}]")), "patrol for"), "a patrol of no surface force");
            Assert.True(Refuses(Check(o => o["invasions"] = JArray.Parse("[{\"landing\": \"no such force\", \"target\": \"istanbul\"}]")), "invasion by"), "an invasion by no force at sea");

            JToken dropped = Check(o =>
            {
                o["enemyLandings"] = JArray.Parse($"[{{\"name\": \"Probe landing\", \"side\": \"{red}\", \"target\": \"no_such_base\"}}]");
                o["enemyDistractions"] = JArray.Parse($"[{{\"name\": \"Probe feint\", \"side\": \"{red}\", \"kind\": \"feint\"}}]");
            });
            Assert.True((bool)dropped["ok"], $"the game doesn't refuse them ({dropped})");
            Assert.True(dropped["warnings"].Any(w => ((string)w["text"]).Contains("\"enemyLandings\" entry \"Probe landing\"") && ((string)w["text"]).Contains("left out"))
                        && dropped["warnings"].Any(w => ((string)w["text"]).Contains("\"enemyDistractions\" entry \"Probe feint\"") && ((string)w["text"]).Contains("left out")),
                $"each left out, named ({dropped["warnings"]})");
        }
        finally
        {
            Delete(player);
        }
    }
}
