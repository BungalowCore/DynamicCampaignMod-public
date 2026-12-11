using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    // Where the game keeps the files the mod reads or writes.
    internal static class GameFiles
    {
        // The world elevation map. Same override rule as the game's map (SeapowerTileMap): a user
        // terrain folder wins if present.
        public static string HeightmapPath() => Path.Combine(TerrainFolder(), "lowres.raw");

        // (0.23) The folder of the game's terrain: lowres.raw, and its detailed seabed (Core/Geo/Seabed: y<row>x<col>.lz4, chunk_X_Y.dat).
        public static string TerrainFolder()
        {
            string user = Path.Combine(Application.streamingAssetsPath, "user", "terrain", "data");
            return File.Exists(Path.Combine(user, "y1_x01.lz4"))
                ? user
                : Path.Combine(Application.streamingAssetsPath, "original", "terrain", "data");
        }

        // ((Campaign editor on the globe) The mod's own folder (its commanders, awards, portraits, map names and the editor's
        // page): the folder of the game's mod layers holding commanders/navies.json, the one the DLL sits in when several do (an add-on
        // of the lists, or a second copy of the mod), else the DLL's own folder: Assembly.Location is empty when AnchorChain loads the DLL from bytes, so
        // it is only the fallback. Null when neither has the lists. The game's thread (FileManager); found once.
        private static string _modFolder;

        public static string ModFolder()
        {
            if (_modFolder != null)
                return _modFolder;
            string dll = null;
            try
            {
                dll = typeof(Plugin).Assembly.Location;
            }
            catch (Exception e) when (e is NotSupportedException || e is System.Security.SecurityException)
            {
            }
            string dllFolder = string.IsNullOrEmpty(dll) ? null : Path.GetDirectoryName(Path.GetFullPath(dll));
            string navies = Core.Data.CommanderBook.Folder + "/" + Core.Data.CommanderBook.NaviesFile;
            var found = new List<string>();
            try
            {
                foreach (string file in Singleton<FileManager>.Instance.GetAllMatchingFiles(navies))
                    found.Add(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(file))));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Plugin.Log.LogWarning($"The mod's folder not looked up through the game's mod folders: {e.Message}");
            }
            bool Same(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            // (By a file only this build's folder has, first: another mod layer may carry commanders/navies.json too (an add-on of the
            // lists, or a second copy of the mod), and the layers' order is FileManager's. This assembly's own DLL tells the mod's
            // folder; the editor's page tells the mod from an add-on.)
            string ownDll = typeof(Plugin).Assembly.GetName().Name + ".dll";
            string pick = found.FirstOrDefault(f => File.Exists(Path.Combine(f, ownDll)))
                          ?? found.FirstOrDefault(f => dllFolder != null && Same(f, dllFolder))
                          ?? found.FirstOrDefault(f => File.Exists(Path.Combine(f, "editor", "index.html")))
                          ?? found.FirstOrDefault()
                          ?? (dllFolder != null && File.Exists(Path.Combine(dllFolder, Core.Data.CommanderBook.Folder, Core.Data.CommanderBook.NaviesFile)) ? dllFolder : null);
            if (pick != null)
                _modFolder = pick;
            return pick;
        }

        // (The same) The mod's folder given to Core as where the campaigns outside it (the player's own) take their commanders, awards,
        // portraits and map names from (CommanderBook.Fallback). Once the game's mod folders are known: the main menu up.
        private static bool _fallbackWarned;

        public static void UseModFolderFallback()
        {
            if (Core.Data.CommanderBook.Fallback != null)
                return;
            string mod = ModFolder();
            if (mod == null)
            {
                if (_fallbackWarned)
                    return;
                _fallbackWarned = true;
                Plugin.Log.LogWarning("The mod's own folder wasn't found (no commanders/navies.json): your own campaigns get plain commanders and no map names.");
                return;
            }
            Core.Data.CommanderBook.Fallback = mod;
            Plugin.Log.LogInfo($"The mod's own folder: {mod}");
        }

        // Per-campaign folder for files the mod generates (the game engine's data files, the battles' missions).
        // The path has to contain "campaigns": the game's CampaignMain.Initialise splits on it. It must also be a path the
        // game's ini reader takes whole (0.22, Core/Data/IniText.SafePath: no ';', '#' or "//", which it cuts as comments,
        // nor ',', at which it splits its file lists): a user folder with one in it falls back to the game's cache folder,
        // then to beside the game, the first that is safe.
        public static string CampaignFolder(string campaignId)
        {
            foreach (string root in new[] { Application.persistentDataPath, Application.temporaryCachePath, Path.GetDirectoryName(Application.dataPath) })
            {
                string folder = Path.Combine(root ?? "", "DynamicCampaignMod", "campaigns", campaignId);
                if (!string.IsNullOrEmpty(root) && Core.Data.IniText.SafePath(folder))
                {
                    if (root != Application.persistentDataPath)
                        Plugin.Log.LogWarning($"The game's user folder ({Application.persistentDataPath}) has a character the game's files can't take (; # , //): the campaign's files go to {folder}.");
                    return folder;
                }
            }
            Plugin.Log.LogError($"No folder for the campaign's files without ; # , or // in its path; the game may read them wrong ({Application.persistentDataPath}).");
            return Path.Combine(Application.persistentDataPath, "DynamicCampaignMod", "campaigns", campaignId);
        }
    }
}
