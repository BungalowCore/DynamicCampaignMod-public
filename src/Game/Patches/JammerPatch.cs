using System;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI overhaul, package K: electronic warfare; stand-off jamming planned in strike packages (EA-6B,
    // Tu-16P/Yak-28PP: held for, jamming orbit ahead of the raid, not the game's 60 s support wait)) The levers that keep the game's own
    // jamming logic off what the commander owns (BattleSession.Ew), and nothing else. The game's code (0.8.5):
    // - AirStrikeStates.WaitForSupportStrike.onEnter makes a support strike of type Jam for any Bomb or Missile strike not itself a support
    //   (CreateSupportAirStrike: the decks' EW aircraft by the game's own AssigningAircraft, a second owner of them, flying JammerAttack 20
    //   units round the target's position in a 120 deg arc) and onUpdate waits for it at most _airstrikeWaitForSupportTimeLimit (60 s after
    //   AssigningAircraft): CreateSupportAirStrike's Prefix refuses it for the commander's strikes (BattleSession.OwnsSupport); onUpdate's
    //   Prefix holds a commander's strike there while its own jammers are not yet up (BattleSession.HoldsForJammers: its hold's limit, its
    //   decks gone, called back: let go), then the game's own update finishes the state (no support strike to wait for);
    // - AI.UpdateJammerPositioning flies every EW aircraft of a computer side to the nearest hostile ship its table holds (JammerIngress,
    //   JammerHold waypoints, switching its jammer on), and AI.UpdateAutoJamming (weapons free) jams whatever its table holds in its
    //   jammer's reach: both skipped for the commander's jammer aircraft (BattleSession.OwnsJammer), which fly and jam by its orders.
    // Any failure leaves the game's own for the session, logged once (the commander then plans no electronic warfare: Works).
    internal static class JammerPatch
    {
        private static bool _failed;
        private static bool? _applied;
        private static AccessTools.FieldRef<AirStrikeStates.PreparationStateBase, AirStrike> _strikeOf;

        // Whether the lever works (all four prefixes applied, as Harmony has them, and none failed).
        public static bool Works => !_failed && (_applied ??= Applied());

        private static bool Applied()
        {
            try
            {
                _strikeOf = AccessTools.FieldRefAccess<AirStrikeStates.PreparationStateBase, AirStrike>("_airStrike");
                MethodBase[] methods =
                {
                    AccessTools.Method(typeof(AirStrikeStates.WaitForSupportStrike), "onUpdate"), AccessTools.Method(typeof(AirStrikeStates.WaitForSupportStrike), "CreateSupportAirStrike"),
                    AccessTools.Method(typeof(AI), "UpdateJammerPositioning"), AccessTools.Method(typeof(AI), "UpdateAutoJamming"),
                };
                return methods.All(m => m != null && Harmony.GetPatchInfo(m)?.Prefixes.Any(p => p.owner == Plugin.Guid) == true);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Fail(Exception e)
        {
            if (_failed)
                return;
            _failed = true;
            Plugin.Log.LogWarning($"Battle AI: keeping the game's own jamming logic off the commander's strikes and jammers failed ({e.GetBaseException().Message}); its electronic warfare is the game's from here.");
        }

        private static AirStrike StrikeOf(AirStrikeStates.WaitForSupportStrike state) => _strikeOf != null && state != null ? _strikeOf(state) : null;

        [HarmonyPatch(typeof(AirStrikeStates.WaitForSupportStrike), "onUpdate")]
        internal static class Hold
        {
            private static bool Prefix(AirStrikeStates.WaitForSupportStrike __instance)
            {
                if (_failed || !BattleSession.Active)
                    return true;
                try
                {
                    return !BattleSession.HoldsForJammers(StrikeOf(__instance));
                }
                catch (Exception e)
                {
                    Fail(e);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(AirStrikeStates.WaitForSupportStrike), "CreateSupportAirStrike")]
        internal static class Support
        {
            private static bool Prefix(AirStrikeStates.WaitForSupportStrike __instance)
            {
                if (_failed || !BattleSession.Active)
                    return true;
                try
                {
                    return !BattleSession.OwnsSupport(StrikeOf(__instance));
                }
                catch (Exception e)
                {
                    Fail(e);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(AI), "UpdateJammerPositioning")]
        internal static class Positioning
        {
            private static bool Prefix(ObjectBase ____baseObject)
            {
                if (_failed)
                    return true;
                try
                {
                    return !BattleSession.OwnsJammer(____baseObject);
                }
                catch (Exception e)
                {
                    Fail(e);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(AI), "UpdateAutoJamming")]
        internal static class AutoJamming
        {
            private static bool Prefix(ObjectBase ____baseObject)
            {
                if (_failed)
                    return true;
                try
                {
                    return !BattleSession.OwnsJammer(____baseObject);
                }
                catch (Exception e)
                {
                    Fail(e);
                    return true;
                }
            }
        }
    }
}
