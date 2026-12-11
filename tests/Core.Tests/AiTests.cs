using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class AiTests
{
    public static void AirRolesFollowTheGameLoadoutNames()
    {
        (string Loadout, AirRole Role)[] cases =
        {
            ("AirToAir", AirRole.AirSuperiority), ("AirToAirLongRange", AirRole.AirSuperiority), ("AirToAirIntercept", AirRole.AirSuperiority),
            ("Gun", AirRole.AirSuperiority), ("Strike", AirRole.Strike), ("StrikePrecision", AirRole.Strike), ("CAS", AirRole.Strike),
            ("AntiArmor", AirRole.Strike), ("LandAttack", AirRole.Strike), ("AntiShip", AirRole.AntiShip), ("AntiShipHeavy", AirRole.AntiShip),
            ("SEAD", AirRole.Sead), ("SEADLongRange", AirRole.Sead), ("ASW", AirRole.Asw), ("ASWHunterLight", AirRole.Asw),
            ("Recon", AirRole.Recon), ("AEW", AirRole.Support), ("EW", AirRole.Support), ("Tanker", AirRole.Support),
            ("Ferry", AirRole.Other), ("Empty", AirRole.Other), (null, AirRole.Other),
        };
        foreach (var (loadout, role) in cases)
            Assert.True(AirRoles.Of(loadout) == role, $"{loadout ?? "null"} should be {role}, is {AirRoles.Of(loadout)}");
    }

    // The standing patrols of campaign.json are the AI's first orders: out of port and round their points.
    public static void EnemyAiSailsItsStandingPatrols()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddMinutes(1));
        SideAiState red = sim.AI.Memory("red");
        Assert.True(red.Tasks.OfType<PatrolTask>().Count() == TestWorld.Campaign.patrols.Count, "one patrol task per standing patrol");
        for (int hour = 0; hour < 96; hour++)
            sim.Advance(sim.State.Now.AddHours(1));
        foreach (PatrolTask patrol in red.Tasks.OfType<PatrolTask>())
        {
            TaskForce taskForce = sim.State.TaskForces.First(t => t.Id == patrol.MoverId);
            Assert.True(taskForce.AtSea && taskForce.Route.Count > 0, $"{taskForce.Name} should still be patrolling after 4 days");
        }
        Assert.True(red.Tasks.OfType<PatrolTask>().Count() == TestWorld.Campaign.patrols.Count, "patrol tasks kept");
    }

    public static void AiNeverCommandsThePlayersSide()
    {
        CampaignSim sim = TestWorld.NewSim();
        for (int hour = 0; hour < 3; hour++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(!sim.State.AiSides.ContainsKey("blue"), "no AI for the player's side");
        Assert.True(sim.State.AiSides.ContainsKey("red"), "AI for the enemy");
    }

    public static void AiDropsTheTaskOfALostForce()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddMinutes(1));
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Assert.True(sim.AI.Memory("red").TaskOf(frunze.Id) != null, "Frunze Group patrols");
        sim.State.TaskForces.Remove(frunze);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.AI.Memory("red").TaskOf(frunze.Id) == null, "task gone with the force");
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(sim.AI.Memory("red").TaskOf(frunze.Id) == null, "not given again at the next planning round");
    }

    // A patrol low on fuel goes to the nearest friendly naval base, stays until refuelled and rearmed, then
    // sails its patrol again.
    public static void PatrolsGoHomeToResupply()
    {
        CampaignSim sim = TestWorld.NewSim();
        for (int hour = 0; hour < 6; hour++)
            sim.Advance(sim.State.Now.AddHours(1));
        PatrolTask patrol = sim.AI.Memory("red").Tasks.OfType<PatrolTask>().First();
        TaskForce taskForce = sim.State.TaskForces.First(t => t.Id == patrol.MoverId);
        Assert.True(taskForce.AtSea, $"{taskForce.Name} out on patrol");
        foreach (Hull ship in taskForce.Ships)
            ship.Fuel = 0.2;
        taskForce.Ships[0].Ammo["ssm"] = 0;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(patrol.Resupplying && taskForce.DestinationPortId != null, "heading for a naval base");
        string port = taskForce.DestinationPortId;
        Assert.True(sim.State.Base(port).kind == DynamicCampaignMod.Core.Data.BaseKind.NavalBase && sim.State.OwnerOf(port) == "red", $"a red naval base: {port}");

        // Arrived: it waits in port until full, then sails again.
        taskForce.Position = sim.State.Position(sim.State.Base(port));
        taskForce.Route.Clear();
        taskForce.PortId = port;
        taskForce.InPortSince = sim.State.Now;
        taskForce.DestinationPortId = null;
        sim.Advance(sim.State.Now.AddHours(3));
        Assert.True(!taskForce.AtSea, "still in port after 3 h (refuelling)");
        // ((Rework A) Looked at every 10 min as it sails: at 6x an hour at sea burns 6x the miles' fuel, Logistics.Burn.)
        for (int step = 0; step < 12 * 6 && !taskForce.AtSea; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(taskForce.AtSea && !patrol.Resupplying && taskForce.Ships.All(s => s.Fuel > 0.9),
                    $"refuelled, rearmed and out again (at sea {taskForce.AtSea}, resupplying {patrol.Resupplying}, fuel {taskForce.Ships.Min(s => s.Fuel):P0})");
    }

    private static DynamicCampaignMod.Core.Data.BaseDefinition Base(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    // An enemy group near its bases: the AI's nearest group strong enough sails to intercept it.
    public static void AiInterceptsThreatsToItsBases()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = DynamicCampaignMod.Core.Geo.GeoPoint.Offset(sim.State.Position(Base(sim, "vladivostok")), 150, 200);
        flotilla.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(1));
        InterceptTask intercept = sim.AI.Memory("red").Tasks.OfType<InterceptTask>().FirstOrDefault(t => t.TargetId == flotilla.Id);
        Assert.True(intercept != null, "an interception of the flotilla");
        TaskForce hunter = sim.State.TaskForces.First(t => t.Id == intercept.MoverId);
        Assert.True(hunter.AtSea && hunter.Route.Count > 0, $"{hunter.Name} sails for it");
    }

    // Several missions before home: an interception whose target is gone leaves the group at sea, on station and free for
    // its next mission; a new threat is given to it; only once it needs port (fuel) does it go home.
    public static void GroupsStayOutForSeveralMissions()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        GeoPoint vladivostok = sim.State.Position(Base(sim, "vladivostok"));
        flotilla.Position = GeoPoint.Offset(vladivostok, 150, 200);
        flotilla.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(1));
        InterceptTask intercept = sim.AI.Memory("red").Tasks.OfType<InterceptTask>().First(t => t.TargetId == flotilla.Id);
        TaskForce hunter = sim.State.TaskForces.First(t => t.Id == intercept.MoverId);
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(hunter.AtSea, $"{hunter.Name} at sea");
        // ((Rework A) At 6x it has caught the flotilla in those 2 h: the contact passed over, the clock would stand still on it.)
        sim.State.PendingEngagement = null;

        // The target gone: the task ends at sea, and the next plan puts the group on station, not home.
        sim.State.TaskForces.Remove(flotilla);
        for (int step = 0; step < 9; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        AiTask task = sim.AI.Memory("red").TaskOf(hunter.Id);
        Assert.True(hunter.AtSea && task is StationTask && hunter.DestinationPortId == null, $"on station at sea ({task?.Describe(sim.State)})");

        // A new threat (the flotilla back, 60 nm off): the group on station is free to take it (the other groups at sea
        // taken out, so none happens to be nearer).
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t != hunter);
        TaskForce other = flotilla;
        sim.State.TaskForces.Add(other);
        other.Position = GeoPoint.Offset(hunter.Position, 90, 60);
        other.Route.Clear();
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.AI.Memory("red").Tasks.OfType<InterceptTask>().Any(t => t.MoverId == hunter.Id && t.TargetId == other.Id),
            $"{hunter.Name} sent after the new threat ({sim.AI.Memory("red").TaskOf(hunter.Id)?.Describe(sim.State)})");

        // Low on fuel: home.
        sim.State.TaskForces.Remove(other);
        foreach (Hull ship in hunter.Ships)
            ship.Fuel = 0.2;
        // ((Rework A) Its contact with the new threat, made at 6x within the minute, passed over: the clock would stand still on it.)
        sim.State.PendingEngagement = null;
        for (int step = 0; step < 9; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        // ((Rework A) Or home already: at 6x the 90 min take it there.)
        Assert.True(hunter.DestinationPortId != null || !hunter.AtSea, $"low on fuel: heading home ({sim.AI.Memory("red").TaskOf(hunter.Id)?.Describe(sim.State)})");
    }

    // A strike whose target is lost goes for another enemy group within reach instead of turning for home.
    public static void StrikesFindAnotherTarget()
    {
        CampaignSim sim = TestWorld.NewSim();
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog };
        Squadron bombers = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AntiShip")));
        string type = bombers.Airframes.First(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AntiShip")).UnitIni;
        sim.Air.Launch(sim.Air.Prepare(bombers, type, "AntiShip", 2, "Raid 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(40));
        Flight raid = sim.State.Flights.First(f => f.Name == "Raid 1");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(raid.Position, 90, 100);
        var strike = new AirMissionTask { Mission = AirMission.Strike, MoverId = raid.Id, SquadronId = bombers.Id, Callsign = "Raid 1", Launched = true, TargetId = 999999 };
        context.Locate = (side, id) => id == desron.Id ? desron.Position : (GeoPoint?)null;
        context.LocateWithin = (side, id, hours) => null;
        // (0.25, audit F57: held by a spotter, as any raid's target.)
        context.Enemies = side => new List<KnownEnemy> { new KnownEnemy { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, Seen = sim.State.Now, Spotted = true } };
        Assert.True(strike.Execute(context) && strike.TargetId == desron.Id && !raid.Returning, "retargeted at DESRON 15");
    }

    // A strike doesn't take just any new target: not one struck lately or another strike's, not a submarine, not one it
    // can't reach and come back from; with nothing aboard for ships it goes home. Its escorts follow it to the new one,
    // which counts as struck.
    public static void StrikesRetargetOnlyWhereTheyCan()
    {
        (AiContext Context, AirMissionTask Strike, Flight Raid, TaskForce Target) Setup()
        {
            CampaignSim sim = TestWorld.NewSim();
            var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = new SideAiState { SideId = "red" } };
            Squadron bombers = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AntiShip")));
            string type = bombers.Airframes.First(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AntiShip")).UnitIni;
            sim.Air.Launch(sim.Air.Prepare(bombers, type, "AntiShip", 2, "Raid 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(40));
            Flight raid = sim.State.Flights.First(f => f.Name == "Raid 1");
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Position = GeoPoint.Offset(raid.Position, 90, 100);
            var strike = new AirMissionTask { Mission = AirMission.Strike, MoverId = raid.Id, SquadronId = bombers.Id, Callsign = "Raid 1", Launched = true, TargetId = 999999 };
            context.Ai.Tasks.Add(strike);
            context.Locate = (side, id) => id == desron.Id ? desron.Position : (GeoPoint?)null;
            context.LocateWithin = (side, id, hours) => null;
            // (0.25, audit F57: held by a spotter, as any raid's target: EnemyAiAuditTests.ARaidRetargetsOnlyAGroupASpotterHolds.)
            context.Enemies = side => new List<KnownEnemy> { new KnownEnemy { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, Seen = sim.State.Now, Spotted = true } };
            return (context, strike, raid, desron);
        }

        var (c, strike, raid, target) = Setup();
        var escort = new AirMissionTask { Mission = AirMission.Escort, MoverId = -1, TargetId = 999999, Launched = true };
        c.Ai.Tasks.Add(escort);
        Assert.True(strike.Execute(c) && strike.TargetId == target.Id && !raid.Returning, "retargeted");
        Assert.True(escort.TargetId == target.Id && c.Ai.Struck.ContainsKey(target.Id), "its escort follows; the new target counts as struck");

        (c, strike, raid, target) = Setup();
        c.Ai.Struck[target.Id] = c.State.Now.AddHours(-1);
        Assert.True(strike.Execute(c) && strike.TargetId == 999999 && raid.Returning, "not a target struck an hour ago");

        (c, strike, raid, target) = Setup();
        c.Ai.Tasks.Add(new AirMissionTask { Mission = AirMission.Strike, MoverId = -2, TargetId = target.Id, Launched = true });
        Assert.True(strike.Execute(c) && raid.Returning, "not another strike's target");

        (c, strike, raid, target) = Setup();
        raid.FuelNm = GeoPoint.DistanceNm(raid.Position, target.Position);
        Assert.True(strike.Execute(c) && raid.Returning, "not one it can't come back from");

        (c, strike, raid, target) = Setup();
        c.Enemies = side => new List<KnownEnemy> { new KnownEnemy { MoverId = target.Id, Kind = ContactKind.Submarine, Position = target.Position, Seen = c.State.Now } };
        Assert.True(strike.Execute(c) && raid.Returning, "not a submarine");

        (c, strike, raid, target) = Setup();
        foreach (string key in raid.Weapons.Keys.ToList())
            raid.Weapons[key] = 0;
        Assert.True(strike.Execute(c) && raid.Returning, "nothing aboard for ships: home");
    }

    // When a group at sea needs port: fuel under its reserve (30 %), its armed ships' weapons low, a
    // ship badly damaged, ten days out; not otherwise.
    public static void GroupsGoHomeWhenTheyNeedTo()
    {
        CampaignSim sim = TestWorld.NewSim();
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog };
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        Assert.True(AiTask.NeedsPort(context, frunze) == null, $"fresh out: stays ({AiTask.NeedsPort(context, frunze)})");
        foreach (Hull ship in frunze.Ships)
            ship.Fuel = 0.25;
        Assert.True(AiTask.NeedsPort(context, frunze) == "low on fuel", "under its reserve to get home on");
        foreach (Hull ship in frunze.Ships)
            ship.Fuel = 1;
        var ammo = frunze.Ships.ToDictionary(s => s, s => new Dictionary<string, int>(s.Ammo));
        foreach (Hull ship in frunze.Ships)
            ship.Ammo.Clear();
        Assert.True(AiTask.NeedsPort(context, frunze) == "low on weapons", "weapons spent");
        foreach (Hull ship in frunze.Ships)
            foreach (var a in ammo[ship])
                ship.Ammo[a.Key] = a.Value;
        frunze.Ships[0].Damage = 0.4;
        Assert.True(AiTask.NeedsPort(context, frunze) == "damaged", "a ship badly damaged");
        frunze.Ships[0].Damage = 0.1;
        frunze.SailedAt = sim.State.Now.AddDays(-11);
        Assert.True(AiTask.NeedsPort(context, frunze) == "long at sea", "ten days out");
        frunze.SailedAt = sim.State.Now;
        Assert.True(AiTask.NeedsPort(context, frunze) == null, "a little damage: stays");
    }

    // A group taken off its standing patrol for a mission takes the patrol up again when the mission is over; a chase that
    // ran out of time is remembered, and the group isn't sent after that target again for a while.
    public static void PatrolsResumeAndChasesAreRemembered()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = sim.AI.Memory("red");
        sim.Advance(sim.State.Now.AddMinutes(1));
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Assert.True(ai.TaskOf(frunze.Id) is PatrolTask, "on its standing patrol");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = GeoPoint.Offset(frunze.Position, 90, 80);
        var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = frunze.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now.AddHours(-InterceptTask.MaxHours - 1) };
        ai.Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        ai.Tasks.Add(chase);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(!ai.Tasks.Contains(chase) && InterceptTask.GaveUp(ai, sim.State, frunze.Id, desron.Id), "the chase ran out of time, remembered");
        Assert.True(ai.TaskOf(frunze.Id) is PatrolTask, $"back on its patrol at once ({ai.TaskOf(frunze.Id)?.Describe(sim.State)})");
    }

    // Groups between missions wait on the threat's way out from their base, not where their last mission left them, and
    // apart from each other; at sea.
    // `count` single-Krivak groups at sea at `at`, full, with nothing to do (one ship: too weak to be sent after a
    // strong group).
    // (0.24.1, B4: `ships` a group, 2 where it is to go on a mission or hold a station: a lone ship goes home to join a group.)
    private static List<TaskForce> Krivaks(CampaignSim sim, int count, GeoPoint at, int ships = 1)
    {
        var groups = new List<TaskForce>();
        for (int i = 0; i < count; i++)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = $"Station Group {i + 1}", SideId = "red", Nation = "Soviet", Position = at, SailedAt = sim.State.Now };
            for (int s = 0; s < ships; s++)
            {
                var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak2", Name = $"Krivak {i + 1}{(s > 0 ? $"-{s + 1}" : "")}", Fuel = 1 };
                foreach (var a in sim.Catalog.Ship(hull.UnitIni).Ammo)
                    hull.Ammo[a.Key] = a.Value;
                group.Ships.Add(hull);
            }
            group.SpeedKnots = DynamicCampaignMod.Core.Sim.Logistics.SpeedOf(group, sim.Catalog);
            sim.State.TaskForces.Add(group);
            groups.Add(group);
        }
        return groups;
    }

    public static void StationsFaceTheThreat()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = sim.AI.Memory("red");
        GeoPoint vladivostok = sim.State.Position(Base(sim, "vladivostok"));
        List<TaskForce> groups = Krivaks(sim, 2, GeoPoint.Offset(vladivostok, 180, 40), ships: 2);
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        List<StationTask> stations = groups.Select(g => ai.TaskOf(g.Id)).OfType<StationTask>().ToList();
        Assert.True(stations.Count == 2, $"both on station ({string.Join(", ", groups.Select(g => ai.TaskOf(g.Id)?.Describe(sim.State)))})");
        Assert.True(GeoPoint.DistanceNm(stations[0].Point, stations[1].Point) >= 2 * StationTask.StationNm - 5, "apart");
        Assert.True(stations.All(s => sim.Nav.IsSeaAt(s.Point)), "at sea");
        Assert.True(stations.All(s => GeoPoint.DistanceNm(s.Point, groups[0].Position) > 60), "out on the threat's way, not where they were");
        Assert.True(stations.All(s => s.AnchorId != null), "each covering a base");

        // An enemy group turns up to the south-south-east: the stations move out towards it (the first on its line,
        // StationForwardNm out); a small move of it moves nothing.
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        GeoPoint anchor = sim.State.Position(sim.State.Base(stations[0].AnchorId));
        desron.Position = GeoPoint.Offset(anchor, 160, 400);
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        GeoPoint line = GeoPoint.Offset(anchor, 160, Commander.StationForwardNm);
        Assert.True(stations.Min(s => GeoPoint.DistanceNm(s.Point, line)) < 20, $"a station on its line ({stations.Min(s => GeoPoint.DistanceNm(s.Point, line)):0} nm off)");
        List<GeoPoint> before = stations.Select(s => s.Point).ToList();
        desron.Position = GeoPoint.Offset(desron.Position, 70, 10);
        desron.Route.Clear();
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(stations.Select((s, i) => GeoPoint.DistanceNm(s.Point, before[i])).All(d => d < 1), "not moved for 10 nm");
    }

    // On station a group sails to its point and stops there: its fuel stays as it was, day after day.
    public static void StationsBurnNoFuel()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = sim.AI.Memory("red");
        TaskForce group = Krivaks(sim, 1, GeoPoint.Offset(sim.State.Position(Base(sim, "vladivostok")), 180, 40), ships: 2).Single();
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        var station = ai.TaskOf(group.Id) as StationTask;
        Assert.True(station != null, "on station");
        for (int step = 0; step < 12 * 6 && (group.Route.Count > 0 || GeoPoint.DistanceNm(group.Position, station.Point) > StationTask.ArrivedNm); step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(GeoPoint.DistanceNm(group.Position, station.Point) <= StationTask.ArrivedNm && group.Route.Count == 0, "there, stopped");
        double fuel = DynamicCampaignMod.Core.Sim.Logistics.FuelLevel(group);
        for (int step = 0; step < 24 * 6; step++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(ai.TaskOf(group.Id) == station && System.Math.Abs(DynamicCampaignMod.Core.Sim.Logistics.FuelLevel(group) - fuel) < 0.001,
            $"a day later, still there on the same fuel ({fuel:0.000} -> {DynamicCampaignMod.Core.Sim.Logistics.FuelLevel(group):0.000})");
    }

    // The test world's Amphibious Group at Bolshoy Kamen: an Ivan Rogov and two Ropuchas, 2 battalions each (0.20: a
    // landing ship's battalions are its lift), with its Petya; red's other groups there gone. `escorts`: a free group of
    // that many Krivaks in port there too.
    private static (CampaignSim Sim, TaskForce Amphibious) Landing(int escorts)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ground.lift["wp_bdk_ivan_rogov"] = 2;
            c.ground.lift["wp_bdk_ropucha"] = 2;
            // ((Rework P2) No game master: its landing ships kept at four a front (AI/Cast) would make up the lift these tests set.)
            c.ai.gameMaster = false;
        });
        TaskForce amphibious = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "bolshoy_kamen" && t != amphibious);
        if (escorts > 0)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = "Escort Brigade", SideId = "red", PortId = "bolshoy_kamen", Position = sim.State.Position(Base(sim, "bolshoy_kamen")) };
            // (0.25, audit F25: armed, as only an escort ready to sail goes with a landing.)
            for (int i = 0; i < escorts; i++)
            {
                var krivak = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak2", Fuel = 1 };
                Logistics.Fill(krivak, sim.Catalog.Ship(krivak.UnitIni));
                group.Ships.Add(krivak);
            }
            sim.State.TaskForces.Add(group);
        }
        return (sim, amphibious);
    }

    // A landing force with no escort in port calls free groups in (0.22: at sea or from other ports, until those on their
    // way make up the escort it lacks), and waits; once called, they aren't called again.
    public static void LandingsCallAnEscortIn()
    {
        var (sim, amphibious) = Landing(escorts: 0);
        amphibious.Ships.RemoveAll(s => s.UnitIni == "wp_skr_petya3");
        List<TaskForce> free = Krivaks(sim, 2, GeoPoint.Offset(sim.State.Position(Base(sim, "bolshoy_kamen")), 180, 120));
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        List<ReturnTask> called = ai.Tasks.OfType<ReturnTask>().Where(t => t.PortId == "bolshoy_kamen").ToList();
        int Coming() => ai.Tasks.OfType<ReturnTask>().Where(t => t.PortId == "bolshoy_kamen").Sum(t => sim.State.TaskForces.First(g => g.Id == t.MoverId).Ships.Count);
        Assert.True(Coming() >= Commander.EscortLeast, $"groups called in for its escort ({Coming()} ships)");
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any(), "the landing waits for it");
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ai.Tasks.OfType<ReturnTask>().Count(t => t.PortId == "bolshoy_kamen") == called.Count, "and no more");
    }

    // An interception it can't sail to (its target placed ashore) ends at sea, remembered as given up.
    public static void InterceptionWithNoWayEnds()
    {
        CampaignSim sim = TestWorld.NewSim();
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = new SideAiState { SideId = "red" } };
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        var chase = new InterceptTask { MoverId = frunze.Id, TargetId = 12345, Why = "test", Since = sim.State.Now };
        context.Locate = (side, id) => new GeoPoint(47.0, 105.0);
        Assert.True(!chase.Execute(context) && frunze.AtSea && frunze.Route.Count == 0, "over, at sea");
        Assert.True(InterceptTask.GaveUp(context.Ai, sim.State, frunze.Id, 12345), "given up, remembered");
    }

    // Fighters whose raid is lost go after another enemy flight seen lately within reach, with missiles left, not one
    // another interception has; else home.
    public static void InterceptionsRetarget()
    {
        // Two fighters up, their raid (999999) lost; another raid 60 nm off, seen `seenHoursAgo` ago.
        (AiContext Context, AirMissionTask Task, Flight Fighters) Setup(double seenHoursAgo)
        {
            CampaignSim sim = TestWorld.NewSim();
            var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = new SideAiState { SideId = "red" } };
            Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AirToAir")));
            string type = squadron.Airframes.First(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AirToAir")).UnitIni;
            sim.Air.Launch(sim.Air.Prepare(squadron, type, "AirToAir", 2, "CAP 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(40));
            Flight fighters = sim.State.Flights.First(f => f.Name == "CAP 1");
            var task = new AirMissionTask { Mission = AirMission.Intercept, MoverId = fighters.Id, SquadronId = squadron.Id, Callsign = "CAP 1", Launched = true, TargetId = 999999 };
            context.Ai.Tasks.Add(task);
            context.Locate = (side, id) => null;
            context.LocateWithin = (side, id, hours) => null;
            var raid = new KnownEnemy { MoverId = 4242, Kind = ContactKind.Air, Position = GeoPoint.Offset(fighters.Position, 45, 60), Seen = sim.State.Now.AddHours(-seenHoursAgo) };
            context.Enemies = side => new List<KnownEnemy> { raid };
            return (context, task, fighters);
        }

        var (c, task, fighters) = Setup(0);
        Assert.True(task.Execute(c) && task.TargetId == 4242 && !fighters.Returning, "after the new raid");

        (c, task, fighters) = Setup(2);
        Assert.True(task.Execute(c) && fighters.Returning, "not a raid seen two hours ago");

        (c, task, fighters) = Setup(0);
        c.Ai.Tasks.Add(new AirMissionTask { Mission = AirMission.Intercept, MoverId = -2, TargetId = 4242, Launched = true });
        Assert.True(task.Execute(c) && fighters.Returning, "not another interception's raid");

        (c, task, fighters) = Setup(0);
        foreach (string key in fighters.Weapons.Keys.ToList())
            fighters.Weapons[key] = 0;
        Assert.True(task.Execute(c) && fighters.Returning, "no missiles left: home");
    }

    // A lone ship in port joins a group there.
    public static void AiGathersLoneShipsInPort()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        var single = new TaskForce { Id = sim.State.NextId(), Name = "Krivak", SideId = "red", Nation = "Soviet", PortId = "vladivostok", Position = frunze.Position };
        single.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak2", Name = "Krivak" });
        sim.State.TaskForces.Add(single);
        int before = sim.State.TaskForces.Where(t => t.PortId == "vladivostok").Sum(t => t.Ships.Count);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.TaskForces.Contains(single), "the lone ship has joined a group");
        Assert.True(sim.State.TaskForces.Where(t => t.SideId == "red" && (t.PortId == "vladivostok" || t.AtSea)).Sum(t => t.Ships.Count) >= before, "no ship lost");
    }

    // Known enemy convoys draw its submarines.
    public static void AiRaidsKnownConvoys()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.Base("yokosuka").depot = true);
        TaskForce convoy = sim.Supply.Sail("blue", Base(sim, "yokosuka"), Base(sim, "guam"), new BaseStock { ShipFuelT = 5000 });
        convoy.Position = DynamicCampaignMod.Core.Geo.GeoPoint.Offset(sim.State.Position(Base(sim, "zhoushan")), 100, 400);
        sim.Orders.SetCourse(convoy, sim.State.Position(Base(sim, "guam")), append: false);
        sim.Advance(sim.State.Now.AddMinutes(1));
        InterceptTask raid = sim.AI.Memory("red").Tasks.OfType<InterceptTask>().FirstOrDefault(t => t.TargetId == convoy.Id);
        Assert.True(raid != null && raid.Why.StartsWith("raiding"), "a raid on the convoy");
        TaskForce raider = sim.State.TaskForces.First(t => t.Id == raid.MoverId);
        Assert.True(raider.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)), $"by submarines ({raider.Name})");
    }

    // With six battalions of landing ships and an escort of five in one port (0.20), the AI sails them as one for
    // an enemy port; not with fewer battalions, nor within CaptureRespiteDays of its last capture.
    public static void AiMountsALanding()
    {
        var (sim, amphibious) = Landing(escorts: 5);
        SideAiState ai = sim.AI.Memory("red");
        sim.State.LastCaptured["red"] = sim.State.Now.AddDays(-Commander.CaptureRespiteDays + 1);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any(), "not within twelve days of its last capture");
        // (0.25, audit F25: its escorts now armed, the round that held the landing back sends them elsewhere: the same world afresh,
        // out of the respite.)
        (sim, amphibious) = Landing(escorts: 5);
        ai = sim.AI.Memory("red");
        sim.Advance(sim.State.Now.AddMinutes(1));
        InvasionTask landing = ai.Tasks.OfType<InvasionTask>().FirstOrDefault();
        Assert.True(landing != null && landing.MoverId == amphibious.Id && sim.State.OwnerOf(landing.BaseId) == "blue" && sim.State.Base(landing.BaseId).kind != DynamicCampaignMod.Core.Data.BaseKind.AirBase,
            $"an invasion of an enemy port ({landing?.BaseId})");
        Assert.True(sim.Invasions.Battalions(amphibious) == 6 && amphibious.Ships.Count(s => sim.Invasions.LiftOf(s) == 0) >= Commander.EscortLeast && amphibious.AtSea,
            $"six battalions, five escorts or more, under way ({amphibious.Ships.Count} ships)");
    }

    // An enemy landing force (identified: a group with landing ships, 0.20) is a priority target: intercepted though
    // farther from its bases than ThreatNm, by the strongest group at hand even if too weak, and struck from the air.
    public static void AiHuntsLandingForces()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = false;
            c.ground.lift["usn_lha_tarawa"] = 3;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        TaskForce arg = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        sim.Orders.Sortie(arg);
        var at = new GeoPoint(37.0, 133.0);
        arg.Position = at;
        arg.Route.Clear();
        double nearest = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red").Min(b => GeoPoint.DistanceNm(sim.State.Position(b), at));
        Assert.True(nearest > Commander.ThreatNm, $"(the landing force {nearest:0} nm from red's bases)");
        TaskForce krivak = Krivaks(sim, 1, GeoPoint.Offset(at, 0, 100), ships: 2).Single();
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ai.Tasks.OfType<InterceptTask>().Any(c => c.TargetId == arg.Id && c.Why == "intercepting a landing force"),
            "a group after it: " + string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State))));
    }

    // Landing ships on one front gather in the port holding the most (a lone Ropucha at Vladivostok sails for Bolshoy
    // Kamen's group), even in the twelve days after a capture.
    public static void LandingShipsGatherOnTheirFront()
    {
        var (sim, amphibious) = Landing(escorts: 0);
        var lone = new TaskForce { Id = sim.State.NextId(), Name = "Lone BDK", SideId = "red", PortId = "vladivostok", Position = sim.State.Position(Base(sim, "vladivostok")) };
        var bdk = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Fuel = 1 };
        foreach (var a in sim.Catalog.Ship(bdk.UnitIni).Ammo)
            bdk.Ammo[a.Key] = a.Value;
        lone.Ships.Add(bdk);
        sim.State.TaskForces.Add(lone);
        sim.State.LastCaptured["red"] = sim.State.Now;
        SideAiState ai = sim.AI.Memory("red");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ai.TaskOf(lone.Id) is RegroupTask regroup && regroup.PortId == "bolshoy_kamen" && regroup.GroupId == amphibious.Id,
            $"to the Amphibious Group ({ai.TaskOf(lone.Id)?.Describe(sim.State)})");
    }

    // Short of six battalions (a Ropucha gone), no invasion.
    public static void AiNeedsSixBattalions()
    {
        var (sim, amphibious) = Landing(escorts: 5);
        amphibious.Ships.Remove(amphibious.Ships.First(s => s.UnitIni == "wp_bdk_ropucha"));
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.AI.Memory("red").Tasks.OfType<InvasionTask>().Any(), $"none with {sim.Invasions.Battalions(amphibious)} battalions");
    }
}
