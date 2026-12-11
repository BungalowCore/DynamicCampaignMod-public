using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.22.1: disengaging without the auto-resolve) The debrief's Exit, in a campaign battle, asks with what leaving
    // now does: "Leave freely: no enemy within 40 nm..." or "Leaving now auto-resolves the rest of the battle: Udaloy 34 nm from
    // K-219..." (BattleSession.LeaveConfirmation, the exit's own rule, BattleExit.Verdict). The game's Exit only shows its stock
    // question (and kept Restart's after a Restart cancelled). The constructor's ExitCommand is swapped for one that sets the
    // message first; any failure, or another mission than ours, leaves the game's own.
    [HarmonyPatch(typeof(MissionDebriefViewModel), MethodType.Constructor)]
    internal static class BattleDebriefConfirmPatch
    {
        private static bool _failedLogged;

        private static void Postfix(MissionDebriefViewModel __instance)
        {
            try
            {
                if (!UnityEngine.Application.isPlaying || !BattleSession.Active)
                    return;
                System.Windows.Input.ICommand original = __instance.ExitCommand;
                Traverse debrief = Traverse.Create(__instance);
                __instance.ExitCommand = new DelegateCommand(_ =>
                {
                    string text = null;
                    try
                    {
                        text = BattleSession.IsOurMission ? BattleSession.LeaveConfirmation(__instance.BackEnabled) : null;
                    }
                    catch (Exception e)
                    {
                        Log(e);
                    }
                    if (text == null)
                    {
                        original?.Execute(null);
                        return;
                    }
                    debrief.Field<bool>("_restartMission").Value = false;
                    __instance.ConfirmExitMessage = text;
                    __instance.ConfirmExitVisible = true;
                });
            }
            catch (Exception e)
            {
                Log(e);
            }
        }

        private static void Log(Exception e)
        {
            if (!_failedLogged)
                Plugin.Log.LogWarning($"Debrief exit question: {e}; the game's own instead.");
            _failedLogged = true;
        }
    }
}
