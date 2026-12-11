using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.22, batch 3a: balance, AI and data fixes after the alpha.
internal static class BalanceReviewTests
{
    private static CampaignDefinition _real;
    private static NavGrid _realNav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid RealNav => _realNav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap), Real.bounds);

    private static BaseDefinition Base(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    private static TaskForce Group(CampaignSim sim, string side, string name, GeoPoint at, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Nation = side == "red" ? "Soviet" : "US", Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Fuel = 1 };
            Logistics.Fill(hull, sim.Catalog.Ship(unit));
            group.Ships.Add(hull);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    private static TaskForce InPort(CampaignSim sim, string side, string name, string port, params string[] units)
    {
        TaskForce group = Group(sim, side, name, sim.State.Position(Base(sim, port)), units);
        group.PortId = port;
        return group;
    }

    private static void Plan(CampaignSim sim, string side = "red")
    {
        sim.AI.Memory(side).NextPlan = sim.State.Now;
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(1));
    }

    // --- 1. Victory: Hawaii exempt, red's reach ---------------------------------------------------------------

    // Hawaii exempt: Pearl Harbor and Hickam are no objectives of red's, though blue must hold them; red holding all
    // the rest has won, told so.
    public static void HawaiiIsNoObjectiveForTheEnemy()
    {
        CampaignState state = StateFactory.Create(Real, new FixedCatalog());
        List<string> red = Victory.Objectives(state, "red").Select(b => b.id).ToList(), blue = Victory.Objectives(state, "blue").Select(b => b.id).ToList();
        Assert.True(!red.Contains("pearl_harbor") && !red.Contains("hickam") && red.Contains("guam") && red.Contains("wake"), "Hawaii not red's objective");
        Assert.True(blue.Contains("pearl_harbor") && blue.Contains("hickam"), "blue must hold it");
        foreach (string id in red)
            state.BaseOwner[id] = "red";
        Victory.Check(state);
        Assert.True(state.Victor == "red" && state.OwnerOf("pearl_harbor") == "blue"
                    && state.Messages.Any(m => m.Text.StartsWith("Defeat.") && m.Text.Contains("Pearl Harbor")), "red wins with Pearl Harbor still blue's, told");
    }

    // Reach measured from any base it holds, 2,500 nm; red can still win, as EveryObjectiveCanBeTaken proved before: from what red holds at the start, each red objective can be invaded in turn by the AI's own rule (an enemy
    // port or island airfield within Commander.InvasionReachNm of a base red holds, by sea from one of its ports; an airfield
    // with a port falls with it), until red holds them all and has won.
    public static void RedCanWinFromWhatItHolds()
    {
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), RealNav, catalog);
        CampaignState state = sim.State;
        GeoPoint At(BaseDefinition b) => state.Position(b);
        bool progress = true;
        var order = new List<string>();
        while (progress)
        {
            progress = false;
            List<BaseDefinition> held = state.Definition.bases.Where(b => state.OwnerOf(b.id) == "red").ToList();
            List<BaseDefinition> ports = held.Where(b => b.kind != BaseKind.AirBase).ToList();
            foreach (BaseDefinition objective in Victory.ToTake(state, "red"))
            {
                BaseDefinition target = objective.kind == BaseKind.AirBase && objective.port != null ? Real.Base(objective.port) : objective;
                if (state.OwnerOf(target.id) == "red" || !sim.Invasions.Invadable(target, "red")
                    || !held.Any(h => GeoPoint.DistanceNm(At(h), At(target)) <= Commander.InvasionReachNm)
                    || !ports.Any(p => RealNav.SameSea(At(p), At(target))))
                    continue;
                sim.Invasions.Capture(target, "red", new List<GroundUnit>());
                order.Add(target.id);
                progress = true;
                break;
            }
        }
        Victory.Check(state);
        Assert.True(state.Victor == "red", $"red has won; left: {string.Join(", ", Victory.ToTake(state, "red").Select(b => b.name))} (taken in turn: {string.Join(", ", order)})");
        // (Wake, Midway and Kwajalein are beyond 1,200 nm of any port red could hold: only its airfields bring them in reach.)
        Assert.True(order.Contains("midway") && Commander.InvasionReachNm == 2500, "Midway taken");
    }

    // The AI's landings reach a target within InvasionReachNm of any base it holds, however far from the landing's port
    // (Reach measured from any base it holds): every blue base but Guam's made red's, the landing at Bolshoy Kamen
    // (some 1,900 nm off, beyond the old 1,200) sails for Guam.
    public static void TheAiLandsWithinReachOfAnyBaseItHolds()
    {
        var (sim, amphibious) = Landing();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Convoy == null);
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && b.id != "guam" && b.id != "andersen"))
            sim.State.BaseOwner[b.id] = "red";
        Assert.True(GeoPoint.DistanceNm(sim.State.Position(Base(sim, "bolshoy_kamen")), sim.State.Position(Base(sim, "guam"))) > 1200, "(Guam beyond 1,200 nm of the port)");
        Plan(sim);
        InvasionTask landing = sim.AI.Memory("red").Tasks.OfType<InvasionTask>().FirstOrDefault();
        Assert.True(landing?.BaseId == "guam" || landing?.BaseId == "andersen", $"for Guam or Andersen (its airfield has no port in the test campaign: {landing?.BaseId})");
    }

    // The fixture's Amphibious Group at Bolshoy Kamen: an Ivan Rogov and two Ropuchas, 2 battalions each, with its Petya;
    // red's other groups there gone; a free group of five Krivaks in port there; `more` Krivaks in a second group.
    // ((Rework P6, A2) The game master off: the commander's own landings (Commander.Invade) run only for a side the game master doesn't run
    // for since A2 (the tutorial's, a side before its takeover); a game master's side lands by EnemyLandings.Plan, EnemyLandingPlanTests.)
    private static (CampaignSim Sim, TaskForce Amphibious) Landing(int more = 0, Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ground.lift["wp_bdk_ivan_rogov"] = 2;
            c.ground.lift["wp_bdk_ropucha"] = 2;
            c.ai.gameMaster = false;
            edit?.Invoke(c);
        });
        TaskForce amphibious = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "bolshoy_kamen" && t != amphibious);
        InPort(sim, "red", "Escort Brigade", "bolshoy_kamen", Enumerable.Repeat("wp_skr_krivak2", 5).ToArray());
        if (more > 0)
            InPort(sim, "red", "Second Brigade", "bolshoy_kamen", Enumerable.Repeat("wp_skr_krivak2", more).ToArray());
        return (sim, amphibious);
    }

    // --- 8. Fronts ---------------------------------------------------------------------------------------------

    // The south's landing ships: three Ropuchas at Yulin (home there, 6 battalions) with a brigade of five Krivaks.
    private static TaskForce SouthernLanding(CampaignSim sim)
    {
        InPort(sim, "red", "Southern Brigade", "yulin", Enumerable.Repeat("wp_skr_krivak2", 5).ToArray());
        TaskForce south = InPort(sim, "red", "Southern Landing", "yulin", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        foreach (Hull ship in south.Ships)
            ship.HomeId = "yulin";
        return south;
    }

    // The AI's 12-day respite per front rather than global, one invasion per front (in a 60-day run before,
    // one landing group took ports on both fronts in turn): each front lands with its own landing ships
    // (their home front), on its own front's targets, in the same round if both can; a front resting holds back only its
    // own landing ships, wherever the targets.
    public static void EachFrontLandsOnItsOwn()
    {
        var (sim, amphibious) = Landing();
        TaskForce south = SouthernLanding(sim);
        Plan(sim);
        List<InvasionTask> landings = sim.AI.Memory("red").Tasks.OfType<InvasionTask>().ToList();
        InvasionTask northern = landings.FirstOrDefault(t => t.MoverId == amphibious.Id), southern = landings.FirstOrDefault(t => t.MoverId == south.Id);
        Assert.True(northern != null && AiFronts.North(Base(sim, northern.BaseId)), $"the north's on a northern target ({northern?.BaseId})");
        Assert.True(southern != null && !AiFronts.North(Base(sim, southern.BaseId)), $"the south's on a southern one, on its own ({southern?.BaseId})");

        // The north resting: its landing ships stay, though southern targets are open; the south's go.
        (sim, amphibious) = Landing();
        south = SouthernLanding(sim);
        sim.State.LastCapturedOnFront[AiFronts.FrontKey("red", true)] = sim.State.Now.AddDays(-1);
        Plan(sim);
        landings = sim.AI.Memory("red").Tasks.OfType<InvasionTask>().ToList();
        Assert.True(landings.Count == 1 && landings[0].MoverId == south.Id, $"only the south's ({string.Join(", ", landings.Select(t => t.Describe(sim.State)))})");

        // With no landing ships in the south, the north's may land there.
        (sim, amphibious) = Landing();
        Assert.True(AiFronts.LandingShips(sim.State, sim.Invasions, "red").South == 0, "(none in the south)");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && AiFronts.North(b)))
            sim.State.BaseOwner[b.id] = "red";
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Convoy == null);
        Plan(sim);
        northern = sim.AI.Memory("red").Tasks.OfType<InvasionTask>().FirstOrDefault();
        Assert.True(northern != null && !AiFronts.North(Base(sim, northern.BaseId)), $"the north's south of 25°N, the south having none ({northern?.BaseId})");
    }

    // The respite goes by the home front of the landing group that took the base, wherever the base: the north's landing
    // ships taking Subic (south of 25°N) rest the north; the base's own front only when no landing group took it.
    public static void TheRespiteGoesByTheLandingShipsHomeFront()
    {
        var (sim, amphibious) = Landing();
        sim.Orders.Sortie(amphibious);
        amphibious.Position = GeoPoint.Offset(sim.State.Position(Base(sim, "subic_bay")), 270, 10);
        sim.Invasions.Capture(Base(sim, "subic_bay"), "red", new List<GroundUnit>());
        Assert.True(sim.State.LastCapturedOnFront.ContainsKey(AiFronts.FrontKey("red", true)) && !sim.State.LastCapturedOnFront.ContainsKey(AiFronts.FrontKey("red", false))
                    && sim.State.LastCaptured["red"] == sim.State.Now, "the north rests, the south doesn't");
        sim.Invasions.Capture(Base(sim, "guam"), "red", new List<GroundUnit>());
        Assert.True(sim.State.LastCapturedOnFront.ContainsKey(AiFronts.FrontKey("red", false)), "no landing group off Guam: its own front");
    }

    // (Rework H3) Landing ships come back empty from a land front (their battalions ashore as a division): the AI
    // plans no landing with them until they have embarked again in port (a day at a naval base); then it does.
    public static void AnEmptyLandingWaitsToReembark()
    {
        var (sim, amphibious) = Landing();
        foreach (Hull ship in amphibious.Ships.Where(s => sim.Invasions.LiftOf(s) > 0))
            sim.Invasions.SetEmpty(ship);
        Plan(sim);
        SideAiState ai = sim.AI.Memory("red");
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any() && sim.Invasions.Battalions(amphibious) == 0, "empty: no landing planned");
        foreach (EmptyLift empty in sim.State.Fronts.EmptyShips)
            empty.InPortSince = sim.State.Now.AddHours(-Invasions.ReembarkHours - 1);
        // (Its escort, sent on other work meanwhile, back in port free.)
        TaskForce escort = sim.State.TaskForces.First(t => t.Name == "Escort Brigade");
        ai.Tasks.RemoveAll(t => t.MoverId == escort.Id);
        escort.PortId = "bolshoy_kamen";
        escort.Position = sim.State.Position(Base(sim, "bolshoy_kamen"));
        escort.Route.Clear();
        escort.DestinationPortId = null;
        ai.EscortWait.Clear();
        Plan(sim);
        Assert.True(sim.State.Fronts.EmptyShips.Count == 0 && ai.Tasks.OfType<InvasionTask>().Any(),
                    $"embarked again: it lands ({sim.Invasions.Battalions(amphibious)} battalions; tasks {string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))}; wait {string.Join(",", ai.EscortWait.Keys)})");
    }

    // A landing takes about the battalions it needs: twelve of the north's in port, it sails with six, the other six left
    // there for the next; and the landing ships of another front in a group go back to theirs (GatherLandings).
    public static void ALandingTakesWhatItNeeds()
    {
        var (sim, amphibious) = Landing();
        TaskForce more = InPort(sim, "red", "Second Landing", "bolshoy_kamen", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        foreach (Hull ship in more.Ships)
            ship.HomeId = "bolshoy_kamen";
        Plan(sim);
        InvasionTask landing = sim.AI.Memory("red").Tasks.OfType<InvasionTask>().FirstOrDefault();
        TaskForce sailing = sim.State.TaskForces.FirstOrDefault(t => t.Id == landing?.MoverId);
        int left = sim.State.TaskForces.Where(t => t.SideId == "red" && t.PortId == "bolshoy_kamen").Sum(sim.Invasions.Battalions);
        Assert.True(sailing != null && sim.Invasions.Battalions(sailing) == Invasions.AiBattalions && left == 6, $"six battalions sail ({(sailing == null ? 0 : sim.Invasions.Battalions(sailing))}), six stay ({left})");

        // A southern landing ship in the north's group, and a southern group strayed north: back to the south's port.
        (sim, amphibious) = Landing();
        TaskForce south = SouthernLanding(sim);
        TaskForce strayed = InPort(sim, "red", "Strayed Landing", "bolshoy_kamen", "wp_bdk_ropucha");
        strayed.Ships[0].HomeId = "yulin";
        var stray = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = "Stray", Fuel = 1, HomeId = "yulin" };
        Logistics.Fill(stray, sim.Catalog.Ship(stray.UnitIni));
        amphibious.Ships.Add(stray);
        sim.State.LastCapturedOnFront[AiFronts.FrontKey("red", true)] = sim.State.Now.AddDays(-1);
        sim.State.LastCapturedOnFront[AiFronts.FrontKey("red", false)] = sim.State.Now.AddDays(-1);
        Plan(sim);
        SideAiState ai = sim.AI.Memory("red");
        Assert.True(!amphibious.Ships.Contains(stray), "the southern ship left the north's group");
        TaskForce strayGroup = sim.State.TaskForces.First(t => t.Ships.Contains(stray));
        foreach (TaskForce group in new[] { strayed, strayGroup })
            Assert.True(ai.TaskOf(group.Id) is RegroupTask regroup && regroup.PortId == "yulin" && regroup.GroupId == south.Id,
                $"{group.Name} sails to join the south's at Yulin ({ai.TaskOf(group.Id)?.Describe(sim.State)})");
    }

    // The escort the defence calls for is enforced. Short of it (two Krivaks there, five wanted), the landing
    // calls in a group at sea and waits; after EscortWaitHours it goes with what it has.
    public static void ALandingWaitsForItsEscort()
    {
        var (sim, amphibious) = Landing();
        sim.State.TaskForces.RemoveAll(t => t.Name == "Escort Brigade");
        InPort(sim, "red", "Small Brigade", "bolshoy_kamen", "wp_skr_krivak2", "wp_skr_krivak2");
        Group(sim, "red", "Distant Brigade", GeoPoint.Offset(sim.State.Position(Base(sim, "bolshoy_kamen")), 180, 300), "wp_skr_krivak2", "wp_skr_krivak2", "wp_skr_krivak2");
        SideAiState ai = sim.AI.Memory("red");
        Plan(sim);
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any() && ai.EscortWait.ContainsKey("bolshoy_kamen"), "it waits");
        List<ReturnTask> called = ai.Tasks.OfType<ReturnTask>().Where(t => t.PortId == "bolshoy_kamen").ToList();
        int coming = called.Sum(t => sim.State.TaskForces.First(g => g.Id == t.MoverId).Ships.Count);
        Assert.True(coming >= 2, $"groups called in for the two short ({string.Join("; ", called.Select(t => t.Describe(sim.State)))})");
        ai.EscortWait["bolshoy_kamen"] = sim.State.Now.AddHours(-Commander.EscortWaitHours - 1);
        Plan(sim);
        InvasionTask landing = ai.Tasks.OfType<InvasionTask>().FirstOrDefault();
        Assert.True(landing != null && !ai.EscortWait.ContainsKey("bolshoy_kamen") && amphibious.Ships.Count(s => sim.Invasions.LiftOf(s) == 0) == 3,
            $"after two days it goes, with what it has ({amphibious.Ships.Count(s => sim.Invasions.LiftOf(s) == 0)} escorts)");
    }

    // In a 90-day run the south took Australian home soil (no objective of red's) and never Guam. Its objectives
    // come first: the target the landing would take, made the enemy's home soil, is passed over for an objective.
    public static void ObjectivesComeBeforeHomeSoil()
    {
        var (sim, amphibious) = Landing();
        Plan(sim);
        string first = sim.AI.Memory("red").Tasks.OfType<InvasionTask>().FirstOrDefault()?.BaseId;
        Assert.True(first != null, "(a target)");
        var (sim2, amphibious2) = Landing(edit: c => c.Base(first).homeland = true);
        Assert.True(!Victory.Objectives(sim2.State, "red").Any(b => b.id == first), $"({first} no objective now)");
        Plan(sim2);
        string second = sim2.AI.Memory("red").Tasks.OfType<InvasionTask>().FirstOrDefault()?.BaseId;
        Assert.True(second != null && second != first && Victory.Objectives(sim2.State, "red").Any(b => b.id == second), $"an objective instead of {first}: {second}");
    }

    // Before: landings sailed bare after the wait. With fewer than MinEscorts to be had, the landing never sails: it
    // calls from further out, else goes back to a port of its front with warships.
    public static void NoLandingSailsBare()
    {
        var (sim, amphibious) = Landing();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t != amphibious && t.Convoy == null && !t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        amphibious.Ships.RemoveAll(s => sim.Invasions.LiftOf(s) == 0);
        SideAiState ai = sim.AI.Memory("red");
        Plan(sim);
        ai.EscortWait["bolshoy_kamen"] = sim.State.Now.AddHours(-Commander.EscortWaitHours - 1);
        Plan(sim);
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any(), "no escort to be had: it doesn't sail");
        // Two warships in port: still too few. A third: it goes, after the wait, with three.
        InPort(sim, "red", "Pair", "bolshoy_kamen", "wp_skr_krivak2", "wp_skr_krivak2");
        Plan(sim);
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any(), "two: too few");
        InPort(sim, "red", "Third", "bolshoy_kamen", "wp_skr_krivak2");
        Plan(sim);
        InvasionTask landing = ai.Tasks.OfType<InvasionTask>().FirstOrDefault();
        TaskForce sailing = sim.State.TaskForces.FirstOrDefault(t => t.Id == landing?.MoverId);
        Assert.True(sailing != null && sailing.Ships.Count(s => sim.Invasions.LiftOf(s) == 0) == Commander.MinEscorts, "three: it goes");
    }

    // Before: CallEscort sortied groups from other ports with no readiness check. A group in Vladivostok out of
    // fuel isn't called; a ready one is.
    public static void OnlyReadyGroupsAreCalledIn()
    {
        var (sim, amphibious) = Landing();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t != amphibious && t.Convoy == null && !t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        TaskForce dry = InPort(sim, "red", "Dry Brigade", "vladivostok", Enumerable.Repeat("wp_skr_krivak2", 5).ToArray());
        foreach (Hull ship in dry.Ships)
            ship.Fuel = 0.1;
        SideAiState ai = sim.AI.Memory("red");
        Plan(sim);
        Assert.True(!(ai.TaskOf(dry.Id) is ReturnTask { PortId: "bolshoy_kamen" }), $"not the dry one ({ai.TaskOf(dry.Id)?.Describe(sim.State)})");
        TaskForce ready = InPort(sim, "red", "Ready Brigade", "vladivostok", Enumerable.Repeat("wp_skr_krivak2", 5).ToArray());
        Plan(sim);
        Assert.True(ai.TaskOf(ready.Id) is ReturnTask { PortId: "bolshoy_kamen" }, $"the ready one ({ai.TaskOf(ready.Id)?.Describe(sim.State)})");
    }

    // The opening landings (campaign.json "invasions") count for their target's front: a southern landing group on an
    // opening landing in the north neither holds the south's landings back nor rests the south when the base falls.
    public static void TheOpeningCountsForItsTargetsFront()
    {
        var (sim, amphibious) = Landing();
        TaskForce south = SouthernLanding(sim);
        sim.State.TaskForces.Remove(sim.State.TaskForces.First(t => t.Name == "Southern Brigade"));
        sim.Orders.Sortie(south);
        BaseDefinition target = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && AiFronts.North(b) && b.kind != BaseKind.AirBase);
        south.Position = GeoPoint.Offset(sim.State.Position(target), 0, 10);
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = south.Id, BaseId = target.id, Opening = true, Since = sim.State.Now });
        sim.Invasions.Capture(target, "red", new List<GroundUnit>());
        Assert.True(sim.State.LastCapturedOnFront.ContainsKey(AiFronts.FrontKey("red", true)) && !sim.State.LastCapturedOnFront.ContainsKey(AiFronts.FrontKey("red", false)),
            $"{target.name} taken by the opening landing: the north rests, not the south");
    }

    // Now and then (FeintChance, seeded by side and hour) a light group sails towards the next best target: over a day's
    // hours, some landings send one and others don't.
    public static void LandingsSometimesFeint()
    {
        int feints = 0, tries = 24;
        for (int hour = 0; hour < tries; hour++)
        {
            var (sim, amphibious) = Landing();
            sim.State.Now = sim.State.Now.AddHours(hour);
            foreach (int i in new[] { 1, 2 })
                Group(sim, "red", $"Light Group {i}", GeoPoint.Offset(sim.State.Position(Base(sim, "bolshoy_kamen")), 150, 60 + 20 * i), "wp_skr_krivak2", "wp_skr_krivak2");
            Plan(sim);
            if (sim.AI.Memory("red").Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Scout && l.Name.EndsWith("(a feint)")))
                feints++;
        }
        Assert.True(feints > 0 && feints < tries, $"{feints} feints in {tries} landings");
    }

    // Landing ships count on the front of the port they are in or sailed from (before, a northern group sailing south
    // to retake Tsoying counted as the south's), where they are in an older save's group at sea.
    public static void LandingShipsCountOnTheirHomeFront()
    {
        var (sim, amphibious) = Landing();
        Assert.True(AiFronts.LandingShips(sim.State, sim.Invasions, "red").North >= 3, "in port at Bolshoy Kamen: the north's");
        sim.Orders.Sortie(amphibious);
        amphibious.Position = new GeoPoint(21, 122);
        Assert.True(amphibious.SailedFrom == "bolshoy_kamen" && AiFronts.North(sim.State, amphibious), "sailed from Bolshoy Kamen, south of 25°N: still the north's");
        amphibious.SailedFrom = null;
        Assert.True(!AiFronts.North(sim.State, amphibious), "an older save's: where it is");
    }

    // --- 18. Targets weighed, escorts sized ----------------------------------------------------------------------

    // AI invasion targets scored by distance × (1 + known defence near the target), the escort's size
    // proportional to the known threat. The one target left (Guam), with blue's carrier group known off it: the landing
    // takes more escorts than the five it takes against an undefended one; and between two targets, the defended one is
    // left for the other.
    public static void TheAiWeighsDefenceAndSizesItsEscort()
    {
        string[] guards = { "CVBG Kitty Hawk", "DESRON 15", "CVBG Enterprise", "Escort Flotilla 3" };
        (CampaignSim Sim, TaskForce Amphibious) Guam(bool defended)
        {
            var (sim, amphibious) = Landing(more: 4);
            // (Blue's other groups gone: those in the ports made red's would put to sea and draw red's groups after them.)
            sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Convoy == null && !(defended && guards.Contains(t.Name)));
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && b.id != "guam" && b.id != "andersen"))
                sim.State.BaseOwner[b.id] = "red";
            foreach (TaskForce guard in sim.State.TaskForces.Where(t => guards.Contains(t.Name)).ToList())
            {
                sim.Orders.Sortie(guard);
                guard.Position = GeoPoint.Offset(sim.State.Position(Base(sim, "guam")), 300, 100);
                guard.Route.Clear();
            }
            Plan(sim);
            return (sim, amphibious);
        }
        int Escorts((CampaignSim Sim, TaskForce Amphibious) x) => x.Amphibious.Ships.Count(s => x.Sim.Invasions.LiftOf(s) == 0);
        var open = Guam(defended: false);
        var held = Guam(defended: true);
        Assert.True(open.Sim.AI.Memory("red").Tasks.OfType<InvasionTask>().Any(t => t.BaseId == "guam" || t.BaseId == "andersen") && held.Sim.AI.Memory("red").Tasks.OfType<InvasionTask>().Any(t => t.BaseId == "guam" || t.BaseId == "andersen"), "(both for Guam)");
        // (The five Krivaks; defended, the second brigade too, up to EscortMost.)
        Assert.True(Escorts(open) >= Commander.EscortLeast && Escorts(open) < Commander.EscortMost, $"undefended: the least escort ({Escorts(open)})");
        Assert.True(Escorts(held) > Escorts(open) && Escorts(held) <= Commander.EscortMost, $"defended: more ({Escorts(held)} against {Escorts(open)})");

        // Two targets left, Guam (with Andersen) and Wake, the nearer (Guam) defended: Wake is chosen. (Far from red's bases, so
        // no group of red's is sent after the defenders.)
        var (sim2, amphibious2) = Landing(more: 4);
        sim2.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Convoy == null && !guards.Contains(t.Name));
        foreach (BaseDefinition b in sim2.State.Definition.bases.Where(b => sim2.State.OwnerOf(b.id) == "blue" && b.id != "guam" && b.id != "andersen" && b.id != "wake"))
            sim2.State.BaseOwner[b.id] = "red";
        GeoPoint kamen = sim2.State.Position(Base(sim2, "bolshoy_kamen"));
        Assert.True(GeoPoint.DistanceNm(kamen, sim2.State.Position(Base(sim2, "guam"))) < GeoPoint.DistanceNm(kamen, sim2.State.Position(Base(sim2, "wake"))), "(Guam the nearer)");
        foreach (TaskForce guard in sim2.State.TaskForces.Where(t => guards.Contains(t.Name)).ToList())
        {
            sim2.Orders.Sortie(guard);
            guard.Position = GeoPoint.Offset(sim2.State.Position(Base(sim2, "guam")), 300, 60);
            guard.Route.Clear();
        }
        Plan(sim2);
        InvasionTask landing = sim2.AI.Memory("red").Tasks.OfType<InvasionTask>().FirstOrDefault();
        Assert.True(landing?.BaseId == "wake", $"not Guam under four groups: {landing?.BaseId}");
    }

    // --- 6. Convoys -------------------------------------------------------------------------------------------

    // AI warships start to escort convoys when losses mount (after 2 convoys lost in 7 days on a lane): a red
    // convoy sailing on a lane where two were hit within the week gets a free warship group as escort, sailing with it on
    // the player's Escort mission; with one loss, none.
    public static void TheAiEscortsItsConvoysOnceLossesMount()
    {
        foreach (int losses in new[] { 1, 2 })
        {
            CampaignSim sim = TestWorld.NewSim(c =>
            {
                c.Base("shanghai").depot = true;
                c.convoys.merchants["China"] = new List<string> { "civ_ms_murom" };
            });
            TaskForce convoy = sim.Supply.Sail("red", Base(sim, "shanghai"), Base(sim, "yulin"), new BaseStock { ShipFuelT = 5000 }, fromDepot: false);
            Assert.True(convoy != null, "(a convoy sails)");
            // (A guard for the depot in port, so the group at sea is free.)
            InPort(sim, "red", "Depot Guard", "shanghai", "wp_skr_krivak2", "wp_skr_krivak2");
            Group(sim, "red", "Escort Group", GeoPoint.Offset(convoy.Position, 100, 100), "wp_skr_krivak2", "wp_skr_krivak2", "wp_skr_krivak2");
            SideAiState ai = sim.AI.Memory("red");
            for (int i = 0; i < losses; i++)
                ai.ConvoyLosses.Add(new ConvoyLoss { Lane = ConvoyLoss.LaneOf(convoy.Convoy), When = sim.State.Now.AddDays(-2 - i) });
            Plan(sim);
            EscortTask task = ai.Tasks.OfType<EscortTask>().FirstOrDefault(t => t.ConvoyId == convoy.Id);
            if (losses < Commander.ConvoyEscortLosses)
            {
                Assert.True(task == null, "one convoy hit: no escort");
                continue;
            }
            Assert.True(task != null, $"an escort for {convoy.Name}: {string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))}");
            TaskForce group = sim.State.TaskForces.First(t => t.Id == task.MoverId);
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(group.AtSea && group.Mission?.Kind == MissionKind.Escort && group.Mission.TargetId == convoy.Id, "sailing with it");
            // The convoy gone (sunk): the escort is over, its mission dropped, the group seen to as any other.
            sim.State.TaskForces.Remove(convoy);
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(!ai.Tasks.OfType<EscortTask>().Any(t => t.MoverId == group.Id) && group.Mission?.Kind != MissionKind.Escort,
                $"over: {ai.TaskOf(group.Id)?.Describe(sim.State)}");
            // Losses a week old are forgotten: no new escorts on that lane.
            sim.State.Now = sim.State.Now.AddDays(Commander.ConvoyEscortDays);
            Plan(sim);
            Assert.True(ai.ConvoyLosses.Count == 0, "losses forgotten after a week");
        }
    }

    // Diminishing rewards for sinking hostile merchants: a merchant counts half its value, each further convoy hit by
    // the same side within 24 h half again; a day on, half again only; the convoy's side remembers each loss on its lane.
    public static void MerchantsCountLessAndLessWithinADay()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideAiState redAi = sim.AI.Memory("red");
        double Sink(int id)
        {
            TaskForce convoy = Group(sim, "red", $"Convoy {id}", new GeoPoint(20, 150), "civ_ms_murom", "civ_ms_murom", "civ_ms_murom");
            convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "yulin", Ships = 3 };
            var plan = new BattlePlan { Engagement = new Engagement { Id = id, Point = convoy.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
            foreach (Hull hull in convoy.Ships)
                plan.Units.Add(new BattleUnit { Tag = $"m{hull.Id}", SideId = "red", UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = convoy, Hull = hull, GroupName = convoy.Name });
            sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Take(2).Select(u => u.Tag)), 1);
            return sim.State.Reports.Last().Enemy.ValueLost;
        }
        double first = Sink(901);
        sim.State.Now = sim.State.Now.AddHours(1);
        double second = Sink(902);
        sim.State.Now = sim.State.Now.AddHours(1);
        double third = Sink(903);
        Assert.True(first == 2 * Scoring.MerchantValue * Scoring.MerchantShare && second == first / 2 && third == first / 4, $"{first}, {second}, {third}");
        sim.State.Now = sim.State.Now.AddHours(Scoring.ConvoyRewardHours);
        Assert.True(Sink(904) == first, "a day on: half value again");
        Assert.True(redAi.ConvoyLosses.Count == 4 && redAi.ConvoyLosses.All(l => l.Lane == "shanghai>yulin"), "remembered by lane");

        // The owner loses as much less (its renown counted its losses at the same value before; no renown
        // loss now): red sinking a Knox while two of its merchants go down, a day on, earns a quarter of the Knox.
        sim.State.Now = sim.State.Now.AddHours(Scoring.ConvoyRewardHours);
        TaskForce last = Group(sim, "red", "Convoy 905", new GeoPoint(20, 150), "civ_ms_murom", "civ_ms_murom", "civ_ms_murom");
        last.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "yulin", Ships = 3 };
        TaskForce knox = Group(sim, "blue", "Knox", new GeoPoint(20, 150.2), "usn_ff_knox_84");
        var both = new BattlePlan { Engagement = new Engagement { Id = 905, Point = last.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (Hull hull in last.Ships)
            both.Units.Add(new BattleUnit { Tag = $"m{hull.Id}", SideId = "red", UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = last, Hull = hull, GroupName = last.Name });
        both.Units.Add(new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, TaskForce = knox, Hull = knox.Ships[0], GroupName = knox.Name });
        sim.Battles.Apply(both, new HashSet<string>(both.Units.Where(u => u.SideId == "red").Take(2).Select(u => u.Tag).Append("knox")), 1);
        BattleReport report = sim.State.Reports.Last();
        double knoxValue = Scoring.ShipValue(sim.Catalog.Ship("usn_ff_knox_84"));
        Assert.True(report.Enemy.ValueLost == first && report.Enemy.Renown == (int)Math.Round(Scoring.RenownShare * (knoxValue - Scoring.LossRenownShare * first)) + Scoring.VictoryRenown,
            $"red: lost {report.Enemy.ValueLost}, renown {report.Enemy.Renown}");
    }

    // --- 22. Fighter patrols ------------------------------------------------------------------------------------

    // The AI pulls a CAP station back after losses, skipping it 24-48 h after losing a pair: a station where its patrols
    // lost two fighters is left alone for 48 h; one lost 30 h ago no longer keeps it off.
    public static void TheAiKeepsOffACostlyPatrolStation()
    {
        List<AirMissionTask> Caps(Action<CampaignSim> before)
        {
            CampaignSim sim = TestWorld.NewSim();
            before?.Invoke(sim);
            Plan(sim);
            return sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Where(t => t.Standing).ToList();
        }
        List<AirMissionTask> usual = Caps(null);
        Assert.True(usual.Count > 0, "(some standing patrols)");
        GeoPoint station = usual[0].Point;
        bool Near(List<AirMissionTask> caps) => caps.Any(t => GeoPoint.DistanceNm(t.Point, station) <= CapLoss.SameStationNm);
        List<AirMissionTask> after = Caps(sim => sim.AI.Memory("red").CapLosses.Add(new CapLoss { At = station, When = sim.State.Now.AddHours(-40), Aircraft = 2 }));
        Assert.True(!Near(after), "a pair lost there 40 h ago: kept off");
        after = Caps(sim => sim.AI.Memory("red").CapLosses.Add(new CapLoss { At = station, When = sim.State.Now.AddHours(-30), Aircraft = 1 }));
        Assert.True(Near(after), "one lost 30 h ago: back");
    }

    // Renown halved for repeated kills at the same CAP station within 24 h: fighters of a red standing patrol shot
    // down where it lost some within the day earn half the renown (the same points); the losses are remembered there.
    public static void RepeatedKillsAtAPatrolStationEarnHalfTheRenown()
    {
        CampaignSim sim = TestWorld.NewSim();
        var station = new GeoPoint(44, 140);
        (int Points, int Renown) ShootDown(int id)
        {
            var flight = new Flight { Id = sim.State.NextId(), Name = $"CAP {id}", SideId = "red", UnitIni = "wp_su-15", LoadoutName = "AirToAir", Position = station, FuelNm = 500, MaxFuelNm = 1000 };
            for (int i = 0; i < 2; i++)
                flight.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "wp_su-15", Status = AirframeStatus.Airborne });
            sim.State.Flights.Add(flight);
            sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), MoverId = flight.Id, Mission = AirMission.Cap, Standing = true, Point = station, Launched = true, Count = 2 });
            var plan = new BattlePlan { Engagement = new Engagement { Id = id, Point = station, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
            foreach (Airframe airframe in flight.Airframes)
                plan.Units.Add(new BattleUnit { Tag = $"a{airframe.Id}", SideId = "red", UnitIni = "wp_su-15", Kind = BattleUnitKind.Aircraft, Flight = flight, Airframe = airframe, LoadoutName = "AirToAir", GroupName = flight.Name });
            sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Select(u => u.Tag)), 0.5);
            return (sim.State.Reports.Last().Player.Points, sim.State.Reports.Last().Player.Renown);
        }
        var first = ShootDown(801);
        sim.State.Now = sim.State.Now.AddHours(6);
        var again = ShootDown(802);
        Assert.True(again.Points == first.Points && again.Renown < first.Renown, $"points {first.Points} and {again.Points}, renown {first.Renown} then {again.Renown}");
        double value = 2 * Scoring.AircraftValue(sim.Catalog.Aircraft("wp_su-15"));
        Assert.True(first.Renown == (int)Math.Round(Scoring.RenownShare * value) + Scoring.VictoryRenown
                    && again.Renown == (int)Math.Round(Scoring.RenownShare * value * Scoring.CapRewardShare) + Scoring.VictoryRenown, "half the renown");
        Assert.True(sim.AI.Memory("red").CapLosses.Sum(l => l.Aircraft) == 4, "the losses remembered at the station");
    }

    // --- 11. Ranks, losses, air wings -----------------------------------------------------------------------------

    // Carrier air-wing losses count (LossRenownShare 1.0 at first, now 0): a carrier's aircraft shot down (auto-resolve's) are passed
    // to the battle's result and, since the carriers keep their wings (0.22 batch 3b part 2, Scoring.CountAirWingLosses on;
    // CarrierWingTests), scored once taken off a kept wing: a tag that is no carrier of the battle with a wing scores nothing
    // (else renown for free); their value counts for both sides, listed among the losses.
    public static void CarrierAircraftLostWaitForTheirWings()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 701, Point = frunze.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        Hull ship = frunze.Ships[0];
        plan.Units.Add(new BattleUnit { Tag = "s1", SideId = "red", UnitIni = ship.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = frunze, Hull = ship, GroupName = frunze.Name });
        var lost = new List<(string, string, string)> { ("blue", "c1", "usn_f-14a"), ("blue", "c1", "usn_f-14a") };
        sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: lost);
        BattleReport report = sim.State.Reports.Last();
        Assert.True(Scoring.CountAirWingLosses && report.Player.ValueLost == 0 && report.Player.Lost.Count == 0,
            "on, but not for a carrier the battle doesn't have (no kept wing to take them off)");
        // What Scoring makes of them once on: their value, listed.
        BattleReport counted = Scoring.Report(plan, new HashSet<string>(), 1, sim.Catalog, "here", true, airWingLost: lost.Select(l => (l.Item1, l.Item3)).ToList());
        double value = 2 * Scoring.AircraftValue(sim.Catalog.Aircraft("usn_f-14a"));
        Assert.True(counted.Player.ValueLost == value && counted.Enemy.ValueDestroyed == value && counted.Player.Lost.Count(l => l.Contains("air wing")) == 2,
            $"{counted.Player.ValueLost} lost, {string.Join(", ", counted.Player.Lost)}");
        // (Losses never reduce renown.)
        Assert.True(Scoring.LossRenownShare == 0, "losses cost no renown");
    }

    // --- 9. Admiralty holds, Avoid ----------------------------------------------------------------------------------

    // Hold progress (a barrier, a blockade, a base defended, a route cleared) needs 3 warships; a route,
    // anti-submarine ones; landing ships don't count.
    public static void AreasAreHeldOnlyByThreeWarships()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.ground.lift["usn_lst_newport"] = 1);
        var area = new GeoPoint(30, 140);
        AdmiraltyOrder Order(OrderKind kind)
        {
            var order = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = kind, Status = OrderStatus.Active, Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(5),
                                             DurationHours = 120, Area = area, AreaNm = 50, Required = 100, Title = kind.ToString() };
            sim.State.AdmiraltyOrders.Add(order);
            return order;
        }
        AdmiraltyOrder barrier = Order(OrderKind.Barrier), route = Order(OrderKind.ClearRoute);
        Group(sim, "blue", "Two", area, "usn_ff_knox_84", "usn_ff_knox_84");
        TaskForce lst = Group(sim, "blue", "Landing", GeoPoint.Offset(area, 0, 10), "usn_lst_newport");
        sim.Admiralty.Update(1);
        Assert.True(barrier.Progress == 0 && route.Progress == 0, "two frigates and a landing ship: no hours");
        Group(sim, "blue", "Cruiser", GeoPoint.Offset(area, 90, 10), "usn_cg_leahy");
        sim.Admiralty.Update(1);
        Assert.True(barrier.Progress == 1 && route.Progress == 0, $"three warships, a cruiser among them: the barrier held ({barrier.Progress}); the route needs three ASW ships ({route.Progress})");
        Group(sim, "blue", "Frigate", GeoPoint.Offset(area, 180, 10), "usn_ff_knox_84");
        sim.Admiralty.Update(1);
        Assert.True(route.Progress == 1 && lst.Ships.Count == 1, $"three ASW ships: the route ({route.Progress})");
    }

    // Avoid −20 % when the enemy is actively intercepting (an AI InterceptTask on one of our groups in contact).
    public static void AvoidingIsHarderWhenIntercepted()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(frunze);
        desron.Position = new GeoPoint(30, 150);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 60);
        var engagement = new Engagement { Id = 601, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(desron);
        engagement.Contacts.Add(frunze);
        double before = sim.Battles.AvoidChance(engagement);
        sim.AI.Memory("red").Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = frunze.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
        double after = sim.Battles.AvoidChance(engagement);
        Assert.True(before > 0.35 && Math.Abs(before - after - Battles.InterceptedAvoid) < 1e-9, $"{before:P0} then {after:P0}");
    }

    // --- 10. Auto-resolve under the fog ------------------------------------------------------------------------------

    // Unidentified enemies estimated against an assumed composition (count × median class of that side): the odds
    // count each unit of an enemy group not identified as the median class of the enemy's catalogue (ships by value), full;
    // an identified group, and defences ashore, as they are; the true plan is left as it is.
    public static void TheOddsAssumeTheMedianClassForTheUnknown()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            foreach (string unit in new[] { "wp_aaa_test", "wp_bbb_test", "wp_ccc_test" })
                c.catalogue.Add(new CatalogueEntry { unit = unit, side = "red", nation = "Soviet", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = "wp_ss_test", side = "red", nation = "Soviet", tier = 0 });
        });
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group"), desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 501, Point = new GeoPoint(30, 150), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        foreach (Hull hull in frunze.Ships)
            plan.Units.Add(new BattleUnit { Tag = $"r{hull.Id}", SideId = "red", UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = frunze, Hull = hull, GroupName = frunze.Name });
        foreach (Hull hull in desron.Ships)
            plan.Units.Add(new BattleUnit { Tag = $"b{hull.Id}", SideId = "blue", UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = hull, GroupName = desron.Name });
        Assert.True(AutoResolve.MedianClass(sim.State, sim.Catalog, "red", BattleUnitKind.Ship) == "wp_bbb_test", "the median surface class (ties by name)");
        // (A contact, not identified; 0.22: a group with none at all is left out, "possible others".)
        // ((Audit M20) Seen as many as it has: the odds count an unidentified group by its contact.)
        sim.State.IntelOf("blue").Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Identified = false, LastSeen = sim.State.Now, Position = frunze.Position, Count = frunze.Ships.Count };
        TaskForce unseen = sim.State.TaskForces.First(t => t.SideId == "red" && t != frunze && t.Convoy == null && t.Ships.Count > 0);
        foreach (Hull hull in unseen.Ships)
            plan.Units.Add(new BattleUnit { Tag = $"u{hull.Id}", SideId = "red", UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = unseen, Hull = hull, GroupName = unseen.Name });
        BattlePlan assumed = AutoResolve.Assumed(plan, sim.State, sim.Catalog);
        Assert.True(assumed.Units.All(u => u.TaskForce != unseen) && AutoResolve.Unseen(plan, sim.State) == 1, "a group with no contact on it: left out, one possible other");
        Assert.True(plan.Units.Count(u => u.TaskForce == unseen) == unseen.Ships.Count, "(still in the true plan, which is resolved)");
        plan.Units.RemoveAll(u => u.TaskForce == unseen);
        assumed = AutoResolve.Assumed(plan, sim.State, sim.Catalog);
        List<BattleUnit> red = assumed.Units.Where(u => u.SideId == "red").ToList();
        Assert.True(red.Count == frunze.Ships.Count && red.All(u => u.UnitIni == "wp_bbb_test" && u.Hull != null && u.Hull.Ammo.Count > 0), "unidentified: as many median ships, full");
        Assert.True(assumed.Units.Where(u => u.SideId == "blue").SequenceEqual(plan.Units.Where(u => u.SideId == "blue")), "ours as they are");
        Assert.True(plan.Units.Where(u => u.SideId == "red").All(u => u.UnitIni != "wp_bbb_test"), "the true plan untouched");
        AutoResolve.Estimate estimate = AutoResolve.EstimateOf(assumed, sim.Catalog, 7);
        Assert.True(estimate.Sides["red"].OrderOfBattle.Single().Contains("wp_bbb_test"), "the estimate is of the assumed force");
        sim.State.IntelOf("blue").Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Identified = true, LastSeen = sim.State.Now, Position = frunze.Position };
        Assert.True(AutoResolve.Assumed(plan, sim.State, sim.Catalog) == plan, "identified: the plan itself");
    }

    // --- 14. Depots' production --------------------------------------------------------------------------------------

    // Each depot a fixed daily production, taking one cuts supply proportionally; at the start, every depot held,
    // each makes what it made before (an equal share: campaign.json "production" 1 each).
    public static void EachDepotMakesItsOwnShare()
    {
        foreach (BaseDefinition depot in Real.bases.Where(b => b.depot))
        {
            CampaignState real = StateFactory.Create(Real, new FixedCatalog());
            // (Its weight over its side's: a depot topped up across the ocean 0.4 (Yokosuka from Pearl Harbor, like
            // Faslane from Norfolk), the others 1.)
            double weights = Real.bases.Where(b => b.depot && b.side == depot.side).Sum(b => b.production);
            bool toppedUp = Real.bases.Any(t => t.topsUp?.Contains(depot.id) == true);
            Assert.True(Math.Abs(Supply.ProductionShare(real, depot) - depot.production / weights) < 1e-9 && depot.production == (toppedUp ? 0.4 : 1),
                        $"{depot.name}: {depot.production}/{weights}");
        }
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            c.Base("kure").depot = true;
        });
        double Day()
        {
            BaseStock stock = sim.State.StockOf("yokosuka");
            stock.ShipFuelT = 0;
            // ((Rework A) A contact made in the day before (at 6x the groups meet sooner) passed over: the clock would stand still on it.)
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.Date.AddDays(1).AddMinutes(5));
            return stock.ShipFuelT;
        }
        sim.Advance(sim.State.Now.Date.AddDays(1).AddMinutes(1));
        double both = Day();
        sim.Invasions.Capture(Base(sim, "kure"), "red", new List<GroundUnit>());
        double alone = Day();
        Assert.True(both > 0 && alone <= both * 1.01 && alone > both * 0.5, $"Kure lost: Yokosuka makes {alone:0} t, as before ({both:0} t), not the whole side's");
    }

    // --- 16, 27. Sensors, weights -------------------------------------------------------------------------------------

    // SSM-heavy 5 t, SAM 1 t, torpedo 1.5 t (others as before).
    public static void RoundsWeighByTheirClass()
    {
        Assert.True(SupplyClasses.TonsPerRound(SupplyClass.AntiShip) == 5 && SupplyClasses.TonsPerRound(SupplyClass.SurfaceToAir) == 1
                    && SupplyClasses.TonsPerRound(SupplyClass.Torpedo) == 1.5, "anti-ship 5 t, SAM 1 t, torpedo 1.5 t");
        Assert.True(SupplyClasses.TonsPerRound(SupplyClass.AirToAir) == 0.5 && SupplyClasses.TonsPerRound(SupplyClass.Bomb) == 0.5
                    && SupplyClasses.TonsPerRound(SupplyClass.LightShell) == 0.03, "the others as before");
    }

    // --- 21, 26. Data ---------------------------------------------------------------------------------------------------

    // Midway's F-14s replaced with F-4s, the rest kept: a wing for the named ship only (campaign.json "airWings"
    // "<class> named <ship>"), on top of its class's; Constellation's (its own hull's) as it was.
    public static void MidwayFliesPhantoms()
    {
        var classLines = new Dictionary<string, string> { ["usn_f-14a"] = "Squadron6,11|Squadron9,10", ["usn_a-7e"] = "Squadron3,11|Squadron10,9", ["usn_a-6e"] = "Squadron3,11" };
        var constellation = new Dictionary<string, string> { ["usn_f-14a"] = "Squadron6,11|Squadron9,10", ["usn_a-6e"] = "Squadron3,11" };
        var wings = new Dictionary<string, Dictionary<string, string>> { [""] = classLines, ["Variant1"] = constellation };
        Dictionary<string, Dictionary<string, string>> named = AirWings.Named("usn_cv_kitty_hawk", wings, Real.airWings);
        Assert.True(named.Keys.SequenceEqual(new[] { "Midway CV-41" }), string.Join(", ", named.Keys));
        Dictionary<string, string> midway = named["Midway CV-41"];
        Assert.True(!midway.ContainsKey("usn_f-14a") && AirWings.Count(midway["usn_f-4j"]) == 21 && midway["usn_a-7e"] == classLines["usn_a-7e"] && midway["usn_a-6e"] == "Squadron3,11",
            "F-14s off, 21 F-4Js on, the rest kept");
        var spec = new ShipSpec { AirGroup = AirWings.Counts(classLines) };
        spec.HullAirGroups["Variant1"] = AirWings.Counts(constellation);
        spec.NamedAirGroups["Midway CV-41"] = AirWings.Counts(midway);
        spec.NamedAirWingLines["Midway CV-41"] = midway;
        Assert.True(spec.AirGroupOf(null, "Midway CV-41").Any(g => g.Aircraft == "usn_f-4j") && spec.AirGroupOf("Variant1", "Constellation CV-64").Any(g => g.Aircraft == "usn_f-14a")
                    && spec.AirGroupOf(null).Any(g => g.Aircraft == "usn_f-14a") && spec.AirWingLinesOf(null, "Midway CV-41") == midway, "Midway's own; Constellation's and the class's as they were");
        Assert.True(AirWings.KeyOf("usn_cvn_nimitz").Unit == "usn_cvn_nimitz" && AirWings.KeyOf("usn_cvn_nimitz").Ship == null, "a class's key");
    }

    // Tsoying, Qingdao and Huangpu showed shipyard badges and built nothing; the "yards" list decides.
    public static void OnlyYardsAreShipyards()
    {
        // (campaign.json's own flags agree with its yards; the loaded definition takes them from the yards whatever the flags.)
        var raw = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(TestPaths.Campaign("east_asia_1985")));
        List<string> flagged = raw["bases"].Where(b => (bool?)b["shipyard"] == true).Select(b => (string)b["id"]).OrderBy(id => id).ToList();
        List<string> yards = Real.bases.Where(b => Real.IsYard(b.id)).Select(b => b.id).OrderBy(id => id).ToList();
        Assert.True(flagged.SequenceEqual(yards), $"flagged {string.Join(", ", flagged)}; yards {string.Join(", ", yards)}");
        var test = CampaignDefinition.Load(TestPaths.Fixture);
        Assert.True(test.bases.All(b => b.shipyard == test.IsYard(b.id)), "the yards list decides");
        Assert.True(!Real.Base("tsoying").shipyard && !Real.Base("qingdao").shipyard && !Real.Base("huangpu").shipyard && Real.Base("cam_ranh").shipyard, "Tsoying, Qingdao, Huangpu none; Cam Ranh one");
    }
}
