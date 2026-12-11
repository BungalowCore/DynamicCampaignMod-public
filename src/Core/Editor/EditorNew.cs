using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // ((Campaign setup, package 5) A new campaign on an empty map: what the old flat editor's New
    // campaign box made (tools/EditorExport MakeDraft, new-campaign.ps1), made here by the host in the player's own campaigns, so that a player
    // needs no developer's step: the campaign written, checked by the game's own loader and its land baked before the folder is there at all.
    // The countries a side may hold are the land bake's (GET /api/countries).
    internal sealed partial class EditorApi
    {
        // (The request's own limits: a theatre smaller than this is no theatre to fight a campaign over, and the
        // game's units start long after 1900.)
        public const int EarliestYear = 1900;
        public const double LeastTheatreDegrees = 3;

        // (MakeDraft's side ids. Not its colours: the game reads no side's "color".)
        private static readonly string[] NewSideIds = { "blue", "red" };

        // (MakeDraft's names: a bake country whose game nation goes by another name. A country with neither is land only: its side's hexes,
        // and its divisions under the country's own name, which then has no template, as before.)
        private static readonly Dictionary<string, string> NationOfCountry = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USSR"] = "Soviet", ["United States"] = "US", ["United Kingdom"] = "UK", ["East Germany"] = "DDR", ["West Germany"] = "Germany", ["Czechoslovakia"] = "Czech",
            ["New Zealand"] = "NewZealand", ["North Korea"] = "North_Korea", ["South Korea"] = "South_Korea", ["Taiwan"] = "RoC", ["Saudi Arabia"] = "Saudi",
            ["South Africa"] = "South_Africa", ["Yemen"] = "South_Yemen",
        };

        private sealed class NewSide
        {
            public string name;
            public List<string> nations, countries;
            public bool? played;
        }

        private sealed class NewRequest
        {
            public string folder, name, start;
            // ((Campaign editor 1.1) "Tables from": the folder of one of the mod's own campaigns whose rows for the new campaign's
            // nations are copied into it (EditorNewTables); null or "": none.
            public string tablesFrom;
            public GeoBounds bounds;
            public List<NewSide> sides;
        }

        // ---- Countries ----

        // Every country the land bake knows: the keys a campaign's "landNations" may have.
        private EditorResponse CountriesAnswer()
        {
            List<string> names;
            try
            {
                names = LandBaker.CountryNamesOf(Options.WorldFolder);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is JsonException)
            {
                return Error(500, $"The land can't be baked here: {e.Message}");
            }
            return Json(new JObject { ["countries"] = new JArray(names.Cast<object>().ToArray()) });
        }

        // ---- A new campaign ----

        // Why a folder name can't be a campaign of the player's (a copy's or a new one's), or null. The same words for both.
        private static string FolderRefused(string folder)
        {
            if (folder != null && folder.EndsWith(".", StringComparison.Ordinal))
                return $"\"{folder}\" can't be a campaign folder: Windows drops a '.' at the end of a folder name.";
            if (!ValidFolderName(folder))
                return $"\"{folder}\" can't be a campaign folder: letters, digits, '.', '_' and '-' only.";
            // ("mine.<folder>" is how the editor names a player's folder that a shipped one shares: EditorApi.Find.)
            if (folder.StartsWith(MyCampaigns.IdPrefix, StringComparison.OrdinalIgnoreCase))
                return $"\"{folder}\" can't be a campaign folder: it may not start with \"{MyCampaigns.IdPrefix}\".";
            // (The campaign's id, "mine.<folder>", names its saves' folder and its generated files' (Game/Session/Saves.FolderOf, GameFiles.
            // CampaignFolder): the game's CampaignMain cuts that path at its first "campaigns", and Windows paths stop at 260 characters.)
            if (folder.IndexOf("campaigns", StringComparison.OrdinalIgnoreCase) >= 0)
                return $"\"{folder}\" can't be a campaign folder: the game misreads a folder name with \"campaigns\" in it.";
            if (folder.Length > MaxCopyFolder)
                return $"\"{folder}\" is too long for a campaign folder: {MaxCopyFolder} characters at most.";
            return null;
        }

        // Why the folder is taken (a campaign of either root, a folder of that name, or the sea regions file its campaign would get), or null.
        private string FolderTaken(string folder, string root)
        {
            if (Find(folder) != null || Roots().Any(r => Directory.Exists(Path.Combine(r.Root, folder))))
                return $"there is already a campaign \"{folder}\": choose another folder name.";
            if (File.Exists(Path.Combine(root, $"sea_regions_{folder}.json")))
                return $"there is already a sea regions file sea_regions_{folder}.json: choose another folder name.";
            return null;
        }

        // The new campaign made in the player's campaigns as `folder`: refused in plain words (400) for a request the game couldn't play, (409)
        // for a folder taken; else written, loaded by the game's own loader and its land baked in a folder of its own beside the campaigns, then
        // moved into place whole: a refusal or a failed bake leaves nothing behind.
        private EditorResponse NewCampaign(string text)
        {
            var timer = Stopwatch.StartNew();
            NewRequest request;
            try
            {
                request = JsonConvert.DeserializeObject<NewRequest>(text);
            }
            catch (JsonException e)
            {
                return Error(400, $"the new campaign's request isn't JSON: {e.Message}");
            }
            if (request == null)
                return Error(400, "the new campaign's request is empty.");
            if (FolderRefused(request.folder) is string badFolder)
                return Error(400, badFolder);
            if (string.IsNullOrEmpty(Options.PlayerRoot))
                return Error(403, "this host keeps no campaigns of the player's.");
            if (NewRefused(request, out DateTime start) is string refused)
                return Error(400, refused);
            JObject tablesSource = TablesSource(request.tablesFrom, out string noTables);
            if (noTables != null)
                return Error(400, noTables);
            string root = Path.GetFullPath(Options.PlayerRoot), dir = Path.Combine(root, request.folder);
            // (Asked first, so that a folder already taken costs no bake; asked again as the folder is moved into place.)
            lock (_writeLock)
                if (FolderTaken(request.folder, root) is string taken)
                    return Error(409, taken);
            JObject campaign = NewCampaignJson(request, start);
            JObject tables = tablesSource == null ? new JObject() : CopyTables(campaign, tablesSource);
            // (A name no campaign folder can have ('~': ValidFolderName), so that neither the game's menu nor the editor's list takes it
            // for a campaign while it is made, nor if it is ever left behind.)
            string staging = Path.Combine(root, "~editor-new-" + Guid.NewGuid().ToString("N"));
            int cells = 0;
            long bakeMs = 0;
            // (The staging folder is this request's own, so it is written and baked outside the write lock: a whole-world bake takes many
            // seconds, and the saves, copies and deletes of other tabs need not wait it out. One bake at a time all the same (_bakeLock,
            // the save's too), since each holds hundreds of MB, which the game's Mono heap doesn't hand back. The save takes _bakeLock inside
            // _writeLock, so this takes them one after the other, never one inside the other.)
            try
            {
                lock (_bakeLock)
                {
                    Directory.CreateDirectory(staging);
                    string json = EditorJson.HouseStyle(campaign);
                    // (Loaded as the file it will be, in its folder: the game's own words when it refuses.)
                    CampaignDefinition definition;
                    try
                    {
                        definition = CampaignDefinition.FromText(json, Path.Combine(dir, CampaignFile));
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        return Error(422, $"the new campaign doesn't load, nothing was made: {e.Message}");
                    }
                    // (The land baked as the save bakes it: only when a side holds land. A theatre where neither side's countries have land
                    // bakes to no cells, which the game plays as a war at sea: LandMap.)
                    if (definition.landNations.Count > 0)
                    {
                        var bake = Stopwatch.StartNew();
                        try
                        {
                            Heightmap heights = LandBaker.LandHeights(definition, Options.HeightmapPath);
                            cells =LandBaker.BakeCampaign(definition, heights, HeightmapHash(), Options.WorldFolder, staging).Map.Cells.Count;
                        }
                        catch (Exception e) when (!(e is OutOfMemoryException))
                        {
                            return Error(422, $"The land bake failed, nothing was made: {e.Message}");
                        }
                        bakeMs = bake.ElapsedMilliseconds;
                    }
                    File.WriteAllText(Path.Combine(staging, CampaignFile), json, Utf8);
                }
                // (Another request may have taken the folder while this one baked: the first to move it in wins, the other is told.)
                lock (_writeLock)
                {
                    if (FolderTaken(request.folder, root) is string takenSince)
                        return Error(409, takenSince);
                    Directory.Move(staging, dir);
                }
            }
            finally
            {
                if (Directory.Exists(staging))
                    Delete(staging);
            }
            return Json(new JObject
            {
                ["folder"] = request.folder, ["key"] = MyCampaigns.IdPrefix + request.folder,
                ["landCells"] = cells, ["bakeMs"] = bakeMs, ["ms"] = timer.ElapsedMilliseconds,
                // (The rows copied from "tablesFrom", by key.)
                ["tables"] = tables,
            });
        }

        private static void Delete(string dir)
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // (A folder of its own beginning "~editor-new-", which no list shows: left as it is.)
            }
        }

        // Why the request can't be made into a campaign, or null: its start, name, theatre and two sides (the countries' names the bake's).
        private string NewRefused(NewRequest request, out DateTime start)
        {
            start = default;
            if (string.IsNullOrWhiteSpace(request.name))
                return "the new campaign needs a name.";
            // (The brief's: the name as the game's own files take it, nothing its ini reader cuts off or a section's brackets.)
            if (IniText.AsGameReads(request.name) != request.name || request.name.Contains("[") || request.name.Contains("]"))
                return $"the name \"{request.name}\" can't have ; # // [ or ] (the game's files would read it wrong).";
            if (string.IsNullOrWhiteSpace(request.start)
                || !DateTime.TryParse(request.start, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out start))
                return $"\"{request.start}\" is no start date and time (2026-05-04T06:00:00Z).";
            if (start.Year < EarliestYear)
                return $"the war can't start before {EarliestYear} ({start:yyyy-MM-dd}).";
            GeoBounds b = request.bounds;
            if (b == null || new[] { b.latMin, b.latMax, b.lonMin, b.lonMax }.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
                return "the new campaign needs its theatre (\"bounds\": latMin, latMax, lonMin, lonMax).";
            if (b.latMin < -90 || b.latMax > 90)
                return "the theatre can't reach past the poles (latitudes from 90 S to 90 N).";
            if (b.lonMin < -180 || b.lonMin >= 180 || b.lonMax - b.lonMin > 360)
                return "the theatre's west edge must lie between 180 W and 180 E (its east edge may pass 180), and it can't be wider than the world.";
            if (b.latMax - b.latMin < LeastTheatreDegrees || b.lonMax - b.lonMin < LeastTheatreDegrees)
                return $"the theatre must be at least {LeastTheatreDegrees:0} degrees from south to north and from west to east.";
            if (request.sides == null || request.sides.Count != 2)
                return "the new campaign needs two sides.";
            if (request.sides.Any(s => s == null || string.IsNullOrWhiteSpace(s.name)))
                return "each side needs a name.";
            if (string.Equals(request.sides[0].name.Trim(), request.sides[1].name.Trim(), StringComparison.OrdinalIgnoreCase))
                return $"the two sides can't both be called \"{request.sides[0].name.Trim()}\".";
            IReadOnlyList<string> gameNations = Options.Nations?.Invoke() ?? Array.Empty<string>();
            foreach (NewSide side in request.sides)
            {
                if (side.nations == null || !side.nations.Any(n => !string.IsNullOrWhiteSpace(n)))
                    return $"\"{side.name.Trim()}\" needs a nation (a game nation such as US, Japan, Soviet).";
                // (By the exact name, as the game's files give it.)
                if (gameNations.Count > 0 && side.nations.FirstOrDefault(n => !gameNations.Contains(n)) is string unknown)
                    return $"\"{side.name.Trim()}\" has the nation \"{unknown}\", which this game doesn't have.";
            }
            List<string> countries = null;
            foreach (NewSide side in request.sides)
                foreach (string country in side.countries ?? new List<string>())
                {
                    try
                    {
                        countries ??= LandBaker.CountryNamesOf(Options.WorldFolder);
                    }
                    catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is JsonException)
                    {
                        return $"The land can't be baked here: {e.Message}";
                    }
                    if (!countries.Contains(country))
                        return $"\"{side.name.Trim()}\" has the country \"{country}\", which is no country the editor knows (it takes the Natural Earth country names).";
                }
            if (request.sides[0].countries?.Intersect(request.sides[1].countries ?? new List<string>()).FirstOrDefault() is string both)
                return $"\"{both}\" can't be the land of both sides.";
            if (!request.sides.Any(s => s.played != false))
                return "one side at least must be the player's (neither is played).";
            return null;
        }

        // The campaign.json of a new campaign, as MakeDraft wrote it: its sides blue and red, the theatre, the land grid's origin at the
        // theatre's middle, each country's side (no "view": the globe then frames the whole theatre, GlobeFraming.FramesTheatre), the countries' nations, five starter division templates for each of them and for each nation of a side with land, an empty land war and
        // rail, no bases nor forces.
        private JObject NewCampaignJson(NewRequest request, DateTime start)
        {
            GeoBounds b = request.bounds;
            // (The middle, rounded as MakeDraft's so that the file reads plainly; a continuous longitude as the bounds', past 180 past the date
            // line: the loader wants the grid's origin inside the bounds as they are written.)
            double lat = Math.Round((b.latMin + b.latMax) / 2, 2), lon = Math.Round((b.lonMin + b.lonMax) / 2, 2);
            var sides = new JArray();
            var landNations = new JObject();
            var countries = new JObject();
            var templateNations = new List<string>();
            // (The host's nations, the game's; a host with none: the sides' own.)
            IReadOnlyList<string> host = Options.Nations?.Invoke();
            var gameNations = new HashSet<string>(host != null && host.Count > 0 ? host : request.sides.SelectMany(s => s.nations), StringComparer.Ordinal);
            for (int i = 0; i < 2; i++)
            {
                NewSide side = request.sides[i];
                var entry = new JObject
                {
                    ["id"] = NewSideIds[i], ["name"] = side.name.Trim(),
                    ["nations"] = new JArray(side.nations.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Cast<object>().ToArray()),
                };
                // (Not played: the AI's side, which the start screen doesn't offer.)
                if (side.played == false)
                    entry["aiOnly"] = true;
                sides.Add(entry);
                // (A side with land: its own nations get the starters too. A land unit takes one of its side's nations when the country it
                // stands in has no game nation (Mongolia for the Soviets), and without a template of that nation no unit could ever be saved.)
                if (side.countries != null && side.countries.Count > 0)
                    foreach (string nation in side.nations.Where(n => !string.IsNullOrWhiteSpace(n)))
                        if (!templateNations.Contains(nation))
                            templateNations.Add(nation);
                foreach (string country in (side.countries ?? new List<string>()).Distinct())
                {
                    landNations[country] = NewSideIds[i];
                    // (MakeDraft's rule: a country gets the game nation of its name, when the game has one; its divisions take it.)
                    string nation = NationOfCountry.TryGetValue(country, out string named) ? named : country;
                    if (gameNations.Contains(nation))
                    {
                        countries[country] = new JObject { ["nation"] = nation };
                        if (!templateNations.Contains(nation))
                            templateNations.Add(nation);
                    }
                }
            }
            JToken N(double v) => new JValue(v);
            return new JObject
            {
                ["id"] = MyCampaigns.IdPrefix + request.folder,
                ["name"] = request.name.Trim(),
                ["description"] = "",
                ["start"] = start.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["bounds"] = new JObject { ["latMin"] = N(b.latMin), ["latMax"] = N(b.latMax), ["lonMin"] = N(b.lonMin), ["lonMax"] = N(b.lonMax) },
                ["sides"] = sides,
                ["bases"] = new JArray(),
                ["forces"] = new JArray(),
                ["divisionTemplates"] = new JArray(Starters(templateNations).Cast<object>().ToArray()),
                ["landNations"] = landNations,
                ["landGridOrigin"] = new JArray(N(lat), N(lon)),
                ["landWar"] = new JObject
                {
                    // ((Campaign editor 1.1, P2a) The land war's own defaults, the ones the loader fills in when the keys are left
                    // out, written as the draft's: never a copy that could drift from them.)
                    ["pocketKm"] = Plain(LandWarDefinition.DefaultPocketKm), ["garrison"] = Plain(LandWarDefinition.DefaultGarrison), ["countries"] = countries,
                    ["rail"] = new JObject { ["nodes"] = new JArray(), ["links"] = new JArray() },
                },
            };
        }

        // MakeDraft's plain starting numbers for each nation's five kinds of division, for the designer to change: without a template of its
        // nation and type the game refuses a unit.
        // (A whole number written as one, "50" not "50.0", as the draft always had it.)
        private static JValue Plain(double v) => v == Math.Floor(v) && Math.Abs(v) < 1e15 ? new JValue((long)v) : new JValue(v);

        // ((Campaign editor 1.1, P2a) One table, served to the page too (GET /api/vocab "divisionStarters"), which gives a nation added in Setup
        // the same five: the page keeps no copy.)
        public static readonly (string Type, int Attack, int Defence, double Armour, int Organisation)[] StarterKinds =
            { ("infantry", 6, 10, 0.1, 60), ("mechanised", 9, 9, 0.4, 60), ("armour", 11, 7, 0.65, 60), ("marines", 7, 8, 0.2, 60), ("airborne", 7, 6, 0.1, 65) };

        private static IEnumerable<JObject> Starters(IEnumerable<string> nations) =>
            nations.SelectMany(n => StarterKinds.Select(k => new JObject
            {
                ["nation"] = n, ["type"] = k.Type, ["attack"] = k.Attack, ["defence"] = k.Defence, ["armour"] = k.Armour, ["organisation"] = k.Organisation,
            }));
    }
}
