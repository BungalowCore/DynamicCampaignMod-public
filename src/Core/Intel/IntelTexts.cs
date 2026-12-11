using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Intel
{
    // (Campaign editor, the Texts window) Every sentence a player is told as an
    // intelligence report, by key, with the names in braces the game fills in: the graded reports' sentences (IntelReports and its parts: at
    // sea, ports and airfields, intentions, landings, commanders, offensives ashore, peaks), the carrier's sailing, the Career's "outside your
    // command" line and the Admiralty's own reports (Sim/AdmiraltyIntel). So that a person can reword one, a sentence is one plain line: plural
    // endings, optional parts and lists are worked out in the code and passed in as names ("ships" is "ship" or "ships", "heading" is ", heading
    // SW" or nothing). A graded report's source words ("Signals intercept: ") stay outside its sentence: the Intelligence line, the alert line,
    // the FLASH line, the away report and the naval message all cut its text at that colon.
    // Three layers, the first that has a key giving it: the campaign's own (campaign.json "texts", "intel.<name>"), the mod's (mod/texts/
    // intel.json, so the mod's wording can be tuned without code), and the same sentences compiled in here (the file missing, or a key absent).
    // A sentence that drops or invents a name in braces is refused by the editor's check; in the game it falls back to the mod's with one line in
    // the campaign's load notes (CampaignDefinition.LoadNotes, which the game logs). Nothing here decides what is reported, nor when.
    public static class IntelTexts
    {
        public const string Folder = "texts", File = "intel.json", Prefix = "intel.";
        public const string AtSea = "At sea", Ports = "Ports and airfields", Intentions = "Intentions", Landings = "Landings", Commanders = "Commanders",
            Ashore = "Offensives ashore", Warnings = "Warnings", Admiralty = "Admiralty's reports";

        public sealed class Entry
        {
            public string Key, Group, Name, Text;
            // The names in braces the game fills in, and a value of each for the sample (same order).
            public string[] Names = new string[0], Values = new string[0];
            // A graded report's sentence: told after its grade and source ("Intelligence report B2 (signals intercept): ...").
            public bool Graded;
            // ((The Texts window) The code's own words told before the sentence, as the source words are: a landing
            // report's stage ("landing warning. "), which the alert line and the FLASH line find and cut, so a campaign can't reword it away.)
            public string Lead = "";

            // The sentence as a player would read it, filled in with the sample values.
            public string Sample => (Graded ? "Intelligence report B2 (signals intercept): " : "") + Lead + Fill(Text, Names.Zip(Values, (n, v) => (n, v)).ToArray());
        }

        // (Before Builtin: static fields are made in their order, and E reads it.)
        private static readonly Regex Braced = new Regex(@"\{([A-Za-z][A-Za-z0-9]*)\}", RegexOptions.CultureInvariant);

        private static Entry E(string key, string group, string name, string text, params string[] values)
        {
            string[] names = NamesIn(text).ToArray();
            if (names.Length != values.Length)
                throw new InvalidOperationException($"{key}: {names.Length} names, {values.Length} sample values.");
            return new Entry { Key = Prefix + key, Group = group, Name = name, Text = text, Names = names, Values = values, Graded = true };
        }

        private static Entry Told(Entry e)
        {
            e.Graded = false;
            return e;
        }

        // The landing stages' words, told before their sentences (Entry.Lead) and cut from the alert line (Intel/IntelWarnings.Body).
        public const string WatchWords = "landing watch. ", ReadyWords = "landing warning. ", ImminentWords = "landing imminent. ";

        private static Entry Led(string lead, Entry e)
        {
            e.Lead = lead;
            return e;
        }

        // The compiled-in sentences, in the order the Texts window lists them: today's wording, word for word (IntelRecordTests).
        public static readonly IReadOnlyList<Entry> Builtin = new List<Entry>
        {
            E("seaSurface", AtSea, "Surface group at sea", "a surface group of {count} {ships} {place}{heading}.", "about 4", "ships", "120 nm SE of Vladivostok", ", heading SW"),
            E("seaSurfaceSailed", AtSea, "Surface group that sailed lately", "a surface group of {count} {ships} sailed from {port}{heading}.", "about 4", "ships", "Vladivostok", ", heading SW"),
            E("seaVague", AtSea, "Naval force, vague", "an enemy naval force {place}.", "off Sasebo"),
            E("seaSubmarine", AtSea, "Submarine activity", "submarine activity in the area of {place}.", "Petropavlovsk"),
            E("seaNamed", AtSea, "A known commander named", "{report}, believed to be under {commander}.", "a surface group of 4 ships sailed from Vladivostok, heading SW", "R-Adm. Sokolov"),
            Told(E("seaCarrierSailed", AtSea, "A carrier group sailed for Europe", "An American carrier group has sailed from {port} for European waters.", "Norfolk")),
            E("portUnusual", Ports, "Unusual activity, vague", "unusual activity reported at {base}.", "Vladivostok"),
            E("portSailed", Ports, "Ships sailed from a port", "about {ships} sailed from {base} in the last day.", "5 ships", "Vladivostok"),
            E("portGathering", Ports, "Ships gathering in a port", "ships gathering at {base}, about {count} in port.", "Vladivostok", "8"),
            E("portInPort", Ports, "Warships in port", "about {warships} in port at {base}.", "6 warships", "Vladivostok"),
            E("fieldAircraft", Ports, "Aircraft on a field", "about {count} aircraft on the field at {base}.", "20", "Khabarovsk"),
            E("noSigns", Intentions, "No signs of an offensive", "no signs of an enemy offensive within the coming days."),
            E("noSignsVague", Intentions, "No signs of an offensive, vague", "no offensive is believed to be imminent within the coming days."),
            E("intentGathering", Intentions, "A landing force gathering", "a landing force is gathering at {place}, expected to sail {when}.", "Vladivostok", "within 2 days"),
            E("intentGatheringVague", Intentions, "A landing force gathering, vague", "a landing force is believed to be gathering in the area of {place}.", "Vladivostok"),
            E("intentLanding", Intentions, "A landing planned", "the enemy is preparing a landing against {place}, expected {when}.", "Sasebo", "within about 20 hours"),
            E("intentLandingVague", Intentions, "A landing planned, vague", "the enemy is believed to be planning a landing in the area of {place}, in the coming days.", "Sasebo"),
            E("intentAssault", Intentions, "An assault planned", "the enemy is preparing an assault against {place}, expected {when}.", "Vladivostok", "within 2 days"),
            E("intentAssaultVague", Intentions, "An assault planned, vague", "the enemy is believed to be planning an assault in the area of {place}, in the coming days.", "Vladivostok"),
            E("tapSentAfter", Intentions, "Cable tap: a group sent after ours", "an enemy group has been sent after {group}.", "DESRON 15"),
            Led(WatchWords, E("landingWatch", Landings, "Landing watch", "A landing force is gathering at {place}, expected to sail {when}.", "Vladivostok", "within 2 days")),
            Led(WatchWords, E("landingWatchVague", Landings, "Landing watch, vague", "A landing force is believed to be gathering in the area of {place}.", "Vladivostok")),
            Led(ReadyWords, E("landingWarningPort", Landings, "Landing warning, a port", "The enemy is preparing a landing against {place}, expected {when}.", "Sasebo", "within about 20 hours")),
            Led(ReadyWords, E("landingWarningBeach", Landings, "Landing warning, a beach", "The enemy is preparing a landing on {place}, expected {when}.", "the coast south of Den Helder", "within about 20 hours")),
            Led(ReadyWords, E("landingWarningVague", Landings, "Landing warning, vague", "The enemy is believed to be planning a landing in the area of {place}, in the coming days.", "Sasebo")),
            Led(ImminentWords, E("landingImminent", Landings, "Landing imminent", "A landing at {place} is expected {when}.", "Sasebo", "within about 6 hours")),
            Led(ImminentWords, E("landingImminentVague", Landings, "Landing imminent, vague", "A landing is believed to be imminent in the area of {place}.", "Sasebo")),
            E("commanderPosted", Commanders, "A commander posted", "{commander} has taken command of {post}.", "Vitse-adm. Arkady Shestakov", "the Pacific Fleet"),
            E("commanderTrait", Commanders, "A commander's trait", "{commander} ({post}) is said to be {trait}.", "Vitse-adm. Arkady Shestakov", "Central Pacific sector", "aggressive"),
            E("ashorePincer", Ashore, "A pincer attack ashore", "offensive warning. The enemy is preparing a pincer attack to cut off our line at {place}, expected {when}.", "Hamburg", "within 3 days"),
            E("ashorePincerVague", Ashore, "A pincer attack ashore, vague", "offensive warning. The enemy is believed to be planning a pincer attack in the area of {place}, in the coming days.", "Hamburg"),
            E("ashoreOffensive", Ashore, "An offensive ashore", "offensive warning. The enemy is preparing an offensive toward {place}, expected {when}.", "Hamburg", "within 3 days"),
            E("ashoreOffensiveVague", Ashore, "An offensive ashore, vague", "offensive warning. The enemy is believed to be planning an offensive in the area of {place}, in the coming days.", "Hamburg"),
            E("peak", Warnings, "Enemy forces massing at sea", "enemy forces are massing against our ships in {sea}, expected within about {hours} hours.", "the Norwegian Sea", "12"),
            E("peakVague", Warnings, "Enemy forces massing at sea, vague", "enemy forces are believed to be massing in {sea}.", "the Norwegian Sea"),
            Told(E("outsideMassing", Warnings, "Outside your command: forces massing", "Outside your command: intelligence warns of enemy forces massing in {sea} ({grade}).", "the Norwegian Sea", "C3")),
            Told(E("outsideImminent", Warnings, "Outside your command: a landing imminent", "Outside your command: intelligence warns of an enemy landing imminent at {place} ({grade}).", "Lerwick", "C3")),
            Told(E("outsideLandingPort", Warnings, "Outside your command: a landing on a port", "Outside your command: intelligence warns of an enemy landing against {place} ({grade}).", "Lerwick", "C3")),
            Told(E("outsideLandingBeach", Warnings, "Outside your command: a landing on a beach", "Outside your command: intelligence warns of an enemy landing on {place} ({grade}).", "the coast south of Den Helder", "C3")),
            Told(E("admiraltySensorsSubmarine", Admiralty, "Our sensors: a submarine", "Our sensors hold a submarine contact {where}.", "120 nm SE of Vladivostok")),
            Told(E("admiraltySensorsSurface", Admiralty, "Our sensors: a surface group", "Our sensors hold an enemy surface group of {ships} {where}.", "4 ships", "120 nm SE of Vladivostok")),
            Told(E("admiraltyAgent", Admiralty, "An agent's report", "An agent reports {ships}{among}, sailed within the last {hours} hours; believed now {where}.", "4 warships", ", among them a Kirov", "24", "120 nm SE of Vladivostok")),
            Told(E("admiraltySatellite", Admiralty, "A satellite pass", "A satellite pass at {time}Z shows about {ships} {where}.", "0456", "4 surface ships", "120 nm SE of Vladivostok")),
            Told(E("admiraltySosusSubmarine", Admiralty, "SOSUS: a submarine", "SOSUS reports a submarine {where}, position approximate.", "120 nm SE of Vladivostok")),
            Told(E("admiraltySosusSurface", Admiralty, "SOSUS: surface ships", "SOSUS reports surface ships {where}, position approximate.", "120 nm SE of Vladivostok")),
            Told(E("admiraltySignals", Admiralty, "Signals intelligence", "Signals intelligence reports a naval force of unknown size {where}.", "120 nm SE of Vladivostok")),
        };

        private static readonly Dictionary<string, Entry> ByKey = Builtin.ToDictionary(e => e.Key, StringComparer.Ordinal);

        public static Entry Of(string key) => key != null && ByKey.TryGetValue(key, out Entry e) ? e : null;

        public static bool IsKey(string key) => Of(key) != null;

        // ---- Names in braces ----

        // The names in braces of a sentence, each once, in their order.
        public static List<string> NamesIn(string text)
        {
            var names = new List<string>();
            foreach (Match m in Braced.Matches(text ?? ""))
                if (!names.Contains(m.Groups[1].Value))
                    names.Add(m.Groups[1].Value);
            return names;
        }

        // Why a sentence can't stand for the key's (it drops or invents a name in braces, or is empty), or null when it can.
        public static string Refusal(string key, string text)
        {
            Entry e = Of(key);
            if (e == null)
                return null;
            if (string.IsNullOrWhiteSpace(text))
                return $"\"{key}\" is empty.";
            List<string> names = NamesIn(text);
            List<string> dropped = e.Names.Where(n => !names.Contains(n)).ToList(), invented = names.Where(n => !e.Names.Contains(n)).ToList();
            if (dropped.Count == 0 && invented.Count == 0)
                return null;
            string Braces(IEnumerable<string> list) => string.Join(", ", list.Select(n => "{" + n + "}"));
            var parts = new List<string>();
            if (dropped.Count > 0)
                parts.Add($"drops {Braces(dropped)}");
            if (invented.Count > 0)
                parts.Add($"has {Braces(invented)}, which the game doesn't fill in");
            return $"\"{key}\" {string.Join(" and ", parts)} (its names: {(e.Names.Length == 0 ? "none" : Braces(e.Names))}).";
        }

        // "{name}" replaced by its value in one pass (a value with braces of its own is never filled in again).
        public static string Fill(string text, params (string Name, string Value)[] values)
        {
            if (string.IsNullOrEmpty(text) || values == null || values.Length == 0)
                return text ?? "";
            return Braced.Replace(text, m =>
            {
                foreach (var (name, value) in values)
                    if (name == m.Groups[1].Value)
                        return value ?? "";
                return m.Value;
            });
        }

        // ---- The mod's file ----

        private sealed class FileEntry
        {
            public string key, text;
        }

        private sealed class FileData
        {
            public List<FileEntry> sentences = new List<FileEntry>();
        }

        private static readonly Dictionary<string, Dictionary<string, string>> Loaded = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        // The mod's sentences by key: its texts/intel.json laid over the compiled-in ones, read once a folder. A key the file lacks, or whose
        // sentence drops or invents a name, is the compiled-in one; a file that doesn't read is ignored whole (the game's wording stays).
        public static Dictionary<string, string> ModSentences(string modFolder)
        {
            string file = string.IsNullOrEmpty(modFolder) ? null : Path.Combine(Path.GetFullPath(modFolder), Folder, File);
            lock (Loaded)
            {
                if (file != null && Loaded.TryGetValue(file, out Dictionary<string, string> cached))
                    return cached;
                var sentences = Builtin.ToDictionary(e => e.Key, e => e.Text, StringComparer.Ordinal);
                if (file != null && System.IO.File.Exists(file))
                {
                    try
                    {
                        foreach (FileEntry entry in JsonConvert.DeserializeObject<FileData>(System.IO.File.ReadAllText(file))?.sentences ?? new List<FileEntry>())
                            if (entry?.key != null && sentences.ContainsKey(entry.key) && Refusal(entry.key, entry.text) == null)
                                sentences[entry.key] = entry.text;
                    }
                    catch (JsonException)
                    {
                    }
                }
                if (file != null)
                    Loaded[file] = sentences;
                return sentences;
            }
        }

        // The mod's folder for a campaign file (as CommanderBook.ForCampaign: two up, else CommanderBook.Fallback), the one with texts/intel.json.
        public static string ModFolderOf(string campaignFile)
        {
            string folder = null;
            if (!string.IsNullOrWhiteSpace(campaignFile))
                folder = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(campaignFile)) ?? "") ?? "");
            foreach (string mod in new[] { folder, CommanderBook.Fallback })
                if (!string.IsNullOrEmpty(mod) && System.IO.File.Exists(Path.Combine(mod, Folder, File)))
                    return mod;
            return null;
        }

        // The catalogue the editor shows (GET /api/wording): every sentence with the mod's wording.
        public static IReadOnlyList<Entry> Catalogue(string modFolder)
        {
            Dictionary<string, string> mod = ModSentences(modFolder);
            return Builtin.Select(e => new Entry { Key = e.Key, Group = e.Group, Name = e.Name, Text = mod[e.Key], Names = e.Names, Values = e.Values, Graded = e.Graded, Lead = e.Lead }).ToList();
        }

        // ---- A campaign's ----

        // The sentences a campaign's players read, worked out once as it loads: the mod's, with the campaign's own "texts" of these keys laid
        // over; one that drops or invents a name is left out, its refusal returned (a load note in the game, an error in the editor's check).
        public static Dictionary<string, string> ForCampaign(string campaignFile, Dictionary<string, string> texts, List<string> refusals)
        {
            var sentences = new Dictionary<string, string>(ModSentences(ModFolderOf(campaignFile)), StringComparer.Ordinal);
            foreach (var pair in texts ?? new Dictionary<string, string>())
            {
                if (!IsKey(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                    continue;
                if (Refusal(pair.Key, pair.Value) is string refused)
                    refusals?.Add($"\"texts\" {refused} The mod's sentence is used.");
                else
                    sentences[pair.Key] = pair.Value;
            }
            return sentences;
        }

        // The sentence of `key` for a campaign (its own, else the mod's, else the compiled-in one), filled in.
        public static string Say(CampaignDefinition definition, string key, params (string Name, string Value)[] values)
        {
            string text = definition?.IntelSentences != null && definition.IntelSentences.TryGetValue(key, out string own) ? own : ModSentences(null)[key];
            return Fill(text, values);
        }
    }
}
