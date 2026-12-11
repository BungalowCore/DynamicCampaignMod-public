using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Field limits) How many aircraft a field of the player's is meant to hold (Sim/FieldLimits): two-thirds of the game's
// number; what counts against it; nothing is refused, only told; aircraft past it stay out of a battle played; in an emergency the nearest field with room, else the nearest,
// no aircraft ever lost to it; one Notice as it crosses; the AI's fields as they were.
internal static class FieldLimitTests
{
    private const string Eagle = "usaf_f-15c";

    private static CampaignSim Sim(Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(edit);
        sim.State.AiSides.Clear();
        foreach (BaseDefinition b in Fields(sim))
            sim.State.StockOf(b.id).JetFuelT = 5000;
        return sim;
    }

    private static List<BaseDefinition> Fields(CampaignSim sim, string side = "blue") =>
        sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == side).ToList();

    // Our fields, nearest `at` first.
    private static List<BaseDefinition> Nearest(CampaignSim sim, GeoPoint at) =>
        Fields(sim).OrderBy(b => GeoPoint.DistanceNm(at, sim.State.Position(b))).ToList();

    private static int Based(CampaignSim sim, string id, string side = "blue") => FieldLimits.Count(FieldLimits.Based(sim.State, side), id);

    private static int Limit(CampaignSim sim, string id) => FieldLimits.Of(sim.State.Base(id), sim.Catalog);

    private static int Notices(CampaignSim sim) => sim.State.Messages.Count(m => m.Text.Contains("over its limit"));

    private static Squadron Eagles(CampaignSim sim, string baseId, int count, string side = "blue", AirframeStatus status = AirframeStatus.Ready)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = $"Filler {baseId} {sim.State.NextId()}", SideId = side, BaseId = baseId };
        for (int i = 0; i < count; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Eagle, Status = status });
        sim.State.Squadrons.Add(squadron);
        return squadron;
    }

    // Up to its limit, less `left`.
    private static void Fill(CampaignSim sim, string id, int left = 0) => Eagles(sim, id, Math.Max(0, Limit(sim, id) - Based(sim, id) - left));

    // `count` Eagles in the air at `at`, of a squadron of as many at `home`.
    private static Flight Aloft(CampaignSim sim, string home, GeoPoint at, int count = 4, double fuel = 1500)
    {
        Squadron squadron = Eagles(sim, home, count, status: AirframeStatus.Airborne);
        var flight = new Flight { Id = sim.State.NextId(), Name = "Ram 2", SideId = "blue", SquadronId = squadron.Id, UnitIni = Eagle, LoadoutName = "AirToAir", Position = at, SpeedKnots = 540, FuelNm = fuel, MaxFuelNm = 1500 };
        flight.Airframes.AddRange(squadron.Airframes);
        flight.AircraftAtTakeOff = count;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Until(CampaignSim sim, Func<bool> done, string what)
    {
        for (int i = 0; i < 400 && !done(); i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(3));
        }
        Assert.True(done(), $"(never: {what})");
    }

    public static void TheLimitIsTwoThirdsOfTheGameNumberOrTheCampaignsOwn()
    {
        CampaignSim sim = Sim(d =>
        {
            d.Base("atsugi").field = null;
            d.Base("misawa").aircraftCapacity = 20;
        });
        BaseDefinition field = Fields(sim).First(b => b.id != "atsugi" && b.id != "misawa");
        Assert.True(FieldLimits.Of(field, sim.Catalog) == 32, $"48 × 2/3: {FieldLimits.Of(field, sim.Catalog)}");
        Assert.True(FieldLimits.Of(sim.State.Base("atsugi"), sim.Catalog) == 32, "no unit: the three fallbacks' 48");
        Assert.True(FieldLimits.Of(sim.State.Base("misawa"), sim.Catalog) == 20, "campaign.json's own, as it stands");
    }

    // Parked in a played battle: the player's up to the limit, less those homed on it; the enemy's the game's number, as ever.
    public static void APlayedBattleHoldsThePlayersLimitAndTheGameNumberForTheEnemy()
    {
        CampaignSim sim = Sim();
        BaseDefinition ours = Fields(sim)[0], theirs = Fields(sim, "red")[0];
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.BaseId == ours.id || s.BaseId == theirs.id).ToList())
            sim.State.Squadrons.Remove(squadron);
        Eagles(sim, ours.id, 50);
        Eagles(sim, theirs.id, 50, "red");
        int limit = FieldLimits.InBattle(sim.State, sim.Catalog, ours, "blue", "wp_airbase_1"), game = FieldLimits.InBattle(sim.State, sim.Catalog, theirs, "red", "wp_airbase_1");
        Assert.True(limit == 32 && game == 48, $"{limit}, {game}");
        Assert.True(BattleFields.Parked(sim.State, null, ours, "blue", limit, 0).Values.Sum(v => v.Count) == 32, "ours: the limit's worth, the rest out of it");
        Assert.True(BattleFields.Parked(sim.State, null, ours, "blue", limit, 12).Values.Sum(v => v.Count) == 20, "those homed on it first");
        Assert.True(BattleFields.Parked(sim.State, null, theirs, "red", game, 0).Values.Sum(v => v.Count) == 48, "theirs: as before");
        Assert.True(sim.State.Squadrons.Single(s => s.BaseId == ours.id).Airframes.Count == 50, "those left out are safe");
    }

    public static void EverythingBasedThereCountsInTheAirAndInRepairToo()
    {
        CampaignSim sim = Sim();
        string id = Fields(sim)[0].id;
        int before = Based(sim, id);
        Eagles(sim, id, 3);
        Eagles(sim, id, 2, status: AirframeStatus.Maintenance);
        Eagles(sim, id, 1, status: AirframeStatus.Airborne);
        Assert.True(Based(sim, id) == before + 6, $"{Based(sim, id)} of {before} + 6");
        Assert.True(Based(sim, id, "red") == 0, "by side");
    }

    public static void AFlightGoingHomeCountsOnceAndOneBoundElsewhereCountsThere()
    {
        CampaignSim sim = Sim();
        Flight flight = Aloft(sim, "misawa", sim.State.Position(sim.State.Base("misawa")));
        int home = Based(sim, "misawa"), other = Based(sim, "atsugi");
        flight.Returning = true;
        flight.LandingBaseId = "misawa";
        Assert.True(Based(sim, "misawa") == home, "going home: already counted");
        flight.LandingBaseId = "atsugi";
        Assert.True(Based(sim, "misawa") == home - 4 && Based(sim, "atsugi") == other + 4, $"bound elsewhere: {Based(sim, "misawa")}, {Based(sim, "atsugi")}");
        Assert.True(FieldLimits.Count(FieldLimits.Based(sim.State, "blue", flight), "misawa") == home - 4 && FieldLimits.Count(FieldLimits.Based(sim.State, "blue", flight), "atsugi") == other, "the flight asking counts nowhere");
    }

    // A course ending on a field is a flight flying in, as the Land at list and a right-click's course both give it.
    public static void ACourseEndingOnAFieldHoldsItsPlaceThere()
    {
        CampaignSim sim = Sim();
        Flight flight = Aloft(sim, "misawa", sim.State.Position(sim.State.Base("misawa")));
        int home = Based(sim, "misawa"), other = Based(sim, "atsugi");
        flight.Route.Add(new RoutePoint { Point = sim.State.Position(sim.State.Base("atsugi")), IsWaypoint = true });
        Assert.True(AirOperations.RouteEndField(sim.State, flight) == "atsugi" && sim.Air.RouteEndField(flight) == "atsugi", "its course's end");
        Assert.True(Based(sim, "misawa") == home - 4 && Based(sim, "atsugi") == other + 4, $"{Based(sim, "misawa")}, {Based(sim, "atsugi")}");
    }

    public static void ARebaseHoldsItsPlaceFromTheMomentItIsOrdered()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa", 6);
        int home = Based(sim, "misawa"), other = Based(sim, "atsugi");
        Assert.True(sim.Rebases.Send(squadron, Eagle, 4, "Viper 2", "atsugi", out string refused) != null, refused);
        Assert.True(Based(sim, "atsugi") == other + 4 && Based(sim, "misawa") == home, $"preparing: {Based(sim, "atsugi")}, {Based(sim, "misawa")}");
        Until(sim, () => sim.State.Flights.Any(f => f.Rebase != null), "it takes off");
        Assert.True(Based(sim, "atsugi") == other + 4 && Based(sim, "misawa") == home - 4, $"flying: {Based(sim, "atsugi")}, {Based(sim, "misawa")}");
        Until(sim, () => !sim.State.Flights.Any(f => f.Rebase != null), "it lands");
        Assert.True(Based(sim, "atsugi") == other + 4 && Based(sim, "misawa") == home - 4, $"landed: {Based(sim, "atsugi")}, {Based(sim, "misawa")}");
    }

    // REBASE lists the room and still goes; it goes over with one Notice; the next one lands with none.
    public static void AFullFieldIsNeverRefusedAndTellsOnceAsItGoesOver()
    {
        CampaignSim sim = Sim();
        Fill(sim, "atsugi");
        Squadron squadron = Eagles(sim, "misawa", 6);
        Rebases.Choice choice = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Field?.id == "atsugi");
        Assert.True(choice.Room == 0 && choice.Limit == 32 && choice.NoWay == null, $"room {choice.Room} of {choice.Limit}, {choice.NoWay}");
        Assert.True(sim.Rebases.Send(squadron, Eagle, 4, "Viper 2", "atsugi", out string refused) != null, $"still goes: {refused}");
        Until(sim, () => !sim.State.Flights.Any(f => f.Rebase != null) && !sim.State.PendingFlights.Any(p => p.Rebase != null), "it lands");
        Assert.True(Based(sim, "atsugi") == 36 && Notices(sim) == 1 && sim.State.Messages.Any(m => m.Text.EndsWith("is over its limit: 36 of 32 aircraft.")), $"{Based(sim, "atsugi")}, {Notices(sim)}");
        Assert.True(sim.Rebases.Choices(squadron, Eagle, 2).First(c => c.Field?.id == "atsugi").Room == -4, "past it: below nothing");
        Assert.True(sim.Rebases.Send(squadron, Eagle, 2, "Viper 3", "atsugi", out refused) != null, $"and goes again: {refused}");
        Until(sim, () => !sim.State.Flights.Any(f => f.Rebase != null) && !sim.State.PendingFlights.Any(p => p.Rebase != null), "it lands");
        Assert.True(Based(sim, "atsugi") == 38 && Notices(sim) == 1, $"no second Notice: {Notices(sim)}");
    }

    // Several on their way at once: told once, by the landing that truly crosses it, not by what is still flying in.
    public static void SeveralFlightsFlyingInTellOnceAsTheFieldCrosses()
    {
        foreach (var (left, says) in new[] { (2, "34 of 32"), (4, "36 of 32") })
        {
            CampaignSim sim = Sim();
            Fill(sim, "atsugi", left);
            Squadron squadron = Eagles(sim, "misawa", 8);
            Assert.True(sim.Rebases.Send(squadron, Eagle, 4, "Viper 2", "atsugi", out string refused) != null && sim.Rebases.Send(squadron, Eagle, 4, "Viper 3", "atsugi", out refused) != null, refused);
            Until(sim, () => !sim.State.Flights.Any(f => f.Rebase != null) && !sim.State.PendingFlights.Any(p => p.Rebase != null), "both land");
            Assert.True(Notices(sim) == 1 && sim.State.Messages.Any(m => m.Text.EndsWith($"is over its limit: {says} aircraft.")), $"{left} free: {Notices(sim)}, {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains("over its limit")).Select(m => m.Text))}");
        }
    }

    // Its own on their way to another field have made room: the Notice reads what the tile reads.
    public static void FlightsLeavingForAnotherFieldHaveMadeRoomForTheNotice()
    {
        CampaignSim sim = Sim();
        BaseDefinition field = sim.State.Base("misawa");
        Flight leaving = Aloft(sim, "misawa", sim.State.Position(field), count: 8);
        Fill(sim, "misawa", left: 2);
        leaving.Returning = true;
        leaving.LandingBaseId = "atsugi";
        FieldLimits.Arriving(sim.State, sim.Catalog, "blue", field, 8);
        Assert.True(Notices(sim) == 0 && Based(sim, "misawa") == 22, $"{Based(sim, "misawa")} of 32, 8 more fit: {Notices(sim)}");
        FieldLimits.Arriving(sim.State, sim.Catalog, "blue", field, 11);
        Assert.True(Notices(sim) == 1, "11 more don't");
    }

    // An airlift flies out, unloads and comes home: it never joins the field it serves.
    public static void AnAirliftOnItsWayOutHoldsNoPlaceWhereItUnloads()
    {
        CampaignSim sim = Sim();
        Flight flight = Aloft(sim, "misawa", sim.State.Position(sim.State.Base("misawa")));
        int home = Based(sim, "misawa"), other = Based(sim, "atsugi");
        flight.Airlift = new AirliftLoad { ToBaseId = "atsugi", FieldId = "atsugi" };
        flight.Route.Add(new RoutePoint { Point = sim.State.Position(sim.State.Base("atsugi")), IsWaypoint = true });
        Assert.True(Based(sim, "misawa") == home && Based(sim, "atsugi") == other, $"out: {Based(sim, "misawa")}, {Based(sim, "atsugi")}");
        flight.Returning = true;
        flight.LandingBaseId = "misawa";
        Assert.True(Based(sim, "misawa") == home && Based(sim, "atsugi") == other, "and home");
    }

    public static void AircraftAtAPortCountOnTheFieldBesideIt()
    {
        CampaignSim sim = Sim(d =>
        {
            d.Base("misawa").port = "yokosuka";
            d.Base("misawa").colocated = true;
        });
        CampaignDefinition definition = sim.State.Definition;
        BaseDefinition field = definition.Base("misawa"), port = definition.Base("yokosuka");
        Assert.True(definition.ColocatedAirfield(port) == field, "(the port beside it)");
        int before = Based(sim, field.id);
        Eagles(sim, port.id, 3);
        Assert.True(Based(sim, field.id) == before + 3 && Based(sim, port.id) == 0, $"{Based(sim, field.id)} of {before} + 3");
    }

    public static void TheNoticeComesAgainOnlyAfterTheFieldHasDroppedBackUnder()
    {
        CampaignSim sim = Sim();
        BaseDefinition field = sim.State.Base("atsugi");
        Fill(sim, field.id);
        FieldLimits.Arriving(sim.State, sim.Catalog, "blue", field, 1);
        Assert.True(Notices(sim) == 1, "crossing it");
        Squadron added = Eagles(sim, field.id, 1);
        FieldLimits.Arriving(sim.State, sim.Catalog, "blue", field, 1);
        Assert.True(Notices(sim) == 1, "already past it");
        sim.State.Squadrons.Remove(added);
        Squadron some = sim.State.Squadrons.First(s => s.BaseId == field.id && s.Airframes.Count >= 2);
        some.Airframes.RemoveRange(0, 2);
        FieldLimits.Arriving(sim.State, sim.Catalog, "blue", field, 3);
        Assert.True(Notices(sim) == 2, "under again, then over");
    }

    public static void AFlightGoingHomeNeverTells()
    {
        CampaignSim sim = Sim();
        Flight flight = Aloft(sim, "misawa", sim.State.Position(sim.State.Base("misawa")));
        Fill(sim, "misawa");
        Eagles(sim, "misawa", 3);
        FieldLimits.Landing(sim.State, sim.Catalog, flight, "misawa");
        Assert.True(Notices(sim) == 0, "it already counts at home");
        Fill(sim, "atsugi");
        FieldLimits.Landing(sim.State, sim.Catalog, flight, "atsugi");
        Assert.True(Notices(sim) == 1, "from elsewhere it does");
    }

    public static void TheAiFieldsStayAsTheyWere()
    {
        CampaignSim sim = Sim();
        BaseDefinition theirs = Fields(sim, "red")[0];
        Eagles(sim, theirs.id, 100, "red");
        Assert.True(FieldLimits.HasRoom(sim.State, sim.Catalog, "red", 100)(theirs.id), "always room");
        Assert.True(FieldLimits.RoomFirst(sim.State, sim.Catalog, "red", 100, Fields(sim, "red")) == Fields(sim, "red")[0], "the first");
        FieldLimits.Arriving(sim.State, sim.Catalog, "red", theirs, 10);
        Assert.True(Notices(sim) == 0, "nothing told");
    }

    public static void AFlightWithNoWayOnTakesTheNearestFieldWithRoomElseTheNearest()
    {
        CampaignSim sim = Sim();
        GeoPoint at = sim.State.Position(sim.State.Base("atsugi"));
        List<BaseDefinition> order = Nearest(sim, at);
        Flight flight = Aloft(sim, order.Last().id, at, fuel: 40000);
        Assert.True(sim.Air.NearestField(flight) == order[0].id, "with room: the nearest");
        Fill(sim, order[0].id);
        Assert.True(sim.Air.NearestField(flight) == order[1].id, $"the nearest full: the next ({sim.Air.NearestField(flight)})");
        Fill(sim, order[1].id, left: 2);
        Assert.True(sim.Air.NearestField(flight) == order[2].id, "room for two isn't room for four");
        foreach (BaseDefinition field in order)
            Fill(sim, field.id);
        Assert.True(sim.Air.NearestField(flight) == order.Last().id, "its own field holds its place");
        Eagles(sim, order.Last().id, 4);
        Assert.True(sim.Air.NearestField(flight) == order[0].id, "all full: the nearest, none lost");
    }

    // Its own field out of reach: the nearest with room within its fuel.
    public static void ADiversionTakesTheNearestFieldWithRoomInReach()
    {
        CampaignSim sim = Sim();
        GeoPoint at = sim.State.Position(sim.State.Base("atsugi"));
        List<BaseDefinition> order = Nearest(sim, at);
        double next = GeoPoint.DistanceNm(at, sim.State.Position(order[1]));
        Flight flight = Aloft(sim, order.Last().id, at, fuel: next + 20);
        Fill(sim, order[0].id);
        sim.Air.ReturnToBase(flight, "test");
        Assert.True(flight.LandingBaseId == order[1].id, $"{flight.LandingBaseId} ({order[0].id} full, {order[1].id} next)");
    }

    public static void ATyphoonDiversionTakesTheNearestFieldWithRoom()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.AiSides.Clear();
        WeatherSample Calm(GeoPoint p, DateTime utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        sim.Weather.Sample = Calm;
        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        Flight flight = Aloft(sim, "kadena", GeoPoint.Offset(kadena, 0, 30), fuel: 2500);
        flight.Returning = true;
        flight.LandingBaseId = "kadena";
        List<BaseDefinition> order = Nearest(sim, flight.Position).Where(b => b.id != "kadena").ToList();
        Fill(sim, order[0].id);
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, kadena) <= 60
            ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", Rain = true, HeavyRain = true, CloudIndex = 7 } : Calm(p, utc);
        for (int i = 0; i < 2; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(2));
        }
        Assert.True(flight.LandingBaseId == order[1].id, $"{flight.LandingBaseId} ({order[0].id} full, {order[1].id} next)");
    }

    public static void AFallenBasesSquadronsTakeTheNearestFieldWithRoom()
    {
        CampaignSim sim = Sim();
        BaseDefinition fallen = sim.State.Base("atsugi");
        List<BaseDefinition> order = Nearest(sim, sim.State.Position(fallen)).Where(b => b.id != fallen.id).ToList();
        Squadron squadron = Eagles(sim, fallen.id, 6);
        Airframe one = squadron.Airframes[0];
        Fill(sim, order[0].id);
        int full = Based(sim, order[0].id);
        sim.Invasions.Capture(fallen, "red", new List<GroundUnit>());
        Assert.True(sim.State.Squadrons.Single(s => s.Airframes.Contains(one)).BaseId == order[1].id, $"at {sim.State.Squadrons.Single(s => s.Airframes.Contains(one)).BaseId}");
        Assert.True(Based(sim, order[0].id) == full, "the full one untouched");
    }

    // Room is looked for within its ferry range, no further: else the nearest, as before.
    public static void AFallenBasesSquadronsNeverJumpPastTheirFerryRangeForRoom()
    {
        CampaignSim sim = Sim();
        BaseDefinition fallen = sim.State.Base("atsugi");
        double Nm(BaseDefinition b) => GeoPoint.DistanceNm(sim.State.Position(b), sim.State.Position(fallen));
        List<BaseDefinition> order = Nearest(sim, sim.State.Position(fallen)).Where(b => b.id != fallen.id).ToList();
        Squadron squadron = Eagles(sim, fallen.id, 6);
        Airframe one = squadron.Airframes[0];
        double ferry = sim.Catalog.Aircraft(Eagle).CruiseRangeNm;
        List<BaseDefinition> within = order.Where(b => Nm(b) <= ferry).ToList();
        Assert.True(within.Count > 0 && within.Count < order.Count, $"(the world has both: {within.Count} of {order.Count} within {ferry:0} nm)");
        foreach (BaseDefinition field in within)
            Fill(sim, field.id);
        sim.Invasions.Capture(fallen, "red", new List<GroundUnit>());
        Assert.True(sim.State.Squadrons.Single(s => s.Airframes.Contains(one)).BaseId == within[0].id, $"at {sim.State.Squadrons.Single(s => s.Airframes.Contains(one)).BaseId}, not a far field with room");
    }

    public static void WithEveryFieldFullAFallenBasesSquadronsLandAnywayAndNoneIsLost()
    {
        CampaignSim sim = Sim();
        BaseDefinition fallen = sim.State.Base("atsugi");
        List<BaseDefinition> order = Nearest(sim, sim.State.Position(fallen)).Where(b => b.id != fallen.id).ToList();
        Squadron squadron = Eagles(sim, fallen.id, 6);
        Airframe one = squadron.Airframes[0];
        foreach (BaseDefinition field in order)
            Fill(sim, field.id);
        sim.Invasions.Capture(fallen, "red", new List<GroundUnit>());
        Assert.True(sim.State.Squadrons.Single(s => s.Airframes.Contains(one)).BaseId == order[0].id, "the nearest");
        Assert.True(Notices(sim) >= 1 && Based(sim, order[0].id) > Limit(sim, order[0].id), "over, and told");
    }

    public static void ADeliveryToAFullFieldStillComesAndTells()
    {
        CampaignSim sim = Sim();
        BaseDefinition field = sim.State.Base("atsugi");
        Fill(sim, field.id);
        int before = Based(sim, field.id);
        FieldLimits.Arriving(sim.State, sim.Catalog, "blue", field, 4);
        Eagles(sim, field.id, 4);
        Assert.True(Based(sim, field.id) == before + 4 && Notices(sim) == 1, $"{Based(sim, field.id)}, {Notices(sim)}");
    }

    public static void LandAtShowsTheRoomAndSaysWhenTheFlightWontFit()
    {
        CampaignSim sim = Sim();
        GeoPoint at = sim.State.Position(sim.State.Base("atsugi"));
        List<BaseDefinition> order = Nearest(sim, at);
        Flight flight = Aloft(sim, order.Last().id, at);
        Fill(sim, order[0].id, left: 2);
        Eagles(sim, order[1].id, 0);
        var details = new FlightDetails(sim);
        FlightDetails.LandChoice tight = details.Choices(flight).Single(c => c.Key == order[0].id);
        Assert.True(tight.RoomText == "room 2" && tight.RoomShort && tight.Reaches, $"{tight.RoomText}, {tight.RoomShort}, {tight.Reason}");
        Assert.True(tight.Over == $"{order[0].name} would be 2 over its limit: 34 of 32. Aircraft past the limit stay out of a battle you play.", tight.Over);
        Fill(sim, order[0].id);
        FlightDetails.LandChoice full = details.Choices(flight).Single(c => c.Key == order[0].id);
        Assert.True(full.RoomText == "full" && full.Reaches && full.Over != null, $"{full.RoomText}, {full.Over}");
        int free = Limit(sim, order[1].id) - Based(sim, order[1].id);
        FlightDetails.LandChoice roomy = details.Choices(flight).Single(c => c.Key == order[1].id);
        Assert.True(roomy.RoomText == $"room {free}" && !roomy.RoomShort && roomy.Over == null, $"{roomy.RoomText}, {roomy.Over}");
        // Its own field never warns, even past its limit: it already counts there.
        Fill(sim, order.Last().id);
        Eagles(sim, order.Last().id, 9);
        FlightDetails.LandChoice own = details.Choices(flight).Single(c => c.Key == order.Last().id);
        Assert.True(!own.RoomShort && own.Over == null, $"{own.RoomText}, {own.Over}");
    }

    public static void TheWordsOnTheScreens()
    {
        Assert.True(AirOpsList.Based(22, 32) == ("22 / 32", "aircraft") && AirOpsList.Based(46, 44) == ("46 / 44", "2 over the limit"), "the tile");
        Assert.True(FieldLimits.RoomText(12) == "room 12" && FieldLimits.RoomText(0) == "full" && FieldLimits.RoomText(-4) == "full", "a row");
        Assert.True(FieldLimits.JoinText(8) == "room 8" && FieldLimits.JoinText(0) == "no room" && FieldLimits.JoinText(-1) == "no room", "Join at");
        Assert.True(AirOpsList.BasedTip(46, 44).StartsWith("46 based here:") && AirOpsList.BasedTip(46, 44).EndsWith(FieldLimits.PastTheLimit), AirOpsList.BasedTip(46, 44));
    }
}
