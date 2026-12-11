using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// ((Campaign editor 1.1, P0, the guard harness) IntelRecordTests' pattern made one helper, for any text table that moves out of the code (and for
// the golden records, GoldenDefinitionTests and GoldenRunTests): a named record, its lines added by key ("<key>: <text>"), compared with
// fixtures/<name>.txt. RECORD_<NAME>=1 (the name upper-cased, '-', '/' and '.' as '_': "intel-texts" is RECORD_INTEL_TEXTS) writes the file again,
// only ever before a change that is meant. The file is the lines joined by "\n" with a last "\n"; read back, a "\r\n" counts as "\n" (git may
// check it out with either), so a record is compared byte for byte but for the line ends.)
internal sealed class TextRecord
{
    public readonly string Name;
    private readonly string _recordVariable;
    private readonly List<string> _lines = new List<string>();

    public TextRecord(string name, string recordVariable = null)
    {
        Name = name;
        _recordVariable = recordVariable ?? "RECORD_" + new string(name.ToUpperInvariant().Select(c => c == '-' || c == '/' || c == '.' ? '_' : c).ToArray());
    }

    public static string Folder => Path.GetDirectoryName(TestPaths.Fixture);

    public string RecordFile => Path.Combine(Folder, Name.Replace('/', Path.DirectorySeparatorChar) + ".txt");

    public string RecordVariable => _recordVariable;

    public int Count => _lines.Count;

    public IReadOnlyList<string> Lines => _lines;

    // The text written and compared: every line, then a last line end.
    public string Text => string.Join("\n", _lines) + "\n";

    public bool Recording => Environment.GetEnvironmentVariable(_recordVariable) == "1";

    public void Add(string key, string text) => _lines.Add($"{key}: {text}");

    // Written again when asked (RECORD_<NAME>=1); then there must be a record.
    private string[] Recorded()
    {
        if (Recording)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecordFile));
            File.WriteAllText(RecordFile, Text);
        }
        Assert.True(File.Exists(RecordFile), $"no record at {RecordFile} ({_recordVariable}=1 writes it)");
        return File.ReadAllText(RecordFile).Replace("\r\n", "\n").Split('\n');
    }

    // Line by line, the first line that differs named (keys may repeat: the intelligence record's do).
    public void Check()
    {
        string[] want = Recorded();
        string[] got = Text.Split('\n');
        for (int i = 0; i < Math.Max(want.Length, got.Length); i++)
        {
            string a = i < want.Length ? want[i] : "(nothing)", b = i < got.Length ? got[i] : "(nothing)";
            Assert.True(a == b, $"line {i + 1} of {want.Length}: was \"{a}\", now \"{b}\"");
        }
    }

    // By key, for a record whose keys are unique (the golden records' sections): every key whose text changed, came or went, in the record's
    // order; empty when the record holds. A line with no ": " is its own key.
    public List<string> Differences()
    {
        string[] want = Recorded().Where(l => l.Length > 0).ToArray();
        static (string Key, string Text) Split(string line)
        {
            int at = line.IndexOf(": ", StringComparison.Ordinal);
            return at < 0 ? (line, "") : (line.Substring(0, at), line.Substring(at + 2));
        }
        var was = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, text) in want.Select(Split))
            was[key] = text;
        var now = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, text) in _lines.Select(Split))
            now[key] = text;
        var differences = new List<string>();
        foreach (var (key, text) in want.Select(Split))
            if (!now.TryGetValue(key, out string n))
                differences.Add($"{key} is gone (was {text})");
            else if (n != text)
                differences.Add($"{key} changed (was {text}, now {n})");
        foreach (var (key, text) in _lines.Select(Split))
            if (!was.ContainsKey(key))
                differences.Add($"{key} is new ({text})");
        return differences;
    }
}
