using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // ((Campaign editor 1.1) A new campaign's "Tables from": the rows of one of the mod's own
    // campaigns that are its nations', copied into it as written (real values, the shipped file left as it is), so that a new campaign has a
    // shop, ranks and prices before anything else is done. Each table is read as CampaignDefinition loads it:
    // - keyed by nation (copied for the new campaign's nations): "convoys" merchants, escorts and airlifts; "ground" garrisons, airDefence,
    //   troops and defences; "divisionTemplates" (a starter of the same nation and type replaced by the campaign's own);
    // - keyed by side and nation ("catalogue", "ground" "units"): a row of a nation goes to each new side that has the nation, as that side's;
    //   a landing force's catalogue row only with its "ground" unit;
    // - keyed by side alone ("ranks"): each new side takes the ranks of the source side that shares the most nations with it (none shared: none);
    // - keyed by unit ("values", "airWings" by class, "loadouts", "loadoutDates", "replenishment", "tankers", "ground" "lift"): a unit of one of
    //   the new campaign's nations, by the host's unit list (the game's own nations of it) or the source's catalogue.
    // Not copied, each for the loader's reason: "yards", "aircraftYards" and "yardChoices" name the
    // source's bases, which a new campaign doesn't have (CampaignDefinition.Validate refuses a yard that is no base, an aircraft yard that is no
    // depot of the side); "startingWingStrength" and "standIns" name ships of the source's forces; "hull_names.json" is the source's year's
    // (ValidateHullNames); "groupTemplates" fill their slots from the side's catalogue and forces as a whole; "spyShips" sail the source's
    // shipping lanes; "garrisonSize" is by base kind (and "Depot:<side>"), the campaign's own; "careerStarts" stand at the source's bases.
    internal sealed partial class EditorApi
    {
        // The mod's campaign a new one takes its tables from, read as written: null "none"; or why it can't be (`refused`).
        private JObject TablesSource(string folder, out string refused)
        {
            refused = null;
            if (string.IsNullOrEmpty(folder))
                return null;
            string file = ValidFolderName(folder) && !string.IsNullOrEmpty(Options.ShippedRoot)
                ? Path.Combine(Path.GetFullPath(Options.ShippedRoot), folder, CampaignFile) : null;
            if (file == null || !File.Exists(file))
            {
                refused = $"\"{folder}\" is none of the mod's own campaigns: the tables can't be taken from it.";
                return null;
            }
            try
            {
                if (EditorJson.Parse(File.ReadAllText(file)) is JObject source)
                    return source;
                refused = $"the tables of \"{folder}\" can't be read: its {CampaignFile} is not one object.";
            }
            catch (Exception e) when (e is JsonException || e is IOException || e is UnauthorizedAccessException)
            {
                refused = $"the tables of \"{folder}\" can't be read: {e.Message}";
            }
            return null;
        }

        // The source's rows for the new campaign's nations put into it (each key added where the campaign lacks it, "divisionTemplates" merged);
        // what was copied, by key and rows, for the answer.
        private JObject CopyTables(JObject campaign, JObject source)
        {
            var copied = new JObject();
            var sides = Sides(campaign);
            var from = Sides(source);
            var nations = new HashSet<string>(sides.SelectMany(s => s.Nations), StringComparer.Ordinal);
            List<string> SidesOf(string nation) => sides.Where(s => nation != null && s.Nations.Contains(nation)).Select(s => s.Id).ToList();

            // (A unit's nations: the host's unit list (the game's files), and the source's catalogue rows for it.)
            var unitNations = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            void Know(string unit, string nation)
            {
                if (string.IsNullOrEmpty(unit) || string.IsNullOrEmpty(nation))
                    return;
                if (!unitNations.TryGetValue(unit, out HashSet<string> set))
                    unitNations[unit] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(nation);
            }
            foreach (EditorUnit u in Options.Units?.Invoke() ?? Array.Empty<EditorUnit>())
                foreach (string n in u.nations ?? new List<string>())
                    Know(u.id, n);
            foreach (JObject entry in (source["catalogue"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                Know((string)entry["unit"], (string)entry["nation"]);
            bool Ours(string unit) => unit != null && unitNations.TryGetValue(unit, out HashSet<string> set) && set.Overlaps(nations);

            void Put(string key, JToken value, int rows)
            {
                if (rows <= 0)
                    return;
                campaign[key] = value;
                copied[key] = rows;
            }

            // ---- ranks: by side ----
            if (source["ranks"] is JObject ranks)
            {
                var mine = new JObject();
                foreach (var side in sides)
                {
                    var best = from.Select(s => (s.Id, Shared: s.Nations.Count(side.Nations.Contains))).Where(s => s.Shared > 0)
                        .OrderByDescending(s => s.Shared).Select(s => s.Id).FirstOrDefault();
                    if (best != null && ranks[best] is JArray list && list.Count > 0)
                        mine[side.Id] = list.DeepClone();
                }
                Put("ranks", mine, mine.Count);
            }

            // ---- ground units (landing forces): by side and nation, each once ----
            var groundUnits = new JArray();
            var groundSide = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JObject unit in (source["ground"]?["units"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                string id = (string)unit["id"], side = SidesOf((string)unit["nation"]).FirstOrDefault();
                if (id == null || side == null || groundSide.ContainsKey(id))
                    continue;
                var copy = (JObject)unit.DeepClone();
                copy["side"] = side;
                groundUnits.Add(copy);
                groundSide[id] = side;
            }

            // ---- catalogue: by side and nation ----
            if (source["catalogue"] is JArray catalogue)
            {
                var mine = new JArray();
                foreach (JObject entry in catalogue.OfType<JObject>())
                {
                    bool ground = entry["ground"]?.Type == JTokenType.Boolean && (bool)entry["ground"];
                    foreach (string side in SidesOf((string)entry["nation"]))
                    {
                        if (ground && !(groundSide.TryGetValue((string)entry["unit"] ?? "", out string held) && held == side))
                            continue;
                        var copy = (JObject)entry.DeepClone();
                        copy["side"] = side;
                        mine.Add(copy);
                    }
                }
                Put("catalogue", mine, mine.Count);
            }

            // ---- keyed by unit ----
            foreach (string key in new[] { "values", "loadouts", "loadoutDates", "replenishment", "tankers" })
                if (source[key] is JObject table)
                {
                    var mine = new JObject();
                    foreach (JProperty row in table.Properties().Where(p => Ours(p.Name)))
                        mine[row.Name] = row.Value.DeepClone();
                    Put(key, mine, mine.Count);
                }
            // (A class's own wing, never a named ship's: those are the source's forces' ships, AirWings.KeyOf.)
            if (source["airWings"] is JObject wings)
            {
                var mine = new JObject();
                foreach (JProperty row in wings.Properties().Where(p => !p.Name.Contains(" named ") && Ours(p.Name.Trim())))
                    mine[row.Name] = row.Value.DeepClone();
                Put("airWings", mine, mine.Count);
            }

            // ---- convoys: by nation ----
            if (source["convoys"] is JObject convoys)
            {
                var mine = new JObject();
                int rows = 0;
                foreach (string key in new[] { "merchants", "escorts", "airlifts" })
                    if (convoys[key] is JObject table)
                    {
                        var part = new JObject();
                        foreach (JProperty row in table.Properties().Where(p => nations.Contains(p.Name)))
                            part[row.Name] = row.Value.DeepClone();
                        if (part.Count > 0)
                        {
                            mine[key] = part;
                            rows += part.Count;
                        }
                    }
                Put("convoys", mine, rows);
            }

            // ---- ground: the landing forces above, the defenders and the defences shop by nation, the landing ships' lift by unit ----
            {
                var mine = new JObject();
                int rows = 0;
                if (groundUnits.Count > 0)
                {
                    mine["units"] = groundUnits;
                    rows += groundUnits.Count;
                }
                foreach (string key in new[] { "garrisons", "airDefence", "troops", "defences" })
                    if (source["ground"]?[key] is JObject table)
                    {
                        var part = new JObject();
                        foreach (JProperty row in table.Properties().Where(p => nations.Contains(p.Name)))
                            part[row.Name] = row.Value.DeepClone();
                        if (part.Count > 0)
                        {
                            mine[key] = part;
                            rows += part.Count;
                        }
                    }
                if (source["ground"]?["lift"] is JObject lift)
                {
                    var part = new JObject();
                    foreach (JProperty row in lift.Properties().Where(p => Ours(p.Name)))
                        part[row.Name] = row.Value.DeepClone();
                    if (part.Count > 0)
                    {
                        mine["lift"] = part;
                        rows += part.Count;
                    }
                }
                Put("ground", mine, rows);
            }

            // ---- divisionTemplates: by nation; the campaign's own in place of a starter of the same nation and type ----
            if (source["divisionTemplates"] is JArray templates && campaign["divisionTemplates"] is JArray starters)
            {
                var starterNations = new HashSet<string>(starters.OfType<JObject>().Select(t => (string)t["nation"]).Where(n => n != null), StringComparer.Ordinal);
                int rows = 0;
                foreach (JObject template in templates.OfType<JObject>())
                {
                    string nation = (string)template["nation"], type = (string)template["type"];
                    if (nation == null || type == null || !(nations.Contains(nation) || starterNations.Contains(nation)))
                        continue;
                    JObject starter = starters.OfType<JObject>().FirstOrDefault(t => (string)t["nation"] == nation && (string)t["type"] == type);
                    if (starter != null)
                        starter.Replace(template.DeepClone());
                    else
                        starters.Add(template.DeepClone());
                    rows++;
                }
                if (rows > 0)
                    copied["divisionTemplates"] = rows;
            }
            return copied;
        }

        // A campaign's sides as written: id and nations.
        private static List<(string Id, List<string> Nations)> Sides(JObject campaign) =>
            ((campaign["sides"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            .Where(s => s["id"]?.Type == JTokenType.String)
            .Select(s => ((string)s["id"], ((s["nations"] as JArray)?.Where(n => n.Type == JTokenType.String).Select(n => (string)n) ?? Enumerable.Empty<string>()).ToList()))
            .ToList();
    }
}
