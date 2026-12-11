using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Patches
{
    // (Allied battle AI, package 4: the allies' kills do not count for the player's medals and service
    // record) Whose each kill is, as the game itself credits it (Battle/BattleSession.Credit has the rule and its sources): a unit flagged
    // destroyed, read before the game scores it (ObjectBase.setDestroyedFlag), and a hit that brings an aircraft down (Blastzone.OnHitUnit,
    // private: the aircraft not falling before the hit, falling after it; the blast's side its private _taskforce). Only in a campaign battle
    // with an allied side (BattleSession.CreditOn, the first test, which touches no game member): in any other battle each body is that one
    // test. A class each, as the convoy's patches are: one method gone in a game update takes only its own patch with it. Any failure turns
    // the watch off for the battle (BattleSession.CreditFailed: his awards then share the kills by the rounds fired, as before).
    [HarmonyPatch(typeof(ObjectBase), nameof(ObjectBase.setDestroyedFlag))]
    internal static class AlliedKillPatch
    {
        private static void Prefix(ObjectBase __instance)
        {
            if (BattleSession.CreditOn)
                try { Destroyed(__instance); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Destroyed(ObjectBase unit)
        {
            if (unit != null && !unit.IsDestroyed)
                BattleSession.UnitDestroyed(unit);
        }
    }

    [HarmonyPatch(typeof(Blastzone), "OnHitUnit")]
    internal static class AlliedAirKillPatch
    {
        // The aircraft hit was still flying (`__state`): only then can this hit be the one that brought it down.
        private static void Prefix(ObjectBase hitObject, ref bool __state)
        {
            __state = false;
            if (BattleSession.CreditOn)
                try { __state = Flying(hitObject); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        private static void Postfix(ObjectBase hitObject, Taskforce ____taskforce, bool __state)
        {
            if (__state && BattleSession.CreditOn)
                try { Downed(hitObject, ____taskforce); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        // (Shared with the gun and CIWS patches below.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool Flying(ObjectBase unit) =>
            // (Any aircraft: a campaign one, or one its carrier or field launched in
            // the battle (BattleSession.Credit: NoteWing).)
            unit != null && unit.IsAirUnit && !unit.IsDestroyed && !unit._externalDestructionNotified;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Downed(ObjectBase unit, Taskforce shooter)
        {
            if (unit != null && (unit.IsDestroyed || unit._externalDestructionNotified))
                BattleSession.AircraftDowned(unit, shooter);
        }
    }

    // ((Allied battle AI, package 4) The two other ways the game brings an aircraft down with a side's credit, neither
    // through Blastzone.OnHitUnit (the game's code, 0.9.3): a shell's or cannon round's hit (the game's Projectile.ProcessCollision: the air
    // unit's branch calls notifyOfHit itself with no blast, the kill score to the projectile's _taskforce), and a CIWS
    // mount's intercept (the game's WeaponSystemCIWS.InterceptAirTarget: the kill score to its _baseObject's taskforce,
    // then notifyOfExternalDestruction). The same rule: the aircraft flying before, falling after, the side the game scores.
    [HarmonyPatch(typeof(Projectile), "ProcessCollision")]
    internal static class AlliedGunKillPatch
    {
        // The unit the round hit (read as the game reads it), when it is a campaign aircraft still flying.
        private static void Prefix(RaycastHit actualHit, ref ObjectBase __state)
        {
            __state = null;
            if (BattleSession.CreditOn)
                try { __state = Hit(actualHit); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        private static void Postfix(Projectile __instance, ObjectBase __state)
        {
            if (__state != null && BattleSession.CreditOn)
                try { Downed(__instance, __state); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ObjectBase Hit(RaycastHit hit)
        {
            ObjectBase unit = hit.transform == null ? null : hit.transform.root.GetComponentInChildren<ObjectBase>();
            return AlliedAirKillPatch.Flying(unit) ? unit : null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Downed(Projectile round, ObjectBase unit) => AlliedAirKillPatch.Downed(unit, round._taskforce);
    }

    [HarmonyPatch(typeof(WeaponSystemCIWS), nameof(WeaponSystemCIWS.InterceptAirTarget))]
    internal static class AlliedCiwsKillPatch
    {
        private static void Prefix(ObjectBase target, ref bool __state)
        {
            __state = false;
            if (BattleSession.CreditOn)
                try { __state = AlliedAirKillPatch.Flying(target); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        private static void Postfix(WeaponSystemCIWS __instance, ObjectBase target, bool __state)
        {
            if (__state && BattleSession.CreditOn)
                try { Downed(__instance, target); } catch (Exception e) { BattleSession.CreditFailed(e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Downed(WeaponSystemCIWS mount, ObjectBase target) => AlliedAirKillPatch.Downed(target, mount._baseObject?._taskforce);
    }
}
