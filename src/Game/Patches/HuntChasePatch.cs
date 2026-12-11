using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (1.0.1 aswflank; Levenna: "ASW ships at flank a few nm off a submarine") The game's own chase of a submarine (VesselStates.
    // ClassifySubmergedContact.onFixedUpdate: setTelegraph(5), flank, until about 3 nm from the boat's true position) held, for a ship of
    // one of the battle AI's hunts, to its hunt's telegraph (BattleSession.ChaseCapOf: a dictionary look, null for any other ship).
    // (Clamped at the request, not set again after it: a prefix on the state's step notes the ship and its cap, a prefix on
    // Vessel.setTelegraph lowers a request above the cap from that ship while the step runs, the step's finalizer clears the note (on an
    // exception too). The step asks for one stable speed: the game's speed command isn't changed twice a physics step.)
    // Only in our battles (BattleSession.Active) with the battle AI's ASW members there (GameFacts.BattleAiAsw); a failure leaves the game's
    // own chase for the session (logged once). A class each: one method gone in a game update takes only its own patch with it.
    [HarmonyPatch(typeof(global::VesselStates.ClassifySubmergedContact), nameof(global::VesselStates.ClassifySubmergedContact.onFixedUpdate))]
    internal static class HuntChasePatch
    {
        private static bool _failed;
        // The ship whose chase step runs now, held to Cap (null: none).
        internal static Vessel Capping;
        internal static int Cap;

        private static void Prefix(Vessel ____vessel)
        {
            Capping = null;
            if (_failed || !BattleSession.Active || !GameFacts.Has(GameFacts.BattleAiAsw))
                return;
            try
            {
                if (CapOf(____vessel) is int cap)
                    (Capping, Cap) = (____vessel, cap);
            }
            catch (Exception e) { Failed(e); }
        }

        private static void Finalizer() => Capping = null;

        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int? CapOf(Vessel vessel) => BattleSession.ChaseCapOf(vessel);

        internal static void Failed(Exception e)
        {
            Capping = null;
            if (_failed)
                return;
            _failed = true;
            Plugin.Log.LogWarning($"Battle: the hunts' ships no longer held to their hunt's speed in the game's submarine chase ({e}); the game's own kept.");
        }
    }

    [HarmonyPatch(typeof(Vessel), nameof(Vessel.setTelegraph))]
    internal static class HuntChaseTelegraphPatch
    {
        private static void Prefix(Vessel __instance, ref int telegraph)
        {
            // (The cheap test first: nothing for any ship but the one whose chase step runs now.)
            if ((object)HuntChasePatch.Capping == null || !ReferenceEquals(HuntChasePatch.Capping, __instance) || telegraph <= HuntChasePatch.Cap)
                return;
            telegraph = HuntChasePatch.Cap;
            try { Told(__instance, telegraph); } catch (Exception e) { HuntChasePatch.Failed(e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Told(Vessel vessel, int cap) => BattleSession.ChaseCapped(vessel, cap);
    }
}
