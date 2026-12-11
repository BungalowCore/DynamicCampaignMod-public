using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The AI in the air: fighters scrambled at raids near its bases and groups, escorts ahead of its strikes, cover over its
// groups sailing into a fight.
internal static class AirAiTests
{
    // The Su-15 regiment moved to Knevichi, by Vladivostok, so its fighters reach the Sea of Japan.
    private static CampaignSim WithInterceptorsAtKnevichi()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment").BaseId = "knevichi";
        return sim;
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    // A blue flight of `count` F-15s airborne, put at `where` holding.
    private static Flight Eagles(CampaignSim sim, GeoPoint where, int count = 2, string callsign = "Eagle 1")
    {
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", count, callsign, launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight flight = sim.State.Flights.First(f => f.SideId == "blue" && f.Name == callsign);
        flight.Position = where;
        flight.Route.Clear();
        // (Put there, not flown there: what the AI tracked of it so far is forgotten.)
        sim.AI.Memory("red").RaidSeen.Remove(flight.Id);
        sim.AI.Memory("red").RaidClosing.Remove(flight.Id);
        return flight;
    }

    // The AI takes a look at the enemy's aircraft between its plans (a sensor sweep on), with `raids` where given.
    private static void Look(CampaignSim sim, params (Flight Flight, GeoPoint At)[] raids)
    {
        foreach (var (flight, at) in raids)
            flight.Position = at;
        sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
        sim.AI.Memory("red").NextPlan = sim.State.Now.AddHours(1);
        sim.AI.Memory("red").NextReact = sim.State.Now;
        sim.AI.Update();
    }

    private static GeoPoint South(CampaignSim sim, string baseId, double nm, double bearing = 180) => GeoPoint.Offset(At(sim, baseId), bearing, nm);

    private static List<AirMissionTask> Missions(CampaignSim sim, AirMission mission) =>
        sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Where(t => t.Mission == mission).ToList();

    // Enemy aircraft closing on its bases: once seen twice, fighters are scrambled at them and fly at them.
    public static void AiInterceptsRaids()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        Flight eagles = Eagles(sim, South(sim, "knevichi", 200));
        Look(sim, (eagles, South(sim, "knevichi", 200)));
        Assert.True(Missions(sim, AirMission.Intercept).Count == 0, "not on a single sighting (which way is it going?)");
        Look(sim, (eagles, South(sim, "knevichi", 170)));
        AirMissionTask intercept = Missions(sim, AirMission.Intercept).FirstOrDefault(t => t.TargetId == eagles.Id);
        Assert.True(intercept != null, "an interception of the raid, closing");
        Assert.True(intercept.Count == 2, $"as many fighters as it has aircraft (2): {intercept.Count}");
        for (int i = 0; i < 3 && sim.State.PendingEngagement == null; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Flight up = sim.State.Flights.FirstOrDefault(f => f.Id == intercept.MoverId);
        Assert.True(up != null || sim.State.PendingEngagement != null, "the interceptors are up (or already in contact)");
        if (up != null && up.Route.Count > 0)
            Assert.True(GeoPoint.DistanceNm(up.Route.Last().Point, eagles.Position) < 20, "flying at the raid");
    }

    // A raid flying away (home from a strike) is let go: no chase would catch it.
    public static void AiLetsRaidsFlyingAwayGo()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        Flight eagles = Eagles(sim, South(sim, "knevichi", 150));
        Look(sim, (eagles, South(sim, "knevichi", 150)));
        Look(sim, (eagles, South(sim, "knevichi", 190)));
        Look(sim, (eagles, South(sim, "knevichi", 230)));
        Assert.True(Missions(sim, AirMission.Intercept).Count == 0, "no interception of a raid flying away");
    }

    // A C-141B flight of ours (a squadron of two made at Atsugi, launched by hand), airborne, put nowhere in particular.
    private static Flight Transport(CampaignSim sim)
    {
        var mac = new Squadron { Id = sim.State.NextId(), Name = "MAC Detachment", SideId = "blue", BaseId = "atsugi" };
        for (int i = 0; i < 2; i++)
            mac.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_c-141b", Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(mac);
        Logistics.AddAircraftStores(sim.State.StockOf("atsugi"), sim.Catalog, sim.Catalog.Aircraft("usaf_c-141b"), 2);
        sim.Air.Launch(sim.Air.Prepare(mac, "usaf_c-141b", "Transport", 2, "Reach 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(70));
        Flight transport = sim.State.Flights.First(f => f.Name == "Reach 1");
        transport.Route.Clear();
        sim.AI.Memory("red").RaidSeen.Remove(transport.Id);
        sim.AI.Memory("red").RaidClosing.Remove(transport.Id);
        return transport;
    }

    // An enemy transport flight (Airlift) identified within reach is intercepted wherever it is going.
    public static void AiInterceptsTransportsGoingElsewhere()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        Flight transport = Transport(sim);
        Look(sim, (transport, South(sim, "knevichi", 150)));
        Look(sim, (transport, South(sim, "knevichi", 190)));
        Assert.True(Missions(sim, AirMission.Intercept).Any(t => t.TargetId == transport.Id), "intercepted, though flying away");
    }

    // One on its way home is let go: it makes no contact (a rule of the game), no chase would meet it.
    public static void AiLetsTransportsGoingHomeGo()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        Flight transport = Transport(sim);
        sim.Air.ReturnToBase(transport, "test");
        Look(sim, (transport, South(sim, "knevichi", 150)));
        Look(sim, (transport, South(sim, "knevichi", 190)));
        Assert.True(!Missions(sim, AirMission.Intercept).Any(t => t.TargetId == transport.Id), "not chased");
    }

    // Between planning rounds, a raid is met at the next sensor sweep, not at the next round; the looks are a sweep apart.
    public static void AiScramblesBetweenPlans()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        sim.Advance(sim.State.Now.AddMinutes(1));
        Flight eagles = Eagles(sim, South(sim, "knevichi", 230));
        sim.Orders.SetCourse(eagles, At(sim, "knevichi"), append: false);
        sim.AI.Memory("red").NextPlan = sim.State.Now.AddHours(1);
        DateTime start = sim.State.Now;
        for (int minute = 0; minute < 15 && !Missions(sim, AirMission.Intercept).Any(); minute++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(Missions(sim, AirMission.Intercept).Any(t => t.TargetId == eagles.Id), "scrambled before the next plan");
        Assert.True((sim.State.Now - start).TotalMinutes <= 2 * Commander.ReactEveryMinutes + 1, $"within two sweeps: {(sim.State.Now - start).TotalMinutes} min");
        Assert.True(sim.AI.Memory("red").NextReact > sim.State.Now, "the next look a sweep on");
    }

    // A raid far from its bases but closing on one of its groups at sea is intercepted too.
    public static void AiInterceptsRaidsOnItsGroups()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(At(sim, "knevichi"), 120, 300);
        frunze.Route.Clear();
        GeoPoint raid = GeoPoint.Offset(frunze.Position, 150, 150);
        Assert.True(sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red").All(b => GeoPoint.DistanceNm(sim.State.Position(b), raid) > Commander.InterceptAirNm),
                    "(the raid is far from its bases)");
        Flight eagles = Eagles(sim, raid);
        Look(sim, (eagles, raid));
        Look(sim, (eagles, GeoPoint.Offset(frunze.Position, 150, 120)));
        Assert.True(Missions(sim, AirMission.Intercept).Any(t => t.TargetId == eagles.Id), "an interception of the raid on the group");
    }

    // Two raids at once: both met from the same regiment, never with more aircraft than it has ready, each flight its own
    // callsign.
    public static void AiScramblesFromTheAircraftLeft()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        sim.State.Squadrons.RemoveAll(s => s.SideId == "red" && s != regiment);
        // Both raids up far away (Kadena), then over the Sea of Japan together.
        Flight first = Eagles(sim, At(sim, "kadena"), 4, "Eagle 1");
        Flight second = Eagles(sim, At(sim, "kadena"), 4, "Eagle 2");
        foreach (Airframe a in regiment.Airframes.Where(a => a.Status == AirframeStatus.Ready).Skip(6))
            a.Status = AirframeStatus.Maintenance;
        Look(sim, (first, South(sim, "knevichi", 180)), (second, South(sim, "knevichi", 180, 200)));
        Look(sim, (first, South(sim, "knevichi", 150)), (second, South(sim, "knevichi", 150, 200)));
        List<AirMissionTask> intercepts = Missions(sim, AirMission.Intercept);
        Assert.True(intercepts.Count == 2 && intercepts.Select(t => t.TargetId).Distinct().Count() == 2, $"both raids met: {intercepts.Count}");
        Assert.True(intercepts.Sum(t => t.Count) == 6, $"with its 6 ready aircraft, no more: {intercepts.Sum(t => t.Count)}");
        Assert.True(intercepts.Select(t => t.Callsign).Distinct().Count() == 2, "two callsigns");
        Assert.True(intercepts.All(t => t.Launched && !t.Failed), "both armed");
    }

    // A strike goes with fighters sweeping ahead of it, at the same target (0.23: where it knows of enemy aircraft
    // near the target: a pair of our F-15s up some 170 nm from the flotilla, our squadrons all far off at Andersen).
    public static void AiEscortsItsStrikes()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        // (Red plans nothing while the pair gets up: its Backfires, fighters too in this world, would fly patrols meanwhile.)
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        Eagles(sim, GeoPoint.Offset(At(sim, "vladivostok"), 120, 300));
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "blue"))
            squadron.BaseId = "andersen";
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim, 0);
        Assert.True(Missions(sim, AirMission.Strike).Any(t => t.TargetId == flotilla.Id), "a strike on the flotilla");
        Assert.True(Missions(sim, AirMission.Escort).Any(t => t.TargetId == flotilla.Id), "fighters sweeping ahead of it");
    }

    // --- Raids (0.23: sized 2-8 by the target, only at targets worth one, 4 h apart side-wide, a target
    // again after 24 h, escorts only against a known air threat) ---

    // A blue group put at sea at `at`, holding.
    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        return group;
    }

    // A second regiment of 8 Backfires at Knevichi, their stores with them (a squadron flies one mission at a time).
    private static void SecondBackfires(CampaignSim sim)
    {
        var regiment = new Squadron { Id = sim.State.NextId(), Name = "Backfire Regiment 2", SideId = "red", BaseId = "knevichi" };
        for (int i = 0; i < 8; i++)
            regiment.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "wp_tu-22m2", Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(regiment);
        Logistics.AddAircraftStores(sim.State.StockOf("knevichi"), sim.Catalog, sim.Catalog.Aircraft("wp_tu-22m2"), 8);
    }

    // Red's next planning round, `hours` on (nothing moves meanwhile).
    private static void Plan(CampaignSim sim, double hours = 1)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.AI.Update();
    }

    private static List<AirMissionTask> StrikesAt(CampaignSim sim, TaskForce target) =>
        Missions(sim, AirMission.Strike).Where(t => t.TargetId == target.Id).ToList();

    // A lone frigate beyond ThreatNm of its bases but within its Backfires' reach isn't worth a raid (before: 4 Backfires).
    public static void AiLeavesLoneShipsAlone()
    {
        CampaignSim sim = TestWorld.NewSim();
        DailyStrikeTests.AnyTimeToday(sim);
        TaskForce frigate = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "knevichi"), 160, 360));
        frigate.Ships.RemoveRange(1, frigate.Ships.Count - 1);
        AircraftSpec backfire = sim.Catalog.Aircraft("wp_tu-22m2");
        Assert.True(GeoPoint.DistanceNm(At(sim, "knevichi"), frigate.Position) <= backfire.RangeNm(backfire.Loadout("AntiShip")) / 3, "(within the Backfires' reach)");
        Assert.True(sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red").All(b => GeoPoint.DistanceNm(sim.State.Position(b), frigate.Position) > Commander.ThreatNm),
                    "(beyond ThreatNm of red's bases)");
        for (int round = 0; round < 6; round++)
        {
            Plan(sim, round == 0 ? 0 : 1);
            Assert.True(StrikesAt(sim, frigate).Count == 0 && !sim.AI.Memory("red").Struck.ContainsKey(frigate.Id), $"no raid on the lone frigate (round {round + 1})");
        }
    }

    // Six ships it knows (60 of strength: 0.8 x 60 / 7) draw 7 Backfires, not 4; with a lone Backfire ready, no raid at all.
    public static void AiSizesRaidsToTheTarget()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce group = AtSea(sim, "Escort Flotilla 2", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        group.Ships.AddRange(desron.Ships.Take(2).ToList());
        desron.Ships.RemoveRange(0, 2);
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim, 0);
        List<AirMissionTask> raids = StrikesAt(sim, group);
        Assert.True(raids.Count == 1 && raids[0].Count == 7, $"one raid of 7 on the six ships: {string.Join(", ", raids.Select(r => r.Count))}");

        CampaignSim lone = TestWorld.NewSim();
        foreach (Airframe a in lone.State.Squadrons.First(s => s.Name == "Backfire Regiment").Airframes.Skip(1))
            a.Status = AirframeStatus.Maintenance;
        TaskForce flotilla = AtSea(lone, "Escort Flotilla 3", GeoPoint.Offset(At(lone, "vladivostok"), 150, 200));
        DailyStrikeTests.AnyTimeToday(lone);
        Plan(lone, 0);
        Assert.True(StrikesAt(lone, flotilla).Count == 0, "no raid of a lone Backfire");
    }

    // Two groups worth a raid and two regiments ready: one raid now, none for the next 3 rounds, the second 4 h on (before: both
    // at once). (The day's strikes kept due and unused: the gap alone.)
    public static void AiSpacesItsRaids()
    {
        CampaignSim sim = TestWorld.NewSim();
        SecondBackfires(sim);
        TaskForce first = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        TaskForce second = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "vladivostok"), 120, 250));
        SideAiState ai = sim.AI.Memory("red");
        int Struck() => new[] { first, second }.Count(t => ai.Struck.ContainsKey(t.Id));
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim, 0);
        Assert.True(Struck() == 1, $"one raid at the first round: {Struck()}");
        for (int hour = 1; hour < Commander.StrikeEveryHours; hour++)
        {
            DailyStrikeTests.AnyTimeToday(sim);
            Plan(sim);
            Assert.True(Struck() == 1, $"none {hour} h on: {Struck()}");
        }
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim);
        Assert.True(Struck() == 2 && StrikesAt(sim, first).Count + StrikesAt(sim, second).Count == 2, $"the second 4 h on: {Struck()}");
    }

    // A landing force is struck at once, an hour after a raid of its own choosing; a group worth a raid waits for the 4 h.
    public static void AiStillStrikesLandingForcesAtOnce()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.ground.lift["usn_lha_tarawa"] = 3);
        SecondBackfires(sim);
        TaskForce landing = AtSea(sim, "ARG Tarawa", GeoPoint.Offset(At(sim, "vladivostok"), 165, 280));
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        SideAiState ai = sim.AI.Memory("red");
        ai.LastStrike = sim.State.Now.AddHours(-1);
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim, 0);
        Assert.True(StrikesAt(sim, landing).Count == 1, "the landing force struck at once");
        Assert.True(!ai.Struck.ContainsKey(flotilla.Id), "the flotilla not an hour after the last raid");
        // (A landing force this far from its bases isn't defending: it used the day's fleet strike. A day's allowance again, so that what holds the
        // flotilla back from here on is the 4 h alone.)
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim, 2);
        Assert.True(!ai.Struck.ContainsKey(flotilla.Id), "nor 3 h after it");
        Plan(sim);
        Assert.True(StrikesAt(sim, flotilla).Count == 1, "the flotilla 4 h after it");
    }

    // (0.24.3: escorts when possible, was only against a known air threat) Fighters go with a raid whenever some reach
    // the target, none of our aircraft known near it: the Su-15s moved up to Knevichi sweep ahead of it, our squadrons all at Andersen,
    // none up; with no fighter to reach it the raid goes alone.
    public static void AiEscortsRaidsWhenFightersReach()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "blue"))
            squadron.BaseId = "andersen";
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        DailyStrikeTests.AnyTimeToday(sim);
        Plan(sim, 0);
        Assert.True(StrikesAt(sim, flotilla).Count == 1, "a strike on the flotilla");
        Assert.True(Missions(sim, AirMission.Escort).Any(t => t.TargetId == flotilla.Id && t.Count == Commander.EscortFighters), "fighters sweeping ahead of it, no air threat known");

        // No fighter to reach it (the test world's Backfires carry an air-to-air loadout too): the raid's own aircraft are all red has ready.
        int raid = StrikesAt(sim, flotilla)[0].Count;
        CampaignSim far = TestWorld.NewSim();
        foreach (Squadron squadron in far.State.Squadrons.Where(s => s.SideId == "blue"))
            squadron.BaseId = "andersen";
        foreach (Squadron squadron in far.State.Squadrons.Where(s => s.SideId == "red"))
            foreach (Airframe airframe in squadron.Name == "Backfire Regiment" ? squadron.Airframes.Skip(raid) : squadron.Airframes)
                airframe.Status = AirframeStatus.Maintenance;
        TaskForce alone = AtSea(far, "Escort Flotilla 3", GeoPoint.Offset(At(far, "vladivostok"), 150, 200));
        DailyStrikeTests.AnyTimeToday(far);
        Plan(far, 0);
        Assert.True(StrikesAt(far, alone).Count == 1 && !Missions(far, AirMission.Escort).Any(t => t.TargetId == alone.Id), "beyond the fighters' reach it goes alone");
    }

    // The Guide (In depth > The enemy) says how the enemy raids your groups at sea.
    public static void TheGuideStatesTheRaidPacing()
    {
        // ((The Guide's rewrite) Its general rules in the Encyclopedia's The enemy, short; the 4 hours between raids cut as detail.)
        string guide = GuideText.All();
        Assert.True(guide.Contains("It raids your groups at sea with 2 to 8 anti-ship aircraft"), "the raid's size");
        Assert.True(guide.Contains("a target once in 24 hours"), "the spacing");
        Assert.True(guide.Contains("A group worth less than 3 middling ships isn't worth a raid"), "the worth");
        Assert.True(guide.Contains("fighters escorting where they reach") && guide.Contains("only with a spotter holding the target"), "the escort and the spotter");
    }

    // A group sailing to intercept an enemy gets fighters over it, following it (0.22 R4b: where the enemy's aircraft are a threat
    // it knows of: a pair of our F-15s up 300 nm off Vladivostok).
    public static void AiCoversGroupsSailingToFight()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        Eagles(sim, GeoPoint.Offset(At(sim, "vladivostok"), 120, 300));
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(At(sim, "vladivostok"), 150, 200);
        flotilla.Route.Clear();
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        InterceptTask intercept = sim.AI.Memory("red").Tasks.OfType<InterceptTask>().First(t => t.TargetId == flotilla.Id);
        // Out of port (it sorties as it takes the task), at the next plan.
        sim.AI.Memory("red").NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        AirMissionTask cover = Missions(sim, AirMission.Cover).FirstOrDefault(t => t.TargetId == intercept.MoverId);
        Assert.True(cover != null, "fighter cover over the intercepting group");
        for (int i = 0; i < 3 && sim.State.PendingEngagement == null; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        TaskForce group = sim.State.TaskForces.First(t => t.Id == intercept.MoverId);
        Flight up = sim.State.Flights.FirstOrDefault(f => f.Id == cover.MoverId);
        if (up != null && up.Route.Count > 0 && !up.Returning)
            Assert.True(GeoPoint.DistanceNm(up.Route.Last().Point, group.Position) < 30, "over the group");
    }

    // --- After a battle (0.23: after any battle, an interception on the way included, its escorts go home with
    // it) ---

    // `count` ready aircraft of a squadron in the air at `at` in `loadout`, carrying `weapons` in all.
    private static Flight Up(CampaignSim sim, string squadronName, int count, string loadout, GeoPoint at, Dictionary<string, int> weapons)
    {
        Squadron squadron = sim.State.Squadrons.Single(s => s.Name == squadronName);
        List<Airframe> airframes = squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(count).ToList();
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"{squadronName} 1", SideId = squadron.SideId, Nation = squadron.SideId == "red" ? "Soviet" : "US", SquadronId = squadron.Id,
            UnitIni = airframes[0].UnitIni, LoadoutName = loadout, Position = at, SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000,
        };
        foreach (Airframe a in airframes)
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        foreach (var weapon in weapons)
            flight.Weapons[weapon.Key] = weapon.Value;
        sim.State.Flights.Add(flight);
        return flight;
    }

    // Red's raid of 2 Backfires 40 nm from the flotilla (200 nm off Vladivostok), each with 2 air-to-air missiles for itself
    // beside its 2 anti-ship ones, and 2 Su-15s sweeping ahead of it at the flotilla: red's Strike and Escort at it, its AI kept
    // from planning.
    private static (CampaignSim Sim, TaskForce Flotilla, Flight Raid, Flight Escort) RaidOnTheFlotilla()
    {
        CampaignSim sim = WithInterceptorsAtKnevichi();
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = ai.NextReact = DateTime.MaxValue;
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "vladivostok"), 150, 200));
        Flight raid = Up(sim, "Backfire Regiment", 2, "AntiShip", GeoPoint.Offset(flotilla.Position, 0, 40), new Dictionary<string, int> { ["asm"] = 4, ["aam"] = 4 });
        Flight escort = Up(sim, "Interceptor Regiment", 2, "AirToAir", GeoPoint.Offset(flotilla.Position, 0, 25), new Dictionary<string, int> { ["aam"] = 8 });
        ai.Tasks.Add(new AirMissionTask { Mission = AirMission.Strike, MoverId = raid.Id, SquadronId = raid.SquadronId, Callsign = raid.Name, Launched = true, TargetId = flotilla.Id });
        ai.Tasks.Add(new AirMissionTask { Mission = AirMission.Escort, MoverId = escort.Id, SquadronId = escort.SquadronId, Callsign = escort.Name, Launched = true, TargetId = flotilla.Id });
        return (sim, flotilla, raid, escort);
    }

    // What each aircraft of a flight in the battle fired: 2 of `ammo`.
    private static Dictionary<string, Dictionary<string, int>> Fired(BattlePlan plan, Flight flight, string ammo) =>
        plan.Units.Where(u => u.Flight == flight).ToDictionary(u => u.Tag, u => new Dictionary<string, int> { [ammo] = 2 });

    // The raid's battle at the flotilla: its anti-ship missiles fired, its air-to-air ones left (before, it flew on at the flotilla
    // and met it again once the hour's quiet was over), it goes home ("attack made"), and so do its escorts; wiped out, its escorts
    // all the same. With another strike at the flotilla still arming, the escorts stay for it.
    public static void ARaidThatFoughtAtItsTargetGoesHomeWithItsEscorts()
    {
        BattlePlan Fight(CampaignSim sim, TaskForce flotilla, Flight raid)
        {
            var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(flotilla.Position, raid.Position), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            engagement.Contacts.Add(flotilla);
            engagement.Contacts.Add(raid);
            var deployment = new Deployment();
            deployment.TaskForces.Add(flotilla);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            Assert.True(plan.Units.Count(u => u.Flight == raid) == 2, "(the raid in the battle)");
            return plan;
        }

        var (s, flotilla, raid, escort) = RaidOnTheFlotilla();
        BattlePlan battle = Fight(s, flotilla, raid);
        s.Battles.Apply(battle, new HashSet<string>(), 1, Fired(battle, raid, "asm"));
        Assert.True(raid.Weapons["asm"] == 0 && raid.Weapons["aam"] == 4, $"(its anti-ship missiles fired, its air-to-air ones left: {raid.Weapons["asm"]}, {raid.Weapons["aam"]})");
        Assert.True(raid.Returning && raid.ReturnReason == Battles.AttackMadeReason && raid.LandingBaseId == "knevichi", $"the raid goes home: {raid.Returning} ({raid.ReturnReason})");
        Assert.True(escort.Returning && escort.ReturnReason == Battles.RaidHomeReason, $"its escorts with it: {escort.Returning} ({escort.ReturnReason})");

        (s, flotilla, raid, escort) = RaidOnTheFlotilla();
        battle = Fight(s, flotilla, raid);
        s.Battles.Apply(battle, new HashSet<string>(battle.Units.Where(u => u.Flight == raid).Select(u => u.Tag)), 1);
        Assert.True(!s.State.Flights.Contains(raid) && escort.Returning, $"the raid wiped out: its escorts go home ({escort.Returning})");

        (s, flotilla, raid, escort) = RaidOnTheFlotilla();
        s.AI.Memory("red").Tasks.Add(new AirMissionTask { Mission = AirMission.Strike, SquadronId = raid.SquadronId, Callsign = "Raid 2", Launched = true, TargetId = flotilla.Id });
        battle = Fight(s, flotilla, raid);
        s.Battles.Apply(battle, new HashSet<string>(), 1, Fired(battle, raid, "asm"));
        Assert.True(raid.Returning && !escort.Returning, $"another strike at the flotilla still arming: the escorts stay for it ({raid.Returning}, {escort.Returning})");
    }

    // (0.23: an escort still arming as its raid went home after its battle flew at the target alone once up) An escort
    // flies on with its raid on its way, and goes home ("raid going home") once its raid has turned for home, at its next look.
    public static void AnEscortGoesHomeOnceItsRaidHas()
    {
        var (s, _, raid, escort) = RaidOnTheFlotilla();
        s.State.PendingEngagement = null;
        s.Advance(s.State.Now.AddMinutes(1));
        Assert.True(!escort.Returning, $"its raid on its way: it flies on ({escort.ReturnReason})");
        s.Air.ReturnToBase(raid, "bingo fuel");
        s.State.PendingEngagement = null;
        s.Advance(s.State.Now.AddMinutes(1));
        Assert.True(escort.Returning && escort.ReturnReason == Battles.RaidHomeReason, $"its raid home: it goes home too ({escort.Returning}, {escort.ReturnReason})");
    }

    // Met on the way by our F-15s, 150 nm short of the flotilla, firing nothing itself (their 4 missiles all missed): home all the
    // same ("after the battle"), its escorts with it. A battle left at once, nothing fired or lost (a free leave, 110 nm off): no
    // fight, so it flies on, its escorts too.
    public static void ARaidInterceptedOnTheWayGoesHomeWithItsEscorts()
    {
        (CampaignSim Sim, Flight Raid, Flight Escort, Flight Eagles, BattlePlan Plan) Intercepted()
        {
            var (sim, flotilla, raid, escort) = RaidOnTheFlotilla();
            raid.Position = GeoPoint.Offset(flotilla.Position, 0, 150);
            Flight eagles = Up(sim, "18th TFW", 2, "AirToAir", GeoPoint.Offset(raid.Position, 180, 20), new Dictionary<string, int> { ["aam"] = 8 });
            var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(eagles.Position, raid.Position), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            engagement.Contacts.Add(eagles);
            engagement.Contacts.Add(raid);
            var deployment = new Deployment();
            deployment.Flights.Add(eagles);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            Assert.True(plan.Units.Count(u => u.Flight == raid) == 2 && !plan.Units.Any(u => u.TaskForce == flotilla), "(the raid in the battle, the flotilla not)");
            return (sim, raid, escort, eagles, plan);
        }

        var (s, raid, escort, eagles, battle) = Intercepted();
        s.Battles.Apply(battle, new HashSet<string>(), 0.5, Fired(battle, eagles, "aam"));
        Assert.True(raid.Returning && raid.ReturnReason == Battles.AfterItsBattleReason, $"the raid goes home: {raid.Returning} ({raid.ReturnReason})");
        Assert.True(escort.Returning && escort.ReturnReason == Battles.RaidHomeReason, $"its escorts with it: {escort.Returning} ({escort.ReturnReason})");
        Assert.True(!eagles.Returning, "(ours as before)");

        (s, raid, escort, eagles, battle) = Intercepted();
        s.Battles.Apply(battle, new HashSet<string>(), 0.1);
        Assert.True(!raid.Returning && !escort.Returning, $"nothing fired or lost: it flies on ({raid.Returning} {raid.ReturnReason}, {escort.Returning})");
    }

    // The Guide (In depth > The enemy) says so.
    public static void TheGuideSaysARaidThatFoughtGoesHome()
    {
        string guide = GuideText.All();
        Assert.True(guide.Contains("A raid that has fought a battle goes home after it"), "a raid that fought goes home");
    }
}
