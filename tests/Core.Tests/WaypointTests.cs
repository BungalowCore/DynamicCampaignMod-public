using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class WaypointTests
{
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static TaskForce AtSea(CampaignSim sim)
    {
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        return desron;
    }

    private static GeoPoint[] Waypoints(Mover mover) => mover.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToArray();

    // Dragging a placed waypoint plots the course again through it where it was dropped; the others stay.
    public static void DraggedWaypointReplotsTheCourse()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim);
        GeoPoint first = GeoPoint.Offset(OpenSea, 90, 60), second = GeoPoint.Offset(OpenSea, 45, 150);
        Assert.True(sim.Orders.SetCourse(desron, first, append: false) == null && sim.Orders.SetCourse(desron, second, append: true) == null, "(a course of two waypoints)");

        GeoPoint moved = GeoPoint.Offset(OpenSea, 0, 80);
        Assert.True(sim.Orders.MoveWaypoint(desron, 0, moved) == null, "moved");
        GeoPoint[] now = Waypoints(desron);
        Assert.True(now.Length == 2 && GeoPoint.DistanceNm(now[0], moved) < 1 && GeoPoint.DistanceNm(now[1], second) < 1,
                    $"through the moved one, then the second as before ({now.Length} waypoints)");
        Assert.True(GeoPoint.DistanceNm(desron.Route[0].Point, OpenSea) < GeoPoint.DistanceNm(OpenSea, moved) + 1, "from where the group is");
    }

    // Dropped on land far from water: refused, the course as it was.
    public static void WaypointDroppedOnLandIsRefused()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim);
        sim.Orders.SetCourse(desron, GeoPoint.Offset(OpenSea, 90, 60), append: false);
        var before = desron.Route.Select(p => p.Point).ToList();
        // Inner Mongolia: nowhere near the sea.
        string refused = sim.Orders.MoveWaypoint(desron, 0, new GeoPoint(43.0, 112.0));
        Assert.True(refused != null, "refused");
        Assert.True(desron.Route.Select(p => p.Point).SequenceEqual(before), "the course unchanged");
        Assert.True(sim.Orders.MoveWaypoint(desron, 3, OpenSea) != null, "no such waypoint");
    }

    // A course ending in a friendly port still ends there when an earlier waypoint moves; a refusal keeps it too.
    public static void PortOfCallIsKept()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim);
        GeoPoint maizuru = sim.State.Position(sim.State.Definition.bases.First(b => b.side == "blue" && b.kind == DynamicCampaignMod.Core.Data.BaseKind.NavalBase
                                                                                    && GeoPoint.DistanceNm(sim.State.Position(b), OpenSea) < 400));
        sim.Orders.SetCourse(desron, GeoPoint.Offset(OpenSea, 90, 60), append: false);
        sim.Orders.SetCourse(desron, maizuru, append: true);
        string port = desron.DestinationPortId;
        Assert.True(port != null, "(the course ends in port)");
        Assert.True(sim.Orders.MoveWaypoint(desron, 0, GeoPoint.Offset(OpenSea, 180, 50)) == null && desron.DestinationPortId == port, "moved: still bound for port");
        Assert.True(sim.Orders.MoveWaypoint(desron, 0, new GeoPoint(43.0, 112.0)) != null && desron.DestinationPortId == port, "refused: still bound for port");
    }

    // A waypoint already reached can't be moved (the drag found it gone); a later one still can.
    public static void ReachedWaypointIsRefused()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim);
        sim.Orders.SetCourse(desron, GeoPoint.Offset(OpenSea, 90, 60), append: false);
        sim.Orders.SetCourse(desron, GeoPoint.Offset(OpenSea, 45, 150), append: true);
        RoutePoint first = desron.Route.First(p => p.IsWaypoint), second = desron.Route.Last(p => p.IsWaypoint);
        desron.Route.RemoveRange(0, desron.Route.IndexOf(first) + 1);
        Assert.True(sim.Orders.MoveWaypoint(desron, first, OpenSea) != null, "reached: refused");
        Assert.True(sim.Orders.MoveWaypoint(desron, second, GeoPoint.Offset(OpenSea, 30, 140)) == null, "the next one moves");
    }

    // A flight returning to base whose field is dragged elsewhere takes the new course (the player takes over).
    public static void ReturningFlightTakesTheNewCourse()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight flight = sim.State.Flights.First(f => f.Name == "Eagle 1");
        flight.Position = GeoPoint.Offset(flight.Position, 0, 100);
        sim.Air.ReturnToBase(flight, "test");
        Assert.True(flight.Returning, "(returning)");
        Assert.True(sim.Orders.MoveWaypoint(flight, 0, GeoPoint.Offset(flight.Position, 90, 50)) == null && !flight.Returning, "on the player's course now");
    }

    // A flight's waypoint moves straight; dropped on a friendly field it lands there.
    public static void FlightWaypointsMoveToo()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight flight = sim.State.Flights.First(f => f.Name == "Eagle 1");
        GeoPoint kadena = sim.State.Position(sim.State.Definition.Base("kadena"));
        sim.Orders.SetCourse(flight, GeoPoint.Offset(kadena, 0, 150), append: false);
        GeoPoint naha = GeoPoint.Offset(kadena, 200, 10);
        Assert.True(sim.Orders.MoveWaypoint(flight, 0, GeoPoint.Offset(kadena, 30, 100)) == null, "moved");
        Assert.True(GeoPoint.DistanceNm(Waypoints(flight)[0], GeoPoint.Offset(kadena, 30, 100)) < 0.1, "straight there");
        Assert.True(sim.Orders.MoveWaypoint(flight, 0, naha) == null && GeoPoint.DistanceNm(Waypoints(flight)[0], kadena) < 0.1, "onto the field: it lands there");
    }
}
