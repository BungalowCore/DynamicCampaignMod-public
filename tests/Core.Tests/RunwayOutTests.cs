using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24.1, B1) A field whose runway is out (BaseStrikes.RunwayOut) launches nothing, for both sides: not the player's LAUNCH, nor an
// alert line's auto intercept, a relief, a sortie into a contact, the AI's strikes and intercepts. Flights still land there, and its
// aircraft still arm and turn round (twice as slowly, as before). A carrier's deck is no field's runway.
internal static class RunwayOutTests
{
    private const string Fighter = "usaf_f-15c";

    private static CampaignSim NewSim()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static void RunwayOut(CampaignSim sim, string field, double hours = 30) => sim.State.RunwayDamagedUntil[field] = sim.State.Now.AddHours(hours);

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    private static List<Flight> Eagles(CampaignSim sim) => sim.State.Flights.Where(f => f.SideId == "blue" && f.UnitIni == Fighter).ToList();

    // The player's LAUNCH is refused while the runway is out, with the reason and nothing changed; READY still arms; the same launch
    // goes once the runway is back.
    public static void APlayerLaunchIsRefusedWhileTheRunwayIsOut()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        RunwayOut(sim, "kadena");
        string text = BaseStrikes.RunwayOutText(sim.State, "kadena");
        Assert.True(BaseStrikes.RunwayOut(sim.State, "kadena") && !BaseStrikes.RunwayOut(sim.State, "andersen") && text != null && text.StartsWith("Runway out until "), $"the helper: {text}");

        PendingFlight pending = sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"READY still arms: {refused}");
        Minutes(sim, 40);
        Assert.True(pending.Airframes.All(a => a.Status == AirframeStatus.Armed), "armed (slower: arming goes on)");
        Assert.True(sim.Air.LaunchRefused(pending) == text, "the launch's refusal is the helper's text");
        string why = sim.Air.Launch(pending);
        Assert.True(why == text && !pending.LaunchWhenReady && sim.State.PendingFlights.Contains(pending), $"LAUNCH refused: {why}");
        Minutes(sim, 20);
        Assert.True(Eagles(sim).Count == 0 && sim.State.PendingFlights.Contains(pending), "nothing took off");

        // A launch wanted before the runway went out (LaunchWhenReady) waits armed too, and goes once it is back.
        PendingFlight waiting = sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 2", launchWhenReady: true, out _);
        Minutes(sim, 40);
        Assert.True(Eagles(sim).Count == 0 && sim.State.PendingFlights.Contains(waiting), "an armed LAUNCH flight holds");

        sim.State.RunwayDamagedUntil.Clear();
        Assert.True(sim.Air.LaunchRefused(pending) == null && sim.Air.Launch(pending) == null, "launched once the runway is back");
        Minutes(sim, 4);
        Assert.True(Eagles(sim).Count == 2 && Eagles(sim).All(f => f.Airframes.Count == 2), "both flights are up");
    }

    // Landing at the field goes on, and so do maintenance (twice as long) and arming.
    public static void LandingAndMaintenanceGoOnWithTheRunwayOut()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _);
        for (int i = 0; i < 30 && Eagles(sim).Count == 0; i++)
            Minutes(sim, 10);
        Flight flight = Eagles(sim).Single();
        RunwayOut(sim, "kadena");
        sim.Air.ReturnToBase(flight, "test");
        for (int i = 0; i < 20 && sim.State.Flights.Contains(flight); i++)
            Minutes(sim, 6);
        Assert.True(!sim.State.Flights.Contains(flight), "the flight landed at the field whose runway is out");
        LoadoutSpec loadout = sim.Catalog.Aircraft(Fighter).Loadout("AirToAir");
        List<Airframe> back = eagles.Airframes.Where(a => a.Status == AirframeStatus.Maintenance).ToList();
        Assert.True(back.Count == 2, $"both in maintenance ({back.Count})");
        Assert.True(back.All(a => (a.Until - sim.State.Now).TotalMinutes > loadout.CoolDownMinutes * 1.5 - 12), "the turnaround is doubled, as it was");
    }

    // A line keeps arming (set higher, the field arms more) but its auto intercept launches nothing, and the raid is not counted as met:
    // once the runway is back it goes.
    public static void AnAlertLineKeepsArmingButDoesNotLaunch()
    {
        CampaignSim sim = NewSim();
        AlertLine line = sim.Alerts.Add("kadena", Fighter, "AirToAir", 2, out _);
        line.AutoIntercept = true;
        Minutes(sim, 30);
        Assert.True(sim.Alerts.Armed(line) == 2, "armed");
        RunwayOut(sim, "kadena");
        sim.Alerts.SetCount(line, 4);
        Assert.True(sim.Alerts.Held(line) == 4, "arming goes on: two more");

        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        var raid = new Flight
        {
            Id = sim.State.NextId(), Name = "Raid 1", SideId = "red", UnitIni = "wp_tu-22m2", LoadoutName = "AntiShip", SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            Position = GeoPoint.Offset(kadena, 90, 400), Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "kadena", Point = kadena },
        };
        sim.State.Flights.Add(raid);
        Minutes(sim, 30);
        sim.State.NextAlertLook = DateTime.MinValue;
        sim.Alerts.Update();
        Assert.True(Eagles(sim).Count == 0 && sim.State.AlertSorties.Count == 0 && !sim.State.AlertRaidsMet.Contains(raid.Id), "the line holds: nothing launched, the raid not met");
        Assert.True(sim.Alerts.Held(line) == 4, "the line stays full");

        sim.State.RunwayDamagedUntil.Clear();
        sim.State.NextAlertLook = DateTime.MinValue;
        sim.Alerts.Update();
        Assert.True(Eagles(sim).Count == 1 && sim.State.AlertSorties.Count == 1, "launched once the runway is back");
    }

    // A relief that can't launch waits, armed, and tries again each step; told once; it goes when the runway is back.
    public static void AReliefWaitsForTheRunway()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        for (int i = 0; i < 12 && Eagles(sim).Count == 0; i++)
            Minutes(sim, 10);
        Flight flight = Eagles(sim).Single();
        GeoPoint over = GeoPoint.Offset(sim.State.Position(sim.State.Base("kadena")), 90, 250);
        Assert.True(sim.Missions.Cap(flight, over, relieved: true) == null, "on combat air patrol");
        ReliefStation station = sim.State.ReliefStations.Single();
        RunwayOut(sim, "kadena");
        flight.FuelNm = GeoPoint.DistanceNm(over, sim.State.Position(sim.State.Base("kadena"))) + AirOperations.ReserveNm(flight) + flight.SpeedKnots * 30 / 60;
        int told = sim.State.Feed.Count;
        Minutes(sim, 200);
        PendingFlight pending = sim.State.PendingFlights.FirstOrDefault(p => p.Id == station.ReliefPendingId);
        Assert.True(station.ReliefFlightId == 0 && pending != null && pending.Airframes.All(a => a.Status == AirframeStatus.Armed), "the relief armed, held on the ground");
        Assert.True(sim.Reliefs.Describe(station).Contains("runway out"), sim.Reliefs.Describe(station));
        Assert.True(sim.State.Feed.Skip(told).Count(m => m.Text.Contains("can't take off")) == 1, "told once");

        sim.State.RunwayDamagedUntil.Clear();
        Minutes(sim, 6);
        Assert.True(station.ReliefFlightId != 0 || station.FlightId != flight.Id, "the relief took off and flies the patrol");
    }

    // The AI plans nothing from a field with its runway out: no interception, no strike; the same plan goes once it is back.
    public static void TheAiLaunchesNothingFromAFieldWithItsRunwayOut()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment").BaseId = "knevichi";
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        GeoPoint knevichi = sim.State.Position(sim.State.Base("knevichi"));

        // A raid of ours closing on Knevichi: its fighters are scrambled at it, but not with the runway out.
        Squadron blueEagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(blueEagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        for (int i = 0; i < 12 && Eagles(sim).Count == 0; i++)
            Minutes(sim, 10);
        Flight eagles = Eagles(sim).Single();
        eagles.Route.Clear();
        void Look(double nm)
        {
            eagles.Position = GeoPoint.Offset(knevichi, 180, nm);
            sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
            sim.AI.Memory("red").NextPlan = sim.State.Now.AddHours(1);
            sim.AI.Memory("red").NextReact = sim.State.Now;
            sim.AI.Update();
        }
        List<AirMissionTask> Intercepts() => sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Intercept).ToList();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red"))
            RunwayOut(sim, b.id);
        int pendingBefore = sim.State.PendingFlights.Count;
        Look(200);
        Look(170);
        Assert.True(Intercepts().Count == 0 && sim.State.PendingFlights.Count == pendingBefore, "no interception, nothing armed, with the runways out");

        sim.State.RunwayDamagedUntil.Clear();
        Look(160);
        Look(140);
        Assert.True(Intercepts().Count > 0, "the interception is planned once they are back");

        // A task planned before the runway went out is not launched, and one armed meanwhile is stood down.
        CampaignSim ai = TestWorld.NewSim();
        ai.AI.Memory("red").NextPlan = DateTime.MaxValue;
        Squadron backfires = ai.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => a.UnitIni == "wp_tu-22m2"));
        var task = new AirMissionTask { Mission = AirMission.Search, SquadronId = backfires.Id, UnitIni = "wp_tu-22m2", LoadoutName = "AntiShip", Callsign = "Raid 9", Count = 2, Point = knevichi };
        ai.AI.Memory("red").Tasks.Add(task);
        RunwayOut(ai, backfires.BaseId);
        ai.AI.Update();
        Assert.True(!ai.AI.Memory("red").Tasks.Contains(task) && task.Failed && !ai.State.PendingFlights.Any(p => p.Callsign == "Raid 9"), "a planned launch is dropped, nothing armed");
    }

    // The AI's strike on a group: planned from a field whose runway is out? No. From one whose runway is fine, yes.
    public static void TheAiStrikesOnlyFromFieldsWithARunway()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment").BaseId = "knevichi";
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "blue"))
            squadron.BaseId = "andersen";
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base("vladivostok")), 150, 200);
        flotilla.Route.Clear();
        DailyStrikeTests.AnyTimeToday(sim);
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red"))
            RunwayOut(sim, b.id);
        void Plan()
        {
            sim.AI.Memory("red").NextPlan = sim.State.Now;
            sim.AI.Update();
        }
        List<AirMissionTask> Strikes() => sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike).ToList();
        Plan();
        Assert.True(Strikes().Count == 0 && !sim.State.PendingFlights.Any(p => sim.State.Squadron(p.SquadronId)?.SideId == "red"), "no strike from fields with their runways out");
        sim.State.RunwayDamagedUntil.Clear();
        Plan();
        Assert.True(Strikes().Any(t => t.TargetId == flotilla.Id), "the strike is planned with the runways back");
    }

    // The contact screen offers no aircraft of a field whose runway is out (idle or armed), the others' stay; and a carrier's deck
    // is never held by a field's runway.
    public static void TheContactScreenAndTheDecksIgnoreOrSkipAsTheyShould()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        var engagement = new Engagement { Id = sim.State.NextId(), Point = kadena, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        PendingFlight armed = sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Eagle 1", launchWhenReady: false, out _);
        Minutes(sim, 30);
        Assert.True(sim.Battles.AirfieldsInReach(engagement, "blue").Any(f => f.Squadron == eagles) && sim.Battles.ArmedInReach(engagement, "blue").Any(f => f.Pending == armed), "offered");

        RunwayOut(sim, "kadena");
        Assert.True(!sim.Battles.AirfieldsInReach(engagement, "blue").Any(f => f.Squadron.BaseId == "kadena"), "idle aircraft not offered");
        Assert.True(!sim.Battles.ArmedInReach(engagement, "blue").Any(f => f.Squadron.BaseId == "kadena"), "armed aircraft not offered");
        BaseDefinition other = sim.State.Definition.bases.First(b => b.id != "kadena" && sim.State.OwnerOf(b.id) == "blue" && sim.State.Squadrons.Any(s => s.BaseId == b.id));
        Assert.True(sim.Battles.AirfieldsInReach(new Engagement { Point = sim.State.Position(other), PlayerSideId = "blue", EnemySideId = "red" }, "blue").Any(f => f.Squadron.BaseId == other.id),
                    "another field's aircraft are");

        // A carrier's flight (a hull, not a field's squadron) is never refused for a runway.
        var deck = new PendingFlight { Id = sim.State.NextId(), SquadronId = 0, CarrierHullId = 7, UnitIni = Fighter };
        Assert.True(sim.Air.LaunchRefused(deck) == null, "a carrier's deck is no field runway");
    }
}
