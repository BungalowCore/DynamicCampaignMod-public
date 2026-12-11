using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

// ((Campaign editor 1.1, P0, the guard harness) The golden records' writer (GoldenDefinitionTests, GoldenRunTests): any object written out as
// "path = value" lines, every public field and readable property (derived values too), nested objects and lists, so that a later package that
// moves data, texts or rule numbers out of the code into JSON is proved to change nothing. Why each choice is made:
// - Members in name order (ordinal), not declaration order: moving a field in the source is no change of the game.
// - Dictionaries in the order of their keys as written (ordinal), sets in the order of their items as written: the order a hash set gives may
//   differ from one run to the next (string hashes are random per process), and no rule of the game reads it.
// - Numbers culture-invariant, doubles round-trip ("R"), dates ISO ("o"): the same number always reads the same.
// - The repository's and the game's folders written as <repo> and <game>, with '/': the record is the same on any machine.
// - An object met again inside itself is named by where it was first written, not written again; a chain deeper than MaxDepth stops there
//   (a value type whose property returns another of its kind would never end).
// - A property that throws is written as throwing (its exception's type): a definition loaded the same way throws the same way.
internal static class GoldenDump
{
    public const int MaxDepth = 24;
    // Lists and dictionaries longer than this are recorded a block of this many entries at a time (each block's own hash): a failure names
    // the block that changed, and the record stays small.
    public const int BlockSize = 25;

    // (The folders as the csproj bakes them, "...\tests\Core.Tests\..\.." for the repository, and the same made full; longest first, as the
    // raw repository path holds the full one's start.)
    private static readonly (string Folder, string Token)[] Folders = MakeFolders();

    private static (string, string)[] MakeFolders()
    {
        string repo = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("x")))));
        string game = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Units)));
        return new[] { (repo, "<repo>"), (Path.GetFullPath(repo), "<repo>"), (game, "<game>"), (Path.GetFullPath(game), "<game>") }
            .SelectMany(p => new[] { (p.Item1.TrimEnd('\\', '/'), p.Item2), (p.Item1.TrimEnd('\\', '/').Replace('\\', '/'), p.Item2) })
            .Where(p => p.Item1.Length > 3)
            .OrderByDescending(p => p.Item1.Length)
            .ToArray();
    }

    // A string with the machine's folders taken out.
    public static string Portable(string text)
    {
        if (text == null)
            return null;
        bool replaced = false;
        foreach (var (folder, token) in Folders)
            if (text.IndexOf(folder, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var sb = new StringBuilder();
                int at = 0;
                for (int i; (i = text.IndexOf(folder, at, StringComparison.OrdinalIgnoreCase)) >= 0; at = i + folder.Length)
                    sb.Append(text, at, i - at).Append(token);
                text = sb.Append(text, at, text.Length - at).ToString();
                replaced = true;
            }
        return replaced ? text.Replace('\\', '/') : text;
    }

    // A value written on one line, or null when it is not a scalar.
    public static string Scalar(object value)
    {
        switch (value)
        {
            case null: return "null";
            case string s: return Newtonsoft.Json.JsonConvert.ToString(Portable(s));
            case char c: return Newtonsoft.Json.JsonConvert.ToString(c.ToString());
            case bool b: return b ? "true" : "false";
            case Enum e: return e.ToString();
            case double d: return d.ToString("R", CultureInfo.InvariantCulture);
            case float f: return f.ToString("R", CultureInfo.InvariantCulture);
            case DateTime t: return t.ToString("o", CultureInfo.InvariantCulture);
            case DateTimeOffset o: return o.ToString("o", CultureInfo.InvariantCulture);
            case TimeSpan span: return span.ToString("c", CultureInfo.InvariantCulture);
            case Guid g: return g.ToString();
            case Type type: return type.FullName;
            case IFormattable n when value.GetType().IsPrimitive || value is decimal: return n.ToString(null, CultureInfo.InvariantCulture);
            default: return null;
        }
    }

    // Every line of `value`, its paths starting with `path`.
    // (`owner`: the object `value` is a member of, named "(the record's owner)" where it is met again inside it.)
    public static List<string> Lines(object value, string path, object owner = null)
    {
        var lines = new List<string>();
        var above = new Dictionary<object, string>(ReferenceEqualityComparer.Instance);
        if (owner != null)
            above[owner] = "(the record's owner)";
        Write(value, path, lines, above, 0);
        return lines;
    }

    private static bool IsSet(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(ISet<>) || i.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)));

    // A dictionary's entries by key, a list's by index, each with its path; null for anything else (a set too: its items have no place).
    private static List<(string Path, object Item)> Entries(object value, string path)
    {
        if (value is IDictionary dictionary)
        {
            var entries = new List<(string, object)>();
            foreach (DictionaryEntry entry in dictionary)
                entries.Add(($"{path}[{Scalar(entry.Key) ?? entry.Key.ToString()}]", entry.Value));
            return entries.OrderBy(e => e.Item1, StringComparer.Ordinal).ToList();
        }
        if (value is IEnumerable sequence && !(value is string) && !IsSet(value.GetType()))
            return sequence.Cast<object>().Select((item, i) => ($"{path}[{i}]", item)).ToList();
        return null;
    }

    private static void Write(object value, string path, List<string> into, Dictionary<object, string> above, int depth)
    {
        if (Scalar(value) is string scalar)
        {
            into.Add($"{path} = {scalar}");
            return;
        }
        Type type = value.GetType();
        if (value is Delegate || value is MemberInfo || value is Assembly || value is Stream)
        {
            into.Add($"{path} = ({type.Name})");
            return;
        }
        if (depth > MaxDepth)
        {
            into.Add($"{path} = (deeper than {MaxDepth})");
            return;
        }
        bool reference = !type.IsValueType;
        if (reference && above.TryGetValue(value, out string first))
        {
            into.Add($"{path} = (the object at {first})");
            return;
        }
        if (reference)
            above[value] = path;
        try
        {
            if (Entries(value, path) is List<(string Path, object Item)> entries)
            {
                into.Add($"{path}.count = {entries.Count}");
                foreach (var (at, item) in entries)
                    Write(item, at, into, above, depth + 1);
            }
            else if (value is IEnumerable set)
            {
                var items = set.Cast<object>().Select(item =>
                {
                    var lines = new List<string>();
                    Write(item, $"{path}{{}}", lines, above, depth + 1);
                    return lines;
                }).OrderBy(lines => string.Join("\n", lines), StringComparer.Ordinal).ToList();
                into.Add($"{path}.count = {items.Count}");
                foreach (List<string> lines in items)
                    into.AddRange(lines);
            }
            else
                foreach (var (name, read) in Members(type))
                {
                    object member;
                    try
                    {
                        member = read(value);
                    }
                    catch (TargetInvocationException e)
                    {
                        into.Add($"{path}.{name} = (throws {e.InnerException?.GetType().Name})");
                        continue;
                    }
                    Write(member, $"{path}.{name}", into, above, depth + 1);
                }
        }
        finally
        {
            if (reference)
                above.Remove(value);
        }
    }

    private static readonly Dictionary<Type, List<(string, Func<object, object>)>> MembersOf = new Dictionary<Type, List<(string, Func<object, object>)>>();

    // A type's public instance fields and readable properties (no indexers), by name.
    public static List<(string Name, Func<object, object> Read)> Members(Type type)
    {
        lock (MembersOf)
        {
            if (MembersOf.TryGetValue(type, out var known))
                return known;
            var members = new List<(string, Func<object, object>)>();
            foreach (FieldInfo f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                members.Add((f.Name, o => f.GetValue(o)));
            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.CanRead && p.GetGetMethod() != null && p.GetIndexParameters().Length == 0)
                    members.Add((p.Name, o => p.GetValue(o)));
            known = members.GroupBy(m => m.Item1).Select(g => g.First()).OrderBy(m => m.Item1, StringComparer.Ordinal).ToList();
            MembersOf[type] = known;
            return known;
        }
    }

    // The first 16 hex digits of the SHA-256 of the lines joined by "\n".
    public static string Hash(IEnumerable<string> lines) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines))), 0, 8).ToLowerInvariant();

    // One top-level member recorded: a list or dictionary longer than BlockSize as its count and a hash a block of BlockSize entries, anything
    // else as one hash. The record gets "<name>: <hash>", or "<name>.count: n" and "<name>[a..b]: <hash>"; `full` gets every line, under a
    // "## <name>" heading (DUMP_GOLDEN's readable dump).
    public static void Record(string name, object value, TextRecord record, List<string> full, object owner = null)
    {
        full.Add($"## {name}");
        List<(string Path, object Item)> entries = value == null || Scalar(value) != null ? null : Entries(value, name);
        if (entries == null || entries.Count <= BlockSize)
        {
            List<string> lines = Lines(value, name, owner);
            full.AddRange(lines);
            record.Add(name, Hash(lines));
            return;
        }
        record.Add($"{name}.count", entries.Count.ToString(CultureInfo.InvariantCulture));
        full.Add($"{name}.count = {entries.Count}");
        for (int i = 0; i < entries.Count; i += BlockSize)
        {
            int last = Math.Min(entries.Count, i + BlockSize) - 1;
            var block = new List<string>();
            for (int j = i; j <= last; j++)
                block.AddRange(Lines(entries[j].Item, entries[j].Path, owner));
            full.AddRange(block);
            record.Add($"{name}[{i}..{last}]", Hash(block));
        }
    }

    public static void WriteDump(string folder, string file, List<string> full)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, file), string.Join("\n", full) + "\n");
    }
}
