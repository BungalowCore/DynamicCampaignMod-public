using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The flight panel's logic (Sim/FlightDetails): bingo projected along its course and past it as the simulation
// will fly it, the states with no figure, the weapons left, and Land at: direct on the fuel it has with its reserve kept, the list's order, and the order for each kind of flight.
internal static class FlightDetailsTests
{
    private const string Eagle = "usaf_f-15c", Tomcat = "usn_f-14a";
    // (The fixture's fighters: 540 kn, its AirToAir 1,500 nm; 300 kn at 0.6 of its range holding: 500 nm an hour.)
    private const double Knots = 540, Full = 1500, Reserve = 120, Loiter = 500;

    private static CampaignSim Sim()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.AiSides.Clear();
        return sim;
    }

    private static GeoPoint At(CampaignSim sim, string id) => sim.State.Position(sim.State.Base(id));

    private static void Run(CampaignSim sim, double minutes, double each = 2)
    {
        for (double t = 0; t < minutes; t += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    // `count` of a field's Eagles in the air at `at`, of a squadron of `count` + `behind` at `home`.
    private static Flight Field(CampaignSim sim, string home, GeoPoint at, int count = 4, int behind = 2, double fuel = Full, string name = "Ram 2")
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "Test Sqn", SideId = "blue", BaseId = home };
        var flight = new Flight { Id = sim.State.NextId(), Name = name, SideId = "blue", SquadronId = squadron.Id, UnitIni = Eagle, LoadoutName = "AirToAir", Position = at, SpeedKnots = Knots, FuelNm = fuel, MaxFuelNm = Full };
        for (int i = 0; i < count + behind; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = Eagle, Status = i < count ? AirframeStatus.Airborne : AirframeStatus.Ready };
            squadron.Airframes.Add(airframe);
            if (i < count)
                flight.Airframes.Add(airframe);
        }
        flight.Weapons["aam"] = 4 * count;
        flight.AircraftAtTakeOff = count;
        sim.State.Squadrons.Add(squadron);
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Course(Flight flight, GeoPoint to) => flight.Route.Add(new RoutePoint { Point = to, IsWaypoint = true });

    // --- The deck ------------------------------------------------------------------------------------------------------------------------

    private static (CampaignSim Sim, TaskForce Group, Hull Hawk) Deck(GeoPoint? at = null)
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Weather.Sample = (p, utc) => default;
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = at ?? new GeoPoint(27.5, 125.0);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"));
    }

    private static Flight Launch(CampaignSim sim, Hull hawk, int count = 4)
    {
        PendingFlight pending = sim.Deck.Prepare(hawk, Tomcat, "AirToAir", count, "Tomcat 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed ({refused})");
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == "Tomcat 1"); i++)
            Run(sim, 4);
        return sim.State.Flights.Single(f => f.Name == "Tomcat 1");
    }

    // Her slots of a type opened (sent away, lost): her room for them.
    private static void Open(CampaignSim sim, Hull hull, int count) => CarrierWings.Take(sim.Catalog.Ship(hull.UnitIni), hull, Tomcat, count);

    // A second carrier in the same group, full.
    private static Hull Second(CampaignSim sim, TaskForce group)
    {
        var hull = new Hull { Id = 9001, Name = "Second", UnitIni = "usn_cv_kitty_hawk" };
        group.Ships.Add(hull);
        return hull;
    }

    // --- Bingo ---------------------------------------------------------------------------------------------------------------------------

    // Flying away from home the way back grows as the fuel goes: the projection halves what is left of its margin.
    public static void BingoIsProjectedAlongItsCourse()
    {
        CampaignSim sim = Sim();
        GeoPoint start = GeoPoint.Offset(At(sim, "atsugi"), 90, 100);
        Flight flight = Field(sim, "atsugi", start);
        Course(flight, GeoPoint.Offset(At(sim, "atsugi"), 90, 2000));
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        double expected = (Full - 100 - Reserve) / 2 / Knots;
        Assert.True(fuel.State == FlightDetails.FuelState.Bingo, $"a figure: {fuel.State}");
        Assert.InRange(fuel.Hours, expected * 0.97, expected * 1.03, "hours to bingo");
        Assert.True(fuel.Lead == $"Bingo in about {FlightDetails.BingoText(fuel.Hours)}" && fuel.Rest == " · then home to NAF Atsugi", $"its words: {fuel.Lead}{fuel.Rest}");
        Assert.InRange(fuel.Tick, (100 + Reserve) / Full - 0.01, (100 + Reserve) / Full + 0.01, "the tick: way home plus reserve");
        Assert.True(fuel.Under == $"Bingo: {100:N0} nm to NAF Atsugi, plus its reserve of {Reserve:N0} nm. The white tick is that fuel.", fuel.Under);
        Assert.True(fuel.Tip.Contains("or to a tanker of ours in reach"), $"the tooltip promises no home: {fuel.Tip}");
    }

    // Past the end of a course it holds, at its loiter burn, the way home no longer growing.
    public static void HoldingBurnsLoiter()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 200), fuel: 1000);
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        double expected = (1000 - 200 - Reserve) / Loiter;
        Assert.InRange(fuel.Hours, expected - 0.02, expected + 0.02, "holding");
        Assert.True(fuel.Rest == " · on station", $"on station: {fuel.Rest}");
    }

    // A combat air patrol keeps flying its legs (Missions.CarryFlight): at its flight burn, and the simulation turns it home about when the panel said.
    public static void AStationBurnsAsItFliesAndAgreesWithTheSimulation()
    {
        CampaignSim sim = Sim();
        GeoPoint station = GeoPoint.Offset(At(sim, "atsugi"), 90, 200);
        Flight flight = Field(sim, "atsugi", station, fuel: 1000);
        Assert.True(sim.Missions.Cap(flight, station) == null, "on patrol");
        Run(sim, 2);
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        double expected = (flight.FuelNm - 200 - Reserve) / Knots;
        Assert.InRange(fuel.Hours, expected * 0.9, expected * 1.1, "a round at its flight burn");
        DateTime started = sim.State.Now;
        for (int i = 0; i < 400 && !flight.Returning; i++)
            Run(sim, 2, 2);
        Assert.True(flight.Returning && flight.ReturnReason == "bingo fuel", "home at bingo");
        Assert.InRange((sim.State.Now - started).TotalHours, fuel.Hours - 0.25, fuel.Hours + 0.15, "the simulation against the panel");
    }

    // To a carrier the way home is to where she will be: she sails away from one holding.
    public static void ToACarrierTheWayIsToWhereSheWillBe()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        flight.HoldsOverCarrier = false;
        flight.Route.Clear();
        flight.Position = GeoPoint.Offset(group.Position, 180, 100);
        flight.FuelNm = 900;
        double still = new FlightDetails(sim).Fuel(flight).Hours;
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(group.Position, 0, 1200), IsWaypoint = true });
        FlightDetails.FuelReading sailing = new FlightDetails(sim).Fuel(flight);
        Assert.True(sailing.Hours < still - 0.05, $"she sails on: {sailing.Hours:0.00} against {still:0.00}");
        Assert.True(sailing.Under.Contains("to where she will be"), sailing.Under);
    }

    // A flight covering its own carrier stays over her as she sails: the way home doesn't grow.
    public static void ACoverFollowsItsGroup()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        Assert.True(sim.Missions.Cover(flight, group) == null, "covering");
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(group.Position, 0, 1200), IsWaypoint = true });
        flight.Route.Clear();
        flight.FuelNm = 900;
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        double reserve = AirOperations.ReserveNm(flight), speed = flight.SpeedKnots, expected = (900 - reserve) / speed;
        Assert.InRange(fuel.Hours, expected * 0.9, expected * 1.05, "over her all the way");
    }

    public static void GoingHomeHasNoFigure()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 300), fuel: 400);
        sim.Orders.ReturnToBase(flight);
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        string lands = TimeText.At(sim.State.Now.AddHours(300 / Knots), sim.State.Now);
        Assert.True(fuel.State == FlightDetails.FuelState.Returning && fuel.Tick < 0, "no tick");
        Assert.True(fuel.Lead == $"Lands about {lands}" && fuel.Under == "Going home, so no bingo figure.", $"{fuel.Lead} | {fuel.Under}");
    }

    // A course ending on a field within its fuel: IsBingo passes it, so no figure; one too long for its fuel has one.
    public static void ACoveredCourseOntoAFieldNeedsNoBingo()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "kadena"), 90, 300), fuel: 500);
        Course(flight, At(sim, "kadena"));
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        string lands = TimeText.At(sim.State.Now.AddHours(300 / Knots), sim.State.Now);
        Assert.True(fuel.State == FlightDetails.FuelState.EnoughToLand && fuel.Tick < 0 && fuel.Lead == $"Fuel enough to land at Kadena AB, {lands}", $"{fuel.State}: {fuel.Lead}");
        flight.FuelNm = 400;
        Assert.True(new FlightDetails(sim).Fuel(flight).State == FlightDetails.FuelState.BingoNow, "its reserve eaten: bingo");
    }

    public static void PastBingoSaysSo()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 500), fuel: 600);
        Course(flight, GeoPoint.Offset(At(sim, "atsugi"), 90, 1500));
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        Assert.True(fuel.State == FlightDetails.FuelState.BingoNow && fuel.Lead == "Bingo now" && fuel.Rest == " · turning home" && fuel.Tick > 0, $"{fuel.State}: {fuel.Lead}{fuel.Rest}");
    }

    public static void ARebaseSaysItsStops()
    {
        CampaignSim sim = Sim();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue"))
            sim.State.StockOf(b.id).JetFuelT = 5000;
        Flight flight = Field(sim, "misawa", At(sim, "misawa"));
        flight.Unarmed = true;
        flight.Rebase = new RebaseOrder { ToId = "wake" };
        flight.Rebase.Stops.Add("atsugi");
        flight.Route.Add(new RoutePoint { Point = At(sim, "atsugi"), IsWaypoint = true, Stop = true });
        Course(flight, At(sim, "wake"));
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        Assert.True(fuel.State == FlightDetails.FuelState.Rebasing && fuel.Tick < 0, $"{fuel.State}");
        Assert.True(fuel.Lead.StartsWith("Next stop Atsugi ") && fuel.Lead.Contains(" · Wake"), fuel.Lead);
        Assert.True(fuel.Under == "A rebase stops for fuel on its own, so no bingo figure.", fuel.Under);
    }

    public static void AFlightAtATankerHasNoFigure()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 300), fuel: 500);
        Flight tanker = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 400), name: "Shell 1");
        flight.BingoTankerId = tanker.Id;
        Course(flight, tanker.Position);
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        Assert.True(fuel.State == FlightDetails.FuelState.ToTanker && fuel.Lead == "Flying to Shell 1 to tank" && fuel.Tick < 0, $"{fuel.State}: {fuel.Lead}");
    }

    public static void BingoRoundsToFiveMinutes()
    {
        Assert.True(FlightDetails.BingoText(55 / 60.0) == "55 min", FlightDetails.BingoText(55 / 60.0));
        Assert.True(FlightDetails.BingoText(53.2 / 60) == "55 min" && FlightDetails.BingoText(1 / 60.0) == "5 min", "rounded, at least 5");
        Assert.True(FlightDetails.BingoText(200 / 60.0) == "3 h 20" && FlightDetails.BingoText(245 / 60.0) == "4 h 05" && FlightDetails.BingoText(2) == "2 h", FlightDetails.BingoText(245 / 60.0));
    }

    // --- Weapons -------------------------------------------------------------------------------------------------------------------------

    public static void WeaponsLeftAreTheWholeFlightsAgainstItsLoadout()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        flight.Weapons["aam"] = 6;
        FlightDetails.Reading read = new FlightDetails(sim).Read(flight);
        Assert.True(read.Weapons.Count == 1 && read.Weapons[0].Count == "6 / 16" && !read.Weapons[0].Spent && read.WeaponsNote == "of what it took off with", $"{read.Weapons[0].Count}");
        flight.Weapons["aam"] = 0;
        read = new FlightDetails(sim).Read(flight);
        Assert.True(read.Weapons[0].Count == "0 / 16" && read.Weapons[0].Spent, "spent: greyed");
        // (Rearmed from a deck in a battle: a store of no loadout of its, not "2 / 0".)
        flight.Weapons["bomb"] = 2;
        read = new FlightDetails(sim).Read(flight);
        Assert.True(read.Weapons.Single(w => w.Key == "bomb").Count == "2" && !read.Weapons.Single(w => w.Key == "bomb").Spent, "what it has, no full load");
        flight.Unarmed = true;
        read = new FlightDetails(sim).Read(flight);
        Assert.True(read.Weapons.Count == 0 && read.WeaponsLine == "Unarmed: it sees nothing and is never met until it lands." && read.WeaponsNote == "", "unarmed: the one line, not 0 / 16");
    }

    // --- Land at -------------------------------------------------------------------------------------------------------------------------

    public static void ReachIsTheBingoTest()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        double nm = GeoPoint.DistanceNm(flight.Position, At(sim, "misawa"));
        flight.FuelNm = nm + Reserve + 1;
        Assert.True(new FlightDetails(sim).Choices(flight).Single(c => c.Key == "misawa").Reaches, "way + reserve within its fuel");
        flight.FuelNm = nm + Reserve - 1;
        FlightDetails.LandChoice short_ = new FlightDetails(sim).Choices(flight).Single(c => c.Key == "misawa");
        Assert.True(!short_.Reaches && short_.Way == FlightDetails.BeyondFuel && short_.Arrives == "—" && short_.There != null, $"beyond: {short_.Way}");
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == $"Misawa AB: {FlightDetails.BeyondFuel}.", "refused as it is given");
        flight.FuelNm = Reserve - 1;
        Assert.True(new FlightDetails(sim).Choices(flight).All(c => !c.Reaches), "below 8 % nothing is in reach");
    }

    public static void TheListIsInReachFirstEachNearestFirst()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"), fuel: 700);
        var list = new FlightDetails(sim).Choices(flight);
        int firstGrey = list.FindIndex(c => !c.Reaches);
        Assert.True(firstGrey > 0 && list.Skip(firstGrey).All(c => !c.Reaches), $"in reach on top ({firstGrey} of {list.Count})");
        for (int i = 1; i < list.Count; i++)
            if (list[i].Reaches == list[i - 1].Reaches)
                Assert.True(list[i].Nm >= list[i - 1].Nm, $"nearest first: {list[i - 1].Name}, {list[i].Name}");
        Assert.True(list.All(c => c.Field != null) && list.Where(c => c.Reaches).All(c => c.Way == FlightDetails.Direct && c.Arrives.EndsWith("Z") && new[] { Rebases.Good, Rebases.Low, Rebases.None }.Contains(c.There)), "direct, its time, its stocks");
    }

    public static void AClosedFieldIsGreyedWithItsReason()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        sim.Weather.Sample = (p, utc) => new WeatherSample { Typhoon = true };
        FlightDetails.LandChoice closed = new FlightDetails(sim).Choices(flight).Single(c => c.Key == "misawa");
        Assert.True(!closed.Reaches && closed.Way == FlightDetails.ClosedWay && closed.Tip.Contains("is closed by"), $"{closed.Way}: {closed.Tip}");
    }

    public static void TheWayWarnsOfAnEnemyAirfield()
    {
        CampaignSim sim = Sim();
        BaseDefinition enemy = sim.State.Definition.bases.First(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red");
        Flight flight = Field(sim, "atsugi", sim.State.Position(enemy));
        FlightDetails.LandChoice warned = new FlightDetails(sim).Choices(flight).First(c => c.Reaches);
        Assert.True(warned.Warned && warned.Way == "direct · enemy air seen near" && warned.Tip.Contains(enemy.name), $"{warned.Way}: {warned.Tip}");
    }

    public static void AFieldFlightOnAMissionGoesAtOnceAndJoinsTheField()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 0, 100));
        Assert.True(sim.Missions.Cap(flight, flight.Position) == null, "on patrol");
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Assert.True(flight.Mission == null && !flight.Returning && flight.Route.Count == 1 && GeoPoint.DistanceNm(flight.Route[0].Point, At(sim, "misawa")) < 0.1, "at once, its mission over");
        Assert.True(new FlightDetails(sim).Fuel(flight).State == FlightDetails.FuelState.EnoughToLand, "no bingo on the way");
        Run(sim, 60);
        Assert.True(!sim.State.Flights.Contains(flight), "landed");
        Assert.True(sim.State.Squadrons.Sum(s => s.BaseId == "misawa" ? s.Airframes.Count(a => a.UnitIni == Eagle) : 0) >= 4, "the four at Misawa");
        Assert.True(sim.State.Squadrons.Where(s => s.Name == "Test Sqn" && s.BaseId == "atsugi").Sum(s => s.Airframes.Count) == 2, "the rest of the squadron stays");
    }

    // Sent with just its reserve over, the order sticks: no bingo turns it elsewhere on the way.
    public static void TheOrderSticksOnItsLastFuel()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "misawa"), 180, 200));
        flight.FuelNm = 200 + Reserve + 1;
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Run(sim, 20);
        Assert.True(!flight.Returning && sim.State.Flights.Contains(flight), "on its way, not turned for home");
        Run(sim, 20);
        Assert.True(!sim.State.Flights.Contains(flight) && sim.State.Squadrons.Sum(s => s.BaseId == "misawa" ? s.Airframes.Count(a => a.UnitIni == Eagle) : 0) >= 4, "landed where it was sent");
    }

    private static (CampaignSim Sim, Flight Flight, BaseDefinition Target, double Way) Striker(double fuelShare)
    {
        CampaignSim sim = Sim();
        BaseDefinition target = sim.State.Definition.bases.First(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red");
        GeoPoint home = At(sim, "atsugi"), over = sim.State.Position(target);
        double way = GeoPoint.DistanceNm(home, over);
        Flight flight = Field(sim, "atsugi", home, fuel: way * fuelShare);
        flight.MaxFuelNm = way * 4;
        flight.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = target.id, Point = over };
        Course(flight, over);
        return (sim, flight, target, way);
    }

    // A strike goes home at the strike (BaseStrikes): home before bingo, no figure, the white tick still on the bar.
    public static void AStrikeWithFuelToSpareHasNoFigure()
    {
        var (sim, flight, target, way) = Striker(3);
        FlightDetails details = new FlightDetails(sim);
        FlightDetails.FuelReading fuel = details.Fuel(flight);
        Assert.True(fuel.State == FlightDetails.FuelState.StrikeAndHome && fuel.Lead == "Fuel enough for the strike and home" && fuel.Rest == "", $"{fuel.State}: {fuel.Lead}{fuel.Rest}");
        Assert.True(fuel.Tick >= 0, "the white tick stays");
        FlightDetails.Reading read = details.Read(flight);
        string Line(string key) => read.Lines.SingleOrDefault(l => l.Key == key)?.Value;
        Assert.True(Line("status") == "En route to its target" && read.Lines.Single(l => l.Key == "eta").Label == "Over target" && Line("eta").EndsWith($"· {way:N0} nm"), Line("eta"));
        Assert.True(Line("home") == $"about {TimeText.At(sim.State.Now.AddHours(2 * way / Knots), sim.State.Now)}, after the strike", Line("home"));
        Assert.True(read.Header.StartsWith($"Strike on {target.name}"), read.Header);
        // (Its course not plotted yet: to its target, the same.)
        flight.Route.Clear();
        Assert.True(details.Fuel(flight).State == FlightDetails.FuelState.StrikeAndHome, "no course yet");
    }

    // Short of fuel for the strike and home: at bingo on its way there.
    public static void AStrikeShortOfFuelStillShowsBingo()
    {
        var (sim, flight, target, way) = Striker(1.5);
        FlightDetails.FuelReading fuel = new FlightDetails(sim).Fuel(flight);
        double reserve = AirOperations.ReserveNm(flight), expected = (way * 1.5 - reserve) / 2 / Knots;
        Assert.True(fuel.State == FlightDetails.FuelState.Bingo && fuel.Lead.StartsWith("Bingo in about ") && fuel.Rest == " · then home to NAF Atsugi", $"{fuel.State}: {fuel.Lead}{fuel.Rest}");
        Assert.InRange(fuel.Hours, expected * 0.97, expected * 1.03, "bingo on its way to the target");
        flight.Route.Clear();
        Assert.True(new FlightDetails(sim).Fuel(flight).State == FlightDetails.FuelState.Bingo, "no course yet: to its target, the same");
    }

    // A field within 20 nm of her: Land at names the field, a course there would land aboard (Orders.SetCourse's snap). It stays hers until it lands.
    public static void ADeckFlightGoesAshoreEvenBesideHer()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        int aloft = CarrierWings.AloftOf(sim.State, hawk);
        group.Position = GeoPoint.Offset(At(sim, "atsugi"), 90, 15);
        flight.Position = GeoPoint.Offset(At(sim, "atsugi"), 0, 60);
        FlightDetails details = new FlightDetails(sim);
        Assert.True(details.Land(flight, "atsugi") == null, "ordered");
        Assert.True(!flight.Returning && flight.LandingBaseId == "atsugi" && flight.CarrierHullId == hawk.Id && GeoPoint.DistanceNm(flight.Route[0].Point, At(sim, "atsugi")) < 0.1, "to the field, hers still");
        Assert.True(sim.Air.DestinationOf(flight).BaseId == "atsugi", "bingo counts the field");
        Assert.True(CarrierWings.AloftOf(sim.State, hawk) == aloft, "aloft from her until it lands");
        Run(sim, 20);
        Assert.True(!sim.State.Flights.Contains(flight), "landed");
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == "atsugi" && s.Airframes.Count(a => a.UnitIni == Tomcat) == 4), "joined the field");
        Assert.True(!StateInvariants.Check(sim.State).Any(), string.Join("; ", StateInvariants.Check(sim.State)));
    }

    // The hull named, not the first in the group that takes it (Orders.OntoDeck); hers at once, disarmed, the weapons back in the other's magazine.
    public static void ADeckFlightGoesAboardTheCarrierNamed()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        Hull first = hawk, second = Second(sim, group);
        Open(sim, second, 4);
        FlightDetails details = new FlightDetails(sim);
        var list = details.Choices(flight);
        Assert.True(!list.Any(c => c.Carrier == first), "not its own carrier");
        FlightDetails.LandChoice her = list.Single(c => c.Carrier == second);
        Assert.True(her.Reaches && her.Way == Rebases.SteerForHer && her.There == $"room 4 {sim.Catalog.DisplayName(Tomcat)}", $"{her.Way}, {her.There}");
        Assert.True(details.Land(flight, her.Key) == null, "ordered");
        Assert.True(flight.CarrierHullId == second.Id && flight.Unarmed && flight.Weapons.Values.All(n => n == 0) && flight.Returning, "hers, disarmed, coming home to her");
    }

    public static void AFieldFlightGoesAboardTheSecondCarrierOfAGroup()
    {
        var (sim, group, hawk) = Deck();
        Hull second = Second(sim, group);
        Open(sim, hawk, 4);
        Open(sim, second, 4);
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(group.Position, 90, 100));
        flight.UnitIni = Tomcat;
        foreach (Airframe a in flight.Airframes)
            a.UnitIni = Tomcat;
        FlightDetails details = new FlightDetails(sim);
        Assert.True(details.Land(flight, Rebases.CarrierKey(second)) == null, "ordered");
        Assert.True(flight.CarrierHullId == second.Id && flight.SquadronId == 0, "the hull named, not her first");
    }

    public static void ACarrierIsGreyedWithItsReason()
    {
        var (sim, group, hawk) = Deck();
        Flight eagle = Field(sim, "atsugi", GeoPoint.Offset(group.Position, 90, 100));
        FlightDetails.LandChoice notHers = new FlightDetails(sim).Choices(eagle).Single(c => c.Carrier == hawk);
        Assert.True(!notHers.Reaches && notHers.Way == Rebases.NotHerType && notHers.There == "—", $"{notHers.Way}");
        Flight tomcat = Field(sim, "atsugi", GeoPoint.Offset(group.Position, 90, 100), name: "Tom 1");
        tomcat.UnitIni = Tomcat;
        FlightDetails.LandChoice full = new FlightDetails(sim).Choices(tomcat).Single(c => c.Carrier == hawk);
        Assert.True(!full.Reaches && full.Way == Rebases.NoRoom, $"{full.Way}");
        Open(sim, hawk, 2);
        FlightDetails.LandChoice two = new FlightDetails(sim).Choices(tomcat).Single(c => c.Carrier == hawk);
        Assert.True(!two.Reaches && two.Way == Rebases.NoRoom && two.There == $"room 2 {sim.Catalog.DisplayName(Tomcat)}", "room for the whole flight");
    }

    // Measured to where it meets her, as the course onto her is flown.
    public static void TheWayToACarrierIsToWhereItMeetsHer()
    {
        var (sim, group, hawk) = Deck();
        Open(sim, hawk, 4);
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(group.Position, 180, 300));
        flight.UnitIni = Tomcat;
        double still = new FlightDetails(sim).Choices(flight).Single(c => c.Carrier == hawk).Nm;
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(group.Position, 0, 1200), IsWaypoint = true });
        double sailing = new FlightDetails(sim).Choices(flight).Single(c => c.Carrier == hawk).Nm;
        Assert.True(sailing > still + 20, $"further than she is now: {sailing:0} against {still:0}");
    }

    public static void AFlightGoingHomeCanStillBeSentElsewhere()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "misawa"), 180, 80));
        sim.Orders.ReturnToBase(flight);
        Assert.True(flight.Returning, "going home");
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Assert.True(!flight.Returning && GeoPoint.DistanceNm(flight.Route[0].Point, At(sim, "misawa")) < 0.1, "its course changed");
        Run(sim, 20);
        Assert.True(!sim.State.Flights.Contains(flight) && sim.State.Squadrons.Sum(s => s.BaseId == "misawa" ? s.Airframes.Count(a => a.UnitIni == Eagle) : 0) >= 4, "landed at Misawa");
    }

    // A rebase ended, on a stop-over too: it goes on unarmed and lands where it is sent.
    public static void AnUnarmedRebaseCanBeSentToAField()
    {
        CampaignSim sim = Sim();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue"))
            sim.State.StockOf(b.id).JetFuelT = 5000;
        Flight flight = Field(sim, "misawa", GeoPoint.Offset(At(sim, "atsugi"), 0, 60));
        flight.Unarmed = true;
        foreach (string w in flight.Weapons.Keys.ToList())
            flight.Weapons[w] = 0;
        flight.Rebase = new RebaseOrder { ToId = "wake", AtStopId = "atsugi", OffAt = sim.State.Now.AddHours(1) };
        Course(flight, At(sim, "wake"));
        Assert.True(new FlightDetails(sim).Land(flight, "atsugi") == null, "ordered");
        Assert.True(flight.Rebase == null && flight.Unarmed, "its rebase over, still unarmed");
        Run(sim, 20);
        Assert.True(!sim.State.Flights.Contains(flight) && sim.State.Squadrons.Sum(s => s.BaseId == "atsugi" ? s.Airframes.Count(a => a.UnitIni == Eagle) : 0) >= 4, "landed where it was sent");
    }

    // Flying to a tanker at bingo, or turned to meet one: off, and the landing is not held up by it (AirOperations.Arrive).
    public static void AFlightWaitingOnATankerIsLetGo()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "misawa"), 180, 40), fuel: 300);
        Flight tanker = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "misawa"), 180, 400), name: "Shell 1");
        flight.BingoTankerId = tanker.Id;
        flight.BingoRoute.Add(new RoutePoint { Point = tanker.Position, IsWaypoint = true });
        Course(flight, tanker.Position);
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Assert.True(flight.BingoTankerId == 0 && flight.BingoRoute.Count == 0, "the detour off");
        Run(sim, 10);
        Assert.True(!sim.State.Flights.Contains(flight), "landed, not held over the field");

        Flight meeting = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "misawa"), 180, 40), fuel: 300, name: "Ram 3");
        meeting.MeetingTankerId = tanker.Id;
        meeting.MeetingAt = null;
        meeting.MeetingRoute.Add(new RoutePoint { Point = tanker.Position, IsWaypoint = true });
        Assert.True(new FlightDetails(sim).Land(meeting, "misawa") == null, "ordered");
        Assert.True(meeting.MeetingTankerId == 0 && meeting.Route.Count == 1 && GeoPoint.DistanceNm(meeting.Route[0].Point, At(sim, "misawa")) < 0.1, "the meeting off, its course kept");
    }

    public static void AnAirliftAndADetachmentAreRefused()
    {
        CampaignSim sim = Sim();
        Flight lift = Field(sim, "atsugi", At(sim, "atsugi"));
        lift.Airlift = new AirliftLoad();
        FlightDetails details = new FlightDetails(sim);
        Assert.True(details.LandAtRefused(lift) != null && details.Land(lift, "misawa") == details.LandAtRefused(lift), "an airlift");
        Assert.True(sim.State.Flights.Contains(lift) && lift.Route.Count == 0, "nothing changed");
        Flight transports = Field(sim, "atsugi", At(sim, "atsugi"), name: "Lift 2");
        sim.State.Squadron(transports.SquadronId).AirliftOf = "atsugi";
        Assert.True(details.LandAtRefused(transports) != null, "a depot's transports");
        Flight detachment = Field(sim, "atsugi", At(sim, "atsugi"), name: "Det 1");
        detachment.DetachedFromHullId = 501;
        Assert.True(details.LandAtRefused(detachment) != null, "her detachment ashore");
        Flight ashore = Field(sim, "atsugi", At(sim, "atsugi"), name: "Det 2");
        sim.State.Squadron(ashore.SquadronId).DetachedFromHullId = 501;
        Assert.True(details.LandAtRefused(ashore) != null, "one of a detachment's squadron");
    }

    public static void TheStatusLinesSayWhatItDoes()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 100));
        Course(flight, GeoPoint.Offset(At(sim, "atsugi"), 90, 400));
        FlightDetails.Reading read = new FlightDetails(sim).Read(flight);
        string Line(string key) => read.Lines.SingleOrDefault(l => l.Key == key)?.Value;
        Assert.True(read.Count == $"4 × {sim.Catalog.DisplayName(Eagle)}" && Line("status") == "En route" && Line("mission") == "None" && Line("loadout") == "AirToAir" && Line("from") == "NAF Atsugi", string.Join(" | ", read.Lines.Select(l => l.Value)));
        Assert.True(Line("speed") == "540 kn · course 090°" || Line("speed").StartsWith("540 kn · course 0"), Line("speed"));
        Assert.True(Line("eta").EndsWith("· 300 nm") && read.Lines.Single(l => l.Key == "eta").Label == "Arrives", Line("eta"));
        Assert.True(Line("home") == "NAF Atsugi · 100 nm", Line("home"));
        sim.Orders.ReturnToBase(flight);
        read = new FlightDetails(sim).Read(flight);
        Assert.True(Line("status").StartsWith("Returning to NAF Atsugi (") && read.Lines.Single(l => l.Key == "eta").Label == "Lands" && Line("home") == null && read.Header.StartsWith("Returning to NAF Atsugi"), read.Header);
    }

    // --- What could undo a Land at ------------------------------------------------------------------------------------------------------

    private const string Kc = "usaf_kc-10";

    private static CampaignSim TankerSim()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.tankers[Kc] = new TankerDefinition { fuelT = 90 });
        sim.State.AiSides.Clear();
        return sim;
    }

    private static Flight Tanker(CampaignSim sim, GeoPoint at, string name)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = name + " Detachment", SideId = "blue", BaseId = "atsugi" };
        var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = Kc, Status = AirframeStatus.Airborne };
        squadron.Airframes.Add(airframe);
        sim.State.Squadrons.Add(squadron);
        AircraftSpec spec = sim.Catalog.Aircraft(Kc);
        var flight = new Flight { Id = sim.State.NextId(), Name = name, SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = Kc, LoadoutName = "Default",
                                  Position = at, SpeedKnots = spec.CruiseKnots, FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm, TankerFuelT = 90 };
        flight.Airframes.Add(airframe);
        sim.State.Flights.Add(flight);
        return flight;
    }

    // A tanker ordered to it while it was on a mission (Missions.Refuel: MeetingStarted false) would turn it round to meet it once its mission is over. Off, told, the course kept.
    public static void ATankerOrderedToItIsOff()
    {
        CampaignSim sim = TankerSim();
        GeoPoint misawa = At(sim, "misawa");
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(misawa, 180, 300), fuel: 1300);
        Assert.True(sim.Missions.Cap(flight, flight.Position) == null, "on patrol");
        Flight tanker = Tanker(sim, GeoPoint.Offset(misawa, 180, 500), "Shell 1");
        Assert.True(sim.Missions.Refuel(tanker, flight) == null && tanker.Mission?.MeetingStarted == false, "a tanker on its way, the flight not turned");
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Assert.True(tanker.Mission == null && tanker.Route.Count == 0, "the tanker's order off");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("Shell 1: Ram 2 is sent to land, refuelling off; holding.")), "told");
        Run(sim, 2, 1);
        Assert.True(flight.MeetingTankerId == 0 && GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, misawa) < 0.1, $"still bound for the field ({flight.MeetingTankerId})");
        Assert.True(!new FlightDetails(sim).Read(flight).Lines.Single(l => l.Key == "status").Value.StartsWith("Turning to meet"), "not turned");
    }

    // On a round after a battle: on to the next of the round, this flight out of it.
    public static void ATankerOnARoundGoesOnToTheNext()
    {
        CampaignSim sim = TankerSim();
        GeoPoint misawa = At(sim, "misawa");
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(misawa, 180, 300), fuel: 1000);
        Flight other = Field(sim, "atsugi", GeoPoint.Offset(misawa, 180, 400), fuel: 600, name: "Ram 3");
        Flight third = Field(sim, "atsugi", GeoPoint.Offset(misawa, 180, 200), fuel: 600, name: "Ram 4");
        Flight tanker = Tanker(sim, GeoPoint.Offset(misawa, 180, 450), "Shell 1");
        tanker.Mission = new GroupMission { Kind = MissionKind.Refuel, TargetId = flight.Id, Point = flight.Position, MeetingStarted = true, AfterBattle = true };
        tanker.Mission.Then.Add(other.Id);
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Assert.True(tanker.Mission?.Kind == MissionKind.Refuel && tanker.Mission.TargetId == other.Id, "on to the next");
        // (Further down a tanker's round, it just leaves it.)
        tanker.Mission.Then.Add(third.Id);
        Assert.True(new FlightDetails(sim).Land(third, "misawa") == null && tanker.Mission.TargetId == other.Id && !tanker.Mission.Then.Contains(third.Id), "out of the round");
    }

    private static CampaignState Reloaded(CampaignSim sim, Func<string, string> edit = null)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 9, 29, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(edit == null ? saved : edit(saved), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        if (edit == null)
            Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        return loaded;
    }

    private static void Weather(CampaignSim sim, GeoPoint closedAround) =>
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, closedAround) < 60 ? new WeatherSample { Typhoon = true } : default;

    private static bool Ashore(CampaignState state, string field) => state.Squadrons.Any(s => s.BaseId == field && s.Airframes.Count(a => a.UnitIni == Tomcat) == 4);

    // Her deck closing after the order doesn't call back one sent to a field (WeatherEffects.CarrierFlight), nor does a load with it closed already (its _recalled isn't saved).
    public static void HerDeckClosingDoesNotCallItBack()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        flight.Position = GeoPoint.Offset(At(sim, "misawa"), 180, 100);
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        Weather(sim, group.Position);
        Run(sim, 2);
        Assert.True(!flight.Returning && flight.LandingBaseId == "misawa", "still bound for the field");
        // A load with her deck closed already.
        CampaignState loaded = Reloaded(sim);
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        resumed.AI.Memory("red").NextPlan = DateTime.MaxValue;
        Weather(resumed, group.Position);
        Flight again = loaded.Flights.Single(f => f.Name == "Tomcat 1");
        for (int i = 0; i < 40 && loaded.Flights.Contains(again); i++)
        {
            Assert.True(!again.Returning, "not called back after the load");
            loaded.PendingEngagement = null;
            resumed.Advance(loaded.Now.AddMinutes(2));
        }
        Assert.True(!loaded.Flights.Contains(again) && Ashore(loaded, "misawa"), "joined the field");
    }

    // With her within 5 nm of the field it lands at the field named, not aboard her (AirOperations.Arrive).
    public static void ItLandsAtTheFieldWithHerBesideIt()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        group.Position = GeoPoint.Offset(At(sim, "atsugi"), 90, 3);
        flight.Position = GeoPoint.Offset(At(sim, "atsugi"), 0, 60);
        Assert.True(new FlightDetails(sim).Land(flight, "atsugi") == null, "ordered");
        Run(sim, 20);
        Assert.True(!sim.State.Flights.Contains(flight) && Ashore(sim.State, "atsugi"), "joined the field");
    }

    // Her port order calling it home stays: the existing rule, told.
    public static void HerPortOrderStillCallsItHome()
    {
        var (sim, group, hawk) = Deck();
        Flight flight = Launch(sim, hawk);
        flight.Position = GeoPoint.Offset(At(sim, "misawa"), 180, 200);
        Assert.True(new FlightDetails(sim).Land(flight, "misawa") == null, "ordered");
        sim.Deck.PortOrdered(group);
        Assert.True(flight.Returning && flight.LandingBaseId == null, "called home");
    }

    // --- What it took off with ------------------------------------------------------------------------------------------------------------

    private static string Left(CampaignSim sim, Flight flight) => new FlightDetails(sim).Read(flight).Weapons.Single(w => w.Key == "aam").Count;

    public static void OneLostReadsAgainstWhatItTookOffWith()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        flight.Airframes.RemoveAt(0);
        flight.Weapons["aam"] = 12;
        Assert.True(Left(sim, flight) == "12 / 16", Left(sim, flight));
    }

    public static void TakingOffItIsRecorded()
    {
        CampaignSim sim = Sim();
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "Up Sqn", SideId = "blue", BaseId = "misawa" };
        for (int i = 0; i < 6; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Eagle, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(squadron);
        Assert.True(sim.Air.Prepare(squadron, Eagle, "AirToAir", 4, "Up 1", launchWhenReady: true, out string refused) != null, refused);
        Run(sim, 20);
        Assert.True(sim.State.Flights.Single(f => f.Name == "Up 1").AircraftAtTakeOff == 4, "a field's");
        var (deckSim, _, hawk) = Deck();
        Assert.True(Launch(deckSim, hawk).AircraftAtTakeOff == 4, "a deck's");
    }

    public static void ASplitTakesItsOwnShare()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        Flight part = sim.Air.SplitOff(flight, flight.Airframes.Take(1).ToList(), null);
        Assert.True(part.AircraftAtTakeOff == 1 && flight.AircraftAtTakeOff == 3 && Left(sim, part) == "4 / 4" && Left(sim, flight) == "12 / 12", $"{Left(sim, part)}, {Left(sim, flight)}");
        // With one lost first: the rest keep the loss.
        flight.Airframes.RemoveAt(0);
        flight.Weapons["aam"] = 8;
        Flight next = sim.Air.SplitOff(flight, flight.Airframes.Take(1).ToList(), null);
        Assert.True(next.AircraftAtTakeOff == 1 && flight.AircraftAtTakeOff == 2 && Left(sim, flight) == "4 / 8", $"{next.AircraftAtTakeOff}, {flight.AircraftAtTakeOff}, {Left(sim, flight)}");
    }

    public static void ItSurvivesASave()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        flight.Airframes.RemoveAt(0);
        flight.Weapons["aam"] = 12;
        CampaignState loaded = Reloaded(sim);
        Flight again = loaded.Flights.Single(f => f.Name == "Ram 2");
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(again.AircraftAtTakeOff == 4 && Left(resumed, again) == "12 / 16", Left(resumed, again));
    }

    // An older save has no such number: the loadout times the aircraft left, as before.
    public static void AnOlderSaveCountsTheAircraftLeft()
    {
        CampaignSim sim = Sim();
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi"));
        flight.Airframes.RemoveAt(0);
        flight.Weapons["aam"] = 12;
        CampaignState loaded = Reloaded(sim, saved => System.Text.RegularExpressions.Regex.Replace(saved, "\"AircraftAtTakeOff\":\\d+,?", ""));
        Flight again = loaded.Flights.Single(f => f.Name == "Ram 2");
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(again.AircraftAtTakeOff == 0 && Left(resumed, again) == "12 / 12", Left(resumed, again));
    }

    // --- Following ------------------------------------------------------------------------------------------------------------------------

    public static void TheMapFollowsAFlightUntilItIsGone()
    {
        CampaignSim sim = Sim();
        var follow = new MapFollow(sim.State);
        Flight flight = Field(sim, "atsugi", GeoPoint.Offset(At(sim, "atsugi"), 90, 100));
        Assert.True(follow.Start(flight) && follow.Following(flight), "following");
        Assert.True(follow.Where(out GeoPoint at) && GeoPoint.DistanceNm(at, flight.Position) < 0.01, "the map on it");
        follow.SelectionChanged(true, flight);
        follow.SelectionChanged(false, null);
        Assert.True(follow.Following(flight), "still, itself or nothing picked");
        sim.State.Flights.Remove(flight);
        Assert.True(!follow.Where(out _) && follow.Followed == null, "landed or lost: stopped");
        Assert.True(!follow.Start(flight), "gone: not followed");
    }

    public static void AnotherSelectionOrAnEnemyStopsIt()
    {
        CampaignSim sim = Sim();
        var follow = new MapFollow(sim.State);
        Flight flight = Field(sim, "atsugi", At(sim, "atsugi")), other = Field(sim, "atsugi", At(sim, "atsugi"), name: "Ram 3");
        follow.Start(flight);
        follow.SelectionChanged(true, other);
        Assert.True(follow.Followed == null, "something else picked");
        follow.Start(flight);
        follow.Stop();
        Assert.True(follow.Followed == null, "stopped");
        other.SideId = "red";
        Assert.True(!follow.Start(other) && follow.Followed == null, "ours only");
        TaskForce inPort = sim.State.TaskForces.First(t => !t.AtSea && t.SideId == "blue");
        Assert.True(!follow.Start(inPort), "a group in port: no");
        sim.Orders.Sortie(inPort);
        Assert.True(follow.Start(inPort) && follow.Where(out _), "a group at sea");
    }

    public static void TheFootersSayWhatComesOfIt()
    {
        var (sim, group, hawk) = Deck();
        Hull second = Second(sim, group);
        Open(sim, second, 4);
        Flight flight = Launch(sim, hawk);
        FlightDetails details = new FlightDetails(sim);
        var list = details.Choices(flight);
        FlightDetails.LandChoice field = list.First(c => c.Field != null && c.Reaches), aboard = list.Single(c => c.Carrier == second);
        Assert.True(details.Footer(flight, field) == $"Tomcat 1 → {field.Name}. It goes now and joins the field.", details.Footer(flight, field));
        Assert.True(details.Footer(flight, aboard) == "Tomcat 1 → Second. From this moment the flight is hers: its weapons go back where they were drawn and it flies unarmed. This can't be undone.", details.Footer(flight, aboard));
        Assert.True(details.LandTip(flight, field).Contains("lost with her"), details.LandTip(flight, field));
    }
}
