using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using AirMission = DynamicCampaignMod.Core.BattleAI.AirMission;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The battle AI's ASW (0.25, Battle AI overhaul, package D) -----------------------
        // With the battle AI on (_aswOps: its option and the game's members, GameFacts.BattleAiAsw), each look of the commander:
        // 1. before the surface commander, the side's hunts (Core/BattleAI/AswCommander.Hunts) on its submarine contacts and its torpedo
        //    datums (ReadDatums: a torpedo its own table holds, believed hostile, live, first seen with none of our ships or aircraft its
        //    table holds within DatumClearNm: a submarine's launch; aged from then), its ASW groups sent there (BattleCommander's Hunt
        //    posture, the helm's own levers) with their active sonars on near the datum (SonarOrder: ObjectBase.EnableActiveSonars /
        //    DisableActiveSonars, excluding towed arrays, as a waypoint's sonar order does, GoToWaypointTask);
        // 2. after the air commander's look, its ASW aircraft (AswCommander.Air) on its decks read fresh (ReadAsw: every ship and field of
        //    the side with a flight deck holding a type with an ASW loadout, "ASW"/"ASWHunter" as the game's own CheckForUnitLaunch asks
        //    for, ready as the game counts it, VehicleTypeOnBoard.Numbers and Loadout.Available, launches already pending taken off
        //    Numbers by the game itself, FlightDeck.createLaunchTask), its hunts' aircraft up (found on the deck's tasks by their launch,
        //    as the air commander's searches: AswTasked) and the air commander's searches it may pull in, each with its sonobuoys and ASW
        //    weapons (AmmunitionNameToAmmunitionDictionary: Sonobuoy, Torpedo, AirDepthCharge), its way flown or not, going home or not:
        //    - a launch: ObjectBase.FlightDeckLaunchUnit(type, LaunchTaskParameters{_waypoints: the datum}, loadout, requireExactLoadout),
        //      MissionType None (Spawn.onExit's SetupDefaultLaunch: a helicopter off a ship keeps an unreachable station by it until its
        //      pattern is given at the next look; a fixed-wing aircraft flies to the datum), never a formation's station (its HeloASW
        //      stations and their MaritimePatrol dips stay the game's: CheckForUnitLaunch counts only those);
        //    - a pull: the air commander's search marked as the hunt's (AirTasked: AirMission.Hunt, out of SearchAircraft), so that neither
        //      it nor the 0.24.3 watchers send it home after its way, nor count it as a search;
        //    - a pattern: RemoveWaypoints, then a helicopter's dips (ObjectBase.SetDipSonarAtWaypointTask: the player's dip order, a "dip"
        //      waypoint at VeryLow height, its dipping sonar down 120 s there; WatchDips raises one the game leaves down), a patrol aircraft's
        //      sonobuoys (ObjectBase.SetAttackAtWaypointTask(buoy, no target, at, at, 1, after): the player's sonobuoy drop, AttackingState.
        //      DropSonobuoys), each after the last; none left: a waypoint at the datum;
        //    - an attack: RemoveWaypoints, ObjectBase.SetAttackAtWaypointTask(torpedo or depth charge, no target, the side's track position,
        //      ...) (a position attack: the game's DoesEngageRequiresTarget is false for them unless `_targetRequired`), else, its track live,
        //      the 0.24.3 attack order on it (Order.Type.Attack), never while one of the game's own engage tasks or alignments is running;
        //    - home: the air commander's SendAirHome (the game's return to base, once).
        // A failure leaves the lever out for the battle (AswLever) and gives the ASW back to the game (ReleaseAsw: its aircraft home, its
        // launches still on a deck aborted, its sonars off, its groups back to their tasks, the 0.23 charge rule again for the surface
        // commander); so does the commander's fallback. Classic: none of it.
        private const string AswLever = "the battle AI's ASW (hunts: ships, helicopters, patrol aircraft)";
        // A torpedo first seen within DatumClearNm of one of our ships or aircraft its side holds is theirs (a helicopter's drop, a ship's
        // tube), not a submarine's datum; (a datum is put DatumBackNm back along the torpedo's track from where it was
        // first seen, towards its launch (a torpedo is often first seen near the ship it runs at); a false one gives up on its own). A
        // launched patrol aircraft flies out at AswAltitudeFt (its launch waypoint's height, Spawn.onExit's setWaypointTask); a sonobuoy's or
        // an attack's waypoint is flown at the round's own launch altitudes (AttackAtWaypoint: AmmunitionParameters._launchAltitudesInUnity),
        // whatever height it is given (its current one here).
        private const double DatumClearNm = 3, DatumBackNm = 2, AswAltitudeFt = 1000;
        private static bool _aswOps, _aswOpsWritten;

        public static bool AswOn => _aswOps && _commanded != null && !_fellBack && !HasFailed(AswLever) && GameFacts.Has(GameFacts.BattleAiAsw);

        // Torpedo tracks first seen, by side and the torpedo's instance: when, where, and whether it counts as a submarine's datum.
        private static readonly Dictionary<(string Side, int Id), (double At, GeoPoint Where, bool Counts)> TorpedoSeen =
            new Dictionary<(string, int), (double, GeoPoint, bool)>();
        // Its hunts' launches waiting to be found on a deck's tasks, and its hunts' aircraft by instance id; the game units behind the last
        // read's keys; the ships whose active sonars it turned on, by group.
        private static readonly List<(LaunchTaskParameters Ltp, string Side, int Hunt, bool Helo, double At)> AswLaunches =
            new List<(LaunchTaskParameters, string, int, bool, double)>();
        private static readonly Dictionary<int, AswTask> AswTasked = new Dictionary<int, AswTask>();

        // One of its hunts' aircraft: its side, hunt, kind, the battle minute it was found on its deck, and whether it has been up since.
        private sealed class AswTask
        {
            public string Side;
            public int Hunt;
            public bool Helo, Up;
            public double At;
        }
        private static readonly Dictionary<string, ObjectBase> AswObjects = new Dictionary<string, ObjectBase>();
        private static readonly Dictionary<int, List<ObjectBase>> SonarsOn = new Dictionary<int, List<ObjectBase>>();
        // ((Package E) The sides told of their ASW aircraft (once each, not once a battle).)
        private static readonly HashSet<string> AswTold = new HashSet<string>();

        private static void ResetAsw()
        {
            TorpedoSeen.Clear();
            AswLaunches.Clear();
            AswTasked.Clear();
            AswObjects.Clear();
            SonarsOn.Clear();
            AswTold.Clear();
            ChaseCaps.Clear();
            ChaseTold.Clear();
            _aswHomeFailed = false;
            _aswReleasedAt = 0;
            _aswOps = _aswOpsWritten;
        }

        // (1.) Its torpedo datums.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadDatums(string side, BattlePicture picture, double minutes)
        {
            foreach (Taskforce table in TablesOf(side))
            {
                Dictionary<ObjectBase, Vehicle> tracks = table.PlottingTable?.LocalVehicles;
                if (tracks == null)
                    continue;
                foreach (KeyValuePair<ObjectBase, Vehicle> entry in tracks)
                {
                    if (!(entry.Key is Torpedo torpedo) || torpedo.IsDestroyed || entry.Value == null || entry.Value.IsDormant.Value || entry.Value.CurrentRelationship() != RelationsState.Hostile)
                        continue;
                    // ((Allied battle AI, package 2) For the allied key only a torpedo of a side hostile to the allies' by the game's own
                    // relation, whatever its track believes: one of the player's is no submarine's datum to hunt.)
                    if (!Foe(side, torpedo))
                        continue;
                    var key = (side, torpedo.GetInstanceID());
                    if (TorpedoSeen.ContainsKey(key))
                        continue;
                    GeoPosition seen = entry.Value.Position.Value;
                    if (seen._latitude == 0 && seen._longitude == 0)
                        continue;
                    GeoPoint where = GameGeo.FromGame(seen._latitude, seen._longitude);
                    // (Ours near it as its table has them: a ship's or an aircraft's torpedo, not a submarine's.)
                    bool ours = tracks.Any(t => (object)t.Key != null && !t.Key.IsDestroyed && t.Key.isUnit() && !(t.Key is Submarine) && t.Value != null && !t.Value.IsDormant.Value
                                                && t.Value.CurrentRelationship() == RelationsState.Hostile && t.Value.Position.Value is GeoPosition p
                                                && GeoPoint.DistanceNm(where, GameGeo.FromGame(p._latitude, p._longitude)) <= DatumClearNm);
                    // (Back along its track towards where it came from: its table's own estimate of its course.)
                    Vector3 v = entry.Value.UnityVelocityVector;
                    if (new Vector2(v.x, v.z).magnitude / UnityPerKnot >= 0.5)
                        where = GeoPoint.Offset(where, (Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg + 540) % 360, DatumBackNm);
                    TorpedoSeen[key] = (minutes, where, !ours);
                    if (!ours)
                        Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: ASW: {side} sees a torpedo at {where} with none of the enemy's ships or aircraft near: a submarine's datum.");
                }
            }
            foreach (var entry in TorpedoSeen.Where(e => e.Key.Side == side && e.Value.Counts))
                picture.SubDatums.Add(new ContactPicture
                {
                    Key = $"torpedo:{entry.Key.Id}", Kind = TrackKind.Submarine, Position = entry.Value.Where, AgeMinutes = Math.Max(0, minutes - entry.Value.At), Classified = true,
                    Name = "torpedo datum",
                });
        }

        // (1.) Its hunts at this look (before the surface commander, which sails the groups they take).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlanHunts(string side, BattlePicture picture, CommanderMemory memory, double minutes)
        {
            ReadDatums(side, picture, minutes);
            foreach (CommandOrder order in AswCommander.Hunts(picture, memory))
                Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {order.Describe()}.");
        }

        // (2.) Its ASW aircraft at this look: read, planned, applied.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlanAsw(string side, BattlePicture picture, CommanderMemory memory, Dictionary<string, ObjectBase> alive, double minutes)
        {
            if (!memory.Asw.Hunts.Values.Any(h => !h.Over) && !AswTasked.Values.Any(t => t.Side == side))
                return;
            ReadAsw(side, picture, alive, minutes);
            if (AswTold.Add(side))
            {
                Plugin.Log.LogInfo($"{Ai(side)}the ASW commander has {picture.AswDecks.Count} deck(s) with ASW aircraft for {side}: "
                                   + string.Join(", ", picture.AswDecks.Select(d => $"{d.Name} ({string.Join(", ", d.Aboard.Select(a => $"{a.Count} {a.Type}"))})")) + ".");
            }
            foreach (CommandOrder order in AswCommander.Air(picture, memory))
                ApplyAsw(side, picture, memory, order, alive, minutes);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadAsw(string side, BattlePicture picture, Dictionary<string, ObjectBase> alive, double minutes)
        {
            Core.Data.IUnitCatalog catalog = CampaignSession.Sim.Catalog;
            AswObjects.Clear();
            var decks = new List<ObjectBase>();
            foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Field)))
            {
                if (!alive.TryGetValue(planned.Tag, out ObjectBase unit) || unit._obp?._flightDeck == null || unit._obp._flightDeck._aiDisabled)
                    continue;
                FlightDeck deck = unit._obp._flightDeck;
                var read = new AirPictures.DeckRead
                {
                    Tag = planned.Tag, Nation = planned.Nation, Position = GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude),
                    Name = planned.Kind == BattleUnitKind.Field ? planned.GroupName : planned.Hull?.Name ?? catalog.DisplayName(planned.UnitIni),
                    Kind = planned.Kind == BattleUnitKind.Field ? DeckKind.Airfield : unit._obp._unitRoles.Contains(ObjectBaseParameters.UnitRoles.Carrier) ? DeckKind.Carrier : DeckKind.Cvs,
                    Working = !deck.Inoperable.Value,
                };
                foreach (VehicleTypeOnBoard vehicle in deck._vehiclesOnBoard.Where(v => v != null && v.Numbers > 0 && (v._objectType == ObjectBase.ObjectType.Aircraft || v._objectType == ObjectBase.ObjectType.Helicopter)))
                {
                    var aboard = new AirPictures.AboardRead { Type = vehicle._fileName, Count = vehicle.Numbers };
                    foreach (Loadout loadout in vehicle.Loadouts.Where(l => l != null && !string.IsNullOrEmpty(l.Name) && AirRoles.Of(l.Name) == AirRole.Asw))
                        aboard.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = Math.Min(vehicle.Numbers, loadout.Available.Value) });
                    if (aboard.Loadouts.Count > 0)
                        read.Aboard.Add(aboard);
                }
                if (read.Aboard.Count == 0)
                    continue;
                picture.AswDecks.Add(AirPictures.Deck(catalog, read));
                decks.Add(unit);
            }
            // Its launches found on its decks' tasks: (every flight deck of the side, not only those still holding an ASW
            // type: the game takes an aircraft off Numbers as it makes its launch task (FlightDeck.createLaunchTask; abortLaunchTask adds it
            // back), so a deck's last helicopter leaves its deck out of AswDecks.)
            if (AswLaunches.Count > 0)
                foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Field)))
                {
                    if (!alive.TryGetValue(planned.Tag, out ObjectBase unit) || unit._obp?._flightDeck == null)
                        continue;
                    FlightDeck deck = unit._obp._flightDeck;
                    foreach (FlightDeckTask task in deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd))
                    {
                        if (task?._ltp == null || task.Vehicle == null)
                            continue;
                        int found = AswLaunches.FindIndex(l => l.Ltp == task._ltp);
                        if (found < 0)
                            continue;
                        AswTasked[task.Vehicle.GetInstanceID()] = new AswTask { Side = AswLaunches[found].Side, Hunt = AswLaunches[found].Hunt, Helo = AswLaunches[found].Helo, At = minutes };
                        AswLaunches.RemoveAt(found);
                    }
                }
            AswLaunches.RemoveAll(l => minutes - l.At > PendingLaunchMinutes);
            picture.AswPending.AddRange(AswLaunches.Where(l => l.Side == side).Select(l => (l.Hunt, l.Helo)));
            // Its hunts' aircraft up, and the air commander's searches it may pull in (with sonobuoys or ASW weapons). (A
            // hunt's aircraft found but not yet up (taxiing, on the elevator, launching) is pending still, as the air commander's searches
            // (AirOps.ReadAir): no second launch meanwhile; one back aboard after flying (landed) or never up within PendingLaunchMinutes is
            // forgotten.)
            List<Taskforce> tables = TablesOf(side).ToList();
            var listed = new HashSet<int>();
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                if ((object)aircraft == null)
                    continue;
                listed.Add(aircraft.GetInstanceID());
                // (One of its hunts' aircraft destroyed: forgotten.)
                if (aircraft == null || aircraft.IsDestroyed)
                {
                    AswTasked.Remove(aircraft.GetInstanceID());
                    continue;
                }
                if (!tables.Contains(aircraft._taskforce))
                    continue;
                int id = aircraft.GetInstanceID();
                bool ours = AswTasked.TryGetValue(id, out AswTask tasked) && tasked.Side == side;
                if (!AswInFlight(aircraft))
                {
                    if (!ours)
                        continue;
                    if (tasked.Up || minutes - tasked.At > PendingLaunchMinutes)
                        AswTasked.Remove(id);
                    else
                        picture.AswPending.Add((tasked.Hunt, tasked.Helo));
                    continue;
                }
                if (ours)
                    tasked.Up = true;
                bool search = !ours && AirOpsOn && AirTasked.TryGetValue(id, out var air) && air.Side == side && air.Mission == AirMission.Search;
                if (!ours && !search)
                    continue;
                int buoys = 0, weapons = 0;
                foreach (KeyValuePair<string, Ammunition> ammo in aircraft.AmmunitionNameToAmmunitionDictionary)
                {
                    Ammunition.Type type = ammo.Value?._ap?._type ?? Ammunition.Type.Unknown;
                    if (type == Ammunition.Type.Sonobuoy)
                        buoys += aircraft.getAmmunitionAmountByName(ammo.Key);
                    else if (type == Ammunition.Type.Torpedo || type == Ammunition.Type.AirDepthCharge)
                        weapons += aircraft.getAmmunitionAmountByName(ammo.Key);
                }
                string state = aircraft.StateMachine?.CurrentStateName;
                string key = AirKey(aircraft);
                AswObjects[key] = aircraft;
                picture.AswAir.Add(new AswAircraftPicture
                {
                    Key = key, Type = aircraft._obp?._objectIniName, Hunt = ours ? tasked.Hunt : (int?)null, Helicopter = aircraft is Helicopter,
                    // ((1.0.1 aswflank) A helicopter's dipping sonar as the game's own Helicopter code finds it (_towedSonarSystems,
                    // _isDippingSonar): none (an SH-2F, an SH-60B), a sonobuoy line instead of dips.)
                    Dips = !(aircraft is Helicopter) || aircraft._obp?._towedSonarSystems?.Any(s => s != null && s._isDippingSonar) != false,
                    Mission = ours ? AirMission.Hunt : AirMission.Search, Position = GameGeo.FromGame(aircraft._geoPosition._latitude, aircraft._geoPosition._longitude),
                    Buoys = buoys, Weapons = weapons, Idle = aircraft.GetNumberOfWaypoints() == 0, Busy = aircraft._currentEngageTasks.Count > 0 || aircraft.Aligning,
                    Leaving = AirSentHome.Contains(id) || aircraft.CurrentOrder.Value?.OrderType == Order.Type.ReturnToBase
                              || state == "BingoFuel" || state == "Winchester" || state == "ReturnToBase" || state == "Destroyed",
                    // ((Package L2) Its deck and its fuel, for its relief before bingo.)
                    HomeTag = aircraft._homeBase?._campaignTag, BingoMinutes = BingoMinutesOf(aircraft),
                });
            }
            // (Its hunts' aircraft not in the game's aircraft list: gone after flying (Up), or past the launch's
            // deadline (found + PendingLaunchMinutes), forgotten; else still readying on a deck, pending.)
            foreach (var entry in AswTasked.Where(e => e.Value.Side == side && !listed.Contains(e.Key)).ToList())
            {
                if (entry.Value.Up || minutes - entry.Value.At > PendingLaunchMinutes)
                    AswTasked.Remove(entry.Key);
                else
                    picture.AswPending.Add((entry.Value.Hunt, entry.Value.Helo));
            }
        }

        private static bool AswInFlight(ObjectBase unit) => unit is Helicopter helo ? helo._isInFlight : unit is Aircraft plane && plane._isInFlight;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyAsw(string side, BattlePicture picture, CommanderMemory memory, CommandOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            string at = $"{Ai(side)}{minutes:0} min: ";
            switch (order)
            {
                case AswLaunchOrder launch:
                {
                    if (!alive.TryGetValue(launch.DeckTag, out ObjectBase deck) || deck._obp?._flightDeck == null)
                        return;
                    var ltp = new LaunchTaskParameters();
                    ltp._waypoints.Add(new GeoPosition(launch.Datum.Lat, GeoPoint.Lon180(launch.Datum.Lon), AswAltitudeFt * FeetToHeight));
                    bool launched = deck.FlightDeckLaunchUnit(launch.Type, ltp, launch.Loadout, requireExactLoadout: true);
                    if (launched)
                        AswLaunches.Add((ltp, side, launch.Hunt, launch.Helo, minutes));
                    Plugin.Log.LogInfo(at + launch.Describe() + (launched ? "." : "; the game launched none (tried again at a later look)."));
                    return;
                }
                case AswPullOrder pull:
                {
                    if (!AswObjects.TryGetValue(pull.Key, out ObjectBase aircraft))
                        return;
                    int id = aircraft.GetInstanceID();
                    AswTasked[id] = new AswTask { Side = side, Hunt = pull.Hunt, Helo = false, At = minutes, Up = true };
                    AirTasked[id] = (side, AirMission.Hunt, 0);
                    SearchAircraft.Remove(id);
                    Plugin.Log.LogInfo(at + pull.Describe() + ".");
                    return;
                }
                case AswPatternOrder pattern:
                {
                    if (!AswObjects.TryGetValue(pattern.Key, out ObjectBase aircraft) || pattern.Points.Count == 0)
                        return;
                    aircraft.RemoveWaypoints();
                    int laid = 0;
                    VisualActionTask after = null;
                    if (pattern.Helo)
                        foreach (GeoPoint p in pattern.Points)
                        {
                            after = aircraft.SetDipSonarAtWaypointTask(GameGeo.Position(p), after);
                            if ((object)after == null)
                                break;
                            laid++;
                        }
                    else if (pattern.Buoys && BuoyOf(aircraft) is string buoy)
                        foreach (GeoPoint p in pattern.Points)
                        {
                            GeoPosition there = new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon), aircraft._geoPosition._height);
                            after = aircraft.SetAttackAtWaypointTask(buoy, null, there, there, 1, after);
                            if ((object)after == null)
                                break;
                            laid++;
                        }
                    if (laid == 0)
                        aircraft.setWaypointTask(new GeoPosition(pattern.Points[0].Lat, GeoPoint.Lon180(pattern.Points[0].Lon), aircraft._geoPosition._height), "Hunt");
                    if (pattern.Fresh)
                        Plugin.Log.LogInfo(at + pattern.Describe() + (laid == pattern.Points.Count || !pattern.Helo && !pattern.Buoys ? "." : $"; {laid} of them given (an orbit at the datum when none)."));
                    return;
                }
                case AswAttackOrder attack:
                {
                    // (No attack given: the commander's memory of it given back, AswAirMemory.AttackRefused.)
                    string weapon = AswObjects.TryGetValue(attack.Key, out ObjectBase aircraft) && !(aircraft._currentEngageTasks.Count > 0 || aircraft.Aligning) ? WeaponOf(aircraft) : null;
                    if (weapon == null)
                    {
                        memory.Asw.AirOf(attack.Key).AttackRefused();
                        return;
                    }
                    // ((Allied battle AI, package 2) No torpedo nor depth charge dropped with one of the player's
                    // submarines within the keep-clear radius of the point, as they are now (Core's rule, KeepClear.Asw; the ASW
                    // commander asked it of this look's picture already): its pattern goes on, the attack given back to its memory.
                    // Never for an enemy side.)
                    if (HeldClearAsw(side, attack.At) is KeepClear.Held clear)
                    {
                        memory.Asw.AirOf(attack.Key).AttackRefused();
                        Plugin.Log.LogInfo(at + attack.Describe() + $"; holds its fire: {clear.Text}.");
                        return;
                    }
                    GeoPosition there = new GeoPosition(attack.At.Lat, GeoPoint.Lon180(attack.At.Lon), aircraft._geoPosition._height);
                    aircraft.RemoveWaypoints();
                    bool given = (object)aircraft.SetAttackAtWaypointTask(weapon, null, there, there, 1, null) != null;
                    // (A weapon that needs a target (_targetRequired): the attack order on it, its side's track live as the order was planned.)
                    if (!given && alive.TryGetValue(attack.TargetKey, out ObjectBase target))
                        given = AttackOrder(aircraft, target);
                    if (!given)
                        memory.Asw.AirOf(attack.Key).AttackRefused();
                    Plugin.Log.LogInfo(at + attack.Describe() + (given ? $" with its {weapon}." : "; the game took no attack order (its pattern given again)."));
                    return;
                }
                // ((Package L2) A hunt helicopter drawn back from fighters: its dips dropped, one waypoint at its ship (its pattern given again
                // by the commander once clear).)
                case AswWithdrawOrder back:
                {
                    Plugin.Log.LogInfo(at + back.Describe() + ".");
                    if (AswObjects.TryGetValue(back.Key, out ObjectBase aircraft))
                    {
                        aircraft.RemoveWaypoints();
                        aircraft.setWaypointTask(new GeoPosition(back.To.Lat, GeoPoint.Lon180(back.To.Lon), aircraft._geoPosition._height), "Withdraw");
                    }
                    return;
                }
                case AswHomeOrder home:
                {
                    Plugin.Log.LogInfo(at + home.Describe() + ".");
                    if (AswObjects.TryGetValue(home.Key, out ObjectBase aircraft))
                    {
                        SendAirHome(aircraft);
                        AswTasked.Remove(aircraft.GetInstanceID());
                    }
                    return;
                }
                default:
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    return;
            }
        }

        // (The Watcher, every half second) After the ASW is given back, for PendingLaunchMinutes: its hunts' aircraft that were still on a
        // deck then (taxiing, launching: found on the decks' tasks) sent home once in the air, each once (as the air commander's
        // HomeAfterRelease): never left hovering by their ship or circling a datum.
        private static double _aswReleasedAt;
        private static bool _aswHomeFailed;

        private static void AswLook()
        {
            if (_aswOps || !_aswOpsWritten || _aswHomeFailed || _startTime < 0 || AswTasked.Count == 0 && AswLaunches.Count == 0 || !GameFacts.Has(GameFacts.BattleAiAsw))
                return;
            try
            {
                HomeAswAfterRelease();
            }
            catch (Exception e)
            {
                _aswHomeFailed = true;
                Failed("sending the ASW commander's aircraft home after the release", e);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HomeAswAfterRelease()
        {
            double minutes = (MissionTime - _startTime) / 60.0;
            if (minutes - _aswReleasedAt > PendingLaunchMinutes)
                return;
            if (AswLaunches.Count > 0)
                foreach (ObjectBase deck in Singleton<ObjectsManager>.Instance._listOfAllUnits.Where(u => u != null && !u.IsDestroyed && u._obp?._flightDeck != null))
                    foreach (FlightDeckTask task in deck._obp._flightDeck.FlightDeckTasks.Concat(deck._obp._flightDeck._flightDeckTasksToAdd).ToList())
                    {
                        int found = task?._ltp == null || task.Vehicle == null ? -1 : AswLaunches.FindIndex(l => l.Ltp == task._ltp);
                        if (found < 0)
                            continue;
                        AswTasked[task.Vehicle.GetInstanceID()] = new AswTask { Side = AswLaunches[found].Side, Hunt = AswLaunches[found].Hunt, Helo = AswLaunches[found].Helo, At = minutes };
                        AswLaunches.RemoveAt(found);
                    }
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (aircraft != null && !aircraft.IsDestroyed && AswInFlight(aircraft) && !AirSentHome.Contains(aircraft.GetInstanceID())
                    && AswTasked.ContainsKey(aircraft.GetInstanceID()) && SendAirHome(aircraft))
                    Plugin.Log.LogInfo($"{Ai(aircraft)}{minutes:0.0} min: ASW: {NameOf(aircraft)}, launched for a hunt as the ASW was given back to the game, sent home.");
        }

        // Its sonobuoys' ammunition with rounds left (null: none); its ASW weapon (a torpedo first, else a depth charge).
        private static string BuoyOf(ObjectBase aircraft) => AmmoOf(aircraft, Ammunition.Type.Sonobuoy);

        private static string WeaponOf(ObjectBase aircraft) => AmmoOf(aircraft, Ammunition.Type.Torpedo) ?? AmmoOf(aircraft, Ammunition.Type.AirDepthCharge);

        private static string AmmoOf(ObjectBase aircraft, Ammunition.Type type) =>
            aircraft.AmmunitionNameToAmmunitionDictionary.Where(e => e.Value?._ap?._type == type && aircraft.getAmmunitionAmountByName(e.Key) > 0)
                .Select(e => e.Key).OrderBy(n => n, StringComparer.Ordinal).FirstOrDefault();

        // (BattleSession.Commander's Apply) A hunting group's active sonars: on, every ship of it (EnableActiveSonars, towed arrays excluded,
        // as a waypoint's sonar order); off, those it turned on.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Sonars(GroupPicture group, Dictionary<string, ObjectBase> alive, bool active)
        {
            if (active)
            {
                var on = new List<ObjectBase>();
                foreach (UnitPicture unit in group.Units.Where(u => u.Sonar))
                    if (alive.TryGetValue(unit.Tag, out ObjectBase ship) && !ship.IsDestroyed && ship._obp?._activeSonarSystems?.Count > 0)
                    {
                        ship.EnableActiveSonars(excludeTowed: true, voiceover: false, formationCheck: false);
                        on.Add(ship);
                    }
                SonarsOn[group.Id] = on;
                return;
            }
            if (SonarsOn.TryGetValue(group.Id, out List<ObjectBase> turned))
                foreach (ObjectBase ship in turned.Where(s => (object)s != null && !s.IsDestroyed))
                    ship.DisableActiveSonars(excludeTowed: true, voiceover: false, formationCheck: false);
            SonarsOn.Remove(group.Id);
        }

        // --- (1.0.1 aswflank; Levenna: "ASW ships at flank a few nm off a submarine") The game's own chase held to the hunt's telegraph ---
        // The game gives a submarine on a side's table to its nearest ASW-station ship (UnitFormation.CheckASWAssignment), whose
        // VesselStates.ClassifySubmergedContact steers at the boat's true position at flank (telegraph 5) until about 3 nm off it. Its chase
        // stays (it is how that ship classifies, identifies and attacks the boat: AI._contactsToInvestigate, which the convoy leash's Drop
        // would take from it); only its speed is held, for a ship of one of the side's groups on a hunt (Posture.Hunt), to its hunt's own
        // telegraph (AswCommander.ChaseCap: Ahead Full beyond 8 nm of the datum, the doctrine's sonar speed within): Patches/HuntChasePatch
        // clamps the state's own speed request during its step (Vessel.setTelegraph), only ever lowering it. Noted at each look of the side
        // (NoteChaseCaps), cleared with the ASW's release.
        private static readonly Dictionary<ObjectBase, (string Side, int Cap)> ChaseCaps = new Dictionary<ObjectBase, (string, int)>();
        private static readonly HashSet<ObjectBase> ChaseTold = new HashSet<ObjectBase>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteChaseCaps(string side, BattlePicture picture, CommanderMemory memory, Dictionary<string, ObjectBase> alive)
        {
            foreach (ObjectBase ship in ChaseCaps.Where(e => e.Value.Side == side).Select(e => e.Key).ToList())
                ChaseCaps.Remove(ship);
            foreach (GroupPicture group in picture.Groups.Where(g => g.Commanded))
                if (memory.Groups.TryGetValue(group.Id, out GroupMemory held) && AswCommander.ChaseCap(held) is int cap)
                    foreach (UnitPicture unit in group.Units)
                        if (alive.TryGetValue(unit.Tag, out ObjectBase ship) && ship is Vessel && !ship.IsDestroyed)
                            ChaseCaps[ship] = (side, cap);
        }

        // (Patches/HuntChasePatch, before each step of the game's chase) The telegraph a hunt's ship is held to in it (null: none, the
        // game's own); the patch clamps the step's own request to it (one stable request: no second speed order a step).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int? ChaseCapOf(Vessel vessel)
        {
            if (ChaseCaps.Count == 0 || (object)vessel == null || !ChaseCaps.TryGetValue(vessel, out var held) || vessel._ai?._objectToClassify == null)
                return null;
            return held.Cap;
        }

        // (Patches/HuntChasePatch) A clamp made: told once a ship.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ChaseCapped(Vessel vessel, int cap)
        {
            if (ChaseTold.Add(vessel) && ChaseCaps.TryGetValue(vessel, out var held))
                Plugin.Log.LogInfo($"{Ai(held.Side)}ASW: {(string.IsNullOrEmpty(vessel._campaignTag) ? vessel.name : vessel._campaignTag)} chases its submarine at its hunt's "
                                   + $"telegraph {cap}, not the game's flank, {BattleHours() * 60:0} min in.");
        }

        // The ASW given back to the game: its aircraft home, its launches still on a deck aborted, its sonars off, its groups' hunts dropped
        // (the surface commander's 0.23 charge rule again: CommanderMemory.Asw.Ran false). Once; logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseAsw(string why)
        {
            if (!_aswOps)
                return;
            _aswOps = false;
            HandedBack(HandBackAswPart, why);
            ChaseCaps.Clear();
            foreach (CommanderMemory memory in Commanders.Values)
            {
                memory.Asw.Ran = false;
                memory.Asw.GroupHunts.Clear();
            }
            _aswReleasedAt = _startTime < 0 ? 0 : (MissionTime - _startTime) / 60.0;
            int home = 0;
            try
            {
                foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                    if (aircraft != null && !aircraft.IsDestroyed && AswInFlight(aircraft) && AswTasked.ContainsKey(aircraft.GetInstanceID()) && SendAirHome(aircraft))
                        home++;
                // (Its launches still on a deck, found or not: aborted, the aircraft and its load back aboard, as the game's own abort.)
                foreach (ObjectBase deck in Singleton<ObjectsManager>.Instance._listOfAllUnits.Where(u => u != null && !u.IsDestroyed && u._obp?._flightDeck != null))
                {
                    FlightDeck flightDeck = deck._obp._flightDeck;
                    foreach (FlightDeckTask task in flightDeck.FlightDeckTasks.ToList())
                        if (task is PendingLaunchTask pending && task._ltp != null
                            && (AswLaunches.Any(l => l.Ltp == task._ltp) || task.Vehicle != null && AswTasked.ContainsKey(task.Vehicle.GetInstanceID())))
                            flightDeck.abortLaunchTask(pending._uid);
                }
            }
            catch (Exception e)
            {
                Failed("giving the ASW back to the game", e);
            }
            SonarsOff();
            Plugin.Log.LogWarning($"Battle AI: {why}; the ASW is the game's own from here ({home} hunt aircraft sent home).");
        }

        // (The active sonars its hunts turned on, off again, ship by ship in its own try: on the ASW's
        // release, and on the surface part's (ReleaseSurface, FallBack: GiveBackSurface), whose groups get no sonar order any more.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SonarsOff()
        {
            foreach (var entry in SonarsOn.ToList())
                foreach (ObjectBase ship in entry.Value.Where(s => (object)s != null && !s.IsDestroyed))
                    try { ship.DisableActiveSonars(excludeTowed: true, voiceover: false, formationCheck: false); }
                    catch (Exception e) { Failed("switching the hunts' active sonars off", e); }
            SonarsOn.Clear();
        }
    }
}
