using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json.Linq;

// ((Campaign editor 1.1, P2a) What the editor's page reads from its host instead of keeping copies: the closed lists
// the loader accepts (GET /api/vocab), the units' facts (GET /api/units), one mod-wide file by its id (GET /api/modfile), and the campaign's
// own hull_names.json and seal_spots.json read with it and saved with it, all or nothing (GET /api/campaign, POST /api/save).
internal static class EditorVocabTests
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Shipped => Path.Combine(Repo, "mod", "dynamic_campaigns");

    private static EditorApi Api(string player = null, IReadOnlyList<EditorUnit> units = null, string shipped = null)
    {
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = shipped ?? Shipped, PlayerRoot = player, WriteShipped = false, HeightmapPath = TestPaths.Heightmap, ModFolder = Path.Combine(Repo, "mod"),
            WorldFolder = Path.Combine(Repo, "mod", "editor", "world"), Port = 8773, HostKind = "dev", Units = () => units, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static EditorResponse Get(EditorApi api, string path, string query = null) =>
        api.Handle("GET", path, query, new Dictionary<string, string> { ["Host"] = "localhost:8773" }, null);

    private static EditorResponse Post(EditorApi api, string path, string query, string body) =>
        api.Handle("POST", path, query, new Dictionary<string, string> { ["Host"] = "localhost:8773", ["X-DCM-Editor"] = "1" }, Encoding.UTF8.GetBytes(body));

    private static JToken Body(EditorResponse r) => EditorJson.Parse(Encoding.UTF8.GetString(r.Bytes));

    private static List<string> Strings(JToken list) => list.Select(t => (string)t).ToList();

    private static string Scratch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dcm-tests", "editor-vocab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // The lists are the loader's own arrays, constants and enums, as campaign.json writes them.
    public static void TheVocabIsTheLoadersOwnLists()
    {
        JToken v = Body(Get(Api(), "/api/vocab"));
        void Same(string key, IEnumerable<string> want) =>
            Assert.True(Strings(v[key]).SequenceEqual(want), $"{key}: {string.Join(", ", Strings(v[key]))}, the loader's {string.Join(", ", want)}");
        Same("templateKinds", GroupTemplateDefinition.Kinds);
        Same("missionTags", GroupTemplateDefinition.MissionTags);
        Same("divisionTypes", DivisionTemplateDefinition.Types);
        Same("hullNameKinds", HullNamesDefinition.Kinds);
        Same("railNodeKinds", RailNodeDefinition.Kinds);
        Same("crossingKinds", RailCrossingDefinition.Kinds);
        Same("distractionKinds", EnemyDistractionDefinition.Kinds);
        Same("firstOrderKinds", FirstOrderDefinition.Kinds);
        Same("landEndRules", new[] { "noLand", "allLand", "capital" });
        Same("cityTiers", new[] { "capital", "major", "minor" });
        Same("echelons", new[] { "corps", "army" });
        Same("mapNameKinds", MapNamesDefinition.Kinds);
        // (The mod's own list, without None: SupplyClasses.OfKey reads "None" as no supply.)
        Same("supplyClasses", SupplyClasses.All.Select(SupplyClasses.Key));
        Assert.True(!Strings(v["supplyClasses"]).Contains("None"), "supplyClasses offers None, which the mod reads as no supply");
        Same("baseKinds", new[] { "NavalBase", "Port", "AirBase" });
        Same("baseWeights", new[] { "minor", "major", "key" });
        Same("forceTypes", new[] { "Surface", "Air", "Ground" });
        Same("careerStartKinds", new[] { "tf", "sub", "air" });
        Same("careerDifficulties", new[] { "easy", "medium", "hard" });
        Same("lessonDoneKinds", LessonsDefinition.DoneKinds);
        Same("lessonAsides", LessonsDefinition.AsideKeys);
        Same("lessonEndings", LessonsDefinition.EndingKeys);
        Same("lessonGatePrefixes", LessonGateKeys.Prefixes);
        Same("awardKinds", AwardBook.Kinds);
        Same("traitKinds", CommanderBook.Kinds);
        Same("traitStyles", CommanderBook.Styles);
        Same("rankKeys", CampaignWording.WordedRankKeys);
        Same("neededRankKeys", CommanderBook.RankKeys);
        Assert.True(v["airbaseModels"].Select(a => (string)a["unit"]).SequenceEqual(FieldDefinition.Airbases.Keys), "the field models are FieldDefinition.Airbases'");
        // ((Campaign editor 1.1, P2c) The defaults and limits the page says and checks, the game's own.)
        Assert.True((double)v["startShare"]["min"] == Supply.StartMin && (double)v["startShare"]["max"] == Supply.StartMax && (double)v["startShare"]["taken"] == Supply.CapturedStartShare,
                    $"the start shares: {v["startShare"]}");
        Assert.True((double)v["fieldMostOffNm"] == FieldDefinition.MostOffNm && (double)v["earthRadiusNm"] == DynamicCampaignMod.Core.Geo.GeoPoint.EarthRadiusNm && (int)v["fieldNoModelRoom"] == FieldLimits.NoUnitCapacity,
                    "the runway's reach, the Earth's radius and a field's room with no model");
        Assert.True((double)v["frontLatDefault"] == AiDefinition.DefaultFrontLat && (double)v["warPlanDays"] == new WarPlanEntry().days && (int)v["labelFontSize"] == new MapLabelDefinition().fontSize,
                    "the front line, a war plan entry's days and a label's size when left out");
        Assert.True((double)v["cableRingNm"] == Admiralty.CableRingNm, "the cable tap's ring, the game's");
        // ((P2c part 2) A first order's numbers and a lane's weight left out, the loader's defaults.)
        var order = new FirstOrderDefinition();
        Assert.True((double)v["firstOrderDefaults"]["radiusNm"] == order.radiusNm && (double)v["firstOrderDefaults"]["hours"] == order.hours && (double)v["firstOrderDefaults"]["days"] == order.days
                    && (double)v["laneWeight"] == new ShippingLane().weight, $"a first order's defaults and a lane's weight: {v["firstOrderDefaults"]}, {v["laneWeight"]}");
        Assert.True((double)v["careerStartSnap"]["nm"] == CareerStarts.SnapNm && (int)v["careerStartSnap"]["subDepthM"] == DynamicCampaignMod.Core.Geo.NavGrid.SubmarineDepthM
                    && (int)v["careerStartSnap"]["depthM"] == DynamicCampaignMod.Core.Geo.NavGrid.OpenWaterDepthM && (double)v["laneCorridorNm"] == Lanes.CorridorNm,
                    $"a start's move to open water and a raid's corridor: {v["careerStartSnap"]}, {v["laneCorridorNm"]}");
        // ((P2d part 1) A group's weight, the "aaw" slot's AAW rating and a station's kind, left out.)
        Assert.True((double)v["groupWeight"] == new GroupTemplateDefinition().weight && (int)v["groupAawLeast"] == DynamicCampaignMod.Core.AI.GroupTemplates.AawLeast
                    && (string)v["railNodeKindDefault"] == new RailNodeDefinition().kind,
                    $"a group's weight, the aaw rating, a station's kind: {v["groupWeight"]}, {v["groupAawLeast"]}, {v["railNodeKindDefault"]}");
        // ((P2d part 2) The defence tiers priced by Invasions.PriceOf itself, any other word at its default; the garrison sizes and the land
        // war's settings left out, the loader's own.)
        Assert.True(v["defenceTiers"].Select(x => (string)x["id"]).SequenceEqual(EditorApi.DefenceTiers)
                    && v["defenceTiers"].All(x => (int)x["points"] == Invasions.PriceOf((string)x["id"]).Points && (double)x["days"] == Invasions.PriceOf((string)x["id"]).Days)
                    && (int)v["defenceTierElse"]["points"] == Invasions.PriceOf("no such tier").Points && (double)v["defenceTierElse"]["days"] == Invasions.PriceOf("no such tier").Days,
                    $"the defence tiers: {v["defenceTiers"]}, else {v["defenceTierElse"]}");
        // (Each tier but the two the default prices alike is a case of its own: a price PriceOf gives no unknown word.)
        Assert.True(EditorApi.DefenceTiers.Where(t => t != "long" && t != "antiship").All(t => Invasions.PriceOf(t) != Invasions.PriceOf("no such tier")), "each tier a case of PriceOf's");
        var sizes = new GroundDefinition().garrisonSize;
        Assert.True(((JObject)v["garrisonSizes"]).Properties().Select(p => p.Name).SequenceEqual(sizes.Keys)
                    && sizes.All(k => (int)v["garrisonSizes"][k.Key]["airDefence"] == k.Value.airDefence && (int)v["garrisonSizes"][k.Key]["troops"] == k.Value.troops),
                    $"the garrison sizes left out: {v["garrisonSizes"]}");
        JToken lw = v["landWarSettings"];
        Assert.True((double)lw["pocketKm"] == LandWarDefinition.DefaultPocketKm && (double)lw["garrison"] == LandWarDefinition.DefaultGarrison && (double)lw["tempo"] == new LandCountryDefinition().tempo
                    && (int)lw["territorialsMost"] == LandCountryDefinition.MostTerritorials
                    && (double)lw["regionTempo"] == LandRegionDefinition.DefaultTempoDays && (double)lw["cityWeight"] == new KeyCityDefinition().weight, $"the land war's settings left out: {lw}");
        Assert.True(v["weather"].Select(w => (string)w["id"]).SequenceEqual(WeatherTheatre.Ids) && v["weather"].All(w => ((string)w["name"]).Length > 0), $"the weather theatres: {v["weather"]}");
        Assert.True((string)v["landNeutral"] == CampaignDefinition.NeutralLand && Strings(v["forceCargo"]).SequenceEqual(new[] { ForceDefinition.FullCargo }), "neutral land and full cargo");
        Assert.True(v["divisionStarters"].Select(s => (string)s["type"]).SequenceEqual(EditorApi.StarterKinds.Select(k => k.Type))
                    && v["divisionStarters"].All(s => DivisionTemplateDefinition.Types.Contains((string)s["type"])), "the starters: EditorNew's table, each a division type");
        // (The lessons' gate keys the screen asks by name: the fast-forward, the panels, the Shipyard's tabs.)
        List<string> gates = Strings(v["lessonGateKeys"]);
        Assert.True(gates.Contains("clock.fastforward") && gates.Contains("panel.shipyard") && gates.Contains("yard.order:ships") && gates.Distinct().Count() == gates.Count,
                    $"the lock's keys: {string.Join(", ", gates)}");
    }

    // Every value the shipped campaigns write in those places is in its list: the lists are complete for what plays today.
    public static void TheShippedCampaignsUseOnlyTheListedValues()
    {
        JToken v = Body(Get(Api(), "/api/vocab"));
        var paths = new (string Key, string Path)[]
        {
            ("templateKinds", "$.groupTemplates[*].kind"), ("missionTags", "$.groupTemplates[*].missions[*]"), ("divisionTypes", "$.divisionTemplates[*].type"),
            ("railNodeKinds", "$.landWar.rail.nodes[*].kind"), ("crossingKinds", "$.landWar.rail.crossings[*].kind"), ("distractionKinds", "$.enemyDistractions[*].kind"),
            ("landEndRules", "$.landWar.ends[*].rule"), ("echelons", "$.landWar.corps[*].echelon"), ("cityTiers", "$.keyCities[*].tier"),
            ("baseKinds", "$.bases[*].kind"), ("baseWeights", "$.bases[*].weight"), ("forceTypes", "$.forces[*].type"), ("forceCargo", "$.forces[*].cargo"),
            ("careerStartKinds", "$.careerStarts..kind"), ("careerDifficulties", "$.careerStarts..difficulty"), ("supplyClasses", "$.bases[*].stores"),
            ("lessonAsides", "$.lessons.steps[*].asides"), ("lessonEndings", "$.lessons.steps[*].endings"),
        };
        int seen = 0;
        foreach (string folder in Directory.GetDirectories(Shipped).Select(Path.GetFileName))
        {
            var campaign = (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(Shipped, folder, "campaign.json")));
            foreach (var (key, path) in paths)
            {
                var list = new HashSet<string>(Strings(v[key]));
                foreach (JToken found in campaign.SelectTokens(path))
                {
                    // (An object's keys for the maps: a base's stores, a step's asides and endings; a career start's "kind" only where it is a word.)
                    IEnumerable<string> values = found is JObject o ? o.Properties().Select(p => p.Name) : found.Type == JTokenType.String ? new[] { (string)found } : Array.Empty<string>();
                    if (key.StartsWith("career", StringComparison.Ordinal) && found.Path.Contains("firstOrder"))
                        continue;
                    foreach (string value in values)
                    {
                        seen++;
                        Assert.True(list.Contains(value), $"{folder}: {path} has \"{value}\", which /api/vocab \"{key}\" lacks");
                    }
                }
            }
        }
        Assert.True(seen > 100, $"the shipped campaigns' values were read ({seen})");
        // ((P2d part 2) Every defence offer's tier is one of the seven the vocabulary prices.)
        var tiers = new HashSet<string>(v["defenceTiers"].Select(x => (string)x["id"]));
        int offers = 0;
        foreach (string folder in Directory.GetDirectories(Shipped).Select(Path.GetFileName))
            foreach (JToken tier in EditorJson.Parse(File.ReadAllText(Path.Combine(Shipped, folder, "campaign.json"))).SelectTokens("$.ground.defences.*[*].tier"))
            {
                offers++;
                Assert.True(tiers.Contains((string)tier), $"{folder}: a defence offer's tier \"{tier}\", which /api/vocab \"defenceTiers\" lacks");
            }
        Assert.True(offers > 50, $"the shipped defence offers were read ({offers})");
    }

    // ((P2d part 2) The limits the vocabulary writes as numbers (pocketKm's most, a country's tempo least and most) and the most territorials
    // are the loader's: a campaign at each is taken, one past it refused.)
    public static void TheLandWarLimitsAreTheLoaders()
    {
        JToken lw = Body(Get(Api(), "/api/vocab"))["landWarSettings"];
        string path = Path.Combine(Shipped, "atlantic_1972_hold_the_gap", "campaign.json"), text = File.ReadAllText(path);
        bool Loads(Action<JObject> change)
        {
            var o = (JObject)EditorJson.Parse(text);
            change(o);
            try { CampaignDefinition.FromText(EditorJson.HouseStyle(o), path); return true; }
            catch (InvalidDataException) { return false; }
        }
        double most = (double)lw["pocketKmMost"], least = (double)lw["tempoLeast"], tempoMost = (double)lw["tempoMost"];
        int territorials = (int)lw["territorialsMost"];
        Assert.True(Loads(o => o["landWar"]["pocketKm"] = most) && !Loads(o => o["landWar"]["pocketKm"] = most + 0.5) && Loads(o => o["landWar"]["pocketKm"] = 0)
                    && !Loads(o => o["landWar"]["pocketKm"] = -0.5), $"pocketKm 0-{most}");
        Assert.True(Loads(o => o["landWar"]["countries"]["Denmark"]["tempo"] = least) && !Loads(o => o["landWar"]["countries"]["Denmark"]["tempo"] = least - 0.5)
                    && Loads(o => o["landWar"]["countries"]["Denmark"]["tempo"] = tempoMost) && !Loads(o => o["landWar"]["countries"]["Denmark"]["tempo"] = tempoMost + 0.5),
                    $"a country's tempo {least}-{tempoMost}");
        // ((P2d part 3) A land region's tempo has the same limits, CD:1229.)
        Assert.True(Loads(o => o["landWar"]["regions"][0]["tempo"] = least) && !Loads(o => o["landWar"]["regions"][0]["tempo"] = least - 0.5)
                    && Loads(o => o["landWar"]["regions"][0]["tempo"] = tempoMost) && !Loads(o => o["landWar"]["regions"][0]["tempo"] = tempoMost + 0.5),
                    $"a region's tempo {least}-{tempoMost}");
        Assert.True(Loads(o => o["landWar"]["countries"]["Denmark"]["territorials"] = territorials) && !Loads(o => o["landWar"]["countries"]["Denmark"]["territorials"] = territorials + 1),
                    $"territorials at most {territorials}");
    }

    // The lessons' lists are the ones the loader checks against: each listed done test known, an aside not listed refused.
    public static void TheLessonListsAreTheLoadersOwn()
    {
        Assert.True(LessonsDefinition.DoneKinds.All(LessonsDefinition.KnownDone) && LessonsDefinition.DoneKindsWithArgument.All(k => LessonsDefinition.KnownDone(k + ":x")),
                    "every listed done test is known");
        Assert.True(!LessonsDefinition.KnownDone("sitrep:x") && !LessonsDefinition.KnownDone("course") && !LessonsDefinition.KnownDone("nosuch"), "and none other");
        CampaignDefinition tutorial = CampaignDefinition.Load(TestPaths.Campaign("black_sea_1985_tutorial"));
        LessonDefinition step = tutorial.lessons.steps.First();
        Assert.True(tutorial.lessons.Problem(tutorial) == null, "the tutorial's lessons load");
        step.asides = new Dictionary<string, string> { ["nosuch"] = "x" };
        Assert.True((tutorial.lessons.Problem(tutorial) ?? "").Contains("stoodOff, watching, patrol, landed, airSupport"), $"an unknown aside refused with the list: {tutorial.lessons.Problem(tutorial)}");
        step.asides = LessonsDefinition.AsideKeys.ToDictionary(k => k, k => "x");
        Assert.True(tutorial.lessons.Problem(tutorial) == null, "every listed aside taken");
        // (The tutorial's own "opens" are keys the screen asks: by name, or a listed prefix. "clock" is not one (no screen asks it): not listed,
        // the one key of the shipped data that opens nothing.)
        Assert.True(!LessonGateKeys.Fixed().Contains("clock"), "\"clock\" is no key the screen asks");
        foreach (string open in tutorial.lessons.steps.SelectMany(s => s.opens ?? new List<string>()).Where(o => o != "clock"))
            Assert.True(LessonGateKeys.Fixed().Contains(open) || LessonGateKeys.Prefixes.Any(p => open.StartsWith(p, StringComparison.Ordinal)), $"\"{open}\" is a listed key");
    }

    // The units' facts as the host gives them, its category from them; what it doesn't know left out.
    public static void TheUnitsCarryTheirFacts()
    {
        var units = new List<EditorUnit>
        {
            new EditorUnit
            {
                id = "usn_cvn_nimitz", kind = "ship", type = "Aircraft Carrier", name = "Nimitz", abbr = "CVN", roles = new List<string> { "Carrier" },
                loadouts = new List<EditorLoadout> { new EditorLoadout { name = "Default", year = 0 }, new EditorLoadout { name = "Late", year = 1984 } },
                wings = new Dictionary<string, Dictionary<string, string>> { [""] = new Dictionary<string, string> { ["usn_f-14a"] = "Squadron6,12" } },
                cost = 9000, displacement = 100000, nuclear = true, deck = 90,
            },
            new EditorUnit { id = "usn_dd_spruance", kind = "ship", abbr = "DD", cost = 3000, displacement = 8040, nuclear = false, fuel = 1000, endurance = 5000, deck = 2 },
            new EditorUnit { id = "usn_p-3c", kind = "air", roles = new List<string> { "MPA", "ASW" }, cost = 0, large = true, squadrons = 3 },
            new EditorUnit { id = "plain", kind = "land" },
            new EditorUnit
            {
                id = "airfield_small_1", kind = "land", airbase = new EditorAirbase
                {
                    room = 48, variants = new List<EditorVariant> { new EditorVariant { id = "Default", nation = "US" }, new EditorVariant { id = "Variant2", nation = "Vietnam" } },
                },
            },
            new EditorUnit { id = "not_an_airbase", kind = "land", airbase = new EditorAirbase { room = 10 } },
        };
        JArray list = (JArray)Body(Get(Api(units: units), "/api/units"));
        JToken carrier = list[0], destroyer = list[1], orion = list[2], plain = list[3], field = list[4], other = list[5];
        // ((P2c) An airbase model's variants and room, for the Bases window's field; for an airbase model only, and no ship facts with them.)
        Assert.True(field["airbase"]["variants"].Select(x => $"{x["id"]} {x["nation"]}").SequenceEqual(new[] { "Default US", "Variant2 Vietnam" }) && (int)field["airbase"]["room"] == 48
                    && field["deck"] == null && field["category"] == null, $"an airbase model: {field}");
        Assert.True(other["airbase"] == null && plain["airbase"] == null, "no other land unit has one");
        Assert.True((string)carrier["abbr"] == "CVN" && (string)carrier["category"] == "Carriers" && (bool)carrier["nuclear"] && carrier["endurance"] == null && carrier["fuel"] == null,
                    $"a nuclear carrier: no fuel nor endurance: {carrier}");
        Assert.True(carrier["loadouts"].Select(l => $"{l["name"]} {l["year"]}").SequenceEqual(new[] { "Default 0", "Late 1984" }), "its loadouts with their years");
        Assert.True((string)carrier["wings"][""]["usn_f-14a"] == "Squadron6,12" && (int)carrier["deck"] == 90 && (double)carrier["cost"] == 9000 && (double)carrier["displacement"] == 100000,
                    "its wing lines, deck, cost, displacement");
        Assert.True((string)destroyer["category"] == "Destroyers" && (double)destroyer["fuel"] == 1000 && (double)destroyer["endurance"] == 5000 && !(bool)destroyer["nuclear"], $"a destroyer: {destroyer}");
        Assert.True((string)orion["category"] == "Maritime patrol and ASW" && (bool)orion["large"] && orion["displacement"] == null, $"an aircraft: {orion}");
        // ((P2b) An aircraft's squadrons, Squadron1 to its NumberOfSquadrons, for the air wings' "+ squadron"; a unit without
        // them known gives none.)
        Assert.True((int)orion["squadrons"] == 3 && carrier["squadrons"] == null, $"the aircraft's squadrons: {orion["squadrons"]}");
        Assert.True(plain["category"] == null && plain["loadouts"] == null && plain["cost"] == null && (string)plain["id"] == "plain", $"nothing known, nothing given: {plain}");
    }

    // (P2a) The game's host gives a land unit no facts: UnitCatalog.EditorFacts leaves anything not a ship or aircraft before it
    // reads the unit's file. (A loose check of where the guard stands, so a reformat doesn't break it; the dev host's real
    // answer is checked by the page suite's "no land unit carries facts" case.)
    public static void ALandUnitGetsNoShipFactsInTheGame()
    {
        string source = File.ReadAllText(Path.Combine(Repo, "src", "Game", "Units", "UnitCatalog.Editor.cs"));
        int guard = source.IndexOf("unit.kind != \"air\"", StringComparison.Ordinal);
        int read = source.IndexOf("Utils.openIniFile(", StringComparison.Ordinal);
        Assert.True(guard >= 0 && read > guard, "EditorFacts returns for a land unit before reading any fact");
    }

    // One mod-wide file by its id, never by a path: the awards, navies, traits, intelligence texts, portraits manifest and each theatre's map names.
    public static void AModFileIsReadByItsIdOnly()
    {
        EditorApi api = Api();
        JToken awards = Body(Get(api, "/api/modfile", "id=awards"));
        Assert.True((string)awards["id"] == "awards" && JToken.DeepEquals(awards["json"], EditorJson.Parse(File.ReadAllText(Path.Combine(Repo, "mod", "career", "awards.json")))), "the awards as the file has them");
        foreach (string id in new[] { "navies", "traits", "intel", "map_names.pacific", "map_names.atlantic", "map_names.black_sea" })
            Assert.True(Get(api, "/api/modfile", "id=" + id).Status == 200, $"{id}: served");
        Assert.True(api.ModFiles().Keys.Contains("portraits"), "the portraits manifest is listed");
        foreach (string bad in new[] { "../career/awards.json", "career/awards.json", "map_names.../x", "C:\\Windows\\win.ini", "", "AWARDS" })
            Assert.True(Get(api, "/api/modfile", "id=" + Uri.EscapeDataString(bad)).Status == 404, $"\"{bad}\": no such id");
        Assert.True(Get(api, "/api/modfile").Status == 404, "no id: 404");
    }

    // hull_names.json and seal_spots.json: read with the campaign, saved with it in the same all-or-nothing save, or taken away.
    public static void TheSidecarsAreSavedWithTheCampaign()
    {
        string player = Scratch();
        try
        {
            const string from = "east_asia_1985", folder = "sidecars";
            Directory.CreateDirectory(Path.Combine(player, folder));
            foreach (string file in Directory.GetFiles(Path.Combine(Shipped, from)))
                File.Copy(file, Path.Combine(player, folder, Path.GetFileName(file)));
            string regions = (string)EditorJson.Parse(File.ReadAllText(Path.Combine(player, folder, "campaign.json")))["seaRegions"];
            File.Copy(Path.Combine(Shipped, regions), Path.Combine(player, regions));
            EditorApi api = Api(player, shipped: Scratch());
            JToken answer = Body(Get(api, "/api/campaign", "folder=" + folder));
            string dir = Path.Combine(player, folder), hullFile = Path.Combine(dir, "hull_names.json"), sealFile = Path.Combine(dir, "seal_spots.json");
            Assert.True(JToken.DeepEquals(answer["hullNames"], EditorJson.Parse(File.ReadAllText(hullFile))) && JToken.DeepEquals(answer["sealSpots"], EditorJson.Parse(File.ReadAllText(sealFile))),
                        "both read with the campaign");
            string campaign = (string)answer["json"];
            JObject Request(JToken hulls, JToken seals)
            {
                var r = new JObject { ["campaign"] = campaign };
                if (hulls != null)
                    r["hullNames"] = hulls;
                if (seals != null)
                    r["sealSpots"] = seals;
                return r;
            }
            // (A hull names list for another year: the loader's own refusal, and nothing written.)
            var hulls = (JObject)answer["hullNames"].DeepClone();
            string before = File.ReadAllText(hullFile), campaignBefore = File.ReadAllText(Path.Combine(dir, "campaign.json"));
            hulls["year"] = (int)hulls["year"] + 1;
            JToken refused = Body(Post(api, "/api/save", "folder=" + folder, Request(hulls, null).ToString()));
            Assert.True(!(bool)refused["ok"] && refused["errors"].Any(e => ((string)e["text"]).Contains("not the campaign's")), $"another year refused: {refused}");
            Assert.True(File.ReadAllText(hullFile) == before && File.ReadAllText(Path.Combine(dir, "campaign.json")) == campaignBefore, "nothing written");
            // (A first class's list one name shorter, and one SEAL place dropped: both written.)
            hulls = (JObject)answer["hullNames"].DeepClone();
            var first = (JProperty)((JObject)hulls["classes"]).First;
            var names = (JArray)first.Value["names"];
            names.RemoveAt(names.Count - 1);
            var seals = (JObject)answer["sealSpots"].DeepClone();
            string droppedPlace = seals.Properties().First().Name;
            seals.Remove(droppedPlace);
            JToken saved = Body(Post(api, "/api/save", "folder=" + folder, Request(hulls, seals).ToString()));
            Assert.True((bool)saved["ok"] && (bool)saved["baked"]["hullNames"] && (bool)saved["baked"]["sealSpots"], $"saved: {saved}");
            JToken again = Body(Get(api, "/api/campaign", "folder=" + folder));
            Assert.True(JToken.DeepEquals(again["hullNames"], hulls), "the hull names as sent");
            Assert.True(again["sealSpots"][droppedPlace] == null && ((JObject)again["sealSpots"]).Count == seals.Count, "the SEAL places as sent");
            Assert.True(CampaignDefinition.Load(Path.Combine(dir, "campaign.json")).hullNames.classes[first.Name].names.Count == names.Count, "the game reads the new list");
            Assert.True(!Directory.GetFiles(dir).Any(f => f.EndsWith(".tmp") || f.EndsWith(".prev")), "no file left over");
            // ((P2a) The files before kept as .bak, as campaign.json's.)
            Assert.True(File.Exists(hullFile + ".bak") && File.ReadAllText(hullFile + ".bak") == before && File.Exists(sealFile + ".bak"), "the hull names and SEAL places before kept as .bak");
            // (Shapes the game can't read: refused before anything.)
            Assert.True(Post(api, "/api/save", "folder=" + folder, Request(new JArray(1), null).ToString()).Status == 400, "hull names not an object: 400");
            Assert.True(Post(api, "/api/save", "folder=" + folder, Request(null, new JObject { ["x"] = "y" }).ToString()).Status == 400, "SEAL places not numbers: 400");
            // ((P2a) campaign.json can't be moved into place: both sidecars back as they were, after a removal and after a creation.)
            string campaignFile = Path.Combine(dir, "campaign.json");
            void FailsAndPutsBack(JObject request, string what)
            {
                var files = new[] { hullFile, sealFile }.ToDictionary(f => f, f => File.Exists(f) ? File.ReadAllBytes(f) : null);
                string campaignText = File.ReadAllText(campaignFile);
                EditorResponse failed;
                using (new FileStream(campaignFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                    failed = Post(api, "/api/save", "folder=" + folder, request.ToString());
                Assert.True(failed.Status == 500, $"{what}: the save failed ({failed.Status} {Encoding.UTF8.GetString(failed.Bytes)})");
                Assert.True(File.ReadAllText(campaignFile) == campaignText, $"{what}: campaign.json as it was");
                foreach (var f in files)
                    Assert.True(f.Value == null ? !File.Exists(f.Key) : File.Exists(f.Key) && File.ReadAllBytes(f.Key).SequenceEqual(f.Value), $"{what}: {Path.GetFileName(f.Key)} as it was");
                Assert.True(!Directory.GetFiles(dir).Any(f => f.EndsWith(".tmp") || f.EndsWith(".prev")), $"{what}: nothing left behind");
            }
            FailsAndPutsBack(Request(JValue.CreateNull(), JValue.CreateNull()), "a removal");
            // (Taken away, both: the files before kept as .bak.)
            string hullsBefore = File.ReadAllText(hullFile), sealsBefore = File.ReadAllText(sealFile);
            JToken gone = Body(Post(api, "/api/save", "folder=" + folder, Request(JValue.CreateNull(), JValue.CreateNull()).ToString()));
            Assert.True((bool)gone["ok"] && !File.Exists(hullFile) && !File.Exists(sealFile), $"both taken away: {gone}");
            Assert.True(File.ReadAllText(hullFile + ".bak") == hullsBefore && File.ReadAllText(sealFile + ".bak") == sealsBefore, "both kept as .bak");
            Assert.True(CampaignDefinition.Load(Path.Combine(dir, "campaign.json")).hullNames == null, "the game then has none");
            FailsAndPutsBack(Request(hulls, seals), "a creation");
            // ((P2a) A campaign not playable yet: the SEAL places written as sent, in SealBake's style (sorted, indented).)
            var soon = (JObject)EditorJson.Parse(File.ReadAllText(campaignFile));
            soon["comingSoon"] = true;
            campaign = soon.ToString();
            var sent = new JObject { ["zulu"] = new JArray(1.5, 2.5), ["alpha"] = new JArray(3.0, 4.0) };
            JToken soonSaved = Body(Post(api, "/api/save", "folder=" + folder, Request(null, sent).ToString()));
            Assert.True((bool)soonSaved["ok"] && (bool)soonSaved["baked"]["sealSpots"], $"saved: {soonSaved}");
            var written = (JObject)EditorJson.Parse(File.ReadAllText(sealFile));
            Assert.True(JToken.DeepEquals(written, sent) && written.Properties().Select(p => p.Name).SequenceEqual(new[] { "alpha", "zulu" }), $"as sent, sorted: {written}");
        }
        finally
        {
            try { Directory.Delete(player, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
