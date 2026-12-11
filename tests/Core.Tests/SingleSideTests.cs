using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.25.0 package A: a campaign played from one side (the other the AI's: "aiOnly", not on the start screen), the Admiralty's code
// names by nation, the player's own landings in the opening SITREP, and the Pacific copy kept in campaign.json "texts".
internal static class SingleSideTests
{
    private static CampaignDefinition _real;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // East Asia 1985 as its campaign.json reads after `edit` (text replacements); an InvalidDataException's message instead when refused.
    // ((0.26) Its line ends read as "\n" whatever the checkout wrote ("\r\n" in a CRLF one): the edits are written so.)
    private static (CampaignDefinition Campaign, string Problem) Edited(params (string From, string To)[] edit)
    {
        string text = TestPaths.CampaignForACopy("east_asia_1985").Replace("\r\n", "\n");
        foreach (var (from, to) in edit)
        {
            Assert.True(text.Contains(from), $"\"{from}\" in campaign.json");
            text = text.Replace(from, to);
        }
        string path = Path.Combine(Path.GetTempPath(), $"dcm_side_{Guid.NewGuid():N}.json");
        File.WriteAllText(path, WithoutSideLists(text));
        try
        {
            return (CampaignDefinition.Load(path), null);
        }
        catch (InvalidDataException e)
        {
            return (null, e.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A copy that changes who plays, without what names the sides or their nations: the load would refuse it for those first (Rework M1c's
    // "careerStarts", "warWill" "starts").
    private static string WithoutSideLists(string json)
    {
        var campaign = Newtonsoft.Json.Linq.JObject.Parse(json);
        campaign.Remove("careerStarts");
        (campaign["warWill"] as Newtonsoft.Json.Linq.JObject)?.Remove("starts");
        return campaign.ToString();
    }

    private const string BlueCard = "\"color\": \"#4A90E2\", \"startingPoints\": 400 }", RedCard = "\"color\": \"#E24A4A\", \"startingPoints\": 400, \"aiOnly\": true }";

    // The sides the start screen shows: all but the "aiOnly" one; a "comingSoon" one is shown, and can't be chosen. The player's side
    // is the first that can be played whatever is asked for.
    public static void StartScreenSidesAreTheOnesOffered()
    {
        Assert.True(Real.OfferedSides().Select(s => s.id).SequenceEqual(new[] { "blue" }) && Real.PlayableSides().Select(s => s.id).SequenceEqual(new[] { "blue" }), "blue alone");
        Assert.True(new[] { null, "", "blue", "red", "nobody" }.All(id => Real.PlayerSide(id).id == "blue"), "blue whatever is asked for");

        var (soon, problem) = Edited((RedCard, "\"color\": \"#E24A4A\", \"startingPoints\": 400, \"comingSoon\": true }"));
        Assert.True(soon != null, problem);
        Assert.True(soon.OfferedSides().Select(s => s.id).SequenceEqual(new[] { "blue", "red" }) && soon.PlayableSides().Select(s => s.id).SequenceEqual(new[] { "blue" }),
                    "coming soon: shown, not playable");
        Assert.True(soon.PlayerSide("red").id == "blue", "and not chosen");

        // Two sides to play: both offered, the one asked for chosen.
        var (both, problem2) = Edited((RedCard, "\"color\": \"#E24A4A\", \"startingPoints\": 400 }"));
        Assert.True(both != null, problem2);
        Assert.True(both.OfferedSides().Count == 2 && both.PlayerSide("red").id == "red" && both.PlayerSide(null).id == "blue", "choose between two");
    }

    // The other way round (the red campaign's data): the AI's side is blue, so the player is red whatever is asked for.
    public static void TheCampaignCanBePlayedFromTheOtherSide()
    {
        var (red, problem) = Edited((BlueCard, "\"color\": \"#4A90E2\", \"startingPoints\": 400, \"aiOnly\": true }"), (RedCard, "\"color\": \"#E24A4A\", \"startingPoints\": 400 }"));
        Assert.True(red != null, problem);
        Assert.True(red.OfferedSides().Select(s => s.id).SequenceEqual(new[] { "red" }), "red alone");
        foreach (string asked in new[] { null, "blue", "red" })
            Assert.True(StateFactory.Create(red, new FixedCatalog(), new StartOptions { PlayerSideId = asked }).PlayerSideId == "red", $"asked for {asked ?? "none"}");
    }

    // A campaign needs two sides (the AI's must be in the data), one of them playable.
    public static void AiOnlyNeedsASideToPlayAndASideToFace()
    {
        var (_, none) = Edited((BlueCard, "\"color\": \"#4A90E2\", \"startingPoints\": 400, \"aiOnly\": true }"));
        Assert.True(none != null && none.Contains("none to play"), none ?? "accepted");
        var (_, soonAndAi) = Edited((BlueCard, "\"color\": \"#4A90E2\", \"startingPoints\": 400, \"comingSoon\": true }"));
        Assert.True(soonAndAi != null && soonAndAi.Contains("none to play"), soonAndAi ?? "accepted");
        // (One side alone: refused before the sides are looked at; only "warWill" comes first, and this copy has dropped what it would trip on.)
        string text = TestPaths.CampaignForACopy("east_asia_1985").Replace("\r\n", "\n");
        int redLine = text.IndexOf("    { \"id\": \"red\"", StringComparison.Ordinal);
        int blueEnd = text.LastIndexOf(",\n", redLine, StringComparison.Ordinal);
        string single = text.Substring(0, blueEnd) + text.Substring(text.IndexOf("\n", redLine, StringComparison.Ordinal));
        string path = Path.Combine(Path.GetTempPath(), $"dcm_single_{Guid.NewGuid():N}.json");
        File.WriteAllText(path, WithoutSideLists(single));
        try
        {
            CampaignDefinition.Load(path);
            Assert.True(false, "one side accepted");
        }
        catch (InvalidDataException e)
        {
            Assert.True(e.Message.Contains("at least two"), e.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The campaign texts' keys the code reads (0.25): Tx, Opt, PT and Ex in the Guide, and Text() on a campaign definition elsewhere.
    internal static HashSet<string> KeysTheCodeReads()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src"));
        var used = new HashSet<string>();
        foreach (string file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"(?:\b(?:Tx|Opt|PT|Ex)|\b(?:Definition|_campaign|campaign)\.Text)\(""([A-Za-z0-9]+)"""))
                used.Add(m.Groups[1].Value);
        // (1.0.1 package 7) And the keys kept on purpose, read nowhere: CampaignDefinition.KeptUnreadTexts.
        used.UnionWith(CampaignDefinition.KeptUnreadTexts);
        return used;
    }

    // Every campaign folder under mod/dynamic_campaigns loads and validates, and its player's side has ranks (the Guide lists them):
    // the coming red campaign is covered by this as soon as its folder exists.
    public static void EveryCampaignFolderLoads()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")));
        List<string> folders = Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "campaign.json"))).Select(Path.GetFileName).ToList();
        Assert.True(folders.Contains("east_asia_1985"), "Pacific 1985 among them");
        HashSet<string> read = KeysTheCodeReads();
        foreach (string folder in folders)
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(folder));
            // (0.25) Each rated, 1 to 5 stars.
            Assert.True(campaign.stars >= 1 && campaign.stars <= CampaignDefinition.MaxStars, $"{folder}: {campaign.stars} stars");
            // (0.25) One coming soon is its header alone (CampaignTitleTests.ComingSoonCampaignsAreListedNotStarted): nothing more to check.
            if (campaign.comingSoon)
                continue;
            Assert.True(campaign.PlayableSides().Count >= 1 && campaign.sides.Count >= 2, $"{folder}: a side to play and one to face");
            Assert.True(campaign.PlayableSides().All(s => campaign.ranks.TryGetValue(s.id, out List<RankDefinition> ranks) && ranks.Count > 0), $"{folder}: ranks for the sides played");
            // (A key nothing reads is a typo: the Guide would show the generic text.)
            // ((The Texts window) An intelligence sentence of its own, "intel.<name>", is read by Intel/IntelTexts.)
            string unread = string.Join(", ", (campaign.texts ?? new Dictionary<string, string>()).Keys.Where(k => !read.Contains(k) && !DynamicCampaignMod.Core.Intel.IntelTexts.IsKey(k)));
            Assert.True(unread == "", $"{folder}: texts nothing reads: {unread}");
            Assert.True(StateFactory.Create(campaign, new FixedCatalog()).PlayerSideId == campaign.PlayerSide(null).id, $"{folder}: starts as its first playable side");
        }
    }

    // The operations' code words go by the side's nations: the Soviet and Chinese list for a side with either, the Western for any other,
    // whichever place the side has in campaign.json.
    public static void CodeNamesFollowTheNations()
    {
        Assert.True(Admiralty.CodeNamesOf(Real.Side("blue"))[0] == "GRANITE" && Admiralty.CodeNamesOf(Real.Side("red"))[0] == "OKEAN", "the two sides");
        Assert.True(Admiralty.CodeNamesOf(new SideDefinition { id = "x", nations = new List<string> { "China" } })[0] == "OKEAN"
                    && Admiralty.CodeNamesOf(new SideDefinition { id = "x", nations = new List<string> { "Japan", "Soviet" } })[0] == "OKEAN", "either nation");
        Assert.True(Admiralty.CodeNamesOf(new SideDefinition { id = "x", nations = new List<string> { "US", "RoC", "South_Korea" } })[0] == "GRANITE"
                    && Admiralty.CodeNamesOf(null)[0] == "GRANITE", "Western, and none");
        // An operation offered to the player of the other side's data takes the list by nation, not by place.
        var (red, problem) = Edited((BlueCard, "\"color\": \"#4A90E2\", \"startingPoints\": 400, \"aiOnly\": true }"), (RedCard, "\"color\": \"#E24A4A\", \"startingPoints\": 400 }"));
        Assert.True(red != null, problem);
        Assert.True(Admiralty.CodeNamesOf(red.Side(red.PlayerSide(null).id))[0] == "OKEAN" && red.sides.FindIndex(s => s.id == "red") == 1, "red is second in the file and still OKEAN");
    }

    // The player's own landings at sea (campaign.json "invasions" of the player's side; the red campaign's) are in the opening SITREP
    // (where each is, what it carries, the base it is for, how long at its speed), the opening notice, and the default intent is
    // offensive; the enemy's landings are not claimed as ours. Pacific 1985 blue has none: its SITREP reads as it always did.
    public static void TheOwnLandingsAreInTheOpening()
    {
        // (With a battalion force of the player's aboard the first landing: a ground template, a force at Vladivostok, and "troops".)
        var (red, problem) = Edited((BlueCard, "\"color\": \"#4A90E2\", \"startingPoints\": 400, \"aiOnly\": true }"), (RedCard, "\"color\": \"#E24A4A\", \"startingPoints\": 400 }"),
            ("\"ground\": {\n    \"units\": [],", "\"ground\": {\n    \"units\": [{ \"id\": \"marines\", \"name\": \"Naval Infantry\", \"side\": \"red\", \"nation\": \"Soviet\", \"strength\": 4, \"landUnits\": [] }],"),
            ("\"forces\": [", "\"forces\": [\n    { \"name\": \"Naval Infantry Brigade\", \"side\": \"red\", \"base\": \"vladivostok\", \"type\": \"Ground\", \"units\": [\"marines x3\"] },"),
            ("\"landing\": \"Pacific Fleet Landing Group\", \"troops\": []", "\"landing\": \"Pacific Fleet Landing Group\", \"troops\": [\"Naval Infantry Brigade\"]"));
        Assert.True(red != null, problem);
        CampaignState state = StateFactory.Create(red, new FixedCatalog());
        Assert.True(state.PlayerSideId == "red", "red plays");
        string sitrep = Story.Opening(state, new FixedCatalog()).Text();
        Assert.True(sitrep.Contains("Pacific Fleet Landing Group, ") && sitrep.Contains(" for Sasebo (about ") && sitrep.Contains(" at its speed)")
                    && (sitrep.Contains("Our landing groups are at sea with troops embarked: ") || sitrep.Contains("Landing forces at sea, loaded and ready: ")),
                    $"our landing groups, their target and their time in:\n{sitrep}");
        Assert.True(sitrep.Contains("South Sea Fleet Landing Squadron, "), "both landings");
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(sitrep, @"Pacific Fleet Landing Group, \d+ battalions? aboard, "), $"the battalions aboard:\n{sitrep}");
        // The group's pace is its slowest ship's, the escort joined to it included: with a Krivak II at 10 kn in the escort, 10 kn.
        FixedCatalog.ShipSpeeds = ini => ini == "wp_skr_krivak2" ? 10 : (double?)null;
        try
        {
            CampaignState slow = StateFactory.Create(red, new FixedCatalog());
            TaskForce landing = slow.TaskForces.First(t => t.Name == "Pacific Fleet Landing Group");
            Assert.True(landing.Ships.Any(s => s.UnitIni == "wp_skr_krivak2") && landing.Ships.Any(s => s.UnitIni != "wp_skr_krivak2"), "the escort joined the landing ships");
            Assert.True(landing.SpeedKnots == 10, $"its speed after the escort joined: {landing.SpeedKnots} kn");
        }
        finally
        {
            FixedCatalog.ShipSpeeds = null;
        }
        Assert.True(!sitrep.Contains("Hold what we have") && sitrep.Contains("Take Sasebo. The landing forces are at sea and loaded"), $"an offensive intent:\n{sitrep}");
        Assert.True(state.Feed.Any(m => m.Level == MessageLevel.Notice && m.Text.Contains("Our landing groups at sea: Pacific Fleet Landing Group for Sasebo")), "the notice");
        // (Not described twice, as an amphibious group.)
        Assert.True(!sitrep.Split('\n').Any(l => l.Contains("Amphibious:") && l.Contains("Pacific Fleet Landing Group")), "once");
        // The landing groups wait for their player: the AI plans no landing for a side it doesn't command.
        Assert.True(!state.AiSides.TryGetValue("red", out DynamicCampaignMod.Core.AI.SideAiState ai) || !ai.Tasks.OfType<DynamicCampaignMod.Core.AI.InvasionTask>().Any(), "no AI task for the player's landings");
    }

    // A story's own commander's intent (campaign.json story.opening.<side>.intent) is kept whether or not the player has landings.
    public static void AStorysIntentIsKept()
    {
        var (red, problem) = Edited((BlueCard, "\"color\": \"#4A90E2\", \"startingPoints\": 400, \"aiOnly\": true }"), (RedCard, "\"color\": \"#E24A4A\", \"startingPoints\": 400 }"));
        Assert.True(red != null, problem);
        red.story.opening["red"] = new OpeningStory { intent = new List<string> { "Strike first, strike hard." } };
        string sitrep = Story.Opening(StateFactory.Create(red, new FixedCatalog()), new FixedCatalog()).Text();
        Assert.True(sitrep.Contains("Strike first, strike hard.") && !sitrep.Contains("Take Sasebo."), sitrep);
    }

    // Pacific 1985 as blue reads exactly as it did before 0.25: the opening SITREP and the messages told with it, pinned by their hash
    // (taken from 0.24.3's output; (0.25) the 43rd Bomb Wing down from six B-52Gs to one since, its only change: "3.6 Air: 16
    // squadrons, 86 aircraft", 91 before, twice; (0.25, carrier air item 3) the situation's line on Seventh Fleet gains ", its carriers'
    // air wings at half strength or less after the retreat", 68 characters, twice; (0.25.0's follow-ups, item 3: the force off Java
    // and the submarine offensive) the enemy's 2.2 now "in the central and south Pacific, between Hawaii, Guam, Japan and Australia, and
    // in the approaches to Darwin", and a new 2.3, "A Soviet surface action group out of Surabaya is believed in the Flores Sea, two
    // days' steaming from Darwin.", the later points renumbered, 167 characters, twice; and, the Novorossiysk Group moved to Cam Ranh
    // Bay, the enemy's 2.1 "the rest lie in Vladivostok, Petropavlovsk, Cam Ranh Bay and the Chinese ports", 14 characters, twice; and
    // (0.25) a P-3C at Wake: "3.6 Air: 17 squadrons, 87 aircraft, at ..., Wake Island, ...", 13 characters, twice; and (Rework F3b-1) 2.5's landing forces nearer Sasebo at 3x and 3.7's depots without Yokosuka, 24 characters fewer); and (1.0 audit, the
    // new start) 1.1 and 1.2 say who holds what in Korea and on Taiwan, and the intent keeps "the sea lanes open", 160 characters, twice).
    // (1.0.1 ibi-start: the JMSDF's Sasebo ships start near the Midway) 1.3 says Midway's group is at sea off southern Kyushu
    // with Escort Flotilla 2 some 50 nm to her north-east and the other flotillas in port; 3.1 and 3.3 place them at sea; read once, 8212
    // characters (7966 before), twice.
    public static void PacificBlueOpeningIsAsItWas()
    {
        CampaignState state = StateFactory.Create(Real, new FixedCatalog());
        string text = Story.Opening(state, new FixedCatalog()).Text() + "\n#" + string.Join("\n", state.Feed.ConvertAll(m => m.Text));
        Assert.True(Story.Hash(text) == OpeningHash && text.Length == OpeningLength, $"the opening changed: hash {Story.Hash(text)}, {text.Length} characters");
    }

    // ((1.0.1, the new starting air forces) 3.6 now "16 squadrons, 30 aircraft" (the 432nd TFW removed, about a third of the aircraft),
    // twice, the same length; with it put back the text hashes as before (-2078968399): nothing else changed.)
    private const int OpeningHash = 1789012701, OpeningLength = 8212;

    // The campaign's own words: a missing key is the generic text, a present one is used, "{name}" is filled in.
    public static void TextsFallBackToTheGenericAndFillIn()
    {
        var campaign = new CampaignDefinition();
        Assert.True(campaign.Text("guideWar", "generic") == "generic", "missing: the fallback");
        campaign.texts["guideWar"] = "  ";
        Assert.True(campaign.Text("guideWar", "generic") == "generic", "blank: the fallback");
        campaign.texts["guideWar"] = "June 1985, {side}: {n} bases.";
        Assert.True(campaign.Text("guideWar", "generic", ("side", "blue"), ("n", "5")) == "June 1985, blue: 5 bases.", "filled in");
        Assert.True(campaign.Text("other", "{enemy} falls", ("enemy", "Sasebo")) == "Sasebo falls", "and in a fallback");
    }

    // The campaign-specific copy lives in campaign.json "texts" (0.25): every key the code reads is in Pacific 1985's (so it reads as it
    // did), every key in it is read by the code (a typo shows), and the Pacific facts are no longer in the code.
    public static void ThePacificCopyIsInTheCampaign()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src"));
        HashSet<string> used = KeysTheCodeReads();
        // ((The Guide's rewrite) 27 keys are read now: eight the new text dropped were deleted from the campaigns. The floor only
        // says the search still finds them.)
        Assert.True(used.Count >= 25, $"{used.Count} keys read");
        string missing = string.Join(", ", used.Where(k => !Real.texts.ContainsKey(k)));
        string unread = string.Join(", ", Real.texts.Keys.Where(k => !used.Contains(k)));
        Assert.True(missing == "" && unread == "", $"keys the code reads that Pacific 1985 lacks: {missing}; keys of Pacific 1985 nothing reads: {unread}");

        string guide = GuideText.Code();
        foreach (string pacific in new[] { "Cam Ranh", "Fleet Admiral", "Rear Admiral", "can't be played yet", "Pearl Harbor, Yokosuka", "Kitty Hawk and Enterprise 1,400", "Rubezh" })
            Assert.True(!guide.Contains(pacific), $"\"{pacific}\" is in campaign.json, not the Guide's code");
        Assert.True(Real.texts["guideEnemy"].Contains("Cam Ranh") && Real.texts["guideWar"].StartsWith("June 1985."), "and there");
        // The red campaign is played in its own: the Guide no longer says the Soviet side can't be played.
        Assert.True(!Real.texts.Values.Any(t => t.Contains("can't be played yet")), "no \"can't be played yet\"");
        // The Guide's ranks are the player's: generated from campaign.json "ranks".
        Assert.True(guide.Contains("RankFlows()") && guide.Contains("Ranks()") && guide.Contains("_campaign.ranks"), "ranks from the campaign");
        foreach (string other in new[] { "VictoryPanelViewModel.cs", "ProcurementViewModel.cs" })
            Assert.True(!File.ReadAllText(Path.Combine(root, "UI", "Strategy", other)).Contains("Tarawa") && !File.ReadAllText(Path.Combine(root, "UI", "Strategy", other)).Contains("Hawaii"), other);
        Assert.True(!File.ReadAllText(Path.Combine(root, "UI", "Ending", "VictoryViewModel.cs")).Contains("Pacific"), "the ending's words");
    }
}

// The Guide's text as the player reads it for Pacific 1985 (0.25): the code's (GuideViewModel.cs) and the campaign's own (campaign.json
// "texts"), the latter with its quotes escaped as C# source writes them, so that a test's phrases match either.
// ((The Guide's rewrite) The code is its three files now, GuideViewModel.cs, GuideEntries.cs and GuidePages.cs: Code() reads them
// all, All() adds the campaign's words.)
internal static class GuideText
{
    public static string With(string code) =>
        code + "\n" + string.Join("\n", CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).texts.Values.Select(t => t.Replace("\"", "\\\"")));

    public static string Code()
    {
        string strategy = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI", "Strategy"));
        return string.Join("\n", new[] { "GuideViewModel.cs", "GuideEntries.cs", "GuidePages.cs" }.Select(f => File.ReadAllText(Path.Combine(strategy, f))));
    }

    public static string All() => With(Code());
}
