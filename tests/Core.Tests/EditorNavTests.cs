using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using Newtonsoft.Json.Linq;

// ((Campaign editor 1.1, P2c part 3; the design page tools/GlobeEditor/places.html, part G) tools/NavCheck's five tests in the host's Check
// (EditorApi.CheckSea), as warnings, only when asked ("sea": the page's Check window): each on a small made-up campaign that has the fault and
// on one that hasn't (the Black Sea tutorial, with one thing changed), and the shipped campaigns with what they get and how long it takes.
internal static class EditorNavTests
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "..", ".."));
    private static string Shipped => Path.Combine(Repo, "mod", "dynamic_campaigns");
    private const string Tutorial = "black_sea_1985_tutorial";
    private static string TutorialDir => Path.Combine(Shipped, Tutorial);

    private static EditorApi Api()
    {
        CommanderBook.Fallback = Path.Combine(Repo, "mod");
        return new EditorApi(new EditorOptions
        {
            ShippedRoot = Shipped, PlayerRoot = Path.GetTempPath(), HeightmapPath = TestPaths.Heightmap,
            WorldFolder = Path.Combine(Repo, "mod", "editor", "world"), Port = 8773, HostKind = "dev",
            Units = () => null, Nations = () => new[] { "US", "Soviet" },
        });
    }

    private static JObject TutorialJson() => (JObject)EditorJson.Parse(File.ReadAllText(Path.Combine(TutorialDir, "campaign.json")));

    // The sea warnings of a campaign's text: the Check's own list of them (EditorCheck.Sea), the loader's warnings the same with or without them,
    // and none without being asked.
    private static List<string> SeaWarnings(EditorApi api, JObject campaign)
    {
        string text = campaign.ToString();
        EditorCheck plain = api.Check(TutorialDir, text), sea = api.Check(TutorialDir, text, sea: true);
        Assert.True(plain.Ok && sea.Ok, $"the made-up campaign loads: {string.Join(" | ", plain.Errors.Concat(sea.Errors))}");
        Assert.True(plain.Sea == null && sea.Sea != null && sea.Warnings.SequenceEqual(plain.Warnings), "the sea checks in their own list, only when asked");
        return sea.Sea;
    }

    // A base of the tutorial copied under another id and name, at another place (its runway taken along).
    private static void AddBase(JObject campaign, string from, string id, string name, double lat, double lon)
    {
        var b = (JObject)campaign["bases"].First(x => (string)x["id"] == from).DeepClone();
        b["id"] = id;
        b["name"] = name;
        b["lat"] = lat;
        b["lon"] = lon;
        if (b["field"] is JObject field) { field["lat"] = lat; field["lon"] = lon; }
        ((JArray)campaign["bases"]).Add(b);
    }

    // 1. Water at bases (NavCheck :41-51): a port with no navigable cell within the grid's reach; an airfield needs none.
    public static void APortWithNoWaterIsWarnedOfAnAirfieldIsNot()
    {
        EditorApi api = Api();
        Assert.True(!SeaWarnings(api, TutorialJson()).Any(w => w.Contains("has no water")), "the tutorial as shipped: no port without water");
        JObject c = TutorialJson();
        AddBase(c, "sinop", "inland", "Inland Port", 39.0, 33.5);
        AddBase(c, "sinop_field", "inland_field", "Inland Field", 39.0, 33.6);
        List<string> got = SeaWarnings(api, c);
        Assert.True(got.Contains("Inland Port has no water a ship can reach."), $"the port inland, in plain words: {string.Join(" | ", got)}");
        Assert.True(!got.Any(w => w.StartsWith("Inland Field") && w.Contains("water")), "an airfield needs no water");
    }

    // 2. Garrison room (NavCheck :55-65): Battles.LandSpots places fewer than Invasions.MostDefenders.
    public static void ABaseWithNoRoomForItsGarrisonIsWarned()
    {
        EditorApi api = Api();
        Assert.True(!SeaWarnings(api, TutorialJson()).Any(w => w.Contains("no room ashore")), "the tutorial as shipped: room ashore for every garrison");
        JObject c = TutorialJson();
        c["ground"]["garrisonSize"]["NavalBase"]["troops"] = 3000;
        List<string> got = SeaWarnings(api, c);
        Assert.True(got.Contains("Sinop has no room ashore for its garrison.") && got.Contains("Sevastopol has no room ashore for its garrison."),
                    $"three thousand troops at each naval base: no room: {string.Join(" | ", got)}");
        Assert.True(!got.Any(w => w.StartsWith("Varna ") && w.Contains("no room")), "a port's own garrison still fits");
    }

    // 3. Port egress afloat (NavCheck :70-90): the egress Orders.Egress gives in water not even NavGrid.ShallowWaterDepthM deep.
    public static void APortWhoseShipsSailIntoShallowWaterIsWarned()
    {
        EditorApi api = Api();
        Assert.True(!SeaWarnings(api, TutorialJson()).Any(w => w.StartsWith("Ships leaving")), "the tutorial as shipped: every port's ships sail out afloat");
        JObject c = TutorialJson();
        // (The Sivash behind the Crimea's isthmus: the game's grid finds water there, and no water a ship floats in within its reach.)
        AddBase(c, "varna", "sivash", "Sivash Port", 45.55, 34.15);
        List<string> got = SeaWarnings(api, c);
        Assert.True(got.Contains("Ships leaving Sivash Port would sail out into shallow or no water."), $"said: {string.Join(" | ", got)}");
    }

    // 4. Forces at sea (NavCheck :94-103): "at" in another sea from its home base. Without the tutorial's straits the Aegean is another sea.
    public static void AForceAtSeaInAnotherSeaFromItsHomeIsWarned()
    {
        EditorApi api = Api();
        JObject apart = TutorialJson();
        apart.Remove("straits");
        Assert.True(!SeaWarnings(api, apart).Any(w => w.Contains("different sea")), "the tutorial without straits: its group at sea in the Black Sea, as its home");
        JObject c = TutorialJson();
        c.Remove("straits");
        c["forces"].First(f => (string)f["name"] == "Submarine Patrol East")["at"] = new JArray(39.0, 25.0);
        List<string> got = SeaWarnings(api, c);
        Assert.True(got.Contains("Submarine Patrol East starts at sea in a different sea from its home Sinop."), $"said: {string.Join(" | ", got)}");
        // (With the straits carved, the Aegean is the Black Sea's: nothing to say.)
        JObject joined = TutorialJson();
        joined["forces"].First(f => (string)f["name"] == "Submarine Patrol East")["at"] = new JArray(39.0, 25.0);
        Assert.True(!SeaWarnings(api, joined).Any(w => w.Contains("different sea")), "the straits carved: the same sea");
    }

    // 4: as NavCheck makes it, navigable first. A force far inland gets no sea warning (the page's "sits on land" alone: rules.js
    // problems), however near a sea SameSea's snap finds; one on water no ship can sail (the tutorial's Gulf of İzmir corner, -16 m, in a cell the
    // grid leaves out) gets NavCheck's NOT NAVIGABLE in plain words.
    public static void AForceOnLandGetsNoSeaWarningOneOnUnsailableWaterDoes()
    {
        EditorApi api = Api();
        JToken Sub(JObject c) => c["forces"].First(f => (string)f["name"] == "Submarine Patrol East");
        foreach (double[] inland in new[] { new[] { 40.0, 34.0 }, new[] { 39.0, 33.5 } })
        {
            JObject c = TutorialJson();
            Sub(c)["at"] = new JArray(inland[0], inland[1]);
            List<string> got = SeaWarnings(api, c);
            Assert.True(!got.Any(w => w.StartsWith("Submarine Patrol East")), $"on land at {inland[0]}, {inland[1]}: no sea warning: {string.Join(" | ", got)}");
        }
        JObject shoal = TutorialJson();
        Sub(shoal)["at"] = new JArray(38.425, 27.125);
        List<string> said = SeaWarnings(api, shoal);
        Assert.True(said.Contains("Submarine Patrol East starts where no ship can sail.") && !said.Any(w => w.Contains("different sea")),
                    $"on water no ship can sail: said, once: {string.Join(" | ", said)}");
    }

    // 5. Patrol reachability (the cheap test NavCheck accepts, :144-146): every point navigable and in its force's sea.
    public static void APatrolWithAPointItsShipsCannotReachIsWarned()
    {
        EditorApi api = Api();
        JObject Patrol(params double[][] points)
        {
            JObject c = TutorialJson();
            c["patrols"] = new JArray(new JObject { ["force"] = "Submarine Patrol East", ["points"] = new JArray(points.Select(p => new JArray(p[0], p[1]))) });
            return c;
        }
        const string Words = "The patrol route of Submarine Patrol East has a point its ships cannot reach.";
        Assert.True(!SeaWarnings(api, Patrol(new[] { 43.0, 36.0 }, new[] { 42.5, 34.0 }, new[] { 43.5, 33.0 })).Contains(Words), "every point at sea in its sea: nothing said");
        Assert.True(SeaWarnings(api, Patrol(new[] { 43.0, 36.0 }, new[] { 39.0, 33.5 })).Contains(Words), "a point inland: said");
        JObject apart = Patrol(new[] { 43.0, 36.0 }, new[] { 39.0, 25.0 });
        apart.Remove("straits");
        Assert.True(SeaWarnings(api, apart).Contains(Words), "a point in another sea: said");
    }

    // Only when asked: the check after an edit and a save run none of them; /api/check?sea=1 does, in the answer's own "sea" list, no error.
    public static void TheSeaChecksRunOnlyWhenAsked()
    {
        EditorApi api = Api();
        JObject c = TutorialJson();
        AddBase(c, "sinop", "inland", "Inland Port", 39.0, 33.5);
        string text = c.ToString();
        EditorCheck plain = api.Check(TutorialDir, text);
        Assert.True(plain.Sea == null && !plain.Warnings.Any(w => w.Contains("has no water")) && !plain.Answer().ContainsKey("sea"), "a plain check: none, no \"sea\" list");
        JToken Asked(string query) => EditorJson.Parse(Encoding.UTF8.GetString(api.Handle("POST", "/api/check", query,
            new Dictionary<string, string> { ["Host"] = "localhost:8773", ["X-DCM-Editor"] = "1" }, Encoding.UTF8.GetBytes(text)).Bytes));
        JToken with = Asked($"folder={Tutorial}&sea=1"), without = Asked($"folder={Tutorial}");
        bool Has(JToken a) => a["sea"] is JArray l && l.Any(w => (string)w["text"] == "Inland Port has no water a ship can reach.");
        Assert.True((bool)with["ok"] && Has(with) && !with["warnings"].Any(w => ((string)w["text"]).Contains("has no water")),
                    $"?sea=1: in the answer's own \"sea\" list, not the loader's warnings; the campaign still loads: {with}");
        Assert.True(!Has(without) && without["sea"] == null, "without it: no \"sea\" list");
    }

    // The shipped campaigns: no sea warning (as tools/NavCheck finds no problem in them), and the Check's time without and with them (cold: the
    // theatre's heights read and its grid built; warm: kept), printed.
    public static void TheShippedCampaignsGetNoSeaWarning()
    {
        var bad = new List<string>();
        foreach (string id in Directory.GetDirectories(Shipped).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal))
        {
            string dir = Path.Combine(Shipped, id), text = File.ReadAllText(Path.Combine(dir, "campaign.json"));
            EditorApi api = Api();
            api.Check(dir, text);
            var t = Stopwatch.StartNew();
            EditorCheck plain = api.Check(dir, text);
            long before = t.ElapsedMilliseconds;
            t.Restart();
            api.Check(dir, text, sea: true);
            long cold = t.ElapsedMilliseconds;
            t.Restart();
            EditorCheck warm = api.Check(dir, text, sea: true);
            long again = t.ElapsedMilliseconds;
            List<string> added = warm.Sea;
            Console.WriteLine($"    {id}: the Check {before} ms; with the sea checks {cold} ms the first time, {again} ms after; {added.Count} sea warnings");
            bad.AddRange(added.Select(w => $"{id}: {w}"));
        }
        Assert.True(bad.Count == 0, string.Join(" | ", bad));
    }
}
