using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// ((Campaign editor 1.1, P1) The host made right against the
// merged campaign format: nothing a save does can make a campaign refuse to load or leave a file the game reads stale. An open-and-save of
// each shipped campaign's copy with no edit loads exactly as the original (the golden harness's dump, P0); the SEAL spots follow a moved or
// deleted base; a land bake left from when the campaign had land is taken away; every place a campaign names a unit is checked, the classes
// it took out spared; the Setup window's map names and the hull names file come from the host.
internal static class EditorFormatTests
{
    private const int Port = 8773;
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Shipped => Path.Combine(Repo, "mod", "dynamic_campaigns");
    private const string Tutorial = "black_sea_1985_tutorial";

    private static EditorApi Api(string player, IReadOnlyList<EditorUnit> units = null)
    {
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = Shipped, PlayerRoot = player, WriteShipped = false, HeightmapPath = TestPaths.Heightmap,
            WorldFolder = Path.Combine(Repo, "mod", "editor", "world"), Port = Port, HostKind = "dev",
            Units = () => units, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static Dictionary<string, string> Headers(bool post = false)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "localhost:8773" };
        if (post)
            headers["X-DCM-Editor"] = "1";
        return headers;
    }

    private static JToken Get(EditorApi api, string path, string query) =>
        EditorJson.Parse(Encoding.UTF8.GetString(api.Handle("GET", path, query, Headers(), null).Bytes));

    private static JToken Post(EditorApi api, string path, string query, string body) =>
        EditorJson.Parse(Encoding.UTF8.GetString(api.Handle("POST", path, query, Headers(post: true), Encoding.UTF8.GetBytes(body)).Bytes));

    private static string Scratch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dcm-tests", "editor-p1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CopyCampaign(string from, string root, string folder)
    {
        string source = Path.GetDirectoryName(TestPaths.Campaign(from)), dir = Path.Combine(root, folder);
        Directory.CreateDirectory(dir);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
        string regions = EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")))["seaRegions"]?.ToString();
        if (regions != null && !File.Exists(Path.Combine(root, regions)))
            File.Copy(Path.Combine(Shipped, regions), Path.Combine(root, regions));
        return dir;
    }

    private static void Delete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // What the page sends: the file parsed and written out again as one line (JSON.stringify of the campaign object).
    private static string AsThePageSends(string text) => EditorJson.Parse(text).ToString(Formatting.None);

    // ---- An open and a save with no edit ----

    // Each shipped campaign's copy, opened and saved with no edit: the definition the game loads equals the original's in every member (the
    // golden harness's lines; only the folder and the copy's own id differ), and no file beside it changes (bakes, hull names, SEAL spots).
    public static void AnOpenAndSaveWithNoEditLoadsAsTheOriginal()
    {
        var failures = new List<string>();
        foreach (string id in GoldenDefinitionTests.Shipped())
        {
            string player = Scratch();
            try
            {
                string dir = CopyCampaign(id, player, "copy"), file = Path.Combine(dir, "campaign.json");
                var before = Directory.GetFiles(dir).Where(f => !f.EndsWith("campaign.json")).ToDictionary(Path.GetFileName, File.ReadAllBytes);
                JToken saved = Post(Api(player), "/api/save", "folder=copy", AsThePageSends(File.ReadAllText(file)));
                if (!(bool)saved["ok"])
                {
                    failures.Add($"{id}: not saved ({saved["errors"]})");
                    continue;
                }
                if ((bool)saved["baked"]["land"] || (bool)saved["baked"]["sectors"] || saved["baked"]["sealSpots"] != null)
                    failures.Add($"{id}: a save with no edit baked something ({saved["baked"]})");
                foreach (var kept in before)
                    if (!File.Exists(Path.Combine(dir, kept.Key)) || !File.ReadAllBytes(Path.Combine(dir, kept.Key)).SequenceEqual(kept.Value))
                        failures.Add($"{id}: {kept.Key} changed");
                CampaignDefinition original = CampaignDefinition.Load(TestPaths.Campaign(id)), again = CampaignDefinition.Load(file);
                string originalDir = Path.GetDirectoryName(TestPaths.Campaign(id));
                foreach (var (name, read) in GoldenDump.Members(typeof(CampaignDefinition)))
                {
                    // (Where it lies and the copy's own id: the folder's, not the campaign's.)
                    if (name == "Id" || name == "id" || name == "FolderName" || name.EndsWith("Path", StringComparison.Ordinal))
                        continue;
                    List<string> Lines(CampaignDefinition d, Func<string, string> fix)
                    {
                        object value;
                        try { value = read(d); }
                        catch (System.Reflection.TargetInvocationException e) { value = $"(throws {e.InnerException?.GetType().Name})"; }
                        return GoldenDump.Lines(value, name, d).Select(fix).ToList();
                    }
                    List<string> a = Lines(original, l => l), b = Lines(again, l => l.Replace(dir, originalDir).Replace(MyCampaigns.IdPrefix + "copy", original.id));
                    if (!a.SequenceEqual(b))
                        failures.Add($"{id}: {name}: {a.Zip(b, (x, y) => (x, y)).FirstOrDefault(p => p.x != p.y)}");
                }
            }
            finally
            {
                Delete(player);
            }
        }
        Assert.True(failures.Count == 0, string.Join(" | ", failures.Take(12)));
    }

    // ---- The text keys (breakages 1-2) ----

    // "guideVictory", kept unread in all five campaigns (CampaignDefinition.KeptUnreadTexts), is no key the Texts window offers, and the
    // Check names it as no typo; "sitrepNote" is read.
    public static void TheTextKeysAreWhatTheGameReads()
    {
        Assert.True(CampaignTextKeys.Of("guideVictory") == null && CampaignTextKeys.Of("sitrepNote") != null && CampaignTextKeys.Of("sitrepNoteTip") != null, "the list");
        string player = Scratch();
        try
        {
            string dir = CopyCampaign(Tutorial, player, "copy");
            JToken check = Post(Api(player), "/api/check", "folder=copy", File.ReadAllText(Path.Combine(dir, "campaign.json")));
            Assert.True(!check["warnings"].Any(w => ((string)w["text"]).Contains("\"guideVictory\"")), $"no warning for a key kept unread ({check["warnings"]})");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- The SEAL spots (breakage 9) ----

    // A base moved: its place's ring worked out again by the game's own SealInsertions.RingNear (or, with no sea bed, left to the game's
    // survey); a base deleted: its entry gone; every other entry as it was. The same all-or-nothing save.
    public static void TheSealSpotsFollowTheBasesASaveChanges()
    {
        string player = Scratch();
        try
        {
            string dir = CopyCampaign(Tutorial, player, "copy"), file = Path.Combine(dir, "campaign.json"), spots = Path.Combine(dir, Admiralty.SealSpotsFile);
            var before = JsonConvert.DeserializeObject<Dictionary<string, double[]>>(File.ReadAllText(spots));
            var obj = (JObject)EditorJson.Parse(File.ReadAllText(file));
            // (A port whose place is its own, a ring in the file, nothing based there to hold it.)
            JToken moved = obj["bases"].First(b => (string)b["kind"] != "AirBase" && before.TryGetValue((string)b["id"], out double[] v) && v.Length == 4);
            string movedId = (string)moved["id"];
            moved["lat"] = (decimal)moved["lat"] + 0.1m;
            JToken saved = Post(Api(player), "/api/save", "folder=copy", obj.ToString(Formatting.None));
            Assert.True((bool)saved["ok"] && (bool?)saved["baked"]["sealSpots"] == true, $"saved, the spots worked out again ({saved})");
            var after = JsonConvert.DeserializeObject<Dictionary<string, double[]>>(File.ReadAllText(spots));
            // ((Campaign editor 1.1, P1) The ring the save wrote is the one the game's own code works out at the new place, as
            // tools/SealBake runs it: a save that only dropped the entry, or never reached RingNear, fails here.)
            CampaignDefinition now = CampaignDefinition.Load(file);
            BaseDefinition place = now.bases.First(b => b.id == movedId);
            var nav = new NavGrid(Heightmap.Load(now.bounds, TestPaths.Heightmap).Carve(now.straits), now.bounds);
            Seabed bed = new SeabedFiles(Path.GetDirectoryName(Path.GetFullPath(TestPaths.Heightmap)) ?? "", p => nav.DepthM(p)).Around(new GeoPoint(place.lat, place.lon));
            Assert.True(bed != null, "the sea bed can be read on this machine (the game's terrain files)");
            SealInsertions.Spot spot = SealInsertions.RingNear(bed, new GeoPoint(place.lat, place.lon));
            double[] want = spot == null ? new double[0] : new[] { spot.Ring.Lat, spot.Ring.Lon, spot.Beach.Lat, spot.Beach.Lon }.Select(x => Math.Round(x, 5)).ToArray();
            Assert.True(after.TryGetValue(movedId, out double[] ring) && ring.SequenceEqual(want),
                $"the moved place's ring is the game's own at its new place: {(ring == null ? "none" : string.Join(", ", ring))} against {string.Join(", ", want)}");
            Assert.True(!want.SequenceEqual(before[movedId]), "and not the old one");
            Assert.True(before.Where(e => e.Key != movedId).All(e => after.TryGetValue(e.Key, out double[] v) && v.SequenceEqual(e.Value)), "every other entry as it was");
            Assert.True(!File.Exists(spots + ".prev") && !File.Exists(spots + ".tmp"), "no file left behind");
            // (A place no base stands at any more: its entry goes. An airfield beside its port keeps the port's. The forces based there
            // move to another base of its kind and side first, so that the loader takes the campaign.)
            JToken lone = obj["bases"].FirstOrDefault(b => (string)b["id"] != movedId && after.ContainsKey((string)b["id"])
                                                           && !obj["bases"].Any(o => (string)o["port"] == (string)b["id"]));
            Assert.True(lone != null, "a place with a ring that no airfield names as its port");
            string goneId = (string)lone["id"];
            JToken other = obj["bases"].First(b => b != lone && (string)b["kind"] == (string)lone["kind"] && (string)b["side"] == (string)lone["side"]);
            foreach (JToken f in obj["forces"].Where(f => (string)f["base"] == goneId))
                f["base"] = other["id"];
            ((JArray)obj["bases"]).Remove(lone);
            JToken gone = Post(Api(player), "/api/save", "folder=copy", obj.ToString(Formatting.None));
            Assert.True((bool)gone["ok"], $"{goneId} deleted and saved ({gone["errors"]})");
            var left = JsonConvert.DeserializeObject<Dictionary<string, double[]>>(File.ReadAllText(spots));
            Assert.True(!left.ContainsKey(goneId), $"{goneId} deleted: its entry gone");
            Assert.True(after.Where(e => e.Key != goneId).All(e => left.TryGetValue(e.Key, out double[] v) && v.SequenceEqual(e.Value)), "every other entry as it was");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- A strait's land link (breakage 10) ----

    // "landLink" decides whether the land war is cut there (StraitDefinition.ForLand), so the check calls the land map stale and the save
    // makes it again.
    public static void AStraitsLandLinkMakesTheLandAgain()
    {
        string player = Scratch();
        try
        {
            string dir = CopyCampaign(Tutorial, player, "copy");
            var obj = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            JToken same = Post(Api(player), "/api/check", "folder=copy", obj.ToString(Formatting.None));
            Assert.True(!same["warnings"].Any(w => ((string)w["text"]).StartsWith("The land map")), $"as shipped: the land map current ({same["warnings"]})");
            obj["straits"][0]["landLink"] = true;
            JToken check = Post(Api(player), "/api/check", "folder=copy", obj.ToString(Formatting.None));
            Assert.True((bool)check["ok"] && check["warnings"].Any(w => ((string)w["text"]).StartsWith("The land map no longer matches")), $"a land link: the land made again ({check["warnings"]})");
            // ((Campaign editor 1.1, P1) A strait's land link and name change no height under a SEAL ring (Heightmap.Carve reads
            // its points alone): the save leaves seal_spots.json as it is.)
            string spots = Path.Combine(dir, Admiralty.SealSpotsFile), ringsBefore = File.ReadAllText(spots);
            obj["straits"][0]["name"] = "Renamed in a test";
            JToken saved = Post(Api(player), "/api/save", "folder=copy", obj.ToString(Formatting.None));
            Assert.True((bool)saved["ok"] && (bool?)saved["baked"]?["sealSpots"] != true && File.ReadAllText(spots) == ringsBefore,
                $"saved, the SEAL rings not worked out again ({saved["baked"]})");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- A land bake left behind (breakage 16) ----

    // A campaign with no country on land and a land bake in its folder (LandMap.For loads it all the same): the check says so, the save takes
    // the files away, and the campaign loads with no land map.
    public static void ALandBakeLeftBehindGoesWithTheSave()
    {
        string player = Scratch();
        try
        {
            string dir = Path.Combine(player, "sea"), file = Path.Combine(dir, "campaign.json");
            Directory.CreateDirectory(dir);
            File.Copy(TestPaths.Fixture, file);
            foreach (string bin in new[] { LandMap.TableFile, LandMap.RasterFile, LandBorders.File })
                File.Copy(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign(Tutorial)), bin), Path.Combine(dir, bin));
            EditorApi api = Api(player);
            JToken check = Post(api, "/api/check", "folder=sea", File.ReadAllText(file));
            Assert.True(check["warnings"].Any(w => ((string)w["text"]).Contains("left from when the campaign had land")), $"the check says so ({check["warnings"]})");
            JToken saved = Post(api, "/api/save", "folder=sea", File.ReadAllText(file));
            Assert.True((bool)saved["ok"], $"saved ({saved["errors"]})");
            Assert.True(!Directory.GetFiles(dir, "land_*").Any(), $"the land files gone: {string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName))}");
            Assert.True(LandMap.For(CampaignDefinition.Load(file)) == null, "no land map to load");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- The units a campaign names (breakage 13) ----

    // A unit the game hasn't got, named in any of the places a campaign names one, is a warning naming the place; a class the campaign took
    // out ("removedUnits") is none.
    public static void TheUnitCheckCoversEveryPlaceAndSparesRemovedClasses()
    {
        string player = Scratch();
        try
        {
            string dir = CopyCampaign(Tutorial, player, "copy");
            var obj = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            var units = new List<EditorUnit> { new EditorUnit { id = "some_unit", kind = "ship" } };
            obj["loadoutDates"] = new JObject { ["bogus_aircraft_p1"] = new JObject { ["LandAttack"] = 1985 } };
            obj["traffic"] = obj["traffic"] ?? new JObject();
            obj["traffic"]["merchants"] = new JArray("bogus_class_p1");
            // ((Campaign editor 1.1, P1) An airway's own airliners, "unit/SquadronN", flown there in place of the list's:
            // AirTraffic.Populate.)
            obj["traffic"]["airways"] = new JArray(new JObject { ["name"] = "test", ["airliners"] = new JArray("bogus_liner_p1/Squadron1") });
            JToken check = Post(Api(player, units), "/api/check", "folder=copy", obj.ToString(Formatting.None));
            string Said(JToken c, string what) => string.Join(" | ", c["warnings"].Select(w => (string)w["text"]).Where(w => w.Contains(what)));
            Assert.True(Said(check, "bogus_aircraft_p1").Contains("loadout years"), $"loadout years: {check}");
            Assert.True(Said(check, "bogus_class_p1").Contains("traffic"), $"traffic: {Said(check, "bogus_class_p1")}");
            Assert.True(Said(check, "bogus_liner_p1").Contains("traffic") && !Said(check, "bogus_liner_p1").Contains("Squadron1"), $"an airway's airliners: {Said(check, "bogus_liner_p1")}");
            obj["removedUnits"] = new JArray("bogus_aircraft_p1", "bogus_class_p1", "bogus_liner_p1");
            JToken spared = Post(Api(player, units), "/api/check", "folder=copy", obj.ToString(Formatting.None));
            Assert.True(Said(spared, "bogus_aircraft_p1") == "" && Said(spared, "bogus_class_p1") == "" && Said(spared, "bogus_liner_p1") == "", $"spared once taken out: {Said(spared, "bogus_")}");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- What the host gives the page (breakages 11, 17) ----

    // A campaign's answer lists the theatre map names files the game would read and whether it has its own, and its hull names file.
    public static void TheCampaignAnswerHasMapNamesAndHullNames()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            JToken answer = Get(api, "/api/campaign", "folder=east_asia_1985");
            var files = answer["mapNames"]["files"].Select(f => (string)f).ToList();
            Assert.True(new[] { "atlantic", "black_sea", "pacific" }.All(files.Contains) && (bool)answer["mapNames"]["own"] == false, $"map names: {answer["mapNames"]}");
            Assert.True((int)answer["hullNames"]["year"] == 1985 && answer["hullNames"]["classes"] is JObject, "the hull names file as it is");
            JToken tutorial = Get(api, "/api/campaign", $"folder={Tutorial}");
            Assert.True(tutorial["hullNames"].Type == JTokenType.Null, "none: null");
        }
        finally
        {
            Delete(player);
        }
    }
}
