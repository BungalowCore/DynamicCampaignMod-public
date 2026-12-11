using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.3, d23-yardicon: where ships join) The map's crane badge marks where the player's new ships really join
// (Shipyards.ShipJoins, what UI/Map/BaseLayer and the base screen show): under the depot chain each of his fleets' base, the very ports the
// Shipyard panel's Join at offers (ChoiceYards) and where a ship ordered for that fleet is commissioned. East Asia, where the yard
// seemed to move to Darwin: an Australian ship joins the Australian Fleet at Darwin, so Darwin has the badge, not Fleet Base East (Sydney, the yard
// in campaign.json). A fleet's base picked elsewhere moves the badge (FleetBasesVersion tells the map).
internal static class YardBadgeTests
{
    private static readonly (string Campaign, string Side)[] Played =
    {
        ("atlantic_1972_hold_the_gap", "blue"), ("atlantic_1972_red_storm_rising", "red"), ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"),
    };

    // Every shipped campaign: the badges are the Join at choices of the player's ships, his own ports, never an airfield.
    public static void TheBadgesAreWhereShipsJoin()
    {
        foreach (var (id, side) in Played)
        {
            CampaignSim sim = GameMasterWorlds.Start(id, side);
            HashSet<string> joins = sim.Shipyards.ShipJoins(side);
            Assert.True(SupplyChain.On(sim.State, side) && joins.Count > 0, $"{id}: under the depot chain, {joins.Count} join points");
            var offered = new HashSet<string>(sim.State.Definition.catalogue.Where(e => e.side == side && !e.aircraft && !e.ground)
                .SelectMany(e => sim.Shipyards.ChoiceYards(e)).Select(b => b.id));
            Assert.True(offered.SetEquals(joins), $"{id}: the badges ({string.Join(", ", joins.OrderBy(x => x))}) are Join at's ports ({string.Join(", ", offered.OrderBy(x => x))})");
            Assert.True(joins.All(j => sim.State.OwnerOf(j) == side && sim.State.Base(j)?.kind != BaseKind.AirBase), $"{id}: the player's ports");
        }
    }

    // East Asia: an Australian ship joins at Darwin (the Australian Fleet's base), commissioned there; Darwin badged, Fleet Base East not.
    // The fleet's base picked at another of its ports: the badge goes with it.
    public static void AnAustralianShipJoinsAtDarwin()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", "blue");
        HashSet<string> joins = sim.Shipyards.ShipJoins("blue");
        Assert.True(joins.Contains("darwin") && !joins.Contains("sydney"), $"Darwin badged, Fleet Base East not ({string.Join(", ", joins.OrderBy(x => x))})");
        CatalogueEntry aussie = sim.State.Definition.catalogue.First(e => e.side == "blue" && e.nation == "Australia" && !e.aircraft && !e.ground);
        Assert.True(sim.Shipyards.YardFor(aussie)?.id == "sydney" && sim.Shipyards.JoinsAt(aussie, null)?.id == "darwin", "built at Sydney's yard, joins at Darwin by default");
        sim.State.Points["blue"] = 100000;
        Assert.True(sim.Shipyards.Order(aussie) == null, "ordered");
        BuildOrder order = sim.State.BuildOrders.Last();
        int before = sim.State.TaskForces.Count;
        order.Started = sim.State.Now.AddDays(-order.Days - 1);
        sim.Shipyards.Update();
        TaskForce built = sim.State.TaskForces.Skip(before).FirstOrDefault(t => t.Ships.Any(h => h.UnitIni == aussie.unit));
        Assert.True(built != null && built.PortId == "darwin", $"commissioned at Darwin ({built?.PortId})");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("commissioned at Darwin")), "told: commissioned at Darwin");

        FleetDefinition fleet = sim.State.Definition.FleetsOf("blue").Single(f => f.id == "australian_fleet");
        BaseDefinition other = SupplyChain.PortsOf(sim.State, "blue", fleet).FirstOrDefault(b => b.id != "darwin");
        int version = sim.State.FleetBasesVersion;
        Assert.True(other != null && SupplyChain.SetFleetBase(sim.State, "blue", fleet, other) == null && sim.State.FleetBasesVersion == version + 1, $"the fleet's base picked at {other?.name}");
        joins = sim.Shipyards.ShipJoins("blue");
        Assert.True(joins.Contains(other.id) && !joins.Contains("darwin"), $"the badge moved with it ({string.Join(", ", joins.OrderBy(x => x))})");
    }
}
