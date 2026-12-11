using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

// (0.26, auto-resolve step 1) The rest of the game's API that src/Game/Units/UnitCatalog.cs and ShipStores.cs call, for tools/UnitSnapshot:
// the same names and signatures, so the mod's files compile here unchanged, each member doing what the game's does for the data the
// mod reads (as the game's Seapower-Scripts.dll 0.8.6 does it; the game's class and method named on each). Only StreamingAssets/original is read
// (GameFiles.Root): the game's own data, no mod, no user folder; English names, NATO names off (the game's defaults).
namespace SeaPower
{
    internal static class GameFiles
    {
        // StreamingAssets/original.
        public static string Root;

        // FileManager.GetFile with the base game alone: the file under the root, or null.
        public static string Get(string relative)
        {
            string path = Path.Combine(Root, relative.Replace('\\', '/').TrimStart('/'));
            return File.Exists(path) ? path : null;
        }

        // ((1.0.1, game 0.9's #!copy) IniHandler.open's own lookup: FileManager.GetFile, else (ResolveCopiedCompanionFile) the companion
        // file of the unit it is copied from: "vessels/rn_ao_leaf_names.ini" missing, "vessels/civ_ms_sealift_pacific_names.ini", by the
        // longest copied unit's name the file's name starts with (CopySources), each of its sources in turn; null with none.)
        public static string Resolve(string relative)
        {
            string found = Get(relative);
            if (found != null || string.IsNullOrEmpty(relative))
                return found;
            string clean = relative.Replace('\\', '/').TrimStart('/');
            string name = Path.GetFileNameWithoutExtension(clean);
            string copied = null;
            foreach (string key in CopySources.All.Keys)
                if (name.Length > key.Length && name.StartsWith(key, StringComparison.OrdinalIgnoreCase) && (copied == null || key.Length > copied.Length))
                    copied = key;
            if (copied == null)
                return null;
            string folder = Path.GetDirectoryName(clean) ?? "", rest = name.Substring(copied.Length) + Path.GetExtension(clean);
            foreach (string source in CopySources.All[copied])
                if (Get(Path.Join(folder, source + rest).Replace('\\', '/')) is string file)
                    return file;
            return null;
        }

        private static readonly ConcurrentDictionary<string, IniHandler> Parsed = new ConcurrentDictionary<string, IniHandler>(StringComparer.OrdinalIgnoreCase);

        // Each file parsed once, as the game's cache keeps it.
        public static IniHandler Open(string path) => path == null ? null : Parsed.GetOrAdd(Path.GetFullPath(path), IniHandler.Read);

        // A virtual file: `<basePath>/<fileName>.ini`, then every ini of `<basePath>/<folderName>/`, merged key by key (the later wins).
        public static IniHandler Virtual(string basePath, string fileName, string folderName)
        {
            IniHandler merged = IniHandler.Empty();
            merged.Merge(Open(Get(Path.Combine(basePath, fileName + ".ini"))));
            string folder = Path.Combine(Root, basePath, folderName ?? "");
            if (Directory.Exists(folder))
                // (In ordinal order, the same on every machine.)
                foreach (string file in Directory.GetFiles(folder, "*.ini").OrderBy(f => f, StringComparer.Ordinal))
                    merged.Merge(Open(file));
            return merged;
        }
    }

    public static class Utils
    {
        // Utils.openIniFile(rootPath, name): the file found under its path (FileManager.GetFile), else null.
        public static IniHandler openIniFile(string rootPath, string name, bool logErrors = true, bool useCaching = true)
        {
            string path = (rootPath + "/" + name).Replace('\\', '/');
            while (path.Contains("//"))
                path = path.Replace("//", "/");
            return GameFiles.Open(GameFiles.Resolve(path));
        }

        private static readonly ConcurrentDictionary<string, IniHandler> VirtualFiles = new ConcurrentDictionary<string, IniHandler>();

        // Utils.openVirtualIniFile: systems/weapons.ini merged with systems/weapons/*.ini of every enabled folder (here the base game's).
        public static IniHandler openVirtualIniFile(string basePath, string fileName, string folderName, bool checkCached = true) =>
            VirtualFiles.GetOrAdd(basePath + "|" + fileName + "|" + folderName, _ => GameFiles.Virtual(basePath, fileName, folderName));
    }

    public class Singleton<T> where T : new()
    {
        public static readonly T Instance = new T();
    }

    public class LanguageResourceHandler
    {
        public string Language = "en";
    }

    public static class LocalizationLoader
    {
        private static readonly ConcurrentDictionary<string, IniHandler> Files = new ConcurrentDictionary<string, IniHandler>();

        // LocalizationLoader.OpenVirtualLocalizationFile: <basePath>/<fileName>.ini merged with <basePath>/<folderName>/*.ini. (The game
        // also reads .json language files; the base game has none, and Program refuses to run if it does.)
        public static IniHandler OpenVirtualLocalizationFile(string basePath, string fileName, string folderName, bool checkCached = true) =>
            Files.GetOrAdd(basePath + "|" + fileName + "|" + folderName, _ => GameFiles.Virtual(basePath, fileName, folderName));

        // NATO weapon names off (the game's default; OptionsManager.UseNatoWeaponNames): the names as they are.
        public static string[] ApplyNatoWeaponName(IniHandler localization, string ammunitionRef, string[] nameData) => nameData;
    }

    public class ObjectBase
    {
        public enum ObjectType
        {
            Other,
            Vessel,
            Submarine,
            Aircraft,
            Helicopter,
            LandUnit,
            Biologic,
            Missile,
            Torpedo,
            ASROC,
            RBU,
            Bomb,
            AerialRocket,
            Chaff,
            Noisemaker,
            Decoy,
            Projectile,
            Wakebubble,
            AI_Marker,
        }
    }

    public class Ammunition
    {
        public enum Type
        {
            Unknown,
            Projectile,
            Missile,
            RBU,
            ASROC,
            Torpedo,
            Noisemaker,
            Chaff,
            Bomb,
            AerialRocket,
            None,
            Sonobuoy,
            MLRS,
            Cluster,
            MOSS,
            Paratrooper,
            Fueltank,
            AirDepthCharge,
        }
    }

    public class AmmunitionSimpleParameters
    {
        public Ammunition.Type _type;
        public string DisplayedName;
    }

    // ECMParameters(systemName)._type: the system's [<name>] Type in systems/sensors.ini (SystemLibraries.Sensor<EcmRecord>; a system
    // it hasn't, the record's default Type "": Defensive).
    public class ECMParameters
    {
        public enum ECMType
        {
            Defensive,
            Offensive,
            Universal,
        }

        public ECMType _type;

        public ECMParameters(string systemName)
        {
            IniHandler sensors = Utils.openVirtualIniFile("systems", "sensors", "sensors");
            string type = !string.IsNullOrEmpty(systemName) && sensors.doesSectionExist(systemName)
                ? sensors.readValue(systemName, "Type", "", performLogging: false) : "";
            _type = type.ToLower() switch
            {
                "offensive" => ECMType.Offensive,
                "universal" => ECMType.Universal,
                _ => ECMType.Defensive,
            };
        }
    }

    // VariantInfo: what UnitCatalog reads of a unit's variants (a ship's hulls, an aircraft's squadrons).
    public struct VariantInfo
    {
        public int Index { get; set; }
        public string ObjectName { get; set; }
        public string ShortName { get; set; }
        public string Nation { get; set; }
        public int ServiceEntryYear { get; set; }
        public int ServiceExitYear { get; set; }
        public string LoadoutVariant { get; set; }
    }

    // SimpleObjectParameters as UnitMetadataProvider makes them (SimpleObjectParameters.LoadSimpleParameters and
    // InitializeSimpleParameters), the fields UnitCatalog reads: the unit's type (ReadObjectType), its names and type abbreviation
    // (language_en/<folder>_names.ini, read when it has a _variants.ini or _squadrons.ini), its variants or squadrons, and a ship's
    // telegraph speeds (LoadSurfaceTelegraph / LoadSubmergedTelegraph).
    public class SimpleObjectParameters
    {
        public ObjectBase.ObjectType _objectType;
        public float[] _telegraphValuesInKnots;
        public string _typeAbbr;
        public string _typeFullName;
        public Dictionary<string, VariantInfo> _variants;
        // ((Rework O1) UnitCatalog.Description reads it (the recognition cards, Rework M1f); not ported, nothing the snapshot writes: null.)
        public string _defaultDescription;
        // NATO unit names off (OptionsManager.NatoUnitNamesEnabled): the native ones.
        public string DefaultName { get; set; }
        public string ClassName { get; set; }

        private static readonly Regex VariantNumber = new Regex("\\d{1,}");

        public static SimpleObjectParameters Load(string objectIniName, string objectIniFolder)
        {
            IniHandler ini = Utils.openIniFile("/" + objectIniFolder, "/" + objectIniName + ".ini");
            var output = new SimpleObjectParameters { _objectType = ReadObjectType(ini) };
            if (ini == null)
                return output;
            // (CreateForType: a Vessel, or a unit of no known type in vessels/, has its surface telegraph; a Submarine or a Biologic (one
            // of no known type in biologic/) its submerged one, the same ladder: the file's TelegraphVelocities, else one built from
            // MaxForwardVelocity. Aircraft and land units have none.)
            bool vessel = output._objectType == ObjectBase.ObjectType.Vessel
                          || output._objectType == ObjectBase.ObjectType.Other && objectIniFolder == "vessels";
            bool submerged = output._objectType == ObjectBase.ObjectType.Submarine || output._objectType == ObjectBase.ObjectType.Biologic
                             || output._objectType == ObjectBase.ObjectType.Other && objectIniFolder == "biologic";
            if (vessel || submerged)
            {
                if (!output.ReadTelegraphArray(ini))
                    output.BuildTelegraphLadder(Math.Max(ini.readValue("Physics", "MaxForwardVelocity", 32f), 1f), Math.Max(ini.readValue("Physics", "MaxBackwardVelocity", 6f), 1f));
                if (vessel)
                    output._telegraphValuesInKnots[1] = 0f;
            }
            string names = objectIniFolder switch
            {
                "vessels" => "vessel_names",
                "land_units" => "land_units_names",
                "biologic" => "biologic_names",
                "aircraft" => "aircraft_names",
                _ => "",
            };
            IniHandler language = LocalizationLoader.OpenVirtualLocalizationFile("language_en", names, names);
            string missing = "MISSING: " + objectIniName + " name or squadron reference";
            foreach (string file in new[] { "_variants.ini", "_squadrons.ini" })
            {
                IniHandler variants = Utils.openIniFile("/" + objectIniFolder, "/" + objectIniName + file, logErrors: false);
                if (variants == null)
                    continue;
                string prefix = file == "_variants.ini" ? "Variant" : "Squadron";
                string[] type = language.readValue(objectIniName, "Type", "").Split(',');
                string[] main = language.readValue(objectIniName, "Default", missing).Split(',');
                int count = variants.readValue("General", file == "_variants.ini" ? "NumberOfVariants" : "NumberOfSquadrons", 0);
                var dictionary = new Dictionary<string, VariantInfo>();
                foreach (string section in variants.getNamesOfAllSections())
                {
                    if (!section.StartsWith(prefix, StringComparison.Ordinal) && section != "Default")
                        continue;
                    int.TryParse(VariantNumber.Match(section).Value, out int number);
                    if (section != "Default" && number > count)
                        continue;
                    string service = variants.readValue(section, "ServiceDate", "");
                    if (service == "")
                        service = variants.readValue("Default", "ServiceDate", "");
                    string[] years = service.Split("|");
                    string[] name = language.readValue(objectIniName, section, missing).Split(',');
                    dictionary[section] = new VariantInfo
                    {
                        Index = number,
                        ObjectName = name[0],
                        ShortName = name.Length > 1 ? name[1] : name[0],
                        Nation = variants.readValue(section, "Nation", ""),
                        ServiceEntryYear = years[0].Length > 0 ? int.Parse(years[0]) : 0,
                        ServiceExitYear = years.Length > 1 && years[1].Length > 0 ? int.Parse(years[1]) : 0,
                        LoadoutVariant = variants.readValue(section, "LoadoutVariant", ""),
                    };
                }
                output.DefaultName = main[0];
                output.ClassName = main.Length >= 2 ? main[1] : main[0];
                output._typeAbbr = type[0];
                output._typeFullName = type.Length >= 2 ? type[1] : type[0];
                output._variants = dictionary;
            }
            return output;
        }

        // SimpleObjectParameters.ReadObjectType: [General] UnitType (VTOL and STOL are aircraft), Other if none.
        private static ObjectBase.ObjectType ReadObjectType(IniHandler ini)
        {
            if (ini == null)
                return ObjectBase.ObjectType.Other;
            string text = ini.readValue("General", "UnitType", "").ToLower();
            if (text == "vtol" || text == "stol")
                text = "aircraft";
            Enum.TryParse(text, ignoreCase: true, out ObjectBase.ObjectType result);
            return result;
        }

        private bool ReadTelegraphArray(IniHandler ini)
        {
            if (!ini.doesKeyExist("Physics", "TelegraphVelocities"))
                return false;
            string[] parts = ini.readValue("Physics", "TelegraphVelocities", "").Split(',');
            if (parts.Length < 7)
                return false;
            var speeds = new float[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!float.TryParse(parts[i], System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowThousands,
                                    System.Globalization.CultureInfo.InvariantCulture, out speeds[i]))
                    return false;
            _telegraphValuesInKnots = speeds;
            return true;
        }

        private void BuildTelegraphLadder(float maxForwardVel, float maxBackwardVel)
        {
            _telegraphValuesInKnots = new float[7];
            _telegraphValuesInKnots[0] = -maxBackwardVel;
            _telegraphValuesInKnots[1] = 0f;
            for (int i = 2; i < 7; i++)
                _telegraphValuesInKnots[i] = (i - 1) * maxForwardVel / 5f;
        }
    }

    // UnitMetadataProvider: UnitData by (folder, ini), the units of aircraft/, land_units/, vessels/ and biologic/ in that order (each
    // folder's ini files but its _squadrons, _variants, _names, _names_ext, shared_settings and test files). AmmunitionData is left
    // empty: UnitCatalog then reads a weapon's type from its file's [General] Type, which is where the game's comes from.
    public class UnitMetadataProvider
    {
        public Dictionary<(string, string), (int, SimpleObjectParameters)> UnitData { get; private set; }
        public ConcurrentDictionary<string, AmmunitionSimpleParameters> AmmunitionData { get; } = new ConcurrentDictionary<string, AmmunitionSimpleParameters>();

        // Units that couldn't be read (the game logs them as malformed and leaves them out).
        public readonly List<string> Malformed = new List<string>();

        public void EnsureStart()
        {
            if (UnitData != null)
                return;
            UnitData = new Dictionary<(string, string), (int, SimpleObjectParameters)>();
            int id = 0;
            foreach (string folder in new[] { "aircraft", "land_units", "vessels", "biologic" })
            {
                string path = Path.Combine(GameFiles.Root, folder);
                if (!Directory.Exists(path))
                    continue;
                foreach (string file in Directory.GetFiles(path, "*.ini").OrderBy(f => f, StringComparer.Ordinal))
                {
                    if (new[] { "_squadrons.ini", "_variants.ini", "_names.ini", "_names_ext.ini", "shared_settings.ini", "test.ini" }.Any(file.EndsWith))
                        continue;
                    string ini = Path.GetFileNameWithoutExtension(file);
                    try
                    {
                        UnitData[(folder, ini)] = (id++, SimpleObjectParameters.Load(ini, folder));
                    }
                    catch (Exception e)
                    {
                        Malformed.Add($"{folder}/{ini}: {e.Message}");
                    }
                }
            }
        }
    }
}

namespace DynamicCampaignMod
{
    // The mod's logger (BepInEx's ManualLogSource in game): warnings kept for the tool's report.
    internal static class Plugin
    {
        internal static readonly Logger Log = new Logger();

        internal sealed class Logger
        {
            public readonly List<string> Warnings = new List<string>();

            public void LogWarning(object text) => Warnings.Add(text?.ToString());

            public void LogInfo(object text)
            {
            }
        }
    }
}

namespace DynamicCampaignMod.Game
{
    // GameFacts.Has: the game's merged weapons.ini call exists (it does in 0.8.6), as in game.
    internal static class GameFacts
    {
        public const string MergedWeapons = "weapons.ini merged across mods for ships' launchers and gun mounts";

        public static bool Has(string feature) => feature == MergedWeapons;
    }
}
