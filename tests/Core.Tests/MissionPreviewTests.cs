using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F0, a more polished and user-friendly mission panel) The MISSION panel's preview (Sim/MissionPreview): where
// the mission goes by the nearest base, the way there at the unit's map speed, the time on station its fuel gives, and the enemy the side
// knows of in the box (its own contacts only: an enemy group there the side hasn't seen is not told).
internal static class MissionPreviewTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    public static void WhereIsToldByTheNearestBase()
    {
        var places = new List<(string, GeoPoint)> { ("Tsushima", new GeoPoint(34.4, 129.3)), ("Sasebo", new GeoPoint(33.16, 129.72)) };
        GeoPoint ne = GeoPoint.Offset(new GeoPoint(34.4, 129.3), 45, 40);
        Assert.True(MissionPreview.WhereText(ne, places) == "40 nm NE of Tsushima", MissionPreview.WhereText(ne, places));
        Assert.True(MissionPreview.WhereText(new GeoPoint(33.17, 129.72), places) == "at Sasebo", "within 5 nm: at it");
        string far = MissionPreview.WhereText(new GeoPoint(20, -170), places);
        Assert.True(far == "20.0°N 170.0°W", far);
        Assert.True(MissionPreview.CompassPoint(359) == "N" && MissionPreview.CompassPoint(200) == "S" && MissionPreview.CompassPoint(-90) == "W", "the compass points");
    }

    public static void TransitAndStationGoByTheMapSpeedAndTheFuel()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        desron.SpeedKnots = 20;
        GeoPoint to = GeoPoint.Offset(OpenSea, 90, 300);
        double knots = 20 * Movement.ShipMapFactor;
        Assert.True(Math.Abs(MissionPreview.TransitHours(sim.Catalog, desron, to).Value - 300 / knots) < 0.01, "300 nm at 20 kn on the map's factor");
        // Stopped: its own top speed (its slowest ship's).
        desron.SpeedKnots = 0;
        double top = Logistics.SpeedOf(desron, sim.Catalog) * Movement.ShipMapFactor;
        Assert.True(Math.Abs(MissionPreview.TransitHours(sim.Catalog, desron, to).Value - 300 / top) < 0.01, "stopped: at its top speed");

        desron.SpeedKnots = 20;
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 0.8;
        double endurance = desron.Ships.Select(s => sim.Catalog.Ship(s.UnitIni)).Where(s => !s.Nuclear && s.EnduranceNm > 0).Min(s => s.EnduranceNm);
        double expected = ((0.8 - AiTask.PortFuel) * endurance - 300) / knots;
        double? station = MissionPreview.StationHours(sim.Catalog, desron, 300);
        Assert.True(station != null && Math.Abs(station.Value - expected) < 0.01, $"down to the port level after the way there: {station} h, {expected} h wanted");
        foreach (Hull ship in desron.Ships)
            ship.Fuel = AiTask.PortFuel - 0.05;
        Assert.True(MissionPreview.StationHours(sim.Catalog, desron, 10) == 0, "below the port level: none");
    }

    public static void AFlightKeepsItsWayHomeAndReserve()
    {
        var spec = new AircraftSpec { LoiterKnots = 300, LoiterRangeFactor = 0.6 };
        var flight = new Flight { FuelNm = 1500, MaxFuelNm = 2000 };
        double reserve = AirOperations.ReserveNm(flight);
        double hours = MissionPreview.StationHours(spec, flight, 300, 400);
        Assert.True(Math.Abs(hours - (1500 - 300 - 400 - reserve) / spec.LoiterBurnNmPerHour) < 1e-9, $"{hours} h");
        Assert.True(MissionPreview.StationHours(spec, flight, 900, 900) == 0, "can't get there and back: none");
        Assert.True(Math.Abs(MissionPreview.FuelShare(flight) - 0.75) < 1e-9, "its fuel of its full tanks");
    }

    // The fog: the threats in the box are the side's contacts there, not the enemy's groups there.
    public static void ThreatsAreOnlyWhatTheSideKnows()
    {
        CampaignSim sim = TestWorld.NewSim();
        string blue = sim.State.PlayerSideId;
        SideIntel intel = sim.State.IntelOf(blue);
        intel.Contacts.Clear();
        List<GeoPoint> box = MissionPreview.BoxCorners(OpenSea, 40);
        Assert.True(MissionPreview.Inside(box, OpenSea) && MissionPreview.Inside(box, GeoPoint.Offset(OpenSea, 45, 30)) && !MissionPreview.Inside(box, GeoPoint.Offset(OpenSea, 0, 70)),
                    "the box: 80 nm across");
        // An enemy group in the box, unseen: none known.
        TaskForce enemy = sim.State.TaskForces.First(t => t.SideId != blue);
        enemy.Position = OpenSea;
        Assert.True(MissionPreview.ThreatsIn(intel, box).Count == 0 && MissionPreview.DescribeThreats(MissionPreview.ThreatsIn(intel, box)) == "none known", "unseen: not told");
        intel.Contacts[enemy.Id] = new Contact { MoverId = enemy.Id, Kind = ContactKind.Surface, Position = GeoPoint.Offset(OpenSea, 90, 10), LastSeen = sim.State.Now };
        intel.Contacts[9001] = new Contact { MoverId = 9001, Kind = ContactKind.Submarine, Position = GeoPoint.Offset(OpenSea, 180, 20), LastSeen = sim.State.Now };
        intel.Contacts[9002] = new Contact { MoverId = 9002, Kind = ContactKind.Air, Position = GeoPoint.Offset(OpenSea, 0, 200), LastSeen = sim.State.Now };
        List<Contact> threats = MissionPreview.ThreatsIn(intel, box);
        Assert.True(MissionPreview.DescribeThreats(threats) == "1 surface group, 1 submarine", MissionPreview.DescribeThreats(threats));
        // Where the side saw it, not where it is.
        enemy.Position = GeoPoint.Offset(OpenSea, 0, 500);
        Assert.True(MissionPreview.ThreatsIn(intel, box).Any(c => c.MoverId == enemy.Id), "as last seen");
        Assert.True(MissionPreview.ThreatsNear(intel, GeoPoint.Offset(OpenSea, 0, 200)).Single().MoverId == 9002, "near a target");
        // A hunt's reach: 120 nm round an 80 nm box's centre (Missions.ReachOf), so the air contact 200 nm off is out
        // of it, one 100 nm off in it.
        var hunt = new GroupMission { Kind = MissionKind.Hunt, Point = OpenSea, AreaNm = 40 };
        Assert.True(MissionPreview.ThreatsInReach(intel, hunt).All(c => c.MoverId != 9002), "200 nm off: out of reach");
        intel.Contacts[9002].Position = GeoPoint.Offset(OpenSea, 0, Missions.ReachOf(hunt) - 10);
        Assert.True(MissionPreview.ThreatsInReach(intel, hunt).Any(c => c.MoverId == 9002) && !MissionPreview.ThreatsIn(intel, box).Any(c => c.MoverId == 9002),
                    "within reach, outside the box");
    }

    public static void HoursAreRounded()
    {
        double[] cases = { 0.3, 0.99, 5.4, 23.6, 28, 48.2 };
        string[] wanted = { "20 min", "1 h", "5 h", "1 d", "1 d 4 h", "2 d" };
        Assert.True(cases.Select(MissionPreview.Hours).SequenceEqual(wanted), string.Join(" / ", cases.Select(MissionPreview.Hours)));
    }
}
