using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The player's rebase order: unarmed, no weapons drawn, its fuel from the field; direct or by the
// fewest stops, a stop short of fuel left out; an hour refuelling at each stop from its stock; based at the end; never met on the way; a stop lost
// plans the way again, no way on lands at the nearest field; any other order ends it; a save keeps it.
internal static class RebaseTests
{
    private const string Eagle = "usaf_f-15c";

    private static CampaignSim Sim(Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(edit);
        sim.State.AiSides.Clear();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue"))
            sim.State.StockOf(b.id).JetFuelT = 5000;
        return sim;
    }

    // A squadron of `count` ready Eagles at a field.
    private static Squadron Eagles(CampaignSim sim, string baseId, int count = 6)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "Rebase Sqn", SideId = "blue", BaseId = baseId };
        for (int i = 0; i < count; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Eagle, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(squadron);
        return squadron;
    }

    private static void Run(CampaignSim sim, double hours, double each = 0.05)
    {
        for (double t = 0; t < hours; t += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(each));
        }
    }

    private static Flight Sent(CampaignSim sim, Squadron from, string to, double hours = 1)
    {
        PendingFlight pending = sim.Rebases.Send(from, Eagle, 4, "Viper 2", to, out string refused);
        Assert.True(pending != null, $"sent: {refused}");
        Run(sim, hours);
        return sim.State.Flights.FirstOrDefault(f => f.Name == "Viper 2");
    }

    private static double Nm(CampaignSim sim, string a, string b) => GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(a)), sim.State.Position(sim.State.Base(b)));

    // No weapons drawn, the fuel from its field, the longest-ranged fuel load.
    public static void ARebaseDrawsItsFuelAndNoWeapons()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        BaseStock stock = sim.State.StockOf("misawa");
        var ammo = stock.Ammo.ToDictionary(a => a.Key, a => a.Value);
        double fuel = stock.JetFuelT;
        PendingFlight pending = sim.Rebases.Send(squadron, Eagle, 4, "Viper 2", "atsugi", out string refused);
        Assert.True(pending != null, $"sent: {refused}");
        Assert.True(pending.Weapons.Count == 0, "no weapons drawn");
        Assert.True(stock.JetFuelT < fuel, "its fuel drawn");
        Assert.True(ammo.All(a => stock.AmmoOf(a.Key) == a.Value), "the stocks' weapons untouched");
        Assert.True(sim.Rebases.LoadoutOf(Eagle).Name == pending.LoadoutName, "the longest-ranged fuel load");
    }

    // A near field: direct, unarmed, and based there on landing.
    public static void ARebaseFliesDirectAndIsBasedThere()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Flight flight = Sent(sim, squadron, "atsugi", 0.6);
        Assert.True(flight?.Rebase != null, "airborne, rebasing");
        Assert.True(flight.Weapons.Values.All(n => n == 0), "unarmed");
        Assert.True(sim.Air.Homebound(flight), "never met");
        Run(sim, 2);
        Assert.True(!sim.State.Flights.Contains(flight), "landed");
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == "atsugi" && s.Airframes.Count(a => a.UnitIni == Eagle) == 4), "based at Atsugi");
    }

    // Too far for a leg: by a stop, an hour there, its fuel from that stop; the course runs through it.
    public static void AFarFieldIsReachedByAStopOver()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        string far = "wake";
        double leg = sim.Rebases.LegNm(Eagle);
        Assert.True(Nm(sim, "misawa", far) > leg, "the fixture's Wake is beyond a leg");
        Rebases.Choice choice = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Field?.id == far);
        Assert.True(choice.NoWay == null, $"a way: {choice.NoWay}");
        Assert.True(choice.Stops.Count > 0, "by a stop");
        string stop = choice.Stops[0];
        double stopFuel = sim.State.StockOf(stop).JetFuelT;
        Flight flight = Sent(sim, squadron, far, 0.35);
        Assert.True(choice.Stops.Count + 1 == flight.Route.Count, "the course through the stops");
        Assert.True(flight.Route[0].Stop, "a stop on the course");
        Run(sim, Nm(sim, "misawa", stop) / flight.SpeedKnots);
        Assert.True(stop == flight.Rebase?.AtStopId, "on the stop");
        Assert.True(flight.MaxFuelNm == flight.FuelNm, "refuelled");
        Assert.True(sim.State.StockOf(stop).JetFuelT < stopFuel, "from the stop's stock");
        GeoPoint held = flight.Position;
        Run(sim, 0.5);
        Assert.True(GeoPoint.DistanceNm(held, flight.Position) == 0, "waits there");
        Run(sim, 0.7);
        Assert.True(GeoPoint.DistanceNm(held, flight.Position) > 10, "off again after the hour");
        Run(sim, 12);
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == far && s.Airframes.Count(a => a.UnitIni == Eagle) == 4), "based at the end");
    }

    // A stop short of fuel is left out: another way, or none, said why.
    public static void AStopShortOfFuelIsLeftOut()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Rebases.Choice first = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Field?.id == "wake");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.id != "misawa" && b.id != "wake"))
            sim.State.StockOf(b.id).JetFuelT = 0;
        Rebases.Choice none = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Field?.id == "wake");
        Assert.True(none.NoWay != null && none.NoWay.Contains("short of fuel"), $"said why: {none.NoWay}");
        Assert.True(sim.Rebases.Send(squadron, Eagle, 4, "Viper 2", "wake", out string refused) == null && refused == none.NoWay, "refused");
        Assert.True(first.NoWay == null, "there was a way");
    }

    // A flight on the way whose field falls: on by another way, or to the nearest field, told.
    public static void AFieldLostOnTheWayEndsAtTheNearestField()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Flight flight = Sent(sim, squadron, "atsugi", 0.4);
        Assert.True(flight?.Rebase != null, "on its way");
        sim.State.BaseOwner["atsugi"] = "red";
        Run(sim, 0.1);
        Assert.True(flight.Rebase == null && flight.Returning, "going to the nearest field");
        Assert.True(flight.LandingBaseId != "atsugi", "not the lost field");
    }

    // A course of the player's ends the rebase; it flies on as any flight.
    public static void ANewCourseEndsTheRebase()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Flight flight = Sent(sim, squadron, "atsugi", 0.4);
        sim.Orders.SetCourse(flight, GeoPoint.Offset(flight.Position, 90, 100), append: false, toField: false);
        Run(sim, 0.1);
        Assert.True(flight.Rebase == null, "the rebase over");
        Assert.True(flight.Weapons.Values.All(n => n == 0), "still unarmed");
        Assert.True(sim.Air.Homebound(flight), "still never met: a played battle would arm it");
    }

    // It joins no battle near it, on its way or with the rebase over, and takes no mission: never met, and it flies short of its loadout.
    public static void AnUnarmedFlightJoinsNoBattleAndTakesNoMission()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Flight flight = Sent(sim, squadron, "atsugi", 0.4);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Offset(flight.Position, 90, 80), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(!sim.Battles.InReach(engagement, "blue").Contains(flight), "rebasing: not in reach of a contact 80 nm off");
        sim.Orders.SetCourse(flight, GeoPoint.Offset(flight.Position, 90, 100), append: false, toField: false);
        Run(sim, 0.1);
        Assert.True(flight.Rebase == null && !sim.Battles.InReach(engagement, "blue").Contains(flight), "the rebase over: still not");
        Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(flight.Position, 90, 50)) != null, "no patrol");
        Assert.True(sim.Missions.Search(flight, GeoPoint.Offset(flight.Position, 90, 50)) != null, "no search");
    }

    // (Its sensors cut) It sees nothing until it lands, the rebase over or not: an enemy group 10 nm off stays unseen, no fog
    // opened, no ring round it, no look at the land. The same flight armed sees that group: what keeps it blind is Unarmed alone.
    public static void AnUnarmedFlightSeesNothing()
    {
        // (On a copy of the campaign: set on the sim's own definition, the shared test campaign's, the fog stayed on for every test after this one.)
        CampaignSim sim = Sim(c => c.fogOfWar = true);
        Flight flight = Sent(sim, Eagles(sim, "misawa"), "atsugi", 0.4);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        flight.Position = new GeoPoint(25, 135);
        frunze.Position = GeoPoint.Offset(flight.Position, 90, 10);
        bool Seen() => SideView.Build(sim.State, "blue", fogOfWar: true, sim.Detection.KindOf).Enemies.Any(e => e.MoverId == frunze.Id);
        bool Looks() => sim.Detection.SensorsOf("blue").Any(s => GeoPoint.DistanceNm(s.Position, flight.Position) < 1)
                        || sim.Detection.RecceOf("blue").Any(s => GeoPoint.DistanceNm(s.At, flight.Position) < 1);
        sim.Detection.Update();
        Assert.True(!Seen() && !Looks() && sim.Detection.HorizonNm(flight) == 0, "unarmed: nothing seen, no sensor in the fog, no ring");
        sim.Orders.SetCourse(flight, GeoPoint.Offset(flight.Position, 90, 100), append: false, toField: false);
        sim.Detection.Update();
        Assert.True(flight.Unarmed && !Seen() && !Looks(), "on a course of its own: still nothing");
        flight.Unarmed = false;
        sim.Detection.Update();
        Assert.True(Seen() && Looks() && sim.Detection.HorizonNm(flight) > 0, "armed: it sees the group");
    }

    // Nor an enemy field it overflies: no look at its land units, ships and aircraft (Invasions.LookAtBases, the Intelligence
    // panel's). The same flight armed looks at them.
    public static void AnUnarmedFlightLooksAtNoBase()
    {
        CampaignSim sim = Sim();
        Flight flight = Sent(sim, Eagles(sim, "misawa"), "atsugi", 0.4);
        BaseDefinition enemy = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red");
        flight.Position = GeoPoint.Offset(sim.State.Position(enemy), 90, 10);
        SideIntel blue = sim.State.IntelOf("blue");
        string key = sim.Invasions.PlaceKey(enemy);
        blue.Bases.Remove(key);
        sim.Invasions.LookAtBases("blue");
        Assert.True(!blue.Bases.ContainsKey(key), "unarmed: no look at the field 10 nm off");
        flight.Unarmed = false;
        sim.Invasions.LookAtBases("blue");
        Assert.True(blue.Bases.TryGetValue(key, out BaseSighting seen) && seen.ForcesAt != null, "armed: its ships and aircraft looked at");
    }

    // A course straight to the end field, a stop still ahead: the rebase over, no fuel taken in mid-air, no hour held there.
    public static void ACourseToTheEndFieldDropsTheStop()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        string end = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Stops.Count == 1).Field.id;
        Flight flight = Sent(sim, squadron, end, 0.35);
        Assert.True(flight.Rebase?.Stops.Count == 1, "one stop ahead");
        string stop = flight.Rebase.Stops[0];
        double stock = sim.State.StockOf(stop).JetFuelT;
        sim.Orders.SetCourse(flight, sim.State.Position(sim.State.Base(end)), append: false);
        double fuel = flight.FuelNm;
        Run(sim, 0.1);
        Assert.True(flight.Rebase == null, "the rebase over");
        Assert.True(flight.FuelNm < fuel && sim.State.StockOf(stop).JetFuelT == stock, "no fuel from the stop");
    }

    // A carrier's aircraft ashore and airlift transports don't rebase; nor to a field not ours.
    public static void WhatCannotRebase()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Assert.True(sim.Rebases.Send(squadron, Eagle, 4, "Viper 2", "knevichi", out string refused) == null && refused != null, "not ours");
        squadron.DetachedFromHullId = 7;
        Assert.True(sim.Rebases.Refused(squadron) != null, "her wing");
        squadron.DetachedFromHullId = 0;
        squadron.AirliftOf = "yokosuka";
        Assert.True(sim.Rebases.Refused(squadron) != null, "airlift transports");
    }

    // A save keeps a flight on a stop-over, its stops and its hour.
    public static void ASaveKeepsARebase()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Flight flight = Sent(sim, squadron, "wake", 0.35);
        Run(sim, Nm(sim, "misawa", flight.Rebase.Stops[0]) / flight.SpeedKnots);
        Assert.True(flight.Rebase.AtStopId != null, "on the stop");
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, PlayerSideId = sim.State.PlayerSideId, CampaignTime = sim.State.Now }), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded: {refused}");
        Flight back = loaded.Flights.First(f => f.Id == flight.Id);
        Assert.True(flight.Rebase.ToId == back.Rebase?.ToId, "the field");
        Assert.True(flight.Rebase.Stops.Count == back.Rebase.Stops.Count, "the stops");
        Assert.True(flight.Rebase.AtStopId == back.Rebase.AtStopId && flight.Rebase.OffAt == back.Rebase.OffAt, "the stop it is on, and its hour");
        Assert.True(back.Unarmed, "unarmed");
    }

    // ((Audit L23) A land front takes a field with no other of ours in its squadron's ferry range: its flight aloft flies on, the squadron
    // withdrawing with it to the nearest field of ours however far; only its aircraft on the ground are lost.)
    public static void AFrontsCaptureKeepsTheFlightsAloft()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue" && b.id != "misawa" && b.id != "wake").ToList())
            sim.State.BaseOwner[b.id] = "red";
        Assert.True(Nm(sim, "misawa", "wake") > sim.Catalog.Aircraft(Eagle).CruiseRangeNm, "(Wake beyond its ferry range)");
        PendingFlight pending = sim.Air.Prepare(squadron, Eagle, sim.Catalog.Aircraft(Eagle).Loadouts[0].Name, 4, "Eagle 1", true, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        Flight flight = null;
        for (int i = 0; i < 60 && flight == null; i++)
        {
            Run(sim, 0.05);
            flight = sim.State.Flights.FirstOrDefault(f => f.Name == "Eagle 1");
        }
        Assert.True(flight != null, "(aloft)");
        var aloft = flight.Airframes.ToList();
        BaseDefinition misawa = sim.State.Base("misawa");
        sim.Invasions.Capture(misawa, "red", new System.Collections.Generic.List<GroundUnit>(), new Invasions.FrontFall { Place = new System.Collections.Generic.List<BaseDefinition> { misawa }, FrontName = "Test" });
        Squadron home = sim.State.Squadron(flight.SquadronId);
        Assert.True(sim.State.Flights.Contains(flight) && home != null && home.BaseId == "wake" && aloft.All(home.Airframes.Contains), "the flight aloft flies on, its squadron at Wake");
        Assert.True(sim.State.Squadrons.SelectMany(s => s.Airframes).Count(a => squadron.Airframes.Contains(a) || aloft.Contains(a)) == aloft.Count
                    && sim.State.Messages.Any(m => m.Text.Contains("2 aircraft on the ground at Misawa")), "the two on the ground lost, told");
        Assert.True(StateInvariants.Check(sim.State).Count == 0, string.Join("; ", StateInvariants.Check(sim.State)));
    }

    // The ETA counts the hour at each stop.
    public static void TheArrivalCountsTheStops()
    {
        CampaignSim sim = Sim();
        Squadron squadron = Eagles(sim, "misawa");
        Rebases.Choice direct = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Field?.id == "atsugi");
        Rebases.Choice far = sim.Rebases.Choices(squadron, Eagle, 4).First(c => c.Field?.id == "wake");
        Assert.True(direct.Way == "direct", direct.Way);
        Assert.True(far.Way.StartsWith("via "), far.Way);
        double flying = far.Nm / sim.Catalog.Aircraft(Eagle).CruiseKnots;
        Assert.True(far.Hours >= flying + far.Stops.Count * Rebases.StopHours, "an hour a stop");
    }
}
