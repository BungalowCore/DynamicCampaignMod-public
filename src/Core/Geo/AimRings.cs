namespace DynamicCampaignMod.Core.Geo
{
    // ((Red lines all over the battle's map and the globe while aiming bombs at a land unit) The game's aim
    // state (SeapowerUI.ViewModels.AttackingState.UpdateDisplayedRange) works out an unguided bomb's reach against a hovered unit as the
    // fall from the aircraft's height to the unit's (Utils.BombTimeToDrop): a land unit standing higher than the aircraft makes it the
    // square root of a negative, NaN; Mathf.Min(NaN, float.MaxValue) gives MaxValue, and the maximum-range ring gets a radius of some
    // 2x10^35 degrees, its points at even bearings but arbitrary distances round the globe, joined in order: a star of straight lines
    // through the battle. The game's own fault, in any mission with a land target above a low aircraft; the mod can only keep the rings
    // off (Game/Patches/AimRingPatch, in its battles): a radius in degrees of latitude that is no number, infinite or past half the
    // globe is no ring, 0 (the game then hides the ring, MapArcTessellateSystem, and its label, AttackingState.IsMaximumRangeLabelVisible).
    internal static class AimRings
    {
        public const double MostDeg = 180;

        public static double Sane(double inLat) => double.IsNaN(inLat) || double.IsInfinity(inLat) || inLat > MostDeg ? 0 : inLat;
    }
}
