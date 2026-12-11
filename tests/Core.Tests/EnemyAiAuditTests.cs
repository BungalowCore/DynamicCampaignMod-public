using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25) The audit's batch 2, the enemy AI: its fighters over a base and its interceptions
// near a field stay up (F02), its standing patrols come home and sail ready (F03), a raid's escort goes up with it (F04), the
// Admiralty's orders follow a group merged in port (F23), it acts on fresh contacts only (F24), its landings sail ready (F25), its
// supply priorities are its own (F55), and a raid retargets only a group a spotter holds (F57).
internal static class EnemyAiAuditTests
{
    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    // Red's AI kept from planning (the test gives the orders); its tasks still run.
    private static SideAiState Still(CampaignSim sim)
    {
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = ai.NextReact = DateTime.MaxValue;
        return ai;
    }

    // `minutes` of campaign time, a minute a step (no battle left pending).
    private static void Run(CampaignSim sim, int minutes)
    {
        for (int i = 0; i < minutes; i++)
        {
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(1));
        }
    }

    // Red's next planning round now (nothing moves), its doctrine's making over of its groups in port held back.
    private static void Plan(CampaignSim sim)
    {
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = sim.State.Now;
        ai.NextReact = DateTime.MaxValue;
        ai.Reorganised = sim.State.Now;
        sim.AI.Update();
    }

    // A blue group put at sea at `at`, holding.
    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        return group;
    }

    // A red group of `count` Krivaks in `port`, armed and fuelled, in port for days.
    private static TaskForce Krivaks(CampaignSim sim, string name, string port, int count)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "red", Nation = "Soviet", PortId = port, Position = At(sim, port), InPortSince = sim.State.Now.AddDays(-3) };
        for (int i = 0; i < count; i++)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak2", Name = $"{name} {i + 1}", Fuel = 1, HomeId = port };
            Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
            group.Ships.Add(hull);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    private static void Empty(TaskForce group)
    {
        foreach (Hull ship in group.Ships)
            foreach (string ammo in ship.Ammo.Keys.ToList())
                ship.Ammo[ammo] = 0;
    }

    // --- F02: courses near a field ------------------------------------------------------------------------------------------------

    // The player's Fly here near a field of ours means landing there; an AI mission's (toField false) ends where it is aimed, and one
    // aimed over a field or within landing distance of it ends clear of it (AirOperations.OffFieldNm), so that it neither lands on
    // arriving nor counts as homebound (no contact) on its way.
    public static void OnlyAFlyHereNearAFieldMeansLanding()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        GeoPoint field = At(sim, regiment.BaseId);
        sim.Air.Launch(sim.Air.Prepare(regiment, regiment.Airframes[0].UnitIni, "AirToAir", 2, "Pair 1", launchWhenReady: true, out _));
        Run(sim, 20);
        Flight pair = sim.State.Flights.First(f => f.Name == "Pair 1");
        pair.Position = GeoPoint.Offset(field, 0, 60);
        pair.Route.Clear();
        GeoPoint End() => pair.Route[pair.Route.Count - 1].Point;
        GeoPoint near = GeoPoint.Offset(field, 90, 12);
        Assert.True(sim.Orders.SetCourse(pair, near, append: false) == null && GeoPoint.DistanceNm(End(), field) < 0.1 && sim.Air.Homebound(pair),
            "the player's Fly here 12 nm from the field: onto it, to land");
        Assert.True(sim.Orders.SetCourse(pair, near, append: false, toField: false) == null && GeoPoint.DistanceNm(End(), near) < 0.1 && !sim.Air.Homebound(pair),
            "an AI mission's: where it is aimed, not homebound");
        foreach (double off in new[] { 0.0, 3.0 })
        {
            sim.Orders.SetCourse(pair, GeoPoint.Offset(field, 90, off), append: false, toField: false);
            double clear = GeoPoint.DistanceNm(End(), field);
            Assert.True(clear > AirOperations.LandingNm && clear <= AirOperations.OffFieldNm + 0.1 && !sim.Air.Homebound(pair),
                $"aimed {off} nm from the field: ends clear of it ({clear:0.0} nm), not homebound");
        }
    }

    // The AI's fighters over its own base (the threat round's Cap: Commander.React) go round it, Missions.CapOrbitNm out, and stay up
    // round after round (before: flown onto the base, they landed as they took off).
    public static void AiFightersOverItsBaseStayUpRoundIt()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = Still(sim);
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        GeoPoint field = At(sim, regiment.BaseId);
        var cap = new AirMissionTask
        {
            Id = sim.State.NextId(), Mission = AirMission.Cap, SquadronId = regiment.Id, UnitIni = regiment.Airframes[0].UnitIni, LoadoutName = "AirToAir",
            Count = 2, Callsign = "Cap 1", Point = field, Since = sim.State.Now,
        };
        ai.Tasks.Add(cap);
        Run(sim, 30);
        Flight flight = sim.State.Flights.FirstOrDefault(f => f.Id == cap.MoverId);
        Assert.True(flight != null && !flight.Returning, $"up over its base, not landed as it took off ({cap.MoverId}, {flight?.ReturnReason})");
        Assert.True(flight.Route.Count > 0 && flight.Route.All(p => GeoPoint.DistanceNm(p.Point, field) > AirOperations.LandingNm) && !sim.Air.Homebound(flight),
            "round the base, clear of the field: it can meet a raid");
        Assert.True(GeoPoint.DistanceNm(flight.Position, field) <= Missions.CapOrbitNm + 2, $"over it ({GeoPoint.DistanceNm(flight.Position, field):0} nm)");
        Run(sim, 30);
        Assert.True(sim.State.Flights.Contains(flight) && !flight.Returning && flight.Route.Count > 0 && ai.Tasks.Contains(cap),
            "half an hour on, still round it (its round flown again)");
    }

    // An interception of a raid 8 nm from the AI's field flies at the raid, not onto the field (it landed there before).
    public static void AnInterceptionNearItsFieldFliesAtTheRaid()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = Still(sim);
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        GeoPoint field = At(sim, regiment.BaseId);
        sim.Air.Launch(sim.Air.Prepare(regiment, regiment.Airframes[0].UnitIni, "AirToAir", 2, "Pair 1", launchWhenReady: true, out _));
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        Run(sim, 20);
        Flight pair = sim.State.Flights.First(f => f.Name == "Pair 1"), eagles = sim.State.Flights.First(f => f.Name == "Eagle 1");
        pair.Position = GeoPoint.Offset(field, 0, 40);
        pair.Route.Clear();
        eagles.Position = GeoPoint.Offset(field, 180, 8);
        eagles.Route.Clear();
        ai.Tasks.Add(new AirMissionTask
        {
            Id = sim.State.NextId(), Mission = AirMission.Intercept, MoverId = pair.Id, SquadronId = regiment.Id, UnitIni = pair.UnitIni, LoadoutName = "AirToAir",
            Count = 2, Callsign = pair.Name, Launched = true, TargetId = eagles.Id, Since = sim.State.Now,
        });
        sim.AI.Update();
        Assert.True(pair.Route.Count == 1 && GeoPoint.DistanceNm(pair.Route[0].Point, eagles.Position) < 0.1 && !sim.Air.Homebound(pair),
            $"at the raid ({GeoPoint.DistanceNm(pair.Route[0].Point, field):0} nm from the field), not homebound");
    }

    // --- F03: standing patrols --------------------------------------------------------------------------------------------------

    // A standing patrol at sea goes home for any reason a group needs port (AiTask.NeedsPort), not only fuel: half its hull damaged,
    // or its magazines empty, its tanks still full.
    public static void APatrolGoesHomeDamagedOrEmpty()
    {
        foreach (bool damaged in new[] { true, false })
        {
            CampaignSim sim = TestWorld.NewSim();
            for (int hour = 0; hour < 6; hour++)
                sim.Advance(sim.State.Now.AddHours(1));
            PatrolTask patrol = sim.AI.Memory("red").Tasks.OfType<PatrolTask>().First();
            TaskForce group = sim.State.TaskForces.First(t => t.Id == patrol.MoverId);
            Assert.True(group.AtSea && !patrol.Resupplying, $"({group.Name} out on patrol)");
            if (damaged)
                group.Ships[0].Damage = 0.5;
            else
                Empty(group);
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(patrol.Resupplying && group.DestinationPortId != null && Logistics.FuelLevel(group) > AiTask.PortFuel,
                $"{(damaged ? "damaged" : "its magazines empty")}, its fuel {Logistics.FuelLevel(group):P0}: home ({group.DestinationPortId})");
        }
    }

    // A patrol given to a group in port with empty magazines (long in port) waits there until it no longer needs port, and one with a
    // ship lightly damaged (under PortDamage) waits for its repairs; then it sails.
    public static void APatrolGivenInPortSailsReady()
    {
        foreach (bool damaged in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim();
            SideAiState ai = sim.AI.Memory("red");
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            Assert.True(!frunze.AtSea, "(Frunze Group in port)");
            frunze.InPortSince = sim.State.Now.AddDays(-5);
            if (damaged)
                frunze.Ships[1].Damage = 0.2;
            else
                Empty(frunze);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(ai.TaskOf(frunze.Id) is PatrolTask && !frunze.AtSea, $"given its patrol, it waits in port ({ai.TaskOf(frunze.Id)?.Describe(sim.State)})");
            int hours = 0;
            for (; hours < 60 && !frunze.AtSea; hours++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddHours(1));
            }
            var context = new AiContext { State = sim.State, Catalog = sim.Catalog, Logistics = sim.Logistics };
            Assert.True(frunze.AtSea && hours > 1 && AiTask.NeedsPort(context, frunze) == null && (!damaged || frunze.Ships[1].Damage <= 0),
                $"{(damaged ? "repaired" : "rearmed")}, then out on patrol ({hours} h, damage {frunze.Ships[1].Damage:0.00})");
        }
    }

    // --- F04: an escort goes up with its strike -----------------------------------------------------------------------------------

    private static (CampaignSim Sim, SideAiState Ai, TaskForce Flotilla, AirMissionTask Strike, AirMissionTask Escort) RaidPlanned()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment").BaseId = "knevichi";
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "blue"))
            squadron.BaseId = "andersen";
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim);
        SideAiState ai = sim.AI.Memory("red");
        AirMissionTask strike = ai.Tasks.OfType<AirMissionTask>().Single(t => t.Mission == AirMission.Strike && t.TargetId == flotilla.Id);
        AirMissionTask escort = ai.Tasks.OfType<AirMissionTask>().Single(t => t.Mission == AirMission.Escort && t.TargetId == flotilla.Id);
        return (sim, ai, flotilla, strike, escort);
    }

    // A raid's escort, quicker to arm than its strike, is armed only so as to be ready with it (before: up first, it met the target
    // alone); with its strike stood down it is dropped unflown, its aircraft free.
    public static void ARaidsEscortArmsToGoUpWithIt()
    {
        var (sim, ai, _, strike, escort) = RaidPlanned();
        PendingFlight arming = sim.State.PendingFlights.Single(p => p.Id == strike.PendingId);
        double lead = (arming.ReadyAt - sim.State.Now).TotalMinutes;
        double readyUp = sim.Catalog.Aircraft(escort.UnitIni).Loadout(escort.LoadoutName).ReadyUpMinutes;
        Assert.True(strike.Launched && !escort.Launched && lead > readyUp, $"the strike arms ({lead:0} min), its escort ({readyUp:0} min to arm) waits");
        sim.State.Now = arming.ReadyAt.AddMinutes(-readyUp - 1);
        sim.AI.Update();
        Assert.True(!escort.Launched, "still waiting a minute before its time");
        sim.State.Now = sim.State.Now.AddMinutes(2);
        sim.AI.Update();
        PendingFlight escortArming = sim.State.PendingFlights.FirstOrDefault(p => p.Id == escort.PendingId);
        Assert.True(escort.Launched && escortArming != null && escortArming.ReadyAt >= arming.ReadyAt && escortArming.ReadyAt <= arming.ReadyAt.AddMinutes(2),
            $"armed to be ready with the strike ({escortArming?.ReadyAt:HH:mm}, the strike {arming.ReadyAt:HH:mm})");

        (sim, ai, _, strike, escort) = RaidPlanned();
        sim.Air.Cancel(sim.State.PendingFlights.Single(p => p.Id == strike.PendingId));
        ai.Tasks.Remove(strike);
        sim.AI.Update();
        Assert.True(!ai.Tasks.Contains(escort) && !escort.Launched && !ai.AirRefused.ContainsKey(Commander.RefusedKey(escort.SquadronId, AirMission.Escort)), "its strike stood down: dropped unflown, not counted as refused");
    }

    // --- F23: Admiralty orders on a group merged in port ----------------------------------------------------------------------------

    // The AI's groups made over in port: a group's ships all moved into another, an Intercept order under way follows them
    // (before: paid out for partial work as if the group were gone); a fleet action follows its capital ship into a group of its own
    // (before: called off). Sunk for good, an order with progress is done as before.
    public static void OrdersFollowAGroupMergedInPort()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group"), minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group");
        Assert.True(!frunze.AtSea && frunze.PortId == minsk.PortId, "(both in port at Vladivostok)");
        AdmiraltyOrder Order(OrderKind kind, TaskForce target, double progress, int required)
        {
            var order = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = kind, Status = OrderStatus.Active, Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(2),
                                             TargetId = target.Id, Progress = progress, Required = required, Title = kind.ToString() };
            sim.State.AdmiraltyOrders.Add(order);
            return order;
        }
        AdmiraltyOrder intercept = Order(OrderKind.Intercept, frunze, 1, 2), action = Order(OrderKind.FleetAction, minsk, 0, 1);
        Hull kiev = minsk.Ships[0];
        action.TargetHulls.Add(kiev.Id);
        Assert.True(sim.Orders.MoveShips(Enumerable.Range(0, frunze.Ships.Count).Select(i => (frunze, i)).ToList(), minsk) == null && !sim.State.TaskForces.Contains(frunze),
            "(Frunze Group's ships all merged into Minsk Group)");
        sim.Admiralty.Update(0.01);
        Assert.True(intercept.Status == OrderStatus.Active && intercept.TargetId == minsk.Id, $"the interception follows its ships ({intercept.Status})");
        TaskForce alone = sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (minsk, minsk.Ships.IndexOf(kiev)) }, "Kiev");
        sim.Admiralty.Update(0.01);
        Assert.True(action.Status == OrderStatus.Active && action.TargetId == alone.Id, $"the fleet action follows its carrier ({action.Status}, {action.TargetId})");
        sim.State.TaskForces.Remove(minsk);
        sim.Admiralty.Update(0.01);
        Assert.True(intercept.Status == OrderStatus.Completed, $"sunk for good: done as before ({intercept.Status})");
    }

    // --- F24: fresh contacts --------------------------------------------------------------------------------------------------------

    // Under the fog, a threat to its bases last seen 8 h ago (beyond CampaignAI.LocateHours) sends nothing; seen 4 h ago, a group goes
    // after it but no recon aircraft (beyond Commander.SpotterFreshHours); seen an hour ago, a spotter too. ((Rework A) A ship's contact
    // is placed a sixth as long, Contact.MapFactor: beyond 1 h (80 min ago) nothing; the spotter's window keeps its 1 h of game time, and it
    // flies to where the group is reckoned now (CampaignAI.Reckon): seen 40 or 10 min ago, a group and a spotter.) ((F5)
    // At 3x a ship's contact is placed a third as long: beyond 2 h (150 min ago) nothing; 80 min ago a group but no spotter.)
    // ((Rework P1: no fog of war for the enemy AI) Its plan reads the truth: whatever its contact's age, or with none, a group goes
    // after the threat and a spotter flies to it (no unit of its holds it: a raid would wait for one). The rule above holds as it was only
    // with F7's override turning its knowledge off, CampaignState.EnemyBlind.)
    public static void TheAiActsOnFreshContactsOnly()
    {
        (CampaignSim Sim, SideAiState Ai, TaskForce Flotilla) Seen(double? minutesAgo, bool blind)
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.State.EnemyBlind = blind;
            sim.State.Squadrons.First(s => s.Name == "Bear Regiment").BaseId = "knevichi";
            TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
            if (minutesAgo is double ago)
                sim.State.IntelOf("red").Contacts[flotilla.Id] = new Contact
                {
                    MoverId = flotilla.Id, Kind = ContactKind.Surface, Position = flotilla.Position, Count = flotilla.Ships.Count, Identified = true,
                    LastSeen = sim.State.Now.AddMinutes(-ago),
                };
            DailyStrikeTests.AnyTimeToday(sim);
            Plan(sim);
            return (sim, sim.AI.Memory("red"), flotilla);
        }
        bool Chased(SideAiState ai, TaskForce flotilla) => ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == flotilla.Id);
        bool Spotted(SideAiState ai, TaskForce flotilla) => ai.Tasks.OfType<AirMissionTask>().Any(t => t.TargetId == flotilla.Id);
        bool Spotter(SideAiState ai, TaskForce flotilla) => ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.TargetId == flotilla.Id);

        foreach (double? minutes in new double?[] { null, 150, 80, 10 })
        {
            var (_, knows, k) = Seen(minutes, blind: false);
            Assert.True(Chased(knows, k) && Spotter(knows, k), $"{(minutes == null ? "never seen" : $"seen {minutes} min ago")}: a group and a spotter, it knows");
        }

        var (_, stale, a) = Seen(150, blind: true);
        Assert.True(!Chased(stale, a) && !Spotted(stale, a), "blind: seen 150 min ago: nothing sent");
        var (_, older, b) = Seen(80, blind: true);
        Assert.True(Chased(older, b) && !Spotted(older, b), "blind: seen 80 min ago: a group, no spotter");
        foreach (double minutes in new[] { 40.0, 10 })
        {
            var (_, fresh, c) = Seen(minutes, blind: true);
            Assert.True(Chased(fresh, c) && Spotter(fresh, c), $"blind: seen {minutes} min ago: a group, a spotter too");
        }
    }

    // An interception whose target is already lost ends in port: the group doesn't sail for it.
    public static void AChaseAlreadyLostDoesntSail()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group");
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Logistics = sim.Logistics, Catalog = sim.Catalog, Locate = (side, id) => null, Ai = new SideAiState { SideId = "red" } };
        var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = minsk.Id, TargetId = 999999, Why = "test", Since = sim.State.Now };
        Assert.True(!chase.Execute(context) && !minsk.AtSea, "over in port");
    }

    // Each interception of the same force sent another light group scouting ahead of it; one at a time now, for each force (the
    // limit was by the box's name, "the enemy force" for every one, so one scout for the whole side).
    public static void OneScoutAheadOfAForceAtATime()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = sim.AI.Memory("red");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Convoy == null);
        Krivaks(sim, "Big 1", "vladivostok", 6);
        Krivaks(sim, "Big 2", "vladivostok", 6);
        // (Light groups enough that some are still idle at the second round: the front takes some for blockades and the like.)
        for (int n = 1; n <= 8; n++)
            Krivaks(sim, $"Pair {n}", "bolshoy_kamen", 2);
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "vladivostok"), 120, 260));
        List<LaneTask> Scouts() => ai.Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Scout && l.Name == "ahead, off the enemy force").ToList();
        bool Chased(TaskForce enemy) => ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == enemy.Id);
        string Tasks() => string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)));
        Plan(sim);
        Assert.True(Chased(flotilla) && Chased(desron) && Scouts().Count == 2 && Scouts().Select(l => l.Lane).Distinct().Count() == 2,
            "a group after each force, a pair scouting ahead of each: " + Tasks());
        // (Their chases over, as for a contact lost: the next round sends groups after them again.)
        ai.Tasks.RemoveAll(t => t is InterceptTask);
        sim.State.Now = sim.State.Now.AddHours(1);
        Plan(sim);
        Assert.True(Chased(flotilla) && Chased(desron) && Scouts().Count == 2, "after them again, still one scout ahead of each: " + Tasks());
    }

    // --- F25: a landing sails ready --------------------------------------------------------------------------------------------------

    // Red's Amphibious Group (six battalions) in port at Bolshoy Kamen with an armed escort of five Krivaks: it sails as before; with
    // a landing ship damaged 40 %, the escort's magazines empty, or the landing ships still refuelling after coming in, it waits.
    public static void ALandingSailsOnlyReady()
    {
        (CampaignSim Sim, SideAiState Ai, TaskForce Amphibious, TaskForce Escort) World()
        {
            CampaignSim sim = TestWorld.NewSim(c =>
            {
                c.ground.lift["wp_bdk_ivan_rogov"] = 2;
                c.ground.lift["wp_bdk_ropucha"] = 2;
                // ((Rework P6, A2) The commander's own landings run only for a side the game master doesn't run for.)
                c.ai.gameMaster = false;
            });
            TaskForce amphibious = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "bolshoy_kamen" && t != amphibious);
            amphibious.InPortSince = sim.State.Now.AddDays(-3);
            return (sim, sim.AI.Memory("red"), amphibious, Krivaks(sim, "Escort Brigade", "bolshoy_kamen", 5));
        }
        bool Sails(CampaignSim sim, SideAiState ai, TaskForce amphibious)
        {
            ai.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            return ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == amphibious.Id) || amphibious.AtSea;
        }

        var (s, red, landing, _) = World();
        Assert.True(Sails(s, red, landing), "ready: it sails");
        (s, red, landing, _) = World();
        landing.Ships.First(h => h.UnitIni == "wp_bdk_ropucha").Damage = 0.4;
        Assert.True(!Sails(s, red, landing), "a landing ship damaged 40 %: it waits");
        TaskForce escort;
        (s, red, landing, escort) = World();
        Empty(escort);
        Assert.True(!Sails(s, red, landing) && !escort.AtSea, "its escort's magazines empty: it waits, the escort with it");
        (s, red, landing, _) = World();
        foreach (Hull ship in landing.Ships)
            ship.Fuel = 0.5;
        landing.InPortSince = s.State.Now;
        Assert.True(!Sails(s, red, landing), "just in, half its fuel: it waits to refuel");
    }

    // --- F03 and F25: a port whose stock of what a group lacks is empty -----------------------------------------

    // Frunze Group, its magazines empty, five days in Vladivostok, whose stock of weapons is gone: it doesn't wait there for good.
    // Another naval base of red's has some: it sails there (Commander.Home). None has: given its patrol, it waits its two days, then
    // sails as it is and looks for a port again two days later.
    public static void APatrolInAPortThatCantRearmItDoesntWaitForGood()
    {
        (CampaignSim Sim, SideAiState Ai, TaskForce Frunze) World(bool anyStock)
        {
            CampaignSim sim = TestWorld.NewSim();
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            Empty(frunze);
            frunze.InPortSince = sim.State.Now.AddDays(-5);
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red" && (b.id == "vladivostok" || !anyStock)))
                sim.State.StockOf(b.id).Ammo.Clear();
            SideAiState ai = sim.AI.Memory("red");
            Plan(sim);
            return (sim, ai, frunze);
        }

        var (s, red, group) = World(anyStock: true);
        var context = new AiContext { State = s.State, Catalog = s.Catalog, Logistics = s.Logistics };
        Assert.True(!AiTask.MendsHere(context, group), "(Vladivostok can't rearm it)");
        Assert.True(red.TaskOf(group.Id) is ReturnTask { PortId: string port } && port != "vladivostok" && group.AtSea,
            $"it sails for a port that can ({red.TaskOf(group.Id)?.Describe(s.State)})");

        (s, red, group) = World(anyStock: false);
        PatrolTask patrol = red.TaskOf(group.Id) as PatrolTask;
        Assert.True(patrol != null && !group.AtSea && red.HomeFailed.ContainsKey(group.Id), $"no port can: given its patrol, it waits ({red.TaskOf(group.Id)?.Describe(s.State)})");
        red.NextPlan = DateTime.MaxValue;
        patrol.Since = s.State.Now.AddHours(-LaneTask.FullWaitHours);
        s.AI.Update();
        Assert.True(group.AtSea && !patrol.Resupplying && patrol.NextHomeTry >= s.State.Now.AddHours(LaneTask.FullWaitHours - 0.1),
            $"its wait over: it sails as it is, and looks for a port again in two days ({patrol.NextHomeTry:dd HH:mm})");
    }

    // A patrol come home to resupply (Since long before it came in) to a port whose stock of weapons is gone,
    // its wait over at a step between two rounds (no Commander.Home): it sails for a port that can rearm it, still resupplying, not out
    // on patrol empty.
    public static void AReturningPatrolSailsForAPortThatCanRearmIt()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = Still(sim);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Empty(frunze);
        sim.State.StockOf("vladivostok").Ammo.Clear();
        frunze.InPortSince = sim.State.Now.AddHours(-LaneTask.FullWaitHours - 0.1);
        var patrol = new PatrolTask { Id = sim.State.NextId(), MoverId = frunze.Id, Since = sim.State.Now.AddDays(-10), Resupplying = true };
        patrol.Points.AddRange(sim.State.Definition.patrols.First(p => p.force == frunze.Name).points.Select(p => new GeoPoint(p[0], p[1])));
        ai.Tasks.Add(patrol);
        sim.AI.Update();
        Assert.True(frunze.AtSea && patrol.Resupplying && frunze.DestinationPortId != null && frunze.DestinationPortId != "vladivostok",
            $"it sails for a port that can rearm it ({frunze.DestinationPortId}, resupplying {patrol.Resupplying})");
    }

    // A landing at Bolshoy Kamen whose escort's magazines are empty: while the port can rearm it, the escort counts as coming and no
    // other group is called; with the port's stock of weapons gone, it doesn't count (other groups are called in for the landing) and
    // it sails for a port that can rearm it.
    public static void ALandingDoesntWaitOnAnEscortItsPortCantRearm()
    {
        (CampaignSim Sim, SideAiState Ai, TaskForce Escort) World(bool stock)
        {
            CampaignSim sim = TestWorld.NewSim(c =>
            {
                c.ground.lift["wp_bdk_ivan_rogov"] = 2;
                c.ground.lift["wp_bdk_ropucha"] = 2;
                // ((Rework P6, A2) The commander's own landings run only for a side the game master doesn't run for.)
                c.ai.gameMaster = false;
            });
            TaskForce amphibious = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "bolshoy_kamen" && t != amphibious);
            amphibious.InPortSince = sim.State.Now.AddDays(-3);
            TaskForce escort = Krivaks(sim, "Escort Brigade", "bolshoy_kamen", 5);
            Empty(escort);
            if (!stock)
                sim.State.StockOf("bolshoy_kamen").Ammo.Clear();
            SideAiState ai = sim.AI.Memory("red");
            Plan(sim);
            return (sim, ai, escort);
        }
        int Called(SideAiState ai) => ai.Tasks.OfType<ReturnTask>().Count(t => t.PortId == "bolshoy_kamen");

        var (s, red, escort) = World(stock: true);
        var context = new AiContext { State = s.State, Catalog = s.Catalog, Logistics = s.Logistics };
        Assert.True(AiTask.MendsHere(context, escort, Commander.EscortWaitHours), "(Bolshoy Kamen can rearm it)");
        Assert.True(!red.Tasks.OfType<InvasionTask>().Any() && Called(red) == 0 && red.TaskOf(escort.Id) == null,
            "the port can rearm it: the landing waits for it, none called: " + string.Join("; ", red.Tasks.Select(t => t.Describe(s.State))));
        (s, red, escort) = World(stock: false);
        Assert.True(Called(red) > 0, "the port can't: groups are called in for the landing: " + string.Join("; ", red.Tasks.Select(t => t.Describe(s.State))));
        Assert.True(red.TaskOf(escort.Id) is ReturnTask { PortId: string port } && port != "bolshoy_kamen", $"and the escort sails for a port that can rearm it ({red.TaskOf(escort.Id)?.Describe(s.State)})");
    }

    // --- F55: supply priorities ------------------------------------------------------------------------------------------------------

    // The player's Low on Kure: red takes Kure and sets it High (our groups near), in its own memory; the player's choice kept and his
    // again once he retakes it. An older save's (red's written among the player's) are dropped there at red's first round.
    public static void TheAisSupplyPrioritiesAreItsOwn()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = sim.AI.Memory("red");
        Plan(sim);
        Assert.True(ai.SupplyPriorities.Count > 0 && ai.SupplyPriorities.Keys.All(id => sim.State.OwnerOf(id) == "red"), "(red's, in its memory)");
        sim.State.SupplyPriorities["kure"] = SupplyPriority.Low;
        sim.State.BaseOwner["kure"] = "red";
        AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "kure"), 180, 100));
        sim.State.Now = sim.State.Now.AddHours(1);
        Plan(sim);
        Assert.True(ai.SupplyPriorities["kure"] == SupplyPriority.High && sim.State.PriorityOf("kure") == SupplyPriority.High, $"red's High while it holds Kure ({sim.State.PriorityOf("kure")})");
        Assert.True(sim.State.SupplyPriorities["kure"] == SupplyPriority.Low, "the player's choice untouched");
        sim.State.BaseOwner["kure"] = "blue";
        Assert.True(sim.State.PriorityOf("kure") == SupplyPriority.Low, "retaken: the player's Low again");

        CampaignSim old = TestWorld.NewSim();
        old.State.SupplyPriorities["vladivostok"] = SupplyPriority.High;
        old.State.SupplyPriorities["kure"] = SupplyPriority.Low;
        Plan(old);
        Assert.True(!old.State.SupplyPriorities.ContainsKey("vladivostok") && old.State.SupplyPriorities["kure"] == SupplyPriority.Low,
            "an older save's: red's dropped from the player's, the player's own kept");
    }

    // --- F57: a raid's new target -----------------------------------------------------------------------------------------------------

    // A strike whose target is lost takes another only if a spotter of its side holds it (as any raid: Commander.StrikeAt); else home.
    // The search aircraft that holds it stays on it as the raid's spotter.
    public static void ARaidRetargetsOnlyAGroupASpotterHolds()
    {
        (AiContext Context, AirMissionTask Strike, Flight Raid, TaskForce Target, AirMissionTask Search) Setup(bool spotted)
        {
            CampaignSim sim = TestWorld.NewSim();
            var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = new SideAiState { SideId = "red" } };
            Squadron bombers = sim.State.Squadrons.First(s => s.Name == "Backfire Regiment");
            sim.Air.Launch(sim.Air.Prepare(bombers, bombers.Airframes[0].UnitIni, "AntiShip", 2, "Raid 1", launchWhenReady: true, out _));
            Squadron bears = sim.State.Squadrons.First(s => s.Name == "Bear Regiment");
            sim.Air.Launch(sim.Air.Prepare(bears, bears.Airframes[0].UnitIni, "AirToAir", 1, "Bear 1", launchWhenReady: true, out _));
            Still(sim);
            sim.Advance(sim.State.Now.AddMinutes(40));
            Flight raid = sim.State.Flights.First(f => f.Name == "Raid 1"), bear = sim.State.Flights.First(f => f.Name == "Bear 1");
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Position = GeoPoint.Offset(raid.Position, 90, 100);
            var strike = new AirMissionTask { Mission = AirMission.Strike, MoverId = raid.Id, SquadronId = bombers.Id, Callsign = "Raid 1", Launched = true, TargetId = 999999 };
            var search = new AirMissionTask { Mission = AirMission.Search, MoverId = bear.Id, SquadronId = bears.Id, Callsign = "Bear 1", Launched = true, Point = desron.Position };
            context.Ai.Tasks.Add(strike);
            context.Ai.Tasks.Add(search);
            sim.State.IntelOf("red").SpottedBy[desron.Id] = bear.Id;
            context.Locate = (side, id) => id == desron.Id ? desron.Position : (GeoPoint?)null;
            context.LocateWithin = (side, id, hours) => null;
            // (Seen by a coastal radar, say: placed now; held by a spotter or not.)
            context.Enemies = side => new List<KnownEnemy> { new KnownEnemy { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, Seen = sim.State.Now, Spotted = spotted } };
            return (context, strike, raid, desron, search);
        }

        var (c, strike, raid, target, search) = Setup(spotted: false);
        Assert.True(strike.Execute(c) && strike.TargetId == 999999 && raid.Returning && !c.Ai.Struck.ContainsKey(target.Id),
            "no spotter holds it: home, the group not marked struck");
        (c, strike, raid, target, search) = Setup(spotted: true);
        Assert.True(strike.Execute(c) && strike.TargetId == target.Id && !raid.Returning, "a spotter holds it: retargeted");
        Assert.True(search.Mission == AirMission.Spot && search.TargetId == target.Id, $"the aircraft holding it stays on it ({search.Mission})");
    }

    // (Audit M13) Three groups on station needing port in the same step: AiTask.HomeGoesPerStep of them search their way home in
    // it, in the tasks' order; the third in the next step. (M04) A patrol at sea looks at NeedsPort once every AiTask.PortCheckMinutes.
    public static void WaysHomeAreSearchedAFewAStep()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = Still(sim);
        ai.Tasks.Clear();
        var stations = new List<StationTask>();
        for (int i = 0; i < 3; i++)
        {
            TaskForce group = Krivaks(sim, $"Empty Group {i + 1}", "vladivostok", 2);
            sim.Orders.Sortie(group);
            group.Position = GeoPoint.Offset(At(sim, "vladivostok"), 180, 150 + 20 * i);
            group.Route.Clear();
            group.LeavingPortUntil = default;
            Empty(group);
            var station = new StationTask { Id = sim.State.NextId(), MoverId = group.Id, Since = sim.State.Now, Point = group.Position };
            ai.Tasks.Add(station);
            stations.Add(station);
        }
        sim.AI.Update();
        Assert.True(stations.Take(AiTask.HomeGoesPerStep).All(s => s.Homeward) && !stations[2].Homeward, "two go home in the step, in the tasks' order");
        sim.State.Now = sim.State.Now.AddMinutes(1);
        sim.AI.Update();
        Assert.True(stations[2].Homeward, "the third in the next step");

        TaskForce patrolled = Krivaks(sim, "Patrol Group", "vladivostok", 2);
        sim.Orders.Sortie(patrolled);
        patrolled.Position = GeoPoint.Offset(At(sim, "vladivostok"), 180, 120);
        patrolled.LeavingPortUntil = default;
        var patrol = new PatrolTask { Id = sim.State.NextId(), MoverId = patrolled.Id, Since = sim.State.Now };
        patrol.Points.Add(GeoPoint.Offset(patrolled.Position, 180, 30));
        ai.Tasks.Add(patrol);
        sim.AI.Update();
        Assert.True(!patrol.Resupplying && patrol.NextPortCheck == sim.State.Now.AddMinutes(AiTask.PortCheckMinutes), "full: on patrol, looked at");
        Empty(patrolled);
        sim.State.Now = sim.State.Now.AddMinutes(AiTask.PortCheckMinutes - 1);
        sim.AI.Update();
        Assert.True(!patrol.Resupplying, "emptied: not looked at again yet");
        sim.State.Now = sim.State.Now.AddMinutes(1);
        sim.AI.Update();
        Assert.True(patrol.Resupplying, "PortCheckMinutes on: home to resupply");
    }

    // (Audit M13) A step that failed and is run again for the same minute (CampaignSim.Advance puts the clock
    // back) counts its ways home afresh (AiContext.NewStep): the groups that searched in the failed attempt search again.
    public static void AStepRunAgainCountsItsWaysHomeAfresh()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = Still(sim);
        ai.Tasks.Clear();
        var stations = new List<StationTask>();
        for (int i = 0; i < AiTask.HomeGoesPerStep; i++)
        {
            TaskForce group = Krivaks(sim, $"Empty Group {i + 1}", "vladivostok", 2);
            sim.Orders.Sortie(group);
            group.Position = GeoPoint.Offset(At(sim, "vladivostok"), 180, 150 + 20 * i);
            group.Route.Clear();
            group.LeavingPortUntil = default;
            Empty(group);
            var station = new StationTask { Id = sim.State.NextId(), MoverId = group.Id, Since = sim.State.Now, Point = group.Position };
            ai.Tasks.Add(station);
            stations.Add(station);
        }
        sim.AI.Update();
        Assert.True(stations.All(s => s.Homeward), "both search their way home in the step");
        // (The attempt failed after them: the tasks and groups as they were, the same minute again.)
        foreach (StationTask s in stations)
        {
            TaskForce group = sim.State.TaskForces.First(t => t.Id == s.MoverId);
            group.Route.Clear();
            group.DestinationPortId = null;
            s.Homeward = false;
            s.NextCheck = default;
        }
        sim.AI.Update();
        Assert.True(stations.All(s => s.Homeward), "run again for the same minute: both search again, the failed attempt's count gone");
    }

    // (Audit M04) A battle's result applied, auto-resolved or played (Battles.Apply): the tasks of the groups
    // that fought look at their need of port at their next step (AiTask.NextPortCheck back to default), not up to PortCheckMinutes later.
    public static void ABattleMakesTheLookAtPortDueAtOnce()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState ai = Still(sim);
        ai.Tasks.Clear();
        TaskForce red = Krivaks(sim, "Patrol Group", "vladivostok", 2);
        sim.Orders.Sortie(red);
        red.Position = GeoPoint.Offset(At(sim, "vladivostok"), 180, 120);
        red.LeavingPortUntil = default;
        var patrol = new PatrolTask { Id = sim.State.NextId(), MoverId = red.Id, Since = sim.State.Now, NextPortCheck = sim.State.Now.AddMinutes(AiTask.PortCheckMinutes) };
        patrol.Points.Add(GeoPoint.Offset(red.Position, 180, 30));
        ai.Tasks.Add(patrol);
        var untouched = new PatrolTask { Id = sim.State.NextId(), MoverId = -1, Since = sim.State.Now, NextPortCheck = patrol.NextPortCheck };
        ai.Tasks.Add(untouched);
        TaskForce blue = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0);
        if (!blue.AtSea)
            sim.Orders.Sortie(blue);
        blue.Position = GeoPoint.Offset(red.Position, 90, 20);
        blue.Route.Clear();
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(red.Position, blue.Position), At = sim.State.Now,
                                          PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea };
        engagement.Contacts.Add(red);
        engagement.Contacts.Add(blue);
        var deployment = new Deployment();
        deployment.TaskForces.Add(blue);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(plan.Units.Any(u => u.TaskForce == red), "the patrol is in the battle");
        sim.Battles.Apply(plan, new HashSet<string>(), 1);
        Assert.True(patrol.NextPortCheck == default, "the patrol looks at port at its next step");
        Assert.True(untouched.NextPortCheck != default, "a task whose group wasn't in it keeps its time");
    }
}
