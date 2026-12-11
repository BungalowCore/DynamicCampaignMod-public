using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using MapControl;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game
{
    // The game's private members the mod reaches by reflection (0.22): looked up once at start, a table of what was found in
    // the log ("Game members: ..."), so that a game update renaming one is seen at once rather than as a frozen map or a
    // feature quietly doing nothing (reflection through Traverse reads a missing member as its default). The essential ones
    // missing (the battle's debrief exit, its unit tags) keep the mod off (DeferredPatcher); the others only lose their
    // feature, as each use checks for null or asks Has.
    internal static class GameFacts
    {
        private sealed class Fact
        {
            public string What, Feature;
            public bool Essential;
            public Func<object> Find;
            // (A Field, Property or Method entry) The kind it names, and the kind found (Found).
            public string Kind, FoundKind;
        }

        private static readonly Type MessageBox = GameTypes.ByName("SeapowerUI.ViewModels.MessageBoxViewModel");

        // (0.22) The battle's optional readbacks and checks, by the game members
        // they are compiled against (not reflected: a member gone fails the method that uses it when it is first called, on
        // Mono at its call). A feature whose member is missing is off for the session (Has: logged once), the battle's core
        // result unharmed (BattleSession: each in its own guarded method).
        public const string AirWings = "the carriers' air wings read back from battle";
        public const string Fuel = "campaign fuel in battle";
        public const string Bingo = "bingo fuel in battle (aircraft home)";
        // (0.25, battle fixes item 2) An aircraft going home taken out before it runs dry, by its speed and the time
        // compression (BattleSession.DryNmOf); without them, at 600 kn and 60x.
        public const string BingoDry = "aircraft going home taken out before they run dry at high time compression";
        public const string Ashore = "land units checked ashore in battle";
        public const string Afloat = "ships checked afloat in battle";
        public const string InFlight = "weapons in flight when leaving a battle";
        public const string Prompt = "the no-enemy prompt in battle";
        public const string LoadDone = "the battle's checks awaiting the mission's load";
        public const string Contacts = "the battle's contacts read on leaving it (enemy units named when identified, undetected submarines slipping away) and in it (what we saw becoming campaign contacts)";
        public const string Flying = "enemy aircraft on deck left out in battle (leaving it, the no-enemy prompt)";
        public const string Airborne = "enemy carrier aircraft fought as their carrier's when leaving a battle";
        // (0.23, B1a) Return to base for campaign aircraft in battle: sending them home (their order, waypoints and formation), the
        // unit's and formation's menus, and the T key's and the game's own (its ReturnToBase state, its RTB orders);
        // the player's attack calling one off.
        public const string ReturnToBase = "Return to base for campaign aircraft in battle";
        public const string ReturnToBaseMenus = "Return to base in the unit's and formation's menus for campaign aircraft in battle";
        public const string ReturnToBaseGame = "Return to base by the T key, and the game's own, for campaign aircraft in battle";
        public const string ReturnToBaseAttack = "an attack ordered calling off a campaign aircraft sent home in battle";
        // (0.23: enemy strikers that go home stop holding the exit) The AI's strikes sent home once they have released their
        // strike weapons (BattleSession.CheckStrikes: an aircraft's rounds, as Count reads them; sent by SendHome, ReturnToBase).
        public const string StrikeHome = "the enemy's strikes sent home in battle once they have released their strike weapons";
        // (0.23, players: launchers under-counted with another mod's own systems/weapons.ini) weapons.ini merged across mods as the
        // game reads it (Units/ShipStores); without it, the one file of the highest folder that has it.
        public const string MergedWeapons = "weapons.ini merged across mods for ships' launchers and gun mounts";
        // (0.23: airbases in battles) The battle's airfields (BattleSession: WatchFields, ManageHome, GoHomeToField, ReadFields;
        // Patches/FieldHomePatch): the campaign aircraft aboard each deck, a home put right, one sent to land, a field's damage and a
        // launch's loadout. ((0.25, battle fixes item 3) The same members keep a campaign aircraft to its own carrier's deck, with no
        // field in the battle too: BattleSession.OwnDecks, DeckHomeOf.)
        public const string Fields = "airfields in battle (homes, landings, launches and damage read back)";
        // (0.23) Who fires each of the enemy's weapons in a battle (BattleSession.WatchFire): a holding
        // group that hasn't fired for 10 minutes and never came within 40 nm counts as gone; without it, none does.
        public const string HoldingOff = "enemy groups holding off counted as gone in battle (who fires each weapon)";
        // (0.23: blockade and hunt groups charge what they detect) Which of the mission's charges have fired (BattleSession.
        // WatchCharges): a group on a blockade, a hunt or a port's approaches counts as holding off until it charges; without it,
        // never.
        public const string Charges = "enemy groups' charges read in battle (the mission's triggers fired)";
        public const string SealHold = "a SEAL insertion's hold in the ring (the mission's triggers read and let go)";
        // (0.23: ships are kept from running aground in the first place) A merchant's scatter, a ship's own way out and a
        // charge re-routed from where the unit is as its trigger fires (Patches/RerouteTriggerPatch, BattleSession.TriggerFired); without
        // it, each sails the mission's way, planned from where it started.
        public const string Reroutes = "scatters, withdrawals and charges re-routed in battle as their triggers fire";
        // (0.23) The keel watch (BattleSession.WatchKeels): a ship the AI steers heading into shallows turned toward deep water,
        // by its waypoints or a course held; without it, none is.
        public const string Keels = "the AI's ships kept off shallows in battle (the keel watch)";
        // ((Item 15) In the keel watch's pass, a campaign ship found sinking with no hit recorded logged with what could
        // have rolled it (BattleSession.WatchSinkings, Core/Sim/SinkingEvidence); without it, no such line.)
        public const string Sinkings = "a log line for a campaign ship sinking with no hit in battle (evidence only)";
        // ((Item 14) The bomb aim's range rings kept off the map when the game works out no reach (a land unit hovered
        // above a low aircraft: NaN) (Patches/AimRingPatch on SeapowerUI.ViewModels.AttackingState); without it, the game's star of lines.
        public const string AimRings = "the aim's range rings hidden in battle when the game works out no reach (a land target above a low aircraft)";
        // (0.23: submarines too) The AI's torpedo evasion steered clear of shallows (Patches/EvasionHelmPatch,
        // BattleSession.Evading); without it, its ships and submarines evade as the game has them, whatever the bottom.
        public const string Evasion = "the AI's torpedo evasion kept off shallows in battle";
        // (0.23: enemy Ka-27s hovering after a dip) The dip watch (BattleSession.WatchDips): an AI helicopter's dipping
        // sonar raised once its dip is over, which the game leaves down on alert; without it, such a helicopter hovers at 0.1 kts.
        public const string Dips = "the AI's helicopters' dipping sonars raised in battle once their dip is over";
        // (0.24.3) The enemy carriers' air in a battle (BattleSession.CarrierAir): search pairs launched from the deck with
        // their waypoints, and fighters ordered to attack an aircraft of ours their side has identified; without it, the game's own carrier AI.
        public const string CarrierAir = "the enemy carriers' search pairs launched and their fighters ordered on our aircraft in battle";
        // (0.24.3: aircraft too close retreat to launch their weapons) The stand-off watch (BattleSession.StandOff):
        // an AI aircraft inside its anti-ship missiles' minimum range of our ships sent out to fire them by a waypoint; without it, the game's own AI.
        public const string StandOff = "the AI's bombers inside their missiles' minimum range sent out of it in battle";
        // (0.25, after the carrier air test: the Midway had a Japanese voice in battle) The taskforce's contact reports in
        // its ships' voice, not an allied base's (Patches/TaskforceVoicePatch); without it, the game's own (its first land unit's nation).
        public const string Voices = "a taskforce's contact reports in its ships' voice in battle, not an allied field's or base's";
        // (0.25, battle fixes item 1: the player's submarines start at Ahead Slow, at periscope depth) The player's submarines set to
        // their telegraph's speed as they spawn (BattleSession.StartSpeed, from Patches/BattleTagPatch); without it, the game's spawn
        // speed (a fifth of its flank for each step of its telegraph: 6.4 kn for a Los Angeles at Ahead Slow), slowing to it in a minute.
        public const string SubmarineStart = "the player's submarines starting a battle at their telegraph's speed";
        // (0.25, battle fixes item 1: the merchants turn away as a group and the escort hunts the sub, its hunts on a
        // leash at 12 nm) The AI's convoys turned together as their leader turns away, their escort's hunts kept within 12 nm of
        // the convoy and its baffles-clearing course let go (BattleSession.Convoys, Patches/ConvoyEscortPatch); without it, the game's
        // own formation AI (stations flipped and the merchants backing at full astern; the escort off after any submarine within 30 nm).
        public const string Convoys = "enemy convoys turning away together and their escort hunting on a 12 nm leash in battle";
        // (0.25, Battle AI overhaul, package A) The battle AI's commander (BattleSession.Commander): its side's picture read (its own
        // ships, its own plotting table's tracks on ours: position, side known, identified, stale, course and speed; the weapons on their
        // way to its ships), its orders given (a way to its formation leader, a course, a telegraph; the mission's hold triggers of a
        // group whose helm it takes disabled), its radars (EMCON). Without the picture's members, the classic battle (its triggers are
        // not written then either); without the helm's or the radars', the commander runs without that lever, logged.
        public const string BattleAiPicture = "the battle AI's picture of its side (its ships, its plotting table's tracks)";
        public const string BattleAiHelm = "the battle AI's orders to its ships (ways, courses, telegraphs; mission holds taken over)";
        public const string BattleAiEmcon = "the battle AI's radars (EMCON by doctrine)";
        // (0.25, Battle AI overhaul, package B) Its massed salvos (BattleSession.Salvo): each shooter's launchers read (their rounds,
        // cycle, reload, delay; the missile's speed; a submarine's depth against its missiles' launch depth and whether it is safe to fire),
        // its engage tasks given at their times and withdrawn once late; and the hold of the game's own single anti-ship shots
        // (Patches/SalvoHoldPatch on AI.ShipAntiShipMissileAutoEngagementBlocked; a submarine's defensive targets never held). Without the
        // first, no salvos (the game fires as before); without the hold, salvos fired when ready, none held to mass.
        public const string BattleAiSalvo = "the battle AI's massed salvos (timed engage tasks)";
        public const string BattleAiSalvoHold = "the battle AI holding the game's single anti-ship shots while it masses a salvo";
        // (0.25, Battle AI overhaul, package C) Its air operations (BattleSession.AirOps): its decks read (aircraft aboard by loadout, ready
        // for a strike or a CAP, night sight), its aircraft up and the other side's air tracks on its table, the game's own strikes held off
        // (AI._airstrikeAllowedTime), its CAP aimed (FlightDeck threat bearing and radius, AI.UpdateAirStations), its strikes made as the
        // game's AirStrike, its searches and escorts launched, its fighters' attack orders. Without them the game's own carrier and field AI
        // and the 0.24.3 carrier searches and fighters, as before.
        public const string BattleAiAir = "the battle AI's air operations (strikes, searches, CAP, escorts, intercepts)";
        // (0.25, Battle AI overhaul, package D) Its submarines (BattleSession.Submarines, Patches/SubHelmPatch): each boat's battery, depth,
        // own table and own torpedo targets read, its ways and helm (the sprint telegraph as the game's Sprint state sets its own, its way in
        // a contact state instead of the contact's true position), its torpedo shots; and its ASW (BattleSession.Asw): torpedo datums, its
        // decks' ASW aircraft, their launches, dips, sonobuoys and attacks, its hunting groups' active sonars. Without them, the game's own.
        public const string BattleAiSubs = "the battle AI's submarines (ways, helm in contact states, torpedo shots)";
        public const string BattleAiAsw = "the battle AI's ASW (hunts: torpedo datums, helicopters' dips, sonobuoys, attacks, active sonars)";
        // (0.25, Battle AI overhaul, package F) Its carrier ops (BattleSession.Decks, Patches/DeckLaunchPatch): the game's own AEW, CAP,
        // interceptor and patrol launches stopped on its decks, its own launches readied and held on deck (FlightDeck.createLaunchTask,
        // PendingLaunchTask.launchAllowed), its aircraft's fuel to bingo (RangeOnMap), its scouts' stations and ways moved. Without them, the
        // game's own deck logic as in package C.
        public const string BattleAiDecks = "the battle AI's carrier ops (deck plans, alerts, reliefs, scout survival)";
        // Patches/RunwayOutPatch: a field with its runway out refusing launches in a battle.
        public const string CrateredFields = "a cratered field refusing launches in battle";
        // (0.25, Battle AI overhaul, package I) Its damaged ships sent home (BattleSession.Detach): the cripple and its escort out of their
        // group's formation (UnitFormation.SwapLeader first when the cripple leads: its way handed to the next; DetachUnit), a formation of
        // their own (new UnitFormation, AddUnit), their hold triggers disabled; an escort back into its group's (AddUnit). Without them,
        // damaged ships stay with their groups, as before.
        public const string BattleAiDetach = "the battle AI's damaged ships sent home (their formations)";
        // (0.25, Battle AI package L3) A ship at the head of every computer surface group (BattleSession.Leaders, Patches/TakeoffLeaderPatch): the
        // formations' leaders, stations and waypoints, the taskforces' formations. Without them, the game's own (an aircraft may lead ships).
        public const string BattleAiLeaders = "a ship at the head of the computer's surface groups (an aircraft never leading them)";
        // (0.25, Battle AI overhaul, package J) What its commanders read of the world (BattleSession.Commander): the sea state, fog, rain and
        // snow (Environment), the radars its side hears (Vehicle.DetectingSensors, ESM). Without them, fair weather by day and no radar heard:
        // no SEAD, no weather or night habits.
        public const string BattleAiWorld = "the battle AI's weather, night and ESM reads (sea state, fog, rain; radars heard)";
        // ((Package J) The game's own darkness for its commanders (SensorUtils.IsTooDarkForVisualOnlySensors, read
        // before they plan: BattleSession.NightNow). Without it, the sun's altitude by the game's own model (WeatherPicture.MinutesToDark 0).)
        public const string BattleAiNight = "the battle AI's night read (the game's darkness for visual sensors)";
        // (0.25, Battle AI overhaul, package L2) Identification by doctrine (BattleSession.Identify): an AI aircraft given a contact to identify
        // (AI._objectToIdentify, which the game's IdentifyAirContact and IdentifySurfaceContact states go by). Without it, none ordered.
        public const string BattleAiIdentify = "the battle AI's identification of unknown contacts (AI._objectToIdentify)";
        // (0.25, Battle AI package L4) The CAP rules (BattleSession.CapRules, Patches/CapEngagePatch): the game's own target picks of the
        // commanded side's CAP and interceptors filtered (postfixes of AI.ProcessContacts and GetPossibleTargetsList: _objectsToDestroyList,
        // _possibleTargetsWithPriorities), a target let go (_objectToDestroy, CeaseFire, never while evading a missile), wingmen ordered.
        // Without them, the game's own engagements.
        public const string BattleAiCapRules = "the battle AI's CAP rules (no fighter into a known SAM ring, fighters in pairs)";
        // (Package L4) Its north-up formation stations (threat-axis slots, the decoy picket: Station.rotationOverride)
        // kept so through the game's re-tasks (Patches/NorthUpStationPatch: ObjectBase.SetRelativeWaypointTask's rotation, the wheel of
        // UnitFormation.PerformConsequetiveTurn, Station._unitObject). Without them, no threat-axis stations nor decoy pickets.
        public const string BattleAiNorthUp = "the battle AI's north-up formation stations (threat-axis slots, decoy pickets)";
        // (0.25, Battle AI overhaul, package K) Its electronic warfare (BattleSession.Ew, Patches/JammerPatch): its scouts' radars
        // (EnableAllRadars, DisableAllRadars, setEMCON), its jammers (the ECM systems, IsOn, setOrder(Jam, GeoPosition), ceaseOffensiveJam),
        // the strobes on its units (ObjectBase._jamBearings), its strikes held for their jammers and the game's own support strike and
        // jammer AI kept off them (WaitForSupportStrike, AI.UpdateJammerPositioning, AI.UpdateAutoJamming). Without them, none of it.
        public const string BattleAiEw = "the battle AI's electronic warfare (scouts' radars, jammers, strobes)";
        // (0.25, Battle AI overhaul, package L1) Its helm (BattleSession.Helm, Core/BattleAI/FormationHelm): the battle's grid overwritten
        // with the game's own terrain near the units (TerrainUtils.GetRealHeightInMetersAt), a scripted way spliced (ExportWaypoints,
        // ImportWaypoints), a formation drawn in for narrow water (UnitFormation.ChangeStationPosition, Station.StationPosition), a carrier
        // on air operations steered along its way (VesselStates.PerformingAirOps steers by its CourseCommand). Without them, the ways as
        // before package L1 (the keel watch still looking).
        public const string BattleAiHelmPaths = "the battle AI's pathfinding helm (battle grid, routed ways, formations drawn in, carriers on air operations)";
        // (Rework E1) The campaign map's own time steps (Patches/TimeStepPatch, Core/Sim/MapSpeeds), stepped from the one
        // the game keeps while paused. Without them, the game's steps on the map too.
        public const string MapSpeedSteps = "the campaign map's time steps (x1, x5, x10, x30, x100, x300, x1000, x3000)";
        // (Rework SAR) The battle's search and rescue read for the campaign (Battle/BattleSession.Rescue, Patches/
        // RaftRescuePatch): the rafts' spawns watched, each pick-up and the rafts adrift read. Without them, no rescue is credited.
        public const string Rescue = "the battle's search and rescue credited to the campaign (rafts picked up, prisoners, commanders captured)";
        // ((Custom weapons, CS-rules R1, R2) The game's campaign rule for the weapons a launcher may take, their packing and its slot limits
        // (Units/UnitCatalog.Stores); without them, a ship's pools hold her standard weapons only. And the game's value of a round and of a
        // ship's air hosting; without them, a round's value by its supply class (Core/Data/StoreLayout.FallbackValue) and no air hosting.)
        public const string StoresAllowed = "custom weapons: the weapons the game allows in a ship's magazines and launchers";
        public const string StoresPrices = "custom weapons: the game's own value of a round and of a ship's air hosting";
        // ((Custom weapons, prices as the game's, P1, P5, P6) The game's cost of each named fit, its split of a fit's cost by weapon, and its premium on
        // weapons not yet in full production; without them, every fit at the class's price, every weapon at the class's own multiplier, no premium.)
        public const string StoresLoadoutCosts = "custom weapons: the game's cost of each named fit of a ship";
        public const string StoresCostShares = "custom weapons: the game's split of a ship's cost by weapon";
        public const string StoresPremium = "custom weapons: the game's premium on weapons not yet in full production";
        // (Allied battle AI, package 1) A third side in a battle, allied to the player (Battle/MissionWriter.WriteSides, Battle/
        // BattleSession.Sides): the game's named sides, their relations and shared sensor pictures (game 0.9), and its taskforces found
        // by name. Without them no allied side is written: the units of ours under other commanders are the player's, as before.
        public const string AlliedSide = "an allied side in battle (the units of ours under other commanders as a third side of the game)";
        // (Allied battle AI, package 3) The player's requests to the allies in the battle map's right-click menu (Patches/AllyRequestsPatch,
        // Battle/BattleSession.Requests), and Hold back's weapons tight on the allies' ships.
        public const string AllyRequests = "the player's requests to the allies in the battle map's right-click menu";
        public const string AllyWeaponsTight = "the allies' ships held weapons tight on the player's Hold back";
        // (Allied battle AI, package 4) Whose kills the game credits to the allies and whose to the player's own taskforce (Battle/BattleSession.Credit,
        // Patches/AlliedKillPatch), for his awards. Without it every kill is shared by the rounds fired, as before.
        public const string AlliedKills = "the allies' kills told from the player's in battle (for his medals and service record)";

        private static readonly Fact[] Facts =
        {
            // ((Allied battle AI, package 4) The game's own kill credit: a unit's damage by side, read as it is flagged destroyed, and the hit
            // that brings an aircraft down (the game's ObjectBase, ObjectBaseInfo and Blastzone, game 0.9.3).)
            Method("ObjectBase", "setDestroyedFlag", AlliedKills), Property("ObjectBase", "Info", AlliedKills), Field("ObjectBaseInfo", "_damageByTaskforce", AlliedKills),
            Method("Blastzone", "OnHitUnit", AlliedKills), Field("Blastzone", "_taskforce", AlliedKills), Field("ObjectBase", "_externalDestructionNotified", AlliedKills),
            Property("ObjectBase", "IsAirUnit", AlliedKills), Field("ObjectBase", "_campaignTag", AlliedKills),
            // (And an aircraft brought down by a gun's round or a CIWS mount (the game's Projectile,
            // WeaponSystemCIWS and BaseSystem).)
            Method("Projectile", "ProcessCollision", AlliedKills), Field("Projectile", "_taskforce", AlliedKills),
            Method("WeaponSystemCIWS", "InterceptAirTarget", AlliedKills), Field("WeaponSystemCIWS", "_baseObject", AlliedKills),
            // (An aircraft with no campaign tag counted by its home deck and its type.)
            Field("ObjectBase", "_homeBase", AlliedKills), Field("ObjectBase", "_obp", AlliedKills), Field("ObjectBaseParameters", "_objectIniName", AlliedKills),
            // (Allied battle AI, package 1: what the mission's [Sides], [Relations] and [SensorSharing] are read by, and the lookup by name; game 0.9.3.)
            Method("TaskforceManager", "FindByName", AlliedSide), Property("TaskforceManager", "Relations", AlliedSide),
            Method("SideRelations", "LoadFromIni", AlliedSide), Method("SideRelations", "GetSensorSharing", AlliedSide),
            Property("SceneCreator", "IsLegacySides", AlliedSide),
            // ((Allied battle AI, package 2) The game's relation between two sides: who is hostile to the allied taskforce (BattleSession.Sides:
            // Foe, the engage guard MayEngage). Asked only in a battle with an allied side; the game's Taskforce, game 0.9.3.)
            Method("Taskforce", "RelationshipTo", AlliedSide),
            // ((Allied battle AI, package 2) A missile's seeker and reach, for the radius the allies' anti-ship
            // fire keeps clear of the player's units (BattleSession.Sides: AntiShipClearNm, SeekerOnNm; its switch-on distance,
            // _terminalApproachDistMiles, is the salvos' own fact; a launcher-guided round's earlier switch-on by its mid-course
            // correction and guidance; AllowsLauncherGuidance, a property of the nested MidCourseCorrection, is read in the same try).
            // The game's AmmunitionParameters, game 0.9.3.)
            Field("AmmunitionParameters", "_seekerActiveRange", AlliedSide), Field("AmmunitionParameters", "_seekerPassiveRange", AlliedSide),
            Field("AmmunitionParameters", "_maxLaunchRangeInMiles", AlliedSide),
            Field("AmmunitionParameters", "_midCourseCorrection", AlliedSide), Field("AmmunitionParameters", "_guidanceType", AlliedSide),
            // ((Allied battle AI, package 2) Every allied object's rounds aboard, for its single shots kept clear
            // (BattleSession.Salvo: ShotsClearSweep; the game's ObjectBase, game 0.9.3), with the members the salvo hold reads already.)
            Property("ObjectBase", "AmmunitionAmountDictionary", AlliedSide), Field("ObjectsManager", "_listOfAllUnits", AlliedSide),
            Field("ObjectsManager", "_listOfAllAircraftObjects", AlliedSide), Method("ObjectBase", "getAmmunitionByName", AlliedSide),
            Field("Ammunition", "_ap", AlliedSide), Field("AmmunitionParameters", "_type", AlliedSide), Field("AmmunitionParameters", "_targetType", AlliedSide),
            // ((Self-defence) An allied unit's attackers: the weapons whose target it is and their launchers, and
            // its own sight of them (BattleSession.Salvo: NoteAttackers; the game's ObjectBase, GameMain.addIncomingWeapon, game 0.9.3).)
            Field("ObjectBase", "_incomingWeapons", AlliedSide), Field("WeaponBase", "_launchPlatform", AlliedSide), Field("Missile", "_ap", AlliedSide),
            Method("ObjectBase", "HasObservedIdentifiedInboundWeapon", AlliedSide), Method("ObjectBase", "isSubmerged", AlliedSide),
            // ((Allied battle AI, package 3) The map unit's right-click menu the allies' rows are added to, its track and unit, the menu
            // item made with a plain label, a command and a tick (the game's MapUnitViewModel, Vehicle
            // and ContextMenuItem, game 0.9.3); a ship's weapon status (the game's ObjectBase).)
            Need("MapUnitViewModel.GetContextMenuItems", AllyRequests, false, () => AccessTools.Method(typeof(SeapowerUI.MapUnitViewModel), "GetContextMenuItems")),
            Need("MapUnitViewModel.Unit", AllyRequests, false, () => AccessTools.Property(typeof(SeapowerUI.MapUnitViewModel), "Unit")),
            Property("Vehicle", "BaseObject", AllyRequests), Property("Vehicle", "Id", AllyRequests),
            // (The attack row by the player's own track: his table's relation to it and the symbol drawn for it
            // (the game's Vehicle).)
            Method("Vehicle", "CurrentRelationship", AllyRequests), Method("Vehicle", "GetMapType", AllyRequests),
            Need("ContextMenuItem.Label", AllyRequests, false, () => AccessTools.Property(typeof(ContextMenuItem), "Label")),
            Need("ContextMenuItem.IsChecked", AllyRequests, false, () => AccessTools.Property(typeof(ContextMenuItem), "IsChecked")),
            Field("ObjectBase", "_campaignTag", AllyRequests),
            Field("ObjectBase", "_weaponStatus", AllyWeaponsTight), Method("ObjectBase", "SetWeaponStatus", AllyWeaponsTight),
            // (Custom weapons: every game member Units/UnitCatalog.Stores calls, game 0.8.7.)
            Method("UnitMetadataProvider", "GetCampaignCompatibleAmmo", StoresAllowed), Method("UnitMetadataProvider", "GetLauncherCompatibleAmmoDensity", StoresAllowed),
            Method("UnitMetadataProvider", "GetLauncherTargetSlotLimit", StoresAllowed), Property("UnitMetadataProvider", "AmmunitionData", StoresAllowed),
            Field("AmmunitionSimpleParameters", "_targetType", StoresAllowed),
            Method("PointValueAmmoPricer", "GetPerRoundValue", StoresPrices), Method("PointValueRoleScorers", "ScoreAirHosting", StoresPrices),
            Field("PointValueTuning", "Scale", StoresPrices), Field("PointValueTuning", "ShipCostMult", StoresPrices), Field("PointValueTuning", "SubCostMult", StoresPrices),
            Field("SimpleObjectParameters", "_taskForceLoadoutCosts", StoresLoadoutCosts), Field("SimpleObjectParameters", "_taskForceAmmoCostShares", StoresCostShares),
            Method("UnitMetadataProvider", "IsAmmoPreIocAtYear", StoresPremium), Method("UnitMetadataProvider", "IsAmmoScarceAtYear", StoresPremium),
            // (Rework SAR: every member BattleSession.Rescue and Patches/RaftRescuePatch use, game 0.8.7.)
            Method("ObjectBase", "CheckForRaftPickUp", Rescue), Field("ObjectBase", "_raftPickUpTime", Rescue), Property("ObjectBase", "RaftPickUpAllowed", Rescue),
            Field("ObjectBase", "_campaignTag", Rescue), Field("ObjectBase", "_homeBase", Rescue), Field("ObjectBase", "_velocityInKnots", Rescue),
            Property("ObjectBase", "_geoPosition", Rescue), Property("ObjectBase", "Compartments", Rescue), Field("Compartments", "_isSinking", Rescue),
            Field("Taskforce", "_survivorsResqued", Rescue), Field("ObjectsManager", "_listOfAllRafts", Rescue), Field("ObjectsManager", "_listOfAllWeapons", Rescue),
            Field("ObjectsManager", "_listOfAllUnits", Rescue), Method("ObjectsManager", "createShip", Rescue), Method("Compartments", "SpawnSingleLifeRaft", Rescue),
            Field("Compartments", "_baseObject", Rescue), Method("Bomb", "SpawnLifeRaft", Rescue), Field("WeaponBase", "_launchPlatform", Rescue),
            Property("ObjectBaseParameters", "CurrentTransportedOnBoard", Rescue), Field("ObjectBaseParameters", "_objectIniName", Rescue),
            Field("WeaponBase", "_ap", Rescue), Field("AmmunitionParameters", "_subType", Rescue), Field("Globals", "_enemyTaskforce", Rescue),
            // (Rework E1: GameTime's step list and its index, read by Patches/TimeStepPatch; game 0.8.7.)
            Field("GameTime", "_currentTimeScaleIndex", MapSpeedSteps), Field("GameTime", "_timeScaleValues", MapSpeedSteps),
            // (Package K: every member BattleSession.Ew and Patches/JammerPatch use, game 0.8.5.)
            Field("ObjectBase", "_jamBearings", BattleAiEw), Method("ObjectBase", "EnableAllRadars", BattleAiEw), Method("ObjectBase", "DisableAllRadars", BattleAiEw),
            Method("ObjectBase", "setEMCON", BattleAiEw), Property("ObjectBase", "IsAirSearchRadarsOn", BattleAiEw), Property("ObjectBase", "IsSurfaceSearchRadarsOn", BattleAiEw),
            Field("ObjectBase", "_obp", BattleAiEw), Field("ObjectBaseParameters", "_ecmSystems", BattleAiEw), Field("ObjectBaseParameters", "_airSearchRadars", BattleAiEw),
            Field("ObjectBaseParameters", "_surfaceSearchRadars", BattleAiEw), Field("SensorSystemECM", "_ecm", BattleAiEw), Field("ECM", "_ep", BattleAiEw),
            Field("ECMParameters", "_type", BattleAiEw), Method("ECM", "ceaseOffensiveJam", BattleAiEw), Property("SensorSystem", "IsOn", BattleAiEw),
            Property("SensorSystem", "Inoperable", BattleAiEw), Method("SensorSystem", "Disable", BattleAiEw), Method("ObjectBase", "HasRole", BattleAiEw),
            Need("ObjectBase.setOrder(Type, GeoPosition, bool)", BattleAiEw, false,
                 () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(GeoPosition), typeof(bool) })),
            Need("AirStrikeStates.WaitForSupportStrike.onUpdate", BattleAiEw, false, () => AccessTools.Method(typeof(AirStrikeStates.WaitForSupportStrike), "onUpdate")),
            Need("AirStrikeStates.WaitForSupportStrike.CreateSupportAirStrike", BattleAiEw, false,
                 () => AccessTools.Method(typeof(AirStrikeStates.WaitForSupportStrike), "CreateSupportAirStrike")),
            Need("AirStrikeStates.PreparationStateBase._airStrike", BattleAiEw, false, () => AccessTools.Field(typeof(AirStrikeStates.PreparationStateBase), "_airStrike")),
            Method("AI", "UpdateJammerPositioning", BattleAiEw), Method("AI", "UpdateAutoJamming", BattleAiEw),
            Field("AI", "_baseObject", BattleAiEw), Property("ObjectBase", "Emcon", BattleAiEw),
            // (Package L1: the members BattleSession.Helm uses beyond the helm's own (BattleAiHelm), game 0.8.6.)
            Method("TerrainUtils", "GetRealHeightInMetersAt", BattleAiHelmPaths), Method("ObjectBase", "ExportWaypoints", BattleAiHelmPaths),
            Method("ObjectBase", "ImportWaypoints", BattleAiHelmPaths), Field("WaypointData", "wpName", BattleAiHelmPaths),
            Property("UnitFormation", "LeaderStation", BattleAiHelmPaths), Property("UnitFormation", "Stations", BattleAiHelmPaths),
            Property("Station", "UnitObject", BattleAiHelmPaths), Property("Station", "StationPosition", BattleAiHelmPaths),
            Property("Station", "UnitActsIndependently", BattleAiHelmPaths), Property("ObjectBase", "Formation", BattleAiHelmPaths),
            Property("ObjectBase", "IsFormationLeader", BattleAiHelmPaths), Property("ObjectBase", "IsFormationWingman", BattleAiHelmPaths),
            Property("ObjectBase", "FollowingFormation", BattleAiHelmPaths), Field("ObjectBase", "_performingAirOps", BattleAiHelmPaths),
            Field("ObjectBase", "_userRoot", BattleAiHelmPaths), Field("ObjectBase", "_velocityInKnots", BattleAiHelmPaths),
            Property("ObjectBase", "WaypointTolerance", BattleAiHelmPaths),
            Need("UnitFormation.ChangeStationPosition(Station, Vector3, bool)", BattleAiHelmPaths, false,
                 () => AccessTools.Method(typeof(UnitFormation), "ChangeStationPosition", new[] { typeof(Station), typeof(UnityEngine.Vector3), typeof(bool) })),
            Need("VesselStates.PerformingAirOps", BattleAiHelmPaths, false, () => GameTypes.ByName("VesselStates.PerformingAirOps")),
            Need("MissionDebriefViewModel._exitInProgress", "battle results", true, () => AccessTools.Field(typeof(MissionDebriefViewModel), "_exitInProgress")),
            Need("MissionDebriefViewModel._restartMission", "battle results", true, () => AccessTools.Field(typeof(MissionDebriefViewModel), "_restartMission")),
            Need("MissionDebriefViewModel.ConfirmExitVisible", "battle results", true, () => AccessTools.Property(typeof(MissionDebriefViewModel), "ConfirmExitVisible")),
            Need("ObjectBase._campaignTag", "battle results", true, () => AccessTools.Field(typeof(ObjectBase), "_campaignTag")),
            Need("MapPanel.ParentMapProperty", "the campaign map's overlays", false, () => AccessTools.Field(typeof(MapPanel), "ParentMapProperty")),
            Need("CampaignMapViewModel.InitialiseMissionCommand", "double-clicking a group", false, () => AccessTools.Property(typeof(CampaignMapViewModel), nameof(CampaignMapViewModel.InitialiseMissionCommand))?.GetSetMethod(true)),
            Need("PauseMenuViewModel.NotifyPropertyChanged", "the pause menu's Save & Exit", false, () => AccessTools.Method(typeof(PauseMenuViewModel), "NotifyPropertyChanged", new[] { typeof(string) })),
            Need("PauseMenuButton.contentKey", "the battle pause menu's Load hidden", false, () => AccessTools.Field(typeof(PauseMenuButton), "contentKey")),
            Need("MessageBoxViewModel", Prompt, false, () => MessageBox),
            // (The others set through Traverse, which does nothing when a member is missing.)
            Box("AcknowledgeCommand"), Box("CancelCommandLabel"), Box("Header"), Box("Message"), Box("MessageBoxType"), Box("AcknowledgeCommandLabel"), Box("CancelCommand"),
            Need("BaseSystem.SetCurrentDamageType", "damage carried into battle", false, () => AccessTools.Method(typeof(BaseSystem), "SetCurrentDamageType")),
            Need("EncyclopedicDataManager", "unit pictures", false, () => GameTypes.ByName("SeaPower.EncyclopedicDataManager")),
            // ((1.0.1 rq-encyc) The reference's lists, read by name (Kit/UnitReference): a unit's page, and a weapon's from the Stores editor's (i).)
            Property("EncyclopedicDataManager", "MuseumObjectEntries", "the game's unit reference"), Property("EncyclopedicDataManager", "WeaponMuseumEntries", "the weapons' reference (i)"),
            // (0.22) What the battle's readbacks are compiled against (BattleSession), by name (a
            // type looked up only as its fact is: one gone mustn't take this table down with it).
            Field("FlightDeck", "_vehiclesOnBoard", AirWings), Property("FlightDeck", "FlightDeckTasks", AirWings),
            Field("FlightDeck", "_flightDeckTasksToAdd", AirWings), Field("FlightDeck", "_currentAmmo", AirWings),
            Field("FlightDeck", "_accountableAmmunition", AirWings),
            Field("PendingLaunchTask", "_launchCount", AirWings), Property("PendingLaunchTask", "LaunchCount", AirWings),
            Field("PendingLaunchTask", "_loadoutIndex", AirWings), Property("FlightDeckTask", "VehicleType", AirWings),
            Property("FlightDeckTask", "Vehicle", AirWings), Field("VehicleTypeOnBoard", "_loadouts", AirWings),
            Field("VehicleTypeOnBoard", "_fileName", AirWings), Property("VehicleTypeOnBoard", "Numbers", AirWings),
            Field("CoolDownTask", "iniRef", AirWings), Field("Loadout", "_ammoPoints", AirWings),
            Field("Loadout", "_accountableAmmunition", AirWings), Field("ObjectBase", "_homeBase", AirWings),
            Field("ObjectBase", "_spawnTime", AirWings),
            Property("ObjectBase", "RangeInKm", Fuel), Field("ObjectBaseParameters", "_maxRangeInKm", Fuel),
            Method("Aircraft", "UpdateFuelConsumption", Fuel),
            Property("ObjectBase", "RangeInKm", Bingo), Field("Aircraft", "_isInFlight", Bingo), Method("ObjectBase", "Disable", Bingo),
            Method("UnitFormation", "DetachUnit", Bingo), Property("WeaponBase", "CurrentIntendedTargetObject", Bingo),
            Field("ObjectBase", "_velocityInKnots", BingoDry), Property("GameTime", "TimeCompression", BingoDry),
            Method("TerrainUtils", "GetRealHeightInMetersAt", Ashore), Method("TerrainUtils", "GetHeightAt", Ashore),
            Method("ObjectBase", "SetTeleportProtection", Ashore), Field("LandUnit", "_groundOffset", Ashore),
            Method("ObjectBase", "Disable", Ashore), Method("Utils", "longLatToLocalV3", Ashore),
            Method("TerrainUtils", "GetRealHeightInMetersAt", Afloat), Method("ObjectBase", "SetTeleportProtection", Afloat),
            Method("Utils", "longLatToLocalV3", Afloat),
            Property("WeaponBase", "CurrentIntendedTargetObject", InFlight),
            Property("SceneCreator", "IsLoadingDone", LoadDone),
            Method("ObjectBase", "GetMapVehicle", Contacts), Property("Vehicle", "Identified", Contacts),
            // (0.23, B2c: the same read, both sides' tables, a track gone stale, and the weapons going for each unit.)
            Property("Vehicle", "IsDormant", Contacts), Property("WeaponBase", "CurrentIntendedTargetObject", Contacts),
            Property("WeaponBase", "CurrentTarget", Contacts),
            // (0.23: the sightings watcher reads the player's table at each look.)
            Field("Globals", "_playerTaskforce", Contacts),
            Field("Aircraft", "_isInFlight", Flying),
            Field("ObjectBase", "_homeBase", Airborne),
            // (0.23, B1a: BattleSession.SendHome and Patches/ReturnToBasePatch.)
            Property("ObjectBase", "CurrentOrder", ReturnToBase), Property("Order", "OrderType", ReturnToBase),
            Need("ObjectBase.setOrder", ReturnToBase, false, () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(ObjectBase), typeof(bool) })),
            Method("ObjectBase", "GetAllWaypointsNames", ReturnToBase), Method("ObjectBase", "RemoveWaypoints", ReturnToBase),
            Method("ObjectBase", "setWaypointTask", ReturnToBase), Property("ObjectBase", "StateMachine", ReturnToBase),
            Property("StateMachine", "CurrentState", ReturnToBase), Property("ObjectBase", "Formation", ReturnToBase),
            Property("ObjectBase", "IsFormationLeader", ReturnToBase), Property("ObjectBase", "IsFormationWingman", ReturnToBase),
            Property("ObjectBase", "FollowingFormation", ReturnToBase), Property("ObjectBase", "AcceptsOrdersFromPlayer", ReturnToBase),
            Field("ObjectBase", "_homeBase", ReturnToBase), Field("Aircraft", "_isInFlight", ReturnToBase),
            Property("UnitFormation", "LeaderStation", ReturnToBase), Property("UnitFormation", "Stations", ReturnToBase),
            Method("UnitFormation", "DetachUnit", ReturnToBase), Property("Station", "UnitObject", ReturnToBase),
            Need("AircraftStates.ReturnToBase", ReturnToBase, false, () => GameTypes.ByName("AircraftStates.ReturnToBase")),
            Need("ObjectBaseViewModel.GetContextMenuItems", ReturnToBaseMenus, false, () => AccessTools.Method(typeof(ObjectBaseViewModel), "GetContextMenuItems")),
            Need("ObjectBaseViewModel._objectBase", ReturnToBaseMenus, false, () => AccessTools.Field(typeof(ObjectBaseViewModel), "_objectBase")),
            Method("UnitFormation", "GetContextMenuItems", ReturnToBaseMenus),
            Need("ContextMenuItem.Label", ReturnToBaseMenus, false, () => AccessTools.Property(typeof(ContextMenuItem), "Label")),
            Need("ContextMenuItem.Items", ReturnToBaseMenus, false, () => AccessTools.Property(typeof(ContextMenuItem), "Items")),
            Need("ContextMenuItem.Command", ReturnToBaseMenus, false, () => AccessTools.Property(typeof(ContextMenuItem), "Command")),
            Need("LanguageResourceHandler.getText", ReturnToBaseMenus, false,
                 () => AccessTools.Method(typeof(LanguageResourceHandler), "getText", new[] { typeof(string), typeof(string), typeof(bool), typeof(bool) })),
            Need("AircraftStates.ReturnToBase.onEnter", ReturnToBaseGame, false, () => GameTypes.ByName("AircraftStates.ReturnToBase") is Type t ? AccessTools.Method(t, "onEnter") : null),
            Need("AircraftStates.StateTemplate._aircraft", ReturnToBaseGame, false, () => GameTypes.ByName("AircraftStates.StateTemplate") is Type t ? AccessTools.Field(t, "_aircraft") : null),
            Need("AircraftStates.Winchester", ReturnToBaseGame, false, () => GameTypes.ByName("AircraftStates.Winchester")),
            // (The player's attack calling one sent home off.)
            Need("AttackTask.OnExecute", ReturnToBaseAttack, false, () => GameTypes.ByName("SeaPower.AttackTask") is Type t ? AccessTools.Method(t, "OnExecute", Type.EmptyTypes) : null),
            Field("ExtActionTask", "_baseObject", ReturnToBaseAttack),
            // (0.23: the AI's strikes home once done.)
            Method("WeaponSystem", "getOnWeaponAmmunition", StrikeHome), Field("WeaponSystem", "_loadedAmmunitionCount", StrikeHome),
            Field("WeaponMagazineSystem", "_ammunitionList", StrikeHome), Field("WeaponMagazineSystem", "_isCampaignMagazine", StrikeHome),
            Field("Aircraft", "_isInFlight", StrikeHome),
            Need("Utils.openVirtualIniFile", MergedWeapons, false,
                 () => AccessTools.Method(typeof(SeaPower.Utils), "openVirtualIniFile", new[] { typeof(string), typeof(string), typeof(string), typeof(bool) })),
            // (0.23: airbases in battles.)
            Field("FlightDeck", "_campaignUnitsOnBoard", Fields),
            Need("FlightDeck.CampaignUnitOnBoard.CampaignTag", Fields, false, () => AccessTools.Field(typeof(FlightDeck.CampaignUnitOnBoard), "CampaignTag")),
            Field("ObjectBase", "_homeBase", Fields), Field("ObjectBase", "_childAircraft", Fields), Field("ObjectBase", "_hasControl", Fields),
            Method("ObjectBase", "Rebase", Fields), Method("ObjectBase", "CanAcceptAircraft", Fields), Method("ObjectBase", "SearchForHomeBase", Fields),
            Field("Taskforce", "_taskforceUnits", Fields), Property("BaseSystem", "Inoperable", Fields),
            Property("ObjectBase", "CurrentOrder", Fields), Property("Order", "OrderType", Fields), Property("Order", "TargetUnit", Fields),
            Need("ObjectBase.setOrder", Fields, false, () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(ObjectBase), typeof(bool) })),
            Method("ObjectBase", "RemoveWaypoints", Fields), Field("Aircraft", "_isInFlight", Fields),
            Field("LandUnit", "_landUnitOverallDamage", Fields), Field("ObjectBase", "_totalDamagePoints", Fields),
            Field("ObjectBaseParameters", "_loadoutVariant", Fields), Field("ObjectBaseParameters", "_flightDeck", Fields),
            Property("ObjectBase", "StateMachine", Fields), Property("StateMachine", "CurrentStateName", Fields),
            Method("StateMachine", "SetStateByName", Fields), Property("ObjectBase", "IsControllable", Fields),
            Field("ObjectBase", "_flightDeckState", Fields), Field("ObjectBaseParameters", "_maxRangeInKm", Fields),
            // (0.23: the launcher of each weapon in flight.)
            Field("WeaponBase", "_launchPlatform", HoldingOff),
            // (0.23: the charges' triggers fired, and whom they sent.)
            Field("MissionManager", "_triggers", Charges), Field("Trigger", "_completed", Charges), Property("Trigger", "Name", Charges),
            Field("Trigger", "_actionUnits", Charges),
            // ((Rework G8) A SEAL insertion's hold: the mission's triggers read by name and one let go.)
            Field("MissionManager", "_triggers", SealHold), Field("Trigger", "_completed", SealHold), Property("Trigger", "Name", SealHold), Property("Trigger", "Disabled", SealHold),
            Field("Trigger", "_actionPositionRelativeToObject", SealHold), Method("GeoPosition", "UnityDistance", SealHold),
            // ((1.0.1) The raft put in astern of the boat, and watched to the beach.)
            Field("Trigger", "_actionRelativePositionNM", SealHold), Field("Trigger", "_actionUnits", SealHold),
            // (0.23: the ways re-routed as their triggers fire, and where the enemy's table has our ships.)
            Method("Trigger", "TryActionTrigger", Reroutes), Property("Trigger", "Name", Reroutes), Field("Trigger", "_section", Reroutes),
            Field("Trigger", "_actionUnits", Reroutes), Field("ObjectBase", "_userRoot", Reroutes), Method("ObjectBase", "RemoveWaypoints", Reroutes),
            Method("ObjectBase", "SetWaypointTask", Reroutes), Field("WaypointData", "_geoposition", Reroutes),
            Field("WaypointData", "_setTelegraph", Reroutes), Field("WaypointData", "_allowFormationManeuver", Reroutes), Field("WaypointData", "_heightState", Reroutes),
            Method("ObjectBase", "GetMapVehicle", Reroutes), Property("Vehicle", "IsDormant", Reroutes), Property("Vehicle", "Position", Reroutes),
            // (0.23: the keel watch's look at each ship, its waypoints given again or a course held, and our merchants' scatters.)
            Property("ObjectBase", "CourseCommand", Keels), Property("ObjectBase", "CommandPosition", Keels), Field("ObjectBase", "_velocityInKnots", Keels),
            Field("ObjectBase", "_performingAirOps", Keels), Field("ObjectBase", "_playerCommandOverride", Keels),
            Property("ObjectBase", "FollowingFormation", Keels), Property("ObjectBase", "IsFormationWingman", Keels),
            Field("ObjectBase", "_userRoot", Keels), Field("UserRootNode", "TaskViewModels", Keels), Property("ObjectBase", "StateMachine", Keels),
            Property("StateMachine", "CurrentState", Keels),
            Need("VesselStates.ClearBafflesTurningBack", Keels, false, () => GameTypes.ByName("VesselStates.ClearBafflesTurningBack")),
            Property("VisualActionTask", "WaypointPosition", Keels), Method("ObjectBase", "GetCurrentActiveWaypointName", Keels),
            Method("ObjectBase", "GetLastWaypoint", Keels), Method("ObjectBase", "ExportWaypoints", Keels), Method("ObjectBase", "ImportWaypoints", Keels),
            Method("ObjectBase", "RemoveWaypoints", Keels), Method("ObjectBase", "SetWaypointTask", Keels), Field("WaypointData", "_geoposition", Keels),
            Field("WaypointData", "_allowFormationManeuver", Keels), Field("WaypointData", "wpName", Keels), Property("SetCourse", "Course", Keels),
            Field("MissionManager", "_triggers", Keels), Field("Trigger", "_completed", Keels), Property("Trigger", "Name", Keels),
            Field("Trigger", "_actionUnits", Keels),
            // (0.23: the evasion states patched and their unit, its rudder and telegraph, and the game's sea floor.)
            Evading("VesselStates.TorpedoEvasion", "_vessel"), Evading("SubmarineStates.TorpedoEvasion", "_submarine"),
            Method("Vessel", "getSetRudderAngle", Evasion), Method("Submarine", "getSetRudderAngle", Evasion),
            Method("ObjectBase", "setRudderAngle", Evasion), Method("ObjectBase", "setTelegraph", Evasion), Method("ObjectBase", "getTelegraph", Evasion),
            Method("TerrainUtils", "GetRealHeightInMetersAt", Evasion),
            // (0.23: the AI's dip timer, its helicopters' sonars and their cables, and the game's own raise.)
            Field("ObjectsManager", "_listOfAllAircraftObjects", Dips), Field("Helicopter", "_isInFlight", Dips), Property("ObjectBase", "HasControl", Dips),
            Property("ObjectBase", "IsPlayerObject", Dips), Property("ObjectBase", "_taskforce", Dips), Field("ObjectBase", "_ai", Dips),
            Field("AI", "_turnOffTowedSonarsTime", Dips), Field("ObjectBase", "_obp", Dips), Field("ObjectBaseParameters", "_towedSonarSystems", Dips),
            Field("SensorSystem", "_isDippingSonar", Dips), Field("SensorSystem", "_wasSetOn", Dips), Field("SensorSystem", "_parentTowedSystem", Dips),
            Property("BaseSystem", "Inoperable", Dips), Property("BaseSystem", "IsOn", Dips), Field("TowedSystem", "_isClipOnArray", Dips),
            Method("ObjectBase", "RetractTowedSonars", Dips),
            Property("ObjectBase", "UniqueID", Dips),
            // (0.24.3: a pair launched from a deck with its waypoints, a fighter ordered to attack, as the player's attack does.)
            Need("ObjectBase.FlightDeckLaunchUnit(file, LaunchTaskParameters)", CarrierAir, false,
                 () => AccessTools.Method(typeof(ObjectBase), "FlightDeckLaunchUnit", new[] { typeof(string), typeof(LaunchTaskParameters), typeof(string), typeof(bool), typeof(string) })),
            Field("LaunchTaskParameters", "_waypoints", CarrierAir), Field("FlightDeckTask", "_ltp", CarrierAir), Property("FlightDeckTask", "Vehicle", CarrierAir),
            Field("FlightDeck", "_vehiclesOnBoard", CarrierAir), Field("FlightDeck", "_flightDeckTasksToAdd", CarrierAir), Property("FlightDeck", "FlightDeckTasks", CarrierAir),
            Field("VehicleTypeOnBoard", "_fileName", CarrierAir), Field("VehicleTypeOnBoard", "_type", CarrierAir), Field("VehicleTypeOnBoard", "_objectType", CarrierAir),
            Property("VehicleTypeOnBoard", "Numbers", CarrierAir), Field("ObjectBase", "_ai", CarrierAir), Field("AI", "_objectToDestroy", CarrierAir),
            Field("ObjectBase", "_selectedAmmunitionForEngage", CarrierAir), Method("ObjectBase", "GetDefaultAmmunitionForEngage", CarrierAir),
            Method("ObjectBase", "CeaseFire", CarrierAir), Field("ObjectBase", "_currentEngageTasks", CarrierAir), Property("Order", "TargetUnit", CarrierAir),
            Property("Order", "OrderType", CarrierAir), Property("ObjectBase", "Aligning", CarrierAir),
            Need("ObjectBase.setOrder", CarrierAir, false, () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(ObjectBase), typeof(bool) })),
            Method("ObjectBase", "GetMapVehicle", CarrierAir), Property("Vehicle", "Identified", CarrierAir),
            Property("Vehicle", "IsDormant", CarrierAir), Field("ObjectBase", "_homeBase", CarrierAir), Field("Aircraft", "_isInFlight", CarrierAir),
            Field("ObjectBase", "_flightDeckState", CarrierAir), Property("ObjectBase", "CurrentOrder", CarrierAir), Property("ObjectBase", "StateMachine", CarrierAir),
            Property("StateMachine", "CurrentStateName", CarrierAir), Field("Globals", "_playerTaskforce", CarrierAir),
            // (0.24.3: an aircraft inside its missiles' minimum range sent out by a waypoint of its own.)
            Method("ObjectBase", "setWaypointTask", StandOff), Method("ObjectBase", "RemoveWaypoints", StandOff), Method("ObjectBase", "GetAllWaypointsNames", StandOff),
            Property("ObjectBase", "_geoPosition", StandOff), Field("ObjectBase", "_type", StandOff), Field("Aircraft", "_isInFlight", StandOff), Field("ObjectBase", "_flightDeckState", StandOff),
            Property("ObjectBase", "CurrentOrder", StandOff), Property("ObjectBase", "StateMachine", StandOff), Property("StateMachine", "CurrentStateName", StandOff),
            // (0.25, after the carrier air test: the taskforce's voice patched, its unit lists and their nations.)
            Property("Taskforce", "VoiceoverNation", Voices), Field("Taskforce", "_taskforceLandUnits", Voices), Field("Taskforce", "_taskforceVessels", Voices),
            Field("Taskforce", "_taskforceSubmarines", Voices), Field("Taskforce", "_taskforceAircraft", Voices), Field("Taskforce", "_taskforceHelicopters", Voices),
            Method("ObjectBase", "getNation", Voices),
            // (0.25, battle fixes item 1: a submarine's spawn speed, from its telegraph's table.)
            Property("Submarine", "SP", SubmarineStart), Field("SubmarineParameters", "_telegraphVelocities", SubmarineStart),
            Field("SubmarineParameters", "_surfaceCoefficient", SubmarineStart), Field("Submarine", "_telegraph", SubmarineStart),
            Property("Submarine", "IsSubmerged", SubmarineStart), Field("ObjectBase", "_velocityInKnots", SubmarineStart),
            Field("ObjectBase", "_velocityInUnity", SubmarineStart),
            // (0.25, battle fixes item 1: the formation's update and ASW assignment patched, its stations, the escort's hunt and the
            // states it is in, the baffles-clearing turn patched and its unit.)
            Method("UnitFormation", "OnUpdate", Convoys), Method("UnitFormation", "CheckASWAssignment", Convoys), Property("UnitFormation", "Stations", Convoys),
            Property("UnitFormation", "LeaderStation", Convoys), Method("UnitFormation", "GetStationForUnit", Convoys),
            Need("UnitFormation.ChangeStationPosition(Station, Vector3, bool)", Convoys, false,
                 () => AccessTools.Method(typeof(UnitFormation), "ChangeStationPosition", new[] { typeof(Station), typeof(UnityEngine.Vector3), typeof(bool) })),
            Method("UnitFormation", "ReturnToFormation", Convoys), Field("UnitFormation", "_taskforce", Convoys), Field("UnitFormation", "_isDisbanded", Convoys),
            Property("Station", "StationPosition", Convoys), Property("Station", "UnitObject", Convoys), Property("Station", "UnitActsIndependently", Convoys),
            // ((Battle AI package H) The threat-axis stations' rotation guard: BattleSession.Stations.Movable.)
            Field("Station", "rotationOverride", Convoys), Property("UnitFormation", "RotateStationsAroundLeader", Convoys),
            Property("Station", "GeoPosition", Convoys), Property("ObjectBase", "Formation", Convoys), Property("ObjectBase", "CourseCommand", Convoys),
            Property("ObjectBase", "CommandPosition", Convoys), Property("ObjectBase", "StateMachine", Convoys), Property("StateMachine", "CurrentState", Convoys),
            Field("ObjectBase", "_ai", Convoys), Method("ObjectBase", "HasWaypoints", Convoys), Method("ObjectBase", "SetSpeedCommand", Convoys),
            Field("ObjectBase", "_performingFormationTurn", Convoys), Field("ObjectBase", "_performingOuterTurn", Convoys), Property("ObjectBase", "IsAirUnit", Convoys),
            Field("ObjectBase", "_velocityInKnots", Convoys), Property("ObjectBase", "_geoPosition", Convoys),
            Field("AI", "_contactsToInvestigate", Convoys), Field("AI", "_enemiesInvestigatingThisUnit", Convoys), Field("AI", "_objectToClassify", Convoys),
            Field("AI", "_objectToIdentify", Convoys), Field("AI", "_objectToAttack", Convoys), Field("Taskforce", "PlottingTable", Convoys),
            Property("PlottingTable", "LocalVehicles", Convoys),
            Need("ConstantSpeed(float, ObjectBase)", Convoys, false, () => AccessTools.Constructor(typeof(ConstantSpeed), new[] { typeof(float), typeof(ObjectBase) })),
            Need("VesselStates.MovingInFormation", Convoys, false, () => GameTypes.ByName("VesselStates.MovingInFormation")),
            Need("VesselStates.ClearBafflesTurningBack.onEnter, _vessel", Convoys, false,
                 () => GameTypes.ByName("VesselStates.ClearBafflesTurningBack") is Type t && AccessTools.Method(t, "onEnter") != null ? AccessTools.Field(t, "_vessel") : null),
            // (0.25, Battle AI overhaul, package A: the commander's picture, helm and radars, BattleSession.Commander.)
            Method("ObjectBase", "GetMapVehicle", BattleAiPicture), Property("Vehicle", "Position", BattleAiPicture), Property("Vehicle", "Identified", BattleAiPicture),
            Property("Vehicle", "IsDormant", BattleAiPicture), Property("Vehicle", "IsClassified", BattleAiPicture), Property("Vehicle", "UnityVelocityVector", BattleAiPicture),
            Field("ObjectBase", "_velocityInKnots", BattleAiPicture), Property("ObjectBase", "_geoPosition", BattleAiPicture), Property("ObjectBase", "IsFormationLeader", BattleAiPicture),
            Property("ObjectBase", "Formation", BattleAiPicture), Method("ObjectBase", "HasWaypoints", BattleAiPicture),
            Method("ObjectBase", "HasObservedIdentifiedInboundWeapon", BattleAiPicture),
            Field("Globals", "_playerTaskforce", BattleAiPicture), Field("Globals", "_enemyTaskforce", BattleAiPicture),
            Method("ObjectBase", "RemoveWaypoints", BattleAiHelm), Method("ObjectBase", "SetWaypointTask", BattleAiHelm), Field("WaypointData", "_geoposition", BattleAiHelm),
            Field("WaypointData", "_setTelegraph", BattleAiHelm), Field("WaypointData", "_allowFormationManeuver", BattleAiHelm), Field("WaypointData", "_heightState", BattleAiHelm), Method("ObjectBase", "setTelegraph", BattleAiHelm),
            Property("ObjectBase", "CourseCommand", BattleAiHelm), Property("SetCourse", "Course", BattleAiHelm), Field("ObjectBase", "_playerCommandOverride", BattleAiHelm),
            Method("ObjectBase", "GetCurrentActiveWaypointName", BattleAiHelm), Property("ObjectBase", "StateMachine", BattleAiHelm), Property("StateMachine", "CurrentState", BattleAiHelm),
            Field("MissionManager", "_triggers", BattleAiHelm), Property("Trigger", "Disabled", BattleAiHelm), Property("Trigger", "Name", BattleAiHelm),
            Field("Trigger", "_actionUnits", BattleAiHelm),
            Method("ObjectBase", "EnableAirSearchRadars", BattleAiEmcon), Method("ObjectBase", "EnableSurfaceSearchRadars", BattleAiEmcon),
            Method("ObjectBase", "setEMCON", BattleAiEmcon), Field("ObjectBase", "_ai", BattleAiEmcon), Field("AI", "_excludeFromAIRadarRoutine", BattleAiEmcon),
            // ((Package K) AirSearch's surface search radars off: BattleSession.SurfaceSearchOff.)
            Field("ObjectBaseParameters", "_surfaceSearchRadars", BattleAiEmcon), Field("ObjectBaseParameters", "_airSearchRadars", BattleAiEmcon),
            Method("SensorSystem", "Disable", BattleAiEmcon), Property("SensorSystem", "IsOn", BattleAiEmcon), Property("SensorSystem", "Inoperable", BattleAiEmcon),
            // (0.25, Battle AI overhaul, package B: the salvos' launchers, engage tasks and the hold, BattleSession.Salvo, Patches/SalvoHoldPatch.)
            Method("ObjectBase", "InsertEngageTask", BattleAiSalvo), Method("ObjectBase", "GetEngagePriority", BattleAiSalvo),
            Method("ObjectBase", "getAmmunitionAmountByName", BattleAiSalvo), Method("ObjectBase", "getAmmunitionByName", BattleAiSalvo),
            Method("ObjectBase", "GetWeaponSystemsForAmmunition", BattleAiSalvo), Field("ObjectBase", "_currentEngageTasks", BattleAiSalvo),
            Need("ObjectBase.RemoveEngageTask(EngageTask)", BattleAiSalvo, false, () => AccessTools.Method(typeof(ObjectBase), "RemoveEngageTask", new[] { typeof(EngageTask) })),
            Need("WeaponSystem.getLoadedAmmoCount(string)", BattleAiSalvo, false, () => AccessTools.Method(typeof(WeaponSystem), "getLoadedAmmoCount", new[] { typeof(string) })),
            Need("WeaponSystem.getMagazineAmmoCount(string)", BattleAiSalvo, false, () => AccessTools.Method(typeof(WeaponSystem), "getMagazineAmmoCount", new[] { typeof(string) })),
            Field("WeaponSystem", "_vwp", BattleAiSalvo), Property("BaseSystem", "Inoperable", BattleAiSalvo),
            Field("WeaponParameters", "_fireRatePerMinute", BattleAiSalvo), Field("WeaponParameters", "_preLaunchDelay", BattleAiSalvo),
            Field("WeaponParameters", "_maxReactiontime", BattleAiSalvo), Field("WeaponParameters", "_magazineReloadTime", BattleAiSalvo),
            Field("Ammunition", "_ap", BattleAiSalvo), Field("AmmunitionParameters", "_type", BattleAiSalvo), Field("AmmunitionParameters", "_targetType", BattleAiSalvo),
            Field("AmmunitionParameters", "_maxVelocityInKnots", BattleAiSalvo), Field("AmmunitionParameters", "_maxDepthUnity", BattleAiSalvo),
            Method("AI", "SafeToFireCruiseMissile", BattleAiSalvo), Method("ObjectBase", "HasObservedIdentifiedInboundWeapon", BattleAiSalvo),
            Method("ObjectBase", "GetMapVehicle", BattleAiSalvo), Property("Vehicle", "IsDormant", BattleAiSalvo),
            // (The flight profile, the acquisition and reload, the datum shot, a submarine's datum clearing and
            // datalink, the late rounds withdrawn by their task's uid.)
            Field("AmmunitionParameters", "_terminalVelocityInKnots", BattleAiSalvo), Field("AmmunitionParameters", "_terminalApproachDistMiles", BattleAiSalvo),
            Field("AmmunitionParameters", "_terminalLoft", BattleAiSalvo), Field("AmmunitionParameters", "_maxLoftVelocityInKnots", BattleAiSalvo),
            Field("AmmunitionParameters", "_maxLoftAltUnity", BattleAiSalvo), Field("AmmunitionParameters", "_seaSkimmingStartDistToTargetUnity", BattleAiSalvo),
            Field("AmmunitionParameters", "_finalFlightPhaseDistToTarget", BattleAiSalvo),
            Method("ReactionTime", "Acquisition", BattleAiSalvo), Field("WeaponSystem", "_isReloading", BattleAiSalvo), Field("WeaponSystem", "_remainingReloadTime", BattleAiSalvo),
            Method("Utils", "longLatToLocalV3", BattleAiSalvo), Field("Globals", "_currentCenterTile", BattleAiSalvo), Property("ObjectBase", "_geoPosition", BattleAiSalvo),
            Field("Submarine", "_pendingClearDatum", BattleAiSalvo), Field("Submarine", "_clearDatumSawMissileTask", BattleAiSalvo),
            Field("Submarine", "_clearDatumPendingSince", BattleAiSalvo), Field("Submarine", "_clearDatumFrom", BattleAiSalvo),
            Field("AI", "_internalContacts", BattleAiSalvo), Field("EngageTask", "_requiresDatalink", BattleAiSalvo), Field("EngageTask", "_uid", BattleAiSalvo),
            Field("EngageTask", "_shotsToFire", BattleAiSalvo), Field("ObjectBase", "_obp", BattleAiSalvo), Field("ObjectBaseParameters", "_weaponSystems", BattleAiSalvo),
            Field("WeaponSystem", "_executingEngageTask", BattleAiSalvo), Field("WeaponSystem", "_alignmentUID", BattleAiSalvo),
            Field("WeaponSystem", "_cantInterruptEngage", BattleAiSalvo),
            Need("WeaponSystem.EndEngageTask(bool)", BattleAiSalvo, false, () => AccessTools.Method(typeof(WeaponSystem), "EndEngageTask", new[] { typeof(bool) })),
            Method("AI", "ShipAntiShipMissileAutoEngagementBlocked", BattleAiSalvoHold), Field("AI", "_baseObject", BattleAiSalvoHold),
            Field("AI", "_defensiveMissileTargets", BattleAiSalvoHold),
            // (Package C, the air operations: every member BattleSession.AirOps uses, game 0.8.5.)
            Field("AI", "_airstrikeAllowedTime", BattleAiAir), Method("AI", "UpdateAirStations", BattleAiAir), Field("ObjectBase", "_ai", BattleAiAir),
            Field("FlightDeck", "_threatBearing", BattleAiAir), Field("FlightDeck", "_currentCAPRadius", BattleAiAir), Field("FlightDeck", "_recalculateThreatBearing", BattleAiAir),
            Field("FlightDeck", "_aiDisabled", BattleAiAir), Field("FlightDeck", "_vehiclesOnBoard", BattleAiAir), Property("FlightDeck", "FlightDeckTasks", BattleAiAir),
            Field("FlightDeck", "_flightDeckTasksToAdd", BattleAiAir), Field("FlightDeckTask", "_ltp", BattleAiAir), Property("FlightDeckTask", "Vehicle", BattleAiAir),
            Field("VehicleTypeOnBoard", "_fileName", BattleAiAir), Field("VehicleTypeOnBoard", "_objectType", BattleAiAir), Property("VehicleTypeOnBoard", "Numbers", BattleAiAir),
            Property("VehicleTypeOnBoard", "Loadouts", BattleAiAir), Property("Loadout", "Available", BattleAiAir), Property("Loadout", "Name", BattleAiAir),
            Property("Loadout", "OwnerIni", BattleAiAir), Method("LoadoutSummary", "HasNightCapableSensors", BattleAiAir), Method("SensorUtils", "IsTooDarkForVisualOnlySensors", BattleAiAir),
            Method("Utils", "GetSOP", BattleAiAir), Field("SimpleObjectParameters", "_ini", BattleAiAir),
            Method("ObjectBase", "FlightDeckGetUnitAndNumberForLoadout", BattleAiAir),
            Need("ObjectBase.FlightDeckLaunchUnit(file, LaunchTaskParameters)", BattleAiAir, false,
                 () => AccessTools.Method(typeof(ObjectBase), "FlightDeckLaunchUnit", new[] { typeof(string), typeof(LaunchTaskParameters), typeof(string), typeof(bool), typeof(string) })),
            Field("LaunchTaskParameters", "_waypoints", BattleAiAir), Field("ObjectBaseParameters", "_unitRoles", BattleAiAir), Field("ObjectBaseParameters", "_flightDeck", BattleAiAir),
            // (Package L5: a strike stalled at its launch range, its datum shot; a SEAD aircraft's ARM reach by the game's kinematics.)
            Need("AirStrikeStates.MissileAttack._attackStartRange", BattleAiAir, false, () => AccessTools.Field(typeof(AirStrikeStates.MissileAttack), "_attackStartRange")),
            Method("ObjectBase", "GetDistToCurrentActiveWaypoint", BattleAiAir), Method("ObjectBase", "GetKinematicRange", BattleAiAir),
            Property("AmmunitionParameters", "TypicalTargetAlt", BattleAiAir), Property("AmmunitionParameters", "TypicalTargetVelocity", BattleAiAir),
            Property("ObjectBase", "AmmunitionAmountDictionary", BattleAiAir), Method("ObjectBase", "InsertEngageTask", BattleAiAir),
            Field("AirStrike", "_type", BattleAiAir), Field("AirStrike", "_participatingAirBases", BattleAiAir), Field("AirStrike", "_initialTargets", BattleAiAir),
            Field("AirStrike", "_targetGeoPos", BattleAiAir), Field("AirStrike", "_airstrikeRadius", BattleAiAir), Field("AirStrike", "_maxVehicles", BattleAiAir),
            Field("AirStrike", "_additionalAttackAircraft", BattleAiAir), Field("AirStrike", "_airstrikePower", BattleAiAir), Field("AirStrike", "_allowPartial", BattleAiAir),
            Field("AirStrike", "_skipReadyUp", BattleAiAir), Field("AirStrike", "_allowLarge", BattleAiAir), Field("AirStrike", "_forceVehicles", BattleAiAir),
            Field("AirStrike", "_forceloadouts", BattleAiAir), Field("AirStrike", "_retreating", BattleAiAir), Field("AirStrike", "_isFinished", BattleAiAir),
            Field("AirStrike", "_attackAircraft", BattleAiAir), Field("AirStrike", "_attackFormation", BattleAiAir), Field("AirStrike", "_maxRelevantWeaponRangeNM", BattleAiAir),
            Method("AirStrike", "init", BattleAiAir), Property("AirStrike", "StateMachine", BattleAiAir), Property("StateMachine", "CurrentStateName", BattleAiAir),
            Field("Taskforce", "_airStrikes", BattleAiAir), Field("Taskforce", "PlottingTable", BattleAiAir), Property("PlottingTable", "LocalVehicles", BattleAiAir),
            Method("Vehicle", "CurrentRelationship", BattleAiAir), Property("Vehicle", "IsDormant", BattleAiAir), Property("Vehicle", "Identified", BattleAiAir),
            Property("Vehicle", "Position", BattleAiAir), Property("Vehicle", "UnityVelocityVector", BattleAiAir), Method("ObjectBase", "GetMapVehicle", BattleAiAir),
            Property("UnitFormation", "LeaderStation", BattleAiAir), Method("UnitFormation", "GetStationForUnit", BattleAiAir), Property("Station", "Role", BattleAiAir),
            Property("Station", "UnitObject", BattleAiAir), Field("Aircraft", "_isInFlight", BattleAiAir), Field("ObjectBase", "_homeBase", BattleAiAir),
            Field("AI", "_objectToDestroy", BattleAiAir), Field("ObjectBase", "_currentEngageTasks", BattleAiAir), Method("ObjectBase", "GetCurrentActiveWaypointName", BattleAiAir),
            Method("ObjectBase", "GetNumberOfWaypoints", BattleAiAir), Method("ObjectBase", "RemoveWaypoints", BattleAiAir), Method("ObjectBase", "setWaypointTask", BattleAiAir),
            Need("ObjectBase.setOrder", BattleAiAir, false, () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(ObjectBase), typeof(bool) })),
            Method("ObjectBase", "GetDefaultAmmunitionForEngage", BattleAiAir), Field("ObjectBase", "_selectedAmmunitionForEngage", BattleAiAir),
            Method("ObjectBase", "CeaseFire", BattleAiAir), Property("ObjectBase", "Aligning", BattleAiAir), Property("ObjectBase", "CurrentOrder", BattleAiAir),
            Method("ObjectBase", "getAmmunitionAmountByName", BattleAiAir), Method("ObjectBase", "getAmmunitionByName", BattleAiAir),
            Field("AmmunitionParameters", "_maxVelocityInKnots", BattleAiAir), Field("AmmunitionParameters", "_terminalVelocityInKnots", BattleAiAir),
            Field("AmmunitionParameters", "_terminalApproachDistMiles", BattleAiAir), Field("AmmunitionParameters", "_terminalLoft", BattleAiAir),
            Field("AmmunitionParameters", "_maxLoftVelocityInKnots", BattleAiAir), Field("AmmunitionParameters", "_maxLoftAltUnity", BattleAiAir),
            Field("AmmunitionParameters", "_seaSkimmingStartDistToTargetUnity", BattleAiAir), Field("AmmunitionParameters", "_finalFlightPhaseDistToTarget", BattleAiAir),
            // (The sweep of strikes closed, the game's own strikes called back, a strike's launch progress,
            // a self-jamming striker's Jam order re-aimed.)
            Field("AirStrike", "_parentAirStrike", BattleAiAir), Field("AirStrike", "_supportingAirstrikes", BattleAiAir), Field("AirStrike", "_escortFighters", BattleAiAir),
            Field("AirStrike", "_attackAircraftToLaunch", BattleAiAir), Field("ObjectBase", "_unlimitedFuel", BattleAiAir),
            Field("ObjectBase", "_currentLoadoutCapabilities", BattleAiAir),
            // ((1.0.1) A strike called back before its launch: finished, BattleSession.CallBack.)
            Method("AirStrike", "Finish", BattleAiAir),
            Need("ObjectBase.LoadoutCapabilities._hasJammer", BattleAiAir, false, () => AccessTools.Field(typeof(ObjectBase.LoadoutCapabilities), "_hasJammer")),
            Need("ObjectBase.setOrder(Type, GeoPosition, bool)", BattleAiAir, false,
                 () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(GeoPosition), typeof(bool) })),
            Method("FlightDeck", "abortLaunchTask", BattleAiAir), Field("FlightDeckTask", "_uid", BattleAiAir), Field("LaunchTaskParameters", "_airStrike", BattleAiAir),
            Method("GeoPosition", "HeadingToPosition", BattleAiAir),
            // (Package F, the carrier ops: every member BattleSession.Decks and Patches/DeckLaunchPatch use, game 0.8.5.)
            Method("AI", "CheckAEWLaunch", BattleAiDecks), Method("AI", "CheckMPALaunch", BattleAiDecks), Method("ObjectBase", "FlightDeckLaunchCAP", BattleAiDecks),
            Method("ObjectBase", "FlightDeckLaunchInterceptor", BattleAiDecks), Method("FlightDeck", "createLaunchTask", BattleAiDecks),
            Method("FlightDeck", "createLaunchTask", CrateredFields), Field("FlightDeck", "_baseObject", CrateredFields),
            Field("WaypointData", "_heightState", BattleAiSubs), Field("ObjectBase", "DesiredAltitude", BattleAiSubs), Field("ObjectBase", "_externalDestructionNotified", Bingo),
            Field("PendingLaunchTask", "launchAllowed", BattleAiDecks), Method("PendingLaunchTask", "AllowLaunchFunc", BattleAiDecks),
            Field("FlightDeckTask", "_stateMachine", BattleAiDecks), Field("FlightDeckTask", "_duration", BattleAiDecks), Property("StateMachine", "CurrentState", BattleAiDecks),
            Field("LaunchTaskParameters", "_missionType", BattleAiDecks), Property("VehicleTypeOnBoard", "Squadrons", BattleAiDecks), Property("Squadron", "Numbers", BattleAiDecks),
            Property("Squadron", "Callsigns", BattleAiDecks), Property("ObjectBase", "RangeOnMap", BattleAiDecks), Field("ObjectBase", "_velocityInKnots", BattleAiDecks),
            Field("FlightDeck", "_currentMPARadius", BattleAiDecks), Method("FlightDeck", "SetThreatBearingStationPosition", BattleAiDecks),
            Field("FlightDeck", "_activeTime", BattleAiDecks), Field("PendingLaunchTask", "_loadoutIndex", BattleAiDecks), Property("FlightDeckTask", "VehicleType", BattleAiDecks),
            Method("ObjectBase", "GetAllWaypointsGeoPositions", BattleAiDecks), Method("ObjectBase", "setTelegraph", BattleAiDecks), Method("ObjectBase", "getTelegraph", BattleAiDecks),
            Field("ObjectBase", "_flightDeckState", BattleAiDecks), Property("UnitFormation", "LeaderStation", BattleAiDecks),
            // (Package J: weather and the radars heard.)
            Property("Environment", "SeaState", BattleAiWorld), Property("Environment", "IsFog", BattleAiWorld), Property("Environment", "IsRaining", BattleAiWorld),
            Property("Environment", "IsSnowing", BattleAiWorld), Property("Vehicle", "DetectingSensors", BattleAiWorld),
            // (Package L2: identification by doctrine.)
            Field("AI", "_objectToIdentify", BattleAiIdentify),
            // (Package L4: the CAP rules.)
            Method("AI", "ProcessContacts", BattleAiCapRules), Method("AI", "GetPossibleTargetsList", BattleAiCapRules), Field("AI", "_objectsToDestroyList", BattleAiCapRules),
            Field("AI", "_possibleTargetsWithPriorities", BattleAiCapRules), Field("AI", "_objectToDestroy", BattleAiCapRules), Field("AI", "_baseObject", BattleAiCapRules),
            Method("ObjectBase", "HasGuidingAlignment", BattleAiCapRules), Method("ObjectBase", "ClearEngageTasksKeepGuiding", BattleAiCapRules),
            // (Package L5: its SEAD and jammers kept off the game's own picks of ships.)
            Method("ObjectBase", "isAirTarget", BattleAiCapRules),
            Field("Aircraft", "_missileToEvade", BattleAiCapRules), Property("StateMachine", "CurrentStateName", BattleAiCapRules),
            Property("ObjectBase", "ThreateningMissile", BattleAiCapRules), Field("WeaponBase", "_launchPlatform", BattleAiCapRules),
            Method("ObjectBase", "IsCurrentActiveWaypointRelative", BattleAiAir),
            // (Package L4: the north-up stations.)
            Need("ObjectBase.SetRelativeWaypointTask(Vector3, ObjectBase, string, bool, bool, bool)", BattleAiNorthUp, false,
                 () => AccessTools.Method(typeof(ObjectBase), "SetRelativeWaypointTask",
                                          new[] { typeof(UnityEngine.Vector3), typeof(ObjectBase), typeof(string), typeof(bool), typeof(bool), typeof(bool) })),
            Method("UnitFormation", "PerformConsequetiveTurn", BattleAiNorthUp), Field("Station", "_unitObject", BattleAiNorthUp),
            Field("Station", "rotationOverride", BattleAiNorthUp),
            Need("SensorUtils.IsTooDarkForVisualOnlySensors", BattleAiNight, false,
                 () => AccessTools.Method(typeof(SensorUtils), "IsTooDarkForVisualOnlySensors", Type.EmptyTypes)),
            Need("SensorUtils.HasNightCapableSensors(ObjectBase, bool)", BattleAiDecks, false,
                 () => AccessTools.Method(typeof(SensorUtils), "HasNightCapableSensors", new[] { typeof(ObjectBase), typeof(bool) })),
            // (Package D, the submarines: every member BattleSession.Submarines and Patches/SubHelmPatch use, game 0.8.5.)
            Property("Submarine", "BatterySystem", BattleAiSubs), Property("BatterySystem", "MaxCapacity", BattleAiSubs), Property("BatterySystem", "CapacityLeft", BattleAiSubs),
            Property("ObjectBase", "PlottingTable", BattleAiSubs), Method("PlottingTable", "VehicleForObject", BattleAiSubs),
            Field("AI", "_allowedTargetsForSubmarineTorpedoes", BattleAiSubs), Field("ObjectBase", "_currentEngageTasks", BattleAiSubs), Field("EngageTask", "_targetObject", BattleAiSubs),
            Method("ObjectBase", "InsertEngageTask", BattleAiSubs), Method("ObjectBase", "GetEngagePriority", BattleAiSubs), Method("ObjectBase", "getAmmunitionAmountByName", BattleAiSubs),
            Field("Submarine", "_telegraph", BattleAiSubs), Field("Submarine", "_currentPresetDepth", BattleAiSubs), Method("Submarine", "setPresetDepth", BattleAiSubs),
            Method("Submarine", "setRudderBasedOnCourse", BattleAiSubs), Method("Submarine", "UpdateGroundingAvoidance", BattleAiSubs), Method("Submarine", "ApplyAiTransitSpeed", BattleAiSubs),
            Method("Submarine", "setRudderAngle", BattleAiSubs), Property("ObjectBase", "CommandPosition", BattleAiSubs), Property("ObjectBase", "CourseCommand", BattleAiSubs),
            Method("ObjectBase", "RemoveWaypoints", BattleAiSubs), Method("ObjectBase", "SetWaypointTask", BattleAiSubs), Field("WaypointData", "_setTelegraph", BattleAiSubs),
            Field("MissionManager", "_triggers", BattleAiSubs), Property("Trigger", "Disabled", BattleAiSubs), Field("Trigger", "_actionUnits", BattleAiSubs),
            Field("ObjectBaseParameters", "_sonarSystems", BattleAiSubs), Field("ObjectBase", "_playerCommandOverride", BattleAiSubs),
            Field("ObjectBase", "_incomingWeapons", BattleAiSubs), Field("WeaponBase", "_launchPlatform", BattleAiSubs),
            Property("Vehicle", "UnityVelocityVector", BattleAiAsw), Field("ObjectBase", "_currentEngageTasks", BattleAiAsw),
            SubState("SubmarineStates.ClassifyContact"), SubState("SubmarineStates.IdentifyContact"), SubState("SubmarineStates.BuildContactSolution"),
            Need("SubmarineStates.TorpedoEvasion, EmergencySurface", BattleAiSubs, false,
                 () => GameTypes.ByName("SubmarineStates.TorpedoEvasion") != null ? GameTypes.ByName("SubmarineStates.EmergencySurface") : null),
            // (Package D, the ASW: every member BattleSession.Asw uses.)
            Field("Taskforce", "PlottingTable", BattleAiAsw), Property("PlottingTable", "LocalVehicles", BattleAiAsw), Method("Vehicle", "CurrentRelationship", BattleAiAsw),
            Property("Vehicle", "IsDormant", BattleAiAsw), Property("Vehicle", "Position", BattleAiAsw), Method("ObjectBase", "isUnit", BattleAiAsw),
            Field("FlightDeck", "_vehiclesOnBoard", BattleAiAsw), Field("FlightDeck", "_aiDisabled", BattleAiAsw), Property("FlightDeck", "FlightDeckTasks", BattleAiAsw),
            Field("FlightDeck", "_flightDeckTasksToAdd", BattleAiAsw), Field("FlightDeckTask", "_ltp", BattleAiAsw), Property("FlightDeckTask", "Vehicle", BattleAiAsw),
            Method("FlightDeck", "abortLaunchTask", BattleAiAsw), Field("FlightDeckTask", "_uid", BattleAiAsw), Property("FlightDeck", "Inoperable", BattleAiAsw),
            Field("VehicleTypeOnBoard", "_fileName", BattleAiAsw), Field("VehicleTypeOnBoard", "_objectType", BattleAiAsw), Property("VehicleTypeOnBoard", "Numbers", BattleAiAsw),
            Property("VehicleTypeOnBoard", "Loadouts", BattleAiAsw), Property("Loadout", "Available", BattleAiAsw), Property("Loadout", "Name", BattleAiAsw),
            Need("ObjectBase.FlightDeckLaunchUnit(file, LaunchTaskParameters)", BattleAiAsw, false,
                 () => AccessTools.Method(typeof(ObjectBase), "FlightDeckLaunchUnit", new[] { typeof(string), typeof(LaunchTaskParameters), typeof(string), typeof(bool), typeof(string) })),
            Field("LaunchTaskParameters", "_waypoints", BattleAiAsw), Field("Helicopter", "_isInFlight", BattleAiAsw), Field("Aircraft", "_isInFlight", BattleAiAsw),
            Property("ObjectBase", "AmmunitionNameToAmmunitionDictionary", BattleAiAsw), Method("ObjectBase", "getAmmunitionAmountByName", BattleAiAsw),
            Field("Ammunition", "_ap", BattleAiAsw), Field("AmmunitionParameters", "_type", BattleAiAsw), Method("ObjectBase", "GetNumberOfWaypoints", BattleAiAsw),
            Method("ObjectBase", "RemoveWaypoints", BattleAiAsw), Method("ObjectBase", "setWaypointTask", BattleAiAsw), Property("ObjectBase", "CurrentOrder", BattleAiAsw),
            Need("ObjectBase.SetDipSonarAtWaypointTask(GeoPosition, VisualActionTask)", BattleAiAsw, false,
                 () => AccessTools.Method(typeof(ObjectBase), "SetDipSonarAtWaypointTask", new[] { typeof(GeoPosition), typeof(VisualActionTask) })),
            Need("ObjectBase.SetAttackAtWaypointTask(ammo, target, at, waypoint, salvo, after, ...)", BattleAiAsw, false,
                 () => AccessTools.Method(typeof(ObjectBase), "SetAttackAtWaypointTask", new[] { typeof(string), typeof(ObjectBase), typeof(GeoPosition), typeof(GeoPosition), typeof(int),
                                                                                                    typeof(VisualActionTask), typeof(EngageTask.SalvoType), typeof(float), typeof(bool), typeof(bool), typeof(string), typeof(string) })),
            Need("ObjectBase.EnableActiveSonars(bool, bool, bool)", BattleAiAsw, false,
                 () => AccessTools.Method(typeof(ObjectBase), "EnableActiveSonars", new[] { typeof(bool), typeof(bool), typeof(bool) })),
            Need("ObjectBase.DisableActiveSonars(bool, bool, bool)", BattleAiAsw, false,
                 () => AccessTools.Method(typeof(ObjectBase), "DisableActiveSonars", new[] { typeof(bool), typeof(bool), typeof(bool) })),
            Field("ObjectBaseParameters", "_activeSonarSystems", BattleAiAsw), Field("ObjectBaseParameters", "_flightDeck", BattleAiAsw),
            Need("ObjectBase.setOrder (ASW)", BattleAiAsw, false, () => AccessTools.Method(typeof(ObjectBase), "setOrder", new[] { typeof(Order.Type), typeof(ObjectBase), typeof(bool) })),
            Method("ObjectBase", "GetDefaultAmmunitionForEngage", BattleAiAsw), Field("ObjectBase", "_selectedAmmunitionForEngage", BattleAiAsw), Property("ObjectBase", "Aligning", BattleAiAsw),
            // ((1.0.1 aswflank) A helicopter's dipping sonar (ReadAsw), and the hunts' ships held in the game's chase (Patches/HuntChasePatch:
            // the state's step and Vessel.setTelegraph(int), whose request it clamps; ChaseCapOf).)
            Field("ObjectBaseParameters", "_towedSonarSystems", BattleAiAsw), Field("SensorSystem", "_isDippingSonar", BattleAiAsw),
            Field("AI", "_objectToClassify", BattleAiAsw),
            Need("Vessel.setTelegraph(int)", BattleAiAsw, false, () => AccessTools.Method(typeof(Vessel), "setTelegraph", new[] { typeof(int) })),
            Need("VesselStates.ClassifySubmergedContact.onFixedUpdate, _vessel", BattleAiAsw, false,
                 () => GameTypes.ByName("VesselStates.ClassifySubmergedContact") is Type t && AccessTools.Method(t, "onFixedUpdate") != null ? AccessTools.Field(t, "_vessel") : null),
            // (Package I, damaged ships: every member BattleSession.Detach uses, game 0.8.5.)
            Method("UnitFormation", "DetachUnit", BattleAiDetach), Method("UnitFormation", "SwapLeader", BattleAiDetach), Method("UnitFormation", "AddUnit", BattleAiDetach),
            Property("UnitFormation", "LeaderStation", BattleAiDetach), Property("Station", "UnitObject", BattleAiDetach), Property("ObjectBase", "Formation", BattleAiDetach),
            Property("ObjectBase", "IsFormationLeader", BattleAiDetach), Field("UnitFormationParameters", "_leaderObject", BattleAiDetach),
            Field("UnitFormationParameters", "_name", BattleAiDetach), Field("UnitFormationParameters", "_pattern", BattleAiDetach), Field("UnitFormationParameters", "_spacing", BattleAiDetach),
            Need("UnitFormation(UnitFormationParameters)", BattleAiDetach, false, () => AccessTools.Constructor(typeof(UnitFormation), new[] { typeof(UnitFormationParameters) })),
            Field("MissionManager", "_triggers", BattleAiDetach), Property("Trigger", "Disabled", BattleAiDetach), Field("Trigger", "_actionUnits", BattleAiDetach),
            Property("Trigger", "Conditions", BattleAiDetach), Field("Condition", "_type", BattleAiDetach), Field("Condition", "_conditionUnits", BattleAiDetach),
            Field("Condition", "_minimumConditionUnits", BattleAiDetach),
            // (Package L3, a ship at the head of every surface group: every member BattleSession.Leaders and TakeoffLeaderPatch use, game 0.8.6.)
            Method("UnitFormation", "SwapLeader", BattleAiLeaders), Method("UnitFormation", "Reform", BattleAiLeaders), Property("UnitFormation", "LeaderStation", BattleAiLeaders),
            Field("UnitFormation", "_isDisbanded", BattleAiLeaders), Property("UnitFormation", "Stations", BattleAiLeaders), Field("Taskforce", "Formations", BattleAiLeaders),
            Property("Station", "StationPosition", BattleAiLeaders), Property("Station", "UnitActsIndependently", BattleAiLeaders), Field("Vessel", "_telegraph", BattleAiLeaders),
            Method("ObjectBase", "GetAllWaypointsGeoPositions", BattleAiLeaders), Method("ObjectBase", "IsCurrentActiveWaypointRelative", BattleAiLeaders),
            Method("STOLTakeOff", "onExit", BattleAiLeaders), Method("PlaneTakeOff", "onExit", BattleAiLeaders), Field("Taxi", "_airVehicle", BattleAiLeaders),
            Field("STOLTakeOff", "_airVehicle", BattleAiLeaders),
            // ((Item 15) Every member BattleSession.WatchSinkings and SinkingFacts read, game 0.9.3.)
            Field("Vessel", "_compartments", Sinkings), Field("Compartments", "_isSinking", Sinkings), Field("Compartments", "_capSized", Sinkings),
            Field("Compartments", "_portCompartments", Sinkings), Field("Compartments", "_starboardCompartments", Sinkings),
            Field("FloodingCompartment", "_currentIntegrity", Sinkings), Field("FloodingCompartment", "_maxIntegrity", Sinkings),
            Field("FloodingCompartment", "_currentFlooding", Sinkings), Field("FloodingCompartment", "_maxFlooding", Sinkings),
            Field("ObjectBase", "_overallDamage", Sinkings), Field("ObjectBase", "_totalDamagePoints", Sinkings), Field("ObjectBase", "_velocityInKnots", Sinkings),
            Field("ObjectBaseParameters", "_unitRoles", Sinkings), Property("GameTime", "TimeCompression", Sinkings), Field("Globals", "_playerTaskforce", Sinkings),
            // ((Item 14) The aim state's members Patches/AimRingPatch reaches by name (an internal type), game 0.9.3.)
            Aiming("UpdateDisplayedRange", "method"), Aiming("NotifyRangeLabelBindings", "method"), Aiming("MaxRangeInLat", "property"),
            Aiming("NoEscapeRangeInLat", "property"), Aiming("HorizonMaxRangeInLat", "property"), Aiming("HorizonMinRangeInLat", "property"),
        };

        // ((Item 14) A member of the game's aim state, SeapowerUI.ViewModels.AttackingState (internal, not of namespace SeaPower:
        // by its full name), for AimRings.
        public const string AttackingStateType = "SeapowerUI.ViewModels.AttackingState";

        private static Fact Aiming(string name, string kind)
        {
            Fact fact = Need($"AttackingState.{name}", AimRings, false, null);
            fact.Kind = kind;
            fact.Find = () => GameTypes.ByName(AttackingStateType) is Type t ? Found(fact, t, name) : null;
            return fact;
        }

        // (Package D) A submarine contact state's onFixedUpdate and its `_submarine` (the state by its full name: not of namespace SeaPower).
        private static Fact SubState(string state) =>
            Need($"{state}.onFixedUpdate, _submarine", BattleAiSubs, false,
                 () => GameTypes.ByName(state) is Type t && AccessTools.Method(t, "onFixedUpdate") != null ? AccessTools.Field(t, "_submarine") : null);

        // An evasion state's onFixedUpdate and IsFinished, and its unit's field (the state by its full name: not of namespace SeaPower).
        private static Fact Evading(string state, string unit) =>
            Need($"{state}.onFixedUpdate, IsFinished, {unit}", Evasion, false,
                 () => GameTypes.ByName(state) is Type t && AccessTools.Method(t, "onFixedUpdate") != null && AccessTools.Property(t, "IsFinished") != null
                       ? AccessTools.Field(t, unit) : null);

        // A member of one of the game's own types (namespace SeaPower), by name. (Battle AI test: ObjectBase._geoPosition
        // is a property over Position.Value in the game, so a field-only look found nothing and left the battle AI, the bombers'
        // stand-off and the convoys' turn and leash off in every battle since 0.24.3, although the mod's code, compiled against the
        // game, reads it fine.) The entries are written by hand, so the kind they name is a hint, not a test: Field and Property take
        // a field or a property (in the type or a base type), Method any of its overloads (AccessTools.Method throws on overloads
        // without a parameterless one) or, failing that, a property. What this check guards against is a member gone (renamed or
        // removed by an update); a member whose kind an update changed is caught where it is used, the method compiled against it
        // failing at its call inside its part's try (a battle AI part then handed back to the game and told on screen:
        // BattleSession.AiNotices). The table names the kind found where it differs from the entry's ("OK (a property)").
        private static Fact Field(string type, string name, string feature) => Member(type, name, feature, "field");

        private static Fact Property(string type, string name, string feature) => Member(type, name, feature, "property");

        private static Fact Method(string type, string name, string feature) => Member(type, name, feature, "method");

        private static Fact Member(string type, string name, string feature, string kind)
        {
            Fact fact = Need($"{type}.{name}", feature, false, null);
            fact.Kind = kind;
            fact.Find = () => GameTypes.ByName("SeaPower." + type) is Type t ? Found(fact, t, name) : null;
            return fact;
        }

        // The member, the entry's kind first; the kind found noted (FoundKind). Each kind looked up only when the one before
        // isn't there, by plain reflection (0.25.1: Harmony's AccessTools.Field/Property log a warning for every miss, and
        // looking up all three kinds for each of ~700 entries wrote ~800 warnings at the main menu in one burst; a player's
        // game froze in the middle of it, likely on a blocked console window).
        private static System.Reflection.MemberInfo Found(Fact fact, Type type, string name)
        {
            var order = fact.Kind == "method"
                ? new (Func<System.Reflection.MemberInfo>, string)[] { (() => AnyMethod(type, name), "method"), (() => AnyProperty(type, name), "property") }
                : new (Func<System.Reflection.MemberInfo>, string)[] { (() => AnyField(type, name), "field"), (() => AnyProperty(type, name), "property") };
            foreach (var (find, kind) in order)
                if (find() is System.Reflection.MemberInfo member)
                {
                    fact.FoundKind = kind;
                    return member;
                }
            return null;
        }

        // These two: a field or property of the type or a base type by name (as AccessTools.Field/Property find them,
        // without the warning when there's none).
        private static System.Reflection.FieldInfo AnyField(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
                if (t.GetField(name, AccessTools.allDeclared) is System.Reflection.FieldInfo field)
                    return field;
            return null;
        }

        private static System.Reflection.PropertyInfo AnyProperty(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
                foreach (System.Reflection.PropertyInfo property in t.GetProperties(AccessTools.allDeclared))
                    if (property.Name == name)
                        return property;
            return null;
        }

        // A method of the type or a base type by name, whichever overload.
        private static System.Reflection.MethodInfo AnyMethod(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
                foreach (System.Reflection.MethodInfo method in t.GetMethods(AccessTools.allDeclared))
                    if (method.Name == name)
                        return method;
            return null;
        }

        private static Fact Box(string member) =>
            Need($"MessageBoxViewModel.{member}", Prompt, false, () => MessageBox == null ? null : AccessTools.Property(MessageBox, member));

        // Features off for the session: one of their members missing (Check). Each told once, as it is first asked for.
        private static readonly Dictionary<string, List<string>> Off = new Dictionary<string, List<string>>();
        private static readonly HashSet<string> Told = new HashSet<string>();

        // Whether a feature's game members were all found at start (true before Check has run).
        public static bool Has(string feature)
        {
            if (!Off.TryGetValue(feature, out List<string> missing))
                return true;
            if (Told.Add(feature))
                Plugin.Log.LogWarning($"Off for this game version: {feature} (the game has no {string.Join(", ", missing)}).");
            return false;
        }

        // The game's own message box (OK only) on one of its views (`host`: CampaignView, MainGameView), for what the player
        // must hear of when the mod's own windows can't tell it (0.22: the campaign's UI failed to come up, a campaign
        // battle ended by another mission loaded). False, logged, when it can't be shown.
        public static bool ShowMessage(Noesis.UIElement host, string header, string message)
        {
            if (MessageBox == null || host == null)
            {
                Plugin.Log.LogWarning($"Message not shown ({(MessageBox == null ? "the game's message box not found" : "no view to show it on")}): {header}. {message}");
                return false;
            }
            try
            {
                object box = Activator.CreateInstance(MessageBox);
                Traverse t = Traverse.Create(box);
                t.Property("MessageBoxType").SetValue(MessageBoxType.Warning);
                t.Property("Header").SetValue(header);
                t.Property("Message").SetValue(message);
                t.Property("AcknowledgeCommand").SetValue(new DelegateCommand(_ => SeapowerUI.WindowHostCommands.CloseWindowCommand.Execute(box, host)));
                SeapowerUI.WindowHostCommands.OpenWindowCommand.Execute(box, host);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Message not shown ({e.Message}): {header}. {message}");
                return false;
            }
        }

        private static Fact Need(string what, string feature, bool essential, Func<object> find) =>
            new Fact { What = what, Feature = feature, Essential = essential, Find = find };

        // (0.25.0, the battle AI's first test) The battle AI's features: those it can't command a battle without (BattleSession.CommandedFor:
        // the classic battle then), and its parts, each of which falls back to the game's own AI alone.
        public static readonly string[] BattleAiCore = { BattleAiPicture, BattleAiHelm };
        public static readonly (string Feature, string Part)[] BattleAiParts =
        {
            (BattleAiEmcon, "radars (EMCON)"), (BattleAiSalvo, "massed salvos"), (BattleAiSalvoHold, "salvo holds"), (BattleAiAir, "air operations"),
            (BattleAiDecks, "carrier ops"), (BattleAiSubs, "submarines"), (BattleAiAsw, "ASW"), (BattleAiDetach, "damaged ships sent home"),
            (BattleAiWorld, "weather and ESM"), (BattleAiNight, "night"), (BattleAiEw, "electronic warfare"), (BattleAiHelmPaths, "pathfinding"),
            (BattleAiIdentify, "identification"), (BattleAiLeaders, "ships at the head of their groups"), (BattleAiCapRules, "CAP rules"), (BattleAiNorthUp, "north-up stations"),
        };

        // The members missing (Check) of these features, each named once; none before Check has run. Unlike Has, logs nothing.
        public static List<string> MissingOf(IEnumerable<string> features) =>
            features.Where(Off.ContainsKey).SelectMany(f => Off[f]).Distinct().ToList();

        // The battle AI's members missing: those without which every battle is the classic one.
        public static List<string> BattleAiMissing => MissingOf(BattleAiCore);

        // The battle AI's parts whose members are missing (its commander running without them), with what is missing.
        public static List<string> BattleAiPartsMissing =>
            BattleAiParts.Where(p => Off.ContainsKey(p.Feature)).Select(p => $"{p.Part} (no {string.Join(", ", Off[p.Feature])})").ToList();

        // Looks every member up and logs the table; returns the essential ones missing.
        public static List<string> Check()
        {
            var missing = new List<string>();
            var lines = new List<string>();
            foreach (Fact fact in Facts)
            {
                bool found;
                try
                {
                    found = fact.Find() != null;
                }
                catch (Exception)
                {
                    found = false;
                }
                string other = found && fact.FoundKind != null && fact.FoundKind != fact.Kind ? $" (a {fact.FoundKind})" : "";
                lines.Add($"{(found ? "OK     " : "MISSING")} {fact.What}{other} ({fact.Feature})");
                if (!found && fact.Essential)
                    missing.Add(fact.What);
                if (!found)
                {
                    if (!Off.TryGetValue(fact.Feature, out List<string> off))
                        Off[fact.Feature] = off = new List<string>();
                    off.Add(fact.What);
                }
            }
            if (lines.Any(l => l.StartsWith("MISSING")))
                Plugin.Log.LogWarning("Game members (some missing: their features are off):\n" + string.Join("\n", lines));
            else
            {
                List<string> other = Facts.Where(f => f.FoundKind != null && f.FoundKind != f.Kind).Select(f => $"{f.What} (a {f.FoundKind})").Distinct().ToList();
                Plugin.Log.LogInfo($"Game members: all {Facts.Length} found." + (other.Count > 0 ? $" Found as another kind than their entry's: {string.Join(", ", other)}." : ""));
            }
            return missing;
        }
    }
}
