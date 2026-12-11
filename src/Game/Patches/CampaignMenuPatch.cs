using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Game.Session;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // Adds this mod's campaigns (dynamic_campaigns/<id>/campaign.json in any enabled mod folder, and the player's own:
    // Core/Data/MyCampaigns) to the game's Campaign menu. They run on the mod's own engine, not the game's campaign code.
    // The entry's file is a small stub .ini of our own (0.22): the game opens a selected campaign's file as an ini, for its
    // linear campaigns' difficulty presets (CampaignMenuViewModel.RefreshTaskForceDifficultyPresets), and opened
    // campaign.json so; a stub reads as having none, whatever the game comes to look for there. With the mod disabled for
    // this game (Plugin.Disabled: an essential patch or game member missing), the entry says why and doesn't start.
    [HarmonyPatch(typeof(CampaignMenuViewModel), nameof(CampaignMenuViewModel.GetCampaigns))]
    internal static class CampaignMenuPatch
    {
        public const string CampaignsFolder = "dynamic_campaigns";

        // ((1.0.1 startupLog) The menu's last count line logged (StartupLog.Menu).)
        private static string _menuLine;

        private static void Postfix(ObservableCollection<IMissionTreeViewItem> __result)
        {
            // ((1.0.1 d2-timing) Timed: the whole and its reading of the campaign.json files (StartupLog.MenuTime).)
            var total = System.Diagnostics.Stopwatch.StartNew();
            var reading = new System.Diagnostics.Stopwatch();
            try
            {
                FileManager files = Singleton<FileManager>.Instance;
                // (0.25: those coming soon after the playable ones. The playable ones by theatre. ((1.0.4: listed by theatre, not difficulty)
                // Within a theatre the folders' order, which the
                // game lists alphabetically; the stars no longer order anything, so a change of stars moves no entry.)
                var entries = new List<(Mission Entry, bool ComingSoon, int Stars, string Theatre)>();
                var paths = new List<string>();
                var unreadable = new List<Mission>();
                foreach (string directory in files.GetDirectories(CampaignsFolder))
                {
                    string path = files.GetFiles(directory).FirstOrDefault(f => f.EndsWith("campaign.json"));
                    if (path != null)
                        paths.Add(path);
                }
                // ((Campaign editor on the globe) And the player's own, made with the Campaign Editor in the game's user folder
                // (Core/Data/MyCampaigns), listed with the others by their theatre and stars.)
                GameFiles.UseModFolderFallback();
                var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    List<string> own = MyCampaigns.Files(MyCampaigns.Root(UnityEngine.Application.persistentDataPath));
                    mine.UnionWith(own);
                    paths.AddRange(own);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Plugin.Log.LogError($"Your own campaigns not listed: {e.Message}");
                }
                foreach (string path in paths)
                {
                    try
                    {
                        // (A player's own: its id "mine.<folder>" whatever its file says, so that its saves are its own.)
                        bool own = mine.Contains(path);
                        reading.Start();
                        CampaignDefinition definition;
                        try
                        {
                            definition = own ? MyCampaigns.Load(path) : CampaignDefinition.Load(path);
                        }
                        finally
                        {
                            reading.Stop();
                        }
                        string disabled = Plugin.Disabled;
                        // (0.25: the Atlantic 1970 placeholders greyed as 'Coming soon') A campaign not playable yet says so in its name
                        // and first in its description; its start screen shows it greyed and doesn't start it.
                        string name = definition.comingSoon ? $"{definition.name} (coming soon)" : disabled == null ? definition.name : $"{definition.name} (unavailable)";
                        string first = definition.comingSoon ? "Coming soon: this campaign can't be played yet.<LineBreak/><LineBreak/>"
                                       : disabled == null ? "" : $"Can't start: {disabled}<LineBreak/><LineBreak/>";
                        var entry = new Mission
                        {
                            FileName = Stub(definition.Id) ?? path,
                            Name = name,
                            Description = first
                                          + (definition.description ?? "").Replace("\n", "<LineBreak/>")
                                          // (0.25: the side the player commands, as the start screen's card has it.)
                                          + $"<LineBreak/><LineBreak/>Your side: {definition.PlayerSide(null).name}."
                                          + "<LineBreak/><LineBreak/>Dynamic Campaign Mod.",
                            // (Stars × 20: the game's Mission(name, difficulty, ...) does so, and its menu draws them out of 5. 0.25: the
                            // campaign's own "stars", Island by Island 2, Red Tide 4; 4 for all before.)
                            Difficulty = definition.stars * 20,
                        };
                        entry.PlayCommand = new DelegateCommand(_ => Start(path, own));
                        entries.Add((entry, definition.comingSoon, definition.stars, definition.MenuTheatre));
                    }
                    catch (Exception e)
                    {
                        // ((1.0.1 jsonHint) Listed at the end as "<folder> (can't load)", no stars, with why in its description; Play does
                        // nothing, as an "(unavailable)" entry. The log has the same first line.)
                        string folder = Path.GetFileName((Path.GetDirectoryName(path) ?? "").TrimEnd('/', '\\'));
                        string error = CampaignDefinition.LoadError(e, path);
                        Plugin.Log.LogError($"Campaign {folder} can't load: {error} ({path})");
                        string name = CampaignDefinition.CantLoadName(folder);
                        var broken = new Mission
                        {
                            FileName = Stub("unreadable_" + folder) ?? path,
                            Name = name,
                            Description = string.Join("<LineBreak/><LineBreak/>", CampaignDefinition.CantLoadParagraphs(folder, error).Select(Plain)),
                            Difficulty = 0,
                        };
                        broken.PlayCommand = new DelegateCommand(_ => Plugin.Log.LogWarning($"Campaign {folder} can't start: {error}"));
                        unreadable.Add(broken);
                    }
                }
                foreach (var (entry, _, _, _) in entries.Where(e => !e.ComingSoon).OrderBy(e => e.Theatre, StringComparer.Ordinal).Concat(entries.Where(e => e.ComingSoon)))
                    __result.Add(entry);
                foreach (Mission entry in unreadable)
                    __result.Add(entry);
                // ((Campaign editor 1.1) The Campaign Editor's own entry, last of all (after the "can't load" ones too),
                // no stars.)
                __result.Add(EditorEntry());
                // ((1.0.1 startupLog) How many it listed and from which dynamic_campaigns folders (the mods' own); said again only when it changes.)
                // ((1.0.1 d2-timing) With the time it took.)
                string line = StartupLog.Menu(entries.Count, Folders(files));
                if (line != _menuLine)
                    Plugin.Log.LogInfo(StartupLog.MenuTime(_menuLine = line, total.Elapsed.TotalMilliseconds, reading.Elapsed.TotalMilliseconds));
            }
            catch (Exception e)
            {
                // (Never into the game's menu: 0.22.)
                Plugin.Log.LogError($"Dynamic campaigns not listed: {e}");
            }
        }

        // ((1.0.1 startupLog) The dynamic_campaigns folders on disk the game's file layers hold (one a mod that has them; GetDirectories gives
        // the layers merged); null when the layers can't be read.
        private static List<string> Folders(FileManager files)
        {
            try
            {
                return files.Layers.Candidates(CampaignsFolder).Select(c => c.FullPath).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Campaign menu: the mods' folders couldn't be read ({e.Message}).");
                return null;
            }
        }

        // An empty .ini for the game's menu to open in place of campaign.json; null if it can't be written.
        private static string Stub(string id)
        {
            try
            {
                string folder = Path.Combine(UnityEngine.Application.persistentDataPath, "DynamicCampaignMod", "menu");
                Directory.CreateDirectory(folder);
                string stub = Path.Combine(folder, id + ".ini");
                if (!File.Exists(stub))
                    File.WriteAllText(stub, $"; Dynamic Campaign Mod: the Campaign menu's entry for {id}. The campaign is in its campaign.json.\n");
                return stub;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Campaign menu stub for {id} not written: {e.Message}");
                return null;
            }
        }

        // ((Campaign editor 1.1) The menu's entry for the Campaign Editor. Its PLAY does what
        // the F7 window's "Campaign editor" row does (UI/Cheats/CheatsViewModel): the editor's server started in the game, the page opened in
        // the browser; the game stays at the menu. A failure is logged and shown in the game's own message box on the Campaign menu's view,
        // as the menu shows its own load errors (CampaignMenuViewModel.ShowCampaignLoadError). Its file a stub of its own, as every entry's.
        // With the mod disabled for this game, "(unavailable)" and why, and PLAY does nothing, as the campaigns' entries.
        public const string EditorEntryId = "campaign_editor";

        private static Mission EditorEntry()
        {
            string disabled = Plugin.Disabled;
            string name = disabled == null ? "Campaign Editor" : "Campaign Editor (unavailable)";
            var entry = new Mission
            {
                FileName = Stub(EditorEntryId) ?? EditorEntryId + ".ini",
                Name = name,
                Description = (disabled == null ? "" : $"Can't start: {disabled}<LineBreak/><LineBreak/>")
                              + "Make your own campaign, or change a copy of one of the mod's.<LineBreak/><LineBreak/>"
                              + "PLAY opens the campaign editor in your browser (on this computer only). The game stays here. "
                              + "What you save shows in this menu the next time it opens.<LineBreak/><LineBreak/>Dynamic Campaign Mod.",
                Difficulty = 0,
            };
            entry.PlayCommand = new DelegateCommand(_ => OpenEditor());
            return entry;
        }

        private static void OpenEditor()
        {
            if (Plugin.Disabled != null)
            {
                Plugin.Log.LogWarning($"Campaign editor can't start: {Plugin.Disabled}");
                return;
            }
            try
            {
                string address = Game.Editor.EditorServer.Start(out string failure);
                if (address == null)
                {
                    // (EditorServer.Start has logged it.)
                    Game.GameFacts.ShowMessage(SeapowerUI.CampaignMenuView.Instance, "Campaign Editor", $"The campaign editor couldn't start: {Plain(failure)}");
                    return;
                }
                UnityEngine.Application.OpenURL(address);
                Plugin.Log.LogInfo($"Campaign editor opened in the browser from the Campaign menu: {address}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Campaign editor not opened: {e}");
                Game.GameFacts.ShowMessage(SeapowerUI.CampaignMenuView.Instance, "Campaign Editor", $"The campaign editor couldn't start: {Plain(e.Message)}");
            }
        }

        // ((1.0.1 jsonHint) An error's text kept out of the description's markup: a Json.NET message can quote a '<' or '&'.)
        private static string Plain(string text) => (text ?? "").Replace("&", "and").Replace("<", "‹").Replace(">", "›");

        // The start screen first (side, difficulty); it starts the campaign.
        private static void Start(string path, bool mine)
        {
            if (Plugin.Disabled != null)
            {
                Plugin.Log.LogWarning($"Dynamic campaigns can't start: {Plugin.Disabled}");
                return;
            }
            try
            {
                // Re-read so edits to the JSON apply without restarting the game.
                UI.Start.StartScreen.Show(mine ? MyCampaigns.Load(path) : CampaignDefinition.Load(path));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not start campaign {path}: {e}");
            }
        }
    }
}
