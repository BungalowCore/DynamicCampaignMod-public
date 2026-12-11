using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    // --- A ship at the head of every surface group (0.25, Battle AI package L3: Core/BattleAI/FormationLeaders; Patches/TakeoffLeaderPatch) ---
    // Seen in a test: the Kiev's group steered onto its own Yak-38, which the game had made its leader as it took off (the patch now
    // refuses that). Whatever else makes an aircraft or a helicopter the leader of one of the computer's formations with a ship afloat in
    // it, the half-second watcher puts it right (WatchLeaders, any battle of ours, the classic one too): the lead swapped to the ship
    // FormationLeaders.Best picks (the ship that led it last while afloat, else its carrier or landing ship of most value, else its most
    // valuable escort), the way its last ship leader sailed given back to it (its telegraph too), the stations as they were (each formation's
    // snapshot, taken every half second while a ship leads it: SwapLeader's battle-group branch and the take-off's Reform set them anew),
    // logged once a formation. The helm (NewLeader) and the commander then find a ship that leads (the trace's "no computer leader afloat"
    // was this).
    internal static partial class BattleSession
    {
        private const string LeadersPart = "keeping a ship at the head of the computer's surface groups";

        private sealed class LeadSnapshot
        {
            public ObjectBase Leader;
            public List<(GeoPosition wpGP, WaypointData.WaypointHeightState heightState)> Way;
            public int? Telegraph;
            public readonly Dictionary<SeaPower.Station, Vector3> Stations = new Dictionary<SeaPower.Station, Vector3>();
        }

        private static readonly Dictionary<UnitFormation, LeadSnapshot> LeadSnapshots = new Dictionary<UnitFormation, LeadSnapshot>();
        private static readonly HashSet<UnitFormation> LeadRepairTold = new HashSet<UnitFormation>();
        private static readonly HashSet<UnitFormation> TakeoffRefusedTold = new HashSet<UnitFormation>();

        private static void ResetLeaders()
        {
            LeadSnapshots.Clear();
            LeadRepairTold.Clear();
            TakeoffRefusedTold.Clear();
        }

        // What a unit is to its formation's lead.
        internal static FormationLeaders.MemberKind KindOf(ObjectBase unit) =>
            unit is Helicopter ? FormationLeaders.MemberKind.Helicopter : unit is Aircraft ? FormationLeaders.MemberKind.Aircraft
            : unit is Submarine ? FormationLeaders.MemberKind.Submarine : unit is LandUnit ? FormationLeaders.MemberKind.Land
            : unit.IsAirUnit ? FormationLeaders.MemberKind.Aircraft : FormationLeaders.MemberKind.Ship;

        private static bool SinkingOrGone(ObjectBase unit) =>
            (object)unit == null || unit.IsDestroyed || (unit as Vessel)?._compartments?._isSinking == true || (unit as Submarine)?._compartments?._isSinking == true;

        // (TakeoffLeaderPatch) The game's take-off hand-over refused on `formation`: logged once a formation.
        internal static void TakeoffSwapRefused(UnitFormation formation, ObjectBase aircraft)
        {
            if (!TakeoffRefusedTold.Add(formation))
                return;
            ObjectBase leader = formation.LeaderStation?.UnitObject;
            Plugin.Log.LogInfo($"{Ai(aircraft)}{BattleHours() * 60:0} min: {GroupNameOf(formation) ?? formation.Name}: {aircraft.name} took off from {leader?.name}, which streams a towed sonar; "
                               + "the game would have handed it the group's lead (its ships steering after it): refused, the ship leads on (each time, not logged again).");
        }

        private static string GroupNameOf(UnitFormation formation) =>
            formation.Stations.Select(s => s?.UnitObject?._campaignTag).Where(t => !string.IsNullOrEmpty(t))
                .Select(t => Plan?.Units.FirstOrDefault(u => u.Tag == t && u.Kind == BattleUnitKind.Ship)?.GroupName).FirstOrDefault(n => n != null);

        // (The half-second watcher) Each computer formation: led by a ship, its snapshot taken; led by an aircraft with a ship afloat in it,
        // put right.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchLeaders()
        {
            if (!IsOurMission || Plan == null)
                return;
            var seen = new HashSet<UnitFormation>();
            // ((Allied battle AI, package 1) The allied side's formations too: an AI side of the game as the enemy's is, with the same fault.)
            foreach (Taskforce table in new[] { Globals._enemyTaskforce, AlliedSide() })
            {
                if (table == null || ReferenceEquals(table, Globals._playerTaskforce))
                    continue;
                foreach (UnitFormation formation in table.Formations.ToList())
                {
                    if (formation == null || formation._isDisbanded || !(formation.LeaderStation?.UnitObject is ObjectBase leader) || leader.IsDestroyed)
                        continue;
                    seen.Add(formation);
                    if (!leader.IsAirUnit)
                    {
                        if (!SinkingOrGone(leader))
                            Snapshot(formation, leader);
                        continue;
                    }
                    // (An air formation (no ship nor boat in it) is the game's: nothing read for it.)
                    if (formation.Stations.Any(s => (s?.UnitObject is Vessel || s?.UnitObject is Submarine) && !SinkingOrGone(s.UnitObject)))
                        Repair(formation, leader);
                }
            }
            foreach (UnitFormation gone in LeadSnapshots.Keys.Where(f => !seen.Contains(f)).ToList())
                LeadSnapshots.Remove(gone);
        }

        private static void Snapshot(UnitFormation formation, ObjectBase leader)
        {
            // (Only a formation with a ship of ours in it: the air formations aren't watched.)
            if (!LeadSnapshots.TryGetValue(formation, out LeadSnapshot snap))
            {
                if (!formation.Stations.Any(s => s?.UnitObject is Vessel || s?.UnitObject is Submarine))
                    return;
                LeadSnapshots[formation] = snap = new LeadSnapshot();
            }
            snap.Leader = leader;
            snap.Way = leader.GetAllWaypointsGeoPositions();
            snap.Telegraph = (leader as Vessel)?._telegraph;
            snap.Stations.Clear();
            foreach (SeaPower.Station station in formation.Stations)
                if (station != null && station != formation.LeaderStation && (object)station.UnitObject != null)
                    snap.Stations[station] = station.StationPosition;
        }

        private static void Repair(UnitFormation formation, ObjectBase aircraft)
        {
            var objects = new List<ObjectBase>();
            var members = new List<FormationLeaders.Member>();
            for (int i = 0; i < formation.Stations.Count; i++)
            {
                ObjectBase unit = formation.Stations[i]?.UnitObject;
                if ((object)unit == null)
                    continue;
                BattleUnit planned = string.IsNullOrEmpty(unit._campaignTag) ? null : Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
                bool hvu = false;
                double value = 0;
                if (planned != null && planned.Kind == BattleUnitKind.Ship && CampaignSession.Sim is var sim && sim != null)
                    try
                    {
                        ContactRole role = BattlePictures.RoleOf(sim.State, sim.Catalog, planned.UnitIni, 0);
                        hvu = role == ContactRole.Carrier || role == ContactRole.Amphibious || role == ContactRole.Merchant || sim.Catalog.Ship(planned.UnitIni).HasRole("CVS");
                        value = CampaignValue.Points(sim.State, sim.Catalog, planned.SideId, planned.UnitIni);
                    }
                    catch (Exception) { }
                objects.Add(unit);
                members.Add(new FormationLeaders.Member { Tag = unit._campaignTag ?? unit.name, Kind = KindOf(unit), Gone = SinkingOrGone(unit), Hvu = hvu, Value = value, Index = i });
            }
            int at = objects.IndexOf(aircraft);
            if (at < 0 || !FormationLeaders.Wrong(members[at], members))
                return;
            LeadSnapshots.TryGetValue(formation, out LeadSnapshot snap);
            ObjectBase former = snap?.Leader;
            FormationLeaders.Member best = FormationLeaders.Best(members, (object)former != null ? former._campaignTag ?? former.name : null);
            if (best == null)
                return;
            ObjectBase ship = objects[members.IndexOf(best)];
            // (SwapLeader gives it the aircraft's demanded altitude (a boat's depth preset): its own kept.)
            float altitude = ship.DesiredAltitude.Value;
            formation.SwapLeader(ship);
            ship.DesiredAltitude.Value = altitude;
            // (Its stations as they were: SwapLeader set each from where its ship is, the take-off's Reform at nought.)
            if (snap != null)
                foreach (var entry in snap.Stations)
                {
                    SeaPower.Station station = entry.Key;
                    if (station == formation.LeaderStation || !formation.Stations.Contains(station) || (object)station.UnitObject == null || station.UnitObject.IsDestroyed)
                        continue;
                    if (station.UnitObject.IsAirUnit)
                        station.StationPosition = entry.Value;
                    else if (!station.UnitActsIndependently.Value)
                        formation.ChangeStationPosition(station, entry.Value);
                }
            // (The group's way, as its last ship leader sailed it; none known, nothing relative to the aircraft kept.)
            if (snap?.Way != null && snap.Way.Count > 0)
            {
                ship.RemoveWaypoints();
                foreach (var point in snap.Way)
                    ship.setWaypointTask(point.wpGP, "wp", point.heightState);
            }
            else if (ship.IsCurrentActiveWaypointRelative())
                ship.RemoveWaypoints();
            // (Its telegraph as it was; none known, a cruise (SwapLeader set the aircraft's speed as its demanded one).)
            if (ship is Vessel vessel)
                vessel.setTelegraph(snap?.Telegraph ?? BattleOrders.AheadStandard);
            else if (ship is Submarine boat)
                boat.setTelegraph(BattleOrders.AheadHalf);
            if (LeadRepairTold.Add(formation))
                Plugin.Log.LogInfo($"{Ai(aircraft)}{BattleHours() * 60:0} min: {GroupNameOf(formation) ?? formation.Name}: led by {aircraft.name} (an aircraft at the head of a surface group); "
                                   + $"{Plan.Units.FirstOrDefault(u => u.Tag == ship._campaignTag)?.Hull?.Name ?? ship.name} leads it again, "
                                   + $"{(snap?.Way?.Count > 0 ? $"its way ({snap.Way.Count} points)" : "no way known")} and its stations as they were (each time, not logged again).");
            Snapshot(formation, ship);
        }
    }
}
