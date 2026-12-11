using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI package L4: CAP fighters peeling off one at a time at a helicopter inside the player's SAM
    // umbrella) In the game's code (0.8.6), AI.Update's auto-engage check: ProcessContacts, then the fighter's pick from its _objectsToDestroyList
    // (filled by AutoAttackOpponentInRange and the deck's MaintainAirDefence); then GetPossibleTargetsList fills _possibleTargetsWithPriorities,
    // from which AutoAttackOpponentInRange lists targets and (its second loop) inserts engage tasks itself. Two postfixes clear a policed
    // fighter's list and possible targets of what its side's doctrine leaves alone (BattleSession.FilterCapTargets, FilterCapPossible: only
    // the commanded side's CAP and interceptors; nothing for any other unit). A failure leaves the game's own engagements for the session,
    // logged once.
    internal static class CapEngagePatch
    {
        private static bool _failed;

        private static void Fail(Exception e)
        {
            if (_failed)
                return;
            _failed = true;
            Plugin.Log.LogWarning($"Battle AI: keeping the CAP's own engagements out of known SAM rings failed ({e.GetBaseException().Message}); the game's own engagements from here.");
        }

        [HarmonyPatch(typeof(AI), "ProcessContacts")]
        internal static class List
        {
            private static void Postfix(AI __instance, ObjectBase ____baseObject)
            {
                if (_failed || !BattleSession.Active)
                    return;
                try
                {
                    BattleSession.FilterCapTargets(____baseObject, __instance);
                }
                catch (Exception e)
                {
                    Fail(e);
                }
            }
        }

        [HarmonyPatch(typeof(AI), "GetPossibleTargetsList")]
        internal static class Possible
        {
            private static void Postfix(AI __instance, ObjectBase ____baseObject)
            {
                if (_failed || !BattleSession.Active)
                    return;
                try
                {
                    BattleSession.FilterCapPossible(____baseObject, __instance);
                }
                catch (Exception e)
                {
                    Fail(e);
                }
            }
        }
    }
}
