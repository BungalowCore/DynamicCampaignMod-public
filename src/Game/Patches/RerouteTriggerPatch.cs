using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.23: ships should not run aground in the first place) The ways a campaign battle's triggers hand a unit
    // (a merchant's scatter, a ship's own way out, a charge) are planned from where it starts the battle, and the game sets them as
    // its trigger fires, later, from wherever the unit is then (Trigger.ActionTrigger, ConstructWaypoints): a straight leg back for
    // the way's first point, over whatever lies between. After it has, the way is worked out again from where the unit is
    // (BattleSession.TriggerFired, by the trigger's name: Battle/MissionWriter.RerouteOf). Only in our battles; any failure leaves the
    // mission's own way.
    // (Game 0.9) A trigger that fires no longer goes through ActionTrigger: CheckTrigger ends in the private TryActionTrigger, and
    // ActionTrigger is only the scripts' way in to it. Patched on ActionTrigger, this applied without an error and never ran: no way
    // was re-routed any more. TryActionTrigger says false (and takes the trigger's firing back) when it has no unit to act on or
    // no troops to deliver: nothing was set then, so nothing is re-routed.
    [HarmonyPatch(typeof(SeaPower.Trigger), "TryActionTrigger")]
    internal static class RerouteTriggerPatch
    {
        private static bool _failedLogged;

        private static void Postfix(SeaPower.Trigger __instance, bool __result)
        {
            try
            {
                if (__result && BattleSession.IsOurMission && GameFacts.Has(GameFacts.Reroutes))
                    BattleSession.TriggerFired(__instance);
            }
            catch (Exception e)
            {
                if (!_failedLogged)
                    Plugin.Log.LogWarning($"Battle: a trigger's way not re-routed ({e}); the mission's own kept.");
                _failedLogged = true;
            }
        }
    }
}
