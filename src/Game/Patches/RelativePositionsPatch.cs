using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (The box made to work) The Relative Positions box of the game's formation panel is bound to this property, a plain flag: the
    // escorts' tasks keep the setting they were given. Once for each real change, in our battles: BattleSession.RelativePositionsChanged. Never per frame,
    // and only on a change, for each re-tasking leaves a subscription behind in the game. A failure here leaves the game's own, logged once.
    [HarmonyPatch(typeof(UnitFormation), nameof(UnitFormation.RotateStationsAroundLeader), MethodType.Setter)]
    internal static class RelativePositionsPatch
    {
        private static bool _failed;

        private static void Prefix(UnitFormation __instance, out bool __state) => __state = __instance.RotateStationsAroundLeader;

        private static void Postfix(UnitFormation __instance, bool value, bool __state)
        {
            if (_failed || value == __state)
                return;
            try
            {
                BattleSession.RelativePositionsChanged(__instance, value);
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"The Relative Positions box could not be applied ({e}); it is the game's from here.");
            }
        }
    }
}
