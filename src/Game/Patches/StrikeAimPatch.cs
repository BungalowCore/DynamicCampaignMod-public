using System;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.25, Battle AI overhaul, package C: true-position aim) The game's AirStrike begins its transit by
    // taking its target's TRUE position (the game's 0.8.5 AirStrikeStates.Transition.onEnter: _airStrike._targetGeoPos =
    // _initialTargets[0]._geoPosition; its self-jamming strikers ordered to jam there, setOrder(Order.Type.Jam, _targetGeoPos)), and its
    // MissileAttack and BombingRun set their attack waypoint once from _targetGeoPos as they begin (a strike whose transit starts inside its
    // attack range goes on to them in the same update); AirStrike.OnUpdate re-aims only at a live track known within 20 nm. For the battle
    // AI's own strikes (BattleSession.AimStrike: the commander's, after its air is given back too) the Postfix puts the side's own track
    // position back at once, its transit heading and its jammers' Jam order with it; with no position on the side's tables, the
    // aim it had before onEnter (the Prefix's __state: the commander's last, never the truth). Any other strike is left as the game has it.
    // Every half second after, BattleSession.AimMadeStrikes keeps the strike on the side's track. Should it fail, it is left off for the
    // session (logged once): the half-second re-aim still holds, a moment later.
    [HarmonyPatch(typeof(AirStrikeStates.Transition), "onEnter")]
    internal static class StrikeAimPatch
    {
        private static bool _failed;

        private static void Prefix(AirStrike ____airStrike, out GeoPosition __state)
        {
            __state = ____airStrike != null ? ____airStrike._targetGeoPos : default;
        }

        private static void Postfix(AirStrike ____airStrike, ref float ____heading, GeoPosition __state)
        {
            if (_failed || ____airStrike == null || !BattleSession.Active)
                return;
            try
            {
                Aim(____airStrike, ref ____heading, __state);
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"Battle AI: aiming its strikes at its own track as they begin their transit failed ({e.GetBaseException().Message}); the half-second re-aim goes on.");
            }
        }

        // (Compiled against the game's members at its call, inside the try: NoInlining.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Aim(AirStrike strike, ref float heading, GeoPosition before) => BattleSession.AimStrike(strike, ref heading, before);
    }
}
