using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework P8, package H: the tutorial scripted, then a gentle game master, with a test
// switch; P8 builds only the hold and its lift) The Black Sea tutorial as the mod ships it: held from its start (its data says so), red
// attacks nothing for three days and its fronts wait, while its fields still intercept, its patrols fly over its bases and Varna's batteries
// fire; no red aircraft join a battle off Varna; its groups at sea go home; a front he opens himself is fought; the lift (F7's row only) opens
// the held fronts with their surprise and never his, and the game master takes over on Easy, no peak in its first days, no landings; the hold
// crosses a save and an older tutorial save plays on as before, with no game master. ((The tutorial's lessons) While they run no
// red aircraft flies and his own front waits too; the tests of the interceptions, the patrols and his front take the lesson state away to read
// the hold alone: TutorialLessonTests has the lessons' rules.)
internal static class TutorialHoldTests
{
    private const string Tutorial = "black_sea_1985_tutorial", Red = "red", Blue = "blue";

    // The tutorial from its start as a new game is played (the new rules: its land war on), blue, the game's 1985 units, calm weather, the fog on.
    private static CampaignSim Start()
    {
        CampaignDefinition definition = GameMasterWorlds.Def(Tutorial);
        definition.fogOfWar = true;
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, NewRules = true }), GameMasterWorlds.Nav(Tutorial), catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Base(baseId));

    // A contact fought as the long run fights it (the preset deployment, auto-resolved), its plan kept; what stops the clock taken away.
    private static void Fight(CampaignSim sim, List<BattlePlan> plans)
    {
        if (sim.State.PendingEngagement is Engagement contact)
        {
            Deployment deployment = ContactDefaults.Preset(sim, contact);
            if (!ContactDefaults.Empty(deployment))
            {
                BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                plans.Add(plan);
                ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
            }
            else if (contact.Landing != null && !sim.State.IsPlayerSide(contact.Landing.AttackerSideId))
                sim.Invasions.LeaveToGarrison(contact);
            sim.State.PendingEngagement = null;
        }
        if (sim.State.WarWill.Offer != null)
            WarEnding.FightOn(sim.State);
        sim.State.PendingMerge = null;
        sim.Held = false;
    }

    // Red's plan now (CampaignAI.Update's seat), the clock on `minutes`.
    private static void PlanNow(CampaignSim sim, double minutes = 5)
    {
        sim.State.Now = sim.State.Now.AddMinutes(minutes);
        sim.AI.Memory(Red).NextPlan = sim.State.Now;
        sim.AI.Memory(Red).NextReact = sim.State.Now;
        sim.AI.Update();
    }

    // The fronts the hold keeps closed now.
    private static List<string> HeldFronts(CampaignState state) => state.Fronts.Fronts.Where(f => Hold.HoldsFront(state, f)).Select(f => f.Id).OrderBy(id => id).ToList();

    // --- The data and the start ---------------------------------------------------------------------------------------------------------------

    // The tutorial's campaign.json holds the enemy: a new game starts Held, red held and blue not, no game master; East Asia none of it.
    public static void TheTutorialStartsHeld()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Assert.True(state.Definition.ai.gameMaster && state.Definition.ai.hold, "the tutorial's data: the game master on, the hold on");
        Assert.True(state.Hold == EnemyHold.Held && Hold.On(state) && Hold.Holds(state, Red) && !Hold.Holds(state, Blue) && !Cast.GameMasterSide(state, Red),
                    "a new tutorial game: Held, red held, no game master");
        Assert.True(HeldFronts(state).SequenceEqual(new[] { "caucasus", "thrace" }), $"the fronts red opened held: {string.Join(", ", HeldFronts(state))}");
        CampaignSim east = GameMasterWorlds.Start("east_asia_1985", Blue);
        Assert.True(east.State.Hold == EnemyHold.None && !Hold.Holds(east.State, Red) && Cast.GameMasterSide(east.State, Red) && !Hold.Lifted(east.State),
                    "East Asia: no hold, the game master as ever");
    }

    // --- The hold ------------------------------------------------------------------------------------------------------------------------------

    // Three days of the tutorial with Surface Group Alpha 60 nm off Varna and Bravo 90 nm off Sevastopol, every contact fought: red gives no
    // order but ways home and its fighters' defence, no group of its sails but home, none of its aircraft flies but an interception or a patrol,
    // none of its fields' aircraft join a battle, the fronts it opened don't move (no attack there, no cell changing hands, no reinforcement or
    // territorial), and nothing of the game master runs.
    public static void TheTutorialsRedHoldsStill()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        GameMasterWorlds.AtSea(sim, "Surface Group Alpha", GameMasterWorlds.OpenWater(sim, At(sim, "varna"), 60));
        GameMasterWorlds.AtSea(sim, "Surface Group Bravo", GameMasterWorlds.OpenWater(sim, At(sim, "sevastopol"), 90));
        SideAiState red = sim.AI.Memory(Red);
        List<string> held = HeldFronts(state);
        var cells = sim.Fronts.Map.Cells.Where(c => held.Contains(sim.Fronts.FrontOf(c))).ToList();
        Dictionary<string, string> owners = cells.ToDictionary(c => c.Id, c => sim.Fronts.OwnerOf(c));
        var bad = new List<string>();
        var plans = new List<BattlePlan>();
        int intercepts = 0, patrols = 0;
        DateTime end = state.Now.AddDays(3);
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(10));
            Fight(sim, plans);
            foreach (AiTask task in red.Tasks)
            {
                if (!Commander.HeldKeeps(task))
                    bad.Add($"{state.Now:MM-dd HH:mm} an order of {task.GetType().Name} for {task.MoverId}");
                intercepts += task is AirMissionTask { Mission: AirMission.Intercept } && task.Since == state.Now ? 1 : 0;
                patrols += task is AirMissionTask { Mission: AirMission.Cap } && task.Since == state.Now ? 1 : 0;
            }
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Red && t.AtSea && t.Convoy == null && t.Ships.Count > 0))
                if (red.TaskOf(t.Id) is not ReturnTask)
                    bad.Add($"{state.Now:MM-dd HH:mm} {t.Name} at sea, not on its way home");
            foreach (DivisionState d in state.Fronts.Divisions)
                if (d.Attacking != null && held.Contains(sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.Attacking))))
                    bad.Add($"{state.Now:MM-dd HH:mm} {d.Name} attacking on a held front");
            if (bad.Count > 10)
                break;
        }
        Assert.True(bad.Count == 0, $"red held still: {string.Join("; ", bad.Take(10))}");
        Assert.True(!plans.SelectMany(p => p.Units).Any(u => u.SideId == Red && u.FieldSortie), $"no red aircraft from its fields in any of the {plans.Count} battles");
        List<string> moved = cells.Where(c => sim.Fronts.OwnerOf(c) != owners[c.Id]).Select(c => c.Id).ToList();
        Assert.True(moved.Count == 0, $"the held fronts stood still: {moved.Count} cells changed hands");
        Assert.True(!state.Fronts.Reinforcements.Values.Any(r => r.Arrived > 0) && !state.Fronts.TerritorialsRaised.Keys.Any(k => held.Any(f => k.EndsWith("/" + f))),
                    "no reinforcement or territorial on the held fronts");
        Assert.True(sim.AI.Cast.Runs == 0 && !red.TakenOver && red.Arrivals.Count == 0 && red.Rhythm.Peak == null && red.Landings.Count == 0 && sim.HiddenSubs.Runs == 0,
                    "no game master: no cast, rhythm, arrival, peak, landing or surprise submarine");
        Assert.True(state.Hold == EnemyHold.Held, "no wake-up of any kind: still held after three days");
        Console.WriteLine($"    (three days held: {plans.Count} battles, {intercepts} interceptions and {patrols} fighter patrols given)");
    }

    // A contact off Varna, Surface Group Alpha in it: Saki's and Odessa's aircraft would join it, but red's fields send none while it is held;
    // the same contact once the hold is lifted, they do.
    public static void NoRedAircraftJoinABattleOffVarna()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        TaskForce alpha = GameMasterWorlds.AtSea(sim, "Surface Group Alpha", GameMasterWorlds.OpenWater(sim, At(sim, "varna"), 40));
        var engagement = new Engagement { Id = state.NextId(), Point = alpha.Position, At = state.Now, PlayerSideId = Blue, EnemySideId = Red };
        engagement.Contacts.Add(alpha);
        var deployment = new Deployment();
        deployment.TaskForces.Add(alpha);
        Assert.True(sim.Battles.EnemySorties(engagement, 4, 4).Count == 0, "held: no sortie from its fields");
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(!plan.Units.Any(u => u.SideId == Red && u.FieldSortie), "held: none in the battle's plan");
        state.Hold = EnemyHold.Lifted;
        Assert.True(sim.Battles.EnemySorties(engagement, 4, 4).Count > 0, "lifted: its fields within reach send aircraft (the hold was what kept them)");
    }

    // (Battles.FieldResting's hold clause) Without the fog the contact briefing off Varna names no held field (none would send
    // aircraft); once the hold is lifted, Saki's or Odessa's is named.
    public static void TheBriefingNamesNoHeldFieldWithoutTheFog()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Definition.fogOfWar = false;
        TaskForce alpha = GameMasterWorlds.AtSea(sim, "Surface Group Alpha", GameMasterWorlds.OpenWater(sim, At(sim, "varna"), 40));
        var engagement = new Engagement { Id = state.NextId(), Point = alpha.Position, At = state.Now, PlayerSideId = Blue, EnemySideId = Red };
        engagement.Contacts.Add(alpha);
        string held = sim.Battles.EnemyAirfields(engagement, Blue);
        Assert.True(held == null || !held.Contains("Saki") && !held.Contains("Odessa"), $"held, no fog: no held field named ({held ?? "no line"})");
        state.Hold = EnemyHold.Lifted;
        string lifted = sim.Battles.EnemyAirfields(engagement, Blue);
        Assert.True(lifted != null && (lifted.Contains("Saki") || lifted.Contains("Odessa")), $"lifted, no fog: named ({lifted ?? "no line"})");
    }

    // (The opening's surprise still hit the Turkish divisions, and at the lift they were hit by the surprise a second time) The
    // first hours of a held tutorial cut no blue division on a held front; the lift gives the surprise once (TheLiftOpensOnlyTheHeldFronts).
    public static void TheOpeningsSurpriseWaitsForTheLift()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        List<string> held = HeldFronts(state);
        List<DivisionState> blue = state.Fronts.Divisions.Where(d => d.SideId == Blue && held.Contains(sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)))).ToList();
        Assert.True(blue.Count > 0, "(blue divisions on the held fronts)");
        List<string> AtTheSurprise() => blue.Where(d => d.Organisation <= LandBattle.OpeningOrganisation * sim.Fronts.Battle.FullOrganisation(d) + 1e-6)
            .Select(d => $"{d.Name} {d.Organisation:0.#}").ToList();
        Assert.True(AtTheSurprise().Count == 0, $"held, at the start: none at the opening's 70 % ({string.Join("; ", AtTheSurprise().Take(5))})");
        Dictionary<string, double> before = blue.ToDictionary(d => d.Id, d => d.Organisation);
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddHours(2);
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(30));
            Fight(sim, plans);
        }
        List<string> cut = blue.Where(d => d.Organisation < before[d.Id] - 1e-6).Select(d => $"{d.Name} {before[d.Id]:0.#} to {d.Organisation:0.#}").ToList();
        Assert.True(cut.Count == 0, $"held: no opening surprise on its fronts ({string.Join("; ", cut.Take(5))})");
    }

    // Its defence goes on while held: a big F/A-18 strike on Varna's port is fired on by its SAM sites (some shot down). ((Changed: grounded
    // until Free play) While the tutorial's lessons run no red fighter goes up: blue F-15s closing on Saki draw no
    // interception and no patrol flies; the hold alone (no lesson state: only a test makes one now) intercepts and patrols as P8 built it.)
    public static void RedStillDefendsWhileHeld()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        Assert.True(Lessons.Running(state), "(the lessons run)");
        Squadron eagles = state.Squadrons.First(s => s.Name == "36th TFW");
        AircraftSpec f15 = sim.Catalog.Aircraft("usaf_f-15c");
        var raid = new Flight
        {
            Id = state.NextId(), Name = "Eagle 1", SideId = Blue, Nation = "US", SquadronId = eagles.Id, UnitIni = "usaf_f-15c", LoadoutName = f15.Loadouts[0].Name,
            Position = GeoPoint.Offset(At(sim, "saki"), 200, 200), SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000,
        };
        foreach (Airframe a in eagles.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(4).ToList())
        {
            a.Status = AirframeStatus.Airborne;
            raid.Airframes.Add(a);
        }
        state.Flights.Add(raid);
        PlanNow(sim);
        raid.Position = GeoPoint.Offset(At(sim, "saki"), 200, 170);
        PlanNow(sim);
        Assert.True(!red.Tasks.OfType<AirMissionTask>().Any() && !state.Flights.Any(f => f.SideId == Red), "the lessons running: no interception, no patrol, nothing aloft");
        state.Lesson = null;
        raid.Position = GeoPoint.Offset(At(sim, "saki"), 200, 150);
        PlanNow(sim);
        raid.Position = GeoPoint.Offset(At(sim, "saki"), 200, 130);
        PlanNow(sim);
        Assert.True(red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Intercept && t.TargetId == raid.Id), "held: its fighters scrambled at the raid closing on Saki");
        Assert.True(red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && t.Standing), "held: its fighter patrols over its bases");
        Assert.True(red.Tasks.All(Commander.HeldKeeps), "and nothing else");

        // A strike on Varna: its SAM sites fire as ever.
        BaseDefinition varna = state.Base("varna");
        Assert.True(sim.Strikes.SamsOver(varna) > 0, $"(Varna has SAM sites: {sim.Strikes.SamsOver(varna)})");
        Squadron hornets = state.Squadrons.First(s => s.Name == "VMFA-314");
        while (hornets.Airframes.Count < 60)
            hornets.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Ready });
        LoadoutSpec strike = sim.Catalog.Aircraft("usn_fa-18a").Loadouts.First(l => l.Name.StartsWith("Strike") && l.Weapons.Any(w => w.Value > 0));
        var flight = new Flight
        {
            Id = state.NextId(), Name = "Hornet 1", SideId = Blue, Nation = "US", SquadronId = hornets.Id, UnitIni = "usn_fa-18a", LoadoutName = strike.Name,
            Position = GeoPoint.Offset(At(sim, "varna"), 180, 3), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
        };
        foreach (Airframe a in hornets.Airframes.Where(a => a.Status == AirframeStatus.Ready).ToList())
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        foreach (var w in strike.Weapons.Where(w => w.Value > 0))
            flight.Weapons[w.Key] = w.Value * flight.Airframes.Count;
        state.Flights.Add(flight);
        int raiders = flight.Airframes.Count;
        string refused = sim.Missions.StrikeBase(flight, varna);
        Assert.True(refused == null, $"(the strike flown: {refused})");
        Assert.True(flight.Airframes.Count < raiders && state.Reports.Last().Sides[Blue].Lost.Count == raiders - flight.Airframes.Count,
                    $"held: Varna's SAM sites shot {raiders - flight.Airframes.Count} of {raiders} down");
    }

    // A red group at sea when the hold is on (Moskva Group put 100 nm off Sevastopol): sent home at red's plan and kept there, nothing given
    // it once in port.
    public static void HeldGroupsAtSeaGoHome()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        TaskForce moskva = GameMasterWorlds.AtSea(sim, "Moskva Group", GameMasterWorlds.OpenWater(sim, At(sim, "sevastopol"), 100));
        PlanNow(sim);
        Assert.True(red.TaskOf(moskva.Id) is ReturnTask, $"sent home at its plan: {red.TaskOf(moskva.Id)?.GetType().Name ?? "no order"}");
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddHours(36);
        while (state.Now < end && moskva.AtSea)
        {
            sim.Advance(state.Now.AddMinutes(10));
            Fight(sim, plans);
        }
        Assert.True(!moskva.AtSea && moskva.PortId != null && state.OwnerOf(moskva.PortId) == Red, $"home in port ({moskva.PortId ?? "at sea"})");
        end = state.Now.AddHours(12);
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(10));
            Fight(sim, plans);
        }
        Assert.True(!moskva.AtSea && red.TaskOf(moskva.Id) == null, "and kept there: no order once home");
    }

    // A front he opens himself (Thrace's opener his, as his landing makes it) is not held: it is fought, red's divisions there fighting too.
    // ((Changed: a front that a landing of the player's opens during the lessons stands still until the lessons end)
    // The hold alone, with no lesson state; while the lessons run it waits: TutorialLessonTests.HisLandingsFrontWaitsForFreePlay.)
    public static void HisOwnFrontIsFoughtDuringTheHold()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Lesson = null;
        LandFrontState thrace = state.Fronts.Front("thrace");
        thrace.Opener = Blue;
        Assert.True(!Hold.HoldsFront(state, thrace) && Hold.HoldsFront(state, state.Fronts.Front("caucasus")), "his front not held, red's still");
        bool fought = false;
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddHours(48);
        while (state.Now < end && !fought)
        {
            sim.Advance(state.Now.AddMinutes(30));
            Fight(sim, plans);
            fought = state.Fronts.Divisions.Any(d => d.Attacking != null && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.Attacking)) == "thrace");
        }
        Assert.True(fought, "divisions attack on his front during the hold");
        Assert.True(!sim.Fronts.Battle.HeldAtLastHour("thrace") && sim.Fronts.Battle.HeldAtLastHour("caucasus"), "his front fought, red's waiting");
    }

    // ((1.0.1 package 5) While held, the Caucasus's reserves (its front closed or held) neither spawn nor travel:
    // both schedules due, three land-war hours on, no division of theirs on the map or at sea.)
    public static void TheCaucasusReservesWaitWhileHeld()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        sim.Fronts.Update();
        string[] reserves = { "Third Army Reserve", "Transcaucasus Reserve" };
        foreach (string name in reserves)
            state.Fronts.Reinforcements[name] = new FrontReinforcementState { Progress = 1 };
        for (int h = 0; h < 3; h++)
        {
            state.Now = state.Now.AddHours(1);
            sim.Fronts.Update();
        }
        var theirs = state.Fronts.Divisions.Concat(state.Fronts.Voyages.Select(v => v.Division)).Where(d => reserves.Any(r => d.Name.StartsWith(r))).ToList();
        Assert.True(Hold.On(state) && theirs.Count == 0, $"none while held: {string.Join(", ", theirs.Select(d => d.Name))}");
    }

    // --- The lift --------------------------------------------------------------------------------------------------------------------------------

    // Half a day held (blue's divisions recovered from the opening's surprise), then F7's row: the held front (Thrace) opens now, blue's divisions
    // there back at the opening's 70 % at most, its opening week whole; his own front (the Caucasus, its opener made his for the test) untouched.
    // ((Changed) The hold alone, with no lesson state: the lessons' end opens his front with the others,
    // TutorialLessonTests.HisLandingsFrontWaitsForFreePlay.)
    public static void TheLiftOpensOnlyTheHeldFronts()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Lesson = null;
        DateTime start = state.Now;
        LandFrontState caucasus = state.Fronts.Front("caucasus"), thrace = state.Fronts.Front("thrace");
        caucasus.Opener = Blue;
        var plans = new List<BattlePlan>();
        while (state.Now < start.AddHours(12))
        {
            sim.Advance(state.Now.AddMinutes(30));
            Fight(sim, plans);
        }
        List<DivisionState> InFront(string id) => state.Fronts.Divisions.Where(d => sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == id).ToList();
        List<DivisionState> blueThrace = InFront("thrace").Where(d => d.SideId == Blue).ToList();
        Assert.True(blueThrace.Any(d => d.Organisation > LandBattle.OpeningOrganisation * sim.Fronts.Battle.FullOrganisation(d) + 1e-6),
                    "(held, blue's divisions in Thrace recovered past the surprise)");
        Dictionary<string, double> caucasusBefore = InFront("caucasus").ToDictionary(d => d.Id, d => d.Organisation);
        string said = ExerciseControl.LiftHold(state, sim.Fronts);
        Assert.True(state.Hold == EnemyHold.Lifted && said.Contains("Thrace") && !said.Contains("Caucasus"), $"lifted, Thrace opened: {said}");
        Assert.True(thrace.OpenedAt == state.Now && thrace.Opener == Red, "Thrace opens now, red its opener: its opening week whole");
        Assert.True(blueThrace.All(d => d.Organisation <= LandBattle.OpeningOrganisation * sim.Fronts.Battle.FullOrganisation(d) + 1e-6), "its surprise given: blue there at 70 % at most");
        Assert.True(caucasus.OpenedAt == start && InFront("caucasus").All(d => caucasusBefore.TryGetValue(d.Id, out double was) && was == d.Organisation),
                    "his own front untouched");
        sim.Advance(state.Now.AddHours(1));
        Fight(sim, plans);
        Assert.True(!sim.Fronts.Battle.HeldAtLastHour("thrace"), "and fought from the next hour");
    }

    // After the lift the game master takes over at the next step, on Easy whatever the start screen said; over two days with Alpha and Bravo
    // at sea, every group it brings comes by the cast's rules (never forced, a sea arrival 300 nm from everything of his).
    public static void AfterTheLiftTheGameMasterRunsOnEasy()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Assert.True(state.Difficulty == Difficulty.Normal, "(Normal on the start screen)");
        GameMasterWorlds.AtSea(sim, "Surface Group Alpha", GameMasterWorlds.OpenWater(sim, At(sim, "varna"), 60));
        GameMasterWorlds.AtSea(sim, "Surface Group Bravo", GameMasterWorlds.OpenWater(sim, At(sim, "sinop"), 60));
        var placed = new List<string>();
        var bad = new List<string>();
        sim.AI.Cast.Placing = (arrival, spot, how) =>
        {
            placed.Add(how);
            if (how == "forced")
                bad.Add($"{arrival.Id} forced");
            if (how == "sea" && spot.At is GeoPoint at)
                foreach (Mover his in state.TaskForces.Where(t => t.SideId == Blue && t.AtSea).Cast<Mover>().Concat(state.Flights.Where(f => f.SideId == Blue)))
                    if (GeoPoint.DistanceNm(his.Position, at) < Cast.ArriveClearNm)
                        bad.Add($"{arrival.Id} at sea {GeoPoint.DistanceNm(his.Position, at):0} nm from {his.Name}");
        };
        ExerciseControl.LiftHold(state, sim.Fronts);
        SideAiState red = sim.AI.Memory(Red);
        sim.Advance(state.Now.AddMinutes(10));
        Assert.True(red.TakenOver && sim.AI.Cast.Runs > 0 && Cast.GameMasterSide(state, Red), "the game master has taken over at the next step");
        Rhythm.Pace pace = Rhythm.Of(state), easy = Rhythm.Of(Difficulty.Easy);
        Assert.True(pace.PeakFactor == easy.PeakFactor && pace.Low == easy.Low && pace.High == easy.High && pace.BackHours == easy.BackHours && state.Difficulty == Difficulty.Normal,
                    "on Easy, the start screen's Normal kept");
        Assert.True(ExerciseControl.GameMasterReadout(state, sim.AI).Contains("Easy, the tutorial lifted"), "the readout says Easy");
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddDays(2);
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(10));
            Fight(sim, plans);
        }
        Assert.True(bad.Count == 0, $"its arrivals by the cast's rules: {string.Join("; ", bad.Take(5))}");
        Assert.True(red.Landings.Count == 0 && red.Distractions.Count == 0, "no landing, no distraction in the tutorial");
        Console.WriteLine($"    (two days after the lift: {placed.Count} arrivals placed ({string.Join(", ", placed.GroupBy(p => p).Select(g => $"{g.Count()} {g.Key}"))}), {plans.Count} battles)");
    }

    // The lift on day 5 with his landing under way (his offensive, which would bring a peak in a day or two): whatever the beat's roll, the
    // first peak no sooner than day FirstPeakDay counted from the takeover.
    public static void NoPeakInTheFirstThreeDaysAfterTheLift()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Now = state.Now.AddDays(4).AddHours(7);
        state.TaskForces.First(t => t.Name == "Landing Group Charlie").Mission = new GroupMission { Kind = MissionKind.Invade };
        Hold.Lift(state, sim.Fronts);
        SideAiState red = sim.AI.Memory(Red);
        sim.AI.Cast.Run(Red, red);
        Assert.True(red.TakenOver && red.TakeoverAt == state.Now, "(taken over at the lift's round)");
        DateTime floor = red.TakeoverAt.Date.AddDays(Rhythm.FirstPeakDay - 1);
        for (int peaks = 0; peaks < 10; peaks++)
        {
            red.Rhythm.Peaks = peaks;
            red.Rhythm.OffensiveAt = default;
            var (due, why) = sim.AI.Rhythm.NextPeak(Red, red);
            Assert.True(due >= floor, $"roll {peaks}: the first peak {due:MM-dd HH:mm} ({why}) no sooner than {floor:MM-dd HH:mm}");
        }
    }

    // The game master's landings and distractions stay off in the tutorial after the lift: a week of plan rounds, none decided.
    public static void NoEnemyLandingsInTheTutorial()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Hold.Lift(state, sim.Fronts);
        SideAiState red = sim.AI.Memory(Red);
        sim.AI.Cast.Run(Red, red);
        Assert.True(red.TakenOver, "(taken over)");
        for (int i = 0; i < 7 * 48; i++)
        {
            state.Now = state.Now.AddMinutes(30);
            EnemyLandings.Plan(state, sim.AI, red);
        }
        Assert.True(red.Landings.Count == 0 && red.Distractions.Count == 0 && sim.AI.Rhythm != null, $"none decided: {red.Landings.Count} landings");
    }

    // --- Saves and F7 ----------------------------------------------------------------------------------------------------------------------------

    private static string Saved(CampaignState state) => CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id, Name = "hold" });

    private static CampaignState Loaded(string json, CampaignDefinition definition)
    {
        CampaignState state = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(state != null && refused == null, $"(loaded: {refused})");
        return state;
    }

    // Held and Lifted each cross a save and load.
    public static void TheHoldCrossesASave()
    {
        CampaignSim sim = Start();
        CampaignState held = Loaded(Saved(sim.State), sim.State.Definition);
        Assert.True(held.Hold == EnemyHold.Held && Hold.Holds(held, Red), "Held kept");
        Hold.Lift(sim.State, sim.Fronts);
        CampaignState lifted = Loaded(Saved(sim.State), sim.State.Definition);
        Assert.True(lifted.Hold == EnemyHold.Lifted && Hold.Lifted(lifted) && Cast.GameMasterSide(lifted, Red), "Lifted kept");
    }

    // A tutorial save from before P8 (no hold in it, "gameMaster": false then) loads as None and plays on as before: no hold, no game master
    // (the written-out switch: the data's "gameMaster" true alone would give it one), red's commander giving its whole plan as it did.
    public static void AnOlderTutorialSavePlaysOnAsBefore()
    {
        CampaignSim sim = Start();
        JObject json = JObject.Parse(Saved(sim.State));
        ((JObject)json["State"]).Property("Hold").Remove();
        CampaignState older = Loaded(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition);
        Assert.True(older.Hold == EnemyHold.None && !Hold.On(older) && !Hold.Holds(older, Red) && !Cast.GameMasterSide(older, Red), "an older save: no hold, no game master");
        var again = new CampaignSim(older, GameMasterWorlds.Nav(Tutorial), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        var plans = new List<BattlePlan>();
        DateTime end = older.Now.AddHours(6);
        while (older.Now < end)
        {
            again.Advance(older.Now.AddMinutes(10));
            Fight(again, plans);
        }
        SideAiState red = again.AI.Memory(Red);
        Assert.True(!red.TakenOver && again.AI.Cast.Runs == 0, "no game master in six hours");
        Assert.True(red.Tasks.Any(t => !Commander.HeldKeeps(t)), $"red's commander gives its whole plan, as before: {string.Join(", ", red.Tasks.Select(t => t.GetType().Name).Distinct())}");
        Assert.True(ExerciseControl.LiftHold(older, again.Fronts).Contains("before the hold") && older.Hold == EnemyHold.None, "F7's row lifts nothing there");
    }

    // F7's "Lift the enemy's hold": the tutorial lifted, once; East Asia has none; the readout tells the hold.
    public static void TheF7RowLiftsTheHold()
    {
        CampaignSim sim = Start();
        Assert.True(ExerciseControl.GameMasterReadout(sim.State, sim.AI).Contains("held (the tutorial)"), "the readout tells the hold");
        string said = ExerciseControl.LiftHold(sim.State, sim.Fronts);
        Assert.True(said.StartsWith("The enemy's hold is lifted") && sim.State.Hold == EnemyHold.Lifted, $"lifted: {said}");
        Assert.True(ExerciseControl.LiftHold(sim.State, sim.Fronts).Contains("already lifted"), "once");
        CampaignSim east = GameMasterWorlds.Start("east_asia_1985", Blue);
        Assert.True(ExerciseControl.LiftHold(east.State, east.Fronts).StartsWith("Only the tutorial") && east.State.Hold == EnemyHold.None, "East Asia: nothing to lift");
    }
}
