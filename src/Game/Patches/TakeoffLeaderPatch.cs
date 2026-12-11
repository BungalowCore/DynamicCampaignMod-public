using System;
using System.Collections.Generic;
using System.Reflection;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI package L3: enemy ships were following an aircraft) In the game's code (0.8.6),
    // STOLTakeOff.onExit and PlaneTakeOff.onExit, as an aircraft leaves a deck: when its formation's leader has a transform parent (meant:
    // an air formation's leader still parented to the deck), it takes the lead (UnitFormation.SwapLeader: the leader's waypoints, the old
    // leader a station on it), the formation is reformed in its pattern (a battle group's: every station at nought) and the aircraft given
    // the old leader's waypoints. A CAP, interceptor, AEW or patrol aircraft is in its deck's own surface formation by then (Spawn.onExit),
    // and a ship streaming a towed or variable-depth sonar has a parent (Cable.spawnCable): the Kiev's group followed its Yak-38. While an
    // aircraft takes off from a formation led by anything but an aircraft (FormationLeaders.RefusesTakeoffSwap), in our battles only, that
    // formation's SwapLeader and Reform are skipped, and the aircraft keeps the waypoints it had (as when the leader has no parent);
    // BattleSession.TakeoffSwapRefused logs it once a formation. Any failure leaves the game's own for the session, logged once; the
    // battle's leader watch (BattleSession.Leaders) still repairs a formation an aircraft leads.
    [HarmonyPatch]
    internal static class TakeoffLeaderPatch
    {
        private static bool _failed;
        private static UnitFormation _guard;
        private static ObjectBase _vehicle;
        private static List<(GeoPosition wpGP, WaypointData.WaypointHeightState heightState)> _own;
        private static bool _blocked;
        // (Its current waypoint relative to its station (a CAP's, an intercept's): given again as such, not as fixed points.)
        private static bool _relative;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(STOLTakeOff), "onExit");
            yield return AccessTools.Method(typeof(PlaneTakeOff), "onExit");
        }

        private static void Prefix(object __instance)
        {
            _guard = null;
            _vehicle = null;
            _own = null;
            _blocked = false;
            _relative = false;
            if (_failed || !BattleSession.Active)
                return;
            try
            {
                if (!(AccessTools.Field(__instance.GetType(), "_airVehicle")?.GetValue(__instance) is ObjectBase vehicle) || vehicle.Formation is not UnitFormation formation
                    || !(formation.LeaderStation?.UnitObject is ObjectBase leader) || ReferenceEquals(leader, vehicle) || leader.transform.parent == null
                    || !FormationLeaders.RefusesTakeoffSwap(BattleSession.KindOf(leader)))
                    return;
                _guard = formation;
                _vehicle = vehicle;
                _relative = vehicle.IsCurrentActiveWaypointRelative();
                _own = _relative ? null : vehicle.GetAllWaypointsGeoPositions();
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        private static Exception Finalizer(Exception __exception)
        {
            try
            {
                if (_guard != null && _blocked && __exception == null && (object)_vehicle != null && !_vehicle.IsDestroyed)
                {
                    // (Its own waypoints back: the game's block gave it the ship's.)
                    _vehicle.RemoveWaypoints();
                    if (_relative && _guard.LeaderStation?.UnitObject is ObjectBase leader && _guard.GetStationForUnit(_vehicle) is Station station)
                        _vehicle.SetRelativeWaypointTask(station.StationPosition, leader, "wp", reachable: false, _guard.SetHeight, _guard.RotateStationsAroundLeader);
                    else if (_own != null)
                        for (int i = 0; i < _own.Count; i++)
                            _vehicle.setWaypointTask(_own[i].wpGP, $"WP_{i}", _own[i].heightState);
                    BattleSession.TakeoffSwapRefused(_guard, _vehicle);
                }
            }
            catch (Exception e)
            {
                Fail(e);
            }
            finally
            {
                _guard = null;
                _vehicle = null;
                _own = null;
                _blocked = false;
                _relative = false;
            }
            return __exception;
        }

        // The take-off's SwapLeader and Reform on the guarded formation: skipped.
        internal static bool Refuses(UnitFormation formation)
        {
            if (_guard == null || !ReferenceEquals(formation, _guard))
                return false;
            _blocked = true;
            return true;
        }

        private static void Fail(Exception e)
        {
            _failed = true;
            _guard = null;
            Plugin.Log.LogWarning($"Battle AI: keeping a ship at the head of its formation as an aircraft takes off failed ({e.GetBaseException().Message}); the game's own from here.");
        }

        [HarmonyPatch(typeof(UnitFormation), nameof(UnitFormation.SwapLeader))]
        private static class Swap
        {
            private static bool Prefix(UnitFormation __instance) => !Refuses(__instance);
        }

        [HarmonyPatch(typeof(UnitFormation), nameof(UnitFormation.Reform))]
        private static class Reform
        {
            private static bool Prefix(UnitFormation __instance) => !Refuses(__instance);
        }
    }
}
