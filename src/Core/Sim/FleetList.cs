using System;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.2) The Fleet panel's pure part (UI/Strategy/FleetViewModel): the Ships tab's filter
    // (All, At sea, In port, Short of fuel or ammo), "short" (a figure under 30 %, the amber of its bar), the damage as the game names it
    // (its linear campaign's pill: Light, Moderate, Heavy), the order of the cards (the player's own group first, then by name), the
    // header's line and the empty line. Plain code, no LINQ: the filter and the "short" test run on every tick the panel is open.
    internal enum FleetFilter
    {
        All,
        AtSea,
        InPort,
        Short,
    }

    // The game's damage levels (SeapowerUI.Damage: Undamaged, Light, Medium, Heavy; its pill's brushes Brush.Damage.Light, .Moderate, .Heavy).
    internal enum DamageLevel
    {
        None,
        Light,
        Moderate,
        Heavy,
    }

    internal static class FleetList
    {
        // Under this share (as shown, in whole percent) fuel or ammunition is short: its figure and bar amber, the "Short" filter lists its group.
        public const int ShortPercent = 30;
        // Less damage than this isn't shown (the DETAILS screen's own threshold: "damaged 0 %" never).
        public const double DamagedFrom = 0.005;

        // A level 0-1 as the panel writes it, in whole percent (rounded as "P0" rounds: half away from zero).
        public static int Percent(double level) => (int)Math.Round(Math.Max(0, Math.Min(1, level)) * 100, MidpointRounding.AwayFromZero);

        // Short of fuel (never a nuclear ship) or of ammunition (never an unarmed one).
        public static bool IsShort(int fuelPercent, bool nuclear, int ammoPercent, bool unarmed) =>
            !nuclear && fuelPercent < ShortPercent || !unarmed && ammoPercent < ShortPercent;

        // Whether a task force's card is listed under `filter` (its whole card: the ships of a short group all shown, as the group is what is
        // sent for supply).
        public static bool Shows(FleetFilter filter, bool atSea, bool anyShort) => filter switch
        {
            FleetFilter.AtSea => atSea,
            FleetFilter.InPort => !atSea,
            FleetFilter.Short => anyShort,
            _ => true,
        };

        // The game's thresholds (SeapowerUI.Unit.damageFromNumber): under half Light, under three quarters Moderate (its "Medium", shown
        // "Moderate" as its linear campaign's debrief says), else Heavy; under DamagedFrom none.
        public static DamageLevel Damage(double damage) =>
            damage < DamagedFrom ? DamageLevel.None : damage < 0.5 ? DamageLevel.Light : damage < 0.75 ? DamageLevel.Moderate : DamageLevel.Heavy;

        // The pill's word ("" for none), and the game's brush key's last part (Brush.Damage.<this>).
        public static string DamageText(DamageLevel level) => level == DamageLevel.None ? "" : level.ToString();

        // The cards' order: the player's own group (his flagship's, `ownId`; 0 none) first, then by name (ascending or not), then by id (two of a
        // name keep one order).
        public static int Compare(TaskForce a, TaskForce b, int ownId, bool ascending)
        {
            bool aOwn = ownId != 0 && a.Id == ownId, bOwn = ownId != 0 && b.Id == ownId;
            if (aOwn != bOwn)
                return aOwn ? -1 : 1;
            int byName = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (byName != 0)
                return ascending ? byName : -byName;
            return a.Id.CompareTo(b.Id);
        }

        // The header's line: "15 task forces · 61 ships" (all of ours listed, whatever the filter).
        public static string Context(int groups, int ships) =>
            $"{groups} task force{(groups == 1 ? "" : "s")} · {ships} ship{(ships == 1 ? "" : "s")}";

        // The one line when no card is listed.
        public static string EmptyText(FleetFilter filter, int groups) =>
            groups == 0 ? "No task forces." : filter switch
            {
                FleetFilter.AtSea => "No task force at sea.",
                FleetFilter.InPort => "No task force in port.",
                FleetFilter.Short => "No ship short of fuel or ammunition.",
                _ => "No task forces.",
            };

        // A cheap running hash of integers (the panel's "has the list changed" signature: no strings built per tick).
        public static long Mix(long hash, long value) => unchecked((hash ^ value) * 1099511628211L + 17);
    }
}
