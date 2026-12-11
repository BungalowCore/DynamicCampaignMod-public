using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// (Campaign editor, the Texts window) A campaign's own wording: campaign.json "wording" laid over copies
// of the mod's awards and commanders (a field left out is the mod's; one campaign's never reaches another's), its refusals named by entry in
// the game's loading and the editor's check, a navy it adds taken by its fleets; the intelligence reports' sentences as keyed texts (the
// mod's file is today's wording, a campaign's sentence used, a bad one refused by the check and falling back in the game with a load note);
// the campaign text keys tied to the code; GET /api/wording's shape; the developer's delete; the page's content policy.
internal static class WordingTests
{
    private const int Port = 8773;
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Mod => Path.Combine(Repo, "mod");
    private static string Shipped => Path.Combine(Mod, "dynamic_campaigns");
    private static string EastAsia => TestPaths.Campaign("east_asia_1985");

    private static JObject EastAsiaJson() => (JObject)EditorJson.Parse(File.ReadAllText(EastAsia));

    // East Asia 1985 loaded as the game loads it, with `change` made to its campaign.json first.
    private static CampaignDefinition Load(Action<JObject> change)
    {
        JObject campaign = EastAsiaJson();
        change(campaign);
        return CampaignDefinition.FromText(campaign.ToString(Formatting.None), EastAsia);
    }

    private static string Refused(Action<JObject> change)
    {
        try
        {
            Load(change);
            return null;
        }
        catch (InvalidDataException e)
        {
            return e.Message;
        }
    }

    private static EditorApi Api(bool allowDelete = false, string player = null)
    {
        CommanderBook.Fallback = Mod;
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = Shipped, PlayerRoot = player, WriteShipped = false, HeightmapPath = TestPaths.Heightmap, ModFolder = Mod,
            WorldFolder = Path.Combine(Mod, "editor", "world"), PageFolder = Path.Combine(Mod, "editor"), Port = Port, HostKind = "dev", AllowDelete = allowDelete,
            Units = () => null, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static Dictionary<string, string> Headers(bool post = false)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = $"localhost:{Port}" };
        if (post)
            headers["X-DCM-Editor"] = "1";
        return headers;
    }

    private static JToken Body(EditorResponse r) => EditorJson.Parse(Encoding.UTF8.GetString(r.Bytes));

    private static JObject Check(Action<JObject> change)
    {
        JObject campaign = EastAsiaJson();
        change(campaign);
        return (JObject)Body(Api().Handle("POST", "/api/check", "folder=east_asia_1985", Headers(post: true), Encoding.UTF8.GetBytes(campaign.ToString(Formatting.None))));
    }

    private static string Errors(JObject check) => string.Join(" | ", check["errors"].Select(e => (string)e["text"]));

    // ---- The merge ----

    // A field left out is the mod's; what is given is the campaign's; an allied award and a navy's citation are added; the mod's books (cached by
    // folder) are untouched, so the next campaign loaded reads the mod's words.
    public static void ACampaignsWordingIsLaidOverTheModsAndGoesNoFurther()
    {
        CampaignDefinition own = Load(c => c["wording"] = JObject.Parse(@"{
            ""awards"": { ""navy_cross"": { ""name"": ""Cross of the Fleet"" }, ""silver_star"": { ""points"": 30, ""deed"": ""A brave deed"" } },
            ""awardNavies"": { ""usn"": { ""signatory"": ""The Admiral"" }, ""kmt_navy"": { ""issuer"": ""The Republic"", ""names"": { ""navy_cross"": ""Order of the Sea"" } } },
            ""alliedAwards"": [ { ""id"": ""allied_test"", ""name"": ""Friendship Medal"", ""points"": 4, ""nation"": ""Japan"" } ],
            ""traits"": { ""aggressive"": { ""text"": ""Goes in hard."" } },
            ""navies"": { ""usn"": { ""name"": ""The Fleet"", ""ranks"": { ""captain"": ""Skipper"" } } } }"));
        AwardBook mod = AwardBook.Load(Mod);
        CommanderBook modPeople = CommanderBook.Load(Mod);
        AwardDefinition cross = own.awards.Award("navy_cross"), star = own.awards.Award("silver_star");
        Assert.True(cross.name == "Cross of the Fleet" && cross.points == mod.Award("navy_cross").points && cross.deed == mod.Award("navy_cross").deed, "a name given, the rest the mod's");
        // (A deed is nothing the game reads: an old file's is left unread, the mod's stays.)
        Assert.True(star.name == mod.Award("silver_star").name && star.points == 30 && star.deed == mod.Award("silver_star").deed, "points given; the name the mod's, a deed not taken");
        NavyAwards usn = own.awards.Navy("usn");
        Assert.True(usn.signatory == "The Admiral" && usn.issuer == mod.Navy("usn").issuer && usn.names.Count == mod.Navy("usn").names.Count, "a navy's citation: the signatory given, the rest the mod's");
        Assert.True(own.awards.Navy("kmt_navy")?.issuer == "The Republic" && own.awards.Navy("kmt_navy").signatory == mod.Navy(AwardBook.Generic).signatory
                    && own.awards.NameIn("kmt_navy", cross) == "Order of the Sea", "a navy's own citation added, what it leaves out the generic navy's");
        Assert.True(own.awards.AllyOf("Japan")?.award == "allied_test" && own.awards.Award("allied_test")?.kind == AwardBook.Allied && own.awards.Award("allied_test").points == 4,
            "an allied award added, and Japan's ally award is the campaign's");
        Assert.True(own.commanders.Trait("aggressive").text == "Goes in hard." && own.commanders.Trait("aggressive").name == modPeople.Trait("aggressive").name
                    && own.commanders.Trait("aggressive").excludes.SequenceEqual(modPeople.Trait("aggressive").excludes), "a trait's text given; its name and what it does the mod's");
        NavyDefinition fleet = own.commanders.Navy("usn");
        Assert.True(fleet.name == "The Fleet" && fleet.ranks["captain"] == "Skipper" && fleet.ranks["flag1"] == modPeople.Navy("usn").ranks["flag1"]
                    && fleet.first.SequenceEqual(modPeople.Navy("usn").first), "a navy renamed, one rank given, the others and the names the mod's");
        // (Nothing of it in the mod's books, nor in the next campaign.)
        Assert.True(mod.Award("navy_cross").name == "Navy Cross" && modPeople.Navy("usn").ranks["captain"] != "Skipper" && mod.AllyOf("Japan").award != "allied_test"
                    && modPeople.Trait("aggressive").text != "Goes in hard.", "the mod's books unchanged");
        CampaignDefinition plain = CampaignDefinition.Load(EastAsia);
        Assert.True(plain.awards.Award("navy_cross").name == "Navy Cross" && plain.commanders.Navy("usn").name == modPeople.Navy("usn").name
                    && plain.awards.Award("allied_test") == null, "the next campaign reads the mod's words");
        Assert.True(plain.awards == mod && plain.commanders == modPeople, "and no wording: the mod's books themselves, as before");
    }

    // A navy the campaign adds: its fleets may name it, its nations' commanders come from it; without it the fleet is refused, naming the navy.
    public static void ANavyTheCampaignAddsIsTakenByItsFleets()
    {
        void NewNavy(JObject c, bool add)
        {
            c["fleets"][0]["navy"] = "kmt_navy";
            if (add)
                c["wording"] = JObject.Parse(@"{ ""navies"": { ""kmt_navy"": { ""name"": ""Nationalist Navy"", ""nations"": [""RoC""],
                    ""ranks"": { ""captain"": ""Captain"", ""captainShort"": ""Capt."", ""flag1"": ""Commodore"", ""flag1Short"": ""Cdre"", ""rear_admiral"": ""Rear Admiral"",
                                 ""rear_admiralShort"": ""RAdm"", ""vice_admiral"": ""Vice Admiral"", ""vice_admiralShort"": ""VAdm"" },
                    ""first"": [""Wei"", ""Chen""], ""last"": [""Lin"", ""Wang""] } } }");
        }
        CampaignDefinition own = Load(c => NewNavy(c, true));
        Assert.True(own.commanders.Navy("kmt_navy")?.name == "Nationalist Navy" && own.commanders.NavyOfNation("RoC")?.id == "kmt_navy", "the new navy, and RoC's commanders from it");
        Assert.True(own.commanders.Navy("kmt_navy").colour == CampaignWording.NewNavyColour, "with the built-in navy's colour");
        string refused = Refused(c => NewNavy(c, false));
        Assert.True(refused != null && refused.Contains("kmt_navy") && refused.Contains("\"wording\""), $"without it: refused, naming the navy ({refused})");
    }

    // ---- The refusals ----

    // Each refusal of the contract, in the game's loading and the editor's check alike, naming the entry.
    public static void WhatTheGameCantReadIsRefusedByName()
    {
        var cases = new (string What, string Wording, string[] Says)[]
        {
            ("an unknown award", @"{ ""awards"": { ""iron_cross"": { ""name"": ""X"" } } }", new[] { "iron_cross", "awards" }),
            ("an unknown trait", @"{ ""traits"": { ""brave"": { ""text"": ""X"" } } }", new[] { "brave", "traits" }),
            ("a new navy with something missing", @"{ ""navies"": { ""kmt_navy"": { ""name"": ""X"", ""nations"": [""RoC""] } } }", new[] { "kmt_navy", "ranks", "first", "last" }),
            ("an allied award without a nation", @"{ ""alliedAwards"": [ { ""id"": ""allied_x"", ""name"": ""X"" } ] }", new[] { "allied_x", "nation" }),
            ("an allied award without a name", @"{ ""alliedAwards"": [ { ""id"": ""allied_x"", ""nation"": ""Japan"" } ] }", new[] { "allied_x", "name" }),
            ("an allied award of the mod's id", @"{ ""alliedAwards"": [ { ""id"": ""navy_cross"", ""name"": ""X"", ""nation"": ""Japan"" } ] }", new[] { "navy_cross", "awards" }),
            ("points not whole", @"{ ""awards"": { ""navy_cross"": { ""points"": 2.5 } } }", new[] { "navy_cross", "2.5", "whole number" }),
            ("points below 0", @"{ ""alliedAwards"": [ { ""id"": ""allied_x"", ""name"": ""X"", ""nation"": ""Japan"", ""points"": -1 } ] }", new[] { "allied_x", "-1", "whole number" }),
            ("a rank no navy has", @"{ ""navies"": { ""usn"": { ""ranks"": { ""commodore"": ""Commodore"" } } } }", new[] { "usn", "commodore", "admiral", "fleet_admiral" }),
            ("a citation naming an unknown award", @"{ ""awardNavies"": { ""usn"": { ""names"": { ""iron_cross"": ""X"" } } } }", new[] { "usn", "iron_cross" }),
        };
        foreach (var (what, wording, says) in cases)
        {
            string refused = Refused(c => c["wording"] = JObject.Parse(wording));
            Assert.True(refused != null && says.All(s => refused.Contains(s)), $"{what}: the game refuses it ({refused})");
            JObject check = Check(c => c["wording"] = JObject.Parse(wording));
            Assert.True(!(bool)check["ok"] && says.All(s => Errors(check).Contains(s)), $"{what}: the check refuses it ({Errors(check)})");
        }
        Assert.True((bool)Check(c => c["wording"] = JObject.Parse(@"{ ""awards"": { ""navy_cross"": { ""points"": 0 } } }"))["ok"], "points of 0: fine");
        Assert.True((bool)Check(c => c["wording"] = JObject.Parse(@"{ ""alliedAwards"": [ { ""id"": ""allied_x"", ""name"": ""X"", ""nation"": ""Japan"" } ] }"))["ok"],
            "an allied award without a deed: fine, nothing reads one");
        // (A name every navy overrides: the check says the game never shows it; a name the game does show (an allied award no navy
        // names) passes without a word.)
        JObject shadowed = Check(c => c["wording"] = JObject.Parse(@"{ ""awards"": { ""navy_cross"": { ""name"": ""Navy Cross of Valour"" } } }"));
        Assert.True((bool)shadowed["ok"] && shadowed["warnings"].Any(w => ((string)w["text"]).Contains("navy_cross") && ((string)w["text"]).Contains("never shows")), shadowed.ToString(Formatting.None));
        AwardBook mod = AwardBook.Load(Mod);
        AwardDefinition shown = mod.awards.FirstOrDefault(a => !mod.Navy("usn").names.ContainsKey(a.id) && a.id != AwardBook.AlliedGeneric);
        Assert.True(shown != null, "(the mod has an award the US Navy doesn't name: an allied one)");
        if (shown != null)
        {
            JObject plain = Check(c => c["wording"] = JObject.Parse($@"{{ ""awards"": {{ ""{shown.id}"": {{ ""name"": ""A New Name"" }} }} }}"));
            Assert.True(!plain["warnings"].Any(w => ((string)w["text"]).Contains("never shows")), $"{shown.id}: {plain.ToString(Formatting.None)}");
        }
    }

    // (The admiral and fleet admiral the game reads when a navy names them: a campaign may word them, in the game's loading and the
    // check alike; a new navy isn't asked for them.)
    public static void ANavysAdmiralRanksCanBeWorded()
    {
        const string wording = @"{ ""navies"": { ""usn"": { ""ranks"": { ""admiral"": ""Admiral"", ""admiralShort"": ""ADM"", ""fleet_admiral"": ""Fleet Admiral"", ""fleet_admiralShort"": ""FADM"" } } } }";
        string refused = Refused(c => c["wording"] = JObject.Parse(wording));
        Assert.True(refused == null, $"the game loads it ({refused})");
        NavyDefinition usn = Load(c => c["wording"] = JObject.Parse(wording)).commanders.Navy("usn");
        Assert.True(usn.Rank(PlayerCommander.AdmiralKey, 1985) == "Admiral" && usn.Rank(PlayerCommander.FleetAdmiralKey, 1985, shortForm: true) == "FADM", "and reads them");
        JObject check = Check(c => c["wording"] = JObject.Parse(wording));
        Assert.True((bool)check["ok"], Errors(check));
    }

    // (A rank the campaign words is its word in every year: the mod's era rank for it (the US Commodore of 1982-85) gives way, the
    // era's other words and the mod's own book untouched.)
    public static void AWordedRankWinsOverTheModsEraRank()
    {
        CommanderBook mod = CommanderBook.Load(Mod);
        Assert.True(mod.Navy("usn").Rank(CommanderBook.Flag1, 1985) == "Commodore", $"(the mod's 1985 one-star: {mod.Navy("usn").Rank(CommanderBook.Flag1, 1985)})");
        NavyDefinition usn = Load(c => c["wording"] = JObject.Parse(@"{ ""navies"": { ""usn"": { ""ranks"": { ""flag1"": ""Rear Admiral (lower half)"" } } } }")).commanders.Navy("usn");
        Assert.True(usn.Rank(CommanderBook.Flag1, 1985) == "Rear Admiral (lower half)" && usn.Rank(CommanderBook.Flag1, 1972) == "Rear Admiral (lower half)", "the campaign's word in 1985 and 1972");
        Assert.True(usn.Rank(CommanderBook.Flag1, 1985, shortForm: true) == "Cdre", $"its short form, not worded, still the era's ({usn.Rank(CommanderBook.Flag1, 1985, shortForm: true)})");
        Assert.True(mod.Navy("usn").Rank(CommanderBook.Flag1, 1985) == "Commodore", "the mod's book unchanged");
    }

    // (A named commander's sentence reworded: the source words stay in front, outside it, so the lines that cut at them still read.)
    public static void ANamedReportKeepsItsSourceWordsInFront()
    {
        Assert.True(IntelReports.NamedText("Signals intercept: a surface group of 4 ships sailed from Vladivostok, heading SW.", "R-Adm.", "Sokolov")
                    == "Signals intercept: a surface group of 4 ships sailed from Vladivostok, heading SW, believed to be under R-Adm. Sokolov.", "the mod's sentence as before");
        CampaignDefinition own = Load(c => c["texts"]["intel.seaNamed"] = "Under {commander}, {report}.");
        string named = IntelReports.NamedText(own, "Signals intercept: a surface group of 4 ships.", "R-Adm.", "Sokolov");
        Assert.True(named == "Signals intercept: Under R-Adm. Sokolov, a surface group of 4 ships.", named);
    }

    // (A landing warning's stage words are the code's, told before the campaign's sentence, and its time is kept on the report: a
    // reworded sentence ("due {when}") still gives the alert line, the away report's short row and the Last stops line.)
    public static void AWarningsStageWordsAndTimeDontHangOnItsWording()
    {
        IntelTexts.Entry port = IntelTexts.Of("intel.landingWarningPort");
        Assert.True(port.Lead == IntelTexts.ReadyWords && !port.Text.Contains("landing warning")
                    && port.Sample == "Intelligence report B2 (signals intercept): landing warning. The enemy is preparing a landing against Sasebo, expected within about 20 hours.", port.Sample);
        var report = new IntelReport
        {
            Warning = WarningKind.Landing, LandingStage = 2, Reliability = 1, Credibility = 2, Source = "SIGINT", Place = "Sasebo",
            Text = "Signals intercept: landing warning. The enemy prepares to land at Sasebo, due within about 20 hours.", WhenText = "within about 20 hours",
        };
        Assert.True(IntelWarnings.Line(report) == "Landing warning, B2: the enemy prepares to land at Sasebo, due within about 20 hours.", IntelWarnings.Line(report));
        Assert.True(IntelWarnings.Short(null, report) == "LANDING WARNING. Sasebo, within about 20 hours.", IntelWarnings.Short(null, report));
        report.Text = "Signals intercept: landing warning. An expected landing at Sasebo, within about 20 hours.";
        Assert.True(IntelWarnings.Short(null, report) == "LANDING WARNING. Sasebo, within about 20 hours.", $"\"expected\" earlier in it: {IntelWarnings.Short(null, report)}");
        Assert.True(IntelWarnings.WithoutWhen("the enemy prepares to land at Sasebo, due within about 20 hours", "within about 20 hours") == "the enemy prepares to land at Sasebo", "the Last stops line: due ... cut");
        Assert.True(IntelWarnings.WithoutWhen("enemy forces are massing in the Norwegian Sea, expected within about 12 hours", "within about 12 hours") == "enemy forces are massing in the Norwegian Sea", "the mod's: as before");
        Assert.True(IntelWarnings.WithoutWhen("a landing at Sasebo is expected within about 6 hours", "within about 6 hours") == "a landing at Sasebo is expected within about 6 hours", "a time in the sentence's own words stays, as before");
        report.WhenText = "";
        report.Vague = true;
        Assert.True(IntelWarnings.Short(null, report) == "LANDING WARNING. In the area of Sasebo.", $"a vague one: no time ({IntelWarnings.Short(null, report)})");
    }

    // ---- The intelligence reports' sentences ----

    // The mod's file holds every compiled-in sentence word for word (so the game reads as it did with or without it), with its group, name and
    // sample; WRITE_INTEL_JSON=1 writes it from them.
    public static void TheModsIntelFileIsTodaysWording()
    {
        string file = Path.Combine(Mod, IntelTexts.Folder, IntelTexts.File);
        if (Environment.GetEnvironmentVariable("WRITE_INTEL_JSON") == "1")
        {
            var text = new StringBuilder();
            text.Append("{\n  \"_about\": \"The Dynamic Campaign Mod's intelligence report sentences (Core/Intel/IntelTexts): the words the game fills in are in braces, "
                        + "and a sentence must keep every one of them. A campaign words its own under the same key in its campaign.json \\\"texts\\\" (the Campaign Editor's Texts window). "
                        + "'group', 'name' and 'sample' are for the editor; the game reads 'key' and 'text'.\",\n  \"sentences\": [\n");
            text.Append(string.Join(",\n", IntelTexts.Builtin.Select(e => "    " + JsonConvert.SerializeObject(new JObject
            {
                ["key"] = e.Key, ["group"] = e.Group, ["name"] = e.Name, ["text"] = e.Text, ["sample"] = e.Sample,
            }, Formatting.None))));
            text.Append("\n  ]\n}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text.ToString());
        }
        JArray sentences = (JArray)JObject.Parse(File.ReadAllText(file))["sentences"];
        Assert.True(sentences.Count == IntelTexts.Builtin.Count, $"{sentences.Count} sentences in the file, {IntelTexts.Builtin.Count} in the code");
        foreach (IntelTexts.Entry e in IntelTexts.Builtin)
        {
            JToken s = sentences.FirstOrDefault(x => (string)x["key"] == e.Key);
            Assert.True(s != null && (string)s["text"] == e.Text && (string)s["group"] == e.Group && (string)s["name"] == e.Name && (string)s["sample"] == e.Sample,
                $"{e.Key}: the file's is the code's ({s})");
            Assert.True(e.Key.StartsWith(IntelTexts.Prefix) && e.Names.Length == e.Values.Length && !e.Sample.Contains("{"), $"{e.Key}: a key, a sample filled in");
        }
        Assert.True(IntelTexts.ModSentences(Mod).All(p => p.Value == IntelTexts.Of(p.Key).Text), "the mod's sentences read from the file");
    }

    // The names a sentence keeps: one dropping or inventing a name is refused, its message naming both; the order and repeats are free.
    public static void ASentenceMustKeepItsNames()
    {
        Assert.True(IntelTexts.Refusal("intel.portSailed", "{base}: {ships} left in a day.") == null, "reordered: fine");
        string dropped = IntelTexts.Refusal("intel.portSailed", "about {ships} sailed in the last day.");
        Assert.True(dropped != null && dropped.Contains("drops {base}") && dropped.Contains("intel.portSailed"), dropped);
        string invented = IntelTexts.Refusal("intel.portSailed", "about {ships} sailed from {port} {base}.");
        Assert.True(invented != null && invented.Contains("{port}") && invented.Contains("doesn't fill in"), invented);
        Assert.True(IntelTexts.Refusal("intel.noSigns", "Nothing stirs.") == null && IntelTexts.Refusal("intel.noSigns", "Nothing at {base}.") != null, "a sentence with no names stays without");
        Assert.True(IntelTexts.Fill("{a} and {b} {a}", ("a", "{b}"), ("b", "x")) == "{b} and x {b}", "filled in one pass");
    }

    // A campaign's own sentence is what its players read; one that drops a name falls back to the mod's in the game, with one load note, and is
    // refused by the check.
    public static void ACampaignsSentenceIsUsedAndABadOneFallsBack()
    {
        CampaignDefinition own = Load(c => c["texts"]["intel.seaSubmarine"] = "periscopes sighted near {place}.");
        Assert.True(IntelTexts.Say(own, "intel.seaSubmarine", ("place", "Kure")) == "periscopes sighted near Kure.", "the campaign's sentence");
        Assert.True(IntelTexts.Say(own, "intel.seaVague", ("place", "off Kure")) == "an enemy naval force off Kure.", "the others the mod's");
        Assert.True(own.LoadNotes.Count(n => n.Contains("intel.")) == 0 && (bool)Check(c => c["texts"]["intel.seaSubmarine"] = "periscopes sighted near {place}.")["ok"], "no note; the check passes");

        CampaignDefinition bad = Load(c => c["texts"]["intel.seaSubmarine"] = "periscopes sighted near {where}.");
        Assert.True(IntelTexts.Say(bad, "intel.seaSubmarine", ("place", "Kure")) == "submarine activity in the area of Kure.", "a bad one: the mod's");
        Assert.True(bad.LoadNotes.Count(n => n.Contains("intel.seaSubmarine")) == 1, $"one load note: {string.Join(" | ", bad.LoadNotes)}");
        JObject check = Check(c => c["texts"]["intel.seaSubmarine"] = "periscopes sighted near {where}.");
        Assert.True(!(bool)check["ok"] && Errors(check).Contains("intel.seaSubmarine") && Errors(check).Contains("drops {place}") && Errors(check).Contains("{where}"), Errors(check));
        JObject unread = Check(c => c["texts"]["guideWarr"] = "typo");
        Assert.True((bool)unread["ok"] && unread["warnings"].Any(w => ((string)w["text"]).Contains("guideWarr")), "a key nothing reads: a warning");

        // (In a report: IntelReportTests' submarine on its sailing, with the campaign's sentence.)
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.texts["intel.seaSubmarine"] = "periscopes sighted near {place}.";
            c.IntelSentences = IntelTexts.ForCampaign(c.FilePath, c.texts, null);
        });
        TaskForce boat = sim.State.TaskForces.First(t => t.SideId == "red" && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "red" && t != boat))
            t.PortId ??= "vladivostok";
        boat.PortId = null;
        boat.Position = new GeoPoint(38, 134);
        boat.SailedAt = sim.State.Now.AddHours(-2);
        boat.SailedFrom = "vladivostok";
        IntelReport r = sim.GradedReports.Make("blue", "red", new Random(1), "SIGINT", kind: ReportKind.GroupAtSea, grade: (0, 1));
        Assert.True(r.Text.StartsWith("Signals intercept: periscopes sighted near ") && sim.State.Messages.Last().Text.StartsWith("Intelligence report A1 (signals intercept): periscopes"), r.Text);
    }

    // ---- The campaign text keys ----

    // CampaignTextKeys is the code's own list: the keys the call sites read, each once, and the names in braces each fallback fills in.
    public static void TheTextKeysAreTheCodes()
    {
        HashSet<string> used = SingleSideTests.KeysTheCodeReads();
        // ((Campaign editor 1.1, P1) The keys kept unread on purpose (CampaignDefinition.KeptUnreadTexts, "guideVictory") are no keys the
        // editor offers: the game reads nothing under them.)
        used.ExceptWith(CampaignDefinition.KeptUnreadTexts);
        var listed = CampaignTextKeys.All.Select(k => k.Name).ToList();
        string missing = string.Join(", ", used.Where(k => !listed.Contains(k))), extra = string.Join(", ", listed.Where(k => !used.Contains(k)));
        Assert.True(missing == "" && extra == "" && listed.Distinct().Count() == listed.Count, $"read but not listed: {missing}; listed but not read: {extra}");
        string src = Path.Combine(Repo, "src");
        foreach (string file in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"(?:\bTx|\.Text)\(""([A-Za-z0-9]+)"",\s*""((?:[^""\\]|\\.)*)"""))
                if (CampaignTextKeys.Of(m.Groups[1].Value) is CampaignTextKeys.Key key)
                    Assert.True(IntelTexts.NamesIn(m.Groups[2].Value).SequenceEqual(key.Names), $"{key.Name}: the code fills in {string.Join(", ", IntelTexts.NamesIn(m.Groups[2].Value))}, the list says {string.Join(", ", key.Names)}");
        Assert.True(CampaignTextKeys.All.All(k => !IntelTexts.IsKey(k.Name)) && CampaignTextKeys.All.All(k => k.Group != null), "none an intel key; each in a group");
    }

    // ---- The host ----

    // GET /api/wording: the mod's three files as they are, the intel sentences with their names and samples, the text keys.
    public static void TheWordingAnswerHasItsShape()
    {
        JObject w = (JObject)Body(Api().Handle("GET", "/api/wording", null, Headers(), null));
        Assert.True(JToken.DeepEquals(w["awards"], EditorJson.Parse(File.ReadAllText(Path.Combine(Mod, "career", "awards.json"))))
                    && JToken.DeepEquals(w["traits"], EditorJson.Parse(File.ReadAllText(Path.Combine(Mod, "commanders", "traits.json"))))
                    && JToken.DeepEquals(w["navies"], EditorJson.Parse(File.ReadAllText(Path.Combine(Mod, "commanders", "navies.json")))), "the three files as they are");
        JArray intel = (JArray)w["intel"];
        Assert.True(intel.Count == IntelTexts.Builtin.Count && intel.All(e => ((string)e["key"]).StartsWith("intel.") && e["group"] != null && e["name"] != null && e["text"] != null
                                                                            && e["names"] is JArray && e["sample"] != null), $"the intel sentences: {intel.First}");
        JToken posted = intel.First(e => (string)e["key"] == "intel.commanderTrait");
        Assert.True(posted["names"].Select(n => (string)n).SequenceEqual(new[] { "commander", "post", "trait" }) && ((string)posted["sample"]).StartsWith("Intelligence report B2"), posted.ToString());
        JArray keys = (JArray)w["textKeys"];
        Assert.True(keys.Count == CampaignTextKeys.All.Count && keys.Any(k => (string)k["key"] == "messageVictory" && k["names"].Select(n => (string)n).SequenceEqual(new[] { "enemy", "besides" })
                                                                                    && (string)k["group"] == CampaignTextKeys.Messages), "the text keys with their names");
    }

    // POST /api/delete: the developer's host only, "mine.<folder>" only, the copy and its own sea regions file gone; the game's host doesn't
    // answer it. The page's files carry the content policy.
    public static void TheDevelopersHostDeletesItsCopiesAndThePageHasItsPolicy()
    {
        string player = Path.Combine(Path.GetTempPath(), "dcm-tests", "wording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(player);
        try
        {
            EditorApi dev = Api(allowDelete: true, player: player);
            EditorResponse copy = dev.Handle("POST", "/api/copy", null, Headers(post: true), Encoding.UTF8.GetBytes("{\"from\":\"east_asia_1985\",\"folder\":\"wcopy\",\"name\":\"W\"}"));
            Assert.True(copy.Status == 200 && File.Exists(Path.Combine(player, "sea_regions_wcopy.json")), Encoding.UTF8.GetString(copy.Bytes));
            Assert.True(dev.Handle("POST", "/api/delete", "folder=east_asia_1985", Headers(post: true), null).Status == 400, "a shipped campaign: refused");
            Assert.True(Api(allowDelete: false, player: player).Handle("POST", "/api/delete", "folder=mine.wcopy", Headers(post: true), null).Status == 404, "the game's host: no such request");
            EditorResponse gone = dev.Handle("POST", "/api/delete", "folder=mine.wcopy", Headers(post: true), null);
            Assert.True(gone.Status == 200 && !Directory.Exists(Path.Combine(player, "wcopy")) && !File.Exists(Path.Combine(player, "sea_regions_wcopy.json")), Encoding.UTF8.GetString(gone.Bytes));
            Assert.True(dev.Handle("POST", "/api/delete", "folder=mine.wcopy", Headers(post: true), null).Status == 404, "twice: none left");
        }
        finally
        {
            try { Directory.Delete(player, true); } catch (IOException) { }
        }
        EditorResponse page = Api().Handle("GET", "/", null, Headers(), null);
        Assert.True(page.Status == 200 && page.Headers.TryGetValue("Content-Security-Policy", out string policy) && policy == EditorApi.PagePolicy, "the page's content policy");
        Assert.True(!Api().Handle("GET", "/api/wording", null, Headers(), null).Headers.ContainsKey("Content-Security-Policy"), "(the API's answers: data, none)");
    }

    // A save leaves out what the campaign no longer changes: empty objects and lists in "wording", and "wording" itself when nothing is left.
    public static void ASaveLeavesOutEmptyWording()
    {
        var campaign = JObject.Parse(@"{ ""name"": ""x"", ""wording"": { ""awards"": { ""navy_cross"": {} }, ""alliedAwards"": [], ""traits"": { ""bold"": { ""text"": ""Bold."" } }, ""navies"": {} } }");
        EditorApi.PruneWording(campaign);
        Assert.True(campaign["wording"].ToString(Formatting.None) == @"{""traits"":{""bold"":{""text"":""Bold.""}}}", campaign.ToString(Formatting.None));
        campaign = JObject.Parse(@"{ ""name"": ""x"", ""wording"": { ""awards"": { ""navy_cross"": {} } } }");
        EditorApi.PruneWording(campaign);
        Assert.True(campaign["wording"] == null, "nothing left: no \"wording\"");
    }
}
