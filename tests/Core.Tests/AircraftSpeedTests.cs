using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24, players: a "hypersonic E-2C") A unit ini's SpeedAndRange_* is Mach or knots, as the game reads it: above 10 is knots
// (AircraftSpec.KnotsOf). The E-2C's 256 was read as Mach 256 (147,000 kn), and flights kept it in their saves.
internal static class AircraftSpeedTests
{
    public static void IniSpeedIsMachOrKnotsAsTheGameReadsIt()
    {
        Assert.True(AircraftSpec.KnotsOf(256) == 256, "the E-2C's cruise: 256 kn");
        Assert.True(AircraftSpec.KnotsOf(103) == 103, "the E-2C's loiter: 103 kn");
        Assert.InRange(AircraftSpec.KnotsOf(0.8), 458, 459, "Mach 0.8 as before");
        Assert.InRange(AircraftSpec.KnotsOf(0.6), 343, 344, "Mach 0.6 as before");
        Assert.True(AircraftSpec.KnotsOf(10) < 6000 && AircraftSpec.KnotsOf(10.5) == 10.5, "the game's line: above 10 is knots");
    }

    // A save's flight at the wrong speed is back at its type's cruise when the sim opens it; one at its cruise or slower is left.
    public static void SavedFlightsAtAWrongSpeedAreCorrected()
    {
        CampaignSim sim = TestWorld.NewSim();
        double cruise = sim.Catalog.Aircraft("usaf_f-15c").CruiseKnots;
        Flight Make(double speed) => new Flight { Id = sim.State.NextId(), Name = "Test 1", SideId = "blue", UnitIni = "usaf_f-15c", LoadoutName = "AirToAir",
                                                  Position = new GeoPoint(35, 140), SpeedKnots = speed, FuelNm = 1000, MaxFuelNm = 1000 };
        Flight wrong = Make(cruise * 256), slow = Make(cruise - 50);
        sim.State.Flights.Add(wrong);
        sim.State.Flights.Add(slow);
        new CampaignSim(sim.State, sim.Nav, sim.Catalog);
        Assert.True(wrong.SpeedKnots == cruise, $"corrected: {wrong.SpeedKnots:0} kn");
        Assert.True(slow.SpeedKnots == cruise - 50, "a slower one left");
    }
}
