using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

// (0.26, auto-resolve step 1) The game's own unit data for the tests: a snapshot of what the mod's UnitCatalog reads from the
// game's files for a campaign year (fixtures/game_units_<year>.json), written by tools/UnitSnapshot, which compiles
// src/Game/Units/UnitCatalog.cs and ShipStores.cs unchanged over a port of the game's ini reader (README: "Regenerating the
// unit snapshot"). Ships (and land units, which the catalogue reads as ships), aircraft with their loadouts, and every weapon
// they carry: capacities, AAW ratings, CIWS, ECM, magazines and launcher rounds (containers x weapons.ini attachments), with
// the date-based weapons named for the year, as a campaign of that year has them. It replaces hand-written specs, whose
// figures had drifted from the files (docs/AUTO-RESOLVE-BENCHMARKS.md, "Fixture discrepancies").
//
// The file format (UnitSnapshot) is this file's; the tool links it, so the writer and the reader can't disagree.
internal sealed class UnitSnapshot
{
    // The campaign year the data is for (the loadouts in service and the date-based weapons named then).
    public int Year;
    // The game build it was read from ("0.8.6 Build 261014", the game's changelog; "unknown" without one), for information, and the
    // files ("StreamingAssets/original").
    public string Game;
    public string Source;
    // What the snapshot was made from: HashOf the base game's files when it was written. A game update
    // that changes none of them leaves it valid; one that does makes it stale (UnitSnapshotTests.SnapshotIsOfTheInstalledGame).
    public string DataHash;

    // The folders of StreamingAssets/original whose ini files the generator reads: units, ammunition, systems (weapons.ini,
    // sensors.ini) and the English names.
    public static readonly string[] DataFolders = { "aircraft", "ammunition", "biologic", "land_units", "language_en", "systems", "vessels" };

    // SHA-256 over every ini file of DataFolders (recursively), in ordinal order of their paths: each path relative to `original`
    // (forward slashes) and its bytes. Shared by the generator and the test, so the two can't compute it differently.
    public static string HashOf(string original)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var files = DataFolders.Select(f => Path.Combine(original, f)).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.ini", SearchOption.AllDirectories))
            .Select(f => (Path: Path.GetRelativePath(original, f).Replace('\\', '/'), File: f))
            .OrderBy(f => f.Path, StringComparer.Ordinal);
        foreach (var (path, file) in files)
        {
            byte[] name = System.Text.Encoding.UTF8.GetBytes(path + "\n");
            sha.TransformBlock(name, 0, name.Length, null, 0);
            byte[] bytes = File.ReadAllBytes(file);
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash).ToLowerInvariant();
    }

    // The game's build, from StreamingAssets/changelog.txt (its first "x.y.z Build n"), "unknown" without one.
    public static string GameBuild(string streamingAssets)
    {
        string changelog = Path.Combine(streamingAssets, "changelog.txt");
        return File.Exists(changelog)
            ? File.ReadLines(changelog).Select(l => System.Text.RegularExpressions.Regex.Match(l, "\\d+\\.\\d+\\.\\d+ Build \\d+")).FirstOrDefault(m => m.Success)?.Value ?? "unknown"
            : "unknown";
    }
    // By unit ini: ships and land units (IUnitCatalog.Ship), aircraft (IUnitCatalog.Aircraft); by ammunition: weapons.
    public SortedDictionary<string, ShipSpec> Ships = new SortedDictionary<string, ShipSpec>(StringComparer.Ordinal);
    public SortedDictionary<string, AircraftSpec> Aircraft = new SortedDictionary<string, AircraftSpec>(StringComparer.Ordinal);
    public SortedDictionary<string, WeaponSpec> Weapons = new SortedDictionary<string, WeaponSpec>(StringComparer.Ordinal);
    // The rest of IUnitCatalog, by unit or ammunition: names as the game shows them (its English files, native names), ships'
    // Ahead Standard (kn), the submarines, and each weapon's category.
    public SortedDictionary<string, string> Names = new SortedDictionary<string, string>(StringComparer.Ordinal);
    public SortedDictionary<string, double> SpeedKnots = new SortedDictionary<string, double>(StringComparer.Ordinal);
    public SortedSet<string> Submarines = new SortedSet<string>(StringComparer.Ordinal);
    public SortedDictionary<string, string> AmmoNames = new SortedDictionary<string, string>(StringComparer.Ordinal);
    public SortedDictionary<string, AmmoCategory> AmmoCategories = new SortedDictionary<string, AmmoCategory>(StringComparer.Ordinal);

    // The specs' public fields only (their computed properties, Nuclear or Unarmed, are not data), enums by name, in a stable
    // order: a regenerated snapshot differs from the last only where the game's data does.
    public static readonly JsonSerializerSettings Json = new JsonSerializerSettings
    {
        ContractResolver = new FieldsOnly(),
        Formatting = Formatting.Indented,
        Converters = { new Newtonsoft.Json.Converters.StringEnumConverter() },
        FloatFormatHandling = FloatFormatHandling.String,
        ObjectCreationHandling = ObjectCreationHandling.Reuse,
    };

    private sealed class FieldsOnly : DefaultContractResolver
    {
        protected override List<MemberInfo> GetSerializableMembers(Type objectType) =>
            objectType.Namespace != null && objectType.Namespace.StartsWith("DynamicCampaignMod", StringComparison.Ordinal) || objectType == typeof(UnitSnapshot)
                ? objectType.GetFields(BindingFlags.Public | BindingFlags.Instance).Cast<MemberInfo>().ToList()
                : base.GetSerializableMembers(objectType);

        protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
        {
            JsonProperty property = base.CreateProperty(member, memberSerialization);
            // (Readonly lists, AircraftSpec.Squadrons: filled in place.)
            if (member is FieldInfo field && field.IsInitOnly)
                property.Readable = property.Writable = true;
            return property;
        }
    }

    public static string FileName(int year) => $"game_units_{year}.json";

    public string Write() => JsonConvert.SerializeObject(this, Json);

    public static UnitSnapshot Read(string json) => JsonConvert.DeserializeObject<UnitSnapshot>(json, Json);
}

#if !UNIT_SNAPSHOT_TOOL
// An IUnitCatalog over a snapshot: the game's data for the tests, as UnitCatalog gives it in game. A unit or weapon that isn't in
// the snapshot throws (add it to tools/UnitSnapshot's list and regenerate) rather than falling back to made-up figures. The specs
// are this catalogue's own: a test may change one without touching another catalogue loaded from the same file.
internal sealed class SnapshotCatalog : IUnitCatalog
{
    public readonly UnitSnapshot Data;

    private SnapshotCatalog(UnitSnapshot data) => Data = data;

    // The snapshot of `year` (1985: East Asia and Red Tide; 1972: Atlantic): the file's text is read from disk once a run, its JSON
    // deserialized anew on each Load (so each catalogue has specs of its own).
    public static SnapshotCatalog Load(int year)
    {
        lock (Texts)
        {
            if (!Texts.TryGetValue(year, out string json))
            {
                string path = Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), UnitSnapshot.FileName(year));
                if (!File.Exists(path))
                    throw new FileNotFoundException($"No game unit snapshot for {year}: run tools/UnitSnapshot (README).", path);
                Texts[year] = json = File.ReadAllText(path);
            }
            return new SnapshotCatalog(UnitSnapshot.Read(json));
        }
    }

    private static readonly Dictionary<int, string> Texts = new Dictionary<int, string>();

    private static T Get<T>(IDictionary<string, T> data, string key, string what) =>
        key != null && data.TryGetValue(key, out T value) ? value
        : throw new KeyNotFoundException($"{what} '{key}' is not in the game unit snapshot: add it to tools/UnitSnapshot and regenerate.");

    // (As UnitCatalog: no ammunition, an empty weapon.)
    public WeaponSpec Weapon(string ammo) => string.IsNullOrEmpty(ammo) ? new WeaponSpec { Key = ammo } : Get(Data.Weapons, ammo, "Weapon");
    public AircraftSpec Aircraft(string unitIni) => Get(Data.Aircraft, unitIni, "Aircraft");
    public ShipSpec Ship(string unitIni) => Get(Data.Ships, unitIni, "Ship");
    public string DisplayName(string unitIni) => Get(Data.Names, unitIni, "Unit");
    public double ShipSpeedKnots(string unitIni) => Get(Data.SpeedKnots, unitIni, "Ship");
    public bool IsSubmarine(string unitIni) => Data.Submarines.Contains(unitIni);
    public string AmmoName(string ammo) => string.IsNullOrEmpty(ammo) ? "" : Get(Data.AmmoNames, ammo, "Weapon");
    public AmmoCategory AmmoCategory(string ammo) => string.IsNullOrEmpty(ammo) ? DynamicCampaignMod.Core.Data.AmmoCategory.Other : Get(Data.AmmoCategories, ammo, "Weapon");
}
#endif
