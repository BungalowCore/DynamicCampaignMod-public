using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.1 rq-sell: only decommission, refund 35 % of the catalogue cost) A ship of ours in port taken out of service: 35 % of her
// class's Shipyard price to her side (damaged or not), gone for good, her group gone with its last ship; refused at sea, for a ship lent to us, one
// in refit, the enemy's; all or none when several go at once.
internal static class DecommissionTests
{
    public static void AShipInPortGoesFor35PercentOfHerPrice()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        TaskForce desron = state.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(!desron.AtSea && desron.Ships.Count >= 2, "(DESRON 15 in port)");
        Hull ship = desron.Ships[1];
        CatalogueEntry entry = state.Definition.catalogue.FirstOrDefault(e => !e.aircraft && !e.ground && e.unit == ship.UnitIni && e.side == desron.SideId)
                               ?? new CatalogueEntry { unit = ship.UnitIni, side = desron.SideId };
        int back = (int)Math.Round(0.35 * sim.Shipyards.CostOf(entry));
        ship.Damage = 0.6;
        Assert.True(back > 0 && sim.Shipyards.DecommissionPoints(ship, desron.SideId) == back, $"35 % of her price, damaged or not: {back}");

        // Refused: lent, in refit, at sea, the enemy's.
        ship.LoanedFor = 7;
        Assert.True(sim.Shipyards.DecommissionRefused(desron, ship)?.Contains("lent") == true, "lent");
        ship.LoanedFor = 0;
        ship.RefitTo = "Default";
        Assert.True(sim.Shipyards.DecommissionRefused(desron, ship)?.Contains("refit") == true, "in refit");
        // All or none: one refused, nothing goes.
        int points = state.PointsOf(desron.SideId), count = desron.Ships.Count;
        Assert.True(sim.Shipyards.Decommission(new List<(TaskForce, Hull)> { (desron, desron.Ships[0]), (desron, ship) }) != null
                    && desron.Ships.Count == count && state.PointsOf(desron.SideId) == points, "one refused: none goes");
        ship.RefitTo = null;
        TaskForce red = state.TaskForces.First(t => t.SideId != desron.SideId && t.Convoy == null);
        Assert.True(sim.Shipyards.DecommissionRefused(red, red.Ships[0]) != null, "the enemy's");

        // Done: the points, the ship gone, a message.
        Assert.True(sim.Shipyards.Decommission(new List<(TaskForce, Hull)> { (desron, ship) }) == null && !desron.Ships.Contains(ship) && desron.Ships.Count == count - 1
                    && state.PointsOf(desron.SideId) == points + back && state.Messages.Any(m => m.Text.Contains($"{ship.Name} decommissioned")), "decommissioned");
        // The group goes with its last ship.
        Assert.True(sim.Shipyards.Decommission(desron.Ships.Select(s => (desron, s)).ToList()) == null && !state.TaskForces.Contains(desron), "its last ship: the group gone");
        sim.Orders.Sortie(state.TaskForces.First(t => t.SideId == desron.SideId && t.Convoy == null && !t.AtSea));
        TaskForce sailed = state.TaskForces.First(t => t.SideId == desron.SideId && t.Convoy == null && t.AtSea);
        Assert.True(sim.Shipyards.DecommissionRefused(sailed, sailed.Ships[0]) == "Only a ship in port can be decommissioned.", "at sea");
    }

    // (1.0.1, package 3, S4) A group emptied by decommissioning gets Orders.Transfer's clean-up: an Admiralty order about it is
    // withdrawn at no cost, told; a group of ours following it ends its mission, told.
    public static void AGroupDecommissionedEndsWhatNamedIt()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        TaskForce desron = state.TaskForces.First(t => t.Name == "DESRON 15");
        var order = new AdmiraltyOrder { Id = state.NextId(), SideId = desron.SideId, Kind = OrderKind.CoverConvoy, Title = "Cover DESRON 15", Status = OrderStatus.Active,
                                         TargetId = desron.Id, Issued = state.Now, Deadline = state.Now.AddDays(2), RewardPoints = 50 };
        state.AdmiraltyOrders.Add(order);
        TaskForce other = state.TaskForces.First(t => t.SideId == desron.SideId && t != desron && t.Convoy == null);
        other.Mission = new GroupMission { Kind = MissionKind.Follow, TargetId = desron.Id, Point = desron.Position };
        int points = state.PointsOf(desron.SideId), back = desron.Ships.Sum(s => sim.Shipyards.DecommissionPoints(s, desron.SideId));
        Assert.True(sim.Shipyards.Decommission(desron.Ships.Select(s => (desron, s)).ToList()) == null && !state.TaskForces.Contains(desron), "emptied, gone");
        Assert.True(order.Status == OrderStatus.Cancelled && state.PointsOf(desron.SideId) == points + back
                    && state.Messages.Any(m => m.Text == "Withdrawn: Cover DESRON 15. DESRON 15 was decommissioned: nothing earned or lost."), "the order withdrawn, nothing earned or lost");
        Assert.True(other.Mission == null && state.Messages.Any(m => m.Text == $"{other.Name}: DESRON 15 was decommissioned, mission over."), "the follow ended, told");
    }

    // (1.0.1, package 3) A flight of ours covering a group decommissioned to its last ship goes home, told once, not left circling
    // with no course.
    public static void AFlightCoveringADecommissionedGroupGoesHome()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        TaskForce desron = state.TaskForces.First(t => t.Name == "DESRON 15");
        Squadron eagles = state.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        for (int step = 0; step < 12 && !state.Flights.Any(f => f.Name == "Eagle 1"); step++)
            sim.Advance(state.Now.AddMinutes(10));
        Flight eagle = state.Flights.Single(f => f.Name == "Eagle 1");
        eagle.Mission = new GroupMission { Kind = MissionKind.Cover, TargetId = desron.Id, Point = desron.Position };
        Assert.True(sim.Shipyards.Decommission(desron.Ships.Select(s => (desron, s)).ToList()) == null && !state.TaskForces.Contains(desron), "emptied, gone");
        Assert.True(eagle.Mission == null && eagle.Returning && eagle.LandingBaseId != null && eagle.Route.Count == 1, "the cover over, the flight home");
        Assert.True(state.Messages.Count(m => m.Text.StartsWith("Eagle 1") && m.Text.Contains("decommissioned")) == 1
                    && state.Messages.Any(m => m.Text == $"Eagle 1 returning to {state.Base(eagle.LandingBaseId).name} (DESRON 15 was decommissioned)."),
                    string.Join(" | ", state.Messages.Where(m => m.Text.StartsWith("Eagle 1")).Select(m => m.Text)));
    }
}
