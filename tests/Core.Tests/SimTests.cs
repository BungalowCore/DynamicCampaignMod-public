using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class SimTests
{
    private static Squadron Squadron(CampaignSim sim, string name) => sim.State.Squadrons.First(s => s.Name == name);
    private static TaskForce TaskForce(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    public static void StartStateHasForcesAtTheirBases()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce kittyHawk = TaskForce(sim, "CVBG Kitty Hawk");
        Assert.True(kittyHawk.PortId == "yokosuka" && !kittyHawk.AtSea, "Kitty Hawk should start in Yokosuka");
        Assert.True(kittyHawk.Ships.Count == 4, $"Kitty Hawk group has {kittyHawk.Ships.Count} ships");
        Squadron eagles = Squadron(sim, "18th TFW");
        Assert.True(eagles.BaseId == "kadena" && eagles.Airframes.Count == 12, "18th TFW should be 12 aircraft at Kadena");
        Assert.True(eagles.Airframes.All(a => a.Status == AirframeStatus.Ready), "all aircraft ready at the start");
    }

    public static void MovementCoversSpeedTimesTimeAndDropsReachedPoints()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tf = TaskForce(sim, "CVBG Kitty Hawk");
        sim.Orders.Sortie(tf);
        var start = tf.Position;
        var target = new GeoPoint(start.Lat - 1, start.Lon);   // 60 nm south, open water off Tokyo Bay
        Assert.True(sim.Orders.SetCourse(tf, target, append: false) == null, "course refused");
        // ((Rework A) At 6x on the map: 20 nm in 10 minutes at 20 kn.)
        double moved = Movement.Advance(tf, 1 / Movement.ShipMapFactor);
        Assert.InRange(moved, 19.99, 20.01, "nm in 10 minutes at 6 x 20 kn");
        Movement.Advance(tf, 10);
        Assert.True(tf.Route.Count == 0, "route should be finished");
        Assert.InRange(GeoPoint.DistanceNm(tf.Position, target), 0, 0.01, "distance to the target at the end");
    }

    public static void ArmingTakesTheLoadoutReadyUpTime()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        PendingFlight pending = sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 4, "Eagle 1", launchWhenReady: false, out _);
        Assert.True(pending.Airframes.Count == 4 && eagles.Airframes.Count(a => a.Status == AirframeStatus.Arming) == 4, "4 aircraft arming");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(pending.Airframes.All(a => a.Status == AirframeStatus.Arming), "still arming after 10 min");
        sim.Advance(sim.State.Now.AddMinutes(6));
        Assert.True(pending.Airframes.All(a => a.Status == AirframeStatus.Armed), "armed after 16 min");
        Assert.True(!sim.State.Flights.Any(f => f.SideId == "blue"), "no take-off without Launch");
        sim.Air.Launch(pending);
        Flight flight = sim.State.Flights.Single(f => f.SideId == "blue");
        Assert.True(flight.Name == "Eagle 1" && flight.Airframes.Count == 4, "flight of 4 airborne");
        Assert.InRange(flight.FuelNm, 1499.9, 1500.1, "fuel = 1,200 nm x 1.25 tanks");
    }

    public static void LaunchBeforeReadyTakesOffWhenArmed()
    {
        CampaignSim sim = TestWorld.NewSim();
        PendingFlight pending = sim.Air.Prepare(Squadron(sim, "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Viper 1", launchWhenReady: false, out _);
        sim.Air.Launch(pending);
        Assert.True(!sim.State.Flights.Any(f => f.SideId == "blue"), "not airborne before arming is done");
        sim.Advance(sim.State.Now.AddMinutes(15));
        Assert.True(sim.State.Flights.Count == 1, "airborne once armed");
    }

    public static void FlightBurnsFuelTurnsBackAtBingoAndLandsIntoMaintenance()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight flight = sim.State.Flights.Single(f => f.SideId == "blue");
        // 300 nm east of Kadena over the Philippine Sea, then hold there.
        var station = new GeoPoint(flight.Position.Lat, flight.Position.Lon + 5.6);
        sim.Orders.SetCourse(flight, station, append: false);
        for (int minute = 0; minute < 60 * 6 && sim.State.Flights.Any(f => f.SideId == "blue"); minute++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.Flights.Any(f => f.SideId == "blue"), "flight should have come home within 6 h");
        Assert.True(eagles.Airframes.Count == 12, "no aircraft lost");
        Assert.True(eagles.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 2, "2 aircraft in maintenance after landing");
        sim.Advance(sim.State.Now.AddMinutes(121));
        Assert.True(eagles.Airframes.All(a => a.Status == AirframeStatus.Ready), "ready again after maintenance");
    }

    // Holding next to another friendly field (Ching Chuan Kang), the flight still turns back in time to reach
    // its own base (Kadena): without an order onto another field it always goes home.
    public static void BingoGoesHomeEvenWithACloserFriendlyField()
    {
        CampaignSim sim = TestWorld.NewSim();
        // (No red fighters to meet it: this is about its fuel.)
        sim.State.Squadrons.RemoveAll(s => s.SideId == "red");
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight flight = sim.State.Flights.Single(f => f.SideId == "blue");
        var offTaiwan = new GeoPoint(24.26, 121.9);   // ~70 nm from Ching Chuan Kang, ~350 nm from Kadena
        sim.Orders.SetCourse(flight, offTaiwan, append: false);
        for (int minute = 0; minute < 60 * 12 && sim.State.Flights.Any(f => f.SideId == "blue"); minute++)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            if (flight.Returning)
                Assert.True(flight.LandingBaseId == "kadena", $"returning to {flight.LandingBaseId}, not home");
        }
        Assert.True(!sim.State.Flights.Any(f => f.SideId == "blue"), "flight should have landed within 12 h");
        Assert.True(eagles.Airframes.Count == 12 && eagles.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 2, "both back at Kadena");
    }

    // Return to base straight after take-off, while still over the field: it must land, not circle until dry.
    public static void ReturnToBaseRightAfterTakeOffLands()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 4, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight flight = sim.State.Flights.Single(f => f.SideId == "blue");
        sim.Orders.ReturnToBase(flight);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.Flights.Any(f => f.SideId == "blue"), "flight should have landed");
        Assert.True(eagles.Airframes.Count == 12 && eagles.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 4, "4 in maintenance, none lost");
    }

    // Returning after a sortie out to sea, the flight lands at home when it gets there.
    public static void ReturnToBaseFromAwayLands()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight flight = sim.State.Flights.Single(f => f.SideId == "blue");
        sim.Orders.SetCourse(flight, new GeoPoint(flight.Position.Lat, flight.Position.Lon + 3), append: false);
        sim.Advance(sim.State.Now.AddMinutes(30));
        sim.Orders.ReturnToBase(flight);
        for (int minute = 0; minute < 120 && sim.State.Flights.Any(f => f.SideId == "blue"); minute++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.Flights.Any(f => f.SideId == "blue") && eagles.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 2, "landed at Kadena");
    }

    public static void OrderOntoAFriendlyAirfieldLandsAndRebasesThere()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight flight = sim.State.Flights.Single(f => f.SideId == "blue");
        var nearMisawa = new GeoPoint(40.75, 141.3);   // a click next to Misawa AB
        sim.Orders.SetCourse(flight, nearMisawa, append: false);
        for (int minute = 0; minute < 60 * 4 && sim.State.Flights.Any(f => f.SideId == "blue"); minute++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Squadron atMisawa = sim.State.Squadrons.FirstOrDefault(s => s.BaseId == "misawa" && s.Name == "18th TFW det.");
        Assert.True(atMisawa != null && atMisawa.Airframes.Count == 2, "2 F-15s of the 18th TFW det. now at Misawa");
        Assert.True(eagles.Airframes.Count == 10, "10 left at Kadena");
    }

    public static void TaskForceSortiesAndEntersAFriendlyPort()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tf = TaskForce(sim, "DESRON 15");
        Assert.True(sim.Orders.Sortie(tf) == null && tf.AtSea, "sortie");
        var nearSasebo = new GeoPoint(33.18, 129.70);
        Assert.True(sim.Orders.SetCourse(tf, nearSasebo, append: false) == null, "course to Sasebo");
        Assert.True(tf.DestinationPortId == "sasebo", "order next to Sasebo means enter Sasebo");
        Assert.True(tf.Route.Count(p => p.IsWaypoint) == 1, "one player waypoint, the rest automatic");
        for (int hour = 0; hour < 60 && tf.AtSea; hour++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(tf.PortId == "sasebo", "DESRON 15 in Sasebo");
    }
}
