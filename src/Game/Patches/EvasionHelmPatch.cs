using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.23: ships should not run aground in the first place; submarines too) The game's AI evades
    // a torpedo with no look at the bottom: its evasion state sets the rudder each physics step for the course that puts the
    // torpedo off (VesselStates.TorpedoEvasion, SubmarineStates.TorpedoEvasion; entered only by the AI's units, Vessel and
    // Submarine: `!IsPlayerObject`, but for a debug switch). After it has, that course is looked along for shallows and, where
    // there are some, the rudder (and the telegraph) set for a clear one (BattleSession.Evading, Core/Sim/EvasionHelm). Only in our
    // battles; any failure leaves the game's own. A class each: one state gone in a game update takes only its own patch with it.
    [HarmonyPatch(typeof(global::VesselStates.TorpedoEvasion), nameof(global::VesselStates.TorpedoEvasion.onFixedUpdate))]
    internal static class ShipEvasionPatch
    {
        private static void Postfix(global::VesselStates.TorpedoEvasion __instance, Vessel ____vessel)
        {
            if (EvasionHelmPatch.Ours())
                try { Steer(__instance, ____vessel); } catch (Exception e) { EvasionHelmPatch.Failed(e); }
        }

        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Steer(global::VesselStates.TorpedoEvasion state, Vessel vessel)
        {
            if ((object)vessel == null)
                return;
            if (state.IsFinished)
                BattleSession.EvasionOver(vessel);
            else
                BattleSession.Evading(vessel, vessel.getSetRudderAngle(), submarine: false);
        }
    }

    [HarmonyPatch(typeof(global::SubmarineStates.TorpedoEvasion), nameof(global::SubmarineStates.TorpedoEvasion.onFixedUpdate))]
    internal static class SubmarineEvasionPatch
    {
        private static void Postfix(global::SubmarineStates.TorpedoEvasion __instance, Submarine ____submarine)
        {
            if (EvasionHelmPatch.Ours())
                try { Steer(__instance, ____submarine); } catch (Exception e) { EvasionHelmPatch.Failed(e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Steer(global::SubmarineStates.TorpedoEvasion state, Submarine submarine)
        {
            if ((object)submarine == null)
                return;
            if (state.IsFinished)
                BattleSession.EvasionOver(submarine);
            else
                BattleSession.Evading(submarine, submarine.getSetRudderAngle(), submarine: true);
        }
    }

    internal static class EvasionHelmPatch
    {
        private static bool _failed;

        // A campaign battle on, and the feature's game members there (each physics step of each unit evading: the cheap checks;
        // BattleSession.Evading asks whether the mission is ours at each look). Off for the session once it has failed here (a game
        // member gone: it would fail at every step).
        public static bool Ours() => !_failed && BattleSession.Active && GameFacts.Has(GameFacts.Evasion);

        public static void Failed(Exception e)
        {
            Plugin.Log.LogWarning($"Battle: torpedo evasions no longer steered off shallows ({e}); the game's own kept.");
            _failed = true;
        }
    }
}
