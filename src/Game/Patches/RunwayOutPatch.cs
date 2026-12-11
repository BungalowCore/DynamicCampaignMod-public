using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (3 Su-24M launched from a base out for 48 h; 0.24.1's rule "nothing launches from it, landing goes on", for both
    // sides) FlightDeck.createLaunchTask is the one door every launch goes through: the deck panel's Launch and Ready, the game's own AI
    // (ObjectBase.FlightDeckLaunchUnit and the rest), the commander's (BattleSession.Decks). A null is what the game itself answers when a deck can't
    // arm an aircraft, and every caller takes it. Ready too (allowLaunch false): nothing readied there could leave. Not FlightDeck.Inoperable: that
    // stops the deck's whole update, landings included. A failure here leaves the game's own, logged once.
    [HarmonyPatch(typeof(FlightDeck), "createLaunchTask")]
    internal static class RunwayOutPatch
    {
        private static bool _failed;

        // (The type launched (createLaunchTask's first argument) too: a helicopter or a vertical take-off type
        // still launches, BattleSession.RefusesLaunch.)
        private static bool Prefix(ObjectBase ____baseObject, VehicleTypeOnBoard __0, ref PendingLaunchTask __result)
        {
            if (_failed)
                return true;
            try
            {
                if (!BattleSession.RefusesLaunch(____baseObject, __0?._fileName))
                    return true;
                __result = null;
                return false;
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"A cratered field's launches could not be refused ({e}); its deck is the game's from here.");
                return true;
            }
        }
    }
}
