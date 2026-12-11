using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// ((Campaign setup) A new campaign on an empty map (POST /api/new) and the countries a side may hold
// (GET /api/countries): made in the player's campaigns, loaded by the game's loader, its land baked, all or nothing; and the check's words for
// what such a campaign still lacks before the game plays it as a finished one, each true of the game (the first-hour victory run here).
internal static class EditorNewTests
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string World => Path.Combine(Repo, "mod", "editor", "world");

    private static EditorApi Api(string player, string heightmap = null, IReadOnlyList<EditorUnit> units = null, IReadOnlyList<string> nations = null)
    {
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = Path.Combine(Repo, "mod", "dynamic_campaigns"), PlayerRoot = player, HeightmapPath = heightmap ?? TestPaths.Heightmap,
            WorldFolder = World, Port = 8773, HostKind = "dev", Units = () => units, Nations = () => nations ?? new[] { "US", "Soviet", "Norway" },
        });
    }

    private static EditorResponse New(EditorApi api, JObject request) =>
        api.Handle("POST", "/api/new", null, new Dictionary<string, string> { ["Host"] = "localhost:8773", ["X-DCM-Editor"] = "1" }, Encoding.UTF8.GetBytes(request.ToString()));

    private static JToken Body(EditorResponse r) => EditorJson.Parse(Encoding.UTF8.GetString(r.Bytes));

    private static string Scratch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dcm-tests", "editor-new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Delete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // A request the game plays: NATO's Norway against the USSR and Finland at the North Cape.
    private static JObject Request(string folder = "north") => JObject.Parse(@"{
        ""folder"": """ + folder + @""", ""name"": ""North Cape"", ""start"": ""1985-06-01T06:00:00Z"",
        ""bounds"": { ""latMin"": 62, ""latMax"": 72, ""lonMin"": 5, ""lonMax"": 35 },
        ""sides"": [
            { ""name"": ""NATO"", ""nations"": [""US"", ""Norway""], ""countries"": [""Norway""], ""played"": true },
            { ""name"": ""Warsaw Pact"", ""nations"": [""Soviet""], ""countries"": [""USSR"", ""Finland""], ""played"": false }
        ] }");

    // The new campaign's checked text: what the page checks before its first save.
    private static EditorCheck CheckOf(EditorApi api, string dir, Action<JObject> edit = null)
    {
        var campaign = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
        edit?.Invoke(campaign);
        return api.Check(dir, campaign.ToString());
    }

    // GET /api/countries: the land bake's own names, the keys "landNations" may have.
    public static void TheCountriesAreTheLandBakes()
    {
        EditorApi api = Api(Scratch());
        JArray countries = (JArray)Body(api.Handle("GET", "/api/countries", null, new Dictionary<string, string> { ["Host"] = "localhost:8773" }, null))["countries"];
        Assert.True(countries.Select(c => (string)c).SequenceEqual(LandBaker.CountryNamesOf(World)), "the bake's names, in its order");
        Assert.True(new[] { "Norway", "USSR", "West Germany", "Japan" }.All(n => countries.Any(c => (string)c == n)), "Norway, the USSR, West Germany, Japan among them");
    }

    // A new campaign: made in the player's root as "mine.<folder>", loaded by the game's loader, MakeDraft's content, its land baked current.
    public static void ANewCampaignLoadsWithItsLandBaked()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            EditorResponse made = New(api, Request());
            JToken answer = Body(made);
            Assert.True(made.Status == 200 && (string)answer["folder"] == "north" && (string)answer["key"] == "mine.north", $"made: {answer}");
            string dir = Path.Combine(player, "north");
            CampaignDefinition campaign = MyCampaigns.Load(Path.Combine(dir, "campaign.json"));
            Assert.True(campaign.Id == "mine.north" && campaign.name == "North Cape" && campaign.start == new DateTime(1985, 6, 1, 6, 0, 0, DateTimeKind.Utc), "its id, name, start");
            Assert.True(campaign.sides.Select(s => s.id).SequenceEqual(new[] { "blue", "red" }) && !campaign.sides[0].aiOnly && campaign.sides[1].aiOnly, "blue played, red the AI's");
            Assert.True(campaign.sides[0].nations.SequenceEqual(new[] { "US", "Norway" }) && campaign.sides[1].nations.SequenceEqual(new[] { "Soviet" }), "the sides' nations as asked");
            Assert.True(campaign.landNations["Norway"] == "blue" && campaign.landNations["USSR"] == "red" && campaign.landNations["Finland"] == "red", "each country its side's");
            Assert.True(campaign.landWar.NationOf("USSR") == "Soviet" && campaign.landWar.NationOf("Norway") == "Norway" && campaign.landWar.Country("Finland") == null,
                        "a country's game nation where the game has one (USSR: Soviet), none for Finland");
            Assert.True(campaign.divisionTemplates.Count == 15 && campaign.DivisionTemplate("Soviet", "armour") != null && campaign.DivisionTemplate("Norway", "airborne") != null
                        && campaign.DivisionTemplate("US", "marines") != null, "the five starters for Norway, the Soviets and the US (a nation of a side with land)");
            Assert.True(campaign.landGridOrigin.SequenceEqual(new[] { 67.0, 20.0 }) && campaign.view.lat == 67 && campaign.view.lon == 20, "origin and view at the theatre's middle");
            // (No "view" written, so the globe frames the whole theatre; no side "color", which the game doesn't read.)
            var written = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            Assert.True(!campaign.ViewAuthored && written["view"] == null && written["sides"].All(s => s["color"] == null), $"no view nor colours written: {written["sides"]}");
            Assert.True(campaign.bases.Count == 0 && campaign.forces.Count == 0 && campaign.landWar.rail.nodes.Count == 0, "no bases, forces nor rail");
            // ((Campaign editor 1.1, P2a) The land war's own defaults, written as whole numbers as before; the starters EditorNew's one table.)
            JToken war = written["landWar"];
            Assert.True((double)war["pocketKm"] == LandWarDefinition.DefaultPocketKm && (double)war["garrison"] == LandWarDefinition.DefaultGarrison
                        && war["pocketKm"].Type == JTokenType.Integer && war["garrison"].Type == JTokenType.Integer, $"the land war's defaults: {war["pocketKm"]}, {war["garrison"]}");
            Assert.True(campaign.divisionTemplates.Where(t => t.nation == "Norway").Select(t => t.type).SequenceEqual(EditorApi.StarterKinds.Select(k => k.Type)),
                        "the starters in the table's order");
            LandMap map = LandMap.Load(dir);
            Assert.True(map.Cells.Count > 500 && map.Cells.Any(c => c.Country == "Norway") && map.Cells.Any(c => c.Country == "Finland"), $"the land baked: {map.Cells.Count} cells");
            EditorCheck check = CheckOf(api, dir);
            Assert.True(check.Ok && !check.BakeLand && check.LandNotes.Count == 0, $"the bake current; the check passes: {string.Join(" | ", check.Errors)}");
            Assert.True(Directory.GetDirectories(player).Select(Path.GetFileName).SequenceEqual(new[] { "north" }), "nothing else left in the root");
            Assert.True(New(api, Request()).Status == 409 && ((string)Body(New(api, Request()))["error"]).Contains("already a campaign \"north\""), "the folder taken: 409");
        }
        finally
        {
            Delete(player);
        }
    }

    // A side whose only country has no game nation (the Soviets in Finland, as in Mongolia): its own nation gets the starters, so a land unit
    // placed there, which takes the side's nation, is one the loader takes.
    public static void ASideOnLandWithoutAGameNationGetsTemplates()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            JObject request = Request();
            request["sides"][1]["countries"] = new JArray("Finland");
            Assert.True(New(api, request).Status == 200, "made");
            string dir = Path.Combine(player, "north");
            CampaignDefinition campaign = MyCampaigns.Load(Path.Combine(dir, "campaign.json"));
            Assert.True(campaign.landWar.Country("Finland") == null && campaign.DivisionTemplate("Soviet", "infantry") != null,
                        $"Finland no game nation, the Soviets' starters there all the same: {string.Join(", ", campaign.divisionTemplates.Select(t => t.nation + " " + t.type))}");
            EditorCheck check = CheckOf(api, dir, c => c["landWar"]["divisions"] = JArray.Parse(
                "[{ \"name\": \"New division\", \"side\": \"red\", \"nation\": \"Soviet\", \"type\": \"infantry\", \"at\": [64.0, 27.0], \"strength\": 100 }]"));
            Assert.True(check.Ok, $"a Soviet unit in Finland saves: {string.Join(" | ", check.Errors)}");
        }
        finally
        {
            Delete(player);
        }
    }

    // Two requests for one folder at once (the bake runs outside the write lock now): one made, the other told the folder is taken, and no
    // staging folder left behind.
    public static void TwoNewCampaignsForOneFolder()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            var both = new[] { 0, 1 }.Select(_ => System.Threading.Tasks.Task.Run(() => New(api, Request()))).ToArray();
            System.Threading.Tasks.Task.WaitAll(both);
            int[] statuses = both.Select(t => t.Result.Status).OrderBy(s => s).ToArray();
            Assert.True(statuses.SequenceEqual(new[] { 200, 409 }), $"one made, one refused: {string.Join(", ", statuses)}");
            Assert.True(Directory.GetFileSystemEntries(player).Select(Path.GetFileName).SequenceEqual(new[] { "north" }),
                        $"only the campaign left: {string.Join(", ", Directory.GetFileSystemEntries(player))}");
            Assert.True(MyCampaigns.Load(Path.Combine(player, "north", "campaign.json")).Id == "mine.north", "and it loads");
        }
        finally
        {
            Delete(player);
        }
    }

    // Each refusal in plain words, and nothing left on disk.
    public static void EveryRefusalLeavesNothing()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            var cases = new List<(string Why, Action<JObject> Edit, int Status, string Words)>
            {
                ("folder unsafe", r => r["folder"] = "../up", 400, "letters, digits"),
                ("folder campaigns", r => r["folder"] = "my_campaigns", 400, "with \"campaigns\" in it"),
                ("folder mine.", r => r["folder"] = "mine.x", 400, "may not start with \"mine.\""),
                ("folder too long", r => r["folder"] = new string('a', 41), 400, "40 characters at most"),
                ("no name", r => r["name"] = " ", 400, "needs a name"),
                ("name with ;", r => r["name"] = "North; Cape", 400, "can't have ; # // [ or ]"),
                ("name with [", r => r["name"] = "North [Cape]", 400, "can't have ; # // [ or ]"),
                ("no date", r => r["start"] = "soon", 400, "is no start date"),
                ("before 1900", r => r["start"] = "1899-12-31T00:00:00Z", 400, "before 1900"),
                ("no bounds", r => r.Remove("bounds"), 400, "needs its theatre"),
                ("past the pole", r => r["bounds"]["latMax"] = 91, 400, "past the poles"),
                ("too narrow", r => r["bounds"]["lonMax"] = 7, 400, "at least 3 degrees"),
                ("too short", r => r["bounds"]["latMax"] = 64, 400, "at least 3 degrees"),
                ("one side", r => ((JArray)r["sides"]).RemoveAt(1), 400, "needs two sides"),
                ("a side unnamed", r => r["sides"][1]["name"] = "", 400, "each side needs a name"),
                ("same names", r => r["sides"][1]["name"] = "nato", 400, "can't both be called"),
                ("no nation", r => r["sides"][1]["nations"] = new JArray(), 400, "needs a nation"),
                ("unknown nation", r => r["sides"][1]["nations"] = new JArray("Klingon"), 400, "this game doesn't have"),
                ("unknown country", r => r["sides"][0]["countries"] = new JArray("Atlantis"), 400, "no country the editor knows"),
                ("a country twice", r => r["sides"][1]["countries"] = new JArray("Norway"), 400, "the land of both sides"),
                ("none played", r => r["sides"][0]["played"] = false, 400, "must be the player's"),
            };
            foreach (var (why, edit, status, words) in cases)
            {
                JObject request = Request();
                edit(request);
                EditorResponse r = New(api, request);
                string error = (string)Body(r)["error"] ?? "";
                Assert.True(r.Status == status && error.Contains(words), $"{why}: {r.Status} \"{error}\"");
            }
            Assert.True(Directory.GetFileSystemEntries(player).Length == 0, $"nothing left: {string.Join(", ", Directory.GetFileSystemEntries(player))}");
        }
        finally
        {
            Delete(player);
        }
    }

    // A bake that fails (no heightmap here) leaves no folder, nor its staging.
    public static void AFailedBakeLeavesNothing()
    {
        string player = Scratch();
        try
        {
            EditorResponse r = New(Api(player, heightmap: Path.Combine(player, "no_such_lowres.raw")), Request());
            Assert.True(r.Status == 422 && ((string)Body(r)["error"]).StartsWith("The land bake failed, nothing was made"), $"refused: {r.Status} {Encoding.UTF8.GetString(r.Bytes)}");
            Assert.True(Directory.GetFileSystemEntries(player).Length == 0, $"nothing left: {string.Join(", ", Directory.GetFileSystemEntries(player))}");
        }
        finally
        {
            Delete(player);
        }
    }

    // Past the date line: the bounds' longitudes continuous, the origin and view at their middle past 180 (inside the bounds as written, which the
    // loader asks of the origin), the land of both shores baked.
    public static void ANewCampaignPastTheDateLine()
    {
        string player = Scratch();
        try
        {
            JObject request = Request("bering");
            request["bounds"] = JObject.Parse("{ \"latMin\": 55, \"latMax\": 70, \"lonMin\": 165, \"lonMax\": 210 }");
            request["sides"][0]["countries"] = new JArray("United States");
            request["sides"][1]["countries"] = new JArray("USSR");
            EditorResponse r = New(Api(player), request);
            Assert.True(r.Status == 200, $"made: {Encoding.UTF8.GetString(r.Bytes)}");
            string dir = Path.Combine(player, "bering");
            CampaignDefinition campaign = MyCampaigns.Load(Path.Combine(dir, "campaign.json"));
            Assert.True(campaign.landGridOrigin.SequenceEqual(new[] { 62.5, 187.5 }) && campaign.view.lon == 187.5, $"the middle past 180: {string.Join(", ", campaign.landGridOrigin)}");
            LandMap map = LandMap.Load(dir);
            List<double> lons = map.Cells.Select(c => campaign.bounds.Continuous(c.Centre.Lon)).ToList();
            Assert.True(map.Cells.Any(c => c.Country == "United States") && map.Cells.Any(c => c.Country == "USSR"), "Alaska and Chukotka both baked");
            Assert.True(lons.Min() >= 165 && lons.Max() <= 210 && lons.Any(l => l > 180) && lons.Any(l => l < 180), $"cells on both sides of 180: {lons.Min():0.0} to {lons.Max():0.0}");
        }
        finally
        {
            Delete(player);
        }
    }

    // What a new campaign still lacks, in the check's words, each as the game behaves: no bases, no forces; a side holding every base it must
    // hold wins in the first hour (run here); a played side without a nation can't be started; a theatre with no land of either side's.
    public static void TheCheckSaysWhatANewCampaignLacks()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            Assert.True(New(api, Request()).Status == 200, "made");
            string dir = Path.Combine(player, "north");
            EditorCheck fresh = CheckOf(api, dir);
            List<string> said = fresh.Warnings;
            Assert.True(fresh.Ok && said.Any(w => w.StartsWith("No bases yet: neither side earns points")) && said.Count(w => w.Contains("has no forces")) == 2,
                        $"no bases, neither side forces: {string.Join(" | ", said)}");
            // (A division of red's in the land war: LandFronts.Start raises it as red's troops, so red has forces; blue still has none.)
            EditorCheck troops = CheckOf(api, dir, c => c["landWar"]["divisions"] = JArray.Parse(
                "[{ \"name\": \"45th Motor Rifle\", \"side\": \"red\", \"nation\": \"Soviet\", \"type\": \"infantry\", \"at\": [69.0, 31.0] }]"));
            Assert.True(troops.Ok && troops.Warnings.Count(w => w.Contains("has no forces")) == 1 && troops.Warnings.Any(w => w.StartsWith("\"NATO\" has no forces")),
                        $"red's divisions are its forces: {string.Join(" | ", troops.Warnings)} {string.Join(" | ", troops.Errors)}");

            // (One base, blue's: blue holds all it must hold.)
            JObject Base(string id, string side, double lat, double lon, bool homeland = false) => JObject.Parse(
                $"{{ \"id\": \"{id}\", \"name\": \"{id}\", \"side\": \"{side}\", \"nation\": \"{(side == "blue" ? "Norway" : "Soviet")}\", \"kind\": \"Port\", \"lat\": {lat}, \"lon\": {lon}, \"homeland\": {(homeland ? "true" : "false")} }}");
            void OneBase(JObject c) => c["bases"] = new JArray(Base("tromso", "blue", 69.65, 18.96));
            EditorCheck one = CheckOf(api, dir, OneBase);
            Assert.True(one.Ok && one.Warnings.Any(w => w.StartsWith("\"NATO\" holds every base it needs to win from the start")), $"blue wins at once: {string.Join(" | ", one.Warnings)}");
            var campaign = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            OneBase(campaign);
            CampaignDefinition definition = CampaignDefinition.FromText(campaign.ToString(), Path.Combine(dir, "campaign.json"));
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog), new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap), definition.bounds), catalog);
            TestWorld.Run(sim, TimeSpan.FromHours(2));
            Assert.True(sim.State.Victor == "blue", $"and the game gives it the war in the first hours (victor {sim.State.Victor})");
            // (Red's base on its home soil only: not one blue must take, so blue still holds all it must; one outside it and neither does.)
            EditorCheck home = CheckOf(api, dir, c => c["bases"] = new JArray(Base("tromso", "blue", 69.65, 18.96), Base("murmansk", "red", 68.97, 33.08, homeland: true)));
            Assert.True(home.Warnings.Any(w => w.StartsWith("\"NATO\" holds every base")), "red's homeland only: blue still wins at once");
            // (So the warning never advises "homeland", which can't clear it.)
            Assert.True(one.Warnings.Concat(home.Warnings).Where(w => w.Contains("holds every base")).All(w => !w.Contains("homeland") && w.Contains("notObjectiveFor")),
                        $"the one remedy the game has: {string.Join(" | ", home.Warnings)}");
            EditorCheck fair = CheckOf(api, dir, c => c["bases"] = new JArray(Base("tromso", "blue", 69.65, 18.96), Base("murmansk", "red", 68.97, 33.08)));
            Assert.True(!fair.Warnings.Any(w => w.Contains("holds every base")) && !fair.Warnings.Any(w => w.StartsWith("No bases")), $"a base each: neither: {string.Join(" | ", fair.Warnings)}");

            EditorCheck noNation = CheckOf(api, dir, c => c["sides"][0]["nations"] = new JArray());
            Assert.True(noNation.Errors.Any(e => e == "\"NATO\" has no nation: the game can't start the campaign with it as the player's side."), $"a played side without a nation: {string.Join(" | ", noNation.Errors)}");
            EditorCheck aiNoNation = CheckOf(api, dir, c => c["sides"][1]["nations"] = new JArray());
            Assert.True(aiNoNation.Ok, "the AI's side without a nation: the game starts it");

            // (Sea only: the bake current, no cell.)
            JObject sea = Request("sea");
            sea["bounds"] = JObject.Parse("{ \"latMin\": -40, \"latMax\": -30, \"lonMin\": -140, \"lonMax\": -125 }");
            Assert.True(New(api, sea).Status == 200, "a theatre of open sea made");
            EditorCheck open = CheckOf(api, Path.Combine(player, "sea"));
            Assert.True(open.Ok && open.Warnings.Any(w => w.StartsWith("None of the sides' countries has land inside the theatre")), $"a war at sea: {string.Join(" | ", open.Warnings)}");
        }
        finally
        {
            Delete(player);
        }
    }

    // The setup's own: the grid's origin moved, the theatre made smaller or a country made neutral under saved games, a view off the theatre, theatre names the mod
    // hasn't, points below 0, a side without a name, a start left out.
    public static void TheCheckSaysWhatTheSetupDoes()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            Assert.True(New(api, Request()).Status == 200, "made");
            string dir = Path.Combine(player, "north");
            bool Says(Action<JObject> edit, string words) => CheckOf(api, dir, edit).Warnings.Any(w => w.Contains(words));
            Assert.True(!Says(null, "landGridOrigin") && !Says(null, "no longer reaches"), "as it is: neither");
            Assert.True(Says(c => c["landGridOrigin"] = new JArray(66.0, 20.0), "\"landGridOrigin\" moved from [67, 20]"), "the origin moved");
            Assert.True(Says(c => c["bounds"]["lonMax"] = 30.0, "no longer reaches as far as it did"), "the theatre smaller");
            Assert.True(!Says(c => c["bounds"]["lonMax"] = 40.0, "no longer reaches"), "a larger theatre: no word");
            // (A country no longer a side's leaves the land map as a smaller theatre does: made neutral or taken out, the same word; given to the
            // other side, its hexes stay and there is none.)
            Assert.True(!Says(null, "no longer a side's land"), "as it is: no country gone");
            Assert.True(Says(c => c["landNations"]["Finland"] = "neutral", "Finland is no longer a side's land: games already saved"), "Finland made neutral");
            Assert.True(Says(c => ((JObject)c["landNations"]).Remove("Finland"), "Finland is no longer a side's land"), "Finland taken out");
            Assert.True(!Says(c => c["landNations"]["Finland"] = "blue", "no longer a side's land"), "Finland to the other side: no word");
            Assert.True(Says(c => c["view"] = JObject.Parse("{ \"lat\": 50, \"lon\": 20, \"pixelsPerDegree\": 60 }"), "is outside the theatre: the campaign map opens there"), "a view off the theatre");
            Assert.True(Says(c => c["mapNames"] = "arctic", "\"mapNames\" is \"arctic\", a theatre the mod has no map names for"), "unknown map names");
            Assert.True(!Says(c => c["mapNames"] = "atlantic", "mapNames"), "the mod's atlantic names: no word");
            Assert.True(Says(c => c["sides"][1]["startingPoints"] = -5, "starts with -5 points"), "points below 0");
            Assert.True(Says(c => c["sides"][1]["name"] = "", "The side \"red\" has no name"), "a side without a name");
            Assert.True(Says(c => c.Remove("start"), "has no \"start\""), "no start");
            // (The save bakes the land again when its countries or theatre change: here Sweden given to blue.)
            Assert.True(CheckOf(api, dir, c => c["bounds"]["lonMax"] = 40.0).BakeLand && CheckOf(api, dir, c => c["landNations"]["Sweden"] = "blue").BakeLand, "stale on either");
            var campaign = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            campaign["landNations"]["Sweden"] = "blue";
            JToken saved = Body(api.Handle("POST", "/api/save", "folder=north", new Dictionary<string, string> { ["Host"] = "localhost:8773", ["X-DCM-Editor"] = "1" },
                                           Encoding.UTF8.GetBytes(campaign.ToString())));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["land"] && LandMap.Load(dir).Cells.Any(c => c.Country == "Sweden"), $"saved and baked with Sweden: {saved}");
        }
        finally
        {
            Delete(player);
        }
    }

    // ---- (Campaign editor 1.1) "Tables from" ----

    private const string HoldTheGap = "atlantic_1972_hold_the_gap";

    // Norway and the US against the Soviets, its tables from Hold the Gap: the shop, ranks, prices, convoys and defences of those nations,
    // each row as the shipped file writes it, the shipped file untouched, and the game's loader takes it.
    public static void TablesFromHoldTheGapForNorwayUsAgainstTheSoviets()
    {
        string player = Scratch();
        string shipped = TestPaths.Campaign(HoldTheGap), before = File.ReadAllText(shipped);
        try
        {
            EditorApi api = Api(player);
            JObject request = Request();
            request["tablesFrom"] = HoldTheGap;
            EditorResponse made = New(api, request);
            JToken answer = Body(made);
            Assert.True(made.Status == 200, $"made: {answer}");
            string dir = Path.Combine(player, "north");
            // (The game's loader with its validation: MyCampaigns.Load is CampaignDefinition.Load.)
            CampaignDefinition campaign = MyCampaigns.Load(Path.Combine(dir, "campaign.json"));
            var source = (JObject)EditorJson.Parse(before);
            var blue = new[] { "US", "Norway" };
            Assert.True(campaign.catalogue.Count(e => e.side == "blue") > 0 && campaign.catalogue.Count(e => e.side == "red") > 0, $"a shop for each side: {campaign.catalogue.Count}");
            Assert.True(campaign.catalogue.All(e => e.side == "blue" ? blue.Contains(e.nation) : e.nation == "Soviet"), "only the new campaign's nations, each row its nation's side's");
            int wanted = source["catalogue"].Count(e => blue.Contains((string)e["nation"]) || (string)e["nation"] == "Soviet");
            Assert.True(campaign.catalogue.Count == wanted && (int)answer["tables"]["catalogue"] == wanted, $"every row of theirs: {campaign.catalogue.Count} of {wanted}");
            JObject forrestal = source["catalogue"].OfType<JObject>().First(e => (string)e["unit"] == "usn_cv_forrestal_75");
            var written = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(dir, "campaign.json")));
            Assert.True(JToken.DeepEquals(written["catalogue"].OfType<JObject>().First(e => (string)e["unit"] == "usn_cv_forrestal_75"), forrestal), "a row as the shipped file writes it");
            Assert.True(campaign.ranks["blue"].Select(r => r.name).SequenceEqual(source["ranks"]["blue"].Select(r => (string)r["name"]))
                        && campaign.ranks["red"].Select(r => r.name).SequenceEqual(source["ranks"]["red"].Select(r => (string)r["name"])), "each side the ranks of the side that shares its nations");
            Assert.True(campaign.values["usn_cv_forrestal_75"] == 1250 && campaign.values["wp_skr_petya3"] == 35 && !campaign.values.ContainsKey("rn_cv_centaur"),
                        "prices of the US's and the Soviets' classes, none of the British");
            // (A class the source's shop doesn't sell is known by the host's unit list: the game's own nations of it.)
            Assert.True(!campaign.values.ContainsKey("wp_kr_sverdlov"), "a class of no known nation: not copied");
            EditorApi known = Api(player, units: new List<EditorUnit> { new EditorUnit { id = "wp_kr_sverdlov", kind = "ship", name = "Sverdlov", nations = new List<string> { "Soviet" } } });
            JObject again = Request("north2");
            again["tablesFrom"] = HoldTheGap;
            Assert.True(New(known, again).Status == 200 && MyCampaigns.Load(Path.Combine(player, "north2", "campaign.json")).values["wp_kr_sverdlov"] == 59,
                        "the host's unit list says the Sverdlov is Soviet: its price copied");
            Assert.True(campaign.convoys.escorts["US"] == "usn_ff_knox_72" && campaign.convoys.escorts["Soviet"] == "wp_skr_krivak1" && !campaign.convoys.merchants.ContainsKey("UK"), "convoys by nation");
            Assert.True(campaign.ground.defences.ContainsKey("Norway") && campaign.ground.defences.ContainsKey("Soviet") && !campaign.ground.defences.ContainsKey("UK")
                        && campaign.ground.lift.ContainsKey("usn_lpd_austin") && !campaign.ground.lift.ContainsKey("rn_lpd_fearless"), "defences by nation, lift by class");
            Assert.True(campaign.airWings.Keys.All(k => !k.Contains(" named ")) && campaign.replenishment.ContainsKey("usn_aoe_sacramento"), "air wings by class only; replenishment ships");
            Assert.True(campaign.DivisionTemplate("US", "armour").attack == 14, "a land unit type of the campaign's own in place of the starter");
            // (Yards name the source's bases, which the new campaign doesn't have: not copied, and the Check says so.)
            Assert.True(campaign.yards.Count == 0 && campaign.aircraftYards.Count == 0 && campaign.yardChoices.Count == 0, "no yards: the source's bases aren't here");
            EditorCheck check = CheckOf(api, dir);
            Assert.True(check.Ok, $"the check passes: {string.Join(" | ", check.Errors)}");
            Assert.True(!check.Warnings.Any(w => w.Contains("can buy nothing") || w.Contains("has no ranks")) && check.Warnings.Any(w => w.StartsWith("\"NATO\" has no shipyard")),
                        $"no shop or ranks warning; the yard one: {string.Join(" | ", check.Warnings)}");
            Assert.True(File.ReadAllText(shipped) == before, "the shipped file untouched");
        }
        finally
        {
            Delete(player);
        }
    }

    // From each of the mod's campaigns, its own sides' nations: the game's loader takes every one; "none" copies nothing; a folder that is
    // none of the mod's campaigns is refused and leaves nothing.
    public static void TablesFromEveryShippedCampaignLoad()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player, nations: Array.Empty<string>());
            string root = Path.Combine(Repo, "mod", "dynamic_campaigns");
            int n = 0;
            foreach (string folder in Directory.GetDirectories(root).Select(Path.GetFileName).Where(f => File.Exists(Path.Combine(root, f, "campaign.json"))))
            {
                var source = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(root, folder, "campaign.json")));
                JObject request = Request("from_" + ++n);
                request["tablesFrom"] = folder;
                for (int i = 0; i < 2; i++)
                {
                    request["sides"][i]["nations"] = source["sides"][i]["nations"].DeepClone();
                    request["sides"][i]["countries"] = new JArray();
                }
                EditorResponse made = New(api, request);
                Assert.True(made.Status == 200, $"{folder}: made, the loader takes it: {Encoding.UTF8.GetString(made.Bytes)}");
                CampaignDefinition campaign = MyCampaigns.Load(Path.Combine(player, (string)request["folder"], "campaign.json"));
                Assert.True(campaign.catalogue.Count > 0 && campaign.ranks.Count > 0, $"{folder}: a shop and ranks");
            }
            JObject none = Request("none");
            none["tablesFrom"] = null;
            Assert.True(New(api, none).Status == 200, "none: made");
            CampaignDefinition empty = MyCampaigns.Load(Path.Combine(player, "none", "campaign.json"));
            Assert.True(empty.catalogue.Count == 0 && empty.ranks.Count == 0 && empty.values.Count == 0, "none: no tables");
            JObject bad = Request("bad");
            bad["tablesFrom"] = "nowhere";
            EditorResponse refused = New(api, bad);
            Assert.True(refused.Status == 400 && (string)Body(refused)["error"] == "\"nowhere\" is none of the mod's own campaigns: the tables can't be taken from it."
                        && !Directory.Exists(Path.Combine(player, "bad")), $"a folder that is none of the mod's: {Encoding.UTF8.GetString(refused.Bytes)}");
        }
        finally
        {
            Delete(player);
        }
    }

    // A played side with an empty shop, no ranks or no shipyard: three warnings naming the table in Tables; the AI's side, none.
    public static void TheCheckWarnsOfAPlayedSidesEmptyTables()
    {
        string player = Scratch();
        try
        {
            EditorApi api = Api(player);
            Assert.True(New(api, Request()).Status == 200, "made");
            string dir = Path.Combine(player, "north");
            List<string> said = CheckOf(api, dir).Warnings;
            Assert.True(said.Contains("\"NATO\" can buy nothing: Tables › What can be bought has no row for it, so its Shipyard has nothing to order.")
                        && said.Contains("\"NATO\" has no ranks in Tables › Ranks: the game gives it the one rank \"Commander\", so only tier 0 of What can be bought ever opens.")
                        && said.Contains("\"NATO\" has no shipyard in Tables › Shipyards: by default the ships it buys join the fleet at its first depot of their nation, else at its first depot (the player may pick another when ordering); with no depot at all, nothing can be requisitioned."),
                        $"the three: {string.Join(" | ", said)}");
            Assert.True(!said.Any(w => w.StartsWith("\"Warsaw Pact\" can buy") || w.StartsWith("\"Warsaw Pact\" has no ranks") || w.StartsWith("\"Warsaw Pact\" has no shipyard")), "the AI's side: none");
            List<string> filled = CheckOf(api, dir, c =>
            {
                c["bases"] = JArray.Parse("[{ \"id\": \"tromso\", \"name\": \"Tromso\", \"side\": \"blue\", \"nation\": \"Norway\", \"kind\": \"Port\", \"lat\": 69.65, \"lon\": 18.96, \"depot\": true }]");
                c["catalogue"] = JArray.Parse("[{ \"unit\": \"knm_ffg_oslo\", \"side\": \"blue\", \"nation\": \"Norway\", \"tier\": 0 }]");
                c["ranks"] = JObject.Parse("{ \"blue\": [{ \"name\": \"Captain\", \"renown\": 0 }] }");
                c["yards"] = JObject.Parse("{ \"Norway\": \"tromso\" }");
            }).Warnings;
            Assert.True(!filled.Any(w => w.Contains("can buy nothing") || w.Contains("has no ranks") || w.Contains("has no shipyard")), $"each filled: none: {string.Join(" | ", filled)}");
            // (Both sides played: the second is said too.)
            Assert.True(CheckOf(api, dir, c => ((JObject)c["sides"][1]).Remove("aiOnly")).Warnings.Any(w => w.StartsWith("\"Warsaw Pact\" can buy nothing")), "a second played side: said too");
        }
        finally
        {
            Delete(player);
        }
    }

    // (The walk's snag i) A unit of no nation of its side is said with the flag the game gives it; one of an allied nation of the side is not.
    public static void TheCheckSaysAUnitOfNoNationOfItsSide()
    {
        string player = Scratch();
        try
        {
            var units = new List<EditorUnit>
            {
                new EditorUnit { id = "usaf_f-15a", kind = "air", name = "F-15A Eagle", nations = new List<string> { "US" } },
                new EditorUnit { id = "wp_mig-21", kind = "air", name = "MiG-21", nations = new List<string> { "Soviet", "DDR" } },
                new EditorUnit { id = "wp_kr_sverdlov", kind = "ship", name = "Sverdlov", nations = new List<string> { "Soviet" } },
                new EditorUnit { id = "knm_ffg_oslo", kind = "ship", name = "Oslo", nations = new List<string> { "Norway" } },
            };
            EditorApi api = Api(player, units: units);
            Assert.True(New(api, Request()).Status == 200, "made");
            string dir = Path.Combine(player, "north");
            List<string> Said(string airUnit, string shipUnit) => CheckOf(api, dir, c =>
            {
                c["bases"] = JArray.Parse("[{ \"id\": \"bodo\", \"name\": \"Bodo\", \"side\": \"blue\", \"nation\": \"Norway\", \"kind\": \"AirBase\", \"lat\": 67.27, \"lon\": 14.36 },"
                                          + "{ \"id\": \"tromso\", \"name\": \"Tromso\", \"side\": \"blue\", \"nation\": \"Norway\", \"kind\": \"Port\", \"lat\": 69.65, \"lon\": 18.96 }]");
                c["forces"] = JArray.Parse($"[{{ \"name\": \"331 Squadron\", \"side\": \"blue\", \"base\": \"bodo\", \"type\": \"Air\", \"units\": [\"{airUnit} x12\"] }},"
                                           + $"{{ \"name\": \"Oslo group\", \"side\": \"blue\", \"base\": \"tromso\", \"type\": \"Surface\", \"units\": [\"{shipUnit}\"] }}]");
            }).Warnings.Where(w => w.Contains("of no nation of")).ToList();
            Assert.True(Said("usaf_f-15a", "knm_ffg_oslo").Count == 0, "a US F-15A at a Norwegian field of NATO's: the US is NATO's, nothing said");
            List<string> wrong = Said("wp_mig-21", "wp_kr_sverdlov");
            Assert.True(wrong.Contains("\"331 Squadron\" has the MiG-21 (Soviet, DDR), of no nation of \"NATO\": the game flies it under the flag of Norway.")
                        && wrong.Contains("\"Oslo group\" has the Sverdlov (Soviet), of no nation of \"NATO\": the game flies it under the flag of US."),
                        $"a MiG-21 at the field (its base's flag), a Sverdlov in the group (the side's first): {string.Join(" | ", wrong)}");
        }
        finally
        {
            Delete(player);
        }
    }
}
