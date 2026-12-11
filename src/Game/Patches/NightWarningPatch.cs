using System;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;
using UnityEngine;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.23.1) A player's crash, the game's own leak (game 0.8.4, vanilla too): the selected unit's panel of a battle outlived it
    // (MainGameViewModel's chain on the static Globals.AllowControlOfEnemyUnits), and was built again at the next battle's load, before
    // DynamicSky had its sun light: a flight deck's night warning read it, null, and the NullReferenceException ended
    // GameInitializer.init there, the battle half set up (no sky, no scene creator).
    // The mod disposed that chain with the battle's UI (SelectionChainDisposePatch, a finalizer on MainGameViewModel.OnDestroy) until
    // the game did it itself: its OnDestroy disposes the selected panel and its subscriptions (the game's code, 0.9.2), and the mod's patch, which
    // disposed the panel a second time, is gone (game 0.9 port). What stays is the backstop: the sun light read guarded.
    [HarmonyPatch(typeof(DynamicSky), nameof(DynamicSky.getSunlightIntensity))]
    internal static class SunlightGuardPatch
    {
        private static AccessTools.FieldRef<DynamicSky, Light> SunLight;

        // A later game without the field: no patch, the game as it is.
        private static bool Prepare()
        {
            if (AccessTools.Field(typeof(DynamicSky), "_sunLight")?.FieldType != typeof(Light))
                return false;
            SunLight ??= AccessTools.FieldRefAccess<DynamicSky, Light>("_sunLight");
            return true;
        }

        // No sun light yet (a sky not set up, or a bare one Singleton.Instance made in a scene without one): full daylight.
        // A plain reference test, not Unity's "alive" test: this runs for every visual sensor.
        private static bool Prefix(DynamicSky __instance, ref float __result)
        {
            if (!ReferenceEquals(SunLight(__instance), null))
                return true;
            __result = 1f;
            return false;
        }
    }
}
