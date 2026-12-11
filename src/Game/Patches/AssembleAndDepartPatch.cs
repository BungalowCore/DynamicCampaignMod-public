using System;
using AirStrikeStates;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (1.0.1, Jake285's freeze: every unit stopped at minute 105, 23,664 copies of one stack in his Player.log) The game's
    // AssembleAndDepart.onExit leads the strike's first attack aircraft on its way (_attackAircraft[0], unchecked). A strike called back
    // before any of its attack aircraft was up (_retreating: Retreat from any state) left AssembleAndDepart with an empty list: onExit threw,
    // StateMachine.setState never changed the state, and the same transition threw again at every physics step, out of
    // TaskforceManager.OnFixedUpdate, so GameMain.PerformFixedUpdate never reached any unit. With no attack aircraft there is no way to lead:
    // only its unlimited fuel taken off (the first line of the original) and the rest skipped. Any battle, the game's own strikes too
    // (AirStrike.Finish sets _retreating on its supporting strikes). A failure here leaves the original, logged once.
    [HarmonyPatch(typeof(AssembleAndDepart), nameof(AssembleAndDepart.onExit))]
    internal static class AssembleAndDepartPatch
    {
        private static bool _failed;

        private static bool Prefix(AirStrike ____airStrike)
        {
            if (_failed)
                return true;
            try
            {
                if ((object)____airStrike == null || ____airStrike._attackAircraft != null && ____airStrike._attackAircraft.Count > 0
                    && (object)____airStrike._attackAircraft[0] != null)
                    return true;
                ____airStrike.CancelUnlimitedFuel();
                return false;
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"A strike leaving its form-up with no aircraft could not be guarded ({e}); the game's own from here.");
                return true;
            }
        }
    }
}
