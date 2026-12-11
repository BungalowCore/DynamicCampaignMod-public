using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;

// 0.25.0 follow-ups item 4: the campaigns renamed ("DCM Pacific 1985: Island by Island", "DCM Pacific 1985: Red Tide",
// ids kept), their difficulty stars out of 5 (campaign.json "stars": 2 and 4), and the two Atlantic 1972 campaigns, blank for now:
// listed, greyed "Coming soon", never started (campaign.json "comingSoon", the header alone).
internal static class CampaignTitleTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));

    // A campaign.json of the given text, loaded; the InvalidDataException's message instead when refused.
    private static (CampaignDefinition Campaign, string Problem) Loaded(string json)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", $"title_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "campaign.json");
        File.WriteAllText(path, json);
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
            Directory.Delete(folder, true);
        }
    }

    // The four campaigns: names, ids (saves keep working), stars, which are coming soon, and the side each is played from.
    public static void TheCampaignsAsNamed()
    {
        var expected = new (string Folder, string Id, string Name, int Stars, bool Soon, string Side, int Year)[]
        {
            ("east_asia_1985", "bungalow.east_asia_1985", "DCM Pacific 1985: Island by Island", 2, false, "blue", 1985),
            // ((1.0.4 tuning, the statistics study's stars) Red Tide 4 → 5, Red Storm Rising 5 → 2.)
            ("pacific_1985_red_tide", "bungalow.pacific_1985_red_tide", "DCM Pacific 1985: Red Tide", 5, false, "red", 1985),
            ("atlantic_1972_hold_the_gap", "bungalow.atlantic_1972_hold_the_gap", "DCM Atlantic 1972: Hold the Gap", 3, false, "blue", 1972),
            ("atlantic_1972_red_storm_rising", "bungalow.atlantic_1972_red_storm_rising", "DCM Atlantic 1972: Red Storm Rising", 2, false, "red", 1972),
        };
        foreach (var e in expected)
        {
            CampaignDefinition c = CampaignDefinition.Load(TestPaths.Campaign(e.Folder));
            Assert.True(c.Id == e.Id && c.name == e.Name, $"{e.Folder}: {c.Id} \"{c.name}\"");
            Assert.True(c.stars == e.Stars && c.StarsText == $"Difficulty {e.Stars} of 5", $"{e.Folder}: {c.stars} stars, \"{c.StarsText}\"");
            Assert.True(c.comingSoon == e.Soon, $"{e.Folder}: coming soon {c.comingSoon}");
            Assert.True(c.PlayerSide(null).id == e.Side && c.OfferedSides().Select(s => s.id).SequenceEqual(new[] { e.Side }), $"{e.Folder}: played as {c.PlayerSide(null).id}");
            Assert.True(c.start.Year == e.Year && c.start.Kind == DateTimeKind.Utc, $"{e.Folder}: starts {c.start:u}");
        }
        // (Their chance still seeded by the old names: the weather, supply and the opening as before the rename.)
        Assert.True(CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).Seed == "Bungalow's Dynamic Campaign Pacific 1985"
                    && CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide")).Seed == "Bungalow's Dynamic Campaign Pacific 1985: Red Tide"
                    && new CampaignDefinition { name = "N" }.Seed == "N", "the seeds kept");
    }

    // "stars": 1 to 5, or left out (0, unrated: no stars shown); anything else refused at load, naming the field.
    public static void StarsAreValidatedAndRead()
    {
        const string head = "{ \"name\": \"T\", \"comingSoon\": true, \"start\": \"1970-01-01T00:00:00Z\", \"sides\": [ { \"id\": \"blue\", \"name\": \"Blue\" } ]";
        foreach (int stars in new[] { 1, 3, 5 })
        {
            var (ok, problem) = Loaded(head + $", \"stars\": {stars} }}");
            Assert.True(ok != null && ok.stars == stars && ok.StarsText == $"Difficulty {stars} of 5", problem ?? $"{stars}: {ok.StarsText}");
        }
        var (unrated, why) = Loaded(head + " }");
        Assert.True(unrated != null && unrated.stars == 0 && unrated.StarsText == null, why ?? "unrated has a text");
        foreach (int stars in new[] { -1, 6, 10 })
        {
            var (_, problem) = Loaded(head + $", \"stars\": {stars} }}");
            Assert.True(problem != null && problem.Contains("\"stars\""), $"{stars} stars: {problem ?? "accepted"}");
        }
        // (A full campaign is checked the same way, before anything else.)
        string full = TestPaths.CampaignForACopy("east_asia_1985").Replace("\"stars\": 2,", "\"stars\": 7,");
        var (_, fullProblem) = Loaded(full);
        Assert.True(fullProblem != null && fullProblem.Contains("\"stars\""), fullProblem ?? "7 stars accepted");
    }

    // A campaign coming soon is its header only: it loads with no bounds, bases or forces (a playable one is refused without them),
    // still needs its start and the side the player will command, and never starts (StateFactory refuses it). (Atlantic 1972: Hold the
    // Gap, built in its file, is playable; Red Storm Rising is still coming soon.)
    public static void ComingSoonCampaignsAreListedNotStarted()
    {
        // (Red Storm Rising was the last folder coming soon, and is playable now: the header alone, a temp file.)
        string header = Path.Combine(Path.GetTempPath(), $"dcm-soon-{Guid.NewGuid():N}.json");
        File.WriteAllText(header, "{ \"name\": \"Soon\", \"stars\": 5, \"comingSoon\": true, \"description\": \"Later.\", \"start\": \"1972-07-01T00:00:00Z\", \"sides\": [ "
                                  + "{ \"id\": \"red\", \"name\": \"Red\", \"nations\": [\"Soviet\"] }, { \"id\": \"blue\", \"name\": \"Blue\", \"nations\": [\"US\"], \"aiOnly\": true } ] }");
        foreach (string folder in new[] { header })
        {
            CampaignDefinition soon = CampaignDefinition.Load(folder);
            Assert.True(soon.comingSoon && soon.bounds == null && soon.bases.Count == 0 && soon.forces.Count == 0, $"{folder}: the header alone");
            Assert.True(!string.IsNullOrWhiteSpace(soon.description) && soon.PlayerSide(null).Playable && soon.PlayerSide(null).nations.Count > 0, $"{folder}: a description and the side to command, with flags");
            try
            {
                StateFactory.Create(soon, new FixedCatalog());
                Assert.True(false, $"{folder}: started");
            }
            catch (InvalidDataException e)
            {
                Assert.True(e.Message.Contains("coming soon"), e.Message);
            }
        }

        const string side = "\"sides\": [ { \"id\": \"blue\", \"name\": \"Blue\" } ]";
        var (_, noStart) = Loaded("{ \"name\": \"T\", \"comingSoon\": true, " + side + " }");
        Assert.True(noStart != null && noStart.Contains("\"start\""), noStart ?? "no start accepted");
        var (_, noSide) = Loaded("{ \"name\": \"T\", \"comingSoon\": true, \"start\": \"1970-01-01T00:00:00Z\", \"sides\": [ { \"id\": \"blue\", \"name\": \"Blue\", \"aiOnly\": true } ] }");
        Assert.True(noSide != null && noSide.Contains("will command"), noSide ?? "no side to command accepted");
        var (_, playable) = Loaded("{ \"name\": \"T\", \"start\": \"1970-01-01T00:00:00Z\", " + side + " }");
        Assert.True(playable != null && playable.Contains("\"bounds\""), playable ?? "a playable header alone accepted");
    }

    // The game's Campaign menu (Game/Patches/CampaignMenuPatch): the stars as its Difficulty (× 20), a campaign coming soon named so and
    // listed after the playable ones, the player's side in the description. The start screen: the stars drawn (the game's star, a Path, not
    // "★"), START disabled for a campaign coming soon with "Coming soon" on hover, no LOAD; every binding a public member of its view model.
    public static void TheMenuAndStartScreenShowStarsAndComingSoon()
    {
        string menu = File.ReadAllText(Path.Combine(Repo, "src", "Game", "Patches", "CampaignMenuPatch.cs"));
        Assert.True(menu.Contains("Difficulty = definition.stars * 20") && menu.Contains("(coming soon)") && menu.Contains("e => !e.ComingSoon")
                    && menu.Contains("Your side: {definition.PlayerSide(null).name}"), "the menu: stars, coming soon last, the side");
        // The playable ones by theatre. ((1.0.4: listed by theatre, not difficulty) Within a
        // theatre the folders' order (the game lists them alphabetically), never the stars: Red Storm Rising at 2 stars stays after Hold the
        // Gap at 3.)
        Assert.True(menu.Contains("entries.Where(e => !e.ComingSoon).OrderBy(e => e.Theatre, StringComparer.Ordinal).Concat(") && !menu.Contains("ThenBy(e => e.Stars)"), "the menu: by theatre only");
        string[] order = new[] { "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial", "east_asia_1985", "pacific_1985_red_tide" }
            .Select(folder => CampaignDefinition.Load(TestPaths.Campaign(folder))).OrderBy(c => c.MenuTheatre, StringComparer.Ordinal).Select(c => c.name).ToArray();
        Assert.True(order.SequenceEqual(new[] { "DCM Black Sea 1985 Tutorial: First Command", "DCM Atlantic 1972: Hold the Gap", "DCM Atlantic 1972: Red Storm Rising", "DCM Pacific 1985: Island by Island", "DCM Pacific 1985: Red Tide" }),
                    string.Join(" | ", order));
        // (Renamed: its random stream stays the old name's.)
        Assert.True(CampaignDefinition.Load(TestPaths.Campaign("black_sea_1985_tutorial")).Seed == "DCM Black Sea 1985: First Command", "the tutorial's seed");

        XDocument start = XDocument.Load(Path.Combine(Repo, "src", "UI", "Start", "StartScreen.xaml"));
        // ((Rework M1d) The view model's rows: the mode cards and presets, StartChoice.)
        string model = (File.ReadAllText(Path.Combine(Repo, "src", "UI", "Start", "StartScreenViewModel.cs"))
                        + File.ReadAllText(Path.Combine(Repo, "src", "UI", "Start", "StartChoice.cs"))).Replace("\r\n", "\n");
        string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        XElement button = start.Descendants().Single(e => Attr(e, "Command") == "{Binding StartCommand}");
        // ((Rework M1d) NEXT: YOUR COMMANDER, its words and a drawn arrow inside the button.)
        Assert.True(Attr(button, "IsEnabled") == "{Binding CanStart}" && Attr(button, "ToolTip") == "{Binding StartTip}"
                    && button.Descendants().Any(e => Attr(e, "Text") == "{Binding StartText}"), "START: disabled, says why");
        Assert.True(model.Contains("public bool CanStart => !ComingSoon;") && model.Contains("ComingSoon ? \"Coming soon\"") && model.Contains("if (ComingSoon)\n                return;"),
                    "CanStart, the tooltip, Start refused");
        XElement stars = start.Descendants().Single(e => Attr(e, "ItemsSource") == "{Binding Stars}");
        Assert.True(Attr(stars, "ToolTip") == "{Binding StarsTip}" && stars.Descendants().Any(e => e.Name.LocalName == "Path" && Attr(e, "Fill") == "{Binding}")
                    && !start.ToString().Contains("★"), "the stars drawn, Difficulty n of 5 on hover");
        Assert.True(start.Descendants().Any(e => Attr(e, "Content") == "All saves" && Attr(e, "Visibility") == "{Binding PlayableVisibility}"), "no LOAD when coming soon");
        // ((Rework M1d: each campaign keeps its one playable side) No side cards: the side and its nations in a line that wraps (NATO's
        // fourteen); a campaign coming soon says so by its title and button, its mode cards greyed.)
        Assert.True(start.Descendants().Any(e => Attr(e, "Text") == "{Binding SideLine}" && Attr(e, "TextWrapping") == "Wrap") && !start.ToString().Contains("{Binding Flags}"),
                    "the side in a line");
        Assert.True(model.Contains("Enabled = CareerOffered && !ComingSoon") && model.Contains("Enabled = !ComingSoon"), "the mode cards greyed when coming soon");
        foreach (Match binding in Regex.Matches(start.ToString(), @"\{Binding (\w+)\b(?![\w.]*, RelativeSource)"))
        {
            string path = binding.Groups[1].Value;
            Assert.True(Regex.IsMatch(model, $@"public [\w<>\.]+ {path}\b"), $"StartScreenViewModel (or its rows) has no public {path}");
        }
        Assert.True(model.Contains("if (!ComingSoon)\n                _listing = _store.List();"), "no save looked for");
    }

    // The old title is gone from what players read (the README, the Workshop page, the mod's description); the history keeps it.
    public static void TheOldTitleIsGone()
    {
        foreach (string file in new[] { "README.md", Path.Combine("mod", "_info.ini"), "ASSETS.md", Path.Combine("docs", "SMOKE-TEST.md") })
        {
            string text = File.ReadAllText(Path.Combine(Repo, file));
            Assert.True(!text.Contains("Bungalow's Dynamic Campaign"), $"{file}: the old title");
        }
        // (Nor is there a "[Dynamic]" mark in the menu any more.)
        foreach (string file in new[] { "README.md", Path.Combine("src", "Plugin.cs"), Path.Combine("docs", "SMOKE-TEST.md") })
            Assert.True(!File.ReadAllText(Path.Combine(Repo, file)).Contains("[Dynamic]"), $"{file}: [Dynamic]");
    }
}

// (1.0.1 jsonHint) A campaign.json that can't be read stays in the CAMPAIGNS menu as "<folder> (can't load)"; its
// description names the file, line and position and Json.NET's message without the path it repeats, says what to do, and the folder.
internal static class CampaignCantLoadTests
{
    private static Exception Refused(string json, out string path)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", $"broken_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        path = Path.Combine(folder, "campaign.json");
        File.WriteAllText(path, json);
        try
        {
            CampaignDefinition.Load(path);
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    public static void ABrokenFileSaysTheLineAndWhy()
    {
        // A comma left out at the end of line 2, as a hand edit leaves it: told on line 3.
        var e = Refused("{\n  \"name\": \"x\"\n  \"stars\": 2\n}", out string path);
        Assert.True(e != null, "the broken file loaded");
        string error = CampaignDefinition.LoadError(e, path);
        Assert.True(error.StartsWith("campaign.json, line 3, position "), error);
        Assert.True(!error.Contains("Path '") && !error.Contains(Path.GetTempPath()) && error.EndsWith("."), error);
        Assert.True(Regex.Matches(error, "line ").Count == 1, $"line told twice: {error}");
    }

    public static void OurOwnRefusalDropsTheFullPath()
    {
        var e = Refused("{ \"id\": \"x\" }", out string path);
        Assert.True(e is InvalidDataException, $"{e?.GetType().Name}: {e?.Message}");
        Assert.True(CampaignDefinition.LoadError(e, path) == "campaign.json: missing \"name\".", CampaignDefinition.LoadError(e, path));
    }

    // The menu's entry as drawn (CampaignMenuPatch: after the readable ones, no stars, Play does nothing).
    public static void TheEntryAsDrawn()
    {
        Assert.True(CampaignDefinition.CantLoadName("east_asia_1985") == "east_asia_1985 (can't load)", CampaignDefinition.CantLoadName("east_asia_1985"));
        string[] text = CampaignDefinition.CantLoadParagraphs("east_asia_1985", "campaign.json, line 214, position 9: Invalid property identifier character: }.");
        Assert.True(text.Length == 4, $"{text.Length} paragraphs");
        Assert.True(text[0] == "Can't load: campaign.json, line 214, position 9: Invalid property identifier character: }.", text[0]);
        Assert.True(text[1] == "The file is damaged or was edited by hand. Undo the edit, or let Steam verify the mod's files. The same text is in BepInEx\\LogOutput.log.", text[1]);
        Assert.True(text[2] == "Folder: dynamic_campaigns\\east_asia_1985" && text[3] == "Dynamic Campaign Mod.", text[2] + " / " + text[3]);
        string menu = File.ReadAllText(Path.Combine(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..")), "src", "Game", "Patches", "CampaignMenuPatch.cs"));
        Assert.True(menu.Contains("Difficulty = 0") && menu.Contains("foreach (Mission entry in unreadable)") && menu.Contains("unreadable.Add(broken)"), "the menu: listed last, no stars");
    }
}
