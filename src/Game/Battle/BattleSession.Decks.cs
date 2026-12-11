using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Patches;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The battle AI's carrier ops (0.25, Battle AI overhaul, package F) ----------------
        // With the air operations on (AirOpsOn) and its own lever (DeckOpsOn: GameFacts.BattleAiDecks, Patches/DeckLaunchPatch applied), each
        // computer side's carriers, light carriers and airfields whose deck logic the game would run (DeckPicture.RunsAirOps) are the carrier
        // ops commander's (Core/BattleAI/DeckCommander, from AirCommander.Plan):
        // 1. the read (ReadDecks, after ReadAir): those decks Planned and in DeckCommanded (the game's own AEW, CAP, interceptor and patrol
        //    launches refused on them: DeckLaunchPatch); the commander's launches still on each deck (its launch tasks found by their
        //    LaunchTaskParameters on FlightDeckTasks and _flightDeckTasksToAdd: readying, held on deck alert (PendingLaunchTask.launchAllowed
        //    off), taxiing; a launch neither seen nor found within PendingLaunchMinutes forgotten, one seen and gone is up or aborted); each
        //    of its aircraft up: its bingo (BingoMinutesOf: the game's own RangeOnMap, the Unity miles it may still fly out and back before
        //    Aircraft's BingoFuel state, at its speed), going home or not (LeavingNow), a scout or not, seeing air targets at night
        //    (SensorUtils.HasNightCapableSensors(unit, airTargets: true), as CheckCAPLaunch), a spotter's orbit (a campaign flight's loop,
        //    BattleUnit.Loop; the commander's replacement's, from its launch);
        // 2. its orders (ApplyDeck), each logged:
        //    - a launch (LaunchFromDeck): FlightDeck.createLaunchTask(type, loadout, squadron, callsign, LaunchTaskParameters{_missionType})
        //      as the game's own FlightDeckLaunchUnit makes one (its aircraft off the deck's Numbers, its load off the magazine, the game's
        //      ready-up time, deck spots and ground crew, ModifyDurationForAI's prepared aircraft), with the mission type the game's own
        //      launches give (CAP, AEW, MPA, Intercept: Spawn.onExit puts it on its formation station, SetupCAPLaunch & co., which
        //      AI.UpdateAirStations then holds on the threat axis); an alert: Intercept, allowLaunch false (readied, then held in
        //      HandleAwaitSpawnTask);
        //    - a scramble: its held alerts let go (PendingLaunchTask.AllowLaunchFunc once readied, as the deck panel's Launch; launchAllowed
        //      while still readying: it launches as soon as ready);
        //    - a recall: the game's return to base (SendAirHome, once);
        //    - a scout backing off: a deck's AEW or patrol station moved out on the way away (FlightDeck.SetThreatBearingStationPosition with
        //      the deck's threat bearing set to it for that station alone, then put back, as the CAP split), held there at every look after
        //      AI.UpdateAirStations (HoldFleeing); any other its way saved (GetAllWaypointsGeoPositions) and replaced by the point away, at
        //      its full speed setting (setTelegraph to its last); back: its station (UpdateAirStations), its orbit (a campaign spotter's
        //      loop, CampaignOrbitLaps times), else its saved way, its speed setting as it was;
        //    - a spotter's replacement: the air commander's search launch (FlightDeckLaunchUnit with its way: laps of the orbit, then home),
        //      noted as AirMission.Spotter (home once its way is flown, as a search);
        //    - the patrol station's radius (CapOrder.MpaRadiusNm): FlightDeck._currentMPARadius, the original kept.
        // A failure leaves this lever out for the battle (DeckLever) and gives the decks back (ReleaseDecks), the rest of the air commander
        // going on with the game's own deck logic, as package C; so does ReleaseAirOps (the air given back) and so the commander's FallBack.
        private const string DeckLever = "the battle AI's carrier ops (deck plans, alerts, reliefs, scout survival)";
        // A campaign spotter sent back to its loop flies it this many times (then the game's own loiter at its last point; CheckBingo sends
        // it home as before).
        private const int CampaignOrbitLaps = 20;
        private const string EvadeWaypoint = "Evade";

        // One of the commander's deck launches: its parameters (found on the deck's tasks by them), its side, deck, task, type and loadout,
        // the battle minute of its order, whether it was seen on the deck since.
        private sealed class DeckLaunch
        {
            public LaunchTaskParameters Ltp;
            public string Side, DeckTag, Type, Loadout;
            public DeckTask Task;
            public double At;
            public bool Seen;
        }

        // (The session's alone, never saved: a mid-battle save and load (the mod's battles have none: the pause menu's
        // Load hidden) would bring back the game's held launch tasks with no commander knowing them.)
        private static readonly List<DeckLaunch> DeckLaunches = new List<DeckLaunch>();
        // The decks whose game launches are refused (DeckLaunchPatch); the scouts backing off (a station: its deck, bearing and miles from
        // the formation's leader; a way: the unit, its way saved, where it was, its speed setting); the replacements' orbits by launch and by
        // aircraft; each deck's patrol radius before the commander set it; launches the game refused (told once each).
        private static readonly HashSet<ObjectBase> CommandedDecks = new HashSet<ObjectBase>();
        private static readonly Dictionary<ObjectBase, (ObjectBase Deck, float Bearing, float Unity, int Telegraph)> FleeingStations =
            new Dictionary<ObjectBase, (ObjectBase, float, float, int)>();
        // (Its launches' aircraft by instance, once made: what each was launched for.)
        private static readonly Dictionary<int, DeckTask> DeckTaskOf = new Dictionary<int, DeckTask>();
        private static readonly Dictionary<ObjectBase, (List<GeoPosition> Way, GeoPosition From, int Telegraph)> FleeingWays =
            new Dictionary<ObjectBase, (List<GeoPosition>, GeoPosition, int)>();
        private static readonly Dictionary<LaunchTaskParameters, List<GeoPoint>> SpotterOrbits = new Dictionary<LaunchTaskParameters, List<GeoPoint>>();
        private static readonly Dictionary<int, List<GeoPoint>> OrbitOf = new Dictionary<int, List<GeoPoint>>();
        private static readonly Dictionary<ObjectBase, float> SavedMpaRadius = new Dictionary<ObjectBase, float>();
        private static readonly HashSet<string> DeckRefusedTold = new HashSet<string>();
        // (The aircraft SendAirHome found without a home deck: noted there as tried (AirSentHome), yet not going home.)
        private static readonly HashSet<int> AirHomeless = new HashSet<int>();
        private static bool _decksReleased;

        public static bool DeckOpsOn => AirOpsOn && !_decksReleased && !HasFailed(DeckLever) && GameFacts.Has(GameFacts.BattleAiDecks) && DeckLaunchPatch.Works;

        // (DeckLaunchPatch) Whether the game's own launches on `deck` are refused: one of the commander's planned decks.
        // ((Allied battle AI, package 2) An allied carrier's or field's too, while the allied commander plans it (ReadDecks, by its key:
        // the decks of its picture are those it commands), exactly as an enemy deck; given back alone should that commander be given
        // up (ReleaseAllies). The aircraft its launches make are the deck's own, homed on it, so what the deck loses and its magazine
        // gives reads back to the campaign by its home tag as before (WatchWings, Wings).)
        public static bool DeckCommanded(ObjectBase deck) => (object)deck != null && CommandedDecks.Count > 0 && CommandedDecks.Contains(deck);

        // (0.24.1's rule "nothing launches from it", for both sides) Whether a launch off `deck` is refused: a field of this
        // battle with its runway out (BattleUnit.RunwayOut; Patches/RunwayOutPatch). The player is told. The commander plans no launch from
        // one (ReadAir's Working) and the game's deck AI is off on it (MissionWriter), so this is the player's panel and a safety net.
        // (Not a helicopter's nor a vertical take-off type's (`typeIni`, BattleFields.LaunchesWithRunwayOut): those
        // need no runway.)
        public static bool RefusesLaunch(ObjectBase deck, string typeIni = null)
        {
            string tag = (object)deck == null ? null : deck._campaignTag;
            BattleUnit field = string.IsNullOrEmpty(tag) || Plan == null ? null : Plan.Units.FirstOrDefault(u => u.RunwayOut && u.Tag == tag);
            if (field == null)
                return false;
            if (VerticalType(typeIni))
                return false;
            // (Once in a while: the game can ask every second, PatrolZone.OnFixedUpdate for a patrol zone attached to the field.)
            // ((Allied battle AI, package 1) Told of his own field only: an ally's deck AI asks for itself.)
            if (Players(field) && (!RunwayOutToldAt.TryGetValue(tag, out float told) || Time.realtimeSinceStartup - told > RunwayOutTellEverySeconds))
            {
                RunwayOutToldAt[tag] = Time.realtimeSinceStartup;
                TellInBattle(deck, $"{field.GroupName}: its runway is out, only helicopters and vertical take-off aircraft can launch from it.");
            }
            return true;
        }

        // (TACTICAL-7) A type that launches with the runway out, by the catalogue (a type it can't read: not one, refused as before).
        private static bool VerticalType(string typeIni)
        {
            if (string.IsNullOrEmpty(typeIni))
                return false;
            try
            {
                return Core.Sim.BattleFields.LaunchesWithRunwayOut(CampaignSession.Sim?.Catalog?.Aircraft(typeIni));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private const float RunwayOutTellEverySeconds = 10;
        private static readonly Dictionary<string, float> RunwayOutToldAt = new Dictionary<string, float>();

        private static void ResetDecks()
        {
            DeckLaunches.Clear();
            RunwayOutToldAt.Clear();
            CommandedDecks.Clear();
            FleeingStations.Clear();
            FleeingWays.Clear();
            DeckTaskOf.Clear();
            SpotterOrbits.Clear();
            OrbitOf.Clear();
            SavedMpaRadius.Clear();
            DeckRefusedTold.Clear();
            AirHomeless.Clear();
            _decksReleased = false;
        }

        // (1.) After ReadAir: the side's decks planned, the commander's launches on them, its aircraft's fuel, state and scouting.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadDecks(string side, BattlePicture picture, double minutes)
        {
            if (!DeckOpsOn)
            {
                // (Its lever out since the last look (DeckLaunchPatch failed in the game's own update): the decks given back all the same, its
                // alerts held on deck aborted.)
                if (!_decksReleased && (CommandedDecks.Count > 0 || DeckLaunches.Count > 0))
                    ReleaseDecks("the carrier ops' lever is out");
                return;
            }
            IUnitCatalog catalog = CampaignSession.Sim.Catalog;
            picture.DeckOps = true;
            var seen = new HashSet<DeckLaunch>();
            foreach (DeckPicture deck in picture.Decks)
            {
                if (!DeckObjects.TryGetValue(deck.Tag, out ObjectBase unit) || (object)unit == null || unit.IsDestroyed)
                    continue;
                // ((Package L2) Nor while it sinks: its launches and strikes stop with it, DeckUnplanned telling why once.)
                deck.Planned = deck.RunsAirOps && deck.Working && !deck.Sinking;
                if (deck.Planned)
                    CommandedDecks.Add(unit);
                // ((Package L1, the second test: the Minsk unplanned at 11 min with no word why) Why a deck stops being planned, once.)
                else if (CommandedDecks.Remove(unit))
                    DeckUnplanned(unit, deck.Name, deck.Working, minutes);
                FlightDeck fd = unit._obp._flightDeck;
                // (The game's own readying of a computer side's launch (its deck's active time off each ready-up,
                // PendingLaunchTask), and its patrol station's radius.)
                deck.ActiveMinutes = fd._activeTime / 60.0;
                deck.MpaRadiusNm = fd._currentMPARadius / UnityPerNm;
                foreach (FlightDeckTask task in fd.FlightDeckTasks.Concat(fd._flightDeckTasksToAdd).ToList())
                {
                    DeckLaunch launch = task?._ltp == null ? null : DeckLaunches.FirstOrDefault(l => l.Ltp == task._ltp);
                    if (launch == null)
                        continue;
                    launch.Seen = true;
                    seen.Add(launch);
                    // (Its aircraft, once made, known by its launch: a helicopter launched for AEW gets no AEW station from the game.)
                    if (task.Vehicle != null)
                        DeckTaskOf[task.Vehicle.GetInstanceID()] = launch.Task == DeckTask.Alert ? DeckTask.Intercept : launch.Task;
                    var pending = task as PendingLaunchTask;
                    bool held = pending != null && !pending.launchAllowed;
                    // (A deck no longer planned (a CVS no longer leading its formation, its deck out): its alerts stood down, aircraft aboard again.)
                    if (!deck.Planned)
                    {
                        if (held && fd.FlightDeckTasks.Contains(task))
                        {
                            fd.abortLaunchTask(pending._uid);
                            Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: air: {deck.Name}'s {launch.Type} on deck alert stood down (its deck no longer the commander's).");
                        }
                        continue;
                    }
                    deck.Tasks.Add(new DeckTaskPicture
                    {
                        Type = launch.Type, Loadout = launch.Loadout, Held = held,
                        Task = held ? DeckTask.Alert : launch.Task == DeckTask.Alert ? DeckTask.Intercept : launch.Task,
                        ReadyInMinutes = pending != null ? Math.Max(0, pending._duration) / 60.0 : 0,
                        // (At night, whether its loadout sees air targets in the dark, as the game's CAP test.)
                        NightAir = !picture.Night || pending?.VehicleType == null || pending._loadoutIndex < 0 || pending._loadoutIndex >= pending.VehicleType.Loadouts.Count
                                   || NightCapable(pending.VehicleType, pending.VehicleType.Loadouts[pending._loadoutIndex], airTargets: true),
                    });
                }
                // (The replacements' orbits, found by their launch on the deck's tasks once the game has made their aircraft.)
                if (SpotterOrbits.Count > 0)
                    foreach (FlightDeckTask task in fd.FlightDeckTasks.Concat(fd._flightDeckTasksToAdd).ToList())
                        if (task?._ltp != null && task.Vehicle != null && SpotterOrbits.TryGetValue(task._ltp, out List<GeoPoint> orbit))
                        {
                            OrbitOf[task.Vehicle.GetInstanceID()] = orbit;
                            SpotterOrbits.Remove(task._ltp);
                        }
            }
            // (Seen and gone: up, or aborted; never seen within PendingLaunchMinutes: dropped by the game.)
            DeckLaunches.RemoveAll(l => l.Side == side && !seen.Contains(l) && (l.Seen || minutes - l.At > PendingLaunchMinutes));
            // (Pruned as the battle goes: a replacement's orbit once its aircraft is made or its launch forgotten
            // (AirLaunches), the launches' aircraft by instance once gone.)
            foreach (LaunchTaskParameters ltp in SpotterOrbits.Keys.Where(k => AirLaunches.All(l => l.Ltp != k)).ToList())
                SpotterOrbits.Remove(ltp);
            if (DeckTaskOf.Count > 0 || OrbitOf.Count > 0)
            {
                var alive = new HashSet<int>(Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects.Where(x => x != null && !x.IsDestroyed).Select(x => x.GetInstanceID()));
                foreach (int id in DeckTaskOf.Keys.Where(k => !alive.Contains(k)).ToList())
                    DeckTaskOf.Remove(id);
                foreach (int id in OrbitOf.Keys.Where(k => !alive.Contains(k)).ToList())
                    OrbitOf.Remove(id);
            }
            bool night = picture.Night;
            foreach (AircraftPicture a in picture.Aircraft)
            {
                if (!AirObjects.TryGetValue(a.Key, out ObjectBase unit) || (object)unit == null || unit.IsDestroyed)
                    continue;
                AircraftSpec spec = catalog.Aircraft(a.Type ?? "");
                a.BingoMinutes = BingoMinutesOf(unit);
                a.Leaving = LeavingNow(unit);
                if (night)
                    a.NightAir = NightAirOf(unit);
                if (OrbitOf.TryGetValue(unit.GetInstanceID(), out List<GeoPoint> ours))
                    a.Orbit = ours;
                else if (a.Campaign && Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag) is BattleUnit planned && planned.Loop != null && planned.Loop.Count > 1)
                    a.Orbit = planned.Loop;
                // (One of its launches the game gave no station (a helicopter launched for AEW: Spawn.SetupAEWLaunch
                // sends it to its ship's default station) known by its launch.)
                if (a.Mission == AirMission.Other && DeckTaskOf.TryGetValue(unit.GetInstanceID(), out DeckTask launched))
                    a.Mission = DeckCommander.MissionOf(launched);
                bool scoutType = spec != null && !spec.Helicopter && !AirPictures.IsFighter(catalog, spec)
                                 && (AirPictures.IsScout(catalog, spec) || spec.Roles.Any(r => r.Equals("AEW", StringComparison.OrdinalIgnoreCase)));
                a.Scout = spec != null && !AirPictures.IsFighter(catalog, spec)
                          && (!spec.Helicopter || a.Mission == AirMission.Aew)
                          && (a.Mission == AirMission.Aew || a.Mission == AirMission.Mpa || a.Mission == AirMission.Search || a.Mission == AirMission.Spotter
                              || a.Campaign && (a.Orbit != null || scoutType));
            }
        }

        // The minutes before an aircraft must turn home: the game's RangeOnMap (Aircraft.UpdateFuelConsumption: the Unity miles it may still
        // fly away and come back; BingoFuel below 0.1) shrinks at about half its speed while it holds a station, so twice the miles at its
        // speed (150 kn at least); infinity with unlimited fuel or when it can't be read.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double BingoMinutesOf(ObjectBase unit)
        {
            try
            {
                float range = unit.RangeOnMap.Value;
                if (unit._unlimitedFuel || range > 1e6f)
                    return double.PositiveInfinity;
                return 2 * Math.Max(0, range / UnityPerNm) / Math.Max(150, unit._velocityInKnots) * 60;
            }
            catch (Exception)
            {
                return double.PositiveInfinity;
            }
        }

        // Going home or done: a deck state (landing, taxiing), its order to return, the game's bingo, no-weapons and return states, sent home
        // by the mod, a campaign flight going home.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LeavingNow(ObjectBase unit)
        {
            int id = unit.GetInstanceID();
            if (!string.IsNullOrEmpty(unit._flightDeckState) || unit.CurrentOrder.Value?.OrderType == Order.Type.ReturnToBase
                || AirSentHome.Contains(id) && !AirHomeless.Contains(id))
                return true;
            string state = unit.StateMachine?.CurrentStateName;
            return state == "BingoFuel" || state == "Winchester" || state == "ReturnToBase" || state == "Destroyed"
                   || !string.IsNullOrEmpty(unit._campaignTag) && GoingHome.Contains(unit._campaignTag);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool NightAirOf(ObjectBase unit)
        {
            try
            {
                return NightSight.OfUnit(unit, airTargets: true);   // (Game 0.9: not the game's own test, which the plain eye now passes. NightSight.)
            }
            catch (Exception)
            {
                return true;
            }
        }

        // (2.) One of the carrier ops commander's orders applied, logged; a failure gives the decks back (the rest of the air goes on).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyDeck(string side, CommandOrder order, double minutes)
        {
            string at = $"{Ai(side)}{minutes:0} min: air: ";
            try
            {
                switch (order)
                {
                    case DeckLaunchOrder launch:
                    {
                        if (!DeckObjects.TryGetValue(launch.DeckTag, out ObjectBase deck) || (object)deck == null || deck.IsDestroyed)
                            return;
                        int launched = 0;
                        for (int i = 0; i < launch.Count && LaunchFromDeck(side, deck, launch, minutes); i++)
                            launched++;
                        string key = $"{launch.DeckTag}|{launch.Type}|{launch.Loadout}|{launch.Task}";
                        if (launched > 0)
                        {
                            DeckRefusedTold.Remove(key);
                            Plugin.Log.LogInfo(at + order.Describe() + (launched == launch.Count ? "." : $"; the deck took {launched} of them."));
                        }
                        else if (DeckRefusedTold.Add(key))
                            Plugin.Log.LogInfo(at + order.Describe() + "; the deck refused it (its magazine or squadron short), tried again each look (not logged again).");
                        return;
                    }
                    case ScrambleOrder scramble:
                    {
                        if (!DeckObjects.TryGetValue(scramble.DeckTag, out ObjectBase deck) || (object)deck == null || deck.IsDestroyed)
                            return;
                        FlightDeck fd = deck._obp._flightDeck;
                        List<(PendingLaunchTask Task, DeckLaunch Launch)> held = fd.FlightDeckTasks.OfType<PendingLaunchTask>()
                            .Select(t => (t, DeckLaunches.FirstOrDefault(l => l.Ltp == t._ltp))).Where(x => x.Item2 != null && !x.t.launchAllowed)
                            .OrderBy(x => x.t._stateMachine?.CurrentState is HandleAwaitSpawnTask ? 0 : 1).ThenBy(x => x.t._duration).ToList();
                        int let = 0;
                        foreach (var (task, launch) in held.Take(scramble.Count))
                        {
                            // (As the deck panel's Launch once readied, which also takes its Launch entry off the task's menu; else let go to
                            // launch as soon as it is ready.)
                            try
                            {
                                if (task._stateMachine?.CurrentState is HandleAwaitSpawnTask)
                                    task.AllowLaunchFunc(null);
                            }
                            catch (ArgumentOutOfRangeException)
                            {
                            }
                            task.launchAllowed = true;
                            launch.Task = DeckTask.Intercept;
                            let++;
                        }
                        Plugin.Log.LogInfo(at + order.Describe() + (let == scramble.Count ? "." : $"; {let} were on deck."));
                        return;
                    }
                    case DeckRecallOrder recall:
                    {
                        Plugin.Log.LogInfo(at + order.Describe() + ".");
                        if (AirObjects.TryGetValue(recall.Key, out ObjectBase aircraft) && (object)aircraft != null && !aircraft.IsDestroyed)
                            SendAirHome(aircraft);
                        return;
                    }
                    case ScoutEvadeOrder evade:
                    {
                        Plugin.Log.LogInfo(at + order.Describe() + ".");
                        if (AirObjects.TryGetValue(evade.Key, out ObjectBase scout) && (object)scout != null && !scout.IsDestroyed)
                            Evade(scout, evade);
                        return;
                    }
                    case ScoutReturnOrder back:
                    {
                        Plugin.Log.LogInfo(at + order.Describe() + ".");
                        if (AirObjects.TryGetValue(back.Key, out ObjectBase scout) && (object)scout != null && !scout.IsDestroyed)
                            Return(scout, back.Orbit);
                        return;
                    }
                    // (Fighters on deck alert blind at night stood down: their held launches aborted, back aboard.)
                    case AlertStandDownOrder down:
                    {
                        if (!DeckObjects.TryGetValue(down.DeckTag, out ObjectBase deck) || (object)deck == null || deck.IsDestroyed)
                            return;
                        FlightDeck fd = deck._obp._flightDeck;
                        int stood = 0;
                        foreach (PendingLaunchTask task in fd.FlightDeckTasks.OfType<PendingLaunchTask>().Where(t => !t.launchAllowed).ToList())
                        {
                            DeckLaunch launch = DeckLaunches.FirstOrDefault(l => l.Ltp == task._ltp && l.Type == down.Type && l.Loadout == down.Loadout);
                            if (launch == null || stood >= down.Count)
                                continue;
                            fd.abortLaunchTask(task._uid);
                            DeckLaunches.Remove(launch);
                            stood++;
                        }
                        Plugin.Log.LogInfo(at + order.Describe() + (stood == down.Count ? "." : $"; {stood} were on deck."));
                        return;
                    }
                    // (What a deck keeps readied for its strikes and hunts: the game readies a computer side's
                    // deck by its own rule (each launch's ready-up less the deck's active time), the plan keeps those aircraft for that loadout.)
                    case DeckReadyOrder ready:
                        Plugin.Log.LogInfo(at + order.Describe() + ".");
                        return;
                }
            }
            catch (Exception e)
            {
                Failed(DeckLever, e);
                ReleaseDecks("its carrier ops failed");
            }
        }

        // A launch the game's way (FlightDeck.createLaunchTask, as ObjectBase.FlightDeckLaunchUnit makes one), with the mission type of the
        // game's own launches for the task; an alert held once readied. True: made.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LaunchFromDeck(string side, ObjectBase deck, DeckLaunchOrder order, double minutes)
        {
            FlightDeck fd = deck._obp?._flightDeck;
            VehicleTypeOnBoard vehicle = fd?._vehiclesOnBoard.FirstOrDefault(v => v != null && v._fileName == order.Type && v.Numbers > 0);
            SeaPower.Squadron squadron = vehicle?.Squadrons.FirstOrDefault(s => s != null && s.Numbers > 0 && s.Callsigns.Count > 0);
            Loadout loadout = vehicle?.Loadouts.FirstOrDefault(l => l != null && string.Equals(l.Name, order.Loadout, StringComparison.OrdinalIgnoreCase));
            if (squadron == null || loadout == null || loadout.Available.Value < 1)
                return false;
            var ltp = new LaunchTaskParameters
            {
                _missionType = order.Task == DeckTask.Cap ? FlightDeckTask.MissionType.CAP
                    : order.Task == DeckTask.Aew ? FlightDeckTask.MissionType.AEW
                    : order.Task == DeckTask.Mpa ? FlightDeckTask.MissionType.MPA : FlightDeckTask.MissionType.Intercept,
            };
            if (fd.createLaunchTask(vehicle, loadout, squadron, squadron.Callsigns[0], ltp, allowLaunch: order.Task != DeckTask.Alert) == null)
                return false;
            DeckLaunches.Add(new DeckLaunch { Ltp = ltp, Side = side, DeckTag = order.DeckTag, Type = order.Type, Loadout = loadout.Name, Task = order.Task, At = minutes });
            return true;
        }

        // A scout backing off: its station out on the way away (a deck's AEW or patrol aircraft), else its way replaced by the point away
        // at its full speed setting (its way and setting saved for its return).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Evade(ObjectBase scout, ScoutEvadeOrder order)
        {
            var to = new GeoPosition(order.To.Lat, GeoPoint.Lon180(order.To.Lon), scout._geoPosition._height);
            if (order.Station && order.DeckTag != null && DeckObjects.TryGetValue(order.DeckTag, out ObjectBase deck) && (object)deck != null && !deck.IsDestroyed
                && deck.Formation != null && deck.Formation.GetStationForUnit(scout) != null)
            {
                ObjectBase leader = deck.Formation.LeaderStation?.UnitObject is ObjectBase l && !l.IsDestroyed ? l : deck;
                var from = new GeoPoint(leader._geoPosition._latitude, leader._geoPosition._longitude);
                // (At its full speed setting too, its own kept for its return.)
                int telegraph = FleeingStations.TryGetValue(scout, out var was) ? was.Telegraph : scout.getTelegraph() + 1;
                FleeingStations[scout] = (deck, (float)GeoPoint.BearingDeg(from, order.To), (float)(GeoPoint.DistanceNm(from, order.To) * UnityPerNm), telegraph);
                PlaceFleeing(scout);
                FullSpeed(scout);
                return;
            }
            List<GeoPosition> way = new List<GeoPosition>();
            try
            {
                way = scout.GetAllWaypointsGeoPositions().Select(w => w.wpGP).ToList();
            }
            catch (Exception)
            {
            }
            if (!FleeingWays.ContainsKey(scout))
                FleeingWays[scout] = (way, scout._geoPosition, scout.getTelegraph() + 1);
            scout.RemoveWaypoints();
            scout.setWaypointTask(to, EvadeWaypoint);
            FullSpeed(scout);
        }

        // Its top speed setting (Aircraft.setTelegraph: the last of its Mach steps).
        private static void FullSpeed(ObjectBase scout)
        {
            if (scout is Aircraft aircraft && aircraft.Ap?._speedValuesInMach != null && aircraft.Ap._speedValuesInMach.Length > 0)
                scout.setTelegraph(aircraft.Ap._speedValuesInMach.Length);
        }

        // (The deck whose AI.UpdateAirStations places the stations of `deck`'s formation (AimsFormation: its leader among
        // the decks aimed, else the first of them by tag), `deck` itself when none.)
        private static ObjectBase AimingDeck(ObjectBase deck) =>
            deck.Formation == null ? deck
                : CapDecks.FirstOrDefault(d => (object)d != null && !d.IsDestroyed && d.Formation == deck.Formation && d._ai != null && AimsFormation(d)) ?? deck;

        // A station scout's station put where it backs off to (the deck's threat bearing set to that way for it alone, as SplitCap does).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlaceFleeing(ObjectBase scout)
        {
            if (!FleeingStations.TryGetValue(scout, out var flee) || (object)flee.Deck == null || flee.Deck.IsDestroyed || flee.Deck.Formation?.GetStationForUnit(scout) == null)
            {
                FleeingStations.Remove(scout);
                return;
            }
            // ((Package L4) Only when not there already: PlaceStation; (package L5) at once, not queued: it backs off from fighters.)
            PlaceStation(flee.Deck, flee.Deck.Formation.GetStationForUnit(scout), flee.Bearing, flee.Unity, now: true);
        }

        // (At every look, after HoldCaps' UpdateAirStations) the stations of the scouts backing off held where they back off to.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldFleeing()
        {
            // (One gone, or going home since (its bingo, sent home, the campaign's bingo): let go, its way home its own.)
            foreach (ObjectBase scout in FleeingStations.Keys.ToList())
                if ((object)scout == null || scout.IsDestroyed || LeavingNow(scout))
                    FleeingStations.Remove(scout);
                else
                    PlaceFleeing(scout);
            foreach (ObjectBase scout in FleeingWays.Keys.Where(s => (object)s == null || s.IsDestroyed || LeavingNow(s)).ToList())
                FleeingWays.Remove(scout);
        }

        // A scout back: its station (the deck's UpdateAirStations), its orbit, or its saved way (else where it was), its speed setting back.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Return(ObjectBase scout, List<GeoPoint> orbit)
        {
            // (Going home meanwhile: its way home left alone.)
            if (LeavingNow(scout))
            {
                FleeingStations.Remove(scout);
                FleeingWays.Remove(scout);
                return;
            }
            if (FleeingStations.TryGetValue(scout, out var flee))
            {
                FleeingStations.Remove(scout);
                ObjectBase aiming = (object)flee.Deck != null && !flee.Deck.IsDestroyed ? AimingDeck(flee.Deck) : null;
                if ((object)aiming != null && aiming._ai != null)
                    PlaceAirStations(aiming);
                if (flee.Telegraph > 0)
                    scout.setTelegraph(flee.Telegraph);
                return;
            }
            if (!FleeingWays.TryGetValue(scout, out var saved))
                return;
            FleeingWays.Remove(scout);
            scout.RemoveWaypoints();
            double height = scout._geoPosition._height;
            bool campaign = !string.IsNullOrEmpty(scout._campaignTag);
            List<GeoPosition> way = orbit != null && orbit.Count > 1 && campaign
                ? Enumerable.Range(0, CampaignOrbitLaps).SelectMany(_ => orbit).Select(p => new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon), height)).ToList()
                : saved.Way.ToList();
            if (way.Count == 0)
                way.Add(saved.From);
            for (int i = 0; i < way.Count; i++)
                scout.setWaypointTask(way[i], $"WP_{i}");
            if (saved.Telegraph > 0)
                scout.setTelegraph(saved.Telegraph);
        }

        // The decks given back to the game: its own launches again (DeckCommanded empty), the commander's launches still on a deck aborted
        // (aircraft and load back aboard, as the game's own abort; its alerts with them), the scouts backing off sent back, the patrol
        // radius as it was. Its aircraft up stay where they are (the game's CAP, AEW and patrol stations: its own logic keeps them from
        // here). Once; logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseDecks(string why)
        {
            if (_decksReleased)
                return;
            _decksReleased = true;
            bool had = CommandedDecks.Count > 0 || DeckLaunches.Count > 0;
            // ((0.25.0, the battle AI's first test) Told only when it had decks in hand: BattleSession.AiNotices.)
            if (had)
                HandedBack(HandBackDecksPart, why);
            CommandedDecks.Clear();
            int aborted = 0;
            try
            {
                foreach (ObjectBase deck in DeckObjects.Values.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                {
                    FlightDeck fd = deck._obp._flightDeck;
                    foreach (PendingLaunchTask task in fd.FlightDeckTasks.OfType<PendingLaunchTask>().Where(t => DeckLaunches.Any(l => l.Ltp == t._ltp)).ToList())
                    {
                        fd.abortLaunchTask(task._uid);
                        aborted++;
                    }
                }
                foreach (ObjectBase scout in FleeingStations.Keys.Concat(FleeingWays.Keys).ToList())
                    if ((object)scout != null && !scout.IsDestroyed)
                        Return(scout, null);
                foreach (var (deck, radius) in SavedMpaRadius)
                    if ((object)deck != null && !deck.IsDestroyed && deck._obp?._flightDeck != null)
                    {
                        deck._obp._flightDeck._currentMPARadius = radius;
                        if (deck._ai != null && deck.Formation != null && AimsFormation(deck))
                            deck._ai.UpdateAirStations();
                    }
            }
            catch (Exception e)
            {
                Failed("giving the decks back to the game", e);
            }
            DeckLaunches.Clear();
            FleeingStations.Clear();
            FleeingWays.Clear();
            SavedMpaRadius.Clear();
            if (had)
                Plugin.Log.LogWarning($"Battle AI: {why}; the decks are the game's own again (its AEW, CAP, interceptor and patrol launches; {aborted} launch(es) of the commander's still on deck aborted).");
        }
    }
}
