using System;

namespace DynamicCampaignMod.Core.Sim
{
    // (Make the box work.) The game's Relative Positions box only sets a flag: the escorts' tasks were given once with the
    // old setting and keep it. Ticked, a station is (starboard, ahead) of the leader and turns with it; unticked, it is (east, north) of the leader and doesn't.
    // Changing the box leaves the formation as it stands at that moment (the same turn the game does on adding a unit to one with the box off): this is the
    // station's new numbers, the leader on `leaderHeadingDeg`. In the battle: Game/Battle/BattleSession.Stations, RelativePositionsChanged.
    internal static class FormationBox
    {
        public static (double X, double Z) Converted(double x, double z, double leaderHeadingDeg, bool nowRelative)
        {
            double angle = (nowRelative ? -leaderHeadingDeg : leaderHeadingDeg) * Math.PI / 180;
            return (x * Math.Cos(angle) + z * Math.Sin(angle), -x * Math.Sin(angle) + z * Math.Cos(angle));
        }
    }
}
