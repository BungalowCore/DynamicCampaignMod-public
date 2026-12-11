using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.24.3, the AI's raids: an anti-ship raid needs a spotter holding its target (a recon or patrol
// aircraft, a ship group or a submarine of its side), it sends a recon aircraft at a target it wants to strike with none on it, a
// spotter keeps its contact in a battle from an orbit outside the target's SAMs, and recon aircraft weigh x3 in its orders while a
// front is short of them. (Escorts: AirAiTests.AiEscortsRaidsWhenFightersReach; the spotter in a battle: AiInBattleTests.)
internal static class RaidTests
{
    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    // Red's fog of war on (a spotter means something only then); a blue flotilla put at sea 200 nm off Vladivostok, known to red as
    // a contact (identified) and not yet held by any spotter.
    private static (CampaignSim Sim, TaskForce Flotilla) Known()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        // (The Bear regiment moved up to Knevichi, its stores with it: the test world's Bears reach a third of 1,500 nm only.)
        sim.State.Squadrons.First(s => s.Name == "Bear Regiment").BaseId = "knevichi";
        Logistics.AddAircraftStores(sim.State.StockOf("knevichi"), sim.Catalog, sim.Catalog.Aircraft("wp_tu-95rt"), 8);
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(At(sim, "vladivostok"), 150, 200);
        flotilla.Route.Clear();
        sim.State.IntelOf("red").Contacts[flotilla.Id] = new Contact
        {
            MoverId = flotilla.Id, Kind = ContactKind.Surface, Position = flotilla.Position, LastSeen = sim.State.Now, Count = flotilla.Ships.Count,
            Identified = true, Source = "test", FixPosition = flotilla.Position, FixTime = sim.State.Now,
        };
        DailyStrikeTests.AnyTimeToday(sim);
        return (sim, flotilla);
    }

    private static void Plan(CampaignSim sim)
    {
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.AI.Update();
    }

    private static List<AirMissionTask> Missions(CampaignSim sim, AirMission mission, TaskForce target) =>
        sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Where(t => t.Mission == mission && t.TargetId == target.Id).ToList();

    // No raid without a spotter on the target; the AI sends a recon aircraft of its own at it instead (one, not another each round),
    // and a spotter's hold older than an hour is no hold.
    public static void ARaidWaitsForASpotterAndTheAiSendsOne()
    {
        var (sim, flotilla) = Known();
        Plan(sim);
        Assert.True(Missions(sim, AirMission.Strike, flotilla).Count == 0 && !sim.AI.Memory("red").Struck.ContainsKey(flotilla.Id), "no raid with no spotter on the flotilla");
        List<AirMissionTask> spotters = Missions(sim, AirMission.Spot, flotilla);
        Squadron bears = sim.State.Squadrons.First(s => s.Name == "Bear Regiment");
        Assert.True(spotters.Count == 1 && spotters[0].Count == 1 && spotters[0].SquadronId == bears.Id, $"a recon aircraft sent to shadow it ({spotters.Count})");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Plan(sim);
        Assert.True(Missions(sim, AirMission.Spot, flotilla).Count == 1 && Missions(sim, AirMission.Strike, flotilla).Count == 0, "not a second spotter, nor a raid, half an hour on");

        var (old, stale) = Known();
        old.State.IntelOf("red").Spotted[stale.Id] = old.State.Now.AddHours(-SideView.SpottedHours - 0.5);
        Plan(old);
        Assert.True(Missions(old, AirMission.Strike, stale).Count == 0 && Missions(old, AirMission.Spot, stale).Count == 1, "held over an hour ago: no raid, a spotter again");
    }

    // The raid goes once a recon aircraft, a ship group or a submarine of red's holds the flotilla on its own sensors (Detection puts
    // it in SideIntel.Spotted), and does not for a fighter, which sees it too, nor a recon aircraft out of its sensors' reach.
    public static void ARaidGoesWhenAReconAircraftAShipOrASubmarineHoldsTheTarget()
    {
        void Holds(string what, Action<CampaignSim, TaskForce> put, bool counts)
        {
            var (sim, flotilla) = Known();
            put(sim, flotilla);
            sim.Detection.Update();
            Assert.True(sim.State.IntelOf("red").Spotted.ContainsKey(flotilla.Id) == counts, $"{what}: held = {counts}");
            Plan(sim);
            Assert.True((Missions(sim, AirMission.Strike, flotilla).Count == 1) == counts, $"{what}: the raid {(counts ? "goes" : "waits")}");
            Assert.True((Missions(sim, AirMission.Spot, flotilla).Count == 1) != counts, $"{what}: {(counts ? "no spotter needed" : "a spotter sent")}");
        }
        Flight Red(CampaignSim sim, string name, string unit, string loadout, TaskForce near, double nm) => new Flight
        {
            Id = sim.State.NextId(), Name = name, SideId = "red", Nation = "Soviet", UnitIni = unit, LoadoutName = loadout,
            Position = GeoPoint.Offset(near.Position, 270, nm), FuelNm = 2000, MaxFuelNm = 2000, SpeedKnots = 300,
        };
        Holds("a recon aircraft", (s, f) => s.State.Flights.Add(Red(s, "Bear 1", "wp_tu-95rt", "Recon", f, 120)), true);
        Holds("a patrol aircraft", (s, f) => s.State.Flights.Add(Red(s, "Bear 2", "wp_tu-142m", "AirToAir", f, 60)), true);
        Holds("a ship group", (s, f) =>
        {
            TaskForce frunze = s.State.TaskForces.First(t => t.Name == "Frunze Group");
            s.Orders.Sortie(frunze);
            frunze.Position = GeoPoint.Offset(f.Position, 270, 40);
            frunze.Route.Clear();
        }, true);
        Holds("a submarine", (s, f) =>
        {
            TaskForce boats = s.State.TaskForces.First(t => t.Name == "Sovgavan Submarine Brigade");
            s.Orders.Sortie(boats);
            boats.Position = GeoPoint.Offset(f.Position, 270, 15);
            boats.Route.Clear();
        }, true);
        Holds("a fighter", (s, f) => s.State.Flights.Add(Red(s, "Flanker 1", "wp_su-15", "AirToAir", f, 20)), false);
        Holds("a recon aircraft out of reach", (s, f) => s.State.Flights.Add(Red(s, "Bear 3", "wp_tu-95rt", "Recon", f, 400)), false);
    }

    // A spotter in a battle flies a box orbit outside its target's SAM reach (Battles.SpotterOrbit), not a waypoint over it.
    public static void ASpotterOrbitsOutsideTheTargetsReach()
    {
        var group = new GeoPoint(25, 135);
        GeoPoint from = GeoPoint.Offset(group, 270, 150);
        List<GeoPoint> orbit = Battles.SpotterOrbit(group, from);
        Assert.True(orbit.Count == 4, "a box of four");
        double nearest = orbit.Min(p => GeoPoint.DistanceNm(p, group));
        Assert.True(nearest >= Commander.SpotterOffNm - Battles.SpotterLegNm - 0.5 && nearest > 60, $"its nearest corner {nearest:0} nm from the group");
        Assert.True(orbit.All(p => GeoPoint.DistanceNm(p, from) < GeoPoint.DistanceNm(group, from)), "on the spotter's side of the group");
    }

    // The holds are saved and loaded with the rest of the intel (an older save has none: the field starts empty).
    public static void TheSpottedHoldsSurviveASave()
    {
        var (sim, flotilla) = Known();
        sim.State.IntelOf("red").Spotted[flotilla.Id] = sim.State.Now;
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 10),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out _);
        Assert.True(loaded.IntelOf("red").Spotted.TryGetValue(flotilla.Id, out DateTime held) && held == sim.State.Now, "the hold kept");
    }

    // --- After the first in-game test ---

    // A Tu-95RT of red's on a search 120 nm from the flotilla sees it (Detection records which unit holds a group: SideIntel.SpottedBy), the
    // raid goes on that sighting, and the recon's task switches from the search to shadowing the flotilla (AirMission.Spot), its clock
    // for going home started again; a ship group holding the group it is not retasked, and a recon on some other mission is left to it.
    public static void TheReconWhoseSightingLaunchesARaidStaysOnTheTarget()
    {
        Flight Recon(CampaignSim s, TaskForce near, AirMission mission, out AirMissionTask task)
        {
            // ((1.0.1, the squadron rule for every side) Red's Tu-95RTs: the Bear Regiment's own squadron of the type since its start.)
            Squadron bears = s.State.Squadrons.First(q => q.SideId == "red" && q.Airframes.Any(a => a.UnitIni == "wp_tu-95rt"));
            Airframe airframe = bears.Airframes.First(a => a.Status == AirframeStatus.Ready && a.UnitIni == "wp_tu-95rt");
            airframe.Status = AirframeStatus.Airborne;
            var flight = new Flight
            {
                Id = s.State.NextId(), Name = "Bear 1", SideId = "red", Nation = "Soviet", UnitIni = "wp_tu-95rt", LoadoutName = "Recon", SquadronId = bears.Id,
                Position = GeoPoint.Offset(near.Position, 270, 120), FuelNm = 2000, MaxFuelNm = 2000, SpeedKnots = 300,
            };
            flight.Airframes.Add(airframe);
            s.State.Flights.Add(flight);
            task = new AirMissionTask
            {
                Id = s.State.NextId(), Mission = mission, MoverId = flight.Id, SquadronId = bears.Id, UnitIni = flight.UnitIni, LoadoutName = "Recon", Count = 1,
                Point = flight.Position, Launched = true, UpSince = s.State.Now.AddHours(-1),
            };
            s.AI.Memory("red").Tasks.Add(task);
            return flight;
        }

        var (sim, flotilla) = Known();
        Flight bear = Recon(sim, flotilla, AirMission.Search, out AirMissionTask search);
        sim.Detection.Update();
        SideIntel intel = sim.State.IntelOf("red");
        Assert.True(intel.SpottedBy.TryGetValue(flotilla.Id, out int holder) && holder == bear.Id, "the recon aircraft is the one recorded as holding the flotilla");
        DateTime was = search.UpSince;
        Plan(sim);
        Assert.True(Missions(sim, AirMission.Strike, flotilla).Count == 1, "the raid goes on its sighting");
        Assert.True(search.Mission == AirMission.Spot && search.TargetId == flotilla.Id && search.UpSince > was && search.UpSince == sim.State.Now,
                    $"the search is now a spot on the flotilla ({search.Mission}, target {search.TargetId}), its clock from now");

        // A ship group that holds the flotilla, and no aircraft: nothing retasked (the Tu-95 out of reach, on its search).
        var (ships, target) = Known();
        Flight far = Recon(ships, target, AirMission.Search, out AirMissionTask farSearch);
        far.Position = GeoPoint.Offset(target.Position, 270, 600);
        TaskForce frunze = ships.State.TaskForces.First(t => t.Name == "Frunze Group");
        ships.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(target.Position, 270, 40);
        frunze.Route.Clear();
        ships.Detection.Update();
        Assert.True(ships.State.IntelOf("red").SpottedBy.TryGetValue(target.Id, out int by) && by == frunze.Id, "the ship group is the holder");
        Plan(ships);
        Assert.True(Missions(ships, AirMission.Strike, target).Count == 1 && farSearch.Mission == AirMission.Search, "the raid goes, the recon out of reach stays on its search");

        // A recon on a mission other than a search (here already shadowing another group) is left alone.
        var (busy, other) = Known();
        Flight shadow = Recon(busy, other, AirMission.Spot, out AirMissionTask spot);
        spot.TargetId = 4242;
        busy.Detection.Update();
        Plan(busy);
        Assert.True(spot.Mission == AirMission.Spot && spot.TargetId == 4242, "a spotter on another group is not taken from it");
    }

    // The holder is kept with the rest of the intel (an older save has none).
    public static void TheHolderOfAGroupSurvivesASave()
    {
        var (sim, flotilla) = Known();
        sim.State.IntelOf("red").SpottedBy[flotilla.Id] = 77;
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 10),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out _);
        Assert.True(loaded.IntelOf("red").SpottedBy.TryGetValue(flotilla.Id, out int holder) && holder == 77, "the holder kept");
    }
}
