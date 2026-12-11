using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // (Campaign editor, the Texts window) GET /api/wording: the mod's own wording the page lays a
    // campaign's "wording" and "texts" over: its awards, traits and navies files as they are, the intelligence report sentences with the
    // names the game fills in, and every other key the game reads from a campaign's "texts" (Data/CampaignTextKeys). The page offers only
    // these: what the game doesn't read, it doesn't offer.
    internal sealed partial class EditorApi
    {
        // The mod's own folder (career/, commanders/, texts/): the options' own, else the one the shipped campaigns are in.
        private string ModFolder() =>
            !string.IsNullOrEmpty(Options.ModFolder) ? Options.ModFolder
            : !string.IsNullOrEmpty(Options.ShippedRoot) ? Path.GetDirectoryName(Path.GetFullPath(Options.ShippedRoot)) : null;

        // ((Campaign editor 1.1, P1) The map names a campaign in `dir` may opt into ("mapNames"): the theatre files of the folders
        // MapNamesDefinition.FileFor looks in (the mod's map_names beside the campaign's folder of campaigns, then CommanderBook.Fallback's;
        // the host's own mod folder too, for a player's campaign), by id, and whether the campaign has a map_names.json of its own, which
        // FileFor takes before any of them.)
        public JObject MapNamesOf(string dir)
        {
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            string mod = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(dir)) ?? "");
            foreach (string root in new[] { mod, CommanderBook.Fallback, ModFolder() })
            {
                string folder = string.IsNullOrEmpty(root) ? null : Path.Combine(root, MapNamesDefinition.Folder);
                if (folder == null || !Directory.Exists(folder))
                    continue;
                foreach (string file in Directory.GetFiles(folder, "*.json"))
                {
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (id.Length > 0 && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'))
                        ids.Add(id);
                }
            }
            return new JObject
            {
                ["files"] = new JArray(ids.Cast<object>().ToArray()),
                ["own"] = File.Exists(Path.Combine(dir, MapNamesDefinition.CampaignFile)),
            };
        }

        // ((Campaign editor 1.1, P2a) GET /api/modfile?id=<id>: one mod-wide data file as it is, by a fixed id from this list,
        // never a path from the page: the awards, navies, traits, intelligence texts and portraits manifest the game reads (AwardBook,
        // CommanderBook, IntelTexts), and each theatre's map names (MapNamesDefinition: "map_names.<file>", the files the mod's map_names
        // folder has; the same folders MapNamesOf lists). The coming mod/data, mod/rules and mod/texts files are added here by id as they
        // come. Read-only: a campaign changes them through its own "wording" and "texts", never the mod's files.
        public IReadOnlyDictionary<string, string> ModFiles()
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            string mod = ModFolder();
            if (string.IsNullOrEmpty(mod))
                return files;
            files["awards"] = Path.Combine(mod, AwardBook.Folder, AwardBook.File);
            files["navies"] = Path.Combine(mod, CommanderBook.Folder, CommanderBook.NaviesFile);
            files["traits"] = Path.Combine(mod, CommanderBook.Folder, CommanderBook.TraitsFile);
            files["intel"] = Path.Combine(mod, Intel.IntelTexts.Folder, Intel.IntelTexts.File);
            files["portraits"] = Path.Combine(mod, CommanderBook.PortraitsFolder, CommanderBook.ManifestFile);
            string names = Path.Combine(mod, MapNamesDefinition.Folder);
            if (Directory.Exists(names))
                foreach (string file in Directory.GetFiles(names, "*.json"))
                {
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (id.Length > 0 && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'))
                        files["map_names." + id] = file;
                }
            return files;
        }

        private EditorResponse ModFileAnswer(string id)
        {
            IReadOnlyDictionary<string, string> files = ModFiles();
            if (id == null || !files.TryGetValue(id, out string file))
                return Error(404, $"no mod file \"{id}\" (one of {string.Join(", ", files.Keys)}).");
            if (!File.Exists(file))
                return Error(404, $"the mod has no {id} file.");
            JToken parsed;
            try
            {
                parsed = EditorJson.Parse(File.ReadAllText(file));
            }
            catch (Newtonsoft.Json.JsonException e)
            {
                return Error(422, $"the mod's {id} file isn't JSON: {e.Message}");
            }
            return Json(new JObject { ["id"] = id, ["json"] = parsed });
        }

        private EditorResponse WordingAnswer()
        {
            string mod = ModFolder();
            // (A file the mod hasn't got is an empty object: the page then has nothing of it to show, as the game would draw nothing of it.)
            JToken FileOf(params string[] parts)
            {
                string file = mod == null ? null : Path.Combine(new[] { mod }.Concat(parts).ToArray());
                return file != null && File.Exists(file) ? EditorJson.Parse(File.ReadAllText(file)) : new JObject();
            }
            var intel = new JArray();
            foreach (Intel.IntelTexts.Entry e in Intel.IntelTexts.Catalogue(mod))
                intel.Add(new JObject
                {
                    ["key"] = e.Key, ["group"] = e.Group, ["name"] = e.Name, ["text"] = e.Text,
                    ["names"] = new JArray(e.Names.Cast<object>().ToArray()), ["sample"] = e.Sample,
                    // (The sample's value of each name, in the order of "names": the page fills a reworded sentence with them for its preview.)
                    ["values"] = new JArray(e.Values.Cast<object>().ToArray()),
                });
            var keys = new JArray();
            foreach (CampaignTextKeys.Key k in CampaignTextKeys.All)
                keys.Add(new JObject { ["key"] = k.Name, ["group"] = k.Group, ["names"] = new JArray(k.Names.Cast<object>().ToArray()) });
            return Json(new JObject
            {
                ["awards"] = FileOf(AwardBook.Folder, AwardBook.File),
                ["traits"] = FileOf(CommanderBook.Folder, CommanderBook.TraitsFile),
                ["navies"] = FileOf(CommanderBook.Folder, CommanderBook.NaviesFile),
                ["intel"] = intel,
                ["textKeys"] = keys,
            });
        }
    }
}
