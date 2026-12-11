using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- Threat-axis stations (0.25, Battle AI overhaul, package H: Core/BattleAI/ThreatStations) ------------------------------------
        // A StationOrder's escorts moved to their stations in their own formation: UnitFormation.ChangeStationPosition(station, vector),
        // which sets Station.StationPosition and gives the ship SetRelativeWaypointTask(vector, leader, rotates: the formation's
        // RotateStationsAroundLeader, the mission's RotateStationsWithLeader: MissionWriter), relative to its leader's heading as the convoy
        // turns' stations are. ((Package L4) A true bearing is placed north-referenced (the station's rotationOverride
        // (on, not rotating), as the game's threat-bearing stations and the decoy picket's): a turn of the leader needs no new placing, which
        // left a waypoint task's listeners behind in the game each time (once every 15 deg of turn before); placed again only as the water
        // on its bearing changes (HelmReach), never while its group's defensive turn is held (DefendLeaderOf), and only when it moves
        // (MoveStation).) A bearing off the bow is the formation's own rotation's. Each ship's
        // station as the formation had it is kept the first time it is moved, and put back when the ship leaves the slots, on a Release,
        // on a failure of the lever or a surface release (ReleaseStations, GiveBackSurface), before package E's decoy takes the ship
        // (StationOff, PlaceDecoy: one picket owner). Never a ship in another formation, the decoy's picket, nor one its formation has
        // acting on its own (Station.UnitActsIndependently: the game's own ASW prosecution, UnitFormation.CheckASWAssignment);
        // (never the formation's leader nor the ship on its LeaderStation (one promoted when its leader sank: dropped, never put back),
        // nor a station that doesn't turn with its leader: Leads, Movable). Its own lever:
        // its own try/catch, gated by the formation members GameFacts.Convoys registers (ChangeStationPosition, GetStationForUnit, Station's).
        private const string StationLever = "the battle AI's threat-axis stations (escorts' formation stations moved)";

        private sealed class Restation
        {
            public ObjectBase Leader;
            public float PlacedFor;
            // Each ship moved: its station as the formation had it (and (package L4) its rotation override), and its slot.
            public readonly Dictionary<ObjectBase, (Vector3 Original, StationSlot Slot, (bool Enabled, bool Rotates) Override)> Ships =
                new Dictionary<ObjectBase, (Vector3, StationSlot, (bool, bool))>();
            // ((Package L1) How far out each was placed: its slot's distance, or short of shallows on its bearing (HelmReach).)
            public readonly Dictionary<ObjectBase, double> PlacedNm = new Dictionary<ObjectBase, double>();
        }

        private static readonly Dictionary<int, Restation> Restations = new Dictionary<int, Restation>();

        // ((Package L4) And its north-up stations kept so through the game's re-tasks: NorthUpOn.)
        private static bool StationsOn => !HasFailed(StationLever) && GameFacts.Has(GameFacts.Convoys) && NorthUpOn;

        private static bool NorthUpOn => GameFacts.Has(GameFacts.BattleAiNorthUp) && Patches.NorthUpStationPatch.Works;

        // ((Package L4) Patches/NorthUpStationPatch) The mod's north-up ship stations of `formation`
        // (threat-axis slots, the decoy picket): hidden from the game's wheel (PerformConsequetiveTurn); never its leader's station (a held
        // escort promoted when its leader sank: the wheel reads LeaderStation.UnitObject), an aircraft, nor a player's unit.
        public static List<SeaPower.Station> NorthUpHeld(UnitFormation formation) =>
            formation.Stations.Where(s => s != null && !ReferenceEquals(s, formation.LeaderStation) && ModNorthUp(s)).ToList();

        private static bool ModNorthUp(SeaPower.Station station) =>
            station.rotationOverride == NorthUp && station.UnitObject is ObjectBase unit && (object)unit != null && !unit.IsAirUnit && !unit.IsPlayerObject
            && (IsDecoy(unit) || Restations.Values.Any(r => r.Ships.ContainsKey(unit)));

        // ((Package L4) Patches/NorthUpStationPatch) The game's station-keeping re-task ("wp", not
        // reachable: PerformConsequetiveTurn, ReturnToFormation) of one of the mod's north-up ship stations, relative to its formation's
        // leader, kept north-up (StationPlacing.HeldRotation). Nothing else: an aircraft's holding pattern on its carrier, a player's unit,
        // any other station is as the game asks.
        private static int _rotationsHeld;
        private static bool _rotationHeldTold;

        public static void HoldStationRotation(ObjectBase unit, ObjectBase parent, string name, bool reachable, ref bool rotates)
        {
            if ((object)parent == null || (object)unit == null || unit.IsAirUnit || unit.IsPlayerObject || unit.Formation == null
                || !ReferenceEquals(unit.Formation.LeaderStation?.UnitObject, parent) || ReferenceEquals(unit, parent))
                return;
            SeaPower.Station station = unit.Formation.GetStationForUnit(unit);
            if (station == null || ReferenceEquals(station, unit.Formation.LeaderStation))
                return;
            bool held = StationPlacing.HeldRotation(ModNorthUp(station), toItsLeader: true, name, reachable, rotates);
            if (held == rotates)
                return;
            rotates = held;
            _rotationsHeld++;
            if (!_rotationHeldTold)
            {
                _rotationHeldTold = true;
                Plugin.Log.LogInfo($"{Ai(unit)}{BattleHours() * 60:0} min: {unit.getUIDAndName()} re-tasked by the game on its station rotating with its leader; held to its station's own rotation ({(rotates ? "rotating" : "north-up")}; not logged again, counted in the perf lines).");
            }
        }

        // (Apply) A StationOrder.
        private static void StationsOrdered(GroupPicture group, StationOrder order, Dictionary<string, ObjectBase> alive)
        {
            if (!StationsOn)
                return;
            try { PlaceStations(group, order, alive); } catch (Exception e) { Failed(StationLever, e); ReleaseStations(); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlaceStations(GroupPicture group, StationOrder order, Dictionary<string, ObjectBase> alive)
        {
            if (order.Release)
            {
                RestoreStations(group.Id);
                return;
            }
            if (!alive.TryGetValue(order.LeaderTag ?? "", out ObjectBase leader) || leader.Formation == null || !leader.IsFormationLeader)
                return;
            // (A new leader (its predecessor sunk): the stations placed again on its frame, each ship's formation station kept from before.)
            if (!Restations.TryGetValue(group.Id, out Restation r))
                Restations[group.Id] = r = new Restation();
            r.Leader = leader;
            var wanted = new Dictionary<ObjectBase, StationSlot>();
            foreach (StationSlot slot in order.Slots)
                if (alive.TryGetValue(slot.Tag, out ObjectBase ship) && ReferenceEquals(ship.Formation, leader.Formation) && !ReferenceEquals(ship, leader) && !IsDecoy(ship))
                    wanted[ship] = slot;
            // ((Package L2) Its ASW helicopters' stations (the game's HeloASW: helicopters that keep station on their ships) out on the
            // submarine axis, a true bearing, as its escorts'.)
            if (order.HeloDeg is double helo)
                foreach (SeaPower.Station station in leader.Formation.Stations.Where(s => s != null && s.Role == StationRole.HeloASW && (object)s.UnitObject != null
                                                                                            && !s.UnitObject.IsDestroyed && s.UnitObject.IsAirUnit).ToList())
                    wanted[station.UnitObject] = new StationSlot
                    {
                        Tag = station.UnitObject._campaignTag, Name = station.UnitObject.name, Job = "ASW helicopter toward the submarine threat",
                        Deg = (helo % 360 + 360) % 360, Nm = order.HeloNm, TrueBearing = true,
                    };
            // (Those no longer in its slots back on their own stations.)
            foreach (ObjectBase ship in r.Ships.Keys.Where(s => !wanted.ContainsKey(s)).ToList())
                PutBack(r, ship);
            float heading = leader.transform.eulerAngles.y;
            foreach (var entry in wanted)
            {
                SeaPower.Station station = entry.Key.Formation.GetStationForUnit(entry.Key);
                if (station == null || !Movable(entry.Key, station, entry.Value, r.Ships.TryGetValue(entry.Key, out var had) ? had.Override : station.rotationOverride))
                {
                    // (One that now leads (promoted when its leader sank) is dropped, never put back: its own station is
                    // the leader's.)
                    if (Leads(entry.Key, station))
                        r.Ships.Remove(entry.Key);
                    continue;
                }
                // ((Package L1) Its formation's own station, not one the helm drew in for narrow water.)
                if (!r.Ships.TryGetValue(entry.Key, out var held))
                    held = (HelmTakeOriginal(entry.Key.Formation, station) ?? station.StationPosition, entry.Value, station.rotationOverride);
                r.Ships[entry.Key] = (held.Original, entry.Value, held.Override);
                r.PlacedNm[entry.Key] = Place(entry.Key, leader, station, held.Original, entry.Value, heading, held.Override);
            }
            r.PlacedFor = heading;
        }

        // A slot: ((package L4) a true bearing north-referenced (its station's rotation override on, not rotating, as the
        // game's own threat-bearing stations: a turn of its leader needs no new placing), a bearing off the bow in its leader's frame with
        // its station's own rotation as the formation had it; ((package L1) out as far as the water on that bearing lets it, its slot's
        // distance at most: HelmReach). Placed only when it moves (MoveStation). How far out it was placed.
        private static double Place(ObjectBase ship, ObjectBase leader, SeaPower.Station station, Vector3 original, StationSlot slot, float heading, (bool, bool) own)
        {
            // ((Package L2) A helicopter's station at its slot's distance: no water to look along.)
            // (Game 0.9, BattleSession.Headings) The water looked along on the true bearing: a slot off the bow is its leader's yaw plus its
            // angle, a grid angle, made true. The offset the game is given is in its grid: a true bearing made a grid angle where the leader is.
            double nm = ship.IsAirUnit ? slot.Nm : HelmReach(leader, slot.TrueBearing ? slot.Deg : TrueCourse(heading + slot.Deg, leader._geoPosition), slot.Nm);
            double off = (slot.TrueBearing ? GridCourse(slot.Deg, leader._geoPosition) : slot.Deg) * Math.PI / 180, out_ = nm * UnityPerNm;
            MoveStation(ship.Formation, station, new Vector3((float)(Math.Sin(off) * out_), original.y, (float)(Math.Cos(off) * out_)), slot.TrueBearing ? NorthUp : own);
            return nm;
        }

        // (Each look, after the decoys) Each slot placed again only if the water on its bearing lets it out farther, or not as far, as its
        // leader moves (HelmReach), not while its group's defensive course is held; ((package L4) a true bearing north-referenced needs
        // nothing on a turn; one placed before in its leader's frame placed once on it); the gone pruned.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldStations()
        {
            foreach (var entry in Restations.ToList())
            {
                Restation r = entry.Value;
                foreach (ObjectBase gone in r.Ships.Keys.Where(s => (object)s == null || s.IsDestroyed).ToList())
                    r.Ships.Remove(gone);
                // (Its leader gone: kept, its ships' formation stations with it, till the commander's order for the new leader or a release.)
                if ((object)r.Leader == null || r.Leader.IsDestroyed || r.Leader.Formation == null)
                    continue;
                float heading = r.Leader.transform.eulerAngles.y;
                foreach (var ship in r.Ships.ToList())
                {
                    SeaPower.Station station = ship.Key.Formation?.GetStationForUnit(ship.Key);
                    if (Leads(ship.Key, station))
                    {
                        r.Ships.Remove(ship.Key);
                        continue;
                    }
                    StationSlot slot = ship.Value.Slot;
                    if (!ReferenceEquals(ship.Key.Formation, r.Leader.Formation) || IsDecoy(ship.Key) || station == null || !Movable(ship.Key, station, slot, ship.Value.Override))
                        continue;
                    bool reach = !DefendLeaderOf.ContainsKey(entry.Key) && r.PlacedNm.TryGetValue(ship.Key, out double placed)
                                 && Math.Abs(HelmReach(r.Leader, slot.TrueBearing ? slot.Deg : TrueCourse(heading + slot.Deg, r.Leader._geoPosition), slot.Nm) - placed) >= HelmReachMoveNm;
                    if (reach || slot.TrueBearing && station.rotationOverride != NorthUp)
                        r.PlacedNm[ship.Key] = Place(ship.Key, r.Leader, station, ship.Value.Original, slot, heading, ship.Value.Override);
                }
                r.PlacedFor = heading;
            }
        }

        // ((Package L4) A north-referenced station (true bearings): the game's own threat-bearing stations' override.)
        private static readonly (bool, bool) NorthUp = (true, false);

        // ((Package L4) The formation stations placed at this look and those left where they were (the look's perf line).)
        private static int _shipStationsPlaced, _shipStationsKept;

        // ((Package L4: each UnitFormation.ChangeStationPosition gives the unit a new GoToRelativePoint whose listeners on
        // its leader's per-frame position the game never releases) `station` moved to `at` with the rotation override `rotation`, unless it
        // stands there already (within StationPlacing.KeepUnits, its override the same).
        private static void MoveStation(UnitFormation formation, SeaPower.Station station, Vector3 at, (bool, bool) rotation)
        {
            Vector3 now = station.StationPosition;
            if (!StationPlacing.Moves(now.x, now.z, station.rotationOverride, at.x, at.z, rotation))
            {
                _shipStationsKept++;
                return;
            }
            station.rotationOverride = rotation;
            formation.ChangeStationPosition(station, at);
            _shipStationsPlaced++;
        }

        // One ship back on the station its formation had it on.
        private static void PutBack(Restation r, ObjectBase ship)
        {
            if (!r.Ships.TryGetValue(ship, out var held))
                return;
            r.Ships.Remove(ship);
            r.PlacedNm.Remove(ship);
            // (Never the formation's leader (a ship promoted when its leader sank): ChangeStationPosition would take its
            // waypoints, the commander's way, and give it a task relative to itself.)
            if ((object)ship != null && !ship.IsDestroyed && ship.Formation?.GetStationForUnit(ship) is SeaPower.Station station && !Leads(ship, station)
                && !station.UnitActsIndependently.Value)
                MoveStation(ship.Formation, station, held.Original, held.Override);
        }

        // (The formation's leader, or the one on its leader station.)
        private static bool Leads(ObjectBase ship, SeaPower.Station station) =>
            (object)ship != null && (ship.IsFormationLeader || station != null && ReferenceEquals(station, ship.Formation?.LeaderStation));

        // A ship whose station may be moved: not the leader, not acting on its own (the game's own ASW prosecution), and its station turning
        // with its leader (the formation's RotateStationsAroundLeader, unless the station overrides it: a station
        // vector of a formation that doesn't rotate is a true-north offset, UnitFormation.ChangeStationPosition's rotationOverride).
        // ((Package L4) By the station's own override as the formation had it (`own`), never the one it set; a true-bearing slot always:
        // placed north-referenced, it needs no rotation of the formation's.)
        // (The helm's: a station turning with its leader by its override now.)
        private static bool Movable(ObjectBase ship, SeaPower.Station station) => Movable(ship, station, null, station.rotationOverride);

        private static bool Movable(ObjectBase ship, SeaPower.Station station, StationSlot slot, (bool Enabled, bool Rotates) own) =>
            !Leads(ship, station) && !station.UnitActsIndependently.Value
            && (slot != null && slot.TrueBearing || (own.Enabled ? own.Rotates : ship.Formation.RotateStationsAroundLeader));

        // A group's stations all put back.
        private static void RestoreStations(int groupId)
        {
            if (!Restations.TryGetValue(groupId, out Restation r))
                return;
            Restations.Remove(groupId);
            foreach (ObjectBase ship in r.Ships.Keys.ToList())
                PutBack(r, ship);
        }

        // Every group's stations put back (the lever failed, the surface part given back): each in its own try.
        private static void ReleaseStations()
        {
            foreach (int group in Restations.Keys.ToList())
                try { RestoreStations(group); } catch (Exception e) { Failed(StationLever, e); Restations.Remove(group); }
        }

        // (Package E's decoy takes a ship: its own station back first, so that the decoy keeps the formation's station to put back.)
        private static void StationOff(int groupId, ObjectBase ship)
        {
            if (Restations.TryGetValue(groupId, out Restation r) && r.Ships.ContainsKey(ship))
                try { PutBack(r, ship); } catch (Exception e) { Failed(StationLever, e); r.Ships.Remove(ship); }
        }

        private static bool IsDecoy(ObjectBase ship) => Decoys.Values.Any(d => ReferenceEquals(d.Picket, ship));

        // (The Relative Positions box made to work: Patches/RelativePositionsPatch, on a real change only) One of our formations in the battle: each
        // escort re-tasked with the new setting, the formation left as it stands (FormationBox). Not a station with its own rotation rule, not an aircraft, and
        // one acting on its own orders gets its new numbers without being called back to them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void RelativePositionsChanged(UnitFormation formation, bool relative)
        {
            if (Plan == null || !_loadDone)
                return;
            Station lead = formation.LeaderStation;
            if (lead?.UnitObject == null || lead.UnitObject._taskforce != Globals._playerTaskforce)
                return;
            float heading = lead.UnitObject.transform.eulerAngles.y;
            foreach (Station station in formation.Stations.ToList())
            {
                if (station == lead || station.rotationOverride.enabled || station.UnitObject == null || station.UnitObject.IsAirUnit)
                    continue;
                Vector3 now = station.StationPosition;
                var (x, z) = FormationBox.Converted(now.x, now.z, heading, relative);
                var moved = new Vector3((float)x, now.y, (float)z);
                if (station.UnitActsIndependently.Value)
                    station.StationPosition = moved;
                else
                    formation.ChangeStationPosition(station, moved, formation.SetHeight);
            }
        }
    }
}
