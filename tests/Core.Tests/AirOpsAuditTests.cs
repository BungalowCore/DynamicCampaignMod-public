using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25, the audit, batch 4: air ops, carriers and courses) A bingo flight's tanker keeps its fuel for it and a stranded
// one finds another tanker or the nearest field it reaches (F06); a relieved patrol beyond a relief's reach is refused, or ends (F18);
// a carrier ordered into port ends her relieved patrol (F19); an alert line meets a raid on the port beside its field (F20); a merge
// keeps the missions aimed at the group merged away (F21); patrol corners, hunt aims, waypoints on the way and withdrawals near a port
// of ours stay at sea (F22, F47, F28); a carrier flight with no orders holds off her and follows her (F48); a Kiev flies her Yak-38s
// on the map (F68).
internal static class AirOpsAuditTests
{
    private const string Kc10 = "usaf_kc-10", Eagle = "usaf_f-15c", Tomcat = "usn_f-14a";

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Base(baseId));

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    // --- F06: tankers at bingo ------------------------------------------------------------------------------------------------

    private static CampaignSim TankerSim()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.tankers[Kc10] = new TankerDefinition { fuelT = 90 });
        sim.State.AiSides.Clear();
        return sim;
    }

    // A KC-10 of ours in the air at `at` with `load` to give (a squadron of its own at NAF Atsugi).
    private static Flight Tanker(CampaignSim sim, GeoPoint at, double load, string name)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = name + " Detachment", SideId = "blue", BaseId = "atsugi" };
        var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = Kc10, Status = AirframeStatus.Airborne };
        squadron.Airframes.Add(airframe);
        sim.State.Squadrons.Add(squadron);
        AircraftSpec spec = sim.Catalog.Aircraft(Kc10);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = name, SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = Kc10, LoadoutName = "Default",
            Position = at, SpeedKnots = spec.CruiseKnots, FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm, TankerFuelT = load,
        };
        flight.Airframes.Add(airframe);
        sim.State.Flights.Add(flight);
        return flight;
    }

    // Two F/A-18s of Atsugi's in the air at `at` with `fuelShare` of their 1,500 nm (6 t each: 0.008 t a mile for the pair).
    private static Flight Hornets(CampaignSim sim, GeoPoint at, double fuelShare, string name)
    {
        Squadron home = sim.State.Squadrons.First(s => s.BaseId == "atsugi" && !Tankers.IsTanker(sim.State.Definition, s.Airframes.FirstOrDefault()?.UnitIni));
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = name, SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at, SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = 1500 * fuelShare,
        };
        for (int i = 0; i < 2; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            home.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        return flight;
    }

    // (F/A-18s sent home at bingo must reach a field.) A pair on patrol 350 nm east of Atsugi at bingo flies to a KC-10 on station
    // 60 nm nearer home with 14 t. Two pairs low on fuel come by the station before it gets there: they are topped up only with what the
    // tanker hasn't promised the pair at bingo (before 0.25 they took all 14 t, the tanker went home, and the pair was told "Shell 1 can't
    // help any more"); the tanker stays on station and the pair tanks full and goes back to its patrol.
    public static void ATankerKeepsWhatItPromisedAFlightAtBingo()
    {
        CampaignSim sim = TankerSim();
        GeoPoint point = GeoPoint.Offset(At(sim, "atsugi"), 90, 350), station = GeoPoint.Offset(point, 270, 60);
        Flight ripper = Hornets(sim, point, 0.5, "Ripper 1");
        Assert.True(sim.Missions.Cap(ripper, point) == null, "on patrol");
        ripper.FuelNm = 470;
        Flight tanker = Tanker(sim, station, 14, "Shell 1");
        Assert.True(sim.Missions.TankerStation(tanker, station) == null, "on station");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ripper.BingoTankerId == tanker.Id && !ripper.Returning, "at bingo: to the tanker");
        Flight hornet = Hornets(sim, station, 0.4, "Hornet 1"), other = Hornets(sim, GeoPoint.Offset(station, 0, 5), 0.4, "Hornet 2");
        double before = hornet.FuelNm + other.FuelNm;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(hornet.FuelNm + other.FuelNm > before, "the pairs passing by are topped up");
        Assert.True(tanker.Mission?.Kind == MissionKind.TankerStation && !tanker.Returning && tanker.TankerFuelT > 8.5,
            $"but the tanker keeps the pair at bingo's fill and stays on station ({tanker.TankerFuelT:0.0} t left)");
        for (int i = 0; i < 40 && ripper.BingoTankerId != 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ripper.BingoTankerId == 0 && !ripper.Returning && ripper.Mission?.Kind == MissionKind.Cap && ripper.FuelNm >= 0.9 * ripper.MaxFuelNm,
            $"tanked and back on its patrol ({100 * ripper.FuelNm / ripper.MaxFuelNm:0} %)");
        Assert.True(!sim.State.Feed.Any(m => m.Text.Contains("can't help any more")), "never told the tanker can't help");
    }

    // The tanker it flies to leaves (sent home): another tanker that can help is taken instead, told; with none, it goes home, or to the
    // nearest field of ours it can reach when its own is beyond its fuel.
    public static void AStrandedFlightTriesAnotherTankerThenTheNearestFieldItReaches()
    {
        CampaignSim sim = TankerSim();
        GeoPoint point = GeoPoint.Offset(At(sim, "atsugi"), 90, 350);
        Flight ripper = Hornets(sim, point, 0.5, "Ripper 1");
        Assert.True(sim.Missions.Cap(ripper, point) == null, "on patrol");
        ripper.FuelNm = 470;
        Flight near = Tanker(sim, GeoPoint.Offset(point, 270, 40), 90, "Shell 1"), far = Tanker(sim, GeoPoint.Offset(point, 270, 100), 90, "Shell 2");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ripper.BingoTankerId == near.Id, "to the nearer tanker");
        sim.Orders.ReturnToBase(near);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ripper.BingoTankerId == far.Id && !ripper.Returning && ripper.Mission?.Kind == MissionKind.Cap
                    && sim.State.Feed.Any(m => m.Text.Contains("Ripper 1: Shell 1 can't help any more; at bingo fuel, it flies to Shell 2 to tank instead")),
            "Shell 1 gone: to Shell 2 instead, told");

        // Far from home (Atsugi beyond its fuel) with no other tanker: the nearest field of ours it reaches.
        CampaignSim lone = TankerSim();
        GeoPoint off = GeoPoint.Offset(At(lone, "kadena"), 90, 120);
        Flight eagle = Hornets(lone, off, 0.2, "Ripper 1");
        Flight only = Tanker(lone, GeoPoint.Offset(off, 270, 30), 90, "Shell 1");
        lone.Advance(lone.State.Now.AddMinutes(1));
        Assert.True(eagle.BingoTankerId == only.Id, "at bingo: to the tanker");
        lone.Orders.ReturnToBase(only);
        lone.Advance(lone.State.Now.AddMinutes(1));
        BaseDefinition field = lone.State.Base(eagle.LandingBaseId);
        Assert.True(eagle.Returning && field != null && field.id != "atsugi" && GeoPoint.DistanceNm(eagle.Position, lone.State.Position(field)) <= eagle.FuelNm
                    && eagle.ReturnReason.Contains("can't help any more") && eagle.ReturnReason.Contains("diverted"),
            $"diverted to a field it reaches: {field?.name} ({eagle.ReturnReason})");
    }

    // --- F18, F19: relieved patrols ---------------------------------------------------------------------------------------------

    private static CampaignSim QuietSim()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    // Two F-15Cs from Kadena, up.
    private static Flight Eagles(CampaignSim sim)
    {
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, Eagle, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        for (int step = 0; step < 12 && !sim.State.Flights.Any(f => f.Name == "Eagle 1"); step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        return sim.State.Flights.Single(f => f.Name == "Eagle 1");
    }

    // A combat air patrol 900 nm out, kept relieved, is refused: no F-15C (1,500 nm) gets there and back; nothing changes. Flown once
    // (unticked), it is taken.
    public static void AKeptRelievedPatrolBeyondReachIsRefused()
    {
        CampaignSim sim = QuietSim();
        Flight flight = Eagles(sim);
        GeoPoint far = GeoPoint.Offset(At(sim, "kadena"), 90, 900);
        string refused = sim.Missions.Cap(flight, far, relieved: true);
        Assert.True(refused != null && refused.Contains("can't be kept relieved") && refused.Contains("beyond a relief's reach") && refused.Contains("Kadena AB"), refused ?? "taken");
        Assert.True(flight.Mission == null && sim.State.ReliefStations.Count == 0, "nothing changed");
        Assert.True(sim.Missions.Search(flight, far, relieved: true) != null && sim.Missions.Cover(flight, null, relieved: true) != null, "nor a search kept relieved");
        Assert.True(sim.Missions.Cap(flight, far) == null && flight.Mission?.Kind == MissionKind.Cap && sim.State.ReliefStations.Count == 0, "flown once, it is taken");
        Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(At(sim, "kadena"), 90, 250), relieved: true) == null && sim.State.ReliefStations.Count == 1, "250 nm out, kept relieved");
    }

    // A relieved cover whose group sails beyond a relief's reach: the station ends before another relief is armed, told (before 0.25 every
    // relief turned home at bingo short of it and the next was armed at once).
    public static void ACoveredGroupSailingOutOfReachEndsTheStation()
    {
        CampaignSim sim = QuietSim();
        Flight flight = Eagles(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(At(sim, "kadena"), 0, 60);
        group.Route.Clear();
        Assert.True(sim.Missions.Cover(flight, group, relieved: true) == null && sim.State.ReliefStations.Count == 1, "covering it, relieved");
        int told = sim.State.Feed.Count;
        group.Position = GeoPoint.Offset(At(sim, "kadena"), 90, 900);
        Minutes(sim, 2);
        Assert.True(sim.State.ReliefStations.Count == 0 && !sim.State.PendingFlights.Any(), "the station ended, no relief armed");
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text.Contains("relief ended") && m.Text.Contains("beyond a relief's reach")), "told");
    }

    // The carrier world of CarrierAirTests: CVBG Kitty Hawk at sea (24 F-14As), the AI quiet.
    private static (CampaignSim Sim, TaskForce Group, Hull Hawk) CarrierWorld(bool atEgress = false)
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        if (!atEgress)
            group.Position = new GeoPoint(27.5, 125.0);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"));
    }

    private static Flight Launch(CampaignSim sim, Hull hawk, int count, string name)
    {
        PendingFlight pending = sim.Deck.Prepare(hawk, Tomcat, "AirToAir", count, name, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed ({refused})");
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == name); i++)
            Minutes(sim, 4);
        return sim.State.Flights.Single(f => f.Name == name);
    }

    // Kitty Hawk keeps a relieved CAP and is ordered into port: the CAP is called home and the station ends at once, told; no fresh relief is
    // armed or launched for her to wait for off the port.
    public static void ACarrierOrderedIntoPortEndsHerRelievedPatrol()
    {
        var (sim, group, hawk) = CarrierWorld(atEgress: true);
        BaseDefinition port = sim.State.Base(group.SailedFrom);
        Flight flight = Launch(sim, hawk, 2, "Tomcat 1");
        Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(group.Position, 90, 100), relieved: true) == null && sim.State.ReliefStations.Count == 1, "on CAP, relieved");
        int told = sim.State.Feed.Count;
        Assert.True(sim.Orders.SetCourse(group, sim.State.Position(port), append: false) == null && group.DestinationPortId == port.id, "ordered into port");
        Minutes(sim, 6);
        Assert.True(sim.State.ReliefStations.Count == 0 && !sim.State.PendingFlights.Any(p => p.CarrierHullId == hawk.Id)
                    && sim.State.Flights.Count(f => f.CarrierHullId == hawk.Id) <= 1, "the station ended: no relief arming nor launched");
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text.Contains("relief ended") && m.Text.Contains("is entering port")), "told");
    }

    // --- F20: alert lines --------------------------------------------------------------------------------------------------------

    // Kadena AB beside White Beach (its supply port, one place on the map): an auto line at Kadena meets a raid on White Beach, whose strike
    // would wreck Kadena's runway and aircraft too.
    public static void AutoInterceptMeetsARaidOnThePortBesideTheField()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.Base("kadena").port = "white_beach");
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        Assert.True(sim.State.Definition.ColocatedPort(sim.State.Base("kadena"))?.id == "white_beach", "(one place)");
        AlertLine line = sim.Alerts.Add("kadena", Eagle, "AirToAir", 4, out string refused);
        Assert.True(line != null, refused);
        sim.Advance(sim.State.Now.AddMinutes(20));
        line.AutoIntercept = true;
        GeoPoint port = At(sim, "white_beach");
        var raid = new Flight
        {
            Id = sim.State.NextId(), Name = "Raid 1", SideId = "red", UnitIni = "wp_tu-22m2", LoadoutName = "AntiShip", SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            Position = GeoPoint.Offset(port, 90, 450), Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "white_beach", Point = port },
        };
        sim.State.Flights.Add(raid);
        sim.State.NextAlertLook = DateTime.MinValue;
        sim.Alerts.Update();
        Assert.True(sim.State.AlertSorties.Count == 1 && sim.State.AlertSorties.Single().TargetId == raid.Id
                    && sim.State.Feed.Any(m => m.Text.Contains("launched at a raid on White Beach")), "launched at the raid on the port");
    }

    // --- F21: merges -------------------------------------------------------------------------------------------------------------

    // Escort Flotilla 2, covered by a relieved F-15 pair and followed by DESRON 15 and Escort Flotilla 3, is merged into Escort Flotilla 3 at
    // sea: the cover, its station and DESRON 15's follow go on with Escort Flotilla 3 (before 0.25: "the group it covered is gone, cover
    // over"); Escort Flotilla 3's own follow of the group merged into it is over, told.
    public static void MergingAGroupKeepsTheMissionsAimedAtIt()
    {
        CampaignSim sim = QuietSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        GeoPoint sea = GeoPoint.Offset(At(sim, "kadena"), 90, 80);
        TaskForce a = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2"), b = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3"),
            c = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        foreach (var (group, at) in new[] { (a, sea), (b, GeoPoint.Offset(sea, 0, 3)), (c, GeoPoint.Offset(sea, 180, 30)) })
        {
            sim.Orders.Sortie(group);
            group.Position = at;
            group.LeavingPortUntil = default;
            group.Route.Clear();
        }
        Flight flight = Eagles(sim);
        Assert.True(sim.Missions.Cover(flight, a, relieved: true) == null && sim.Missions.Follow(c, a) == null && sim.Missions.Follow(b, a) == null, "covered and followed");
        ReliefStation station = sim.State.ReliefStations.Single();
        // Escort Flotilla 2 broke away from Frunze Group lately, withdrawing; DESRON 15 waits to sort its ships with it.
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        var quiet = new Disengagement { A = a.Id, B = frunze.Id, Until = sim.State.Now.AddHours(6), Quiet = true, WithdrawingId = a.Id };
        sim.State.Disengaged.Add(quiet);
        sim.State.PendingMerge = new PendingMerge { FromId = c.Id, IntoId = a.Id };
        Assert.True(sim.Orders.MergeAll(a, b) == null && !sim.State.TaskForces.Contains(a), "merged");
        Assert.True(quiet.A == b.Id && quiet.B == frunze.Id && quiet.WithdrawingId == 0, "its disengagement is Escort Flotilla 3's, its withdrawal over");
        Assert.True(sim.State.PendingMerge?.FromId == c.Id && sim.State.PendingMerge.IntoId == b.Id, "the merge waiting is with Escort Flotilla 3");
        sim.State.PendingMerge = null;
        Assert.True(flight.Mission?.Kind == MissionKind.Cover && flight.Mission.TargetId == b.Id && station.Mission.TargetId == b.Id, "the cover and its station go on over Escort Flotilla 3");
        Assert.True(c.Mission?.Kind == MissionKind.Follow && c.Mission.TargetId == b.Id, "DESRON 15 follows Escort Flotilla 3");
        Assert.True(b.Mission == null && sim.State.Feed.Any(m => m.Text == "Escort Flotilla 3: Escort Flotilla 2 merged into it, mission over."), "Escort Flotilla 3's own follow is over, told");
        Minutes(sim, 4);
        Assert.True(!flight.Returning && flight.Mission?.TargetId == b.Id && sim.State.ReliefStations.Contains(station) && c.Mission?.TargetId == b.Id
                    && !sim.State.Feed.Any(m => m.Text.Contains("is gone")), "and carry on");
    }

    // ((Audit L42) A cover of a landing aimed at the group merged away goes on over the group it merged into (troops go with their ships).)
    public static void MergingALandingGroupKeepsItsCover()
    {
        CampaignSim sim = QuietSim();
        TaskForce a = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2"), b = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3"),
            c = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        c.Mission = new GroupMission { Kind = MissionKind.CoverLanding, TargetId = a.Id, Point = a.Position };
        Missions.Regrouped(sim.State, a, b);
        Assert.True(c.Mission?.Kind == MissionKind.CoverLanding && c.Mission.TargetId == b.Id, "the cover goes on over Escort Flotilla 3");
    }

    // --- F22, F47, F28: courses near a port of ours ------------------------------------------------------------------------------

    // A patrol box whose west corner is White Beach: its corners are sailed at sea, no port order (before 0.25 the corner snapped onto the
    // port: Kitty Hawk's flights were recalled "entering port" on every lap). A waypoint on the way dragged near the port is no port
    // order either; the last one is.
    public static void PatrolCornersAndWaypointsOnTheWayNearOurPortAreNoPortOrder()
    {
        var (sim, group, hawk) = CarrierWorld();
        GeoPoint port = At(sim, "white_beach"), centre = GeoPoint.Offset(port, 90, 20 * Math.Sqrt(2));
        group.Position = GeoPoint.Offset(centre, 90, 30);
        Flight flight = Launch(sim, hawk, 2, "Tomcat 1");
        Assert.True(sim.Missions.Patrol(group, centre, 20) == null, "patrol ordered");
        Assert.True(group.Route.Min(p => GeoPoint.DistanceNm(p.Point, port)) < Orders.PortSnapNm, "(a corner within the port's snap)");
        Assert.True(!flight.Returning && group.DestinationPortId == null, $"no port order (returning {flight.Returning} {flight.ReturnReason}, port {group.DestinationPortId})");
        Minutes(sim, 60);
        Assert.True(group.AtSea && !sim.State.Feed.Any(m => m.Text.Contains("is entering port")), "a lap on, still no recall");

        sim.Missions.End(group);
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(port, 90, 60), append: false) == null && sim.Orders.SetCourse(group, GeoPoint.Offset(port, 45, 80), append: true) == null,
            "a course of two waypoints");
        Assert.True(sim.Orders.MoveWaypoint(group, 0, GeoPoint.Offset(port, 90, 5)) == null && group.DestinationPortId == null && !flight.Returning,
            "the first dragged near the port: still at sea, no recall");
        Assert.True(sim.Orders.MoveWaypoint(group, 1, GeoPoint.Offset(port, 90, 5)) == null && group.DestinationPortId == "white_beach" && flight.Returning
                    && flight.ReturnReason.Contains("entering port"), "the last one there: into port, her flights called home");
    }

    // A course right-clicked just off White Beach is a port order (her flights called home), until a waypoint is added
    // after it (Shift + right-click): the course is then plotted again past the port, at sea, and she no longer makes for it (the flights
    // stay called home). A waypoint added to a course at sea is appended as before.
    public static void AWaypointAddedAfterAPortSailsPastIt()
    {
        var (sim, group, hawk) = CarrierWorld();
        GeoPoint port = At(sim, "white_beach");
        group.Position = GeoPoint.Offset(port, 90, 60);
        Flight flight = Launch(sim, hawk, 2, "Tomcat 1");
        GeoPoint off = GeoPoint.Offset(port, 90, 5), beyond = GeoPoint.Offset(port, 30, 60);
        Assert.True(sim.Missions.Course(group, off, append: false) == null && group.DestinationPortId == "white_beach" && flight.Returning, "a port order: her flights called home");
        Assert.True(sim.Missions.Course(group, beyond, append: true) == null && group.DestinationPortId == null, "a waypoint after it: no longer into port");
        List<GeoPoint> waypoints = group.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToList();
        Assert.True(waypoints.Count == 2 && GeoPoint.DistanceNm(waypoints[1], beyond) < 3 && GeoPoint.DistanceNm(waypoints[0], off) < 2,
            $"by where the order was given ({GeoPoint.DistanceNm(waypoints[0], off):0.0} nm off it, {GeoPoint.DistanceNm(waypoints[0], port):0.0} nm off the port), then on");
        GeoPoint further = GeoPoint.Offset(beyond, 0, 40);
        Assert.True(sim.Missions.Course(group, further, append: true) == null && group.Route.Count(p => p.IsWaypoint) == 3 && group.DestinationPortId == null, "appended as before");
        Minutes(sim, 30);
        Assert.True(group.AtSea && !sim.State.Feed.Any(m => m.Text.Contains("waits off")), "she never waits off the port");
    }

    // A hunt's quarry 10 nm off White Beach: the course is for the quarry at sea, not the port's quay (where it held, never searching the
    // contact's position).
    public static void AHuntForAQuarryNearOurPortStaysAtSea()
    {
        CampaignSim sim = QuietSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        GeoPoint port = At(sim, "white_beach");
        GeoPoint near = Enumerable.Range(8, 7).Select(nm => GeoPoint.Offset(port, 90, nm)).First(p => TestWorld.Nav.IsNavigable(p));
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        foreach (var (group, at) in new[] { (desron, GeoPoint.Offset(port, 90, 70)), (frunze, near) })
        {
            sim.Orders.Sortie(group);
            group.Position = at;
            group.LeavingPortUntil = default;
            group.Route.Clear();
        }
        Assert.True(GeoPoint.DistanceNm(near, port) < Orders.PortSnapNm, "(the quarry within the port's snap)");
        Assert.True(sim.Missions.Hunt(desron, GeoPoint.Offset(port, 90, 40)) == null && desron.Mission.TargetId == frunze.Id, "hunting Frunze Group");
        Assert.True(desron.DestinationPortId == null && GeoPoint.DistanceNm(desron.Route.Last().Point, frunze.Position) < 3,
            $"for the quarry at sea ({GeoPoint.DistanceNm(desron.Route.Last().Point, frunze.Position):0.0} nm off it)");
    }

    // DESRON 15 20 nm east of White Beach avoids Frunze Group coming from seaward: its withdrawal westward ends 5 nm from the port and stays
    // at sea (before 0.25 it sailed into White Beach, its course to take up again lost).
    public static void AWithdrawalNearOurPortStaysAtSea()
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            CampaignSim sim = QuietSim();
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
            GeoPoint port = At(sim, "white_beach");
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            foreach (var (group, at) in new[] { (desron, GeoPoint.Offset(port, 90, 20)), (frunze, GeoPoint.Offset(port, 90, 50)) })
            {
                sim.Orders.Sortie(group);
                group.Position = at;
                group.LeavingPortUntil = default;
                group.Route.Clear();
            }
            for (int n = 0; n < attempt; n++)
                sim.State.NextId();   // (another contact id: another roll)
            var contact = new Engagement
            {
                Id = sim.State.NextId(), Point = GeoPoint.Midpoint(desron.Position, frunze.Position), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red",
                Ranges = new ContactRanges(30, 20, 30, 150, 300, "test waters"),
            };
            contact.Contacts.Add(desron);
            contact.Contacts.Add(frunze);
            if (!sim.Battles.Avoid(contact))
                continue;
            Assert.True(GeoPoint.DistanceNm(GeoPoint.Offset(desron.Position, 270, 25), port) < Orders.PortSnapNm, "(the withdrawal point within the port's snap)");
            Assert.True(desron.AtSea && desron.DestinationPortId == null && desron.Route.Count > 0 && GeoPoint.DistanceNm(desron.Route.Last().Point, port) > 0.5,
                "it withdraws to sea, no port order");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // --- F48: carrier flights with no orders -------------------------------------------------------------------------------------

    // Launched with no orders while Kitty Hawk steams north, the flight is told it holds off her and follows her, and an hour on it is still
    // a few miles off her (not on her: its symbol apart), not landed; given a course of the player's, it flies it.
    public static void ACarrierFlightWithNoOrdersHoldsOffHerAndFollows()
    {
        var (sim, group, hawk) = CarrierWorld();
        GeoPoint start = group.Position;
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(start, 0, 200), append: false) == null, "she sails north");
        Flight flight = Launch(sim, hawk, 2, "Tomcat 1");
        Assert.True(flight.HoldsOverCarrier && sim.State.Feed.Any(m => m.Text.Contains($"Tomcat 1 airborne from {hawk.Name}") && m.Text.Contains("following her, for orders")), "told");
        double least = double.MaxValue, most = 0;
        for (int i = 0; i < 30; i++)
        {
            Minutes(sim, 2);
            double off = GeoPoint.DistanceNm(flight.Position, group.Position);
            if (i >= 3)
            {
                least = Math.Min(least, off);
                most = Math.Max(most, off);
            }
        }
        Assert.True(GeoPoint.DistanceNm(group.Position, start) > 15 && sim.State.Flights.Contains(flight) && !flight.Returning && flight.HoldsOverCarrier,
            "she has sailed on; it is still up, holding");
        Assert.True(least >= AirOperations.LandingNm && most <= AirOperations.HoldOffNm + 4, $"off her all along ({least:0.0} to {most:0.0} nm)");
        GeoPoint east = GeoPoint.Offset(group.Position, 90, 80);
        Assert.True(sim.Missions.Course(flight, east, append: true) == null && flight.Route.Count == 1, "a course of the player's (the hold isn't kept as a waypoint)");
        Minutes(sim, 4);
        Assert.True(!flight.HoldsOverCarrier && GeoPoint.DistanceNm(flight.Route.Last().Point, east) < 0.5, "it flies it, the hold over");
    }

    // --- F68: the Kiev's Yak-38s ------------------------------------------------------------------------------------------------

    // The Minsk Group's Kiev (16 Yak-38s, Ka-25Ts and Ka-27s), the player's: map air ops as a carrier's, her Yak-38s launched and flying a
    // combat air patrol, her helicopters staying aboard, 8 an hour. A Moskva (helicopters only) has none; (0.25: air ops for
    // Tarawa with its fixed-wing aircraft) an amphibious deck with fixed-wing aircraft has them, not as an aviation cruiser.
    public static void AKievFliesHerYakOnTheMap()
    {
        var catalog = new FixedCatalog { AviationCruisers = true };
        CampaignSim sim = TestWorld.NewSim(catalog: catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        TaskForce minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group");
        minsk.SideId = "blue";
        sim.Orders.Sortie(minsk);
        minsk.Position = new GeoPoint(39.5, 134.5);
        minsk.LeavingPortUntil = default;
        minsk.Route.Clear();
        Hull kiev = minsk.Ships.First(s => s.UnitIni == "wp_takr_kiev");
        ShipSpec spec = catalog.Ship(kiev.UnitIni);
        Assert.True(CarrierAir.IsCarrier(catalog, spec, kiev) && sim.Deck.Carriers(minsk).SequenceEqual(new[] { kiev }), "the Kiev has AIR OPS");
        Assert.True(!CarrierAir.IsCarrier(catalog, catalog.Ship("wp_pkr_moskva"), new Hull { UnitIni = "wp_pkr_moskva", Name = "Moskva" }), "a Moskva (helicopters) doesn't");
        ShipSpec landing = catalog.Ship("wp_takr_kiev");
        landing.Roles.Add("Landing");
        Assert.True(CarrierAir.IsCarrier(catalog, landing, kiev) && CarrierAir.AmphibiousDeck(catalog, landing, kiev) && !CarrierAir.AviationCruiser(catalog, landing, kiev),
                    "an amphibious deck with fixed-wing aircraft too (the Tarawa's AV-8As), not as an aviation cruiser");
        Assert.True(sim.Deck.Launchable(kiev, "wp_yak-38") == 16 && sim.Deck.Launchable(kiev, "wp_ka-27") == 0 && CarrierAir.CycleOf(kiev) == 8,
            "16 Yak-38s launchable, the helicopters stay aboard; 8 an hour");
        PendingFlight pending = sim.Deck.Prepare(kiev, "wp_yak-38", "AirToAir", 2, "Forger 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"two Yak-38s armed ({refused})");
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == "Forger 1"); i++)
            Minutes(sim, 4);
        Flight forger = sim.State.Flights.Single(f => f.Name == "Forger 1");
        Assert.True(forger.CarrierHullId == kiev.Id && sim.Missions.Cap(forger, GeoPoint.Offset(minsk.Position, 90, 60)) == null && forger.Mission?.Kind == MissionKind.Cap,
            "up from her deck, on combat air patrol");
        Assert.True(sim.Deck.Prepare(kiev, "wp_ka-27", "AirToAir", 2, "Helix 1", launchWhenReady: true, out refused) == null, "a helicopter isn't launched on the map");

        // Off her deck vertically (AirToAir: her launch points 1 to 6), a Yak-38 has its VTOL_RangeMultiplier on its
        // range: 1,500 nm x 0.64. A patrol kept relieved is reckoned with that: 450 nm out is beyond a relief's reach (with the full range
        // it wasn't).
        AircraftSpec yak = catalog.Aircraft("wp_yak-38");
        double full = yak.RangeNm(yak.Loadout("AirToAir"));
        Assert.True(Math.Abs(forger.MaxFuelNm - 0.64 * full) < 0.5 && Math.Abs(sim.Deck.DeckRangeNm(kiev, "wp_yak-38", yak.Loadout("AirToAir")) - 0.64 * full) < 0.5,
            $"its fuel off her deck: {forger.MaxFuelNm:0} of {full:0} nm");
        GeoPoint far = GeoPoint.Offset(minsk.Position, 90, 450);
        Assert.True(2 * 450 + AirOperations.ReserveFraction * full < full, "(within the full range)");
        refused = sim.Missions.Cap(forger, far, relieved: true);
        Assert.True(refused != null && refused.Contains("beyond a relief's reach") && refused.Contains(kiev.Name), refused ?? "taken");
        // Her launch points decide the loadouts: a deck whose vertical points take only Strike and with no rolling one has no air-to-air
        // loadout for the Yak-38; one with only a rolling point takes any, at the full range.
        ShipSpec strikeOnly = catalog.Ship("wp_takr_kiev");
        strikeOnly.VtolRolling = false;
        strikeOnly.VtolVerticalLoadouts.Clear();
        strikeOnly.VtolVerticalLoadouts.Add("Strike");
        Assert.True(CarrierAir.Loadouts(catalog, "wp_yak-38", spec).Any(l => l.Name == "AirToAir") && CarrierAir.Loadouts(catalog, "wp_yak-38", strikeOnly).Count == 0
                    && CarrierAir.Vertical(strikeOnly, yak, "AirToAir") == null, "only the loadouts her launch points take");
        ShipSpec rolling = catalog.Ship("wp_takr_kiev");
        rolling.VtolVertical = false;
        Assert.True(CarrierAir.Vertical(rolling, yak, "AirToAir") == false && CarrierAir.Vertical(spec, catalog.Aircraft("usn_f-14a"), "AirToAir") == false,
            "a rolling take-off, and any other aircraft: the full range");
    }
}
