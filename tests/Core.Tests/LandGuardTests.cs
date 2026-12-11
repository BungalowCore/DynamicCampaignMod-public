using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.24.2 (missions given in the middle of land): a guess at where enemy ships are (an Admiralty report's area, a contact's
// dead-reckoned place) is never ashore.
internal static class LandGuardTests
{
    // Off Chinhae (south Korea), at sea.
    private static readonly GeoPoint OffChinhae = new GeoPoint(34.95, 128.75);

    // A run on course 325 from off Chinhae stops at the coast: the point a ship could be at, short of the run; at sea, a run
    // keeps its whole length. A point inland is moved to the nearest sea.
    public static void DeadReckoningStopsAtTheCoast()
    {
        NavGrid nav = TestWorld.Nav;
        GeoPoint from = nav.AtSea(OffChinhae);
        Assert.True(nav.IsNavigable(from), $"(off Chinhae at sea: {from.Lat:0.00}, {from.Lon:0.00})");
        Assert.True(!nav.IsNavigable(GeoPoint.Offset(from, 325, 50)), "(50 nm on 325 is in Korea)");
        GeoPoint run = nav.Reckon(from, 325, 50);
        Assert.True(nav.IsNavigable(run) && GeoPoint.DistanceNm(from, run) < 50, $"stopped at the coast ({GeoPoint.DistanceNm(from, run):0} nm run)");
        GeoPoint open = nav.Reckon(from, 160, 40);
        Assert.True(nav.IsNavigable(open) && System.Math.Abs(GeoPoint.DistanceNm(from, open) - 40) < 0.5, $"open sea: the whole run ({GeoPoint.DistanceNm(from, open):0.0} nm)");
        GeoPoint seoul = new GeoPoint(37.55, 127.0);
        Assert.True(!nav.IsNavigable(seoul) && nav.IsNavigable(nav.AtSea(seoul)), "Seoul moved to the sea");
    }

    // An Admiralty report on a force close in to a coast, wrong (outside the area it gives) or right, from several places: its area
    // is always centred at sea.
    public static void AdmiraltyAreasAreAtSea()
    {
        GeoPoint[] places = { OffChinhae, new GeoPoint(42.9, 131.9), new GeoPoint(33.3, 129.6), new GeoPoint(38.3, 128.8) };
        foreach (bool wrong in new[] { true, false })
            foreach (GeoPoint place in places)
            {
                CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
                TaskForce enemy = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
                sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t != enemy && t.AtSea);
                sim.Orders.Sortie(enemy);
                enemy.Position = sim.Nav.AtSea(place);
                enemy.Route.Clear();
                enemy.SailedAt = sim.State.Now.AddDays(-1);
                SideAiState red = sim.AI.Memory("red");
                red.NextPlan = red.NextReact = System.DateTime.MaxValue;
                red.Tasks.Clear();
                TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
                sim.Orders.Sortie(desron);
                desron.Route.Clear();
                desron.Position = GeoPoint.Offset(enemy.Position, 135, 500);
                sim.State.IntelOf("blue").Contacts.Clear();
                sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = desron.Ships.Count, Identified = true };
                red.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = enemy.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
                sim.State.NextAdmiraltyOrder = sim.State.Now;
                sim.State.NextOperation = System.DateTime.MaxValue;
                sim.Admiralty.IntelChanceScale = 100;
                sim.Admiralty.IntelWrongShare = wrong ? 1 : 0;
                sim.Advance(sim.State.Now.AddMinutes(1));
                AdmiraltyOrder order = sim.Admiralty.Standing.FirstOrDefault(o => o.TargetId == enemy.Id);
                Assert.True(order != null, $"an order on the force at {place.Lat:0.0}, {place.Lon:0.0}");
                Assert.True(sim.Nav.IsNavigable(order.Area), $"{(wrong ? "wrong" : "right")} report at {place.Lat:0.0}, {place.Lon:0.0}: its area at sea ({order.Area.Lat:0.00}, {order.Area.Lon:0.00})");
            }
    }
}
