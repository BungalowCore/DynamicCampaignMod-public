using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24, custom patrol routes) Patrol, Hunt, Cap and Search over an area the player drew: the round goes corner to corner
// in order, from the nearest corner, again and again; a hunt reaches inside the area and a margin beyond its edge; the area is saved
// (an older save has none: the square); a relieved patrol's relief flies the same area (ReliefTests).
internal static class DrawnAreaTests
{
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static (CampaignSim Sim, TaskForce Desron) World(GeoPoint at)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = at;
        desron.Route.Clear();
        return (sim, desron);
    }

    // `corners` corners round `centre`, `radiusNm` out, the first to the north, in order clockwise.
    public static List<GeoPoint> Ring(GeoPoint centre, double radiusNm, int corners = 5) =>
        Enumerable.Range(0, corners).Select(i => GeoPoint.Offset(centre, 360.0 * i / corners, radiusNm)).ToList();

    // An 80 by 80 nm box round `centre`: the usual square, drawn.
    private static List<GeoPoint> Box(GeoPoint centre)
    {
        GeoPoint north = GeoPoint.Offset(centre, 0, 40), south = GeoPoint.Offset(centre, 180, 40);
        return new List<GeoPoint> { GeoPoint.Offset(north, 270, 40), GeoPoint.Offset(north, 90, 40), GeoPoint.Offset(south, 90, 40), GeoPoint.Offset(south, 270, 40) };
    }

    private static GeoPoint[] Waypoints(Mover mover) => mover.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToArray();

    // A patrol sails the corners in the order drawn, from the nearest, and round again once done.
    public static void ARoundFollowsTheCornersAndLoops()
    {
        List<GeoPoint> area = Ring(OpenSea, 60);
        var (sim, desron) = World(GeoPoint.Offset(area[3], 180, 20));
        Assert.True(sim.Missions.Patrol(desron, OpenSea, area: area) == null, "patrol ordered");
        Assert.True(sim.Missions.Describe(desron) == "patrolling a drawn area (5 corners)", sim.Missions.Describe(desron));
        Assert.True(desron.Mission.Area.Count == 5 && GeoPoint.DistanceNm(desron.Mission.Point, OpenSea) < 5, "the area and its centre");

        // The nearest corner first (the fourth), then the rest in order, round to the third.
        GeoPoint[] legs = Waypoints(desron);
        int[] order = { 3, 4, 0, 1, 2 };
        Assert.True(legs.Length == 5, $"five corners ({legs.Length})");
        for (int i = 0; i < order.Length; i++)
            Assert.True(GeoPoint.DistanceNm(legs[i], area[order[i]]) < 3, $"leg {i} is corner {order[i]}");

        // Done: round again, from the nearest corner (where it is: the third), the same order on.
        desron.Position = area[2];
        desron.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(10));
        legs = Waypoints(desron);
        // (Plotted from the corner it is at: that leg has no length, so four or five waypoints.)
        Assert.True(desron.Mission?.Kind == MissionKind.Patrol && legs.Length >= 4, $"round again ({legs.Length})");
        Assert.True(GeoPoint.DistanceNm(legs[legs.Length - 1], area[1]) < 3 && GeoPoint.DistanceNm(legs[legs.Length - 2], area[0]) < 3 && GeoPoint.DistanceNm(legs[legs.Length - 4], area[3]) < 3, "from the corner it is at, in order");
    }

    // A flight's search and combat air patrol fly the same corners straight.
    public static void FlightsFlyTheEdge()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        for (int step = 0; step < 12 && !sim.State.Flights.Any(f => f.Name == "Eagle 1"); step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Flight flight = sim.State.Flights.Single(f => f.Name == "Eagle 1");
        GeoPoint over = GeoPoint.Offset(sim.State.Position(sim.State.Base("kadena")), 90, 250);
        List<GeoPoint> area = Ring(over, 40, 4);
        Assert.True(sim.Missions.Cap(flight, over, area: area) == null, "combat air patrol over the area");
        GeoPoint[] legs = Waypoints(flight);
        Assert.True(legs.Length == 4 && legs.Zip(DrawnAreas.Round(area, flight.Position), (a, b) => GeoPoint.DistanceNm(a, b) < 0.1).All(x => x), "its four corners, from the nearest");
        Assert.True(sim.Missions.Describe(flight) == "on combat air patrol over a drawn area (4 corners)", sim.Missions.Describe(flight));
        Assert.True(sim.Missions.Search(flight, over, area: area) == null && sim.Missions.Describe(flight) == "searching a drawn area (4 corners)", "a search too");
    }

    // A corner on land is allowed: the ship goes to the nearest water for it.
    public static void ACornerOnLandIsAllowed()
    {
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 100));
        // The Noto peninsula (Honshu), on the Sea of Japan coast.
        var area = new List<GeoPoint> { GeoPoint.Offset(OpenSea, 0, 40), GeoPoint.Offset(OpenSea, 120, 40), new GeoPoint(37.1, 136.8), GeoPoint.Offset(OpenSea, 240, 40) };
        Assert.True(!sim.Nav.IsWater(area[2]), "(a corner on land)");
        string refused = sim.Missions.Patrol(desron, OpenSea, area: area);
        Assert.True(refused == null, $"ordered anyway ({refused})");
        GeoPoint[] legs = Waypoints(desron);
        Assert.True(legs.Length == 4 && legs.All(p => sim.Nav.IsWater(p)), "every leg ends in water");
    }

    // A hunt closes with enemies inside the area and within 2 x (the square root of its area / 2) beyond its edge, not beyond that.
    public static void HuntReachesTheMargin()
    {
        List<GeoPoint> area = Box(OpenSea);
        Assert.True(Math.Abs(DrawnAreas.SizeNm2(area) - 6400) < 100 && Math.Abs(DrawnAreas.MarginNm(area) - 80) < 1, $"an 80 nm box: margin {DrawnAreas.MarginNm(area):0}");
        Assert.True(DrawnAreas.OutsideNm(area, OpenSea) == 0 && Math.Abs(DrawnAreas.OutsideNm(area, GeoPoint.Offset(OpenSea, 90, 60)) - 20) < 1, "inside is 0, the rest the distance to the edge");

        foreach (var (east, chased, what) in new[] { (0.0, true, "inside"), (110.0, true, "in the margin (70 nm beyond the edge)"), (135.0, false, "beyond the margin (95 nm beyond the edge)") })
        {
            var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 60));
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            sim.Orders.Sortie(frunze);
            frunze.Position = GeoPoint.Offset(OpenSea, 90, east);
            frunze.Route.Clear();
            Assert.True(sim.Missions.Hunt(desron, OpenSea, area: area) == null, "hunt ordered");
            Assert.True((desron.Mission.TargetId == frunze.Id) == chased, $"an enemy {what}: {(chased ? "closed with" : "left alone")}");
        }
    }

    // Too few corners, too many, or no area at all is refused, and nothing changes.
    public static void AnAreaNeedsThreeToTwelveCorners()
    {
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 100));
        Assert.True(sim.Missions.Patrol(desron, OpenSea, area: Ring(OpenSea, 50, 2)) != null && desron.Mission == null, "two corners");
        Assert.True(sim.Missions.Patrol(desron, OpenSea, area: Ring(OpenSea, 50, 13)) != null && desron.Mission == null, "thirteen corners");
        Assert.True(sim.Missions.Patrol(desron, OpenSea, area: Ring(OpenSea, 0.5, 4)) != null && desron.Mission == null, "no size to it");
        Assert.True(sim.Missions.Patrol(desron, OpenSea, area: Ring(OpenSea, 50, 12)) == null && desron.Mission.Area.Count == 12, "twelve is the most");
    }

    // The corners dragged on the map: the round is plotted again at once, a hunt with it.
    public static void DraggingCornersReplotsTheRound()
    {
        List<GeoPoint> area = Ring(OpenSea, 60);
        var (sim, desron) = World(GeoPoint.Offset(area[0], 180, 10));
        Assert.True(sim.Missions.Hunt(desron, OpenSea, area: area) == null, "hunt ordered");
        List<GeoPoint> moved = area.ToList();
        moved[1] = GeoPoint.Offset(area[1], 90, 30);
        Assert.True(sim.Missions.Redraw(desron, moved) == null, "area changed");
        Assert.True(desron.Mission.Kind == MissionKind.Hunt && desron.Mission.Area[1].Lon == moved[1].Lon, "the new corner");
        GeoPoint[] legs = Waypoints(desron);
        Assert.True(legs.Length == 5 && legs.Any(p => GeoPoint.DistanceNm(p, moved[1]) < 3) && !legs.Any(p => GeoPoint.DistanceNm(p, area[1]) < 3), "the round goes through it");
        Assert.True(sim.Missions.Redraw(desron, area.Take(2).ToList()) != null && desron.Mission.Area.Count == 5, "two corners refused, nothing changed");
        sim.Missions.Cancel(desron);
        Assert.True(sim.Missions.Redraw(desron, moved) != null, "no mission, nothing to change");
    }

    // The area is saved with the mission; an older save has none and keeps the square.
    public static void TheAreaIsSaved()
    {
        List<GeoPoint> area = Ring(OpenSea, 60);
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 100));
        Assert.True(sim.Missions.Patrol(desron, OpenSea, area: area) == null, "patrol ordered");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 9), CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        GroupMission mission = loaded.TaskForces.First(t => t.Name == "DESRON 15").Mission;
        Assert.True(mission.Kind == MissionKind.Patrol && mission.Area != null && mission.Area.Count == 5
                    && mission.Area.Zip(area, (a, b) => GeoPoint.DistanceNm(a, b) < 0.01).All(x => x), "the corners");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        new CampaignSim(loaded, sim.Nav, sim.Catalog).Advance(loaded.Now.AddMinutes(5));

        // An older save: no area, the square.
        Newtonsoft.Json.Linq.JObject root = Newtonsoft.Json.Linq.JObject.Parse(saved);
        foreach (Newtonsoft.Json.Linq.JObject m in root.SelectTokens("..Mission").OfType<Newtonsoft.Json.Linq.JObject>())
            m.Remove("Area");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null, $"an older save loads ({refused})");
        TaskForce oldDesron = old.TaskForces.First(t => t.Name == "DESRON 15");
        Assert.True(oldDesron.Mission.Area == null && !DrawnAreas.Is(oldDesron.Mission), "no area: the square");
        var oldSim = new CampaignSim(old, sim.Nav, sim.Catalog);
        oldDesron.Route.Clear();
        oldSim.Advance(old.Now.AddMinutes(10));
        Assert.True(oldDesron.Mission?.Kind == MissionKind.Patrol && oldDesron.Route.Count(p => p.IsWaypoint) == 4, "it patrols the square round its point");
    }

    // (0.24.1, B5) An area across the date line is the same area as anywhere else: its corners run on past 180°, and its size,
    // its inside and outside, its round and the edge of a hunt's reach all work on the campaign's longitudes.
    public static void AnAreaAcrossTheDateLineIsTheSameAreaAsAnywhere()
    {
        List<GeoPoint> there = Ring(new GeoPoint(30, 180.5), 60), here = Ring(new GeoPoint(30, 140.5), 60);
        Assert.True(there.Any(p => p.Lon < 180) && there.Any(p => p.Lon > 180), "corners on both sides of 180°");
        Assert.True(DrawnAreas.Refused(there) == null, "an area");
        Assert.True(Math.Abs(DrawnAreas.SizeNm2(there) - DrawnAreas.SizeNm2(here)) < 1, $"the same size ({DrawnAreas.SizeNm2(there):0} against {DrawnAreas.SizeNm2(here):0} nm2)");
        Assert.True(Math.Abs(DrawnAreas.MarginNm(there) - DrawnAreas.MarginNm(here)) < 0.1, "the same margin");

        GeoPoint middle = DrawnAreas.Centre(there);
        Assert.True(Math.Abs(middle.Lon - 180.5) < 0.2 && GeoPoint.DistanceNm(middle, new GeoPoint(30, 180.5)) < 10, $"its centre is in the middle ({middle})");
        Assert.True(DrawnAreas.OutsideNm(there, middle) == 0, "the middle is inside");
        foreach (double bearing in new[] { 0.0, 90, 180, 270 })
        {
            GeoPoint far = GeoPoint.Offset(middle, bearing, 150), near = GeoPoint.Offset(middle, bearing, 20);
            Assert.True(DrawnAreas.OutsideNm(there, near) == 0, $"{bearing}: 20 nm out is still inside");
            Assert.True(Math.Abs(DrawnAreas.OutsideNm(there, far) - DrawnAreas.OutsideNm(here, GeoPoint.Offset(DrawnAreas.Centre(here), bearing, 150))) < 1,
                $"{bearing}: 150 nm out is as far from the edge as in another sea ({DrawnAreas.OutsideNm(there, far):0.0} nm)");
        }

        // The round: all the corners in order from the nearest, on either side of the line.
        List<GeoPoint> round = DrawnAreas.Round(there, GeoPoint.Offset(there[3], 180, 20));
        Assert.True(round.Count == 5 && GeoPoint.DistanceNm(round[0], there[3]) < 0.01 && GeoPoint.DistanceNm(round[1], there[4]) < 0.01 && GeoPoint.DistanceNm(round[4], there[2]) < 0.01, "the round goes corner to corner across the line");
        for (int i = 0; i < round.Count; i++)
            Assert.True(GeoPoint.DistanceNm(round[i], round[(i + 1) % round.Count]) < 100, $"leg {i} is a short one, not the way round the world");

        // The edge of a hunt's reach is drawn round it on the same longitudes.
        List<GeoPoint> reach = DrawnAreas.ReachOutline(there);
        Assert.True(reach.Count == 48 && reach.All(p => Math.Abs(p.Lon - 180.5) < 4), "the reach outline stays beside the area");
        Assert.True(reach.All(p => DrawnAreas.OutsideNm(there, p) < DrawnAreas.MarginNm(there) + 2), "and lies within the margin of its edge");
    }

    // Corners handed over folded into -180..180 (the game's longitudes) are counted on, each from the one before, so they are the
    // same area: the same size, the same centre.
    public static void CornersGivenFoldedAreCountedOn()
    {
        List<GeoPoint> there = Ring(new GeoPoint(30, 180.5), 60);
        List<GeoPoint> folded = there.Select(p => new GeoPoint(p.Lat, GeoPoint.Lon180(p.Lon))).ToList();
        Assert.True(folded.Any(p => p.Lon > 100) && folded.Any(p => p.Lon < -100), "the folded corners are 358° apart");
        Assert.True(DrawnAreas.Refused(folded) == null, "an area still");
        List<GeoPoint> counted = DrawnAreas.Continuous(folded);
        double turn = counted[0].Lon - there[0].Lon;
        Assert.True(Math.Abs(turn) % 360 < 1e-6, "the first corner keeps its longitude (the area is in one turn)");
        Assert.True(counted.Select((p, i) => Math.Abs(p.Lon - turn - there[i].Lon) < 1e-6 && p.Lat == there[i].Lat).All(x => x), "every corner is where it was, in the first one's turn");
        Assert.True(Math.Abs(DrawnAreas.SizeNm2(counted) - DrawnAreas.SizeNm2(there)) < 1, "the same size");
        Assert.True(DrawnAreas.Continuous(there).Zip(there, (a, b) => a.Lon == b.Lon).All(x => x), "corners already running on are unchanged");
    }
}
