using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The player's air missions (0.19.1: combat air patrol and search patrols; not relieved: the player sends another
// flight): Sim/Missions for a flight.
internal static class AirMissionTests
{
    // Two F-15s from Kadena, up.
    private static Flight Eagles(CampaignSim sim)
    {
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        for (int step = 0; step < 12 && !sim.State.Flights.Any(f => f.Name == "Eagle 1"); step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        return sim.State.Flights.Single(f => f.Name == "Eagle 1");
    }

    private static void Steps(CampaignSim sim, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
    }

    // A combat air patrol: the flight orbits CapOrbitNm round the point (near Kadena, over its own field even: it doesn't
    // land there), round and round, until bingo fuel; then home, its mission over, not relieved.
    public static void ACombatAirPatrolOrbitsUntilBingo()
    {
        CampaignSim sim = TestWorld.NewSim();
        Flight flight = Eagles(sim);
        GeoPoint over = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("kadena")), 0, 10);
        Assert.True(sim.Missions.Cap(flight, over) == null, "on combat air patrol");
        Assert.True(flight.Route.All(p => System.Math.Abs(GeoPoint.DistanceNm(p.Point, over) - Missions.CapOrbitNm) < 0.5), "its orbit");
        Steps(sim, 6);
        Assert.True(sim.State.Flights.Contains(flight) && flight.Mission?.Kind == MissionKind.Cap && !flight.Returning
                    && GeoPoint.DistanceNm(flight.Position, over) <= Missions.CapOrbitNm + 10, $"still orbiting an hour on ({GeoPoint.DistanceNm(flight.Position, over):0} nm off)");
        for (int step = 0; step < 6 * 24 && sim.State.Flights.Contains(flight) && !flight.Returning; step++)
            Steps(sim, 1);
        Assert.True(!sim.State.Flights.Contains(flight) || flight.Returning && flight.Mission == null, "home at bingo, its mission over");
    }

    // Cover over one of our groups at sea: the flight orbits it and follows it as it sails; over when it is in port.
    public static void CoverFollowsTheGroup()
    {
        CampaignSim sim = TestWorld.NewSim();
        Flight flight = Eagles(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("kadena")), 0, 60);
        group.Route.Clear();
        Assert.True(sim.Missions.Cover(flight, group) == null, "covering it");
        group.Position = GeoPoint.Offset(group.Position, 0, 40);
        Steps(sim, 1);
        Assert.True(GeoPoint.DistanceNm(flight.Mission.Point, group.Position) < 1, "re-centred on the group once it has moved");
        Assert.True(sim.Missions.Describe(flight).StartsWith("covering Escort Flotilla 2"), sim.Missions.Describe(flight));
        group.PortId = "white_beach";
        Steps(sim, 1);
        Assert.True(flight.Mission == null && flight.Returning, "the group in port: home");
    }

    // A search: round a box of the chosen size; a course from the map ends it; only our flights in the air take one.
    public static void ASearchRoundsItsBox()
    {
        CampaignSim sim = TestWorld.NewSim();
        Flight flight = Eagles(sim);
        GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("kadena")), 90, 120);
        Assert.True(sim.Missions.Search(flight, at, 80) == null, "searching");
        Assert.True(flight.Route.Count == 4 && flight.Route.All(p => System.Math.Abs(GeoPoint.DistanceNm(p.Point, at) - 80 * System.Math.Sqrt(2)) < 1), "round the box's corners");
        Assert.True(sim.Missions.Course(flight, GeoPoint.Offset(at, 0, 50), append: false) == null && flight.Mission == null, "a course ends it");
        sim.Orders.ReturnToBase(flight);
        Assert.True(sim.Missions.Cap(flight, at) != null, "not one going home");
    }

    // A flight reaching its field part-way through a long step (high time compression) lands with what it has left: it
    // burns fuel holding only for the rest of the step (0.19.1: charged the whole step's on top, flights coming home with
    // their reserve ran dry as they landed); and one holding on station turns home in time, its fuel burnt holding counted.
    public static void FlightsComingHomeLandWithTheirReserve()
    {
        CampaignSim sim = TestWorld.NewSim();
        Flight flight = Eagles(sim);
        GeoPoint kadena = sim.State.Position(sim.State.Definition.Base("kadena"));
        flight.Position = GeoPoint.Offset(kadena, 90, 45);
        sim.Orders.ReturnToBase(flight);
        double burnt = 10.0 / 60 * sim.Catalog.Aircraft(flight.UnitIni).LoiterBurnNmPerHour;
        flight.FuelNm = 45 + burnt * 0.75;
        Steps(sim, 1);
        Assert.True(!sim.State.Flights.Contains(flight) && !sim.State.Messages.Any(m => m.Text.Contains("ran out of fuel")), "landed, not lost");

        Flight cap = Eagles(sim);
        Assert.True(sim.Missions.Cap(cap, GeoPoint.Offset(kadena, 90, 300)) == null, "(out on a patrol 300 nm off)");
        for (int step = 0; step < 6 * 24 && sim.State.Flights.Contains(cap); step++)
            Steps(sim, 1);
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("ran out of fuel")), "home before its fuel ran out");
    }
}
