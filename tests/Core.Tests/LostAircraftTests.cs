using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, a report on 0.22.1: eight F/A-18s fired all their anti-ship missiles and were pulled back; told bingo on fuel, they left the
// battle and were not lost, yet they never went back to the airfield. The battle read their fuel where they were in it; the campaign kept them where the battle began and
// measured the way home from there. The case: the battle about 450 nm from NAF Atsugi, the jets pulled back to about 240 nm with
// 27 % of their fuel; a refuelled flight at 300 nm with 30 %, a KC-10 holding.
internal static class LostAircraftTests
{
    private const string Kc10 = "usaf_kc-10";

    // The released campaign's north: of our airfields only NAF Atsugi and Misawa (Kadena and Clark the enemy's); AI off.
    private static CampaignSim Sim()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.tankers[Kc10] = new TankerDefinition { fuelT = 90 });
        sim.State.AiSides.Clear();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.id != "atsugi" && b.id != "misawa" && sim.State.OwnerOf(b.id) == "blue").ToList())
            sim.State.BaseOwner[b.id] = "red";
        return sim;
    }

    private static GeoPoint Atsugi(CampaignSim sim) => sim.State.Position(sim.State.Base("atsugi"));

    // A flight of `count` F/A-18As of VFA-192 (NAF Atsugi) at `at` with `fuelNm` of their 1,500 nm.
    private static Flight Hornets(CampaignSim sim, string name, GeoPoint at, int count, double fuelNm)
    {
        Squadron vfa = sim.State.Squadrons.FirstOrDefault(s => s.Name == "VFA-192");
        if (vfa == null)
        {
            vfa = new Squadron { Id = sim.State.NextId(), Name = "VFA-192", SideId = "blue", BaseId = "atsugi" };
            sim.State.Squadrons.Add(vfa);
        }
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = name, SideId = "blue", Nation = "US", SquadronId = vfa.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at, SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = fuelNm,
        };
        for (int i = 0; i < count; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            vfa.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        return flight;
    }

    // The KC-10 of the 9th ARS holding at `at` with `load` to give.
    private static Flight Tanker(CampaignSim sim, GeoPoint at, double load)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "9th ARS Detachment", SideId = "blue", BaseId = "atsugi" };
        var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = Kc10, Status = AirframeStatus.Airborne };
        squadron.Airframes.Add(airframe);
        sim.State.Squadrons.Add(squadron);
        AircraftSpec spec = sim.Catalog.Aircraft(Kc10);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Shell 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = Kc10, LoadoutName = "Default",
            Position = at, SpeedKnots = spec.CruiseKnots, FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm, TankerFuelT = load,
        };
        flight.Airframes.Add(airframe);
        sim.State.Flights.Add(flight);
        return flight;
    }

    // A played battle where the first of `flights` is, left as the game leaves it (BattleExit.Leave): each aircraft read at `share`
    // of its fuel at `left`, gone home at bingo there (FlightLeft.Clear), or still in the battle at its end, not at bingo.
    private static void Leave(CampaignSim sim, Flight[] flights, double share, GeoPoint left, bool atBingo)
    {
        var engagement = new Engagement { Id = sim.State.NextId(), Point = flights[0].Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.AddRange(flights);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<string> tags = plan.Units.Where(u => flights.Contains(u.Flight)).Select(u => u.Tag).ToList();
        BattleExit.Leave(sim, plan, new BattleExit.Readback
        {
            Hours = 1.5,
            Alive = atBingo ? new Dictionary<string, GeoPoint>() : tags.ToDictionary(t => t, t => left),
            OutOfBattle = atBingo ? new HashSet<string>(tags) : new HashSet<string>(),
            Flights = tags.ToDictionary(t => t, t => new FlightExit
            {
                Reason = atBingo ? BattleFuel.BingoReason : null, FuelShare = share, LastPosition = left, Left = atBingo ? FlightLeft.Clear : FlightLeft.Stayed,
            }),
        });
    }

    // A played battle at FarOut (30°N 150°E, some 620 nm from Atsugi, no field of ours within 600 nm) for `flights`, each aircraft
    // read at `nm` of fuel with no position (nothing flown home to count), gone home at bingo; `shotDown` of the first flight's lost.
    private static readonly GeoPoint FarOut = new GeoPoint(30.0, 150.0);

    private static void ShortOfFuel(CampaignSim sim, double nm, int shotDown, params Flight[] flights)
    {
        var engagement = new Engagement { Id = sim.State.NextId(), Point = FarOut, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.AddRange(flights);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> ours = plan.Units.Where(u => flights.Contains(u.Flight)).ToList();
        var destroyed = new HashSet<string>(ours.Where(u => u.Flight == flights[0]).Take(shotDown).Select(u => u.Tag));
        sim.Battles.Apply(plan, destroyed, 1, flights: ours.ToDictionary(u => u.Tag,
            u => new FlightExit { Reason = BattleFuel.BingoReason, FuelShare = nm / u.Flight.MaxFuelNm, Left = FlightLeft.Clear }));
    }

    // Minute by minute for up to `hours`: those of `flights` that landed, none lost to fuel ("ran out of fuel").
    private static bool AllLand(CampaignSim sim, int hours, params Flight[] flights)
    {
        for (int i = 0; i < hours * 60 && flights.Any(f => sim.State.Flights.Contains(f)); i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
        }
        return flights.All(f => sim.State.Feed.Any(m => m.Text.StartsWith($"{f.Name} landed at")) && !sim.State.Feed.Any(m => m.Text.StartsWith($"{f.Name} ran out of fuel")));
    }

    private static string Lost(CampaignSim sim) => string.Join(" | ", sim.State.Feed.Where(m => m.Text.Contains("was lost")).Select(m => m.Text));

    // Cases 1 and 2:8 F/A-18As in one flight, then 4, in with 69 % (1,035 nm), the battle 450 nm south of Atsugi, pulled back
    // to 240 nm and read there with 27 % (405 nm, short of the 450 nm and reserve from where the battle began). At bingo there
    // (the way flown home already counted then) or still in the battle as it ended, not at bingo (lost until now): the 210 nm
    // flown home counted, home at bingo with 615 nm, all of them land at Atsugi.
    public static void FlightsPulledBackInABattleComeHome()
    {
        foreach (int count in new[] { 8, 4 })
            foreach (bool atBingo in new[] { true, false })
            {
                CampaignSim sim = Sim();
                GeoPoint atsugi = Atsugi(sim);
                Flight eagle = Hornets(sim, "Eagle 1", GeoPoint.Offset(atsugi, 180, 450), count, 0.69 * 1500);
                Leave(sim, new[] { eagle }, 0.27, GeoPoint.Offset(atsugi, 180, 240), atBingo);
                string what = $"{count} F/A-18As, {(atBingo ? "at bingo" : "pulled back, not at bingo")}";
                Assert.True(sim.State.Flights.Contains(eagle) && eagle.Returning && eagle.LandingBaseId == "atsugi" && eagle.ReturnReason == BattleFuel.BingoReason
                            && Math.Abs(eagle.FuelNm - 615) < 1,
                            $"{what}: home to Atsugi at bingo with 615 nm ({eagle.LandingBaseId}, {eagle.ReturnReason}, {eagle.FuelNm:0} nm): {Lost(sim)}");
                Assert.True(AllLand(sim, 3, eagle) && sim.State.Squadrons.First(s => s.Name == "VFA-192").Airframes.Count == count,
                            $"{what}: landed at Atsugi, all kept: {Lost(sim)}");
            }
    }

    // Credited only to fly home on, never for its mission: a flight on its way out, pulled back as above, goes home; one whose
    // reading covers its way home from where the battle began flies on with it, nothing added.
    public static void TheWayFlownHomeIsOnlyForGoingHome()
    {
        CampaignSim sim = Sim();
        GeoPoint atsugi = Atsugi(sim);
        Flight eagle = Hornets(sim, "Eagle 1", GeoPoint.Offset(atsugi, 180, 450), 4, 0.69 * 1500);
        Assert.True(sim.Missions.Course(eagle, GeoPoint.Offset(atsugi, 180, 700), append: false) == null, "(a course south)");
        Leave(sim, new[] { eagle }, 0.27, GeoPoint.Offset(atsugi, 180, 240), atBingo: false);
        Assert.True(sim.State.Flights.Contains(eagle) && eagle.Returning && eagle.LandingBaseId == "atsugi" && Math.Abs(eagle.FuelNm - 615) < 1 && eagle.Mission == null
                    && eagle.Route.Count == 1 && GeoPoint.DistanceNm(eagle.Route[0].Point, atsugi) < 0.1,
                    $"its course south given up, home with 615 nm ({eagle.Returning}, {eagle.LandingBaseId}, {eagle.FuelNm:0} nm): {Lost(sim)}");

        sim = Sim();
        atsugi = Atsugi(sim);
        eagle = Hornets(sim, "Eagle 1", GeoPoint.Offset(atsugi, 180, 450), 4, 0.69 * 1500);
        Assert.True(sim.Missions.Course(eagle, GeoPoint.Offset(atsugi, 180, 700), append: false) == null, "(a course south)");
        Leave(sim, new[] { eagle }, 0.45, GeoPoint.Offset(atsugi, 180, 240), atBingo: false);
        Assert.True(!eagle.Returning && Math.Abs(eagle.FuelNm - 675) < 1e-6 && eagle.Route.Count > 0,
                    $"675 nm covers its way home from 450 nm: on its course, the reading as it is ({eagle.Returning}, {eagle.FuelNm:0} nm)");
    }

    // Case 3:4 F/A-18As refuelled by the KC-10 on the way out (in with 87 %), read at 300 nm from Atsugi with 30 % (450 nm), the
    // KC-10 holding with 74 t: the 150 nm flown home counted, they go home on their own with 600 nm, the KC-10 not needed.
    public static void ARefuelledFlightPulledBackComesHome()
    {
        foreach (bool atBingo in new[] { true, false })
        {
            CampaignSim sim = Sim();
            GeoPoint atsugi = Atsugi(sim);
            Flight kc10 = Tanker(sim, GeoPoint.Offset(atsugi, 180, 300), 74);
            Flight viper = Hornets(sim, "Viper 1", GeoPoint.Offset(atsugi, 180, 450), 4, 0.87 * 1500);
            Leave(sim, new[] { viper }, 0.30, GeoPoint.Offset(atsugi, 180, 300), atBingo);
            Assert.True(viper.Returning && viper.LandingBaseId == "atsugi" && Math.Abs(viper.FuelNm - 600) < 1 && kc10.Mission == null && Math.Abs(kc10.TankerFuelT - 74) < 1e-6,
                        $"{(atBingo ? "at bingo" : "not at bingo")}: home with 600 nm, the KC-10 not sent ({viper.FuelNm:0} nm, KC-10 {kc10.Mission?.Kind})");
            Assert.True(AllLand(sim, 3, viper), $"landed: {Lost(sim)}");
        }
    }

    // One KC-10 holding 150 nm towards home and two flights of four short of fuel for any field after one battle (300 nm each, no
    // field within 600): it flies to the first and takes the second after it (told), refuels both in turn, and both land. With load
    // for the first only (21 t: a flight of four takes some 20 t there), the second is lost.
    public static void OneTankerRefuelsEveryShortFlightOfABattle()
    {
        foreach (double load in new[] { 74.0, 21.0 })
        {
            CampaignSim sim = Sim();
            double home = GeoPoint.BearingDeg(FarOut, Atsugi(sim));
            Flight kc10 = Tanker(sim, GeoPoint.Offset(FarOut, home, 150), load);
            Flight ripper1 = Hornets(sim, "Ripper 1", FarOut, 4, 1000), ripper2 = Hornets(sim, "Ripper 2", GeoPoint.Offset(FarOut, 0, 2), 4, 1000);
            ShortOfFuel(sim, 300, 0, ripper1, ripper2);
            if (load < 30)
            {
                // ((Never lost to fuel on the map) The second home alone.)
                Assert.True(sim.State.Flights.Contains(ripper1) && kc10.Mission?.TargetId == ripper1.Id && kc10.Mission.Then.Count == 0 && sim.State.Flights.Contains(ripper2)
                            && ripper2.Returning && !sim.State.Feed.Any(m => m.Text.Contains("ran out of fuel")),
                            $"21 t: the first refuelled, the second home alone ({kc10.Mission?.Then.Count}): {Lost(sim)}");
                Assert.True(AllLand(sim, 4, ripper1), $"the first lands: {Lost(sim)}");
                continue;
            }
            Assert.True(sim.State.Flights.Contains(ripper1) && sim.State.Flights.Contains(ripper2) && kc10.Mission?.Kind == MissionKind.Refuel
                        && kc10.Mission.TargetId == ripper1.Id && kc10.Mission.Then.SequenceEqual(new[] { ripper2.Id })
                        && sim.State.Feed.Any(m => m.Text == "Ripper 2 is short of fuel for any field after the battle: Shell 1 refuels it after Ripper 1."),
                        $"74 t: both kept, the second after the first ({kc10.Mission?.Kind}, then {kc10.Mission?.Then.Count}): {Lost(sim)}");
            Assert.True(sim.Missions.Describe(kc10) == "flying to refuel Ripper 1, then Ripper 2", $"its mission: {sim.Missions.Describe(kc10)}");
            Assert.True(AllLand(sim, 4, ripper1, ripper2) && sim.State.Feed.Any(m => m.Text.StartsWith("Shell 1 has refuelled Ripper 1:") && m.Text.Contains("Shell 1 on to Ripper 2"))
                        && sim.State.Feed.Any(m => m.Text.StartsWith("Shell 1 has refuelled Ripper 2:")),
                        $"both refuelled in turn and landed: {Lost(sim)} | {string.Join(" | ", sim.State.Feed.Where(m => m.Text.StartsWith("Shell 1")).Select(m => m.Text))}");
        }
    }

    // A flight whose fuel only just covers its way to its field lands there, not lost on arriving (it was charged the rest of the
    // step holding over the field first): one going home 300 nm out with 300 nm, and one a battle left 1 nm more than its way home
    // (no reserve: sent home on the way alone).
    public static void AFlightWithJustTheFuelForItsFieldLands()
    {
        CampaignSim sim = Sim();
        GeoPoint atsugi = Atsugi(sim);
        Flight eagle = Hornets(sim, "Eagle 1", GeoPoint.Offset(atsugi, 135, 300), 2, 0);
        eagle.FuelNm = GeoPoint.DistanceNm(eagle.Position, atsugi);
        sim.Air.ReturnToBase(eagle, BattleFuel.BingoReason, "atsugi");
        Assert.True(AllLand(sim, 2, eagle), $"the way exactly: landed ({eagle.FuelNm:0.0} nm left): {Lost(sim)}");

        sim = Sim();
        atsugi = Atsugi(sim);
        eagle = Hornets(sim, "Eagle 1", GeoPoint.Offset(atsugi, 135, 300), 2, 1000);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = eagle.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.Add(eagle);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        double way = GeoPoint.DistanceNm(eagle.Position, atsugi);
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: plan.Units.Where(u => u.Flight == eagle)
            .ToDictionary(u => u.Tag, u => new FlightExit { FuelShare = (way + 1) / 1500 }));
        Assert.True(eagle.Returning && eagle.LandingBaseId == "atsugi" && Math.Abs(eagle.FuelNm - way - 1) < 1e-6, $"sent home on the way alone ({eagle.FuelNm:0.0} nm)");
        Assert.True(AllLand(sim, 2, eagle), $"1 nm to spare: landed: {Lost(sim)}");
    }

    // ((Aircraft no longer run out of fuel on the campaign map; they always reach a base when they return) None lost
    // to fuel after a battle any more (it was an alert, counted on the battle's line): a flight of four with no field nor tanker in reach
    // goes home and lands, nothing to fuel on the battle's line; one shot down, the line counts that one alone.
    public static void AircraftLostToFuelAfterABattleAreAnAlertAndCounted()
    {
        CampaignSim sim = Sim();
        Flight ripper = Hornets(sim, "Ripper 1", FarOut, 4, 1000);
        ShortOfFuel(sim, 300, 0, ripper);
        Assert.True(sim.State.Flights.Contains(ripper) && ripper.Returning && !sim.State.Feed.Any(m => m.Text.Contains("ran out of fuel") || m.Text.Contains("out of fuel after the battle")),
                    $"home alone, nothing lost: {Lost(sim)}");
        Assert.True(AllLand(sim, 4, ripper), $"it lands: {Lost(sim)}");

        sim = Sim();
        ripper = Hornets(sim, "Ripper 1", FarOut, 4, 1000);
        ShortOfFuel(sim, 300, 1, ripper);
        Assert.True(sim.State.Feed.Any(m => m.Text.StartsWith("Battle ") && m.Text.Contains("and 1 aircraft lost") && !m.Text.Contains("out of fuel")),
                    $"one shot down, none to fuel: {string.Join(" | ", sim.State.Feed.Where(m => m.Text.StartsWith("Battle ")).Select(m => m.Text))}");
    }

    // The Guide says what becomes of a flight short of fuel after a battle: never lost to fuel on the map, it flies to the
    // nearest field of ours and is based there. (Removed with the rule: the alert and the battle's line for aircraft lost to fuel after a
    // battle, and a tanker's round to save them; the way flown home of one pulled back before bingo was cut in the rewrite as detail.)
    public static void TheGuideSaysWhatBecomesOfThem()
    {
        string guide = GuideText.Code();
        Assert.True(guide.Contains("Aircraft are never lost to fuel on the campaign map") && guide.Contains("flies to the nearest field of yours, based there once it lands"),
                    "never lost to fuel; diverted");
        Assert.True(!guide.Contains("One of yours lost so is an alert") && !guide.Contains("out of fuel after the battle"), "no losses to fuel after a battle");
    }
}
