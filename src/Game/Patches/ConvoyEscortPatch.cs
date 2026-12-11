using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, battle fixes item 1: the merchants turn away as a group and the escort hunts the sub, its hunts on a
    // leash at 12 nm) The AI's convoys in our battles (Battle/BattleSession.Convoys): each formation looked at after its own
    // update (UnitFormation.OnUpdate, each frame from its taskforce's: BattleSession.WatchConvoy, a dictionary look and a clock
    // test for any other formation), its escort's hunts kept on the leash right after the game's ASW assignment
    // (UnitFormation.CheckASWAssignment, every 10 s for the AI's formations: undone in the same frame, before its state machine
    // acts on it), and its escort's baffles-clearing course noted as that turn begins (VesselStates.ClearBafflesTurningBack.onEnter).
    // Only in our battles (BattleSession.Active) with the game's members there (GameFacts.Convoys); any failure leaves the game's own
    // for the session (Failed, logged once). A class each: one method gone in a game update takes only its own patch with it.
    [HarmonyPatch(typeof(UnitFormation), nameof(UnitFormation.OnUpdate))]
    internal static class ConvoyWatchPatch
    {
        private static void Postfix(UnitFormation __instance)
        {
            if (ConvoyEscortPatch.Ours())
                try { BattleSession.WatchConvoy(__instance); } catch (Exception e) { ConvoyEscortPatch.Failed(e); }
        }
    }

    [HarmonyPatch(typeof(UnitFormation), nameof(UnitFormation.CheckASWAssignment))]
    internal static class ConvoyLeashPatch
    {
        private static void Postfix(UnitFormation __instance)
        {
            if (ConvoyEscortPatch.Ours())
                try { BattleSession.LeashAssignments(__instance); } catch (Exception e) { ConvoyEscortPatch.Failed(e); }
        }
    }

    [HarmonyPatch(typeof(global::VesselStates.ClearBafflesTurningBack), nameof(global::VesselStates.ClearBafflesTurningBack.onEnter))]
    internal static class ConvoyBafflesPatch
    {
        private static void Postfix(Vessel ____vessel)
        {
            if (ConvoyEscortPatch.Ours())
                try { Noted(____vessel); } catch (Exception e) { ConvoyEscortPatch.Failed(e); }
        }

        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Noted(Vessel vessel) => BattleSession.BafflesTurning(vessel);
    }

    internal static class ConvoyEscortPatch
    {
        private static bool _failed;

        // A campaign battle on, and the feature's game members there. Off for the session once it has failed here.
        public static bool Ours() => !_failed && BattleSession.Active && GameFacts.Has(GameFacts.Convoys);

        public static void Failed(Exception e)
        {
            Plugin.Log.LogWarning($"Battle: enemy convoys no longer turned together nor their escort kept on its leash ({e}); the game's own kept.");
            _failed = true;
            // (Nothing looks at a turn under way once this is off: every ship still held let go now.)
            try { Released(); } catch (Exception) { }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Released() => BattleSession.ReleaseTurns();
    }
}
