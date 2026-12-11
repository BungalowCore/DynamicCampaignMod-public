using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SeaPower
{
    // (0.26, auto-resolve step 1) The game's IniHandler as the mod's UnitCatalog and ShipStores call it, for tools/UnitSnapshot: a port
    // of the game's reading rules (the game's code, 0.8.6) over the plain files of StreamingAssets/original, so that the
    // mod's own code, compiled unchanged, reads the files as the game does:
    // - IniHandler.ReadFileToIni: a line is trimmed; one starting with '//', '#' or ';' is a comment, any other is cut at its first
    //   ';', '//' or '#'; "[name]" opens a section (one whose name starts with ' ', '=', '-' or '*' is ignored, and so is a section
    //   met a second time in the same file: its keys are dropped); "key=value" keeps the key's first line (a key met again is
    //   ignored), the key and every '='-separated part of the value trimmed. Section names are case-sensitive, keys not (the
    //   game's FastIgnoreCaseStringComparer folds ASCII letters only).
    // - ExpandRepeatBlocks: #!repeat name=from-to|a|b ... #!end blocks repeated with {name} replaced (the Bunker Hill's and
    //   Spruance VLS's cells).
    // - ExpandContainerGrids: a section with ContainerGrid1 and no NumberOfContainers gets the count its grids expand to.
    // - TryReadRawValue and the readValue overloads: int and float parsed with NumberStyles.Any, invariant (the default kept when
    //   unparsable), bool true if the value contains "true" (any case) else false if it contains "false", an enum by its exact
    //   name or a defined number.
    // - (Game 0.9) #!alias <file>: the named file read after this one into the same sections, this file's keys kept (Read, ReadInto).
    // - ((1.0.1) Game 0.9's #!copy <file>[, <file>]: the files named read after this one into the same sections, this file's keys kept,
    //   before its aliases (Read, CopyFiles); a companion file it hasn't (its _names, _variants...) found as the copied unit's
    //   (GameFiles.Resolve); a section or key named after the unit that is missing, read as the copied unit's (TryRead, SectionOf;
    //   the copy sources scanned once: CopySources). After the game's own (0.9.3): IniHandler.CollectCopyFiles,
    //   ResolveCopiedCompanionFile, TryReadCopyFallback, TryGetSectionWithCopyFallback.)
    // The game's other directives (#!extend, #!prepend) aren't ported. Program refuses to run when the game's files use them (they
    // change other files), rather than read them otherwise than the game does. Mods' folders aren't read: the snapshot is the game's
    // own data.
    public class IniHandler
    {
        private readonly Dictionary<string, Dictionary<string, string>> _ini;

        private IniHandler(Dictionary<string, Dictionary<string, string>> ini) => _ini = ini;

        // A merged, virtual file (Utils.openVirtualIniFile, LocalizationLoader.OpenVirtualLocalizationFile): sections added whole or
        // key by key, a later file's key replacing an earlier one's (IniHandler.AddSection, AddSectionKey). (A section is copied in, not
        // shared as the game's AddSection shares it: merging never changes a parsed file kept in GameFiles' cache.)
        internal static IniHandler Empty() => new IniHandler(new Dictionary<string, Dictionary<string, string>>());

        internal void Merge(IniHandler other)
        {
            if (other == null)
                return;
            foreach (var (name, section) in other._ini)
            {
                if (_ini.TryGetValue(name, out var mine))
                    foreach (var (key, value) in section)
                        mine[key] = value;
                else
                    _ini[name] = new Dictionary<string, string>(section, FastIgnoreCase.Instance);
            }
        }

        // The file at `path`, parsed as the game parses it (null: no such file).
        internal static IniHandler Read(string path)
        {
            if (!File.Exists(path))
                return null;
            var ini = new Dictionary<string, Dictionary<string, string>>();
            // ((Game 0.9) IniHandler.open: the file itself, then every file it names with #!alias, in the order named, and those that
            // these name in turn, each once: a key the file gave is kept, the aliased file fills in the rest (rocn_ss_hai_shih over
            // ara_ss_santa_fe). A file the game doesn't find is passed over, as the game passes over it.)
            var aliases = new List<string>();
            var aliased = new List<string>();
            ReadInto(ini, path, aliases, aliased);
            // ((1.0.1, game 0.9's #!copy: IniHandler.CollectCopyFiles) Then every file it is copied from, named by #!copy before its first
            // section, and those these are copied from in turn, each once, into the same sections: a key the file gave is kept (rn_ao_leaf
            // over civ_ms_sealift_pacific, raf_victor_k2 over raf_victor). Before the aliases, as the game reads them; a copy target the
            // game doesn't find is passed over.)
            foreach (string copy in CopyFiles(path))
                ReadInto(ini, copy, aliases, aliased);
            while (aliases.Count > 0)
            {
                string alias = GameFiles.Get(aliases[0]);
                aliases.RemoveAt(0);
                if (alias != null)
                    ReadInto(ini, alias, aliases, aliased);
            }
            foreach (var (name, section) in ini)
                if (section.ContainsKey("ContainerGrid1"))
                    CountContainerGrids(section);
            return new IniHandler(ini);
        }

        // IniHandler.ReadFileToIni: one file's lines into `ini`. A section `ini` has already (from the file that aliased this one) is
        // gone on with, its keys kept; one met a second time in this same file is ignored.
        private static void ReadInto(Dictionary<string, Dictionary<string, string>> ini, string path, List<string> aliases, List<string> aliased)
        {
            var opened = new List<string>();
            Dictionary<string, string> current = null;
            foreach (string raw in ExpandRepeatBlocks(File.ReadAllLines(path), path))
            {
                string text = raw.Trim();
                if (text.StartsWith("#!alias", StringComparison.Ordinal))
                {
                    string alias = text.Replace("#!alias", "").Trim();
                    if (!aliased.Contains(alias))
                    {
                        aliased.Add(alias);
                        aliases.Add(alias);
                    }
                }
                if (CommentRegex.IsMatch(text))
                    continue;
                text = text.Split(CommentSeparators, StringSplitOptions.None)[0].Trim();
                Match match = SectionRegex.Match(text);
                if (match.Success)
                {
                    string name = match.Groups[1].Value;
                    if (Regex.Match(name, "^[ =\\-*]").Success || opened.Contains(name))
                    {
                        current = null;
                        continue;
                    }
                    if (ini.TryGetValue(name, out current))
                        continue;
                    current = new Dictionary<string, string>(FastIgnoreCase.Instance);
                    opened.Add(name);
                    ini.Add(name, current);
                    continue;
                }
                if (current == null)
                    continue;
                string[] parts = text.Split('=');
                if (parts.Length < 2)
                    continue;
                string key = parts[0].Trim();
                string value = string.Join("=", parts.Skip(1).Select(p => p.Trim()));
                if (!current.ContainsKey(key))
                    current.Add(key, value);
            }
        }

        // IniHandler.ReadCopyDirectives: the files a file's "#!copy a, b" lines name before its first section.
        internal static List<string> CopyDirectives(IEnumerable<string> lines)
        {
            var named = new List<string>();
            foreach (string line in lines)
            {
                string text = line.Trim();
                if (text.Length == 0)
                    continue;
                if (SectionRegex.IsMatch(text))
                    break;
                if (!text.StartsWith("#!copy", StringComparison.OrdinalIgnoreCase) || text.Length > "#!copy".Length && !char.IsWhiteSpace(text["#!copy".Length]))
                    continue;
                foreach (string part in text.Substring("#!copy".Length).Split(','))
                {
                    string file = part.Trim().Replace("\\", "/");
                    if (file.Length > 0)
                        named.Add(file);
                }
            }
            return named;
        }

        // IniHandler.CollectCopyFiles: the paths of the files `path` is copied from, transitively, each once, never itself.
        private static List<string> CopyFiles(string path)
        {
            List<string> named = CopyDirectives(File.ReadLines(path));
            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < named.Count; i++)
            {
                if (!seen.Add(named[i]) || !(GameFiles.Get(named[i]) is string file) || string.Equals(Path.GetFullPath(file), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                    continue;
                files.Add(file);
                named.AddRange(CopyDirectives(File.ReadLines(file)));
            }
            return files;
        }

        private static readonly Regex CommentRegex =new Regex("^(//|#|;)", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex SectionRegex = new Regex("^\\[(.+)\\]", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly string[] CommentSeparators = { ";", "//", "#" };

        // IniHandler.ExpandRepeatBlocks, without its error logging (a malformed block is dropped or kept as the game does).
        private static List<string> ExpandRepeatBlocks(string[] rawLines, string path)
        {
            var lines = new List<string>(rawLines.Length);
            List<string> block = null;
            List<(string Name, string[] Values)> variables = null;
            int times = 0;
            foreach (string line in rawLines)
            {
                string text = line.Trim();
                if (text.StartsWith("#!repeat", StringComparison.Ordinal))
                {
                    if (block != null)
                        continue;
                    block = new List<string>();
                    variables = new List<(string, string[])>();
                    times = 1;
                    foreach (string argument in text.Substring("#!repeat".Length).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int equals = argument.IndexOf('=');
                        if (equals <= 0)
                            continue;
                        string name = argument.Substring(0, equals), spec = argument.Substring(equals + 1);
                        Match range = Regex.Match(spec, "^(\\d+)-(\\d+)$");
                        string[] values;
                        if (range.Success)
                        {
                            int from = int.Parse(range.Groups[1].Value), to = int.Parse(range.Groups[2].Value), step = to >= from ? 1 : -1;
                            values = new string[(to - from) * step + 1];
                            for (int k = 0; k < values.Length; k++)
                                values[k] = (from + k * step).ToString();
                        }
                        else
                            values = spec.Split('|');
                        if (values.Length > times)
                            times = values.Length;
                        variables.Add(("{" + name + "}", values));
                    }
                }
                else if (text.StartsWith("#!end", StringComparison.Ordinal))
                {
                    if (block == null)
                        continue;
                    for (int l = 0; l < times; l++)
                        foreach (string blockLine in block)
                        {
                            string expanded = blockLine;
                            foreach (var (name, values) in variables)
                                expanded = expanded.Replace(name, values[Math.Min(l, values.Length - 1)]);
                            lines.Add(expanded);
                        }
                    block = null;
                    variables = null;
                }
                else if (block != null)
                    block.Add(line);
                else
                    lines.Add(line);
            }
            return lines;
        }

        // IniHandler.ExpandContainerGrids, as far as the mod reads it: NumberOfContainers when the section doesn't give it (each grid
        // ContainerGrid<n>_Modules x _CellsPerModule containers, less the cells of _Skip when it has a _HatchPattern; numbered on
        // from _FirstContainer when given). The containers' positions and hatches aren't the mod's business.
        private static void CountContainerGrids(Dictionary<string, string> section)
        {
            int Int(string key, int fallback) =>
                section.TryGetValue(key, out string value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;
            string Text(string key) => section.TryGetValue(key, out string value) ? value : "";
            int next = 1;
            for (int grid = 1; section.ContainsKey("ContainerGrid" + grid); grid++)
            {
                string name = "ContainerGrid" + grid, hatches = Text(name + "_HatchPattern");
                int firstModule = Int(name + "_FirstModule", 1), modules = Int(name + "_Modules", 1), cells = Int(name + "_CellsPerModule", 1);
                var skip = new HashSet<string>(Text(name + "_Skip").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0), FastIgnoreCase.Instance);
                next = Int(name + "_FirstContainer", next);
                for (int module = 0; module < modules; module++)
                    for (int cell = 0; cell < cells; cell++)
                    {
                        string hatch = hatches.Replace("{module}", (firstModule + module).ToString()).Replace("{cell}", (cell + 1).ToString());
                        if (hatches.Length <= 0 || !skip.Contains(hatch))
                            next++;
                    }
            }
            if (!section.ContainsKey("NumberOfContainers"))
                section.Add("NumberOfContainers", (next - 1).ToString());
        }

        // ((1.0.1, game 0.9's #!copy) IniHandler.TryReadRawValue with TryReadCopyFallback: the key, else in the same section a key named
        // after a unit the key's unit is copied from, else the section named after a unit this section's unit is copied from (its keys
        // with the same fallback): [rn_ao_leaf] in vessel_names.ini, missing, read as [civ_ms_sealift_pacific].)
        private bool TryRead(string sectionName, string key, out string value)
        {
            value = null;
            if (sectionName == null || key == null)
                return false;
            _ini.TryGetValue(sectionName, out var section);
            if (section != null && section.TryGetValue(key, out value))
                return true;
            if (section != null && CopySources.Of(key) is string[] keys)
                foreach (string other in keys)
                    if (section.TryGetValue(other, out value))
                        return true;
            if (CopySources.Of(sectionName) is string[] sections)
                foreach (string other in sections)
                    if (_ini.TryGetValue(other, out var copied) && KeyWithFallback(copied, key, out value))
                        return true;
            value = null;
            return false;
        }

        // IniHandler.TryReadKeyWithCopyFallback.
        private static bool KeyWithFallback(Dictionary<string, string> section, string key, out string value)
        {
            if (section.TryGetValue(key, out value))
                return true;
            if (CopySources.Of(key) is string[] keys)
                foreach (string other in keys)
                    if (section.TryGetValue(other, out value))
                        return true;
            value = null;
            return false;
        }

        // IniHandler.TryGetSectionWithCopyFallback.
        private Dictionary<string, string> SectionOf(string sectionName)
        {
            if (sectionName == null)
                return null;
            if (_ini.TryGetValue(sectionName, out var section))
                return section;
            if (CopySources.Of(sectionName) is string[] sections)
                foreach (string other in sections)
                    if (_ini.TryGetValue(other, out section))
                        return section;
            return null;
        }

        public string readValue(string sectionName, string key, string defaultValue, bool performLogging = true) =>
            TryRead(sectionName, key, out string value) ? value : defaultValue;

        public int readValue(string sectionName, string key, int defaultValue, bool performLogging = true) =>
            TryRead(sectionName, key, out string value) && int.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out int result) ? result : defaultValue;

        public float readValue(string sectionName, string key, float defaultValue, bool performLogging = true) =>
            TryRead(sectionName, key, out string value) && float.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out float result) ? result : defaultValue;

        public double readValue(string sectionName, string key, double defaultValue, bool performLogging = true) =>
            TryRead(sectionName, key, out string value) && double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out double result) ? result : defaultValue;

        public bool readValue(string sectionName, string key, bool defaultValue, bool performLogging = true)
        {
            if (!TryRead(sectionName, key, out string value))
                return defaultValue;
            if (value.IndexOf("true", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (value.IndexOf("false", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return defaultValue;
        }

        public TEnum readValue<TEnum>(string sectionName, string key, TEnum defaultValue, bool performLogging = true) where TEnum : struct, Enum
        {
            if (!TryRead(sectionName, key, out string value))
                return defaultValue;
            if (Enum.TryParse(value, out TEnum result) && Enum.IsDefined(typeof(TEnum), value))
                return result;
            if (int.TryParse(value, out int number) && Enum.IsDefined(typeof(TEnum), number))
                return (TEnum)Enum.ToObject(typeof(TEnum), number);
            return defaultValue;
        }

        public bool doesSectionExist(string sectionName) => SectionOf(sectionName) != null;

        public bool doesKeyExist(string sectionName, string key) => TryRead(sectionName, key, out _);

        public List<string> getNamesOfAllSections() => _ini.Keys.ToList();

        // (The game's returns an empty list for a section it hasn't.)
        public List<string> GetAllKeysOfSection(string sectionName) => SectionOf(sectionName)?.Keys.ToList() ?? new List<string>();

        public Dictionary<string, string> GetSectionKeyValues(string sectionName) => SectionOf(sectionName);
    }

    // ((1.0.1, game 0.9's #!copy) IniHandler.ScanForModifierFiles and FlattenCopySourceNames: every game file's "#!copy" lines before its
    // first section, by the file's name without extension, the names of the files it is copied from, theirs in turn after them, each once
    // (rn_ao_leaf: civ_ms_sealift_pacific; raf_victor_k2: raf_victor). Scanned once over StreamingAssets/original.)
    internal static class CopySources
    {
        private static Dictionary<string, string[]> _all;

        public static Dictionary<string, string[]> All => _all ??= Scan();

        // The copy sources of a unit name (a section or key named after it), or null.
        public static string[] Of(string name) => name != null && All.TryGetValue(name, out string[] sources) ? sources : null;

        private static Dictionary<string, string[]> Scan()
        {
            var direct = new Dictionary<string, List<string>>(FastIgnoreCase.Instance);
            foreach (string file in Directory.EnumerateFiles(GameFiles.Root, "*.ini", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
                foreach (string named in IniHandler.CopyDirectives(File.ReadLines(file)))
                {
                    string name = Path.GetFileNameWithoutExtension(file), source = Path.GetFileNameWithoutExtension(named);
                    if (string.IsNullOrEmpty(source))
                        continue;
                    if (!direct.TryGetValue(name, out var list))
                        direct[name] = list = new List<string>();
                    if (!list.Contains(source))
                        list.Add(source);
                }
            var all = new Dictionary<string, string[]>(FastIgnoreCase.Instance);
            foreach (var (name, sources) in direct)
            {
                var flat = new List<string>();
                var seen = new HashSet<string>(FastIgnoreCase.Instance) { name };
                var queue = new List<string>(sources);
                for (int i = 0; i < queue.Count; i++)
                    if (seen.Add(queue[i]))
                    {
                        flat.Add(queue[i]);
                        if (direct.TryGetValue(queue[i], out var more))
                            queue.AddRange(more);
                    }
                if (flat.Count > 0)
                    all[name] = flat.ToArray();
            }
            return all;
        }
    }

    // The game's FastIgnoreCaseStringComparer: equal but for the case of ASCII letters.
    internal sealed class FastIgnoreCase : IEqualityComparer<string>
    {
        public static readonly FastIgnoreCase Instance = new FastIgnoreCase();

        private static char Fold(char c) => (uint)(c - 'a') <= 25u ? (char)(c - 32) : c;

        public bool Equals(string x, string y)
        {
            if (ReferenceEquals(x, y))
                return true;
            if (x == null || y == null || x.Length != y.Length)
                return false;
            for (int i = 0; i < x.Length; i++)
                if (Fold(x[i]) != Fold(y[i]))
                    return false;
            return true;
        }

        public int GetHashCode(string s)
        {
            var hash = new HashCode();
            foreach (char c in s)
                hash.Add(Fold(c));
            return hash.ToHashCode();
        }
    }
}
