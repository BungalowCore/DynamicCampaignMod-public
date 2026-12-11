using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class FormationTests
{
    private static TaskForce TaskForce(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // Open sea all round, heading east for the waypoint.
    private static (CampaignSim Sim, TaskForce Group, Engagement Contact, Deployment Deployment) AtSea(string name, GeoPoint at, bool dispersed = false)
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce group = TaskForce(sim, name);
        sim.Orders.Sortie(group);
        group.Position = at;
        var contact = new Engagement { Id = 11, Point = GeoPoint.Offset(at, 90, 80), PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment { Dispersed = dispersed };
        deployment.TaskForces.Add(group);
        deployment.Placements[group.Id] = new Placement { Position = at, Waypoint = GeoPoint.Offset(at, 90, 30) };
        return (sim, group, contact, deployment);
    }

    // Without a formation of its own a task force forms the default screen: escorts evenly round the leader
    // at 2 nm, the first ahead; in the battle each starts on its station, turned to the leader's course.
    public static void EscortsStartOnTheirStations()
    {
        var (sim, desron, contact, deployment) = AtSea("DESRON 15", new GeoPoint(25, 135));
        Station ahead = Formations.StationOf(desron, 1), astern = Formations.StationOf(desron, 2);
        Assert.True(ahead.Ahead == 2 && ahead.Right == 0 && astern.Ahead == -2, $"default screen: ahead {ahead.Ahead}, astern {astern.Ahead}");

        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        BattleUnit leader = plan.Units.First(u => u.Hull == desron.Ships[0]), first = plan.Units.First(u => u.Hull == desron.Ships[1]);
        Assert.True(leader.Station == null && first.Station.HasValue && first.Station.Value.Ahead == 2, "escorts carry their station");
        Assert.InRange(GeoPoint.DistanceNm(leader.Position, first.Position), 1.95, 2.05, "2 nm from the leader");
        Assert.InRange(GeoPoint.BearingDeg(leader.Position, first.Position), 85, 95, "ahead on the easterly course");
    }

    // The player's stations are kept (at most 30 nm out), and used in the battle.
    public static void PlayerStationsAreKeptAndUsed()
    {
        var (sim, desron, contact, deployment) = AtSea("DESRON 15", new GeoPoint(25, 135));
        sim.Orders.SetStation(desron, desron.Ships[1], new Station { Right = 3, Ahead = 4 });
        sim.Orders.SetStation(desron, desron.Ships[2], new Station { Ahead = 100 });
        Assert.True(Formations.StationOf(desron, 2).Ahead == Formations.MaxNm, "a picket at most 30 nm out");
        sim.Orders.SetStation(desron, desron.Ships[0], new Station { Ahead = 5 });
        Assert.True(!desron.Stations.ContainsKey(desron.Ships[0].Id), "the leader has no station");

        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        BattleUnit leader = plan.Units.First(u => u.Hull == desron.Ships[0]), first = plan.Units.First(u => u.Hull == desron.Ships[1]);
        Assert.InRange(GeoPoint.DistanceNm(leader.Position, first.Position), 4.95, 5.05, "3 nm to starboard and 4 ahead: 5 nm");
        Assert.InRange(GeoPoint.BearingDeg(leader.Position, first.Position), 90 + 36, 90 + 38, "off the starboard bow of an easterly course");
    }

    // A new leader: the others stay where they were in the formation, counted from it.
    public static void NewLeaderKeepsTheFormation()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = TaskForce(sim, "DESRON 15");
        Hull oldLeader = desron.Ships[0], picket = desron.Ships[1], tail = desron.Ships[2];
        sim.Orders.SetStation(desron, picket, new Station { Ahead = 6 });
        sim.Orders.SetLeader(desron, picket);
        Assert.True(desron.Ships[0] == picket, "the picket leads");
        Assert.True(Formations.StationOf(desron, desron.Ships.IndexOf(oldLeader)).Ahead == -6, "the old leader 6 nm astern of it");
        Assert.True(Formations.StationOf(desron, desron.Ships.IndexOf(tail)).Ahead == -8, "the tail 8 nm astern (it was 2 astern of the old leader)");
    }

    // Dispersed, each ship starts where the player put it inside the area; outside it, round the leader.
    public static void DispersedShipsStartWherePlaced()
    {
        var (sim, desron, contact, deployment) = AtSea("DESRON 15", new GeoPoint(25, 135), dispersed: true);
        GeoPoint inside = GeoPoint.Offset(desron.Position, 180, 10), outside = GeoPoint.Offset(desron.Position, 0, 60);
        deployment.ShipPlacements[desron.Ships[1].Id] = inside;
        deployment.ShipPlacements[desron.Ships[2].Id] = outside;
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        BattleUnit second = plan.Units.First(u => u.Hull == desron.Ships[1]), third = plan.Units.First(u => u.Hull == desron.Ships[2]);
        Assert.True(GeoPoint.DistanceNm(second.Position, inside) < 0.01, "placed inside: starts there");
        Assert.True(GeoPoint.DistanceNm(third.Position, desron.Position) <= Battles.DeployZoneNm(desron) + 0.01, "placed outside: kept in the zone");
        Assert.True(second.Station == null && second.Waypoint.HasValue, "dispersed ships head for the waypoint themselves");
    }

    // The whole formation stays inside its zone: dragged to the zone's edge on its picket's side, the leader
    // is held back so that the picket is still inside; in the battle every ship starts on its station.
    public static void FormationStaysInsideItsZone()
    {
        var (sim, desron, contact, deployment) = AtSea("DESRON 15", new GeoPoint(25, 135));
        sim.Orders.SetStation(desron, desron.Ships[1], new Station { Ahead = 8 });
        double zone = Battles.DeployZoneNm(desron);
        GeoPoint waypoint = GeoPoint.Offset(desron.Position, 90, 60), edge = GeoPoint.Offset(desron.Position, 90, zone);
        GeoPoint leader = sim.Battles.PlaceFormation(desron, edge, desron.Position, waypoint);
        Assert.InRange(GeoPoint.DistanceNm(desron.Position, leader), zone - 9, zone - 7.9, "the leader held 8 nm inside the edge");
        GeoPoint picket = Formations.Place(leader, Battles.Course(leader, waypoint), Formations.StationOf(desron, 1));
        Assert.InRange(GeoPoint.DistanceNm(desron.Position, picket), zone - 1, zone + 0.01, "its picket at the edge");

        deployment.Placements[desron.Id] = new Placement { Position = edge, Waypoint = waypoint };
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        var ships = plan.Units.Where(u => u.TaskForce == desron).ToList();
        Assert.True(ships.All(u => GeoPoint.DistanceNm(desron.Position, u.Position) <= zone + 0.01), "every ship inside the zone");
        Assert.True(ships.All(u => !u.OffStation), "every ship on its station");
    }

    // A formation wider than its zone: the leader stays where placed; escorts whose station is outside the
    // zone start inside it, as near to their station as they can, and take it once the battle starts.
    public static void WideFormationStartsEscortsInsideTheZone()
    {
        var (sim, desron, contact, deployment) = AtSea("DESRON 15", new GeoPoint(25, 135));
        sim.Orders.SetStation(desron, desron.Ships[1], new Station { Ahead = 30 });
        sim.Orders.SetStation(desron, desron.Ships[2], new Station { Ahead = -30 });
        double zone = Battles.DeployZoneNm(desron);
        Assert.True(zone < 30, "(the formation is wider than the zone)");
        GeoPoint waypoint = GeoPoint.Offset(desron.Position, 90, 30);
        Assert.True(GeoPoint.DistanceNm(sim.Battles.PlaceFormation(desron, desron.Position, desron.Position, waypoint), desron.Position) < 0.01,
            "the leader stays where placed");

        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        var ships = plan.Units.Where(u => u.TaskForce == desron).ToList();
        Assert.True(ships.All(u => GeoPoint.DistanceNm(desron.Position, u.Position) <= zone + 0.01), "every ship inside the zone");
        Assert.True(!ships[0].OffStation && ships[1].OffStation && ships[2].OffStation, "the pickets start off their stations");
        Assert.InRange(GeoPoint.BearingDeg(ships[0].Position, ships[1].Position), 85, 95, "the forward picket ahead of the leader");
        Assert.InRange(GeoPoint.DistanceNm(ships[0].Position, ships[1].Position), zone - 0.5, zone + 0.01, "at the zone's edge");
        Assert.True(ships[1].Station.HasValue && ships[1].Station.Value.Ahead == 30, "with its station, to take in the battle");
    }

    // Near the coast no escort starts on land: a picket whose station is on the island starts at sea, and a
    // formation dragged there is held off the coast with every ship on its station.
    public static void EscortsNeverStartOnLand()
    {
        var okinawa = new GeoPoint(26.45, 127.85);
        GeoPoint at = GeoPoint.Offset(okinawa, 270, 16);
        var (sim, desron, _, _) = AtSea("DESRON 15", at);
        Assert.True(TestWorld.Nav.IsNavigable(at) && !TestWorld.Nav.IsNavigable(okinawa), "(at sea west of Okinawa)");
        sim.Orders.SetStation(desron, desron.Ships[1], new Station { Ahead = 16 });
        GeoPoint waypoint = GeoPoint.Offset(at, 90, 40);

        var starts = sim.Battles.FormationStarts(desron, at, 90);
        Assert.True(!starts[1].OnStation && TestWorld.Nav.IsNavigable(starts[1].Position), "the picket starts at sea, off its station");
        Assert.InRange(GeoPoint.BearingDeg(at, starts[1].Position), 80, 100, "towards its station");

        GeoPoint leader = sim.Battles.PlaceFormation(desron, at, at, waypoint);
        var held = sim.Battles.FormationStarts(desron, leader, Battles.Course(leader, waypoint));
        Assert.True(held.All(s => s.OnStation && TestWorld.Nav.IsNavigable(s.Position)), "held off the coast, every ship at sea on its station");
        Assert.True(held.All(s => GeoPoint.DistanceNm(desron.Position, s.Position) <= Battles.DeployZoneNm(desron) + 0.01), "inside the zone");
    }

    // Dispersed ships spread round a leader at its zone's edge stay inside the zone, clear of each other.
    public static void DispersedShipsSpreadInsideTheZone()
    {
        var (sim, desron, _, _) = AtSea("DESRON 15", new GeoPoint(25, 135), dispersed: true);
        double zone = Battles.DeployZoneNm(desron);
        GeoPoint edge = GeoPoint.Offset(desron.Position, 0, zone - 0.5);
        var starts = sim.Battles.DispersedStarts(desron, edge, 0);
        Assert.True(starts.All(p => GeoPoint.DistanceNm(desron.Position, p) <= zone + 0.01), "all inside the zone");
        for (int i = 0; i < starts.Count; i++)
            for (int j = i + 1; j < starts.Count; j++)
                Assert.True(GeoPoint.DistanceNm(starts[i], starts[j]) >= Battles.ShipSeparationNm - 0.01, $"ships {i} and {j} apart");
    }

    // Task forces whose zones overlap don't share them: a group dragged into the other's zone is held at
    // the edge of its own, in formation and dispersed alike, and so is it in the battle the plan writes.
    public static void OverlappingTaskForcesKeepToTheirOwnZones()
    {
        var (sim, desron, contact, deployment) = AtSea("DESRON 15", new GeoPoint(25, 135));
        TaskForce kittyHawk = TaskForce(sim, "CVBG Kitty Hawk");
        sim.Orders.Sortie(kittyHawk);
        kittyHawk.Position = GeoPoint.Offset(desron.Position, 90, 30);
        double zone = Battles.DeployZoneNm(desron);
        Assert.True(30 < zone + Battles.DeployZoneNm(kittyHawk), "the two zones overlap");

        GeoPoint nearKittyHawk = GeoPoint.Offset(kittyHawk.Position, 90, 12);
        Assert.True(GeoPoint.DistanceNm(desron.Position, nearKittyHawk) > zone, "the point is outside DESRON 15's zone");
        GeoPoint placed = sim.Battles.PlaceInZone(desron, nearKittyHawk, desron.Position);
        Assert.True(GeoPoint.DistanceNm(desron.Position, placed) <= zone + 0.01, "a ship dragged there stays in DESRON 15's zone");
        GeoPoint waypoint = GeoPoint.Offset(nearKittyHawk, 90, 20);
        GeoPoint leader = sim.Battles.PlaceFormation(desron, nearKittyHawk, desron.Position, waypoint);
        Assert.True(sim.Battles.FormationStarts(desron, leader, Battles.Course(leader, waypoint)).All(s => GeoPoint.DistanceNm(desron.Position, s.Position) <= zone + 0.01),
            "the whole formation stays in DESRON 15's zone");

        // The battle too, with Kitty Hawk deployed beside it and DESRON 15 placed in her zone.
        deployment.TaskForces.Add(kittyHawk);
        deployment.Placements[kittyHawk.Id] = new Placement { Position = kittyHawk.Position, Waypoint = GeoPoint.Offset(kittyHawk.Position, 90, 30) };
        deployment.Placements[desron.Id] = new Placement { Position = nearKittyHawk, Waypoint = waypoint };
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        Assert.True(plan.Units.Where(u => desron.Ships.Contains(u.Hull)).All(u => GeoPoint.DistanceNm(desron.Position, u.Position) <= zone + 0.01),
            "DESRON 15's ships start the battle in its own zone");

        // Dispersed, a ship placed in Kitty Hawk's zone starts in DESRON 15's.
        deployment.DispersedIds.Add(desron.Id);
        deployment.Placements[desron.Id] = new Placement { Position = desron.Position, Waypoint = waypoint };
        deployment.ShipPlacements[desron.Ships[1].Id] = nearKittyHawk;
        BattleUnit escort = sim.Battles.Plan(contact, deployment).Units.First(u => u.Hull == desron.Ships[1]);
        Assert.True(GeoPoint.DistanceNm(desron.Position, escort.Position) <= zone + 0.01, "a dispersed ship placed there starts in DESRON 15's zone");
    }
}
