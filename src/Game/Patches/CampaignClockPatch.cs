using DynamicCampaignMod.Game.Session;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // The time controls show the battle's Environment whenever one exists, and it outlives the battle: back on
    // the campaign map they showed that dead clock (0-00-00 00:00:00). On the campaign map, show the campaign's.
    // (0.22: a getter bound by Noesis; an exception of ours is logged once and the game's own getter runs.)
    [HarmonyPatch(typeof(TimeCompressionViewModel), nameof(TimeCompressionViewModel.EnvironmentInstance), MethodType.Getter)]
    internal static class CampaignClockPatch
    {
        private static bool _failedLogged;

        private static bool Prefix(ref IEnvironment __result)
        {
            try
            {
                if (!CampaignSession.Active || !Singleton<CampaignEnvironment>.InstanceExists())
                    return true;
                __result = Singleton<CampaignEnvironment>.Instance;
                return false;
            }
            catch (System.Exception e)
            {
                if (!_failedLogged)
                    Plugin.Log.LogError($"Campaign clock: {e}");
                _failedLogged = true;
                return true;
            }
        }
    }
}

namespace DynamicCampaignMod.Game.Patches
{
    // The campaign screen's clock doesn't run by itself while a campaign of ours runs: CampaignDriver sets it to our clock
    // every frame (GameClock.Show). It added the game's frame time on its own and was set back to ours, which at high time
    // compression, our simulation behind (CampaignSim.FrameBudgetSeconds), made it jump back four times a second (0.22:
    // the clock jitter fixed too). Without this patch the driver still sets it every frame.
    [HarmonyPatch(typeof(CampaignEnvironment), nameof(CampaignEnvironment.OnUpdate))]
    internal static class CampaignClockAdvancePatch
    {
        private static bool Prefix() => !(CampaignSession.Active && !Battle.BattleSession.Active);
    }
}
