using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- Bombers inside their missiles' minimum range back out (0.24.3: aircraft too close retreat to
        // launch their weapons) ------------------------------------------------------------------------------------------------------------
        // The game's AI flies an anti-ship raid at its target and fires once it can; a stand-off missile can't be fired inside its minimum range
        // (WeaponSpec.MinRangeNm), so an aircraft that came in (or was led in by its waypoints) inside it never fires. Every StandOffEverySeconds
        // (WatchStandOff, in every battle): each aircraft of the AI's side in the battle that carries anti-ship weapons with a minimum range now
        // (what it has aboard as the game reads it, Count; Battles.StandOffOf: with a weapon that fires closer aboard it is not held off), a
        // formation by its leader (FliesOn: its wingmen keep their stations; the farthest-reaching minimum range among those aboard), within
        // that range of the nearest ship of ours, is given a waypoint (setWaypointTask, as the mod's own turn for home: TurnHome) at
        // Battles.StandOffOutPoint (the range and Battles.StandOffMarginNm from that ship, on the bearing away from it) at its own altitude,
        // its other waypoints taken off, and the game's AI fires from there. It is let go (the waypoint taken off if it is still there) once it
        // is within Battles.StandOffHoldReachedNm of the point or has no waypoint of the mod's left, has no such weapon left, is going home (the
        // mod's: GoingHome, Gone; the game's: bingo, Winchester, Return to base) or has not got there after StandOffGiveUpMinutes. One that flies in
        // again is sent out again, at most StandOffMaxSends times. Never an aircraft of ours. Never fails the battle (StandOffPart, logged once);
        // without the game's members (GameFacts.StandOff), the game's own AI.
        private const float StandOffEverySeconds = 30;
        private const double StandOffGiveUpMinutes = 8;
        private const int StandOffMaxSends = 5;
        private const string StandOffWaypoint = "StandOff";
        private const string StandOffPart = "sending the enemy's bombers out of their missiles' minimum range";

        // One flight sent out (by its leader's instance id): where, the range it is held off, when (battle seconds), and its name for the log.
        private sealed class SentOut
        {
            public ObjectBase Leader;
            public GeoPoint At;
            public double MinimumNm;
            public float SentAt;
            public string Name;
        }

        private static float _standOffLookAt;
        private static readonly Dictionary<int, SentOut> StandingOff = new Dictionary<int, SentOut>();
        // How many times each leader (instance id) has been sent out.
        private static readonly Dictionary<int, int> StandOffSends = new Dictionary<int, int>();

        private static void ResetStandOff()
        {
            _standOffLookAt = 0;
            StandingOff.Clear();
            StandOffSends.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchStandOff()
        {
            if (Plan == null || _startTime < 0 || !_loadDone || MissionTime < _standOffLookAt || !(CampaignSession.Sim is CampaignSim sim))
                return;
            _standOffLookAt = MissionTime + StandOffEverySeconds;
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            // Our ships, by their positions.
            List<GeoPoint> ships = OurGroups().Values
                .Where(u => u._type == ObjectBase.ObjectType.Vessel)
                .Select(u => new GeoPoint(u._geoPosition._latitude, u._geoPosition._longitude)).ToList();
            var enemy = new HashSet<string>(Plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == Plan.Engagement.EnemySideId).Select(u => u.Tag));
            // ((Allied battle AI, package 2) The allies' campaign aircraft too, as the enemy's: the game's AI flies them the same way and a
            // stand-off missile is as useless inside its minimum range in an ally's hands. Theirs is measured from the ENEMY's ships (where
            // they are, as the enemy's is measured from ours), never from one of the player's. None without an allied side.)
            var allied = new HashSet<string>(_alliedWritten ? Plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && BattleSides.IsAlliedKey(CommandKey(u))).Select(u => u.Tag)
                                                 : Enumerable.Empty<string>());
            List<GeoPoint> theirs = allied.Count == 0 ? new List<GeoPoint>() : EnemyShipPoints();
            var groups = new Dictionary<int, (ObjectBase Leader, List<ObjectBase> Members)>();
            foreach (ObjectBase unit in objects._listOfAllAircraftObjects)
            {
                if (unit == null || unit.IsDestroyed || !CampaignAircraft(unit) || !enemy.Contains(unit._campaignTag) && !allied.Contains(unit._campaignTag) || !((Aircraft)unit)._isInFlight)
                    continue;
                ObjectBase leader = FliesOn(unit);
                if (!groups.TryGetValue(leader.GetInstanceID(), out var group))
                    groups[leader.GetInstanceID()] = group = (leader, new List<ObjectBase>());
                group.Members.Add(unit);
            }
            // Those sent out before: let go once they have no more cause to be held.
            foreach (var entry in StandingOff.ToList())
            {
                SentOut sent = entry.Value;
                string why = null;
                if (!groups.TryGetValue(entry.Key, out var group) || sent.Leader.IsDestroyed)
                    why = "it is gone from the battle or has landed";
                else if (GoingOut(sent.Leader))
                    why = "it is going home";
                else if (StandOffNeeded(sim, group.Members) <= 0)
                    why = "it has no such weapon left";
                else if (GeoPoint.DistanceNm(PointOf(sent.Leader), sent.At) <= Battles.StandOffHoldReachedNm)
                    why = "it is there";
                else if (!sent.Leader.GetAllWaypointsNames().Contains(StandOffWaypoint))
                    why = "its route has been changed";
                else if ((MissionTime - sent.SentAt) / 60.0 > StandOffGiveUpMinutes)
                    why = $"it has not got there in {StandOffGiveUpMinutes:0} min";
                if (why == null)
                    continue;
                StandingOff.Remove(entry.Key);
                if (!sent.Leader.IsDestroyed && sent.Leader.GetAllWaypointsNames().Contains(StandOffWaypoint))
                    sent.Leader.RemoveWaypoints();
                Plugin.Log.LogInfo($"Stand-off: {sent.Name} let go, left to the game's AI to fire ({why}); {GeoPoint.DistanceNm(PointOf(sent.Leader), sent.At):0} nm from its point.");
            }
            if (ships.Count == 0 && theirs.Count == 0)
                return;
            foreach (var (id, (leader, members)) in groups)
            {
                if (StandingOff.ContainsKey(id) || GoingOut(leader) || StandOffSends.TryGetValue(id, out int sends) && sends >= StandOffMaxSends)
                    continue;
                // ((Allied battle AI, package 2) An allied flight's targets are the enemy's ships; the enemy's, ours as ever.)
                bool ally = allied.Contains(members[0]._campaignTag);
                List<GeoPoint> targets = ally ? theirs : ships;
                if (targets.Count == 0)
                    continue;
                double minimum = StandOffNeeded(sim, members);
                if (minimum <= 0)
                    continue;
                GeoPoint at = PointOf(leader);
                GeoPoint nearest = targets.OrderBy(s => GeoPoint.DistanceNm(s, at)).First();
                double nm = GeoPoint.DistanceNm(nearest, at);
                if (!Battles.StandOffInside(nm, minimum))
                    continue;
                GeoPoint to = Battles.StandOffOutPoint(at, nearest, minimum, TrueCourseOf(leader));
                to = new GeoPoint(to.Lat, GeoPoint.Lon180(to.Lon));
                try
                {
                    leader.RemoveWaypoints();
                    leader.setWaypointTask(new GeoPosition(to.Lat, to.Lon, leader._geoPosition._height), StandOffWaypoint);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Stand-off: {leader._campaignTag} not sent out ({e.Message}).");
                    StandOffSends[id] = StandOffMaxSends;
                    continue;
                }
                StandOffSends[id] = (StandOffSends.TryGetValue(id, out int had) ? had : 0) + 1;
                string name = Plan.Units.FirstOrDefault(u => u.Tag == leader._campaignTag)?.GroupName ?? leader._campaignTag;
                StandingOff[id] = new SentOut { Leader = leader, At = to, MinimumNm = minimum, SentAt = MissionTime, Name = name };
                Plugin.Log.LogInfo($"Stand-off: {name} ({members.Count} aircraft, {leader._obp?._objectIniName ?? "?"}) is {nm:0} nm from {(ally ? "the enemy's" : "our")} nearest ship, inside its weapons' {minimum:0} nm minimum range: "
                                   + $"sent {GeoPoint.DistanceNm(at, to):0} nm out to {minimum + Battles.StandOffMarginNm:0} nm from it, {(MissionTime - _startTime) / 60:0} min into the battle (send {StandOffSends[id]} of {StandOffMaxSends}).");
            }
        }

        // The farthest-reaching minimum range of the anti-ship weapons the aircraft aboard carry now (Battles.StandOffOf of each: 0 for one with
        // a weapon that fires closer or none), 0 when none is held off.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double StandOffNeeded(CampaignSim sim, IEnumerable<ObjectBase> members)
        {
            double needed = 0;
            foreach (ObjectBase member in members)
            {
                if (member.IsDestroyed)
                    continue;
                IEnumerable<Core.Data.WeaponSpec> aboard = Count(member).Where(w => w.Value > 0).Select(w => sim.Catalog.Weapon(w.Key)).Where(w => w != null);
                needed = Math.Max(needed, Battles.StandOffOf(aboard));
            }
            return needed;
        }

        // Whether the aircraft is going home or leaving, by the mod's sending (GoingHome, Gone) or the game's own (bingo fuel, Winchester, Return to
        // base), or on a deck: not held off then.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GoingOut(ObjectBase leader)
        {
            if (!string.IsNullOrEmpty(leader._flightDeckState) || leader.CurrentOrder.Value?.OrderType == Order.Type.ReturnToBase)
                return true;
            string state = leader.StateMachine?.CurrentStateName;
            if (state == "BingoFuel" || state == "Winchester" || state == "ReturnToBase" || state == "Destroyed")
                return true;
            return !string.IsNullOrEmpty(leader._campaignTag) && (GoingHome.Contains(leader._campaignTag) || Gone.ContainsKey(leader._campaignTag));
        }

        private static GeoPoint PointOf(ObjectBase unit) => new GeoPoint(unit._geoPosition._latitude, unit._geoPosition._longitude);

        // ((Allied battle AI, package 2) The enemy's campaign ships afloat, by their positions (as OurGroups gives ours).)
        private static List<GeoPoint> EnemyShipPoints()
        {
            var tags = new HashSet<string>(Plan.Units.Where(u => EnemyUnit(u) && u.Kind == BattleUnitKind.Ship).Select(u => u.Tag));
            var points = new List<GeoPoint>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && tags.Contains(unit._campaignTag) && unit._type == ObjectBase.ObjectType.Vessel)
                    points.Add(PointOf(unit));
            return points;
        }
    }
}
