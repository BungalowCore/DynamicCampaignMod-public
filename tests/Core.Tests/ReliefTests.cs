using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24, auto air patrol) Relieved patrols: a Cap, Cover or Search given "Keep relieved" makes a station; its field arms an
// exact copy in time to arrive as the flight on station turns home, launches it then, and it takes the patrol over. No exact copy:
// told once, the station waits and tries again. Stopping, the field lost, a covered group gone or other orders end it.
internal static class ReliefTests
{
    private const string Fighter = "usaf_f-15c";

    private static CampaignSim NewSim()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static GeoPoint Kadena(CampaignSim sim) => sim.State.Position(sim.State.Base("kadena"));

    // `count` F-15Cs from Kadena, up.
    private static Flight Eagles(CampaignSim sim, int count = 2)
    {
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, Fighter, "AirToAir", count, "Eagle 1", launchWhenReady: true, out _));
        for (int step = 0; step < 12 && !sim.State.Flights.Any(f => f.Name == "Eagle 1"); step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        return sim.State.Flights.Single(f => f.Name == "Eagle 1");
    }

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    // A flight on a relieved patrol 250 nm east of Kadena.
    private static (Flight Flight, ReliefStation Station, GeoPoint Over) Patrol(CampaignSim sim, int count = 2)
    {
        Flight flight = Eagles(sim, count);
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 250);
        Assert.True(sim.Missions.Cap(flight, over, relieved: true) == null, "on combat air patrol");
        return (flight, sim.State.ReliefStations.Single(), over);
    }

    // The flight turns home in `minutes` (its fuel set so).
    private static void TurnsHomeIn(CampaignSim sim, Flight flight, GeoPoint over, double minutes) =>
        flight.FuelNm = GeoPoint.DistanceNm(over, Kadena(sim)) + AirOperations.ReserveNm(flight) + flight.SpeedKnots * minutes / 60;

    private static int Ammo(BaseStock stock) => stock.Ammo.Values.Sum();

    // Ready F-15Cs at Kadena, all but `keep` put in maintenance; the ones taken are returned.
    private static List<Airframe> AllBut(CampaignSim sim, int keep)
    {
        List<Airframe> ready = sim.State.Squadrons.Where(s => s.BaseId == "kadena").SelectMany(s => s.Airframes)
            .Where(a => a.UnitIni == Fighter && a.Status == AirframeStatus.Ready).ToList();
        List<Airframe> taken = ready.Skip(keep).ToList();
        foreach (Airframe a in taken)
        {
            a.Status = AirframeStatus.Maintenance;
            a.Until = DateTime.MaxValue;
        }
        return taken;
    }

    // The relief is armed in time and launched so that it arrives as the old flight turns home, then takes over the patrol.
    public static void TheReliefArrivesAsTheOldFlightTurnsHome()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        Assert.True(station.FlightId == flight.Id && flight.Mission.StationId == station.Id && sim.Missions.IsRelieved(flight), "the station is made, the flight relieved");
        Assert.True(sim.Missions.Describe(flight).EndsWith("relieved"), sim.Missions.Describe(flight));
        DateTime? armed = null, launched = null, turned = null;
        Flight relief = null;
        double distAtTurn = 0;
        for (int i = 0; i < 240 && turned == null; i++)
        {
            Minutes(sim, 2);
            if (armed == null && station.ReliefPendingId != 0)
                armed = sim.State.Now;
            if (launched == null && station.ReliefFlightId != 0)
            {
                launched = sim.State.Now;
                relief = sim.State.Flights.Single(f => f.Id == station.ReliefFlightId);
                Assert.True(relief.Airframes.Count == 2 && relief.UnitIni == Fighter && relief.LoadoutName == "AirToAir", "an exact copy");
                Assert.True(relief.Mission.Kind == MissionKind.Cap && GeoPoint.DistanceNm(relief.Mission.Point, over) < 1 && relief.Mission.StationId == station.Id, "flying the same patrol");
            }
            if (flight.Returning)
            {
                turned = sim.State.Now;
                distAtTurn = GeoPoint.DistanceNm(relief.Position, over);
            }
        }
        Assert.True(armed != null && launched != null && turned != null, "armed, launched, and the old one turned home");
        double transit = sim.Reliefs.TransitHours(station) * 60;
        Assert.True(armed <= launched, "armed before it is launched");
        Assert.True(Math.Abs((turned.Value - launched.Value).TotalMinutes - transit) <= 6, $"launched a transit ({transit:0} min) before the turn: {(turned.Value - launched.Value).TotalMinutes:0} min");
        Assert.True(distAtTurn <= Missions.CapOrbitNm + 40, $"on station as the old flight turned home ({distAtTurn:0} nm off)");
        Assert.True(station.FlightId == relief.Id && station.ReliefFlightId == 0 && flight.Mission == null, "the relief is the flight on station now");
        // ((1.0.3, A3) Its take-off line names its station (250 nm east of Kadena: "Keep relieved: CAP ...").)
        SideMessage up = sim.State.Messages.FirstOrDefault(m => m.Text.StartsWith($"{relief.Name} airborne from"));
        Assert.True(up != null && up.Text.Contains(" Keep relieved: CAP ") && up.Text.EndsWith("."), $"the relief's line names its station: {up?.Text}");
    }

    // ((1.0.3, A3) The station's words: "over" a base near it; none for a flight that is no relief.)
    public static void AReliefNamesItsStation()
    {
        CampaignSim sim = NewSim();
        Flight flight = Eagles(sim);
        Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(Kadena(sim), 0, 20), relieved: true) == null, "(on CAP 20 nm off Kadena)");
        ReliefStation station = sim.State.ReliefStations.Single();
        string text = Reliefs.StationText(sim.State, station.Id);
        Assert.True(text != null && text.StartsWith("Keep relieved: CAP over "), $"over the base near it: {text}");
        Assert.True(Reliefs.StationText(sim.State, 0) == null, "none for a flight that is no relief");
    }

    // (0.24, custom patrol routes) A relieved patrol over a drawn area: the relief flies the same area, corner to corner, and an
    // area changed on the map later (the corners dragged) is the station's and the relief's too.
    public static void TheReliefFliesTheDrawnArea()
    {
        CampaignSim sim = NewSim();
        Flight flight = Eagles(sim);
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 250);
        List<GeoPoint> area = DrawnAreaTests.Ring(over, 30, 5);
        Assert.True(sim.Missions.Cap(flight, over, relieved: true, area: area) == null, "on combat air patrol over the area");
        ReliefStation station = sim.State.ReliefStations.Single();
        Assert.True(station.Mission.Area != null && station.Mission.Area.Count == 5 && station.Mission.Area.Zip(area, (a, b) => GeoPoint.DistanceNm(a, b) < 0.01).All(x => x), "the station keeps the area");
        TurnsHomeIn(sim, flight, over, 60);
        Flight relief = null;
        for (int i = 0; i < 120 && relief == null; i++)
        {
            Minutes(sim, 2);
            relief = sim.State.Flights.FirstOrDefault(f => station.ReliefFlightId != 0 && f.Id == station.ReliefFlightId);
        }
        Assert.True(relief != null, "(the relief is flying out)");
        Assert.True(relief.Mission.Kind == MissionKind.Cap && relief.Mission.Area != null && relief.Mission.Area.Count == 5
                    && relief.Mission.Area.Zip(area, (a, b) => GeoPoint.DistanceNm(a, b) < 0.01).All(x => x), "the relief flies the same area");
        Assert.True(relief.Route.Count(p => p.IsWaypoint) == 5 && sim.Missions.Describe(relief).StartsWith("on combat air patrol over a drawn area (5 corners)"), sim.Missions.Describe(relief));

        // A corner dragged: the flight on station, the station and the relief on its way all have it.
        List<GeoPoint> moved = area.ToList();
        moved[2] = GeoPoint.Offset(area[2], 90, 20);
        Assert.True(sim.Missions.Redraw(flight, moved) == null, "area changed");
        Assert.True(station.Mission.Area[2].Lon == moved[2].Lon && relief.Mission.Area[2].Lon == moved[2].Lon && flight.Mission.Area[2].Lon == moved[2].Lon, "all three");
    }

    // The relief is the same type, the same number, the same loadout: one short of the number ready is no relief; it waits, tells once,
    // and goes the moment the exact copy can be armed.
    public static void OnlyAnExactCopyIsSentAndTheStationWaits()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        List<Airframe> taken = AllBut(sim, 1);
        TurnsHomeIn(sim, flight, over, 5);
        int told = sim.State.Feed.Count;
        Minutes(sim, 4);
        Assert.True(station.ReliefPendingId == 0 && station.Waiting, "one ready of two: no relief, waiting");
        List<SideMessage> notices() => sim.State.Feed.Skip(told).Where(m => m.Text.Contains("no relief")).ToList();
        Assert.True(notices().Count == 1 && notices()[0].Text.Contains("only 1"), "told once, with why");
        Minutes(sim, 20);
        Assert.True(notices().Count == 1 && station.ReliefPendingId == 0, "not told again, still waiting");

        // The flight turns home; a second aircraft is ready: the relief goes, late, and still takes over.
        Minutes(sim, 20);
        Assert.True(flight.Returning && station.FlightId == 0, "the old flight has gone home, the station empty");
        taken[0].Status = AirframeStatus.Ready;
        Minutes(sim, 2);
        Assert.True(station.ReliefPendingId != 0 && !station.Waiting && !station.ShortTold, "the exact copy is armed as soon as it can be");
        PendingFlight pending = sim.State.PendingFlights.Single(p => p.StationId == station.Id);
        Assert.True(pending.Airframes.Count == 2 && pending.UnitIni == Fighter && pending.LoadoutName == "AirToAir", "two F-15C in the same loadout");
        for (int i = 0; i < 40 && station.FlightId == 0; i++)
            Minutes(sim, 2);
        Flight relief = sim.State.Flights.FirstOrDefault(f => f.Id == station.FlightId);
        Assert.True(relief != null && relief.Mission?.Kind == MissionKind.Cap && relief.Mission.StationId == station.Id, "the late relief took over the station");
    }

    // The relief is no READY flight: not offered on the contact screen, and the alert line's aircraft are not the relief's.
    public static void AReliefIsNotOfferedInBattleNorTakenByAnAlertLine()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        AlertLine line = sim.Alerts.Add("kadena", Fighter, "AirToAir", 4, out _);
        TurnsHomeIn(sim, flight, over, 60);
        Minutes(sim, 22);
        PendingFlight relief = sim.State.PendingFlights.Single(p => p.StationId == station.Id);
        Assert.True(relief.ReadyAt <= sim.State.Now && !relief.LaunchWhenReady, "(armed and held, waiting for its time)");
        List<PendingFlight> alert = sim.Alerts.Pending(line);
        Assert.True(alert.Sum(p => p.Airframes.Count) == 4 && alert.All(p => p.Airframes.All(a => !relief.Airframes.Contains(a))), "the line keeps its four, none of the relief's");
        var contact = new Engagement { Id = 995, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        var offered = sim.Battles.ArmedInReach(contact, "blue");
        Assert.True(offered.Count > 0 && offered.All(o => o.Pending.AlertLineId == line.Id), "only the line's aircraft are offered");
        Assert.True(!sim.State.Feed.Any(m => m.Text.Contains("armed, waiting to launch") && m.Text.Contains(relief.Callsign)), "no READY toast for a relief");
    }

    // Stopping: a relief arming is cancelled with its weapons and fuel back, the flight on station is left to finish; a relief already
    // flying out keeps the patrol, with no further relief.
    public static void StoppingCancelsTheArmingAndLetsFlightsFinish()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        BaseStock stock = sim.State.StockOf("kadena");
        int ammo = Ammo(stock);
        double fuel = stock.JetFuelT;
        TurnsHomeIn(sim, flight, over, 5);
        sim.Reliefs.Update();
        Assert.True(station.ReliefPendingId != 0 && stock.JetFuelT < fuel, "the relief is arming, drawing on the stock");
        List<Airframe> armingFrames = sim.State.PendingFlights.Single(p => p.StationId == station.Id).Airframes.ToList();
        Assert.True(Ammo(stock) <= ammo, "(weapons drawn)");
        sim.Reliefs.Stop(station);
        Assert.True(Ammo(stock) == ammo && Math.Abs(stock.JetFuelT - fuel) < 1e-6, "weapons and fuel back in the stock");
        Assert.True(!sim.State.PendingFlights.Any() && armingFrames.All(a => a.Status == AirframeStatus.Ready), "the aircraft stood down");
        Assert.True(sim.State.ReliefStations.Count == 0 && flight.Mission?.Kind == MissionKind.Cap && flight.Mission.StationId == 0 && !sim.Missions.IsRelieved(flight), "the flight on station finishes, no longer relieved");
        Minutes(sim, 30);
        Assert.True(!sim.State.PendingFlights.Any(), "no relief armed after");

        // One already flying out keeps the patrol without a further relief.
        CampaignSim sim2 = NewSim();
        var (flight2, station2, over2) = Patrol(sim2);
        TurnsHomeIn(sim2, flight2, over2, 30);
        Flight relief = null;
        for (int i = 0; i < 60 && relief == null; i++)
        {
            Minutes(sim2, 2);
            relief = sim2.State.Flights.FirstOrDefault(f => f.Id == station2.ReliefFlightId && station2.ReliefFlightId != 0);
        }
        Assert.True(relief != null, "(the relief is flying out)");
        sim2.Reliefs.Stop(station2);
        Assert.True(relief.Mission?.Kind == MissionKind.Cap && relief.Mission.StationId == 0 && !relief.Returning, "it keeps flying the patrol");
        Minutes(sim2, 120);
        Assert.True(!sim2.State.PendingFlights.Any(), "and no relief for it");
    }

    // A covered group in port ends the station, told; a relief arming is stood down.
    public static void ACoverTargetInPortEndsTheStation()
    {
        CampaignSim sim = NewSim();
        Flight flight = Eagles(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(Kadena(sim), 0, 60);
        group.Route.Clear();
        Assert.True(sim.Missions.Cover(flight, group, relieved: true) == null, "covering it, relieved");
        ReliefStation station = sim.State.ReliefStations.Single();
        Assert.True(station.Mission.Kind == MissionKind.Cover && station.Mission.TargetId == group.Id, "a Cover station");
        TurnsHomeIn(sim, flight, group.Position, 5);
        sim.Reliefs.Update();
        Assert.True(station.ReliefPendingId != 0, "(a relief arming)");
        int told = sim.State.Feed.Count;
        group.PortId = "white_beach";
        Minutes(sim, 2);
        Assert.True(sim.State.ReliefStations.Count == 0 && !sim.State.PendingFlights.Any(), "the station ended, the relief stood down");
        Assert.True(sim.State.Feed.Skip(told).Any(m => m.Text.Contains("relief ended") && m.Text.Contains("in port")), "told");
    }

    // The flight on station lost in battle: the relief goes at once if one can be armed.
    public static void ALostFlightIsRelievedAtOnce()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        Minutes(sim, 4);
        Assert.True(station.ReliefPendingId == 0 && station.ReliefFlightId == 0, "(the relief is not due yet)");
        sim.State.Flights.Remove(flight);
        Minutes(sim, 2);
        Assert.True(station.FlightId == 0 && station.ReliefPendingId != 0, "the field arms the relief at once");
        for (int i = 0; i < 30 && station.FlightId == 0; i++)
            Minutes(sim, 2);
        Flight relief = sim.State.Flights.FirstOrDefault(f => f.Id == station.FlightId);
        Assert.True(relief != null && relief.Mission?.StationId == station.Id && relief.Airframes.Count == 2, "it took off as soon as armed and is the flight on station");
    }

    // Another order for the flight (a mission, a course, End mission, return to base), or the field lost: the station ends.
    public static void GivingOtherOrdersOrLosingTheFieldEndsTheStation()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(over, 0, 30)) == null, "a new combat air patrol, not relieved");
        Minutes(sim, 2);
        Assert.True(sim.State.ReliefStations.Count == 0 && flight.Mission.StationId == 0, "the old station ended, the new patrol not relieved");

        CampaignSim sim2 = NewSim();
        var (flight2, _, _) = Patrol(sim2);
        sim2.Missions.End(flight2);
        Minutes(sim2, 2);
        Assert.True(sim2.State.ReliefStations.Count == 0, "End mission ends it");

        CampaignSim sim3 = NewSim();
        var (flight3, _, _) = Patrol(sim3);
        flight3.Position = GeoPoint.Offset(Kadena(sim3), 90, 200);
        sim3.Orders.ReturnToBase(flight3);
        Minutes(sim3, 2);
        Assert.True(sim3.State.ReliefStations.Count == 0, "return to base ends it");

        CampaignSim sim4 = NewSim();
        Patrol(sim4);
        sim4.State.BaseOwner["kadena"] = "red";
        Minutes(sim4, 2);
        Assert.True(sim4.State.ReliefStations.Count == 0, "the field lost ends it");
    }

    // (1.0.1 relief, players: "flights keep auto-launching after RTB") The relief flying out sent home, or given another mission, ends the
    // station as for the flight on station: no copy armed in its place.
    public static void TheReliefSentHomeOrRetaskedEndsTheStation()
    {
        foreach (bool home in new[] { true, false })
        {
            CampaignSim sim = NewSim();
            var (flight, station, over) = Patrol(sim);
            TurnsHomeIn(sim, flight, over, 30);
            Flight relief = null;
            for (int i = 0; i < 60 && relief == null; i++)
            {
                Minutes(sim, 2);
                relief = sim.State.Flights.FirstOrDefault(f => f.Id == station.ReliefFlightId && station.ReliefFlightId != 0);
            }
            Assert.True(relief != null, "(the relief is flying out)");
            if (home)
                sim.Orders.ReturnToBase(relief);
            else
                Assert.True(sim.Missions.Cap(relief, GeoPoint.Offset(Kadena(sim), 0, 60)) == null, "(another patrol)");
            Minutes(sim, 2);
            Assert.True(sim.State.ReliefStations.Count == 0, $"{(home ? "sent home" : "other orders")}: the station ended (relief {relief.Id} returning {relief.Returning} {relief.ReturnReason} mission {relief.Mission?.Kind}; station flight {station.FlightId} relief {station.ReliefFlightId} pending {station.ReliefPendingId})");
            Minutes(sim, 120);
            Assert.True(!sim.State.PendingFlights.Any() && sim.State.Flights.Count(f => f.UnitIni == Fighter && !f.Returning && f != relief && f != flight) == 0,
                        $"{(home ? "sent home" : "other orders")}: nothing armed or launched in its place");
        }
    }

    // (1.0.1 relief, players: "no button to cancel arming") AIR OPS's arming row's button: Stop on a relief's arming, Recall on a front
    // support's, Delete on a field's alert line's (a carrier's alert line keeps Cancel), Cancel on any other.
    public static void AnArmingRowsButtonIsWhatStopsIt()
    {
        Assert.True(AirOpsList.StopOf(new PendingFlight { StationId = 3 }, false) == AirOpsList.PendingStop.StopRelief
                    && AirOpsList.StopButton(AirOpsList.PendingStop.StopRelief).Label == "Stop", "a relief's: Stop");
        Assert.True(AirOpsList.StopOf(new PendingFlight { FrontSupportId = 3 }, true) == AirOpsList.PendingStop.Recall
                    && AirOpsList.StopButton(AirOpsList.PendingStop.Recall).Label == "Recall", "a front support's: Recall");
        Assert.True(AirOpsList.StopOf(new PendingFlight { AlertLineId = 3 }, false) == AirOpsList.PendingStop.DeleteLine
                    && AirOpsList.StopButton(AirOpsList.PendingStop.DeleteLine).Label == "Delete", "a field's alert line's: Delete");
        Assert.True(AirOpsList.StopOf(new PendingFlight { AlertLineId = 3 }, true) == AirOpsList.PendingStop.Cancel
                    && AirOpsList.StopOf(new PendingFlight(), false) == AirOpsList.PendingStop.Cancel
                    && AirOpsList.StopButton(AirOpsList.PendingStop.Cancel) == (AirOpsList.CancelLabel, AirOpsList.CancelTip), "any other: Cancel");
    }

    // Stations, their relief arming and the mission tag are saved; an older save loads with none.
    public static void ReliefStationsAreSaved()
    {
        CampaignSim sim = NewSim();
        var (flight, station, over) = Patrol(sim);
        TurnsHomeIn(sim, flight, over, 5);
        Minutes(sim, 2);
        Assert.True(station.ReliefPendingId != 0, "(a relief arming)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 9), CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        ReliefStation again = loaded.ReliefStations.Single();
        Assert.True(again.Id == station.Id && again.BaseId == "kadena" && again.UnitIni == Fighter && again.LoadoutName == "AirToAir" && again.Count == 2
                    && again.FlightId == flight.Id && again.ReliefPendingId == station.ReliefPendingId && again.ReliefCallsign == station.ReliefCallsign
                    && again.Mission.Kind == MissionKind.Cap && GeoPoint.DistanceNm(again.Mission.Point, over) < 0.1, "the station");
        Assert.True(loaded.Flights.Single(f => f.Id == flight.Id).Mission.StationId == station.Id, "the flight's tag");
        Assert.True(loaded.PendingFlights.Single(p => p.StationId == station.Id).Airframes.Count == 2, "the relief's tag");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        // The loaded campaign carries on: the relief launches and takes over as the flight turns home.
        var sim2 = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        sim2.AI.Memory("red").NextPlan = DateTime.MaxValue;
        ReliefStation carried = loaded.ReliefStations.Single();
        for (int i = 0; i < 90 && (carried.FlightId == flight.Id || carried.FlightId == 0); i++)
            Minutes(sim2, 2);
        Assert.True(carried.FlightId != flight.Id && loaded.Flights.Any(f => f.Id == carried.FlightId && f.Mission?.StationId == carried.Id), $"the relief took over after the load (station flight {carried.FlightId}, relief {carried.ReliefFlightId}, pending {carried.ReliefPendingId}, waiting {carried.Waiting}, old returning {loaded.Flights.FirstOrDefault(f => f.Id == flight.Id)?.Returning}, fuel {loaded.Flights.FirstOrDefault(f => f.Id == flight.Id)?.FuelNm:0})");

        // An older save: none of it.
        Newtonsoft.Json.Linq.JObject root = Newtonsoft.Json.Linq.JObject.Parse(saved);
        ((Newtonsoft.Json.Linq.JObject)root["State"]).Remove("ReliefStations");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null && old.ReliefStations.Count == 0, $"an older save loads with no stations ({refused})");
        new CampaignSim(old, sim.Nav, sim.Catalog).Advance(old.Now.AddMinutes(5));
    }

    // ((1.0.1 loadouts) A loadout not in service by the campaign's year is armed by nothing: not a relief's copy, an alert line nor
    // the AI (each arms through AirOperations.Prepare, refused, saying why); an alert line in it is refused as it is drawn; its year come, armed.
    public static void NothingArmsALoadoutNotInServiceYet()
    {
        var catalog = new FixedCatalog();
        CampaignSim sim = TestWorld.NewSim(catalog: catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        int year = sim.State.Now.Year + 1;
        catalog.EditAircraft = a =>
        {
            if (a.IniName == Fighter && a.Loadouts.FirstOrDefault(l => l.Name == "AirToAir") is DynamicCampaignMod.Core.Data.LoadoutSpec l)
                l.Year = year;
        };
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        Assert.True(sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: false, out string refused) == null
                    && refused == $"The AirToAir loadout is not in service before {year}.", $"not armed: {refused}");
        Assert.True(sim.Alerts.Add("kadena", Fighter, "AirToAir", 2, out string line) == null && line != null, $"no alert line in it ({line})");
        Assert.True(sim.Catalog.Aircraft(Fighter).LoadoutsIn(sim.State.Now.Year).All(l => l.Name != "AirToAir"), "(not among the automatic choices)");
        year = sim.State.Now.Year;
        Assert.True(sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: false, out refused) != null, $"its year come: armed ({refused})");
    }
}
