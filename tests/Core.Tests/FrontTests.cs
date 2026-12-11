using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The enemy AI's work at the front (0.19): its depots, its lost ports, the player's submarines,
// blockades, scouting, forward basing (Commander, CommanderFront.cs).
internal static class FrontTests
{
    private static BaseDefinition Base(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // A group sortied and stopped at sea at a point.
    private static void AtSea(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
    }

    private static void Plan(CampaignSim sim)
    {
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
    }

    // A red depot keeps a guard: with none in port there (the Minsk group out), a free group at sea is put on a guard
    // station off it. An enemy group 400 nm from it (further than a base's ThreatNm) is met, as defending a depot.
    public static void TheAiGuardsItsDepots()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.Base("vladivostok").depot = true);
        SideAiState red = sim.AI.Memory("red");
        TaskForce minsk = Group(sim, "Minsk Group");
        AtSea(sim, minsk, GeoPoint.Offset(sim.State.Position(Base(sim, "vladivostok")), 180, 60));
        Plan(sim);
        Assert.True(red.Tasks.OfType<StationTask>().Any(s => s.Guard && s.AnchorId == "vladivostok"), "a guard off Vladivostok: "
            + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
        // A guard stays one: the front's other work doesn't take it, round after round.
        for (int round = 0; round < 3; round++)
            Plan(sim);
        Assert.True(red.TaskOf(minsk.Id) is StationTask { Guard: true }, $"still guarding ({red.TaskOf(minsk.Id)?.Describe(sim.State)})");

        TaskForce flotilla = Group(sim, "Escort Flotilla 3");
        AtSea(sim, flotilla, GeoPoint.Offset(sim.State.Position(Base(sim, "vladivostok")), 150, 400));
        Plan(sim);
        Assert.True(red.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == flotilla.Id && t.Why == "defending a depot"),
            "the flotilla 400 nm off the depot met: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
    }

    // A red port the player took is retaken first and at once: in the first days (no landing yet otherwise), the
    // landing sails for it, and a light group scouts ahead of it.
    public static void TheAiRetakesItsLostPortsFirst()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            // (Six battalions in the Amphibious Group, 0.20: its landing ships' lift.)
            c.ground.lift["wp_bdk_ivan_rogov"] = 2;
            c.ground.lift["wp_bdk_ropucha"] = 2;
            // ((Rework P2) No game master: its landing ships kept at four a front (AI/Cast) change the landings this test times.)
            c.ai.gameMaster = false;
        });
        sim.Invasions.Capture(Base(sim, "nakhodka"), "blue", new List<GroundUnit>());
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue"))
            sim.State.Garrisons[b.id] = 1;
        // (0.22: it waits for the escort it calls in, from Vladivostok next door: hours.)
        SideAiState red = sim.AI.Memory("red");
        Plan(sim);
        for (int hour = 0; hour < 24 && !red.Tasks.OfType<InvasionTask>().Any(); hour++)
        {
            for (int step = 0; step < 6; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(10));
            }
        }
        InvasionTask landing = red.Tasks.OfType<InvasionTask>().FirstOrDefault();
        Assert.True(landing != null && landing.BaseId == "nakhodka", $"Nakhodka retaken first, on day one ({landing?.BaseId}): " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
        Assert.True(red.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Scout && l.Name.Contains("Nakhodka")),
            "a scout ahead: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
    }

    // Red learns of a blue submarine in the Yellow Sea (ocean surveillance, by chance, within a day or so) and sends ASW ships (the
    // North Sea Fleet's destroyers) after it. (0.25: enemy aircraft do not create a contact with a sub; it sent patrol
    // aircraft first, off Kamchatka the Tu-142s at Yelizovo; they could never meet the player's boats now, Commander.AirHunts.)
    public static void TheAiLearnsOfAndHuntsSubmarines()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState red = sim.AI.Memory("red");
        TaskForce boat = Group(sim, "Submarine Flotilla 1");
        AtSea(sim, boat, GeoPoint.Offset(sim.State.Position(Base(sim, "qingdao")), 120, 150));
        for (int hour = 0; hour < 48 && !red.SubLeads.Any(l => l.MoverId == boat.Id); hour++)
        {
            sim.Advance(sim.State.Now.AddHours(1));
            boat.Route.Clear();
            Plan(sim);
        }
        SubLead lead = red.SubLeads.FirstOrDefault(l => l.MoverId == boat.Id);
        Assert.True(lead != null && GeoPoint.DistanceNm(lead.At, boat.Position) <= lead.RadiusNm + 30, $"a lead on it ({lead?.Source}, {lead?.RadiusNm} nm)");
        Assert.True(lead.Hunted && (red.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == boat.Id && !t.Homeward)
                                    || red.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Hunt && l.Lane == LaneTask.Hunt + ":" + boat.Id)),
            "ships after it: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
        Assert.True(!red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Search && GeoPoint.DistanceNm(t.Point, lead.At) < 100),
            "no aircraft: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
    }

    // (0.23.1) Red's ocean surveillance watches only SurveillanceNm (300) of its pre-war naval bases and its
    // bastions: in two days, no surveillance lead on a boat 450 nm off Petropavlovsk (inside the old 900), nor on one 100 nm off
    // Chinhae, a port of blue's red holds.
    public static void NoSurveillanceFarOutOrOffTakenPorts()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState red = sim.AI.Memory("red");
        sim.State.BaseOwner["chinhae"] = "red";
        TaskForce far = Group(sim, "Submarine Flotilla 1"), taken = Group(sim, "SUBRON 15");
        AtSea(sim, far, GeoPoint.Offset(sim.State.Position(Base(sim, "petropavlovsk")), 150, 450));
        AtSea(sim, taken, GeoPoint.Offset(sim.State.Position(Base(sim, "chinhae")), 200, 100));
        var watched = sim.State.Definition.bases.Where(b => b.side == "red" && !b.captured && b.kind == BaseKind.NavalBase).Select(b => sim.State.Position(b))
            .Concat(sim.State.Definition.patrols.Where(p => p.hold).SelectMany(p => p.points.Select(x => new GeoPoint(x[0], x[1])))).ToList();
        Assert.True(watched.Min(p => GeoPoint.DistanceNm(p, far.Position)) > Commander.SurveillanceNm && watched.Min(p => GeoPoint.DistanceNm(p, taken.Position)) > Commander.SurveillanceNm,
            "both outside red's watched waters");
        for (int hour = 0; hour < 48; hour++)
        {
            sim.Advance(sim.State.Now.AddHours(1));
            far.Route.Clear();
            taken.Route.Clear();
            Plan(sim);
            Assert.True(!red.SubLeads.Any(l => (l.MoverId == far.Id || l.MoverId == taken.Id) && l.Source == "ocean surveillance"),
                $"no surveillance lead ({string.Join(", ", red.SubLeads.Select(l => l.Source))})");
        }
    }

    // A timed box (a search, a scouting sweep) lasts its hours once there, not from when it was given.
    public static void TimedBoxesCountFromArrival()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState red = sim.AI.Memory("red");
        TaskForce minsk = Group(sim, "Minsk Group");
        GeoPoint at = GeoPoint.Offset(sim.State.Position(Base(sim, "vladivostok")), 180, 60);
        AtSea(sim, minsk, at);
        GeoPoint box = GeoPoint.Offset(at, 180, 60);
        var task = new LaneTask { MoverId = minsk.Id, Kind = LaneTask.Scout, Lane = "scout:test", Name = "test", Center = box, Hours = 2, Since = sim.State.Now };
        task.Points.Add(box);
        red.Tasks.Add(task);
        red.NextPlan = sim.State.Now.AddDays(10);
        for (int step = 0; step < 6 * 6 && task.Until == default; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(task.Until != default && GeoPoint.DistanceNm(minsk.Position, box) <= LaneTask.HoldNm, "there, its time started");
        System.DateTime until = task.Until;
        sim.Advance(until.AddMinutes(-10));
        Assert.True(red.Tasks.Contains(task), "on station for its hours");
        sim.Advance(until.AddMinutes(10));
        Assert.True(!red.Tasks.Contains(task), "then over");
    }

    // Blockades: a surface group off blue's "next" port (not a depot), a submarine off any port (a depot first).
    public static void TheAiBlockadesThePlayersPorts()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            c.Base("guam").depot = true;
            c.forces.Add(new ForceDefinition { name = "Free Boat", side = "red", @base = "vladivostok", type = ForceType.Surface, units = { "wp_ssn_victor3" } });
        });
        Plan(sim);
        SideAiState red = sim.AI.Memory("red");
        string Said() => string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State)));
        LaneTask surface = red.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.Blockade);
        LaneTask boat = red.Tasks.OfType<LaneTask>().FirstOrDefault(l => l.Kind == LaneTask.SubBlockade);
        Assert.True(surface != null && !sim.State.IsDepot(Base(sim, surface.Lane.Split(':')[1])), $"a surface blockade, not of a depot: {Said()}");
        Assert.True(boat != null && sim.State.IsDepot(Base(sim, boat.Lane.Split(':')[1])), $"a submarine blockading a depot: {Said()}");
        Assert.True(sim.State.TaskForces.First(t => t.Id == surface.MoverId).Ships.Count >= 2, "two ships at least");
    }
}
