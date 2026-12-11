using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25: the Midway had a Japanese voice in battle) The voice of a taskforce's contact
    // reports (new contact, classified, faded, track numbers: Taskforce.CheckNewContactMessage and its kin) is the game's
    // Taskforce.VoiceoverNation: the nation of its first land unit if it has one, before any ship's. Our battles put the bases near them
    // in their holder's taskforce, an allied field among them (JASDF Tsuiki, Nation=Japan, with CVBG Midway off Kyushu; the RAAF's at
    // Darwin; a Chinese base's defences with a Soviet group), so the whole taskforce reported in that base's language. Each unit's own
    // messages (under fire, missiles inbound, weapons away) were always its own nation's (ObjectBase.getVoiceoverNation). In our battles
    // the taskforce speaks with its ships' voice, as the game has it with no land unit: its first vessel's, else its first submarine's,
    // aircraft's or helicopter's; its first land unit's only when it has nothing else. (The mission writes the same nation for the
    // taskforce, MissionWriter.TaskforceNation.) Only in our battles; any failure leaves the game's own.
    [HarmonyPatch(typeof(Taskforce), nameof(Taskforce.VoiceoverNation), MethodType.Getter)]
    internal static class TaskforceVoicePatch
    {
        private static bool _failed;

        private static bool Prefix(Taskforce __instance, ref string __result)
        {
            if (_failed || !BattleSession.Active || !GameFacts.Has(GameFacts.Voices))
                return true;
            try
            {
                string nation = Voice(__instance);
                if (nation == null)
                    return true;
                __result = nation;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle: contact reports no longer in the ships' voice ({e}); the game's own kept.");
                _failed = true;
                return true;
            }
        }

        // The first non-land unit's nation, in the game's order; null (the game's own) for a taskforce with no land unit or nothing else.
        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Voice(Taskforce taskforce)
        {
            if (taskforce == null || taskforce._taskforceLandUnits.Count == 0)
                return null;
            foreach (List<ObjectBase> units in new[] { taskforce._taskforceVessels, taskforce._taskforceSubmarines, taskforce._taskforceAircraft, taskforce._taskforceHelicopters })
                if (units.Count > 0 && units[0] != null && !string.IsNullOrEmpty(units[0].getNation()))
                    return units[0].getNation();
            return null;
        }
    }
}
