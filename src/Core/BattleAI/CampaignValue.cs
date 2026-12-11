using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package I: risk weighed against campaign cost and mission importance)
    // How much the campaign task a group is on matters to its side (BattlePictures.Of, from its AI task):
    // a minor one (going home, regrouping, a scouting sweep), a routine one (a patrol, a station, a patrol lane, none), an important one (a
    // blockade, a hunt, the approaches of its own port, its coast, an intercept), a vital one (the escort of a convoy, a landing).
    internal enum MissionWeight
    {
        Minor,
        Routine,
        Important,
        Vital,
    }

    // A group's risk weighed against what it is worth to the campaign (the computer side's commander: BattleCommander, SidePlan). Each of
    // its ships is worth its value in campaign points (the side's catalogue entry's own cost, else its value by the scoring, Scoring.ShipValue:
    // not the Shipyard's price of her fit, Shipyards.CostOf, which adds the game's difference for it), times its scarcity (1 + 1 / the side's hulls of its class left in the campaign: the last of its class
    // twice its price, one of two 1.5 times, one of many about its price); what it would fight is worth the other side's prices for what
    // its side has identified (the median class's for a ship it hasn't: BattlePicture.UnknownSurface; scarcity unknown to it: none).
    // Its thresholds to close, to stay and to leave (CloseOdds, OpportunityOdds, WithdrawOdds and their hysteresis) are multiplied by
    //   Risk = clamp(clamp((ours / theirs) ^ RiskAversion, MinValueFactor, MaxValueFactor) x MissionFactor, MinRisk, MaxRisk),
    // RiskAversion the doctrine's: a Kirov against a lone frigate worth a tenth of it needs 1.41 x its odds to close at the Soviets' 0.15
    // (and leaves at 1.41 x its withdraw odds), a US cruiser as costly 1.6 x (0.3: 2.0, at most MaxValueFactor); a cheap group on a vital
    // task (a convoy's escort) closes at 0.7 x them. A cheap group against a
    // valuable target accepts a little worse odds for the trade (MinValueFactor), its task's importance doing the rest. Unknown values (0:
    // a picture built without the campaign, the tests' own): 1, nothing changes.
    internal static class CampaignValue
    {
        public const double MinValueFactor = 0.9, MaxValueFactor = 1.6, MinRisk = 0.7, MaxRisk = 1.75;
        // A change of a group's Risk this big is logged again (once per change: GroupMemory.Risk).
        public const double LogStep = 0.05;
        // (A group never leaves odds in its favour for its value: the withdraw threshold weighed is MaxLeaveOdds at
        // most (even odds; its doctrine's own, if higher, kept); the hysteresis on top, unweighed (BattleCommander: its band kept).)
        public const double MaxLeaveOdds = 1.0;

        public static double Leave(double leave, double risk) => Math.Min(leave * risk, Math.Max(leave, MaxLeaveOdds));

        public static double MissionFactor(MissionWeight weight) =>
            weight switch
            {
                MissionWeight.Minor => 1.15,
                MissionWeight.Important => 0.85,
                MissionWeight.Vital => 0.7,
                _ => 1,
            };

        public static string Text(MissionWeight weight) =>
            weight switch
            {
                MissionWeight.Minor => "a minor task",
                MissionWeight.Important => "an important task",
                MissionWeight.Vital => "a vital task",
                _ => "a routine task",
            };

        // A ship's price to its side (campaign points): its catalogue entry's cost, else its value by the scoring.
        public static double Points(CampaignState state, IUnitCatalog catalog, string sideId, string unitIni)
        {
            CatalogueEntry entry = state?.Definition?.catalogue?.FirstOrDefault(e => e.side == sideId && !e.aircraft && !e.ground && e.unit == unitIni);
            if (entry != null && entry.cost > 0)
                return entry.cost;
            try { return Math.Max(0, Scoring.ShipValue(catalog.Ship(unitIni))); }
            catch (Exception) { return 0; }
        }

        // 1 + 1 / its side's hulls of its class in the campaign (itself counted: 1 at least).
        public static double Scarcity(CampaignState state, string sideId, string unitIni)
        {
            int left = state?.TaskForces.Where(t => t.SideId == sideId).Sum(t => t.Ships.Count(h => h.UnitIni == unitIni)) ?? 0;
            return 1 + 1.0 / Math.Max(1, left);
        }

        // Its campaign task's weight (`task`: its side's AI task; null: none, or the player's own groups).
        public static MissionWeight MissionOf(TaskForce taskForce, AiTask task)
        {
            if (taskForce?.Convoy != null)
                return MissionWeight.Vital;
            switch (task)
            {
                case EscortTask _:
                case InvasionTask _:
                // ((Rework B2) A capital group covering a landing: as the escorts it stands for, which sailed inside the landing before.)
                case CoverLandingTask _:
                    return MissionWeight.Vital;
                case InterceptTask _:
                    return MissionWeight.Important;
                case LaneTask lane when lane.Kind == LaneTask.Blockade || lane.Kind == LaneTask.SubBlockade || lane.Kind == LaneTask.Hunt
                                        || lane.Kind == LaneTask.Approach || lane.Kind == LaneTask.Coastal:
                    return MissionWeight.Important;
                case LaneTask lane when lane.Kind == LaneTask.Scout:
                case ReturnTask _:
                case RegroupTask _:
                    return MissionWeight.Minor;
                default:
                    return MissionWeight.Routine;
            }
        }

        // What a group is worth (its ships afloat: UnitPicture.Value).
        public static double Ours(GroupPicture group) => group.Units.Sum(u => u.Value);

        // What `against` is worth to the other side (its ships: an identified one at its class's price, one not at the median's).
        public static double Theirs(BattlePicture picture, IEnumerable<ContactPicture> against) =>
            against.Where(c => c.Kind == TrackKind.Surface).GroupBy(c => c.Key).Select(g => g.First())
                .Sum(c => c.Identified ? c.Value : picture.UnknownSurface.Value);

        // The factor on its thresholds against `against` (1: no value known), and why (null: 1).
        public static (double Factor, string Why) Risk(BattlePicture picture, Doctrine d, GroupPicture group, IEnumerable<ContactPicture> against)
        {
            double ours = Ours(group), theirs = Theirs(picture, against);
            double value = ours <= 0 || theirs <= 0 || d.RiskAversion <= 0 ? 1 : Clamp(Math.Pow(ours / theirs, d.RiskAversion), MinValueFactor, MaxValueFactor);
            double mission = MissionFactor(group.Mission);
            double factor = Clamp(value * mission, MinRisk, MaxRisk);
            if (Math.Abs(factor - 1) < 1e-9)
                return (1, null);
            string worth = ours <= 0 || theirs <= 0 ? "values not known" : $"worth {ours:0} points to the campaign against {theirs:0}";
            return (factor, $"its thresholds x{factor:0.00}: {worth} (x{value:0.00} at its doctrine's {d.RiskAversion:0.##}), on {Text(group.Mission)} (x{mission:0.00})");
        }

        private static double Clamp(double x, double low, double high) => Math.Max(low, Math.Min(high, x));
    }
}
