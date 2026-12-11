using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI package L4) The mod's north-referenced formation stations (threat-axis slots, the decoy
    // picket: Station.rotationOverride (on, not rotating)) kept so through the game's own re-tasks. The game's code (0.8.6):
    // - UnitFormation.PerformConsequetiveTurn (GoToWaypointTask, at each leader waypoint with _allowFormationManeuver, which the mod's
    //   helm, reroute and keel ways set on every leg after the first) re-tasks every ship station with SetRelativeWaypointTask(
    //   StationPosition, leader, "wp", false, SetHeight) (rotatesWithTarget defaulting to true), after a wheel that reads
    //   StationPosition.x as a leader-frame lateral offset; UnitFormation.ReturnToFormation (an escort ending its independent action)
    //   passes RotateStationsAroundLeader. Either turned a north-up slot by its leader's heading (the picket on the wrong side) while the
    //   station itself stayed as the mod set it.
    // - Hold (a prefix of ObjectBase.SetRelativeWaypointTask(Vector3, ObjectBase, string, bool, bool, bool)): in our battles, the game's
    //   station-keeping re-task ("wp", not reachable) of one of the mod's own north-up ship stations (BattleSession.NorthUpHeld's: a
    //   threat-axis slot or decoy picket of the computer's; never an aircraft, e.g. a holding pattern on its carrier, nor a player's unit,
    //   nor the leader's station) relative to its formation's leader stays north-up (BattleSession.HoldStationRotation,
    //   StationPlacing.HeldRotation; counted for the look's perf line). No extra placing.
    // - Wheel (a prefix and a finalizer of UnitFormation.PerformConsequetiveTurn): the mod's north-up stations, never the leader's (the wheel
    //   reads LeaderStation.UnitObject), hidden from the wheel (their Station._unitObject field null for the call, no notification, put
    //   back by the finalizer whatever happens): they keep their task.
    // Any failure leaves the game's own for the session, logged once (the threat-axis stations and the decoy then stop: Works).
    internal static class NorthUpStationPatch
    {
        private static bool _failed;
        private static bool? _applied;
        private static AccessTools.FieldRef<Station, ObjectBase> _unitOf;

        public static bool Works => !_failed && (_applied ??= Applied());

        private static bool Applied()
        {
            try
            {
                _unitOf = AccessTools.FieldRefAccess<Station, ObjectBase>("_unitObject");
                var task = AccessTools.Method(typeof(ObjectBase), "SetRelativeWaypointTask",
                                              new[] { typeof(Vector3), typeof(ObjectBase), typeof(string), typeof(bool), typeof(bool), typeof(bool) });
                var turn = AccessTools.Method(typeof(UnitFormation), "PerformConsequetiveTurn");
                return task != null && turn != null && Harmony.GetPatchInfo(task)?.Prefixes.Any(p => p.owner == Plugin.Guid) == true
                       && Harmony.GetPatchInfo(turn)?.Finalizers.Any(p => p.owner == Plugin.Guid) == true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Fail(Exception e)
        {
            if (_failed)
                return;
            _failed = true;
            Plugin.Log.LogWarning($"Battle AI: keeping the north-up formation stations so failed ({e.GetBaseException().Message}); its threat-axis stations and decoy pickets stop from here.");
        }

        [HarmonyPatch(typeof(ObjectBase), "SetRelativeWaypointTask", new[] { typeof(Vector3), typeof(ObjectBase), typeof(string), typeof(bool), typeof(bool), typeof(bool) })]
        internal static class Hold
        {
            private static void Prefix(ObjectBase __instance, ObjectBase parentObj, string name, bool reachable, ref bool rotatesWithTarget)
            {
                if (_failed || !BattleSession.Active)
                    return;
                try
                {
                    BattleSession.HoldStationRotation(__instance, parentObj, name, reachable, ref rotatesWithTarget);
                }
                catch (Exception e)
                {
                    Fail(e);
                }
            }
        }

        [HarmonyPatch(typeof(UnitFormation), "PerformConsequetiveTurn")]
        internal static class Wheel
        {
            private static void Prefix(UnitFormation __instance, out List<(Station Station, ObjectBase Unit)> __state)
            {
                __state = null;
                if (_failed || !BattleSession.Active || !Works)
                    return;
                try
                {
                    foreach (Station station in BattleSession.NorthUpHeld(__instance))
                    {
                        (__state ??= new List<(Station, ObjectBase)>()).Add((station, _unitOf(station)));
                        _unitOf(station) = null;
                    }
                }
                catch (Exception e)
                {
                    Fail(e);
                }
            }

            private static Exception Finalizer(Exception __exception, List<(Station Station, ObjectBase Unit)> __state)
            {
                if (__state != null)
                    try
                    {
                        foreach (var (station, unit) in __state)
                            _unitOf(station) = unit;
                    }
                    catch (Exception e)
                    {
                        Fail(e);
                    }
                return __exception;
            }
        }
    }
}
