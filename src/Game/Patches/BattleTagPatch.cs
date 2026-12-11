using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // The game reads a mission unit's CampaignTag onto the spawned unit (ObjectBase._campaignTag) only inside
    // its own linear campaign; in our battles it stayed empty and no unit could be found afterwards. Called for
    // every unit the mission spawns, with its section name.
    // (0.22: in the game's spawning coroutine; an exception of ours there is logged once and the unit spawns untagged,
    // rather than the battle's load hanging.)
    // (0.25, battle fixes item 1: the player's submarines start at Ahead Slow, at periscope depth) Once tagged, after the game
    // has set its spawn speed (SceneCreator.SetAdditionalParameters, just before), a submarine of the player's is set to its
    // telegraph's speed (BattleSession.StartSpeed; GameFacts.SubmarineStart), on its own: a failure there leaves the tag and the game's
    // speed.
    [HarmonyPatch(typeof(SaveLoadManager), nameof(SaveLoadManager.LoadAdditionalUnitData))]
    internal static class BattleTagPatch
    {
        private static bool _failedLogged, _speedFailed;

        private static void Postfix(ObjectBase obj, string pvKey)
        {
            try
            {
                if (!BattleSession.Active || obj == null || !string.IsNullOrEmpty(obj._campaignTag) || !Singleton<SceneCreator>.InstanceExists())
                    return;
                string tag = Singleton<SceneCreator>.Instance.MissionIni?.readValue(pvKey, "CampaignTag", "", performLogging: false);
                if (!string.IsNullOrEmpty(tag))
                    obj._campaignTag = tag;
            }
            catch (System.Exception e)
            {
                if (!_failedLogged)
                    Plugin.Log.LogError($"Battle unit tags: {e}");
                _failedLogged = true;
                return;
            }
            if (_speedFailed || !(obj is Submarine) || string.IsNullOrEmpty(obj._campaignTag) || !GameFacts.Has(GameFacts.SubmarineStart))
                return;
            try
            {
                BattleSession.StartSpeed(obj);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Battle: the player's submarines no longer set to their telegraph's speed as they spawn ({e}); the game's own kept.");
                _speedFailed = true;
            }
        }
    }
}
