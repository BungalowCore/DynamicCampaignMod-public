using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Patches;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    // (0.25, Battle AI overhaul, package K: electronic warfare) The levers of
    // Core/BattleAI/ElectronicWarfare, the computer side only, under their own lever (EwLever, GameFacts.BattleAiEw, Patches/JammerPatch;
    // the game's code, 0.8.5):
    // - why scouts need it: only AEW radiates on its own (AircraftStates' AirborneEarlyWarningOrbit.onEnter: EnableAllRadars); a mission's
    //   aircraft start with their radars off (SceneCreator: RadarsActive false unless written), a deck's launch takes its deck's EMCON
    //   (Spawn: setEMCON(deck's Emcon)), and the game's patrol radar cycle (60 s on, 300 s off) runs only with ExperimentalAircraftAI. The
    //   mission is NOT written for it (MissionWriter untouched: the classic mission stays as it was, and a deck's launch or a campaign
    //   spotter is one lever for all): a scout's radar is set at run time (ScoutRadarOrder: setEMCON(false) and EnableAllRadars to radiate,
    //   DisableAllRadars to stop), its first state kept (ScoutRadarWas) and held each look against the game's own AI (HoldScoutRadars);
    // - a strike's jammers (JamLaunch): launched with it as its escorts (FlightDeckLaunchUnit with their hold point, requireExactLoadout;
    //   AirLaunches, AirMission.Jammer), the commander's from their deck task on (JamOwned: the game's own jammer AI kept off them,
    //   AI.UpdateJammerPositioning, which flies any EW aircraft of a computer side at the nearest ship its table holds, and
    //   AI.UpdateAutoJamming, which jams whatever it holds in range: Patches/JammerPatch); the strike held in the game's WaitForSupportStrike
    //   until they are up or its hold runs out (JamHolds: JammerPatch's onUpdate Prefix), the game's own support strike (CreateSupportAirStrike:
    //   any deck's EW aircraft, its 60 s wait) not made for the commander's strikes; their orbit (JamStep.Station: RemoveWaypoints,
    //   setWaypointTask); jamming (JamStep.On: their offensive ECM switched on, SensorSystem.IsOn as the game's own jammer positioning does,
    //   then setOrder(Order.Type.Jam, GeoPosition): a JamTask at a point, ECM._geoPositionTargeted, at the side's own track of the target,
    //   never a unit); off (ECM.ceaseOffensiveJam, the system back as it was) and home (SendAirHome);
    // - the strobes: each unit's ObjectBase._jamBearings (filled by its ESM's and search radars' scans with the bearing of each jammer
    //   jamming it, ESM.cs and SearchRadar.cs; cleared at every datalink cycle, Taskforce.updateDataLinkStart), sampled every half second
    //   (EwLook) for its ships and its aircraft in the air and kept StrobeMinutes; the bearing only, as the scope shows it;
    // - a ship's own jammer (ShipJamOrder): as a strike's jammer (no game AI jams for a ship: UpdateAutoJamming is for air units only);
    //   its defensive ECM is the game's own (Missile: Enable on a homing missile).
    // Should any of it fail, its lever is left out for the battle (ReleaseEw): the scouts' radars as they were, every jammer it switched
    // on off, its strikes' holds let go, its jammers on a deck not launched and those up home (kept from the game's jammer AI till they
    // land). The air's release (ReleaseAirOps) and the surface's (GiveBackSurface)
    // give back their parts. Classic: none of it.
    internal static partial class BattleSession
    {
        private const string EwLever = "the battle AI's electronic warfare (scouts' radars, jammers, strobes)";
        private const string JammerWaypoint = "Jammer";
        private static bool _ewReleased;

        public static bool EwOn => _commanded != null && !_fellBack && !_ewReleased && !HasFailed(EwLever) && GameFacts.Has(GameFacts.BattleAiEw) && JammerPatch.Works;

        private sealed class JamHold
        {
            public string Side;
            // (Pending: its jammers still to come up, on a deck or not yet found there, counted at each look.)
            public int Number, Expected, Up, Pending;
            // (Its jammers found on a deck, and those of them seen in the air: one found is pending until it
            // has flown or is lost, its deck task gone or not.)
            public readonly HashSet<ObjectBase> Vehicles = new HashSet<ObjectBase>(), Flown = new HashSet<ObjectBase>();
            public double Until;
            public bool Released;
        }

        // The strobes each side took (kept StrobeMinutes and a little), the units sampled for them, by side.
        private static readonly Dictionary<string, List<JamStrobe>> StrobeLog = new Dictionary<string, List<JamStrobe>>();
        private static readonly Dictionary<string, List<(string Tag, string Name, ObjectBase Unit, bool Air)>> EwUnits =
            new Dictionary<string, List<(string, string, ObjectBase, bool)>>();
        // Its scouts' radars: as they were when first set, as it holds them.
        // (With its EMCON flag as it was: a deck's launch has its deck's.)
        private static readonly Dictionary<int, (ObjectBase Aircraft, bool Was, bool Emcon)> ScoutRadarWas = new Dictionary<int, (ObjectBase, bool, bool)>();
        private static readonly Dictionary<int, (ObjectBase Aircraft, bool On)> ScoutRadarHeld = new Dictionary<int, (ObjectBase, bool)>();
        private static readonly HashSet<string> ScoutRadarTold = new HashSet<string>();
        // Its jammer aircraft (the game's jammer AI kept off them), the units it has jamming, each ECM's state before it touched it, its
        // strikes' holds, the strikes whose orbits were told.
        // (JamSeenFlying: those seen in the air, pruned from JamOwned once down again or lost.)
        private static readonly HashSet<ObjectBase> JamOwned = new HashSet<ObjectBase>(), JamSeenFlying = new HashSet<ObjectBase>();
        private static readonly HashSet<ObjectBase> JamOn = new HashSet<ObjectBase>();
        private static readonly Dictionary<SensorSystemECM, bool> EcmWas = new Dictionary<SensorSystemECM, bool>();
        private static readonly Dictionary<AirStrike, JamHold> JamHolds = new Dictionary<AirStrike, JamHold>();
        private static readonly HashSet<(string, int)> JamStationTold = new HashSet<(string, int)>();

        private static void ResetEw()
        {
            StrobeLog.Clear();
            EwUnits.Clear();
            ScoutRadarWas.Clear();
            ScoutRadarHeld.Clear();
            ScoutRadarTold.Clear();
            JamOwned.Clear();
            JamSeenFlying.Clear();
            JamOn.Clear();
            EcmWas.Clear();
            JamHolds.Clear();
            JamStationTold.Clear();
            JamHeldTold.Clear();
            AlliedJams.Clear();
            _alliedJamsFailed = false;
            _ewReleased = false;
        }

        // ---- Patches/JammerPatch's questions (cheap: they run in the game's updates) ----

        // One of the commander's EW aircraft (its strikes' jammers, and any EW aircraft it or its deck plan tasked: a
        // SEAD EA-6B, an escort, a search): the game's own jammer positioning and auto-jamming kept off it.
        internal static bool OwnsJammer(ObjectBase unit) => JamOwned.Count > 0 && (object)unit != null && JamOwned.Contains(unit);

        // One of the commander's strikes: the game's own support (jamming) strike not made for it (its jammers are the commander's).
        // (While its air operations are the commander's, its electronic warfare given back or not: the game's
        // support strike would draw the decks' EW aircraft by its own count, a second owner beside the deck plan's; after a release of the
        // electronic warfare alone its strikes fly without jammers. The air given back: the game's own again.)
        internal static bool OwnsSupport(AirStrike strike) => (object)strike != null && AirOpsOn && (EwOn || _ewReleased) && MadeStrikes.Values.Any(m => m.Strike == strike);

        // A strike still held on deck for its jammers (WaitForSupportStrike's update skipped): until they are up (counted at each look),
        // its hold runs out, its decks are gone or it is called back; then let go once (logged).
        internal static bool HoldsForJammers(AirStrike strike)
        {
            if ((object)strike == null || JamHolds.Count == 0 || !JamHolds.TryGetValue(strike, out JamHold hold) || hold.Released)
                return false;
            string why = !EwOn ? "its electronic warfare given back to the game" : hold.Up >= hold.Expected ? $"its {hold.Up} jammer(s) up"
                : GameTime.missionElapsedTime >= hold.Until ? $"its hold run out ({hold.Up} of its {hold.Expected} jammer(s) up)"
                : hold.Pending <= 0 ? $"no more of its jammers to come ({hold.Up} of its {hold.Expected} up; the others' launches dropped or lost)"
                : strike._participatingAirBases.Count == 0 || strike._retreating || strike._isFinished ? "its decks gone or it was called back" : null;
            if (why == null)
                return true;
            hold.Released = true;
            Plugin.Log.LogInfo($"{Ai(hold.Side)}air: strike {hold.Number} launches: {why}.");
            return false;
        }

        // ---- reads ----

        // (WatchCommander, after its picture) The strobes `side`'s ships and aircraft took: its units noted for the half-second sampling,
        // sampled now too, those of the last StrobeMinutes into the picture.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StrobesFor(string side, BattlePicture picture, Dictionary<string, ObjectBase> alive, double minutes)
        {
            var units = new List<(string, string, ObjectBase, bool)>();
            foreach (BattleUnit u in Plan.Units.Where(u => Commands(side, u) && u.Kind == BattleUnitKind.Ship))
                if (alive.TryGetValue(u.Tag, out ObjectBase ship))
                    units.Add((u.Tag, u.Hull?.Name ?? u.UnitIni ?? u.Tag, ship, false));
            List<Taskforce> tables = TablesOf(side).ToList();
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (aircraft != null && !aircraft.IsDestroyed && aircraft is Aircraft { _isInFlight: true } && tables.Contains(aircraft._taskforce))
                    units.Add((AirKey(aircraft), aircraft._obp?._objectIniName ?? "aircraft", aircraft, true));
            EwUnits[side] = units;
            SampleStrobes(side, minutes);
            if (StrobeLog.TryGetValue(side, out List<JamStrobe> log))
                picture.Strobes.AddRange(log.Where(s => minutes - s.Minutes <= ElectronicWarfare.StrobeMinutes + 1e-9));
        }

        // Each unit's jam bearings now, into the side's log (one a unit and bearing within 5 deg a half minute).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SampleStrobes(string side, double minutes)
        {
            if (!EwUnits.TryGetValue(side, out var units))
                return;
            if (!StrobeLog.TryGetValue(side, out List<JamStrobe> log))
                StrobeLog[side] = log = new List<JamStrobe>();
            log.RemoveAll(s => minutes - s.Minutes > ElectronicWarfare.StrobeMinutes + 1);
            foreach (var (tag, name, unit, air) in units)
            {
                if ((object)unit == null || unit.IsDestroyed || unit._jamBearings == null || unit._jamBearings.Count == 0)
                    continue;
                GeoPoint at = GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude);
                foreach (float heading in unit._jamBearings.ToList())
                {
                    double bearing = ((heading % 360) + 360) % 360;
                    if (log.Any(s => s.Tag == tag && minutes - s.Minutes < 0.5 && Math.Abs(((s.BearingDeg - bearing) % 360 + 540) % 360 - 180) < 5))
                        continue;
                    log.Add(new JamStrobe { Tag = tag, Name = name, Airborne = air, From = at, BearingDeg = bearing, Minutes = minutes });
                }
            }
        }

        // (The Watcher, every half second) The strobes sampled between two looks (the bearings are cleared at every datalink cycle).
        private static void EwLook()
        {
            // ((Allied battle AI, package 2) The allies' jammers asked again, on or held.)
            AlliedJamLook();
            if (_startTime < 0 || EwUnits.Count == 0 || !EwOn)
                return;
            try
            {
                double minutes = (MissionTime - _startTime) / 60.0;
                foreach (string side in EwUnits.Keys.ToList())
                    SampleStrobes(side, minutes);
            }
            catch (Exception e)
            {
                Failed(EwLever, e);
                ReleaseEw("sampling its strobes failed");
            }
        }

        // (PlanAirOps, after its read) Its aircraft's radars and jammers; its jammer aircraft the commander's; its strikes' jammers up.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadEw(string side, BattlePicture picture)
        {
            var up = new Dictionary<int, int>();
            foreach (AircraftPicture a in picture.Aircraft)
            {
                if (!AirObjects.TryGetValue(a.Key, out ObjectBase unit) || (object)unit == null || unit.IsDestroyed || unit._obp == null)
                    continue;
                a.HasRadar = unit._obp._airSearchRadars.Concat(unit._obp._surfaceSearchRadars).Any(r => r != null && !r.Inoperable.Value);
                a.RadarOn = RadarOnNow(unit);
                a.Jammer = unit.HasRole(ObjectBaseParameters.UnitRoles.EW) && Offensive(unit).Count > 0;
                // (An AEW type flying a search or a spotter's orbit: its radar is its sensor, on the whole time.)
                a.AewType = unit.HasRole(ObjectBaseParameters.UnitRoles.AEW);
                // (Any EW aircraft the commander or its deck plan tasked (not the game's own, a campaign raid's): kept
                // from the game's jammer AI, as its strikes' jammers.)
                if (a.Mission == AirMission.Jammer || a.Jammer && (a.Mission != AirMission.Other || AirTasked.ContainsKey(unit.GetInstanceID())))
                {
                    JamOwned.Add(unit);
                    JamSeenFlying.Add(unit);
                }
                if (a.Mission == AirMission.Jammer)
                    up[a.Strike] = (up.TryGetValue(a.Strike, out int n) ? n : 0) + 1;
            }
            // (Those down again (landed) or lost: no longer the commander's.)
            JamOwned.RemoveWhere(u => (object)u == null || u.IsDestroyed || JamSeenFlying.Contains(u) && !(u is Aircraft { _isInFlight: true }));
            JamSeenFlying.RemoveWhere(u => !JamOwned.Contains(u));
            foreach (JamHold hold in JamHolds.Values.Where(h => h.Side == side && !h.Released))
            {
                hold.Up = up.TryGetValue(hold.Number, out int n) ? n : 0;
                // (Still to come: its launches not yet found on a deck, and those found there (now or at an earlier look) neither flown yet
                // nor lost: one whose deck task is gone but not yet in the air (taxiing, taking off) still to come.)
                foreach (ObjectBase deck in DeckObjects.Values.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                    foreach (FlightDeckTask task in deck._obp._flightDeck.FlightDeckTasks.Concat(deck._obp._flightDeck._flightDeckTasksToAdd))
                        if (task?.Vehicle != null && AirTasked.TryGetValue(task.Vehicle.GetInstanceID(), out var t)
                            && t.Side == side && t.Mission == AirMission.Jammer && t.Strike == hold.Number)
                            hold.Vehicles.Add(task.Vehicle);
                foreach (ObjectBase v in hold.Vehicles.Where(v => (object)v != null && !v.IsDestroyed && v is Aircraft { _isInFlight: true }))
                    hold.Flown.Add(v);
                hold.Pending = AirLaunches.Count(l => l.Side == side && l.Mission == AirMission.Jammer && l.Strike == hold.Number)
                               + hold.Vehicles.Count(v => (object)v != null && !v.IsDestroyed && !hold.Flown.Contains(v));
            }
        }

        // (An EW aircraft: the EW role and an offensive jammer aboard (a read failing: none).)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsEwAircraft(ObjectBase unit)
        {
            try
            {
                return (object)unit != null && unit._obp != null && unit.HasRole(ObjectBaseParameters.UnitRoles.EW) && Offensive(unit).Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool RadarOnNow(ObjectBase unit) => unit.IsAirSearchRadarsOn.Value || unit.IsSurfaceSearchRadarsOn.Value;

        // Its offensive jammers (Offensive or Universal ECM, working): what a JamTask jams with.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<SensorSystemECM> Offensive(ObjectBase unit) =>
            unit?._obp?._ecmSystems?.Where(e => e != null && e._ecm?._ep != null && !e.IsDestroyed && !e.Inoperable.Value
                                               && (e._ecm._ep._type == ECMParameters.ECMType.Offensive || e._ecm._ep._type == ECMParameters.ECMType.Universal)).ToList()
            ?? new List<SensorSystemECM>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HasOffensiveJammer(ObjectBase ship) => Offensive(ship).Count > 0;

        // ---- levers ----

        // A strike's jammers launched with it (as its escorts), its hold on deck for them set: how many the decks took.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int LaunchJammers(string side, StrikeOrder order, AirStrike strike, double height, double minutes)
        {
            int launched = 0;
            foreach (JamLaunch launch in order.Jammers)
            {
                if (!DeckObjects.TryGetValue(launch.DeckTag, out ObjectBase deck) || (object)deck == null || deck.IsDestroyed)
                    continue;
                for (int i = 0; i < launch.Count; i++)
                {
                    var ltp = new LaunchTaskParameters();
                    ltp._waypoints.Add(new GeoPosition(launch.HoldAt.Lat, GeoPoint.Lon180(launch.HoldAt.Lon), height));
                    if (!deck.FlightDeckLaunchUnit(launch.Type, ltp, launch.Loadout, requireExactLoadout: true))
                        break;
                    AirLaunches.Add((ltp, side, AirMission.Jammer, order.Number, minutes));
                    launched++;
                }
            }
            if (launched > 0 && order.JamHoldMinutes > 0)
                JamHolds[strike] = new JamHold { Side = side, Number = order.Number, Expected = launched, Pending = launched, Until = GameTime.missionElapsedTime + order.JamHoldMinutes * 60 };
            return launched;
        }

        // A scout's radar, a strike's jammers (ApplyAir).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyEw(string side, CommandOrder order, string at)
        {
            switch (order)
            {
                case ScoutRadarOrder radar:
                {
                    if (!AirObjects.TryGetValue(radar.Key, out ObjectBase aircraft) || (object)aircraft == null || aircraft.IsDestroyed)
                        return;
                    // (Told once a rule: a sweep's turns are not logged.)
                    bool fresh = ScoutRadarTold.Add($"{radar.Key}:{radar.Rule}");
                    if (!radar.Quiet || fresh)
                        Plugin.Log.LogInfo(at + order.Describe() + ".");
                    int id = aircraft.GetInstanceID();
                    if (!ScoutRadarWas.ContainsKey(id))
                        ScoutRadarWas[id] = (aircraft, RadarOnNow(aircraft), aircraft.Emcon.Value);
                    ScoutRadarHeld[id] = (aircraft, radar.On);
                    SetRadars(aircraft, radar.On);
                    return;
                }
                case JamOrder jam:
                {
                    List<ObjectBase> those = jam.Keys.Where(AirObjects.ContainsKey).Select(k => AirObjects[k]).Where(a => (object)a != null && !a.IsDestroyed).ToList();
                    switch (jam.Step)
                    {
                        case JamStep.Station:
                            if (JamStationTold.Add((side, jam.Strike)))
                                Plugin.Log.LogInfo(at + order.Describe() + " (followed as the raid moves; not logged again).");
                            foreach (ObjectBase aircraft in those)
                                if (jam.Stations.TryGetValue(AirKey(aircraft), out GeoPoint to))
                                {
                                    aircraft.RemoveWaypoints();
                                    aircraft.setWaypointTask(new GeoPosition(to.Lat, GeoPoint.Lon180(to.Lon), aircraft._geoPosition._height), JammerWaypoint);
                                }
                            return;
                        case JamStep.On:
                        {
                            int jamming = those.Count(aircraft => JamAt(aircraft, jam.Aim));
                            // ((Allied battle AI, package 2) An allied jammer held clear of the player's units
                            // (JamAt: AlliedJams) is told as that, not as one without a working jammer. None for an enemy side.)
                            int held = AlliedJams.Count == 0 ? 0 : those.Count(aircraft => AlliedJams.TryGetValue(aircraft, out AlliedJam asked) && asked.Held);
                            string others = held == 0 ? "no working jammer on the others"
                                : $"{held} held clear of your units, asked again each half second" + (held < those.Count - jamming ? "; no working jammer on the others" : "");
                            if (!jam.Quiet || jamming < those.Count)
                                Plugin.Log.LogInfo(at + order.Describe() + (jamming < those.Count ? $"; {jamming} of {those.Count} could jam ({others})" : "") + ".");
                            return;
                        }
                        default:
                            Plugin.Log.LogInfo(at + order.Describe() + ".");
                            // (Still the commander's on its way home: the game's jammer positioning would send it back at a ship.)
                            foreach (ObjectBase aircraft in those)
                            {
                                JamOff(aircraft);
                                SendAirHome(aircraft);
                            }
                            return;
                    }
                }
            }
        }

        // (PlanAirOps, after the orders) Its scouts' radars as it set them, against the game's own AI between looks.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldScoutRadars()
        {
            foreach (var (id, (aircraft, on)) in ScoutRadarHeld.ToList())
            {
                if ((object)aircraft == null || aircraft.IsDestroyed || !(aircraft is Aircraft { _isInFlight: true }))
                {
                    ScoutRadarHeld.Remove(id);
                    continue;
                }
                if (RadarOnNow(aircraft) != on)
                    SetRadars(aircraft, on);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetRadars(ObjectBase aircraft, bool on)
        {
            if (on)
            {
                // (Its deck's EMCON lifted first: Spawn gave it the deck's.)
                aircraft.setEMCON(emcon: false);
                aircraft.EnableAllRadars();
            }
            else
            {
                // (Off as EMCON (setEMCON(true): its search radars off and its EMCON flag set, as its deck gave it), so
                // that the game's own AI doesn't switch them on again between looks.)
                aircraft.setEMCON(emcon: true);
                aircraft.DisableAllRadars();
            }
        }

        // (A scout given back: its EMCON flag and its radars as they were when first set.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RestoreRadars(ObjectBase aircraft, bool wasOn, bool wasEmcon)
        {
            aircraft.setEMCON(emcon: wasEmcon);
            if (wasEmcon)
                return;
            if (wasOn)
                aircraft.EnableAllRadars();
            else
                aircraft.DisableAllRadars();
        }

        // `unit`'s offensive jammers on, jamming at `aim` (a point its side holds): the game's own Jam order at a position. False: none.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool JamAt(ObjectBase unit, GeoPoint aim)
        {
            List<SensorSystemECM> ecms = Offensive(unit);
            if (ecms.Count == 0)
                return false;
            // ((Allied battle AI, package 2) An allied jammer: no jam order whose cone holds one of the player's units,
            // and one it has on is stopped (JamHeldClear). An enemy's as before.
            // (Its order kept (AlliedJams), on or held: Core gives a jam order only when it starts or its
            // aim turns and counts a held jammer as on, so it is asked again every half second from here (AlliedJamLook), stopped when
            // the player comes into the cone and started when he is out of it, until the commander orders it off (JamOff).))
            // (One held before (its entry's Held) is asked with the restart margin, whoever gives the order.)
            bool wasHeld = AlliedJams.Count > 0 && AlliedJams.TryGetValue(unit, out AlliedJam before) && before.Held;
            AlliedJam asked = null;
            if (Allies(unit))
                AlliedJams[unit] = asked = new AlliedJam { Aim = aim };
            if (JamHeldClear(unit, aim, restart: wasHeld))
            {
                if (asked != null)
                    asked.Held = true;
                JamStop(unit);
                return false;
            }
            foreach (SensorSystemECM ecm in ecms)
            {
                if (!EcmWas.ContainsKey(ecm))
                    EcmWas[ecm] = ecm.IsOn.Value;
                if (!ecm.IsOn.Value)
                    ecm.IsOn.Value = true;
            }
            unit.setOrder(Order.Type.Jam, new GeoPosition(aim.Lat, GeoPoint.Lon180(aim.Lon), 0), displayOrderText: false);
            JamOn.Add(unit);
            return true;
        }

        // ((Allied battle AI, package 2) Whether an ALLIED unit's jam at `aim` is held: one of the player's ships,
        // surfaced boats or aircraft aloft within its jammers' reach and cone (Core/BattleAI/KeepClear.Jam, on where they are now and on the
        // game's own numbers: ECMParameters._maxRange, _jamConeFov). The game jams every unit in the cone that is not of the jammer's
        // own taskforce, whatever the relation (the game's SensorSystemECM.OnFixedUpdate, 0.9.3), so an ally's jammer would blind the
        // player's radars. Told once a unit and spell. Its reach or cone unreadable: held too (no allied offensive jamming rather than
        // one that can't be judged). False at once for any unit that is not the allied taskforce's.
        // What it does not reach: the game's own jammer AI on an allied EW unit the commander does not own (AI.UpdateJammerPositioning,
        // UpdateAutoJamming: JammerPatch keeps it off the commander's own only).)
        private static readonly HashSet<int> JamHeldTold = new HashSet<int>();

        // (`restart`: asked of a jammer held, to start it again only once every friend is clear of it by
        // KeepClear.JamRestartNm and JamRestartDeg more: its hold and its restart are told once a spell, not at each leg of a racetrack.)
        private static bool JamHeldClear(ObjectBase unit, GeoPoint aim, bool restart = false)
        {
            if (!Allies(unit))
                return false;
            string why;
            try
            {
                why = JamHeldWhy(unit, aim, restart);
            }
            catch (Exception e)
            {
                why = $"its jammer's reach and cone could not be read ({e.GetBaseException().Message})";
            }
            int id = unit.GetInstanceID();
            if (why == null)
            {
                JamHeldTold.Remove(id);
                return false;
            }
            if (JamHeldTold.Add(id))
                Plugin.Log.LogInfo($"{Ai(unit)}{BattleHours() * 60:0} min: {NameOf(unit)} gives no jam order: {why} (the game jams every unit in the cone but the jammer's own side's; "
                                   + "asked again each half second).");
            return true;
        }

        // ((Allied battle AI, package 2) The allies' jam orders as the commander gave them, asked again every
        // half second (the Watcher: EwLook), jamming or held: Core gives a ship's jam order only when it starts or its aim turns, a
        // stand-off jammer's only to members not yet jamming or after a re-aim, and a strike's self-jammers get theirs once as its
        // transit begins (AimStrike); so without this a jammer that started clear went on jamming when the player came into its
        // cone, and one held at its order was never tried again. Each: its aim (a strike's self-jammer: its strike's aim as it is
        // now), and whether it is held. Stopped when one of the player's units is in the cone (JamHeldClear, on where they and the
        // jammer are now), started again when they are out; forgotten when the commander orders it off (JamOff), its unit is gone
        // or landed, its strike over or called back, the allies or the electronic warfare given back. Empty without allies.
        private sealed class AlliedJam
        {
            public GeoPoint Aim;
            public bool Held;
            // A strike's self-jamming striker (the game's own jam order, AirStrike's): its strike.
            public AirStrike Strike;
        }

        private static readonly Dictionary<ObjectBase, AlliedJam> AlliedJams = new Dictionary<ObjectBase, AlliedJam>();
        private static bool _alliedJamsFailed;

        // (AimStrike) An allied strike's self-jamming striker ordered to jam at its strike's aim, or held: kept, to be asked again.
        private static void NoteStrikeJam(ObjectBase jammer, AirStrike strike, GeoPoint aim, bool held)
        {
            if (Allies(jammer))
                AlliedJams[jammer] = new AlliedJam { Aim = aim, Held = held, Strike = strike };
        }

        private static void AlliedJamLook()
        {
            if (AlliedJams.Count == 0 || _startTime < 0)
                return;
            try
            {
                foreach (KeyValuePair<ObjectBase, AlliedJam> entry in AlliedJams.ToList())
                    AskAlliedJam(entry.Key, entry.Value);
            }
            catch (Exception e)
            {
                // (Its own failure: the allies' jammers off and forgotten, the safe side; the enemy's electronic warfare is not touched.)
                foreach (ObjectBase unit in AlliedJams.Keys.ToList())
                    try { StopAlliedJam(unit, AlliedJams[unit]); } catch (Exception) { }
                AlliedJams.Clear();
                if (!_alliedJamsFailed)
                    Plugin.Log.LogWarning($"{AlliedPrefix}asking its jammers again failed ({e.GetBaseException().Message}): they are switched off.");
                _alliedJamsFailed = true;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AskAlliedJam(ObjectBase unit, AlliedJam jam)
        {
            // (A helicopter (no Aircraft to the game) aloft too: AswInFlight.)
            if ((object)unit == null || unit.IsDestroyed || !Allies(unit) || unit.IsAirUnit && !AswInFlight(unit)
                || jam.Strike != null && (jam.Strike._isFinished || jam.Strike._retreating))
            {
                AlliedJams.Remove(unit);
                return;
            }
            if (jam.Strike != null)
                jam.Aim = GameGeo.FromGame(jam.Strike._targetGeoPos._latitude, jam.Strike._targetGeoPos._longitude);
            // (A jammer held asked with the restart margin: started again only once clear of it.)
            bool held = JamHeldClear(unit, jam.Aim, restart: jam.Held);
            if (held == jam.Held)
                return;
            if (held)
            {
                jam.Held = true;
                StopAlliedJam(unit, jam);
                return;
            }
            // (Clear again: started as its order was. JamAt writes its entry anew.)
            if (jam.Strike != null)
            {
                jam.Held = false;
                unit.setOrder(Order.Type.Jam, new GeoPosition(jam.Aim.Lat, GeoPoint.Lon180(jam.Aim.Lon), 0), displayOrderText: false);
            }
            else if (!JamAt(unit, jam.Aim))
                return;
            Plugin.Log.LogInfo($"{Ai(unit)}{BattleHours() * 60:0} min: {NameOf(unit)} jams again: your units are out of its jammer's cone.");
        }

        // An allied jammer stopped while it is held (its order kept: AlliedJams): the commander's jamming switched off (JamStop); a
        // striker's own jam order taken off and, its jam task once run (JamTask.OnExecute: the jamming then lives on its ECM until
        // ECM.ceaseOffensiveJam, game 0.9.3), its offensive jamming ceased, its jammers left on for its own defence.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopAlliedJam(ObjectBase unit, AlliedJam jam)
        {
            if ((object)unit == null || unit.IsDestroyed)
                return;
            if (jam.Strike == null)
            {
                JamStop(unit);
                return;
            }
            unit.setOrder(Order.Type.None, (ObjectBase)null, displayOrderText: false);
            foreach (SensorSystemECM ecm in Offensive(unit))
                ecm._ecm.ceaseOffensiveJam();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string JamHeldWhy(ObjectBase unit, GeoPoint aim, bool restart)
        {
            List<SensorSystemECM> ecms = Offensive(unit);
            if (ecms.Count == 0)
                return null;
            double reachNm = ecms.Max(e => e._ecm._ep._maxRange) / UnityPerNm, coneDeg = ecms.Max(e => e._ecm._ep._jamConeFov);
            if (restart)
                (reachNm, coneDeg) = (reachNm + KeepClear.JamRestartNm, coneDeg + 2 * KeepClear.JamRestartDeg);
            return KeepClear.Jam(FriendsNow(AlliedKeyNow, aircraft: true), GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude), aim, reachNm, coneDeg)?.Text;
        }

        // `unit`'s jamming stopped, its jammers back as they were before the commander switched them on.
        // ((Allied battle AI, package 2) JamOff: by the commander's order, or a release: an allied unit's
        // order forgotten with it (AlliedJams). JamStop: the jamming alone, its order kept (held clear of the player's units).)
        private static void JamOff(ObjectBase unit)
        {
            if ((object)unit != null)
                AlliedJams.Remove(unit);
            JamStop(unit);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void JamStop(ObjectBase unit)
        {
            if (!JamOn.Remove(unit) || (object)unit == null || unit.IsDestroyed)
                return;
            foreach (SensorSystemECM ecm in Offensive(unit))
            {
                ecm._ecm.ceaseOffensiveJam();
                // (A Universal one is also its defensive ECM, which the game switches on itself against a homing missile
                // (Missile: Enable): only its offensive jamming stopped, never switched off.)
                if (EcmWas.TryGetValue(ecm, out bool was) && !was && ecm.IsOn.Value && ecm._ecm._ep._type == ECMParameters.ECMType.Offensive)
                    ecm.Disable();
                EcmWas.Remove(ecm);
            }
        }

        // A ship's own jammer (Apply).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyShipJam(string side, ShipJamOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            if (!EwOn)
                return;
            try
            {
                if (!alive.TryGetValue(order.Tag, out ObjectBase ship) || (object)ship == null || ship.IsDestroyed)
                    return;
                if (!order.Quiet)
                    Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {order.Describe()}.");
                if (order.On)
                    JamAt(ship, order.Aim);
                else
                    JamOff(ship);
            }
            catch (Exception e)
            {
                Failed(EwLever, e);
                ReleaseEw("a ship's jammer failed");
            }
        }

        // ---- releases ----

        // (ReleaseAirOps) Its air part given back: its strikes' holds let go, its jammer aircraft's jamming off (they go home with the
        // release's escorts and searches, still kept from the game's jammer AI on their way), its scouts' radars as they were.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseAirEw()
        {
            try
            {
                foreach (JamHold hold in JamHolds.Values)
                    hold.Released = true;
                foreach (ObjectBase unit in JamOn.Where(u => (object)u != null && u.IsAirUnit).ToList())
                    JamOff(unit);
                // ((Allied battle AI, package 2) And the allies' held stand-off jammers forgotten: no order of
                // the commander's is started again once its air is given back. A strike's self-jammers stay asked: their order is their
                // strike's own, which flies on.)
                foreach (ObjectBase unit in AlliedJams.Where(j => j.Value.Strike == null && (object)j.Key != null && j.Key.IsAirUnit).Select(j => j.Key).ToList())
                    AlliedJams.Remove(unit);
                // ((JamOwned kept: its jammers are sent home by the release, and the game's jammer positioning would turn them back at a
                // ship on their way; the game's own EW aircraft were never in it.))
                foreach (var (aircraft, was, emcon) in ScoutRadarWas.Values)
                    if ((object)aircraft != null && !aircraft.IsDestroyed && aircraft is Aircraft { _isInFlight: true })
                        RestoreRadars(aircraft, was, emcon);
                ScoutRadarHeld.Clear();
                ScoutRadarWas.Clear();
            }
            catch (Exception e)
            {
                Failed("giving the battle AI's air electronic warfare back to the game", e);
            }
        }

        // (GiveBackSurface, ReleaseEw) Its ships' jammers it switched on, off.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseShipJams(string why)
        {
            try
            {
                List<ObjectBase> ships = JamOn.Where(u => (object)u != null && !u.IsAirUnit).ToList();
                foreach (ObjectBase ship in ships)
                    JamOff(ship);
                // ((Allied battle AI, package 2) The allied ships' held jam orders forgotten with them.)
                foreach (ObjectBase ship in AlliedJams.Where(j => (object)j.Key != null && !j.Key.IsAirUnit).Select(j => j.Key).ToList())
                    AlliedJams.Remove(ship);
                if (ships.Count > 0)
                    Plugin.Log.LogInfo($"Battle AI: {why}: {ships.Count} ship jammer(s) it had on switched off.");
            }
            catch (Exception e)
            {
                Failed("switching the battle AI's ship jammers off", e);
            }
        }

        // Its electronic warfare given back to the game for the battle (a lever failed): every part above. Once; logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseEw(string why)
        {
            if (_ewReleased)
                return;
            _ewReleased = true;
            HandedBack(HandBackEwPart, why);
            ReleaseAirEw();
            ReleaseShipJams(why);
            // (Its strikes' jammers no longer flown by it: those still on a deck not launched, those up home, as the air's release does for
            // its escorts.)
            try
            {
                foreach (ObjectBase deck in DeckObjects.Values.Where(d => (object)d != null && !d.IsDestroyed && d._obp?._flightDeck != null))
                {
                    FlightDeck flightDeck = deck._obp._flightDeck;
                    foreach (FlightDeckTask task in flightDeck.FlightDeckTasks.Concat(flightDeck._flightDeckTasksToAdd).ToList())
                    {
                        int at = task?._ltp == null ? -1 : AirLaunches.FindIndex(l => l.Ltp == task._ltp && l.Mission == AirMission.Jammer);
                        if (at < 0)
                            continue;
                        if (task is PendingLaunchTask pending && flightDeck.FlightDeckTasks.Contains(task))
                            flightDeck.abortLaunchTask(pending._uid);
                        else if (task.Vehicle != null)
                            AirTasked[task.Vehicle.GetInstanceID()] = (AirLaunches[at].Side, AirLaunches[at].Mission, AirLaunches[at].Strike);
                        AirLaunches.RemoveAt(at);
                    }
                }
                foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                    if (aircraft != null && !aircraft.IsDestroyed && aircraft is Aircraft { _isInFlight: true } && AirTasked.TryGetValue(aircraft.GetInstanceID(), out var t)
                        && t.Mission == AirMission.Jammer)
                        SendAirHome(aircraft);
            }
            catch (Exception e)
            {
                Failed("sending the battle AI's jammers home", e);
            }
            StrobeLog.Clear();
            EwUnits.Clear();
            Plugin.Log.LogWarning($"Battle AI: {why}; its electronic warfare is the game's own from here (scouts' radars, jammers, the game's support strikes).");
        }
    }
}
