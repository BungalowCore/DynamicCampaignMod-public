using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI overhaul, package D: submarines) The game's AI submarine works a contact up in three states (the game's code, 0.8.5,
    // SubmarineStates.ClassifyContact, IdentifyContact, BuildContactSolution: AtAny on AI._objectToClassify / _objectToIdentify /
    // _objectToAttack, priorities 8, 7, 7), each of which steers it every physics step at the contact's TRUE position
    // (Utils.calculateYawToTarget to `_objectToX.transform.position`) and picks its depth from the contact's true depth against the layer;
    // BuildContactSolution then holds beam legs round it at Ahead Slow and never closes (`_inRange` is set true on entering and never false).
    // A boat of the battle AI's commander (BattleSession.ContactHelm: one it holds a helm for) sails its way there instead, at its contact
    // telegraph and depth, the game's grounding avoidance first: a Prefix that skips the state's own step. Its own AI still classifies and
    // identifies (AI.AIDetection, outside the states) and fires at what comes into its torpedoes' range. The commander's sprint telegraph is
    // set as the game's Sprint state sets its own (a Postfix on Submarine.ApplyAiTransitSpeed: BattleSession.SprintSpeed). Only for the
    // commander's boats in our battles; any failure leaves the game's own for the session, logged once. A class each: one state gone in a
    // game update takes only its own patch with it.
    [HarmonyPatch(typeof(global::SubmarineStates.ClassifyContact), nameof(global::SubmarineStates.ClassifyContact.onFixedUpdate))]
    internal static class SubClassifyHelmPatch
    {
        private static bool Prefix(Submarine ____submarine) => SubHelmPatch.Run(____submarine);
    }

    [HarmonyPatch(typeof(global::SubmarineStates.IdentifyContact), nameof(global::SubmarineStates.IdentifyContact.onFixedUpdate))]
    internal static class SubIdentifyHelmPatch
    {
        private static bool Prefix(Submarine ____submarine) => SubHelmPatch.Run(____submarine);
    }

    [HarmonyPatch(typeof(global::SubmarineStates.BuildContactSolution), nameof(global::SubmarineStates.BuildContactSolution.onFixedUpdate))]
    internal static class SubSolutionHelmPatch
    {
        private static bool Prefix(Submarine ____submarine) => SubHelmPatch.Run(____submarine);
    }

    [HarmonyPatch(typeof(Submarine), nameof(Submarine.ApplyAiTransitSpeed))]
    internal static class SubSprintPatch
    {
        private static void Postfix(Submarine __instance)
        {
            if (SubHelmPatch.Ours())
                try { BattleSession.SprintSpeed(__instance); } catch (Exception e) { SubHelmPatch.Failed(e); }
        }
    }

    internal static class SubHelmPatch
    {
        // ((Package E) Set for the session, by design (as SalvoHoldPatch's): a patch that threw once is a game
        // version's problem, not a battle's, and would throw again in the next; each battle's commander then leaves its boats to the game
        // (BattleSession.SubOpsOn is off without the helm: Works).)
        private static bool _failed;

        // ((Package E) Not failed: else the commander leaves its boats to the game (BattleSession.SubOpsOn).)
        public static bool Works => !_failed;

        public static bool Ours() => !_failed && BattleSession.SubHelmsAny;

        // The state's own step runs (true) unless the commander's helm took it.
        public static bool Run(Submarine submarine)
        {
            if (!Ours())
                return true;
            try
            {
                return !Helm(submarine);
            }
            catch (Exception e)
            {
                Failed(e);
                return true;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Helm(Submarine submarine) => BattleSession.ContactHelm(submarine);

        public static void Failed(Exception e)
        {
            if (_failed)
                return;
            _failed = true;
            Plugin.Log.LogError($"Battle AI: the submarines' helm in their contact and sprint states failed; the game's own for the session: {e}");
            // ((Package E) The battle's commander told: its boats given back to the game (BattleSession.SubHelmFailed).)
            try { BattleSession.SubHelmFailed(e); } catch (Exception again) { Plugin.Log.LogError($"Battle AI: giving the submarines back after their helm failed: {again}"); }
        }
    }
}
