using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // (Sea sectors in the editor, package 2) The sea regions travel with the campaign: a check or save of
    // { "campaign", "regions" } runs the loader on the pair and writes both or neither; the sectors' fill (SectorMap.Bake) and the supply lanes
    // (LaneNetwork.Build over the depot chain) worked out from the pair as the game would, without writing anything, for the page to draw.
    internal sealed partial class EditorApi
    {
        // A request's campaign and, when it came with them, its sea regions (Regions null: the file on disk, as before) and the file they are
        // written to (worked out by ResolveRegions).
        private sealed class SeaPair
        {
            public string Campaign;
            public JObject Regions;
            public string RegionsText, RegionsFile;
            // ((Campaign editor 1.1, P2a) The campaign's own two sidecars when the page sends them: hull_names.json and
            // seal_spots.json as they are to be written (their text; "null": the file taken away), read with the campaign and saved with it, all
            // or nothing. Not sent (null here): the files stay as they are.)
            public string HullNamesText, SealSpotsText;
        }

        // A body as the page sends it: campaign.json's text, or { "campaign": "<its text>", "regions": <the regions object or null> }. (Told
        // apart by the first key alone: a campaign.json never starts with "campaign", and its text, a few MB, is not parsed twice.) Null and why
        // in `bad` when the regions aren't what the game reads.
        private static SeaPair ReadPair(string body, out string bad)
        {
            bad = null;
            if (!StartsWithCampaignKey(body))
                return new SeaPair { Campaign = body };
            JObject wrapper;
            try
            {
                wrapper = EditorJson.Parse(body) as JObject;
            }
            catch (JsonException e)
            {
                bad = $"the request isn't JSON: {e.Message}";
                return null;
            }
            if (wrapper == null || wrapper["campaign"]?.Type != JTokenType.String || wrapper.Properties().Any(p => !PairKeys.Contains(p.Name)))
            {
                bad = "the request is { \"campaign\": \"<campaign.json's text>\", \"regions\": <the sea regions or null>, \"hullNames\": <hull_names.json or null>, "
                      + "\"sealSpots\": <seal_spots.json or null> } (the last three each left out to leave it as it is).";
                return null;
            }
            var pair = new SeaPair { Campaign = (string)wrapper["campaign"] };
            if (!Sidecars(wrapper, pair, out bad))
                return null;
            JToken regions = wrapper["regions"];
            if (regions == null || regions.Type == JTokenType.Null)
                return pair;
            if (!(regions is JObject obj))
            {
                bad = "the sea regions must be one object { ... }.";
                return null;
            }
            string text = obj.ToString(Formatting.None);
            try
            {
                if (JsonConvert.DeserializeObject<SeaRegionsDefinition>(text) == null)
                    throw new JsonSerializationException("no regions in it");
            }
            catch (JsonException e)
            {
                bad = $"the sea regions aren't JSON the game reads: {e.Message}";
                return null;
            }
            pair.Regions = obj;
            pair.RegionsText = text;
            return pair;
        }

        private static readonly string[] PairKeys = { "campaign", "regions", "hullNames", "sealSpots" };

        // ((Campaign editor 1.1, P2a) The sidecars of a request, each read as the game reads its file: hull_names.json as HullNamesDefinition
        // (CampaignDefinition.FromText; the load then checks it with the campaign), seal_spots.json as a ring and beach by place
        // (AdmiraltySeal.ReadBakedSpots: [ring lat, lon, beach lat, lon], or [] where no ring was found). Null: taken away.)
        private static bool Sidecars(JObject wrapper, SeaPair pair, out string bad)
        {
            bad = null;
            if (wrapper.TryGetValue("hullNames", out JToken names))
            {
                if (names.Type != JTokenType.Null && !(names is JObject))
                {
                    bad = "the hull names must be one object { ... }, or null.";
                    return false;
                }
                try
                {
                    JsonConvert.DeserializeObject<HullNamesDefinition>(names.ToString(Formatting.None));
                }
                catch (JsonException e)
                {
                    bad = $"the hull names aren't what the game reads: {e.Message}";
                    return false;
                }
                pair.HullNamesText = names.ToString(Formatting.None);
            }
            if (wrapper.TryGetValue("sealSpots", out JToken spots))
            {
                Dictionary<string, double[]> read = null;
                try
                {
                    read = spots.Type == JTokenType.Null ? null : spots is JObject ? spots.ToObject<Dictionary<string, double[]>>() : throw new JsonSerializationException("not one object");
                }
                catch (Exception e) when (e is JsonException || e is ArgumentException || e is FormatException || e is InvalidCastException)
                {
                    bad = $"the SEAL landing places must be {{ \"<place>\": [ring lat, lon, beach lat, lon] }}, or null: {e.Message}";
                    return false;
                }
                // (Only what the game can't read is refused: it would drop every ring of the file. An entry of fewer than four numbers it
                // reads as "no ring there", as it reads [].)
                pair.SealSpotsText = spots.ToString(Formatting.None);
            }
            return true;
        }

        private static bool StartsWithCampaignKey(string body)
        {
            if (string.IsNullOrEmpty(body) || body.TrimStart().FirstOrDefault() != '{')
                return false;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(body)))
                    return reader.Read() && reader.TokenType == JsonToken.StartObject && reader.Read() && reader.TokenType == JsonToken.PropertyName
                           && (string)reader.Value == "campaign";
            }
            catch (JsonException)
            {
                return false;
            }
        }

        // The file a pair's regions are written to, and campaign.json's "seaRegions" set to it where it changes (the pair's Campaign rewritten):
        // the file the campaign names when no other campaign of its root names it too; else, or when it names none or a name that is no file
        // beside the campaign folders (a path elsewhere: nothing is ever written outside the roots), its own "sea_regions_<folder>.json" (the
        // other campaigns keep theirs). Null when done, else why not (another campaign names that own file).
        private static string ResolveRegions(string dir, SeaPair pair)
        {
            if (pair.Regions == null)
                return null;
            JObject campaign;
            try
            {
                campaign = EditorJson.Parse(pair.Campaign) as JObject;
            }
            catch (JsonException)
            {
                campaign = null;
            }
            // (Not a campaign the loader reads: the check says why.)
            if (campaign == null)
                return null;
            string root = Path.GetDirectoryName(dir), folder = Path.GetFileName(dir), own = OwnRegionsFile(dir);
            string named = campaign["seaRegions"]?.Type == JTokenType.String ? ((string)campaign["seaRegions"]).Trim() : null;
            bool Others(string file) => SharingRegions(root, file).Any(o => !string.Equals(o, folder, StringComparison.OrdinalIgnoreCase));
            string target = named != null && ValidFolderName(named) && !Directory.Exists(Path.Combine(root, named)) && !Others(named) ? named : own;
            if (target == own && Others(own))
                return $"{own}, this campaign's own sea regions file, is named by {string.Join(", ", SharingRegions(root, own).Where(o => o != folder))}: "
                       + "give that campaign another file first.";
            if (target != named)
            {
                campaign["seaRegions"] = target;
                pair.Campaign = campaign.ToString(Formatting.Indented);
            }
            pair.RegionsFile = target;
            return null;
        }

        private static string OwnRegionsFile(string dir) => $"sea_regions_{Path.GetFileName(dir)}.json";

        // (/api/check) The check of either shape: a pair is checked together. ((Campaign editor 1.1, P2c part 3) `sea`: with tools/NavCheck's
        // five tests, CheckSea.)
        private EditorResponse CheckAnswer(string dir, string body, bool sea = false)
        {
            SeaPair pair = ReadPair(body, out string bad);
            if (pair == null)
                return Error(400, bad);
            string refused = ResolveRegions(dir, pair);
            EditorCheck check = Check(dir, pair.Campaign, pair.RegionsText, pair.HullNamesText, sea);
            if (refused != null)
                check.Errors.Add(refused);
            return Json(check.Answer());
        }

        // A pair's regions written to their temporary file in the house style, keeping the old file's number text: its path.
        private static string PrepareRegions(string dir, SeaPair pair)
        {
            string target = Path.Combine(Path.GetDirectoryName(dir), pair.RegionsFile), temporary = target + ".tmp";
            var parsed = (JObject)pair.Regions.DeepClone();
            if (File.Exists(target))
            {
                try
                {
                    EditorJson.KeepNumberText(parsed, EditorJson.Parse(File.ReadAllText(target)));
                }
                catch (JsonException)
                {
                    // (The file before doesn't parse: nothing to keep.)
                }
            }
            File.WriteAllText(temporary, EditorJson.HouseStyle(parsed), Utf8);
            return temporary;
        }

        // ---- The fill and the lanes, worked out without writing ----

        // (The previews take turns, never the write lock: a save waits for none of them. A request waiting for its turn that a newer one for
        // the same campaign has replaced gives up (409) as its turn comes: the page only wants the latest. Internal so that the tests can hold
        // a turn and watch the tickets given out: EditorSeaTests.AnOlderWaitingRequestIsDropped.)
        internal readonly object _fillLock = new object(), _lanesLock = new object();
        private readonly Dictionary<string, long> _latest = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        internal long _tickets;

        private long Ticket(string key)
        {
            lock (_latest)
                return _latest[key] = ++_tickets;
        }

        private bool Replaced(string key, long ticket)
        {
            lock (_latest)
                return _latest.TryGetValue(key, out long latest) && latest != ticket;
        }

        private static EditorResponse ReplacedAnswer() => Error(409, "a newer request for this campaign came in: this one was dropped.");

        // (The theatre's heights, its straits carved, and its routes' grid, kept for the last bounds and straits asked for: about half a second
        // to read, a few MB.)
        private readonly object _heightsLock = new object();
        private string _heightsKey;
        private Heightmap _heights;
        private NavGrid _nav;

        private static string HeightsKeyOf(CampaignDefinition d)
        {
            var text = new StringBuilder();
            text.Append(R(d.bounds.latMin)).Append(' ').Append(R(d.bounds.latMax)).Append(' ').Append(R(d.bounds.lonMin)).Append(' ').Append(R(d.bounds.lonMax));
            foreach (StraitDefinition strait in d.straits ?? new List<StraitDefinition>())
                text.Append('|').Append(string.Join(" ", strait.points.Select(p => R(p[0]) + "," + R(p[1]))));
            return text.ToString();
        }

        private (Heightmap Heights, NavGrid Nav) HeightsFor(CampaignDefinition d, bool nav)
        {
            string key = HeightsKeyOf(d);
            lock (_heightsLock)
            {
                if (_heightsKey != key)
                {
                    _heights = Heightmap.Load(d.bounds, Options.HeightmapPath).Carve(d.straits);
                    _nav = null;
                    _heightsKey = key;
                }
                if (nav && _nav == null)
                    _nav = new NavGrid(_heights, d.bounds);
                return (_heights, _nav);
            }
        }

        // ((Campaign editor 1.1, P2c part 3; the design page tools/GlobeEditor/places.html, part G "NEW CHECKS") tools/NavCheck's five tests
        // of the campaign's places against the sea, as warnings of their own (EditorCheck.Sea: the game loads the campaign whatever they find), on the theatre's own heights
        // and routes' grid (HeightsFor: the straits carved, kept for the last bounds and straits), each by the game's own functions as NavCheck
        // calls them (tools/NavCheck/Program.cs, the line named beside each), in NavCheck's order:
        // 1. water at bases (:41-51): a port or naval base with no navigable cell within NavGrid's reach (TryNearestSea); an airfield needs none;
        // 2. garrison room (:55-65): Battles.LandSpots finds fewer land places round the base than Invasions.MostDefenders puts ashore;
        // 3. port egress afloat (:70-90): a port's egress (Orders.Egress, where a sortie sails out to and a port battle starts it) in water not even
        //    NavGrid.ShallowWaterDepthM deep (shallow only is tolerated, as NavCheck tolerates it). A port with no water at all is test 1's;
        // 4. forces at sea (:94-103): a force's "at" on water no ship can sail (NavGrid.IsNavigable), or else in another sea basin from its home
        //    base (NavGrid.SameSea). One on land stays the page's own "sits on land" (rules.js problems), alone;
        // 5. patrol reachability (:134-151): NavCheck runs the campaign a minute and asks whether each enemy patrol got a route; this is the cheap
        //    test it accepts in its place (:144-146), for every patrol: each point navigable and in the same sea as its force (at sea, or in its
        //    home port).
        // Never thrown: a theatre the heights can't be read for says so as one warning.
        private void CheckSea(CampaignDefinition d, EditorCheck check)
        {
            // (In the answer's own "sea" list (EditorCheck.Sea), not among the loader's warnings.)
            List<string> said = check.Sea = new List<string>();
            NavGrid nav;
            Heightmap heights;
            try
            {
                (heights, nav) = HeightsFor(d, nav: true);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                said.Add($"The sea checks could not run here: {e.Message}");
                return;
            }
            string Name(BaseDefinition b) => string.IsNullOrWhiteSpace(b.name) ? b.id : b.name;
            GeoPoint At(BaseDefinition b) => new GeoPoint(b.lat, b.lon);
            foreach (BaseDefinition b in d.bases.Where(b => b.kind != BaseKind.AirBase))
                if (!nav.TryNearestSea(At(b), out _, out _))
                    said.Add($"{Name(b)} has no water a ship can reach.");
            foreach (BaseDefinition b in d.bases)
            {
                int wanted = Invasions.MostDefenders(d, b);
                if (wanted > 0 && Battles.LandSpots(nav, At(b), wanted).Count < wanted)
                    said.Add($"{Name(b)} has no room ashore for its garrison.");
            }
            foreach (BaseDefinition b in d.bases.Where(b => b.kind != BaseKind.AirBase))
                if (Orders.Egress(nav, At(b)) is GeoPoint egress && !nav.IsOpenWater(egress, NavGrid.ShallowWaterDepthM))
                    said.Add($"Ships leaving {Name(b)} would sail out into shallow or no water.");
            // (Test 4 as NavCheck makes it, :99-102: navigable first, the same sea only then (SameSea snaps both ends within a degree, so a force
            // far inland would find "a sea"). Not navigable: on land by the page's own test (rules.js problems, maps.isLand: a height above 0)
            // the page's "sits on land" alone; on water no ship can sail (a shoal, a lake, a cell the grid leaves out), this one.)
            foreach (ForceDefinition f in d.forces.Where(f => f.at != null && f.at.Length == 2))
            {
                var p = new GeoPoint(f.at[0], f.at[1]);
                if (!nav.IsNavigable(p))
                {
                    if (heights.At(p.Lat, p.Lon) <= 0)
                        said.Add($"{f.name} starts where no ship can sail.");
                }
                else if (d.Base(f.@base) is BaseDefinition home && !nav.SameSea(p, At(home)))
                    said.Add($"{f.name} starts at sea in a different sea from its home {Name(home)}.");
            }
            foreach (PatrolDefinition p in d.patrols)
            {
                ForceDefinition f = d.forces.FirstOrDefault(x => x.name == p.force);
                GeoPoint? from = f?.at != null && f.at.Length == 2 ? new GeoPoint(f.at[0], f.at[1]) : d.Base(f?.@base ?? "") is BaseDefinition home ? At(home) : (GeoPoint?)null;
                if (from == null)
                    continue;
                if ((p.points ?? new List<double[]>()).Any(q => q == null || q.Length != 2 || !nav.IsNavigable(new GeoPoint(q[0], q[1])) || !nav.SameSea(new GeoPoint(q[0], q[1]), from.Value)))
                    said.Add($"The patrol route of {p.force} has a point its ships cannot reach.");
            }
        }

        // (The last few fills by their inputs (SectorMap.InputsHash): the lanes and the preview of the same regions share one.)
        private readonly List<(string Key, SectorMap Map)> _fills = new List<(string, SectorMap)>();
        private const int KeptFills = 4;

        private SectorMap Fill(CampaignDefinition d, Heightmap heights)
        {
            string key = SectorMap.InputsHash(d) + "|" + Options.HeightmapPath;
            lock (_fills)
                if (_fills.FirstOrDefault(f => f.Key == key).Map is SectorMap kept)
                    return kept;
            SectorMap map = SectorMap.Bake(d, heights);
            lock (_fills)
            {
                _fills.RemoveAll(f => f.Key == key);
                _fills.Add((key, map));
                if (_fills.Count > KeptFills)
                    _fills.RemoveAt(0);
            }
            return map;
        }

        // The pair loaded as the game loads it. `loose`: when the loader refuses it for anything else than its sectors' own rules (a region in no
        // fleet yet, while it is being drawn), the sectors are made from the regions as ValidateSectors makes them (the regions in their file's
        // order), the fill's own rules checked in the loader's words: the fill needs no fleets. Null and the loader's words in `error`.
        private CampaignDefinition PairDefinition(string dir, SeaPair pair, bool loose, out string error)
        {
            error = null;
            string path = Path.Combine(dir, CampaignFile), text = pair.Campaign;
            if (pair.Regions != null)
            {
                // (Read from the pair's regions whatever name the text gives: a name only, nothing read or written by it.)
                try
                {
                    if (EditorJson.Parse(text) is JObject obj && !(obj["seaRegions"]?.Type == JTokenType.String && ValidFolderName(((string)obj["seaRegions"]).Trim())))
                    {
                        obj["seaRegions"] = OwnRegionsFile(dir);
                        text = obj.ToString(Formatting.None);
                    }
                }
                catch (JsonException e)
                {
                    error = $"{CampaignFile}: {e.Message}";
                    return null;
                }
            }
            else if (RegionsFileOf(text) is string named && !ValidFolderName(named))
            {
                error = $"{path}: \"seaRegions\" names {named}, which isn't beside the campaign folders.";
                return null;
            }
            try
            {
                return CampaignDefinition.FromText(text, path, pair.RegionsText);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                error = e.Message;
                if (!loose)
                    return null;
            }
            return LooseDefinition(dir, path, text, pair, ref error);
        }

        private static CampaignDefinition LooseDefinition(string dir, string path, string text, SeaPair pair, ref string error)
        {
            CampaignDefinition raw;
            SeaRegionsDefinition regions;
            try
            {
                raw = JsonConvert.DeserializeObject<CampaignDefinition>(text);
                string named = RegionsFileOf(text), file = named == null ? null : Path.Combine(Path.GetDirectoryName(dir), named);
                regions = pair.RegionsText != null ? JsonConvert.DeserializeObject<SeaRegionsDefinition>(pair.RegionsText)
                    : file != null && File.Exists(file) ? JsonConvert.DeserializeObject<SeaRegionsDefinition>(File.ReadAllText(file)) : null;
            }
            catch (JsonException)
            {
                // (The loader's own words, already in `error`.)
                return null;
            }
            if (raw == null || raw.bounds == null || raw.bounds.latMin >= raw.bounds.latMax || raw.bounds.lonMin >= raw.bounds.lonMax)
                return null;
            raw.FilePath = path;
            // (The loader's rules for what the fill reads, in its words: CampaignDefinition.Validate's straits, ValidateSectors' regions.)
            foreach (StraitDefinition strait in raw.straits ?? new List<StraitDefinition>())
                if (strait.points == null || strait.points.Count < 2 || strait.points.Any(p => p == null || p.Length != 2 || !raw.bounds.Contains(p[0], p[1])))
                {
                    error = $"{path}: strait \"{strait.name}\" needs at least two [lat, lon] points inside the campaign bounds.";
                    return null;
                }
            bool Id(string id) => !string.IsNullOrWhiteSpace(id) && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-');
            var sectors = new List<SectorDefinition>();
            foreach (SeaRegionDefinition region in regions?.regions ?? new List<SeaRegionDefinition>())
            {
                if (region == null || !Id(region.id) || string.IsNullOrWhiteSpace(region.name))
                {
                    error = $"{path}: a sector needs an \"id\" (letters, digits, '_' and '-') and a \"name\".";
                    return null;
                }
                if (region.areas == null || region.areas.Count == 0 || region.areas.Any(a => a == null || a.Count < 3 || a.Any(p => p == null || p.Length != 2)))
                {
                    error = $"{path}: sector \"{region.id}\" needs \"areas\": polygons of three [lat, lon] points or more.";
                    return null;
                }
                sectors.Add(new SectorDefinition { id = region.id, name = region.name, areas = region.areas });
            }
            if (sectors.GroupBy(s => s.id).FirstOrDefault(g => g.Count() > 1) is IGrouping<string, SectorDefinition> twice)
            {
                error = $"{path}: sector id \"{twice.Key}\" is used twice.";
                return null;
            }
            if (sectors.Count > SectorMap.MostSectors)
            {
                error = $"{path}: {sectors.Count} sectors; at most {SectorMap.MostSectors}.";
                return null;
            }
            raw.sectors = sectors;
            error = null;
            return raw;
        }

        // POST /api/sectors/preview: the fill of the pair's sectors as a save would bake it (SectorMap.Bake on the game's heights), in the shape
        // of /api/sectors, written nowhere; "ms" the time it took. A fill the game refuses (a sector with no sea of its own) is a 422 in its words.
        private EditorResponse SectorsPreview(string dir, string body)
        {
            var timer = Stopwatch.StartNew();
            SeaPair pair = ReadPair(body, out string bad);
            if (pair == null)
                return Error(400, bad);
            string key = "fill:" + dir;
            long ticket = Ticket(key);
            lock (_fillLock)
            {
                if (Replaced(key, ticket))
                    return ReplacedAnswer();
                CampaignDefinition definition = PairDefinition(dir, pair, loose: true, out string error);
                if (definition == null)
                    return Error(422, error);
                if (definition.comingSoon || definition.sectors == null || definition.sectors.Count == 0)
                    return JsonText("{\"none\":true}");
                SectorMap map;
                try
                {
                    map = Fill(definition, HeightsFor(definition, nav: false).Heights);
                }
                catch (InvalidDataException e)
                {
                    return Error(422, e.Message);
                }
                string json = SectorsJson(map, definition);
                return JsonText(json.Substring(0, json.Length - 1) + ",\"ms\":" + timer.ElapsedMilliseconds + "}");
            }
        }

        // (The last lanes worked out for each campaign, by the pair's text: the page asks again after every edit, mostly of other things.)
        private readonly Dictionary<string, (string Key, byte[] Bytes)> _lanes = new Dictionary<string, (string, byte[])>(StringComparer.OrdinalIgnoreCase);

        // POST /api/lanes: the supply lanes as the game draws them as the campaign starts (CampaignSim: the bases' holders campaign.json's, the
        // sectors filled from the pair, the depot chain, LaneNetwork.Build's routes round the land, their corners rounded over water), written
        // nowhere: each lane's side, place in the chain, ends and line; and the destinations with no lane, and why. The pair must load (its
        // fleets give the chain): else a 422 in the loader's words.
        private EditorResponse LanesAnswer(string dir, string body)
        {
            var timer = Stopwatch.StartNew();
            SeaPair pair = ReadPair(body, out string bad);
            if (pair == null)
                return Error(400, bad);
            string key = "lanes:" + dir, inputs = LandMap.Fnv(Utf8.GetBytes(pair.Campaign + "\n" + (pair.RegionsText ?? "-")));
            lock (_lanes)
                if (_lanes.TryGetValue(dir, out var kept) && kept.Key == inputs)
                    return new EditorResponse { Bytes = kept.Bytes };
            long ticket = Ticket(key);
            lock (_lanesLock)
            {
                if (Replaced(key, ticket))
                    return ReplacedAnswer();
                CampaignDefinition definition = PairDefinition(dir, pair, loose: false, out string error);
                if (definition == null)
                    return Error(422, error);
                if (definition.comingSoon)
                    return Json(new JObject { ["lanes"] = new JArray(), ["unreached"] = new JArray(), ["ms"] = timer.ElapsedMilliseconds });
                var (heights, nav) = HeightsFor(definition, nav: true);
                var state = new CampaignState { Definition = definition };
                // (As StateFactory.Create: every base its campaign.json side's at the start.)
                foreach (BaseDefinition b in definition.bases)
                    state.BaseOwner[b.id] = b.side;
                try
                {
                    state.Sectors = definition.sectors.Count > 0 ? Fill(definition, heights) : null;
                }
                catch (InvalidDataException e)
                {
                    return Error(422, e.Message);
                }
                // (As CampaignSim: a fallback depot only one with a way by sea to the fleet base, the routes' search once a pair.)
                var routes = new Dictionary<string, bool>();
                state.SeaRoute = (a, b) =>
                {
                    string pairKey = string.CompareOrdinal(a, b) < 0 ? a + ">" + b : b + ">" + a;
                    if (!routes.TryGetValue(pairKey, out bool found) && state.Base(a) is BaseDefinition x && state.Base(b) is BaseDefinition y)
                        routes[pairKey] = found = nav.FindPath(state.Position(x), state.Position(y)) is List<GeoPoint> route && route.Count >= 2;
                    return found;
                };
                LaneNetwork network = LaneNetwork.Build(state, nav);
                byte[] bytes = Utf8.GetBytes(LanesJson(network, definition, timer.ElapsedMilliseconds));
                lock (_lanes)
                    _lanes[dir] = (inputs, bytes);
                return new EditorResponse { Bytes = bytes };
            }
        }

        public static string KindOf(LaneRole role) =>
            role == LaneRole.Trunk ? "trunk" : role == LaneRole.Feeder ? "feeder" : role == LaneRole.TopUp ? "topUp" : "plain";

        internal static string LanesJson(LaneNetwork network, CampaignDefinition campaign, long ms)
        {
            GeoBounds b = campaign.bounds;
            var text = new StringBuilder(1 << 16);
            text.Append("{\"lanes\":[");
            for (int k = 0; k < network.Lanes.Count; k++)
            {
                SupplyLane lane = network.Lanes[k];
                text.Append(k > 0 ? "," : "").Append("{\"side\":").Append(EditorJson.Quote(lane.SideId)).Append(",\"kind\":\"").Append(KindOf(lane.Role))
                    .Append("\",\"from\":").Append(EditorJson.Quote(lane.FromId)).Append(",\"to\":").Append(EditorJson.Quote(lane.ToId))
                    .Append(",\"nm\":").Append(Math.Round(lane.LengthNm)).Append(",\"points\":[");
                for (int i = 0; i < lane.Route.Count; i++)
                    text.Append(i > 0 ? "," : "").Append(F(lane.Route[i].Lat)).Append(',').Append(F(b.Continuous(lane.Route[i].Lon)));
                text.Append("]}");
            }
            text.Append("],\"unreached\":[");
            for (int k = 0; k < network.Unreached.Count; k++)
            {
                UnreachedLane u = network.Unreached[k];
                text.Append(k > 0 ? "," : "").Append("{\"side\":").Append(EditorJson.Quote(u.SideId)).Append(",\"from\":").Append(u.FromId == null ? "null" : EditorJson.Quote(u.FromId))
                    .Append(",\"to\":").Append(EditorJson.Quote(u.ToId)).Append(",\"why\":").Append(EditorJson.Quote(u.Why)).Append('}');
            }
            text.Append("],\"ms\":").Append(ms).Append('}');
            return text.ToString();
        }
    }
}
