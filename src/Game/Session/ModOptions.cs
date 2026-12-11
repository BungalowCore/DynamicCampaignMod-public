using System;
using System.IO;
using System.Text;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    // The player's options (0.21: an Options panel below the map's drawing tools, minimal, like the Strike tool; the
    // UI's Options panel): when the clock pauses by itself (contacts always do: the game always pauses on
    // contacts), what the map shows, and battle and save settings. Kept for every campaign in
    // <persistentDataPath>/DynamicCampaignMod/options.json, read once, written on each change.
    internal sealed class ModOptions
    {
        // Pause on: alerts (a landing, a base lost), Admiralty orders offered, battle results,
        // supply news (fuel low, convoys), fleet news (arrivals, damage repaired, new ships and aircraft), air news.
        public bool PauseOnAlerts = true, PauseOnAdmiralty = true, PauseOnBattles, PauseOnSupply, PauseOnFleet, PauseOnAir;
        // Pause on a Raid inbound alert (0.22: a separate raid pause option): its own box, ticked
        // by default; the other alerts no longer decide it.
        public bool PauseOnRaids = true;
        // The map: the fog of war's shading, the Admiralty's order and operation circles, our convoys.
        public bool ShowFog = true, ShowOrderAreas = true, ShowConvoys = true;
        // ((Rework G9-7) The rings of the operations other commands run on their own account. On by default.)
        public bool ShowOtherCommands = true;
        // (K3: a toggle in the map filters / layer options) The land war's land tinted by its holder
        // (UI/Map/TintLayer). On by default; an older options file hasn't it: Newtonsoft keeps the default.
        public bool ShowLandTint = true;
        // ((Globe map: the day and night cycle as a layer that can be toggled) The game's
        // day and night on the globe (UI/Map/GlobeSun). (Off by default: the whole
        // globe lit, the night too dark to tell the fog and the units apart. An older options file hasn't it: off there too.)
        public bool ShowDayNight;
        // ((Rework I2: a Rail map-layer toggle) The land war's rail network (UI/Map/RailLayer). On by default; an older
        // options file hasn't it: Newtonsoft keeps the default.)
        public bool ShowRail = true;
        // ((Rework F3: borders as a map filter) The player's side's sector borders and names (UI/Map/SectorLayer).
        // (Fleet areas, sectors and satellites are off by default) Off by default; an older file's moved once, Version 4.)
        public bool ShowSectors;
        // (Our fleets' sea washed in their colours and their big names (UI/Map/SectorLayer,
        // Core/Sim/FleetAreas). Off by default; an older options file hasn't it: Newtonsoft keeps the default.)
        public bool ShowFleetAreas;
        // ((Rework F5: a map-filter toggle) The commanders' chevrons by our task forces and bases (UI/Map/CommandMarkerLayer). On by
        // default; an older options file hasn't it: Newtonsoft keeps the default.)
        public bool ShowCommandMarkers = true;
        // ((Rework O4) The satellites' coming passes, ours and the enemy's (UI/Map/SatelliteLayer). (Off by
        // default; an older file's moved once, Version 4.)
        public bool ShowSatellites;
        // ((Rework O6: separate map toggles in the left strip's MAP flyout, all on by default) The INTEL row of the drawing
        // tools' flyout (UI/Map/IntelLayers): radar datums with the shooters' bearings and launch points (UI/Map/DatumLayer), the ESM cones, the
        // graded reports' areas, the dead-reckoning arrows (UI/Map/ReckonLayer), the selected group's horizon ring (UI/Map/HorizonLayer); the
        // satellite passes are ShowSatellites above (the same switch as the Options' card). On by default; an older options file hasn't them:
        // Newtonsoft keeps the defaults.)
        public bool ShowDatums = true, ShowEsm = true, ShowReportAreas = true, ShowReckoning = true, ShowHorizon = true;
        // ((Front AI FA7) The INTEL row's last switch: the fronts' plans on the map (UI/Map/LandPlanLayer). On by default; an older options file hasn't it.)
        public bool ShowLandPlans = true;
        // ((1.0.4 contact rings) The LAYERS switch "Contact ring": the selected group of ours shows its contact ring (UI/Map/
        // ContactRingLayer). Off by default; an older options file hasn't it: off there too.)
        public bool ShowContactRing;
        // A save at the start of each campaign day; a battle with no enemy left ending by itself two minutes on (else the
        // prompt waits for the player).
        public bool DailyAutosave = true, AutoEndBattle = true;
        // ((1.0.1 package 7, item 9: a toggle for the friendly AI in battle, which frustrates some players) The Battles tab's "Disable
        // friendly AI in battle": ticked, he commands every allied group, flight and base in the battles he plays (Core/Sim/BattleSides.FriendlyAiOff,
        // Plugin wires it). Unticked by default; an older options file hasn't it: Newtonsoft keeps the default.)
        public bool DisableFriendlyAi;
        // ((1.0.1 package 7, item 4) The Display tab's "Show award windows": on, each award comes up as its
        // citation and holds the clock; off, one line on the map, the award read at once, no clock hold and no fast-forward stop
        // (Core/Sim/Awards.Quiet, Plugin wires it). On by default; an older options file hasn't it: Newtonsoft keeps the default.)
        public bool ShowAwardWindows = true;
        // How often that save is made, in campaign hours: 3, 6, 12 or 24 (an older options file: 24, daily).
        public int AutosaveHours = 24;
        // (0.25, Battle AI overhaul: an Options switch "Battle AI: new / classic", classic being the earlier behaviour,
        // unchanged) The computer's surface groups in a played battle commanded by the new battle AI (Core/BattleAI, Game/Battle/
        // BattleSession.Commander): ticked by default; unticked, the classic scripted battle (its charges and withdrawals as mission
        // triggers). Taken as a battle's mission is written. (An older file hasn't it: Newtonsoft keeps this default, no new version.)
        // ((Off the Options, kept in the developer file) Now always on, unless the devtools file
        // forces the classic battle (CampaignDriver.ClassicBattles). Not a field of the options file any more: a player's file that stored
        // "BattleAi": false is no longer read for it (JsonIgnore, no setter), so nobody is left in the classic battle with no switch, and the
        // stale entry goes at the next save.)
        [JsonIgnore]
        public bool BattleAi => !CampaignDriver.ClassicBattles;
        // (0.25, Battle AI overhaul, package G) A developer's tool: the Options panel's "Battle AI tests" button, canned battles fought on a
        // copy of the campaign (Game/Battle/AiTestBattles). Off by default. (An older file hasn't it: Newtonsoft keeps this default.)
        public bool AiTestBattles;
        // (0.22.1: a default time compression in the options) The speed the clock runs at again after a pause (GameClock):
        // 0 "as it last ran", else one of GameClock.Speeds. (An older file hasn't it: 0, Newtonsoft keeping the default. One from
        // before Rework E1's shorter list is moved to the nearest step as it loads.)
        public float ResumeSpeed;
        // (Rework E2) The fast-forward's stops, the Options panel's "Fast-forward stops" (Core/Sim/FastForwardStops): on by default an
        // important battle and an Admiralty offer or phase; off our base attacked, a raid inbound, any contact, a convoy or lane attacked, a
        // group idle or low on fuel or ammunition, a delivery arrived. (An older file hasn't them: Newtonsoft keeps these defaults.)
        public bool StopOnImportantBattle = true, StopOnAdmiralty = true;
        public bool StopOnBaseAttacked, StopOnRaids, StopOnAnyContact, StopOnConvoysAndLanes, StopOnGroups, StopOnDeliveries;
        // (Rework H4) A front moves (a key city taken, a front opened, won or lost): off; a base of ours threatened by
        // the line: on (an older file hasn't them: Newtonsoft keeps these defaults).
        public bool StopOnFronts, StopOnBaseThreatened = true;
        // (Rework F1: default on) One of our commanders' missions done or impossible: it needs orders (an older file hasn't
        // it: Newtonsoft keeps the default).
        public bool StopOnCommanderNeedsOrders = true;
        // ((The auto-resolve speed is saved and reused) The battle viewer's playing speed as the player last picked
        // it (x1, x2, x4: UI/Viewer/BattleViewerViewModel), every battle and every session opening at it (Core/Sim/BattleViewer.PlayingSpeed).
        // An older file hasn't it: x1, Newtonsoft keeping the default.)
        public double ViewerSpeed = 1;
        // The Formation Manager open on the campaign map (0.22: closed with its X, it came back after every battle and load).
        public bool ShowFormationManager = true;
        // (Rework C2: the weather panel acts like the Formation Manager, opened and closed from the bottom bar) The weather panel
        // open on the campaign map (its overlay is shown while it is: there is no other switch for it), its main layer (a WeatherLayer's
        // name) and its "show on map" switches. Closed by default (a new panel); an older file hasn't them: Newtonsoft keeps these defaults.
        public bool ShowWeatherPanel;
        public string WeatherLayer = "Wind";
        public bool WeatherParticles = true, WeatherIsobars, WeatherZones = true, WeatherSymbols;
        // The Guide opened at least once (0.22): until then its icon carries a "?" (StrategyViewModel.GuideHint), whatever the
        // campaign or session; an older file has it false, so the hint shows once more.
        public bool GuideOpened;
        // More in the log: every ship type's stores and every loadout at a campaign's start (0.22: dozens of lines each time
        // by default before; for checking the logistics figures against the game).
        public bool VerboseLog;
        // Where each kind of window was last left by the player (0.24.1, F6: windows "reopen where they were last left"), by the
        // window's kind (WindowService: key and view), in the window host's units. A spot that no longer fits the screen (another
        // resolution or UI scale) is pulled back on screen when the window opens. An older file has none: Newtonsoft keeps this empty one.
        public System.Collections.Generic.Dictionary<string, WindowSpot> WindowSpots = new System.Collections.Generic.Dictionary<string, WindowSpot>();
        // ((Rework M1f-3) Display: the mod's interface scale in percent (75-150; 0: not moved yet, the game's UI scale followed,
        // Core/Sim/UiScaling), the portraits' size and the map labels' size. An older file hasn't them: Newtonsoft keeps these defaults.)
        public int UiScale;
        public UiScaling.PortraitSize PortraitSize = UiScaling.PortraitSize.Normal;
        public UiScaling.LabelSize MapLabelSize = UiScaling.LabelSize.Normal;
        // ((Rework M1f-3b) F7's pinned tests ("Exercise control"), by their ids (Core/Sim/ExerciseControl), in the order pinned.
        // An older file hasn't it: Newtonsoft keeps this empty one.)
        public System.Collections.Generic.List<string> PinnedExercises = new System.Collections.Generic.List<string>();
        // The file's version: 2 since Admiralty orders pause by default (0.21.1: Admiralty orders
        // pause by default; a version 1 file is moved on once); 3 since raids inbound have their own box (0.22: an older file
        // gets the alerts box's choice); 4 since the map's Sectors, Fleet areas and Satellite passes
        // layers are off by default (an older file wrote them on as the defaults were, so they are turned off once).
        public const int CurrentVersion = 4;
        public int Version = CurrentVersion;

        private static ModOptions _current;

        public static ModOptions Current => _current ??= Load();

        private static string PathOf() => Path.Combine(Application.persistentDataPath, "DynamicCampaignMod", "options.json");

        private static ModOptions Load()
        {
            try
            {
                string path = PathOf();
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    ModOptions options = JsonConvert.DeserializeObject<ModOptions>(json) ?? new ModOptions();
                    // (A file without a version is version 1.)
                    if (!json.Contains("\"Version\""))
                        options.Version = 1;
                    bool dirty = false;
                    if (options.Version < CurrentVersion)
                    {
                        if (options.Version < 2)
                            options.PauseOnAdmiralty = true;
                        // (The raids' box is new in 3: as the file's alerts box was, which decided raids before: its choice copied.)
                        if (options.Version < 3)
                            options.PauseOnRaids = options.PauseOnAlerts;
                        // ((Fleet areas, sectors and satellites are off by default) Off once, as a new file has them.)
                        if (options.Version < 4)
                            options.ShowSectors = options.ShowFleetAreas = options.ShowSatellites = false;
                        options.Version = CurrentVersion;
                        dirty = true;
                    }
                    // (Rework E1: the map's steps are x1, x5, x10, x30, x100, x300, x1000, x3000) A resume speed saved
                    // from the older list (x2, x3, x20, x50, x200, x500, x2000) moved to the nearest step kept (MapSpeeds.Nearest:
                    // x2 to x1, x3 to x5, x20 to x30, x50 to x30, x200 to x300, x500 to x300, x2000 to x3000), else the Options panel
                    // would show it as "As it last ran". Checked at every load, so no new version is needed.
                    if (options.ResumeSpeed > 0 && !MapSpeeds.IsStep(options.ResumeSpeed))
                    {
                        options.ResumeSpeed = MapSpeeds.Nearest(options.ResumeSpeed);
                        dirty = true;
                    }
                    // (Rework E1) Written once, whatever was moved on.
                    if (dirty)
                        options.Save();
                    return options;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Options: {e.Message}; the defaults are used.");
            }
            return new ModOptions();
        }

        // Written whole to a file beside it, then put in its place (0.22: a crash while writing left a broken file, and the
        // defaults came back).
        public void Save()
        {
            try
            {
                string path = PathOf();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Files.WriteSafely(path, JsonConvert.SerializeObject(this, Formatting.Indented));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Options not saved: {e.Message}");
            }
        }

        // ((Rework M1f-3b) The Options' Clock and alerts table: the PauseOn* and StopOn* switches as one set (Core/Sim/
        // StandingOrders), read for the table and its preset, written back from a switch or a preset.)
        public StandingOrders.Switches Switches()
        {
            var switches = new StandingOrders.Switches();
            foreach (StandingOrders.Switch s in StandingOrders.All)
                switches[s] = Get(s);
            return switches;
        }

        public void Apply(StandingOrders.Switches switches)
        {
            foreach (StandingOrders.Switch s in StandingOrders.All)
                Set(s, switches[s]);
        }

        public bool Get(StandingOrders.Switch s) => s switch
        {
            StandingOrders.Switch.PauseOnAlerts => PauseOnAlerts,
            StandingOrders.Switch.PauseOnRaids => PauseOnRaids,
            StandingOrders.Switch.PauseOnAdmiralty => PauseOnAdmiralty,
            StandingOrders.Switch.PauseOnBattles => PauseOnBattles,
            StandingOrders.Switch.PauseOnSupply => PauseOnSupply,
            StandingOrders.Switch.PauseOnFleet => PauseOnFleet,
            StandingOrders.Switch.PauseOnAir => PauseOnAir,
            StandingOrders.Switch.StopOnImportantBattle => StopOnImportantBattle,
            StandingOrders.Switch.StopOnAdmiralty => StopOnAdmiralty,
            StandingOrders.Switch.StopOnBaseAttacked => StopOnBaseAttacked,
            StandingOrders.Switch.StopOnRaids => StopOnRaids,
            StandingOrders.Switch.StopOnAnyContact => StopOnAnyContact,
            StandingOrders.Switch.StopOnConvoysAndLanes => StopOnConvoysAndLanes,
            StandingOrders.Switch.StopOnGroups => StopOnGroups,
            StandingOrders.Switch.StopOnDeliveries => StopOnDeliveries,
            StandingOrders.Switch.StopOnFronts => StopOnFronts,
            StandingOrders.Switch.StopOnBaseThreatened => StopOnBaseThreatened,
            StandingOrders.Switch.StopOnCommanderNeedsOrders => StopOnCommanderNeedsOrders,
            _ => false,
        };

        public void Set(StandingOrders.Switch s, bool on)
        {
            switch (s)
            {
                case StandingOrders.Switch.PauseOnAlerts: PauseOnAlerts = on; break;
                case StandingOrders.Switch.PauseOnRaids: PauseOnRaids = on; break;
                case StandingOrders.Switch.PauseOnAdmiralty: PauseOnAdmiralty = on; break;
                case StandingOrders.Switch.PauseOnBattles: PauseOnBattles = on; break;
                case StandingOrders.Switch.PauseOnSupply: PauseOnSupply = on; break;
                case StandingOrders.Switch.PauseOnFleet: PauseOnFleet = on; break;
                case StandingOrders.Switch.PauseOnAir: PauseOnAir = on; break;
                case StandingOrders.Switch.StopOnImportantBattle: StopOnImportantBattle = on; break;
                case StandingOrders.Switch.StopOnAdmiralty: StopOnAdmiralty = on; break;
                case StandingOrders.Switch.StopOnBaseAttacked: StopOnBaseAttacked = on; break;
                case StandingOrders.Switch.StopOnRaids: StopOnRaids = on; break;
                case StandingOrders.Switch.StopOnAnyContact: StopOnAnyContact = on; break;
                case StandingOrders.Switch.StopOnConvoysAndLanes: StopOnConvoysAndLanes = on; break;
                case StandingOrders.Switch.StopOnGroups: StopOnGroups = on; break;
                case StandingOrders.Switch.StopOnDeliveries: StopOnDeliveries = on; break;
                case StandingOrders.Switch.StopOnFronts: StopOnFronts = on; break;
                case StandingOrders.Switch.StopOnBaseThreatened: StopOnBaseThreatened = on; break;
                case StandingOrders.Switch.StopOnCommanderNeedsOrders: StopOnCommanderNeedsOrders = on; break;
            }
        }

        // (Rework E2) The stops ticked, for a fast-forward begun now.
        public FastForwardStops FastForwardStops() => new FastForwardStops
        {
            ImportantBattle = StopOnImportantBattle, Admiralty = StopOnAdmiralty, BaseAttacked = StopOnBaseAttacked, Raids = StopOnRaids,
            AnyContact = StopOnAnyContact, ConvoysAndLanes = StopOnConvoysAndLanes, GroupsIdleOrLow = StopOnGroups, Deliveries = StopOnDeliveries,
            Fronts = StopOnFronts, BaseThreatened = StopOnBaseThreatened, CommanderNeedsOrders = StopOnCommanderNeedsOrders,
        };

        // Whether a message of ours, shown as the game's alert, pauses the game: by the boxes ticked, the rule in
        // Core/State/PauseChoices (tested there; a Raid inbound alert by its own box, 0.22).
        public bool Pauses(SideMessage message) => new PauseChoices
        {
            Alerts = PauseOnAlerts, Raids = PauseOnRaids, Admiralty = PauseOnAdmiralty, Battles = PauseOnBattles,
            Supply = PauseOnSupply, Fleet = PauseOnFleet, Air = PauseOnAir,
        }.Pauses(message);
    }

    // Writing the mod's files safely (0.22: saves, their headers, the options).
    internal static class Files
    {
        // To `path`.tmp first, then moved over the old file: a write that fails never leaves a broken file in its place.
        public static void WriteSafely(string path, string text)
        {
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, text, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
    }
}
