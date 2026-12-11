using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P6, package D, D4 and D5) The game master's distractions' groups
    // given their boxes once the cast has placed them (EnemyLandings.Distractions decides them and their arrivals; ArrivalPurpose.Distraction,
    // Arrival.Box naming the box), at each plan of a side it runs for (never ForPlayer):
    // - an offensive's raider ("laneraid:<trunk>") or boat ("lane:<trunk>") on his trunk's barrier (EnemyLanding.LanePoints, the points its
    //   group can sail to within its navy's waters) until the offensive ends (EndAt);
    // - a demonstration's capital group on its box (EnemyLanding.Point) for DemonstrationHours once there.
    // Each box a distraction's (LaneTask.Distraction): never through the gate nor counted (on top of the usual strength), held to it
    // (HoldsLane). One whose distraction is over is let be (home, then the removal rules).
    internal sealed partial class Commander
    {
        // (D4, for the plan's decision before this plan's round: the lanes from its context) His trunks (EnemyTrunks) and depots (EnemyDepots).
        internal List<Lane> TrunksFor(SideView view, AiContext context)
        {
            _seaLanes ??= context?.Lanes;
            return EnemyTrunks(view);
        }

        internal List<Data.BaseDefinition> DepotsFor(SideView view, AiContext context)
        {
            _seaLanes ??= context?.Lanes;
            return EnemyDepots(view);
        }

        private void Distractions(SideView view, SideAiState ai)
        {
            if (ForPlayer || !Rhythm.RunsFor(_state, ai.SideId) || ai.Distractions.Count == 0)
                return;
            foreach (Arrival arrival in ai.Arrivals)
            {
                if (arrival.Purpose != ArrivalPurpose.Distraction || arrival.Box == null || arrival.Sent || arrival.GroupId == 0)
                    continue;
                arrival.Sent = true;
                EnemyLanding distraction = ai.Distractions.FirstOrDefault(d => d.ArrivalIds.Contains(arrival.Id));
                if (distraction == null || distraction.Outcome != null || !(_state.TaskForces.FirstOrDefault(t => t.Id == arrival.GroupId) is TaskForce group))
                    continue;
                int colon = arrival.Box.IndexOf(':');
                string kind = colon > 0 ? arrival.Box.Substring(0, colon) : arrival.Box;
                bool demonstration = kind == LaneTask.Demonstration;
                List<GeoPoint> points = demonstration ? (distraction.Point is GeoPoint at ? new List<GeoPoint> { at } : new List<GeoPoint>()) : distraction.LanePoints.ToList();
                points = HomePoints(ai, group, points.Where(p => SeaReach(group, p))).ToList();
                if (points.Count == 0 || !(distraction.Point is GeoPoint center))
                    continue;
                var task = new LaneTask
                {
                    MoverId = group.Id, Kind = demonstration ? LaneTask.Demonstration : kind == LaneRaid ? LaneRaid : null,
                    // (A raider's lane keyed as RaidTrunks keys it, a boat's as PatrolLanes does: neither sends another of its own there.)
                    Lane = demonstration || kind == LaneRaid ? arrival.Box : distraction.LaneKey, Name = distraction.LaneName, Center = center, Distraction = true,
                    // (An offensive's to its end; a demonstration its hours once on its box.)
                    Hours = demonstration ? EnemyLandings.DemonstrationHours : 0, Until = demonstration ? default : distraction.EndAt,
                };
                task.Points.AddRange(points);
                if (!Assign(ai, task))
                    continue;
                Drop(group);
                if (!distraction.GroupIds.Contains(group.Id))
                    distraction.GroupIds.Add(group.Id);
                if (demonstration)
                    distraction.GroupId = group.Id;
            }
        }
    }
}
