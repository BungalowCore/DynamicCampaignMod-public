using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // (Campaign editor on the globe: the contract between the page and its host) Every request the
    // editor's page makes, answered by pure Core code: no Unity, no HTTP types. The two hosts (Game/Editor/EditorServer inside the game,
    // tools/EditorHost without it) only turn an HTTP request into Handle and send back what it gives, so everything a player can break is
    // here and tested here (EditorTests). Safe to call from several threads at once: the writes (save, copy, regions) take turns.
    internal sealed class EditorOptions
    {
        // Where the campaigns are: the mod's own (shipped) and the player's, each a folder of campaign folders with their sea regions files
        // beside them. A folder of the same name in both is the shipped one.
        public string ShippedRoot, PlayerRoot;
        // Whether the shipped campaigns may be written (the developer's host: yes; the game: no, the page offers a copy).
        public bool WriteShipped;
        // The game's lowres.raw, the land bake's world data (mod/editor/world) and the page's files (mod/editor).
        public string HeightmapPath, WorldFolder, PageFolder;
        // (The Texts window) The mod's own folder, whose career/awards.json, commanders/ and texts/intel.json /api/wording gives;
        // null: the folder the shipped campaigns are in.
        public string ModFolder;
        // "game" or "dev", the port the host listens on (its Host header is checked against it) and the mod's version, for /api/info.
        public string HostKind = "dev", ModVersion = "";
        public int Port;
        // (The developer's host only, never the game's) A folder served under /tests/: the page's own test suite. Null: none.
        public string TestsFolder { get; set; }
        // ((The Texts window) The developer's host only, never the game's) Whether POST /api/delete may remove a player's copy: the
        // page's test suite cleans up after itself with it.
        public bool AllowDelete;
        // The host's units (the running game's, with the player's mods) and nations. Called on each request that needs them: a host keeps
        // them.
        public Func<IReadOnlyList<EditorUnit>> Units;
        public Func<IReadOnlyList<string>> Nations;
    }

    // A unit of the host's list, as /api/units gives it: kind "ship", "air" or "land"; its years in service (0: not given).
    internal sealed class EditorUnit
    {
        public string id, kind, type, name;
        public int from, to;
        public List<string> nations = new List<string>();

        // ((Campaign editor 1.1, P2a) What the mod's catalogue reads of the unit from the game's files, for the tables that
        // show what a campaign's "values", "loadouts", "loadoutDates", "airWings" and "startingWingStrength" change: each read as
        // Game/Units/UnitCatalog reads it (the game's host: UnitCatalog.EditorFacts; the developers' host: tools/UnitSnapshot's data). Null: this
        // host doesn't know it (the developers' host knows only the units its snapshot holds), and the answer leaves it out.
        // - abbr, roles: the game's type code and [AI] Role (the Shipyard's category is made from them: UnitCategories);
        // - loadouts: [WeaponSystems] AvailableLoadouts, each with its LoadoutDate_ year (0: none given), as ShipStores.LoadoutsOf reads them;
        // - wings: the aircraft it carries, by variant ("" the class's [AirGroup], a variant's own CustomAirGroup), each line as the file writes
        //   it ("Squadron6,11|Squadron9,10"), as ShipSpec.WingLines;
        // - cost: [AI] UnitCostValue (a ship's default 3000, an aircraft's 0); displacement: [Physics] Displacement (t, 10 at least, 3000 when
        //   not given); fuel and endurance: the ship's bunkers (t) and range at Ahead Standard (nm) by its type, none for a nuclear one; deck:
        //   [FlightDeck] AircraftCapacity (0 without a flight deck); large: an aircraft's [General] Size Large or VeryLarge.
        // - squadrons: ((P2b fix) the carrier air wings' "+ squadron") an aircraft's Squadron1 to Squadron<N>, the N its
        //   <aircraft>_squadrons.ini's [General] NumberOfSquadrons (0 without that file), as FlightDeck.LoadAircraftData and the catalogue's
        //   LoadAircraft read them.
        public string abbr;
        public List<string> roles;
        public List<EditorLoadout> loadouts;
        public Dictionary<string, Dictionary<string, string>> wings;
        public double? cost, displacement, fuel, endurance;
        public bool? nuclear, large;
        public int? deck, squadrons;
        // ((Campaign editor 1.1, P2c) One of the game's airbase models a field may stand as (FieldDefinition.Airbases), and only those: its
        // variants as its _variants.ini lists them (Default, Variant1, ...; each with its nation), for the Bases window's Variant, and the room its
        // [FlightDeck] AircraftCapacity gives (the catalogue's LoadShip read: 0 without a flight deck), which FieldLimits.Of takes two thirds of.
        // Not a ship's facts: the other land units still carry none.)
        public EditorAirbase airbase;
    }

    // ((P2c) An airbase model's variants and room.)
    internal sealed class EditorAirbase
    {
        public List<EditorVariant> variants = new List<EditorVariant>();
        public int room;
    }

    internal sealed class EditorVariant
    {
        public string id, nation;
    }

    // A named loadout and the year it comes into service (0: always).
    internal sealed class EditorLoadout
    {
        public string name;
        public int year;
    }

    // An answer: its status, type and body (Bytes, or Stream for the heightmap, which the host copies out and disposes), and any headers
    // of its own.
    internal sealed class EditorResponse
    {
        public int Status = 200;
        public string ContentType = "application/json; charset=utf-8";
        public byte[] Bytes = Array.Empty<byte>();
        public Stream Stream;
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed partial class EditorApi
    {
        // The contract's version (/api/info).
        public const int ContractVersion = 1;
        public const string CampaignFile = "campaign.json", Header = "X-DCM-Editor";
        private static readonly Regex FolderName = new Regex("^[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant);
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public readonly EditorOptions Options;
        // (One write at a time: two saves of one campaign at once would interleave their files.)
        private readonly object _writeLock = new object();
        // (One land or sector bake at a time, each holding hundreds of MB. Taken inside _writeLock by a save, alone by a new campaign, which
        // takes _writeLock only after it: never the other way round.)
        private readonly object _bakeLock = new object();

        public EditorApi(EditorOptions options)
        {
            Options = options ?? throw new ArgumentNullException(nameof(options));
        }

        // The request: its method, its path ("/api/land", not decoded yet or decoded: either), its query string ("folder=x&id=y", with or
        // without "?"), its headers (any case) and body. Never throws: whatever goes wrong is a 500 with its message.
        public EditorResponse Handle(string method, string path, string query, IDictionary<string, string> headers, byte[] body)
        {
            try
            {
                method = (method ?? "GET").ToUpperInvariant();
                path = Uri.UnescapeDataString(path ?? "/");
                var q = ParseQuery(query);
                if (Refused(method, headers) is string refused)
                    return Error(403, refused);
                if (!string.IsNullOrEmpty(Options.TestsFolder) && (path == "/tests" || path.StartsWith("/tests/", StringComparison.Ordinal)))
                    return method == "GET" || method == "HEAD" ? StaticFile(Options.TestsFolder, path.Substring("/tests".Length)) : Error(405, $"{method} {path}: only GET is answered here.");
                if (!path.StartsWith("/api/", StringComparison.Ordinal))
                    return method == "GET" || method == "HEAD" ? StaticFile(Options.PageFolder, path, policy: true) : Error(405, $"{method} {path}: only GET is answered here.");
                string text = body == null || body.Length == 0 ? "" : Utf8.GetString(body);
                switch ((method, path))
                {
                    case ("GET", "/api/info"): return Json(Info());
                    case ("GET", "/api/campaigns"): return Json(Campaigns());
                    case ("GET", "/api/campaign"): return WithFolder(q, CampaignAnswer);
                    case ("GET", "/api/land"): return WithFolder(q, LandAnswer);
                    case ("GET", "/api/sectors"): return WithFolder(q, SectorsAnswer);
                    case ("GET", "/api/units"): return Json(UnitsAnswer());
                    case ("GET", "/api/nations"): return Json(new JArray((Options.Nations?.Invoke() ?? Array.Empty<string>()).Cast<object>().ToArray()));
                    case ("GET", "/api/heightmap"): return HeightmapAnswer();
                    case ("GET", "/api/wording"): return WordingAnswer();
                    // ((Campaign editor 1.1, P2a) The closed lists the loader accepts (EditorVocab), and one mod-wide file by its id (EditorWording).)
                    case ("GET", "/api/vocab"): return Json(VocabAnswer.Value);
                    case ("GET", "/api/modfile"): return ModFileAnswer(q.TryGetValue("id", out string fileId) ? fileId : null);
                    // ((Campaign editor 1.1, P2b) The war will's numbers as the game has them when a campaign gives none (EditorTables).)
                    case ("GET", "/api/warwill"): return Json(WarWillAnswer.Value);
                    // ((Campaign editor 1.1, P2c part 3) "sea=1": with tools/NavCheck's five tests (EditorSea.CheckSea), the Check window's own.)
                    case ("POST", "/api/check"): return WithFolder(q, (dir, mine) => CheckAnswer(dir, text, q.TryGetValue("sea", out string sea) && sea == "1"));
                    case ("POST", "/api/sectors/preview"): return WithFolder(q, (dir, mine) => SectorsPreview(dir, text));
                    case ("POST", "/api/lanes"): return WithFolder(q, (dir, mine) => LanesAnswer(dir, text));
                    case ("POST", "/api/save"): return WithFolder(q, (dir, mine) => Save(dir, mine, text));
                    case ("POST", "/api/regions"): return WithFolder(q, (dir, mine) => Regions(dir, mine, text));
                    case ("POST", "/api/copy"): return Copy(text);
                    case ("GET", "/api/countries"): return CountriesAnswer();
                    case ("POST", "/api/new"): return NewCampaign(text);
                    case ("POST", "/api/delete") when Options.AllowDelete: return DeleteCopy(q.TryGetValue("folder", out string gone) ? gone : null);
                    case ("POST", "/api/sync"): return Sync(text);
                    case ("POST", "/api/results"): return Results(text);
                    case ("GET", "/api/state"): return State();
                    case ("POST", "/api/do"): return Do(text);
                    case ("GET", "/api/result"): return Result(q.TryGetValue("id", out string id) ? id : null);
                }
                return Error(path.StartsWith("/api/", StringComparison.Ordinal) && Known.Contains(path) && (path != "/api/delete" || Options.AllowDelete) ? 405 : 404, $"{method} {path}: no such request.");
            }
            catch (Exception e)
            {
                return Error(500, $"{e.GetType().Name}: {e.Message}");
            }
        }

        // (The developers' host also says where it writes, for the page's SAVE tooltip: the player's campaigns
        // (its drafts folder) and the shipped ones it may write. The game's says neither: its page says "where the game finds it".)
        private JObject Info()
        {
            var info = new JObject { ["version"] = ContractVersion, ["host"] = Options.HostKind, ["writeShipped"] = Options.WriteShipped, ["modVersion"] = Options.ModVersion ?? "" };
            if (Options.HostKind == "dev")
            {
                info["playerRoot"] = string.IsNullOrEmpty(Options.PlayerRoot) ? "" : Path.GetFullPath(Options.PlayerRoot);
                info["shippedRoot"] = string.IsNullOrEmpty(Options.ShippedRoot) ? "" : Path.GetFullPath(Options.ShippedRoot);
            }
            return info;
        }

        private static readonly HashSet<string> Known = new HashSet<string>
        {
            "/api/info", "/api/campaigns", "/api/campaign", "/api/land", "/api/sectors", "/api/units", "/api/nations", "/api/heightmap", "/api/wording", "/api/vocab", "/api/modfile", "/api/warwill", "/api/check",
            "/api/save", "/api/regions", "/api/copy", "/api/sectors/preview", "/api/lanes", "/api/delete", "/api/countries", "/api/new", "/api/sync", "/api/results", "/api/state", "/api/do", "/api/result",
        };

        // ---- The host's rules ----

        // The largest request body a host reads (a campaign.json is at most a few MB).
        public const int MaxBody = 32 * 1024 * 1024;

        // Whether the request is refused by its method and headers alone: a host asks this before it reads the body, and then reads none
        // (a page of somebody else's must not make the game hold gigabytes it would refuse anyway); Handle gives the refusal.
        public bool RefusesByHeaders(string method, IDictionary<string, string> headers) => Refused((method ?? "GET").ToUpperInvariant(), headers) != null;

        // A request's body read whole, at most `max` bytes: null when it declares more (`declared`, -1 when it declares none) or runs past
        // it (a body without a length can't get round the cap). The host then answers TooLarge().
        public static byte[] ReadBody(Stream input, long declared, int max = MaxBody)
        {
            if (input == null)
                return Array.Empty<byte>();
            if (declared > max)
                return null;
            using (var buffer = new MemoryStream(declared > 0 ? (int)declared : 0))
            {
                var chunk = new byte[1 << 16];
                int read;
                while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > max)
                        return null;
                    buffer.Write(chunk, 0, read);
                }
                return buffer.ToArray();
            }
        }

        public static EditorResponse TooLarge() => Error(413, $"the request is larger than this editor takes ({MaxBody / (1024 * 1024)} MB).");

        // Why the request is refused, or null. Its Host must be this host by name (a page of somebody else's must not reach it by a made-up
        // name pointing at 127.0.0.1); a POST must carry X-DCM-Editor: 1 (which a page of somebody else's can't send without asking first)
        // and, when it has an Origin, this host's.
        private string Refused(string method, IDictionary<string, string> headers)
        {
            string host = HeaderOf(headers, "Host");
            if (host == null || !Ours(host))
                return $"this editor answers only on localhost:{Options.Port} (the request came for \"{host}\").";
            if (method == "GET" || method == "HEAD")
                return null;
            if (HeaderOf(headers, Header)?.Trim() != "1")
                return $"a {method} needs the header {Header}: 1.";
            string origin = HeaderOf(headers, "Origin");
            if (origin != null && !(origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && Ours(origin.Substring(7))))
                return $"a {method} from {origin} is refused: only this editor's own page may write.";
            return null;
        }

        private bool Ours(string hostAndPort)
        {
            string port = ":" + Options.Port.ToString(CultureInfo.InvariantCulture);
            return string.Equals(hostAndPort, "localhost" + port, StringComparison.OrdinalIgnoreCase) || hostAndPort == "127.0.0.1" + port;
        }

        private static string HeaderOf(IDictionary<string, string> headers, string name)
        {
            if (headers == null)
                return null;
            if (headers.TryGetValue(name, out string value))
                return value;
            foreach (var pair in headers)
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            return null;
        }

        // A folder name the page may give: letters, digits, '.', '_' and '-', never "." or "..", nor a path, nor ending in '.' (Windows drops
        // a trailing dot, so the folder made would not be the one named).
        public static bool ValidFolderName(string folder) => folder != null && FolderName.IsMatch(folder) && !folder.Contains("..") && folder != "." && !folder.EndsWith(".", StringComparison.Ordinal);

        // The folder's place, or null when neither root has it. "mine.<folder>" is the player's <folder> only (so that a shipped folder of the
        // same name, which a mod update may bring, never hides it: Campaigns lists it so); any other name the shipped one first.
        private (string Dir, bool Mine)? Find(string folder)
        {
            if (!ValidFolderName(folder))
                return null;
            if (folder.StartsWith(MyCampaigns.IdPrefix, StringComparison.Ordinal) && !string.IsNullOrEmpty(Options.PlayerRoot))
            {
                string own = folder.Substring(MyCampaigns.IdPrefix.Length);
                if (ValidFolderName(own) && File.Exists(Path.Combine(Path.GetFullPath(Options.PlayerRoot), own, CampaignFile)))
                    return (Path.Combine(Path.GetFullPath(Options.PlayerRoot), own), true);
            }
            foreach (var (root, mine) in Roots())
            {
                string dir = Path.Combine(root, folder);
                if (File.Exists(Path.Combine(dir, CampaignFile)))
                    return (dir, mine);
            }
            return null;
        }

        // The name the page addresses a campaign folder by: its folder name, or "mine.<folder>" for a player's folder whose name a shipped
        // campaign also has.
        private string KeyOf(string dir, bool mine)
        {
            string folder = Path.GetFileName(dir);
            return mine && !string.IsNullOrEmpty(Options.ShippedRoot) && File.Exists(Path.Combine(Path.GetFullPath(Options.ShippedRoot), folder, CampaignFile))
                ? MyCampaigns.IdPrefix + folder : folder;
        }

        private IEnumerable<(string Root, bool Mine)> Roots()
        {
            if (!string.IsNullOrEmpty(Options.ShippedRoot))
                yield return (Path.GetFullPath(Options.ShippedRoot), false);
            if (!string.IsNullOrEmpty(Options.PlayerRoot))
                yield return (Path.GetFullPath(Options.PlayerRoot), true);
        }

        private EditorResponse WithFolder(Dictionary<string, string> query, Func<string, bool, EditorResponse> answer)
        {
            string folder = query.TryGetValue("folder", out string f) ? f : null;
            if (!ValidFolderName(folder))
                return Error(400, $"\"{folder}\" is no campaign folder name (letters, digits, '.', '_' and '-' only).");
            var found = Find(folder);
            return found == null ? Error(404, $"no campaign \"{folder}\".") : answer(found.Value.Dir, found.Value.Mine);
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string part in (query ?? "").TrimStart('?').Split('&'))
            {
                if (part.Length == 0)
                    continue;
                int eq = part.IndexOf('=');
                string key = Uri.UnescapeDataString((eq < 0 ? part : part.Substring(0, eq)).Replace('+', ' '));
                result[key] = eq < 0 ? "" : Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
            }
            return result;
        }

        // ---- Answers ----

        public static EditorResponse Json(JToken token) => new EditorResponse { Bytes = Utf8.GetBytes(token.ToString(Formatting.None)) };

        public static EditorResponse JsonText(string text) => new EditorResponse { Bytes = Utf8.GetBytes(text) };

        public static EditorResponse Error(int status, string text) =>
            new EditorResponse { Status = status, Bytes = Utf8.GetBytes(new JObject { ["error"] = text }.ToString(Formatting.None)) };

        // The list: the shipped campaigns, then the player's, each by folder name; a campaign that doesn't load listed with the loader's words.
        private JArray Campaigns()
        {
            var list = new JArray();
            foreach (var (root, mine) in Roots())
            {
                if (!Directory.Exists(root))
                    continue;
                foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
                {
                    string folder = Path.GetFileName(dir), file = Path.Combine(dir, CampaignFile);
                    if (!ValidFolderName(folder) || !File.Exists(file))
                        continue;
                    // (A folder of the same name under the player's: listed as "mine.<folder>", which Find gives the player's.)
                    var entry = new JObject { ["folder"] = KeyOf(dir, mine) };
                    try
                    {
                        CampaignDefinition definition = mine ? MyCampaigns.Load(file) : CampaignDefinition.Load(file);
                        entry["id"] = definition.Id;
                        entry["name"] = definition.name;
                        entry["start"] = definition.start.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                        entry["mine"] = mine;
                        entry["loads"] = true;
                    }
                    catch (Exception e)
                    {
                        // (What can still be read of it, for the list's line.)
                        JObject raw = null;
                        try { raw = EditorJson.Parse(File.ReadAllText(file)) as JObject; } catch (JsonException) { }
                        entry["id"] = mine ? MyCampaigns.IdPrefix + folder : (string)raw?["id"] ?? folder;
                        entry["name"] = (string)raw?["name"] ?? folder;
                        entry["start"] = raw?["start"]?.Type == JTokenType.String ? (string)raw["start"] : "";
                        entry["mine"] = mine;
                        entry["loads"] = false;
                        entry["error"] = e.Message;
                    }
                    list.Add(entry);
                }
            }
            return list;
        }

        // One campaign: its file's text as it is on disk, its sea regions (the file it names beside the campaign folders) and the other
        // campaigns of its root sharing that file.
        private EditorResponse CampaignAnswer(string dir, bool mine)
        {
            string text = File.ReadAllText(Path.Combine(dir, CampaignFile));
            string regionsFile = RegionsFileOf(text);
            JToken regions = JValue.CreateNull();
            var shared = new JArray();
            string root = Path.GetDirectoryName(dir);
            if (regionsFile != null && ValidFolderName(regionsFile) && File.Exists(Path.Combine(root, regionsFile)))
            {
                regions = EditorJson.Parse(File.ReadAllText(Path.Combine(root, regionsFile)));
                foreach (string other in SharingRegions(root, regionsFile).Where(o => o != Path.GetFileName(dir)))
                    shared.Add(other);
            }
            return Json(new JObject
            {
                ["folder"] = KeyOf(dir, mine), ["mine"] = mine, ["json"] = text, ["regions"] = regions,
                ["regionsFile"] = regionsFile != null ? (JToken)regionsFile : JValue.CreateNull(), ["sharedWith"] = shared,
                // ((Campaign editor 1.1, P1) The Setup window's map names list, from the files the game would read: EditorWording.)
                ["mapNames"] = MapNamesOf(dir),
                // ((Campaign editor 1.1, P1) hull_names.json as it is beside the campaign (null: none, or not JSON): the loader ties it to the
                // start year and the sides' nations (CampaignDefinition.ValidateHullNames), so the page's own checks must see it.)
                ["hullNames"] = SidecarOf(dir, CampaignDefinition.HullNamesFile),
                // ((Campaign editor 1.1, P2a) seal_spots.json likewise (null: none, or not JSON): the save takes both back with
                // the campaign ("hullNames", "sealSpots": EditorSea.Sidecars).)
                ["sealSpots"] = SidecarOf(dir, Sim.Admiralty.SealSpotsFile),
            });
        }

        // A sidecar of the campaign's folder as it is, null when there is none or it isn't JSON.
        private static JToken SidecarOf(string dir, string name)
        {
            string file = Path.Combine(dir, name);
            try
            {
                return File.Exists(file) ? EditorJson.Parse(File.ReadAllText(file)) : JValue.CreateNull();
            }
            catch (JsonException)
            {
                return JValue.CreateNull();
            }
        }

        // The "seaRegions" a campaign.json's text names (null: none, or the text doesn't parse).
        private static string RegionsFileOf(string text)
        {
            try
            {
                return EditorJson.Parse(text) is JObject obj && obj["seaRegions"]?.Type == JTokenType.String ? ((string)obj["seaRegions"]).Trim() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // The campaign folders of a root naming that sea regions file.
        private static List<string> SharingRegions(string root, string regionsFile)
        {
            var folders = new List<string>();
            foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                string file = Path.Combine(dir, CampaignFile);
                if (File.Exists(file) && string.Equals(RegionsFileOf(File.ReadAllText(file)), regionsFile, StringComparison.OrdinalIgnoreCase))
                    folders.Add(Path.GetFileName(dir));
            }
            return folders;
        }

        private JArray UnitsAnswer()
        {
            var list = new JArray();
            foreach (EditorUnit u in Options.Units?.Invoke() ?? Array.Empty<EditorUnit>())
            {
                var entry = new JObject
                {
                    ["id"] = u.id, ["kind"] = u.kind, ["type"] = u.type ?? "", ["name"] = u.name ?? "", ["from"] = u.from, ["to"] = u.to,
                    ["nations"] = new JArray((u.nations ?? new List<string>()).Cast<object>().ToArray()),
                };
                AddFacts(entry, u);
                list.Add(entry);
            }
            return list;
        }

        // ((Campaign editor 1.1, P2a) The unit's facts this host knows (EditorUnit), and its category as the Shipyard groups it (UnitCategories:
        // a ship by its type code, an aircraft by its roles; not a campaign's replenishment ships, which the campaign makes so). What the host
        // doesn't know is left out.)
        private static void AddFacts(JObject entry, EditorUnit u)
        {
            if (u.abbr != null)
                entry["abbr"] = u.abbr;
            if (u.roles != null)
                entry["roles"] = new JArray(u.roles.Cast<object>().ToArray());
            string category = u.kind == "ship" && u.abbr != null ? UnitCategories.OfShip(u.id, u.abbr, false)
                : u.kind == "air" && u.roles != null ? UnitCategories.OfAircraft(u.roles) : null;
            if (category != null)
                entry["category"] = category;
            if (u.loadouts != null)
                entry["loadouts"] = new JArray(u.loadouts.Select(l => new JObject { ["name"] = l.name, ["year"] = l.year }));
            if (u.wings != null)
            {
                var wings = new JObject();
                foreach (var wing in u.wings.OrderBy(w => w.Key, StringComparer.Ordinal))
                    wings[wing.Key] = new JObject(wing.Value.Select(l => new JProperty(l.Key, l.Value)));
                entry["wings"] = wings;
            }
            void Number(string key, double? value)
            {
                if (value is double v && !double.IsNaN(v) && !double.IsInfinity(v))
                    entry[key] = v;
            }
            Number("cost", u.cost);
            Number("price", PriceOf(u));
            Number("displacement", u.displacement);
            Number("fuel", u.fuel);
            Number("endurance", u.endurance);
            if (u.nuclear != null)
                entry["nuclear"] = u.nuclear.Value;
            if (u.deck != null)
                entry["deck"] = u.deck.Value;
            if (u.large != null)
                entry["large"] = u.large.Value;
            if (u.squadrons != null)
                entry["squadrons"] = u.squadrons.Value;
            // ((P2c) An airbase model's variants and room, for no other unit: FieldDefinition.Airbases is what a field may stand as.)
            if (u.airbase != null && u.id != null && FieldDefinition.Airbases.ContainsKey(u.id))
                entry["airbase"] = new JObject
                {
                    ["variants"] = new JArray(u.airbase.variants.Where(x => !string.IsNullOrWhiteSpace(x?.id)).Select(x => new JObject { ["id"] = x.id, ["nation"] = x.nation ?? "" })),
                    ["room"] = Math.Max(0, u.airbase.room),
                };
        }

        // The game's heightmap as it is (7200 x 3600 Int16, 52 MB), streamed by the host: never read into memory here.
        private EditorResponse HeightmapAnswer()
        {
            if (string.IsNullOrEmpty(Options.HeightmapPath) || !File.Exists(Options.HeightmapPath))
                return Error(404, "this host has no heightmap (the game's lowres.raw).");
            var response = new EditorResponse
            {
                ContentType = "application/octet-stream",
                Stream = new FileStream(Options.HeightmapPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16),
            };
            response.Headers["Cache-Control"] = "no-store";
            return response;
        }

        // ---- The page's files ----

        private static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
            [".mjs"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".json"] = "application/json; charset=utf-8",
            [".svg"] = "image/svg+xml", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
            [".ico"] = "image/x-icon", [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".txt"] = "text/plain; charset=utf-8",
            [".wasm"] = "application/wasm", [".glsl"] = "text/plain; charset=utf-8",
        };

        // A file of the page's folder (or the tests' folder; "/" its index.html); nothing outside it.
        private static EditorResponse StaticFile(string folder, string path, bool policy = false)
        {
            if (string.IsNullOrEmpty(folder))
                return Error(404, "this host serves no page.");
            string name = path.TrimStart('/');
            if (name.Length == 0)
                name = "index.html";
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (name.Contains("..") || name.Contains("\\") || name.Contains(":") || name.Contains("\0"))
                return Error(404, $"{path}: no such file.");
            string file = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                return Error(404, $"{path}: no such file.");
            var response = new EditorResponse
            {
                ContentType = Types.TryGetValue(Path.GetExtension(file), out string type) ? type : "application/octet-stream",
                Bytes = File.ReadAllBytes(file),
            };
            response.Headers["Cache-Control"] = "no-store";
            if (policy)
                response.Headers["Content-Security-Policy"] = PagePolicy;
            return response;
        }

        // ((The Texts window) The page's files: its own scripts and styles only (one module script, inline styles), images also from
        // data: and blob: URLs; nothing from elsewhere, so a campaign's text can never load or run anything. Not the developer's /tests/ pages,
        // which run inline scripts.)
        public const string PagePolicy = "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'";
    }
}
