using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using Newtonsoft.Json.Linq;

// (Campaign editor on the globe) The campaign editor without the game, for developers and for an agent
// (AGENT-BRIDGE.md): the page of mod/editor and src/Core/Editor/EditorApi behind an HttpListener on localhost. The game serves the same page and the
// same answers itself (src/Game/Editor/EditorServer); this host only differs in what it is given:
// - the shipped campaigns are the repository's mod/dynamic_campaigns, and it may write them (writeShipped);
// - the player's campaigns are tools/CampaignEditor/drafts (git-ignored);
// - the units are read from the game install's files (vessels, aircraft, land units: their names, types, years and nations), the nations
//   from its vessels' and aircraft's variants: no other mod's units, which only the running game knows.
//
//   dotnet run --project tools/EditorHost -c Release -- [--port 8773] [--tests <folder, default tools/EditorHost/tests, served at /tests/>]
//
// Then open http://localhost:8773/. Ctrl+C stops it. Each request is answered on a thread of its own, so the heightmap's 52 MB never hold up
// the page's other requests.
internal static class Program
{
    private static string Meta(string key) => typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int port = 8773;
        string tests = null;
        for (int i = 0; i < args.Length; i++)
            if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[++i], out int p) && p > 0 && p < 65536)
                port = p;
            else if (args[i] == "--tests" && i + 1 < args.Length)
                tests = args[++i];
            else
            {
                Console.Error.WriteLine("usage: EditorHost [--port N] [--tests <folder>]");
                return 2;
            }
        string repo = Path.GetFullPath(Meta("RepoDir"));
        // (The page's own test suite, served under /tests/: this host only, never the game's.)
        tests = Path.GetFullPath(tests ?? Path.Combine(repo, "tools", "EditorHost", "tests"));
        string original = Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets", "original");
        string heightmap = Path.Combine(original, "terrain", "data", "lowres.raw");
        if (!File.Exists(heightmap))
        {
            Console.Error.WriteLine($"no game at {Meta("SeaPowerDir")} (no {heightmap}).");
            return 2;
        }
        // (The player's campaigns aren't under the mod's folder: their commanders and awards come from the mod's, as in the game.)
        CommanderBook.Fallback = Path.Combine(repo, "mod");
        // ((Campaign editor 1.1, P2a) With their facts: AddFacts.)
        string snapshot = Path.Combine(repo, "tests", "Core.Tests", "fixtures", "game_units_1985.json");
        var units = new Lazy<IReadOnlyList<EditorUnit>>(() => AddFacts(Units(original), original, snapshot), LazyThreadSafetyMode.ExecutionAndPublication);
        var nations = new Lazy<IReadOnlyList<string>>(() => GameNations(original).ToList(), LazyThreadSafetyMode.ExecutionAndPublication);
        var api = new EditorApi(new EditorOptions
        {
            ShippedRoot = Path.Combine(repo, "mod", "dynamic_campaigns"),
            PlayerRoot = Path.Combine(repo, "tools", "CampaignEditor", "drafts"),
            WriteShipped = true,
            HeightmapPath = heightmap,
            WorldFolder = Path.Combine(repo, "mod", "editor", "world"),
            PageFolder = Path.Combine(repo, "mod", "editor"),
            ModFolder = Path.Combine(repo, "mod"),
            TestsFolder = tests,
            // (This host only: the page's test suite removes the copies it made.)
            AllowDelete = true,
            HostKind = "dev",
            ModVersion = "dev",
            Port = port,
            Units = () => units.Value,
            Nations = () => nations.Value,
        });
        Directory.CreateDirectory(api.Options.PlayerRoot);

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        try
        {
            listener.Start();
        }
        catch (HttpListenerException e)
        {
            Console.Error.WriteLine($"can't listen on http://localhost:{port}/: {e.Message}");
            return 1;
        }
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            listener.Stop();
        };
        Console.WriteLine($"Campaign editor on http://localhost:{port}/ (page {api.Options.PageFolder}; campaigns {api.Options.ShippedRoot} and {api.Options.PlayerRoot}; "
                          + $"tests {tests} at /tests/). Ctrl+C stops it.");
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = listener.GetContext();
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
            {
                break;
            }
            Task.Run(() => Answer(api, context));
        }
        return 0;
    }

    // One request turned into EditorApi.Handle and its answer sent back.
    private static void Answer(EditorApi api, HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        try
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in request.Headers.AllKeys)
                if (name != null)
                    headers[name] = request.Headers[name];
            // (The headers judged before the body is read, as the game's server does: a refused request's body is never read; a body is
            // read up to EditorApi.MaxBody.)
            byte[] body = null;
            bool tooLarge = false;
            if (request.HasEntityBody && !api.RefusesByHeaders(request.HttpMethod, headers))
            {
                body = EditorApi.ReadBody(request.InputStream, request.ContentLength64);
                tooLarge = body == null;
            }
            EditorResponse answer = tooLarge ? EditorApi.TooLarge() : api.Handle(request.HttpMethod, request.Url.AbsolutePath, request.Url.Query, headers, body);
            response.StatusCode = answer.Status;
            response.ContentType = answer.ContentType;
            foreach (var header in answer.Headers)
                response.Headers[header.Key] = header.Value;
            if (answer.Stream != null)
                using (answer.Stream)
                {
                    if (answer.Stream.CanSeek)
                        response.ContentLength64 = answer.Stream.Length;
                    if (request.HttpMethod != "HEAD")
                        answer.Stream.CopyTo(response.OutputStream, 1 << 16);
                }
            else
            {
                response.ContentLength64 = answer.Bytes.Length;
                if (request.HttpMethod != "HEAD")
                    response.OutputStream.Write(answer.Bytes, 0, answer.Bytes.Length);
            }
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {request.HttpMethod} {request.Url.PathAndQuery} {answer.Status}");
        }
        catch (Exception e) when (e is HttpListenerException || e is IOException || e is ObjectDisposedException)
        {
            // (The browser went away mid-answer: nothing to tell it.)
        }
        finally
        {
            try { response.Close(); } catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException) { }
        }
    }

    // ((Campaign editor 1.1, P2a) The units' facts (Core/Editor/EditorUnit) without the game: what the unit file says plainly read
    // from it as the catalogue reads it (its [AI] Role; [WeaponSystems] AvailableLoadouts and each one's LoadoutDate_ year, as
    // ShipStores.LoadoutsOf, none for a merchant's), and what the mod's catalogue works out (cost, displacement, fuel and endurance, nuclear,
    // flight deck, air wing lines, the Large flag) from tools/UnitSnapshot's data (tests/Core.Tests/fixtures/game_units_1985.json, which
    // UnitCatalog wrote itself over the game's files): only the units it holds (those the campaigns and benchmarks name). The rest keep only
    // the plain ones; a unit file the game reads otherwise (#!copy) is read as it is.
    private static IReadOnlyList<EditorUnit> AddFacts(IReadOnlyList<EditorUnit> units, string original, string snapshotFile)
    {
        JObject snapshot = null;
        try
        {
            snapshot = File.Exists(snapshotFile) ? JObject.Parse(File.ReadAllText(snapshotFile)) : null;
        }
        catch (Newtonsoft.Json.JsonException e)
        {
            Console.Error.WriteLine($"the unit snapshot {snapshotFile} isn't read ({e.Message}): the units go without its facts.");
        }
        if (snapshot == null)
            Console.Error.WriteLine($"no unit snapshot at {snapshotFile}: the units go without its facts.");
        foreach (EditorUnit u in units)
        {
            // ((P2a fix) A land unit: none, as the game's host (UnitCatalog.EditorFacts) gives none. The snapshot holds some land units
            // under "Ships" (the catalogue runs LoadShip on an airbase model when a campaign names one), but those are a ship's defaults made up
            // for a unit that is no ship; both hosts follow one rule.)
            if (u.kind == "land")
            {
                // ((Campaign editor 1.1, P2c) But an airbase model a field may stand as gets its variants and its room, as the game's host
                // reads them (UnitCatalog.EditorAirbase).)
                if (FieldDefinition.Airbases.ContainsKey(u.id))
                    u.airbase = Airbase(original, u.id);
                continue;
            }
            string folder = u.kind == "ship" ? "vessels" : "aircraft";
            var sections = Sections(Path.Combine(original, folder, u.id + ".ini"));
            Dictionary<string, string> ai = sections?.GetValueOrDefault("AI"), weapons = sections?.GetValueOrDefault("WeaponSystems");
            if (ai != null)
                u.roles = (ai.TryGetValue("Role", out string roles) ? roles : "").Split(',').Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
            if (weapons != null || ai != null)
                u.loadouts = u.kind != "air" && u.id.StartsWith("civ_", StringComparison.Ordinal) || weapons == null ? new List<EditorLoadout>()
                    : (weapons.TryGetValue("AvailableLoadouts", out string list) ? list : "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Distinct()
                        .Select(n => new EditorLoadout { name = n, year = weapons.TryGetValue("LoadoutDate_" + n, out string y) && int.TryParse(y, out int year) ? year : 0 }).ToList();
            // ((P2b fix) An aircraft's squadrons, as the game's host reads them (UnitCatalog.EditorFacts): Squadron1 to [General]
            // NumberOfSquadrons of its _squadrons.ini, none without that file.)
            if (u.kind == "air")
            {
                var squadrons = Sections(Path.Combine(original, folder, u.id + "_squadrons.ini"));
                u.squadrons = squadrons?.GetValueOrDefault("General") is { } general && general.TryGetValue("NumberOfSquadrons", out string most)
                    && int.TryParse(most, out int n) ? Math.Max(0, n) : 0;
            }
            if (snapshot?[u.kind == "air" ? "Aircraft" : "Ships"]?[u.id] is not JObject spec)
                continue;
            u.cost = (double?)spec["CostValue"];
            if (u.kind == "air")
            {
                u.large = (bool?)spec["Large"];
                continue;
            }
            u.displacement = (double?)spec["DisplacementT"];
            // (A nuclear ship's endurance has no end: the snapshot writes it "Infinity", ShipSpec.Nuclear.)
            u.nuclear = spec["EnduranceNm"]?.Type == JTokenType.String && (string)spec["EnduranceNm"] == "Infinity";
            if (u.nuclear == false)
            {
                u.fuel = (double?)spec["FuelT"];
                u.endurance = (double?)spec["EnduranceNm"];
            }
            u.deck = (int?)spec["AircraftCapacity"];
            if (spec["WingLines"] is JObject wings)
                u.wings = wings.Properties().ToDictionary(w => w.Name, w => (w.Value as JObject)?.Properties().ToDictionary(l => l.Name, l => (string)l.Value) ?? new Dictionary<string, string>());
        }
        return units;
    }

    // ((Campaign editor 1.1, P2c) An airbase model's variants, the sections of its _variants.ini in their order but [General] (each with its
    // Nation=), and its room: its [FlightDeck] AircraftCapacity, 1 when the section gives none, 0 without the section (the catalogue's
    // LoadShip, which FieldLimits.Of reads).
    private static EditorAirbase Airbase(string original, string id)
    {
        var airbase = new EditorAirbase();
        string variants = Path.Combine(original, "land_units", id + "_variants.ini");
        if (File.Exists(variants))
        {
            var found = Sections(variants);
            foreach (string raw in File.ReadLines(variants))
            {
                string line = IniText.AsGameReads(raw).Trim();
                if (!line.StartsWith("[", StringComparison.Ordinal) || !line.EndsWith("]", StringComparison.Ordinal))
                    continue;
                string name = line.Substring(1, line.Length - 2).Trim();
                if (name.Length == 0 || name.Equals("General", StringComparison.OrdinalIgnoreCase) || airbase.variants.Any(v => v.id == name))
                    continue;
                airbase.variants.Add(new EditorVariant { id = name, nation = found?.GetValueOrDefault(name)?.GetValueOrDefault("Nation") ?? "" });
            }
        }
        var deck = Sections(Path.Combine(original, "land_units", id + ".ini"))?.GetValueOrDefault("FlightDeck");
        airbase.room = deck == null ? 0 : deck.TryGetValue("AircraftCapacity", out string room) && int.TryParse(room, out int n) ? n : 1;
        return airbase;
    }

    // An ini file's sections as the game's reader takes them: each key's first line, its value up to the first comment mark
    // (IniText.AsGameReads), trimmed. Null: no such file.
    private static Dictionary<string, Dictionary<string, string>> Sections(string file)
    {
        if (!File.Exists(file))
            return null;
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> keys = null;
        foreach (string raw in File.ReadLines(file))
        {
            string line = IniText.AsGameReads(raw).Trim();
            if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal))
            {
                string name = line.Substring(1, line.Length - 2).Trim();
                if (!sections.TryGetValue(name, out keys))
                    sections[name] = keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            int eq = line.IndexOf('=');
            if (keys != null && eq > 0 && !keys.ContainsKey(line.Substring(0, eq).Trim()))
                keys[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
        }
        return sections;
    }

    // Every nation a vessel or aircraft of the game flies (as tools/EditorExport's GameNations).
    private static IEnumerable<string> GameNations(string original)
    {
        var nations = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string folder in new[] { "vessels", "aircraft" })
            foreach (string file in Directory.GetFiles(Path.Combine(original, folder), "*.ini").Where(f => f.EndsWith("_variants.ini") || f.EndsWith("_squadrons.ini")))
                foreach (string line in File.ReadLines(file))
                {
                    string text = line.Split("//")[0].Trim();
                    if (text.StartsWith("Nation=", StringComparison.Ordinal))
                        nations.Add(text.Substring(7).Trim());
                }
        return nations;
    }

    // Every vessel, aircraft and land unit the game names (its language_en files), with its type, years in service and nations from its
    // variants or squadrons (as tools/EditorExport's Units, the land units added).
    private static IReadOnlyList<EditorUnit> Units(string original)
    {
        var units = new List<EditorUnit>();
        foreach (var (folder, names, kind) in new[] { ("vessels", "vessel_names.ini", "ship"), ("aircraft", "aircraft_names.ini", "air"), ("land_units", "land_units_names.ini", "land") })
        {
            string id = null, type = "", name = "", abbr = "";
            void Flush()
            {
                string file = Path.Combine(original, folder, id + ".ini");
                if (id == null || id.StartsWith("all_") || !File.Exists(file))
                    return;
                var from = new List<int>();
                var to = new List<int>();
                var nations = new SortedSet<string>(StringComparer.Ordinal);
                foreach (string suffix in new[] { "_variants.ini", "_squadrons.ini" })
                {
                    string extra = Path.Combine(original, folder, id + suffix);
                    if (!File.Exists(extra))
                        continue;
                    foreach (string raw in File.ReadLines(extra))
                    {
                        string line = raw.Split("//")[0].Trim();
                        if (line.StartsWith("Nation=", StringComparison.Ordinal))
                            nations.Add(line.Substring(7).Trim());
                        else if (line.StartsWith("ServiceDate=", StringComparison.Ordinal))
                        {
                            string[] years = line.Substring(12).Split('|');
                            if (int.TryParse(years[0], out int a) && a > 0)
                                from.Add(a);
                            if (years.Length > 1 && int.TryParse(years[1], out int b) && b > 0)
                                to.Add(b);
                        }
                    }
                }
                units.Add(new EditorUnit
                {
                    id = id, kind = kind, type = type, name = name, from = from.Count > 0 ? from.Min() : 0, to = to.Count > 0 ? to.Max() : 0, nations = nations.ToList(),
                    // ((P2a fix) A ship's or aircraft's only: the game's host gives a land unit none, UnitCatalog.EditorFacts.)
                    abbr = kind == "land" ? null : abbr,
                });
            }
            foreach (string raw in File.ReadLines(Path.Combine(original, "language_en", names)))
            {
                string line = raw.Trim().TrimStart('﻿');
                if (line.StartsWith("[", StringComparison.Ordinal) && line.EndsWith("]", StringComparison.Ordinal) && !line.Contains("***") && !line.Contains("---"))
                {
                    Flush();
                    id = line.Substring(1, line.Length - 2);
                    type = "";
                    name = "";
                    abbr = "";
                }
                else if (line.StartsWith("Type=", StringComparison.Ordinal))
                {
                    type = line.Substring(5).Split(',').Last().Trim();
                    // ((Campaign editor 1.1, P2a) Its type code too, "CVN" of "Type=CVN,Aircraft Carrier": the game's _typeAbbr.)
                    abbr = line.Substring(5).Split(',')[0].Trim();
                }
                else if (line.StartsWith("Default=", StringComparison.Ordinal))
                    name = line.Substring(8).Split(',')[0].Trim();
            }
            Flush();
        }
        return units;
    }
}
