using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.2) Moved from UI/Map/OrdersMenu.MissionName, unchanged: a group's or flight's mission in a few words, for the bottom bar, the
    // Forces list, the MISSION panel and the Fleet panel.)
    internal static class MissionNames
    {
        // "Patrol", "Hunt", "Escort Convoy 3", "CAP", "Cover DESRON 15", "Search", "Follow CTG 70.1", "Rendezvous with CTG 70.1",
        // "Merge with CTG 70.1", "Invade Sasebo" (short, for the bottom bar and the Forces list).
        public static string Of(CampaignSim sim, Mover mover) => NameOf(sim, mover) + (sim.Missions.IsRelieved(mover) ? " (relieved)" : "");

        private static string NameOf(CampaignSim sim, Mover mover) => mover?.Mission?.Kind switch
        {
            MissionKind.Patrol => "Patrol",
            MissionKind.Hunt => mover.Mission.TargetId != 0 ? "Hunt (closing in)" : "Hunt",
            MissionKind.Escort => $"Escort {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            MissionKind.Cap => "Combat air patrol",
            MissionKind.Cover => $"Cover {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            // ((Rework N4) A patrol aircraft's search covering a lane.)
            MissionKind.Search => mover.Mission.SegmentId != null ? "Cover lane" : "Search",
            MissionKind.CoverLane => "Cover lane",
            MissionKind.Follow => $"Follow {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            MissionKind.Rendezvous => $"Rendezvous with {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            MissionKind.Replenish => $"Replenish {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            MissionKind.Join => $"Merge with {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            MissionKind.Invade => $"Invade {sim.State.Base(mover.Mission.BaseId)?.name}",
            // ((Rework I5) A landing on a beach; merged from main with package I.)
            // ((1.0.3, C4, "2. Troops too") Troops landing through a supply harbour of ours.)
            MissionKind.LandBeach when sim.Fronts?.Map?.Cell(mover.Mission.CellId) is LandCell harbour && sim.Invasions.BeachheadAt(harbour, mover.SideId)?.Harbour == true
                => $"Land troops at the supply harbour {Invasions.At(sim.Invasions.BeachName(harbour))}",
            MissionKind.LandBeach => $"Land on the beach {Invasions.At(sim.Invasions.BeachName(sim.Fronts?.Map?.Cell(mover.Mission.CellId)))}",
            // ((1.0.3, C4: "4 ships · supply harbour · Yellow Sea") A supply harbour.)
            MissionKind.SupplyHarbour => "Supply harbour",
            MissionKind.StrikeBase => $"Strike {sim.State.Base(mover.Mission.BaseId)?.name}",
            MissionKind.StrikeRail => $"Strike the rail at {sim.Fronts?.Rail?.Node(mover.Mission.RailNodeId)?.name}",
            MissionKind.StrikeSite => $"Strike {sim.Strikes?.SiteOrder(mover.Mission.SiteOrderId)?.SiteName ?? "a land site"}",
            MissionKind.FrontSupport => sim.Supports.MissionLine(mover.Mission.FrontId),
            MissionKind.Refuel => $"Refuel {sim.State.Mover(mover.Mission.TargetId)?.Name}",
            MissionKind.TankerStation => "Tanker station",
            MissionKind.ReturnToPort => $"Return to {sim.State.Base(mover.Mission.BaseId)?.name}",
            MissionKind.CoverLanding => $"Cover {sim.State.Mover(mover.Mission.TargetId)?.Name}'s landing",
            MissionKind.GuardBase => $"Guard {sim.State.Base(mover.Mission.BaseId)?.name}",
            _ => null,
        };
    }
}
