using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DynamicCampaignMod;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Game.Units;
using Newtonsoft.Json.Linq;
using SeaPower;

// (0.26, auto-resolve step 1) dotnet run --project tools/UnitSnapshot [-- <out dir>] [--add] [--loadouts]
// Writes <out dir>/game_units_1985.json and game_units_1972.json (default tests/Core.Tests/fixtures): what the mod's UnitCatalog
// reads from the game's files for a campaign of that year (the year it is made with: loadouts in service and date-based weapons),
// for every unit the auto-resolve benchmarks name (docs/AUTO-RESOLVE-BENCHMARKS.md, its `ids`), every unit the campaigns name
// (mod/dynamic_campaigns/*/campaign.json) and the aircraft their ships carry; and every weapon those units carry in any of their
// loadouts, plus the weapons the benchmarks name. UnitCatalog and ShipStores are the mod's own files compiled unchanged; the
// game's API under them is GameShim/ (the game's ini reader and unit metadata, ported). Read with tests/Core.Tests/SnapshotCatalog.
internal static class Program
{
    // The years of the campaigns: East Asia and Red Tide 1985, Atlantic 1972.
    private static readonly int[] Years = { 1985, 1972 };

    private static readonly string[] UnitFolders = { "aircraft", "land_units", "vessels", "biologic" };

    private static string Meta(string key) => typeof(Program).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value;

    private static int Main(string[] args)
    {
        // (In the invariant culture, as the game reads its files.)
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        // ((1.0.3) Every loadout of a type, those not in service by the year too, with their years: the tests apply the campaign's rule.)
        UnitCatalog.AllLoadouts = true;
        string repo = Path.GetFullPath(Meta("RepoDir"));
        string game = Path.Combine(Meta("SeaPowerDir"), "Sea Power_Data", "StreamingAssets");
        bool addOnly = args.Contains("--add");
        string[] places = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        string output = places.Length > 0 ? Path.GetFullPath(places[0]) : Path.Combine(repo, "tests", "Core.Tests", "fixtures");
        GameFiles.Root = Path.Combine(game, "original");
        if (!Directory.Exists(GameFiles.Root))
        {
            Console.Error.WriteLine($"No game files at {GameFiles.Root} (set SeaPowerDir when building).");
            return 2;
        }
        // What GameShim doesn't port, refused rather than read otherwise than the game reads it.
        // ((Game 0.9) #!alias is read as the game reads it (GameShim/IniHandler); ((1.0.1) so is #!copy, a file that makes ITSELF from
        // another: rn_ao_leaf, raf_victor_k2, ara_agi_narwal). What changes OTHER files (#!extend, #!prepend) still stops the run.)
        List<string> unsupported = Unsupported(out HashSet<string> madeFromAnother);
        if (unsupported.Count > 0)
        {
            Console.Error.WriteLine("The game's files use what tools/UnitSnapshot's ini reader doesn't port (GameShim/IniHandler.cs):");
            unsupported.ForEach(u => Console.Error.WriteLine("  " + u));
            return 3;
        }

        var provider = Singleton<UnitMetadataProvider>.Instance;
        provider.EnsureStart();
        foreach (string malformed in provider.Malformed)
            Console.WriteLine($"  unit left out, as the game leaves it out: {malformed}");
        var known = new HashSet<string>(provider.UnitData.Keys.Select(k => k.Item2));
        if (madeFromAnother.Count > 0)
            Console.WriteLine($"  made from another file (#!copy), read as the game reads them: {string.Join(", ", madeFromAnother.OrderBy(m => m))}");
        bool IsAmmo(string id) => GameFiles.Get("ammunition/" + id + ".ini") != null;

        // ((Game 0.9 port) --loadouts: writes nothing. For every campaign that names loadouts (campaign.json "loadouts"), each class
        // as the mod's catalogue reads it from the installed game for that campaign, beside the game's own choice by the year: the
        // check of the game-side read (UnitCatalog.StoresIn), which the tests can't make (they read the snapshot).
        if (args.Contains("--loadouts"))
            return Loadouts(repo);

        // The ids to cover: the benchmarks' (units and weapons), and the units the campaigns name anywhere (forces, catalogues,
        // air wings, values ...).
        string benchmarks = Path.Combine(repo, "docs", "AUTO-RESOLVE-BENCHMARKS.md");
        var ids = Regex.Matches(File.ReadAllText(benchmarks), "`([a-z0-9][a-z0-9_.\\-]*)`").Select(m => m.Groups[1].Value).ToHashSet();
        var units = new SortedSet<string>(ids.Where(known.Contains), StringComparer.Ordinal);
        var weapons = new SortedSet<string>(ids.Where(id => !known.Contains(id) && IsAmmo(id)), StringComparer.Ordinal);
        var other = ids.Where(id => id.Contains('_') && !known.Contains(id) && !IsAmmo(id)).OrderBy(id => id).ToList();
        if (other.Count > 0)
            Console.WriteLine($"  benchmark ids that are no game unit or weapon (skipped): {string.Join(", ", other)}");
        foreach (string campaign in Directory.GetDirectories(Path.Combine(repo, "mod", "dynamic_campaigns")).OrderBy(d => d, StringComparer.Ordinal))
        {
            string file = Path.Combine(campaign, "campaign.json");
            if (File.Exists(file))
                foreach (string text in Strings(JToken.Parse(File.ReadAllText(file))))
                    foreach (string word in text.Split(' '))
                        if (known.Contains(word))
                            units.Add(word);
        }

        // (The build for information; the hash of the files read is what tells a stale snapshot: UnitSnapshot.HashOf.)
        string build = UnitSnapshot.GameBuild(game), hash = UnitSnapshot.HashOf(GameFiles.Root);
        Directory.CreateDirectory(output);
        foreach (int year in Years)
        {
            UnitSnapshot snapshot = Snapshot(year, units, weapons, build, hash);
            string path = Path.Combine(output, UnitSnapshot.FileName(year));
            // ((Game 0.9 port, package 4) --add: the snapshot already there keeps every figure it has, made from whatever game it was
            // made from (its header too, so it still says so), and only gains the units and weapons it lacks: new units reach the
            // tests without the rest of the model moving to another game version's numbers, which is a decision of its own.)
            if (addOnly && File.Exists(path))
            {
                UnitSnapshot kept = UnitSnapshot.Read(File.ReadAllText(path));
                List<string> added = AddTo(kept, snapshot);
                Console.WriteLine($"{year}: kept as it was (game {kept.Game}), {added.Count} added from the installed game ({build}){(added.Count > 0 ? ": " + string.Join(", ", added) : "")}");
                snapshot = kept;
            }
            File.WriteAllText(path, snapshot.Write());
            Console.WriteLine($"{year}: {snapshot.Ships.Count} ships and land units, {snapshot.Aircraft.Count} aircraft, {snapshot.Weapons.Count} weapons -> {path}");
        }
        return 0;
    }

    private static int Loadouts(string repo)
    {
        foreach (string campaign in Directory.GetDirectories(Path.Combine(repo, "mod", "dynamic_campaigns")).OrderBy(d => d, StringComparer.Ordinal))
        {
            string file = Path.Combine(campaign, "campaign.json");
            if (!File.Exists(file))
                continue;
            CampaignDefinition c = CampaignDefinition.Load(file);
            foreach (KeyValuePair<string, string> named in c.loadouts)
            {
                string Load(Dictionary<string, int> ammo) => string.Join(", ", ammo.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key} {a.Value}"));
                string Line(UnitCatalog catalog)
                {
                    ShipSpec s = catalog.Ship(named.Key);
                    return $"{s.DefaultLoadout} (in a mission: {catalog.Loadout(named.Key, null) ?? "Default"}; price {s.Value:0}): {Load(s.Ammo)}";
                }

                UnitCatalog.Forget();
                Plugin.Log.Warnings.Clear();
                string byYear = Line(new UnitCatalog(c.start.Year, c.airWings, c.values));
                var own = new UnitCatalog(c.start.Year, c.airWings, c.values, c.loadouts);
                Console.WriteLine($"{Path.GetFileName(campaign)}: {named.Key} named \"{named.Value}\"");
                Console.WriteLine($"  by the year {c.start.Year}: {byYear}");
                Console.WriteLine($"  in the campaign:  {Line(own)}");
                foreach (ShipLoadout l in own.Ship(named.Key).Loadouts)
                    Console.WriteLine($"  a hull refitted to {l.Name} (in a mission: {own.Loadout(named.Key, l.Name) ?? "Default"}; {own.Ship(named.Key).LoadoutCost.GetValueOrDefault(l.Name):+0;-0;0} over the class's price): {Load(l.Ammo)}");
                foreach (string warning in Plugin.Log.Warnings.Distinct())
                    Console.WriteLine("  WARNING " + warning);
            }
        }
        return 0;
    }

    private static UnitSnapshot Snapshot(int year, IEnumerable<string> units, IEnumerable<string> weapons, string build, string hash)
    {
        UnitCatalog.Forget();
        Plugin.Log.Warnings.Clear();
        // (As a campaign of `year` makes it: no campaign air wing changes or prices, the game's own data.)
        var catalog = new UnitCatalog(year);
        var snapshot = new UnitSnapshot { Year = year, Game = build, Source = "StreamingAssets/original", DataHash = hash };
        var ammo = new SortedSet<string>(weapons, StringComparer.Ordinal);
        var queue = new Queue<string>(units);
        var seen = new HashSet<string>(units);
        void Unit(string unit)
        {
            if (unit != null && UnitCatalog.Find(unit).Parameters != null && seen.Add(unit))
                queue.Enqueue(unit);
        }

        while (queue.Count > 0)
        {
            string unit = queue.Dequeue();
            snapshot.Names[unit] = catalog.DisplayName(unit);
            if (UnitCatalog.Find(unit).Folder == "aircraft")
            {
                AircraftSpec aircraft = catalog.Aircraft(unit);
                snapshot.Aircraft[unit] = aircraft;
                foreach (LoadoutSpec loadout in aircraft.Loadouts)
                    ammo.UnionWith(loadout.Weapons.Keys);
                continue;
            }
            ShipSpec ship = catalog.Ship(unit);
            snapshot.Ships[unit] = ship;
            snapshot.SpeedKnots[unit] = catalog.ShipSpeedKnots(unit);
            if (catalog.IsSubmarine(unit))
                snapshot.Submarines.Add(unit);
            ammo.UnionWith(ship.Ammo.Keys);
            foreach (ShipLoadout loadout in ship.Loadouts)
                ammo.UnionWith(loadout.Ammo.Keys);
            // ((0.26, own ratings) And what its rated systems may fire, none aboard too: a gun's other shells, Data/Ratings.)
            foreach (SystemFact system in ship.Facts?.Systems.Values.SelectMany(s => s) ?? Enumerable.Empty<SystemFact>())
                ammo.UnionWith(system.Ammo);
            // The aircraft it carries, in any of its hulls' wings.
            foreach (var (aircraft, _) in ship.AirGroup.Concat(ship.HullAirGroups.Values.SelectMany(g => g)))
                Unit(aircraft);
        }
        foreach (string key in ammo)
        {
            snapshot.Weapons[key] = catalog.Weapon(key);
            snapshot.AmmoNames[key] = catalog.AmmoName(key);
            snapshot.AmmoCategories[key] = catalog.AmmoCategory(key);
        }
        // (Land units have no telegraph: UnitCatalog's 16 kn for them, as in game, without its warning for each.)
        var land = new HashSet<string>(snapshot.Ships.Keys.Where(u => UnitCatalog.Find(u).Folder == "land_units").Select(u => $"No telegraph speeds for {u};"));
        foreach (string warning in Plugin.Log.Warnings.Distinct().Where(w => !land.Any(w.StartsWith)))
            Console.WriteLine($"  {year}: {warning}");
        return snapshot;
    }

    // What `from` holds and `kept` lacks, added to `kept`; the units and weapons added, by id.
    private static List<string> AddTo(UnitSnapshot kept, UnitSnapshot from)
    {
        var added = new List<string>();
        void Add<T>(SortedDictionary<string, T> mine, SortedDictionary<string, T> theirs, bool told)
        {
            foreach (var (key, value) in theirs)
                if (!mine.ContainsKey(key))
                {
                    mine[key] = value;
                    if (told)
                        added.Add(key);
                }
        }

        foreach (string ship in from.Ships.Keys.Where(s => !kept.Ships.ContainsKey(s) && from.Submarines.Contains(s)))
            kept.Submarines.Add(ship);
        Add(kept.Ships, from.Ships, true);
        Add(kept.Aircraft, from.Aircraft, true);
        Add(kept.Weapons, from.Weapons, true);
        Add(kept.Names, from.Names, false);
        Add(kept.SpeedKnots, from.SpeedKnots, false);
        Add(kept.AmmoNames, from.AmmoNames, false);
        Add(kept.AmmoCategories, from.AmmoCategories, false);
        return added;
    }

    // Every string of a JSON document, property names included (campaign.json's "values" and "airWings" are keyed by unit).
    private static IEnumerable<string> Strings(JToken token)
    {
        switch (token)
        {
            case JObject o:
                foreach (JProperty p in o.Properties())
                {
                    yield return p.Name;
                    foreach (string s in Strings(p.Value))
                        yield return s;
                }
                break;
            case JArray a:
                foreach (string s in a.SelectMany(Strings))
                    yield return s;
                break;
            case JValue v when v.Type == JTokenType.String:
                yield return (string)v;
                break;
        }
    }

    // The game's ini directives GameShim doesn't port (#!copy, #!extend, #!prepend: any "#!" line but #!repeat, #!end and #!alias) in
    // the base game's files, and language files in .json (LocalizationLoader reads those before the .ini).
    private static List<string> Unsupported(out HashSet<string> madeFromAnother)
    {
        var found = new List<string>();
        madeFromAnother = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(GameFiles.Root, "*.ini", SearchOption.AllDirectories))
            foreach (string line in File.ReadLines(file))
            {
                string text = line.Trim();
                if (text.StartsWith("#!alias", StringComparison.Ordinal))
                    continue;   // (read as the game reads it)
                if (text.StartsWith("#!copy", StringComparison.OrdinalIgnoreCase))
                {
                    madeFromAnother.Add(Path.GetFileNameWithoutExtension(file));
                    continue;   // (its other lines still looked at: an #!extend or #!prepend below it stops the run)
                }
                if (text.StartsWith("#!", StringComparison.Ordinal) && !text.StartsWith("#!repeat", StringComparison.Ordinal) && !text.StartsWith("#!end", StringComparison.Ordinal))
                {
                    found.Add($"{Path.GetRelativePath(GameFiles.Root, file)}: {text}");
                    break;
                }
            }
        string english = Path.Combine(GameFiles.Root, "language_en");
        if (Directory.Exists(english))
            found.AddRange(Directory.EnumerateFiles(english, "*.json", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(GameFiles.Root, f) + ": a .json language file"));
        return found;
    }
}
