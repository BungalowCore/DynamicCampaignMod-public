using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (Rework SAR: the mod hooks each pick-up) The game's search and rescue watched, nothing of it changed (Battle/
    // BattleSession.Rescue says what each reads; the game's code as of 0.8.7):
    // - a life raft spawned: around Compartments.SpawnSingleLifeRaft (a sinking ship's) and Bomb.SpawnLifeRaft (an ejected pilot's, its
    //   _launchPlatform the aircraft), what it comes from is held (BattleSession.RaftSpawning ... RaftSpawnDone), and the ship
    //   ObjectsManager.createShip makes meanwhile is that raft (BattleSession.RaftCreated);
    // - a pick-up: around ObjectBase.CheckForRaftPickUp (BattleSession.BeforePickUp, AfterPickUp).
    // (EvasionHelmPatch's way) Each body is a gate that touches no game member (BattleSession.RescueOn: a campaign battle on,
    // the feature's members there as cached for the battle, the watch not failed in it), then a call in a try, to a method of its own compiled
    // against the game's members at its call (NoInlining): any exception of ours is caught there, the watch left out for the rest of the battle
    // and logged once (BattleSession.RescueFailed), never the game's own rescue.
    internal static class RaftRescuePatch
    {
        [HarmonyPatch(typeof(ObjectBase), "CheckForRaftPickUp")]
        internal static class PickUp
        {
            private static void Prefix(ObjectBase __instance, out BattleSession.PickupLook __state)
            {
                __state = null;
                if (BattleSession.RescueOn)
                    try { __state = Before(__instance); } catch (Exception e) { BattleSession.RescueFailed(e); }
            }

            private static void Postfix(ObjectBase __instance, BattleSession.PickupLook __state)
            {
                if (__state != null && BattleSession.RescueOn)
                    try { After(__instance, __state); } catch (Exception e) { BattleSession.RescueFailed(e); }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static BattleSession.PickupLook Before(ObjectBase unit) => BattleSession.BeforePickUp(unit);

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void After(ObjectBase unit, BattleSession.PickupLook look) => BattleSession.AfterPickUp(unit, look);
        }

        [HarmonyPatch(typeof(Compartments), "SpawnSingleLifeRaft")]
        internal static class ShipRaft
        {
            private static void Prefix(Compartments __instance)
            {
                if (BattleSession.RescueOn)
                    try { Spawning(__instance); } catch (Exception e) { BattleSession.RescueFailed(e); }
            }

            // (Done whether or not the game's method threw.)
            private static Exception Finalizer(Exception __exception)
            {
                BattleSession.RaftSpawnDone();
                return __exception;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void Spawning(Compartments compartments) =>
                BattleSession.RaftSpawning(compartments == null ? null : compartments._baseObject, aircrew: false);
        }

        [HarmonyPatch(typeof(Bomb), nameof(Bomb.SpawnLifeRaft))]
        internal static class PilotRaft
        {
            private static void Prefix(Bomb __instance)
            {
                if (BattleSession.RescueOn)
                    try { Spawning(__instance); } catch (Exception e) { BattleSession.RescueFailed(e); }
            }

            private static Exception Finalizer(Exception __exception)
            {
                BattleSession.RaftSpawnDone();
                return __exception;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private static void Spawning(Bomb pilot) => BattleSession.RaftSpawning((object)pilot == null ? null : pilot._launchPlatform, aircrew: true);
        }

        [HarmonyPatch(typeof(ObjectsManager), nameof(ObjectsManager.createShip))]
        internal static class Created
        {
            private static void Postfix(Vessel __result)
            {
                if (BattleSession.RescueOn)
                    try { BattleSession.RaftCreated(__result); } catch (Exception e) { BattleSession.RescueFailed(e); }
            }
        }
    }
}
