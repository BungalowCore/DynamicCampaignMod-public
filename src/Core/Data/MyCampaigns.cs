using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Editor;

namespace DynamicCampaignMod.Core.Data
{
    // (Campaign editor on the globe, player's campaigns) The campaigns a player makes with the
    // Campaign Editor: <the game's user folder>/DynamicCampaignMod/mine/<folder>/campaign.json, each with its own sea regions file beside its
    // folder. Never under the mod's folder (a Workshop update would delete them), nor on a path with "campaigns" in it (the game's CampaignMain
    // cuts its campaign's path at the first: Game/Session/GameFiles). Their commanders, awards, portraits and map names come from the mod's
    // own folder (CommanderBook.Fallback), which the game sets at start-up.
    internal static class MyCampaigns
    {
        public const string ModFolder = "DynamicCampaignMod", Folder = "mine";
        // (Editor's copies are given the id "mine.<folder>": their saves and generated files never mix with the original's.)
        public const string IdPrefix = "mine.";

        // The folder of a player's campaigns under the game's user folder (Unity's persistentDataPath).
        public static string Root(string userFolder) => Path.Combine(userFolder ?? "", ModFolder, Folder);

        // Each campaign.json in the folder's campaign folders, by folder name; none when the folder isn't there. A folder whose name the
        // editor couldn't have given (EditorApi.ValidFolderName) is passed over, as the editor's list passes it over.
        public static List<string> Files(string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                return new List<string>();
            return Directory.GetDirectories(root)
                .Where(d => EditorApi.ValidFolderName(Path.GetFileName(d)))
                .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal)
                .Select(d => Path.Combine(d, EditorApi.CampaignFile))
                .Where(File.Exists)
                .ToList();
        }

        // A player's campaign loaded, its id "mine.<folder>" whatever its file says: a folder duplicated by hand, or a shipped campaign copied
        // into mine/ with its own id, would otherwise share its saves, menu stub and generated files with another campaign. Every place that
        // loads a campaign of the player's folder (the Campaign menu and its start, the editor) loads it so.
        public static CampaignDefinition Load(string path)
        {
            CampaignDefinition definition = CampaignDefinition.Load(path);
            definition.id = IdPrefix + definition.FolderName;
            return definition;
        }

        // Whether a campaign is a player's own, by its id (a copy made by the editor).
        public static bool IsMine(CampaignDefinition definition) => definition?.Id?.StartsWith(IdPrefix, StringComparison.Ordinal) == true;
    }
}
