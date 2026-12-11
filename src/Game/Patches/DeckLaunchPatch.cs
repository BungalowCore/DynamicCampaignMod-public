using System;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI overhaul, package F: the carrier ops commander, taking over all of the game's deck logic (AEW, CAP,
    // interceptors, MPA launches in HandleCarrierFunctions)) The lever that stops the game's own launch decisions on the decks the
    // commander plans (BattleSession.DeckCommanded: a computer side's carriers, light carriers and airfields while its carrier ops run),
    // and on no other deck. In the game's code (0.8.5), AI.HandleCarrierFunctions (every 10 s) calls, for such a deck:
    // - CheckAEWLaunch: one AEW kept up (FlightDeckLaunchUnit(Any, "Default", AEW, MissionType.AEW)): skipped (a Prefix returning false);
    // - CheckCAPLaunch: counts its CAP and the raids, sends home a CAP without night sensors at night, then launches with
    //   ObjectBase.FlightDeckLaunchCAP (twice: Fighter role, then any): kept, its launches refused (FlightDeckLaunchCAP's Prefix: false);
    // - MaintainAirDefence: gives its CAP and interceptors the raids to shoot at (_objectsToDestroyList), then launches interceptors with
    //   ObjectBase.FlightDeckLaunchInterceptor: kept, its launches refused (that method's Prefix: null; its loop stops at the first null);
    // - CheckMPALaunch: one patrol aircraft (FlightDeckLaunchUnit(Aircraft, "Default", MPA, MissionType.MPA)): skipped;
    // - MaintainMPA (its patrol aircraft sent to classify contacts) and CheckAirstrikeLaunch (held by the air commander's
    //   _airstrikeAllowedTime, package C) untouched.
    // FlightDeckLaunchCAP and FlightDeckLaunchInterceptor have no other caller in the game (HandleCarrierFunctions alone); the overload of
    // FlightDeckLaunchUnit the AEW and MPA checks use is also the scene's own ASW helicopter readying and the formations' helicopter screen
    // (UnitFormation.CheckForUnitLaunch), so the two checks are skipped rather than that overload. The commander's own launches go through
    // FlightDeck.createLaunchTask (BattleSession.Decks), none of these. The set is emptied when the commander gives the decks back
    // (BattleSession.ReleaseDecks): the game's own logic runs again at its next 10 s check. Any failure leaves the game's own for the
    // session, logged once (the commander then doesn't run its decks: Works).
    internal static class DeckLaunchPatch
    {
        private static bool _failed;
        private static bool? _applied;

        // Whether the lever works (all four prefixes applied, as Harmony has them, and none failed).
        public static bool Works => !_failed && (_applied ??= Applied());

        private static bool Applied()
        {
            try
            {
                MethodBase[] methods =
                {
                    AccessTools.Method(typeof(AI), "CheckAEWLaunch"), AccessTools.Method(typeof(AI), "CheckMPALaunch"),
                    AccessTools.Method(typeof(ObjectBase), "FlightDeckLaunchCAP"), AccessTools.Method(typeof(ObjectBase), "FlightDeckLaunchInterceptor"),
                };
                return methods.All(m => m != null && Harmony.GetPatchInfo(m)?.Prefixes.Any(p => p.owner == Plugin.Guid) == true);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Whether the game's own launch on `deck` is refused: a deck the commander plans.
        internal static bool Refused(ObjectBase deck)
        {
            if (_failed)
                return false;
            try
            {
                return BattleSession.DeckCommanded(deck);
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"Battle AI: stopping the game's own deck launches failed ({e}); its decks are the game's from here.");
                return false;
            }
        }

        [HarmonyPatch(typeof(AI), "CheckAEWLaunch")]
        internal static class Aew
        {
            private static bool Prefix(ObjectBase ____baseObject) => !Refused(____baseObject);
        }

        [HarmonyPatch(typeof(AI), "CheckMPALaunch")]
        internal static class Mpa
        {
            private static bool Prefix(ObjectBase ____baseObject) => !Refused(____baseObject);
        }

        [HarmonyPatch(typeof(ObjectBase), "FlightDeckLaunchCAP")]
        internal static class Cap
        {
            private static bool Prefix(ObjectBase __instance, ref bool __result)
            {
                if (!Refused(__instance))
                    return true;
                __result = false;
                return false;
            }
        }

        [HarmonyPatch(typeof(ObjectBase), "FlightDeckLaunchInterceptor")]
        internal static class Interceptor
        {
            private static bool Prefix(ObjectBase __instance, ref VehicleTypeOnBoard __result)
            {
                if (!Refused(__instance))
                    return true;
                __result = null;
                return false;
            }
        }
    }
}
