using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // A ship class's air wing changed by the campaign (campaign.json "airWings", 0.19.1: the Nimitz's F-14s and A-7s
    // become F/A-18s): by class, its lines as the game writes a wing, "<aircraft>": "<squadron>,<count>|...", which replace
    // the class's own (its [AirGroup] and each hull's custom one); an empty value takes that aircraft off the wing. The
    // campaign map and auto-resolve count the changed wing (Game/Units/UnitCatalog), and a played battle gives the carrier
    // that wing in full (Game/Battle/MissionWriter: CustomAirGroup in its mission section, as the game's own campaigns do).
    // 0.22 (Midway's F-14s replaced with F-4s): a key "<class> named <ship>" changes that one ship's wing (a ship
    // named in campaign.json with a name its class has no hull of, as USS Midway, a Kitty Hawk-class hull), on top of the
    // wing it would fly otherwise (Named): ShipSpec.NamedAirWingLines, by the ship's name.
    internal static class AirWings
    {
        // A key's class and ship ("usn_cv_kitty_hawk named Midway CV-41"); the ship null for a class's key.
        public static (string Unit, string Ship) KeyOf(string key)
        {
            int named = (key ?? "").IndexOf(" named ", System.StringComparison.Ordinal);
            return named < 0 ? ((key ?? "").Trim(), null) : (key.Substring(0, named).Trim(), key.Substring(named + 7).Trim());
        }

        // The named ships' wings of a class (`unitIni`), by ship name, from the campaign's changes and the class's own wings by
        // variant (as changed for the class: "" its [AirGroup]): each on top of its class's Default variant's, else [AirGroup].
        public static Dictionary<string, Dictionary<string, string>> Named(string unitIni, IReadOnlyDictionary<string, Dictionary<string, string>> wings,
                                                                           IReadOnlyDictionary<string, Dictionary<string, string>> changes)
        {
            var named = new Dictionary<string, Dictionary<string, string>>();
            Dictionary<string, string> under = wings.TryGetValue("Default", out var main) ? main : wings.TryGetValue("", out var group) ? group : new Dictionary<string, string>();
            foreach (var change in changes ?? new Dictionary<string, Dictionary<string, string>>())
                if (KeyOf(change.Key) is var (unit, ship) && ship != null && unit == unitIni)
                    named[ship] = Apply(under, change.Value ?? new Dictionary<string, string>());
            return named;
        }

        // A wing's lines with the campaign's changes made (the game reads them by key: their order doesn't matter).
        public static Dictionary<string, string> Apply(IReadOnlyDictionary<string, string> lines, IReadOnlyDictionary<string, string> changes)
        {
            var wing = new Dictionary<string, string>();
            foreach (var line in lines)
                wing[line.Key] = line.Value;
            foreach (var change in changes)
            {
                if (string.IsNullOrWhiteSpace(change.Value))
                    wing.Remove(change.Key);
                else
                    wing[change.Key] = change.Value.Trim();
            }
            return wing;
        }

        // The aircraft and how many, from a wing's lines (the count after each squadron: "Squadron6,11|Squadron9,10" is 21).
        public static List<(string Aircraft, int Count)> Counts(IReadOnlyDictionary<string, string> lines) =>
            lines.Select(l => (l.Key, Count(l.Value))).Where(x => x.Item2 > 0).ToList();

        public static int Count(string line)
        {
            int count = 0;
            foreach (string part in (line ?? "").Split('|'))
            {
                string[] fields = part.Split(',');
                if (fields.Length > 1 && int.TryParse(fields[1].Trim(), out int n))
                    count += n;
            }
            return count;
        }

        // (0.22: lost aircraft on carriers persist) A wing's lines with only `aboard` of each aircraft (by type; a type
        // not listed keeps its line): each line's squadrons in order, kept while there are aircraft for them, the last one cut
        // short; a type with none left loses its line (the game's flight deck then has none of it).
        public static Dictionary<string, string> Reduce(IReadOnlyDictionary<string, string> lines, IReadOnlyDictionary<string, int> aboard)
        {
            var wing = new Dictionary<string, string>();
            foreach (var line in lines)
            {
                if (!aboard.TryGetValue(line.Key, out int left))
                {
                    wing[line.Key] = line.Value;
                    continue;
                }
                var kept = new List<string>();
                foreach (string part in (line.Value ?? "").Split('|'))
                {
                    string[] fields = part.Split(',');
                    if (left <= 0 || fields.Length < 2 || !int.TryParse(fields[1].Trim(), out int n) || n <= 0)
                        continue;
                    fields[1] = Math.Min(n, left).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    left -= Math.Min(n, left);
                    kept.Add(string.Join(",", fields));
                }
                if (kept.Count > 0)
                    wing[line.Key] = string.Join("|", kept);
            }
            return wing;
        }

        // (0.25, Battle AI overhaul, package I: carrier wings get their nation's crew skill too,
        // based on the carrier skill) A line with `skill` as each squadron's crew: "Squadron1,12|Squadron9,12" -> "Squadron1,12,Seasoned|
        // Squadron9,12,Seasoned" (FlightDeck.LoadAirgroupFromIni: a part split at its commas, its third read by ParseAirgroupCrewSkill,
        // Green when missing or not a CrewSkill name); a skill already there replaced; a part without a count, or an empty line, as it is.
        public static string WithCrew(string line, string skill)
        {
            if (string.IsNullOrWhiteSpace(line) || string.IsNullOrEmpty(skill))
                return line;
            return string.Join("|", line.Split('|').Select(part =>
            {
                string[] fields = part.Split(',');
                return fields.Length < 2 ? part : string.Join(",", fields.Take(2).Concat(new[] { skill }));
            }));
        }

        // A line as the game reads it: squadrons, each "<name>,<count>[,<crew skill>]", the count above 0.
        public static bool Valid(string line) =>
            string.IsNullOrWhiteSpace(line)
            || line.Split('|').All(part => part.Split(',') is string[] f && f.Length >= 2 && f[0].Trim().Length > 0 && int.TryParse(f[1].Trim(), out int n) && n > 0);
    }
}
