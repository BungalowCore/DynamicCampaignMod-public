using System;
using System.Reflection;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;

namespace DynamicCampaignMod.Game.Patches
{
    // (("Red lines" over the battle's map and the globe while aiming bombs at a land unit; Core/Geo/AimRings) The
    // game's aim state works out a bomb's reach against the hovered unit at most five times a second (AttackingState.UpdateDisplayedRange, from
    // MouseAction and Update); a land unit standing higher than the aircraft makes it NaN, and its maximum-range ring a star of lines round the
    // globe. After the game's method, in the mod's battles only (BattleSession.Active): each of its four ring radii (MaxRangeInLat,
    // NoEscapeRangeInLat, HorizonMaxRangeInLat, HorizonMinRangeInLat) that AimRings.Sane refuses is set to 0 by its own setter (which raises
    // its binding), and the game's NotifyRangeLabelBindings is called again for the labels: the ring and its label hidden in the same call that
    // made them, so nothing flashes. Climb above the unit and the next call has a true reach: the ring is back. The tooltip's figures are left
    // as the game has them. AttackingState is internal: found by name (GameFacts.AttackingStateType; its members in GameFacts, AimRings, so a
    // renamed one shows as MISSING in the log and the patch is not made). Should it throw, it is off for the session, logged once: the game's
    // own lines come back, nothing else is touched.
    [HarmonyPatch]
    internal static class AimRingPatch
    {
        private static readonly string[] Rings = { "MaxRangeInLat", "NoEscapeRangeInLat", "HorizonMaxRangeInLat", "HorizonMinRangeInLat" };
        private static PropertyInfo[] _rings;
        private static MethodInfo _notify;
        private static bool _failed;

        private static Type State => GameTypes.ByName(GameFacts.AttackingStateType);

        private static MethodBase TargetMethod() => State is Type t ? AccessTools.Method(t, "UpdateDisplayedRange") : null;

        private static bool Prepare()
        {
            if (!(State is Type t) || TargetMethod() == null || !GameFacts.Has(GameFacts.AimRings))
                return false;
            var rings = new PropertyInfo[Rings.Length];
            for (int i = 0; i < Rings.Length; i++)
                if ((rings[i] = AccessTools.Property(t, Rings[i])) == null || rings[i].PropertyType != typeof(double) || rings[i].GetGetMethod(true) == null || rings[i].GetSetMethod(true) == null)
                    return false;
            _notify = AccessTools.Method(t, "NotifyRangeLabelBindings");
            _rings = rings;
            return _notify != null;
        }

        private static void Postfix(object __instance)
        {
            if (_failed || _rings == null || __instance == null || !BattleSession.Active)
                return;
            try
            {
                bool changed = false;
                foreach (PropertyInfo ring in _rings)
                {
                    double radius = (double)ring.GetValue(__instance, null);
                    if (AimRings.Sane(radius) != radius)
                    {
                        ring.SetValue(__instance, AimRings.Sane(radius), null);
                        changed = true;
                    }
                }
                if (changed)
                    _notify.Invoke(__instance, null);
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"Aim rings: keeping the range rings off the map when the game works out no reach failed ({e.GetBaseException().Message}); off for this session, the game's own rings.");
            }
        }
    }
}
