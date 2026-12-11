using System;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework A: ships move 6x faster on the campaign map, the displayed speed doesn't change; (F5) 3x since)
// Every task force sails Movement.ShipMapFactor times its speed on the map, flights at their own; the ETAs follow, the knots shown don't;
// station keeping stays steady at 3x; a contact's track is real knots; a carrier's flights aim where they meet her, bingo reckons that
// way, and a flight no faster than she sails holds her to her real speed until it is aboard.
internal static class ShipMapSpeedTests
{
    // Mid Sea of Japan, open sea; the East China Sea for the carrier's (as CarrierAirTests).
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);
    private static readonly GeoPoint Sea = new GeoPoint(27.5, 125.0);
    private const string Fighter = "usn_f-14a";

    // A task force covers 3x its speed on the map (F5: 6x before) and its ETAs are a third; its speed (SpeedOf, SpeedKnots) stays real; a
    // flight flies at its own.
    public static void ShipsSailThreeTimesTheirSpeedAircraftDont()
    {
        Assert.True(Movement.ShipMapFactor == 3 && Contact.MapFactor(ContactKind.Surface) == 3 && Contact.MapFactor(ContactKind.Air) == 1, "3x, aircraft 1x");
        var group = new TaskForce { SpeedKnots = 20, Position = OpenSea };
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(OpenSea, 90, 600) });
        double[] eta = Movement.HoursToRoutePoints(group);
        Assert.InRange(eta[0], 9.99, 10.01, "600 nm at 3 x 20 kn: 10 h");
        Assert.True(Movement.SpeedOf(group) == 20 && Movement.MapKnots(group) == 60, "20 kn shown, 60 on the map");
        Assert.InRange(Movement.Advance(group, 1), 59.9, 60.1, "60 nm in an hour");
        var flight = new Flight { SpeedKnots = 450, Position = OpenSea };
        flight.Route.Add(new RoutePoint { Point = GeoPoint.Offset(OpenSea, 90, 900) });
        Assert.InRange(Movement.Advance(flight, 1), 449.9, 450.1, "a flight: 450 nm in an hour");
        group.AtRealSpeed = true;
        Assert.InRange(Movement.Advance(group, 1), 19.9, 20.1, "held to its real speed: 20 nm");
    }

    // (The opening convoys put part of the way along their routes at their map speed, not at their destination: SupplyTests.ConvoysStartAtSea,
    // "all on their way".)

    // An escort keeps steady station on a 12 kn convoy for 6 hours in steps of a minute (CampaignSim.MaxStepSeconds), not the 0.22 sprint
    // and stop: under way whenever the convoy is (never stopped two steps running), on station within StationSlackNm and a half even at the
    // convoy's turns, its course plotted at most every Missions.ReplanMinutes. (The convoy leaves Yokosuka first: the escort waits on it at
    // the egress, TaskForce.LeavingPort.)
    public static void AnEscortKeepsSteadyStationAtMapSpeed()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        convoy.SpeedKnots = 12;
        desron.Position = convoy.Position;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        Assert.True(sim.Missions.Escort(desron, convoy) == null, "escort ordered");
        int plots = 0, sailing = 0, underWay = 0, stoppedRun = 0, worstRun = 0;
        double worst = 0, sailed = 0;
        bool settled = false;
        DateTime aimed = desron.Mission.AimedTime, until = sim.State.Now.AddHours(6);
        while (sim.State.Now < until && desron.Mission != null)
        {
            sim.State.PendingEngagement = null;
            GeoPoint from = convoy.Position;
            sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
            sailed += GeoPoint.DistanceNm(from, convoy.Position);
            if (desron.Mission != null && desron.Mission.AimedTime != aimed)
            {
                plots++;
                aimed = desron.Mission.AimedTime;
            }
            if (convoy.Route.Count > 0 && GeoPoint.DistanceNm(from, convoy.Position) > 0)
            {
                sailing++;
                bool moving = desron.Route.Count > 0;
                underWay += moving ? 1 : 0;
                stoppedRun = moving ? 0 : stoppedRun + 1;
                worstRun = Math.Max(worstRun, stoppedRun);
            }
            double off = GeoPoint.DistanceNm(desron.Position, convoy.Position) - Missions.StationNm;
            settled |= off <= 1;
            if (settled)
                worst = Math.Max(worst, off);
        }
        double share = sailing == 0 ? 0 : (double)underWay / sailing;
        Console.WriteLine($"        (escort at 3x: convoy sailed {sailed:0} nm, {plots} courses in 6 h, under way {share:P0} of the time it was, at most {worst + Missions.StationNm:0.0} nm off it)");
        Assert.True(desron.Mission != null && sailed > 6 * 12 * Movement.ShipMapFactor * 0.8, $"the convoy sailed on at 3x ({sailed:0} nm), the escort with it");
        Assert.True(share >= 0.95 && worstRun <= 1, $"under way {share:P0} of the time the convoy was, stopped {worstRun} steps running at most");
        // (Within a mile of its station on the legs; at a turn of the convoy's, its station swung round the corner, up to StationSlackNm and a
        // half for a step or two: a 30 kn destroyer covers 3 nm a step at 6x.)
        Assert.True(worst <= Missions.StationSlackNm + 0.5, $"on station ({worst + Missions.StationNm:0.0} nm from the convoy at most)");
        Assert.True(plots <= 6 * 60 / Missions.ReplanMinutes + 1, $"{plots} courses in 6 h");
    }

    // A contact's track is its real speed (what the briefing, the DEPLOY tab and its arrow show): a 20 kn group sailing 3x on the map is
    // tracked at 20 kn, over a third of Detection.TrackHours.
    public static void AContactsTrackIsRealKnots()
    {
        CampaignSim sim = TestWorld.NewSim();
        GeoPoint at = new GeoPoint(25, 135);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = at;
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(at, 90, 40);
        sim.Detection.Update();
        double minutes = Detection.TrackHours * 60 / Movement.ShipMapFactor;
        frunze.Position = GeoPoint.Offset(frunze.Position, 0, 20 * Movement.ShipMapFactor * minutes / 60);
        sim.State.Now = sim.State.Now.AddMinutes(minutes);
        sim.Detection.Update();
        Contact contact = sim.State.IntelOf("blue").Contacts[frunze.Id];
        Assert.True(contact.CourseDeg is double course && Math.Abs(course) < 1 && Math.Abs(contact.SpeedKnots - 20) < 0.5,
            $"tracked north at 20 kn after {minutes:0} min ({contact.CourseDeg:0}°, {contact.SpeedKnots:0.0} kn)");
        // (Its ages: a ship's a third of an aircraft's.)
        Assert.True(sim.State.IntelOf("blue").Sees(frunze.Id, sim.State.Now.AddMinutes(9)) && !sim.State.IntelOf("blue").Sees(frunze.Id, sim.State.Now.AddMinutes(11)),
            "seen now for 10 min");
        Assert.InRange(contact.UncertaintyNm(sim.State.Now.AddHours(1)), 74.9, 75.1, "an hour on: within 75 nm (3 x 25 kn)");
    }

    // (Rework A: a spotter flies to where the ship contact should be now) Red's contact on DESRON 15, seen 40 min ago sailing east
    // at 20 kn: its spotter aims SpotterOffNm short of where the group is reckoned now (40 nm on at 3 x 20 kn), not of its stale fix, and
    // again as that runs on; past the sending window (Commander.SpotterFreshHours, 1 h of game time) none is reckoned for one, and past twice
    // it the spotter gives it up.
    // ((Rework P1: no fog of war for the enemy AI) All of that blind, F7's override (CampaignState.EnemyBlind). Knowing, its spotter
    // aims SpotterOffNm short of where the group really is, its stale contact notwithstanding (CampaignAI.Reckon, Knowledge.Truth).)
    public static void ASpotterFliesToWhereTheContactIsReckoned()
    {
        CampaignSim knows = TestWorld.NewSim(c => c.fogOfWar = true);
        SideAiState hunter = knows.AI.Memory("red");
        hunter.NextPlan = hunter.NextReact = DateTime.MaxValue;
        hunter.Tasks.Clear();
        GeoPoint stale = new GeoPoint(25, 135);
        TaskForce quarry = knows.State.TaskForces.First(t => t.Name == "DESRON 15");
        knows.Orders.Sortie(quarry);
        quarry.Position = GeoPoint.Offset(stale, 180, 300);
        quarry.Route.Clear();
        knows.State.IntelOf("red").Contacts[quarry.Id] = new Contact { MoverId = quarry.Id, Kind = ContactKind.Surface, Position = stale, LastSeen = knows.State.Now.AddMinutes(-40),
                                                                      CourseDeg = 90, SpeedKnots = 20, Count = quarry.Ships.Count, Identified = true };
        Squadron recce = knows.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Count > 0);
        Airframe frame = recce.Airframes.First();
        frame.Status = AirframeStatus.Airborne;
        var shadow = new Flight { Id = knows.State.NextId(), Name = "Bear 1", SideId = "red", Nation = "Soviet", SquadronId = recce.Id, UnitIni = frame.UnitIni,
                                  LoadoutName = knows.Catalog.Aircraft(frame.UnitIni).Loadouts.First().Name, Position = GeoPoint.Offset(stale, 0, 300), SpeedKnots = 400,
                                  FuelNm = 5000, MaxFuelNm = 5000 };
        shadow.Airframes.Add(frame);
        knows.State.Flights.Add(shadow);
        hunter.Tasks.Add(new AirMissionTask { Id = knows.State.NextId(), Mission = AirMission.Spot, MoverId = shadow.Id, TargetId = quarry.Id, Point = shadow.Position, Launched = true, UpSince = knows.State.Now });
        Assert.True(knows.AI.Reckon("red", quarry.Id, 2 * Commander.SpotterFreshHours) is GeoPoint truly && GeoPoint.DistanceNm(truly, quarry.Position) < 0.01,
                    "knowing: reckoned where it is");
        knows.AI.Update();
        GeoPoint aimed = shadow.Route.Count > 0 ? shadow.Route[shadow.Route.Count - 1].Point : shadow.Position;
        Assert.True(Math.Abs(GeoPoint.DistanceNm(aimed, quarry.Position) - Commander.SpotterOffNm) < 5,
                    $"knowing: aimed {GeoPoint.DistanceNm(aimed, quarry.Position):0} nm short of where it is, {GeoPoint.DistanceNm(aimed, stale):0} nm from the stale fix");

        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.EnemyBlind = true;
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = ai.NextReact = DateTime.MaxValue;
        ai.Tasks.Clear();
        GeoPoint fix = new GeoPoint(25, 135);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(fix, 180, 300);
        desron.Route.Clear();
        sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = fix, LastSeen = sim.State.Now.AddMinutes(-40),
                                                                   CourseDeg = 90, SpeedKnots = 20, Count = desron.Ships.Count, Identified = true };
        Squadron bears = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Count > 0);
        Airframe airframe = bears.Airframes.First();
        airframe.Status = AirframeStatus.Airborne;
        var bear = new Flight { Id = sim.State.NextId(), Name = "Bear 1", SideId = "red", Nation = "Soviet", SquadronId = bears.Id, UnitIni = airframe.UnitIni,
                                LoadoutName = sim.Catalog.Aircraft(airframe.UnitIni).Loadouts.First().Name, Position = GeoPoint.Offset(fix, 0, 300), SpeedKnots = 400,
                                FuelNm = 5000, MaxFuelNm = 5000 };
        bear.Airframes.Add(airframe);
        sim.State.Flights.Add(bear);
        ai.Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Spot, MoverId = bear.Id, TargetId = desron.Id, Point = bear.Position, Launched = true, UpSince = sim.State.Now });
        GeoPoint? reckoned = sim.AI.Reckon("red", desron.Id, 2 * Commander.SpotterFreshHours);
        Assert.True(reckoned is GeoPoint r && Math.Abs(GeoPoint.DistanceNm(fix, r) - 20 * Movement.ShipMapFactor * 40 / 60) < 1 && Math.Abs(GeoPoint.BearingDeg(fix, r) - 90) < 2,
                    $"reckoned 40 nm east of its fix ({(reckoned is GeoPoint q ? GeoPoint.DistanceNm(fix, q) : -1):0} nm)");
        sim.AI.Update();
        GeoPoint aim = bear.Route.Count > 0 ? bear.Route[bear.Route.Count - 1].Point : bear.Position;
        double fromReckoned = GeoPoint.DistanceNm(aim, reckoned.Value), fromFix = GeoPoint.DistanceNm(aim, fix);
        // ((F5) At 3x the reckoned place is 40 nm on, not 80: aimed at the fix, it would be SpotterOffNm from the fix and farther from it.)
        Assert.True(Math.Abs(fromReckoned - Commander.SpotterOffNm) < 5 && fromFix > fromReckoned + 3,
                    $"aimed {fromReckoned:0} nm short of the reckoned place, {fromFix:0} nm from the stale fix");
        // (An hour on, it is reckoned 60 nm farther: aimed again there.)
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.AI.Update();
        GeoPoint later = sim.AI.Reckon("red", desron.Id, 2 * Commander.SpotterFreshHours).Value;
        aim = bear.Route[bear.Route.Count - 1].Point;
        Assert.True(Math.Abs(GeoPoint.DistanceNm(aim, later) - Commander.SpotterOffNm) < 5, $"aimed again as it runs on ({GeoPoint.DistanceNm(aim, later):0} nm short)");
        // ((F5) Locate's age for a ship is a third of an aircraft's now: 2 h.)
        Assert.True(sim.AI.Reckon("red", desron.Id, Commander.SpotterFreshHours) == null && sim.AI.Locate("red", desron.Id, CampaignAI.LocateHours) != null,
                    "100 min old: beyond the 1 h sending window, within Locate's 2 h for a ship");
        // (Followed up to twice the sending window, 2 h: 130 min old, given up.)
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Update();
        Assert.True(bear.Returning && sim.AI.Locate("red", desron.Id, CampaignAI.LocateHours) == null, $"130 min old: no longer followed ({bear.ReturnReason}), nor located");
    }

    // --- The carrier's flights -----------------------------------------------------------------------

    private static (CampaignSim Sim, TaskForce Group, Hull Hawk) Carrier(double knots)
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = Sea;
        group.LeavingPortUntil = default;
        group.Route.Clear();
        group.SpeedKnots = knots;
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"));
    }

    // A flight of hers in the air at `at`, at `knots`, with `fuelNm`.
    private static Flight Aloft(CampaignSim sim, Hull hawk, GeoPoint at, double knots, double fuelNm, string name = "Tomcat 1")
    {
        PendingFlight pending = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, name, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed ({refused})");
        for (int i = 0; i < 30 && !sim.State.Flights.Any(f => f.Name == name); i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(2));
        }
        Flight flight = sim.State.Flights.Single(f => f.Name == name);
        flight.Position = at;
        flight.SpeedKnots = knots;
        flight.FuelNm = fuelNm;
        flight.MaxFuelNm = Math.Max(flight.MaxFuelNm, fuelNm);
        flight.Route.Clear();
        flight.HoldsOverCarrier = false;
        return flight;
    }

    private static void SailEast(CampaignSim sim, TaskForce group) =>
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(group.Position, 90, 600), append: false) == null, "(she sails east)");

    // A jet coming home 100 nm off her beam flies to where it meets her, straight, and lands without a chase: its way no longer than the
    // intercept's, a few minutes more at most; she sails on at 3x meanwhile (20 nm on while it comes home).
    public static void AJetLandsOnAFastCarrierWithoutAChase()
    {
        var (sim, group, hawk) = Carrier(30);
        Flight flight = Aloft(sim, hawk, GeoPoint.Offset(Sea, 0, 100), 450, 3000);
        flight.Position = GeoPoint.Offset(group.Position, 0, 100);
        SailEast(sim, group);
        sim.Orders.ReturnToBase(flight);
        GeoPoint meet = sim.Air.HomeOf(flight).MeetPoint(flight.Position, flight.SpeedKnots);
        double way = GeoPoint.DistanceNm(flight.Position, meet), flown = 0;
        Assert.True(flight.Returning && flight.Route.Count == 1 && GeoPoint.DistanceNm(flight.Route[0].Point, meet) < 0.5 && GeoPoint.DistanceNm(meet, group.Position) > 15,
            $"aimed where it meets her, {GeoPoint.DistanceNm(meet, group.Position):0} nm ahead of her");
        DateTime start = sim.State.Now;
        while (sim.State.Flights.Contains(flight) && sim.State.Now < start.AddHours(2))
        {
            GeoPoint from = flight.Position;
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
            Assert.True(!group.AtRealSpeed, "a jet holds her to nothing");
            if (sim.State.Flights.Contains(flight))
                flown += GeoPoint.DistanceNm(from, flight.Position);
        }
        double minutes = (sim.State.Now - start).TotalMinutes;
        Console.WriteLine($"        (jet: {way:0} nm to where it meets her, landed after {minutes:0} min, {flown:0} nm flown)");
        Assert.True(!sim.State.Flights.Contains(flight) && minutes <= way / 450 * 60 + 3 && flown <= way + 10, $"landed after {minutes:0} min, {flown:0} nm flown for {way:0}");
    }

    // DESRON 15 following CVBG Kitty Hawk while she is held to her real speed (TaskForce.AtRealSpeed: a 120 kn flight
    // coming home from far astern) keeps station on her at her pace, not 3x it: within a mile and a half of its station, under way with her.
    public static void AFollowerKeepsStationOnASlowedCarrier()
    {
        var (sim, group, hawk) = Carrier(30);
        Flight flight = Aloft(sim, hawk, Sea, 120, 5000, "Seahawk 1");
        flight.Position = GeoPoint.Offset(group.Position, 270, 300);
        SailEast(sim, group);
        sim.Orders.ReturnToBase(flight);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.LeavingPortUntil = default;
        desron.Position = GeoPoint.Offset(group.Position, 270, Missions.FollowNm);
        desron.Route.Clear();
        Assert.True(sim.Missions.Follow(desron, group) == null, "following");
        double worst = 0;
        int sailing = 0, underWay = 0;
        for (int step = 0; step < 60; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
            Assert.True(group.AtRealSpeed && !desron.AtRealSpeed, "she is held to her real speed, the follower isn't");
            if (step >= 10)
            {
                worst = Math.Max(worst, Math.Abs(GeoPoint.DistanceNm(desron.Position, group.Position) - Missions.FollowNm));
                sailing++;
                underWay += desron.Route.Count > 0 ? 1 : 0;
            }
        }
        Assert.True(worst <= 1.5 && underWay >= sailing * 0.9, $"on station astern of her ({worst:0.0} nm off at most, under way {underWay} of {sailing} steps)");
    }

    // A helicopter-slow flight (120 kn) can't catch her at 3 x 30 kn (under CarrierAir.CatchShare times it): she sails at her real speed while
    // it comes home (TaskForce.AtRealSpeed), it lands, and she is back at 3x.
    public static void ASlowFlightHoldsHerToRealSpeedUntilAboard()
    {
        var (sim, group, hawk) = Carrier(30);
        Flight flight = Aloft(sim, hawk, Sea, 120, 3000, "Seahawk 1");
        flight.Position = GeoPoint.Offset(group.Position, 270, 40);
        SailEast(sim, group);
        sim.Orders.ReturnToBase(flight);
        DateTime start = sim.State.Now;
        bool held = false;
        while (sim.State.Flights.Contains(flight) && sim.State.Now < start.AddHours(3))
        {
            GeoPoint from = group.Position;
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
            if (sim.State.Flights.Contains(flight))
            {
                double knots = GeoPoint.DistanceNm(from, group.Position) * 3600 / CampaignSim.MaxStepSeconds;
                Assert.True(group.AtRealSpeed && knots < 31, $"she sails at her real speed while it is out ({knots:0} kn)");
                held = true;
            }
        }
        double minutes = (sim.State.Now - start).TotalMinutes;
        Assert.True(held && !sim.State.Flights.Contains(flight), $"landed aboard ({minutes:0} min)");
        GeoPoint before = group.Position;
        sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
        double after = GeoPoint.DistanceNm(before, group.Position) * 3600 / CampaignSim.MaxStepSeconds;
        Assert.True(!group.AtRealSpeed && after > 85, $"aboard: at 3x again ({after:0} kn on the map)");
    }

    // Bingo is reckoned to where the flight meets her (Home.WayNm): behind her as she sails away it is bingo though its fuel covers the
    // way to her place now; ahead of her, it isn't though its fuel doesn't.
    public static void BingoUsesTheInterceptPoint()
    {
        var (sim, group, hawk) = Carrier(30);
        Flight behind = Aloft(sim, hawk, Sea, 450, 3000);
        SailEast(sim, group);
        behind.Position = GeoPoint.Offset(group.Position, 270, 200);
        double reserve = AirOperations.ReserveNm(behind);
        behind.FuelNm = 200 + reserve + 60;
        double wayBehind = sim.Air.HomeOf(behind).WayNm(behind.Position, behind.SpeedKnots);
        // ((F5) At 3 x 30 kn: 250 nm.)
        Assert.True(wayBehind > 240, $"the way to her from astern: {wayBehind:0} nm, not 200");
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
        Assert.True(behind.Returning && behind.ReturnReason == "bingo fuel", $"bingo from astern ({behind.ReturnReason})");

        var (sim2, group2, hawk2) = Carrier(30);
        Flight ahead = Aloft(sim2, hawk2, Sea, 450, 3000, "Tomcat 2");
        SailEast(sim2, group2);
        // ((F5) At 3 x 30 kn she closes a flight ahead half as fast as at 6x: 400 nm ahead, about 333 to where they meet, for the same
        // margin of fuel over the way as 200 nm ahead had.)
        ahead.Position = GeoPoint.Offset(group2.Position, 90, 400);
        double wayAhead = sim2.Air.HomeOf(ahead).WayNm(ahead.Position, ahead.SpeedKnots);
        ahead.FuelNm = wayAhead + AirOperations.ReserveNm(ahead) + 50;
        Assert.True(wayAhead < 345 && ahead.FuelNm < 400 + AirOperations.ReserveNm(ahead), $"the way to her from ahead: {wayAhead:0} nm, less than its fuel's 400");
        sim2.State.PendingEngagement = null;
        sim2.Advance(sim2.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
        Assert.True(!ahead.Returning, "not bingo ahead of her");
    }
}
